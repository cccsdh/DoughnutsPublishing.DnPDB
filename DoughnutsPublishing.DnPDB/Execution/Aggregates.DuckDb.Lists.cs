namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>All rows at once, for what needs them together. Nothing but NULL gives NULL.</summary>
internal sealed class DuckAll(Func<List<SqlValue[]>, SqlValue> result, bool nulls = false) : Accumulator
{
    private readonly List<SqlValue[]> _rows = [];
    public override void Add(SqlValue[] v) { if (nulls || !v[0].IsNull) _rows.Add(v); }
    public override SqlValue Result() => _rows.Count == 0 ? SqlValue.Null : result(_rows);
}

/// <summary>first, last and any_value.</summary>
internal sealed class DuckFirst(bool last, bool nulls) : Accumulator
{
    private SqlValue _v;
    private bool _any;
    public override void Add(SqlValue[] v)
    {
        if (_any && !last || !nulls && v[0].IsNull) return;
        (_v, _any) = (v[0], true);
    }
    public override SqlValue Result() => _v;
}

/// <summary>arg_max and arg_min: the value of the row in which another one is greatest. The first of equals counts.</summary>
internal sealed class DuckBest(int sign, bool nulls) : Accumulator
{
    private SqlValue _value, _by;
    public override void Add(SqlValue[] v)
    {
        if (v[1].IsNull || !nulls && v[0].IsNull) return;
        if (_by.IsNull || SqlValue.Compare(v[1], _by) * sign > 0) (_value, _by) = (v[0], v[1]);
    }
    public override SqlValue Result() => _value;
}

/// <summary>Bits of whole numbers and of BIT put together.</summary>
internal sealed class DuckBits(string name) : Accumulator
{
    private SqlValue _v;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_v.IsNull) { _v = v[0]; return; }
        if (_v.Kind == Kind.String)
        {
            if (_v.AsString.Length != v[0].AsString.Length) throw Err.Make("22026", "Invalid Input Error: Cannot " + name[4..] + " bit strings of different sizes");
            _v = SqlValue.Str(string.Concat(_v.AsString.Zip(v[0].AsString, (a, b) => Of(a - '0', b - '0') == 0 ? '0' : '1')));
        }
        else if (_v.Kind == Kind.Integer && v[0].Kind == Kind.Integer) _v = SqlValue.Int((long)Of(_v.Bits, v[0].Bits));
        else _v = SqlValue.Dec((decimal)Of((Int128)_v.AsDecimal, (Int128)v[0].AsDecimal));
    }
    private Int128 Of(Int128 a, Int128 b) => name switch { "BIT_AND" => a & b, "BIT_OR" => a | b, _ => a ^ b };
    public override SqlValue Result() => _v;
}

/// <summary>The sums that skewness and kurtosis need.</summary>
internal sealed class DuckShape(string name) : Accumulator
{
    private double _n, _s1, _s2, _s3, _s4;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        var x = v[0].AsDouble;
        _n++;
        _s1 += x;
        _s2 += x * x;
        _s3 += Math.Pow(x, 3);
        _s4 += Math.Pow(x, 4);
    }

    public override SqlValue Result()
    {
        var n = _n;
        var t = 1 / n;
        if (name == "SKEWNESS")
        {
            if (n <= 2) return SqlValue.Null;
            var p = Math.Pow(t * (_s2 - _s1 * _s1 * t), 3);
            if (p < 0) p = 0;
            var div = Math.Sqrt(p);
            if (div == 0) return SqlValue.DblHigh(double.NaN);
            return SqlValue.DblHigh(Math.Sqrt(n * (n - 1)) / (n - 2) * t * (_s3 - 3 * _s2 * _s1 * t + 2 * Math.Pow(_s1, 3) * t * t) / div);
        }
        if (n < (name == "KURTOSIS" ? 4 : 1)) return SqlValue.Null;
        var m4 = t * (_s4 - 4 * _s3 * _s1 * t + 6 * _s2 * _s1 * _s1 * t * t - 3 * Math.Pow(_s1, 4) * Math.Pow(t, 3));
        var m2 = t * (_s2 - _s1 * _s1 * t);
        if (m2 <= 0) return SqlValue.Null;
        if (name == "KURTOSIS_POP") return SqlValue.DblHigh(m4 / (m2 * m2) - 3);
        return SqlValue.DblHigh((n - 1) * ((n + 1) * m4 / (m2 * m2) - 3 * (n - 1)) / ((n - 2) * (n - 3)));
    }
}

