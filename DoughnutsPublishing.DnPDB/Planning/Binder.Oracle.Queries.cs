namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a query of Oracle counts and connects.</summary>
internal sealed class OracleRows
{
    /// <summary>The slot of ROWNUM, once something asks for it.</summary>
    public int Number = -1;
    /// <summary>Conditions on ROWNUM, and those that apply after CONNECT BY.</summary>
    public List<X> Counting { get; } = [];
    public List<X> After { get; } = [];
    public Tree? Tree;

    public SlotSet Slots
    {
        get
        {
            var s = Number < 0 ? SlotSet.Empty : SlotSet.Of(Number);
            if (Tree != null)
            {
                s |= SlotSet.Of(Tree.Slot);
                foreach (var (_, prior, root) in Tree.Slots) s |= SlotSet.Of(prior) | SlotSet.Of(root);
            }
            return s;
        }
    }
}

/// <summary>Queries and changes as only Oracle has them.</summary>
internal sealed partial class Binder
{
    // ---- What stands for the row as a whole

    /// <summary>A value of the rows as they are read; above GROUP BY it must be one of the keys.</summary>
    private static X Above(X x, Scope s, int position)
    {
        if (s.Group is not { Below: false } g) return x;
        if (x is XCol c) return Grouped(c, s, position);
        var text = x.ToString();
        var at = g.Keys.FindIndex(k => k.ToString() == text);
        return at >= 0 ? new XCol(g.KeySlot, at, x.Type, text!) : throw Err.Make("42803", "This must be in GROUP BY or inside an aggregate function.", position);
    }

    private X? PseudoOra(FunctionExpr f, Scope scope)
    {
        if (f.Name == "ROWNUM")
        {
            for (var s = scope; s != null; s = s.Parent)
            {
                if (s.Oracle is not { } o) continue;
                if (o.Tree is { Connects: true } t) return new XCol(t.Slot, Tree.Number, SqlType.Number, "ROWNUM");
                if (o.Number < 0) o.Number = NewSlot();
                return Above(new XCol(o.Number, 0, SqlType.Number, "ROWNUM"), s, f.Pos);
            }
            throw Err.Make("42601", "Specified pseudo column or operator is not allowed here.", f.Pos).As(976);
        }
        if (f.Name is not ("LEVEL" or "PRIOR" or "CONNECT_BY_ROOT" or "CONNECT_BY_ISLEAF" or "CONNECT_BY_ISCYCLE" or "SYS_CONNECT_BY_PATH")) return null;
        var owner = scope;
        while (owner is { Oracle.Tree: null }) owner = owner.Parent;
        if (owner?.Oracle?.Tree is not { } tree) throw Err.Make("42601", $"{f.Name} needs CONNECT BY.", f.Pos).As(1788);
        switch (f.Name)
        {
            case "LEVEL": return Above(new XCol(tree.Slot, Tree.Level, SqlType.Number, f.Name), owner, f.Pos);
            case "CONNECT_BY_ISLEAF": return Above(new XCol(tree.Slot, Tree.IsLeaf, SqlType.Number, f.Name), owner, f.Pos);
            case "CONNECT_BY_ISCYCLE":
                if (!tree.NoCycle) throw Err.Make("42601", "CONNECT_BY_ISCYCLE needs NOCYCLE.", f.Pos).As(30930);
                return Above(new XCol(tree.Slot, Tree.IsCycle, SqlType.Number, f.Name), owner, f.Pos);
            case "PRIOR":
                if (tree.Connects) tree.Links.Add(Bind(f.Args[0], scope));
                return Above(Bind(f.Args[0], tree.Prior), owner, f.Pos);
            case "CONNECT_BY_ROOT": return Above(Bind(f.Args[0], tree.Root), owner, f.Pos);
            default:
            {
                if (f.Args.Count != 2) throw Err.Make("42883", "SYS_CONNECT_BY_PATH takes 2 arguments.", f.Pos).As(909);
                var below = new Scope(owner.Parent, owner.Ctes) { Sources = owner.Sources, Merged = owner.Merged, Oracle = owner.Oracle };
                var path = (Value: ToText(Bind(f.Args[0], below)), Separator: ToText(Bind(f.Args[1], below)));
                var at = tree.Paths.FindIndex(p => p.ToString() == path.ToString());
                if (at < 0) { at = tree.Paths.Count; tree.Paths.Add(path); }
                return Above(new XCol(tree.Slot, Tree.First + at, new SqlType(SqlTypeCode.VarChar, 4000), $"PATH {at}"), owner, f.Pos);
            }
        }
    }

