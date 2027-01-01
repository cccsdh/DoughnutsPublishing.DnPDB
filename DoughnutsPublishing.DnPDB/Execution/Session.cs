using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>One database, shared by its connections.</summary>
internal sealed class Database(string name, Store? store, Root root)
{
    private volatile Root _committed = Called(root, store == null && root.Catalog.Dialect.Duck ? "memory" : name);

    // A MySQL database has its name as a schema, and one of Oracle its name as a user
    private static Root Called(Root root, string name) => root.Catalog.Dialect.Oracle ? root.Named(NameOf(root, name).ToUpperInvariant()) : !(root.Catalog.Dialect.MySql || root.Catalog.Dialect.Duck) ? root : root.Named(NameOf(root, name));
    private static string NameOf(Root root, string name) => name.StartsWith(':') || name.Length == 0 || name == "MEMORY" ? root.Catalog.Dialect.DefaultSchema : System.IO.Path.GetFileNameWithoutExtension(name);
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly ConcurrentDictionary<PlanKey, Plan> _plans = new();

    public string Name => name;
    /// <summary>What GET_LOCK of MySQL holds: the session, and how often.</summary>
    public Dictionary<string, (Session Holder, int Count)> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool InFile => store != null;
    /// <summary>Stays the same as long as the database exists.</summary>
    public Dialect Dialect { get; } = root.Catalog.Dialect;

    // Held while the files and the version in use may not agree
    private readonly Lock _following = new();

    /// <summary>The last version, also when another process made it.</summary>
    public Root Committed
    {
        get
        {
            if (store == null)
            {
                // A writer may be making the next version out of this one, which takes no longer than writing a row
                var wait = new SpinWait();
                while (true)
                {
                    var root = _committed;
                    if (root.Hold()) return root;
                    wait.SpinOnce();
                }
            }
            if (store.IsCurrent) return _committed;
            lock (_following)
            {
                if (store.IsCurrent) return _committed;
                _committed = Called(store.CatchUp(_committed), name);
                store.Settle();
                return _committed;
            }
        }
    }

    /// <summary>The last version for who has the write lock, who may make the next one out of it.</summary>
    public Root Latest => store == null ? _committed : Committed;

    // ---- One writer at a time

    /// <summary>Whether the lock is held and nothing was committed, so that values taken from sequences are not in the file yet.</summary>
    private bool _open;

    public void Lock(int milliseconds, CancellationToken cancel)
    {
        // Mostly it is free
        if (store != null || cancel.IsCancellationRequested || !_writer.Wait(0)) Await(milliseconds, cancel);
    }

    private void Await(int milliseconds, CancellationToken cancel)
    {
        var start = Environment.TickCount64;
        try
        {
            if (!_writer.Wait(milliseconds, cancel)) throw TimedOut(milliseconds);
            if (store != null) Entered(() => store.Enter(Rest(milliseconds, start), cancel), milliseconds);
        }
        catch (OperationCanceledException) { throw Ctx.Cancelled(); }
    }

    public async Task LockAsync(int milliseconds, CancellationToken cancel)
    {
        var start = Environment.TickCount64;
        if (!await _writer.WaitAsync(milliseconds, cancel).ConfigureAwait(false)) throw TimedOut(milliseconds);
        if (store == null) return;
        bool entered;
        try { entered = await store.EnterAsync(Rest(milliseconds, start), cancel).ConfigureAwait(false); }
        catch { _writer.Release(); throw; }
        Entered(() => entered, milliseconds);
    }

    private static int Rest(int milliseconds, long start) => milliseconds < 0 ? -1 : (int)Math.Max(0, milliseconds - (Environment.TickCount64 - start));

    /// <summary>Goes on from the last commit of any process, once this one may write.</summary>
    private void Entered(Func<bool> enter, int milliseconds)
    {
        var entered = false;
        try
        {
            if (!(entered = enter())) throw TimedOut(milliseconds);
            lock (_following)
            {
                _committed = Called(store!.Begin(_committed), name);
                store.Settle();
            }
            _open = true;
        }
        catch
        {
            if (entered) store!.Leave();
            _writer.Release();
            throw;
        }
    }

    private static DnpDbException TimedOut(int milliseconds) => Err.Make("HYT00",
        $"Waited {milliseconds / 1000.0:0.#} s for another transaction that has changed data. DnPDB has one writer at a time: a second connection, in this process or another, cannot write before the first one commits or rolls back.");

    public void Unlock()
    {
        try
        {
            if (store == null) return;
            try
            {
                // Sequences do not go back with a transaction, and another process must not hand out the same values
                if (_open) Commit(_committed, []);
            }
            catch (DnpDbException) { }
            finally { store.Leave(); }
        }
        finally { _writer.Release(); }
    }

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _names = new();
    private readonly ConcurrentDictionary<string, IDisposable> _shared = new();

