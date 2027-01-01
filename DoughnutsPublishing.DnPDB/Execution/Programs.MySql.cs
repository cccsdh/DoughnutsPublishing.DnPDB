using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// One run of a procedure, function or trigger of MySQL: its variables, and the statements that use them. A procedure that a client calls
/// has the session run its statements, each for itself. All others work on the data of the statement that called them.
/// </summary>
internal sealed class ProgramRun
{
    private enum Jump : byte { Next, Leave, Iterate, Return, Exit }

    /// <summary>What a client gets: rows, in the order in which statements gave them.</summary>
    public sealed class Results(long deadline, CancellationToken cancel)
    {
        public List<(Col[] Cols, List<SqlValue[]> Rows)> All { get; } = [];
        public long Deadline => deadline;
        public CancellationToken Cancel => cancel;
    }

    private sealed class Cursor(Col[] cols, List<SqlValue[]> rows)
    {
        public readonly Col[] Cols = cols;
        public readonly List<SqlValue[]> Rows = rows;
        public int At;
    }

    private readonly Session _session;
    private readonly ProgramDef? _def;
    private readonly Ctx? _outer;
    private readonly Results? _results;
    private readonly Func<int, string?> _name;
    private readonly SqlValue[] _values;
    private readonly SqlType[] _types;
    // The slots that stand for variables of the session
    private readonly int[] _shared;
    private readonly Cursor?[] _cursors;
    private string? _key;
    private int _ticks;

    // The blocks with handlers that are around what runs
    private List<MyBlock> _blocks = [];
    private MyBlock? _left;
    private string? _label;
    // An error for which nothing here has a handler
    private DnpDbException? _passed;
    private (SqlValue Value, SqlType Type) _returned;

    private ProgramRun(Session session, ProgramDef def, Ctx? outer, Results? results)
    {
        (_session, _def, _outer, _results) = (session, def, outer, results);
        var variables = def.Parsed.Variables;
        _name = i => variables[i].Name;
        _values = new SqlValue[variables.Length];
        _types = Array.ConvertAll(variables, v => v.Type);
        _shared = [.. Enumerable.Range(0, variables.Length).Where(i => variables[i].Name is ['@', ..])];
        _cursors = new Cursor?[def.Parsed.Cursors];
    }

    // A statement that a client sent
    private ProgramRun(Session session, Script script, SqlValue[] values, SqlType[] types, Results results)
    {
        (_session, _results, _cursors) = (session, results, []);
        _name = i => "@" + script.Parameters[i];
        _shared = [.. Enumerable.Range(0, types.Length).Where(i => types[i].Variant == Variant.Variable)];
        session.Given(script, false, ref values, ref types);
        (_values, _types) = (values, types);
    }

    // ---- Calls

    /// <summary>CALL and the other statements that programs and clients share.</summary>
    public static StatementResult Step(Session session, Script script, MyStep s, SqlValue[] values, SqlType[] types, long deadline, CancellationToken cancel)
    {
        var results = new Results(deadline, cancel);
        var run = new ProgramRun(session, script, values, types, results);
        DnpDbException? failure = null;
        try { run.Run(s); }
        // What came before the error is there for the client
        catch (DnpDbException ex) when (results.All.Count > 0) { failure = session.Noted(ex); }
        // CALL tells no more than that there were rows
        if (s is MyCallStatement && failure == null) session.RowCount = Math.Max(session.RowCount, 0);
        if (s is MyDiagnostics or MyPrepare or MyDeallocate) session.RowCount = 0;
        var last = new StatementResult(failure != null || session.RowCount < 0 ? 0 : (int)session.RowCount)
        {
            Failure = failure, Outputs = [.. run._put.Distinct().Select(i => (i, run._values[i], run._types[i]))]
        };
        for (var i = results.All.Count - 1; i >= 0; i--)
        {
            var next = last;
            last = new StatementResult(-1, results.All[i].Cols, results.All[i].Rows.GetEnumerator()) { More = () => next };
        }
        return last;
    }

