namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The defaults, generated columns and checks of a table, ready to run on a row in slot 0.</summary>
internal sealed class TableRules
{
    private readonly X?[] _defaults;
    private readonly (int Column, X Value)[] _generated;
    private readonly (string Name, X Condition)[] _checks;
    private readonly int _caches;

    public TableRules(TableDef t, Root root)
    {
        var dialect = root.Catalog.Dialect;
        var b = new Binder(root, t.Schema, [], false);
        var slot = b.NewSlot();
        var row = new Scope(null, null) { Sources = [new Source(t.Name, null, slot, Array.ConvertAll(t.Columns, c => new Col(c.Name, c.Type)))], Place = "a definition" };
        var nothing = new Scope(null, null) { Place = "DEFAULT" };
        _defaults = Array.ConvertAll(t.Columns, c => c.Default == null ? null : Valued(b.Bind(Parser.ParseExpression(c.Default, dialect), nothing), c, "default"));
        _generated = [.. t.Columns.Select((c, i) => (c, i)).Where(p => p.c.Generated != null).Select(p => (p.i, Valued(b.Bind(Parser.ParseExpression(p.c.Generated!, dialect), row), p.c, "expression")))];
        _checks = Array.ConvertAll(t.Checks, k =>
        {
            var x = b.Bind(Parser.ParseExpression(k.Sql, dialect), row);
            if (x.Type.Code is not (SqlTypeCode.Boolean or SqlTypeCode.Null)) throw Err.Make("42804", $"The check {k.Name} must be a condition, not {x.Type}.");
            return (k.Name, Plain(x));
        });
        _caches = b.Caches;

        X Valued(X x, ColumnDef c, string what)
        {
            x = b.Assigned(x, c.Type);
            if (!Convert.CanAssign(x.Type, c.Type)) throw Err.Make("42804", $"The {what} of column {c.Name} is {x.Type}, but the column is {c.Type}.");
            return Plain(x);
        }
        static X Plain(X x) => x.HasSubquery ? throw Err.Unsupported("A subquery in a definition") : x;
    }

    public Ctx Begin(Ctx c) => c.ForRules(_caches);

    public static SqlValue Default(Ctx rules, TableData data, int column)
    {
        var c = data.Def.Columns[column];
        if (c.Identity is { } i) return SqlValue.Int(data.Identity!.Take(i.Increment, i.Min, i.Max, i.Cycle, c.Name));
        return data.Def.Rules(rules.Root)._defaults[column] is { } x ? Convert.Store(x.Eval(rules), c.Type, c.Name, rules.Zone) : SqlValue.Null;
    }

    /// <summary>Fills in generated columns and tests the row.</summary>
    public void Finish(Ctx rules, TableDef t, SqlValue[] row)
    {
        rules.Rows[0] = row;
        foreach (var (column, x) in _generated) row[column] = Convert.Store(x.Eval(rules), t.Columns[column].Type, t.Columns[column].Name, rules.Zone);
        // Everything that is written comes by here, so that all strings in tables are marked alike
        rules.Root.Catalog.Dialect.Own(row);
        for (var i = 0; i < t.Columns.Length; i++)
            if (!t.Columns[i].Nullable && row[i].IsNull) throw Err.Make("23502", $"Column \"{t.Columns[i].Name}\" of table \"{t.Name}\" cannot be NULL.");
        foreach (var (name, x) in _checks)
            if (x.Eval(rules).IsFalse) throw Err.Make("23513", $"The row violates check constraint \"{name}\" of table \"{t.Name}\".");
    }
}

/// <summary>Writes rows for one statement, follows foreign keys, and at the end checks that they hold.</summary>
internal sealed class Writer(Ctx c)
{
    private readonly List<Action> _checks = [];

    private void Log(TableDef t, SqlValue[] row, bool deleted) => c.Root.Log?.Add((t.Id, row, deleted));

    public void Insert(TableDef t, List<SqlValue[]> rows)
    {
        var data = c.Root.TableForWrite(t.Id);
        foreach (var row in rows)
        {
            data.Insert(row);
            Log(t, row, false);
        }
        foreach (var f in t.Foreign) _checks.Add(() => CheckTargets(t, f, rows));
    }

    public void Delete(TableDef t, List<SqlValue[]> rows)
    {
        if (rows.Count == 0) return;
        var data = c.Root.TableForWrite(t.Id);
        foreach (var row in rows)
        {
            data.Delete(row);
            Log(t, row, true);
        }
        foreach (var (child, f) in c.Root.Catalog.ReferencesTo(t.Id)) Follow(t, child, f, rows.ConvertAll(r => (r, (SqlValue[]?)null)), f.OnDelete);
    }