    public void LockName(string name, CancellationToken cancel)
    {
        var here = _names.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        here.Wait(cancel);
        if (store == null) return;
        try { _shared[name] = store.LockName(name, cancel); }
        catch { here.Release(); throw; }
    }

    public async Task LockNameAsync(string name, CancellationToken cancel)
    {
        var here = _names.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await here.WaitAsync(cancel).ConfigureAwait(false);
        if (store == null) return;
        try { _shared[name] = await store.LockNameAsync(name, cancel).ConfigureAwait(false); }
        catch { here.Release(); throw; }
    }

    public void UnlockName(string name)
    {
        if (_shared.TryRemove(name, out var held)) held.Dispose();
        _names[name].Release();
    }

    /// <summary>Makes a version the current one. The caller holds the lock.</summary>
    public void Commit(Root root, List<(int, SqlValue[], bool)>? log, bool alone = false)
    {
        // One made in place keeps its token, so that the next can be too. Nothing else is going to change it.
        if (store == null) { _committed = alone ? root : root.Fork(null); return; }
        lock (_following)
        {
            store.Commit(root, log!, root.Catalog != _committed.Catalog || root.Truncated);
            if (root != _committed) _committed = root.Fork(null);
            store.Settle();
            _open = false;
        }
    }

    public void Close()
    {
        if (store == null) return;
        // Wait for a commit that is under way
        _writer.Wait();
        try
        {
            store.Finish(_committed);
        }
        finally { _writer.Release(); }
    }

    /// <summary>Removes everything.</summary>
    public void Reset()
    {
        Lock(15_000, default);
        try { Commit(Root.Empty(Dialect), []); }
        finally { Unlock(); }
    }

    /// <summary>Closes the files without writing, because they are going to be deleted.</summary>
    public void Abandon() => store?.Dispose();

    // ---- Plans

