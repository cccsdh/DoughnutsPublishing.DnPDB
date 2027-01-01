namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What PSQL needs of the session.</summary>
internal sealed partial class Session
{
    /// <summary>A program that only read until now wants to change something.</summary>
    public void NeedWriting()
    {
        if (!_writing && _tx is not { Work: not null } && _alone == null) throw new NeedsWriting();
    }

    // EXECUTE BLOCK and EXECUTE PROCEDURE of a client
    private StatementResult RunPsql(FbRunStatement s, Ctx c, SqlValue[] values, SqlType[] types)
    {
        var (count, cols, rows) = RunPsql(s, new PsRun(this, c, values, c.Deadline, c.Cancel) { Types = types });
        return cols == null ? new StatementResult(count) : new StatementResult(-1, cols, rows.GetEnumerator());
    }

    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) RunPsql(FbRunStatement s, PsRun run)
    {
        var p = s.Program(run.Outer?.Root ?? Seen, run.Types);
        var before = _frame;
        _frame = null;
        try
        {
            if (p.IsBlock)
            {
                var f = p.Proc.Call(run, null, [], long.MaxValue);
                return (run.Changed, p.Proc.Outs.Length == 0 ? null : p.Proc.Cols, f.Rows ?? []);
            }
            var own = new PsFrame(p.Level, null, run);
            var made = p.Proc.One(run, null, Array.ConvertAll(p.Arguments, own.Eval));
            return (0, p.Proc.Outs.Length == 0 ? null : p.Proc.Cols, p.Proc.Outs.Length == 0 ? [] : [made]);
        }
        finally { _frame = before; }
    }

    /// <summary>Runs a statement of a program. All rows are read, up to a limit.</summary>
    public (int Count, Col[]? Cols, List<SqlValue[]> Rows) StepFb(Statement s, PsFrame f, int limit) => StepFb(s, f, f.Run, f.Run.Parameters, f.Run.Types, limit);

    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) StepFb(Statement s, PsFrame? f, PsRun run, SqlValue[] values, SqlType[] types, int limit)
    {
        var before = _frame;
        _frame = f;
        try
        {
            if (run.Outer is { } outer)
            {
                if ((s.Writes || s is not QueryStatement) && !_writing) throw new NeedsWriting();
                return Nested(s, outer, values, types, null!, null, limit);
            }
            using var r = Execute(s, values, types, run.Deadline, run.Cancel);
            if (r.Cols is not { Length: > 0 }) return (r.Affected, null, []);
            var rows = new List<SqlValue[]>();
            while (rows.Count < limit && r.Next() is { } row) rows.Add(row);
            return (rows.Count, r.Cols, rows);
        }
        catch (DnpDbException ex) { throw FirebirdErrors.Translated(ex, s is not (QueryStatement or ChangeStatement)); }
        catch (InsufficientExecutionStackException) { throw Err.Make("54001", "The statement is nested too deeply.").As(335544663); }
        finally { _frame = before; }
    }

    /// <summary>EXECUTE STATEMENT.</summary>
    public (int Count, Col[]? Cols, List<SqlValue[]> Rows) DynamicFb(string sql, List<string>? names, SqlValue[] given, SqlType[] known, PsFrame f, int limit, bool alone)
    {
        Script script;
        try { script = Database.ScriptFor(sql, strict, Dialect); }
        catch (DnpDbException ex) { throw FirebirdErrors.Translated(ex); }
        if (script.Statements.Count != 1) throw FirebirdErrors.Wrong("EXECUTE STATEMENT takes one statement");
        var s = script.Statements[0];
        if (s is TransactionStatement) throw Err.Make("42000", "Explicit transaction control is not allowed").As(335544986);
        var (values, types) = (new SqlValue[script.Parameters.Count], new SqlType[script.Parameters.Count]);
        if (names == null && given.Length != values.Length) throw Err.Make("42000", "Input parameters mismatch").As(335544927);
        if (names?.Find(n => !script.Parameters.Exists(p => string.Equals(n, p, StringComparison.OrdinalIgnoreCase))) is { } unused) throw Err.Make("42000", $"Input parameter '{unused}' is not used in SQL query text").As(335545253);
        for (var i = 0; i < values.Length; i++)
        {
            var at = names == null ? i : names.FindIndex(n => string.Equals(n, script.Parameters[i], StringComparison.OrdinalIgnoreCase));
            if (at < 0) throw Err.Make("42000", $"Input parameter '{script.Parameters[i]}' has no value set").As(335544929);
            (values[i], types[i]) = (given[at], known[at]);
        }
        // What is defined in a transaction of its own would not be known to the one that waits
        if (!alone || s is not (QueryStatement or ChangeStatement or FbRunStatement)) return Run(f.Run);
        (int Count, Col[]? Cols, List<SqlValue[]> Rows) made = default;
        Alone(f.Run, run =>
        {
            made = Run(run);
            Commit();
            return SqlValue.Null;
        });
        return made;

        (int Count, Col[]? Cols, List<SqlValue[]> Rows) Run(PsRun run) =>
            s is FbRunStatement block ? RunPsql(block, new PsRun(this, run.Outer, values, run.Deadline, run.Cancel) { Types = types, Depth = run.Depth }) : StepFb(s, null, run, values, types, limit);
    }

    // What autonomous transactions have committed meanwhile, which going back must not lose
    private readonly List<Dictionary<int, Dictionary<long, SqlValue[]?>>> _shared = [];

    /// <summary>Remembers what there is now. What comes back goes back to it.</summary>
    public Action? Here(PsRun run)
    {
        if (run.Outer is not { } outer)
        {
            if (_tx == null) return null;
            var start = StartHere();
            return () => BackTo(start);
        }
        if (!_writing) return null;
        var (mark, known) = (Mark(outer.Root), _shared.Count);
        return () =>
        {
            Back(mark, outer.Root);
            foreach (var changes in _shared.Skip(known)) foreach (var (table, rows) in changes) outer.Root.TableForWrite(table).Apply(rows);
        };
    }
}
