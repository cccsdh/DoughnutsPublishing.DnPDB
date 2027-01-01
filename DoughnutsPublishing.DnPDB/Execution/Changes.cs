namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The defaults, generated columns and checks of a table, ready to run on a row in slot 0.</summary>
internal sealed class TableRules
{
    private readonly X?[] _defaults;
    private readonly (int Column, DomainRules Rules)[] _domains = [];
    private readonly (int Column, X Value)[] _generated;
    private readonly (string Name, X Condition)[] _checks;
    private readonly int _caches;
    /// <summary>The column that counts the versions of a row.</summary>
    public int Versioned { get; }
    // Looked up once: every value that is written asks for them
    private readonly bool _converted, _plain;

    public TableRules(TableDef t, Root root)
    {
        var dialect = root.Catalog.Dialect;
        Versioned = Array.FindIndex(t.Columns, x => x.Type.Variant == Variant.RowVersion);
        _converted = dialect.MySql || dialect.Oracle || dialect.Duck || dialect.Firebird;
        _plain = ReferenceEquals(t.Dialect, Dialect.Iso);
        var b = new Binder(root, t.Schema, [], false);
        var slot = b.NewSlot();
        var row = RowOf(t, slot);
        var nothing = new Scope(null, null) { Place = "DEFAULT" };
        // In MySQL, none of them can call a function that the database defines
        b.Refused = 3770;
        _defaults = Array.ConvertAll(t.Columns, c => c.Default == null ? null : Valued(Normal(Parser.ParseExpression(c.Default, dialect)), c, "default"));
        b.Refused = 3763;
        _generated = [.. t.Columns.Select((c, i) => (c, i)).Where(p => p.c.Generated != null).Select(p => (p.i, Valued(b.Bind(Parser.ParseExpression(p.c.Generated!, dialect), row), p.c, "expression")))];
        if ((dialect.Duck || dialect.Firebird) && _generated.Length > 1) _generated = InOrder(t, _generated);
        b.Refused = 3814;
        _checks = Array.ConvertAll(Array.FindAll(t.Checks, k => !k.Disabled), k =>
        {
            var x = b.Bind(Parser.ParseExpression(k.Sql, dialect), row);
            if (dialect.MySql) x = b.TruthMy(x);
            if (x.Type.Code is not (SqlTypeCode.Boolean or SqlTypeCode.Null)) throw Err.Make("42804", $"The check {k.Name} must be a condition, not {x.Type}.");
            return (k.Name, Plain(x));
        });
        if (Array.Exists(t.Columns, c => c.Domain != null))
        {
            _domains = [.. t.Columns.Select((c, i) => (c, i)).Where(p => p.c.Domain != null).Select(p => (p.i, DomainRules.Of(p.c.Domain!, root)))];
            foreach (var (i, rules) in _domains) _defaults[i] ??= rules.Default;
        }
        if (dialect.MySql) _touched = [.. t.Columns.Select((c, i) => (c, i)).Where(p => p.c.OnUpdate != null).Select(p => (p.i, Valued(Normal(Parser.ParseExpression(p.c.OnUpdate!, dialect)), p.c, "value")))];
        _caches = b.Caches;

        X Normal(Expr e)
        {
            try { return b.Bind(e, nothing); }
            catch (DnpDbException ex) when (dialect.Postgres && ex.SqlState == "42703") { throw Err.Unsupported("A column in a DEFAULT"); }
        }
        X Valued(X x, ColumnDef c, string what)
        {
            if (dialect.Postgres) return Plain(b.AssignedPg(x, c.Type) ?? throw Err.Make("42804", $"The {what} of column {c.Name} is {PostgreSqlText.NameOf(x.Type)}, but the column is {PostgreSqlText.NameOf(c.Type)}."));
            // In Firebird, a default that does not fit fails when a row needs it
            try { x = b.Assigned(x, c.Type); }
            catch (DnpDbException ex) when (dialect.Firebird && what == "default") { return new XCall("DEFAULT", c.Type, [], (_, _) => throw ex, true, true); }
            if (dialect.MySql || dialect.Oracle || dialect.Duck || dialect.Firebird) return Plain(x);
            if (!Convert.CanAssign(x.Type, c.Type)) throw Err.Make("42804", $"The {what} of column {c.Name} is {x.Type}, but the column is {c.Type}.");
            return Plain(x);
        }
        static X Plain(X x) => x.HasSubquery ? throw Err.Unsupported("A subquery in a definition") : x;
    }

    // In DuckDB and Firebird, a generated column can use others, which come first then
    private static (int Column, X Value)[] InOrder(TableDef t, (int Column, X Value)[] all)
    {
        var (waiting, ordered) = (all.ToList(), new List<(int, X)>());
        var words = all.ToDictionary(g => g.Column, g => Lexer.Read(t.Columns[g.Column].Generated!, t.Dialect));
        while (waiting.Count > 0)
        {
            var ready = Math.Max(0, waiting.FindIndex(g => !waiting.Exists(o => o.Column != g.Column && words[g.Column].Exists(k => k.Kind is TokenKind.Word or TokenKind.Quoted && t.Names.Equals(k.Text, t.Columns[o.Column].Name)))));
            ordered.Add(waiting[ready]);
            waiting.RemoveAt(ready);
        }
        return [.. ordered];
    }

    private static Scope RowOf(TableDef t, int slot) =>
        new(null, null) { Sources = [new Source(t.Name, null, slot, Array.ConvertAll(t.Columns, c => new Col(c.Name, c.Type)))], Place = "a definition" };

    /// <summary>The type of an expression over a row.</summary>
    public static SqlType TypeOf(TableDef t, string sql, Root? root = null)
    {
        var b = new Binder(root ?? Root.Empty(t.Dialect), t.Schema, [], false) { Hints = t };
        var x = b.Bind(Parser.ParseExpression(sql, t.Dialect), RowOf(t, b.NewSlot()));
        if (t.Dialect.Duck) return DuckDbText.Plain(x.Type);
        if (!t.Dialect.Postgres) return x.Type;
        if (x.Volatile) throw Err.Make("42P17", "An index can only be on what is always the same for a row.");
        return PostgreSqlText.IsUnknown(x.Type) ? SqlType.Clob : x.Type;
    }