    // The keys here are classes, because .NET has to compile a collection anew for every struct that it holds
    private sealed record PlanKey(Statement Statement, string Types)
    {
        // Statements are records, whose own comparison would walk through the whole tree
        public bool Equals(PlanKey? other) => other != null && ReferenceEquals(Statement, other.Statement) && Types == other.Types;
        public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Statement), Types);
    }

    /// <summary>What a plan has to know of the types of parameters and variables.</summary>
    public static string KeyOf(SqlType[] types)
    {
        if (types.Length == 0) return "";
        if (Array.TrueForAll(types, t => t is { Fields: null, Enum: null, Domain: null, Element: null or { Fields: null, Enum: null } }))
            return string.Create(types.Length, types, (span, t) => { for (var i = 0; i < span.Length; i++) span[i] = (char)('A' + (int)(t[i].Element ?? t[i]).Code + (t[i].Element == null ? 0 : 64) + ((int)t[i].Variant << 8)); });
        var key = new System.Text.StringBuilder();
        foreach (var t in types) Add(t);
        return key.ToString();

        void Add(SqlType t)
        {
            key.Append((char)('A' + (int)t.Code + ((int)t.Variant << 8)));
            if (t.Domain != null) key.Append('=').Append(t.Domain);
            if (t.Enum is { } e) key.Append('=').Append(e.Schema).Append('.').Append(e.Name);
            if (t.Element != null) { key.Append('['); Add(t.Element); }
            if (t.Fields == null) return;
            key.Append('(');
            foreach (var f in t.Fields) { key.Append(f.Name).Append(':').Append(f.Type.Length).Append('.').Append(f.Type.Scale); Add(f.Type); }
            key.Append(')');
        }
    }

    // The plan that a statement used last, found without writing a key. Everything that the key consists of is the same object as then.
    private sealed record Recent(Plan Plan, string Schema, bool Temporary, SqlType[] Types, bool AnyOfGroup, string Order)
    {
        public bool Serves(Root root, string schema, SqlType[] types, bool anyOfGroup, string order)
        {
            if (!ReferenceEquals(Schema, schema) || Temporary != (root.Temporary != null) || AnyOfGroup != anyOfGroup || !ReferenceEquals(Order, order) || Types.Length != types.Length) return false;
            for (var i = 0; i < types.Length; i++) if (!ReferenceEquals(Types[i], types[i])) return false;
            return Plan.Fits(root);
        }
    }
    private readonly ConcurrentDictionary<Statement, Recent> _recent = new(ReferenceEqualityComparer.Instance);

    public Plan PlanFor(Statement s, Root root, string schema, SqlType[] types, bool strict, string? typeKey = null, bool anyOfGroup = false, string order = "", Asker? ask = null)
    {
        if (typeKey != null) return Keyed(s, root, schema, types, strict, typeKey, anyOfGroup, order, ask);
        if (_recent.TryGetValue(s, out var recent) && recent.Serves(root, schema, types, anyOfGroup, order)) return recent.Plan;
        var plan = Keyed(s, root, schema, types, strict, null, anyOfGroup, order, ask);
        if (plan.Asked) return plan;
        if (_recent.Count > 2000) _recent.Clear();
        _recent[s] = new Recent(plan, schema, root.Temporary != null, types, anyOfGroup, order);
        return plan;
    }

    private Plan Keyed(Statement s, Root root, string schema, SqlType[] types, bool strict, string? typeKey, bool anyOfGroup, string order, Asker? ask)
    {
        var key = new PlanKey(s, schema + (root.Temporary == null ? "\0" : "\u0001") + (typeKey ?? KeyOf(types)) + (anyOfGroup ? "\u0002" : "") + order);
        if (_plans.TryGetValue(key, out var known) && known.Fits(root)) return known;
        var plan = Plan.Make(s, root, schema, types, strict, anyOfGroup, order, ask);
        if (plan.Asked) return plan;
        if (_plans.Count > 2000) _plans.Clear();
        _plans[key] = plan;
        return plan;
    }

    private static readonly ConcurrentDictionary<DynamicKey, Procedure> Dynamic = new();

    /// <summary>What EXEC (...) and sp_executesql run.</summary>
    public static Procedure DynamicFor(string sql, string? parameters)
    {
        if (Dynamic.TryGetValue(new(sql, parameters), out var known)) return known;
        Procedure p;
        try { p = Parser.ParseDynamic(sql, parameters, Dialect.SqlServer); }
        catch (DnpDbException ex) { throw ex.Locate(sql); }
        if (sql.Length > 100_000) return p;
        if (Dynamic.Count > 2000) Dynamic.Clear();
        return Dynamic[new(sql, parameters)] = p;
    }

    private static readonly ConcurrentDictionary<string, Script> Executed = new();

    /// <summary>What EXECUTE of PL/pgSQL runs. It sees no variables.</summary>
    public static Script ExecutedFor(string sql)
    {
        if (Executed.TryGetValue(sql, out var known)) return known;
        Script script;
        try { script = Parser.Parse(sql, Dialect.PostgreSql, false); }
        catch (DnpDbException ex) { throw Err.Make(ex.SqlState, ex.Locate(sql).Message); }
        var names = new NameBlock(null, null);
        script = script with { Statements = script.Statements.ConvertAll(s => s with { Names = names }) };
        if (sql.Length > 100_000) return script;
        if (Executed.Count > 2000) Executed.Clear();
        return Executed[sql] = script;
    }

    private static readonly ConcurrentDictionary<ScriptKey, Script> Scripts = new();
    private sealed record ScriptKey(string Sql, bool Strict, Dialect Dialect);
    private sealed record DynamicKey(string Sql, string? Parameters);

    public static Script ScriptFor(string sql, bool strict, Dialect dialect)
    {
        var key = new ScriptKey(sql, strict, dialect);
        if (Scripts.TryGetValue(key, out var script)) return script;
        script = Parser.Parse(sql, dialect, strict);
        // Scripts with data in them are used once
        if (sql.Length > 100_000) return script;
        if (Scripts.Count > 2000) Scripts.Clear();
        return Scripts[key] = script;
    }
}

/// <summary>A query or data change, ready to run in any transaction as long as the definitions stay the same.</summary>
internal sealed class Plan
{
    public Op? Query { get; private init; }
    public int Slot { get; private init; }
    public Col[] Cols { get; private init; } = [];
    public ChangePlan? Change { get; private init; }
    /// <summary>Changes in WITH, to be made first.</summary>
    public Op[] First { get; private init; } = [];
    public int Slots { get; private init; }
    public int Caches { get; private init; }
    /// <summary>Whether it calls functions that the database defines, and whether these can change data.</summary>
    public bool Calls { get; private init; }
    public bool Writes { get; private init; }
    /// <summary>The tables of MySQL that it uses, which functions and triggers cannot change then.</summary>
    public int[] Tables { get; private init; } = [];
    private Catalog _catalog = null!;
    // For plans with temporary tables, which are only good for one session
    private Catalog? _temporary;
    private KeyValuePair<int, int>[] _sizes = [];

    /// <summary>Whether it depends on what the tables held when it was made, as PIVOT without values does.</summary>
    public bool Asked { get; private init; }

