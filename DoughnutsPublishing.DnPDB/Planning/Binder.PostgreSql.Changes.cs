namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Binder
{
    /// <summary>Changes in WITH, which run before the rest of the statement. All of them see the data as it was.</summary>
    public List<Op> First { get; } = [];
    // How many queries are around the one being bound
    private int _depth;
    /// <summary>What merge_action() gives, while RETURNING is bound.</summary>
    public X? MergeAction { get; private set; }

    private (ChangePlan, TableDef) ChangePg(ChangeStatement s, Cte_? ctes)
    {
        _depth++;
        try { return Bound(s, ctes); }
        finally { _depth--; }
    }

    private (ChangePlan, TableDef) Bound(ChangeStatement s, Cte_? ctes)
    {
        foreach (var w in s.With ?? []) ctes = With(w, true, null, ctes);
        switch (s)
        {
            case InsertStatement i: return Insert(i, ctes);
            case MergeStatement m: return _dialect.Duck ? MergeDuck(m, ctes) : Merge(m, ctes);
        }
        var (name, alias, where) = s is UpdateStatement u ? (u.Table, u.Alias, u.Where) : ((DeleteStatement)s).Table is var n ? (n, ((DeleteStatement)s).Alias, ((DeleteStatement)s).Where) : default;
        var view = ViewOf(name);
        var change = s is UpdateStatement ? TriggerEvent.Update : TriggerEvent.Delete;
        if (view != null && IsInstead(view, change)) return Instead(s, view, change, alias, where, name, ctes);
        var written = view == null ? null : Written(view, s.Pos);
        if (written != null) foreach (var a in (s as UpdateStatement)?.Set ?? []) foreach (var column in a.Columns) OriginOf(written, column, a.Pos);
        _targetRef = new NamedTable(name, alias, null) { Pos = s.Pos };
        var bound = new List<From> { BindFrom(_targetRef, null, ctes, []) };
        _targetRef = null;
        var target = _target!;
        foreach (var t in s.From ?? []) bound.Add(BindFrom(t, null, ctes, bound));
        var scope = new Scope(null, ctes) { Sources = [.. bound.SelectMany(f => f.Sources)], Merged = [.. bound.SelectMany(f => f.Merged)], Place = "WHERE" };
        CheckNames(scope.Sources);
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        var op = Plan(bound.Select(f => f.Rel).Aggregate((a, b) => new JoinRel(JoinKind.Inner, a, b, [])), conditions, SlotSet.Empty);
        if (_dialect.Firebird) op = SomeFb(op, s, scope);
        var origin = target.Cols[^1].Origin!.Value;
        var table = target.Table ?? Table(new ObjectName(origin.Schema, origin.Table), s.Pos);
        scope.Place = "SET";
        var set = s is UpdateStatement update ? Assignments(table, update.Set, scope, target) : null;
        return (new RowsPlan(table, op, target.Slot, target.Table == null, set) { Output = Returning(s, table, scope.Sources.FindAll(x => x != target), written) }, table);
    }

    // The new row under the name of the table, or the deleted one; the others of FROM; and both rows as old and new
    private OutputPlan? Returning(ChangeStatement s, TableDef t, List<Source> others, WrittenView? view = null)
    {
        if (s.Output == null) return null;
        int made = NewSlot(), old = NewSlot(), action = NewSlot(), current = NewSlot();
        var alias = s switch { UpdateStatement u => u.Alias, DeleteStatement d => d.Alias, MergeStatement m => m.Alias, _ => _dialect.Duck ? null : s.As };
        var shown = view?.Cols ?? ColsOf(t);
        var target = new Source(alias ?? view?.Def.Name ?? t.Name, alias == null ? view?.Def.Schema ?? t.Schema : null, current, shown) { Table = view == null ? t : null };
        foreach (var brought in others) if (brought.Alias == Brought) foreach (var c in brought.Cols) brought.Hidden.Add(c.Name);
        List<Source> sources = s is MergeStatement ? [.. others, target] : [target, .. others];
        // DuckDB shows only the table itself
        if (_dialect.Duck) sources = [target];
        else foreach (var (name, slot) in _dialect.Firebird ? s is UpdateStatement or MergeStatement ? new[] { ("OLD", old), ("NEW", made) } : [] : new[] { ("old", old), ("new", made) })
        {
            if (sources.Exists(x => Same(x.Alias, name))) continue;
            var row = new Source(name, null, slot, Array.ConvertAll(shown, c => c with { Nullable = true }));
            foreach (var c in row.Cols) row.Hidden.Add(c.Name);
            sources.Add(row);
        }
        if (_dialect.Firebird && s is MergeStatement && s.Output.Items.Exists(i => i.Star && i.Qualifier == null)
            && Array.Find(shown, c => others.Exists(o => Array.Exists(o.Cols, x => Same(x.Name, c.Name) && !o.Hidden.Contains(x.Name)))) is { } both) throw Err.Make("42702", "Ambiguous field name " + both.Name);
        if (s is MergeStatement) MergeAction = new XCol(action, 0, SqlType.Clob, "merge_action");
        var (items, cols) = Items(s.Output.Items, new Scope(null, null) { Sources = sources, Place = "RETURNING" });
        MergeAction = null;
        cols = Array.ConvertAll(cols, c => PostgreSqlText.IsUnknown(c.Type) ? c with { Type = SqlType.Clob } : c);
        return new OutputPlan(made, old, action, [.. items], cols, null, null, []) { Current = current, View = view?.Steps };
    }

    private ChangePlan Upsert(InsertStatement s, TableDef t, Op source, int slot, int[] columns, WrittenView? view = null)
    {
        var conflict = s.Conflict!;
        int[]? indexes = null;
        if (conflict.Constraint is { } name)
        {
            var i = Array.FindIndex(t.Indexes, x => x.Constraint && Same(x.Name, name));
            indexes = i >= 0 ? [i] : throw Err.Make("42704", $"Table {t.Name} has no unique constraint {name}.", conflict.Pos);
        }
        else if (conflict.Keys is { } keys)
        {
            if (Names is { ColumnsWin: false } && keys.Find(k => k is ColumnExpr c && Names.Find(c.Name) >= 0) is ColumnExpr both) throw Err.Make("42702", $"{both.Name} could be a variable of the function or a column. Use ON CONFLICT ON CONSTRAINT, or #variable_conflict use_column.", conflict.Pos);
            var wanted = keys.Select((k, i) => k is ColumnExpr c ? view != null ? OriginOf(view, c.Name, conflict.Pos) : ColumnOf(t, c.Name, conflict.Pos) : Ddl.HiddenColumn(t, conflict.Texts[i])).ToHashSet();
            indexes = [.. Enumerable.Range(0, t.Indexes.Length).Where(i => t.Indexes[i].Unique && wanted.SetEquals(t.Indexes[i].Columns) && (t.Indexes[i].Filter == null || conflict.KeysWhere != null))];
            if (indexes.Length == 0) throw Err.Make("42P10", _dialect.Duck ? "Binder Error: The specified columns as conflict target are not referenced by a UNIQUE/PRIMARY KEY CONSTRAINT or INDEX" : "There is no unique constraint or index on just these columns.", conflict.Pos);
        }
        if (_dialect.Duck) (conflict, indexes) = ConflictDuck(conflict, indexes, t, columns);
        int existing = NewSlot(), proposed = NewSlot();
        Assign[]? set = null;
        X? where = null;
        if (conflict.Set != null)
        {
            var shown = view?.Cols ?? ColsOf(t);
            var scope = new Scope(null, null)
            {
                Sources = [new Source(s.As ?? view?.Def.Name ?? t.Name, s.As == null ? view?.Def.Schema ?? t.Schema : null, existing, shown) { Table = view == null ? t : null }, new Source("excluded", null, proposed, shown)], Place = "SET"
            };
            // A column without a table is that of the row which is there
            if (_dialect.Duck) foreach (var column in shown) scope.Sources[1].Hidden.Add(column.Name);
            if (view != null) foreach (var a in conflict.Set) foreach (var column in a.Columns) OriginOf(view, column, a.Pos);
            set = Assignments(t, conflict.Set, scope, scope.Sources[0]);
            if (conflict.Where != null) where = Condition(conflict.Where, scope, "WHERE");
        }
        return new UpsertPlan(t, source, slot, columns, s.OverridingSystem == false, indexes, set, where, existing, proposed) { Output = Returning(s, t, [], view), View = view?.Steps };
    }


    // WITH x AS (INSERT ... RETURNING ...)
    private Cte_ WithChange(Cte w, Scope? outer, Cte_? ctes)
    {
        if (_dialect.Duck && _depth > 1) throw Err.Make("0A000", "Binder Error: WITH clause containing a data-modifying statement must be at the top level");
        if (_depth != 1) throw Err.Make("0A000", "A change in WITH can only stand at the top of the statement.");
        var (change, _) = ChangePg(w.Change!, ctes);
        var op = new OutputScan(NewSlot(), change);
        var cols = change.Output?.Cols ?? [];
        var cache = NewCache();
        First.Add(new CteScan(w.Name, op, NewSlot(), cache));
        return new Cte_(w.Name, op, cols.Length == 0 ? cols : Rename(cols, w.Columns, w.Name), cache, -1, ctes);
    }

    // GROUP BY 1, and GROUP BY the name of a selected value, unless FROM has a column of that name
    private Expr Selected(Expr e, SelectBody s, Scope scope)
    {
        if (e is LiteralExpr { Value: { Kind: Kind.Integer, Bits: var n } })
        {
            if (s.Items.Exists(i => i.Star)) throw Err.Unsupported("GROUP BY with a number after *", e.Pos);
            return n >= 1 && n <= s.Items.Count ? s.Items[(int)n - 1].E! : throw Err.Make("42P10", $"GROUP BY {n}: the query has {s.Items.Count} column(s).", e.Pos);
        }
        if (e is not ColumnExpr { Parts: [var name] } || scope.Sources.Exists(f => !f.Hidden.Contains(name) && Array.Exists(f.Cols, c => Same(c.Name, name))) || scope.Merged.Exists(m => Same(m.Name, name))) return e;
        return s.Items.Find(i => i.Alias != null && Same(i.Alias, name))?.E ?? e;
    }

    // DISTINCT ON keeps the first row for each key, in the order of ORDER BY, which must begin with the same keys
    private Op FirstOfEach(Op op, List<X> on, List<SortKey>? keys, Limit? limit)
    {
        var texts = on.ConvertAll(x => x.ToString()).Distinct().ToList();
        keys ??= [];
        for (var i = 0; i < Math.Min(keys.Count, texts.Count); i++)
            if (!texts.Contains(keys[i].E.ToString())) throw Err.Make("42P10", "ORDER BY must begin with the expressions of DISTINCT ON.");
        foreach (var x in on)
            if (!keys.Exists(k => k.E.ToString() == x.ToString())) keys.Add(new SortKey(x, false, false));
        op = new FirstOf(OrderAndLimit(op, keys, null), [.. on]);
        return limit == null ? op : new LimitOp(op, limit);
    }

    // A table's name alone is its whole row
    private X? WholeRow(string name, Scope scope)
    {
        for (var s = scope; s != null; s = s.Parent)
        {
            if (s.Sources.Find(f => Same(f.Alias, name)) is not { } source) continue;
            if (source.Scalar) return s.Group is not { Below: false } ? source.Column(0) : Grouped(source.Column(0), s, -1);
            var type = new SqlType(SqlTypeCode.Array) { Variant = Variant.Row, Fields = Array.FindAll(source.Cols, c => !c.Hidden) };
            if (s.Group is not { Below: false } && type.Fields.Length == source.Cols.Length) return new XRow(source.Slot, source.Cols.Length, type, name);
            return new XCall("ROW", type, [.. source.Cols.Select((_, i) => i).Where(i => !source.Cols[i].Hidden).Select(i => s.Group is { Below: false } ? Grouped(source.Column(i), s, -1) : source.Column(i))], (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false);
        }
        return null;
    }
}

/// <summary>The row of a table as one value.</summary>
internal sealed class XRow : X
{
    private readonly int _slot, _count;
    private readonly string _name;
    public XRow(int slot, int count, SqlType type, string name) { (_slot, _count, _name, Type) = (slot, count, name, type); Slots = SlotSet.Of(slot); }
    public override SqlValue Eval(Ctx c) => c.Rows[_slot] is { } row ? SqlValue.Array(row[.._count]) : SqlValue.Null;
    public override string ToString() => $"{_name}#{_slot}.*";
}

/// <summary>Of sorted rows, the first for each key.</summary>
internal sealed class FirstOf : Op
{
    private readonly Op _child;
    private readonly X[] _keys;
    public FirstOf(Op child, X[] keys) { (_child, _keys) = (child, keys); Out = child.Out; Has(child); Reads(keys); Estimate = child.Estimate; }

    public override IEnumerable<bool> Run(Ctx c)
    {
        SqlValue[]? last = null;
        foreach (var _ in _child.Run(c))
        {
            var key = Values(c, _keys);
            if (last != null && RowComparer.Whole.Equals(last, key)) continue;
            last = [.. key];
            yield return true;
        }
    }

    protected override string Label => $"First for each ({List(_keys)})";
}
