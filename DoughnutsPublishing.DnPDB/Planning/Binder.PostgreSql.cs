namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How PostgreSQL gives types to values, and what its operators do.</summary>
internal sealed partial class Binder
{
    private static readonly HashSet<string> PgAggregates =
    [
        "COUNT", "SUM", "AVG", "MIN", "MAX", "EVERY", "BOOL_AND", "BOOL_OR", "ANY_VALUE", "STDDEV", "STDDEV_POP", "STDDEV_SAMP", "VARIANCE", "VAR_POP", "VAR_SAMP", "COVAR_POP", "COVAR_SAMP", "CORR",
        "STRING_AGG", "ARRAY_AGG", "JSON_AGG", "JSONB_AGG", "JSON_OBJECT_AGG", "JSONB_OBJECT_AGG", "PERCENTILE_CONT", "PERCENTILE_DISC", "MODE", "BIT_AND", "BIT_OR", "BIT_XOR", "JSON_ARRAYAGG", "JSON_OBJECTAGG"
    ];

    private bool _keepsUnknown;

    private bool IsAggregate(string name) => _dialect.Duck ? DuckAggregates.Contains(name) : _dialect.Postgres ? PgAggregates.Contains(name) : _dialect.MySql ? MyAggregates.Contains(name) : _dialect.Oracle ? OraAggregates.Contains(name) : _dialect.Firebird ? FbAggregates.Contains(name) : AggregateNames.Contains(name);

    // What nobody gave a type is text in the end
    private static Bound_ Settled(Bound_ b) => Array.Exists(b.Cols, c => PostgreSqlText.IsUnknown(c.Type)) ? b with { Cols = Array.ConvertAll(b.Cols, c => PostgreSqlText.IsUnknown(c.Type) ? c with { Type = SqlType.Clob } : c) } : b;

    private static DnpDbException NoOperator(string op, SqlType a, SqlType b, int position) =>
        Err.Make("42883", $"There is no operator {PostgreSqlText.NameOf(a)} {op} {PostgreSqlText.NameOf(b)}. Add a cast.", position);

    // ---- Conversions

    private static SqlType Open(SqlType t) => t.IsString && t.Code != SqlTypeCode.Char ? t with { Length = -1 } : t.Code == SqlTypeCode.Char ? SqlType.Clob : t.IsDecimal && t.Variant == Variant.None ? SqlType.Numeric : t.IsDateTime ? t with { Scale = 6 } : t.Code == SqlTypeCode.Interval ? SqlType.Interval : t;

    private static bool NeedsZone(SqlType from, SqlType to) => from.Code != to.Code && (from.Code == SqlTypeCode.TimestampTz || to.Code == SqlTypeCode.TimestampTz)
        || from.Element is { } a && NeedsZone(a, to.Element ?? to) || to.Element is { } b && NeedsZone(from.Element ?? from, b);

    // Those depend on when they are read
    private static bool IsRelative(in SqlValue v, SqlType to) => v.Kind == Kind.String && (to.Element ?? to).IsDateTime && v.AsString.AsSpan().Trim() is var s
        && (s.Contains("now", StringComparison.OrdinalIgnoreCase) || s.Contains("tod", StringComparison.OrdinalIgnoreCase) || s.Contains("tomorrow", StringComparison.OrdinalIgnoreCase) || s.Contains("yesterday", StringComparison.OrdinalIgnoreCase));

    /// <summary>Gives an expression a type, where that is allowed. A string that is assigned must fit, unless only blanks are too many.</summary>
    public X ToPg(X x, SqlType to, bool assigned = false)
    {
        var from = x.Type;
        if (to.Wanted != null || to.Element?.Wanted != null) to = Known(to);
        if (from == to || to.IsNull) return x;
        if (from.IsNull || x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, to);
        if (PostgreSqlText.IsUnknown(to)) return x;
        if (to.Code == SqlTypeCode.Enum && to.Enum == null) return Registered(x, to);
        if (from.IsString && to.IsString && from.Code != SqlTypeCode.Char && to.Code != SqlTypeCode.Char && to.Variant is Variant.None && (to.Length < 0 || from.Length >= 0 && from.Length <= to.Length))
            return x switch { XConst k => new XConst(k.Value, to), XCol c => new XCol(c.Slot, c.Ordinal, to, c.Name), _ => new XUnary("::" + PostgreSqlText.NameOf(to), to, x, v => v) };
        if (assigned && x is XConst { Value: var given } && Checks(to)) Fits(given, to);
        if (x is XConst { Value: var value } && !IsRelative(value, to))
        {
            var known = PostgreSqlText.Cast(value, from, to, TimeZoneInfo.Utc);
            if (!NeedsZone(from.IsString ? SqlType.Clob : from, to)) return Marked(new XConst(known, to));
        }
        var check = assigned && Checks(to);
        return Marked(new XCall("::" + PostgreSqlText.NameOf(to), to, [x], (c, v) =>
        {
            if (check) Fits(v[0], to);
            return PostgreSqlText.Cast(v[0], from, to, c.Zone);
        }));

        static bool Checks(SqlType t) => (t.Element ?? t) is { IsString: true, Length: >= 0 };
        static void Fits(in SqlValue v, SqlType t)
        {
            if (v.Kind == Kind.Array) { foreach (var i in v.AsArray) if (!i.IsNull) Fits(i, t.Element!); return; }
            if (v.Kind == Kind.String && t.Element is { } e) { foreach (var i in PostgreSqlText.Read(v.AsString, SqlType.ArrayOf(SqlType.Clob), null).AsArray) if (!i.IsNull) Fits(i, e); return; }
            if (v.Kind == Kind.String && v.AsString.Length > t.Length && v.AsString.AsSpan(t.Length).TrimEnd(' ').Length > 0) throw Err.Make("22001", $"The value is too long for type {PostgreSqlText.NameOf(t)}.");
        }
    }

