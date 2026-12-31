using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>One aggregate function of a query.</summary>
internal sealed class AggCall(string name, X[] args, SqlType type)
{
    public string Name { get; } = name;
    public X[] Args { get; } = args;
    public SqlType Type { get; } = type;
    public bool Distinct { get; init; }
    public X? Filter { get; init; }
    public SortKey[] Order { get; init; } = [];
    public bool AbsentNulls { get; init; }
    /// <summary>Whether only the first rows of the order count, or the last. NULL is all of them.</summary>
    public bool? KeepsLast { get; init; }

    public IEnumerable<X> All => [.. Args, .. Filter == null ? [] : new[] { Filter }, .. Order.Select(o => o.E)];
    public override string ToString() => $"{(KeepsLast == null ? "" : KeepsLast == true ? "LAST " : "FIRST ")}{Name}({(Distinct ? "DISTINCT " : "")}{string.Join(", ", (object[])Args)}){(Order.Length == 0 ? "" : $" ORDER BY {string.Join(", ", (object[])Order)}")}{(Filter == null ? "" : $" FILTER {Filter}")}";

    /// <summary>Makes the accumulator, for functions that only one dialect has.</summary>
    public Func<Accumulator>? Own { get; init; }

    public Accumulator Start()
    {
        var a = Own?.Invoke() ?? Name switch
        {
            "COUNT" => (Accumulator)new Count(),
            "SUM" => new Sum(Type),
            "AVG" => new Average(Type),
            "MIN" => new Extreme(-1),
            "MAX" => new Extreme(1),
            "EVERY" => new Truth(false),
            "ANY" or "SOME" => new Truth(true),
            "ANY_VALUE" => new AnyValue(),
            "STDDEV_POP" or "STDDEV_SAMP" or "VAR_POP" or "VAR_SAMP" => new Variance(Name),
            "COVAR_POP" or "COVAR_SAMP" or "CORR" => new Covariance(Name),
            "LISTAGG" => new Joined(),
            "PERCENTILE_CONT" or "PERCENTILE_DISC" => new Percentile(Name == "PERCENTILE_CONT", Type),
            "JSON_ARRAYAGG" => new JsonArrayOf(AbsentNulls),
            "JSON_OBJECTAGG" => new JsonObjectOf(AbsentNulls),
            _ => throw Err.Internal(Name)
        };
        if (Order.Length > 0 && KeepsLast == null) a = new Sorted(this, a);
        if (Distinct) a = new Unique(a, Args.Length);
        return KeepsLast == null ? a : new Kept(this, a);
    }

    /// <summary>Adds the current row.</summary>
    public void Add(Ctx c, Accumulator a)
    {
        if (Filter != null && !Filter.Eval(c).IsTrue) return;
        var v = new SqlValue[Args.Length + Order.Length];
        for (var i = 0; i < Args.Length; i++) v[i] = Args[i].Eval(c);
        for (var i = 0; i < Order.Length; i++) v[Args.Length + i] = Order[i].E.Eval(c);
        a.Add(v);
    }
}

internal abstract class Accumulator
{
    public abstract void Add(SqlValue[] v);
    /// <summary>The value so far; more rows can follow.</summary>
    public abstract SqlValue Result();
}

internal sealed class Unique(Accumulator inner, int args) : Accumulator
{
    private readonly HashSet<SqlValue[]> _seen = new(new RowComparer(args));
    public override void Add(SqlValue[] v) { if (_seen.Add(v)) inner.Add(v); }
    public override SqlValue Result() => inner.Result();
}

/// <summary>KEEP (DENSE_RANK FIRST ORDER BY ...): the rows that come first, or last, with all that are equal to them.</summary>
internal sealed class Kept(AggCall call, Accumulator inner) : Accumulator
{
    private readonly List<SqlValue[]> _rows = [];
    private SqlValue[]? _best;

    public override void Add(SqlValue[] v)
    {
        var keys = v[call.Args.Length..];
        if (_best != null)
        {
            var c = SortKey.Compare(call.Order, keys, _best);
            if (call.KeepsLast == true ? c < 0 : c > 0) return;
            if (c != 0) _rows.Clear();
        }
        _best = keys;
        _rows.Add(v[..call.Args.Length]);
    }

    public override SqlValue Result()
    {
        foreach (var r in _rows) inner.Add(r);
        _rows.Clear();
        return inner.Result();
    }
}

internal sealed class Sorted(AggCall call, Accumulator inner) : Accumulator
{
    private readonly List<SqlValue[]> _rows = [];
    public override void Add(SqlValue[] v) => _rows.Add(v);
    public override SqlValue Result()
    {
        var n = call.Args.Length;
        foreach (var r in _rows.Select(r => (Row: r, Keys: r[n..])).Order(Comparer<(SqlValue[] Row, SqlValue[] Keys)>.Create((a, b) => SortKey.Compare(call.Order, a.Keys, b.Keys)))) inner.Add(r.Row);
        _rows.Clear();
        return inner.Result();
    }
}

