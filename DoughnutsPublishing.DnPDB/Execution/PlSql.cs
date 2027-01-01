using System.Collections.Frozen;

namespace DoughnutsPublishing.DnPDB.Engine;

// What runs when PL/SQL runs. PsCompiler turns the tree into acts, which work on frames: one for each call, with a slot for each variable.

internal enum PsKind : byte { Record, Table, Varray, Indexed, Cursor }

/// <summary>What a type of PL/SQL is, beyond its values. Two types are the same if they have the same name, which says where they were declared.</summary>
internal sealed class PsShape(string name, PsKind kind)
{
    public string Name => name;
    public PsKind Kind => kind;
    public SqlType Element { get; set; } = SqlType.Null;
    public SqlType Key { get; set; } = SqlType.Null;
    public int Limit { get; init; } = int.MaxValue;
    public bool ElementNotNull { get; set; }
    /// <summary>Whether it is a type of objects, whose variables are NULL at first.</summary>
    public bool IsObject { get; init; }
    /// <summary>What the fields of a record begin with.</summary>
    public X?[] Defaults { get; set; } = [];

    public override bool Equals(object? other) => other is PsShape s && s.Name == Name && s.Kind == Kind;
    public override int GetHashCode() => Name.GetHashCode();
}

/// <summary>A collection. Variables own theirs: an assignment makes a copy.</summary>
internal sealed class PsTable(PsShape shape)
{
    private static readonly Comparer<SqlValue> Order = Comparer<SqlValue>.Create((a, b) => SqlValue.Compare(a, b));
    public PsShape Shape => shape;
    public SortedList<SqlValue, SqlValue> Items { get; private init; } = new(Order);
    /// <summary>How many places a nested table or VARRAY has, also those that DELETE has emptied.</summary>
    public int Size { get; set; }

    public PsTable(PsShape shape, IEnumerable<SqlValue> items) : this(shape)
    {
        foreach (var v in items) Items.Add(SqlValue.Int(++Size), v);
    }

    public PsTable Copy()
    {
        var made = new PsTable(shape) { Items = new(Items.Count, Order), Size = Size };
        foreach (var (k, v) in Items) made.Items.Add(k, Ps.Copy(v));
        return made;
    }

    private void Check(in SqlValue key)
    {
        if (key.IsNull) throw Ps.Error(6502, "PL/SQL: value or conversion error: NULL index table key value");
        if (shape.Kind == PsKind.Indexed) return;
        if (key.Bits < 1 || key.Bits > Size) throw key.Bits < 1 || key.Bits > shape.Limit ? Ps.Error(6532) : Ps.Error(6533);
    }

    public SqlValue Get(in SqlValue key)
    {
        Check(key);
        return Items.TryGetValue(key, out var v) ? v : throw Ps.Error(1403);
    }

    public SqlValue? Find(in SqlValue key) => Items.TryGetValue(key, out var v) ? v : null;

    public void Set(in SqlValue key, in SqlValue value)
    {
        Check(key);
        Items[key] = value;
    }

    public void Extend(int n, SqlValue value)
    {
        if (Size + n > shape.Limit) throw Ps.Error(6532);
        for (; n > 0; n--) Items.Add(SqlValue.Int(++Size), Ps.Copy(value));
    }

    public void Trim(int n)
    {
        if (n > Size) throw Ps.Error(6533);
        for (; n > 0; n--) Items.Remove(SqlValue.Int(Size--));
    }

    public void Delete(in SqlValue from, in SqlValue to)
    {
        if (from.IsNull || to.IsNull) return;
        for (var i = At(from); i < Items.Count && Order.Compare(Items.Keys[i], to) <= 0;) Items.RemoveAt(i);
    }

    public void Clear()
    {
        Items.Clear();
        Size = 0;
    }

    // The first place whose key is not less
    private int At(in SqlValue key)
    {
        var (low, high) = (0, Items.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (Order.Compare(Items.Keys[middle], key) < 0) low = middle + 1; else high = middle;
        }
        return low;
    }

    public SqlValue Next(in SqlValue key)
    {
        if (key.IsNull) return key;
        var i = At(key);
        if (i < Items.Count && Order.Compare(Items.Keys[i], key) == 0) i++;
        return i < Items.Count ? Items.Keys[i] : SqlValue.Null;
    }