    /// <summary>Into a column or variable; without a name, null is given back for what does not go.</summary>
    public X? AssignedPg(X x, SqlType to) => PostgreSqlText.Conversion(x.Type, to) <= 1 ? ToPg(x, to, true) : null;

    private X CastPg(X x, SqlType to, int position)
    {
        to = Known(to);
        var domain = to.Domain;
        if (domain != null) to = to with { Domain = null };
        if (PostgreSqlText.Conversion(x.Type, to) == 3) throw Err.Make("42846", $"{PostgreSqlText.NameOf(x.Type)} cannot be converted to {PostgreSqlText.NameOf(to)}.", position);
        x = ToPg(x, to);
        if (domain == null) return x;
        var rules = DomainRules.Of(domain, root);
        return new XCall("::" + domain, to, [x], (c, v) => { rules.Check(c, v[0]); return v[0]; }, strict: false);
    }

    // CHAR(n) has its blanks only in tables and comparisons
    public X Trimmed(X x) => x.Type.Code == SqlTypeCode.Char ? ToPg(x, SqlType.Clob) : x;
    public X Settled(X x) => PostgreSqlText.IsUnknown(x.Type) ? ToPg(x, SqlType.Clob) : x;

    // ---- Comparisons

    private (X, X) MatchPg(X l, X r, int position, string op = "=")
    {
        if (l.Type.IsNull && !r.Type.IsNull) return (new XConst(SqlValue.Null, r.Type), r);
        if (r.Type.IsNull) return (l, l.Type.IsNull ? r : new XConst(SqlValue.Null, l.Type));
        if (PostgreSqlText.IsUnknown(l.Type)) l = ToPg(l, PostgreSqlText.IsUnknown(r.Type) ? SqlType.Clob : Open(r.Type));
        if (PostgreSqlText.IsUnknown(r.Type)) r = ToPg(r, Open(l.Type));
        SqlType a = l.Type, b = r.Type;
        if (a.Variant == Variant.Row && b.Variant == Variant.Row) return a.Fields?.Length == b.Fields?.Length ? (l, r) : throw Err.Make("42804", "The rows have different numbers of columns.", position);
        if (a.IsNumber && b.IsNumber) return a.Variant == Variant.Money == (b.Variant == Variant.Money) ? (l, r) : throw No();
        if (a.IsString && b.IsString)
        {
            if (l is XMarked { Exact: true } != r is XMarked { Exact: true }) (l, r) = (Exactly(l), Exactly(r));
            if (a.Code != SqlTypeCode.Char && b.Code != SqlTypeCode.Char) return (l, r);
            var n = Math.Max(a.Code == SqlTypeCode.Char ? a.Length : 0, b.Code == SqlTypeCode.Char ? b.Length : 0);
            return (Padded(l, n), Padded(r, n));
        }
        if (a.Code == SqlTypeCode.Json && (a.Variant != Variant.Jsonb || b.Variant != Variant.Jsonb)) throw No();
        if (a == b) return (l, r);
        var together = a.IsDateTime && b.IsDateTime || PostgreSqlText.IsInterval(a) && PostgreSqlText.IsInterval(b) || a.Code == b.Code || a.Code == SqlTypeCode.Enum && a.Enum == null && b.IsInteger || b.Code == SqlTypeCode.Enum && b.Enum == null && a.IsInteger;
        if (!together || PostgreSqlText.Common(a, b) is not { } type) throw No();
        return (ToPg(l, type), ToPg(r, type));

        DnpDbException No() => NoOperator(op, a, b, position);

        X Padded(X x, int length)
        {
            if (x.Type.Code == SqlTypeCode.Char && x.Type.Length == length) return x;
            var exact = x is XMarked { Exact: true };
            X p = x is XConst { Value.Kind: Kind.String } c ? new XConst(SqlValue.Str(c.Value.AsString.TrimEnd(' ').PadRight(length)), x.Type)
                : new XCall("PAD", x.Type, [x], (_, v) => SqlValue.Str(v[0].AsString.TrimEnd(' ').PadRight(length)));
            return exact ? Exactly(p) : Marked(p);
        }
    }

