using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed class PgIntervals(bool average) : Accumulator
{
    private long _n, _months, _days;
    private decimal _ticks;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _n++;
        if (v[0].Kind == Kind.IntervalDT) { _ticks += v[0].Bits; return; }
        _months += v[0].IntervalMonths;
        _days += v[0].IntervalDays;
        _ticks += v[0].Bits;
    }
    public override SqlValue Result()
    {
        if (_n == 0) return SqlValue.Null;
        if (_months != (int)_months || _days != (int)_days || Math.Abs(_ticks) > long.MaxValue) throw Err.Make("22008", "The interval is out of range.");
        var sum = SqlValue.Interval((int)_months, (int)_days, (long)_ticks);
        return average ? PostgreSqlDates.Multiply(sum, 1.0 / _n) : sum;
    }
}

internal sealed class PgAverage : Accumulator
{
    private long _n;
    private decimal _sum;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _n++;
        try { _sum += v[0].AsDecimal; }
        catch (OverflowException) { throw Err.Make("22003", "The sum is out of range for numeric."); }
    }
    public override SqlValue Result() => _n == 0 ? SqlValue.Null : SqlValue.Dec(PostgreSqlMath.Divide(_sum, _n));
}

/// <summary>The variance of exact numbers, which is exact as well.</summary>
internal sealed class PgVariance(string name) : Accumulator
{
    private long _n;
    private decimal _sum, _squares;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _n++;
        try { _sum += v[0].AsDecimal; _squares += v[0].AsDecimal * v[0].AsDecimal; }
        catch (OverflowException) { throw Err.Make("22003", "The sum of squares is out of range for numeric."); }
    }
    public override SqlValue Result()
    {
        var sample = name.EndsWith("SAMP");
        if (_n == 0 || sample && _n == 1) return SqlValue.Null;
        try
        {
            var top = _n * _squares - _sum * _sum;
            if (top <= 0) return SqlValue.Dec(0);
            var variance = PostgreSqlMath.Divide(top, (decimal)_n * (sample ? _n - 1 : _n));
            return SqlValue.Dec(name[0] == 'S' ? PostgreSqlMath.Sqrt(variance) : variance);
        }
        catch (OverflowException) { throw Err.Make("22003", "The sum of squares is out of range for numeric."); }
    }
}

/// <summary>Statistics of floating point numbers, computed in the order of PostgreSQL so that rounding is the same.</summary>
internal sealed class PgMoments(string name) : Accumulator
{
    private long _n;
    private double _sumY, _sumX, _yy, _xx, _xy;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || v.Length > 1 && v[1].IsNull) return;
        double y = v[0].AsDouble, x = v.Length > 1 ? v[1].AsDouble : 0;
        _n++;
        _sumY += y;
        _sumX += x;
        if (_n == 1) return;
        double dy = y * _n - _sumY, dx = x * _n - _sumX, scale = 1.0 / ((double)_n * (_n - 1));
        if (v.Length == 1) { _yy += dy * dy / ((double)_n * (_n - 1)); return; }
        _yy += dy * dy * scale;
        _xx += dx * dx * scale;
        _xy += dx * dy * scale;
    }
    public override SqlValue Result()
    {
        if (_n == 0 || _n == 1 && name.EndsWith("SAMP")) return SqlValue.Null;
        return name switch
        {
            "VAR_POP" => SqlValue.Dbl(_yy / _n), "VAR_SAMP" => SqlValue.Dbl(_yy / (_n - 1)), "STDDEV_POP" => SqlValue.Dbl(Math.Sqrt(_yy / _n)), "STDDEV_SAMP" => SqlValue.Dbl(Math.Sqrt(_yy / (_n - 1))),
            "COVAR_POP" => SqlValue.Dbl(_xy / _n), "COVAR_SAMP" => SqlValue.Dbl(_xy / (_n - 1)), _ => _xx == 0 || _yy == 0 ? SqlValue.Null : SqlValue.Dbl(_xy / Math.Sqrt(_xx * _yy))
        };
    }
}

