namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>ROWNUM of Oracle: numbers the rows that pass, so that the number a row would have can decide whether it does.</summary>
internal sealed class Counted : Op
{
    private readonly Op _child;
    private readonly X[] _all;
    private readonly bool[] _final;
    private readonly int _slot;

    public Counted(Op child, List<X> conditions, int slot, SlotSet outside)
    {
        (_child, _slot) = (child, slot);
        _all = [.. conditions.OrderBy(x => x.HasSubquery)];
        // If the number alone fails, it does so for all rows to come
        _final = Array.ConvertAll(_all, x => !x.Volatile && x.Slots.IsSubsetOf(outside | SlotSet.Of(slot)));
        Out = [.. child.Out, slot];
        Has(child);
        Fills(slot);
        Reads(_all);
        Estimate = conditions.Count == 0 ? child.Estimate : Math.Max(1, child.Estimate / 3);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        long n = 1;
        foreach (var _ in _child.Run(c))
        {
            c.Rows[_slot] = [SqlValue.Int(n)];
            var failed = Array.FindIndex(_all, x => !x.Eval(c).IsTrue);
            if (failed >= 0)
            {
                if (_final[failed]) yield break;
                continue;
            }
            n++;
            yield return true;
        }
    }

    protected override string Label => _all.Length == 0 ? "Number rows" : $"Number rows {string.Join(" AND ", (object[])_all)}";
}

/// <summary>Reads the one row that a ROWID stands for.</summary>
internal sealed class RowOfId : Op
{
    private readonly int _slot;
    private readonly TableDef _table;
    private readonly X _id;

    public RowOfId(int slot, TableDef table, X id)
    {
        (_slot, _table, _id) = (slot, table, id);
        Out = [slot];
        Fills(slot);
        Reads(id);
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        if (_id.Eval(c) is not { Kind: Kind.String } v || XRowId.Read(v.AsString) is not var (table, id) || table != _table.Id || !c.Seen.Table(table).Rows.TryGet(id, out var row)) yield break;
        c.Rows[_slot] = row;
        yield return true;
    }

    protected override string Label => $"Row {_id} of {_table.Name} #{_slot}";
}

/// <summary>ROWID: 18 letters, whose order is that of the rows.</summary>
internal sealed class XRowId : X
{
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private readonly int _table, _ordinal;
    public readonly int Slot;

    public XRowId(int slot, TableDef table)
    {
        (Slot, _table, _ordinal) = (slot, table.Id, table.Columns.Length);
        Type = new SqlType(SqlTypeCode.VarChar, 18);
        Slots = SlotSet.Of(slot);
    }

    public override SqlValue Eval(Ctx c) => c.Rows[Slot] is { } row && !row[_ordinal].IsNull ? SqlValue.Str(Write(_table, row[_ordinal].Bits)) : SqlValue.Null;
    public override string ToString() => $"#{Slot}.ROWID";

    private static string Write(long table, long id)
    {
        Span<char> text = stackalloc char[18];
        for (var i = 17; i >= 6; i--) (text[i], id) = (Letters[(int)(id % 52)], id / 52);
        for (var i = 5; i >= 0; i--) (text[i], table) = (Letters[(int)(table % 52)], table / 52);
        return new string(text);
    }

    public static (int Table, long Id)? Read(string text)
    {
        if (text.Length != 18) return null;
        long table = 0, id = 0;
        for (var i = 0; i < 18; i++)
        {
            var n = Letters.IndexOf(text[i]);
            if (n < 0) return null;
            if (i < 6) table = table * 52 + n;
            else id = id * 52 + n;
        }
        return table > int.MaxValue ? null : ((int)table, id);
    }
}

