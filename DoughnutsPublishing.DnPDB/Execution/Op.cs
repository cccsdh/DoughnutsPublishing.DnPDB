using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// A step of a plan. Running it puts one row after the other into its slots; the values yielded mean nothing. Steps hold no state of
/// their own, so that several statements can run the same plan at once.
/// </summary>
internal abstract class Op
{
    /// <summary>The slots that hold the current row for the steps above.</summary>
    public int[] Out { get; protected init; } = [];
    private SlotSet _defined, _used;
    /// <summary>The slots it reads but does not fill: those of queries around it, or of tables to its left.</summary>
    public SlotSet Free => _used - _defined;
    public bool Volatile { get; private set; }
    /// <summary>A guess at the number of rows.</summary>
    public double Estimate { get; set; } = 1;
    protected List<Op> Kids { get; } = [];

    public SlotSet OutSet => Out.Aggregate(SlotSet.Empty, (s, o) => s | SlotSet.Of(o));

    protected void Has(params Op[] kids)
    {
        foreach (var k in kids)
        {
            Kids.Add(k);
            _defined |= k._defined;
            _used |= k._used;
            Volatile |= k.Volatile;
        }
    }

    protected void Reads(params IEnumerable<X?> expressions)
    {
        foreach (var x in expressions)
        {
            if (x == null) continue;
            _used |= x.Slots;
            Volatile |= x.Volatile;
        }
    }

    protected void Reads(SlotSet slots) => _used |= slots;
    protected void Fills(params int[] slots) { foreach (var s in slots) _defined |= SlotSet.Of(s); }
    protected void ChangesData() => Volatile = true;

    public abstract IEnumerable<bool> Run(Ctx c);

    protected abstract string Label { get; }

    public void Explain(StringBuilder sb, int depth)
    {
        sb.Append(' ', depth * 2).Append(Label).Append('\n');
        foreach (var k in Kids) k.Explain(sb, depth + 1);
    }

    // ---- Rows set aside. One slot is kept as its row, several as an array of rows.

    protected static object? Save(Ctx c, int[] slots)
    {
        if (slots.Length == 1) return c.Rows[slots[0]];
        var rows = new SqlValue[]?[slots.Length];
        for (var i = 0; i < rows.Length; i++) rows[i] = c.Rows[slots[i]];
        return rows;
    }

    protected static void Restore(Ctx c, int[] slots, object? saved)
    {
        if (slots.Length == 1) { c.Rows[slots[0]] = (SqlValue[]?)saved; return; }
        var rows = (SqlValue[]?[])saved!;
        for (var i = 0; i < rows.Length; i++) c.Rows[slots[i]] = rows[i];
    }

    protected static SqlValue[] Values(Ctx c, X[] xs)
    {
        var v = new SqlValue[xs.Length];
        for (var i = 0; i < v.Length; i++) v[i] = xs[i].Eval(c);
        return v;
    }

    protected static string List(IEnumerable<object> items) => string.Join(", ", items);
}

internal sealed class OneRow : Op
{
    public override IEnumerable<bool> Run(Ctx c) { yield return true; }
    protected override string Label => "One row";
}

internal sealed class Nothing : Op
{
    public Nothing(int[] slots) { Out = slots; Fills(slots); }
    public override IEnumerable<bool> Run(Ctx c) { yield break; }
    protected override string Label => "Nothing";
}

internal sealed class Scan : Op
{
    private readonly int _slot;
    public readonly TableDef Table;
    /// <summary>The index whose order to follow, -1 for the row id.</summary>
    private readonly int _index;
    private readonly bool _reverse;

    public Scan(int slot, TableDef table, int index = -1, bool reverse = false)
    {
        (_slot, Table, _index, _reverse) = (slot, table, index, reverse);
        Out = [slot];
        Fills(slot);
    }

    public Scan Ordered(int index, bool reverse) => new(_slot, Table, index, reverse) { Estimate = Estimate };

