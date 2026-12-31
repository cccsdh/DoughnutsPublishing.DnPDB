using System.Numerics;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The statistics of one or two numbers, with all their digits. The second is what the first depends on.</summary>
internal sealed class OracleStatistics(string name, bool isDouble) : Accumulator
{
    private BigInteger _n, _x, _y, _xx, _xy, _yy;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || v.Length > 1 && v[1].IsNull) return;
        BigInteger y = OracleMath.Whole(v[0].AsDecimal), x = v.Length > 1 ? OracleMath.Whole(v[1].AsDecimal) : 0;
        _n += 1;
        _y += y;
        _yy += y * y;
        if (v.Length == 1) return;
        _x += x;
        _xx += x * x;
        _xy += x * y;
    }

    public override SqlValue Result()
    {
        var unit = BigInteger.Pow(10, 28);
        // All are n * n times as large as the variances
        BigInteger vx = _n * _xx - _x * _x, vy = _n * _yy - _y * _y, c = _n * _xy - _x * _y;
        var square = unit * unit;
        if (name == "REGR_COUNT") return SqlValue.Dec((decimal)_n);
        if (_n == 0) return SqlValue.Null;
        decimal? d = name switch
        {
            "STDDEV" or "VARIANCE" when _n == 1 => 0,
            "STDDEV_SAMP" or "VAR_SAMP" or "COVAR_SAMP" when _n == 1 => null,
            "STDDEV" or "STDDEV_SAMP" => OracleMath.RootOfRatio(vy, _n * (_n - 1) * square),
            "VARIANCE" or "VAR_SAMP" => OracleMath.Ratio(vy, _n * (_n - 1) * square),
            "STDDEV_POP" => OracleMath.RootOfRatio(vy, _n * _n * square),
            "VAR_POP" => OracleMath.Ratio(vy, _n * _n * square),
            "COVAR_SAMP" => OracleMath.Ratio(c, _n * (_n - 1) * square),
            "COVAR_POP" => OracleMath.Ratio(c, _n * _n * square),
            "CORR" => vx.IsZero || vy.IsZero ? null : c.Sign * OracleMath.RootOfRatio(c * c, vx * vy),
            "REGR_SLOPE" => vx.IsZero ? null : OracleMath.Ratio(c, vx),
            // (y * vx - x * c) / (n * vx)
            "REGR_INTERCEPT" => vx.IsZero ? null : OracleMath.Ratio(_y * vx - _x * c, _n * vx * unit),
            "REGR_R2" => vx.IsZero ? null : vy.IsZero ? 1 : OracleMath.Ratio(c * c, vx * vy),
            "REGR_AVGX" => OracleMath.Ratio(_x, _n * unit),
            "REGR_AVGY" => OracleMath.Ratio(_y, _n * unit),
            "REGR_SXX" => OracleMath.Ratio(vx, _n * square),
            "REGR_SYY" => OracleMath.Ratio(vy, _n * square),
            "REGR_SXY" => OracleMath.Ratio(c, _n * square),
            _ => throw Err.Internal(name)
        };
        return d is not { } result ? SqlValue.Null : isDouble ? SqlValue.Dbl((double)result) : SqlValue.Dec(result);
    }
}

/// <summary>MEDIAN and PERCENTILE_CONT, also of dates. The arguments are the fraction and the ordered value.</summary>
internal sealed class OraclePercentile(SqlType type) : Accumulator
{
    private readonly List<SqlValue> _values = [];
    private decimal _fraction;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || v[0].AsDecimal is < 0 or > 1) throw Err.Make("22003", "The fraction of a percentile must be between 0 and 1.").As(30492);
        _fraction = v[0].AsDecimal;
        if (!v[1].IsNull) _values.Add(v[1]);
    }

    public override SqlValue Result()
    {
        if (_values.Count == 0) return SqlValue.Null;
        var at = _fraction * (_values.Count - 1);
        var part = at - decimal.Floor(at);
        SqlValue low = _values[(int)decimal.Floor(at)], high = _values[(int)decimal.Ceiling(at)];
        if (part == 0) return low;
        if (type.IsFloat) return SqlValue.Dbl(low.AsDouble + (high.AsDouble - low.AsDouble) * (double)part);
        if (type.IsNumber) return SqlValue.Dec(OracleText.Strip(low.AsDecimal + (high.AsDecimal - low.AsDecimal) * part));
        var bits = low.Bits + (long)((high.Bits - low.Bits) * part);
        return type.IsInterval ? type.Code == SqlTypeCode.IntervalYM ? SqlValue.Months(bits) : SqlValue.Span(bits)
            : low.Kind == Kind.TimestampTz ? SqlValue.TimestampTz(bits, low.OffsetMinutes) : SqlValue.Timestamp(OracleText.IsDate(type) ? bits - bits % TimeSpan.TicksPerSecond : bits);
    }
}

