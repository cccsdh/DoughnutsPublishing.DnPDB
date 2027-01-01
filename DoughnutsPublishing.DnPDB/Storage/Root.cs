namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// The rows and indexes of a table in one version of the database. A row has one value more than the table has columns: its row id.
/// Index keys are the indexed values followed by the row id.
/// </summary>
internal sealed class TableData
{
    private readonly object _token;
    public readonly TableDef Def;
    public readonly CowTree<long, SqlValue[], LongComparer> Rows;
    /// <summary>One for each index of the definition; null where the row id serves.</summary>
    public readonly CowTree<SqlValue[], long, KeyComparer>?[] Indexes;
    public readonly SequenceState? Identity;
    public long NextRowId;

    public TableData(TableDef def, object token, SequenceState? identity)
    {
        _token = token;
        Def = def;
        Identity = identity;
        Rows = new(token);
        Indexes = new CowTree<SqlValue[], long, KeyComparer>?[def.Indexes.Length];
        for (var i = 0; i < Indexes.Length; i++)
            if (!(def.Indexes[i].Primary && def.RowIdColumn >= 0)) Indexes[i] = new(token);
    }

    private TableData(TableData other, object token, TableDef def, SequenceState? identity)
    {
        _token = token;
        Def = def;
        Identity = identity;
        NextRowId = other.NextRowId;
        Rows = other.Rows.Fork(token);
        Indexes = Array.ConvertAll(other.Indexes, i => i?.Fork(token));
    }

    public bool Owned(object token) => _token == token;
    public TableData Fork(object token) => new(this, token, Def, Identity);
    /// <summary>The same rows under a definition that changes nothing about how they are stored.</summary>
    public TableData Redefine(TableDef def, object token, SequenceState? identity) => new(this, token, def, identity);

    private static SqlValue[] KeyOf(IndexDef index, SqlValue[] row)
    {
        var key = new SqlValue[index.Columns.Length + 1];
        for (var i = 0; i < index.Columns.Length; i++) key[i] = row[index.Columns[i]];
        key[^1] = row[^1];
        return key;
    }

    /// <summary>Adds a row, checking unique constraints. Sets the row id in the last value.</summary>
    public void Insert(SqlValue[] row)
    {
        long id;
        if (Def.RowIdColumn >= 0)
        {
            id = row[Def.RowIdColumn].Bits;
            if (Rows.TryGet(id, out _)) throw Duplicate(Def.PrimaryKey!, row);
        }
        else id = row[^1].IsNull ? NextRowId : row[^1].Bits;
        var numbered = Def.RowIdColumn < 0 && row[^1].IsNull;
        row[^1] = SqlValue.Int(id);
        // Nothing changes before all is checked
        for (var i = 0; i < Indexes.Length; i++)
            if (Indexes[i] is { } tree && Def.Indexes[i] is { Unique: true, Deferrable: false } index && KeyOf(index, row) is var key && !Escapes(index, key)) CheckUnique(tree, i, key, row);
        if (numbered) NextRowId++;
        for (var i = 0; i < Indexes.Length; i++) Indexes[i]?.Set(KeyOf(Def.Indexes[i], row), id);
        Rows.Set(id, row);
    }

    /// <summary>A row that has the same key in one of the unique indexes given, or in any.</summary>
    public SqlValue[]? Conflict(SqlValue[] row, int[]? indexes)
    {
        for (var n = 0; n < (indexes?.Length ?? Indexes.Length); n++)
        {
            var i = indexes?[n] ?? n;
            var index = Def.Indexes[i];
            if (!index.Unique) continue;
            SqlValue[]? other;
            if (Indexes[i] is not { } tree)
            {
                if (Rows.TryGet(row[Def.RowIdColumn].Bits, out other)) return other;
                continue;
            }
            var key = KeyOf(index, row);
            var filter = index.Filter == null ? null : Def.Filter(i);
            if (Escapes(index, key) || filter != null && !filter(row)) continue;
            var c = tree.Seek(key[..^1]);
            while (c.Next() && StartsWith(c.Key, key, key.Length - 1))
                if (Rows.TryGet(c.Value, out other) && (filter == null || filter(other))) return other;
        }
        return null;
    }

    /// <summary>Whether a row other than that with the id has the same key in a unique index.</summary>
    public bool Taken(SqlValue[] row, long id)
    {
        for (var i = 0; i < Indexes.Length; i++)
        {
            if (!Def.Indexes[i].Unique) continue;
            if (Indexes[i] is not { } tree)
            {
                if (row[Def.RowIdColumn].Bits != id && Rows.TryGet(row[Def.RowIdColumn].Bits, out _)) return true;
                continue;
            }
            var key = KeyOf(Def.Indexes[i], row);
            if (Escapes(Def.Indexes[i], key)) continue;
            var c = tree.Seek(key[..^1]);
            while (c.Next() && StartsWith(c.Key, key, key.Length - 1)) if (c.Value != id) return true;
        }
        return false;
    }