/// <summary>What CONNECT BY needs, collected while the query is bound.</summary>
internal sealed class Tree(int slot, Scope prior, Scope root)
{
    public const int Level = 0, IsLeaf = 1, IsCycle = 2, Number = 3, First = 4;
    /// <summary>The slot for LEVEL, CONNECT_BY_ISLEAF, CONNECT_BY_ISCYCLE, the number that a row would have, and the paths.</summary>
    public int Slot => slot;
    /// <summary>The same tables, for the row above and the row at the top.</summary>
    public Scope Prior => prior;
    public Scope Root => root;
    public List<(X Value, X Separator)> Paths { get; } = [];
    /// <summary>What PRIOR stands before in CONNECT BY, for the row itself. A row that has the values of one above it closes a circle.</summary>
    public List<X> Links { get; } = [];
    /// <summary>Set while CONNECT BY itself is bound.</summary>
    public bool Connects { get; set; }
    public X? Start { get; set; }
    public List<X> Conditions { get; } = [];
    public bool NoCycle { get; init; }
    /// <summary>The slots of the tables, of the row above and of the row at the top.</summary>
    public required (int Now, int Prior, int Root)[] Slots { get; init; }
}

/// <summary>CONNECT BY: reads all rows, and then goes down from each row at the top to those that belong below it.</summary>
internal sealed class TreeOp : Op
{
    private readonly Op _child;
    private readonly Tree _tree;
    private readonly (X Value, X Separator)[] _paths;
    private readonly X[] _links, _conditions, _build, _probe;

    public TreeOp(Op child, Tree tree, SlotSet outside)
    {
        (_child, _tree) = (child, tree);
        (_paths, _links) = ([.. tree.Paths], [.. tree.Links]);
        SlotSet now = SlotSet.Empty, prior = SlotSet.Empty;
        foreach (var (n, p, _) in tree.Slots) (now, prior) = (now | SlotSet.Of(n), prior | SlotSet.Of(p));
        var (build, probe, rest) = (new List<X>(), new List<X>(), new List<X>());
        foreach (var x in tree.Conditions)
        {
            if (x is XCmp { Op: BinOp.Eq, Volatile: false } eq && (Sides(eq.L, eq.R) ?? Sides(eq.R, eq.L)) is var (b, p)) { build.Add(b); probe.Add(p); }
            else rest.Add(x);
        }
        (_build, _probe, _conditions) = ([.. build], [.. probe], [.. rest]);
        Out = [.. child.Out, .. tree.Slots.SelectMany(s => new[] { s.Prior, s.Root }), tree.Slot];
        Has(child);
        Fills([.. tree.Slots.SelectMany(s => new[] { s.Prior, s.Root }), tree.Slot]);
        Reads(tree.Start);
        Reads(tree.Conditions);
        Reads(_links);
        Reads(_paths.SelectMany(p => new[] { p.Value, p.Separator }));
        Estimate = child.Estimate * 2;

        (X, X)? Sides(X mine, X above) => !mine.Slots.IsEmpty && mine.Slots.IsSubsetOf(now) && above.Slots.Overlaps(prior) && above.Slots.IsSubsetOf(prior | outside) ? (mine, above) : null;
    }

    private sealed class Node(int row, Node? above)
    {
        public int Row => row;
        public Node? Above => above;
        public int Level { get; } = above == null ? 1 : above.Level + 1;
        public SqlValue[] Links = [];
        public SqlValue[] Paths = [];
        public List<int> Below = [];
        public int Next;
        public bool Cycle;
    }

