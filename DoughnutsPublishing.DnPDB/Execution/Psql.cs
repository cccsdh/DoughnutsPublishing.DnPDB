namespace DoughnutsPublishing.DnPDB.Engine;

// What PSQL of Firebird has of its own. Frames, levels and acts are those of PL/SQL.

/// <summary>A parameter or variable: where it is, and what may go into it.</summary>
internal sealed record FbPlace(string Name, SqlType Type, bool NotNull, int Slot)
{
    /// <summary>What a parameter has if none is given.</summary>
    public X? Default { get; set; }
    public string? Source { get; init; }
}

/// <summary>A procedure, function or block, ready to run.</summary>
internal sealed class FbProc(string name, string shown)
{
    /// <summary>As deep as Firebird lets procedures call each other.</summary>
    public const int Deepest = 1000;

    public string Name => name;
    /// <summary>What errors call it, such as procedure 'P'.</summary>
    public string Shown => shown;
    public required PsHead Head { get; init; }
    public FbPlace[] Ins { get; set; } = [];
    public FbPlace[] Outs { get; set; } = [];
    /// <summary>Null for a procedure.</summary>
    public SqlType? Returns { get; init; }
    public required PsLevel Level { get; init; }
    public PsLevel? Parent { get; init; }
    public Act? Body { get; set; }
    /// <summary>Whether it gives rows, which SUSPEND does.</summary>
    public bool Suspends { get; set; }
    public Col[] Cols { get; set; } = [];

    /// <summary>Runs it. The frame then has the rows and the values that go out.</summary>
    public PsFrame Call(PsRun run, PsFrame? outer, SqlValue[] given, long most)
    {
        if (Body == null)
            throw Err.Make("2F000", $"Cannot execute {(Returns == null ? "procedure" : "function")} {name} of the unimplemented package {shown[(shown.IndexOf('\'') + 1)..].Split('.')[0]}").As(Returns == null ? 335544996 : 335544995);
        // What it changes is not counted for the block that calls it
        var changed = run.Changed;
        if (++run.Depth > Deepest) { run.Depth--; throw Err.Make("54001", "Too many concurrent executions of the same request").As(335544663); }
        try
        {
            return run.Session.Deeper(() =>
            {
                var f = new PsFrame(Level, outer, run) { Most = most };
                for (var i = 0; i < Ins.Length; i++) f.Values[Ins[i].Slot] = i < given.Length ? given[i] : Ins[i].Default is { } x ? f.Eval(x) : SqlValue.Null;
                if (Suspends) f.Rows = [];
                Body(f);
                return f;
            });
        }
        finally { if (--run.Depth > 0) run.Changed = changed; }
    }

    /// <summary>The values that go out now.</summary>
    public SqlValue[] Out(PsFrame f) => Array.ConvertAll(Outs, o => f.Values[o.Slot]);

    /// <summary>What EXECUTE PROCEDURE gives: the values of the first SUSPEND, or those at the end.</summary>
    public SqlValue[] One(PsRun run, PsFrame? outer, SqlValue[] given)
    {
        var f = Call(run, outer, given, 1);
        return f.Rows is { Count: > 0 } rows ? rows[0] : Out(f);
    }
}

/// <summary>EXECUTE BLOCK or EXECUTE PROCEDURE of a client, ready to run.</summary>
internal sealed record FbProgram(FbProc Proc, X[] Arguments, PsLevel Level, bool IsBlock);

/// <summary>A cursor that a program declares, or the one of a loop.</summary>
internal sealed record FbCursor(string Name, PsLevel Level, int Slot)
{
    public Statement? Query { get; set; }
    public Col[] Cols { get; set; } = [];
    /// <summary>Whether its rows end with their place in the table, for WHERE CURRENT OF.</summary>
    public bool IsKeyed { get; set; }
}

/// <summary>An open cursor, which has all of its rows.</summary>
internal sealed class FbRows(List<SqlValue[]> rows)
{
    public List<SqlValue[]> Rows => rows;
    public int At { get; set; } = -1;
    public SqlValue[] Current => At >= 0 && At < rows.Count ? rows[At] : throw Err.Make("24000", "The cursor identified in the UPDATE or DELETE statement is not positioned on a row.").As(335544574);

    public bool Move(string direction, long by)
    {
        var to = direction switch
        {
            "FIRST" => 0, "LAST" => rows.Count - 1, "PRIOR" => At - 1, "ABSOLUTE" => by > 0 ? by - 1 : by < 0 ? rows.Count + by : -1, "RELATIVE" => At + by, _ => At + 1
        };
        At = (int)Math.Clamp(to, -1, rows.Count);
        return At >= 0 && At < rows.Count;
    }
}

/// <summary>A call of a function.</summary>
internal sealed class XFunctionFb : X
{
    private readonly FbProc _proc;
    private readonly PsPlace? _outer;
    private readonly X[] _args;

    public XFunctionFb(FbProc proc, PsPlace? outer, X[] args)
    {
        (_proc, _outer, _args, Type, Volatile) = (proc, outer, args, proc.Returns! with { Domain = null }, !proc.Head.Deterministic);
        foreach (var x in args) { Slots |= x.Slots; HasSubquery |= x.HasSubquery; }
    }

    public override SqlValue Eval(Ctx c)
    {
        var values = Array.ConvertAll(_args, a => a.Eval(c));
        return _proc.Call(PsRun.Of(c), _outer?.Frame(c), values, long.MaxValue).Returned;
    }

    public override string ToString() => $"{_proc.Name}({string.Join(", ", _args.Select(a => a.ToString()))})";
}

/// <summary>The rows of a procedure in FROM.</summary>
internal sealed class ProcedureRows : Op
{
    private readonly int _slot;
    private readonly FbProc _proc;
    private readonly PsPlace? _outer;
    private readonly X[] _args;
    /// <summary>The FIRST or ROWS right above it, so that a procedure without an end can stop.</summary>
    public Limit? Limit { get; private set; }

    public ProcedureRows(int slot, FbProc proc, PsPlace? outer, X[] args)
    {
        ChangesData();
        (_slot, _proc, _outer, _args) = (slot, proc, outer, args);
        Out = [slot];
        Fills(slot);
        Reads(args);
        Estimate = 10;
    }

    public static void Stop(Op op, Limit limit)
    {
        while (op is Project p) op = p.Child;
        if (op is ProcedureRows r && limit is { Percent: false, Ties: false, Fetch: not null }) r.Limit = limit;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var most = long.MaxValue;
        if (Limit is { } limit && limit.Read(c) is var (skip, take)) most = take > long.MaxValue - skip ? long.MaxValue : skip + take;
        if (most == 0) yield break;
        foreach (var row in _proc.Call(PsRun.Of(c), _outer?.Frame(c), Values(c, _args), most).Rows!)
        {
            c.Tick();
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label => $"{_proc.Name}({List(_args)}) #{_slot}";
}

/// <summary>Something that needs the write lock. The statement around it begins again with it.</summary>
internal sealed class XWrites : X
{
    private readonly X _e;
    public XWrites(X e) => (_e, Type, Volatile, HasSubquery) = (e, e.Type, true, e.HasSubquery);
    public override SqlValue Eval(Ctx c)
    {
        c.Session.NeedWriting();
        return _e.Eval(c);
    }
    public override string ToString() => _e.ToString()!;
}