    /// <summary>Whether another row has the same key; for constraints that are looked at later.</summary>
    public void CheckAlone(int i, SqlValue[] row)
    {
        var key = KeyOf(Def.Indexes[i], row);
        if (Escapes(Def.Indexes[i], key)) return;
        var c = Indexes[i]!.Seek(key[..^1]);
        var n = 0;
        while (c.Next() && StartsWith(c.Key, key, key.Length - 1)) if (++n > 1) throw Duplicate(Def.Indexes[i], row);
    }

    private void CheckUnique(CowTree<SqlValue[], long, KeyComparer> tree, int i, SqlValue[] key, SqlValue[] row)
    {
        var filter = Def.Indexes[i].Filter == null ? null : Def.Filter(i);
        if (filter != null && !filter(row)) return;
        var c = tree.Seek(key[..^1]);
        while (c.Next() && StartsWith(c.Key, key, key.Length - 1))
            if (filter == null || Rows.TryGet(c.Value, out var other) && filter(other)) throw Duplicate(Def.Indexes[i], row);
    }

    /// <summary>Whether a new version of a row leaves all indexes as they are.</summary>
    public bool KeepsKeys(SqlValue[] old, SqlValue[] row)
    {
        if (Def.RowIdColumn >= 0 && old[^1].Bits != row[Def.RowIdColumn].Bits) return false;
        foreach (var index in Def.Indexes)
        {
            if (index.Filter != null) return false;
            foreach (var c in index.Columns) if (!SqlValue.Same(old[c], row[c])) return false;
        }
        return true;
    }

    public void Delete(SqlValue[] row)
    {
        Rows.Remove(row[^1].Bits);
        for (var i = 0; i < Indexes.Length; i++) Indexes[i]?.Remove(KeyOf(Def.Indexes[i], row));
    }

    /// <summary>Replaces rows as one step, so that they may exchange unique values. Pairs keep their row id unless it is the key.</summary>
    public void Update(List<(SqlValue[] Old, SqlValue[] New)> changes)
    {
        var moved = Def.RowIdColumn >= 0 && changes.Exists(c => c.Old[^1].Bits != c.New[Def.RowIdColumn].Bits);
        // With a condition, a row can come under an index although its values stay
        if (moved || Array.Exists(Def.Indexes, i => i.Filter != null))
        {
            foreach (var (old, _) in changes) Delete(old);
            foreach (var (_, row) in changes) Insert(row);
            return;
        }
        for (var i = 0; i < Indexes.Length; i++)
        {
            if (Indexes[i] is not { } tree) continue;
            var index = Def.Indexes[i];
            List<SqlValue[]>? added = null;
            foreach (var (old, row) in changes)
            {
                if (Array.TrueForAll(index.Columns, c => SqlValue.Same(old[c], row[c]))) continue;
                tree.Remove(KeyOf(index, old));
                (added ??= []).Add(row);
            }
            if (added == null) continue;
            foreach (var row in added)
            {
                var key = KeyOf(index, row);
                if (index.Unique && !index.Deferrable && !Escapes(index, key)) CheckUnique(tree, i, key, row);
                tree.Set(key, row[^1].Bits);
            }
        }
        foreach (var (_, row) in changes) Rows.Set(row[^1].Bits, row);
    }

    // ---- Loading from a file: rows first, in any order and without checks, then the indexes

    public void Load(SqlValue[] row) => Rows.Set(row[^1].Bits, row);
    public void Unload(long id) => Rows.Remove(id);

    public void BuildIndexes()
    {
        var last = Rows.Last();
        NextRowId = Def.RowIdColumn < 0 && last.Previous() ? last.Key + 1 : 0;
        for (var i = 0; i < Indexes.Length; i++)
        {
            if (Indexes[i] is not { } tree) continue;
            // In order, which fills the nodes
            var keys = new List<SqlValue[]>(Rows.Count);
            var cursor = Rows.First();
            while (cursor.Next()) keys.Add(KeyOf(Def.Indexes[i], cursor.Value));
            keys.Sort((a, b) => default(KeyComparer).Compare(a, b));
            foreach (var key in keys) tree.Set(key, key[^1].Bits);
        }
    }

