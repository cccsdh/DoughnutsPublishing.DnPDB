namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// Databases that a session of DuckDB has attached. They live among its temporary tables, in schemas whose names begin with that of the
/// database, so that statements and transactions use them like those. What comes from a file is a copy of it, which cannot be changed.
/// </summary>
internal sealed partial class Session
{
    public sealed record AttachedDatabase(string Name, string? Path, bool ReadOnly);
    private readonly Dictionary<string, AttachedDatabase> _attached = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those that are there now. A rollback takes away what the transaction attached.</summary>
    public IEnumerable<AttachedDatabase> Attached => _attached.Values.Where(d => DuckNames.IsAttached(_temporary?.Catalog, d.Name));

    /// <summary>The name of the database that the connection is open on.</summary>
    public string MainName => database.InFile ? System.IO.Path.GetFileNameWithoutExtension(database.Name) : "memory";
    /// <summary>The name of the database that is in use.</summary>
    public string DatabaseName => DuckNames.Split(_schema).Database ?? MainName;
    public string ShownSchema => Dialect.Duck ? DuckNames.Split(_schema).Schema : Schema;

    public void NeedsWritable(string schema)
    {
        if (DuckNames.Split(schema).Database is { } name && _attached.TryGetValue(name, out var d) && d.ReadOnly)
            throw Err.Make("25006", $"Invalid Input Error: Cannot execute statement of type \"EXECUTE\" on database \"{d.Name}\" which is attached in read-only mode!");
    }

    // USE two, USE two.s and USE s
    private string PlaceDuck(string setting, string value)
    {
        var (own, main, parts) = (_temporary?.Catalog, Current.Catalog, value.Split('.'));
        if (parts[^1].ToLowerInvariant() is "temp" or "system") throw Err.Make("3F000", $"Catalog Error: SET {setting} cannot be set to internal schema \"{parts[^1]}\"");
        string? found;
        if (parts is [var name, var schema]) found = DuckNames.IsAttached(own, name) ? own!.Schema(DuckNames.Join(name, schema)) : Dialect.Same(name, main.Called) ? main.Schema(schema) : null;
        else found = DuckNames.Places(own, main, _schema, new ObjectName(value, "")) is [var place, ..] ? own!.Schema(place) : main.Schema(value);
        return found ?? throw Err.Make("3F000", $"Catalog Error: SET {setting}: No catalog + schema named \"{value}\" found.");
    }

    private StatementResult Detach(DetachDuckStatement s)
    {
        if (Dialect.Same(s.Name, DatabaseName))
            throw Err.Make("55006", $"Binder Error: Cannot detach database \"{s.Name}\" because it is the default database. Select a different database using `USE` to allow detaching this database");
        if (!DuckNames.IsAttached(_temporary?.Catalog, s.Name))
        {
            if (Dialect.Same(s.Name, MainName)) throw Err.Make("0A000", $"Not implemented Error: The database \"{MainName}\" is the one that the connection is open on, and stays attached");
            return s.IfExists ? new StatementResult(-1) : throw Err.Make("3D000", $"Binder Error: Failed to detach database with name \"{s.Name}\": database not found");
        }
        Forget(s.Name);
        return new StatementResult(-1);
    }

    private void Forget(string name)
    {
        var root = _temporary!;
        foreach (var schema in root.Catalog.Schemas.Where(x => Dialect.Same(DuckNames.Split(x).Database, name)).ToList())
        {
            foreach (var (key, definition) in root.Catalog.Keys(schema))
                root = definition is TableDef t ? root.WithTable(root.Catalog.Without(t.Schema, t.Name), t, _ => null) : root.WithCatalog(root.Catalog.Without(schema, key));
            root = root.WithCatalog(root.Catalog.WithoutSchema(schema));
        }
        _temporary = root;
        _attached.Remove(name);
    }