    public override IEnumerable<bool> Run(Ctx c)
    {
        var data = c.Seen.Table(Table.Id);
        if (_index >= 0)
        {
            var k = _reverse ? data.Indexes[_index]!.Last() : data.Indexes[_index]!.First();
            while (_reverse ? k.Previous() : k.Next())
            {
                c.Tick();
                data.Rows.TryGet(k.Value, out var row);
                c.Rows[_slot] = row;
                yield return true;
            }
            yield break;
        }
        var cursor = _reverse ? data.Rows.Last() : data.Rows.First();
        while (_reverse ? cursor.Previous() : cursor.Next())
        {
            c.Tick();
            c.Rows[_slot] = cursor.Value;
            yield return true;
        }
    }

    protected override string Label => $"Scan {Table.Name} #{_slot}{(_index >= 0 ? $" in order of {Table.Indexes[_index].Name}" : _reverse ? " in order of its key" : "")}{(_reverse ? " backwards" : "")}";
}

internal sealed record Bound(X Value, bool Inclusive);

/// <summary>Reads rows through an index, or directly by row id. Any holds alternatives for the column after the equal ones.</summary>
internal sealed class Seek : Op
{
    private readonly int _slot, _index;
    private readonly TableDef _table;
    private readonly X[] _equal;
    private readonly X[]? _any;
    private readonly Bound? _low, _high;

    public Seek(int slot, TableDef table, int index, X[] equal, X[]? any, Bound? low, Bound? high)
    {
        (_slot, _table, _index, _equal, _any, _low, _high) = (slot, table, index, equal, any, low, high);
        Out = [slot];
        Fills(slot);
        Reads(equal);
        Reads(any ?? []);
        Reads(low?.Value, high?.Value);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var prefix = new SqlValue[_equal.Length + (_any == null ? 0 : 1)];
        for (var i = 0; i < _equal.Length; i++)
        {
            prefix[i] = _equal[i].Eval(c);
            if (prefix[i].IsNull) return [];
        }
        SqlValue low = default, high = default;
        if (_low != null && (low = _low.Value.Eval(c)).IsNull || _high != null && (high = _high.Value.Eval(c)).IsNull) return [];
        if (_any == null) return _index < 0 ? ById(c, prefix, low, high) : ByIndex(c, prefix, low, high);
        return Alternatives(c, prefix);
    }

