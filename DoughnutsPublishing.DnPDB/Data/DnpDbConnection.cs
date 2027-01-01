using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using DoughnutsPublishing.DnPDB.Engine;

namespace DoughnutsPublishing.DnPDB;

/// <summary>A connection to a database, in this process or on a <see cref="DnpServer"/>. See <see cref="DnpDbConnectionStringBuilder"/> for the settings.</summary>
public sealed class DnpDbConnection : DbConnection
{
    private DnpDbConnectionStringBuilder _settings = new();
    private string _text = "";
    private Registry.Entry? _entry;
    private Database? _private;
    private readonly List<DnpDbDataReader> _readers = [];

    public DnpDbConnection() { }
    public DnpDbConnection(string? connectionString) => ConnectionString = connectionString;

    internal ISession? Session { get; private set; }
    internal DnpDbTransaction? Transaction { get; set; }

    [AllowNull]
    public override string ConnectionString
    {
        get => _text;
        set
        {
            if (Session != null) throw new InvalidOperationException("The connection string cannot change while the connection is open.");
            _settings = new DnpDbConnectionStringBuilder(value).Validated();
            _text = value ?? "";
            _private = null;
        }
    }

    public override string Database => _settings.Database;
    /// <summary>The SQL dialect of the open database. Before, that of the connection string, or null when it does not say.</summary>
    public DnpDialect? Dialect => Session?.Dialect.Id ?? _settings.Dialect;
    public override string DataSource => _settings.Server is { } server ? $"{server}:{_settings.Port}" : _settings.File ?? "";
    public override string ServerVersion => typeof(DnpDbConnection).Assembly.GetName().Version!.ToString(3);
    public override ConnectionState State => Session == null ? ConnectionState.Closed : Session.Broken ? ConnectionState.Broken : ConnectionState.Open;
    public override int ConnectionTimeout => _settings.Server == null ? 0 : _settings.ConnectTimeout;
    internal int DefaultTimeout => _settings.CommandTimeout;
    protected override DbProviderFactory DbProviderFactory => DnpDbProviderFactory.Instance;
    public override bool CanCreateBatch => false;

    public override void Open()
    {
        if (Session != null) throw new InvalidOperationException("The connection is open already.");
        if (_settings.Server != null) { Opened(RemoteSession.Open(_settings)); return; }
        _entry = Registry.Acquire(_settings);
        // A private database lives as long as this object, so closing in between does not lose it
        var database = _entry?.Database ?? (_private ??= Registry.NewPrivate(_settings.Dialect));
        var session = new Session(database, _settings.LockTimeout < 0 ? -1 : _settings.LockTimeout * 1000, _settings.Strict);
        try { session.Connected(); }
        catch
        {
            session.Dispose();
            if (_entry != null) Registry.Release(_entry);
            _entry = null;
            throw;
        }
        Opened(session);
    }

    private void Opened(ISession session)
    {
        Session = session;
        OnStateChange(new StateChangeEventArgs(ConnectionState.Closed, ConnectionState.Open));
    }