    public SqlValue Prior(in SqlValue key) => key.IsNull || At(key) is var i && i == 0 ? SqlValue.Null : Items.Keys[i - 1];
    public SqlValue First => Items.Count == 0 ? SqlValue.Null : Items.Keys[0];
    public SqlValue Last => Items.Count == 0 ? SqlValue.Null : Items.Keys[^1];
}

/// <summary>A cursor with all rows that it found when it was opened.</summary>
internal sealed class PsCursor
{
    public Col[] Cols = [];
    public List<SqlValue[]>? Rows;
    /// <summary>How many rows were fetched, and whether the last FETCH found one.</summary>
    public int At;
    public bool? Found;
    /// <summary>With FOR UPDATE, the places of the rows.</summary>
    public List<SqlValue>? Places;

    public void Open(Col[] cols, List<SqlValue[]> rows, bool locks)
    {
        if (locks)
        {
            Places = rows.ConvertAll(r => r[cols.Length - 1]);
            (cols, rows) = (cols[..^1], rows.ConvertAll(r => r[..(cols.Length - 1)]));
        }
        (Cols, Rows, At, Found) = (cols, rows, 0, null);
    }

    public List<SqlValue[]> Opened => Rows ?? throw Ps.Error(1001);
    public void Close() { _ = Opened; (Rows, Places) = (null, null); }

    public SqlValue[]? Fetch()
    {
        var rows = Opened;
        Found = At < rows.Count;
        return Found == true ? rows[At++] : null;
    }
}

/// <summary>An exception that a program declares. Those with a number are what an error with this number raises.</summary>
internal sealed record PsRaisable(string Name)
{
    public int Number { get; set; }
    public bool Equals(PsRaisable? other) => other?.Name == Name;
    public override int GetHashCode() => Name.GetHashCode();
}

/// <summary>What one command runs, from the block that a client sends or the function that a query calls.</summary>
internal sealed class PsRun(Session session, Ctx? outer, SqlValue[] parameters, long deadline, CancellationToken cancel)
{
    public Session Session => session;
    /// <summary>The statement around it, if a query, a change or a trigger called it.</summary>
    public Ctx? Outer { get; set; } = outer;
    public SqlValue[] Parameters => parameters;
    public long Deadline => deadline;
    public CancellationToken Cancel => cancel;
    /// <summary>The error that a handler is dealing with.</summary>
    public DnpDbException? Failed;
    /// <summary>How many blocks with handlers are around what runs.</summary>
    public int Guards;
    /// <summary>In Firebird, how deep procedures call each other, and how many rows were changed.</summary>
    public int Depth, Changed;
    /// <summary>The types of the parameters.</summary>
    public SqlType[] Types { get; init; } = [];
    private int _ticks;

    public PsRun(Ctx c) : this(c.Session, c, [], c.Deadline, c.Cancel) => Depth = c.Frame?.Run.Depth ?? 0;

    /// <summary>The run that an expression belongs to: that of its program, or a new one if it stands in a statement of SQL.</summary>
    public static PsRun Of(Ctx c) => c.Frame is { } f && ReferenceEquals(f.Ctx, c) ? f.Run : new PsRun(c);

    public void Tick()
    {
        if ((++_ticks & 0xFF) == 0 && (cancel.IsCancellationRequested || deadline != 0 && Environment.TickCount64 > deadline)) throw Ctx.Cancelled();
    }
}

/// <summary>The variables of one call.</summary>
internal sealed class PsFrame
{
    public readonly SqlValue[] Values;
    public readonly PsFrame? Outer;
    public readonly PsRun Run;
    public readonly Ctx Ctx;
    /// <summary>The loop or label that EXIT, CONTINUE and GOTO mean.</summary>
    public object? Target;
    public SqlValue Returned;
    public List<SqlValue>? Piped;
    /// <summary>In Firebird, the rows of SUSPEND, after how many of them it ends, and ROW_COUNT.</summary>
    public List<SqlValue[]>? Rows;
    public long Most = long.MaxValue;
    public int Touched;
    private readonly bool _isFirebird;