    private IEnumerable<bool> Alternatives(Ctx c, SqlValue[] prefix)
    {
        var values = _any!.Select(x => x.Eval(c)).Where(v => !v.IsNull).ToList();
        values.Sort((a, b) => SqlValue.Compare(a, b));
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0 && SqlValue.Same(values[i], values[i - 1])) continue;
            var key = (SqlValue[])prefix.Clone();
            key[^1] = values[i];
            foreach (var _ in _index < 0 ? ById(c, key, default, default) : ByIndex(c, key, default, default)) yield return true;
        }
    }

    private IEnumerable<bool> ById(Ctx c, SqlValue[] prefix, SqlValue low, SqlValue high)
    {
        var rows = c.Seen.Table(_table.Id).Rows;
        if (prefix.Length == 1)
        {
            if (Whole(prefix[0], out var id) && rows.TryGet(id, out var row))
            {
                c.Tick();
                c.Rows[_slot] = row;
                yield return true;
            }
            yield break;
        }
        long from = long.MinValue, to = long.MaxValue;
        if (_low != null && !Limit(low, _low.Inclusive, true, out from) || _high != null && !Limit(high, _high.Inclusive, false, out to)) yield break;
        var cursor = rows.Seek(from);
        while (cursor.Next() && cursor.Key <= to)
        {
            c.Tick();
            c.Rows[_slot] = cursor.Value;
            yield return true;
        }
    }

    private static bool Whole(SqlValue v, out long id)
    {
        id = v.Bits;
        if (v.Kind == Kind.Integer) return true;
        if (v.Kind == Kind.Double && !(Math.Abs(v.AsDouble) < 9e18)) return false;
        var d = v.AsDecimal;
        if (d != decimal.Truncate(d) || d < long.MinValue || d > long.MaxValue) return false;
        id = (long)d;
        return true;
    }

    // The smallest or largest whole number that satisfies the bound; false when there is none
    private static bool Limit(SqlValue v, bool inclusive, bool lower, out long n)
    {
        n = lower ? long.MinValue : long.MaxValue;
        if (v.Kind != Kind.Integer)
        {
            var d = v.AsDouble;
            if (double.IsNaN(d) || Math.Abs(d) >= 9e18) return double.IsNaN(d) ? lower : d < 0 == lower;
            var exact = v.AsDecimal;
            var whole = lower ? decimal.Ceiling(exact) : decimal.Floor(exact);
            inclusive |= whole != exact;
            v = SqlValue.Int((long)whole);
        }
        if (!inclusive && v.Bits == (lower ? long.MaxValue : long.MinValue)) return false;
        n = inclusive ? v.Bits : lower ? v.Bits + 1 : v.Bits - 1;
        return true;
    }

    private IEnumerable<bool> ByIndex(Ctx c, SqlValue[] prefix, SqlValue low, SqlValue high)
    {
        var data = c.Seen.Table(_table.Id);
        var n = prefix.Length;
        var ranged = _low != null || _high != null;
        // NULL sorts first and is in no range
        SqlValue[] start = ranged ? [.. prefix, _low != null ? low : SqlValue.Null] : prefix;
        var cursor = data.Indexes[_index]!.Seek(start);
        while (cursor.Next())
        {
            var key = cursor.Key;
            if (!TableData.StartsWith(key, prefix, n)) yield break;
            if (ranged)
            {
                if (key[n].IsNull || _low is { Inclusive: false } && SqlValue.Same(key[n], low)) continue;
                if (_high != null && SqlValue.Compare(key[n], high) is var o && (o > 0 || o == 0 && !_high.Inclusive)) yield break;
            }
            c.Tick();
            data.Rows.TryGet(cursor.Value, out var row);
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label
    {
        get
        {
            var columns = _index < 0 ? [_table.RowIdColumn] : _table.Indexes[_index].Columns;
            var terms = _equal.Select((e, i) => $"{_table.Columns[columns[i]].Name} = {e}").ToList();
            var next = _equal.Length < columns.Length ? _table.Columns[columns[_equal.Length]].Name : "";
            if (_any != null) terms.Add($"{next} IN ({List(_any)})");
            if (_low != null) terms.Add($"{next} {(_low.Inclusive ? ">=" : ">")} {_low.Value}");
            if (_high != null) terms.Add($"{next} {(_high.Inclusive ? "<=" : "<")} {_high.Value}");
            return $"Seek {_table.Name} #{_slot} by {(_index < 0 ? _table.PrimaryKey!.Name : _table.Indexes[_index].Name)}: {string.Join(" AND ", terms)}";
        }
    }
}

/// <summary>Rows that do not come from a table: INFORMATION_SCHEMA.</summary>
internal sealed class Computed : Op
{
    private readonly int _slot;
    private readonly string _name;
    private readonly Func<Ctx, IEnumerable<SqlValue[]>> _rows;

    public Computed(int slot, string name, Func<Ctx, IEnumerable<SqlValue[]>> rows)
    {
        (_slot, _name, _rows) = (slot, name, rows);
        Out = [slot];
        Fills(slot);
        Estimate = 100;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var row in _rows(c))
        {
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label => $"Compute {_name} #{_slot}";
}

internal sealed class ValuesOp : Op
{
    public int Count => _rows.Length;
    private readonly int _slot;
    private readonly X[][] _rows;

    public ValuesOp(int slot, X[][] rows)
    {
        (_slot, _rows) = (slot, rows);
        Out = [slot];
        Fills(slot);
        Reads(rows.SelectMany(r => r));
        Estimate = rows.Length;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var row in _rows)
        {
            c.Rows[_slot] = Values(c, row);
            yield return true;
        }
    }

    protected override string Label => $"{_rows.Length} constant row(s) #{_slot}";
}

internal sealed class Filter : Op
{
    private readonly Op _child;
    private readonly X[] _all;

    public Filter(Op child, IEnumerable<X> all)
    {
        _child = child;
        // Subqueries are dear, so they come last
        _all = [.. all.OrderBy(x => x.HasSubquery)];
        Out = child.Out;
        Has(child);
        Reads(_all);
        Estimate = Math.Max(1, child.Estimate / 3);
    }

    public Op Child => _child;
    public Filter Over(Op child) => new(child, _all);

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var _ in _child.Run(c))
        {
            var pass = true;
            foreach (var x in _all)
                if (!x.Eval(c).IsTrue) { pass = false; break; }
            if (pass) yield return true;
        }
    }

    protected override string Label => $"Filter {string.Join(" AND ", (object[])_all)}";
}