    private X? RowIdOra(ColumnExpr e, Scope scope)
    {
        for (var s = scope; s != null; s = s.Parent)
        {
            var found = s.Sources.FindAll(f => e.Parts.Length == 1 || Same(f.Alias, e.Parts[^2]));
            if (found.Count == 0) continue;
            if (found.Exists(f => Array.Exists(f.Cols, c => Same(c.Name, "ROWID")))) return null;
            if (found.Count > 1) throw Err.Make("42702", "More than one table has a ROWID. Put the table's name in front.", e.Pos);
            if (found[0].Table is not { } t) throw Err.Make("42809", "Cannot select ROWID from a view without key-preserved tables.", e.Pos).As(1445);
            return Above(new XRowId(found[0].Slot, t), s, e.Pos);
        }
        return null;
    }

    // ---- WHERE, CONNECT BY and (+)

    /// <summary>The tables with the conditions that apply before anything is counted or connected.</summary>
    private Op? RowsOra(SelectBody s, List<From> from, Scope scope, SlotSet outside)
    {
        var o = scope.Oracle!;
        var conditions = new List<X>();
        var rel = from.Count == 0 ? null : s.Where != null && HasPlus(s.Where) ? OuterJoins(s, from, scope, conditions, outside) : null;
        if (rel == null && s.Where != null) Split(Condition(s.Where, scope, "WHERE"), conditions);
        rel ??= from.Count == 0 ? null : from.Select(f => f.Rel).Aggregate((a, b) => new JoinRel(JoinKind.Inner, a, b, []));
        var before = new List<X>();
        foreach (var x in conditions)
        {
            if (o.Number >= 0 && x.Slots.Contains(o.Number)) o.Counting.Add(x);
            // What joins tables applies before CONNECT BY, and everything else after it
            else if (o.Tree is { } t && (x.Slots.Overlaps(o.Slots) || from.Count(f => x.Slots.Overlaps(f.Rel.Slots)) < 2)) o.After.Add(x);
            else before.Add(x);
        }
        var op = rel == null ? null : Plan(rel, before, outside);
        if (op == null) op = before.Count == 0 ? new OneRow() : new Filter(new OneRow(), before);
        if (o.Tree is { } tree)
        {
            var c = s.Connect!;
            tree.Connects = true;
            Split(Condition(c.By, scope, "CONNECT BY"), tree.Conditions);
            tree.Connects = false;
            if (c.Start != null) tree.Start = Condition(c.Start, scope, "START WITH");
            scope.Place = "ORDER BY";
            if (c.Siblings is { Count: > 0 } siblings) op = new Sort(op, [.. siblings.Select(k => Key(k, Bind(Selected(k.E, s, scope), scope)))], null);
        }
        scope.Place = null;
        return op;
    }