    public PsFrame(PsLevel level, PsFrame? outer, PsRun run)
    {
        (Outer, Run, Values) = (outer, run, level.Count == 0 ? [] : new SqlValue[level.Count]);
        var session = run.Session;
        _isFirebird = session.Dialect.Firebird;
        Ctx = new Ctx
        {
            Root = run.Outer?.Root ?? session.Seen, Session = session, Params = run.Parameters, Rows = new SqlValue[]?[level.Binder.Slots], Cache = new object?[level.Binder.Caches], Now = DateTimeOffset.UtcNow,
            Cancel = run.Cancel, Deadline = run.Deadline, Frame = this
        };
    }

    /// <summary>The same variables in another run.</summary>
    public PsFrame(PsFrame other, PsRun run)
    {
        (Outer, Run, Values, _isFirebird) = (other.Outer, run, other.Values, other._isFirebird);
        Ctx = new Ctx
        {
            Root = other.Ctx.Root, Session = run.Session, Params = run.Parameters, Rows = new SqlValue[]?[other.Ctx.Rows.Length], Cache = new object?[other.Ctx.Cache.Length], Now = DateTimeOffset.UtcNow,
            Cancel = run.Cancel, Deadline = run.Deadline, Frame = this
        };
    }

    /// <summary>The value of an expression.</summary>
    public SqlValue Eval(X x)
    {
        if (x is XConst k) return k.Value;
        Fresh();
        if (_isFirebird)
        {
            // What a subquery found before can be different now
            if (x.HasSubquery) Array.Clear(Ctx.Cache);
            return x.Eval(Ctx);
        }
        try { return x.Eval(Ctx); }
        catch (DnpDbException ex) when (Ps.IsConversion(ex)) { throw Ps.InProgram(ex); }
    }

    /// <summary>A value on its way into something of another type.</summary>
    public SqlValue Convert(PsConversion how, in SqlValue v)
    {
        if (how.IsSame) return v;
        Fresh();
        try { return how.Eval(Ctx, v); }
        catch (DnpDbException ex) when (Ps.IsConversion(ex)) { throw Ps.InProgram(ex); }
    }

    // The data and the time go on while the program runs
    private void Fresh()
    {
        Ctx.Root = Run.Outer?.Root ?? Run.Session.Seen;
        // In Firebird, the time stands still for the whole statement
        Ctx.Now = _isFirebird && Run.Outer is { } outer ? outer.Now : DateTimeOffset.UtcNow;
    }
}

internal enum Flow : byte { Next, Exit, Continue, Return, Goto }
internal delegate Flow Act(PsFrame f);

/// <summary>Where a variable is: some frames further out, or in a package.</summary>
internal readonly record struct PsPlace(int Hops, PsUnitCode? Package, int Slot)
{
    public PsFrame Frame(Ctx c)
    {
        if (Package != null) return c.Session.PackageOf(Package, c);
        var f = c.Frame!;
        for (var i = Hops; i > 0; i--) f = f.Outer!;
        return f;
    }
}

/// <summary>The value of a variable.</summary>
internal sealed class XVar : X
{
    public readonly PsPlace Place;
    private readonly string _name;
    public XVar(PsPlace place, SqlType type, string name) => (Place, Type, _name) = (place, type, name);
    public override SqlValue Eval(Ctx c) => Place.Frame(c).Values[Place.Slot];
    public override string ToString() => $"?{_name}@{Place.Hops}.{Place.Package?.Name}.{Place.Slot}";
}

/// <summary>A value that PsConversion puts in.</summary>
internal sealed class XIn : X
{
    public XIn(SqlType type) => Type = type;
    public override SqlValue Eval(Ctx c) => c.In;
    public override string ToString() => "in";
}

/// <summary>How a value of one type becomes one of another, when only the run shows what comes.</summary>
internal sealed class PsConversion
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(SqlType, SqlType), PsConversion> Known = new();
    private readonly X? _x;
    public bool IsSame => _x == null;

    private PsConversion(SqlType from, SqlType to)
    {
        var given = new XIn(from);
        var x = new Binder(Root.Empty(Dialect.OracleServer), "MAIN", [], false).AssignedPs(given, to);
        if (!ReferenceEquals(x, given)) _x = x;
    }

    public static PsConversion Of(SqlType from, SqlType to) => Known.GetOrAdd((from, to), static k => new PsConversion(k.Item1, k.Item2));

    public SqlValue Eval(Ctx c, in SqlValue v)
    {
        c.In = v;
        return _x!.Eval(c);
    }
}