    /// <summary>Takes over a commit of another process: for each row id the new row, or null. All old rows go first, because rows may have exchanged unique values.</summary>
    public void Apply(Dictionary<long, SqlValue[]?> changes)
    {
        foreach (var id in changes.Keys)
            if (Rows.TryGet(id, out var old)) Delete(old);
        foreach (var (id, row) in changes)
        {
            if (row != null) Insert(row);
            if (Def.RowIdColumn < 0 && id >= NextRowId) NextRowId = id + 1;
        }
    }

    public void Clear()
    {
        Rows.Clear();
        foreach (var i in Indexes) i?.Clear();
    }

    // Whether NULL makes a key differ from all others. In Oracle and Firebird, only one that is NULL as a whole does.
    private bool Escapes(IndexDef index, SqlValue[] key) => index.NullsDistinct && HasNull(key) && !((Def.Dialect.Oracle || Def.Dialect.Firebird) && Array.Exists(key[..^1], v => !v.IsNull));

    private static bool HasNull(SqlValue[] key)
    {
        for (var i = 0; i < key.Length - 1; i++)
            if (key[i].IsNull) return true;
        return false;
    }

    public static bool StartsWith(SqlValue[] key, SqlValue[] prefix, int length)
    {
        for (var i = 0; i < length; i++)
            if (!SqlValue.Same(key[i], prefix[i])) return false;
        return true;
    }

    private DnpDbException Duplicate(IndexDef index, SqlValue[] row)
    {
        var values = string.Join(", ", index.Columns.Select(c => row[c].ToString() is { Length: > 60 } s ? s[..60] + "..." : row[c].ToString()));
        if (Def.Dialect.Duck)
        {
            var texts = index.Columns.Select(c => $"{(Def.Columns[c] is { Hidden: true, Generated: { } sql } ? DuckDbWriter.Write(Parser.ParseExpression(sql, Def.Dialect)) : Def.Columns[c].Name)}: {DuckDbText.Write(row[c], Def.Columns[c].Type, null)}");
            return Err.Make("23505", $"Constraint Error: Duplicate key \"{string.Join(", ", texts)}\" violates {(index.Primary ? "primary key" : "unique")} constraint.").For(Def, index.Name);
        }
        var what = index.Primary ? "primary key" : index.Constraint ? "unique constraint" : "unique index";
        if (Def.Dialect.Firebird)
        {
            var key = string.Join(", ", index.Columns.Select(c => $"\"{(Def.Columns[c].Hidden ? "<expression>" : Def.Columns[c].Name)}\" = {(row[c].IsNull ? "NULL" : row[c].Kind == Kind.String ? $"'{row[c]}'" : row[c].ToString())}"));
            return index.Constraint ? Err.Make("23505", $"violation of PRIMARY or UNIQUE KEY constraint \"{index.Name}\" on table \"{Def.Name}\". Problematic key value is ({key})").For(Def, index.Name)
                : Err.Make("23505", $"attempt to store duplicate value (visible to active transactions) in unique index \"{index.Name}\". Problematic key value is ({key})").For(Def, index.Name).As(335544349);
        }
        return Err.Make("23505", $"Duplicate value ({values}) for {what} \"{index.Name}\" of table \"{Def.Name}\".").For(Def, index.Name, Def.Dialect.Oracle ? string.Join(",", index.Columns.Select(c => Def.Columns[c].Name)) : null);
    }
}

/// <summary>One version of the whole database.</summary>
internal sealed class Root
{
    private object _token = new();
    private TableData?[] _tables;
    public Catalog Catalog { get; private set; }
    /// <summary>Row changes for the log file; null for a database in memory.</summary>
    public List<(int Table, SqlValue[] Row, bool Deleted)>? Log { get; }
    /// <summary>Whether a table was emptied without logging its rows.</summary>
    public bool Truncated;
    // ---- A version that nobody looks at can become the next one in place, which saves copying a path through every tree

    private const int Free = 0, Kept = 1, Gone = 2;
    private int _state;
    private Root? _before;

    /// <summary>Keeps this version as it is, for a reader or a savepoint. False if it has just become the next one.</summary>
    public bool Hold() => Volatile.Read(ref _state) == Kept || Interlocked.CompareExchange(ref _state, Kept, Free) != Gone;

    /// <summary>Says which version this one was made from, for <see cref="Continue"/>.</summary>
    public void Follow(Root? before) => _before = before;

    /// <summary>Goes on with the nodes of the version before, if nobody holds it. Only for a change that either fails before it writes anything or not at all.</summary>
    public void Continue()
    {
        if (_before == null || Interlocked.CompareExchange(ref _before._state, Gone, Free) != Free) { _before = null; return; }
        _token = _before._token;
        Continues = true;
    }
    public bool Continues { get; private set; }