    public void Update(TableDef t, List<(SqlValue[] Old, SqlValue[] New)> changes)
    {
        if (changes.Count == 0) return;
        c.Root.TableForWrite(t.Id).Update(changes);
        if (c.Root.Log != null)
        {
            foreach (var (old, row) in changes) if (old[^1].Bits != row[^1].Bits) Log(t, old, true);
            foreach (var (_, row) in changes) Log(t, row, false);
        }
        foreach (var f in t.Foreign)
        {
            var moved = changes.Where(p => Differs(p.Old, p.New, f.Columns)).Select(p => p.New).ToList();
            if (moved.Count > 0) _checks.Add(() => CheckTargets(t, f, moved));
        }
        foreach (var (child, f) in c.Root.Catalog.ReferencesTo(t.Id))
        {
            var moved = changes.Where(p => Differs(p.Old, p.New, f.TargetColumns)).Select(p => (p.Old, (SqlValue[]?)p.New)).ToList();
            if (moved.Count > 0) Follow(t, child, f, moved, f.OnUpdate);
        }
    }

    /// <summary>Runs the checks that wait for the end of the statement.</summary>
    public void Finish()
    {
        foreach (var check in _checks) check();
        _checks.Clear();
    }

    private static bool Differs(SqlValue[] a, SqlValue[] b, int[] columns) => Array.Exists(columns, i => !SqlValue.Same(a[i], b[i]));
    private static SqlValue[] Pick(SqlValue[] row, int[] columns) => Array.ConvertAll(columns, i => row[i]);

    // What to do in tables that refer to rows whose key is gone or changed
    private void Follow(TableDef parent, TableDef child, ForeignDef f, List<(SqlValue[] Old, SqlValue[]? New)> gone, RefAction action)
    {
        var keys = new Dictionary<SqlValue[], SqlValue[]?>(RowComparer.Whole);
        foreach (var (old, row) in gone)
        {
            var key = Pick(old, f.TargetColumns);
            if (!Array.Exists(key, v => v.IsNull)) keys[key] = row == null ? null : Pick(row, f.TargetColumns);
        }
        if (keys.Count == 0) return;
        switch (action)
        {
            case RefAction.NoAction:
                _checks.Add(() => Refuse(keys.Keys.Where(k => !HasKey(parent, f, k)).ToList()));
                return;
            case RefAction.Restrict:
                Refuse([.. keys.Keys]);
                return;
        }
        var rows = Children(child, f, keys.Keys);
        if (rows.Count == 0) return;
        if (action == RefAction.Cascade && gone[0].New == null) { Delete(child, rows); return; }
        var data = c.Root.Table(child.Id);
        var rules = data.Def.Rules(c.Root);
        var rc = rules.Begin(c);
        Update(child, rows.ConvertAll(old =>
        {
            var row = (SqlValue[])old.Clone();
            var key = action == RefAction.Cascade ? keys[Pick(old, f.Columns)]! : null;
            for (var i = 0; i < f.Columns.Length; i++) row[f.Columns[i]] = key?[i] ?? (action == RefAction.SetNull ? SqlValue.Null : TableRules.Default(rc, data, f.Columns[i]));
            rules.Finish(rc, child, row);
            return (old, row);
        }));

        void Refuse(List<SqlValue[]> lost)
        {
            if (lost.Count > 0 && Children(child, f, lost) is { Count: > 0 } left)
                throw Err.Make("23503", $"Rows of table \"{child.Name}\" still refer to ({string.Join(", ", Pick(left[0], f.Columns))}) in table \"{parent.Name}\" (foreign key \"{f.Name}\").");
        }
    }

    private List<SqlValue[]> Children(TableDef child, ForeignDef f, ICollection<SqlValue[]> keys)
    {
        var data = c.Root.Table(child.Id);
        var rows = new List<SqlValue[]>();
        if (data.Rows.Count == 0) return rows;
        if (Finder(child, f.Columns) is { } find)
        {
            foreach (var key in keys) find(data, key, rows);
            return rows;
        }
        var wanted = keys.ToHashSet(RowComparer.Whole);
        var cursor = data.Rows.First();
        while (cursor.Next())
        {
            c.Tick();
            if (wanted.Contains(Pick(cursor.Value, f.Columns))) rows.Add(cursor.Value);
        }
        return rows;
    }

