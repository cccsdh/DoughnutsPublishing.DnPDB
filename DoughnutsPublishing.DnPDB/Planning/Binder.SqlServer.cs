namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What SQL Server does with types, and what only its queries have.</summary>
internal sealed partial class Binder
{
    // ---- Conversions

    /// <summary>What does not depend on anything is computed once. An error waits until the value is needed, which may be never.</summary>
    private X Folded(XCall x)
    {
        if (!Array.TrueForAll(x.Args, a => a is XConst) || x.Volatile) return Marked(x);
        try { return Marked(new XConst(x.Eval(null!), x.Type)); }
        catch (DnpDbException) { return Marked(x); }
    }

    /// <summary>Converts as CAST does.</summary>
    public X To(X x, SqlType type, X? style = null, bool orNull = false)
    {
        var from = x.Type;
        if (x is XConst { Value.IsNull: true } || from.IsNull) return new XConst(SqlValue.Null, type);
        if (style == null && !SqlServerTypes.Changes(from, type)) return x is XConst c ? new XConst(c.Value, type) : from == type ? x : new XCall("AS " + type, type, [x], (_, v) => v[0]);
        var name = (orNull ? "TRY " : "") + "CONVERT TO " + type;
        SqlValue Run(SqlValue[] v)
        {
            if (v[0].IsNull) return v[0];
            var how = v.Length < 2 ? -1 : v[1].IsNull ? -2 : (int)Convert.Cast(v[1], SqlType.Integer).Bits;
            if (how == -2) return SqlValue.Null;
            if (!orNull) return SqlServerText.Convert(v[0], from, type, how);
            try { return SqlServerText.Convert(v[0], from, type, how); }
            catch (DnpDbException ex) when (ex.SqlState.StartsWith("22")) { return SqlValue.Null; }
        }
        return Folded(new XCall(name, type, style == null ? [x] : [x, style], (_, v) => Run(v), strict: false));
    }

    // Into a column or argument. Whether it fits there is for whoever takes the value to test.
    private X AssignedTSql(X x, SqlType to)
    {
        var from = x.Type;
        if (from.Kind == to.Kind && !to.IsDateTime || !SqlServerTypes.Implicit(from, to)) return x;
        return To(x, to.IsString ? to with { Code = SqlTypeCode.VarChar, Length = -1 } : to.IsBinary && from.IsBinary ? SqlType.VarBinary : to);
    }

    private X CastTSql(X x, SqlType type, X? style, bool orNull, int position)
    {
        if (!SqlServerTypes.Explicit(x.Type, type) && !(x.Type.Code == SqlTypeCode.Json || type.Code == SqlTypeCode.Json)) throw Err.Make("42846", $"{x.Type} cannot be converted to {type}.", position);
        return x.Type.IsInterval || type.IsInterval || x.Type.Code == SqlTypeCode.Json || type.Code == SqlTypeCode.Json ? new XCast(x, type) : To(x, type, style, orNull);
    }

    // The side with the lower rank becomes what the other is. Constants 0 and 1 become bits, so that an index on a BIT column serves.
    private (X, X) MatchTSql(X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (a.IsNull || b.IsNull || a.IsNumber && b.IsNumber || a.IsString && b.IsString || a.IsBinary && b.IsBinary || a.Code == b.Code) return (l, r);
        if (IsBit(l) && Bit(r) is { } right) return (l, right);
        if (IsBit(r) && Bit(l) is { } left) return (left, r);
        if (SqlServerTypes.Common(a, b) is not { } type) throw Err.Make("42804", $"{a} cannot be compared with {b}.", position);
        return (To(l, type), To(r, type));

        static bool IsBit(X x) => x.Type.Code == SqlTypeCode.Boolean;
        static X? Bit(X x) => x is XConst { Value: { Kind: Kind.Integer, Bits: 0 or 1 } n } ? new XConst(SqlValue.Bool(n.Bits == 1), SqlServerTypes.Bit) : null;
    }