/// <summary>Reads its child once into a hash table, then finds the rows for each probe. The child must not look outside.</summary>
internal sealed class HashLookup : Op
{
    private readonly Op _child;
    private readonly X[] _build, _probe;
    private readonly bool[] _nulls;
    private readonly int _cache;

    // nulls: for each part of the key, whether NULL finds NULL
    public HashLookup(Op child, X[] build, X[] probe, bool[] nulls, int cache)
    {
        (_child, _build, _probe, _nulls, _cache) = (child, build, probe, nulls, cache);
        Out = child.Out;
        Has(child);
        Reads(build);
        Reads(probe);
        Estimate = Math.Max(1, child.Estimate / 10);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var key = Values(c, _probe);
        if (Missing(key)) yield break;
        var table = (Dictionary<SqlValue[], List<object?>>)(c.Cache[_cache] ??= Build(c));
        if (!table.TryGetValue(key, out var rows)) yield break;
        foreach (var r in rows)
        {
            Restore(c, Out, r);
            yield return true;
        }
    }

    private bool Missing(SqlValue[] key)
    {
        for (var i = 0; i < key.Length; i++) if (key[i].IsNull && !_nulls[i]) return true;
        return false;
    }

    private Dictionary<SqlValue[], List<object?>> Build(Ctx c)
    {
        var table = new Dictionary<SqlValue[], List<object?>>(RowComparer.Whole);
        foreach (var _ in _child.Run(c))
        {
            var key = Values(c, _build);
            if (Missing(key)) continue;
            if (!table.TryGetValue(key, out var rows)) table[key] = rows = [];
            rows.Add(Save(c, Out));
        }
        return table;
    }

    protected override string Label => $"Hash lookup {List(_build.Zip(_probe, (b, p) => $"{b} = {p}"))}";
}

/// <summary>Keeps the rows of a child that will be run again and again. The child must not look outside.</summary>
internal sealed class Keep : Op
{
    private readonly Op _child;
    private readonly int _cache;

    public Keep(Op child, int cache)
    {
        (_child, _cache) = (child, cache);
        Out = child.Out;
        Has(child);
        Estimate = child.Estimate;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        if (c.Cache[_cache] is not List<object?> rows)
        {
            rows = [];
            foreach (var _ in _child.Run(c)) rows.Add(Save(c, Out));
            c.Cache[_cache] = rows;
        }
        foreach (var r in rows)
        {
            Restore(c, Out, r);
            yield return true;
        }
    }

    protected override string Label => "Keep rows";
}

/// <summary>For each row on the left, runs the right side, which can look at that row. This is every join; the right side makes it fast.</summary>
internal sealed class Loop : Op
{
    private readonly Op _left, _right;
    private readonly bool _outer;

    public Loop(Op left, Op right, bool outer)
    {
        (_left, _right, _outer) = (left, right, outer);
        Out = [.. left.Out, .. right.Out];
        Has(left, right);
        Estimate = Math.Max(1, left.Estimate * right.Estimate);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var _ in _left.Run(c))
        {
            var any = false;
            foreach (var __ in _right.Run(c))
            {
                any = true;
                yield return true;
            }
            if (any || !_outer) continue;
            foreach (var s in _right.Out) c.Rows[s] = null;
            yield return true;
        }
    }

    protected override string Label => _outer ? "Left join" : "Join";
}

internal sealed class FullJoin : Op
{
    private readonly Op _left, _right;
    private readonly X[] _leftKeys, _rightKeys, _rest;

