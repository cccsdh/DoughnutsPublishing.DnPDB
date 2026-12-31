namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>INSERT with ON DUPLICATE KEY UPDATE or IGNORE, and REPLACE. Rows are written one by one, because each can meet the one before.</summary>
internal sealed class InsertMyPlan(TableDef table, Op source, int slot, int[] columns, Assign[]? set, int existing, int proposed, bool replaces, bool ignores) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"{(replaces ? "Replace in" : "Insert or update")} {Table.Name}";
    /// <summary>Tables of the source whose columns stand behind the values.</summary>
    public (int Slot, int From, int Count)[] Extra { get; init; } = [];

    public override ChangeResult Execute(Ctx c)
    {
        var fires = Firing.Has(c, Table);
        if (fires) c.Before ??= c.Root.Freeze();
        var values = new List<SqlValue[]>();
        foreach (var _ in source.Run(c)) values.Add(c.Rows[slot]!);
        var maker = new RowMaker(c, Table) { Fires = fires };
        var w = new Writer(c);
        Firing? Fires(TriggerEvent e) => fires ? new Firing(c, w, Table, e, e == TriggerEvent.Update ? set!.Select(a => a.Column) : null) : null;
        var (insert, update, delete) = (Fires(TriggerEvent.Insert), set == null ? null : Fires(TriggerEvent.Update), replaces ? Fires(TriggerEvent.Delete) : null);
        var count = 0;
        long? first = null;
        foreach (var v in values)
        {
            c.Tick();
            var before = c.Root.Table(Table.Id).Identity?.Next;
            SqlValue[]? row;
            try { row = insert == null ? maker.Make(columns, v, false) : insert.Prepared(maker, columns, v, false); }
            catch (DnpDbException ex) when (ignores && ex.SqlState is "23513") { continue; }
            if (row == null) continue;
            if (ignores && !w.HasTargets(Table, row)) { GiveBack(); continue; }
            while (c.Root.Table(Table.Id).Conflict(row, null) is { } other)
            {
                if (replaces)
                {
                    if (delete == null) w.Delete(Table, [other]);
                    else delete.Delete(other);
                    count++;
                    continue;
                }
                if (set == null) { GiveBack(); row = null; break; }
                (c.Rows[existing], c.Rows[proposed]) = (other, row);
                foreach (var (at, from, n) in Extra) c.Rows[at] = v[from..(from + n)];
                var changed = update == null ? maker.Change(other, set, c, existing) : maker.Revised(other, set, c, existing);
                if (ignores && c.Root.Table(Table.Id).Taken(changed, other[^1].Bits)) { row = null; break; }
                if (update != null) update.Update(other, changed, maker.Finish);
                else w.Update(Table, [(other, changed)]);
                count += Array.TrueForAll(columns, _ => true) && Enumerable.Range(0, Table.Columns.Length).All(i => SqlValue.Same(other[i], changed[i])) ? 1 : 2;
                row = null;
                break;
            }
            if (row == null) continue;
            if (insert == null) w.Insert(Table, [row]);
            else insert.Insert(row);
            if (maker.Last is { } number) { first ??= number; }
            count++;

            // A row that is left out takes no number
            void GiveBack() { if (before is { } next && ignores) c.Root.Table(Table.Id).Identity!.Restart(next); }
        }
        insert?.End();
        update?.End();
        delete?.End();
        w.Finish();
        if (first is { } id) c.Session.LastInsertId = id;
        return new ChangeResult(count, None, None);
    }
}

/// <summary>A table whose rows an UPDATE or DELETE changes; without Set, they go.</summary>
internal sealed record RowsOfTable(TableDef Table, int Slot, Assign[]? Set);

/// <summary>UPDATE and DELETE of one table or several, on what a query gives. Each row is changed once.</summary>
internal sealed class RowsMyPlan(RowsOfTable[] tables, Op source, bool ignores) : ChangePlan(tables[0].Table)
{
    public override Op Source => source;
    public override IEnumerable<TableDef> Changed => tables.Select(t => t.Table);
    public override string Label => $"{(tables[0].Set == null ? "Delete from" : "Update")} {string.Join(", ", tables.Select(t => t.Table.Name))}";

    public override ChangeResult Execute(Ctx c)
    {
        var makers = Array.ConvertAll(tables, t => new RowMaker(c, t.Table));
        var known = Array.ConvertAll(tables, _ => new HashSet<long>());
        var all = Array.ConvertAll(tables, _ => new List<(SqlValue[] Old, SqlValue[]? New)>());
        // With triggers, a row is changed only when it is its turn
        var fires = Array.Exists(tables, t => Firing.Has(c, t.Table));
        if (fires) c.Before ??= c.Root.Freeze();
        foreach (var _ in source.Run(c))
            for (var i = 0; i < tables.Length; i++)
            {
                if (c.Rows[tables[i].Slot] is not { } row || row[^1].IsNull || !known[i].Add(row[^1].Bits)) continue;
                all[i].Add((row, tables[i].Set is { } set ? fires ? makers[i].Revised(row, set, c, tables[i].Slot) : makers[i].Change(row, set, c, tables[i].Slot) : null));
            }
        var w = new Writer(c);
        var count = 0;
        for (var i = 0; i < tables.Length; i++)
        {
            var (t, set) = (tables[i].Table, tables[i].Set);
            var maker = makers[i];
            if (Firing.Has(c, t))
            {
                var fire = new Firing(c, w, t, set == null ? TriggerEvent.Delete : TriggerEvent.Update, set?.Select(a => a.Column));
                foreach (var (old, row) in all[i])
                {
                    if (row == null) fire.Delete(old);
                    else fire.Update(old, row, maker.Finish);
                    count++;
                }
                fire.End();
                continue;
            }
            if (fires && set != null) foreach (var (_, row) in all[i]) maker.Finish(row!);
            count += all[i].Count;
            if (set == null)
            {
                var rows = all[i].ConvertAll(p => p.Old);
                if (ignores) rows.RemoveAll(r => w.IsReferred(t, r));
                w.Delete(t, rows);
            }
            else if (!ignores) w.Update(t, all[i]!);
            else foreach (var (old, row) in all[i]) if (!c.Root.Table(t.Id).Taken(row!, old[^1].Bits) && w.HasTargets(t, row!)) w.Update(t, [(old, row!)]);
        }
        w.Finish();
        return tables.Length > 1 ? new ChangeResult(count, None, None) : new ChangeResult(count, all[0].ConvertAll(p => p.Old), tables[0].Set == null ? None : all[0].ConvertAll(p => p.New!));
    }
}