internal sealed class PgBits(string name) : Accumulator
{
    private long? _bits;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _bits = _bits is not { } b ? v[0].Bits : name switch { "BIT_AND" => b & v[0].Bits, "BIT_OR" => b | v[0].Bits, _ => b ^ v[0].Bits };
    }
    public override SqlValue Result() => _bits is { } b ? SqlValue.Int(b) : SqlValue.Null;
}

internal sealed class PgJoined : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_sb == null) _sb = new StringBuilder();
        else if (!v[1].IsNull) _sb.Append(v[1].AsString);
        _sb.Append(v[0].AsString);
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : Dialect.PostgreSql.String(_sb.ToString());
}

internal sealed class PgArray : Accumulator
{
    private readonly List<SqlValue> _items = [];
    public override void Add(SqlValue[] v) => _items.Add(v[0]);
    public override SqlValue Result() => _items.Count == 0 ? SqlValue.Null : SqlValue.Array([.. _items]);
}

// The last argument is the time zone, in which timestamps are written
internal sealed class PgJsonArray(SqlType type, bool normal, bool absent) : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull && absent) return;
        _sb = _sb == null ? new StringBuilder("[") : _sb.Append(", ");
        if (type.Code == SqlTypeCode.Array && !normal && _sb.Length > 1 && !v[0].IsNull) _sb.Append("\n ");
        PostgreSqlJson.Append(_sb, v[0], type, PostgreSqlDates.Zone(v[1].AsString), normal);
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : normal ? PostgreSqlJson.Read(_sb + "]", true) : SqlValue.Json(_sb + "]");
}

internal sealed class PgJsonObject(SqlType type, bool normal) : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) throw Err.Make("22004", "The name of a field cannot be NULL.");
        _sb = _sb == null ? new StringBuilder("{ ") : _sb.Append(", ");
        PostgreSqlJson.Quote(v[0].AsString, _sb);
        _sb.Append(" : ");
        PostgreSqlJson.Append(_sb, v[1], type, PostgreSqlDates.Zone(v[2].AsString), normal);
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : normal ? PostgreSqlJson.Read(_sb + "}", true) : SqlValue.Json(_sb + " }");
}

// The arguments are the fraction, or an array of them, and the ordered value
internal sealed class PgPercentile(bool interpolate) : Accumulator
{
    private readonly List<SqlValue> _values = [];
    private SqlValue _fraction;
    public override void Add(SqlValue[] v)
    {
        _fraction = v[0];
        if (!v[1].IsNull) _values.Add(v[1]);
    }
    public override SqlValue Result()
    {
        if (_values.Count == 0 || _fraction.IsNull) return SqlValue.Null;
        return _fraction.Kind == Kind.Array ? SqlValue.Array(Array.ConvertAll(_fraction.AsArray, f => f.IsNull ? f : At(f.AsDouble))) : At(_fraction.AsDouble);
    }

    private SqlValue At(double fraction)
    {
        if (fraction is < 0 or > 1) throw Err.Make("22003", $"The percentile {fraction} is not between 0 and 1.");
        if (!interpolate) return _values[Math.Max(0, (int)Math.Ceiling(fraction * _values.Count) - 1)];
        var at = fraction * (_values.Count - 1);
        SqlValue low = _values[(int)Math.Floor(at)], high = _values[(int)Math.Ceiling(at)];
        var part = at - Math.Floor(at);
        return low.Kind == Kind.Double ? SqlValue.Dbl(low.AsDouble + (high.AsDouble - low.AsDouble) * part) : PostgreSqlDates.Add(low, PostgreSqlDates.Multiply(PostgreSqlDates.Add(high, low, -1, null), part), 1, null);
    }
}

// Of values that come in order, the first of those that come most often
internal sealed class PgMode : Accumulator
{
    private SqlValue _best, _last;
    private int _most, _count;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _count = !_last.IsNull && SqlValue.Same(_last, v[0]) ? _count + 1 : 1;
        _last = v[0];
        if (_count > _most) (_best, _most) = (v[0], _count);
    }
    public override SqlValue Result() => _best;
}