    // = ANY (array)
    private X AnyArray(AnyArrayExpr e, Scope scope)
    {
        X x = Bind(e.E, scope), array = Bind(e.Array, scope);
        if (PostgreSqlText.IsUnknown(array.Type) || array.Type.IsNull) array = ToPg(array, SqlType.ArrayOf(PostgreSqlText.IsUnknown(x.Type) || x.Type.IsNull ? SqlType.Clob : Open(x.Type)));
        if (e.One && array.Type.Code != SqlTypeCode.Array) array = new XCall("ARRAY", SqlType.ArrayOf(array.Type), [array], (_, v) => SqlValue.Array([v[0]]), strict: false);
        if (array.Type.Element is not { } element) throw Err.Make("42809", $"ANY and ALL take an array or a query, not {PostgreSqlText.NameOf(array.Type)}.", e.Pos);
        // The test runs for each element, which stands in a slot of its own
        var slot = NewSlot();
        X item = new XCol(slot, 0, element, "element");
        X test;
        if (Array.Exists(Compares, c => c.Symbol == e.Op))
        {
            var op = Array.Find(Compares, c => c.Symbol == e.Op).Op;
            var (l, r) = MatchPg(x, item, e.Pos, e.Op);
            // An index can serve a list of values
            if (op == BinOp.Eq && !e.All && ReferenceEquals(l, x) && ReferenceEquals(r, item) && array is XConst { Value: { Kind: Kind.Array } list } && list.AsArray is { Length: > 0 } items)
                return new XInList(l, Array.ConvertAll(items, i => (X)new XConst(i.Marked(_dialect.Strings), element)), NewCache());
            test = new XCmp(op, l, r);
        }
        else
        {
            var f = new FunctionExpr(e.Op, [new BoundExpr(x), new BoundExpr(item)]) { Pos = e.Pos };
            test = BindCore(f, scope);
            if (e.Not) test = XUnary.Not(test);
            if (test.Type.Code != SqlTypeCode.Boolean) throw Err.Make("42809", $"{e.Op} ANY needs an operator that gives a boolean.", e.Pos);
        }
        return new XAnyElement(array, test, slot, e.All);
    }

    private static readonly (string Symbol, BinOp Op)[] Compares = [("=", BinOp.Eq), ("<>", BinOp.Ne), ("<", BinOp.Lt), ("<=", BinOp.Le), (">", BinOp.Gt), (">=", BinOp.Ge)];

    // ---- Operators