    /// <summary>A condition on a row alone, such as that of an index.</summary>
    public static Func<SqlValue[], bool> Test(TableDef t, string sql)
    {
        var root = Root.Empty(t.Dialect);
        var b = new Binder(root, t.Schema, [], false) { Hints = t };
        var x = b.Condition(Parser.ParseExpression(sql, t.Dialect), RowOf(t, b.NewSlot()), "the condition of an index");
        return row => x.Eval(new Ctx { Root = root, Session = null!, Params = [], Rows = [row], Cache = new object?[b.Caches], Now = default }).IsTrue;
    }

    public Ctx Begin(Ctx c) => c.ForRules(_caches);

    private readonly (int Column, X Value)[] _touched = [];
    /// <summary>ON UPDATE CURRENT_TIMESTAMP: sets the time of a row that did change, unless the statement sets it.</summary>
    public void Touch(Ctx rules, SqlValue[] old, SqlValue[] row, Assign[] set)
    {
        if (_touched.Length == 0 || !Array.Exists(set, a => !SqlValue.Same(old[a.Column], row[a.Column]))) return;
        foreach (var (column, x) in _touched) if (!Array.Exists(set, a => a.Column == column)) row[column] = x.Eval(rules);
    }

    public static SqlValue Default(Ctx rules, TableData data, int column)
    {
        var c = data.Def.Columns[column];
        if (c.Identity is { } i)
        {
            var next = data.Identity!.Take(i.Increment, i.Min, i.Max, i.Cycle, c.Name);
            return c.Type.IsDecimal && (data.Def.Dialect.MySql || data.Def.Dialect.Oracle) ? SqlValue.Dec(next) : SqlValue.Int(next);
        }
        if (c is { Default: null, Nullable: false, Generated: null } && data.Def.Dialect.MySql)
            return rules.Fit == Fit.Strict && c.Type is not { Code: SqlTypeCode.Enum, Variant: Variant.None } ? throw Err.Make("HY000", $"Field '{c.Name}' doesn't have a default value.").As(1364) : MySqlText.Implicit(c);
        var all = data.Def.Rules(rules.Root);
        return all._defaults[column] is { } x ? all.Stored(x.Eval(rules), c, rules) : SqlValue.Null;
    }

    /// <summary>A value on its way into a column. In some dialects, the binder has converted it already.</summary>
    public SqlValue Stored(in SqlValue v, ColumnDef c, Ctx rules) => _converted ? v : Convert.Store(v, c.Type, c.Name, rules.Zone);

    /// <summary>Fills in generated columns.</summary>
    public void Compute(Ctx rules, TableDef t, SqlValue[] row)
    {
        rules.Rows[0] = row;
        foreach (var (column, x) in _generated) row[column] = Stored(x.Eval(rules), t.Columns[column], rules);
        // Everything that is written comes by here, so that all strings in tables are marked alike
        if (!_plain) t.Own(row);
    }

    /// <summary>Fills in generated columns and tests the row.</summary>
    public void Finish(Ctx rules, TableDef t, SqlValue[] row)
    {
        Compute(rules, t, row);
        for (var i = 0; i < t.Columns.Length; i++)
            if (!t.Columns[i].Nullable && row[i].IsNull && t.Dialect.MySql && rules.Fit == Fit.Nearest) row[i] = MySqlText.Implicit(t.Columns[i]);
            else if (!t.Columns[i].Nullable && row[i].IsNull) throw Err.Make("23502", t.Dialect.Duck ? $"Constraint Error: NOT NULL constraint failed: {t.Name}.{t.Columns[i].Name}" : $"Column \"{t.Columns[i].Name}\" of table \"{t.Name}\" cannot be NULL.").For(t, null, t.Columns[i].Name);
        foreach (var (column, domain) in _domains) domain.Check(rules, row[column]);
        foreach (var (name, x) in _checks)
            if (x.Eval(rules).IsFalse) throw Err.Make("23513", t.Dialect.Duck ? $"Constraint Error: CHECK constraint failed on table \"{t.Name}\" with expression CHECK({DuckDbWriter.Write(Parser.ParseExpression(Array.Find(t.Checks, k => k.Name == name)!.Sql, t.Dialect))})" : $"The row violates check constraint \"{name}\" of table \"{t.Name}\".").For(t, name);
    }
}

/// <summary>Writes rows for one statement, follows foreign keys, and at the end checks that they hold.</summary>
internal sealed class Writer(Ctx c)
{
    // Most statements need none of these lists
    private List<Action>? _checks, _follow, _events;
    private readonly bool _free = c.Session.IsReplica || c.Session.SkipsReferences;

    // ---- Triggers fire after the change, and so does what foreign keys do then

    public Ctx Context => c;
    /// <summary>Whether to follow foreign keys only at the end.</summary>
    public bool Waits { get; set; }
    public void Queue(Action fire) => (_events ??= []).Add(fire);

    private void Log(TableDef t, SqlValue[] row, bool deleted) { if (t.Id >= 0) c.Root.Log?.Add((t.Id, row, deleted)); }

    public void Insert(TableDef t, List<SqlValue[]> rows)
    {
        var data = c.Root.TableForWrite(t.Id);
        foreach (var row in rows)
        {
            data.Insert(row);
            Log(t, row, false);
        }
        foreach (var f in t.Foreign) if (!f.Disabled && !_free) Later(t, f, rows);
        if (Array.Exists(t.Indexes, i => i.Deferrable)) Keys(t, rows);
    }

    // At the end of the statement, or if the constraint is deferred, of the transaction
    private void Later(ForeignDef f, Action now, Action<Writer> late)
    {
        if (f.Deferrable && c.Session.IsDeferred(f.Name, f.Deferred)) c.Session.Defer(f.Name, late);
        else (_checks ??= []).Add(now);
    }

