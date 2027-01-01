namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Triggers of DuckDB: a change that runs after another one, for each row or once with all rows.</summary>
internal static class DuckTriggers
{
    public static (ChangePlan Plan, Binder Binder) Bind(Root root, TableDef t, TriggerDef g, SqlValue[]? old, SqlValue[]? made, List<(SqlValue[]? Old, SqlValue[]? New)> all)
    {
        int[] shown = [.. Enumerable.Range(0, t.Columns.Length).Where(i => !t.Columns[i].Hidden)];
        Col[] cols = Array.ConvertAll(shown, i => new Col(t.Columns[i].Name, t.Columns[i].Type));
        Dictionary<string, Expr>? given = null;
        if (g.Row)
        {
            // The values of the row stand in the change itself
            var row = DuckDbText.StructOf(cols);
            var value = (made ?? old) is { } seen ? SqlValue.Array(Seen(seen)) : SqlValue.Null;
            given = new(StringComparer.OrdinalIgnoreCase) { [g.Events == TriggerEvent.Delete ? "old" : "new"] = new BoundExpr(new XConst(value, row)) };
        }
        var tables = new Dictionary<string, (Col[], List<SqlValue[]>)>(StringComparer.OrdinalIgnoreCase);
        if (g.OldTable != null) tables[g.OldTable] = (cols, [.. all.Where(x => x.Old != null).Select(x => Seen(x.Old!))]);
        if (g.NewTable != null) tables[g.NewTable] = (cols, [.. all.Where(x => x.New != null).Select(x => Seen(x.New!))]);
        var b = new Binder(root, t.Schema, [], false) { RowsDuck = tables };
        return (b.Change(Parser.ParseChange(g.When!, root.Catalog.Dialect, given)).Item1, b);

        SqlValue[] Seen(SqlValue[] row) => Array.ConvertAll(shown, i => row[i]);
    }

    public static void Fire(Ctx c, TableDef t, TriggerDef g, List<(SqlValue[]? Old, SqlValue[]? New)> all)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (!g.Row) { Run(null, null); return; }
        foreach (var (old, made) in all) Run(old, made);

        void Run(SqlValue[]? old, SqlValue[]? made)
        {
            var (plan, b) = Bind(c.Root, t, g, old, made, all);
            var run = new Ctx { Root = c.Root, Session = c.Session, Params = [], Rows = new SqlValue[]?[b.Slots], Cache = new object?[b.Caches], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline };
            foreach (var op in b.First) foreach (var _ in op.Run(run)) { }
            plan.Execute(run);
        }
    }
}
