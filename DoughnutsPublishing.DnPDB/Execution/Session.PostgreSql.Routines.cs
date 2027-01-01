using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What functions of PostgreSQL need of the session: statements within a statement, going back after an error, messages and cursors.</summary>
internal sealed partial class Session
{
    // ---- Statements within a statement

    /// <summary>Runs a statement of a function on the data of the statement that called it. All rows are read, up to a limit.</summary>
    public (int Count, Col[]? Cols, List<SqlValue[]> Rows) Nested(Statement s, Ctx outer, SqlValue[] values, SqlType[] types, string key, Root? seen, int limit)
    {
        var root = outer.Root;
        if (s.Writes && seen != null) throw Err.Make("0A000", "A function that is not VOLATILE cannot change data.");
        Ctx c;
        switch (s)
        {
            case QueryStatement or ChangeStatement:
            {
                var plan = database.PlanFor(s, root, SearchPath, types, strict, key, Dialect.MySql && !FullGroupBy);
                if (Dialect.MySql && (plan.Writes || plan.Change != null) && !_writing) throw new NeedsWriting();
                if (Dialect.MySql && plan.Change != null) CheckFree(plan.Change);
                if (Dialect.Oracle) CheckChanging(plan);
                c = Within(plan);
                // What it reads must not change under it
                if (plan.Writes || plan.First.Length > 0 || Dialect.Firebird && plan.Calls && _writing) c.Before = root.Freeze();
                else c.Before = seen;
                if (plan.First.Length > 0)
                {
                    c.Late = [];
                    foreach (var op in plan.First) foreach (var _ in op.Run(c)) { }
                }
                var rows = new List<SqlValue[]>();
                var count = 0;
                if (plan.Change != null) count = plan.Change.Execute(c).Count;
                else
                    foreach (var _ in plan.Query!.Run(c))
                    {
                        rows.Add(c.Rows[plan.Slot]!);
                        if (rows.Count >= limit) break;
                    }
                foreach (var check in c.Late ?? []) check();
                return plan.Change != null ? (count, null, rows) : (rows.Count, plan.Cols, rows);
            }
            case CallRoutineStatement or DoStatement: return Call(s, Within(null), values, types);
            case NoStatement: return (0, null, []);
            case SetStatement set:
                if (set.What is not ("PARAMETER" or "RESET ALL" or "CONSTRAINTS" or "TIME ZONE")) throw Err.Make("2D000", "This cannot be set in a function.");
                SetPg(set);
                return (0, null, []);
            case TransactionStatement t: End(t.Action, root); return (0, null, []);
            case ExplainStatement: throw Err.Unsupported("EXPLAIN in a function");
            default:
            {
                if (Dialect.MySql && !_writing) throw new NeedsWriting();
                var (changed, rows) = new Ddl(Within(null)).Run(s);
                if (s is TruncateStatement) changed.Truncated = true;
                root.Become(changed);
                return (rows, null, []);
            }
        }

        Ctx Within(Plan? plan) => new()
        {
            Fit = !Dialect.MySql || plan?.Change == null ? Fit.Loose : !IsStrict || s is ChangeStatement { Ignores: true } ? Fit.Nearest : Fit.Strict, Tables = plan?.Tables ?? [],
            Types = types, Root = root, Session = this, Params = values, Rows = new SqlValue[]?[plan?.Slots ?? 0], Cache = new object?[plan?.Caches ?? 0], Now = outer.Now, Cancel = outer.Cancel, Deadline = outer.Deadline, Frame = _frame
        };
    }