/// <summary>The functions of linear regression. The first value is y, the second x.</summary>
internal sealed class DuckRegression(string name) : Accumulator
{
    private long _n;
    private double _mx, _my, _xx, _yy, _xy;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull || v[1].IsNull) return;
        double y = v[0].AsDouble, x = v[1].AsDouble;
        _n++;
        double dx = x - _mx, dy = y - _my;
        _mx += dx / _n;
        _my += dy / _n;
        _xx += dx * (x - _mx);
        _yy += dy * (y - _my);
        _xy += dx * (y - _my);
    }

    public override SqlValue Result()
    {
        if (name == "REGR_COUNT") return SqlValue.Int(_n);
        if (_n == 0) return SqlValue.Null;
        switch (name)
        {
            case "REGR_AVGX": return Of(_mx);
            case "REGR_AVGY": return Of(_my);
            case "REGR_SXX": return Of(_xx);
            case "REGR_SYY": return Of(_yy);
            case "REGR_SXY": return Of(_xy);
            case "REGR_R2": return _xx == 0 ? SqlValue.Null : Of(_yy == 0 ? 1 : _xy * _xy / (_xx * _yy));
        }
        if (_xx == 0) return SqlValue.Null;
        var slope = _xy / _n / (_xx / _n);
        return Of(name == "REGR_SLOPE" ? slope : _my - slope * _mx);

        static SqlValue Of(double d) => SqlValue.DblHigh(d);
    }
}

/// <summary>An aggregate function over the values of a list: list_sum, list_aggregate(l, 'sum').</summary>
internal sealed class XListAggregate : X
{
    private readonly X _list;
    private readonly AggCall _call;
    private readonly int _slot;

    public XListAggregate(X list, AggCall call, int slot)
    {
        (_list, _call, _slot, Type) = (list, call, slot, call.Type);
        Slots = list.Slots | (Union(call.All) - SlotSet.Of(slot));
        Volatile = list.Volatile || call.All.Any(x => x.Volatile);
        HasSubquery = list.HasSubquery || call.All.Any(x => x.HasSubquery);
    }

    public override SqlValue Eval(Ctx c)
    {
        var list = _list.Eval(c);
        if (list.IsNull) return list;
        var acc = _call.Start();
        var before = c.Rows[_slot];
        try
        {
            foreach (var item in list.AsArray)
            {
                c.Rows[_slot] = [item];
                _call.Add(c, acc);
            }
        }
        finally { c.Rows[_slot] = before; }
        return acc.Result();
    }

    public override string ToString() => $"{_call} IN {_list} #{_slot}";
}

/// <summary>What a lambda function does with each value of a list.</summary>
internal enum EachUse { Transform, Filter, Reduce }

internal sealed class XEach : X
{
    private readonly EachUse _use;
    private readonly X _list, _body;
    private readonly X? _first;
    private readonly int _slot;
    private readonly string _text;

    /// <summary>The first value is what list_reduce starts with.</summary>
    public XEach(EachUse use, X list, X body, X? first, int slot, SqlType type, string text)
    {
        (_use, _list, _body, _first, _slot, Type, _text) = (use, list, body, first, slot, type, text);
        Slots = list.Slots | (body.Slots - SlotSet.Of(slot)) | (first?.Slots ?? SlotSet.Empty);
        Volatile = list.Volatile || body.Volatile || first is { Volatile: true };
        HasSubquery = list.HasSubquery || body.HasSubquery || first is { HasSubquery: true };
    }

    public override SqlValue Eval(Ctx c)
    {
        var list = _list.Eval(c);
        if (list.IsNull) return list;
        var items = list.AsArray;
        var before = c.Rows[_slot];
        try
        {
            if (_use == EachUse.Reduce)
            {
                if (items.Length == 0 && _first == null) throw Err.Make("22023", "Parameter Not Allowed Error: Cannot perform list_reduce on an empty input list");
                var from = _first == null ? 1 : 0;
                var so = _first == null ? items[0] : _first.Eval(c);
                for (var i = from; i < items.Length; i++)
                {
                    c.Rows[_slot] = [so, items[i], SqlValue.Int(i + 1)];
                    so = _body.Eval(c);
                }
                return so;
            }
            var result = new List<SqlValue>(items.Length);
            for (var i = 0; i < items.Length; i++)
            {
                c.Rows[_slot] = [items[i], SqlValue.Int(i + 1)];
                var v = _body.Eval(c);
                if (_use == EachUse.Transform) result.Add(v);
                else if (v.IsTrue) result.Add(items[i]);
            }
            return SqlValue.Array([.. result]);
        }
        finally { c.Rows[_slot] = before; }
    }

    public override string ToString() => $"{_text}({_list}, #{_slot}: {_body}{(_first == null ? "" : ", " + _first)})";
}

/// <summary>approx_count_distinct, which is exact here.</summary>
internal sealed class DuckDistinct : Accumulator
{
    private readonly HashSet<SqlValue[]> _seen = new(new RowComparer(1));
    public override void Add(SqlValue[] v) { if (!v[0].IsNull) _seen.Add(v); }
    public override SqlValue Result() => SqlValue.Int(_seen.Count);
}