    private void Later(TableDef t, ForeignDef f, List<SqlValue[]> rows)
    {
        if (f.Deferrable && c.Session.IsDeferred(f.Name, f.Deferred)) Defer(c.Session, t, f, rows);
        else (_checks ??= []).Add(() => CheckTargets(t, f, rows));

        // Apart, so that the usual way does not pay for it
        static void Defer(Session session, TableDef t, ForeignDef f, List<SqlValue[]> rows) => session.Defer(f.Name, w => w.CheckTargets(t, f, w.Still(t, rows)));
    }

    private void Keys(TableDef t, List<SqlValue[]> rows)
    {
        for (var i = 0; i < t.Indexes.Length; i++)
        {
            if (t.Indexes[i] is not { Unique: true, Deferrable: true } index) continue;
            var at = i;
            if (c.Session.IsDeferred(index.Name, index.Deferred)) c.Session.Defer(index.Name, w => w.CheckAlone(t, at, w.Still(t, rows)));
            else (_checks ??= []).Add(() => CheckAlone(t, at, Still(t, rows)));
        }
    }

    private void CheckAlone(TableDef t, int index, List<SqlValue[]> rows)
    {
        if (rows.Count > 0) foreach (var row in rows) c.Root.Table(t.Id).CheckAlone(index, row);
    }

    /// <summary>Whether all that a row refers to is there.</summary>
    public bool HasTargets(TableDef t, SqlValue[] row) => _free || Array.TrueForAll(t.Foreign, f => f.Disabled || Pick(row, f.Columns) is var key && (Array.Exists(key, v => v.IsNull) || f.Target == t.Id && RowComparer.Whole.Equals(key, Pick(row, f.TargetColumns)) || HasKey(c.Root.CatalogOf(f.Target).Table(f.Target), f, key)));
    /// <summary>Whether a foreign key keeps a row from being deleted.</summary>
    public bool IsReferred(TableDef t, SqlValue[] row) => !_free && c.Root.CatalogOf(t.Id).ReferencesTo(t.Id).Exists(r => !r.Key.Disabled && r.Key.OnDelete is RefAction.NoAction or RefAction.Restrict && Children(r.Table, r.Key, [Pick(row, r.Key.TargetColumns)]).Count > 0);

    // Rows as they are now, without those that are gone
    private List<SqlValue[]> Still(TableDef t, List<SqlValue[]> rows)
    {
        var found = new List<SqlValue[]>();
        if (!c.Root.Catalog.Tables.Any(x => x.Id == t.Id) && t.Id >= 0) return found;
        var data = c.Root.Table(t.Id);
        foreach (var row in rows) if (data.Rows.TryGet(row[^1].Bits, out var now)) found.Add(now);
        return found;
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
        foreach (var (child, f) in c.Root.CatalogOf(t.Id).ReferencesTo(t.Id)) if (!f.Disabled && !_free) After(() => Follow(t, child, f, rows.ConvertAll(r => (r, (SqlValue[]?)null)), f.OnDelete));
    }

    public void Update(TableDef t, List<(SqlValue[] Old, SqlValue[] New)> changes)
    {
        if (changes.Count == 0) return;
        var data = c.Root.TableForWrite(t.Id);
        // PostgreSQL looks at each row by itself, so that id = id + 1 can fail
        if ((c.Session.Dialect.Postgres || c.Session.Dialect.MySql) && changes.Count > 1 && Array.Exists(t.Indexes, i => i.Unique && changes.Exists(p => Differs(p.Old, p.New, i.Columns)))) foreach (var one in changes) data.Update([one]);
        else data.Update(changes);
        if (c.Root.Log != null)
        {
            foreach (var (old, row) in changes) if (old[^1].Bits != row[^1].Bits) Log(t, old, true);
            foreach (var (_, row) in changes) Log(t, row, false);
        }
        foreach (var f in t.Foreign)
        {
            if (f.Disabled || _free) continue;
            var moved = changes.Where(p => Differs(p.Old, p.New, f.Columns)).Select(p => p.New).ToList();
            if (moved.Count > 0) Later(t, f, moved);
        }
        if (Array.Exists(t.Indexes, i => i.Deferrable)) Keys(t, changes.ConvertAll(p => p.New));
        foreach (var (child, f) in c.Root.CatalogOf(t.Id).ReferencesTo(t.Id))
        {
            if (f.Disabled || _free) continue;
            var moved = changes.Where(p => Differs(p.Old, p.New, f.TargetColumns)).Select(p => (p.Old, (SqlValue[]?)p.New)).ToList();
            if (moved.Count > 0) After(() => Follow(t, child, f, moved, f.OnUpdate));
        }
    }

    private void After(Action follow) { if (Waits) (_follow ??= []).Add(follow); else follow(); }

    /// <summary>Runs the checks that wait for the end of the statement.</summary>
    public void Finish()
    {
        // These lists can grow while they are worked through
        for (var i = 0; i < _follow?.Count; i++) _follow[i]();
        _follow?.Clear();
        if (c.Late != null) c.Late.AddRange([.. _checks ?? [], .. _events ?? []]);
        else
        {
            for (var i = 0; i < _checks?.Count; i++) _checks[i]();
            for (var i = 0; i < _events?.Count; i++) _events[i]();
        }
        _checks?.Clear();
        _events?.Clear();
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
                Later(f, () => Refuse(keys.Keys.Where(k => !HasKey(parent, f, k)).ToList()), w => w.RefuseLost(parent, child, f, keys.Keys.Where(k => !w.HasKey(parent, f, k)).ToList()));
                return;
            case RefAction.Restrict:
                Refuse([.. keys.Keys]);
                return;
        }
        // In MySQL, what foreign keys do fires nothing
        var fires = Firing.Has(c, child) && !child.Dialect.MySql;
        if (fires && gone.Count > 1)
        {
            // Each row is a statement of its own then
            foreach (var one in gone) Follow(parent, child, f, [one], action);
            return;
        }
        var rows = Children(child, f, keys.Keys);
        if (rows.Count == 0 && !fires) return;
        if (action == RefAction.Cascade && gone[0].New == null)
        {
            if (!fires) { Delete(child, rows); return; }
            var deletes = new Firing(c, this, child, TriggerEvent.Delete);
            foreach (var row in rows) deletes.Delete(row);
            deletes.End();
            return;
        }
        var data = c.Root.Table(child.Id);
        var rules = data.Def.Rules(c.Root);
        var rc = rules.Begin(c);
        if (fires)
        {
            var updates = new Firing(c, this, child, TriggerEvent.Update, f.Columns);
            foreach (var row in rows) updates.Update(row, Changed(row), r => rules.Finish(rc, child, r));
            updates.End();
            return;
        }
        Update(child, rows.ConvertAll(old =>
        {
            var row = Changed(old);
            rules.Finish(rc, child, row);
            return (old, row);
        }));

