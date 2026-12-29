using System.Collections.Concurrent;
using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>One database, shared by its connections.</summary>
internal sealed class Database(string name, Store? store, Root root)
{
    private volatile Root _committed = root;
    private readonly SemaphoreSlim _writer = new(1, 1);
    private readonly ConcurrentDictionary<PlanKey, Plan> _plans = new();

    public string Name => name;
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
            if (store == null || store.IsCurrent) return _committed;
            lock (_following)
            {
                if (store.IsCurrent) return _committed;
                _committed = store.CatchUp(_committed);
                store.Settle();
                return _committed;
            }
        }
    }

    // ---- One writer at a time

    /// <summary>Whether the lock is held and nothing was committed, so that values taken from sequences are not in the file yet.</summary>
    private bool _open;

    public void Lock(int milliseconds, CancellationToken cancel)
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
                _committed = store!.Begin(_committed);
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
    public void Commit(Root root, List<(int, SqlValue[], bool)>? log)
    {
        if (store == null) { _committed = root.Fork(null); return; }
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

    private readonly record struct PlanKey(Statement Statement, string Types)
    {
        // Statements are records, whose own comparison would walk through the whole tree
        public bool Equals(PlanKey other) => ReferenceEquals(Statement, other.Statement) && Types == other.Types;
        public override int GetHashCode() => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Statement), Types);
    }

    public Plan PlanFor(Statement s, Root root, string schema, SqlType[] types, bool strict)
    {
        var key = new PlanKey(s, schema + "\0" + string.Create(types.Length, types, (span, t) => { for (var i = 0; i < span.Length; i++) span[i] = (char)('A' + (int)t[i].Code + ((int)t[i].Variant << 8)); }));
        if (_plans.TryGetValue(key, out var known) && known.Fits(root)) return known;
        var plan = Plan.Make(s, root, schema, types, strict);
        if (_plans.Count > 2000) _plans.Clear();
        _plans[key] = plan;
        return plan;
    }

    private static readonly ConcurrentDictionary<(string, bool, Dialect), Script> Scripts = new();

    public static Script ScriptFor(string sql, bool strict, Dialect dialect)
    {
        if (Scripts.TryGetValue((sql, strict, dialect), out var script)) return script;
        script = Parser.Parse(sql, dialect, strict);
        // Scripts with data in them are used once
        if (sql.Length > 100_000) return script;
        if (Scripts.Count > 2000) Scripts.Clear();
        return Scripts[(sql, strict, dialect)] = script;
    }
}

/// <summary>A query or data change, ready to run in any transaction as long as the definitions stay the same.</summary>
internal sealed class Plan
{
    public Op? Query { get; private init; }
    public int Slot { get; private init; }
    public Col[] Cols { get; private init; } = [];
    public ChangePlan? Change { get; private init; }
    public int Slots { get; private init; }
    public int Caches { get; private init; }
    private Catalog _catalog = null!;
    private KeyValuePair<int, int>[] _sizes = [];

    public static Plan Make(Statement s, Root root, string schema, SqlType[] types, bool strict)
    {
        var b = new Binder(root, schema, types, strict);
        try
        {
            if (s is QueryStatement q)
            {
                var bound = b.Query(q.Query, null, null);
                return new Plan { Query = bound.Op, Slot = bound.Slot, Cols = bound.Cols, Slots = b.Slots, Caches = b.Caches, _catalog = root.Catalog, _sizes = [.. b.Sizes] };
            }
            var (change, _) = b.Change(s);
            if (change.Output is { Cols.Length: > 0 })
            {
                var shown = b.Shown(change);
                return new Plan { Query = shown.Op, Slot = shown.Slot, Cols = shown.Cols, Slots = b.Slots, Caches = b.Caches, _catalog = root.Catalog, _sizes = [.. b.Sizes] };
            }
            return new Plan { Change = change, Slots = b.Slots, Caches = b.Caches, _catalog = root.Catalog, _sizes = [.. b.Sizes] };
        }
        catch (InsufficientExecutionStackException) { throw Err.Make("54001", "The statement is nested too deeply."); }
    }