    public static Plan Make(Statement s, Root root, string schema, SqlType[] types, bool strict, bool anyOfGroup = false, string order = "", Asker? ask = null)
    {
        var b = new Binder(root, schema, types, strict) { Ask = ask, Names = s.Names, AnyOfGroup = anyOfGroup, Sorting = order, Program = s is QueryStatement { Locals: { } own } ? PsCompiler.Locals(own, root, schema) : s.Scope };
        try
        {
            if (s is QueryStatement q)
            {
                var bound = b.Query(q.Query, null, null);
                return new Plan { Asked = b.Asked, Tables = [.. b.Tables], Query = bound.Op, Slot = bound.Slot, Cols = bound.Cols, First = [.. b.First], Slots = b.Slots, Caches = b.Caches, _catalog = root.Catalog, _temporary = b.UsesTemporary ? root.Temporary?.Catalog : null, _sizes = [.. b.Sizes], Calls = b.Calls, Writes = b.Writes };
            }
            var (change, _) = b.Change(s);
            if (change.Output is { Cols.Length: > 0 })
            {
                var shown = b.Shown(change);
                return new Plan { Asked = b.Asked, Query = shown.Op, Slot = shown.Slot, Cols = shown.Cols, First = [.. b.First], Slots = b.Slots, Caches = b.Caches, _catalog = root.Catalog, _temporary = b.UsesTemporary ? root.Temporary?.Catalog : null, _sizes = [.. b.Sizes], Calls = b.Calls, Writes = b.Writes };
            }
            return new Plan { Asked = b.Asked, Tables = [.. b.Tables, .. change.Changed.Select(t => t.Id)], Change = change, First = [.. b.First], Slots = b.Slots, Caches = b.Caches, _catalog = root.Catalog, _temporary = b.UsesTemporary ? root.Temporary?.Catalog : null, _sizes = [.. b.Sizes], Calls = b.Calls, Writes = b.Writes };
        }
        catch (InsufficientExecutionStackException) { throw Err.Make("54001", "The statement is nested too deeply."); }
    }

    /// <summary>Whether the definitions are the same, and no table has grown so much that another join order may be better.</summary>
    public bool Fits(Root root)
    {
        if (!ReferenceEquals(_catalog, root.Catalog) || _temporary != null && !ReferenceEquals(_temporary, root.Temporary?.Catalog)) return false;
        foreach (var (table, size) in _sizes)
            if (root.Table(table).Rows.Count > Math.Max(size, 50) * 10L) return false;
        return true;
    }

    public string Explain()
    {
        var sb = new System.Text.StringBuilder();
        if (Change != null)
        {
            sb.Append(Change.Label).Append('\n');
            Change.Source?.Explain(sb, 1);
        }
        Query?.Explain(sb, 0);
        return sb.ToString();
    }
}

/// <summary>What a statement gave: rows, or a count (-1 for definitions).</summary>
internal sealed class StatementResult(int affected, Col[]? cols = null, IEnumerator<SqlValue[]>? rows = null, Action<long>? extend = null, Action<CancellationToken>? watch = null) : IDisposable
{
    /// <summary>Gives reading the next rows its own time.</summary>
    public void Extend(long deadline) => extend?.Invoke(deadline);
    /// <summary>Lets another token cancel reading the next rows.</summary>
    public void Watch(CancellationToken cancel) => watch?.Invoke(cancel);
    public int Affected { get; set; } = affected;
    /// <summary>What comes after this result, for a batch that gives several.</summary>
    public Func<StatementResult?>? More { get; set; }
    /// <summary>What PRINT said before this result.</summary>
    public string[] Messages { get; set; } = [];
    /// <summary>The error with which a batch ended.</summary>
    public DnpDbException? Failure { get; set; }
    /// <summary>The values that a batch gave to parameters, by their position.</summary>
    public (int Slot, SqlValue Value, SqlType Type)[] Outputs { get; set; } = [];
    public Col[]? Cols => cols;
    public SqlValue[]? Next() => rows!.MoveNext() ? rows.Current : null;
    public void Dispose() => rows?.Dispose();
}

/// <summary>The settings and transaction of one connection.</summary>
internal sealed partial class Session(Database database, int lockTimeout, bool strict) : ISession
{
    private sealed class Tx
    {
        public IsolationLevel Level;
        /// <summary>For repeatable reads, what the transaction sees.</summary>
        public Root? Snapshot;
        /// <summary>The changes so far.</summary>
        public Root? Work;
        public List<(int, SqlValue[], bool)>? Log;
        public Root? Temporary;
        public readonly List<(string Name, Root? Work, int Log, Root? Temporary)> Savepoints = [];
        public bool ReadOnly;
        /// <summary>The settings to go back to with ROLLBACK, and with COMMIT.</summary>
        public ImmutableDictionary<string, string> Before = ImmutableDictionary<string, string>.Empty, After = ImmutableDictionary<string, string>.Empty;
        public DateTimeOffset? Now;
        /// <summary>Checks that wait for COMMIT, and what SET CONSTRAINTS said about them.</summary>
        public readonly List<(string Name, Action<Writer> Check)> Checks = [];
        public readonly Dictionary<string, bool> Deferred = [];
        public bool? AllDeferred;
    }