        SqlValue[] Changed(SqlValue[] old)
        {
            var row = (SqlValue[])old.Clone();
            var key = action == RefAction.Cascade ? keys[Pick(old, f.Columns)]! : null;
            for (var i = 0; i < f.Columns.Length; i++) row[f.Columns[i]] = key?[i] ?? (action == RefAction.SetNull ? SqlValue.Null : TableRules.Default(rc, data, f.Columns[i]));
            return row;
        }

        void Refuse(List<SqlValue[]> lost) => RefuseLost(parent, child, f, lost);
    }

    private void RefuseLost(TableDef parent, TableDef child, ForeignDef f, List<SqlValue[]> lost)
    {
        if (lost.Count > 0 && Children(child, f, lost) is { Count: > 0 } still && parent.Dialect.Duck)
            throw Err.Make("23503", $"Constraint Error: Violates foreign key constraint because key \"{KeyDuck(parent, f.TargetColumns, Pick(still[0], f.Columns))}\" is still referenced by a foreign key in a different table. If this is an unexpected constraint violation, please refer to our foreign key limitations in the documentation").For(child, f.Name);
        if (lost.Count > 0 && Children(child, f, lost) is { Count: > 0 } left)
            throw Err.Make("23503", $"Rows of table \"{child.Name}\" still refer to ({string.Join(", ", Pick(left[0], f.Columns))}) in table \"{parent.Name}\" (foreign key \"{f.Name}\").").For(child, f.Name);
    }

    // x: 1, y: 2
    private static string KeyDuck(TableDef t, int[] columns, SqlValue[] key) => string.Join(", ", columns.Select((i, k) => $"{t.Columns[i].Name}: {DuckDbText.Write(key[k], t.Columns[i].Type, null)}"));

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
        var parent = c.Root.CatalogOf(f.Target).Table(f.Target);
        SqlValue[]? last = null;
        foreach (var row in rows)
        {
            var key = Pick(row, f.Columns);
            if (Array.Exists(key, v => v.IsNull) || last != null && RowComparer.Whole.Equals(last, key)) continue;
            if (!HasKey(parent, f, key) && t.Dialect.Duck)
                throw Err.Make("23503", $"Constraint Error: Violates foreign key constraint because key \"{KeyDuck(parent, f.TargetColumns, key)}\" does not exist in the referenced table").For(t, f.Name);
            if (!HasKey(parent, f, key))
                throw Err.Make("23503", $"Table \"{parent.Name}\" has no row ({string.Join(", ", key)}) that \"{t.Name}\" refers to (foreign key \"{f.Name}\").").For(t, f.Name);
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
internal sealed class ChangeResult(int count, List<SqlValue[]>? old, List<SqlValue[]>? made)
{
    public int Count => count;
    public List<SqlValue[]> Old => old ??= Pairs.ConvertAll(p => p.Old);
    public List<SqlValue[]> New => made ??= Pairs.ConvertAll(p => p.New);
    /// <summary>Both, to be taken apart when somebody asks.</summary>
    public List<(SqlValue[] Old, SqlValue[] New)> Pairs { private get; init; } = [];
    /// <summary>What OUTPUT shows.</summary>
    public List<SqlValue[]> Shown { get; init; } = Nothing;
    private static readonly List<SqlValue[]> Nothing = [];
}

internal abstract class ChangePlan(TableDef table)
{
    public TableDef Table => table;
    public virtual IEnumerable<TableDef> Changed => [table];
    public abstract ChangeResult Execute(Ctx c);
    public abstract Op? Source { get; }
    public abstract string Label { get; }
    public OutputPlan? Output { get; init; }
    protected static readonly List<SqlValue[]> None = [];

    /// <summary>Whether writing a row has no consequences but the row, so that it cannot fail halfway.</summary>
    protected bool IsAlone(Ctx c) => c is { InPlace: true, Before: null, Late: null } && _alone;
    private readonly bool _alone = table.Id >= 0 && table.Foreign.Length == 0 && !Array.Exists(table.Indexes, i => i.Deferrable);
}

/// <summary>What to store in a column: a value, or with none its default.</summary>
internal sealed record Assign(int Column, X? Value);

internal sealed class InsertPlan(TableDef table, Op source, int slot, int[] columns, bool overrideUser) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Insert into {Table.Name}";
    public int Slot => slot;
    public int[] Columns => columns;
    /// <summary>OVERRIDING SYSTEM VALUE.</summary>
    public bool System { get; init; }

    public override ChangeResult Execute(Ctx c)
    {
        var dialect = c.Root.Catalog.Dialect;
        var identity = dialect.RemembersNumbers ? Table.IdentityColumn : -1;
        if (dialect.TSql && identity >= 0 && !System) CheckIdentity(c, Array.IndexOf(columns, identity) >= 0);
        var output = Output?.Begin(c);
        if (Firing.Has(c, Table)) return Fire(c, output);
        // Everything is read before anything is written
        var rows = new List<SqlValue[]>();
        var maker = new RowMaker(c, Table);
        foreach (var _ in source.Run(c))
        {
            rows.Add(maker.Make(columns, c.Rows[slot]!, overrideUser));
            output?.Add(rows.Count - 1, null, rows[^1], "INSERT");
        }
        if (rows.Count == 1 && output == null && IsAlone(c)) c.Root.Continue();
        var w = new Writer(c);
        w.Insert(Table, rows);
        w.Finish();
        if (maker.First is { } first) c.Session.LastInsertId = first;
        var shown = output?.Finish() ?? None;
        // A query as the source, or several rows, leave it as it was
        if (identity >= 0 && (dialect.TSql ? rows.Count > 0 : rows.Count == 1 && source is ValuesOp or OneRowInto)) c.Session.ScopeIdentity = c.Session.LastIdentity = rows[^1][identity].Bits;
        return new ChangeResult(rows.Count, None, rows) { Shown = shown };
    }

    private ChangeResult Fire(Ctx c, OutputPlan.Running? output)
    {
        c.Before ??= c.Root.Freeze();
        var w = new Writer(c);
        var maker = new RowMaker(c, Table) { Fires = true };
        var fire = new Firing(c, w, Table, TriggerEvent.Insert, null, source is ValuesOp { Count: 1 } or OneRowInto);
        var rows = new List<SqlValue[]>();
        foreach (var _ in source.Run(c))
        {
            if (fire.Insert(maker, columns, c.Rows[slot]!, overrideUser) is not { } row) continue;
            output?.Add(rows.Count, null, row, "INSERT");
            rows.Add(row);
        }
        fire.End();
        w.Finish();
        if (maker.First is { } first) c.Session.LastInsertId = first;
        return new ChangeResult(rows.Count, None, rows) { Shown = output?.Finish() ?? None };
    }

    private void CheckIdentity(Ctx c, bool given)
    {
        var column = Table.Columns[Table.IdentityColumn];
        if (!column.Identity!.Always) return;
        var allowed = c.Session.IdentityInsert == Table.Id;
        if (given && !allowed) throw Err.Make("428C9", $"Column {column.Name} of table {Table.Name} is an identity column. SET IDENTITY_INSERT {Table.Name} ON lets a value be given.");
        if (!given && allowed) throw Err.Make("428C9", $"Column {column.Name} of table {Table.Name} needs a value while IDENTITY_INSERT is ON.");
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
        _versioned = _rules.Versioned;
        _mysql = table.Dialect.MySql;
        _c = _rules.Begin(c);
        _data = c.Root.Table(table.Id);
    }

    // Rises with every row that is written, and also from one start of the program to the next
    private static long _version;
    private static SqlValue NextVersion()
    {
        long last, next;
        do { last = Interlocked.Read(ref _version); next = Math.Max(last + 1, DateTime.UtcNow.Ticks); } while (Interlocked.CompareExchange(ref _version, next, last) != last);
        var bytes = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes, next);
        return SqlValue.Bytes(bytes);
    }

    private readonly int _versioned;
    private readonly bool _mysql;
    /// <summary>The first number that was taken, which LAST_INSERT_ID() of MySQL gives.</summary>
    public long? First { get; private set; }
    /// <summary>The number that the last row took.</summary>
    public long? Last { get; private set; }

    /// <summary>Whether triggers can give values to columns that have no default.</summary>
    public bool Fires { get; init; }
    private List<int>? _open;
    /// <summary>After the triggers, the columns that still lack a value are an error.</summary>
    public void Complete(SqlValue[] row)
    {
        if (_open == null) return;
        foreach (var k in _open) if (row[k].IsNull) row[k] = TableRules.Default(_c, _data, k);
        _open.Clear();
    }

    /// <summary>For a row whose number a trigger has set.</summary>
    public void Renumbered(SqlValue[] row)
    {
        if (First == Last) First = null;
        Last = null;
        _data.Identity!.Pass(SequenceState.Whole(row[_table.IdentityColumn]), 1);
    }

    public SqlValue[] Make(int[] columns, SqlValue[] values, bool overrideUser)
    {
        var row = Draft(columns, values, overrideUser);
        _rules.Finish(_c, _table, row);
        return row;
    }

    public void Finish(SqlValue[] row) => _rules.Finish(_c, _table, row);

    /// <summary>A new row with its defaults, before anything is checked.</summary>
    public SqlValue[] Draft(int[] columns, SqlValue[] values, bool overrideUser)
    {
        var row = new SqlValue[_table.Columns.Length + 1];
        Span<bool> given = stackalloc bool[_table.Columns.Length];
        for (var i = 0; i < columns.Length; i++)
        {
            var k = columns[i];
            var column = _table.Columns[k];
            if (column.Identity != null && overrideUser || column.Generated != null) continue;
            // Here, NULL and 0 ask for the next number
            if (column.Stored && _table.Dialect.Oracle && values[i].IsNull) continue;
            if (column.Identity != null && _mysql && (values[i].IsNull || values[i].AsDouble == 0 && !_c.Session.KeepsZero)) continue;
            row[k] = _rules.Stored(values[i], column, _c);
            given[k] = true;
            if (column.Identity is { } identity && !row[k].IsNull && !_c.Root.Catalog.Dialect.IdentityStays) _data.Identity!.Pass(SequenceState.Whole(row[k]), identity.Increment);
        }
        var numbered = -1;
        for (var k = 0; k < given.Length; k++)
        {
            if (given[k]) continue;
            // A row that lacks a value takes no number
            if (_mysql && _table.Columns[k].Identity != null) { numbered = k; continue; }
            if (_mysql && Fires && _table.Columns[k] is { Default: null, Nullable: false, Generated: null }) { (_open ??= []).Add(k); continue; }
            row[k] = TableRules.Default(_c, _data, k);
        }
        if (numbered >= 0)
        {
            row[numbered] = TableRules.Default(_c, _data, numbered);
            Last = SequenceState.Whole(row[numbered]);
            First ??= Last;
        }
        else Last = null;
        if (_versioned >= 0) row[_versioned] = NextVersion();
        return row;
    }

    public SqlValue[] Change(SqlValue[] old, Assign[] set, Ctx c, int slot = -1)
    {
        var row = Revised(old, set, c, slot);
        _rules.Finish(_c, _table, row);
        return row;
    }

    /// <summary>The changed row, before anything is checked. In MySQL, a value sees those that were set before it, in the slot of the row.</summary>
    public SqlValue[] Revised(SqlValue[] old, Assign[] set, Ctx c, int slot = -1)
    {
        var row = (SqlValue[])old.Clone();
        if (_mysql && slot >= 0) c.Rows[slot] = row;
        foreach (var (k, value) in set)
        {
            var column = _table.Columns[k];
            if (column.Generated != null) continue;
            row[k] = value == null ? TableRules.Default(_c, _data, k) : _rules.Stored(value.Eval(c), column, _c);
        }
        if (_mysql && slot >= 0) c.Rows[slot] = old;
        if (_mysql) _rules.Touch(_c, old, row, set);
        if (_versioned >= 0) row[_versioned] = NextVersion();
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
            changes.Add((old, maker.Change(old, set, c, slot)));
        }
        if (changes.Count == 1 && IsAlone(c) && c.Root.Table(Table.Id).KeepsKeys(changes[0].Old, changes[0].New)) c.Root.Continue();
        var w = new Writer(c);
        w.Update(Table, changes);
        w.Finish();
        return new ChangeResult(changes.Count, null, null) { Pairs = changes };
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