    private X ArithmeticPg(BinOp op, X l, X r, int position)
    {
        if (op == BinOp.Concat) return Marked(ConcatPg(l, r, position));
        var symbol = XArith.Symbol(op);
        (l, r) = (Trimmed(l), Trimmed(r));
        SqlType a = l.Type, b = r.Type;
        bool nothingA = a.IsNull || PostgreSqlText.IsUnknown(a), nothingB = b.IsNull || PostgreSqlText.IsUnknown(b);
        if (nothingA && nothingB) throw Err.Make("42725", $"The operator {symbol} needs a type on one side at least. Add a cast.", position);
        if (nothingA) { l = ToPg(l, Partner(b, true)); a = l.Type; }
        else if (nothingB) { r = ToPg(r, Partner(a, false)); b = r.Type; }
        if (a.IsNumber && b.IsNumber) return Numbers();
        if (a.IsInterval) (l, a) = (ToPg(l, SqlType.Interval), SqlType.Interval);
        if (b.IsInterval) (r, b) = (ToPg(r, SqlType.Interval), SqlType.Interval);
        bool interval = a.Code == SqlTypeCode.Interval, by = b.Code == SqlTypeCode.Interval;
        var sign = op == BinOp.Sub ? -1 : 1;
        if (op is BinOp.Add or BinOp.Sub)
        {
            if (interval && by) return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Add(v[0], v[1], sign, null));
            if (interval && op == BinOp.Add && b.IsDateTime) { (l, r, a, b) = (r, l, b, a); by = true; }
            if (a.IsDateTime && by) return Call(a.Code == SqlTypeCode.Date ? SqlType.Timestamp : a with { Scale = 6 }, (c, v) => PostgreSqlDates.Add(v[0], v[1], sign, c.Zone));
            if (a.Code == SqlTypeCode.Date && b.Code is SqlTypeCode.Integer or SqlTypeCode.SmallInt && a.Code == SqlTypeCode.Date) return Call(SqlType.Date, (_, v) => Day(v[0].Bits + sign * v[1].Bits));
            if (op == BinOp.Add && b.Code == SqlTypeCode.Date && a.Code is SqlTypeCode.Integer or SqlTypeCode.SmallInt && b.Code == SqlTypeCode.Date && op == BinOp.Add) return Call(SqlType.Date, (_, v) => Day(v[0].Bits + v[1].Bits));
            if (op == BinOp.Add && a.Code == SqlTypeCode.Date && b.Code == SqlTypeCode.Time) return Call(SqlType.Timestamp, (_, v) => SqlValue.Timestamp(v[0].Bits * TimeSpan.TicksPerDay + v[1].Bits));
            if (op == BinOp.Add && a.Code == SqlTypeCode.Time && b.Code == SqlTypeCode.Date) return Call(SqlType.Timestamp, (_, v) => SqlValue.Timestamp(v[1].Bits * TimeSpan.TicksPerDay + v[0].Bits));
            if (op == BinOp.Sub && a.Code == SqlTypeCode.Date && b.Code == SqlTypeCode.Date) return Call(SqlType.Integer, (_, v) => SqlValue.Int(v[0].Bits - v[1].Bits));
            if (op == BinOp.Sub && a.Code == SqlTypeCode.Time && b.Code == SqlTypeCode.Time) return Call(SqlType.Interval, (_, v) => SqlValue.Interval(0, 0, v[0].Bits - v[1].Bits));
            if (op == BinOp.Sub && a.IsDateTime && b.IsDateTime && a.Code != SqlTypeCode.Time && b.Code != SqlTypeCode.Time)
            {
                var type = PostgreSqlText.Common(a, b)!;
                (l, r) = (ToPg(l, type), ToPg(r, type));
                return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Between(v[0].Bits, v[1].Bits));
            }
        }
        if (op == BinOp.Mul && interval && b.IsNumber) return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Multiply(v[0], v[1].AsDouble));
        if (op == BinOp.Mul && by && a.IsNumber) return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Multiply(v[1], v[0].AsDouble));
        if (op == BinOp.Div && interval && b.IsNumber) return Call(SqlType.Interval, (_, v) => v[1].AsDouble == 0 ? throw Err.Make("22012", "Division by zero.") : PostgreSqlDates.Multiply(v[0], 1 / v[1].AsDouble));
        if (op == BinOp.Sub && a.Variant == Variant.Jsonb) return FunctionPg(new FunctionExpr("-", []) { Pos = position }, [l, r]);
        throw NoOperator(symbol, a, b, position);

        XCall Call(SqlType type, Func<Ctx, SqlValue[], SqlValue> f) => new(symbol, type, [l, r], f);
        static SqlValue Day(long n) => n >= 0 && n <= DateOnly.MaxValue.DayNumber ? SqlValue.Date(DateOnly.FromDayNumber((int)n)) : throw Err.Make("22008", "The date is out of range.");

        // The type that a literal takes next to one of a known type
        SqlType Partner(SqlType t, bool left) =>
            t.IsDateTime && t.Code != SqlTypeCode.Date && op == BinOp.Add ? SqlType.Interval
            : t.Code == SqlTypeCode.Date && op == BinOp.Add ? SqlType.Integer
            : t.Code == SqlTypeCode.Interval && op is BinOp.Mul or BinOp.Div && t.Code == SqlTypeCode.Interval ? SqlType.Double
            : t.Code == SqlTypeCode.Interval && op == BinOp.Sub && left ? SqlType.Interval
            : t.Variant == Variant.Jsonb ? SqlType.Clob : Open(t);

        X Numbers()
        {
            if (a.Variant == Variant.Money || b.Variant == Variant.Money)
            {
                if (a.Variant == b.Variant && op == BinOp.Div) return Call(SqlType.Double, (_, v) => v[1].AsDecimal == 0 ? throw Err.Make("22012", "Division by zero.") : SqlValue.Dbl(v[0].AsDouble / v[1].AsDouble));
                if (op is BinOp.Add or BinOp.Sub ? a.Variant != b.Variant : a.Variant == b.Variant || op == BinOp.Div && b.Variant == Variant.Money) throw NoOperator(symbol, a, b, position);
                var money = a.Variant == Variant.Money ? a : b;
                return Call(money, (_, v) => SqlValue.Dec(Convert.Rescale(PostgreSqlMath.Calculate(op, v[0], v[1]).AsDecimal, 2)));
            }
            if (a.IsFloat || b.IsFloat)
            {
                var single = a.Code == SqlTypeCode.Real && b.Code == SqlTypeCode.Real;
                return Call(single ? SqlType.Real : SqlType.Double, (_, v) =>
                {
                    double x = v[0].AsDouble, y = v[1].AsDouble;
                    if (op == BinOp.Div && y == 0) throw Err.Make("22012", "Division by zero.");
                    var d = op switch { BinOp.Add => x + y, BinOp.Sub => x - y, BinOp.Mul => x * y, _ => x / y };
                    if (single) d = (float)d;
                    return double.IsInfinity(d) && !double.IsInfinity(x) && !double.IsInfinity(y) ? throw Err.Make("22003", "The value is out of range: overflow.") : SqlValue.Dbl(d);
                });
            }
            if (a.IsDecimal || b.IsDecimal) return Call(SqlType.Numeric, (_, v) => PostgreSqlMath.Calculate(op, v[0], v[1]));
            if (a.Code == SqlTypeCode.BigInt || b.Code == SqlTypeCode.BigInt) return new XArith(op, l, r, SqlType.BigInt);
            if (a.Code == SqlTypeCode.Integer || b.Code == SqlTypeCode.Integer) return new XArith(op, l, r, SqlType.Integer);
            return Call(SqlType.SmallInt, (_, v) =>
            {
                if (op == BinOp.Div && v[1].Bits == 0) throw Err.Make("22012", "Division by zero.");
                var n = op switch { BinOp.Add => v[0].Bits + v[1].Bits, BinOp.Sub => v[0].Bits - v[1].Bits, BinOp.Mul => v[0].Bits * v[1].Bits, _ => v[0].Bits / v[1].Bits };
                return n == (short)n ? SqlValue.Int(n) : throw Err.Make("22003", "The result is out of range for smallint.");
            });
        }
    }

    private X ConcatPg(X l, X r, int position)
    {
        (l, r) = (Trimmed(l), Trimmed(r));
        SqlType a = l.Type, b = r.Type;
        if (a.Code == SqlTypeCode.Array || b.Code == SqlTypeCode.Array)
        {
            var known = a.Code == SqlTypeCode.Array ? a : b;
            if (PostgreSqlText.IsUnknown(a) || a.IsNull) (l, a) = (ToPg(l, known), known);
            if (PostgreSqlText.IsUnknown(b) || b.IsNull) (r, b) = (ToPg(r, known), known);
            SqlType one = a.Element ?? a, other = b.Element ?? b;
            if (PostgreSqlText.Common(one, other) is not { } element || PostgreSqlText.Conversion(one, element) > 0 || PostgreSqlText.Conversion(other, element) > 0) throw NoOperator("||", a, b, position);
            var (whole, end) = (a.Code == SqlTypeCode.Array, b.Code == SqlTypeCode.Array);
            var type = SqlType.ArrayOf(element);
            return new XCall("||", type, [ToPg(l, whole ? type : element), ToPg(r, end ? type : element)], (_, v) =>
            {
                if (whole && end && (v[0].IsNull || v[1].IsNull)) return v[0].IsNull ? v[1] : v[0];
                return SqlValue.Array([.. whole ? v[0].IsNull ? [] : v[0].AsArray : [v[0]], .. end ? v[1].IsNull ? [] : v[1].AsArray : [v[1]]]);
            }, strict: false);
        }
        if (a.Variant == Variant.Jsonb || b.Variant == Variant.Jsonb)
        {
            if (a.Variant != Variant.Jsonb && PostgreSqlText.IsUnknown(a)) l = ToPg(l, SqlType.Jsonb);
            if (b.Variant != Variant.Jsonb && PostgreSqlText.IsUnknown(b)) r = ToPg(r, SqlType.Jsonb);
            if (l.Type.Variant == r.Type.Variant) return new XCall("||", SqlType.Jsonb, [l, r], (_, v) => PostgreSqlJson.Join(v[0], v[1]));
        }
        if (a.IsBinary && (b.IsBinary || PostgreSqlText.IsUnknown(b)) || b.IsBinary && PostgreSqlText.IsUnknown(a))
            return new XCall("||", SqlType.VarBinary, [ToPg(l, SqlType.VarBinary), ToPg(r, SqlType.VarBinary)], (_, v) => SqlValue.Bytes([.. v[0].AsBytes, .. v[1].AsBytes]));
        if (!a.IsString && !b.IsString && !(a.IsNull && b.IsNull)) throw NoOperator("||", a, b, position);
        return new XCall("||", SqlType.Clob, [ToPg(l, SqlType.Clob), ToPg(r, SqlType.Clob)], (_, v) => SqlValue.Str(v[0].AsString + v[1].AsString));
    }

    private X NegatedPg(X x, int position)
    {
        if (PostgreSqlText.IsUnknown(x.Type) || x.Type.IsNull) throw Err.Make("42725", "The operator - needs a type. Add a cast.", position);
        if (PostgreSqlText.IsInterval(x.Type)) return new XCall("-", SqlType.Interval, [ToPg(x, SqlType.Interval)], (_, v) => PostgreSqlDates.Add(SqlValue.Interval(0, 0, 0), v[0], -1, null));
        if (!x.Type.IsNumber) throw Err.Make("42883", $"There is no operator - {PostgreSqlText.NameOf(x.Type)}.", position);
        if (x.Type.IsFloat) return new XCall("-", x.Type, [x], (_, v) => SqlValue.Dbl(-v[0].AsDouble));
        if (x.Type.IsDecimal) return new XCall("-", x.Type, [x], (_, v) => SqlValue.Dec(-v[0].AsDecimal));
        return ArithmeticPg(BinOp.Sub, new XConst(SqlValue.Int(0), SqlType.SmallInt), x, position);
    }

    // ---- Arrays

    private X ArrayOf(ArrayExpr a, Scope scope)
    {
        if (a.Items.Count == 0) throw Err.Make("42P18", "The type of an empty array is not known. Add a cast, such as ARRAY[]::integer[].", a.Pos);
        var items = Unify([.. a.Items.Select(i => Bind(i, scope))], a.Pos, out var type);
        if (type.Code == SqlTypeCode.Array) throw Err.Unsupported("An array with more than one dimension", a.Pos);
        if (type.IsNull) type = SqlType.Clob;
        var array = SqlType.ArrayOf(type);
        if (Array.TrueForAll(items, i => i is XConst)) return new XConst(SqlValue.Array(Array.ConvertAll(items, i => ((XConst)i).Value)), array);
        return new XCall("ARRAY", array, items, (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false);
    }

    private XCall ArrayOfQuery(ArrayQueryExpr a, Scope scope)
    {
        var q = Single(a.Query, scope, a.Pos);
        if (q.Cols[0].Type.Code == SqlTypeCode.Array) throw Err.Unsupported("An array with more than one dimension", a.Pos);
        var rows = new XSubquery(SubqueryUse.Rows, q.Op, q.Slot, NewCache(), [], default, SqlType.ArrayOf(q.Cols[0].Type.IsNull ? SqlType.Clob : q.Cols[0].Type));
        return new XCall("ARRAY", rows.Type, [rows], (_, v) => v[0]);
    }

    private X Part(IndexExpr e, Scope scope)
    {
        var array = Bind(e.E, scope);
        if (array.Type.Variant == Variant.Jsonb && !e.Slice)
        {
            var at = Bind(e.From!, scope);
            return FunctionPg(new FunctionExpr("->", []) { Pos = e.Pos }, [array, at]);
        }
        if (array.Type.Element is not { } element) throw Err.Make("42804", $"A value of type {PostgreSqlText.NameOf(array.Type)} has no elements.", e.Pos);
        X from = Place(e.From) ?? new XConst(SqlValue.Int(1), SqlType.Integer), to = Place(e.To) ?? new XConst(SqlValue.Int(int.MaxValue), SqlType.Integer);
        if (!e.Slice) return new XCall("[]", element, [array, from], (_, v) => v[1].Bits is >= 1 and var n && n <= v[0].AsArray.Length ? v[0].AsArray[n - 1] : SqlValue.Null);
        return new XCall("[:]", array.Type, [array, from, to], (_, v) =>
        {
            var all = v[0].AsArray;
            long low = Math.Max(1, v[1].Bits), high = Math.Min(all.Length, v[2].Bits);
            return SqlValue.Array(low > high ? [] : all[(int)(low - 1)..(int)high]);
        });

        X? Place(Expr? p)
        {
            if (p == null) return null;
            var x = Bind(p, scope);
            return PostgreSqlText.Conversion(x.Type, SqlType.Integer) <= 1 && !x.Type.IsString || PostgreSqlText.IsUnknown(x.Type) ? ToPg(x, SqlType.Integer) : throw Err.Make("42804", "The place in an array is an integer.", p.Pos);
        }
    }

    // ---- Names of columns that have none

    private string NameOfPg(Expr e) => Named(e).Name;

    // Weak names give way to others: CAST(a AS text) is a, but CAST(1 AS text) is text
    private (string Name, int Strength) Named(Expr e)
    {
        switch (e)
        {
            case ColumnExpr c: return (c.Name, 2);
            case IndexExpr i: return Named(i.E);
            case CollateExpr c: return Named(c.E);
            case CastExpr c: return Named(c.E) is { Strength: 2 } inner ? inner : (PostgreSqlText.ShortName(c.Type), 1);
            case CaseExpr c: return c.Else != null && Named(c.Else) is { Strength: 2 } other ? other : ("case", 1);
            case ArrayExpr or ArrayQueryExpr: return ("array", 2);
            case RowExpr: return ("row", 2);
            case ExistsExpr: return ("exists", 2);
            case AtZoneExpr: return ("timezone", 2);
            case SubqueryExpr { Query.Body: SelectBody { Items: [{ Star: false } item, ..] } }: return (item.Alias ?? NameOfPg(item.E!), 2);
            case FunctionExpr { Called: { } called }: return (called.Name, 2);
            case FunctionExpr f when !char.IsLetter(f.Name[0]) && f.Name[0] != '_' || f.Name is "LIKE" or "ILIKE" or "SIMILAR": return ("?column?", 0);
            case FunctionExpr f: return (f.Name.ToLowerInvariant(), 2);
            default: return ("?column?", 0);
        }
    }

    // ---- Functions

    private X AtZonePg(AtZoneExpr z, Scope scope)
    {
        var x = Bind(z.E, scope);
        if (PostgreSqlText.IsUnknown(x.Type) || x.Type.IsNull || x.Type.Code == SqlTypeCode.Date) x = ToPg(x, SqlType.TimestampTz);
        if (x.Type.Code is not (SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz)) throw Err.Make("42883", $"AT TIME ZONE takes a timestamp, not {PostgreSqlText.NameOf(x.Type)}.", z.Pos);
        var zone = z.Zone == null ? null : Settled(Bind(z.Zone, scope));
        if (zone != null && !zone.Type.IsString && !zone.Type.IsNull && !PostgreSqlText.IsInterval(zone.Type)) throw Err.Make("42883", "A time zone is a name such as 'UTC', or an interval.", z.Pos);
        var plain = x.Type.Code == SqlTypeCode.Timestamp;
        return new XCall("AT TIME ZONE", plain ? SqlType.TimestampTz : SqlType.Timestamp, zone == null ? [x] : [x, zone], (c, v) =>
        {
            var at = v.Length == 1 ? c.Zone : v[1].Kind == Kind.String ? PostgreSqlFunctions.Zone(v[1].AsString) : PostgreSqlDates.Fixed((int)(v[1].Bits / TimeSpan.TicksPerMinute));
            return plain ? PostgreSqlText.FromLocal(v[0].Bits, at) : SqlValue.Timestamp(PostgreSqlText.Local(v[0], at));
        });
    }

    public X FunctionPg(FunctionExpr f, X[] args)
    {
        args = Array.ConvertAll(args, Trimmed);
        return PostgreSqlFunctions.Bind(this, f, args);
    }

    // ---- Aggregates

    private AggCall AggregatePg(FunctionExpr f, Scope scope)
    {
        var args = f.Args.Select(a => Bind(a, scope)).ToArray();
        var order = (f.WithinGroup ?? []).Select(o => Key(o, Settled(Bind(o.E, scope)))).ToArray();
        SqlType type;
        Func<Accumulator>? own = null;
        var name = f.Name switch { "BOOL_AND" => "EVERY", "BOOL_OR" => "ANY", "STDDEV" => "STDDEV_SAMP", "VARIANCE" => "VAR_SAMP", _ => f.Name };
        var one = args.Length > 0 ? args[0].Type : SqlType.Null;
        switch (name)
        {
            case "COUNT":
                if (!f.Star) Need(1);
                type = SqlType.BigInt;
                break;
            case "SUM":
                Number(true);
                type = one.IsInteger ? one.Code == SqlTypeCode.BigInt ? SqlType.Numeric : SqlType.BigInt : one.IsInterval ? SqlType.Interval : Open(one);
                if (type.Code == SqlTypeCode.Interval) own = () => new PgIntervals(false);
                break;
            case "AVG":
                Number(true);
                type = one.IsFloat ? SqlType.Double : PostgreSqlText.IsInterval(one) ? SqlType.Interval : SqlType.Numeric;
                own = type.Code switch { SqlTypeCode.Interval => () => new PgIntervals(true), SqlTypeCode.Numeric => () => new PgAverage(), _ => null };
                break;
            case "MIN" or "MAX" or "ANY_VALUE":
                Need(1);
                args[0] = Settled(args[0]);
                type = args[0].Type;
                if (name != "ANY_VALUE" && type.Code is SqlTypeCode.Boolean or SqlTypeCode.Json or SqlTypeCode.Uuid && name != "ANY_VALUE" && type.Code != SqlTypeCode.Uuid) throw No();
                break;
            case "EVERY" or "ANY":
                Need(1);
                if (PostgreSqlText.Conversion(one, SqlType.Boolean) != 0) throw No();
                args[0] = ToPg(args[0], type = SqlType.Boolean);
                break;
            case "STDDEV_POP" or "STDDEV_SAMP" or "VAR_POP" or "VAR_SAMP":
                Number(false);
                type = one.IsFloat ? SqlType.Double : SqlType.Numeric;
                own = one.IsFloat ? () => new PgMoments(name) : () => new PgVariance(name);
                break;
            case "COVAR_POP" or "COVAR_SAMP" or "CORR":
                Need(2);
                for (var i = 0; i < 2; i++) args[i] = PostgreSqlText.Conversion(args[i].Type, SqlType.Double) == 0 ? ToPg(args[i], SqlType.Double) : throw No();
                type = SqlType.Double;
                own = () => new PgMoments(name);
                break;
            case "BIT_AND" or "BIT_OR" or "BIT_XOR":
                Need(1);
                if (!one.IsInteger) throw No();
                type = one;
                own = () => new PgBits(name);
                break;
            case "STRING_AGG":
                Need(2);
                for (var i = 0; i < 2; i++) args[i] = PostgreSqlText.Conversion(args[i].Type, SqlType.Clob) == 0 ? ToPg(Trimmed(args[i]), SqlType.Clob) : throw No();
                type = SqlType.Clob;
                own = () => new PgJoined();
                break;
            case "ARRAY_AGG":
                Need(1);
                args[0] = Settled(args[0]);
                if (args[0].Type.Code == SqlTypeCode.Array) throw Err.Unsupported("An array with more than one dimension", f.Pos);
                type = SqlType.ArrayOf(args[0].Type.IsNull ? SqlType.Clob : args[0].Type);
                own = () => new PgArray();
                break;
            case "JSON_AGG" or "JSONB_AGG" or "JSON_ARRAYAGG":
            {
                Need(1);
                args[0] = Settled(args[0]);
                var (from, normal, absent) = (args[0].Type, name == "JSONB_AGG", name == "JSON_ARRAYAGG" && f.Options?.GetValueOrDefault("NULLS") is not "NULL");
                type = normal ? SqlType.Jsonb : SqlType.Json;
                args = [args[0], Zone()];
                own = () => new PgJsonArray(from, normal, absent);
                break;
            }
            case "JSON_OBJECT_AGG" or "JSONB_OBJECT_AGG" or "JSON_OBJECTAGG":
            {
                Need(2);
                args = [ToPg(args[0], SqlType.Clob), Settled(args[1]), Zone()];
                var (from, normal) = (args[1].Type, name == "JSONB_OBJECT_AGG");
                type = normal ? SqlType.Jsonb : SqlType.Json;
                own = () => new PgJsonObject(from, normal);
                break;
            }
            case "PERCENTILE_CONT" or "PERCENTILE_DISC":
            {
                Need(1);
                if (order.Length != 1) throw Err.Make("42809", $"{name} needs WITHIN GROUP (ORDER BY value).", f.Pos);
                var several = args[0].Type.Code == SqlTypeCode.Array;
                args[0] = ToPg(args[0], several ? SqlType.ArrayOf(SqlType.Double) : SqlType.Double);
                var (value, whole) = (order[0].E, name == "PERCENTILE_CONT");
                if (whole)
                {
                    if (!value.Type.IsNumber && !PostgreSqlText.IsInterval(value.Type)) throw Err.Make("42883", $"There is no function percentile_cont for {PostgreSqlText.NameOf(value.Type)}.", f.Pos);
                    value = ToPg(value, value.Type.IsNumber ? SqlType.Double : SqlType.Interval);
                }
                type = several ? SqlType.ArrayOf(value.Type) : value.Type;
                args = [args[0], value];
                own = () => new PgPercentile(whole);
                break;
            }
            case "MODE":
                Need(0);
                if (order.Length != 1) throw Err.Make("42809", "mode needs WITHIN GROUP (ORDER BY value).", f.Pos);
                args = [order[0].E];
                type = args[0].Type;
                own = () => new PgMode();
                break;
            default: throw Err.Internal(name);
        }
        return new AggCall(name, args, type)
        {
            Distinct = f.Distinct && name is not ("MIN" or "MAX"), Filter = f.Filter == null ? null : Truth(f.Filter, scope), Order = order, Own = own
        };

        X Zone() => new XCall("ZONE", SqlType.Clob, [], (c, _) => SqlValue.Str(c.Zone.Id));
        void Need(int n) { if (args.Length != n || f.Star && name != "COUNT") throw No(); }
        void Number(bool intervals)
        {
            Need(1);
            if (PostgreSqlText.IsUnknown(one) || one.IsNull) throw Err.Make("42725", $"The function {f.Name.ToLowerInvariant()} needs a value with a type. Add a cast.", f.Pos);
            if (!one.IsNumber && !(intervals && PostgreSqlText.IsInterval(one))) throw No();
        }
        DnpDbException No() => PostgreSqlFunctions.Unknown(f, args);
    }
}

