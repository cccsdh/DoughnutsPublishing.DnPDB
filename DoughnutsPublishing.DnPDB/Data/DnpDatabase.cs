using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

/// <summary>
/// A database in memory that lives until it is disposed, for tests: fill one, and give each test a <see cref="Clone"/>, which takes
/// the same short time however much data there is.
/// </summary>
public sealed class DnpDatabase : IDisposable
{
    private readonly string _name;

    private DnpDatabase(string name, Root root)
    {
        _name = name;
        Registry.Add(name, root);
        // EF Core reads the dialect from here, where it writes other SQL
        ConnectionString = new DnpDbConnectionStringBuilder { Database = name, Dialect = root.Catalog.Dialect is { MySql: true } or { Oracle: true } or { Duck: true } or { Firebird: true } ? root.Catalog.Dialect.Id : null }.ConnectionString;
    }

    /// <param name="name">A name for connection strings; without one it is unique.</param>
    public DnpDatabase(string? name = null) : this(name, DnpDialect.Iso) { }

    /// <param name="name">A name for connection strings; without one it is unique.</param>
    /// <param name="dialect">Whose SQL it understands besides ISO SQL.</param>
    public DnpDatabase(string? name, DnpDialect dialect) : this(name ?? NewName(), Root.Empty(Dialect.Of(dialect))) { }

    private static string NewName() => "db_" + Guid.NewGuid().ToString("N");

    public string ConnectionString { get; }

    public DnpDbConnection OpenConnection()
    {
        var c = new DnpDbConnection(ConnectionString);
        c.Open();
        return c;
    }

    /// <summary>An independent copy of what is committed now.</summary>
    public DnpDatabase Clone(string? name = null) => new(name ?? NewName(), Registry.Find(new DnpDbConnectionStringBuilder { Database = _name })?.Committed.Clone() ?? throw new ObjectDisposedException(_name));

    public void Dispose() => Registry.Delete(new DnpDbConnectionStringBuilder { Database = _name });

    // ---- For any connection string

    /// <summary>Whether the database exists. Does not create it.</summary>
    public static bool Exists(string connectionString) => Exists(new DnpDbConnectionStringBuilder(connectionString).Validated());
    internal static bool Exists(DnpDbConnectionStringBuilder s) => s.Server != null ? RemoteSession.Ask(s, Request.Exists) : Registry.Exists(s);

    /// <summary>Creates the database if needed. One in memory then stays until <see cref="Delete(string)"/>.</summary>
    /// <returns>Whether it is new.</returns>
    public static bool Create(string connectionString)
    {
        var s = new DnpDbConnectionStringBuilder(connectionString).Validated();
        return s.Server != null ? RemoteSession.Ask(s, Request.Create) : Registry.Create(s);
    }

    /// <summary>Deletes the database, with its file. While connections are open to it, in this process or another, it is emptied.</summary>
    /// <returns>Whether there was one.</returns>
    public static bool Delete(string connectionString) => Delete(new DnpDbConnectionStringBuilder(connectionString).Validated());
    internal static bool Delete(DnpDbConnectionStringBuilder s) => s.Server != null ? RemoteSession.Ask(s, Request.Delete) : Registry.Delete(s);

    /// <summary>Closes a database file that no connection uses now rather than after its Close Delay, so that it can be moved. Another process may still have it open.</summary>
    /// <returns>False if connections of this process are still open.</returns>
    public static bool Close(string connectionString)
    {
        var s = new DnpDbConnectionStringBuilder(connectionString).Validated();
        return s.Server == null ? Registry.CloseFile(s) : throw new NotSupportedException("A server keeps its files open until it stops.");
    }
}

/// <summary>The databases of this process.</summary>
internal static class Registry
{
    internal sealed class Entry(string key, Database database, int delay, string? path = null)
    {
        public string? Path => path;
        public readonly string Key = key;
        public readonly Database Database = database;
        public int Users;
        public bool KeepAlive;
        public int Delay = delay;
        public int Closing;
        /// <summary>Emptied, and to be removed with its last user unless it is created again.</summary>
        public bool Deleted;
    }

    private static readonly Dictionary<string, Entry> Entries = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static string KeyOf(DnpDbConnectionStringBuilder s) => s.File is { } file ? "file:" + Path.GetFullPath(file) : "name:" + s.Database;
    public static bool IsPrivate(DnpDbConnectionStringBuilder s) => s.File == null && s.Server == null && s.Database.Equals(DnpDbConnectionStringBuilder.Memory, StringComparison.OrdinalIgnoreCase);

    public static Database NewPrivate(DnpDialect? dialect) => new("MEMORY", null, Root.Empty(Dialect.Of(dialect ?? DnpDialect.Iso)));