    /// <summary>Whether the definitions are the same, and no table has grown so much that another join order may be better.</summary>
    public bool Fits(Root root)
    {
        if (!ReferenceEquals(_catalog, root.Catalog)) return false;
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
    public int Affected => affected;
    public Col[]? Cols => cols;
    public SqlValue[]? Next() => rows!.MoveNext() ? rows.Current : null;
    public void Dispose() => rows?.Dispose();
}

/// <summary>The settings and transaction of one connection.</summary>
internal sealed class Session(Database database, int lockTimeout, bool strict) : ISession
{
    private sealed class Tx
    {
        public IsolationLevel Level;
        /// <summary>For repeatable reads, what the transaction sees.</summary>
        public Root? Snapshot;
        /// <summary>The changes so far.</summary>
        public Root? Work;
        public List<(int, SqlValue[], bool)>? Log;
        public readonly List<(string Name, Root? Work, int Log)> Savepoints = [];
    }

    private Tx? _tx;
    /// <summary>The numbers that this session took last, from an identity column and from sequences, for dialects that ask for them.</summary>
    public long? LastIdentity;
    /// <summary>The table that takes values for its identity column, for SET IDENTITY_INSERT.</summary>
    public int IdentityInsert = -1;
    public readonly Dictionary<(string Schema, string Name), long> LastNumbers = [];
    private bool _locked;
    private IsolationLevel _level = IsolationLevel.ReadCommitted;
    private IsolationLevel? _nextLevel;

    public Database Database => database;
    public bool Strict => strict;
    public Dialect Dialect => database.Dialect;
    public string Schema { get; private set; } = database.Dialect.DefaultSchema;
    public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Local;
    public bool InTransaction => _tx != null;
    public bool Broken => false;

    // ---- Transactions

    private static bool Repeatable(IsolationLevel l) => l is IsolationLevel.RepeatableRead or IsolationLevel.Serializable or IsolationLevel.Snapshot;

    public void Begin(IsolationLevel? level)
    {
        if (_tx != null) throw Err.Make("25001", "A transaction is active already.");
        _tx = new Tx { Level = level ?? _nextLevel ?? _level };
        _nextLevel = null;
    }

    public void Commit()
    {
        if (_tx == null) return;
        try { if (_tx.Work != null) database.Commit(_tx.Work, _tx.Log); }
        finally { End(); }
    }

    public void Rollback() => End();

    private void End()
    {
        _tx = null;
        Release();
    }

    private void Release()
    {
        if (!_locked) return;
        _locked = false;
        database.Unlock();
    }

    public void Save(string name)
    {
        if (_tx == null) throw Err.Make("25P01", "A savepoint needs a transaction.");
        _tx.Savepoints.RemoveAll(s => s.Name == name);
        _tx.Savepoints.Add((name, _tx.Work, _tx.Log?.Count ?? 0));
    }

    public void RollbackTo(string name)
    {
        var i = Savepoint(name);
        var s = _tx!.Savepoints[i];
        _tx.Savepoints.RemoveRange(i + 1, _tx.Savepoints.Count - i - 1);
        _tx.Work = s.Work;
        _tx.Log?.RemoveRange(s.Log, _tx.Log.Count - s.Log);
    }

    public void ReleaseSavepoint(string name)
    {
        var i = Savepoint(name);
        _tx!.Savepoints.RemoveRange(i, _tx.Savepoints.Count - i);
    }

    private int Savepoint(string name)
    {
        var i = _tx?.Savepoints.FindIndex(s => s.Name == name) ?? -1;
        return i >= 0 ? i : throw Err.Make("3B001", $"There is no savepoint {name}.");
    }