    /// <summary>A way to find rows by some columns through an index that starts with them, in any order.</summary>
    private static Action<TableData, SqlValue[], List<SqlValue[]>>? Finder(TableDef t, int[] columns)
    {
        if (columns.Length == 1 && columns[0] == t.RowIdColumn)
            return (data, key, rows) => { if (key[0].Kind == Kind.Integer && data.Rows.TryGet(key[0].Bits, out var row)) rows.Add(row); };
        for (var i = 0; i < t.Indexes.Length; i++)
        {
            var index = t.Indexes[i];
            if (index.Columns.Length < columns.Length || index.Primary && t.RowIdColumn >= 0) continue;
            var order = index.Columns.Take(columns.Length).Select(k => Array.IndexOf(columns, k)).ToArray();
            if (Array.IndexOf(order, -1) >= 0) continue;
            var at = i;
            return (data, key, rows) =>
            {
                var prefix = Array.ConvertAll(order, k => key[k]);
                var cursor = data.Indexes[at]!.Seek(prefix);
                while (cursor.Next() && TableData.StartsWith(cursor.Key, prefix, prefix.Length))
                    if (data.Rows.TryGet(cursor.Value, out var row)) rows.Add(row);
            };
        }
        return null;
    }

    private bool HasKey(TableDef parent, ForeignDef f, SqlValue[] key)
    {
        var rows = new List<SqlValue[]>();
        Finder(parent, f.TargetColumns)!(c.Root.Table(parent.Id), key, rows);
        return rows.Count > 0;
    }

    private void CheckTargets(TableDef t, ForeignDef f, List<SqlValue[]> rows)
    {
        var parent = c.Root.Catalog.Table(f.Target);
        SqlValue[]? last = null;
        foreach (var row in rows)
        {
            var key = Pick(row, f.Columns);
            if (Array.Exists(key, v => v.IsNull) || last != null && RowComparer.Whole.Equals(last, key)) continue;
            if (!HasKey(parent, f, key))
                throw Err.Make("23503", $"Table \"{parent.Name}\" has no row ({string.Join(", ", key)}) that \"{t.Name}\" refers to (foreign key \"{f.Name}\").");
            last = key;
        }
    }

    /// <summary>Tests all rows of a table against a new foreign key.</summary>
    public void CheckAll(TableDef t, ForeignDef f)
    {
        var rows = new List<SqlValue[]>();
        var cursor = c.Root.Table(t.Id).Rows.First();
        while (cursor.Next()) rows.Add(cursor.Value);
        CheckTargets(t, f, rows);
    }
}

/// <summary>What INSERT, UPDATE, DELETE or MERGE did. Rows are only kept as long as a query reads them.</summary>
internal sealed record ChangeResult(int Count, List<SqlValue[]> Old, List<SqlValue[]> New);

internal abstract class ChangePlan(TableDef table)
{
    public TableDef Table => table;
    public abstract ChangeResult Execute(Ctx c);
    public abstract Op? Source { get; }
    public abstract string Label { get; }
    protected static readonly List<SqlValue[]> None = [];
}

/// <summary>What to store in a column: a value, or with none its default.</summary>
internal sealed record Assign(int Column, X? Value);

internal sealed class InsertPlan(TableDef table, Op source, int slot, int[] columns, bool overrideUser) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Insert into {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        // Everything is read before anything is written
        var rows = new List<SqlValue[]>();
        var maker = new RowMaker(c, Table);
        foreach (var _ in source.Run(c)) rows.Add(maker.Make(columns, c.Rows[slot]!, overrideUser));
        var w = new Writer(c);
        w.Insert(Table, rows);
        w.Finish();
        // A query as the source, or several rows, leave it as it was
        if (rows.Count == 1 && source is ValuesOp or OneRowInto && c.Root.Catalog.Dialect.RemembersNumbers && Array.FindIndex(Table.Columns, x => x.Identity != null) is var identity and >= 0)
            c.Session.LastIdentity = rows[0][identity].Bits;
        return new ChangeResult(rows.Count, None, rows);
    }
}

internal sealed class RowMaker
{
    private readonly TableDef _table;
    private readonly TableRules _rules;
    private readonly Ctx _c;
    private readonly TableData _data;

    public RowMaker(Ctx c, TableDef table)
    {
        _table = table;
        _rules = table.Rules(c.Root);
        _c = _rules.Begin(c);
        _data = c.Root.Table(table.Id);
    }