/// <summary>What can be assigned to: a variable or parameter, or a part of one.</summary>
internal sealed class PsTarget
{
    /// <summary>One step into a value: a field, or an element.</summary>
    public readonly record struct Step(int Field, X? Key, SqlType Within);

    public required SqlType Type { get; init; }
    public PsPlace Place { get; init; }
    /// <summary>A parameter of the client, or -1.</summary>
    public int Parameter { get; init; } = -1;
    public Step[] Path { get; init; } = [];
    public bool NotNull { get; init; }

    /// <summary>Puts a value in, which has the right type already.</summary>
    public void Set(PsFrame f, SqlValue v)
    {
        if (NotNull && v.IsNull) throw Ps.Error(6502, "PL/SQL: value or conversion error");
        if (Parameter >= 0)
        {
            f.Run.Parameters[Parameter] = v;
            return;
        }
        var values = Place.Frame(f.Ctx).Values;
        values[Place.Slot] = Path.Length == 0 ? v : Into(values[Place.Slot], 0);

        SqlValue Into(SqlValue now, int i)
        {
            if (i == Path.Length) return v;
            var step = Path[i];
            if (step.Key == null)
            {
                if (now.IsNull && step.Within.Shape is { IsObject: true }) throw Ps.Error(6530);
                var fields = now.IsNull ? Ps.Begin(step.Within, f.Ctx).AsArray : (SqlValue[])now.AsArray.Clone();
                fields[step.Field] = Into(fields[step.Field], i + 1);
                return SqlValue.Array(fields);
            }
            if (now.IsNull) throw Ps.Error(6531);
            var table = (PsTable)now.AsObject;
            var key = f.Eval(step.Key);
            if (i == Path.Length - 1)
            {
                if (table.Shape.ElementNotNull && v.IsNull) throw Ps.Error(6502, "PL/SQL: value or conversion error");
                table.Set(key, v);
            }
            // An element that is not there yet begins as a new variable would
            else table.Set(key, Into(table.Shape.Kind == PsKind.Indexed ? table.Find(key) ?? Ps.Begin(table.Shape.Element, f.Ctx) : table.Get(key), i + 1));
            return now;
        }
    }
}

/// <summary>A parameter of a procedure or function.</summary>
internal sealed record PsArgument(string Name, ParameterMode Mode, SqlType Type)
{
    public int Slot { get; init; }
    public bool NotNull { get; init; }
    public bool Optional { get; init; }
    /// <summary>Its value if the call gives none.</summary>
    public X? Default { get; set; }
    public bool Goes => Mode is ParameterMode.Out or ParameterMode.InOut;
}

/// <summary>A procedure or function, with its body or with what stands for it here.</summary>
internal sealed class PsProc(string name, string owner)
{
    public string Name => name;
    /// <summary>The program that it belongs to, as errors name it.</summary>
    public string Owner => owner;
    public PsHead? Head { get; init; }
    public PsArgument[] Arguments { get; init; } = [];
    /// <summary>Null for a procedure.</summary>
    public SqlType? Returns { get; set; }
    public PsLevel Level { get; init; } = null!;
    /// <summary>The level in which it is declared, for one inside another program.</summary>
    public PsLevel? Parent { get; init; }
    public Act? Body { get; set; }
    public bool Autonomous { get; set; }
    /// <summary>Whether SQL cannot call it, because only the program knows it that it is declared in.</summary>
    public bool IsPrivate { get; set; }
    public bool Pipelined { get; init; }
    public bool Deterministic { get; init; }
    public Func<PsRun, SqlValue[], SqlValue>? Native { get; init; }

