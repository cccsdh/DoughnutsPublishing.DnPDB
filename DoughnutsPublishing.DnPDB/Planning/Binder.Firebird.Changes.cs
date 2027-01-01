namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Binder
{
    private static readonly HashSet<string> FbAggregates =
    [
        "COUNT", "SUM", "AVG", "MIN", "MAX", "LIST", "STDDEV_POP", "STDDEV_SAMP", "VAR_POP", "VAR_SAMP", "COVAR_POP", "COVAR_SAMP", "CORR",
        "REGR_SLOPE", "REGR_INTERCEPT", "REGR_COUNT", "REGR_R2", "REGR_AVGX", "REGR_AVGY", "REGR_SXX", "REGR_SYY", "REGR_SXY"
    ];

    /// <summary>The row that UPDATE OR INSERT brings, whose columns nobody sees.</summary>
    private const string Brought = "$BROUGHT";

    private (ChangePlan, TableDef) ChangeFb(ChangeStatement s, Cte_? ctes)
    {
        var (table, deletes) = s switch { InsertStatement i => (i.Table, false), UpdateStatement u => (u.Table, false), DeleteStatement d => (d.Table, true), _ => (((MergeStatement)s).Table, false) };
        return GuardedOra(table, deletes, s.Pos, () => Bound(s is InsertStatement { Matching: { } keys } i ? Merged(i, keys) : s, ctes));
    }

    // UPDATE OR INSERT is a MERGE with one row. NULL matches NULL
    private MergeStatement Merged(InsertStatement s, List<string> keys)
    {
        var view = ViewOf(s.Table);
        var written = view == null ? null : Written(view, s.Pos);
        var t = written?.Table ?? Table(s.Table, s.Pos);
        string NameOf(int column) => written == null ? t.Columns[column].Name : Array.IndexOf(written.Origins, column) is >= 0 and var i ? written.Cols[i].Name : "";
        var columns = s.Columns ?? (written != null ? [.. written.Cols.Select(c => c.Name)] : [.. Targets(t, null, s.Pos).Select(i => t.Columns[i].Name)]);
        var values = ((ValuesBody)s.Source!.Body).Rows[0];
        if (columns.Count != values.Count) throw Err.Make("42601", $"count of column list and variable list do not match: {columns.Count} and {values.Count}", s.Pos);
        var primary = keys.Count == 0;
        if (primary) keys = t.PrimaryKey is { } key ? [.. key.Columns.Select(NameOf)] : throw FirebirdErrors.Wrong("Primary key required on table " + t.Name, s.Pos);
        var items = values.Select((e, i) => new SelectItem(e is DefaultExpr ? new LiteralExpr(SqlValue.Null, SqlType.Null) : e, "$" + i, false, null, s.Pos)).ToList();
        Expr? on = null;
        foreach (var k in keys)
        {
            var at = columns.FindIndex(c => Same(c, k));
            if (at < 0) throw primary ? FirebirdErrors.Wrong($"UPDATE OR INSERT field list does not match primary key of table {t.Name}", s.Pos) : Err.Make("42703", $"Column unknown {k}", s.Pos);
            Expr one = primary ? new BinaryExpr(BinOp.Eq, Column(s.Table.Name, k), New(at)) : new IsDistinctExpr(Column(s.Table.Name, k), New(at), true);
            on = on == null ? one : new BinaryExpr(BinOp.And, on, one);
        }
        var given = values.Select((e, i) => e is DefaultExpr ? e : New(i)).ToList();
        return new MergeStatement(s.Table, null, new DerivedTable(new Query(new SelectBody { Items = items }), false, Brought, null) { Pos = s.Pos }, on!,
        [
            new MergeClause(true, null, [.. columns.Select((c, i) => new Assignment([c], given[i], s.Pos))], null, null),
            new MergeClause(false, null, null, columns, given)
        ]) { Pos = s.Pos, Output = s.Output };

        Expr New(int i) => Column(Brought, "$" + i);
        ColumnExpr Column(string table, string name) => new([table, name]) { Pos = s.Pos };
    }

    private static DnpDbException ReadOnlyFb(string column, int position) => Err.Make("42000", $"attempted update of read-only column {column}", position).As(335544359);

    // The rows of a table under the names that a view gives its columns
    private Source ThroughFb(WrittenView v, string? alias) => new(alias ?? v.Def.Name, null, NewSlot(), ShownFb(v));
    private Col[] ShownFb(WrittenView v) => [.. ColsOf(v.Table).Select((c, i) => c with { Name = Array.IndexOf(v.Origins, i) is >= 0 and var at ? v.Cols[at].Name : $"\u0001{i}" })];

    // MERGE only meets the rows that the view shows
    private void LimitFb(ViewDef v, int slot, List<X> conditions)
    {
        var s = (SelectBody)v.Query(_dialect).Body;
        var from = (NamedTable)s.From[0];
        var below = ViewOf(from.Name);
        var cols = below != null ? ShownFb(Written(below, -1)) : ColsOf(Table(from.Name));
        var scope = new Scope(null, null) { Sources = [new Source(from.Alias ?? from.Name.Name, null, slot, cols)], Place = "WHERE" };
        if (s.Where != null) Split(Condition(s.Where, scope, "WHERE"), conditions);
        if (below != null) LimitFb(below, slot, conditions);
    }

    // ORDER BY and ROWS of UPDATE and DELETE
    private Op SomeFb(Op op, ChangeStatement s, Scope scope)
    {
        var (order, skip, limit) = s is UpdateStatement u ? (u.OrderBy, u.Skip, u.Limit) : ((DeleteStatement)s).OrderBy is var o ? (o, ((DeleteStatement)s).Skip, ((DeleteStatement)s).Limit) : default;
        if (order == null && skip == null && limit == null) return op;
        scope.Place = "ORDER BY";
        var keys = order?.ConvertAll(k => Key(k, Bind(k.E, scope)));
        return OrderAndLimit(op, keys, Limits(new Query(new ValuesBody([])) { Offset = skip, Fetch = limit }, null, scope.Ctes));
    }

    // ---- GEN_ID and NEXT VALUE FOR

    private X NextFb(NextValueExpr n, Scope scope)
    {
        var (schema, name) = (_dialect.DefaultSchema, root.Catalog.SequenceName(n.Sequence.Name));
        if (root.Catalog.Find(schema, name) is not SequenceDef) throw Err.Make("HY000", $"invalid request BLR: generator {n.Sequence.Name} is not defined", n.Pos).As(335544343);
        if (n.Step == null) return new XCall($"NEXT VALUE FOR {n.Sequence.Name}", SqlType.BigInt, [], (c, _) => SqlValue.Int(Now(c).State.Move(Now(c).Increment) - Now(c).Increment), true, true);
        // The number that stands there is the one given last
        return new XCall($"GEN_ID {n.Sequence.Name}", SqlType.BigInt, [ToFb(Bind(n.Step, scope), SqlType.BigInt)], (c, v) => SqlValue.Int(unchecked(Now(c).State.Move(v[0].Bits) - Now(c).Increment)), true, true);

        SequenceDef Now(Ctx c) => c.Root.Catalog.Find(schema, name) as SequenceDef ?? throw Err.Make("42704", $"generator {n.Sequence.Name} is not defined");
    }

    // ---- Aggregates

    private static AggCall? AggregateFb(Binder b, FunctionExpr f, X[] args, SortKey[] order, X? filter)
    {
        switch (f.Name)
        {
            case "LIST":
                if (args.Length is not (1 or 2)) throw FirebirdErrors.Wrong("LIST takes a value and perhaps a separator", f.Pos);
                args = Array.ConvertAll(args, a => b.ToFb(a, SqlType.VarChar));
                return new AggCall(f.Name, args, SqlType.Clob) { Distinct = f.Distinct, Filter = filter, Order = order, Own = () => new FirebirdList() };
            case "STDDEV_POP" or "STDDEV_SAMP" or "VAR_POP" or "VAR_SAMP":
                if (args.Length != 1) throw FirebirdErrors.Wrong($"{f.Name} takes 1 argument", f.Pos);
                return new AggCall(f.Name, [b.ToFb(args[0], SqlType.Double)], SqlType.Double) { Distinct = f.Distinct, Filter = filter, Own = () => new FirebirdStatistics(f.Name, false) };
            case var name when name.StartsWith("REGR_") || name is "CORR" or "COVAR_POP" or "COVAR_SAMP":
                if (args.Length != 2) throw FirebirdErrors.Wrong($"{name} takes 2 arguments", f.Pos);
                return new AggCall(name, Array.ConvertAll(args, a => b.ToFb(a, SqlType.Double)), name == "REGR_COUNT" ? SqlType.BigInt : SqlType.Double) { Filter = filter, Own = () => new FirebirdStatistics(name, true) };
        }
        return null;
    }

    /// <summary>Whether two values are the same, also if both are NULL.</summary>
    public X Equal(X l, X r) { (l, r) = MatchFb(l, r); return new XSame(l, r); }

    /// <summary>A result compares as the string it was made of.</summary>
    public X Like(X from, X made) => new XMarked(made, MarkFb(from));

    private X? DbKeyFb(ColumnExpr e, Scope scope)
    {
        for (var s = scope; s != null; s = s.Parent)
        {
            var found = s.Sources.FindAll(f => e.Parts.Length == 1 || Same(f.Alias, e.Parts[^2]));
            if (found.Count == 0) continue;
            if (found.Count > 1) throw Err.Make("42702", "Ambiguous field name RDB$DB_KEY", e.Pos);
            if (found[0].Table is not { } t) throw Err.Make("42703", "Column unknown RDB$DB_KEY", e.Pos);
            return Above(new XDbKey(found[0].Slot, t), s, e.Pos);
        }
        return null;
    }
}