    public FullJoin(Op left, Op right, X[] leftKeys, X[] rightKeys, X[] rest)
    {
        (_left, _right, _leftKeys, _rightKeys, _rest) = (left, right, leftKeys, rightKeys, rest);
        Out = [.. left.Out, .. right.Out];
        Has(left, right);
        Reads(leftKeys);
        Reads(rightKeys);
        Reads(rest);
        Estimate = left.Estimate + right.Estimate;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var rows = new List<object?>();
        var table = new Dictionary<SqlValue[], List<int>>(RowComparer.Whole);
        foreach (var _ in _right.Run(c))
        {
            var key = Values(c, _rightKeys);
            if (!Array.Exists(key, v => v.IsNull))
            {
                if (!table.TryGetValue(key, out var list)) table[key] = list = [];
                list.Add(rows.Count);
            }
            rows.Add(Save(c, _right.Out));
        }
        var matched = new bool[rows.Count];
        foreach (var _ in _left.Run(c))
        {
            var any = false;
            var key = Values(c, _leftKeys);
            if (!Array.Exists(key, v => v.IsNull) && table.TryGetValue(key, out var list))
            {
                foreach (var i in list)
                {
                    Restore(c, _right.Out, rows[i]);
                    if (!Array.TrueForAll(_rest, x => x.Eval(c).IsTrue)) continue;
                    any = matched[i] = true;
                    yield return true;
                }
            }
            if (any) continue;
            foreach (var s in _right.Out) c.Rows[s] = null;
            yield return true;
        }
        for (var i = 0; i < rows.Count; i++)
        {
            if (matched[i]) continue;
            foreach (var s in _left.Out) c.Rows[s] = null;
            Restore(c, _right.Out, rows[i]);
            yield return true;
        }
    }

    protected override string Label => $"Full join {List(_leftKeys.Zip(_rightKeys, (l, r) => $"{l} = {r}"))}";
}

internal sealed class Project : Op
{
    private readonly Op _child;
    private readonly X[] _items;
    private readonly int _slot;

    public Op Child => _child;

    public Project(Op child, X[] items, int slot)
    {
        (_child, _items, _slot) = (child, items, slot);
        Out = [slot];
        Has(child);
        Fills(slot);
        Reads(items);
        Estimate = child.Estimate;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var _ in _child.Run(c))
        {
            c.Rows[_slot] = Values(c, _items);
            yield return true;
        }
    }

    protected override string Label => $"Project {List(_items)} #{_slot}";
}

internal sealed class Distinct : Op
{
    private readonly Op _child;
    public Distinct(Op child) { _child = child; Out = child.Out; Has(child); Estimate = child.Estimate; }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var seen = new HashSet<SqlValue[]>(RowComparer.Whole);
        foreach (var _ in _child.Run(c))
            if (seen.Add(c.Rows[Out[0]]!)) yield return true;
    }

    protected override string Label => "Distinct";
}

internal sealed record SortKey(X E, bool Descending, bool NullsFirst)
{
    public static int Compare(SortKey[] keys, SqlValue[] a, SqlValue[] b)
    {
        for (var i = 0; i < keys.Length; i++)
        {
            int c;
            if (a[i].IsNull || b[i].IsNull)
            {
                if (a[i].IsNull && b[i].IsNull) continue;
                c = a[i].IsNull == keys[i].NullsFirst ? -1 : 1;
                return c;
            }
            c = SqlValue.Compare(a[i], b[i]);
            if (c != 0) return keys[i].Descending ? -c : c;
        }
        return 0;
    }

    public override string ToString() => $"{E}{(Descending ? " DESC" : "")}{(NullsFirst == Descending ? NullsFirst ? " NULLS FIRST" : " NULLS LAST" : "")}";
}

/// <summary>Sorts, and stops at the rows wanted.</summary>
internal sealed class Sort : Op
{
    private readonly Op _child;
    private readonly SortKey[] _keys;
    private readonly Limit? _limit;

    private sealed record Entry(SqlValue[] Keys, object? Row, int Number);

    public Sort(Op child, SortKey[] keys, Limit? limit)
    {
        (_child, _keys, _limit) = (child, keys, limit);
        Out = child.Out;
        Has(child);
        Reads(keys.Select(k => k.E));
        Reads(limit?.Offset, limit?.Fetch);
        Estimate = child.Estimate;
    }