internal sealed record MergeAction(bool Matched, X? Condition, Assign[]? Set, int[]? Columns, X[]? Values)
{
    /// <summary>For rows of the target that no source row matches.</summary>
    public bool BySource { get; init; }
    public bool Nothing { get; init; }
    /// <summary>Which of the rows just changed go.</summary>
    public X? Gone { get; init; }
    /// <summary>ERROR of DuckDB.</summary>
    public bool Fails { get; init; }
    public X? Message { get; init; }
    public string Error(Ctx c) => $"Constraint Error: Merge error condition WHEN {(BySource ? "NOT MATCHED BY SOURCE" : Matched ? "MATCHED" : "NOT MATCHED")}{(Message == null ? "" : ": " + Message.Eval(c).AsString)}";
}

internal sealed class MergePlan(TableDef table, Op source, int slot, MergeAction[] actions, int[] sources) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"Merge into {Table.Name}";

    // Whether the condition of DELETE WHERE holds for the changed row
    private bool Goes(Ctx c, X gone, SqlValue[] old, SqlValue[] now)
    {
        c.Rows[slot] = now;
        try { return gone.Eval(c).IsTrue; }
        finally { c.Rows[slot] = old; }
    }

    // One change after the other, with triggers
    private ChangeResult Fire(Ctx c)
    {
        c.Before ??= c.Root.Freeze();
        var w = new Writer(c);
        var maker = new RowMaker(c, Table);
        var output = Output?.Begin(c);
        var insert = Array.Exists(actions, a => a.Columns != null) ? new Firing(c, w, Table, TriggerEvent.Insert) : null;
        var update = Array.Exists(actions, a => a.Set != null) ? new Firing(c, w, Table, TriggerEvent.Update, actions.Where(a => a.Set != null).SelectMany(a => a.Set!).Select(s => s.Column)) : null;
        var delete = Array.Exists(actions, a => a is { Matched: true, Set: null, Nothing: false } or { Gone: not null }) ? new Firing(c, w, Table, TriggerEvent.Delete) : null;
        var (old, made, touched, matched) = (new List<SqlValue[]>(), new List<SqlValue[]>(), new HashSet<long>(), new HashSet<long>());
        var count = 0;
        foreach (var _ in source.Run(c))
        {
            if (c.Rows[slot] is { } row) matched.Add(row[^1].Bits);
            Act(c.Rows[slot], false);
        }
        if (Array.Exists(actions, a => a.BySource))
        {
            foreach (var s in sources) c.Rows[s] = null;
            var cursor = c.Seen.Table(Table.Id).Rows.First();
            while (cursor.Next())
            {
                c.Tick();
                if (!matched.Contains(cursor.Value[^1].Bits)) Act(c.Rows[slot] = cursor.Value, true);
            }
        }
        delete?.End();
        update?.End();
        insert?.End();
        w.Finish();
        return new ChangeResult(count, old, made) { Shown = output?.Finish() ?? None };

        void Act(SqlValue[]? was, bool bySource)
        {
            foreach (var a in actions)
            {
                if (a.BySource != bySource || a.Matched != (was != null) || a.Condition != null && !a.Condition.Eval(c).IsTrue) continue;
                if (a.Nothing) break;
                if (a.Fails) throw Err.Make("P0001", a.Error(c));
                if (was != null && !touched.Add(was[^1].Bits)) throw Err.Make("21000", $"MERGE would change a row of \"{Table.Name}\" twice.");
                SqlValue[]? now = null;
                if (was == null) { if ((now = insert!.Insert(maker, a.Columns!, Array.ConvertAll(a.Values!, x => x.Eval(c)), false)) == null) break; }
                else if (a.Set != null) { if ((now = update!.Update(maker, was, a.Set, c)) == null) break; }
                else if (!delete!.Delete(was)) break;
                if (was != null) old.Add(was);
                if (a.Gone != null && Goes(c, a.Gone, was!, now!)) { delete!.Delete(now!); now = null; }
                if (now != null) made.Add(now);
                output?.Add(count, was, now, was == null ? "INSERT" : now == null ? "DELETE" : "UPDATE");
                count++;
                break;
            }
        }
    }

    public override ChangeResult Execute(Ctx c)
    {
        if (Firing.Has(c, Table)) return Fire(c);
        var (deletes, inserts) = (new List<SqlValue[]>(), new List<SqlValue[]>());
        var updates = new List<(SqlValue[] Old, SqlValue[] New)>();
        var touched = new HashSet<long>();
        var matched = Array.Exists(actions, a => a.BySource) ? new HashSet<long>() : null;
        var (output, count, repeated) = (Output?.Begin(c), 0, 0);
        var maker = new RowMaker(c, Table);
        foreach (var _ in source.Run(c))
        {
            if (c.Rows[slot] is { } row) matched?.Add(row[^1].Bits);
            Act(c.Rows[slot], false);
        }
        if (matched != null)
        {
            foreach (var s in sources) c.Rows[s] = null;
            var cursor = c.Root.Table(Table.Id).Rows.First();
            while (cursor.Next())
            {
                c.Tick();
                if (matched.Contains(cursor.Value[^1].Bits)) continue;
                c.Rows[slot] = cursor.Value;
                Act(cursor.Value, true);
            }
        }

        void Act(SqlValue[]? old, bool bySource)
        {
            foreach (var a in actions)
            {
                if (a.BySource != bySource || a.Matched != (old != null) || a.Condition != null && !a.Condition.Eval(c).IsTrue) continue;
                if (a.Nothing) break;
                if (a.Fails) throw Err.Make("P0001", a.Error(c));
                // DuckDB changes a row as often as it matches, and deletes it once
                if (old != null && !touched.Add(old[^1].Bits))
                {
                    if (!c.Session.Dialect.Duck) throw Err.Make("21000", $"MERGE would change a row of \"{Table.Name}\" twice.");
                    var at = updates.FindIndex(u => u.Old[^1].Bits == old[^1].Bits);
                    if (at < 0) break;
                    repeated++;
                    if (a.Set != null) { updates[at] = (old, maker.Change(old, a.Set, c)); output?.Add(count++, old, updates[at].New, "UPDATE"); break; }
                    updates.RemoveAt(at);
                    deletes.Add(old);
                    output?.Add(count++, old, null, "DELETE");
                    break;
                }
                SqlValue[]? made = null;
                if (old == null) inserts.Add(made = maker.Make(a.Columns!, Array.ConvertAll(a.Values!, x => x.Eval(c)), false));
                else if (a.Set != null)
                {
                    made = maker.Change(old, a.Set, c);
                    if (a.Gone != null && Goes(c, a.Gone, old, made)) { deletes.Add(old); made = null; }
                    else updates.Add((old, made));
                }
                else deletes.Add(old);
                output?.Add(count++, old, made, old == null ? "INSERT" : made == null ? "DELETE" : "UPDATE");
                break;
            }
        }
        var w = new Writer(c);
        w.Delete(Table, deletes);
        w.Update(Table, updates);
        w.Insert(Table, inserts);
        w.Finish();
        return new ChangeResult(deletes.Count + updates.Count + inserts.Count + repeated, [.. deletes, .. updates.Select(p => p.Old)], [.. updates.Select(p => p.New), .. inserts]) { Shown = output?.Finish() ?? None };
    }
}