    /// <summary>Waits for the write lock without blocking the thread. Execute then finds that it has it.</summary>
    public Task PrepareAsync(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel) =>
        script.Statements[index].Writes && !_locked ? WaitAsync(cancel) : Task.CompletedTask;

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
            if (_tx.Work != null) return _tx.Work;
            return Repeatable(_tx.Level) ? _tx.Snapshot ??= database.Committed : database.Committed;
        }
    }

    public StatementResult Execute(Script script, int index, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel) =>
        Execute(script.Statements[index], values, types, deadline, cancel);

    private StatementResult Execute(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        if (values.Length > 0) values = Dialect.Own(values);
        switch (s)
        {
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
                var text = Plan.Make(e.Inner, Current, Schema, types, strict).Explain();
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => new[] { SqlValue.Str(l) });
                return new StatementResult(-1, [new Col("PLAN", SqlType.VarChar, false)], lines.GetEnumerator());
            }
        }
        if (s.Writes) return Write(s, values, types, deadline, cancel);
        var root = Current;
        var plan = database.PlanFor(s, root, Schema, types, strict);
        var context = Context(root, plan, values, deadline, cancel);
        return new StatementResult(-1, plan.Cols, Rows(plan, context), d => context.Deadline = d, t => context.Cancel = t);
    }

    private Ctx Context(Root root, Plan? plan, SqlValue[] values, long deadline, CancellationToken cancel) => new()
    {
        Root = root, Session = this, Params = values, Rows = new SqlValue[]?[plan?.Slots ?? 0], Cache = new object?[plan?.Caches ?? 0], Now = DateTimeOffset.UtcNow, Cancel = cancel, Deadline = deadline
    };

    private static IEnumerator<SqlValue[]> Rows(Plan plan, Ctx c)
    {
        foreach (var _ in plan.Query!.Run(c)) yield return c.Rows[plan.Slot]!;
    }

    private StatementResult Write(Statement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        if (!_locked)
        {
            database.Lock(lockTimeout, cancel);
            _locked = true;
        }
        var log = _tx?.Log ?? (database.InFile ? [] : null);
        var mark = log?.Count ?? 0;
        try
        {
            if (_tx is { Snapshot: { } seen, Work: null } && !ReferenceEquals(seen, database.Committed))
                throw Err.Make("40001", "Another transaction has changed data since this one began to read. Run the transaction again.");
            var root = (_tx?.Work ?? database.Committed).Fork(log);
            StatementResult result;
            if (s is QueryStatement or InsertStatement or UpdateStatement or DeleteStatement or MergeStatement)
            {
                var plan = database.PlanFor(s, root, Schema, types, strict);
                var c = Context(root, plan, values, deadline, cancel);
                if (plan.Change != null) result = new StatementResult(plan.Change.Execute(c).Count);
                else
                {
                    var rows = new List<SqlValue[]>();
                    using (var e = Rows(plan, c)) while (e.MoveNext()) rows.Add(e.Current);
                    result = new StatementResult(s is ChangeStatement ? rows.Count : -1, plan.Cols, rows.GetEnumerator());
                }
            }
            else
            {
                var (changed, count) = new Ddl(Context(root, null, values, deadline, cancel)).Run(s);
                root = changed;
                if (s is TruncateStatement) root.Truncated = true;
                result = new StatementResult(s is CreateTableStatement { As: not null } ? count : -1);
            }
            if (_tx == null) database.Commit(root, log);
            else
            {
                _tx.Work = root;
                _tx.Log = log;
            }
            return result;
        }
        catch (Exception ex)
        {
            log?.RemoveRange(mark, log.Count - mark);
            if (ex is InsufficientExecutionStackException) throw Err.Make("54001", "The statement is nested too deeply.");
            throw;
        }
        finally
        {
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
                Zone = s.Value is SqlValue v ? v.Kind == Kind.IntervalDT ? Fixed((int)(v.Bits / TimeSpan.TicksPerMinute)) : Binder.Zone(v.AsString) : TimeZoneInfo.Local;
                break;
            case "IDENTITY_INSERT":
                var (table, on) = ((ObjectName, bool))s.Value!;
                if ((Current.Catalog.Find(table.Schema ?? Schema, table.Name) ?? Current.Catalog.Find(Dialect.DefaultSchema, table.Name)) is not TableDef def) throw Binder.NoTable(Current.Catalog, table);
                if (def.IdentityColumn < 0) throw Err.Make("42809", $"Table {def.Name} has no identity column.");
                if (on && IdentityInsert >= 0 && IdentityInsert != def.Id && Current.Catalog.Tables.FirstOrDefault(t => t.Id == IdentityInsert) is { } busy) throw Err.Make("55000", $"IDENTITY_INSERT is ON for table {busy.Name} already.");
                IdentityInsert = on ? def.Id : IdentityInsert == def.Id ? -1 : IdentityInsert;
                break;
            case "NOCOUNT" or "XACT_ABORT": break;
            case "ISOLATION": _level = s.Value as IsolationLevel? ?? _level; break;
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
        Rollback();
        foreach (var name in _names) database.UnlockName(name);
        _names.Clear();
    }
}