    private Tx? _tx;
    /// <summary>The numbers that this session took last, from an identity column and from sequences, for dialects that ask for them.</summary>
    public long? LastIdentity;
    /// <summary>The same, but only of the procedure that runs.</summary>
    public long? ScopeIdentity;
    /// <summary>The table that takes values for its identity column, for SET IDENTITY_INSERT.</summary>
    public int? IdentityInsert;
    public Dictionary<(string Schema, string Name), long> LastNumbers => field ??= [];
    /// <summary>The sequence that gave the last number.</summary>
    public (string Schema, string Name)? LastSequence;
    private bool _locked;
    private IsolationLevel _level = IsolationLevel.ReadCommitted;
    private IsolationLevel? _nextLevel;

    public Database Database => database;
    public bool Strict => strict;
    public Dialect Dialect => _reading ?? database.Dialect;
    private string _schema = database.Dialect.DefaultSchema;
    public string Schema { get => Dialect.Postgres ? CurrentSchema : _schema; private set => _schema = value; }
    /// <summary>Where names without a schema are looked for: one schema, or several with a \0 behind each.</summary>
    public string SearchPath => Dialect.Postgres ? _searchPath : _schema;
    private TimeZoneInfo? _zone;
    // The local one takes time to find, and few statements ask for it
    public TimeZoneInfo Zone { get => _zone ??= Usual; private set => _zone = value; }
    private TimeZoneInfo Usual => database.Dialect.Postgres || database.Dialect.MySql || database.Dialect.Oracle || database.Dialect.Firebird ? TimeZoneInfo.Utc : TimeZoneInfo.Local;
    public bool InTransaction => _tx != null && !_implicit;
    public bool Broken => false;

    // ---- Transactions

    private static bool Repeatable(IsolationLevel l) => l is IsolationLevel.RepeatableRead or IsolationLevel.Serializable or IsolationLevel.Snapshot;

    public void Begin(IsolationLevel? level)
    {
        if (_implicit || Dialect.MySql || Dialect.Oracle) Commit();
        if (_tx != null) throw Err.Make("25001", "A transaction is active already.");
        _tx = new Tx { Level = level ?? _nextLevel ?? _level, Temporary = _temporary };
        if (Dialect.Postgres) (_tx.Now, _tx.Before, _tx.After) = (DateTimeOffset.UtcNow, _settings, _settings);
        if (Dialect.Duck) _tx.Now = DateTimeOffset.UtcNow;
        TransactionCount = 1;
        _nextLevel = null;
        if (!Dialect.Firebird) return;
        try { FireOn("TRANSACTION START"); }
        catch { Rollback(); throw; }
    }

    public void Commit()
    {
        if (_tx == null) return;
        if (Dialect.Firebird) FireOn("TRANSACTION COMMIT");
        if (Doomed && (Dialect.Postgres || Dialect.Duck)) { Rollback(); return; }
        if (Dialect.Postgres) FinishPg();
        if (Dialect.Oracle || Dialect.Firebird) FinishOra();
        try
        {
            if (_tx.Work != null) database.Commit(_tx.Work, _tx.Log);
            if (_tx.Work != null && _alone != null) Share(_tx.Work, _tx.Log!);
        }
        finally { End(); }
    }

    public void Rollback()
    {
        if (_tx != null && HasOn("TRANSACTION ROLLBACK")) try { FireOn("TRANSACTION ROLLBACK"); } catch (DnpDbException) { }
        if (_tx != null) _temporary = Restored(_tx.Temporary);
        var before = _tx?.Before;
        End();
        if (before != null && !ReferenceEquals(before, _settings) && Dialect.Postgres) { _settings = before; Apply(); }
    }

    private void End()
    {
        TransactionCount = 0;
        Doomed = _implicit = false;
        _cursors.Clear();
        _tx = null;
        Release();
    }

    private void Release()
    {
        if (!_locked || _kept) return;
        _locked = false;
        database.Unlock();
    }

    public void Save(string name)
    {
        if (_tx == null && (Dialect.MySql || Dialect.Oracle || Dialect.Firebird)) return;
        if (_tx == null) throw Err.Make("25P01", "A savepoint needs a transaction.");
        // In PostgreSQL, the one before is only hidden
        if (!Dialect.Postgres) _tx.Savepoints.RemoveAll(s => s.Name == name);
        _tx.Work?.Hold();
        _tx.Savepoints.Add((name, _tx.Work, _tx.Log?.Count ?? 0, _temporary));
    }

    public void RollbackTo(string name)
    {
        var i = Savepoint(name);
        var s = _tx!.Savepoints[i];
        if (Dialect.Postgres || Dialect.Duck) Doomed = false;
        _tx.Savepoints.RemoveRange(i + 1, _tx.Savepoints.Count - i - 1);
        _tx.Work = s.Work;
        _temporary = Restored(s.Temporary);
        _tx.Log?.RemoveRange(s.Log, _tx.Log.Count - s.Log);
    }

    public void ReleaseSavepoint(string name)
    {
        var i = Savepoint(name);
        _tx!.Savepoints.RemoveRange(i, _tx.Savepoints.Count - i);
    }

