namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed record Col(string Name, SqlType Type, bool Nullable = true)
{
    /// <summary>The table column it comes from, if any.</summary>
    public (string Schema, string Table, string Column)? Origin { get; init; }
    /// <summary>Whether * leaves it out.</summary>
    public bool Hidden { get; init; }
}

/// <summary>A query ready to run. Its rows appear in one slot.</summary>
internal sealed record Bound_(Op Op, int Slot, Col[] Cols);

/// <summary>A table or subquery in FROM.</summary>
internal sealed class Source(string? alias, string? schema, int slot, Col[] cols)
{
    public string? Alias => alias;
    public string? Schema => schema;
    public int Slot => slot;
    public Col[] Cols => cols;
    public TableDef? Table { get; init; }
    /// <summary>Whether it is a function that gives one value per row, whose name is that value.</summary>
    public bool Scalar { get; init; }
    /// <summary>Columns that USING or NATURAL merged; only a qualified name reaches them.</summary>
    public HashSet<string> Hidden { get; } = [];
    public XCol Column(int i) => new(slot, i, cols[i].Type, cols[i].Name);
}

internal sealed class Grouping
{
    public required int KeySlot, Slot;
    public List<X> Keys { get; } = [];
    public List<Expr?> KeyExprs { get; } = [];
    public List<AggCall> Calls { get; } = [];
    /// <summary>Whether columns that depend on the primary key among the keys can be added.</summary>
    public bool Simple;
    /// <summary>Whether all rows are grouped by all keys.</summary>
    public bool OneSet;
    /// <summary>Whether there is no GROUP BY.</summary>
    public bool Whole;
    public bool HasComplexKeys => KeyExprs.Exists(e => e is not (null or ColumnExpr));
    /// <summary>Set while binding what is below the grouping, such as the arguments of an aggregate.</summary>
    public bool Below;
}

internal sealed class Scope(Scope? parent, Cte_? ctes)
{
    public Scope? Parent => parent;
    public Cte_? Ctes => ctes;
    public List<Source> Sources { get; init; } = [];
    public List<(string Name, X Value)> Merged { get; init; } = [];
    public Grouping? Group;
    public int WindowSlot = -1;
    public List<WinCall>? Windows;
    public Dictionary<string, WindowSpec>? NamedWindows;
    /// <summary>The functions in SELECT that give rows, each with a slot for the row it is at.</summary>
    public List<(int Slot, X[] Args, RowsOf Rows, string Text)> Sets { get; } = [];
    public bool AllowsSets;
    /// <summary>Whether it belongs to an expression of PL/SQL, not to a query.</summary>
    public bool IsProgram;
    /// <summary>In HAVING and ORDER BY of MySQL, the selected values that have a name.</summary>
    public List<SelectItem>? Named;
    /// <summary>In Oracle, what ROWNUM and CONNECT BY need.</summary>
    public OracleRows? Oracle { get; init; }
    /// <summary>Why aggregates are not allowed here, such as "WHERE".</summary>
    public string? Place;
    /// <summary>In DuckDB, the selected values whose names can be used, and how many of them may be already.</summary>
    public List<SelectItem>? Aliases;
    public int AliasLimit;
    public bool AliasesFirst;
    /// <summary>In DuckDB, whether its columns are the parameters of a lambda.</summary>
    public bool IsLambda { get; init; }

    public SlotSet Slots
    {
        get
        {
            var s = parent?.Slots ?? SlotSet.Empty;
            foreach (var source in Sources) s |= SlotSet.Of(source.Slot);
            if (Group != null) s |= SlotSet.Of(Group.KeySlot) | SlotSet.Of(Group.Slot);
            if (WindowSlot >= 0) s |= SlotSet.Of(WindowSlot);
            if (Oracle != null) s |= Oracle.Slots;
            return s;
        }
    }
}

/// <summary>A WITH query in view. While a recursive one is being bound, it has no plan and refers to the previous round.</summary>
internal sealed record Cte_(string Name, Op? Plan, Col[] Cols, int Cache, int Marker, Cte_? Next);

/// <summary>Resolves names and types of one statement, and makes the plan.</summary>
internal sealed partial class Binder(Root root, string schema, SqlType[] parameters, bool strict)
{
    private readonly Dialect _dialect = (root = root.Whole).Catalog.Dialect;
    // The sequences that the row being bound has taken a number from already
    private HashSet<(string, string)> _taken = [];
    private int _slots, _caches;
    private readonly List<string> _views = [];

    private bool Same(string? a, string? b) => _dialect.Names.Equals(a, b);

    public bool Strict => strict;
    public Dialect Dialect => _dialect;
    /// <summary>Whether a column that is not grouped gives the value of the first row, as in MySQL without ONLY_FULL_GROUP_BY.</summary>
    public bool AnyOfGroup { get; init; }
    /// <summary>In DuckDB, the settings for ORDER BY: \u0003 for NULL first, and \u0004 for DESC.</summary>
    public string Sorting { get; init; } = "";
    /// <summary>In DuckDB, runs a query, because PIVOT needs to know what is in the data. The plan is good for one time then.</summary>
    public Asker? Ask { get; init; }
    public bool Asked { get; private set; }
    public int Slots => _slots;
    public int Caches => _caches;
    /// <summary>The sizes that join orders were chosen for.</summary>
    public Dictionary<int, int> Sizes { get; } = [];
    /// <summary>The tables that are used, in MySQL.</summary>
    public HashSet<int> Tables { get; private init; } = [];

    public int NewSlot() => _slots++;
    public int NewCache() => _caches++;

    // ---- Names

    private object? Temporary(string name)
    {
        UsesTemporary = true;
        return root.Temporary?.Catalog.Find(_dialect.DefaultSchema, name);
    }

    /// <summary>Whether the plan is for the temporary tables of one session.</summary>
    public bool UsesTemporary { get; private set; }