    private int Compare(Entry a, Entry b)
    {
        var c = SortKey.Compare(_keys, a.Keys, b.Keys);
        return c != 0 ? c : a.Number.CompareTo(b.Number);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var (skip, take) = _limit?.Read(c) ?? (0, long.MaxValue);
        if (take == 0) yield break;
        var all = _limit is { Percent: true } or { Ties: true } || take == long.MaxValue || skip + take > 1000;
        var number = 0;
        List<Entry> rows = [];
        if (all)
        {
            foreach (var _ in _child.Run(c)) rows.Add(Read(c, number++));
            rows.Sort(Compare);
        }
        else
        {
            // Keep only the best rows, the worst of them on top
            var best = new PriorityQueue<Entry, Entry>(Comparer<Entry>.Create((a, b) => Compare(b, a)));
            foreach (var _ in _child.Run(c))
            {
                var e = Read(c, number++);
                if (best.Count < skip + take) best.Enqueue(e, e);
                else if (Compare(e, best.Peek()) < 0) best.EnqueueDequeue(e, e);
            }
            while (best.TryDequeue(out var e, out _)) rows.Add(e);
            rows.Reverse();
        }
        if (_limit is { Percent: true }) take = _limit.OfPercent(c, rows.Count);
        var end = (int)Math.Min(rows.Count, take > int.MaxValue ? int.MaxValue : skip + take);
        if (_limit is { Ties: true })
            while (end > skip && end > 0 && end < rows.Count && SortKey.Compare(_keys, rows[end - 1].Keys, rows[end].Keys) == 0) end++;
        for (var i = (int)Math.Min(skip, int.MaxValue); i < end; i++)
        {
            Restore(c, Out, rows[i].Row);
            yield return true;
        }
    }

    private Entry Read(Ctx c, int number)
    {
        var keys = new SqlValue[_keys.Length];
        for (var i = 0; i < keys.Length; i++) keys[i] = _keys[i].E.Eval(c);
        return new Entry(keys, Save(c, Out), number);
    }

    protected override string Label => $"Sort by {List(_keys)}{(_limit == null ? "" : ", " + _limit)}";
}

internal sealed record Limit(X? Offset, X? Fetch, bool Percent, bool Ties)
{
    public (long Skip, long Take) Read(Ctx c) => (Count(c, Offset, 0, "2201X", "OFFSET"), Percent ? long.MaxValue : Count(c, Fetch, long.MaxValue, "2201W", "FETCH"));

    private static long Count(Ctx c, X? x, long normal, string state, string what)
    {
        if (x == null) return normal;
        var v = x.Eval(c);
        if (v.IsNull && (c.Session.Dialect.Postgres || c.Session.Dialect.Duck)) return normal;
        if (v.IsNull) throw Err.Make("22004", $"The number of rows for {what} cannot be NULL.");
        // LIMIT 18446744073709551615 is how MySQL says that there is no limit
        if (v.Kind == Kind.Decimal && c.Session.Dialect.MySql && v.AsDecimal > long.MaxValue) return long.MaxValue;
        var n = Convert.Cast(v, SqlType.BigInt).Bits;
        return n >= 0 ? n : throw Err.Make(state, c.Session.Dialect.Duck ? "Binder Error: LIMIT/OFFSET cannot be negative" : $"The number of rows for {what} cannot be negative.");
    }

    public long OfPercent(Ctx c, int rows)
    {
        var p = Fetch!.Eval(c);
        if (c.Session.Dialect.Duck) return p.IsNull ? rows : p.AsDouble is >= 0 and <= 100 ? (long)(p.AsDouble * rows / 100) : throw Err.Make("2201W", "Out of Range Error: Limit percent out of range, should be between 0% and 100%");
        if (p.IsNull || p.AsDecimal < 0) throw Err.Make("2201W", "The percentage for FETCH cannot be NULL or negative.");
        return (long)Math.Ceiling(p.AsDecimal * rows / 100);
    }

    public override string ToString() => $"{(Offset == null ? "" : $"skip {Offset} ")}{(Fetch == null ? "" : $"take {Fetch}{(Percent ? "%" : "")}{(Ties ? " with ties" : "")}")}".TrimEnd();
}

