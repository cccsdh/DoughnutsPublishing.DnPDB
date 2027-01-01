namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed record Frame(FrameUnit Unit, BoundKind Start, X? StartOffset, BoundKind End, X? EndOffset, FrameExclusion Exclusion);

/// <summary>One window function of a query. Aggregates are in Agg, the rest is known by its name.</summary>
internal sealed class WinCall(string name, X[] args, SqlType type, X[] partition, SortKey[] order, Frame frame)
{
    public string Name => name;
    public X[] Args => args;
    public SqlType Type => type;
    public X[] Partition => partition;
    public SortKey[] Order => order;
    public Frame Frame => frame;
    public AggCall? Agg { get; init; }
    public bool IgnoreNulls { get; init; }

    public string Sorting => $"PARTITION BY {string.Join(", ", (object[])partition)} ORDER BY {string.Join(", ", (object[])order)}";
    public IEnumerable<X?> All => [.. args, .. partition, .. order.Select(o => o.E), frame.StartOffset, frame.EndOffset, .. Agg?.All ?? []];
    public override string ToString() => $"{(object?)Agg ?? $"{name}({string.Join(", ", (object[])args)})"}{(IgnoreNulls ? " IGNORE NULLS" : "")} OVER ({Sorting} {frame})";
}

internal sealed class WindowOp : Op
{
    private readonly Op _child;
    private readonly WinCall[] _calls;
    private readonly int _slot;

    public WindowOp(Op child, WinCall[] calls, int slot)
    {
        (_child, _calls, _slot) = (child, calls, slot);
        Out = [.. child.Out, slot];
        Has(child);
        Fills(slot);
        Reads(calls.SelectMany(w => w.All));
        Estimate = child.Estimate;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var rows = new List<object?>();
        foreach (var _ in _child.Run(c)) rows.Add(Save(c, _child.Out));
        var results = new SqlValue[rows.Count][];
        for (var i = 0; i < results.Length; i++) results[i] = new SqlValue[_calls.Length];
        foreach (var group in _calls.Select((call, i) => (call, i)).GroupBy(p => p.call.Sorting))
        {
            var first = group.First().call;
            var keys = new (SqlValue[] Partition, SqlValue[] Order)[rows.Count];
            for (var i = 0; i < keys.Length; i++)
            {
                Restore(c, _child.Out, rows[i]);
                keys[i] = (Values(c, first.Partition), Array.ConvertAll(first.Order, o => o.E.Eval(c)));
            }
            var order = new int[rows.Count];
            for (var i = 0; i < order.Length; i++) order[i] = i;
            var default_ = default(KeyComparer);
            Array.Sort(order, (a, b) =>
            {
                var x = default_.Compare(keys[a].Partition, keys[b].Partition);
                if (x == 0) x = SortKey.Compare(first.Order, keys[a].Order, keys[b].Order);
                return x != 0 ? x : a.CompareTo(b);
            });
            for (var start = 0; start < order.Length;)
            {
                var end = start + 1;
                while (end < order.Length && RowComparer.Whole.Equals(keys[order[start]].Partition, keys[order[end]].Partition)) end++;
                var part = new Partition(this, c, rows, new ArraySegment<int>(order, start, end - start), keys, first.Order);
                foreach (var (call, i) in group) part.Compute(call, i, results);
                start = end;
            }
        }
        for (var i = 0; i < rows.Count; i++)
        {
            Restore(c, _child.Out, rows[i]);
            c.Rows[_slot] = results[i];
            yield return true;
        }
    }

    private sealed class Partition
    {
        private readonly WindowOp _op;
        private readonly Ctx _c;
        private readonly List<object?> _rows;
        private readonly ArraySegment<int> _order;
        private readonly (SqlValue[] Partition, SqlValue[] Order)[] _keys;
        private readonly SortKey[] _sort;
        // For each position, the first position of its peers and the one after the last
        private readonly int[] _from, _to;

