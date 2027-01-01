namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Binder
{
    private (ChangePlan, TableDef) ChangeMy(ChangeStatement s, Cte_? ctes)
    {
        foreach (var w in s.With ?? []) ctes = With(w, true, null, ctes);
        return s switch
        {
            InsertStatement { Conflict: null, Replaces: false, Ignores: false } i => Insert(i, ctes),
            InsertStatement i => InsertMy(i, ctes),
            MergeStatement m => Merge(m, ctes),
            _ => ChangeRows(s, ctes)
        };
    }

    // The new row while ON DUPLICATE KEY UPDATE is bound, for VALUES(a)
    private Source? _proposed;

    private (ChangePlan, TableDef) InsertMy(InsertStatement s, Cte_? ctes)
    {
        // The values can come from the tables of the query. Their columns are appended to it.
        var others = new List<Source>();
        var width = 0;
        if (s is { Conflict: { } c, Source: { Body: SelectBody { Distinct: false, GroupBy: null, From.Count: > 0 } body } query } && c.Set!.Exists(a => Qualified(a.Value)))
        {
            var from = new List<From>();
            foreach (var t in body.From) from.Add(BindFrom(t, null, ctes, from));
            others = [.. from.SelectMany(f => f.Sources).Where(x => x.Alias != null)];
            width = Query(query, null, ctes).Cols.Length;
            s = s with { Source = query with { Body = body with { Items = [.. body.Items, .. others.Select(x => new SelectItem(null, null, true, [x.Alias!], s.Pos))] } } };
        }
        _more = others.Sum(x => x.Cols.Count(k => !k.Hidden));
        var (plan, table) = Insert(s with { Conflict = null, Replaces = false, Ignores = false }, ctes);
        _more = 0;
        var insert = (InsertPlan)plan;
        int existing = NewSlot(), proposed = NewSlot();
        Assign[]? set = null;
        var extra = new List<(int Slot, int From, int Count)>();
        if (s.Conflict is { } conflict)
        {
            var cols = ColsOf(table);
            var target = new Source(table.Name, table.Schema, existing, cols) { Table = table };
            _proposed = new Source(s.As, null, proposed, s.AsColumns == null ? cols : [.. cols.Select((x, i) => x with { Name = NameOfNew(i) })]) { Table = table };
            var scope = new Scope(null, null) { Sources = [target], Place = "ON DUPLICATE KEY UPDATE" };
            if (s.As != null) scope.Sources.Add(_proposed);
            foreach (var x in others)
            {
                var shown = Array.FindAll(x.Cols, k => !k.Hidden);
                extra.Add((NewSlot(), width, shown.Length));
                width += shown.Length;
                // Columns without a table in front are those of the target
                scope.Sources.Add(new Source(x.Alias, x.Schema, extra[^1].Slot, shown));
            }
            _firstWins = true;
            try { set = Assignments(table, conflict.Set!, scope, target); }
            finally { (_proposed, _firstWins) = (null, false); }
        }
        return (new InsertMyPlan(table, insert.Source, insert.Slot, insert.Columns, set, existing, proposed, s.Replaces, s.Ignores) { Extra = [.. extra] }, table);

        string NameOfNew(int column)
        {
            var at = Array.IndexOf(insert.Columns, column);
            if (at >= s.AsColumns!.Count) throw Err.Make("HY000", "The new row has another number of columns.", s.Pos).As(3950);
            return at < 0 ? "\u0001" : s.AsColumns[at];
        }
        bool Qualified(Expr e) => e is ColumnExpr { Parts.Length: > 1 } x && !Same(x.Parts[^2], s.Table.Name) && !Same(x.Parts[^2], s.As) || e.Kids.Any(Qualified);
    }

    private static DnpDbException Miscounted(int columns, int values, int position) => Err.Make("21S01", $"INSERT has {columns} column(s) and {values} value(s).", position).As(1136);

    private int _more;
    // Whether a name that several tables have is that of the first
    private bool _firstWins;

    // UPDATE and DELETE, of one table or of several that are joined
    private (ChangePlan, TableDef) ChangeRows(ChangeStatement s, Cte_? ctes)
    {
        var (order, limit, where) = s is UpdateStatement u ? (u.OrderBy, u.Limit, u.Where) : s is DeleteStatement d ? (d.OrderBy, d.Limit, d.Where) : default;
        var tables = s.From ?? [new NamedTable(s is UpdateStatement x ? x.Table : ((DeleteStatement)s).Table, s is UpdateStatement y ? y.Alias : ((DeleteStatement)s).Alias, null) { Pos = s.Pos }];
        var bound = new List<From>();
        foreach (var t in tables) bound.Add(BindFrom(t, null, ctes, bound));
        var scope = new Scope(null, ctes) { Sources = [.. bound.SelectMany(f => f.Sources)], Merged = [.. bound.SelectMany(f => f.Merged)], Place = "WHERE" };
        CheckNames(scope.Sources);
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        var op = Plan(bound.Select(f => f.Rel).Aggregate((a, b) => new JoinRel(JoinKind.Inner, a, b, [])), conditions, SlotSet.Empty);
        if (order != null || limit != null) op = OrderAndLimit(op, order?.ConvertAll(o => Key(o, Bind(o.E, scope))), limit == null ? null : new Limit(null, NumberMy(Bind(limit, new Scope(null, ctes))), false, false));
        scope.Place = "SET";
        var changes = new List<RowsOfTable>();
        if (s is UpdateStatement update)
        {
            foreach (var group in update.Set.Select(a => (Assignment: a, Source: SourceOf(a))).GroupBy(p => p.Source))
                changes.Add(new RowsOfTable(group.Key.Table!, group.Key.Slot, Assignments(group.Key.Table!, [.. group.Select(p => p.Assignment)], scope, group.Key)));
        }
        else if (((DeleteStatement)s).Targets is { } targets)
            foreach (var n in targets)
            {
                var source = scope.Sources.Find(f => Same(f.Alias, n.Name)) ?? throw Err.Make("42S02", $"Unknown table '{n.Name}' in MULTI DELETE.", s.Pos).As(1109);
                changes.Add(new RowsOfTable(source.Table ?? throw NotUpdatable(source), source.Slot, null));
            }
        else changes.Add(new RowsOfTable(scope.Sources[0].Table ?? throw NotUpdatable(scope.Sources[0]), scope.Sources[0].Slot, null));
        foreach (var change in changes)
            if (where != null && Reads(where, change.Table.Name) || s is UpdateStatement { Set: var all } && all.Exists(a => Reads(a.Value, change.Table.Name)))
                throw Err.Make("HY000", $"You can't specify target table '{change.Table.Name}' for update in FROM clause.", s.Pos).As(1093);
        return (new RowsMyPlan([.. changes], op, s.Ignores), changes[0].Table);

        Source SourceOf(Assignment a)
        {
            var found = scope.Sources.FindAll(f => (a.Table == null || Same(f.Alias, a.Table)) && Array.Exists(f.Cols, c => Same(c.Name, a.Columns[0])));
            if (found.Count == 0) throw Err.Make("42S22", $"Unknown column '{(a.Table == null ? "" : a.Table + ".")}{a.Columns[0]}'.", a.Pos).As(1054);
            if (found.Count > 1) throw Err.Make("23000", $"Column '{a.Columns[0]}' is ambiguous.", a.Pos).As(1052);
            return found[0].Table != null ? found[0] : throw NotUpdatable(found[0]);
        }
        DnpDbException NotUpdatable(Source f) => Err.Make("HY000", $"The target table {f.Alias} of the {(s is UpdateStatement ? "UPDATE" : "DELETE")} is not updatable.", s.Pos).As(1288);
    }

    // Whether a subquery reads a table directly. One in FROM is made first, and does no harm.
    private bool Reads(Expr e, string table)
    {
        return e switch { SubqueryExpr s => InQuery(s.Query), ExistsExpr x => InQuery(x.Query), InQueryExpr i => InQuery(i.Query), QuantifiedExpr q => InQuery(q.Query), _ => false } || e.Kids.Any(k => Reads(k, table));

        bool InQuery(Query q) => InBody(q.Body);
        bool InBody(QueryBody b) => b switch
        {
            SetBody s => InBody(s.L) || InBody(s.R), NestedBody n => InQuery(n.Query), SelectBody s => s.From.Exists(InTable) || s.Where != null && Reads(s.Where, table) || s.Items.Exists(i => i.E != null && Reads(i.E, table)), _ => false
        };
        bool InTable(TableRef t) => t switch { NamedTable n => Same(n.Name.Name, table), JoinTable j => InTable(j.L) || InTable(j.R), _ => false };
    }
}