/// <summary>INSERT ALL and INSERT FIRST of Oracle: each row of a query goes into any number of tables.</summary>
internal sealed class InsertAllPlan(Op source, List<InsertAllPlan.Branch> branches, bool first) : ChangePlan(branches[0].Into[0].Table)
{
    public sealed record Branch(X? When, bool Else, List<(TableDef Table, int[] Columns, X[] Values, int Slot)> Into);

    public override Op Source => source;
    public override string Label => "Insert into several tables";
    public override IEnumerable<TableDef> Changed => branches.SelectMany(b => b.Into).Select(i => i.Table).DistinctBy(t => t.Id);

    public override ChangeResult Execute(Ctx c)
    {
        var rows = branches.ConvertAll(b => b.Into.ConvertAll(_ => new List<SqlValue[]>()));
        foreach (var _ in source.Run(c))
        {
            var taken = false;
            for (var i = 0; i < branches.Count; i++)
            {
                if (branches[i].Else ? taken : branches[i].When is { } when && !when.Eval(c).IsTrue) continue;
                taken = true;
                for (var k = 0; k < branches[i].Into.Count; k++) rows[i][k].Add(Array.ConvertAll(branches[i].Into[k].Values, x => x.Eval(c)));
                if (first) break;
            }
        }
        var count = 0;
        for (var i = 0; i < branches.Count; i++)
            for (var k = 0; k < branches[i].Into.Count; k++)
            {
                var (table, columns, _, slot) = branches[i].Into[k];
                if (rows[i][k].Count > 0) count += new InsertPlan(table, new RowsOf_(slot, rows[i][k]), slot, columns, false).Execute(c).Count;
            }
        return new ChangeResult(count, None, None);
    }