    /// <summary>CALL and DO.</summary>
    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) Call(Statement s, Ctx c, SqlValue[] values, SqlType[] types)
    {
        if (s is DoStatement d)
        {
            Invocation.Procedure(new Routine(d.Routine, c.Root, SearchPath), c, [], SqlType.Null);
            return (0, null, []);
        }
        var b = new Binder(c.Root, SearchPath, types, false) { Names = s.Names };
        var m = b.Procedure(((CallRoutineStatement)s).Call, out var args);
        var own = new Ctx { Root = c.Root, Session = this, Params = values, Rows = new SqlValue[]?[b.Slots], Cache = new object?[b.Caches], Now = c.Now, Cancel = c.Cancel, Deadline = c.Deadline };
        var made = Invocation.Procedure(m.Routine, c, Array.ConvertAll(b.Arguments(m, args), a => a.Eval(own)), m.Element);
        if (made.Length == 0) return (0, null, []);
        return (1, [.. m.Routine.Outputs.Select((p, i) => new Col(p.Name ?? $"column{i + 1}", m.Routine.Outgoing(m.Element)[i]))], [made]);
    }

    // Whether CALL or DO needs the write lock
    private bool CallsWriter(Statement s, Root root, SqlType[] types) =>
        (s is DoStatement d ? new Routine(d.Routine, root, SearchPath) : new Binder(root, SearchPath, types, false).Procedure(((CallRoutineStatement)s).Call, out _).Routine).Writes(root);

    private StatementResult CallPg(Statement s, Root root, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var (_, cols, rows) = Call(s, Context(root, null, values, deadline, cancel, types), values, types);
        return cols == null ? new StatementResult(-1) : new StatementResult(-1, cols, rows.GetEnumerator());
    }

    // How deep functions are in each other. A thread has only room for some of them.
    private int _depth;
    private const int DeepestCall = 3000;

    public T Deeper<T>(Func<T> run)
    {
        if (_depth >= DeepestCall) throw Err.Make("54001", "The functions call each other too deeply.");
        _depth++;
        try
        {
            if (_depth % 32 != 0 && RuntimeHelpers.TryEnsureSufficientExecutionStack()) return run();
            T result = default!;
            ExceptionDispatchInfo? error = null;
            var thread = new Thread(() =>
            {
                try { result = run(); }
                catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            }, 16 << 20) { IsBackground = true };
            thread.Start();
            thread.Join();
            error?.Throw();
            return result;
        }
        finally { _depth--; }
    }

    // ---- Transactions of procedures

    /// <summary>How many blocks with an EXCEPTION are around the statement that runs.</summary>
    public int Guards { get; set; }
    /// <summary>How many trigger functions are running inside each other.</summary>
    public int Triggers { get; set; }
    // The version that CALL or DO works on, if it may commit
    private Root? _committing;

    // COMMIT and ROLLBACK in a procedure
    private void End(TxAction action, Root root)
    {
        if (action is not (TxAction.Commit or TxAction.Rollback)) throw Err.Unsupported("SAVEPOINT in a function");
        if (!ReferenceEquals(_committing, root) || Guards > 0 || _tx != null) throw Err.Make("2D000", $"{(action == TxAction.Commit ? "COMMIT" : "ROLLBACK")} can only be used in a procedure or DO that runs outside a transaction and not in a block with an EXCEPTION.");
        if (action == TxAction.Commit)
        {
            if (root.Temporary != null) EndTemporary(root);
            database.Commit(root, root.Log);
            _temporary = root.Temporary?.Freeze();
        }
        else root.Restore(_temporary == null ? database.Committed : database.Committed.With(_temporary));
        root.Log?.Clear();
        // What is committed must not change any more
        root.Freeze();
        root.Truncated = false;
        _cursors.Clear();
    }

    // What COMMIT does to temporary tables
    private static void EndTemporary(Root root)
    {
        foreach (var t in root.Temporary!.Catalog.Tables.ToList())
            if (t.OnCommit == "DELETE") root.TableForWrite(t.Id).Clear();
            else if (t.OnCommit == "DROP") root.Temporary = Ddl.Without(root.Temporary, t);
    }

    // ---- Going back after an error

    public sealed record Before(Root Root, int Log, int Checks, ImmutableDictionary<string, string> Settings);
    public Before Mark(Root root) => new(root.Freeze(), root.Log?.Count ?? 0, _tx?.Checks.Count ?? 0, _settings);

    public void Back(Before b, Root root)
    {
        root.Restore(b.Root);
        root.Log?.RemoveRange(b.Log, root.Log.Count - b.Log);
        _tx?.Checks.RemoveRange(b.Checks, _tx.Checks.Count - b.Checks);
        Back(b.Settings);
    }

    public void Back(ImmutableDictionary<string, string> settings)
    {
        if (ReferenceEquals(_settings, settings)) return;
        _settings = settings;
        Apply();
    }

    /// <summary>The settings of a function hold until it ends. Gives those from before, or null if it has none.</summary>
    public ImmutableDictionary<string, string>? With(List<(string Name, string? Value)> settings)
    {
        if (settings.Count == 0) return null;
        var before = _settings;
        foreach (var (name, value) in settings) _settings = value == null ? _settings : _settings.SetItem(name, value);
        Apply();
        return before;
    }

    // ---- Messages

    private readonly List<string> _messages = [];
    private static readonly string[] Levels = ["DEBUG", "LOG", "NOTICE", "WARNING", "EXCEPTION"];

    /// <summary>RAISE NOTICE and the like, if client_min_messages lets it through.</summary>
    public void Tell(string level, string message)
    {
        var wanted = Array.IndexOf(Levels, _settings["client_min_messages"].ToUpperInvariant() is var w && w.StartsWith("DEBUG", StringComparison.Ordinal) ? "DEBUG" : w == "ERROR" ? "EXCEPTION" : w);
        if (level == "INFO" || Array.IndexOf(Levels, level) >= wanted) _messages.Add(message);
    }

    private StatementResult Told(StatementResult r)
    {
        if (_messages.Count == 0) return r;
        r.Messages = [.. _messages];
        _messages.Clear();
        return r;
    }

    // ---- Cursors, which last as long as the transaction

    public sealed class Portal(Col[] cols, List<SqlValue[]> rows)
    {
        public Col[] Cols => cols;
        public List<SqlValue[]> Rows => rows;
        public int At;
    }

    private readonly Dictionary<string, Portal> _cursors = [];
    private int _unnamed;

    public Portal Cursor(string name) => _cursors.GetValueOrDefault(name) ?? throw Err.Make("34000", $"There is no open cursor \"{name}\".");
    public void CheckFree(string name) { if (_cursors.ContainsKey(name)) throw Err.Make("42P03", $"The cursor \"{name}\" is open already."); }
    public string Open(string? name, Col[] cols, List<SqlValue[]> rows)
    {
        name ??= $"<unnamed portal {++_unnamed}>";
        _cursors[name] = new Portal(cols, rows);
        return name;
    }
    public void Close(string name) { if (!_cursors.Remove(name)) throw Err.Make("34000", $"There is no open cursor \"{name}\"."); }
}