    public override Task OpenAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled(cancellationToken);
        if (_settings.Server != null) return OpenRemoteAsync(cancellationToken);
        try { Open(); return Task.CompletedTask; }
        catch (Exception ex) { return Task.FromException(ex); }
    }

    private async Task OpenRemoteAsync(CancellationToken cancel)
    {
        if (Session != null) throw new InvalidOperationException("The connection is open already.");
        Opened(await RemoteSession.OpenAsync(_settings, cancel).ConfigureAwait(false));
    }

    public override void Close()
    {
        if (Session == null) return;
        foreach (var r in _readers.ToArray()) r.Abandon();
        _readers.Clear();
        Transaction?.End();
        Session.Dispose();
        Session = null;
        if (_entry != null) Registry.Release(_entry);
        _entry = null;
        OnStateChange(new StateChangeEventArgs(ConnectionState.Open, ConnectionState.Closed));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Close();
            _private = null;
        }
        base.Dispose(disposing);
    }

    /// <summary>For what PRINT says in databases with the dialect of SQL Server, and RAISE NOTICE in those with that of PostgreSQL.</summary>
    public event EventHandler<DnpDbInfoMessageEventArgs>? InfoMessage;
    internal void Tell(string message) => InfoMessage?.Invoke(this, new DnpDbInfoMessageEventArgs(message));

    internal ISession Require() => Session ?? throw new InvalidOperationException("The connection is not open.");
    internal void Track(DnpDbDataReader reader) => _readers.Add(reader);
    internal void Forget(DnpDbDataReader reader) => _readers.Remove(reader);

    public override void ChangeDatabase(string databaseName) => throw new NotSupportedException("Open another connection for another database.");

    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel)
    {
        var level = isolationLevel switch
        {
            IsolationLevel.Unspecified or IsolationLevel.ReadUncommitted or IsolationLevel.ReadCommitted => IsolationLevel.ReadCommitted,
            IsolationLevel.RepeatableRead or IsolationLevel.Serializable or IsolationLevel.Snapshot => isolationLevel,
            _ => throw new NotSupportedException($"Isolation level {isolationLevel} is not supported.")
        };
        var session = Require();
        // One that SET autocommit = 0 of MySQL has begun ends here
        if (session.InTransaction && !(session.Dialect.MySql && Transaction == null)) throw new InvalidOperationException("The connection has a transaction already.");
        session.Begin(level);
        return Transaction = new DnpDbTransaction(this, level);
    }

    public new DnpDbTransaction BeginTransaction(IsolationLevel isolationLevel = IsolationLevel.Unspecified) => (DnpDbTransaction)BeginDbTransaction(isolationLevel);

    protected override DbCommand CreateDbCommand() => CreateCommand();
    public new DnpDbCommand CreateCommand() => new() { Connection = this };

    /// <summary>Deletes the database of this connection. While the connection is open it can go on with an empty one.</summary>
    public void DeleteDatabase()
    {
        if (_entry == null && _private != null) _private.Reset();
        else DnpDatabase.Delete(_settings);
    }

    /// <summary>Whether <see cref="Open"/> would find the database, or create it. One that belongs to the connection always exists.</summary>
    public bool DatabaseExists() => Registry.IsPrivate(_settings) || DnpDatabase.Exists(_settings);

    /// <summary>Runs one or more statements that need no parameters.</summary>
    /// <returns>The number of rows changed, or -1.</returns>
    public int Execute(string sql)
    {
        using var c = CreateCommand();
        c.CommandText = sql;
        return c.ExecuteNonQuery();
    }

    /// <summary>
    /// Waits for a lock with a name, for work that only one connection to this database may do at a time, whichever process it is in. It has
    /// nothing to do with the data or with transactions, and ends when it is disposed or the connection closes.
    /// </summary>
    public IDisposable AcquireLock(string name)
    {
        var session = Require();
        session.Lock(name, default);
        return new Held(this, session, name);
    }

    /// <inheritdoc cref="AcquireLock"/>
    public async Task<IDisposable> AcquireLockAsync(string name, CancellationToken cancellationToken = default)
    {
        var session = Require();
        await session.LockAsync(name, cancellationToken).ConfigureAwait(false);
        return new Held(this, session, name);
    }

    private sealed class Held(DnpDbConnection connection, ISession session, string name) : IDisposable
    {
        private bool _done;
        public void Dispose()
        {
            // Closing the connection has ended the lock
            if (!_done && connection.Session == session) session.Unlock(name);
            _done = true;
        }
    }

    public override DataTable GetSchema() => GetSchema("TABLES");
    public override DataTable GetSchema(string collectionName) => GetSchema(collectionName, null);

    /// <summary>A view of INFORMATION_SCHEMA by its name, such as Tables or Columns. Restrictions compare its first columns.</summary>
    public override DataTable GetSchema(string collectionName, string?[]? restrictionValues)
    {
        var view = Information.Find(collectionName.ToUpperInvariant(), Engine.Dialect.Iso) ?? throw new ArgumentException($"There is no collection {collectionName}.", nameof(collectionName));
        using var c = CreateCommand();
        c.CommandText = $"SELECT * FROM INFORMATION_SCHEMA.{view.Name}";
        for (var i = 0; i < (restrictionValues?.Length ?? 0); i++)
        {
            if (restrictionValues![i] is not { } value) continue;
            c.CommandText += (c.Parameters.Count == 0 ? " WHERE " : " AND ") + view.Cols[i].Name + " = :p" + i;
            c.Parameters.AddWithValue("p" + i, value);
        }
        using var reader = c.ExecuteReader();
        var table = new DataTable(view.Name);
        table.Load(reader);
        return table;
    }
}

/// <summary>A message from the database that is no error.</summary>
public sealed class DnpDbInfoMessageEventArgs(string message) : EventArgs
{
    public string Message => message;
}