    /// <returns>Null for a database that belongs to the connection.</returns>
    public static Entry? Acquire(DnpDbConnectionStringBuilder s)
    {
        if (IsPrivate(s)) return null;
        lock (Entries)
        {
            var e = Open(s, s.Create);
            e.Users++;
            e.Deleted = false;
            if (s.KeepAlive) e.KeepAlive = true;
            return e;
        }
    }

    private static Entry Open(DnpDbConnectionStringBuilder s, bool create)
    {
        var key = KeyOf(s);
        if (Entries.TryGetValue(key, out var e))
        {
            e.Database.Dialect.Check(s.Dialect, s.Database);
            return e;
        }
        if (s.File is { } file)
        {
            var (store, root) = Store.Open(Path.GetFullPath(file), create, s.Sync, s.Dialect);
            e = new Entry(key, new Database(s.Database, store, root), s.CloseDelay, Path.GetFullPath(file));
        }
        else e = new Entry(key, new Database(s.Database, null, Root.Empty(Dialect.Of(s.Dialect ?? DnpDialect.Iso))), 0);
        return Entries[key] = e;
    }

    public static void Release(Entry e)
    {
        lock (Entries)
        {
            if (--e.Users > 0 || !Entries.TryGetValue(e.Key, out var current) || current != e) return;
            if (e.Deleted)
            {
                // Another process may have filled it again
                var empty = e.Path == null || e.Database.Committed.Catalog.IsEmpty;
                if (!empty) { Shut(e); return; }
                Entries.Remove(e.Key);
                e.Database.Abandon();
                if (e.Path != null) Store.Delete(e.Path);
                return;
            }
            if (!e.Database.InFile) { if (!e.KeepAlive) Entries.Remove(e.Key); return; }
            if (e.Delay == 0) { Shut(e); return; }
            if (e.Delay < 0) return;
            var turn = ++e.Closing;
            _ = Task.Delay(TimeSpan.FromSeconds(e.Delay)).ContinueWith(_ =>
            {
                lock (Entries) if (e.Users == 0 && e.Closing == turn && Entries.TryGetValue(e.Key, out var now) && now == e) Shut(e);
            }, TaskScheduler.Default);
        }
    }

    private static void Shut(Entry e)
    {
        Entries.Remove(e.Key);
        e.Database.Close();
    }

    public static void Add(string name, Root root)
    {
        var key = "name:" + name;
        lock (Entries)
            if (!Entries.TryAdd(key, new Entry(key, new Database(name, null, root), 0) { KeepAlive = true })) throw new InvalidOperationException($"There is a database '{name}' already.");
    }

    public static Database? Find(DnpDbConnectionStringBuilder s)
    {
        lock (Entries) return Entries.GetValueOrDefault(KeyOf(s))?.Database;
    }

    public static bool Exists(DnpDbConnectionStringBuilder s) => !IsPrivate(s) && (EntryOf(s) is { } e ? !e.Deleted : s.File is { } file && File.Exists(Path.GetFullPath(file)));

    private static Entry? EntryOf(DnpDbConnectionStringBuilder s)
    {
        lock (Entries) return Entries.GetValueOrDefault(KeyOf(s));
    }

    public static bool Create(DnpDbConnectionStringBuilder s)
    {
        if (IsPrivate(s)) return false;
        lock (Entries)
        {
            var isNew = !Exists(s);
            var e = Open(s, true);
            e.Deleted = false;
            if (!e.Database.InFile) e.KeepAlive = true;
            else if (e.Users == 0) { e.Users = 1; Release(e); }
            return isNew;
        }
    }

    public static bool Delete(DnpDbConnectionStringBuilder s)
    {
        if (IsPrivate(s)) return false;
        Entry? used;
        var guest = false;
        lock (Entries)
        {
            if (!Exists(s)) return false;
            used = EntryOf(s);
            if (used is not { Users: > 0 })
            {
                if (used != null) { Entries.Remove(used.Key); used.Database.Abandon(); }
                if (s.File is not { } file || Store.Delete(Path.GetFullPath(file))) return true;
                // Another process has it open, so it is emptied and stays
                used = Open(s, true);
                used.Users++;
                guest = true;
            }
            else
            {
                used.Deleted = true;
                used.KeepAlive = false;
            }
        }
        // May wait for a writer, so without holding up everyone else
        try { used.Database.Reset(); }
        finally { if (guest) Release(used); }
        return true;
    }

    /// <summary>For tests: lets go of the files as if the process had ended.</summary>
    public static void Crash(DnpDbConnectionStringBuilder s)
    {
        lock (Entries) if (Entries.Remove(KeyOf(s), out var e)) e.Database.Abandon();
    }

    public static bool CloseFile(DnpDbConnectionStringBuilder s)
    {
        lock (Entries)
        {
            if (!Entries.TryGetValue(KeyOf(s), out var e) || !e.Database.InFile) return true;
            if (e.Users > 0) return false;
            Shut(e);
            return true;
        }
    }
}