    public T? Find<T>(ObjectName name) where T : class =>
        _dialect.Duck ? FindDuck(name) as T :
        name.Database != null && !Same(name.Database, root.Catalog.Called) ? null :
        _dialect.Oracle ? FindOra(name) as T : _dialect.Postgres ? FindPg(name) as T : (_dialect.MySql || _dialect.Firebird) && root.Temporary != null && (name.Schema == null || root.Catalog.SameSchema(name.Schema, _dialect.DefaultSchema)) && Temporary(name.Name) is T own ? own : _dialect.TSql && Parser.IsTemporary(name.Name) ? Temporary(name.Name) as T :
        (name.Schema != null ? root.Catalog.Find(name.Schema, name.Name) : root.Catalog.Find(schema, name.Name) ?? (_dialect.MySql || _dialect.Oracle ? null : root.Catalog.Find(_dialect.DefaultSchema, name.Name))) as T;

    public TableDef Table(ObjectName name, int position = -1)
    {
        if (Find<TableDef>(name) is { } t) return _dialect.Oracle ? ChangeableOra(t, position) : t.Materialized == null ? t : throw Err.Make("42809", $"The materialized view {name} only changes with REFRESH.", position);
        if (Find<ViewDef>(name) != null) throw Err.Make("42809", $"{name} is a view, and cannot be changed.", position);
        throw NoTable(root.Catalog, name, position);
    }

    public static DnpDbException NoTable(Catalog catalog, ObjectName name, int position = -1)
    {
        if (catalog.Dialect.Duck && (name.Database ?? name.Schema)?.ToLowerInvariant() is "temp" or "information_schema" or "pg_catalog" or "system" && catalog.Dialect.Duck) return Err.Make("42P01", $"Catalog Error: Table with name {name.Name} does not exist!", position);
        if (catalog.Dialect.Duck && name.Database != null && !catalog.Dialect.Same(name.Database, catalog.Called)) return Err.Make("42P01", $"Catalog Error: Table with name \"{name.Database}.{name}\" does not exist because schema \"{name.Database}.{name.Schema}\" does not exist.", position);
        if (catalog.Dialect.Duck) return Err.Make("42P01", name.Schema != null && catalog.Schema(name.Schema) == null && !catalog.Dialect.Same(name.Schema, catalog.Called) ? $"Catalog Error: Table with name \"{name}\" does not exist because schema \"{name.Schema}\" does not exist." : $"Catalog Error: Table with name {name.Name} does not exist!", position);
        if (catalog.Dialect.TSql && name.Name is ['@', ..]) return Err.Make("42P02", $"The table variable {name.Name} is not declared.", position).As(1087);
        var similar = catalog.Tables.Select(t => t.Name).Concat(catalog.Views.Select(v => v.Name)).FirstOrDefault(n => string.Equals(n, name.Name, StringComparison.OrdinalIgnoreCase));
        var hint = similar != null && similar != name.Name ? $" There is one named \"{similar}\"; quote the name to keep its case." : "";
        return Err.Make("42P01", $"There is no table {name}.{hint}", position);
    }

    // ---- Queries

    public Bound_ Query(Query q, Scope? outer, Cte_? ctes)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        if (_dialect.Postgres && !_keepsUnknown)
        {
            _keepsUnknown = true;
            _depth++;
            try
            {
                var bound = Settled(Query(q, outer, ctes));
                // A whole row reaches the client as text
                return _depth == 1 && Names == null && Array.Exists(bound.Cols, c => c.Type.Variant == Variant.Row) ? Shape(bound, Array.ConvertAll(bound.Cols, c => c.Type.Variant == Variant.Row ? c with { Type = SqlType.Clob } : c)) : bound;
            }
            finally { _keepsUnknown = false; _depth--; }
        }
        if (_dialect.Duck && !_keepsUnknown)
        {
            _keepsUnknown = true;
            _depth++;
            try { return SettledDuck(Query(q, outer, ctes)); }
            finally { _keepsUnknown = false; _depth--; }
        }
        _keepsUnknown = false;
        foreach (var w in q.With ?? []) ctes = With(w, q.Recursive, outer, ctes);
        if (q.For != null) return ForText(Query(q with { With = null, For = null }, outer, ctes), q);
        if (q.Body is SelectBody select) return Select(select, q, outer, ctes);
        var b = q.Body is NestedBody nested ? Query(nested.Query, outer, ctes) : Body(q.Body, outer, ctes);
        if (q.OrderBy == null && q.Offset == null && q.Fetch == null) return b;
        if (_dialect.Duck && q.OrderBy is [{ E: AllExpr } every]) q = q with { OrderBy = AllDuck(every, b.Cols.Length) };