    // ---- Arithmetic

    /// <summary>Null when it is something that only ISO SQL has, such as intervals.</summary>
    public X? ArithmeticTSql(string op, X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (a.IsInterval || b.IsInterval) return null;
        if (op == "+" && (a.IsString || a.IsNull) && (b.IsString || b.IsNull) && !(a.IsNull && b.IsNull)) return Joined(l, r);
        if (op == "+" && a.IsBinary && b.IsBinary) return Arithmetic(BinOp.Concat, l, r, position);
        if (a.IsString && b.IsString) throw Wrong();
        if (SqlServerTypes.IsDateTime(a) || SqlServerTypes.IsDateTime(b))
        {
            if (op is not ("+" or "-")) throw Wrong();
            // Dates count as numbers of days since 1900
            var date = SqlServerTypes.IsDateTime(a) ? a : b;
            if ((a.IsDateTime && !SqlServerTypes.IsDateTime(a)) || (b.IsDateTime && !SqlServerTypes.IsDateTime(b))) throw Wrong();
            var minus = op == "-";
            return Folded(new XCall(op, date, [To(l, SqlServerTypes.DateTime), To(r, SqlServerTypes.DateTime)], (_, v) =>
            {
                long x = v[0].Bits - SqlServerText.Base, y = v[1].Bits - SqlServerText.Base;
                return SqlServerText.Fit(SqlServerText.Base + (minus ? x - y : x + y), 0, date);
            }));
        }
        if (a.IsDateTime && b.IsDateTime && op == "-") return null;
        if (!(a.IsNumber || a.IsNull || a.IsString || a.Code == SqlTypeCode.Boolean || a.IsBinary) || !(b.IsNumber || b.IsNull || b.IsString || b.Code == SqlTypeCode.Boolean || b.IsBinary)) throw Wrong();
        if (a.IsString || a.IsBinary) l = To(l, b.IsNull ? SqlType.Integer : b);
        if (b.IsString || b.IsBinary) r = To(r, a.IsNull ? SqlType.Integer : a);
        if (l.Type.Code == SqlTypeCode.Boolean) l = To(l, SqlType.Integer);
        if (r.Type.Code == SqlTypeCode.Boolean) r = To(r, SqlType.Integer);
        var type = SqlServerTypes.Result(op, l, r);
        if (type.Code is SqlTypeCode.Integer or SqlTypeCode.BigInt or SqlTypeCode.Double or SqlTypeCode.Real && op != "%")
            return new XArith(op switch { "+" => BinOp.Add, "-" => BinOp.Sub, "*" => BinOp.Mul, _ => BinOp.Div }, l, r, type);
        var (limited, scale) = (type.Length >= 0 && type.IsDecimal, Math.Min(type.Scale, SqlType.MaxPrecision));
        return Folded(new XCall(op, type, [l, r], (_, v) =>
        {
            try
            {
                if (type.IsFloat)
                {
                    if (v[1].AsDouble == 0) throw Zero();
                    return SqlValue.Dbl(v[0].AsDouble % v[1].AsDouble);
                }
                decimal x = v[0].AsDecimal, y = v[1].AsDecimal;
                if (op is "/" or "%" && y == 0) throw Zero();
                if (type.IsInteger) return Convert.Cast(SqlValue.Dec(op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => decimal.Truncate(x / y), _ => x % y }), type);
                var n = op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, _ => x % y };
                if (!limited) return SqlValue.Dec(n);
                // What a division leaves is cut off
                if (op == "/") n = decimal.Round(n, scale, MidpointRounding.ToZero);
                return Convert.Cast(SqlValue.Dec(n), type);
            }
            catch (OverflowException) { throw Err.Make("22003", $"The result of {v[0]} {op} {v[1]} is out of range for {type}."); }
        }));

        static DnpDbException Zero() => Err.Make("22012", "Division by zero.");
        DnpDbException Wrong() => Err.Make("42804", $"{op} does not work with {a} and {b}.", position);
    }

    private X Joined(X l, X r)
    {
        var national = l.Type.Variant is Variant.National or Variant.Json || r.Type.Variant is Variant.National or Variant.Json;
        var length = l.Type.Length < 0 || r.Type.Length < 0 ? -1 : l.Type.Length + r.Type.Length;
        return Folded(new XCall("+", new SqlType(SqlTypeCode.VarChar, length) { Variant = national ? Variant.National : Variant.None }, [l, r], (_, v) => SqlValue.Str(v[0].AsString + v[1].AsString)));
    }

    /// <summary>The type of SUM and AVG.</summary>
    private static SqlType Total(string name, SqlType t, int position)
    {
        if (t.IsNull || t.IsInterval) return t;
        if (t.Code == SqlTypeCode.Boolean || !t.IsNumber) throw Err.Make("42804", $"{name} takes a number, not {t}.", position);
        if (t.IsInteger) return t.Code == SqlTypeCode.BigInt ? t : SqlType.Integer;
        if (t.IsFloat) return SqlType.Double;
        if (SqlServerTypes.IsMoney(t)) return SqlServerTypes.Money;
        return t.Length < 0 ? SqlType.Numeric : new SqlType(SqlTypeCode.Numeric, SqlServerTypes.Digits, name == "AVG" ? Math.Max(6, t.Scale) : t.Scale);
    }

    // An average has more digits than its type shows
    private X Shown(string name, XCol x)
    {
        if (_dialect.Firebird && name == "AVG" && FirebirdText.IsExact(x.Type))
        {
            var to = x.Type;
            return new XCall("CUT", to, [x], (_, v) => FirebirdText.Fit(SqlValue.Dec(decimal.Round(v[0].AsDecimal, to.Scale, MidpointRounding.ToZero)), to));
        }
        if (!_dialect.TSql || name != "AVG" || x.Type is not { Code: SqlTypeCode.Numeric, Length: >= 0 }) return x;
        var scale = Math.Min(x.Type.Scale, SqlType.MaxPrecision);
        return new XCall("CUT", x.Type, [x], (_, v) => SqlValue.Dec(Convert.Rescale(decimal.Round(v[0].AsDecimal, scale, MidpointRounding.ToZero), scale)));
    }

    // ---- FROM

    private From OfFunction(FunctionTable f, Scope? outer, Cte_? ctes, List<From> before)
    {
        if (_dialect.Postgres) return OfFunctionPg(f, outer, ctes, before);
        if (_dialect.Duck) return OfFunctionDuck(f, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = [.. before.SelectMany(b => b.Sources)], Merged = [.. before.SelectMany(b => b.Merged)], Place = "FROM" };
        var args = f.Args.Select(a => Bind(a, scope)).ToArray();
        if (_dialect.Oracle && f.Name == "TABLE") return Unnested(f, args[0]);
        if (_dialect.Firebird) return ProcedureFb(new ObjectName(((FunctionExpr)f.Call!).Path?[0], f.Name), [.. args], f.Alias, f.Columns, f.Pos) ?? throw Err.Make("42883", $"Procedure unknown {f.Name}", f.Pos);
        if (f.Json != null)
        {
            var at = NewSlot();
            if (_dialect.Oracle)
            {
                var (path, fails) = (((LiteralExpr)f.Args[1]).Value.AsString, f.JsonFails);
                var value = args[0].Type.Code == SqlTypeCode.Json ? args[0] : ToText(args[0]);
                return new From(new LeafRel(at, null, new Generator(at, f.Name, [value], (c, v) => OracleJson.Rows(c, v[0], path, f.Json, fails))), [new Source(f.Alias ?? f.Name, null, at, Rename(OracleJson.Columns(f.Json), f.Columns, f.Alias ?? f.Name))], []);
            }
            return new From(new LeafRel(at, null, new Generator(at, f.Name, [MySqlJson.Given(this, args[0])], (c, v) => MySqlJson.Rows(c, v[0], ((LiteralExpr)f.Args[1]).Value.AsString, f.Json))), [new Source(f.Alias, null, at, MySqlJson.Columns(f.Json))], []);
        }
        var (cols, rows) = SqlServerRows.Of(this, f, args);
        var slot = NewSlot();
        var op = new Generator(slot, f.Name, args, (_, v) => _dialect.MarksStrings ? rows(v).Select(_dialect.Own) : rows(v));
        return new From(new LeafRel(slot, null, op), [new Source(f.Alias ?? f.Name, null, slot, Rename(cols, f.Columns, f.Alias ?? f.Name))], []);
    }

    // PIVOT groups by all columns that it does not mention, and gives each value a column of its own
    private From Pivoted(PivotTable p, Scope? outer, Cte_? ctes, List<From> before)
    {
        var from = BindFrom(p.Source, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "PIVOT", Group = new Grouping { KeySlot = NewSlot(), Slot = NewSlot(), Below = true } };
        if (Bind(p.For, scope) is not XCol by) throw Err.Make("42601", "PIVOT ... FOR takes a column.", p.Pos);
        var one = p.Call.Star ? null : Bind(p.Call.Args[0], scope) as XCol ?? throw Err.Make("42601", "PIVOT takes an aggregate function of a column.", p.Pos);
        var (keys, cols) = (new List<X>(), new List<Col>());
        foreach (var s in from.Sources)
            for (var i = 0; i < s.Cols.Length; i++)
            {
                if (s.Slot == by.Slot && i == by.Ordinal || one != null && s.Slot == one.Slot && i == one.Ordinal) continue;
                keys.Add(s.Column(i));
                cols.Add(s.Cols[i] with { Origin = null });
            }
        var calls = new List<AggCall>();
        var (keySlot, slot) = (scope.Group.KeySlot, scope.Group.Slot);
        var items = keys.Select((k, i) => (X)new XCol(keySlot, i, k.Type, cols[i].Name)).ToList();
        foreach (var value in p.Values)
        {
            if (cols.Exists(c => Same(c.Name, value))) throw Err.Make("42701", $"The column {value} of PIVOT is there already.", p.Pos);
            var call = Aggregate(p.Call, scope);
            var test = Compare(BinOp.Eq, by, Marked(new XConst(SqlValue.Str(value), SqlServerTypes.NVarChar)), p.Pos);
            calls.Add(new AggCall(call.Name, call.Args, call.Type) { Distinct = call.Distinct, Order = call.Order, Filter = test });
            items.Add(Shown(p.Call.Name, new XCol(slot, calls.Count, call.Type, value)));
            cols.Add(new Col(value, call.Type));
        }
        var op = new Aggregate(Plan(from.Rel, [], outer?.Slots ?? SlotSet.Empty), [.. keys], [[.. keys.Select(_ => true)]], [.. calls], keySlot, slot);
        var result = NewSlot();
        return new From(new LeafRel(result, null, new Project(op, [.. items], result)), [new Source(p.Alias, null, result, [.. cols])], []);
    }

    // UNPIVOT gives each column a row of its own, unless it is NULL
    private From Unpivoted(UnpivotTable u, Scope? outer, Cte_? ctes, List<From> before)
    {
        var from = BindFrom(u.Source, outer, ctes, before);
        var scope = new Scope(outer, ctes) { Sources = from.Sources, Merged = from.Merged, Place = "UNPIVOT" };
        var values = u.Columns.ConvertAll(c => (XCol)Bind(new ColumnExpr([c]) { Pos = u.Pos }, scope));
        var type = values[0].Type;
        if (values.Find(v => v.Type.Code != type.Code) is { } other) throw Err.Make("42804", $"The columns of UNPIVOT must have the same type, not {type} and {other.Type}.", u.Pos);
        var (rest, cols) = (new List<X>(), new List<Col>());
        foreach (var s in from.Sources)
            for (var i = 0; i < s.Cols.Length; i++)
            {
                if (values.Exists(v => v.Slot == s.Slot && v.Ordinal == i)) continue;
                rest.Add(s.Column(i));
                cols.Add(s.Cols[i] with { Origin = null });
            }
        cols.Add(new Col(u.Value, type));
        cols.Add(new Col(u.For, new SqlType(SqlTypeCode.VarChar, 128) { Variant = Variant.National }));
        var slot = NewSlot();
        var op = new Unpivot(Plan(from.Rel, [], outer?.Slots ?? SlotSet.Empty), [.. rest], [.. values], [.. values.Select(v => _dialect.String(v.Name))], slot);
        return new From(new LeafRel(slot, null, op), [new Source(u.Alias, null, slot, [.. cols])], []);
    }

    // FOR JSON and FOR XML turn all rows into one text
    private Bound_ ForText(Bound_ b, Query q)
    {
        var f = q.For!;
        if (f is { Kind: "JSON", Row: "AUTO" } && q.Body is not SelectBody { From: [not JoinTable] }) throw Err.Unsupported("FOR JSON AUTO with several tables, or none");
        if (f.Kind == "JSON" && Array.Exists(b.Cols, c => c.Name.Length == 0)) throw Err.Make("42601", "FOR JSON needs a name for every column.");
        var slot = NewSlot();
        var type = f.Kind == "JSON" ? SqlServerTypes.Json : SqlServerTypes.NVarChar;
        Func<List<SqlValue[]>, string> write = f.Kind == "JSON" ? rows => SqlServerRows.Json(f, b.Cols, rows) : rows => SqlServerRows.Xml(f, b.Cols, rows);
        return new Bound_(new RowsAsText(b.Op, b.Slot, slot, rows => _dialect.String(write(rows))), slot, [new Col("", type)]);
    }

    // ---- Changes

    // While the query of a view or WITH that is to be changed is bound: it also has to give the row id of its table
    private bool _identify;
    private TableRef? _targetRef;
    private Source? _target;
    private const string RowId = "$ROWID";

    /// <summary>Adds the row id to a query, which must read one table row by row.</summary>
    private Col[] Identified(SelectBody s, bool grouped, Scope scope, List<X> items, Col[] cols)
    {
        if (!grouped && !s.Distinct && scope.Sources is [{ Table: null, Cols: [.., { Name: RowId } id] } view])
        {
            items.Add(view.Column(view.Cols.Length - 1));
            return [.. cols, id];
        }
        if (grouped || s.Distinct || (_dialect.Oracle ? Preserved(scope, items, cols) : scope.Sources.FindAll(x => x.Table != null) is [var only] ? only : null) is not { } source) throw Err.Make("42809", "Only a query that reads one table, without DISTINCT or GROUP BY, can be changed.") is var no && _dialect.Oracle ? no.As(1732) : no;
        items.Add(new XCol(source.Slot, source.Table!.Columns.Length, SqlType.BigInt, RowId));
        return [.. cols, new Col(RowId, SqlType.BigInt) { Hidden = _dialect.Postgres, Origin = (source.Table.Schema, source.Table.Name, RowId) }];
    }

    private Bound_ Identified(Func<Bound_> bind)
    {
        _identify = true;
        var b = bind();
        if (!_identify) return b;
        _identify = false;
        throw Err.Make("42809", "Only a query that reads one table can be changed.") is var no && _dialect.Oracle ? no.As(1732) : no;
    }

    /// <summary>The table that a change names: by its alias or name in FROM, or else on its own. It can also be a view or a query of WITH.</summary>
    private From BindTarget(TableRef t, Cte_? ctes, List<(Cte Query, Cte_? Before)> with)
    {
        Source source;
        From from;
        if (t is DerivedTable d)
        {
            var b = Identified(() => Query(d.Query, null, ctes));
            source = new Source(d.Alias, null, b.Slot, Named(b.Cols, d.Columns));
            from = new From(new LeafRel(b.Slot, null, b.Op), [source], []);
        }
        else
        {
            var n = (NamedTable)t;
            var alias = n.Alias ?? n.Name.Name;
            if (n.Name.Schema == null && with.FindLast(w => Same(w.Query.Name, n.Name.Name)) is { Query: { } cte } known)
            {
                var b = Identified(() => Query(cte.Query, null, known.Before));
                source = new Source(alias, null, b.Slot, Named(b.Cols, cte.Columns));
                from = new From(new LeafRel(b.Slot, null, b.Op), [source], []);
            }
            else if (Find<TableDef>(n.Name) == null && Find<ViewDef>(n.Name) is { } v)
            {
                var binder = new Binder(root, v.Schema, [], false) { _slots = _slots, _caches = _caches };
                var b = binder.Identified(() => binder.Inline(this, v.Query(_dialect)));
                source = new Source(alias, n.Alias == null ? v.Schema : null, b.Slot, Named(b.Cols, v.Columns));
                from = new From(new LeafRel(b.Slot, null, b.Op), [source], []);
            }
            else
            {
                Table(n.Name, n.Pos);
                from = this.Named(n, null, null);
                source = from.Sources[0];
            }
        }
        _target = source;
        return from;

        Col[] Named(Col[] cols, IReadOnlyList<string>? names) => names == null ? cols : [.. Rename(cols[..^1], names, "The query"), cols[^1]];
    }

    private static bool Refers(ObjectName name, NamedTable t, Dialect dialect) =>
        dialect.Same(t.Name.Name, name.Name) && (name.Schema == null || t.Name.Schema == null || dialect.Same(name.Schema, t.Name.Schema));

    private static IEnumerable<TableRef> Leaves(TableRef t) => t switch
    {
        JoinTable j => Leaves(j.L).Concat(Leaves(j.R)),
        PivotTable or UnpivotTable or FunctionTable => [],
        _ => [t]
    };

    private (ChangePlan, TableDef) ChangeTSql(ChangeStatement s, Cte_? ctes)
    {
        var with = new List<(Cte, Cte_?)>();
        foreach (var w in s.With ?? [])
        {
            with.Add((w, ctes));
            ctes = With(w, true, null, ctes);
        }
        switch (s)
        {
            case InsertStatement i: return Insert(i, ctes);
            case MergeStatement m: return Merge(m, ctes);
        }
        var (name, alias, where) = s is UpdateStatement u ? (u.Table, u.Alias, u.Where) : ((DeleteStatement)s).Table is var n ? (n, ((DeleteStatement)s).Alias, ((DeleteStatement)s).Where) : default;
        var from = s.From ?? [];
        var leaves = from.SelectMany(Leaves).ToList();
        _targetRef = leaves.Find(t => name.Schema == null && Same(t switch { NamedTable x => x.Alias, DerivedTable x => x.Alias, _ => null }, name.Name))
            ?? leaves.Find(t => t is NamedTable { Alias: null } x && Refers(name, x, _dialect)) ?? leaves.Find(t => t is NamedTable x && Refers(name, x, _dialect));
        if (_targetRef == null)
        {
            _targetRef = new NamedTable(name, alias, null) { Pos = s.Pos };
            from = [_targetRef, .. from];
        }
        _with = with;
        var bound = new List<From>();
        foreach (var t in from) bound.Add(BindFrom(t, null, ctes, bound));
        _targetRef = null;
        var target = _target!;
        var scope = new Scope(null, ctes) { Sources = [.. bound.SelectMany(f => f.Sources)], Merged = [.. bound.SelectMany(f => f.Merged)], Place = "WHERE" };
        CheckNames(scope.Sources);
        var conditions = new List<X>();
        if (where != null) Split(Condition(where, scope, "WHERE"), conditions);
        var op = Plan(bound.Select(f => f.Rel).Aggregate((a, b) => new JoinRel(JoinKind.Inner, a, b, [])), conditions, SlotSet.Empty);
        if (s.Top is { } top) op = new LimitOp(op, Top(top, ctes));
        var origin = target.Cols[^1].Origin!.Value;
        var table = target.Table ?? Table(new ObjectName(origin.Schema, origin.Table), s.Pos);
        scope.Place = "SET";
        var set = s is UpdateStatement update ? Assignments(table, update.Set, scope, target) : null;
        var output = Output(s, table, scope);
        return (new RowsPlan(table, op, target.Slot, target.Table == null, set) { Output = output }, table);
    }

    private List<(Cte Query, Cte_? Before)> _with = [];

    private Limit Top(TopClause top, Cte_? ctes) => Limits(new Query(new ValuesBody([])) { Fetch = top.Count, FetchPercent = top.Percent }, null, ctes)!;

    /// <summary>The column of the table behind a column that is set.</summary>
    private int Behind(TableDef t, Source target, string name, int position)
    {
        if (target.Table != null) return ColumnOf(t, name, position);
        var column = Array.Find(target.Cols, c => Same(c.Name, name) && c.Name != RowId) ?? throw Err.Make("42703", $"{target.Alias} has no column {name}.", position);
        return column.Origin is { } o ? ColumnOf(t, o.Column, position) : throw Err.Make("42808", $"Column {name} is computed, and cannot be set.", position);
    }

    private OutputPlan? Output(ChangeStatement s, TableDef t, Scope? others)
    {
        if (s.Output == null && s.OutputInto == null) return null;
        int inserted = NewSlot(), deleted = NewSlot(), action = NewSlot();
        var sources = new List<Source>();
        if (s is not DeleteStatement) sources.Add(new Source("inserted", null, inserted, ColsOf(t)));
        if (s is not InsertStatement) sources.Add(new Source("deleted", null, deleted, ColsOf(t)));
        if (s is MergeStatement) sources.Add(new Source(null, null, action, [new Col("$action", new SqlType(SqlTypeCode.VarChar, 10) { Variant = Variant.National }, false)]));
        if (others != null) sources.AddRange(others.Sources);
        var scope = new Scope(null, others?.Ctes) { Sources = sources, Place = "OUTPUT" };
        X[]? shown = null, kept = null;
        Col[] cols = [];
        if (s.Output is { } o)
        {
            var (items, names) = Items(o.Items, scope);
            (shown, cols) = ([.. items], [.. names.Select(c => c with { Origin = null, Nullable = true })]);
        }
        TableDef? table = null;
        int[] columns = [];
        if (s.OutputInto is { } into)
        {
            table = Table(into.Into!, s.Pos);
            columns = Targets(table, into.Columns, s.Pos);
            if (into.Columns == null) columns = Array.FindAll(columns, i => !IsAutomatic(table.Columns[i]));
            var (items, _) = Items(into.Items, scope);
            if (items.Count != columns.Length) throw Err.Make("42601", $"OUTPUT INTO has {columns.Length} column(s) and {items.Count} value(s).", s.Pos);
            kept = [.. items.Select((x, i) => Assignable(x, table.Columns[columns[i]], s.Pos))];
        }
        return new OutputPlan(inserted, deleted, action, shown, cols, kept, table, columns);
    }

    /// <summary>Whether a column fills itself, so that INSERT without column names leaves it out.</summary>
    private static bool IsAutomatic(ColumnDef c) => c.Identity != null || c.Generated != null;

    /// <summary>What a change with OUTPUT shows, as a query.</summary>
    public Bound_ Shown(ChangePlan change)
    {
        var slot = NewSlot();
        return new Bound_(new OutputScan(slot, change), slot, change.Output!.Cols);
    }
}
