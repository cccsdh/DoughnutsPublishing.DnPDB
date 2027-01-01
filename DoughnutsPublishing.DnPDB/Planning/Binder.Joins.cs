namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>FROM before it is known how to read it.</summary>
internal abstract class Rel
{
    public abstract SlotSet Slots { get; }
    /// <summary>The slots a lateral subquery in it needs from elsewhere.</summary>
    public abstract SlotSet Free { get; }
}

internal sealed class LeafRel(int slot, TableDef? table, Op? op) : Rel
{
    public int Slot => slot;
    public TableDef? Table => table;
    public Op? Op => op;
    public override SlotSet Slots { get; } = SlotSet.Of(slot);
    public override SlotSet Free => op?.Free ?? SlotSet.Empty;
}

internal sealed class JoinRel(JoinKind kind, Rel l, Rel r, List<X> on) : Rel
{
    public JoinKind Kind => kind;
    public Rel L => l;
    public Rel R => r;
    public List<X> On => on;
    public bool Asof { get; init; }
    public override SlotSet Slots { get; } = l.Slots | r.Slots;
    public override SlotSet Free { get; } = (l.Free | r.Free | on.Aggregate(SlotSet.Empty, (s, x) => s | x.Slots)) - (l.Slots | r.Slots);
}

internal sealed partial class Binder
{
    /// <summary>
    /// Plans a part of FROM with the conditions that apply to it. Conditions may refer to it and to the available slots, which are
    /// filled before it runs.
    /// </summary>
    private Op Plan(Rel rel, List<X> conditions, SlotSet available)
    {
        if (rel is LeafRel leaf) return leaf.Table != null ? Access(leaf.Slot, leaf.Table, conditions, available) : Restrict(leaf.Op!, conditions, available);
        var join = (JoinRel)rel;
        if (join.Asof || join.Kind >= JoinKind.Semi) return Matched(join, conditions, available);
        switch (join.Kind)
        {
            case JoinKind.Inner:
                var parts = new List<Rel>();
                var all = new List<X>(conditions);
                Flatten(join, parts, all);
                return Order(parts, all, available);
            case JoinKind.Left:
                // A condition that no missing row can satisfy makes it an inner join
                if (conditions.Exists(x => RejectsNull(x, join.R.Slots))) return Plan(new JoinRel(JoinKind.Inner, join.L, join.R, join.On), conditions, available);
                var known = available | join.L.Slots;
                var left = Plan(join.L, conditions.FindAll(x => x.Slots.IsSubsetOf(known)), available);
                var right = Repeatable(Plan(join.R, join.On, known), known);
                return Restrict(new Loop(left, right, true), conditions.FindAll(x => !x.Slots.IsSubsetOf(known)), SlotSet.Empty);
            default:
                Op l = Plan(join.L, [], available), r = Plan(join.R, [], available);
                var (lk, rk, rest) = (new List<X>(), new List<X>(), new List<X>());
                foreach (var x in join.On)
                {
                    if (x is XCmp { Op: BinOp.Eq } eq && Sides(eq.L, eq.R, join.L.Slots, join.R.Slots) is var (a, b)) { lk.Add(a); rk.Add(b); }
                    else rest.Add(x);
                }
                return Restrict(new FullJoin(l, r, [.. lk], [.. rk], [.. rest]), conditions, SlotSet.Empty);
        }

        static void Flatten(Rel rel, List<Rel> parts, List<X> conditions)
        {
            if (rel is JoinRel { Kind: JoinKind.Inner, Asof: false } j)
            {
                Flatten(j.L, parts, conditions);
                Flatten(j.R, parts, conditions);
                conditions.AddRange(j.On);
            }
            else parts.Add(rel);
        }
    }

    private static (X, X)? Sides(X l, X r, SlotSet left, SlotSet right)
    {
        if (!l.Slots.IsEmpty && !r.Slots.IsEmpty)
        {
            if (l.Slots.IsSubsetOf(left) && r.Slots.IsSubsetOf(right)) return (l, r);
            if (r.Slots.IsSubsetOf(left) && l.Slots.IsSubsetOf(right)) return (r, l);
        }
        return null;
    }

