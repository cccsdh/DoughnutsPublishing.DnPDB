namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>INSERT ... ON CONFLICT. Rows are written one by one, because each can conflict with the one before.</summary>
internal sealed class UpsertPlan(TableDef table, Op source, int slot, int[] columns, bool overrideUser, int[]? indexes, Assign[]? set, X? where, int existing, int proposed) : ChangePlan(table)
{
    /// <summary>For a view, how a row of its table becomes one of it, which SET and WHERE see.</summary>
    public List<(int Slot, X[] Items)>? View { get; init; }
    public override Op Source => source;
    public override string Label => $"Insert or update {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        if (Firing.Has(c, Table)) c.Before ??= c.Root.Freeze();
        var values = new List<SqlValue[]>();
        foreach (var _ in source.Run(c)) values.Add(c.Rows[slot]!);
        var (old, made) = (new List<SqlValue[]>(), new List<SqlValue[]>());
        var output = Output?.Begin(c);
        var maker = new RowMaker(c, Table);
        var w = new Writer(c);
        var (insert, update) = (Firing.Has(c, Table) ? new Firing(c, w, Table, TriggerEvent.Insert) : null, set != null && Firing.Has(c, Table) ? new Firing(c, w, Table, TriggerEvent.Update, set.Select(a => a.Column)) : null);
        var touched = new HashSet<long>();
        foreach (var v in values)
        {
            c.Tick();
            if ((insert == null ? maker.Make(columns, v, overrideUser) : insert.Prepared(maker, columns, v, overrideUser)) is not { } row) continue;
            var other = c.Root.Table(Table.Id).Conflict(row, indexes);
            if (other == null)
            {
                if (insert == null) w.Insert(Table, [row]);
                else insert.Insert(row);
                touched.Add(row[^1].Bits);
                output?.Add(made.Count, null, row, "INSERT");
                made.Add(row);
                continue;
            }
            if (set == null) continue;
            // In DuckDB, the first of several new rows with the same key counts
            if (c.Session.Dialect.Duck && touched.Contains(other[^1].Bits)) continue;
            (c.Rows[existing], c.Rows[proposed]) = View == null ? (other, row) : (OutputPlan.Through(c, View, other), OutputPlan.Through(c, View, row));
            if (where != null && !where.Eval(c).IsTrue) continue;
            if (touched.Contains(other[^1].Bits)) throw Err.Make("21000", "ON CONFLICT DO UPDATE would change a row twice. No two of the new rows may have the same key.");
            SqlValue[]? changed;
            if (update == null) w.Update(Table, [(other, changed = maker.Change(other, set, c))]);
            else if ((changed = update.Update(maker, other, set, c)) == null) continue;
            touched.Add(changed[^1].Bits);
            output?.Add(made.Count, other, changed, "UPDATE");
            old.Add(other);
            made.Add(changed);
        }
        update?.End();
        insert?.End();
        w.Finish();
        return new ChangeResult(made.Count, old, made) { Shown = output?.Finish() ?? None };
    }
}
