using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed class DuckSum(SqlType type) : Accumulator
{
    private bool _any;
    private decimal _d;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _any = true;
        try { _d += v[0].AsDecimal; }
        catch (OverflowException) { throw Err.Make("22003", "Out of Range Error: Overflow in HUGEINT addition"); }
    }

    public override SqlValue Result() => _any ? SqlValue.Dec(type.Scale > 0 && _d.Scale < type.Scale ? Convert.Rescale(_d, Math.Min(type.Scale, 28)) : _d) : SqlValue.Null;
}

internal sealed class DuckAverage : Accumulator
{
    private long _n;
    private decimal _d;
    private double _f;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _n++;
        if (v[0].Kind == Kind.Double) _f += v[0].AsDouble;
        else
            try { _d += v[0].AsDecimal; }
            catch (OverflowException) { throw Err.Make("22003", "Out of Range Error: Overflow in HUGEINT addition"); }
    }

    public override SqlValue Result() => _n == 0 ? SqlValue.Null : SqlValue.DblHigh(((double)_d + _f) / _n);
}

/// <summary>The mean of dates and times.</summary>
internal sealed class DuckMeanTime(SqlType type) : Accumulator
{
    private long _n;
    private Int128 _sum;
    public override void Add(SqlValue[] v) { if (!v[0].IsNull) { _n++; _sum += v[0].Bits; } }
    public override SqlValue Result()
    {
        if (_n == 0) return SqlValue.Null;
        var t = (long)(_sum / _n);
        t -= t % 10;
        return type.Code switch { SqlTypeCode.Time => SqlValue.Time(t), SqlTypeCode.TimestampTz => SqlValue.TimestampTz(t, 0), _ => SqlValue.Timestamp(t) };
    }
}

/// <summary>Variance as DuckDB adds it up, so that the last digits are the same.</summary>
internal sealed class DuckMoments(string name) : Accumulator
{
    private long _n;
    private double _mean, _squares;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        var x = v[0].AsDouble;
        _n++;
        var delta = x - _mean;
        _mean += delta / _n;
        _squares += delta * (x - _mean);
    }
    public override SqlValue Result()
    {
        if (_n == 0 || _n == 1 && name.EndsWith("SAMP")) return SqlValue.Null;
        var d = _n == 1 ? 0 : _squares / (name.EndsWith("SAMP") ? _n - 1 : _n);
        return SqlValue.DblHigh(name.StartsWith("STDDEV") ? Math.Sqrt(d) : d);
    }
}

internal sealed class DuckJoined : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_sb == null) _sb = new StringBuilder();
        else if (!v[1].IsNull) _sb.Append(v[1].AsString);
        _sb.Append(v[0].AsString);
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : SqlValue.Str(_sb.ToString());
}