    private static bool RejectsNull(X x, SlotSet slots)
    {
        bool Column(X e) => e is XCol c && slots.Contains(c.Slot);
        return x switch
        {
            XCmp c => Column(c.L) || Column(c.R),
            XInList i => Column(i.E) && i.Items.Length > 0,
            XLike l => Column(l.E),
            XLogic { And: false } or => RejectsNull(or.L, slots) && RejectsNull(or.R, slots),
            _ => false
        };
    }

    /// <summary>Joins greedily: next comes whatever is expected to give the fewest rows.</summary>
    private Op Order(List<Rel> parts, List<X> conditions, SlotSet available)
    {
        var inside = parts.Aggregate(SlotSet.Empty, (s, p) => s | p.Slots);
        var open = new List<X>(conditions);
        Op? result = null;
        while (parts.Count > 0)
        {
            Op? best = null;
            Rel? chosen = null;
            List<X>? used = null;
            foreach (var p in parts)
            {
                // A lateral subquery waits for the tables it looks at
                if ((p.Free - available).Overlaps(inside)) continue;
                var reach = available | p.Slots;
                var mine = open.FindAll(x => x.Slots.IsSubsetOf(reach));
                var op = Plan(p, mine, available);
                if (best != null && op.Estimate >= best.Estimate) continue;
                (best, chosen, used) = (op, p, mine);
                if (parts.Count == 1) break;
            }
            if (best == null) throw Err.Internal("The tables cannot be put in order.");
            result = result == null ? best : new Loop(result, Repeatable(best, available), false);
            available |= chosen!.Slots;
            parts.Remove(chosen);
            open.RemoveAll(used!.Contains);
        }
        return open.Count == 0 ? result! : new Filter(result!, open);
    }

    // What runs once per row on its left, and is always the same, need not be computed again
    private Op Repeatable(Op op, SlotSet available) => op is Scan or Seek or HashLookup or Keep or OneRow || op.Free.Overlaps(available) || !op.Free.IsEmpty || op.Volatile ? op : new Keep(op, NewCache());

    /// <summary>Applies conditions to a step that is not a table, looking rows up in a hash table where possible.</summary>
    private Op Restrict(Op op, List<X> conditions, SlotSet available)
    {
        if (conditions.Count == 0) return op;
        var slots = op.OutSet;
        var (build, probe, nulls, rest) = (new List<X>(), new List<X>(), new List<bool>(), new List<X>());
        foreach (var x in conditions)
        {
            var sides = op.Free.IsEmpty && !op.Volatile && !x.Volatile ? x switch
            {
                XCmp { Op: BinOp.Eq } eq => Sides(eq.L, eq.R, slots, available),
                XSame same => Sides(same.L, same.R, slots, available),
                _ => null
            } : null;
            if (sides is var (b, p)) { build.Add(b); probe.Add(p); nulls.Add(x is XSame); }
            else rest.Add(x);
        }
        if (build.Count == 0) return new Filter(op, conditions);
        // Conditions on the rows themselves are cheaper before they go into the table
        var early = rest.FindAll(x => x.Slots.IsSubsetOf(slots) && !x.Volatile);
        if (early.Count > 0) op = new Filter(op, early);
        op = new HashLookup(op, [.. build], [.. probe], [.. nulls], NewCache());
        var late = rest.FindAll(x => !early.Contains(x));
        return late.Count == 0 ? op : new Filter(op, late);
    }

    // ---- Reading a table

    private sealed record Term(int Column, BinOp Op, X? Value, X[]? Any, string? Prefix, X Condition);

