namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Binder
{
    public (ChangePlan, TableDef) Change(Statement s, Cte_? ctes = null) => s switch
    {
        InsertStatement i => Insert(i, ctes),
        UpdateStatement u => Update(u, ctes),
        DeleteStatement d => Delete(d, ctes),
        MergeStatement m => Merge(m, ctes),
        _ => throw Err.Internal(s.GetType().Name)
    };

    private static int ColumnOf(TableDef t, string name, int position)
    {
        var i = t.Find(name);
        if (i >= 0) return i;
        var similar = Array.Find(t.Columns, c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        throw Err.Make("42703", $"Table {t.Name} has no column {name}.{(similar == null ? "" : $" There is one named \"{similar.Name}\"; quote the name to keep its case.")}", position);
    }

    private static int[] Targets(TableDef t, List<string>? names, int position)
    {
        if (names == null) return [.. Enumerable.Range(0, t.Columns.Length)];
        var columns = names.Select(n => ColumnOf(t, n, position)).ToArray();
        if (columns.Distinct().Count() != columns.Length) throw Err.Make("42701", "A column is named twice.", position);
        return columns;
    }

    private X Assignable(X x, ColumnDef c, int position)
    {
        x = Assigned(x, c.Type);
        if (!Convert.CanAssign(x.Type, c.Type))
        {
            // For its advice on how to write the value
            if (!SqlType.Comparable(x.Type, c.Type)) Match(new XCol(0, 0, c.Type, c.Name), x, position);
            throw Err.Make("42804", $"Column {c.Name} is {c.Type}, but the value is {x.Type}. Add a CAST.", position);
        }
        return x;
    }

    private XCall DefaultOf(TableDef t, int column) =>
        new($"DEFAULT OF {t.Columns[column].Name}", t.Columns[column].Type, [], (c, _) => TableRules.Default(t.Rules(c.Root).Begin(c), c.Root.Table(t.Id), column), true, true);

    /// <summary>Whether values may be given for identity and generated columns.</summary>
    private static void CheckGiven(ColumnDef c, bool isDefault, bool? overridingSystem, int position)
    {
        if (isDefault) return;
        if (c.Generated != null) throw Err.Make("428C9", $"Column {c.Name} is generated, and only takes DEFAULT.", position);
        if (c.Identity is { Always: true } && overridingSystem == null) throw Err.Make("428C9", $"Column {c.Name} is GENERATED ALWAYS. Use OVERRIDING SYSTEM VALUE to give a value.", position);
    }

    private (ChangePlan, TableDef) Insert(InsertStatement s, Cte_? ctes)
    {
        var t = Table(s.Table, s.Pos);
        if (s.Source == null)
        {
            var one = new OneRowInto(NewSlot());
            return (new InsertPlan(t, one, one.Out[0], [], false), t);
        }
        var columns = Targets(t, s.Columns, s.Pos);
        Bound_ source;
        if (s.Source is { Body: ValuesBody v, With: null, OrderBy: null, Offset: null, Fetch: null })
        {
            var width = v.Rows[0].Count;
            Width(width);
            var scope = new Scope(null, ctes) { Place = "VALUES" };
            var rows = v.Rows.ConvertAll(r =>
            {
                if (r.Count != width) throw Err.Make("42826", "The rows of VALUES do not have the same length.", s.Pos);
                _taken = [];
                return r.Select((e, i) =>
                {
                    CheckGiven(t.Columns[columns[i]], e is DefaultExpr, s.OverridingSystem, e.Pos >= 0 ? e.Pos : s.Pos);
                    return e is DefaultExpr ? DefaultOf(t, columns[i]) : Assignable(Bind(e, scope), t.Columns[columns[i]], e.Pos);
                }).ToArray();
            });
            var slot = NewSlot();
            source = new Bound_(new ValuesOp(slot, [.. rows]), slot, []);
        }
        else
        {
            source = Query(s.Source, null, ctes);
            Width(source.Cols.Length);
            var values = new X[columns.Length];
            for (var i = 0; i < columns.Length; i++)
            {
                CheckGiven(t.Columns[columns[i]], false, s.OverridingSystem, s.Pos);
                values[i] = Assignable(new XCol(source.Slot, i, source.Cols[i].Type, source.Cols[i].Name), t.Columns[columns[i]], s.Pos);
            }
            if (!Array.TrueForAll(values, x => x is XCol))
            {
                var slot = NewSlot();
                source = new Bound_(new Project(source.Op, values, slot), slot, source.Cols);
            }
        }
        return (new InsertPlan(t, source.Op, source.Slot, columns, s.OverridingSystem == false), t);

        void Width(int n)
        {
            if (n != columns.Length) throw Err.Make("42601", $"INSERT has {columns.Length} column(s) and {n} value(s).", s.Pos);
        }
    }

    private Assign[] Assignments(TableDef t, List<Assignment> list, Scope scope)
    {
        var result = new List<Assign>();
        _taken = [];
        foreach (var a in list)
        {
            var columns = a.Columns.ConvertAll(n => ColumnOf(t, n, a.Pos));
            if (columns.Count == 1 && a.Value is not RowExpr) { Add(columns[0], a.Value is DefaultExpr ? null : Bind(a.Value, scope), a); continue; }
            if (a.Value is RowExpr row)
            {
                if (row.Items.Count != columns.Count) throw Err.Make("42601", $"{columns.Count} column(s) get {row.Items.Count} value(s).", a.Pos);
                for (var i = 0; i < columns.Count; i++) Add(columns[i], Bind(row.Items[i], scope), a);
            }
            else if (a.Value is SubqueryExpr q)
            {
                for (var i = 0; i < columns.Count; i++)
                {
                    var b = Query(q.Query, scope, scope.Ctes);
                    if (b.Cols.Length != columns.Count) throw Err.Make("42601", $"{columns.Count} column(s) get {b.Cols.Length} value(s).", a.Pos);
                    var slot = NewSlot();
                    var column = new XCol(b.Slot, i, b.Cols[i].Type, b.Cols[i].Name);
                    Add(columns[i], new XSubquery(SubqueryUse.Scalar, new Project(b.Op, [column], slot), slot, NewCache(), [], default, column.Type), a);
                }
            }
            else throw Err.Make("42601", "Several columns take a row of values or a subquery.", a.Pos);
        }
        return [.. result];

        void Add(int column, X? x, Assignment a)
        {
            if (result.Exists(r => r.Column == column)) throw Err.Make("42701", $"Column {t.Columns[column].Name} is set twice.", a.Pos);
            CheckGiven(t.Columns[column], x == null, null, a.Pos);
            if (x != null) x = Assignable(x, t.Columns[column], a.Pos);
            result.Add(new Assign(column, x));
        }
    }

    private (TableDef, Source, Scope) Target(ObjectName name, string? alias, int position, Cte_? ctes)
    {
        var t = Table(name, position);
        var source = new Source(alias ?? t.Name, alias == null ? t.Schema : null, NewSlot(), ColsOf(t)) { Table = t };
        return (t, source, new Scope(null, ctes) { Sources = [source], Place = "SET" });
    }

    private Op Rows(TableDef t, Source source, Scope scope, Expr? where)
    {
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        scope.Place = "SET";
        return Access(source.Slot, t, conditions, SlotSet.Empty);
    }

    private (ChangePlan, TableDef) Update(UpdateStatement s, Cte_? ctes)
    {
        var (t, source, scope) = Target(s.Table, s.Alias, s.Pos, ctes);
        var rows = Rows(t, source, scope, s.Where);
        return (new UpdatePlan(t, rows, source.Slot, Assignments(t, s.Set, scope)), t);
    }

    private (ChangePlan, TableDef) Delete(DeleteStatement s, Cte_? ctes)
    {
        var (t, source, scope) = Target(s.Table, s.Alias, s.Pos, ctes);
        return (new DeletePlan(t, Rows(t, source, scope, s.Where), source.Slot), t);
    }

    private (ChangePlan, TableDef) Merge(MergeStatement s, Cte_? ctes)
    {
        var (t, target, _) = Target(s.Table, s.Alias, s.Pos, ctes);
        var from = BindFrom(s.Source, null, ctes, []);
        var both = new Scope(null, ctes) { Sources = [target, .. from.Sources], Merged = from.Merged };
        CheckNames(both.Sources);
        var on = new List<X>();
        Split(Condition(s.On, both, "ON"), on);
        // Every source row, with the target rows that match it or none
        var op = new Loop(Plan(from.Rel, [], SlotSet.Empty), Access(target.Slot, t, on, from.Rel.Slots), true);
        both.Place = "MERGE";
        var only = new Scope(null, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "MERGE" };
        var actions = s.Clauses.Select(c =>
        {
            var scope = c.Matched ? both : only;
            var condition = c.Condition == null ? null : Condition(c.Condition, scope, "MERGE");
            if (c.Values == null) return new MergeAction(c.Matched, condition, c.Set == null ? null : Assignments(t, c.Set, scope), null, null);
            var columns = Targets(t, c.Columns, s.Pos);
            if (columns.Length != c.Values.Count) throw Err.Make("42601", $"INSERT has {columns.Length} column(s) and {c.Values.Count} value(s).", s.Pos);
            _taken = [];
            var values = c.Values.Select((e, i) =>
            {
                CheckGiven(t.Columns[columns[i]], e is DefaultExpr, null, s.Pos);
                return e is DefaultExpr ? DefaultOf(t, columns[i]) : Assignable(Bind(e, scope), t.Columns[columns[i]], e.Pos);
            }).ToArray();
            return new MergeAction(false, condition, null, columns, values);
        }).ToArray();
        return (new MergePlan(t, op, target.Slot, actions), t);
    }
}

/// <summary>One row without columns, for INSERT ... DEFAULT VALUES.</summary>
internal sealed class OneRowInto : Op
{
    public OneRowInto(int slot) { Out = [slot]; Fills(slot); }
    public override IEnumerable<bool> Run(Ctx c)
    {
        c.Rows[Out[0]] = [];
        yield return true;
    }
    protected override string Label => "One row of defaults";
}