    /// <summary>Calls it. Afterwards the values that go out stand among the arguments; those that are not given are null in the array.</summary>
    public SqlValue Call(PsRun run, PsFrame? outer, SqlValue?[] given)
    {
        if (Native != null)
        {
            var values = Array.ConvertAll(given, g => g ?? SqlValue.Null);
            for (var i = 0; i < values.Length; i++) if (given[i] == null && Arguments[i].Default is { } x) values[i] = x is XConst k ? k.Value : new PsFrame(Level, null, run).Eval(x);
            var made = Native(run, values);
            for (var i = 0; i < values.Length; i++) given[i] = values[i];
            return made;
        }
        if (Body == null) throw Ps.Error(4067, $"not executed, the body of {Owner} does not exist");
        return run.Session.Deeper(() => Autonomous ? run.Session.Alone(run, own => Run(own, outer, given)) : Run(run, outer, given));
    }

    private SqlValue Run(PsRun run, PsFrame? outer, SqlValue?[] given)
    {
        var f = new PsFrame(Level, outer, run);
        for (var i = 0; i < Arguments.Length; i++)
        {
            var a = Arguments[i];
            f.Values[a.Slot] = a.Mode == ParameterMode.Out ? Ps.Begin(a.Type, f.Ctx) : given[i] is { } v ? a.Goes ? Ps.Copy(v) : v : a.Default == null ? SqlValue.Null : f.Eval(a.Default);
            if (a.NotNull && f.Values[a.Slot].IsNull) throw Ps.Error(6502, "PL/SQL: value or conversion error");
        }
        if (Pipelined) f.Piped = [];
        var flow = Body!(f);
        for (var i = 0; i < Arguments.Length; i++) if (Arguments[i].Goes) given[i] = f.Values[Arguments[i].Slot];
        if (Pipelined) return SqlValue.Object(new PsTable(Returns!.Shape!, f.Piped!));
        if (Returns != null && flow != Flow.Return) throw Ps.Error(6503);
        return f.Returned;
    }
}

/// <summary>One call as it stands in a program.</summary>
internal sealed class PsCallSite(PsProc proc, PsPlace? outer, X?[] given, PsTarget?[] targets, PsConversion?[] back)
{
    public PsProc Proc => proc;
    public X?[] Given => given;
    public bool Goes => Array.Exists(targets, t => t != null);

    public SqlValue Call(Ctx c)
    {
        var run = PsRun.Of(c);
        var values = new SqlValue?[given.Length];
        for (var i = 0; i < given.Length; i++) if (given[i] is { } x) values[i] = x.Eval(c);
        var result = proc.Call(run, outer?.Frame(c), values);
        for (var i = 0; i < targets.Length; i++) if (targets[i] is { } t) t.Set(c.Frame!, c.Frame!.Convert(back[i]!, values[i]!.Value));
        return result;
    }
}

/// <summary>A call of a function whose program the database has.</summary>
internal sealed class XRoutine : X
{
    private readonly PsCallSite _site;
    private readonly bool _inSql;

    public XRoutine(PsCallSite site, bool inSql)
    {
        (_site, _inSql, Type, Volatile) = (site, inSql, site.Proc.Returns!, !site.Proc.Deterministic);
        foreach (var x in site.Given)
        {
            if (x == null) continue;
            Slots |= x.Slots;
            HasSubquery |= x.HasSubquery;
        }
    }

    public override SqlValue Eval(Ctx c)
    {
        if (!_inSql) return _site.Call(c);
        try { return _site.Call(c); }
        // A query sees no value then
        catch (DnpDbException ex) when (ex.Number == 1403) { return SqlValue.Null; }
    }

    public override string ToString() => $"{_site.Proc.Owner}.{_site.Proc.Name}({string.Join(", ", _site.Given.Select(x => x?.ToString() ?? "default"))})";
}

internal static class Ps
{
    // ---- Values

    /// <summary>A value for another variable: collections are copied, also those inside.</summary>
    public static SqlValue Copy(in SqlValue v)
    {
        if (v.Kind == Kind.Object) return v.AsObject is PsTable t ? SqlValue.Object(t.Copy()) : v;
        if (v.Kind != Kind.Array || !Array.Exists(v.AsArray, i => i.Kind is Kind.Object or Kind.Array)) return v;
        return SqlValue.Array(Array.ConvertAll(v.AsArray, i => Copy(i)));
    }