internal sealed class Count : Accumulator
{
    private long _n;
    public override void Add(SqlValue[] v) { if (v.Length == 0 || !v[0].IsNull) _n++; }
    public override SqlValue Result() => SqlValue.Int(_n);
}

internal sealed class Sum(SqlType type) : Accumulator
{
    private bool _any;
    private long _n;
    private decimal _d;
    private double _f;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _any = true;
        try
        {
            if (type.IsInteger || type.IsInterval) _n = checked(_n + v[0].Bits);
            else if (type.IsDecimal) _d += v[0].AsDecimal;
            else _f += v[0].AsDouble;
        }
        catch (OverflowException) { throw Err.Make("22003", $"The sum is out of range for {type}."); }
    }

    public override SqlValue Result() => !_any ? SqlValue.Null
        : type.Code == SqlTypeCode.IntervalYM ? SqlValue.Months(_n) : type.Code == SqlTypeCode.IntervalDT ? SqlValue.Span(_n)
        : type.IsInteger ? type.Code != SqlTypeCode.Integer || _n == (int)_n ? SqlValue.Int(_n) : throw Err.Make("22003", $"The sum {_n} is out of range for {type}.") : type.IsDecimal ? SqlValue.Dec(_d) : SqlValue.Dbl(_f);
}

internal sealed class Average(SqlType type) : Accumulator
{
    private long _n;
    private decimal _d;
    private double _f;

    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _n++;
        try
        {
            if (type.IsFloat) _f += v[0].AsDouble;
            else _d += type.IsInterval ? v[0].Bits : v[0].AsDecimal;
        }
        catch (OverflowException) { throw Err.Make("22003", "The sum for AVG is out of range."); }
    }

    public override SqlValue Result() => _n == 0 ? SqlValue.Null
        : type.Code == SqlTypeCode.IntervalYM ? SqlValue.Months((long)(_d / _n)) : type.Code == SqlTypeCode.IntervalDT ? SqlValue.Span((long)(_d / _n))
        : type.IsFloat ? SqlValue.Dbl(_f / _n) : type.IsInteger ? SqlValue.Int((long)(_d / _n)) : SqlValue.Dec(_d / _n);
}

internal sealed class Extreme(int sign) : Accumulator
{
    private SqlValue _best;
    public override void Add(SqlValue[] v)
    {
        if (!v[0].IsNull && (_best.IsNull || SqlValue.Compare(v[0], _best) * sign > 0)) _best = v[0];
    }
    public override SqlValue Result() => _best;
}

internal sealed class Truth(bool any) : Accumulator
{
    private SqlValue _v;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_v.IsNull || v[0].IsTrue == any) _v = v[0];
    }
    public override SqlValue Result() => _v;
}

internal sealed class AnyValue : Accumulator
{
    private SqlValue _v;
    public override void Add(SqlValue[] v) { if (_v.IsNull) _v = v[0]; }
    public override SqlValue Result() => _v;
}

internal sealed class Variance(string name) : Accumulator
{
    private long _n;
    private double _mean, _m2;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        var x = v[0].AsDouble;
        _n++;
        var d = x - _mean;
        _mean += d / _n;
        _m2 += d * (x - _mean);
    }
    public override SqlValue Result()
    {
        var sample = name.EndsWith("SAMP");
        if (_n == 0 || sample && _n == 1) return SqlValue.Null;
        var variance = _m2 / (sample ? _n - 1 : _n);
        return SqlValue.Dbl(name[0] == 'S' ? Math.Sqrt(variance) : variance);
    }
}

internal sealed class Covariance(string name) : Accumulator
{
    private long _n;
    private double _x, _y, _xy, _xx, _yy;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || v[1].IsNull) return;
        double y = v[0].AsDouble, x = v[1].AsDouble;
        _n++;
        double dx = x - _x, dy = y - _y;
        _x += dx / _n;
        _y += dy / _n;
        _xx += dx * (x - _x);
        _yy += dy * (y - _y);
        _xy += dx * (y - _y);
    }
    public override SqlValue Result()
    {
        if (_n == 0 || name == "COVAR_SAMP" && _n == 1) return SqlValue.Null;
        if (name == "CORR") return _xx == 0 || _yy == 0 ? SqlValue.Null : SqlValue.Dbl(_xy / Math.Sqrt(_xx * _yy));
        return SqlValue.Dbl(_xy / (name == "COVAR_SAMP" ? _n - 1 : _n));
    }
}

internal sealed class Joined : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_sb == null) _sb = new StringBuilder();
        else if (v.Length > 1 && !v[1].IsNull) _sb.Append(v[1].AsString);
        _sb.Append(v[0].AsString);
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : SqlValue.Str(_sb.ToString());
}