        var scope = new Scope(outer, ctes) { Sources = [new Source(null, null, b.Slot, b.Cols)], Place = "ORDER BY" };
        var keys = q.OrderBy?.ConvertAll(o => Key(o, Ordinal(o.E, b.Cols.Length) is { } n ? scope.Sources[0].Column(n) : Bind(o.E, scope)));
        return b with { Op = OrderAndLimit(b.Op, keys, Limits(q, outer, ctes)) };
    }

    private Limit? Limits(Query q, Scope? outer, Cte_? ctes)
    {
        if (q.Offset == null && q.Fetch == null) return null;
        var scope = new Scope(outer, ctes);
        return new Limit(Number(q.Offset), Number(q.Fetch), q.FetchPercent, q.WithTies);

        X? Number(Expr? e)
        {
            if (e == null) return null;
            var x = Bind(e, scope);
            if (_dialect.Postgres) return AssignedPg(x, SqlType.BigInt) is { } n && !x.Type.IsString | PostgreSqlText.IsUnknown(x.Type) ? n : throw Err.Make("42804", "OFFSET and LIMIT take a number.", e.Pos);
            if (_dialect.MySql) return NumberMy(x);
            if (_dialect.Firebird) return ToFb(x, SqlType.BigInt);
            if (_dialect.Duck) return ToDuck(x, q.FetchPercent && ReferenceEquals(e, q.Fetch) ? SqlType.Double : SqlType.BigInt);
            return x.Type.IsNumber || x.Type.IsNull ? x : throw Err.Make("42804", "OFFSET and FETCH take a number.", e.Pos);
        }
    }

    private SortKey Key(SortItem item, X x)
    {
        if (x.Type.Code == SqlTypeCode.Json && x.Type.Variant != Variant.Jsonb && !_dialect.Oracle && !_dialect.Duck) throw Err.Make("42883", "JSON values have no order.", item.E.Pos);
        if ((_dialect.MySql || _dialect.Oracle) && x.Type.Code == SqlTypeCode.Json) x = MySqlJson.Comparable(this, x);
        if (_dialect.Duck) return KeyDuck(item, x);
        // In ISO databases, NULL counts as the smallest value
        return new SortKey(x, item.Descending, item.NullsFirst ?? item.Descending == _dialect.NullsHigh);
    }

    private int? Ordinal(Expr e, int count)
    {
        if (e is not LiteralExpr { Value: { Kind: Kind.Integer, Bits: var n } }) return null;
        return n >= 1 && n <= count ? (int)n - 1 : throw Err.Make("42P10", _dialect.Duck ? $"Binder Error: ORDER term out of range - should be between 1 and {count}" : $"ORDER BY {n}: the query has {count} column(s).", e.Pos);
    }

    private static Op OrderAndLimit(Op op, List<SortKey>? keys, Limit? limit)
    {
        // What does not change from row to row does not order anything
        keys?.RemoveAll(k => k.E is XConst);
        if (keys is { Count: > 0 })
        {
            if (limit is not { Ties: true } && InOrder(op, keys, limit != null) is { } ordered) op = ordered;
            else return new Sort(op, [.. keys], limit);
        }
        if (limit != null) ProcedureRows.Stop(op, limit);
        return limit == null ? op : new LimitOp(op, limit);
    }

    /// <summary>The same rows read in the order wanted, if an index has it.</summary>
    private static Op? InOrder(Op op, List<SortKey> keys, bool limited)
    {
        if (op is Filter f) return InOrder(f.Child, keys, limited) is { } child ? f.Over(child) : null;
        if (op is not Scan scan) return null;
        var descending = keys[0].Descending;
        if (keys.Exists(k => k.E is not XCol c || c.Slot != scan.Out[0] || k.Descending != descending || k.NullsFirst == descending && scan.Table.Columns[c.Ordinal].Nullable)) return null;
        var columns = keys.Select(k => ((XCol)k.E).Ordinal).ToArray();
        if (columns[0] == scan.Table.RowIdColumn) return scan.Ordered(-1, descending);
        if (!limited) return null;
        for (var i = 0; i < scan.Table.Indexes.Length; i++)
        {
            var index = scan.Table.Indexes[i];
            if (index.Columns.Length >= columns.Length && index.Columns.AsSpan(0, columns.Length).SequenceEqual(columns)) return scan.Ordered(i, descending);
        }
        return null;
    }

    private Bound_ Body(QueryBody body, Scope? outer, Cte_? ctes)
    {
        switch (body)
        {
            case NestedBody n: return Query(n.Query, outer, ctes);
            case SelectBody s: return Select(s, null, outer, ctes);
            case ValuesBody v: return Values(v.Rows, outer, ctes, null);
            case SetBody set:
                var (l, r) = (Body(set.L, outer, ctes), Body(set.R, outer, ctes));
                if (set.ByName) (l, r) = (ByNameDuck(l, r.Cols, true), ByNameDuck(r, l.Cols, false));
                if (l.Cols.Length != r.Cols.Length) throw Err.Make("42826", _dialect.Duck ? "Binder Error: Set operations can only apply to expressions with the same number of result columns" : $"{set.Kind.ToString().ToUpperInvariant()} needs the same number of columns on both sides, not {l.Cols.Length} and {r.Cols.Length}.");
                var cols = l.Cols.Zip(r.Cols, (a, b) => new Col(a.Name, (_dialect.Duck ? EitherDuck(a.Type, b.Type) : Common(a.Type, b.Type))
                    ?? throw (_dialect.Firebird ? FirebirdErrors.Wrong("Datatypes are not comparable in expression UNION").As(335544436) : Err.Make("42804", $"Column {a.Name} is {a.Type} on one side of {set.Kind.ToString().ToUpperInvariant()} and {b.Type} on the other.")), a.Nullable || b.Nullable)).ToArray();
                // Here literals become text, unlike those of a single SELECT
                if (_dialect.Postgres) cols = Array.ConvertAll(cols, c => c.Type.IsNull || PostgreSqlText.IsUnknown(c.Type) ? c with { Type = SqlType.Clob } : c);
                var slot = NewSlot();
                return new Bound_(new SetOp(set.Kind, set.All, Shape(l, cols).Op, Shape(r, cols).Op, slot), slot, cols);
            default: throw Err.Internal(body.GetType().Name);
        }
    }

    /// <summary>Converts the columns of a query to other types, where that makes a difference.</summary>
    private Bound_ Shape(Bound_ b, Col[] cols)
    {
        var source = new Source(null, null, b.Slot, b.Cols);
        var items = cols.Select((c, i) => Coerce(source.Column(i), c.Type)).ToArray();
        if (Array.TrueForAll(items, x => x is XCol)) return b with { Cols = cols };
        var slot = NewSlot();
        return new Bound_(new Project(b.Op, items, slot), slot, cols);
    }

    /// <summary>VALUES. With targets, as in INSERT, DEFAULT is allowed and becomes a marker the caller handles.</summary>
    private Bound_ Values(List<List<Expr>> rows, Scope? outer, Cte_? ctes, SqlType[]? targets)
    {
        var width = rows[0].Count;
        if (_dialect.Duck && rows.Find(r => r.Count != width) is { } odd) throw Err.Make("42601", $"Parser Error: VALUES lists must all be the same length, expected {width} {(width == 1 ? "entry" : "entries")} but found a list with {odd.Count} {(odd.Count == 1 ? "entry" : "entries")}");
        if (rows.Exists(r => r.Count != width)) throw Err.Make("42826", "The rows of VALUES do not have the same length.");
        var scope = new Scope(outer, ctes) { Place = "VALUES" };
        if (_dialect.Postgres) { rows = rows.ConvertAll(r => Spread(r, scope)); width = rows[0].Count; if (rows.Exists(r => r.Count != width)) throw Err.Make("42601", "The rows of VALUES do not have the same length."); }
        var bound = rows.ConvertAll(r => { _taken = []; return r.Select(e => Bind(e, scope)).ToArray(); });
        var cols = new Col[width];
        for (var i = 0; i < width; i++)
        {
            var type = targets?[i] ?? bound.Aggregate(SqlType.Null, (t, r) => Common(t, r[i].Type)
                ?? throw Err.Make("42804", $"Column {i + 1} of VALUES mixes {t} and {r[i].Type}.", rows[0][i].Pos));
            if (_dialect.Duck) type = DuckDbText.Plain(type);
            cols[i] = new Col(_dialect.Duck ? $"col{i}" : _dialect.MySql ? $"column_{i}" : _dialect.Postgres ? $"column{i + 1}" : $"C{i + 1}", type);
            if (targets == null) foreach (var r in bound) r[i] = Coerce(r[i], type);
        }
        var slot = NewSlot();
        return new Bound_(new ValuesOp(slot, [.. bound]), slot, cols);
    }

    private Cte_ With(Cte w, bool recursive, Scope? outer, Cte_? ctes)
    {
        // DuckDB ignores more names than there are columns
        List<string>? Names(int count) => _dialect.Duck && w.Columns?.Count > count ? w.Columns[..count] : w.Columns;
        if (w.Change != null) return WithChange(w, outer, ctes);
        if (_dialect.Firebird && w.Columns == null) CheckNamesFb(w.Query, w.Name, -1);
        if (recursive && w.Query is { With: null, OrderBy: null, Offset: null, Fetch: null, Body: SetBody { Kind: SetKind.Union } union } && Mentions(union, w.Name))
        {
            var seed = Body(union.L, outer, ctes);
            // Later rounds may have longer values than the first
            var cols = Rename(seed.Cols, Names(seed.Cols.Length), w.Name).Select(c => c with { Nullable = true, Type = c.Type.IsString ? SqlType.VarChar : c.Type.IsDecimal ? SqlType.Numeric : c.Type }).ToArray();
            int cache = NewCache(), marker = NewSlot(), slot = NewSlot();
            var step = Body(union.R, outer, new Cte_(w.Name, null, cols, cache, marker, ctes));
            if (step.Cols.Length != cols.Length) throw Err.Make("42826", $"Both parts of the recursive query {w.Name} need the same number of columns.");
            for (var i = 0; i < cols.Length; i++)
                if (Common(cols[i].Type, step.Cols[i].Type) == null) throw Err.Make("42804", $"Column {cols[i].Name} of {w.Name} is {cols[i].Type} at first and then {step.Cols[i].Type}.");
            var op = new Recursive(Shape(seed, cols).Op, Shape(step, cols).Op, union.All, slot, cache, marker);
            return new Cte_(w.Name, op, cols, NewCache(), -1, ctes);
        }
        var b = Query(w.Query, outer, ctes);
        return new Cte_(w.Name, b.Op, Rename(b.Cols, Names(b.Cols.Length), w.Name), NewCache(), -1, ctes);
    }

    private bool Mentions(QueryBody body, string name)
    {
        return body switch
        {
            SetBody s => Mentions(s.L, name) || Mentions(s.R, name),
            NestedBody n => InQuery(n.Query),
            SelectBody s => s.From.Exists(InTable) || s.Where != null && InExpr(s.Where) || s.Items.Exists(i => i.E != null && InExpr(i.E)),
            _ => false
        };
        bool InQuery(Query q) => Mentions(q.Body, name) || (q.With?.Exists(w => InQuery(w.Query)) ?? false);
        bool InTable(TableRef t) => t switch
        {
            NamedTable n => n.Name.Schema == null && Same(n.Name.Name, name),
            DerivedTable d => InQuery(d.Query),
            JoinTable j => InTable(j.L) || InTable(j.R),
            PivotTable p => InTable(p.Source),
            UnpivotTable u => InTable(u.Source),
            OraclePivot p => InTable(p.Source),
            OracleUnpivot u => InTable(u.Source),
            _ => false
        };
        bool InExpr(Expr e) => e switch { SubqueryExpr s => InQuery(s.Query), ExistsExpr x => InQuery(x.Query), InQueryExpr i => InQuery(i.Query), _ => false } || e.Kids.Any(InExpr);
    }

    private Col[] Rename(Col[] cols, IReadOnlyList<string>? names, string table)
    {
        if (_dialect.Duck) return RenameDuck(cols, names, table);
        if (names == null) return cols;
        if (names.Count != cols.Length) throw Err.Make("42811", $"{table} has {cols.Length} column(s), but {names.Count} name(s) are given.");
        return [.. cols.Select((c, i) => c with { Name = names[i] })];
    }

    // ---- SELECT

    private Bound_ Select(SelectBody s, Query? q, Scope? outer, Cte_? ctes)
    {
        var identify = _identify;
        _identify = false;
        var from = new List<From>();
        // A view of a view
        if (identify && s.From is [NamedTable { Name: var below }] && ViewOf(below) != null) _targetRef = s.From[0];
        foreach (var t in s.From) from.Add(BindFrom(t, outer, ctes, from));
        if (identify) _targetRef = null;
        var scope = new Scope(outer, ctes)
        {
            Sources = [.. from.SelectMany(f => f.Sources)], Merged = [.. from.SelectMany(f => f.Merged)], NamedWindows = s.Windows, Place = "WHERE", Oracle = _dialect.Oracle ? new OracleRows() : null
        };
        if (!_dialect.Duck) CheckNames(scope.Sources);
        var sortable = q?.OrderBy ?? [];
        if (_dialect.Duck) (s, sortable) = PreparedDuck(s, sortable, scope);
        if (s.Connect != null) Connect(scope, s.Connect, outer, ctes);
        var where = new List<X>();
        if (s.Where != null && !_dialect.Oracle) Split(Condition(s.Where, scope, "WHERE"), where);
        if (_dialect.MySql && s is { Having: { } filter, GroupBy: null } && !Aggregates(filter, scope) && !s.Items.Exists(i => i.E != null && Aggregates(i.E, scope)))
        {
            // Without groups, HAVING is another WHERE that knows the names of the values
            scope.Named = s.Items;
            Split(Condition(filter, scope, "HAVING"), where);
            scope.Named = null;
            s = s with { Having = null };
        }
        var outside = outer?.Slots ?? SlotSet.Empty;
        var op = _dialect.Oracle ? RowsOra(s, from, scope, outside) : from.Count == 0 ? null : Plan(from.Select(f => f.Rel).Aggregate((a, b) => new JoinRel(JoinKind.Inner, a, b, [])), s.Sample == null ? where : [], outside);
        if (s.Sample != null && op != null) { op = new Sample(op, s.Sample); if (where.Count > 0) op = new Filter(op, where); }
        if (op == null) op = where.Count == 0 ? new OneRow() : new Filter(new OneRow(), where);

        // Grouping
        var grouped = s.GroupBy != null || s.Having != null || s.Items.Exists(i => i.E != null && Aggregates(i.E, scope)) || sortable.Exists(o => Aggregates(o.E, scope)) || s.Qualify != null && Aggregates(s.Qualify, scope);
        bool[][] sets = [[]];
        var early = 0;
        if (grouped)
        {
            var g = new Grouping { KeySlot = NewSlot(), Slot = NewSlot(), Simple = s.GroupBy is not { Count: > 1 }, Whole = s.GroupBy == null };
            var texts = new List<string>();
            scope.Place = "GROUP BY";
            scope.AllowsSets = _dialect.Duck;
            var members = (s.GroupBy ?? [[]]).ConvertAll(set => set.ConvertAll(e =>
            {
                if (_dialect.Postgres || _dialect.Duck || _dialect.Firebird) e = Selected(e, s, scope);
                if (_dialect.MySql) e = SelectedMy(e, s, scope);
                var x = Bind(e, scope);
                if (x is XLocal local) x = local.Raw;
                if (_dialect.Postgres) x = Settled(x);
                if (_dialect.Duck) x = PlainDuck(x);
                else if (x.Type.Code == SqlTypeCode.Json && x.Type.Variant != Variant.Jsonb) throw Err.Make("42883", "JSON values cannot be grouped.", e.Pos);
                var at = texts.IndexOf(x.ToString());
                if (at >= 0) return at;
                texts.Add(x.ToString());
                g.Keys.Add(x);
                g.KeyExprs.Add(e);
                return g.Keys.Count - 1;
            }));
            if (g.Keys.Count > 63) throw Err.Make("54000", "GROUP BY takes at most 63 columns.");
            sets = [.. members.Select(m => g.Keys.Select((_, i) => m.Contains(i)).ToArray())];
            g.OneSet = sets.Length == 1;
            scope.AllowsSets = false;
            // Lists that are keys come apart before the groups are made
            if ((early = scope.Sets.Count) > 0) op = new Repeat(op, [.. scope.Sets.Select(x => (x.Slot, x.Args, x.Rows))]);
            scope.Group = g;
        }
        scope.Place = null;
        var having = new List<X>();
        if (s.Having != null) { scope.Place = "HAVING"; if (_dialect.MySql) scope.Named = s.Items; scope.AliasesFirst = _dialect.Duck; Split(Condition(s.Having, scope, null), having); scope.AliasesFirst = false; scope.Place = null; scope.Named = null; }

        // Items and sort keys; these may add aggregates and window functions
        scope.Windows = [];
        scope.AllowsSets = true;
        scope.WindowSlot = NewSlot();
        var (items, cols) = Items(s.Items, scope);
        if (identify) cols = Identified(s, grouped, scope, items, cols);
        List<SortKey>? keys = null;
        var slot = NewSlot();
        if (sortable.Count > 0)
        {
            if (_dialect.MySql) scope.Named = s.Items;
            keys = sortable.ConvertAll(o =>
            {
                X x;
                if (Ordinal(o.E, items.Count) is { } n) x = items[n];
                else if (_dialect.Firebird && o.E is ColumnExpr { Parts: [var twice] } && Array.FindAll(cols, c => Same(c.Name, twice)).Length > 1) throw Err.Make("42702", $"Ambiguous field name between a field and a field in the select list with name {twice}", o.E.Pos);
                else if (o.E is ColumnExpr { Parts: [var name] } && Array.FindAll(cols, c => Same(c.Name, name)) is { Length: 1 }) x = items[Array.FindIndex(cols, c => Same(c.Name, name))];
                else x = Bind(o.E, scope);
                if (!s.Distinct || _dialect.Duck) return Key(o, x);
                var text = x.ToString();
                var at = items.FindIndex(i => i.ToString() == text);
                if (at < 0) throw Err.Make("42P10", "With DISTINCT, ORDER BY can only use what is selected.", o.E.Pos);
                return Key(o, new XCol(slot, at, cols[at].Type, cols[at].Name));
            });
        }

        scope.Named = null;
        var qualify = new List<X>();
        if (s.Qualify != null)
        {
            Split(Condition(s.Qualify, scope, null), qualify);
            if (scope.Windows.Count == 0) throw Err.Make("42P20", "Binder Error: at least one window function must appear in the SELECT column or QUALIFY clause", s.Qualify.Pos);
        }
        if (scope.Oracle != null) op = Numbered(op, scope.Oracle, outside);
        if (scope.Group is { } group)
        {
            // Keys that were added because they depend on the others belong to the only set
            if (group.Keys.Count > sets[0].Length) sets = [[.. group.Keys.Select(_ => true)]];
            op = new Aggregate(op, [.. group.Keys], sets, [.. group.Calls], group.KeySlot, group.Slot);
            if (_dialect.MySql && sets.Length > 1) op = new Sort(op, WithSubtotals(group), null);
            if (having.Count > 0) op = new Filter(op, having);
        }
        if (scope.Windows.Count > 0) op = new WindowOp(op, [.. scope.Windows], scope.WindowSlot);
        if (qualify.Count > 0) op = new Filter(op, qualify);
        if (scope.Sets.Count > early) op = new Repeat(op, [.. scope.Sets.Skip(early).Select(x => (x.Slot, x.Args, x.Rows))]);
        var limit = q == null ? null : Limits(q, outer, ctes);
        if (_dialect.Duck && (s.Distinct || s.DistinctOn != null)) op = DistinctDuck(op, s, items, cols, keys, limit, slot, scope);
        else if (s.DistinctOn is { } first)
        {
            var on = first.ConvertAll(e => Ordinal(e, items.Count) is { } n ? items[n] : Bind(Selected(e, s, scope), scope));
            op = new Project(FirstOfEach(op, on, keys, limit), [.. items], slot);
        }
        else if (s.Distinct) op = OrderAndLimit(new Distinct(new Project(op, [.. items], slot)), keys, limit);
        else op = new Project(OrderAndLimit(op, keys, limit), [.. items], slot);
        return new Bound_(op, slot, cols);
    }

    private void CheckNames(List<Source> sources)
    {
        var seen = new HashSet<string>(_dialect.Names);
        foreach (var s in sources)
            if (s.Alias != null && !seen.Add($"{s.Schema}\0{s.Alias}")) throw Err.Make("42712", $"{s.Alias} is in FROM twice. Give one of them another name.");
    }

    private (List<X>, Col[]) Items(List<SelectItem> list, Scope scope)
    {
        var (items, cols) = (new List<X>(), new List<Col>());
        _taken = [];
        foreach (var item in list)
        {
            if (scope.Aliases != null) scope.AliasLimit = items.Count;
            if (_dialect.Postgres && (item.Star ? item.Qualifier is [var name1] && Names != null && !scope.Sources.Exists(f => f.Alias == name1) ? Several(new ColumnExpr([name1]) { Star = true, Pos = item.Pos }, scope) : null : Several(item.E!, scope)) is { } several)
            {
                foreach (var (name, value) in several) { items.Add(value); cols.Add(new Col(name, value.Type)); }
                continue;
            }
            if (!item.Star)
            {
                var x = Bind(item.E!, scope);
                var origin = x is XCol c && scope.Group == null ? scope.Sources.Find(f => f.Slot == c.Slot)?.Cols[c.Ordinal] : null;
                // What groups are made by is as in the table
                var key = _dialect.Oracle && scope is { Group: { OneSet: true } g } && x is XCol k && k.Slot == g.KeySlot && k.Ordinal < g.Keys.Count && g.Keys[k.Ordinal] is XCol from ? scope.Sources.Find(f => f.Slot == from.Slot)?.Cols[from.Ordinal] : null;
                items.Add(x);
                cols.Add(new Col(item.Alias ?? (_dialect.Duck ? NameDuck(item.E!, x) : _dialect.Firebird ? NameFb(item.E!, x) : item.E is ColumnExpr named ? named.Name : _dialect.TSql ? "" : _dialect.Postgres ? NameOfPg(item.E!) : $"C{cols.Count + 1}"), x.Type, (origin ?? key)?.Nullable ?? x is not XConst { Value.IsNull: false }) { Origin = (origin ?? key)?.Origin });
                continue;
            }
            if (scope.Sources.Count == 0) throw Err.Make("42601", "* needs a FROM.", item.Pos);
            if (item.Qualifier == null)
                foreach (var (name, value) in scope.Merged) Add(name, value, null, item.Pos);
            var sources = item.Qualifier == null ? scope.Sources : scope.Sources.FindAll(f => Same(f.Alias, item.Qualifier[^1]) && (item.Qualifier.Length == 1 || root.Catalog.SameSchema(f.Schema, item.Qualifier[^2])));
            if (sources.Count == 0) throw Err.Make("42P01", $"There is no {string.Join('.', item.Qualifier!)} in FROM.", item.Pos);
            foreach (var f in sources)
                for (var i = 0; i < f.Cols.Length; i++)
                    if (!f.Cols[i].Hidden && (item.Qualifier != null || !f.Hidden.Contains(f.Cols[i].Name))) Add(f.Cols[i].Name, f.Column(i), f.Cols[i], item.Pos);
        }
        if (scope.Aliases != null) scope.AliasLimit = items.Count;
        return (items, [.. cols]);

        void Add(string name, X x, Col? origin, int position)
        {
            items.Add(LocalMy(scope.Group == null ? x : x is XCol c ? Grouped(c, scope, position) : throw Err.Unsupported("* with merged columns and GROUP BY", position)));
            if (origin != null && _dialect.MySql && items[^1] is XLocal at) origin = origin with { Type = at.Type };
            cols.Add(origin ?? new Col(name, items[^1].Type));
        }
    }

    public X Condition(Expr e, Scope scope, string? place)
    {
        scope.Place = place;
        var x = Bind(e, scope);
        if (_dialect.MySql) return TruthMy(x);
        if (_dialect.Duck) return TruthDuck(x);
        if (_dialect.Postgres && PostgreSqlText.IsUnknown(x.Type)) x = ToPg(x, SqlType.Boolean);
        return x.Type.Code is SqlTypeCode.Boolean or SqlTypeCode.Null ? x : throw Err.Make("42804", $"A condition must be BOOLEAN, not {x.Type}.", e.Pos);
    }

    public static void Split(X x, List<X> into)
    {
        if (x is XLogic { And: true } and) { Split(and.L, into); Split(and.R, into); }
        else if (x is not XConst { Value.IsTrue: true }) into.Add(NullSafe(x) ?? x);
    }

    // a = b OR a IS NULL AND b IS NULL, which EF Core writes all the time. As a condition, where unknown counts as false, it is one comparison.
    private static XSame? NullSafe(X x)
    {
        if (x is not XLogic { And: false, L: XCmp { Op: BinOp.Eq } eq, R: XLogic { And: true, L: XUnary { Name: "IS NULL" } a, R: XUnary { Name: "IS NULL" } b } }) return null;
        var (l, r, p, q) = (eq.L.ToString(), eq.R.ToString(), a.E.ToString(), b.E.ToString());
        return l == p && r == q || l == q && r == p ? new XSame(eq.L, eq.R) : null;
    }

    // ---- FROM

    private sealed record From(Rel Rel, List<Source> Sources, List<(string Name, X Value)> Merged);

    private From BindFrom(TableRef t, Scope? outer, Cte_? ctes, List<From> before)
    {
        if (ReferenceEquals(t, _targetRef)) return BindTarget(t, ctes, _with);
        switch (t)
        {
            case FunctionTable f: return OfFunction(f, outer, ctes, before);
            case DuckShow shown: return ShownDuck(shown, outer, ctes, before);
            case ShowTable s:
            {
                var info = MySqlCatalog.Show(this, root.Catalog, schema, s);
                var slot = NewSlot();
                return Leaf(new Source(null, null, slot, info.Cols), new LeafRel(slot, null, new Computed(slot, s.Kind, RowsOf(info))));
            }
            case PivotTable p: return Pivoted(p, outer, ctes, before);
            case DuckPivot p: return PivotedDuck(p, outer, ctes, before);
            case DuckUnpivot u: return UnpivotedDuck(u, outer, ctes, before);
            case SampledTable t1: return SampledDuck(t1, outer, ctes, before);
            case OraclePivot p: return PivotedOra(p, outer, ctes, before);
            case OracleUnpivot u: return UnpivotedOra(u, outer, ctes, before);
            case UnpivotTable u: return Unpivoted(u, outer, ctes, before);
            case NamedTable n: return Named(n, outer, ctes);
            case DerivedTable d:
            {
                // LATERAL sees the tables to its left
                var scope = d.Lateral ? new Scope(outer, ctes) { Sources = [.. before.SelectMany(b => b.Sources)], Merged = [.. before.SelectMany(b => b.Merged)] } : outer;
                if (_dialect.Firebird && d.Columns == null && d.Alias != Parser.Counted) CheckNamesFb(d.Query, d.Alias ?? "", d.Pos);
                var b = Query(d.Query, scope, ctes);
                return Leaf(new Source(d.Alias, null, b.Slot, Rename(b.Cols, d.Columns, d.Alias ?? "The subquery")), new LeafRel(b.Slot, null, b.Op));
            }
            case DeltaTable delta:
            {
                var (change, table) = Change(delta.Change, ctes);
                var slot = NewSlot();
                if (delta.Kind == DeltaKind.Old && delta.Change is InsertStatement || delta.Kind != DeltaKind.Old && delta.Change is DeleteStatement)
                    throw Err.Make("42601", $"{delta.Kind.ToString().ToUpperInvariant()} TABLE does not go with {(delta.Change is InsertStatement ? "INSERT" : "DELETE")}.", t.Pos);
                var op = new ChangeScan(slot, change, delta.Kind == DeltaKind.Old, NewCache());
                return Leaf(new Source(delta.Alias ?? table.Name, null, slot, Rename(ColsOf(table), delta.Columns, delta.Alias ?? table.Name)), new LeafRel(slot, null, op));
            }
            case JoinTable j:
            {
                var l = BindFrom(j.L, outer, ctes, before);
                var r = BindFrom(j.R, outer, ctes, [.. before, l]);
                if ((j.Kind is JoinKind.Right or JoinKind.Full or >= JoinKind.Semi || j.Asof) && r.Rel.Free.Overlaps(l.Rel.Slots)) throw Err.Make("42P10", "LATERAL cannot stand on the right of a RIGHT or FULL JOIN.", j.Pos);
                // MySQL shows the right side first
                var turned = _dialect.MySql && j is { Kind: JoinKind.Right } && (j.Using != null || j.Natural);
                List<Source> sources = turned ? [.. r.Sources, .. l.Sources] : [.. l.Sources, .. r.Sources];
                List<(string, X)> merged = turned ? [.. r.Merged, .. l.Merged] : [.. l.Merged, .. r.Merged];
                var on = new List<X>();
                var names = j.Using;
                if (j.Natural)
                {
                    var right = r.Sources.SelectMany(s => s.Cols).Select(c => c.Name).ToHashSet();
                    names = [.. l.Sources.SelectMany(s => s.Cols.Where(c => !s.Hidden.Contains(c.Name))).Select(c => c.Name).Where(right.Contains).Distinct()];
                }
                if (names != null)
                {
                    var (ls, rs) = (new Scope(null, null) { Sources = l.Sources, Merged = l.Merged }, new Scope(null, null) { Sources = r.Sources, Merged = r.Merged });
                    foreach (var name in names)
                    {
                        var column = new ColumnExpr([name]) { Pos = j.Pos };
                        if (_dialect.Duck) SidesDuck(ls, rs, name, j.Pos);
                        X a = Bind(column, ls), b = Bind(column, rs);
                        on.Add(Compare(j.Asof && name == names[^1] ? BinOp.Ge : BinOp.Eq, a, b, j.Pos));
                        merged.RemoveAll(m => Same(m.Item1, name));
                        X value = j.Kind switch { JoinKind.Right => b, JoinKind.Full => new XCoalesce([a, b], Common(a.Type, b.Type)!), _ => a };
                        merged.Add((name, value));
                        if (_dialect.Duck && j.Kind is JoinKind.Semi or JoinKind.Anti) continue;
                        foreach (var s in sources) if (Array.Exists(s.Cols, c => Same(c.Name, name))) s.Hidden.Add(name);
                    }
                }
                else if (j.On != null)
                {
                    var scope = new Scope(outer, ctes) { Sources = sources, Merged = merged };
                    Split(Condition(j.On, scope, "ON"), on);
                }
                if (_dialect.Duck && (j.Kind >= JoinKind.Semi || j.Asof))
                {
                    var matched = new JoinRel(j.Kind, l.Rel, r.Rel, on) { Asof = j.Asof };
                    // Of SEMI and ANTI JOIN, only the left side can be seen
                    return j.Kind is JoinKind.Semi or JoinKind.Anti ? new From(matched, l.Sources, l.Merged) : new From(matched, sources, merged);
                }
                Rel rel = j.Kind == JoinKind.Right ? new JoinRel(JoinKind.Left, r.Rel, l.Rel, on) : new JoinRel(j.Kind, l.Rel, r.Rel, on);
                return new From(rel, sources, merged);
            }
            default: throw Err.Internal(t.GetType().Name);
        }

        static From Leaf(Source s, LeafRel rel) => new(rel, [s], []);
    }

    private static Col[] ColsOf(TableDef t) => Array.ConvertAll(t.Columns, c => new Col(c.Name, c.Type, c.Nullable) { Origin = (t.Schema, t.Name, c.Name), Hidden = c.Hidden || c.Invisible });

    private From Named(NamedTable n, Scope? outer, Cte_? ctes)
    {
        var alias = n.Alias ?? n.Name.Name;
        var slot = NewSlot();
        if (n.Name.Schema == null)
        {
            for (var w = ctes; w != null; w = w.Next)
            {
                if (!Same(w.Name, n.Name.Name)) continue;
                if (w is { Plan: OutputScan, Cols.Length: 0 }) throw Err.Make("0A000", $"The change {w.Name} has no RETURNING, and gives no rows.", n.Pos);
                Op op = w.Plan == null ? new WorkScan(slot, w.Cache, w.Marker) : new CteScan(w.Name, w.Plan, slot, w.Cache);
                return new From(new LeafRel(slot, null, op), [new Source(alias, null, slot, Rename(w.Cols, n.Columns, alias))], []);
            }
        }
        if (_dialect.Duck && n.Name.Schema == null && RowsDuck.TryGetValue(n.Name.Name, out var changes)) return new From(new LeafRel(slot, null, new Computed(slot, n.Name.Name, _ => changes.Rows)), [new Source(alias, null, slot, RenameDuck(changes.Cols, n.Columns, alias))], []);
        if (Transition(n) is { } changed) return changed;
        if (Find<TableDef>(n.Name) is { } t)
        {
            if (_dialect.MySql || _dialect.Oracle) Tables.Add(t.Id);
            var source = new Source(alias, n.Alias == null ? t.Schema : null, slot, Rename(ColsOf(t), n.Columns, _dialect.Duck ? t.Name : alias)) { Table = t };
            return new From(new LeafRel(slot, t, null), [source], []);
        }
        if (Find<ViewDef>(n.Name) is { } v)
        {
            var name = $"{v.Schema}.{v.Name}";
            if (_views.Contains(name)) throw Err.Make("42P19", $"The view {name} refers to itself.", n.Pos);
            _views.Add(name);
            // A view does not depend on the schema of the session
            var inner = new Binder(root, v.Path ?? v.Schema, [], false) { _slots = _slots, _caches = _caches, AnyOfGroup = AnyOfGroup, Sorting = Sorting, Tables = Tables, Ask = Ask == null ? null : Ask with { Run = null } };
            var b = inner.Of(this, v, n.Pos);
            Asked |= inner.Asked;
            _views.RemoveAt(_views.Count - 1);
            var cols = Rename(Rename(b.Cols, v.Columns, v.Name), n.Columns, alias);
            return new From(new LeafRel(b.Slot, null, b.Op), [new Source(alias, n.Alias == null ? v.Schema : null, b.Slot, cols)], []);
        }
        if (!_dialect.Duck && root.Catalog.IsInformation(n.Name.Schema ?? schema) && Information.Find(n.Name.Name, _dialect) is { } view)
            return new From(new LeafRel(slot, null, new Computed(slot, view.Name, RowsOf(view))), [new Source(alias, n.Alias == null ? Catalog.Information : null, slot, Rename(view.Cols, n.Columns, alias))], []);
        var system = _dialect.Oracle ? Meant(n.Name) : n.Name;
        if (_dialect.Views?.Invoke(system.Schema ?? (_dialect.Postgres ? "pg_catalog" : schema), system.Name) is { } own)
            return new From(new LeafRel(slot, null, new Computed(slot, own.Name, RowsOf(own))), [new Source(alias, n.Alias == null ? n.Name.Schema : null, slot, Rename(own.Cols, n.Columns, alias))], []);
        if (_dialect.Firebird && root.Catalog is var _ && ProcedureFb(n.Name, [], n.Alias, n.Columns, n.Pos) is { } rows) return rows;
        if (_dialect.Duck && n.Name.Schema == null && DuckDbFiles.FunctionFor(n.Name.Name) is { } reader)
        {
            var call = new FunctionExpr(reader.ToUpperInvariant(), [new LiteralExpr(SqlValue.Str(n.Name.Name), SqlType.VarChar)]) { Pos = n.Pos };
            return FilesDuck(new FunctionTable(reader, [], null, n.Alias ?? System.IO.Path.GetFileName(n.Name.Name).Split('.')[0], n.Columns) { Call = call, Pos = n.Pos }, call, new Scope(null, null))!;
        }
        if (_dialect.Duck && DuckNames.Places(root.Temporary?.Catalog, root.Catalog, schema, n.Name) is [var place, ..] && root.Temporary!.Catalog.Schema(place) != null) throw NoTable(root.Catalog, new ObjectName(null, n.Name.Name), n.Pos);
        throw NoTable(root.Catalog, n.Name, n.Pos);
    }

    private Func<Ctx, IEnumerable<SqlValue[]>> RowsOf(Information view) => _dialect.MarksStrings || _dialect.EmptyIsNull ? c => view.Rows(c).Select(_dialect.Own) : view.Rows;

    private Bound_ Of(Binder caller, ViewDef v, int position)
    {
        try { return Inline(caller, v.Query(_dialect)); }
        catch (DnpDbException ex) when (_dialect.Oracle && ex.SqlState is "42P01" or "42703" or "42601" or "42883" or "HY000") { throw Err.Make("HY000", $"The view {v.Schema}.{v.Name} has errors: {ex.Message}", position).As(4063); }
        catch (DnpDbException ex) when (_dialect.MySql && (ex.Number == 1305 || ex.SqlState is "42P01" or "42703"))
        {
            throw Err.Make("HY000", $"The view {root.Catalog.Shown(v.Schema)}.{v.Name} refers to something that is not there: {ex.Message}", position).As(1356);
        }
    }

    // Binds with this binder's settings, and hands the numbers used back to the caller
    private Bound_ Inline(Binder caller, Query q)
    {
        _views.AddRange(caller._views);
        var b = Query(q, null, null);
        (caller._slots, caller._caches) = (_slots, _caches);
        caller.Calls |= Calls;
        caller.Writes |= Writes;
        foreach (var (k, v) in Sizes) caller.Sizes[k] = v;
        return b;
    }
}
