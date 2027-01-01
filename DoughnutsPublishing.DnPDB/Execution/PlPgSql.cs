using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// One call of a function of PostgreSQL: its variables, and the statements that run with them. They work on the version of the database that
/// the calling statement works on, which changes under both.
/// </summary>
internal sealed class Invocation
{
    private enum Then { Next, Exit, Continue, Return }

    private readonly Ctx _c;
    private readonly Session _session;
    private readonly Routine _routine;
    private readonly RoutineBody _body;
    private readonly SqlValue[] _values;
    private readonly SqlType[] _declared, _types;
    private readonly SqlType _result;
    // The types of the columns that go out; null if the caller has to know them
    private readonly SqlType[]? _columns;
    // What a function that changes nothing sees: the data that its caller sees
    private readonly Root? _seen;
    private readonly List<SqlValue[]> _rows = [];
    private string? _key, _label;
    private long _count;
    private DnpDbException? _handled;
    private SqlValue _returned = SqlValue.Null;
    private SqlType _returnedType = SqlType.Null;

    private Invocation(Routine routine, Ctx c, SqlValue[] args, SqlType element, SqlType[]? columns, SqlType[]? more = null)
    {
        (_routine, _c, _session, _body) = (routine, c, c.Session, routine.Body);
        _result = routine.Result(element);
        _columns = columns ?? (routine.Head.IsTrigger ? null : _result.Variant == Variant.Row ? _result.Fields?.Select(f => f.Type).ToArray() : [_result]);
        var before = _session.With(routine.Head.Settings);
        try { _declared = [.. routine.Variables(element, _session.SearchPath), .. more ?? []]; }
        finally { if (before != null) _session.Back(before); }
        _types = (SqlType[])_declared.Clone();
        _values = new SqlValue[_types.Length];
        args.CopyTo(_values, 0);
        if (_body.Found >= 0) _values[_body.Found] = SqlValue.False;
        if (routine.Head.Volatility != 'v') _seen = c.Seen;
    }

    // ---- Calls

    /// <summary>One value: that of a scalar function, or the row of one with several columns.</summary>
    public static SqlValue Value(Routine r, Ctx c, SqlValue[] args, SqlType element) => c.Session.Deeper(() =>
    {
        var f = new Invocation(r, c, args, element, null);
        f.Run();
        return c.Session.Dialect.Own(f.One());
    });

    /// <summary>The rows of a function that gives several.</summary>
    public static List<SqlValue[]> Rows(Routine r, Ctx c, SqlValue[] args, SqlType element) => c.Session.Deeper(() =>
    {
        var f = new Invocation(r, c, args, element, null);
        f.Run();
        return f._rows;
    });

    /// <summary>The rows of a function that gives records, for a caller that says which columns these have.</summary>
    public static List<SqlValue[]> Records(Routine r, Ctx c, SqlValue[] args, SqlType element, SqlType[] columns) => c.Session.Deeper(() =>
    {
        var f = new Invocation(r, c, args, element, columns);
        f.Run();
        if (r.Head.IsSet) return f._rows;
        return f.One() is { IsNull: false } row ? [row.AsArray] : [new SqlValue[columns.Length]];
    });

    /// <summary>What a trigger's function gives back: a row, or NULL. Tables are the types of the rows that changed, for a trigger that has them as tables.</summary>
    public static (SqlValue Row, SqlType Type) Trigger(Routine r, Ctx c, SqlType[] tables, Action<SqlValue[], SqlType[]> set) => c.Session.Deeper(() =>
    {
        var f = new Invocation(r, c, [], SqlType.Null, null, tables);
        set(f._values, f._types);
        c.Session.Triggers++;
        try { f.Run(); }
        finally { c.Session.Triggers--; }
        return (f._returned, f._returnedType);
    });

    /// <summary>CALL and DO. Gives the values of the parameters that go out.</summary>
    public static SqlValue[] Procedure(Routine r, Ctx c, SqlValue[] args, SqlType element) => c.Session.Deeper(() =>
    {
        // OUT parameters stand in a call, but the body has them behind the others
        var f = new Invocation(r, c, [.. args.Where((_, i) => r.Called[i].IsInput)], element, null);
        f.Run();
        return f.Outgoing();
    });