/// <summary>Whether a test holds for any or all elements of an array, each of which stands in a slot for it.</summary>
internal sealed class XAnyElement : X
{
    private readonly X _array, _test;
    private readonly int _slot;
    private readonly bool _all;

    public XAnyElement(X array, X test, int slot, bool all)
    {
        (_array, _test, _slot, _all, Type) = (array, test, slot, all, SqlType.Boolean);
        Slots = array.Slots | (test.Slots - SlotSet.Of(slot));
        Volatile = array.Volatile || test.Volatile;
        HasSubquery = array.HasSubquery || test.HasSubquery;
    }

    public override SqlValue Eval(Ctx c)
    {
        var a = _array.Eval(c);
        if (a.IsNull) return a;
        var row = new SqlValue[1];
        var before = c.Rows[_slot];
        c.Rows[_slot] = row;
        var unknown = false;
        try
        {
            foreach (var item in a.AsArray)
            {
                row[0] = item.Marked(c.Session.Dialect.Strings);
                var v = _test.Eval(c);
                if (v.IsNull) unknown = true;
                else if (v.IsTrue != _all) return SqlValue.Bool(!_all);
            }
        }
        finally { c.Rows[_slot] = before; }
        return unknown ? SqlValue.Null : SqlValue.Bool(_all);
    }