internal sealed class LimitOp : Op
{
    private readonly Op _child;
    private readonly Limit _limit;

    public LimitOp(Op child, Limit limit)
    {
        (_child, _limit) = (child, limit);
        Out = child.Out;
        Has(child);
        Reads(limit.Offset, limit.Fetch);
        Estimate = Math.Min(child.Estimate, 10);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var (skip, take) = _limit.Read(c);
        if (_limit.Percent)
        {
            var rows = new List<object?>();
            foreach (var _ in _child.Run(c)) rows.Add(Save(c, Out));
            take = _limit.OfPercent(c, rows.Count);
            for (var i = skip; i < rows.Count && i - skip < take; i++)
            {
                Restore(c, Out, rows[(int)i]);
                yield return true;
            }
            yield break;
        }
        if (take == 0) yield break;
        foreach (var _ in _child.Run(c))
        {
            if (skip > 0) { skip--; continue; }
            yield return true;
            if (--take == 0) yield break;
        }
    }

    protected override string Label => $"Limit: {_limit}";
}

internal sealed class SetOp : Op
{
    private readonly SetKind _kind;
    private readonly bool _all;
    private readonly Op _left, _right;
    private readonly int _slot;

    public SetOp(SetKind kind, bool all, Op left, Op right, int slot)
    {
        (_kind, _all, _left, _right, _slot) = (kind, all, left, right, slot);
        Out = [slot];
        Has(left, right);
        Fills(slot);
        Estimate = kind == SetKind.Union ? left.Estimate + right.Estimate : left.Estimate;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        int l = _left.Out[0], r = _right.Out[0];
        if (_kind == SetKind.Union)
        {
            var seen = _all ? null : new HashSet<SqlValue[]>(RowComparer.Whole);
            foreach (var _ in _left.Run(c))
                if (seen == null || seen.Add(c.Rows[l]!)) { c.Rows[_slot] = c.Rows[l]; yield return true; }
            foreach (var _ in _right.Run(c))
                if (seen == null || seen.Add(c.Rows[r]!)) { c.Rows[_slot] = c.Rows[r]; yield return true; }
            yield break;
        }
        var counts = new Dictionary<SqlValue[], int>(RowComparer.Whole);
        foreach (var _ in _right.Run(c)) counts[c.Rows[r]!] = counts.GetValueOrDefault(c.Rows[r]!) + 1;
        var done = _all ? null : new HashSet<SqlValue[]>(RowComparer.Whole);
        foreach (var _ in _left.Run(c))
        {
            var row = c.Rows[l]!;
            var n = counts.GetValueOrDefault(row);
            if (_all && n > 0) counts[row] = n - 1;
            if (n > 0 != (_kind == SetKind.Intersect) || done != null && !done.Add(row)) continue;
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label => $"{_kind}{(_all ? " all" : "")} #{_slot}";
}

/// <summary>A reference to a WITH query. The query runs once, unless it looks outside.</summary>
internal sealed class CteScan : Op
{
    private readonly string _name;
    private readonly Op _plan;
    private readonly int _slot, _cache;
    private readonly bool _keep;

    public CteScan(string name, Op plan, int slot, int cache)
    {
        (_name, _plan, _slot, _cache) = (name, plan, slot, cache);
        Out = [slot];
        Has(plan);
        Fills(slot);
        Estimate = plan.Estimate;
        _keep = plan.Free.IsEmpty;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        if (!_keep || c.Cache[_cache] is not List<SqlValue[]> rows)
        {
            rows = [];
            foreach (var _ in _plan.Run(c)) rows.Add(c.Rows[_plan.Out[0]]!);
            if (_keep) c.Cache[_cache] = rows;
        }
        foreach (var r in rows)
        {
            c.Rows[_slot] = r;
            yield return true;
        }
    }

    protected override string Label => $"WITH query {_name} #{_slot}";
}

/// <summary>What the previous round of a recursive query found.</summary>
internal sealed class WorkScan : Op
{
    private readonly int _slot, _cache;

    // The marker slot is never filled, so that nothing depending on this is kept between rounds
    public WorkScan(int slot, int cache, int marker)
    {
        (_slot, _cache) = (slot, cache);
        Out = [slot];
        Fills(slot);
        Reads(SlotSet.Of(marker));
        Estimate = 10;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var r in (List<SqlValue[]>)c.Cache[_cache]!)
        {
            c.Rows[_slot] = r;
            yield return true;
        }
    }

    protected override string Label => $"Previous round #{_slot}";
}

internal sealed class Recursive : Op
{
    private readonly Op _seed, _step;
    private readonly bool _all;
    private readonly int _slot, _work;

