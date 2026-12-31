namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What programs of MySQL need of the session: their statements, the sql_mode that they were made with, and prepared statements.</summary>
internal sealed partial class Session
{
    /// <summary>The errors whose handlers run.</summary>
    public Stack<DnpDbException> Handling { get; } = [];
    private readonly List<ProgramDef> _programs = [];
    // The tables that the statements around a function or trigger use, which it cannot change
    private readonly List<int[]> _busy = [];
    // Whether a statement runs that can change data
    private bool _writing;

    /// <summary>A function that turns out to change data, while its statement only reads.</summary>
    private sealed class NeedsWriting : Exception;

    /// <summary>The data that the next statement sees.</summary>
    public Root Seen => _temporary == null ? Current : Current.With(_temporary);

    /// <summary>For a function that a client calls without a query.</summary>
    public Ctx ContextMy(Ctx? outer, long deadline, CancellationToken cancel) => outer ?? Context(Seen.Fork(null), null, [], deadline, cancel);

    // ---- Entering a program

    public sealed record Entered(string Schema, string Mode);

    public Entered Enter(ProgramDef p)
    {
        var again = _programs.Count(o => o == p);
        if (again > 0 && p.Kind != MyProgram.Procedure) throw Err.Make("HY000", "Recursive stored functions and triggers are not allowed.").As(1424);
        if (again > 0 && again > SettingMy("max_sp_recursion_depth").Bits)
            throw Err.Make("HY000", $"Recursive limit {SettingMy("max_sp_recursion_depth").Bits} (as set by the max_sp_recursion_depth variable) was exceeded for routine {p.Name}.").As(1456);
        var before = new Entered(_schema, _mode);
        if (_mode != p.Mode) SetMode(p.Mode);
        _schema = p.Schema;
        _programs.Add(p);
        return before;
    }

    public void Leave(Entered before)
    {
        _programs.RemoveAt(_programs.Count - 1);
        if (_mode != before.Mode) SetMode(before.Mode);
        _schema = before.Schema;
    }

    public sealed record Kept(long LastInsertId, long RowCount, long FoundRows, DnpDbException? Failed);

    /// <summary>Begins a function or trigger, within a statement that uses some tables.</summary>
    public Kept Aside(int[] tables)
    {
        _busy.Add(tables);
        return new Kept(LastInsertId, RowCount, FoundRows, FailedMy);
    }

    public void Return(Kept before)
    {
        _busy.RemoveAt(_busy.Count - 1);
        (LastInsertId, RowCount, FoundRows, FailedMy) = (before.LastInsertId, before.RowCount, before.FoundRows, before.Failed);
    }

    private void CheckFree(ChangePlan change)
    {
        foreach (var t in change.Changed)
            if (_busy.Exists(b => Array.IndexOf(b, t.Id) >= 0))
                throw Err.Make("HY000", $"Can't update table '{t.Name}' in stored function/trigger because it is already used by statement which invoked this stored function/trigger.").As(1442);
    }

    // ---- Statements

    /// <summary>Runs a statement of a program, on the data of the statement around it or by itself. Expressions are quiet: they leave no trace.</summary>
    public (int Count, Col[]? Cols, List<SqlValue[]> Rows) StepMy(Statement s, Ctx? outer, SqlValue[] values, SqlType[] types, string key, int limit, bool quiet, long deadline, CancellationToken cancel)
    {
        if (outer != null)
        {
            var made = Nested(s, outer, values, types, key, null, limit);
            if (!quiet) (RowCount, FailedMy) = (made.Cols == null ? made.Count : -1, null);
            return made;
        }
        using var r = quiet ? Execute(s, values, types, deadline, cancel) : RunMy(s, values, types, deadline, cancel);
        if (r.Cols == null) { FailedMy = null; return (r.Affected, null, []); }
        var rows = new List<SqlValue[]>();
        while (rows.Count < limit && r.Next() is { } row) rows.Add(row);
        if (!quiet) FailedMy = null;
        return (rows.Count, r.Cols, rows);
    }

    public DnpDbException Noted(DnpDbException ex)
    {
        RowCount = -1;
        return FailedMy = MySqlErrors.Translated(ex);
    }

    // ---- PREPARE

    private readonly Dictionary<string, Script> _prepared = new(StringComparer.OrdinalIgnoreCase);

    public void PrepareMy(string name, string text)
    {
        _prepared.Remove(name);
        var script = Database.ScriptFor(text, strict, Dialect);
        if (script.Statements.Count != 1) throw Err.Make("42000", "PREPARE takes one statement.").As(1064);
        if (script.Statements[0] is MyPrepare or MyExecute or MyDeallocate) throw Err.Make("HY000", "This command is not supported in the prepared statement protocol yet.").As(1295);
        _prepared[name] = script;
    }

    public void DeallocateMy(string name) { if (!_prepared.Remove(name)) throw NotPrepared(name, "DEALLOCATE PREPARE"); }

    private static DnpDbException NotPrepared(string name, string what) => Err.Make("HY000", $"Unknown prepared statement handler ({name}) given to {what}.").As(1243);

    public StatementResult ExecutePrepared(string name, List<(SqlValue Value, SqlType Type)> given, long deadline, CancellationToken cancel)
    {
        var script = _prepared.GetValueOrDefault(name) ?? throw NotPrepared(name, "EXECUTE");
        if (script.Parameters.Count(p => p == null) != given.Count) throw Err.Make("HY000", "Incorrect arguments to EXECUTE.").As(1210);
        var (values, types, next) = (new SqlValue[script.Parameters.Count], new SqlType[script.Parameters.Count], 0);
        for (var i = 0; i < types.Length; i++) (values[i], types[i]) = script.Parameters[i] == null ? given[next++] : (SqlValue.Null, SqlType.Null with { Variant = Variant.Variable });
        return RunMy(script, 0, values, types, deadline, cancel);
    }
}