    public override string ToString() => $"({_test} FOR {(_all ? "ALL" : "ANY")} #{_slot} IN {_array})";
}

internal sealed partial class Binder
{
    // ---- Functions that give rows

    private From OfFunctionPg(FunctionTable f, Scope? outer, Cte_? ctes, List<From> before)
    {
        var scope = new Scope(outer, ctes) { Sources = [.. before.SelectMany(b => b.Sources)], Merged = [.. before.SelectMany(b => b.Merged)], Place = "FROM" };
        var name = f.Alias ?? f.Name;
        Col[] cols;
        X[] args;
        RowsOf rows;
        var changes = false;
        if (UserTable(f, scope) is { } own) (cols, args, rows, changes) = own;
        else if (f.Call is FunctionExpr call && PostgreSqlRows.Is(call.Name)) (cols, args, rows) = PostgreSqlRows.Of(this, call, Array.ConvertAll([.. call.Args.Select(a => Bind(a, scope))], Trimmed), f.With);
        else
        {
            var x = Settled(Bind(f.Call!, scope));
            (cols, args, rows) = ([new Col(null!, x.Type)], [x], (_, v) => [[v[0]]]);
        }
        // A single column has the name of the function, or the alias
        if (cols.Length == 1 && cols[0].Name == null!) cols = [cols[0] with { Name = name }];
        else cols = Array.ConvertAll(cols, c => c.Name == null ? c with { Name = f.Name } : c);
        if (f.Ordinality)
        {
            cols = [.. cols, new Col("ordinality", SqlType.BigInt)];
            var plain = rows;
            rows = (c, v) => plain(c, v).Select((r, i) => (SqlValue[])[.. r, SqlValue.Int(i + 1)]);
        }
        // Fewer names than columns are allowed
        if (f.Columns is { } names)
        {
            if (names.Count > cols.Length) throw Err.Make("42P10", $"{name} has {cols.Length} column(s), but {names.Count} names are given.", f.Pos);
            cols = [.. cols.Select((c, i) => i < names.Count ? c with { Name = names[i] } : c)];
        }
        var slot = NewSlot();
        var all = rows;
        return new From(new LeafRel(slot, null, new Generator(slot, f.Name, args, (c, v) => all(c, v).Select(_dialect.Own), changes)), [new Source(name, null, slot, cols) { Scalar = cols.Length == 1 }], []);
    }