    private void Connect(Scope scope, ConnectClause c, Scope? outer, Cte_? ctes)
    {
        var slots = scope.Sources.ConvertAll(f => (f.Slot, NewSlot(), NewSlot()));
        scope.Oracle!.Tree = new Tree(NewSlot(), Moved(s => s.Item2), Moved(s => s.Item3)) { NoCycle = c.NoCycle, Slots = [.. slots] };

        Scope Moved(Func<(int, int, int), int> to)
        {
            var sources = scope.Sources.Select((f, i) =>
            {
                var copy = new Source(f.Alias, f.Schema, to(slots[i]), f.Cols) { Table = f.Table, Scalar = f.Scalar };
                foreach (var name in f.Hidden) copy.Hidden.Add(name);
                return copy;
            }).ToList();
            var merged = scope.Merged.Where(m => m.Value is XCol).Select(m => ((string Name, X Value))(m.Name, m.Value is XCol k && slots.Find(s => s.Item1 == k.Slot) is var at ? new XCol(to(at), k.Ordinal, k.Type, k.Name) : m.Value));
            return new Scope(outer, ctes) { Sources = sources, Merged = [.. merged] };
        }
    }

    /// <summary>Puts what CONNECT BY and ROWNUM do on top of the rows that were read, once everything is bound.</summary>
    private Op Numbered(Op op, OracleRows o, SlotSet outside)
    {
        if (o.Tree != null) op = new TreeOp(op, o.Tree, outside);
        if (o.After.Count > 0) op = new Filter(op, o.After);
        return o.Number < 0 ? op : new Counted(op, o.Counting, o.Number, outside);
    }

    private static bool HasPlus(Expr e) => e is ColumnExpr { Outer: true } || e.Kids.Any(HasPlus);

    // a.x = b.y(+) joins b to the others, and keeps their rows without one of b
    private Rel OuterJoins(SelectBody s, List<From> from, Scope scope, List<X> where, SlotSet outside)
    {
        if (s.From.Exists(t => t is JoinTable)) throw Err.Make("42601", "old style outer join (+) cannot be used with ANSI joins", s.Where!.Pos).As(25156);
        var on = new Dictionary<int, List<X>>();
        foreach (var e in Conjuncts(s.Where!))
        {
            var x = Condition(e, scope, "WHERE");
            if (!HasPlus(e)) { Split(x, where); continue; }
            if (Mixed(e)) throw Err.Make("42601", "A predicate without outer join operator (+) not allowed in operand of OR or IN when outer join operator (+) is present", e.Pos).As(25556);
            var tables = Outers(e).Select(c => from.FindIndex(f => Bind(c, scope).Slots.IsSubsetOf(f.Rel.Slots))).Distinct().ToList();
            if (tables.Count > 1) throw Err.Make("42601", "a predicate may reference only one outer-joined table", e.Pos).As(1468);
            if (!on.TryGetValue(tables[0], out var list)) on[tables[0]] = list = [];
            Split(x, list);
        }
        Rel? all = null;
        for (var i = 0; i < from.Count; i++) if (!on.ContainsKey(i)) all = all == null ? from[i].Rel : new JoinRel(JoinKind.Inner, all, from[i].Rel, []);
        while (on.Count > 0)
        {
            // With nothing but the query around it to join, (+) says nothing
            if (all == null && on.FirstOrDefault(p => p.Value.TrueForAll(x => x.Slots.IsSubsetOf(from[p.Key].Rel.Slots | outside))) is { Value: { } alone } first)
            {
                all = from[first.Key].Rel;
                where.AddRange(alone);
                on.Remove(first.Key);
                continue;
            }
            var next = all == null ? -1 : on.Keys.Order().Select(k => (int?)k).FirstOrDefault(k => on[k!.Value].TrueForAll(x => x.Slots.IsSubsetOf(all.Slots | from[k.Value].Rel.Slots | outside))) ?? -1;
            if (next < 0) throw Err.Make("42601", "two tables cannot be outer-joined to each other", s.Where!.Pos).As(1416);
            all = new JoinRel(JoinKind.Left, all!, from[next].Rel, on[next]);
            on.Remove(next);
        }
        return all!;

        static IEnumerable<Expr> Conjuncts(Expr e) => e is BinaryExpr { Op: BinOp.And } a ? Conjuncts(a.L).Concat(Conjuncts(a.R)) : [e];
        static IEnumerable<ColumnExpr> Outers(Expr e) => e is ColumnExpr { Outer: true } c ? [c] : e.Kids.SelectMany(Outers);
        static bool Mixed(Expr e) => e is BinaryExpr { Op: BinOp.Or } o ? !HasPlus(o.L) || !HasPlus(o.R) || Mixed(o.L) || Mixed(o.R) : e.Kids.Any(Mixed);
    }