// The arguments are the fraction and the ordered value
internal sealed class Percentile(bool interpolate, SqlType type) : Accumulator
{
    private readonly List<SqlValue> _values = [];
    private double _fraction;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || v[0].AsDouble is < 0 or > 1) throw Err.Make("22003", "The fraction of a percentile must be between 0 and 1.");
        _fraction = v[0].AsDouble;
        if (!v[1].IsNull) _values.Add(v[1]);
    }
    public override SqlValue Result()
    {
        if (_values.Count == 0) return SqlValue.Null;
        if (!interpolate) return _values[Math.Max(0, (int)Math.Ceiling(_fraction * _values.Count) - 1)];
        var at = _fraction * (_values.Count - 1);
        SqlValue low = _values[(int)Math.Floor(at)], high = _values[(int)Math.Ceiling(at)];
        var part = at - Math.Floor(at);
        return type.IsFloat ? SqlValue.Dbl(low.AsDouble + (high.AsDouble - low.AsDouble) * part) : SqlValue.Dec(low.AsDecimal + (high.AsDecimal - low.AsDecimal) * (decimal)part);
    }
}

internal sealed class JsonArrayOf(bool absent) : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull && absent) return;
        _sb = _sb == null ? new StringBuilder("[") : _sb.Append(',');
        _sb.Append(Convert.ToJson(v[0]));
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : SqlValue.Json(_sb + "]");
}

internal sealed class JsonObjectOf(bool absent) : Accumulator
{
    private StringBuilder? _sb;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) throw Err.Make("22004", "The key of a JSON object cannot be NULL.");
        if (v[1].IsNull && absent) return;
        _sb = _sb == null ? new StringBuilder("{") : _sb.Append(',');
        _sb.Append(Convert.ToJson(SqlValue.Str(v[0].AsString))).Append(':').Append(Convert.ToJson(v[1]));
    }
    public override SqlValue Result() => _sb == null ? SqlValue.Null : SqlValue.Json(_sb + "}");
}

/// <summary>
/// Groups rows. One slot gets the keys, the other a number telling which keys are left out (for GROUPING) followed by the aggregates.
/// </summary>
internal sealed class Aggregate : Op
{
    private readonly Op _child;
    private readonly X[] _keys;
    private readonly bool[][] _sets;
    private readonly AggCall[] _calls;
    private readonly int _keySlot, _slot;

    public Aggregate(Op child, X[] keys, bool[][] sets, AggCall[] calls, int keySlot, int slot)
    {
        (_child, _keys, _sets, _calls, _keySlot, _slot) = (child, keys, sets, calls, keySlot, slot);
        Out = [keySlot, slot];
        Has(child);
        Fills(keySlot, slot);
        Reads(keys);
        Reads(calls.SelectMany(a => a.All));
        Estimate = keys.Length == 0 ? 1 : Math.Max(1, child.Estimate / 5);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var groups = new (Dictionary<SqlValue[], Accumulator[]> Map, List<SqlValue[]> Order)[_sets.Length];
        for (var s = 0; s < _sets.Length; s++) groups[s] = (new(RowComparer.Whole), []);
        // Without keys there is always one group
        var single = _keys.Length == 0 && _sets.Length == 1 ? Start() : null;
        foreach (var _ in _child.Run(c))
        {
            if (single != null)
            {
                for (var i = 0; i < _calls.Length; i++) _calls[i].Add(c, single[i]);
                continue;
            }
            var key = Values(c, _keys);
            for (var s = 0; s < _sets.Length; s++)
            {
                var k = key;
                if (Array.IndexOf(_sets[s], false) >= 0)
                {
                    k = (SqlValue[])key.Clone();
                    for (var i = 0; i < k.Length; i++) if (!_sets[s][i]) k[i] = SqlValue.Null;
                }
                if (!groups[s].Map.TryGetValue(k, out var acc))
                {
                    groups[s].Map[k] = acc = Start();
                    groups[s].Order.Add(k);
                }
                for (var i = 0; i < _calls.Length; i++) _calls[i].Add(c, acc[i]);
            }
        }
        for (var s = 0; s < _sets.Length; s++)
        {
            long missing = 0;
            for (var i = 0; i < _keys.Length; i++) if (!_sets[s][i]) missing |= 1L << i;
            // How many sets before are the same, for GROUP_ID
            if (_sets.Length > 1 && _keys.Length <= 56) missing |= (long)_sets.Take(s).Count(x => x.AsSpan().SequenceEqual(_sets[s])) << 56;
            if (single != null) { groups[s].Map[[]] = single; groups[s].Order.Add([]); }
            else if (groups[s].Order.Count == 0 && Array.IndexOf(_sets[s], true) < 0)
            {
                var none = new SqlValue[_keys.Length];
                groups[s].Map[none] = Start();
                groups[s].Order.Add(none);
            }
            foreach (var k in groups[s].Order)
            {
                var acc = groups[s].Map[k];
                var row = new SqlValue[_calls.Length + 1];
                row[0] = SqlValue.Int(missing);
                for (var i = 0; i < acc.Length; i++) row[i + 1] = acc[i].Result();
                c.Rows[_keySlot] = k;
                c.Rows[_slot] = row;
                yield return true;
            }
        }
    }

    private Accumulator[] Start() => Array.ConvertAll(_calls, a => a.Start());

    protected override string Label => $"Group{(_keys.Length == 0 ? "" : $" by {List(_keys)}")}{(_calls.Length == 0 ? "" : $": {List(_calls)}")} #{_keySlot} #{_slot}";
}