    private void Run()
    {
        var before = _session.With(_routine.Head.Settings);
        // Only procedures may end the transaction
        var guards = _routine.Head.IsProcedure && _routine.Head.Settings.Count == 0 ? 0 : 1;
        _session.Guards += guards;
        try
        {
            if (_body.Block == null) RunSql();
            else if (Block(_body.Block) != Then.Return && !(_routine.Head.IsProcedure || _routine.IsVoid || _routine.Head.IsSet || _routine.Outputs.Length > 0)) throw Err.Make("2F005", $"The function {_routine.Name} ended without RETURN.");
        }
        finally
        {
            _session.Guards -= guards;
            if (before != null) _session.Back(before);
        }
    }

    // The last statement of a function in SQL gives its result
    private void RunSql()
    {
        var gives = !_routine.IsVoid && (!_routine.Head.IsProcedure || _routine.Outputs.Length > 0);
        for (var i = 0; i < _body.Statements.Count; i++)
        {
            var last = gives && i == _body.Statements.Count - 1;
            var (_, cols, rows) = Do(_body.Statements[i], last && !_routine.Head.IsSet && !_body.Statements[i].Writes ? 1 : int.MaxValue);
            if (!last || cols == null) continue;
            var from = Array.ConvertAll(cols, x => x.Type);
            // A single column can also be the whole row
            if (_columns is not [_] && cols is [{ Type.Variant: Variant.Row } whole]) (rows, from) = (rows.ConvertAll(r => r[0].IsNull ? new SqlValue[whole.Type.Fields?.Length ?? 0] : r[0].AsArray), whole.Type.Fields is { } f ? Array.ConvertAll(f, x => x.Type) : from);
            if (_columns != null && from.Length != _columns.Length) throw Err.Make("42P13", $"The last statement of {_routine.Name} gives {from.Length} column(s) instead of {_columns.Length}.");
            foreach (var row in rows) _rows.Add(_columns == null ? row : Converted(row, from, _columns));
        }
        if (_routine.Head.IsSet || _rows.Count == 0) return;
        if (_result.Variant == Variant.Row) _returned = SqlValue.Array(_rows[0]);
        else _returned = _rows[0][0];
        _returnedType = _result;
    }

    // The value of a call that gives one
    private SqlValue One()
    {
        if (_routine.IsVoid) return SqlValue.Null;
        if (_body.Block == null) return _returned;
        if (_routine.Outputs.Length > 0) return _routine.Outputs.Length == 1 ? Outgoing()[0] : SqlValue.Array(Outgoing());
        if (_returned.IsNull) return _returned;
        if (_result.Variant != Variant.Row) return Assigned(_returned, _returnedType, _result, "the result");
        if (_returnedType.Variant != Variant.Row) throw Err.Make("42804", $"{_routine.Name} has to return a row.");
        return _columns == null ? _returned : SqlValue.Array(Fitting(_returned.AsArray, _returnedType));
    }

    // A row whose columns have to be those that go out
    private SqlValue[] Fitting(SqlValue[] row, SqlType type)
    {
        if (_columns == null) return row;
        var fields = type.Fields!;
        if (fields.Length != _columns.Length) throw Err.Make("42804", $"The row has {fields.Length} column(s), but {_routine.Name} gives {_columns.Length}.");
        return Converted(row, Array.ConvertAll(fields, f => f.Type), _columns);
    }

    private SqlValue[] Converted(SqlValue[] row, SqlType[] from, SqlType[] to)
    {
        var made = new SqlValue[to.Length];
        for (var i = 0; i < to.Length; i++) made[i] = _session.Dialect.Own(Assigned(row[i], from[i], to[i], $"column {i + 1}"));
        return made;
    }

    // The slots of the parameters that go out
    private SqlValue[] Outgoing()
    {
        if (_body.Block == null) return _rows.Count > 0 ? _rows[0] : new SqlValue[_routine.Outputs.Length];
        int input = 0, output = _routine.Inputs.Length, n = 0;
        var made = new SqlValue[_routine.Outputs.Length];
        foreach (var p in _routine.Head.Parameters)
        {
            var slot = p.IsInput ? input++ : output++;
            if (!p.IsInput || p.Mode == ParameterMode.InOut) made[n++] = _values[slot];
        }
        return made;
    }

    // ---- Statements of SQL