    // ---- PIVOT and UNPIVOT

    private From PivotedOra(OraclePivot p, Scope? outer, Cte_? ctes, List<From> before)
    {
        var from = BindFrom(p.Source, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "PIVOT", Group = new Grouping { KeySlot = NewSlot(), Slot = NewSlot(), Below = true } };
        var by = p.For.ConvertAll(c => Bind(c, scope));
        var used = by.OfType<XCol>().ToList();
        foreach (var (call, _) in p.Calls) Collect(call);
        // Everything that is not mentioned is a key
        var (keys, cols) = (new List<X>(), new List<Col>());
        foreach (var s in from.Sources)
            for (var i = 0; i < s.Cols.Length; i++)
            {
                if (s.Cols[i].Hidden || used.Exists(u => u.Slot == s.Slot && u.Ordinal == i)) continue;
                keys.Add(s.Column(i));
                cols.Add(s.Cols[i] with { Origin = null });
            }
        var calls = new List<AggCall>();
        var (keySlot, slot) = (scope.Group.KeySlot, scope.Group.Slot);
        var items = keys.Select((k, i) => (X)new XCol(keySlot, i, k.Type, cols[i].Name)).ToList();
        foreach (var (values, name) in p.In)
        {
            if (values.Count != by.Count) throw Err.Make("42601", "The values of PIVOT do not fit its columns.", p.Pos).As(56901);
            X? test = null;
            for (var i = 0; i < by.Count; i++)
            {
                var one = Compare(BinOp.Eq, by[i], Bind(values[i], scope), p.Pos);
                test = test == null ? one : new XLogic(true, test, one);
            }
            foreach (var (f, alias) in p.Calls)
            {
                if (!IsAggregate(f.Name)) throw Err.Make("42601", "expect aggregate function inside pivot operation", p.Pos).As(56902);
                var call = Aggregate(f, scope);
                calls.Add(new AggCall(call.Name, call.Args, call.Type) { Distinct = call.Distinct, Order = call.Order, KeepsLast = call.KeepsLast, Own = call.Own, Filter = test });
                var title = alias == null ? name : $"{name}_{alias}";
                items.Add(ValueOra(Shown(f.Name, new XCol(slot, calls.Count, call.Type, title))));
                cols.Add(new Col(title, items[^1].Type));
            }
        }
        var op = new Aggregate(Plan(from.Rel, [], outer?.Slots ?? SlotSet.Empty), [.. keys], [[.. keys.Select(_ => true)]], [.. calls], keySlot, slot);
        var result = NewSlot();
        return new From(new LeafRel(result, null, new Project(op, [.. items], result)), [new Source(p.Alias, null, result, [.. cols])], []);

        void Collect(Expr e)
        {
            if (e is ColumnExpr c && Bind(c, scope) is XCol x) used.Add(x);
            foreach (var k in e.Kids) Collect(k);
        }
    }