    private sealed class RowsOf_ : Op
    {
        private readonly List<SqlValue[]> _rows;
        private readonly int _slot;
        public RowsOf_(int slot, List<SqlValue[]> rows) { (_slot, _rows) = (slot, rows); Out = [slot]; Fills(slot); }
        public override IEnumerable<bool> Run(Ctx c) { foreach (var row in _rows) { c.Rows[_slot] = row; yield return true; } }
        protected override string Label => "Rows";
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

/// <summary>UPDATE and DELETE of SQL Server, which can join the table with others and change what a view or a query of WITH shows.</summary>
internal sealed class RowsPlan(TableDef table, Op source, int slot, bool byId, Assign[]? set) : ChangePlan(table)
{
    public override Op Source => source;
    public override string Label => $"{(set == null ? "Delete from" : "Update")} {Table.Name}";

    // Each row is changed at once, because triggers see it
    private ChangeResult Fire(Ctx c)
    {
        c.Before ??= c.Root.Freeze();
        var (old, made, known) = (new List<SqlValue[]>(), new List<SqlValue[]>(), new HashSet<long>());
        var w = new Writer(c);
        var maker = new RowMaker(c, Table);
        var output = Output?.Begin(c);
        var fire = new Firing(c, w, Table, set == null ? TriggerEvent.Delete : TriggerEvent.Update, set?.Select(a => a.Column));
        var data = c.Seen.Table(Table.Id);
        foreach (var _ in source.Run(c))
        {
            var row = c.Rows[slot];
            if (row == null || row[^1].IsNull || byId && !data.Rows.TryGet(row[^1].Bits, out row) || !known.Add(row[^1].Bits)) continue;
            SqlValue[]? changed = null;
            if (set == null ? !fire.Delete(row) : (changed = fire.Update(maker, row, set, c)) == null) continue;
            output?.Add(old.Count, row, changed, set == null ? "DELETE" : "UPDATE");
            old.Add(row);
            if (changed != null) made.Add(changed);
        }
        fire.End();
        w.Finish();
        return new ChangeResult(old.Count, old, made) { Shown = output?.Finish() ?? None };
    }