        public Partition(WindowOp op, Ctx c, List<object?> rows, ArraySegment<int> order, (SqlValue[], SqlValue[])[] keys, SortKey[] sort)
        {
            (_op, _c, _rows, _order, _keys, _sort) = (op, c, rows, order, keys, sort);
            _from = new int[order.Count];
            _to = new int[order.Count];
            for (var s = 0; s < order.Count;)
            {
                var e = s + 1;
                while (e < order.Count && SortKey.Compare(sort, _keys[order[s]].Order, _keys[order[e]].Order) == 0) e++;
                for (var i = s; i < e; i++) (_from[i], _to[i]) = (s, e);
                s = e;
            }
        }

        private void Go(int position) => Restore(_c, _op._child.Out, _rows[_order[position]]);

        private SqlValue At(X x, int position)
        {
            Go(position);
            return x.Eval(_c);
        }

        public void Compute(WinCall call, int column, SqlValue[][] results)
        {
            var n = _order.Count;
            void Set(int i, SqlValue v) => results[_order[i]][column] = v;
            SqlValue Part(int a, int b) => call.Type.IsDecimal ? SqlValue.Dec(OracleText.Strip((decimal)a / b)) : SqlValue.Dbl((double)a / b);
            switch (call.Name)
            {
                case "ROW_NUMBER":
                    for (var i = 0; i < n; i++) Set(i, SqlValue.Int(i + 1));
                    return;
                case "RANK":
                    for (var i = 0; i < n; i++) Set(i, SqlValue.Int(_from[i] + 1));
                    return;
                case "DENSE_RANK":
                    for (int i = 0, rank = 0; i < n; i++) Set(i, SqlValue.Int(_from[i] == i ? ++rank : rank));
                    return;
                case "PERCENT_RANK":
                    for (var i = 0; i < n; i++) Set(i, n > 1 ? Part(_from[i], n - 1) : Part(0, 1));
                    return;
                case "CUME_DIST":
                    for (var i = 0; i < n; i++) Set(i, Part(_to[i], n));
                    return;
                case "NTILE":
                {
                    var v = At(call.Args[0], 0);
                    if (v.IsNull) return;
                    if (v.Bits <= 0) throw Err.Make("22014", "The argument of NTILE must be positive.");
                    long size = n / v.Bits, extra = n % v.Bits, large = extra * (size + 1);
                    for (var i = 0; i < n; i++) Set(i, SqlValue.Int(i < large ? i / (size + 1) + 1 : extra + (i - large) / size + 1));
                    return;
                }
                case "LAG" or "LEAD":
                    for (var i = 0; i < n; i++)
                    {
                        var offset = call.Args.Length > 1 ? At(call.Args[1], i) : SqlValue.Int(1);
                        if (offset.IsNull) continue;
                        if (offset.Bits < 0) throw Err.Make("22012", $"The offset of {call.Name} cannot be negative.");
                        var step = call.Name == "LAG" ? -1 : 1;
                        var value = SqlValue.Null;
                        var found = false;
                        if (!call.IgnoreNulls || offset.Bits == 0)
                        {
                            var at = i + step * Math.Min(offset.Bits, n);
                            if (at >= 0 && at < n) (value, found) = (At(call.Args[0], (int)at), true);
                        }
                        else
                        {
                            var left = offset.Bits;
                            for (var at = i + step; at >= 0 && at < n && !found; at += step)
                            {
                                var v = At(call.Args[0], at);
                                if (!v.IsNull && --left == 0) (value, found) = (v, true);
                            }
                        }
                        if (!found && call.Args.Length > 2) value = At(call.Args[2], i);
                        Set(i, value);
                    }
                    return;
            }

            var frame = call.Frame;
            if (call.Agg is { } agg && frame is { Start: BoundKind.UnboundedPreceding, Exclusion: FrameExclusion.NoOthers })
            {
                // The frame only grows
                var acc = agg.Start();
                var done = 0;
                var last = SqlValue.Null;
                var known = false;
                for (var i = 0; i < n; i++)
                {
                    var end = Math.Max(done, EndOf(frame, i));
                    if (end > done || !known)
                    {
                        for (; done < end; done++) { Go(done); agg.Add(_c, acc); }
                        last = acc.Result();
                        known = true;
                    }
                    Set(i, last);
                }
                return;
            }
            for (var i = 0; i < n; i++)
            {
                _c.Tick();
                var (start, end) = (StartOf(frame, i), EndOf(frame, i));
                bool Skip(int p) => frame.Exclusion switch
                {
                    FrameExclusion.CurrentRow => p == i,
                    FrameExclusion.Group => p >= _from[i] && p < _to[i],
                    FrameExclusion.Ties => p != i && p >= _from[i] && p < _to[i],
                    _ => false
                };
                if (call.Agg is { } a)
                {
                    var acc = a.Start();
                    for (var p = start; p < end; p++) if (!Skip(p)) { Go(p); a.Add(_c, acc); }
                    Set(i, acc.Result());
                    continue;
                }
                long nth = 1;
                if (call.Name == "NTH_VALUE")
                {
                    var v = At(call.Args[1], i);
                    if (v.IsNull) continue;
                    nth = v.Bits > 0 ? v.Bits : throw Err.Make("22016", "The position of NTH_VALUE must be positive.");
                }
                var backwards = call.Name == "LAST_VALUE";
                for (var k = 0; k < end - start; k++)
                {
                    var p = backwards ? end - 1 - k : start + k;
                    if (Skip(p)) continue;
                    var v = At(call.Args[0], p);
                    if (call.IgnoreNulls && v.IsNull) continue;
                    if (--nth > 0) continue;
                    Set(i, v);
                    break;
                }
            }
        }

