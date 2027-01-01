namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// Runs a batch of T-SQL: statements with variables, conditions, loops, error handling and procedures. It runs to its end at once, and
/// then hands out what its statements gave. That way an error can still lead to a CATCH block after some rows were read.
/// </summary>
internal sealed class Batch(Session session, long deadline, CancellationToken cancel)
{
    private const int MaxLevel = 32;

    /// <summary>The variables of a batch or procedure.</summary>
    private sealed class Frame(SqlValue[] values, SqlType[] types, int depth, string? procedure)
    {
        public readonly SqlValue[] Values = values;
        public readonly SqlType[] Types = types;
        public readonly int Depth = depth;
        public readonly string? Procedure = procedure;
        public int Result;
    }

    /// <summary>An error that ends everything, with no TRY around it.</summary>
    private sealed class Stopped(DnpDbException error) : Exception(error.Message, error) { public DnpDbException Error => error; }

    private readonly List<StatementResult> _results = [];
    private readonly List<string> _messages = [];
    private readonly List<DnpDbException> _errors = [];
    // Rows for INSERT ... EXEC instead of the client
    private List<(SqlValue[] Row, Col[] Cols)>? _captured;
    private int _affected = -1;
    // How deep the procedures are that have a TRY block around what runs
    private readonly List<int> _tries = [];

    public static StatementResult Run(Session session, BatchStatement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel) =>
        new Batch(session, deadline, cancel).Run(s, (SqlValue[])values.Clone(), (SqlType[])types.Clone());

    private StatementResult Run(BatchStatement s, SqlValue[] values, SqlType[] types)
    {
        var f = new Frame(values, types, 0, null);
        Clear(s, f);
        try { Body(s.Body, f); }
        catch (Stopped ex) { Add(ex.Error); }
        finally { session.DropTemporary(name => name[0] == '@'); }
        if (session.Doomed)
        {
            session.Rollback();
            if (_errors.Count == 0) _errors.Add(Err.Make("25P02", "The batch ended with a transaction that could not be committed, so it was rolled back."));
        }
        var last = new StatementResult(_affected) { Messages = _messages.Count > 0 ? [.. _messages] : [] };
        if (_errors.Count > 0)
        {
            last.Failure = _errors.Count == 1 ? _errors[0] : _errors[0].With(string.Join(Environment.NewLine, _errors.Select(e => e.Message)));
            last.Failure.EndsBatch = true;
        }
        else last.Outputs = Array.ConvertAll(s.Assigned, i => (i, f.Values[i], f.Types[i]));
        _results.Add(last);
        for (var i = 0; i < _results.Count - 1; i++)
        {
            var next = _results[i + 1];
            _results[i].More = () => next;
        }
        return _results[0];
    }

    private static void Clear(BatchStatement s, Frame f)
    {
        foreach (var (slot, type) in s.Variables) if (slot < f.Types.Length && f.Types[slot].IsNull) (f.Values[slot], f.Types[slot]) = (SqlValue.Null, type);
    }

    private void Add(DnpDbException ex) => _errors.Add(ex);

    // After an error the client gets no further rows
    private void Emit(StatementResult r)
    {
        if (_errors.Count > 0 || _captured != null) return;
        r.Messages = _messages.Count > 0 ? [.. _messages] : [];
        _messages.Clear();
        _results.Add(r);
    }

    private void Count(int affected)
    {
        if (affected >= 0 && !session.NoCount && _captured == null) _affected = Math.Max(_affected, 0) + affected;
    }

    private void Tick()
    {
        if (cancel.IsCancellationRequested || deadline != 0 && Environment.TickCount64 > deadline) throw Ctx.Cancelled();
    }

    // ---- Statements

    private Jump Body(List<Statement> body, Frame f)
    {
        foreach (var s in body)
            if (Step(s, f) is not Jump.None and var jump) return jump;
        return Jump.None;
    }