    private From UnpivotedOra(OracleUnpivot u, Scope? outer, Cte_? ctes, List<From> before)
    {
        var from = BindFrom(u.Source, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "UNPIVOT" };
        var used = new List<X>();
        var rows = new List<X[]>();
        foreach (var (columns, named) in u.In)
        {
            if (columns.Count != u.Values.Count || named != null && named.Count != u.For.Count) throw Err.Make("42601", "The columns of UNPIVOT do not fit its names.", u.Pos).As(56901);
            var values = columns.ConvertAll(c => Bind(new ColumnExpr([c]) { Pos = u.Pos }, scope));
            used.AddRange(values);
            var title = string.Join('_', columns);
            rows.Add([.. named?.Select(e => Bind(e, scope)) ?? u.For.Select(_ => (X)new XConst(SqlValue.Str(title), new SqlType(SqlTypeCode.VarChar, title.Length))), .. values]);
        }
        List<string> names = [.. u.For, .. u.Values];
        var made = new List<Col>();
        for (var i = 0; i < names.Count; i++)
        {
            var type = rows.Aggregate(SqlType.Null, (t, r) => t.IsNull || r[i].Type.IsNull || t.Kind == r[i].Type.Kind && t.IsString == r[i].Type.IsString || t.IsNumber && r[i].Type.IsNumber ? r[i].Type.IsNull ? t : Common(t, r[i].Type) ?? t
                : throw Err.Make("42804", "expression must have same datatype as corresponding expression", u.Pos).As(1790));
            if (type.Code == SqlTypeCode.Char && rows.Exists(r => r[i].Type.Length != type.Length)) type = type with { Code = SqlTypeCode.VarChar };
            foreach (var r in rows) r[i] = Coerce(r[i], type);
            made.Add(new Col(names[i], type));
        }
        var (rest, cols) = (new List<X>(), new List<Col>());
        foreach (var s in from.Sources)
            for (var i = 0; i < s.Cols.Length; i++)
            {
                if (s.Cols[i].Hidden || used.Exists(x => x is XCol c && c.Slot == s.Slot && c.Ordinal == i)) continue;
                rest.Add(s.Column(i));
                cols.Add(s.Cols[i] with { Origin = null });
            }
        var turned = NewSlot();
        Op op = new Loop(Plan(from.Rel, [], outer?.Slots ?? SlotSet.Empty), new ValuesOp(turned, [.. rows]), false);
        if (!u.Nulls)
        {
            X? any = null;
            for (var i = u.For.Count; i < names.Count; i++) any = XUnary.IsNull(new XCol(turned, i, made[i].Type, names[i]), true) is var one && any == null ? one : new XLogic(false, any!, one);
            op = new Filter(op, [any!]);
        }
        var slot = NewSlot();
        op = new Project(op, [.. rest, .. made.Select((c, i) => (X)new XCol(turned, i, c.Type, c.Name))], slot);
        return new From(new LeafRel(slot, null, op), [new Source(u.Alias, null, slot, [.. cols, .. made])], []);
    }

    // ---- Changes

    private static bool Uses(X x, int slot, string column)
    {
        var (text, name) = (x.ToString()!, $"#{slot}.{column}");
        for (var i = text.IndexOf(name, StringComparison.Ordinal); i >= 0; i = text.IndexOf(name, i + 1, StringComparison.Ordinal))
            if (i + name.Length == text.Length || !(char.IsLetterOrDigit(text[i + name.Length]) || text[i + name.Length] is '_' or '$' or '#')) return true;
        return false;
    }

    // The columns that an UPDATE sets, while the query that it changes is bound
    private List<string>? _changed;

    /// <summary>The table whose rows a query of several tables shows: that of the column which is set, or the first.</summary>
    private Source? Preserved(Scope scope, List<X> items, Col[] cols)
    {
        var tables = scope.Sources.FindAll(s => s.Table != null);
        if (tables.Count == 0) return null;
        if (_changed is { Count: > 0 } && Array.FindIndex(cols, c => Same(c.Name, _changed[0])) is >= 0 and var at && items[at] is XCol x) return tables.Find(t => t.Slot == x.Slot);
        return tables[0];
    }

    private (ChangePlan, TableDef) ChangeOra(ChangeStatement s, Cte_? ctes) => s switch
    {
        InsertStatement i => GuardedOra(i.Table, false, i.Pos, () => ChangedOra(s, ctes)),
        UpdateStatement { From: null } u => GuardedOra(u.Table, false, u.Pos, () =>
        {
            try { return ChangedOra(s, ctes); }
            catch (DnpDbException ex) when (ex.Number == 54013) { throw ex.As(54017); }
        }),
        DeleteStatement { From: null } d => GuardedOra(d.Table, true, d.Pos, () => ChangedOra(s, ctes)),
        _ => ChangedOra(s, ctes)
    };