        private int StartOf(Frame f, int i) => f.Start switch
        {
            BoundKind.UnboundedPreceding => 0,
            BoundKind.CurrentRow => f.Unit == FrameUnit.Rows ? i : _from[i],
            _ => Offset(f, f.Start, f.StartOffset!, i, true)
        };

        private int EndOf(Frame f, int i) => f.End switch
        {
            BoundKind.UnboundedFollowing => _order.Count,
            BoundKind.CurrentRow => f.Unit == FrameUnit.Rows ? i + 1 : _to[i],
            _ => Offset(f, f.End, f.EndOffset!, i, false)
        };

        private int Offset(Frame f, BoundKind kind, X offset, int i, bool start)
        {
            var n = _order.Count;
            var v = At(offset, i);
            if (v.IsNull || v.Kind is Kind.Integer && v.Bits < 0 || v.Kind is Kind.Decimal or Kind.Double && v.AsDouble < 0 || v.Kind is Kind.IntervalDT or Kind.IntervalYM && v.Bits < 0)
                throw Err.Make("22013", "The distance of a window frame cannot be NULL or negative.");
            var back = kind == BoundKind.Preceding;
            if (f.Unit == FrameUnit.Rows)
            {
                var d = Math.Min(v.Bits, n);
                return (int)Math.Clamp(i + (back ? -d : d) + (start ? 0 : 1), 0, n);
            }
            if (f.Unit == FrameUnit.Groups)
            {
                var p = i;
                for (var k = v.Bits; k > 0; k--)
                {
                    p = back ? _from[p] - 1 : _to[p];
                    if (p < 0) return 0;
                    if (p >= n) return n;
                }
                return start ? _from[p] : _to[p];
            }
            var key = _keys[_order[i]].Order[0];
            if (key.IsNull) return start ? _from[i] : _to[i];
            var limit = DateMath.Shift(key, v, back != _sort[0].Descending);
            // The first position inside the limit, or the first one past it
            for (var p = 0; p < n; p++)
            {
                var other = _keys[_order[p]].Order[0];
                if (other.IsNull)
                {
                    if (p < i) continue;
                    return p;
                }
                var o = SqlValue.Compare(other, limit);
                if (_sort[0].Descending) o = -o;
                if (start ? o >= 0 : o > 0) return p;
            }
            return n;
        }
    }

    protected override string Label => $"Window {List(_calls)} #{_slot}";
}
