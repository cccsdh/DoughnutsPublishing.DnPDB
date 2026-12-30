namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>INSERT ... ON CONFLICT. Rows are written one by one, because each can conflict with the one before.</summary>
internal sealed class UpsertPlan(TableDef table, Op source, int slot, int[] columns, bool overrideUser, int[]? indexes, Assign[]? set, X? where, int existing, int proposed) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Insert or update {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        var values = new List<SqlValue[]>();
        foreach (var _ in source.Run(c)) values.Add(c.Rows[slot]!);
        var (old, made) = (new List<SqlValue[]>(), new List<SqlValue[]>());
        var output = Output?.Begin(c);
        var maker = new RowMaker(c, Table);
        var w = new Writer(c);
        var touched = new HashSet<long>();
        foreach (var v in values)
        {
            c.Tick();
            var row = maker.Make(columns, v, overrideUser);
            var other = c.Root.Table(Table.Id).Conflict(row, indexes);
            if (other == null)
            {
                w.Insert(Table, [row]);
                touched.Add(row[^1].Bits);
                output?.Add(made.Count, null, row, "INSERT");
                made.Add(row);
                continue;
            }
            if (set == null) continue;
            (c.Rows[existing], c.Rows[proposed]) = (other, row);
            if (where != null && !where.Eval(c).IsTrue) continue;
            if (touched.Contains(other[^1].Bits)) throw Err.Make("21000", "ON CONFLICT DO UPDATE would change a row twice. No two of the new rows may have the same key.");
            var changed = maker.Change(other, set, c);
            w.Update(Table, [(other, changed)]);
            touched.Add(changed[^1].Bits);
            output?.Add(made.Count, other, changed, "UPDATE");
            old.Add(other);
            made.Add(changed);
        }
        w.Finish();
        return new ChangeResult(made.Count, old, made) { Shown = output?.Finish() ?? None };
    }
}