    private (ChangePlan, TableDef) ChangedOra(ChangeStatement s, Cte_? ctes)
    {
        switch (s)
        {
            case InsertStatement i: return Insert(i, ctes);
            case MergeStatement m: return Merge(m, ctes);
            case InsertAllStatement all: return InsertAll(all, ctes);
        }
        var (name, alias, where) = s is UpdateStatement u ? (u.Table, u.Alias, u.Where) : ((DeleteStatement)s).Table is var n ? (n, ((DeleteStatement)s).Alias, ((DeleteStatement)s).Where) : default;
        _targetRef = s.From?[0] ?? new NamedTable(name, alias, null) { Pos = s.Pos };
        _changed = (s as UpdateStatement)?.Set.SelectMany(a => a.Columns).ToList();
        var bound = BindFrom(_targetRef, null, ctes, []);
        _targetRef = null;
        _changed = null;
        var target = _target!;
        var rows = new OracleRows();
        var scope = new Scope(null, ctes) { Sources = bound.Sources, Place = "WHERE", Oracle = rows };
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        rows.Counting.AddRange(conditions.FindAll(x => rows.Number >= 0 && x.Slots.Contains(rows.Number)));
        var op = Plan(bound.Rel, conditions.FindAll(x => !rows.Counting.Contains(x)), SlotSet.Empty);
        var origin = target.Cols[^1].Origin!.Value;
        var table = target.Table ?? Table(new ObjectName(origin.Schema, origin.Table), s.Pos);
        scope.Place = "SET";
        var set = s is UpdateStatement update ? Assignments(table, update.Set, scope, target) : null;
        op = Numbered(op, rows, SlotSet.Empty);
        return (new RowsPlan(table, op, target.Slot, target.Table == null, set) { Output = Returning(s, table, []) }, table);
    }

    private (ChangePlan, TableDef) InsertAll(InsertAllStatement s, Cte_? ctes)
    {
        var source = Query(s.Source, null, ctes);
        var scope = new Scope(null, ctes) { Sources = [new Source(null, null, source.Slot, source.Cols)], Place = "VALUES" };
        _taken = [];
        var branches = s.Branches.ConvertAll(b => new InsertAllPlan.Branch(b.When == null ? null : Condition(b.When, scope, "WHEN"), b.Else, b.Into.ConvertAll(i =>
        {
            scope.Place = "VALUES";
            var t = Table(i.Table, i.Pos);
            var columns = Targets(t, i.Columns, i.Pos);
            if (i.Values == null && source.Cols.Select(c => c.Name).GroupBy(n => n).FirstOrDefault(g => g.Count() > 1) is { } twice) throw Err.Make("42702", $"{twice.Key}: column ambiguously specified", i.Pos);
            var values = i.Values ?? [.. source.Cols.Select((c, k) => (Expr)new BoundExpr(scope.Sources[0].Column(k)) { Pos = i.Pos })];
            if (values.Count != columns.Length) throw Err.Make("42601", $"INSERT has {columns.Length} column(s) and {values.Count} value(s).", i.Pos).As(values.Count < columns.Length ? 947 : 913);
            return (t, columns, values.Select((e, k) =>
            {
                CheckGiven(t.Columns[columns[k]], e is DefaultExpr, null, i.Pos);
                return e is DefaultExpr ? DefaultOf(t, columns[k]) : Assignable(Bind(e, scope), t.Columns[columns[k]], e.Pos, t);
            }).ToArray(), NewSlot());
        })));
        var plan = new InsertAllPlan(source.Op, branches, s.First);
        return (plan, plan.Table);
    }
}