    private int Savepoint(string name)
    {
        var i = _tx?.Savepoints.FindLastIndex(s => s.Name == name) ?? -1;
        return i >= 0 ? i : throw Err.Make("3B001", $"There is no savepoint {name}.");
    }

    /// <summary>Waits for the write lock without blocking the thread. Execute then finds that it has it.</summary>
    public Task PrepareAsync(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel) =>
        script.Statements[index] is { Writes: true } and not BatchStatement && !_locked ? WaitAsync(cancel) : Task.CompletedTask;

    private async Task WaitAsync(CancellationToken cancel)
    {
        await database.LockAsync(lockTimeout, cancel).ConfigureAwait(false);
        _locked = true;
    }

    // ---- Locks by name

    private readonly HashSet<string> _names = [];

    public void Lock(string name, CancellationToken cancel)
    {
        if (_names.Contains(name)) throw new InvalidOperationException($"The connection has the lock '{name}' already.");
        database.LockName(name, cancel);
        _names.Add(name);
    }

    public async Task LockAsync(string name, CancellationToken cancel)
    {
        if (_names.Contains(name)) throw new InvalidOperationException($"The connection has the lock '{name}' already.");
        await database.LockNameAsync(name, cancel).ConfigureAwait(false);
        _names.Add(name);
    }

    public void Unlock(string name) { if (_names.Remove(name)) database.UnlockName(name); }

    // ---- Statements

    private Root Current
    {
        get
        {
            if (_tx == null) return database.Committed;
            if (_tx.Work is { } work)
            {
                work.Hold();
                return work;
            }
            return Repeatable(_tx.Level) ? _tx.Snapshot ??= database.Committed : database.Committed;
        }
    }

    public StatementResult Execute(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel) =>
        Dialect.Postgres ? ExecutePg(script, index, values, types, deadline, cancel) : Dialect.MySql ? ExecuteMy(script, index, values, types, deadline, cancel) : Dialect.Oracle ? ExecuteOra(script.Statements[index], values, types, deadline, cancel) : Dialect.Firebird ? ExecuteFb(script.Statements[index], values, types, deadline, cancel) : Dialect.Duck ? ExecuteDuck(script, index, values, types, deadline, cancel) : Dialect.TSql ? ExecuteTSql(script.Statements[index], values, types, deadline, cancel) : Execute(script.Statements[index], values, types, deadline, cancel);

    public StatementResult Execute(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        if (values.Length > 0 && !Dialect.MySql) values = Dialect.Own(values);
        switch (s)
        {
            case TransactionStatement t when Dialect.TSql: Transact(t); return new StatementResult(-1);
            case TransactionStatement t:
                switch (t.Action)
                {
                    case TxAction.Begin: Begin(t.Isolation); break;
                    case TxAction.Commit: Commit(); break;
                    case TxAction.Rollback: Rollback(); break;
                    case TxAction.Savepoint: Save(t.Savepoint!); break;
                    case TxAction.RollbackTo: RollbackTo(t.Savepoint!); break;
                    case TxAction.Release: ReleaseSavepoint(t.Savepoint!); break;
                }
                return new StatementResult(-1);
            case NoStatement: return new StatementResult(-1);
            case SetStatement set: Set(set); return new StatementResult(-1);
            case ExplainStatement e:
            {
                if (e.Inner is not (QueryStatement or InsertStatement or UpdateStatement or DeleteStatement or MergeStatement)) throw Err.Unsupported("EXPLAIN of this statement");
                var text = Plan.Make(e.Inner, Current, SearchPath, types, strict).Explain();
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => new[] { SqlValue.Str(l) });
                return new StatementResult(-1, [new Col("PLAN", SqlType.VarChar, false)], lines.GetEnumerator());
            }
        }
        if (s is FbFireStatement or FbRunStatement && _tx is { ReadOnly: true })
        {
            var c = Context(Own(Seen), null, values, deadline, cancel, types);
            try { return s is FbFireStatement fire ? FireAll(fire, c) : RunPsql((FbRunStatement)s, c, values, types); }
            catch (NeedsWriting) { throw Err.Make("25006", "The transaction is read only."); }
        }
        if (s.Writes || s.Temporary || s is FbRunStatement or FbFireStatement) return Write(s, values, types, deadline, cancel);
        var root = Seen;
        var ask = Dialect.Duck ? Asking(root, values, deadline, cancel) : null;
        if (s is CallRoutineStatement or DoStatement) return CallsWriter(s, root, types) ? Write(s, values, types, deadline, cancel) : CallPg(s, Own(root), values, types, deadline, cancel);
        var plan = database.PlanFor(s, root, SearchPath, types, strict, null, !FullGroupBy, _order, ask);
        if (plan.Writes) return Write(s, values, types, deadline, cancel);
        if (plan.Calls) root = Own(root);
        var context = Context(root, plan, values, deadline, cancel);
        // What functions say has to come before the rows, and none may run once the statement is over
        if (plan.Calls)
        {
            var rows = new List<SqlValue[]>();
            try { using (var e = Rows(plan, context)) while (e.MoveNext()) rows.Add(e.Current); }
            catch (NeedsWriting) { return Write(s, values, types, deadline, cancel); }
            return new StatementResult(-1, plan.Cols, rows.GetEnumerator());
        }
        return new StatementResult(-1, plan.Cols, Rows(plan, context), d => context.Deadline = d, t => context.Cancel = t);