    /// <summary>The change failed before it wrote anything, so the version before is still good.</summary>
    public void GiveBack() { if (Continues && _before != null) Volatile.Write(ref _before._state, Free); }

    /// <summary>The temporary tables of the session that looks at this version. Their ids are below zero.</summary>
    public Root? Temporary { get; set; }
    // While temporary tables are defined, the database whose types and functions they can use
    private Root? _around;
    /// <summary>What a definition can refer to: for temporary tables, the whole database as well.</summary>
    public Root Whole => _around?.With(this) ?? this;
    public Root Inside(Root? around) => new(Catalog, (TableData?[])_tables.Clone(), Log) { Truncated = Truncated, Temporary = Temporary, _around = around };

    private Root(Catalog catalog, TableData?[] tables, List<(int, SqlValue[], bool)>? log)
    {
        Catalog = catalog;
        _tables = tables;
        Log = log;
    }

    public static Root Empty(Dialect dialect) => new(Catalog.Empty(dialect), [], null);

    /// <summary>The same version, in a database with a name.</summary>
    public Root Named(string name) => Catalog.Named(name) is var named && ReferenceEquals(named, Catalog) ? this : new(named, _tables, Log) { Truncated = Truncated, Temporary = Temporary };

    /// <summary>A copy that can be changed while others read this one.</summary>
    public Root Fork(List<(int, SqlValue[], bool)>? log) => new(Catalog, (TableData?[])_tables.Clone(), log) { Truncated = Truncated && log != null };

    // ---- Statements within a statement all work on one root, which changes under them

    /// <summary>The version as it is now. This one goes on changing.</summary>
    public Root Freeze()
    {
        if (!Continues) _before = null;
        // Whoever has no token of its own copies before it writes
        _token = new();
        return new(Catalog, (TableData?[])_tables.Clone(), Log) { Truncated = Truncated, Temporary = Temporary?.Freeze() };
    }

    /// <summary>Goes back to a frozen version.</summary>
    public void Restore(Root frozen)
    {
        (Catalog, _tables, _token, Truncated) = (frozen.Catalog, (TableData?[])frozen._tables.Clone(), new(), frozen.Truncated);
        Temporary = frozen.Temporary?.Freeze();
    }

    /// <summary>Takes over what a definition made of it.</summary>
    public void Become(Root changed) => (Catalog, _tables, _token, Truncated, Temporary) = (changed.Catalog, changed._tables, changed._token, changed.Truncated || Truncated, changed.Temporary);

    /// <summary>Where a table stands among its own kind.</summary>
    public static int At(int id) => id < 0 ? ~id : id;

    /// <summary>The same version, seen together with temporary tables.</summary>
    public Root With(Root? temporary) => new(Catalog, _tables, Log) { Truncated = Truncated, Temporary = temporary };

    /// <summary>The definitions that a table is among.</summary>
    public Catalog CatalogOf(int id) => id < 0 && Temporary != null ? Temporary.Catalog : Catalog;

    public TableData Table(int id) => (id < 0 ? (Temporary ?? this)._tables[~id] : _tables[id]) ?? throw Err.Internal($"Table {id} is gone.");

    public TableData TableForWrite(int id)
    {
        if (id < 0 && Temporary != null) return Temporary.TableForWrite(id);
        var t = Table(id);
        if (!t.Owned(_token)) _tables[At(id)] = t = t.Fork(_token);
        return t;
    }

    /// <summary>A copy with other tables, for DDL. This root keeps the old ones.</summary>
    public Root WithTable(Catalog catalog, TableDef def, Func<object, TableData?> make)
    {
        var tables = _tables;
        Array.Resize(ref tables, Math.Max(tables.Length, At(def.Id) + 1));
        if (ReferenceEquals(tables, _tables)) tables = (TableData?[])tables.Clone();
        var r = new Root(catalog, tables, Log) { Temporary = Temporary, _around = _around };
        tables[At(def.Id)] = make(r._token);
        return r;
    }

    public Root WithCatalog(Catalog catalog) => new(catalog, (TableData?[])_tables.Clone(), Log) { Temporary = Temporary, _around = _around };

    /// <summary>An independent database with the same content. Only the sequences have to be copied.</summary>
    public Root Clone()
    {
        var catalog = Catalog;
        foreach (var s in Catalog.Sequences) catalog = catalog.With(s.Schema, s.Name, s with { State = s.State.Copy() });
        var r = new Root(catalog, (TableData?[])_tables.Clone(), null);
        for (var i = 0; i < r._tables.Length; i++)
            if (r._tables[i] is { Identity: { } identity } t) r._tables[i] = t.Redefine(t.Def, r._token, identity.Copy());
        return r;
    }
}