    // The parameters of the command that got a value
    private readonly List<int> _put = [];

    /// <summary>The value of a function.</summary>
    public static SqlValue Function(ProgramDef def, Ctx c, SqlValue[] args, SqlType[] types)
    {
        var run = new ProgramRun(c.Session, def, c, null);
        return run.Aside(() =>
        {
            for (var i = 0; i < args.Length; i++) run.Put(i, args[i], types[i]);
            if (run.Run(def.Parsed.Body) != Jump.Return) throw Err.Make("2F005", $"FUNCTION {def.Name} ended without RETURN.").As(1321);
            return run.Converted(run._returned.Value, run._returned.Type, def.Parsed.Returns!, def.Name + "()");
        });
    }

    /// <summary>Fires a trigger. One that comes before the change can change the new row. A number that the row takes is only seen after it is written.</summary>
    /// <returns>Whether the trigger gave the row another number.</returns>
    public static bool Fire(ProgramDef def, TableDef t, Ctx c, SqlValue[]? old, SqlValue[]? made, bool numbered)
    {
        var p = def.Parsed;
        var run = new ProgramRun(c.Session, def, c, null);
        var columns = Array.ConvertAll(p.Row, r => t.Find(r.Column) is >= 0 and var i ? i : throw Unknown(r));
        for (var i = 0; i < columns.Length; i++)
        {
            var (slot, at) = (p.Row[i].Slot, columns[i]);
            var type = t.Columns[at].Type;
            run._types[slot] = type;
            run._values[slot] = numbered && p.Row[i].New && at == t.IdentityColumn ? SqlValue.Int(0) : (p.Row[i].New ? made! : old!)[at].Marked(MySqlText.MarkOf(type));
        }
        run.Aside(() => { run.Run(p.Body); return SqlValue.Null; });
        var renumbered = false;
        for (var i = 0; i < columns.Length; i++)
        {
            if (!p.Row[i].Assigned) continue;
            var value = run._values[p.Row[i].Slot];
            if (numbered && columns[i] == t.IdentityColumn)
            {
                if (value.IsNull || value.AsDouble == 0) continue;
                renumbered = true;
            }
            made![columns[i]] = value;
        }
        return renumbered;
    }

    public static DnpDbException Unknown(MyRowColumn r) => Err.Make("42S22", $"Unknown column '{r.Column}' in '{(r.New ? "NEW" : "OLD")}'.").As(1054);

    // What a function or trigger does to these is not for the statement that called it
    private SqlValue Aside(Func<SqlValue> run)
    {
        var before = _session.Aside(_outer!.Tables);
        try { return Enter(run); }
        finally { _session.Return(before); }
    }

    private T Enter<T>(Func<T> run) => _session.Deeper(() =>
    {
        var before = _session.Enter(_def!);
        try { return run(); }
        catch (DnpDbException ex) when (ex.Position >= 0) { throw ex.Again(); }
        finally { _session.Leave(before); }
    });