    /// <summary>What a variable has before anything is assigned.</summary>
    public static SqlValue Begin(SqlType t, Ctx c)
    {
        if (t.Shape is { Kind: PsKind.Indexed } indexed) return SqlValue.Object(new PsTable(indexed));
        if (t.Variant != Variant.Row || t.Shape is { IsObject: true }) return SqlValue.Null;
        var defaults = t.Shape?.Defaults ?? [];
        var fields = new SqlValue[t.Fields!.Length];
        for (var i = 0; i < fields.Length; i++) fields[i] = i < defaults.Length && defaults[i] is { } x ? Copy(x.Eval(c)) : Begin(t.Fields[i].Type, c);
        return SqlValue.Array(fields);
    }

    // ---- Errors

    /// <summary>The exceptions that every program knows.</summary>
    public static readonly FrozenDictionary<string, int> Predefined = new Dictionary<string, int>
    {
        ["ACCESS_INTO_NULL"] = 6530, ["CASE_NOT_FOUND"] = 6592, ["COLLECTION_IS_NULL"] = 6531, ["CURSOR_ALREADY_OPEN"] = 6511, ["DUP_VAL_ON_INDEX"] = 1, ["INVALID_CURSOR"] = 1001, ["INVALID_NUMBER"] = 1722,
        ["LOGIN_DENIED"] = 1017, ["NO_DATA_FOUND"] = 1403, ["NO_DATA_NEEDED"] = 6548, ["NOT_LOGGED_ON"] = 1012, ["PROGRAM_ERROR"] = 6501, ["ROWTYPE_MISMATCH"] = 6504, ["SELF_IS_NULL"] = 30625,
        ["STORAGE_ERROR"] = 6500, ["SUBSCRIPT_BEYOND_COUNT"] = 6533, ["SUBSCRIPT_OUTSIDE_LIMIT"] = 6532, ["SYS_INVALID_ROWID"] = 1410, ["TIMEOUT_ON_RESOURCE"] = 51, ["TOO_MANY_ROWS"] = 1422, ["VALUE_ERROR"] = 6502,
        ["ZERO_DIVIDE"] = 1476
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<int, (string State, string Text)> Texts = new Dictionary<int, (string, string)>
    {
        [1] = ("23505", "unique constraint (.) violated on table . columns ()"), [51] = ("HY000", "timeout occurred while waiting for a resource"), [100] = ("02000", "no data found"), [900] = ("42601", "invalid SQL statement"),
        [942] = ("42P01", "table or view does not exist"), [955] = ("42710", "name is already used by an existing object"), [1001] = ("24000", "invalid cursor"), [1002] = ("24000", "fetch out of sequence"), [1403] = ("02000", "no data found"),
        [1400] = ("23502", "cannot insert NULL into ()"), [1410] = ("22000", "invalid ROWID"), [1422] = ("21000", "exact fetch returns more than requested number of rows"), [1426] = ("22003", "numeric overflow"),
        [1438] = ("22003", "value larger than specified precision allowed for this column"), [1476] = ("22012", "divisor is equal to zero"), [1722] = ("22018", "unable to convert string value to a number"),
        [2290] = ("23513", "check constraint (.) violated"), [2291] = ("23503", "integrity constraint (.) violated - parent key not found"), [2292] = ("23503", "integrity constraint (.) violated - child record found"),
        [4091] = ("27000", "table is mutating, trigger/function may not see it"), [4092] = ("2D000", "cannot COMMIT in a trigger"), [6500] = ("54001", "PL/SQL: storage error"), [6501] = ("HY000", "PL/SQL: program error"),
        [6502] = ("22000", "PL/SQL: value or conversion error"), [6503] = ("2F005", "PL/SQL: Function returned without value"), [6504] = ("42804", "PL/SQL: Return types of Result Set variables or query do not match"),
        [6508] = ("42883", "PL/SQL: could not find program unit being called"), [6510] = ("45000", "PL/SQL: unhandled user-defined exception"), [6511] = ("24000", "PL/SQL: cursor already open"),
        [6519] = ("25000", "active autonomous transaction detected and rolled back"), [6530] = ("22000", "Reference to uninitialized composite"), [6531] = ("22000", "Reference to uninitialized collection"),
        [6532] = ("22000", "subscript outside of limit"), [6533] = ("22000", "Subscript beyond count"), [6548] = ("02000", "no more rows needed"), [6592] = ("20000", "CASE not found while executing CASE statement"),
        [12899] = ("22001", "value too large for column"), [14551] = ("2F002", "cannot perform a DML operation inside a query"), [14552] = ("2D000", "cannot perform a DDL, commit or rollback inside a query or DML"),
        [21000] = ("45000", "error number argument to raise_application_error is out of range"), [24381] = ("HY000", "error(s) in array DML"), [30625] = ("22000", "method dispatch on NULL SELF argument is disallowed")
    }.ToFrozenDictionary();

    public static string Text(int number) => Texts.TryGetValue(number, out var t) ? t.Text : number is >= 20000 and <= 20999 ? "" : $"Message {number} not found;  product=RDBMS; facility=ORA";

    public static DnpDbException Error(int number, string? text = null)
    {
        var known = Texts.TryGetValue(number, out var t);
        return Err.Make(known ? t.State : number is >= 20000 and <= 20999 ? "45000" : "HY000", text ?? Text(number)).As(number);
    }

    /// <summary>An error that RAISE makes.</summary>
    public static DnpDbException Raised(PsRaisable e)
    {
        var ex = e.Number == 0 ? Error(6510) : Error(e.Number, e.Number is >= 20000 and <= 20999 ? $"ORA-{e.Number}: " : null);
        ex.Thrown = e;
        return ex;
    }

    /// <summary>What SQLERRM says.</summary>
    public static string Message(DnpDbException ex)
    {
        if (ex.Thrown is { Number: 0 }) return "User-Defined Exception";
        // Not what was before an error that kept it
        if (ex.Message.StartsWith("ORA-", StringComparison.Ordinal)) return ex.Message.IndexOf("\nORA-", StringComparison.Ordinal) is > 0 and var end ? ex.Message[..end] : ex.Message;
        var about = ex.About;
        var name = $"{about?.Schema}.{about?.Constraint}";
        return $"ORA-{ex.Number:00000}: " + (ex.Number switch
        {
            942 when ex.Message.StartsWith("There is no table ", StringComparison.Ordinal) => $"table or view {Named(18, about?.Schema ?? "MAIN")} does not exist",
            904 when ex.Message.StartsWith("There is no column ", StringComparison.Ordinal) => $"{Named(19, null)}: invalid identifier",
            // In the words that programs may look for
            1 when about != null => $"unique constraint ({name}) violated on table {about.Schema}.{about.Table} columns ({about.Column})",
            1400 when about != null => $"cannot insert NULL into (\"{about.Schema}\".\"{about.Table}\".\"{about.Column}\")",
            2290 when about != null => $"check constraint ({name}) violated",
            2291 when about != null => $"integrity constraint ({name}) violated - parent key not found",
            2292 when about != null => $"integrity constraint ({name}) violated - child record found",
            1427 => "single-row subquery returns more than one row", 1476 or 955 => Text(ex.Number),
            _ => ex.Message
        });

        // The name in our own text, in quotes
        string Named(int from, string? schema)
        {
            var name = ex.Message[from..];
            name = name[..(name.IndexOf(". ", StringComparison.Ordinal) is >= 0 and var end ? end : name.TrimEnd('.').Length)];
            if (schema != null && !name.Contains('.')) name = schema + "." + name;
            return "\"" + name.Replace(".", "\".\"") + "\"";
        }
    }

    /// <summary>What SQLCODE says.</summary>
    public static int Code(DnpDbException? ex) => ex == null ? 0 : ex.Thrown is { Number: 0 } ? 1 : ex.Number is 1403 or 100 ? 100 : -ex.Number;

    /// <summary>Whether an expression of a program failed over a value that does not fit, which is another error there than in SQL.</summary>
    public static bool IsConversion(DnpDbException ex) => !ex.IsSettled && ex.Number is 0 or 1722 or 12899 or 1438 or 1426 or 22835 or 932 && !ex.IsSettled;

    public static DnpDbException InProgram(DnpDbException ex)
    {
        var number = OracleErrors.Translated(ex).Number;
        var text = number switch
        {
            1722 => "PL/SQL: value or conversion error: character to number conversion error", 12899 or 22835 => "PL/SQL: value or conversion error: character string buffer too small",
            1438 => "PL/SQL: value or conversion error: number precision too large", _ => null
        };
        return text == null ? ex : Error(6502, text);
    }
}