    public Recursive(Op seed, Op step, bool all, int slot, int work, int marker)
    {
        (_seed, _step, _all, _slot, _work) = (seed, step, all, slot, work);
        Out = [slot];
        Has(seed, step);
        Fills(slot, marker);
        Estimate = seed.Estimate * 10;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var seen = _all ? null : new HashSet<SqlValue[]>(RowComparer.Whole);
        var round = new List<SqlValue[]>();
        foreach (var _ in _seed.Run(c)) Add(c.Rows[_seed.Out[0]]!);
        while (round.Count > 0)
        {
            foreach (var row in round)
            {
                c.Tick();
                c.Rows[_slot] = row;
                yield return true;
            }
            c.Cache[_work] = round;
            round = [];
            foreach (var _ in _step.Run(c)) { c.Tick(); Add(c.Rows[_step.Out[0]]!); }
        }

        void Add(SqlValue[] row) { if (seen == null || seen.Add(row)) round.Add(row); }
    }

    protected override string Label => $"Recursive #{_slot}";
}

/// <summary>A function that gives rows, computed anew for each row on its left.</summary>
internal sealed class Generator : Op
{
    private readonly int _slot;
    private readonly string _name;
    private readonly X[] _args;
    private readonly RowsOf _rows;

    public Generator(int slot, string name, X[] args, RowsOf rows, bool changes = false)
    {
        if (changes) ChangesData();
        (_slot, _name, _args, _rows) = (slot, name, args, rows);
        Out = [slot];
        Fills(slot);
        Reads(args);
        Estimate = 10;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var row in _rows(c, Values(c, _args)))
        {
            c.Tick();
            c.Rows[_slot] = row;
            yield return true;
        }
    }

    protected override string Label => $"{_name}({List(_args)}) #{_slot}";
}

/// <summary>Turns columns into rows, without those that are NULL.</summary>
internal sealed class Unpivot : Op
{
    private readonly Op _child;
    private readonly X[] _rest, _values;
    private readonly SqlValue[] _names;
    private readonly int _slot;

    public Unpivot(Op child, X[] rest, X[] values, SqlValue[] names, int slot)
    {
        (_child, _rest, _values, _names, _slot) = (child, rest, values, names, slot);
        Out = [slot];
        Has(child);
        Fills(slot);
        Reads([.. rest, .. values]);
        Estimate = child.Estimate * values.Length;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        foreach (var _ in _child.Run(c))
            for (var i = 0; i < _values.Length; i++)
            {
                var v = _values[i].Eval(c);
                if (v.IsNull) continue;
                c.Rows[_slot] = [.. Values(c, _rest), v, _names[i]];
                yield return true;
            }
    }

    protected override string Label => $"Unpivot {List(_values)} #{_slot}";
}

/// <summary>All rows as one text; none when there are no rows.</summary>
internal sealed class RowsAsText : Op
{
    private readonly Op _child;
    private readonly int _from, _slot;
    private readonly Func<List<SqlValue[]>, SqlValue> _write;

    public RowsAsText(Op child, int from, int slot, Func<List<SqlValue[]>, SqlValue> write)
    {
        (_child, _from, _slot, _write) = (child, from, slot, write);
        Out = [slot];
        Has(child);
        Fills(slot);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var rows = new List<SqlValue[]>();
        foreach (var _ in _child.Run(c)) rows.Add(c.Rows[_from]!);
        if (rows.Count == 0) yield break;
        c.Rows[_slot] = [_write(rows)];
        yield return true;
    }

    protected override string Label => $"All rows as text #{_slot}";
}
