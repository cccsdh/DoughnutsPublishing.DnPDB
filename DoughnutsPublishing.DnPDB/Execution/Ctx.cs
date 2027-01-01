namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// The state of one running statement. Every table, subquery and grouping of a statement has a slot for its current row, so a column
/// reference is a slot and a position, in the query itself as well as in subqueries that look outside.
/// </summary>
internal sealed class Ctx
{
    public required Root Root;
    public required Session Session;
    public required SqlValue[] Params;
    public required SqlValue[]?[] Rows;
    public required object?[] Cache;
    /// <summary>The time of the statement, which is the same wherever it is asked for. Without one given, it is taken when first asked for.</summary>
    public DateTimeOffset Now { get => Given ??= _statement?.Now ?? DateTimeOffset.UtcNow; set => Given = value; }
    public DateTimeOffset? Given;
    private Ctx? _statement;
    public CancellationToken Cancel;
    /// <summary>The types of the parameters, for definitions that hold a query.</summary>
    public SqlType[] Types = [];
    /// <summary>When to give up, in Environment.TickCount64; 0 is never.</summary>
    public long Deadline;
    /// <summary>What to read, if not Root: the data from before the statement, when WITH has changes.</summary>
    public Root? Before;
    public Root Seen => Before ?? Root;
    /// <summary>Whether this is the whole statement, and not part of another that could still fail, such as that of a trigger.</summary>
    public bool InPlace;
    /// <summary>Checks that wait for the end of the statement, if it has several changes.</summary>
    public List<Action>? Late;
    /// <summary>In MySQL, what becomes of values that do not fit.</summary>
    public Fit Fit;
    /// <summary>The tables of MySQL that the statement uses.</summary>
    public int[] Tables = [];
    /// <summary>The variables of the PL/SQL that it belongs to, and a value on its way into another type.</summary>
    public PsFrame? Frame;
    public SqlValue In;
    private int _ticks;

    public TimeZoneInfo Zone => Session.Zone;

    /// <summary>Called for every row that is read, and now and then looks for a cancellation.</summary>
    public void Tick()
    {
        if ((++_ticks & 0xFF) == 0 && (Cancel.IsCancellationRequested || Deadline != 0 && Environment.TickCount64 > Deadline)) throw Cancelled();
    }

    public static DnpDbException Cancelled() => Err.Make("57014", "The statement was cancelled or ran into its timeout.");

    /// <summary>A state for the rules of a table, whose only slot is the row being written.</summary>
    public Ctx ForRules(int cache) => new()
    {
        Root = Root, Session = Session, Params = [], Rows = new SqlValue[]?[1], Cache = new object?[cache], _statement = this, Cancel = Cancel, Deadline = Deadline, Fit = Fit
    };
}

/// <summary>A set of slots.</summary>
internal readonly struct SlotSet
{
    private readonly ulong _low;
    private readonly ulong[]? _high;

    private SlotSet(ulong low, ulong[]? high)
    {
        _low = low;
        _high = high;
    }

    public static readonly SlotSet Empty = default;

    public static SlotSet Of(int slot)
    {
        if (slot < 64) return new(1UL << slot, null);
        var high = new ulong[slot / 64];
        high[^1] = 1UL << (slot % 64);
        return new(0, high);
    }

    private ulong High(int i) => _high != null && i < _high.Length ? _high[i] : 0;
    private static int Size(SlotSet a, SlotSet b) => Math.Max(a._high?.Length ?? 0, b._high?.Length ?? 0);

    public bool IsEmpty
    {
        get
        {
            if (_low != 0) return false;
            if (_high != null) foreach (var h in _high) if (h != 0) return false;
            return true;
        }
    }

    public static SlotSet operator |(SlotSet a, SlotSet b)
    {
        var n = Size(a, b);
        if (n == 0) return new(a._low | b._low, null);
        var high = new ulong[n];
        for (var i = 0; i < n; i++) high[i] = a.High(i) | b.High(i);
        return new(a._low | b._low, high);
    }

    /// <summary>What is in the first set and not in the second.</summary>
    public static SlotSet operator -(SlotSet a, SlotSet b)
    {
        var n = Size(a, b);
        if (n == 0) return new(a._low & ~b._low, null);
        var high = new ulong[n];
        for (var i = 0; i < n; i++) high[i] = a.High(i) & ~b.High(i);
        return new(a._low & ~b._low, high);
    }

    public bool IsSubsetOf(SlotSet b) => (this - b).IsEmpty;
    public bool Overlaps(SlotSet b)
    {
        if ((_low & b._low) != 0) return true;
        for (var i = 0; i < Size(this, b); i++)
            if ((High(i) & b.High(i)) != 0) return true;
        return false;
    }
    public bool Contains(int slot) => slot < 64 ? (_low & 1UL << slot) != 0 : (High(slot / 64 - 1) & 1UL << (slot % 64)) != 0;
}
