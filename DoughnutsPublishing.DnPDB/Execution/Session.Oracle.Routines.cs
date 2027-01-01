namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What PL/SQL needs of the session: its statements, transactions inside of programs, packages with their variables, and output.</summary>
internal sealed partial class Session
{
    // The variables that the statement which is being started can see
    private PsFrame? _frame;

    /// <summary>SQL%ROWCOUNT, and what FORALL did in each round.</summary>
    public int? Touched { get; set; }
    public PsTable? BulkCounts { get; set; }
    public PsTable? BulkErrors { get; set; }
    public static PsShape CountsShape => CountsShape_.All;
    private static class CountsShape_
    {
        public static readonly PsShape All = new("SQL%BULK_ROWCOUNT", PsKind.Indexed) { Element = SqlType.Number, Key = OracleText.Whole };
    }
    public static PsShape ErrorsShape => ErrorsShape_.All;
    private static class ErrorsShape_
    {
        public static readonly PsShape All = new("SQL%BULK_EXCEPTIONS", PsKind.Table)
        {
            Element = new SqlType(SqlTypeCode.Array) { Variant = Variant.Row, Fields = [new Col("ERROR_INDEX", SqlType.Number), new Col("ERROR_CODE", SqlType.Number)] }
        };
    }

    public static SqlType CountsType => CountsType_.All;
    private static class CountsType_
    {
        public static readonly SqlType All = new(SqlTypeCode.Array) { Variant = Variant.Collection, Element = SqlType.Number, Shape = CountsShape };
    }
    public static SqlType ErrorsType => ErrorsType_.All;
    private static class ErrorsType_
    {
        public static readonly SqlType All = new(SqlTypeCode.Array) { Variant = Variant.Collection, Element = ErrorsShape.Element, Shape = ErrorsShape };
    }

    // ---- A block of a client

    private sealed record Start(Tx Tx, Root? Work, int Log, Root? Temporary);
    // Where an error leads back to, which a COMMIT inside moves on
    private Start? _start;

    // A new transaction of a program. If others wait, its rows get numbers that those have not used.
    private Tx Beside(System.Data.IsolationLevel? level = null)
    {
        var tx = new Tx { Level = level ?? _level, Temporary = _temporary };
        if (_alone == null) return tx;
        tx.Log = [];
        if (!_kept) return tx;
        for (var a = _alone; a != null; a = a.Next)
        {
            if ((a.Root ?? a.Tx?.Work) is not { } waits) continue;
            foreach (var t in database.Committed.Catalog.Tables)
            {
                var (mine, other) = ((tx.Work ?? database.Committed).Table(t.Id), waits.Catalog.Tables.Any(x => x.Id == t.Id) ? waits.Table(t.Id) : null);
                if (other == null || other.NextRowId <= mine.NextRowId) continue;
                tx.Work ??= database.Committed.Fork(tx.Log);
                tx.Work.TableForWrite(t.Id).NextRowId = other.NextRowId;
            }
        }
        return tx;
    }

    private Start StartHere()
    {
        _tx!.Work?.Hold();
        return new(_tx!, _tx!.Work, _tx.Log?.Count ?? 0, _temporary);
    }

    private void BackTo(Start s)
    {
        if (!ReferenceEquals(_tx, s.Tx)) { Rollback(); _tx = Beside(); return; }
        _tx.Work = s.Work;
        _tx.Log?.RemoveRange(s.Log, _tx.Log.Count - s.Log);
        _temporary = Restored(s.Temporary);
        _tx.Savepoints.RemoveAll(p => p.Log > s.Log);
    }