    private void Call(MyCallStatement s)
    {
        var root = _outer?.Root ?? _session.Seen;
        var kind = s.Result >= 0 ? MyProgram.Function : MyProgram.Procedure;
        var def = root.Catalog.Program(s.Name.Schema ?? _session.Schema, s.Name.Name, kind) ?? throw Missing(root.Catalog, _session.Schema, s.Name, kind);
        var parameters = def.Parsed.Parameters;
        var arguments = s.Arguments;
        // The command of a procedure gives its parameters by name
        if (arguments is [{ Name: not null }, ..])
            arguments = [.. parameters.Select(p => arguments.Find(a => p.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)) is { Name: not null } a ? a : throw Err.Make("42000", $"The parameter {p.Name} of {def.Name} has no value.").As(1318))];
        if (arguments.Count != parameters.Length) throw WrongCount(root.Catalog, def, arguments.Count);
        for (var i = 0; i < parameters.Length; i++)
            if (parameters[i].Mode != ParameterMode.In && arguments[i].Slot < 0) throw Err.Make("42000", $"OUT or INOUT argument {i + 1} for routine {root.Catalog.Shown(def.Schema)}.{def.Name} is not a variable or NEW pseudo-variable in BEFORE trigger.").As(1414);
        var given = arguments.Select((a, i) => parameters[i].Mode == ParameterMode.Out ? (SqlValue.Null, SqlType.Null) : Value(a.Value)).ToArray();
        if (kind == MyProgram.Function)
        {
            var c = _session.ContextMy(_outer, _results!.Deadline, _results.Cancel);
            Put(s.Result, Function(def, c, Array.ConvertAll(given, g => g.Item1), Array.ConvertAll(given, g => g.Item2)), def.Parsed.Returns!);
            return;
        }
        var run = new ProgramRun(_session, def, _outer, _results);
        run.Enter(() =>
        {
            for (var i = 0; i < given.Length; i++) run.Put(i, given[i].Item1, given[i].Item2);
            return run.Run(def.Parsed.Body);
        });
        for (var i = 0; i < parameters.Length; i++) if (parameters[i].Mode != ParameterMode.In) Put(arguments[i].Slot, run._values[i], run._types[i]);
    }

    public static DnpDbException Missing(Catalog catalog, string schema, ObjectName name, char kind) =>
        Err.Make("42000", $"{(kind == MyProgram.Function ? "FUNCTION" : "PROCEDURE")} {catalog.Shown(name.Schema ?? schema)}.{name.Name} does not exist.").As(1305);
    public static DnpDbException WrongCount(Catalog catalog, ProgramDef def, int count) =>
        Err.Make("42000", $"Incorrect number of arguments for {def.Parsed.KindName} {catalog.Shown(def.Schema)}.{def.Name}; expected {def.Parsed.Parameters.Length}, got {count}.").As(1318);

    // ---- Values

    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) Do(Statement s, int limit = int.MaxValue, bool quiet = false)
    {
        foreach (var i in _shared)
        {
            var (value, type) = _session.Variable(_name(i)![1..]);
            if (s.Assigns) type = type with { Domain = "@" };
            _values[i] = value.Marked(MySqlText.MarkOf(type));
            if (_types[i] != type) Become(i, type);
        }
        return _session.StepMy(s, _outer, _values, _types, _key ??= Database.KeyOf(_types), limit, quiet, _results?.Deadline ?? 0, _results?.Cancel ?? default);
    }

    private void Become(int slot, SqlType type) => (_types[slot], _key) = (type, null);

    private (SqlValue Value, SqlType Type) Value(QueryStatement q)
    {
        var (_, cols, rows) = Do(q, 1, true);
        return (rows.Count == 0 ? SqlValue.Null : rows[0][0], cols![0].Type);
    }

    private bool Holds(QueryStatement q) => Value(q) is { Value: { IsNull: false } v } x && MySqlText.Number(v, x.Type, out _).AsDouble != 0;

    private SqlValue Converted(in SqlValue v, SqlType from, SqlType to, string name) =>
        v.IsNull ? v : (from == to && !to.IsString ? v : MySqlText.To(v, from, to, _session.IsStrict ? Fit.Strict : Fit.Nearest, _session.Zone, name)).Marked(MySqlText.MarkOf(to));

    private void Put(int slot, in SqlValue v, SqlType from)
    {
        if (Array.IndexOf(_shared, slot) >= 0) { _session.SetVariable(_name(slot)![1..], v, from); return; }
        // A parameter of the command takes what it gets
        if (_def == null) { (_values[slot], _types[slot]) = (v, from); _put.Add(slot); return; }
        _values[slot] = Converted(v, from, _types[slot], _name(slot)!);
    }

    private void Take(List<int> slots, Col[] cols, SqlValue[] row) { for (var i = 0; i < slots.Count; i++) Put(slots[i], row[i], cols[i].Type); }

    // ---- Statements

    private Jump All(List<Statement> body)
    {
        foreach (var s in body) if (Run(s) is not Jump.Next and var jump) return jump;
        return Jump.Next;
    }

    private void Tick()
    {
        if (_outer != null) _outer.Tick();
        else if ((++_ticks & 0xFF) == 0 && (_results!.Cancel.IsCancellationRequested || _results.Deadline != 0 && Environment.TickCount64 > _results.Deadline)) throw Ctx.Cancelled();
    }

    private Jump Run(Statement s)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        Tick();
        var before = _session.Guards > 0 && _outer != null && s is ChangeStatement ? _session.Mark(_outer.Root) : null;
        try { return Step(s); }
        catch (DnpDbException ex) when (ex != _passed && ex.SqlState != "57014")
        {
            if (before != null) _session.Back(before, _outer!.Root);
            var error = MySqlErrors.Translated(ex);
            if (Handled(error) is { } jump) return jump;
            _passed = error;
            if (error == ex) throw;
            throw error;
        }
    }

    // The nearest handler goes first, and in its block the one that says most precisely what it is for
    private Jump? Handled(DnpDbException ex)
    {
        for (var i = _blocks.Count - 1; i >= 0; i--)
        {
            var handler = _blocks[i].Handlers.Select(h => (h, Rank: h.Conditions.Max(c => Rank(c, ex)))).Where(h => h.Rank > 0).OrderByDescending(h => h.Rank).FirstOrDefault().h;
            if (handler == null) continue;
            var (blocks, block) = (_blocks, _blocks[i]);
            _blocks = blocks[..i];
            _session.Handling.Push(ex);
            _session.FailedMy = ex;
            _session.RowCount = -1;
            Jump jump;
            try { jump = Run(handler.Body); }
            finally
            {
                _session.Handling.Pop();
                _blocks = blocks;
            }
            _session.FailedMy = null;
            if (jump != Jump.Next || !handler.Exits) return jump;
            _left = block;
            return Jump.Exit;
        }
        return null;

        static int Rank(MyCondition c, DnpDbException ex) => c.Class switch
        {
            '#' => c.Number == ex.Number ? 3 : 0, 's' => c.State!.Equals(ex.SqlState, StringComparison.OrdinalIgnoreCase) ? 2 : 0, 'w' => ex.SqlState.StartsWith("01") ? 1 : 0, 'n' => ex.SqlState.StartsWith("02") ? 1 : 0,
            _ => ex.SqlState.StartsWith("01") || ex.SqlState.StartsWith("02") ? 0 : 1
        };
    }

    private Jump Step(Statement s)
    {
        switch (s)
        {
            case MyBlock b: return Block(b);
            case MyIf x:
            {
                if (x.Operand is { } operand)
                {
                    var (value, type) = Value(operand.Value);
                    Become(operand.Slot, type);
                    _values[operand.Slot] = value;
                }
                foreach (var (condition, then) in x.Branches) if (Holds(condition)) return All(then);
                if (x.Else != null) return All(x.Else);
                if (x.Complete) throw Err.Make("20000", "Case not found for CASE statement.").As(1339);
                return Jump.Next;
            }
            case MyLoop l:
                while (true)
                {
                    Tick();
                    if (l.While != null && !Holds(l.While)) return Jump.Next;
                    var jump = All(l.Body);
                    if (jump is Jump.Leave or Jump.Iterate && Same(_label, l.Label)) { if (jump == Jump.Leave) return Jump.Next; }
                    else if (jump != Jump.Next) return jump;
                    // Going on begins with the body, and not with UNTIL
                    if (jump == Jump.Next && l.Until != null && Holds(l.Until)) return Jump.Next;
                }
            case MyJump j: _label = j.Label; return j.Again ? Jump.Iterate : Jump.Leave;
            case MyReturn r: _returned = Value(r.Value); return Jump.Return;
            case MyBoth b: foreach (var part in b.Parts) Step(part); return Jump.Next;
            case MyAssign a: { var given = Value(a.Value); Put(a.Slot, given.Value, given.Type); _session.FailedMy = null; return Jump.Next; }
            case MyInto i: return Into(i);
            case MyOpen o:
            {
                if (_cursors[o.Cursor] != null) throw Err.Make("24000", "Cursor is already open.").As(1325);
                var (_, cols, rows) = Do(o.Query);
                _cursors[o.Cursor] = new Cursor(cols!, [.. rows.Select(r => r[..cols!.Length])]);
                return Jump.Next;
            }
            case MyClose c:
                if (_cursors[c.Cursor] == null) throw Closed();
                _cursors[c.Cursor] = null;
                return Jump.Next;
            case MyFetch f:
            {
                var cursor = _cursors[f.Cursor] ?? throw Closed();
                if (cursor.Cols.Length != f.Slots.Count) throw Err.Make("HY000", "Incorrect number of FETCH variables.").As(1328);
                if (cursor.At == cursor.Rows.Count) throw NoData();
                Take(f.Slots, cursor.Cols, cursor.Rows[cursor.At++]);
                _session.FailedMy = null;
                return Jump.Next;
            }
            case MyCallStatement c: Call(c); return Jump.Next;
            case MySignal x: return Signal(x);
            case MyDiagnostics d: Diagnostics(d); return Jump.Next;
            case MyPrepare p:
                Dynamic();
                _session.PrepareMy(p.Name, p.Source ?? (_session.Variable(_name(p.Slot)![1..]) is { Value: { IsNull: false } v } t ? MySqlText.Text(v, t.Type) : "NULL"));
                return Jump.Next;
            case MyExecute e:
                Dynamic();
                Emit(_session.ExecutePrepared(e.Name, e.Slots.ConvertAll(i => _session.Variable(_name(i)![1..])), _results!.Deadline, _results.Cancel));
                return Jump.Next;
            case MyDeallocate d: Dynamic(); _session.DeallocateMy(d.Name); return Jump.Next;
            case SettingsStatement x: _session.SetAll(x, Value); return Jump.Next;
        }
        // A procedure can be called from a function, too
        if (_outer != null && Parser.EndsMy(s)) throw Parser.NoCommitMy();
        if (_outer != null && s is QueryStatement or ExplainStatement && _results == null) throw Parser.NoRowsMy(false);
        var (_, made, all) = Do(s);
        if (made != null) _results!.All.Add((made, all));
        return Jump.Next;

        void Dynamic() { if (_outer != null) throw Parser.NoDynamicMy(); }
    }

    private static bool Same(string? a, string? b) => a != null && a.Equals(b, StringComparison.OrdinalIgnoreCase);
    private static DnpDbException Closed() => Err.Make("24000", "Cursor is not open.").As(1326);
    private static DnpDbException NoData() => Err.Make("02000", "No data - zero rows fetched, selected, or processed.").As(1329);

    private void Emit(StatementResult? r)
    {
        for (; r != null; r = r.More?.Invoke())
        {
            using var one = r;
            if (one.Failure != null) throw one.Failure;
            if (one.Cols == null) continue;
            var rows = new List<SqlValue[]>();
            while (one.Next() is { } row) rows.Add(row);
            _results!.All.Add((one.Cols, rows));
        }
    }

    private Jump Block(MyBlock b)
    {
        foreach (var i in b.Cursors) _cursors[i] = null;
        foreach (var (slots, value) in b.Variables)
        {
            var (v, type) = value == null ? (SqlValue.Null, SqlType.Null) : Value(value);
            foreach (var i in slots) Put(i, v, type);
            _session.FailedMy = null;
        }
        Jump jump;
        if (b.Handlers.Count == 0) jump = All(b.Body);
        else
        {
            var before = _blocks;
            _blocks = [.. before, b];
            _session.Guards++;
            try { jump = All(b.Body); }
            finally
            {
                _session.Guards--;
                _blocks = before;
            }
        }
        foreach (var i in b.Cursors) _cursors[i] = null;
        return jump == Jump.Exit && _left == b || jump == Jump.Leave && Same(_label, b.Label) ? Jump.Next : jump;
    }

    private Jump Into(MyInto s)
    {
        var (_, cols, rows) = Do(s.Query, 2);
        if (cols!.Length != s.Slots.Count) throw Err.Make("21000", "The query and INTO have a different number of columns.").As(1222);
        if (rows.Count > 1) throw Err.Make("42000", "The query for INTO gave more than one row.").As(1172);
        _session.RowCount = rows.Count;
        // Without a row, the variables stay as they are, and only a handler takes notice
        if (rows.Count == 0) return Handled(NoData()) ?? Jump.Next;
        Take(s.Slots, cols, rows[0]);
        return Jump.Next;
    }

    // ---- Errors

    private Jump Signal(MySignal s)
    {
        if (s.Again && _session.Handling.Count == 0) throw Err.Make("0K000", "RESIGNAL when handler not active.").As(1645);
        var before = s.Again ? _session.Handling.Peek() : null;
        if (before != null && s.State == null && s.Items.Count == 0) throw before;
        var state = s.State ?? before!.SqlState;
        var kind = state[..2];
        var number = s.State == null ? before!.Number : kind == "01" ? 1642 : kind == "02" ? 1643 : 1644;
        var message = before?.Message ?? (kind == "01" ? "Unhandled user-defined warning condition." : kind == "02" ? "Unhandled user-defined not found condition." : "Unhandled user-defined exception condition.");
        foreach (var (item, value) in s.Items)
        {
            var (v, type) = Value(value);
            if (v.IsNull) throw Err.Make("42000", $"Variable '{item}' can't be set to the value of 'NULL'.").As(1231);
            if (item == "MESSAGE_TEXT") message = MySqlText.Text(v, type);
            else if (item == "MYSQL_ERRNO") number = MySqlText.Number(v, type, out _).AsDouble is >= 1 and <= 65535 and var n ? (int)n : throw Err.Make("42000", $"Variable 'MYSQL_ERRNO' can't be set to the value of '{MySqlText.Text(v, type)}'.").As(1231);
        }
        var error = Err.Make(state, message).As(number);
        if (kind != "01") throw error;
        return Handled(error) ?? Jump.Next;
    }

    private void Diagnostics(MyDiagnostics s)
    {
        if (s.Stacked && _session.Handling.Count == 0) throw Err.Make("0Z002", "GET STACKED DIAGNOSTICS when handler not active.").As(3004);
        var error = s.Stacked ? _session.Handling.Peek() : _session.FailedMy;
        if (s.Condition != null)
        {
            var (v, type) = Value(s.Condition);
            // Without such a condition, nothing gets a value
            if (error == null || v.IsNull || MySqlText.Number(v, type, out _).AsDouble != 1) return;
        }
        foreach (var (slot, item) in s.Items)
            switch (item)
            {
                case "NUMBER": Put(slot, SqlValue.Int(error == null ? 0 : 1), SqlType.BigInt); break;
                case "ROW_COUNT": Put(slot, SqlValue.Int(_session.RowCount), SqlType.BigInt); break;
                case "MYSQL_ERRNO": Put(slot, SqlValue.Int(error!.Number), SqlType.BigInt); break;
                case "RETURNED_SQLSTATE": Text(slot, error!.SqlState); break;
                case "MESSAGE_TEXT": Text(slot, error!.Message); break;
                case "CLASS_ORIGIN" or "SUBCLASS_ORIGIN": Text(slot, error!.SqlState.StartsWith("HY") ? "MySQL" : "ISO 9075"); break;
                default: Text(slot, ""); break;
            }

        void Text(int slot, string text) => Put(slot, SqlValue.Str(text).Marked(SqlValue.MySql), SqlType.VarChar);
    }
}