    private StatementResult Attach(AttachDuckStatement s, string path, List<(string Name, SqlValue Value, SqlType Type)> options, Action<string> run, Func<Root, Session, Ctx> context)
    {
        var readOnly = false;
        foreach (var (option, value, _) in options)
            switch (option)
            {
                case "read_only" or "readonly": readOnly = value.Kind == Kind.Boolean ? value.IsTrue : value.ToString()?.ToLowerInvariant() is "true" or "1"; break;
                case "type" when value.Kind == Kind.String && Dialect.Same(value.AsString, "duckdb"): break;
                case "type": throw Err.Make("0A000", $"Not implemented Error: Databases of the type \"{value}\" cannot be attached");
                case "read_write" or "readwrite" or "access_mode" or "block_size" or "row_group_size" or "storage_version" or "compress" or "recovery_mode": break;
                default: throw Err.Make("42704", $"Binder Error: Unrecognized option for attach \"{option}\"");
            }
        var memory = path.Length == 0 || path == ":memory:" || path.StartsWith(":memory:");
        var name = s.Name ?? (memory ? path.Length > 8 ? path[8..] : "memory" : System.IO.Path.GetFileName(path).Split('.')[0]);
        if (name.ToLowerInvariant() is "temp" or "system") throw Err.Make("42939", $"Binder Error: Failed to attach database: \"{name}\" is a reserved name");
        var there = DuckNames.IsAttached(_temporary?.Catalog, name);
        if (there || Dialect.Same(name, MainName))
        {
            if (s.IfNotExists) return new StatementResult(-1);
            if (!there || !s.Replace) throw Err.Make("42P04", $"Binder Error: Failed to attach database: database with name \"{name}\" already exists");
        }
        Registry.Entry? entry = null;
        if (!memory)
        {
            path = DuckDbFiles.Local(path);
            NeedsFiles(path);
            if (!File.Exists(path) && readOnly) throw Err.Make("58P01", $"IO Error: Cannot open database \"{path.Replace('/', System.IO.Path.DirectorySeparatorChar)}\" in read-only mode: database does not exist");
            if (!readOnly) throw Err.Make("0A000", "Not implemented Error: A file can only be attached with (READ_ONLY). Open a connection on it to change it");
            entry = Registry.Acquire(new DnpDbConnectionStringBuilder { File = path, Create = false, Dialect = DnpDialect.DuckDb });
        }
        var (before, schema, was) = (_temporary, _schema, there ? _attached[name] : null);
        try
        {
            if (there) Forget(name);
            var empty = _temporary ?? Root.Empty(Dialect);
            _temporary = empty.WithCatalog(empty.Catalog.WithSchema(DuckNames.Join(name, "main")));
            _attached[name] = new(name, memory ? null : path, false);
            if (entry != null)
            {
                _schema = DuckNames.Join(name, "main");
                var from = entry.Database.Committed;
                var (first, last, tables) = DuckDbCatalog.Exported(context(from, new Session(entry.Database, lockTimeout, strict)));
                foreach (var sql in first) run(sql);
                // Rows go in as they are, before anything that depends on them
                _temporary = _temporary.Fork(null);
                foreach (var t in tables)
                {
                    var into = (TableDef)_temporary.Catalog.Find(DuckNames.Join(name, t.Schema), t.Name)!;
                    var data = _temporary.TableForWrite(into.Id);
                    int[] shown = [.. Enumerable.Range(0, t.Columns.Length).Where(i => !t.Columns[i].Hidden)];
                    for (var row = from.Table(t.Id).Rows.First(); row.Next();) data.Load([.. shown.Select(i => row.Value[i]), row.Value[^1]]);
                    data.BuildIndexes();
                }
                foreach (var sql in last) run(sql);
            }
            _attached[name] = new(name, memory ? null : path, readOnly);
            return new StatementResult(-1);
        }
        catch
        {
            _temporary = before;
            if (was == null) _attached.Remove(name); else _attached[name] = was;
            throw;
        }
        finally
        {
            _schema = schema;
            if (entry != null) Registry.Release(entry);
        }
    }
}

/// <summary>Schemas of attached databases have the names of both: two\u0001main.</summary>
internal static class DuckNames
{
    public const char Mark = '\u0001';

    public static string Join(string database, string schema) => database + Mark + schema;
    public static (string? Database, string Schema) Split(string schema) => schema.IndexOf(Mark) is >= 0 and var at ? (schema[..at], schema[(at + 1)..]) : (null, schema);
    public static string Shown(string schema) => Split(schema).Schema;
    public static bool IsAttached(Catalog? own, string name) => own?.Schema(Join(name, "main")) != null;

    /// <summary>The schemas of the temporary catalog where a name is looked for; null if it belongs to no attached database.</summary>
    public static string[]? Places(Catalog? own, Catalog main, string current, ObjectName n)
    {
        if (own == null) return null;
        var home = Split(current).Database;
        if (n.Database is { } database) return IsAttached(own, database) ? [Join(database, n.Schema!)] : null;
        if (n.Schema is not { } schema) return home == null ? null : [current, Join(home, "main")];
        if (home != null && own.Schema(Join(home, schema)) != null) return [Join(home, schema)];
        if (main.Dialect.Same(schema, main.Called) || home == null && main.Schema(schema) != null) return null;
        if (IsAttached(own, schema)) return [Join(schema, "main")];
        return home == null || schema.ToLowerInvariant() is "temp" or "system" or "pg_catalog" or "information_schema" ? null : [Join(home, schema)];
    }
}