    private StatementResult RunOra(PsBlockStatement s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var own = _tx == null;
        if (own) _tx = Beside(_nextLevel);
        var before = _start;
        values = (SqlValue[])Dialect.Own(values).Clone();
        var given = (SqlValue[])values.Clone();
        var run = new PsRun(this, null, values, deadline, cancel) { Types = types };
        try
        {
            _start = StartHere();
            Block(s, run, types);
            if (own && _tx != null) Commit();
        }
        catch (Exception ex)
        {
            if (own) Rollback();
            else BackTo(_start!);
            throw ex is InsufficientExecutionStackException ? Err.Make("54001", "The programs call each other too deeply.").As(36) : ex;
        }
        finally { _start = before; }
        return Shown(values, given, types);
    }

    private void Block(PsBlockStatement s, PsRun run, SqlType[] types)
    {
        var code = s.Code(run.Outer?.Root ?? Seen, _schema, types);
        if (code.Autonomous) Alone(run, r => { code.Run(new PsFrame(code.Level, null, r)); return SqlValue.Null; });
        else Deeper(() => code.Run(new PsFrame(code.Level, null, run)));
    }

    // The parameters that have another value now. A cursor becomes a result.
    private StatementResult Shown(SqlValue[] values, SqlValue[] given, SqlType[] types)
    {
        var outputs = new List<(int, SqlValue, SqlType)>();
        var cursors = new List<PsCursor>();
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            if (v.Kind == Kind.Object && v.AsObject is PsCursor c) { if (c.Rows != null) cursors.Add(c); outputs.Add((i, SqlValue.Null, SqlType.VarChar)); }
            else if (v.Kind is Kind.Object or Kind.Array) throw Err.Unsupported("A collection or record as a parameter");
            else outputs.Add((i, v, types[i].IsNull ? TypeOf(v) : types[i]));
        }
        cursors.AddRange(_returned);
        _returned.Clear();
        StatementResult? first = null;
        for (var i = cursors.Count - 1; i >= 0; i--)
        {
            var next = first;
            var c = cursors[i];
            first = new StatementResult(-1, c.Cols, c.Rows!.Skip(c.At).GetEnumerator()) { More = next == null ? null : () => next };
        }
        first ??= new StatementResult(-1);
        first.Outputs = [.. outputs];
        return first;