        // Functions go back and forth between versions, which others must not see
        static Root Own(Root root) => root.Fork(null).With(root.Temporary?.Fork(null));
    }

    private StatementResult Changed(Statement s, Root root, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel, Root? before = null)
    {
        var plan = database.PlanFor(s, root, SearchPath, types, strict, null, !FullGroupBy, _order, Dialect.Duck ? Asking(root, values, deadline, cancel) : null);
        var c = Context(root, plan, values, deadline, cancel);
        c.InPlace = !plan.Writes && !plan.Calls && plan.First.Length == 0;
        if (Dialect.MySql) c.Fit = !IsStrict || s is ChangeStatement { Ignores: true } ? Fit.Nearest : Fit.Strict;
        if (_attached.Count > 0 && plan.Change != null) foreach (var t in plan.Change.Changed) NeedsWritable(t.Schema);
        // Functions change data while the statement reads it
        if (plan.Writes || Dialect.Postgres && plan.First.Length > 0 || Dialect.Firebird && plan.Calls) before = c.Before = root.Freeze();
        if (plan.First.Length > 0)
        {
            // In DuckDB, each change sees those before it
            if (!Dialect.Duck) (c.Before, c.Late) = (before, []);
            foreach (var op in plan.First) foreach (var _ in op.Run(c)) { }
        }
        if (plan.Change?.Execute(c).Count is { } n)
        {
            if (c.Late != null) foreach (var check in c.Late) check();
            return new StatementResult(n);
        }
        var rows = new List<SqlValue[]>();
        using (var e = Rows(plan, c)) while (e.MoveNext()) rows.Add(e.Current);
        if (c.Late != null) foreach (var check in c.Late) check();
        return new StatementResult(s is ChangeStatement ? rows.Count : -1, plan.Cols, rows.GetEnumerator());
    }

    private Ctx Context(Root root, Plan? plan, SqlValue[] values, long deadline, CancellationToken cancel, SqlType[]? types = null) => new()
    {
        Types = types ?? [], Tables = plan?.Tables ?? [],
        Root = root, Session = this, Params = values, Rows = new SqlValue[]?[plan?.Slots ?? 0], Cache = new object?[plan?.Caches ?? 0], Given = _tx?.Now ?? (_waits ? DateTimeOffset.UtcNow : null), Cancel = cancel, Deadline = deadline, Frame = _frame
    };

    // Where a statement can wait, or run others, its time has to be taken when it starts
    private readonly bool _waits = database.Dialect is var d && (d.TSql || d.Postgres || d.MySql || d.Oracle || d.Duck || d.Firebird);

    private static IEnumerator<SqlValue[]> Rows(Plan plan, Ctx c)
    {
        foreach (var _ in plan.Query!.Run(c)) yield return c.Rows[plan.Slot]!;
    }

    private StatementResult Write(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        if (_tx is { ReadOnly: true }) throw Err.Make("25006", "The transaction is read only.");
        if (Doomed) throw Err.Make("25P02", "The transaction cannot be committed any more, and allows no changes. Roll it back.");
        if (s.Temporary) return WriteTemporary(s, values, types, deadline, cancel);
        if (!_locked)
        {
            database.Lock(lockTimeout, cancel);
            _locked = true;
        }
        var log = _tx?.Log ?? (database.InFile ? [] : null);
        var (mark, writing) = (log?.Count ?? 0, _writing);
        _writing = true;
        Root? root = null;
        try
        {
            if (_tx is { Snapshot: { } seen, Work: null } && !ReferenceEquals(seen, database.Committed))
                throw Err.Make("40001", "Another transaction has changed data since this one began to read. Run the transaction again.");
            var from = _tx?.Work ?? database.Latest;
            root = from.Fork(log);
            // A file can fail to be written, and materialized views to be refreshed, after the change
            var simple = s is ChangeStatement && _alone == null && _temporary == null && (_tx != null || !database.InFile && !Dialect.Oracle);
            // The first change of a transaction leaves the committed version to the others
            if (simple && (_tx == null || _tx.Work != null)) root.Follow(from);
            // The statement can fill a table variable too
            if (_temporary != null) root = root.With(_temporary.Fork(null));
            StatementResult result;
            if (s is QueryStatement or ChangeStatement) result = Changed(s, root, values, types, deadline, cancel, from);
            else if (s is FbRunStatement block)
            {
                _shared.Clear();
                result = RunPsql(block, Context(root, null, values, deadline, cancel, types), values, types);
            }
            else if (s is FbFireStatement fire) result = FireAll(fire, Context(root, null, [], deadline, cancel));
            else if (s is CallRoutineStatement or DoStatement)
            {
                if (_tx == null) _committing = root;
                try { result = CallPg(s, root, values, types, deadline, cancel); }
                finally { _committing = null; }
            }
            else
            {
                var (changed, count) = new Ddl(Context(root, null, values, deadline, cancel, types)).Run(s);
                root = changed;
                if (s is TruncateStatement) root.Truncated = true;
                result = new StatementResult(s is CreateTableStatement { As: not null } && !Dialect.Oracle && !Dialect.Duck ? count : -1);
            }
            if (_tx == null && root.Temporary != null && (Dialect.Postgres || Dialect.Oracle || Dialect.Firebird)) EndTemporary(root);
            if (_tx == null && Dialect.Oracle && root.Catalog.Refreshes) root = new Ddl(Context(root, null, [], deadline, cancel)).RefreshAll();
            // Or every version would keep all those before it
            root.Follow(null);
            if (_tx == null) database.Commit(root, log, simple && root.Temporary == null);
            else
            {
                _tx.Work = root.Temporary == null ? root : root.With(null);
                _tx.Log = log;
            }
            if (_temporary != null || Dialect.Postgres || Dialect.MySql || Dialect.Oracle || Dialect.Duck || Dialect.Firebird) _temporary = root.Temporary;
            return result;
        }
        catch (Exception ex)
        {
            root?.GiveBack();
            log?.RemoveRange(mark, log.Count - mark);
            if (ex is InsufficientExecutionStackException) throw Err.Make("54001", "The statement is nested too deeply.");
            if (Dialect.Oracle && _tx == null && ex is DnpDbException { ConstraintName: { } name } && WaitsForCommit(name)) throw Err.Make("40002", $"The transaction is rolled back: {ex.Message}").As(2091);
            throw;
        }
        finally
        {
            _writing = writing;
            if (_tx?.Work == null) Release();
        }
    }

    private void Set(SetStatement s)
    {
        switch (s.What)
        {
            case "SCHEMA":
                var name = (string)s.Value!;
                if (Current.Catalog.Schema(name) is { } known) name = known;
                else if (!Current.Catalog.IsInformation(name) && !Dialect.ImplicitSchemas) throw Err.Make("3F000", $"There is no schema {name}.");
                Schema = name;
                break;
            case "TIME ZONE":
                Zone = s.Value is SqlValue v ? v.Kind == Kind.IntervalDT ? Fixed((int)(v.Bits / TimeSpan.TicksPerMinute)) : Dialect.Firebird ? FirebirdText.Zone(v.AsString) : Binder.Zone(v.AsString) : Dialect.Firebird ? TimeZoneInfo.Utc : TimeZoneInfo.Local;
                break;
            case "IDENTITY_INSERT":
                var (table, on) = ((ObjectName, bool))s.Value!;
                if (FindTable(table) is not { } def) throw Binder.NoTable(Current.Catalog, table);
                if (def.IdentityColumn < 0) throw Err.Make("42809", $"Table {def.Name} has no identity column.");
                if (on && IdentityInsert != null && IdentityInsert != def.Id && Current.Catalog.Tables.FirstOrDefault(t => t.Id == IdentityInsert) is { } busy) throw Err.Make("55000", $"IDENTITY_INSERT is ON for table {busy.Name} already.");
                IdentityInsert = on ? def.Id : IdentityInsert == def.Id ? null : IdentityInsert;
                break;
            case "ORACLE": SetOra(((string, string)[])s.Value!); break;
            case "NOCOUNT": NoCount = (bool)s.Value!; break;
            case "XACT_ABORT": AbortsAll = (bool)s.Value!; break;
            case "ISOLATION": _levelGiven = true; _level = s.Value as IsolationLevel? ?? _level; break;
            case "TRANSACTION":
                if (_tx is { Work: null, Snapshot: null } && s.Value is IsolationLevel level) _tx.Level = level;
                else if (_tx == null) _nextLevel = s.Value as IsolationLevel?;
                else throw Err.Make("25001", "SET TRANSACTION must come before the first query of the transaction.");
                break;
        }

        static TimeZoneInfo Fixed(int minutes) => TimeZoneInfo.CreateCustomTimeZone(Convert.Offset(minutes), TimeSpan.FromMinutes(minutes), null, null);
    }

    public void Dispose()
    {
        if (Dialect.MySql) LeaveNames();
        Rollback();
        Disconnected();
        foreach (var name in _names) database.UnlockName(name);
        _names.Clear();
    }
}