    public SqlValue[] Make(int[] columns, SqlValue[] values, bool overrideUser)
    {
        var row = new SqlValue[_table.Columns.Length + 1];
        Span<bool> given = stackalloc bool[_table.Columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            var k = columns[i];
            var column = _table.Columns[k];
            if (column.Identity != null && overrideUser || column.Generated != null) continue;
            row[k] = Convert.Store(values[i], column.Type, column.Name, _c.Zone);
            given[k] = true;
            if (column.Identity is { } identity && !row[k].IsNull && !_c.Root.Catalog.Dialect.IdentityStays) _data.Identity!.Pass(row[k].Bits, identity.Increment);
        }
        for (var k = 0; k < given.Length; k++)
            if (!given[k]) row[k] = TableRules.Default(_c, _data, k);
        _rules.Finish(_c, _table, row);
        return row;
    }

    public SqlValue[] Change(SqlValue[] old, Assign[] set, Ctx c)
    {
        var row = (SqlValue[])old.Clone();
        foreach (var (k, value) in set)
        {
            var column = _table.Columns[k];
            if (column.Generated != null) continue;
            row[k] = value == null ? TableRules.Default(_c, _data, k) : Convert.Store(value.Eval(c), column.Type, column.Name, _c.Zone);
        }
        _rules.Finish(_c, _table, row);
        return row;
    }
}

internal sealed class UpdatePlan(TableDef table, Op source, int slot, Assign[] set) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Update {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        var changes = new List<(SqlValue[] Old, SqlValue[] New)>();
        var maker = new RowMaker(c, Table);
        foreach (var _ in source.Run(c))
        {
            var old = c.Rows[slot]!;
            changes.Add((old, maker.Change(old, set, c)));
        }
        var w = new Writer(c);
        w.Update(Table, changes);
        w.Finish();
        return new ChangeResult(changes.Count, changes.ConvertAll(p => p.Old), changes.ConvertAll(p => p.New));
    }
}

internal sealed class DeletePlan(TableDef table, Op source, int slot) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Delete from {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        var rows = new List<SqlValue[]>();
        foreach (var _ in source.Run(c)) rows.Add(c.Rows[slot]!);
        var w = new Writer(c);
        w.Delete(Table, rows);
        w.Finish();
        return new ChangeResult(rows.Count, rows, None);
    }
}

internal sealed record MergeAction(bool Matched, X? Condition, Assign[]? Set, int[]? Columns, X[]? Values);

internal sealed class MergePlan(TableDef table, Op source, int slot, MergeAction[] actions) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Merge into {Table.Name}";

    public override ChangeResult Execute(Ctx c)
    {
        var (deletes, inserts) = (new List<SqlValue[]>(), new List<SqlValue[]>());
        var updates = new List<(SqlValue[] Old, SqlValue[] New)>();
        var touched = new HashSet<long>();
        var maker = new RowMaker(c, Table);
        foreach (var _ in source.Run(c))
        {
            var old = c.Rows[slot];
            foreach (var a in actions)
            {
                if (a.Matched != (old != null) || a.Condition != null && !a.Condition.Eval(c).IsTrue) continue;
                if (old != null && !touched.Add(old[^1].Bits)) throw Err.Make("21000", $"MERGE would change a row of \"{Table.Name}\" twice.");
                if (old == null) inserts.Add(maker.Make(a.Columns!, Array.ConvertAll(a.Values!, x => x.Eval(c)), false));
                else if (a.Set != null) updates.Add((old, maker.Change(old, a.Set, c)));
                else deletes.Add(old);
                break;
            }
        }
        var w = new Writer(c);
        w.Delete(Table, deletes);
        w.Update(Table, updates);
        w.Insert(Table, inserts);
        w.Finish();
        return new ChangeResult(deletes.Count + updates.Count + inserts.Count, [.. deletes, .. updates.Select(p => p.Old)], [.. updates.Select(p => p.New), .. inserts]);
    }
}

/// <summary>FINAL TABLE and OLD TABLE: makes the change, once, and reads the rows.</summary>
internal sealed class ChangeScan : Op
{
    private readonly int _slot, _cache;
    private readonly ChangePlan _change;
    private readonly bool _old;

    public ChangeScan(int slot, ChangePlan change, bool old, int cache)
    {
        (_slot, _change, _old, _cache) = (slot, change, old, cache);
        Out = [slot];
        if (change.Source != null) Has(change.Source);
        Fills(slot);
        ChangesData();
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var result = (ChangeResult)(c.Cache[_cache] ??= _change.Execute(c));
        foreach (var row in _old ? result.Old : result.New)
        {
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label => $"{(_old ? "Old" : "New")} rows of: {_change.Label} #{_slot}";
}