    // In SELECT, each row is repeated for what the function gives
    private X SetOf(FunctionExpr f, Scope scope)
    {
        if (!scope.AllowsSets || scope.Group is { Below: true }) throw Err.Make("0A000", $"{f.Name.ToLowerInvariant()} gives rows, and can only stand in FROM or SELECT.", f.Pos);
        var (cols, args, rows) = PostgreSqlRows.Of(this, f, Array.ConvertAll([.. f.Args.Select(a => Bind(a, scope))], Trimmed), null);
        if (cols.Length != 1) throw Err.Unsupported($"{f.Name.ToLowerInvariant()} in SELECT, since it has several columns;", f.Pos);
        if (Array.Exists(args, a => scope.Sets.Exists(s => a.Slots.Overlaps(SlotSet.Of(s.Slot))))) throw Err.Unsupported("A function that gives rows within another one", f.Pos);
        var text = $"{f.Name}({string.Join(", ", args.Select(a => a.ToString()))})";
        var at = scope.Sets.FindIndex(s => s.Text == text);
        if (at < 0) scope.Sets.Add((NewSlot(), args, rows, text));
        return new XCol(scope.Sets[at < 0 ? ^1 : at].Slot, 0, cols[0].Type, f.Name.ToLowerInvariant());
    }
}