    private Jump Step(Statement s, Frame f)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        Tick();
        try
        {
            var jump = Do(s, f);
            // Reading @@ERROR in the condition of IF gives that of the statement before
            if (s is not (NoStatement or BlockStatement or TryStatement or IfStatement or WhileStatement or CallStatement or JumpStatement)) session.LastError = 0;
            return jump;
        }
        catch (DnpDbException ex) when (ex.SqlState != "57014")
        {
            ex.Locate(s.Line, f.Procedure, f.Depth > 0);
            session.LastError = ex.Number;
            session.RowCount = 0;
            var ends = session.AbortsOn(ex);
            if (SqlServerErrors.IsCompiling(ex) && ex.Depth < 0) ex.Depth = f.Depth;
            if (_tries.Exists(d => d != ex.Depth))
            {
                if (ends && session.InTransaction) session.Doomed = true;
                throw;
            }
            if (ends) session.Rollback();
            if (ends || !SqlServerErrors.Continues(ex)) throw new Stopped(ex);
            Add(ex);
            return Jump.None;
        }
    }

    private Jump Do(Statement s, Frame f)
    {
        switch (s)
        {
            case NoStatement: return Jump.None;
            case BlockStatement x: return Body(x.Body, f);
            case AssignStatement x:
            {
                var (value, type) = Value(x.Value, f);
                Set(f, x.Slot, value, type);
                session.RowCount = 1;
                return Jump.None;
            }
            case IfStatement x:
            {
                var yes = IsTrue(x.Condition, f);
                (session.RowCount, session.LastError) = (0, 0);
                return yes ? Step(x.Then, f) : x.Else == null ? Jump.None : Step(x.Else, f);
            }
            case WhileStatement x:
                while (IsTrue(x.Condition, f))
                {
                    Tick();
                    (session.RowCount, session.LastError) = (0, 0);
                    var jump = Step(x.Body, f);
                    if (jump == Jump.Return) return jump;
                    if (jump == Jump.Break) break;
                }
                return Jump.None;
            case JumpStatement x:
                if (x.Value != null) f.Result = Value(x.Value, f).Value is { IsNull: false } v ? (int)Convert.Cast(v, SqlType.Integer).Bits : 0;
                return x.Jump;
            case TryStatement x: return Try(x, f);
            case PrintStatement x:
                _messages.Add(Text(x.Value, f) ?? " ");
                session.RowCount = 0;
                return Jump.None;
            case ThrowStatement x: throw Thrown(x, f);
            case RaiseStatement x: Raise(x, f); return Jump.None;
            case WaitStatement x: Wait(x, f); return Jump.None;
            case CallStatement x: Call(x, f); return Jump.None;
            case InsertCallStatement x: InsertRows(x, f); return Jump.None;
            case BatchStatement x: return Body(x.Body, f);
        }
        Execute(s, f);
        return Jump.None;
    }

    private void Execute(Statement s, Frame f)
    {
        // DECLARE @t TABLE in a loop makes it once
        if (s is CreateTableStatement { Name.Name: ['@', ..] } made && session.FindTable(made.Name) != null) return;
        using var r = session.Execute(s, f.Values, f.Types, deadline, cancel);
        if (r.Cols == null) { Count(r.Affected); if (s is not (SetStatement or TransactionStatement)) session.RowCount = Math.Max(r.Affected, 0); else session.RowCount = 0; return; }
        var rows = new List<SqlValue[]>();
        // A query that only sets variables shows nothing
        var silent = s is QueryStatement { Query.Body: SelectBody { Items: [{ E: AssignExpr }, ..] } };
        try { while (r.Next() is { } row) rows.Add(row); }
        catch (DnpDbException) when (!silent && rows.Count > 0) { Shown(); throw; }
        session.RowCount = rows.Count;
        // Variables without a type, which are parameters of the command, take that of their value
        if (silent)
            foreach (var (item, i) in ((SelectBody)((QueryStatement)s).Query.Body).Items.Select((x, i) => (x, i)))
                if (item.E is AssignExpr a && f.Types[a.Slot].IsNull) f.Types[a.Slot] = r.Cols[i].Type;
        if (s is ChangeStatement) Count(rows.Count);
        if (!silent) Shown();

        void Shown()
        {
            _captured?.AddRange(rows.Select(row => (row, r.Cols!)));
            Emit(new StatementResult(-1, r.Cols, rows.GetEnumerator()));
        }
    }

    // ---- Values

    private (SqlValue Value, SqlType Type) Value(QueryStatement q, Frame f)
    {
        using var r = session.Execute(q, f.Values, f.Types, deadline, cancel);
        return (r.Next() is { } row ? row[0] : SqlValue.Null, r.Cols![0].Type);
    }

    private bool IsTrue(QueryStatement q, Frame f) => Value(q, f).Value is { IsNull: false, Bits: 1 };

    private string? Text(QueryStatement q, Frame f)
    {
        var (value, type) = Value(q, f);
        return value.IsNull ? null : Converted(value, type, SqlType.VarChar).AsString;
    }

    private static SqlValue Converted(in SqlValue v, SqlType from, SqlType to) =>
        v.IsNull || to.IsNull || !SqlServerTypes.Changes(from, to) ? v : SqlServerTypes.Implicit(from, to) ? SqlServerText.Convert(v, from, to, -1) : throw Err.Make("42804", $"{from} cannot become {to} without a CAST.");

    private static void Set(Frame f, int slot, in SqlValue v, SqlType type)
    {
        // A parameter whose type the client did not say takes that of the value
        if (f.Types[slot].IsNull) f.Types[slot] = type;
        f.Values[slot] = Converted(v, type, f.Types[slot]).Marked(Dialect.SqlServer.Strings);
    }

    // ---- Errors

    private Jump Try(TryStatement x, Frame f)
    {
        DnpDbException error;
        _tries.Add(f.Depth);
        try { return Body(x.Body, f); }
        catch (DnpDbException ex) when (ex.SqlState != "57014" && ex.Depth != f.Depth) { error = ex; }
        finally { _tries.RemoveAt(_tries.Count - 1); }
        var before = session.Handled;
        session.Handled = new HandledError(error, error.Line, error.Procedure);
        try { return Body(x.Handler, f); }
        finally { session.Handled = before; }
    }

    private DnpDbException Thrown(ThrowStatement x, Frame f)
    {
        if (x.Parts == null) return session.Handled?.Error.Again() ?? Err.Syntax("THROW without arguments belongs into a CATCH block.", -1);
        var number = Convert.Cast(Value(x.Parts[0], f).Value, SqlType.Integer).Bits;
        if (number < 50000) return Err.Make("22023", $"The number of an error must be 50000 or more, not {number}.");
        return DnpDbException.Raised((int)number, Text(x.Parts[1], f) ?? "", 16, (int)Convert.Cast(Value(x.Parts[2], f).Value, SqlType.Integer).Bits, false);
    }

    private void Raise(RaiseStatement x, Frame f)
    {
        var values = x.Parts.Select(p => Value(p, f)).ToArray();
        var severity = (int)Convert.Cast(values[1].Value, SqlType.Integer).Bits;
        var state = values[2].Value.IsNull ? 1 : (int)Convert.Cast(values[2].Value, SqlType.Integer).Bits;
        var number = values[0].Value.Kind == Kind.Integer ? (int)values[0].Value.Bits : 50000;
        var text = SqlServerErrors.Format(values[0].Value.Kind == Kind.Integer ? $"Error {number}, severity {severity}, state {state} was raised, but no message with that error number was found." : values[0].Value.IsNull ? "" : values[0].Value.AsString,
            [.. values[3..].Select(v => v.Value)]);
        if (severity > 10) throw DnpDbException.Raised(number, text, severity, state, true);
        _messages.Add(text);
        session.RowCount = 0;
    }

    private void Wait(WaitStatement x, Frame f)
    {
        var (value, type) = Value(x.Delay, f);
        var time = value.IsNull ? 0 : type.IsDateTime ? value.Bits % TimeSpan.TicksPerDay : Converted(value, type, new SqlType(SqlTypeCode.Time, -1, 3)).Bits;
        var milliseconds = time / TimeSpan.TicksPerMillisecond;
        if (deadline != 0) milliseconds = Math.Min(milliseconds, Math.Max(0, deadline - Environment.TickCount64) + 1);
        cancel.WaitHandle.WaitOne((int)milliseconds);
        Tick();
        session.RowCount = 0;
    }

    // ---- Procedures

    private void Call(CallStatement x, Frame f)
    {
        if (x.Source != null && !x.NamesProcedure)
        {
            // EXEC ('...')
            if (Text(x.Source, f) is { } sql) Invoke(Database.DynamicFor(sql, null), [], f, null);
            return;
        }
        var name = x.Name;
        if (name == null && (Text(x.Source!, f) is var text && text == null || (name = Parser.TryName(text, session.Dialect)) == null)) throw Err.Make("42P01", $"There is no procedure '{text}'.", x.Pos).As(2812);
        var result = 0;
        if (session.FindProcedure(name!) is { } p) result = Invoke(p.Parsed, Arguments(x, f), f, p);
        else if (SystemProcedure(name!.Name.ToLowerInvariant(), x, f) is { } own) result = own;
        else throw Err.Make("42P01", $"There is no procedure {name}.", x.Pos).As(2812);
        if (x.Result >= 0) Set(f, x.Result, SqlValue.Int(result), SqlType.Integer);
    }

    private readonly record struct Given(string? Name, SqlValue Value, SqlType Type, bool Default, int Slot);

    private List<Given> Arguments(CallStatement x, Frame f) => x.Arguments.ConvertAll(a =>
    {
        if (a.Value == null) return new Given(a.Name, SqlValue.Null, SqlType.Null, true, -1);
        var (value, type) = Value(a.Value, f);
        return new Given(a.Name, value, type, false, a.Slot);
    });

    /// <summary>Runs a procedure in a frame of its own, and gives its result.</summary>
    private int Invoke(Procedure p, List<Given> arguments, Frame caller, ProcedureDef? def)
    {
        if (session.Level >= MaxLevel) throw Err.Make("54001", $"Procedures call each other more than {MaxLevel} levels deep.");
        var what = def == null ? "The statement" : $"Procedure {def.Name}";
        var f = new Frame(new SqlValue[p.Slots], new SqlType[p.Slots], caller.Depth + 1, def?.Name ?? caller.Procedure);
        Array.Fill(f.Types, SqlType.Null);
        Array.Fill(f.Values, SqlValue.Null);
        Clear(p.Body, f);
        if (arguments.Count > p.Parameters.Count) throw Err.Make("07001", $"{what} takes {p.Parameters.Count} argument(s), not {arguments.Count}.").As(8144);
        foreach (var a in arguments) if (a.Name != null && !p.Parameters.Exists(q => Same(q.Name, a.Name))) throw Err.Make("07001", $"@{a.Name} is not a parameter of {what}.").As(8145);
        for (var i = 0; i < p.Parameters.Count; i++)
        {
            var q = p.Parameters[i];
            f.Types[q.Slot] = q.Type;
            var at = arguments.FindIndex(a => a.Name == null ? arguments.IndexOf(a) == i : Same(a.Name, q.Name));
            if (at >= 0 && !arguments[at].Default)
            {
                if (arguments[at].Slot >= 0 && !q.Output) throw Err.Make("07001", $"The parameter @{q.Name} is no OUTPUT parameter.").As(8162);
                Set(f, q.Slot, arguments[at].Value, arguments[at].Type);
            }
            else if (q.Default != null) { var (value, type) = Value(q.Default, f); Set(f, q.Slot, value, type); }
            else throw Err.Make("07001", $"{what} expects the parameter @{q.Name}, which was not given.");
        }

        var state = session.Enter(def);
        var transactions = session.TransactionCount;
        try { Body(p.Body.Body, f); }
        finally { session.Leave(state); }
        for (var i = 0; i < p.Parameters.Count; i++)
        {
            var q = p.Parameters[i];
            var at = arguments.FindIndex(a => a.Name == null ? arguments.IndexOf(a) == i : Same(a.Name, q.Name));
            if (at >= 0 && arguments[at].Slot >= 0) Set(caller, arguments[at].Slot, f.Values[q.Slot], q.Type);
        }
        if (def != null && session.TransactionCount != transactions && !session.Doomed)
        {
            var ex = Err.Make("25000", $"The number of open transactions was {transactions} before {what} and is {session.TransactionCount} after it.");
            if (_tries.Count > 0) throw ex;
            session.LastError = ex.Number;
            Add(ex);
        }
        return f.Result;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // ---- INSERT ... EXEC

    private void InsertRows(InsertCallStatement x, Frame f)
    {
        if (_captured != null) throw Err.Make("0A000", "INSERT ... EXEC cannot be inside another one.").As(8164);
        List<(SqlValue[] Row, Col[] Cols)> rows = [];
        _captured = rows;
        try { Call(x.Call, f); }
        finally { _captured = null; }
        if (rows.Count == 0) { Count(0); session.RowCount = 0; return; }
        var values = rows.ConvertAll(r => r.Cols.Select((c, i) => (Expr)new LiteralExpr(r.Row[i], c.Type)).ToList());
        Execute(x.Insert with { Source = new Query(new ValuesBody(values)) }, f);
    }

    // ---- Procedures that are part of SQL Server

    private int? SystemProcedure(string name, CallStatement x, Frame f)
    {
        switch (name)
        {
            case "sp_executesql":
            {
                var given = Arguments(x, f);
                if (given.Count == 0) throw Err.Make("07001", "sp_executesql expects a statement.");
                var sql = String(given[0]);
                if (sql == null) return 0;
                return Invoke(Database.DynamicFor(sql, given.Count > 1 ? String(given[1]) : null), given.Count > 2 ? given[2..] : [], f, null);
            }
            case "sp_rename":
            {
                var given = Arguments(x, f);
                if (given.Count < 2 || Parser.TryName(String(given[0]) ?? "", session.Dialect) is not { } from) throw Err.Make("22023", "sp_rename takes what to rename, the new name, and what kind of thing it is.");
                Execute(session.Renaming(from, String(given[0])!, String(given[1])!, given.Count > 2 ? String(given[2])?.ToUpperInvariant() : null), f);
                _messages.Add("Caution: Changing any part of an object name could break scripts and stored procedures.");
                return 0;
            }
            case "sp_addextendedproperty" or "sp_updateextendedproperty" or "sp_dropextendedproperty" or "sp_updatestats" or "sp_recompile" or "sp_refreshview" or "sp_settriggerorder" or "sp_tableoption" or "sp_set_session_context":
                Arguments(x, f);
                return 0;
            case "sp_msforeachtable":
            {
                var sql = String(Arguments(x, f) is [var first, ..] ? first : throw Err.Make("07001", "sp_MSforeachtable expects a statement."));
                foreach (var t in session.Tables())
                    Invoke(Database.DynamicFor(sql!.Replace("?", $"[{t.Schema}].[{t.Name}]"), null), [], f, null);
                return 0;
            }
        }
        return null;
        static string? String(Given g) => g.Value.IsNull ? null : g.Value.Kind == Kind.String ? g.Value.AsString : g.Value.ToString();
    }
}