/// <summary>RANK(3) WITHIN GROUP (ORDER BY x): where a row would stand if it were there.</summary>
internal sealed class OraclePlace(string name, SortKey[] order) : Accumulator
{
    private long _all, _less, _same, _distinct;
    private SqlValue[]? _last;

    public override void Add(SqlValue[] v)
    {
        var n = order.Length;
        var c = SortKey.Compare(order, v[n..], v[..n]);
        _all++;
        if (c == 0) _same++;
        if (c >= 0) return;
        _less++;
        if (_last == null || SortKey.Compare(order, _last, v[n..]) != 0) _distinct++;
        _last = v[n..];
    }

    public override SqlValue Result() => name switch
    {
        "RANK" => SqlValue.Int(_less + 1),
        "DENSE_RANK" => SqlValue.Int(_distinct + 1),
        "PERCENT_RANK" => SqlValue.Dec(_all == 0 ? 0 : OracleText.Strip((decimal)_less / _all)),
        _ => SqlValue.Dec(OracleText.Strip((decimal)(_less + _same + 1) / (_all + 1)))
    };
}

/// <summary>STATS_MODE: the value that comes most often.</summary>
internal sealed class OracleMode : Accumulator
{
    private readonly Dictionary<SqlValue[], int> _counts = new(RowComparer.Whole);
    private SqlValue _best;
    private int _most;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _counts.TryGetValue(v, out var n);
        _counts[v] = ++n;
        if (n > _most || n == _most && SqlValue.Compare(v[0], _best) < 0) (_most, _best) = (n, v[0]);
    }
    public override SqlValue Result() => _best;
}

/// <summary>BIT_AND_AGG, BIT_OR_AGG and BIT_XOR_AGG.</summary>
internal sealed class OracleBits(string name) : Accumulator
{
    private long? _n;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        var x = (long)v[0].AsDecimal;
        _n = _n is not { } n ? x : name switch { "BIT_AND_AGG" => n & x, "BIT_OR_AGG" => n | x, _ => n ^ x };
    }
    public override SqlValue Result() => _n is { } n ? SqlValue.Int(n) : SqlValue.Null;
}

/// <summary>LISTAGG: at most 4000 bytes, and then either an error or a mark at the end.</summary>
internal sealed class OracleList(string? filler, bool counts) : Accumulator
{
    private const int Most = 4000;
    private readonly List<(string Text, string Separator)> _items = [];
    private long _length;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        var (text, separator) = (v[0].AsString, v.Length > 1 && !v[1].IsNull ? v[1].AsString : "");
        _length += Encoding.UTF8.GetByteCount(text) + (_items.Count == 0 ? 0 : Encoding.UTF8.GetByteCount(separator));
        if (_length > Most && filler == null) throw Err.Make("22001", "result of string concatenation is too long").As(1489);
        _items.Add((text, separator));
    }

    public override SqlValue Result()
    {
        if (_items.Count == 0) return SqlValue.Null;
        var sb = new StringBuilder();
        var keep = _items.Count;
        if (_length > Most)
        {
            var length = _length;
            // The last separator stays, before the mark
            for (; keep > 0 && length + Encoding.UTF8.GetByteCount(_items[^1].Separator + End()) > Most; keep--)
                length -= Encoding.UTF8.GetByteCount(_items[keep - 1].Text) + (keep == 1 ? 0 : Encoding.UTF8.GetByteCount(_items[keep - 1].Separator));
        }
        for (var i = 0; i < keep; i++) sb.Append(i == 0 ? "" : _items[i].Separator).Append(_items[i].Text);
        if (keep < _items.Count) sb.Append(keep == 0 ? "" : _items[^1].Separator).Append(End());
        return SqlValue.Str(sb.ToString());

        string End() => filler + (counts ? $"({_items.Count - keep})" : "");
    }
}

/// <summary>COLLECT, and CAST(MULTISET(...)), which also takes no rows and NULL.</summary>
internal sealed class OracleCollected(PsShape shape, bool all) : Accumulator
{
    private readonly PsTable _made = new(shape);

    public override void Add(SqlValue[] v)
    {
        if (!all && v[0].IsNull) return;
        if (_made.Size >= shape.Limit) throw Err.Make("22000", "output values are of a different length or too many for the VARRAY").As(22814);
        _made.Extend(1, v[0]);
    }

    public override SqlValue Result() => SqlValue.Object(_made);
}