        static SqlType TypeOf(in SqlValue v) => v.Kind switch
        {
            Kind.Integer or Kind.Decimal => SqlType.Number, Kind.Double => SqlType.Double, Kind.Boolean => SqlType.Boolean, Kind.Timestamp => new SqlType(SqlTypeCode.Timestamp, -1, 7), Kind.TimestampTz => SqlType.TimestampTz,
            Kind.Binary => SqlType.VarBinary, Kind.IntervalDT => SqlType.DayToSecond, Kind.IntervalYM => SqlType.YearToMonth, _ => SqlType.VarChar
        };
    }

    private readonly List<PsCursor> _returned = [];
    /// <summary>DBMS_SQL.RETURN_RESULT.</summary>
    public void Return(PsCursor c) => _returned.Add(c);

    // ---- Statements of a program

    /// <summary>Runs a statement of a program. All rows are read, up to a limit.</summary>
    public (int Count, Col[]? Cols, List<SqlValue[]> Rows) Step(Statement s, PsFrame f, int limit) => Step(s, f, f.Run, f.Run.Parameters, limit, f.Run.Types);

    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) Step(Statement s, PsFrame? f, PsRun run, SqlValue[] values, int limit, SqlType[] types)
    {
        var before = _frame;
        _frame = f;
        try
        {
            if (run.Outer is { } outer) return Within(s, outer, run, values, types, limit);
            if (s is not (QueryStatement or ChangeStatement))
            {
                var savepoint = s is TransactionStatement { Action: TxAction.Savepoint or TxAction.RollbackTo };
                using (ExecuteOra(s, values, types, run.Deadline, run.Cancel)) { }
                if (_tx == null) _tx = Beside();
                if (!savepoint && _start != null && !ReferenceEquals(_start.Tx, _tx)) _start = StartHere();
                return (0, null, []);
            }
            using var r = Execute(s, values, types, run.Deadline, run.Cancel);
            if (r.Cols == null) return (r.Affected, null, []);
            var rows = new List<SqlValue[]>();
            while (rows.Count < limit && r.Next() is { } row) rows.Add(row);
            return (rows.Count, r.Cols, rows);
        }
        catch (DnpDbException ex) { throw Final(ex); }
        finally { _frame = before; }
    }

    private static DnpDbException Final(DnpDbException ex)
    {
        ex = OracleErrors.Translated(ex);
        ex.IsSettled = true;
        return ex;
    }

    // In a function or trigger: on the data of the statement around it
    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) Within(Statement s, Ctx outer, PsRun run, SqlValue[] values, SqlType[] types, int limit)
    {
        switch (s)
        {
            case TransactionStatement: throw _firing > 0 ? Ps.Error(4092, $"cannot {((TransactionStatement)s).Action.ToString().ToUpperInvariant()} in a trigger") : Ps.Error(14552);
            case NoStatement: return (0, null, []);
            case not (QueryStatement or ChangeStatement): throw _firing > 0 ? Ps.Error(4092, "cannot COMMIT in a trigger") : Ps.Error(14552);
        }
        if (!_writing)
        {
            if (s is ChangeStatement) throw Ps.Error(14551);
            return Nested(s, outer, values, types, null!, null, limit);
        }
        if (s is not ChangeStatement || run.Guards == 0) return Nested(s, outer, values, types, null!, null, limit);
        // A handler goes on with what was there before the statement
        var mark = Mark(outer.Root);
        try { return Nested(s, outer, values, types, null!, null, limit); }
        catch (DnpDbException) { Back(mark, outer.Root); throw; }
    }

    // The tables that triggers for rows cannot look at, because their statement is not over
    private readonly List<int> _changing = [];
    private int _firing;

    private void CheckChanging(Plan plan)
    {
        if (_changing.Count == 0) return;
        foreach (var id in plan.Tables)
            if (_changing.Contains(id) && Current.Catalog.Tables.FirstOrDefault(t => t.Id == id) is { } t)
                throw Ps.Error(4091, $"table {t.Schema}.{t.Name} is mutating, trigger/function may not see it");
    }

    public T Firing<T>(int? changing, Func<T> run)
    {
        if (changing is { } id) _changing.Add(id);
        _firing++;
        var before = (Touched, _frame);
        _frame = null;
        try { return run(); }
        finally
        {
            (Touched, _frame) = before;
            _firing--;
            if (changing != null) _changing.RemoveAt(_changing.Count - 1);
        }
    }

    /// <summary>Takes the write lock for sequences that an expression asks for.</summary>
    public void Hold(Ctx c)
    {
        if (!_locked)
        {
            database.Lock(lockTimeout, c.Cancel);
            _locked = true;
        }
        if (c.Frame is { Run.Outer: null }) c.Root = Seen;
    }

    // ---- EXECUTE IMMEDIATE

    /// <summary>Runs a text with values for its parameters, by their place. The last ones can be for what RETURNING gives.</summary>
    public ((int Count, Col[]? Cols, List<SqlValue[]> Rows) Made, SqlValue[] Outputs, bool IsQuery) Dynamic(string sql, List<(SqlValue Value, SqlType Type)> given, int back, PsFrame f, int limit)
    {
        Script script;
        try { script = Database.ScriptFor(sql.TrimEnd() is [.. var rest, ';'] && !rest.EndsWith("END", StringComparison.OrdinalIgnoreCase) && !Programs(rest) ? rest : sql, strict, Dialect); }
        catch (DnpDbException ex) { throw Final(ex); }
        if (script.Statements.Count != 1) throw Ps.Error(script.Statements.Count == 0 ? 900 : 911, script.Statements.Count == 0 ? null : "\";\": invalid character");
        var s = script.Statements[0];
        var n = script.Parameters.Count;
        var (values, types) = (new SqlValue[n], new SqlType[n]);
        Array.Fill(types, SqlType.Null);
        // In SQL each place counts, and in a block each name
        int[] places = [.. Enumerable.Range(0, n)];
        if (s is not PsBlockStatement && given.Count + back != n)
        {
            var seen = new List<string>();
            places = [.. Lexer.Read(sql, Dialect).Where(t => t.Kind == TokenKind.Parameter).Select(t => script.Parameters.FindIndex(p => string.Equals(p, t.Text, StringComparison.OrdinalIgnoreCase)))];
        }
        if (given.Count + back < places.Length) throw Ps.Error(1008, "not all variables bound");
        if (given.Count + back > places.Length) throw Ps.Error(1006, "bind variable does not exist");
        for (var i = 0; i < given.Count; i++) (values[places[i]], types[places[i]]) = given[i];
        if (s is PsBlockStatement block)
        {
            var own = new PsRun(this, f.Run.Outer, values, f.Run.Deadline, f.Run.Cancel) { Failed = f.Run.Failed, Types = types };
            try { Block(block, own, types); }
            catch (DnpDbException ex) { throw Final(ex); }
            return ((0, null, []), [.. given.Select((_, i) => values[places[i]])], false);
        }
        if (s is ChangeStatement { ReturnsInto: not null } c) s = Returns(c);
        var made = Step(s, null, f.Run, values, s is QueryStatement ? limit : int.MaxValue, types);
        return (made, [.. given.Select(g => g.Value)], s is QueryStatement);

        static bool Programs(string text) => text.TrimStart() is var t && (t.StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase) || t.StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase) || t.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase) || t.StartsWith("<<", StringComparison.Ordinal));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Statement, Statement> PlainOra = [];
    // The same change every time, so that its plan is kept
    private static Statement Returns(ChangeStatement c) => PlainOra.GetValue(c, static k => (ChangeStatement)k with { ReturnsInto = null });

    // ---- Packages

    private Dictionary<string, (UnitDef Spec, UnitDef? Body, PsFrame Frame)> _packages => field ??= [];

    /// <summary>The variables that a package has in this session. The first use makes it ready.</summary>
    public PsFrame PackageOf(PsUnitCode code, Ctx c)
    {
        if (_packages.TryGetValue(code.Name, out var known) && ReferenceEquals(known.Spec, code.Def) && ReferenceEquals(known.Body, code.BodyDef)) return known.Frame;
        if (code.BodyError != null) throw Err.Make("42601", $"package body \"{code.Def.Schema}.{code.Def.Name}\" has errors").As(4063);
        var frame = new PsFrame(code.Level!, null, PsRun.Of(c));
        _packages[code.Name] = (code.Def, code.BodyDef, frame);
        try { foreach (var act in code.Start) act(frame); }
        catch { _packages.Remove(code.Name); throw; }
        return frame;
    }

    /// <summary>DBMS_SESSION.RESET_PACKAGE.</summary>
    public void ForgetPackages() => _packages.Clear();

    // ---- Transactions of their own

    /// <summary>PRAGMA AUTONOMOUS_TRANSACTION: a transaction beside the one that goes on, which sees nothing of it.</summary>
    public SqlValue Alone(PsRun run, Func<PsRun, SqlValue> work)
    {
        var (writing, firing, kept) = (_writing, _firing, _kept);
        var changing = _changing.ToArray();
        var aside = _alone = new Waiting(_tx, run.Outer?.Root, _start, _alone);
        // The others wait meanwhile, so that they keep the lock
        _kept = _locked;
        _changing.Clear();
        (_start, _writing, _firing) = (null, false, 0);
        _tx = Beside();
        try
        {
            var made = work(new PsRun(this, null, run.Parameters, run.Deadline, run.Cancel) { Types = run.Types });
            if (_tx is { Log.Count: > 0 }) throw Ps.Error(6519);
            return made;
        }
        finally
        {
            Rollback();
            (_tx, _start, _writing, _firing, _kept, _alone) = (aside.Tx, aside.Start, writing, firing, kept, aside.Next);
            _changing.AddRange(changing);
        }
    }

    private sealed class Waiting(Tx? tx, Root? root, Start? start, Waiting? next)
    {
        public Tx? Tx => tx;
        /// <summary>The version that a statement works on.</summary>
        public Root? Root => root;
        public Start? Start { get; set; } = start;
        public Waiting? Next => next;
    }
    private Waiting? _alone;
    // Whether the lock belongs to a transaction that waits
    private bool _kept;

    // What an autonomous transaction has committed is there for those that wait, too
    private void Share(Root root, List<(int Table, SqlValue[] Row, bool Deleted)> log)
    {
        if (!_kept) return;
        if (root.Truncated || Waits().Any(w => w.Catalog != root.Catalog)) throw Err.Unsupported("A definition in an autonomous transaction, while another has changed data");
        var changes = log.GroupBy(e => e.Table).ToDictionary(g => g.Key, g =>
        {
            var rows = new Dictionary<long, SqlValue[]?>();
            foreach (var (_, row, deleted) in g) rows[row[^1].Bits] = deleted ? null : row;
            return rows;
        });
        if (changes.Count == 0) return;
        if (Dialect.Firebird) _shared.Add(changes);
        for (var a = _alone; a != null; a = a.Next)
        {
            if (a.Tx is { } tx)
            {
                if (a.Start is { Work: { } begun } start && !ReferenceEquals(begun, tx.Work)) a.Start = start with { Work = Applied(begun) };
                var same = a.Start is { Work: { } first } && ReferenceEquals(first, tx.Work);
                if (tx.Work != null) tx.Work = Applied(tx.Work);
                if (same) a.Start = a.Start! with { Work = tx.Work };
                for (var i = 0; i < tx.Savepoints.Count; i++) if (tx.Savepoints[i] is { Work: { } saved } s) tx.Savepoints[i] = (s.Name, Applied(saved), s.Log, s.Temporary);
            }
            if (a.Root != null) Put(a.Root);
        }

        IEnumerable<Root> Waits() { for (var a = _alone; a != null; a = a.Next) { if (a.Tx?.Work is { } w) yield return w; if (a.Root is { } r) yield return r; } }
        Root Applied(Root r) { var made = r.Fork(null); Put(made); return made; }
        void Put(Root r) { foreach (var (table, rows) in changes) r.TableForWrite(table).Apply(rows); }
    }

    // ---- What built-in packages keep for a session

    public Random Random { get => field ??= new(); set; }
    /// <summary>What DBMS_APPLICATION_INFO and DBMS_SESSION note.</summary>
    public Dictionary<string, SqlValue> Notes { get; } = [];
    public void SetNls(string name, string value) => SetOra([(name.ToUpperInvariant(), value)]);

    // ---- DBMS_OUTPUT

    private readonly List<string> _lines = [];
    private readonly Queue<string> _waiting = new();
    private readonly System.Text.StringBuilder _line = new();
    private bool _quiet, _keeps;
    private int _calls;

    /// <summary>ENABLE keeps the lines for GET_LINE as well.</summary>
    public void Output(bool on) { (_quiet, _keeps) = (!on, on); if (!on) { _waiting.Clear(); _line.Clear(); } }
    public void Put(string? text) { if (!_quiet) _line.Append(text); }
    public void NewLine()
    {
        if (_quiet) return;
        _lines.Add(_line.ToString());
        if (_keeps) _waiting.Enqueue(_line.ToString());
        _line.Clear();
    }
    public string? NextLine() => _waiting.TryDequeue(out var line) ? line : null;

    private StatementResult Said(StatementResult r)
    {
        if (_lines.Count == 0) return r;
        r.Messages = [.. r.Messages, .. _lines];
        _lines.Clear();
        return r;
    }
}