    public override IEnumerable<bool> Run(Ctx c)
    {
        var rows = new List<object?>();
        foreach (var _ in _child.Run(c)) rows.Add(Save(c, _child.Out));
        Dictionary<SqlValue[], List<int>>? index = null;
        if (_build.Length > 0)
        {
            index = new(RowComparer.Whole);
            for (var i = 0; i < rows.Count; i++)
            {
                Restore(c, _child.Out, rows[i]);
                var key = Values(c, _build);
                if (Array.Exists(key, v => v.IsNull)) continue;
                if (!index.TryGetValue(key, out var same)) index[key] = same = [];
                same.Add(i);
            }
        }
        var every = index == null ? Enumerable.Range(0, rows.Count).ToList() : [];
        long count = 0;
        for (var top = 0; top < rows.Count; top++)
        {
            Restore(c, _child.Out, rows[top]);
            foreach (var (_, prior, _) in _tree.Slots) c.Rows[prior] = null;
            c.Rows[_tree.Slot] = Pseudo(1, false, false, count + 1, new SqlValue[_paths.Length]);
            if (_tree.Start != null && !_tree.Start.Eval(c).IsTrue) continue;
            foreach (var (now, _, root) in _tree.Slots) c.Rows[root] = c.Rows[now];
            var node = Enter(new Node(top, null));
            yield return true;
            while (node != null)
            {
                if (node.Next == node.Below.Count) { node = node.Above; continue; }
                node = Enter(new Node(node.Below[node.Next++], node));
                yield return true;
            }
        }

        // Finds what is below a row, and leaves the row itself in the slots
        Node Enter(Node n)
        {
            c.Tick();
            count++;
            Restore(c, _child.Out, rows[n.Row]);
            n.Links = Values(c, _links);
            if (_paths.Length > 0)
            {
                n.Paths = new SqlValue[_paths.Length];
                for (var i = 0; i < _paths.Length; i++) n.Paths[i] = SqlValue.Str((n.Above == null ? "" : n.Above.Paths[i].AsString) + Text(_paths[i].Separator) + Text(_paths[i].Value));
            }
            foreach (var (now, prior, _) in _tree.Slots) c.Rows[prior] = c.Rows[now];
            var candidates = every;
            if (index != null)
            {
                var key = Values(c, _probe);
                candidates = !Array.Exists(key, v => v.IsNull) && index.TryGetValue(key, out var same) ? same : [];
            }
            foreach (var i in candidates)
            {
                Restore(c, _child.Out, rows[i]);
                c.Rows[_tree.Slot] = Pseudo(n.Level + 1, false, false, count + 1, n.Paths);
                if (Array.Exists(_conditions, x => !x.Eval(c).IsTrue)) continue;
                if (_links.Length > 0 && Closes(n, Values(c, _links)))
                {
                    if (!_tree.NoCycle) throw Err.Make("54000", "CONNECT BY loop in user data").As(1436);
                    n.Cycle = true;
                    continue;
                }
                n.Below.Add(i);
            }
            Restore(c, _child.Out, rows[n.Row]);
            if (n.Above == null) foreach (var (_, prior, _) in _tree.Slots) c.Rows[prior] = null;
            else
            {
                var here = Array.ConvertAll(_child.Out, s => c.Rows[s]);
                Restore(c, _child.Out, rows[n.Above.Row]);
                foreach (var (now, prior, _) in _tree.Slots) c.Rows[prior] = c.Rows[now];
                for (var i = 0; i < here.Length; i++) c.Rows[_child.Out[i]] = here[i];
            }
            c.Rows[_tree.Slot] = Pseudo(n.Level, n.Below.Count == 0, n.Cycle, count, n.Paths);
            return n;
        }

        string Text(X x) => x.Eval(c) is { IsNull: false } v ? v.AsString : "";
        static bool Closes(Node? n, SqlValue[] links)
        {
            for (; n != null; n = n.Above) if (RowComparer.Whole.Equals(n.Links, links)) return true;
            return false;
        }
        static SqlValue[] Pseudo(int level, bool leaf, bool cycle, long number, SqlValue[] paths) =>
            [SqlValue.Int(level), SqlValue.Int(leaf ? 1 : 0), SqlValue.Int(cycle ? 1 : 0), SqlValue.Int(number), .. paths];
    }

    protected override string Label => $"Connect by {List(_tree.Conditions)}";
}

/// <summary>A change through a view WITH CHECK OPTION: each row that it leaves has to be one that the view shows.</summary>
internal sealed class GuardedPlan(ChangePlan change, (Op Op, int Slot)[] views) : ChangePlan(change.Table)
{
    public override IEnumerable<TableDef> Changed => change.Changed;
    public override Op? Source => change.Source;
    public override string Label => change.Label;

    public override ChangeResult Execute(Ctx c)
    {
        var result = change.Execute(c);
        if (result.New.Count == 0) return result;
        foreach (var (op, slot) in views)
        {
            var shown = new HashSet<long>();
            foreach (var _ in op.Run(c)) if (c.Rows[slot]![^1] is { IsNull: false } id) shown.Add(id.Bits);
            if (result.New.Exists(r => !shown.Contains(r[^1].Bits))) throw Err.Make("44000", "The change gives rows that the view WITH CHECK OPTION does not show.").As(1402);
        }
        return result;
    }
}