    public override ChangeResult Execute(Ctx c)
    {
        if (Firing.Has(c, Table)) return Fire(c);
        var (old, made) = (new List<SqlValue[]>(), new List<SqlValue[]>());
        var known = new Dictionary<long, int>();
        var dialect = c.Session.Dialect;
        var maker = new RowMaker(c, Table);
        var output = Output?.Begin(c);
        var data = c.Root.Table(Table.Id);
        // DuckDB counts and shows every match
        var matches = 0;
        foreach (var _ in source.Run(c))
        {
            var row = c.Rows[slot];
            if (row == null || row[^1].IsNull || byId && !data.Rows.TryGet(row[^1].Bits, out row)) continue;
            // A row that the join gives several times is changed once, as the last of them says
            var again = known.TryGetValue(row[^1].Bits, out var at);
            if (again && dialect.Oracle) throw Err.Make("21000", "The operation attempted to update the same row twice.").As(30926);
            // In PostgreSQL, the first
            if (again && (set == null || dialect.Postgres)) continue;
            // Another change of the same statement was first
            if (c.Before != null && !(c.Root.Table(Table.Id).Rows.TryGet(row[^1].Bits, out var now) && ReferenceEquals(now, row)))
            {
                if (c.Late != null) continue;
                throw Err.Make("27000", $"A row of \"{Table.Name}\" was changed by a function of the statement that wants to change it.");
            }
            if (!again) { known[row[^1].Bits] = at = old.Count; old.Add(row); }
            SqlValue[]? changed = null;
            if (set != null)
            {
                changed = maker.Change(row, set, c);
                if (again) made[at] = changed;
                else made.Add(changed);
            }
            output?.Add(dialect.Duck ? matches : at, row, changed, set == null ? "DELETE" : "UPDATE");
            matches++;
        }
        var w = new Writer(c);
        if (set == null) w.Delete(Table, old);
        else w.Update(Table, [.. old.Zip(made)]);
        w.Finish();
        return new ChangeResult(dialect.Duck ? matches : old.Count, old, made) { Shown = output?.Finish() ?? None };
    }
}

/// <summary>OUTPUT: what to show of the rows that change, or to write into another table.</summary>
internal sealed class OutputPlan(int inserted, int deleted, int action, X[]? shown, Col[] cols, X[]? kept, TableDef? into, int[] columns)
{
    public Col[] Cols => cols;
    /// <summary>The slot for the new row or, if there is none, the old one.</summary>
    public int Current { get; init; } = -1;
    public static SqlValue[] Through(Ctx c, List<(int Slot, X[] Items)> view, SqlValue[] row)
    {
        foreach (var (slot, items) in view)
        {
            c.Rows[slot] = row;
            row = Array.ConvertAll(items, x => x.Eval(c));
        }
        return row;
    }

    /// <summary>How the rows of a table become those of the view through which they are written.</summary>
    public List<(int Slot, X[] Items)>? View { get; init; }
    public Running Begin(Ctx c) => new(this, c);

    public sealed class Running(OutputPlan plan, Ctx c)
    {
        private readonly List<SqlValue[]> _shown = [], _kept = [];
        private readonly int _inserted = plan.Inserted;

        /// <summary>Sets the row of a change, while the rows it comes from are still in their slots.</summary>
        public void Add(int at, SqlValue[]? old, SqlValue[]? made, string what)
        {
            if (plan.View != null) (made, old) = (Seen(made), Seen(old));
            (c.Rows[_inserted], c.Rows[plan.Deleted]) = (made, old);
            if (plan.Current >= 0) c.Rows[plan.Current] = made ?? old;
            c.Rows[plan.Action] = [c.Session.Dialect.String(what)];
            Put(_shown, plan.Shown);
            Put(_kept, plan.Kept);

            void Put(List<SqlValue[]> rows, X[]? items)
            {
                if (items == null) return;
                var row = Array.ConvertAll(items, x => x.Eval(c));
                if (at < rows.Count) rows[at] = row;
                else rows.Add(row);
            }
        }

        private SqlValue[]? Seen(SqlValue[]? row) => row == null ? null : Through(c, plan.View!, row);

        public List<SqlValue[]> Finish()
        {
            if (plan.Into == null) return _shown;
            var maker = new RowMaker(c, plan.Into);
            var w = new Writer(c);
            w.Insert(plan.Into, _kept.ConvertAll(r => maker.Make(plan.Columns, r, false)));
            w.Finish();
            return _shown;
        }
    }

    private int Inserted => inserted;
    private int Deleted => deleted;
    private int Action => action;
    private X[]? Shown => shown;
    private X[]? Kept => kept;
    private TableDef? Into => into;
    private int[] Columns => columns;
}

/// <summary>Makes a change, and gives the rows of its OUTPUT.</summary>
internal sealed class OutputScan : Op
{
    private readonly int _slot;
    private readonly ChangePlan _change;

    public OutputScan(int slot, ChangePlan change)
    {
        (_slot, _change) = (slot, change);
        Out = [slot];
        if (change.Source != null) Has(change.Source);
        Fills(slot);
        ChangesData();
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var row in _change.Execute(c).Shown)
        {
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label => $"Output of: {_change.Label} #{_slot}";
}