    /// <summary>Finds the best index for the conditions, or falls back on a hash table or reading everything.</summary>
    private Op Access(int slot, TableDef t, List<X> conditions, SlotSet available)
    {
        var count = root.Table(t.Id).Rows.Count;
        Sizes[t.Id] = count;
        var scan = new Scan(slot, t) { Estimate = count };
        if (conditions.Count == 0) return scan;
        if (_dialect.Oracle)
            foreach (var x in conditions)
            {
                if (x is not XCmp { Op: BinOp.Eq } eq) continue;
                var id = eq.L is XRowId a && a.Slot == slot ? eq.R : eq.R is XRowId b && b.Slot == slot ? eq.L : null;
                if (id == null || id.Volatile || id.Slots.Contains(slot)) continue;
                var others = conditions.FindAll(o => o != x);
                return others.Count == 0 ? new RowOfId(slot, t, id) : new Filter(new RowOfId(slot, t, id), others);
            }
        var terms = new List<Term>();
        foreach (var x in conditions)
        {
            if (x is XCmp { Op: not BinOp.Ne } c)
            {
                if (c.L is XCol l && l.Slot == slot && !c.R.Slots.Contains(slot) && !c.R.Volatile) terms.Add(new Term(l.Ordinal, c.Op, c.R, null, null, x));
                if (c.R is XCol r && r.Slot == slot && !c.L.Slots.Contains(slot) && !c.L.Volatile) terms.Add(new Term(r.Ordinal, XCmp.Flip(c.Op), c.L, null, null, x));
            }
            else if (x is XInList { E: XCol e } list && e.Slot == slot && Array.TrueForAll(list.Items, i => !i.Slots.Contains(slot) && !i.Volatile)) terms.Add(new Term(e.Ordinal, BinOp.Eq, null, list.Items, null, x));
            else if (x is XLike { E: XCol like, Prefix: { } prefix } && like.Slot == slot) terms.Add(new Term(like.Ordinal, BinOp.Ge, null, null, prefix, x));
        }

        Op? best = null;
        var (bestScore, bestUsed) = (0, new List<X>());
        for (var i = -1; i < t.Indexes.Length; i++)
        {
            if (i < 0 ? t.RowIdColumn < 0 : t.Indexes[i].Primary && t.RowIdColumn >= 0) continue;
            var columns = i < 0 ? [t.RowIdColumn] : t.Indexes[i].Columns;
            var unique = i < 0 || t.Indexes[i].Unique;
            var used = new List<X>();
            var equal = new List<X>();
            foreach (var column in columns)
            {
                if (terms.Find(k => k.Column == column && k is { Op: BinOp.Eq, Value: not null }) is not { } term) break;
                equal.Add(term.Value!);
                used.Add(term.Condition);
            }
            X[]? any = null;
            Bound? low = null, high = null;
            if (equal.Count < columns.Length)
            {
                var next = columns[equal.Count];
                if (terms.Find(k => k.Column == next && k.Any != null) is { } alternatives) { any = alternatives.Any; used.Add(alternatives.Condition); }
                else
                {
                    if (terms.Find(k => k.Column == next && k.Op is BinOp.Gt or BinOp.Ge && k.Column == next && k.Value != null) is { } from) { low = new Bound(from.Value!, from.Op == BinOp.Ge); used.Add(from.Condition); }
                    if (terms.Find(k => k.Column == next && k.Op is BinOp.Lt or BinOp.Le && k.Column == next && k.Value != null) is { } to) { high = new Bound(to.Value!, to.Op == BinOp.Le); used.Add(to.Condition); }
                    // Without regard to case, or in the order of a language, what starts alike does not stand together
                    if (low == null && high == null && i >= 0 && (_dialect.Strings & (SqlValue.NoCase | SqlValue.Linguistic)) == 0 && terms.Find(k => k.Column == next && k.Prefix != null) is { Prefix: { } p })
                    {
                        // The filter stays, because the pattern may ask for more than its start
                        low = new Bound(new XConst(_dialect.String(_dialect.PadsStrings ? p + '\0' : p), SqlType.VarChar), true);
                        high = new Bound(new XConst(_dialect.String(p + '\uffff'), SqlType.VarChar), true);
                    }
                }
            }
            var whole = equal.Count == columns.Length && unique;
            var score = whole ? 1000 : equal.Count * 10 + (any != null ? 8 : low != null && high != null ? 5 : low != null || high != null ? 3 : 0);
            if (score <= bestScore) continue;
            var estimate = whole ? 1 : count / Math.Pow(10, equal.Count) / (low != null || high != null ? 3 : 1);
            if (any != null) estimate = Math.Min(count, any.Length * (unique && equal.Count + 1 == columns.Length ? 1 : Math.Max(1, estimate / 10)));
            (best, bestScore, bestUsed) = (new Seek(slot, t, i, [.. equal], any, low, high) { Estimate = Math.Max(1, estimate) }, score, used);
        }
        if (best == null) return Restrict(scan, conditions, available);
        var rest = conditions.FindAll(x => !bestUsed.Contains(x));
        return rest.Count == 0 ? best : new Filter(best, rest) { Estimate = Math.Max(1, best.Estimate / 2) };
    }
}
