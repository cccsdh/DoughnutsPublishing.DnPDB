using System.Runtime.CompilerServices;

namespace DoughnutsPublishing.DnPDB.Engine;

internal enum Kind : byte
{
    Null, Boolean, Integer, Decimal, Double, String, Binary, Date, Time, Timestamp, TimestampTz, IntervalYM, IntervalDT, Uuid, Json,
    /// <summary>An interval of PostgreSQL, which keeps months, days and time apart.</summary>
    Interval,
    /// <summary>A list of values of one type.</summary>
    Array,
    /// <summary>A name with a number, by which it sorts: a value of an enum, or something in the catalog.</summary>
    Enum,
    /// <summary>What a variable of PL/SQL refers to: a collection or a cursor.</summary>
    Object
}

/// <summary>
/// One value. Numbers, dates and times live in the struct itself; strings, bytes, UUIDs and decimals of more than 63 bits are
/// referenced. Dates are day numbers, times ticks, and <c>_extra</c> is the scale of a decimal, a zone offset in minutes, or how a string compares.
/// </summary>
internal readonly struct SqlValue
{
    private readonly object? _ref;
    private readonly long _bits;
    private readonly short _extra;
    public readonly Kind Kind;

    private SqlValue(Kind kind, long bits, object? reference = null, short extra = 0)
    {
        Kind = kind;
        _bits = bits;
        _ref = reference;
        _extra = extra;
    }

    public static readonly SqlValue Null = default, True = new(Kind.Boolean, 1), False = new(Kind.Boolean, 0);

    public static SqlValue Bool(bool v) => v ? True : False;
    public static SqlValue Int(long v) => new(Kind.Integer, v);
    public static SqlValue Dbl(double v) => new(Kind.Double, BitConverter.DoubleToInt64Bits(v));
    public static SqlValue Str(string v) => new(Kind.String, 0, v);
    /// <summary>How a string compares: as if the shorter of two had blanks at its end, without regard to case, or with regard to it whatever the other says.</summary>
    public const short Padded = 1, NoCase = 2, Exact = 4;
    /// <summary>UUIDs in the order of SQL Server, which looks at the last six bytes first.</summary>
    public const short Guids = 8;
    /// <summary>Strings are equal only if all characters are, but come in the order of a language: a, B, c.</summary>
    public const short Linguistic = 16;
    /// <summary>The order and equality of a language, without regard to accents and case; with <see cref="Accents"/> or <see cref="Case"/> only without regard to case, or to neither.</summary>
    public const short MySql = 32, Accents = 64, Case = 128, ByCharacter = 256;
    /// <summary>The same value, which as a string compares in another way. All strings that meet must be alike in this, except for <see cref="Exact"/>.</summary>
    public SqlValue Marked(short how) => Kind == Kind.String && _extra != how ? new(Kind.String, 0, _ref, how) : Kind == Kind.Uuid && (how & Guids) != 0 ? new(Kind.Uuid, 0, _ref, Guids) : this;
    public static SqlValue Bytes(byte[] v) => new(Kind.Binary, 0, v);
    public static SqlValue Date(DateOnly v) => new(Kind.Date, v.DayNumber);
    public static SqlValue Time(long ticks) => new(Kind.Time, ticks);
    public static SqlValue Timestamp(long ticks) => new(Kind.Timestamp, ticks);
    public static SqlValue TimestampTz(long utcTicks, int offsetMinutes) => new(Kind.TimestampTz, utcTicks, null, (short)offsetMinutes);
    public static SqlValue Months(long v) => new(Kind.IntervalYM, v);
    public static SqlValue Span(long ticks) => new(Kind.IntervalDT, ticks);
    /// <summary>The time is in the struct, and months and days are referenced if there are any.</summary>
    public static SqlValue Interval(int months, int days, long ticks) => new(Kind.Interval, ticks, months == 0 && days == 0 ? null : new Calendar(months, days));
    public static SqlValue Array(SqlValue[] items) => new(Kind.Array, 0, items);
    public static SqlValue Enum(long order, string label) => new(Kind.Enum, order, label);
    public static SqlValue Object(object v) => new(Kind.Object, 0, v);
    public static SqlValue Uuid(Guid v) => new(Kind.Uuid, 0, v);
    public static SqlValue Json(string v) => new(Kind.Json, 0, v);

    public static SqlValue Dec(decimal v)
    {
        Span<int> parts = stackalloc int[4];
        decimal.GetBits(v, parts);
        var scale = (short)((parts[3] >> 16) & 0xFF);
        if (parts[2] != 0 || parts[1] < 0) return new(Kind.Decimal, 0, v, scale);
        var mantissa = ((long)parts[1] << 32) | (uint)parts[0];
        return new(Kind.Decimal, parts[3] < 0 ? -mantissa : mantissa, null, scale);
    }

    public bool IsNull => Kind == Kind.Null;
    public bool IsTrue => Kind == Kind.Boolean && _bits != 0;
    public bool IsFalse => Kind == Kind.Boolean && _bits == 0;
    public long Bits => _bits;
    public int OffsetMinutes => _extra;
    /// <summary>How a string compares.</summary>
    public short Mark => _extra;

    public string AsString => Unsafe.As<string>(_ref)!;
    public byte[] AsBytes => Unsafe.As<byte[]>(_ref)!;
    public Guid AsGuid => (Guid)_ref!;
    public DateOnly AsDate => DateOnly.FromDayNumber((int)_bits);
    public DateTimeOffset AsDateTimeOffset => new DateTimeOffset(_bits, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(_extra));
    /// <summary>The date and time shown for a value with time zone.</summary>
    public long LocalTicks => _bits + _extra * TimeSpan.TicksPerMinute;

    public object AsObject => _ref!;
    public SqlValue[] AsArray => Unsafe.As<SqlValue[]>(_ref)!;
    private sealed record Calendar(int Months, int Days);
    public int IntervalMonths => _ref is Calendar c ? c.Months : 0;
    public int IntervalDays => _ref is Calendar c ? c.Days : 0;
    // A month counts as 30 days
    private Int128 Length => ((Int128)IntervalMonths * 30 + IntervalDays) * TimeSpan.TicksPerDay + _bits;

    public decimal AsDecimal => Kind switch
    {
        Kind.Decimal when _ref != null => (decimal)_ref,
        Kind.Decimal => FromMantissa(_bits, _extra),
        Kind.Integer => _bits,
        _ => ToDecimal(BitConverter.Int64BitsToDouble(_bits))
    };

    public double AsDouble => Kind switch
    {
        Kind.Double => BitConverter.Int64BitsToDouble(_bits),
        Kind.Integer => _bits,
        _ => (double)AsDecimal
    };

    private static decimal FromMantissa(long mantissa, short scale)
    {
        var abs = mantissa < 0 ? unchecked((ulong)-mantissa) : (ulong)mantissa;
        return new decimal((int)abs, (int)(abs >> 32), 0, mantissa < 0, (byte)scale);
    }

    private static decimal ToDecimal(double v)
    {
        try { return (decimal)v; }
        catch (OverflowException) { throw Err.Make("22003", $"{v} does not fit in a NUMERIC."); }
    }

    /// <summary>Compares two values that are not null. NULL sorts below everything; use <see cref="Order"/> for that.</summary>
    public static int Compare(in SqlValue a, in SqlValue b)
    {
        // The most usual ones first, and the others apart: every sort and index goes through here
        if (a.Kind == b.Kind)
        {
            if (a.Kind == Kind.String && (a._extra | b._extra) == 0) return string.CompareOrdinal(a.AsString, b.AsString);
            if (a.Kind == Kind.Integer) return a._bits.CompareTo(b._bits);
        }
        return CompareOthers(a, b);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int CompareOthers(in SqlValue a, in SqlValue b)
    {
        if (a.Kind == b.Kind)
        {
            switch (a.Kind)
            {
                case Kind.String or Kind.Json: return (a._extra | b._extra) == 0 ? string.CompareOrdinal(a.AsString, b.AsString) : CompareMarked(a.AsString, b.AsString, a._extra | b._extra);
                case Kind.Decimal:
                    if (a._extra == b._extra && a._ref == null && b._ref == null) return a._bits.CompareTo(b._bits);
                    return a.AsDecimal.CompareTo(b.AsDecimal);
                case Kind.Double: return CompareDoubles(a.AsDouble, b.AsDouble);
                case Kind.Binary: return a.AsBytes.AsSpan().SequenceCompareTo(b.AsBytes);
                case Kind.Uuid: return (a._extra | b._extra) == 0 ? a.AsGuid.CompareTo(b.AsGuid) : new System.Data.SqlTypes.SqlGuid(a.AsGuid).CompareTo(new System.Data.SqlTypes.SqlGuid(b.AsGuid));
                case Kind.Interval: return a.Length.CompareTo(b.Length);
                case Kind.Array: return CompareArrays(a.AsArray, b.AsArray);
                default: return a._bits.CompareTo(b._bits);
            }
        }
        if (a.Kind == Kind.Double || b.Kind == Kind.Double) return CompareDoubles(a.AsDouble, b.AsDouble);
        return a.AsDecimal.CompareTo(b.AsDecimal);
    }

    private static int CompareDoubles(double a, double b) => a < b ? -1 : a > b ? 1 : a == b ? 0 : IsGreatest(a) ? double.IsNaN(b) ? 0 : 1 : IsGreatest(b) ? double.IsNaN(a) ? 0 : -1 : a.CompareTo(b);

    // A NaN with this mark is more than all numbers, as in DuckDB
    private const long Top = 1L << 50;
    private static bool IsGreatest(double d) => double.IsNaN(d) && (BitConverter.DoubleToInt64Bits(d) & Top) != 0;
    /// <summary>A number whose NaN is more than all numbers.</summary>
    public static SqlValue DblHigh(double d) => Dbl(double.IsNaN(d) ? BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(d) | Top) : d);

    private static int CompareArrays(SqlValue[] a, SqlValue[] b)
    {
        for (var i = 0; i < a.Length && i < b.Length; i++)
        {
            // Here NULL is above everything
            var c = a[i].IsNull ? b[i].IsNull ? 0 : 1 : b[i].IsNull ? -1 : Compare(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    private static readonly System.Globalization.CompareInfo Culture = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
    private const System.Globalization.CompareOptions WithoutCase = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreKanaType | System.Globalization.CompareOptions.IgnoreWidth;

    // Apart, so that comparing without marks stays short
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int CompareMarked(string a, string b, int how)
    {
        if ((how & ByCharacter) != 0) return (how & Padded) != 0 ? ComparePadded(a, b) : string.CompareOrdinal(a, b);
        if ((how & MySql) != 0) return (how & Padded) != 0 ? Culture.Compare(a.AsSpan().TrimEnd(' '), b.AsSpan().TrimEnd(' '), Options(how)) : Culture.Compare(a, b, Options(how));
        if ((how & Padded) == 0)
        {
            if ((how & NoCase) != 0) (a, b) = (a.ToLowerInvariant(), b.ToLowerInvariant());
            if (a == b) return 0;
            return (how & Exact) == 0 && Culture.Compare(a, b) is not 0 and var c ? c : string.CompareOrdinal(a, b);
        }
        return (how & (NoCase | Exact)) == NoCase ? Culture.Compare(a.AsSpan().TrimEnd(' '), b.AsSpan().TrimEnd(' '), WithoutCase) : ComparePadded(a, b);
    }

    public static System.Globalization.CompareOptions Options(int how) => (how & Case) != 0 ? System.Globalization.CompareOptions.None
        : (how & Accents) != 0 ? WithoutCase : WithoutCase | System.Globalization.CompareOptions.IgnoreNonSpace;

    private static int ComparePadded(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var c = string.CompareOrdinal(a, 0, b, 0, n);
        if (c != 0) return c;
        for (var i = n; i < a.Length; i++) if (a[i] != ' ') return a[i] - ' ';
        for (var i = n; i < b.Length; i++) if (b[i] != ' ') return ' ' - b[i];
        return 0;
    }

    /// <summary>A total order that includes NULL, which comes first.</summary>
    public static int Order(in SqlValue a, in SqlValue b)
    {
        if (a.Kind == Kind.Integer && b.Kind == Kind.Integer) return a._bits.CompareTo(b._bits);
        if (a.IsNull) return b.IsNull ? 0 : -1;
        return b.IsNull ? 1 : Compare(a, b);
    }

    public static bool Same(in SqlValue a, in SqlValue b)
    {
        if (a.Kind == Kind.String && b.Kind == Kind.String && ((a._extra | b._extra) & (Padded | NoCase | MySql)) == 0) return a.AsString == b.AsString;
        return Order(a, b) == 0;
    }

    /// <summary>Equal numbers have equal hashes, whatever their type.</summary>
    public int Hash() => Kind == Kind.String && _extra == 0 ? AsString.GetHashCode() : Kind == Kind.Integer ? _bits.GetHashCode() : HashOthers();

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private int HashOthers()
    {
        switch (Kind)
        {
            case Kind.Null: return 0;
            case Kind.String when (_extra & ByCharacter) != 0: return string.GetHashCode((_extra & Padded) != 0 ? AsString.AsSpan().TrimEnd(' ') : AsString);
            case Kind.String when (_extra & MySql) != 0: return Culture.GetHashCode((_extra & Padded) != 0 ? AsString.AsSpan().TrimEnd(' ') : AsString, Options(_extra));
            case Kind.String when (_extra & (Padded | NoCase)) == 0: return AsString.GetHashCode();
            case Kind.String when (_extra & Padded) == 0: return AsString.ToLowerInvariant().GetHashCode();
            case Kind.String when (_extra & (NoCase | Exact)) == NoCase: return Culture.GetHashCode(AsString.AsSpan().TrimEnd(' '), WithoutCase);
            case Kind.String when _extra != 0: return string.GetHashCode(AsString.AsSpan().TrimEnd(' '));
            case Kind.String or Kind.Json: return AsString.GetHashCode();
            case Kind.Integer: return _bits.GetHashCode();
            case Kind.Double or Kind.Decimal:
                var d = AsDouble;
                return Math.Abs(d) < 1L << 53 && Math.Truncate(d) == d ? ((long)d).GetHashCode() : Math.Abs(d) >= 1L << 53 && Math.Abs(d) < 9e18 ? (Kind == Kind.Decimal ? decimal.ToInt64(AsDecimal) : (long)d).GetHashCode() : d.GetHashCode();
            case Kind.Binary:
                var h = new HashCode();
                h.AddBytes(AsBytes);
                return h.ToHashCode();
            case Kind.Uuid: return AsGuid.GetHashCode();
            case Kind.Interval: return Length.GetHashCode();
            case Kind.Array:
                var all = 7;
                foreach (var v in AsArray) all = unchecked(all * 31 + v.Hash());
                return all;
            default: return _bits.GetHashCode();
        }
    }

    public override string ToString() => IsNull ? "NULL" : Convert.ToText(this, null);
}

/// <summary>Compares rows as a whole, with NULL equal to NULL. For grouping, DISTINCT and hash lookups.</summary>
internal sealed class RowComparer(int length = -1) : IEqualityComparer<SqlValue[]>
{
    public static readonly RowComparer Whole = new();

    public bool Equals(SqlValue[]? x, SqlValue[]? y)
    {
        var n = length < 0 ? x!.Length : length;
        for (var i = 0; i < n; i++)
            if (!SqlValue.Same(x![i], y![i])) return false;
        return true;
    }

    public int GetHashCode(SqlValue[] row)
    {
        var n = length < 0 ? row.Length : length;
        var hash = 17;
        for (var i = 0; i < n; i++) hash = unchecked(hash * 31 + row[i].Hash());
        return hash;
    }
}