    private string Key => _key ??= Database.KeyOf(_types);

    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) Do(Statement s, int limit = int.MaxValue) => _session.Nested(s, _c, _values, _types, Key, _seen, limit);

    private (SqlValue Value, SqlType Type) Eval(QueryStatement q)
    {
        var (_, cols, rows) = Do(q, 2);
        if (cols!.Length != 1) throw Err.Syntax($"An expression gives one column, not {cols.Length}.", -1);
        if (rows.Count > 1) throw Err.Make("21000", "An expression gave more than one row.");
        return (rows.Count == 0 ? SqlValue.Null : rows[0][0], cols[0].Type);
    }

    private bool Holds(QueryStatement q) => Eval(q) is var (v, type) && (type.Code is SqlTypeCode.Boolean or SqlTypeCode.Null ? v : Assigned(v, type, SqlType.Boolean, "the condition")).IsTrue;

    private long Number(QueryStatement q, string what)
    {
        var (v, type) = Eval(q);
        return v.IsNull ? throw Err.Make("22004", $"{what} cannot be NULL.") : Assigned(v, type, SqlType.Integer, what).Bits;
    }

    private string? Text(QueryStatement q) => Eval(q) is var (v, type) && v.IsNull ? null : PostgreSqlText.Write(v, type, _session.Zone);

    private (int Count, Col[]? Cols, List<SqlValue[]> Rows) Do(PlSource s, int limit = int.MaxValue)
    {
        if (s.Statement != null) return Do(s.Statement, limit);
        var text = Text(s.Text!) ?? throw Err.Make("22004", "The text of EXECUTE is NULL.");
        var given = s.Using.ConvertAll(Eval);
        var script = Database.ExecutedFor(text);
        if (script.Parameters.Count > given.Count) throw Err.Make("42P02", $"There is no parameter ${given.Count + 1}.");
        var (values, types) = (given.Select(g => g.Value).ToArray(), given.Select(g => PostgreSqlText.IsUnknown(g.Type) ? SqlType.Clob : g.Type).ToArray());
        (int, Col[]?, List<SqlValue[]>) last = (0, null, []);
        foreach (var one in script.Statements)
        {
            if (one is TransactionStatement) throw Err.Unsupported("EXECUTE of a statement for transactions");
            last = _session.Nested(one, _c, values, types, Database.KeyOf(types), _seen, limit);
        }
        return last;
    }

    private void Found(bool found) => _values[_body.Found] = SqlValue.Bool(found);

    // ---- Assignments

    /// <summary>A value in the type of a variable, as an assignment converts it.</summary>
    private SqlValue Assigned(SqlValue v, SqlType from, SqlType to, string what)
    {
        if (to.Variant == Variant.Row && !v.IsNull && from.Variant == Variant.Row)
        {
            if (to.Fields == null || from.Fields == null || ReferenceEquals(to.Fields, from.Fields)) return v;
            if (from.Fields.Length != to.Fields.Length) throw Err.Make("42804", $"{what} has {to.Fields.Length} column(s), and the row {from.Fields.Length}.");
            var row = new SqlValue[to.Fields.Length];
            for (var i = 0; i < row.Length; i++) row[i] = Assigned(i < v.AsArray.Length ? v.AsArray[i] : SqlValue.Null, from.Fields[i].Type, to.Fields[i].Type, to.Fields[i].Name);
            return SqlValue.Array(row);
        }
        if (!v.IsNull && !(from == to || to.IsNull)) v = _session.Dialect.Own(Changed(v, from, to));
        if (to.Domain != null) DomainRules.Of(to.Domain, _c.Root).Check(_c, v);
        return v;
    }

    private SqlValue Changed(in SqlValue v, SqlType from, SqlType to)
    {
        if (v.Kind == Kind.String && to.IsString && to.Length < 0 && from.Code != SqlTypeCode.Char && to.Variant == Variant.None) return v;
        // What has no conversion of its own goes by its text
        if (from.Code != SqlTypeCode.Array && PostgreSqlText.Conversion(from, to) > 1) return PostgreSqlText.Cast(SqlValue.Str(PostgreSqlText.Write(v, from, _session.Zone)), SqlType.Clob, to, _session.Zone);
        if (to.IsString && to.Length >= 0)
        {
            var text = PostgreSqlText.Cast(v, from, SqlType.Clob, _session.Zone);
            return to.Code == SqlTypeCode.Char ? PostgreSqlText.Fit(Convert.Store(text, to with { Code = SqlTypeCode.VarChar }, "of the function"), to) : Convert.Store(text, to, "of the function");
        }
        return PostgreSqlText.Cast(v, from, to, _session.Zone);
    }

    private void Put(PlTarget t, SqlValue v, SqlType from)
    {
        if (PostgreSqlText.IsUnknown(from) && _declared[t.Slot].IsNull) from = SqlType.Clob;
        var type = _types[t.Slot];
        if (t.Field != null)
        {
            if (type.Variant != Variant.Row) throw Err.Make("42809", $"The variable {Name(t.Slot)} is no row, and has no field {t.Field}.");
            var fields = type.Fields ?? throw Err.Make("55000", $"The row {Name(t.Slot)} has no value yet, so its columns are not known.");
            var i = Array.FindIndex(fields, f => f.Name == t.Field);
            if (i < 0) throw Err.Make("42703", $"The row {Name(t.Slot)} has no field {t.Field}.");
            var row = _values[t.Slot].IsNull ? new SqlValue[fields.Length] : (SqlValue[])_values[t.Slot].AsArray.Clone();
            row[i] = t.At == null ? Assigned(v, from, fields[i].Type, t.Field) : Element(row[i], fields[i].Type, t.At, v, from);
            _values[t.Slot] = SqlValue.Array(row);
            return;
        }
        if (t.At != null) { _values[t.Slot] = Element(_values[t.Slot], type, t.At, v, from); return; }
        if (type.Variant == Variant.Row && !v.IsNull && from.Variant != Variant.Row) throw Err.Make("42804", $"The variable {Name(t.Slot)} takes a row, not a value of type {PostgreSqlText.NameOf(from)}.");
        // A record, and what holds the operand of CASE, become what they get
        if (_declared[t.Slot] is { Variant: Variant.Row, Fields: null } && from.Fields != null || _declared[t.Slot].IsNull && _body.Variables[t.Slot].Name == null) Become(t.Slot, from);
        v = Assigned(v, from, _types[t.Slot], Name(t.Slot));
        if (v.IsNull && t.Slot < _body.Variables.Length && _body.Variables[t.Slot].NotNull) throw Err.Make("22004", $"The variable {Name(t.Slot)} is NOT NULL.");
        _values[t.Slot] = v;
    }

    private void Become(int slot, SqlType type)
    {
        if (_types[slot] == type) return;
        _types[slot] = type;
        _key = null;
    }

    private string Name(int slot) => $"\"{_body.Variables[slot].Name}\"";

    private SqlValue Element(SqlValue array, SqlType type, QueryStatement at, SqlValue v, SqlType from)
    {
        if (type.Element is not { } element) throw Err.Make("42804", "Only an array has elements.");
        var i = Number(at, "The place in an array");
        if (i is < 1 or > 10_000_000) throw Err.Unsupported("An array that does not begin with 1");
        var items = array.IsNull ? [] : (SqlValue[])array.AsArray.Clone();
        if (i > items.Length) System.Array.Resize(ref items, (int)i);
        items[i - 1] = Assigned(v, from, element, "The element");
        return SqlValue.Array(items);
    }

    // One row into the variables; without a row they get NULL
    private void Take(List<PlTarget> targets, Col[] cols, SqlValue[]? row)
    {
        if (targets is [var only] && only.Field == null && only.At == null && _types[only.Slot].Variant == Variant.Row && !(cols is [{ Type.Variant: Variant.Row }]))
        {
            var type = new SqlType(SqlTypeCode.Array) { Variant = Variant.Row, Fields = [.. cols.Select(x => PostgreSqlText.IsUnknown(x.Type) ? x with { Type = SqlType.Clob } : x)] };
            if (_declared[only.Slot].Fields != null || _routine.Head.IsTrigger && only.Slot < 2)
            {
                // Missing columns become NULL, and those too many are left out
                var fields = _types[only.Slot].Fields!;
                _values[only.Slot] = row == null ? SqlValue.Null : SqlValue.Array([.. fields.Select((f, i) => i < cols.Length ? Assigned(row[i], cols[i].Type, f.Type, f.Name) : SqlValue.Null)]);
                return;
            }
            // Every run of the same query gives the same type, so that plans stay
            if (_types[only.Slot].Fields is not { } known || known.Length != cols.Length || !known.Zip(type.Fields!).All(p => p.First.Name == p.Second.Name && p.First.Type == p.Second.Type)) Become(only.Slot, type);
            _values[only.Slot] = row == null ? SqlValue.Null : SqlValue.Array(row[..cols.Length]);
            return;
        }
        for (var i = 0; i < targets.Count; i++)
            if (row != null && i < cols.Length) Put(targets[i], row[i], cols[i].Type);
            else Put(targets[i], SqlValue.Null, SqlType.Null);
    }

    // ---- Statements of PL/pgSQL

    private Then Run(List<Statement> body)
    {
        foreach (var s in body)
        {
            _c.Tick();
            var then = Run(s);
            if (then != Then.Next) return then;
        }
        return Then.Next;
    }

    private Then Run(Statement s)
    {
        switch (s)
        {
            case PlAssign x: { var (v, type) = Eval(x.Value); Put(x.Target, v, type); return Then.Next; }
            case PlIf x:
                foreach (var (condition, then) in x.Branches) if (Holds(condition)) return Run(then);
                if (x.Else != null) return Run(x.Else);
                return x.Complete ? throw Err.Make("20000", "No WHEN of the CASE holds, and it has no ELSE.") : Then.Next;
            case PlRun x: Run(x); return Then.Next;
            case PlReturn x:
                if (x.Value != null)
                {
                    (_returned, _returnedType) = Eval(x.Value);
                    if (PostgreSqlText.IsUnknown(_returnedType)) _returnedType = SqlType.Clob;
                }
                return Then.Return;
            case PlBlock x: return Block(x);
            case BlockStatement x: return Run(x.Body);
            case NoStatement: return Then.Next;
            case PlExit x:
                if (x.When != null && !Holds(x.When)) return Then.Next;
                _label = x.Label;
                return x.Continue ? Then.Continue : Then.Exit;
            case PlLoop x:
                while (x.While == null || Holds(x.While))
                {
                    _c.Tick();
                    if (Leaves(Run(x.Body), x.Label, out var then)) return then;
                }
                return Then.Next;
            case PlFor x: return For(x);
            case PlForRows x: return For(x);
            case PlForEach x:
            {
                var (array, type) = Eval(x.Array);
                if (type.Element == null) throw Err.Make("42804", "FOREACH needs an array.");
                if (array.IsNull) throw Err.Make("22004", "The array of FOREACH is NULL.");
                var found = false;
                foreach (var item in array.AsArray)
                {
                    found = true;
                    Put(x.Target, item, type.Element);
                    if (!Leaves(Run(x.Body), x.Label, out var then)) continue;
                    Found(true);
                    return then;
                }
                Found(found);
                return Then.Next;
            }
            case PlReturnNext x: Next(x); return Then.Next;
            case PlReturnQuery x:
            {
                var (_, cols, rows) = Do(x.Source);
                if (cols == null) throw Err.Syntax("RETURN QUERY needs a query.", -1);
                var from = Array.ConvertAll(cols, k => k.Type);
                if (_columns != null) CheckColumns(from);
                foreach (var row in rows) _rows.Add(_columns == null ? row[..cols.Length] : Converted(row, from, _columns));
                _count = rows.Count;
                Found(rows.Count > 0);
                return Then.Next;
            }
            case PlRaise x: Raise(x); return Then.Next;
            case PlAssert x:
                if (!Holds(x.Condition)) throw Err.Make("P0004", x.Message != null && Text(x.Message) is { } said ? said : "assertion failed");
                return Then.Next;
            case PlDiagnostics x: Diagnose(x); return Then.Next;
            case PlOpen x: Open(x.Slot, x.Source, x.Arguments); return Then.Next;
            case PlFetch x: Fetch(x); return Then.Next;
            case PlClose x: _session.Close(Portal(x.Slot)); return Then.Next;
            case PlCall x:
            {
                var (_, cols, rows) = Do(x.Call);
                if (cols == null) return Then.Next;
                // The values come in the order of the parameters that go out
                var n = 0;
                foreach (var target in Outputs(x))
                {
                    if (n >= cols.Length) break;
                    if (target == null) throw Err.Syntax($"What the parameter {cols[n].Name} gives needs a variable.", -1);
                    Put(target, rows[0][n], cols[n].Type);
                    n++;
                }
                return Then.Next;
            }
            default: Do(s); return Then.Next;
        }
    }

    private IEnumerable<PlTarget?> Outputs(PlCall x)
    {
        var binder = new Binder(_c.Root, _session.SearchPath, _types, false) { Names = x.Call.Names };
        var call = x.Call.Call;
        var m = binder.Procedure(call, out _);
        for (var i = 0; i < m.Routine.Called.Length; i++)
            if (m.Routine.Called[i].Mode is ParameterMode.Out or ParameterMode.InOut) yield return m.From[i] >= 0 ? x.Targets[m.From[i]] : null;
    }

    // Whether a loop ends, after its body did
    private bool Leaves(Then then, string? label, out Then with)
    {
        with = Then.Next;
        if (then == Then.Next) return false;
        if (then == Then.Return) { with = then; return true; }
        if (_label != null && _label != label) { with = then; return true; }
        _label = null;
        return then == Then.Exit;
    }

    private Then For(PlFor x)
    {
        var (from, to) = (Number(x.From, "The first number of FOR"), Number(x.To, "The last number of FOR"));
        var by = x.By == null ? 1 : Number(x.By, "BY");
        if (by <= 0) throw Err.Make("22023", "BY has to be more than 0.");
        var found = false;
        for (var i = from; x.Reverse ? i >= to : i <= to; i += x.Reverse ? -by : by)
        {
            found = true;
            _c.Tick();
            _values[x.Slot] = SqlValue.Int(i);
            if (!Leaves(Run(x.Body), x.Label, out var then)) continue;
            Found(true);
            return then;
        }
        Found(found);
        return Then.Next;
    }

    private Then For(PlForRows x)
    {
        Col[]? cols;
        List<SqlValue[]> rows;
        string? cursor = null;
        if (x.Source.Cursor >= 0)
        {
            Open(x.Source.Cursor, null, x.Source.Using);
            cursor = _values[x.Source.Cursor].AsString;
            var portal = _session.Cursor(cursor);
            (cols, rows) = (portal.Cols, portal.Rows);
        }
        else (_, cols, rows) = Do(x.Source);
        if (cols == null) throw Err.Syntax("FOR needs a query.", -1);
        if (rows.Count == 0) Take(x.Targets, cols, null);
        foreach (var row in rows)
        {
            _c.Tick();
            Take(x.Targets, cols, row);
            if (!Leaves(Run(x.Body), x.Label, out var then)) continue;
            Found(true);
            if (cursor != null) _session.Close(cursor);
            return then;
        }
        if (cursor != null) _session.Close(cursor);
        Found(rows.Count > 0);
        return Then.Next;
    }

    private void Next(PlReturnNext x)
    {
        if (x.Value == null) { _rows.Add(Outgoing()); return; }
        var (v, type) = Eval(x.Value);
        if (_result.Variant != Variant.Row) { _rows.Add([_session.Dialect.Own(Assigned(v, type, _result, "the result"))]); return; }
        if (type.Variant != Variant.Row && !v.IsNull) throw Err.Make("42804", $"RETURN NEXT needs a row in {_routine.Name}.");
        _rows.Add(v.IsNull ? new SqlValue[_columns?.Length ?? 0] : Fitting(v.AsArray, type));
    }

    private void CheckColumns(SqlType[] from)
    {
        if (from.Length != _columns!.Length) throw Err.Make("42804", $"The query gives {from.Length} column(s), but {_routine.Name} gives {_columns.Length}.");
        for (var i = 0; i < from.Length; i++)
            if (!(PostgreSqlText.IsUnknown(from[i]) || from[i].IsNull || from[i].IsString && _columns[i].IsString || PostgreSqlFunctions.Same(from[i], _columns[i])))
                throw Err.Make("42804", $"Column {i + 1} of the query is {PostgreSqlText.NameOf(from[i])}, but {_routine.Name} gives {PostgreSqlText.NameOf(_columns[i])}.");
    }

    private void Run(PlRun x)
    {
        var query = x.Source.Statement is QueryStatement;
        var (count, cols, rows) = Do(x.Source, x.Targets.Count > 0 && query && !x.Source.Statement!.Writes ? x.Strict ? 2 : 1 : int.MaxValue);
        _count = cols != null ? rows.Count : Math.Max(count, 0);
        if (x.Source.Statement is QueryStatement or ChangeStatement) Found(_count > 0);
        if (x.Targets.Count == 0)
        {
            if (cols != null && !x.Perform) throw Err.Syntax("The query has nowhere to put its result. Use PERFORM, or INTO.", -1);
            return;
        }
        if (cols == null) throw Err.Syntax("INTO needs a statement that gives rows.", -1);
        if (rows.Count > 1 && (x.Strict || x.Source.Statement is ChangeStatement)) throw Err.Make("P0003", "The statement gave more than one row.");
        if (rows.Count == 0 && x.Strict) throw Err.Make("P0002", "The statement gave no row.");
        if (query) _count = Math.Min(_count, 1);
        Take(x.Targets, cols, rows.Count == 0 ? null : rows[0]);
    }

    // ---- Blocks and errors

    private Then Block(PlBlock b)
    {
        foreach (var slot in b.Variables)
        {
            var v = _body.Variables[slot];
            _values[slot] = SqlValue.Null;
            Become(slot, _declared[slot]);
            if (v.Default != null) { var (value, type) = Eval(v.Default); Put(new PlTarget(slot, null, null), value, type); }
            else if (_declared[slot].Domain != null) Assigned(SqlValue.Null, SqlType.Null, _declared[slot], Name(slot));
        }
        var then = b.Handlers == null ? Run(b.Body) : Guarded(b);
        if (then != Then.Exit || _label == null || _label != b.Label) return then;
        _label = null;
        return Then.Next;
    }

    // The changes of a block with an EXCEPTION are undone when one of its handlers takes the error
    private Then Guarded(PlBlock b)
    {
        var mark = _session.Mark(_c.Root);
        DnpDbException error;
        try
        {
            _session.Guards++;
            return Run(b.Body);
        }
        catch (DnpDbException ex) { error = Session.Translated(ex); }
        catch (InsufficientExecutionStackException) { error = Err.Make("54001", "The functions call each other too deeply."); }
        finally { _session.Guards--; }
        foreach (var h in b.Handlers!)
        {
            if (!(h.Others ? error.SqlState is not ("57014" or "P0004") : h.States.Contains(error.SqlState) || h.States.Any(s => s.EndsWith("000", StringComparison.Ordinal) && error.SqlState.StartsWith(s[..2], StringComparison.Ordinal)))) continue;
            _session.Back(mark, _c.Root);
            var before = _handled;
            _handled = error;
            (_values[b.State], _values[b.State + 1]) = (_session.Dialect.String(error.SqlState), _session.Dialect.String(error.Message));
            try { return Run(h.Body); }
            finally { _handled = before; }
        }
        ExceptionDispatchInfo.Throw(error);
        return Then.Next;
    }

    private void Raise(PlRaise x)
    {
        if (x.Level == "EXCEPTION" && x.Format == null && x.State == null && x.Options.Count == 0)
        {
            ExceptionDispatchInfo.Throw(_handled ?? throw Err.Make("0Z002", "RAISE without anything else can only be used in a handler."));
            return;
        }
        string? message = null, detail = null, hint = null, state = x.State;
        ErrorObject? about = null;
        if (x.Format != null)
        {
            var text = new System.Text.StringBuilder();
            var n = 0;
            for (var i = 0; i < x.Format.Length; i++)
                if (x.Format[i] != '%') text.Append(x.Format[i]);
                else if (i + 1 < x.Format.Length && x.Format[i + 1] == '%') { text.Append('%'); i++; }
                else text.Append(Text(x.Values[n++]) ?? "<NULL>");
            message = text.ToString();
        }
        foreach (var (option, value) in x.Options)
        {
            var text = Text(value) ?? throw Err.Make("22004", $"The option {option} of RAISE cannot be NULL.");
            switch (option)
            {
                case "MESSAGE": message = message == null ? text : throw Err.Syntax("RAISE has a message already.", -1); break;
                case "DETAIL": detail = text; break;
                case "HINT": hint = text; break;
                case "SCHEMA": about = (about ?? new(null, null, null, null)) with { Schema = text }; break;
                case "TABLE": about = (about ?? new(null, null, null, null)) with { Table = text }; break;
                case "COLUMN": about = (about ?? new(null, null, null, null)) with { Column = text }; break;
                case "CONSTRAINT": about = (about ?? new(null, null, null, null)) with { Constraint = text }; break;
                case "ERRCODE": state = text.Length == 5 && text.All(ch => char.IsAsciiDigit(ch) || char.IsAsciiLetterUpper(ch)) ? text : PostgreSqlErrors.StatesOf(text)?[0] ?? throw Err.Make("42704", $"There is no condition \"{text}\"."); break;
            }
        }
        // Without a message, the name of the condition stands for it
        if (message == null) message = x.Options.Find(o => o.Option == "NAME") is { Value: { } name } ? Text(name) : x.Options.Find(o => o.Option == "ERRCODE") is { Value: { } code } ? Text(code) : state;
        if (x.Level != "EXCEPTION") { _session.Tell(x.Level, message ?? ""); return; }
        throw new DnpDbException(state ?? "P0001", message ?? "") { Detail = detail, Hint = hint }.For(about);
    }

    private void Diagnose(PlDiagnostics x)
    {
        if (x.Stacked && _handled == null) throw Err.Make("0Z002", "GET STACKED DIAGNOSTICS can only be used in a handler.");
        foreach (var (target, item) in x.Items)
        {
            if (item == "ROW_COUNT") { Put(target, SqlValue.Int(_count), SqlType.BigInt); continue; }
            var text = item switch
            {
                "RETURNED_SQLSTATE" => _handled!.SqlState, "MESSAGE_TEXT" => _handled!.Message, "PG_EXCEPTION_DETAIL" => _handled!.Detail, "PG_EXCEPTION_HINT" => _handled!.Hint,
                "SCHEMA_NAME" => _handled!.SchemaName, "TABLE_NAME" => _handled!.TableName, "COLUMN_NAME" => _handled!.ColumnName, "CONSTRAINT_NAME" => _handled!.ConstraintName,
                "PG_CONTEXT" => $"PL/pgSQL function {_routine}", "PG_ROUTINE_OID" => "0", _ => ""
            };
            Put(target, _session.Dialect.String(text ?? ""), SqlType.Clob);
        }
    }

    // ---- Cursors

    private string Portal(int slot) => _values[slot].IsNull ? throw Err.Make("22004", $"The cursor {Name(slot)} is NULL.") : _values[slot].AsString;

    private void Open(int slot, PlSource? source, List<QueryStatement> arguments)
    {
        var v = _body.Variables[slot];
        for (var i = 0; i < v.Arguments.Length; i++) { var (value, type) = Eval(arguments[i]); Put(new PlTarget(v.Arguments[i], null, null), value, type); }
        if (!_values[slot].IsNull) _session.CheckFree(_values[slot].AsString);
        var (_, cols, rows) = source == null ? Do(v.Cursor!) : Do(source);
        if (cols == null) throw Err.Make("42P11", "A cursor needs a query.");
        _values[slot] = _session.Dialect.String(_session.Open(_values[slot].IsNull ? null : _values[slot].AsString, cols, rows));
    }

    private void Fetch(PlFetch x)
    {
        var portal = _session.Cursor(Portal(x.Slot));
        var n = x.Count == null ? 1 : Number(x.Count, "The number of rows");
        var all = x.Count != null && n == int.MaxValue;
        var (last, before) = ((long)portal.Rows.Count, portal.At);
        // Before the first row is 0, and behind the last is one more than there are
        portal.At = (int)Math.Clamp(x.Direction switch
        {
            "FIRST" => 1, "LAST" => last, "PRIOR" => before - 1L, "ABSOLUTE" => n < 0 ? last + 1 + n : n, "BACKWARD" => all ? 0 : before - n, _ => all ? last + 1 : before + n
        }, 0, last + 1);
        var row = portal.At >= 1 && portal.At <= last ? portal.Rows[portal.At - 1] : null;
        var moved = all ? x.Direction == "BACKWARD" ? Math.Max(before - 1, 0) : last - Math.Min(before, last) : row != null ? 1 : 0;
        _count = moved;
        Found(moved > 0);
        if (!x.Move) Take(x.Targets, portal.Cols, row);
    }
}
