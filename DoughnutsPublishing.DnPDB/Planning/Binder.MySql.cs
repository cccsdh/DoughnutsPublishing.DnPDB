namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A condition as a number: 1, 0 or NULL.</summary>
internal sealed class XNumber : X
{
    public readonly X Condition;
    public XNumber(X condition) => (Condition, Type, Slots, Volatile, HasSubquery) = (condition, SqlType.BigInt with { Length = 1 }, condition.Slots, condition.Volatile, condition.HasSubquery);
    public override SqlValue Eval(Ctx c) => Condition.Eval(c) is { IsNull: false } v ? SqlValue.Int(v.Bits) : SqlValue.Null;
    public override string ToString() => Condition.ToString()!;
}

/// <summary>A TIMESTAMP column of MySQL, which shows its time in the zone of the session.</summary>
internal sealed class XLocal : X
{
    public readonly X Raw;
    public XLocal(X raw) => (Raw, Type, Slots, Volatile, HasSubquery) = (raw, new SqlType(SqlTypeCode.Timestamp, -1, raw.Type.Scale), raw.Slots, raw.Volatile, raw.HasSubquery);
    public override SqlValue Eval(Ctx c) => Raw.Eval(c) is { IsNull: false } v ? SqlValue.Timestamp(Convert.ToZone(v, c.Zone).LocalTicks) : SqlValue.Null;
    public override string ToString() => Raw.ToString()!;
}

/// <summary>How MySQL gives types to values, and what its operators do.</summary>
internal sealed partial class Binder
{
    private static readonly HashSet<string> MyAggregates =
    [
        "COUNT", "SUM", "AVG", "MIN", "MAX", "ANY_VALUE", "STD", "STDDEV", "STDDEV_POP", "STDDEV_SAMP", "VARIANCE", "VAR_POP", "VAR_SAMP", "GROUP_CONCAT", "BIT_AND", "BIT_OR", "BIT_XOR", "JSON_ARRAYAGG", "JSON_OBJECTAGG"
    ];

    public X LocalMy(X x) => _dialect.MySql && x.Type.Code == SqlTypeCode.TimestampTz ? new XLocal(x) : x;

    // Whether a name in HAVING or ORDER BY is that of a selected value. A value may use the names of columns only.
    private X? AliasMy(ColumnExpr e, Scope scope)
    {
        if (scope.Named is not { } items || e.Parts.Length > 1) return null;
        if (items.Find(i => i.E != null && Same(i.Alias, e.Name)) is not { E: { } value }) return null;
        if (value is ColumnExpr c && Same(c.Name, e.Name) && c.Parts.Length == 1) return null;
        scope.Named = null;
        try { return Bind(value, scope); }
        finally { scope.Named = items; }
    }

    private X LikeMy(LikeExpr l, Scope scope)
    {
        X s = Bind(l.E, scope), p = Bind(l.Pattern, scope);
        var binary = s.Type.IsBinary || p.Type.IsBinary;
        var (a, b) = MatchTexts(s, p, l.Pos);
        var escape = l.Escape == null ? null : TextMy(Bind(l.Escape, scope));
        var mark = binary ? SqlValue.MySql | SqlValue.ByCharacter : MySqlText.MarkOf(a.Type);
        (string Pattern, string? Escape, Func<string, bool> Test)? last = null;
        X like = new XCall("LIKE", SqlType.Boolean, escape == null ? [a, b] : [a, b, escape], (_, v) =>
        {
            var (pattern, sign) = (v[1].AsString, v.Length > 2 ? v[2].AsString : null);
            if (last is not { } known || known.Pattern != pattern || known.Escape != sign) last = known = (pattern, sign, MySqlText.Like(pattern, sign, mark));
            return SqlValue.Bool(known.Test(v[0].AsString));
        });
        return l.Not ? XUnary.Not(like) : like;
    }

    /// <summary>Two values as texts that compare in the same way.</summary>
    public (X, X) MatchTexts(X l, X r, int position)
    {
        (l, r) = (ValueMy(TextMy(l)), ValueMy(TextMy(r)));
        return l.Type.IsNull || r.Type.IsNull ? (l, r) : MatchMy(l, r, position);
    }

    // DEFAULT(column), and VALUES(column) of ON DUPLICATE KEY UPDATE
    private X SpecialMy(FunctionExpr f, ColumnExpr column, Scope scope)
    {
        if (f.Name == "VALUES")
        {
            // Outside of ON DUPLICATE KEY UPDATE, it is NULL
            if (_proposed is not { } made) return new XConst(SqlValue.Null, SqlType.Null);
            return LocalMy(made.Column(ColumnOf(made.Table!, column.Name, f.Pos)));
        }
        var x = Bind(column, scope);
        var at = (x is XLocal l ? l.Raw : x) as XCol;
        var t = scope.Sources.Find(s => at != null && s.Slot == at.Slot)?.Table ?? throw Err.Make("42S22", $"There is no column {column.Name} of a table.", f.Pos).As(1054);
        return LocalMy(DefaultOf(t, at!.Ordinal));
    }

    /// <summary>What Bind gives: no conditions, and strings that know how they compare.</summary>
    private static X ValueMy(X x)
    {
        if (x.Type.Code == SqlTypeCode.Boolean) return x is XConst b ? new XConst(b.Value.IsNull ? b.Value : SqlValue.Int(b.Value.Bits), SqlType.BigInt with { Length = 1 }) : new XNumber(x);
        if (!x.Type.IsString || x is XCol or XParam or XMarked or XCoalesce) return x;
        var mark = MySqlText.MarkOf(x.Type);
        return x is XConst c ? new XConst(c.Value.Marked(mark), c.Type) : new XMarked(x, mark);
    }

    private X VariableMy(ParamExpr p, SqlType type)
    {
        var name = p.Name!;
        return new XCall("@" + name, type with { Domain = null }, [], (c, _) => c.Session.Variable(name).Value, true, true);
    }

    /// <summary>A value as a condition: every number but 0 is true.</summary>
    public X TruthMy(X x)
    {
        if (x is XNumber n) return n.Condition;
        if (x.Type.Code == SqlTypeCode.Boolean) return x;
        if (x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, SqlType.Boolean);
        var number = NumberMy(x);
        if (number is XConst k) return new XConst(SqlValue.Bool(k.Value.AsDouble != 0), SqlType.Boolean);
        return new XUnary("TRUE", SqlType.Boolean, number, v => v.IsNull ? v : SqlValue.Bool(v.Kind == Kind.Integer ? v.Bits != 0 : v.AsDouble != 0));
    }

    /// <summary>The error for functions that the database defines, where they cannot be.</summary>
    public int Refused { get; set; }

    /// <summary>A call of a function that the database defines.</summary>
    public X CallMy(FunctionExpr f, X[] args)
    {
        var name = f.Called ?? new ObjectName(null, f.Name);
        if (root.Catalog.Program(name.Schema ?? schema, name.Name, MyProgram.Function) is not { } def) throw ProgramRun.Missing(root.Catalog, schema, name, MyProgram.Function);
        if (Refused != 0) throw Err.Make("HY000", $"The definition of a column or check cannot call the function {def.Name}.", f.Pos).As(Refused);
        if (args.Length != def.Parsed.Parameters.Length) throw ProgramRun.WrongCount(root.Catalog, def, args.Length);
        Calls = true;
        Writes |= def.Writes(root.Catalog);
        var types = Array.ConvertAll(args, a => a.Type);
        return new XCall(def.Name, def.Parsed.Returns!, args, (c, v) => ProgramRun.Function(def, c, v, types), false, true);
    }

    // ---- Conversions

    /// <summary>In a statement that changes data, what cannot be read as a number is an error.</summary>
    private static SqlValue Clean(Ctx c, in SqlValue v, SqlType source)
    {
        var n = MySqlText.Number(v, source, out var clean);
        return clean || c.Fit != Fit.Strict ? n : throw Err.Make("22007", $"'{MySqlText.Short(MySqlText.Text(v, source))}' is not a valid number.").As(1292);
    }

    /// <summary>The type of a value that is used as a number.</summary>
    public static SqlType NumberTypeMy(SqlType t) => t.IsNumber ? t : t.IsNull ? SqlType.Null
        : t.Code is SqlTypeCode.Boolean or SqlTypeCode.Enum or SqlTypeCode.Date || t.Code is SqlTypeCode.IntervalDT or SqlTypeCode.Timestamp && t.Scale == 0 ? SqlType.BigInt
        : t.Code is SqlTypeCode.IntervalDT or SqlTypeCode.Timestamp ? MySqlText.Decimals(t.Scale) : SqlType.Double;

    /// <summary>A value as a number.</summary>
    public X NumberMy(X x)
    {
        var source = x.Type;
        if (source.IsNumber || source.IsNull) return x;
        if (x is XConst { Value: { IsNull: false } v })
        {
            if (v.Kind == Kind.Binary) return new XConst(MySqlText.OfBytes(v.AsBytes), MySqlText.UnsignedLong);
            var n = MySqlText.Number(v, source, out var clean);
            if (clean) return new XConst(n, NumberTypeMy(source));
        }
        return new XCall("NUMBER", NumberTypeMy(source), [x], (c, a) => Clean(c, a[0], source));
    }

    private static bool IsFixed(SqlType source, SqlType to) => to.Code != SqlTypeCode.TimestampTz && source.Code != SqlTypeCode.TimestampTz && !(source.Code == SqlTypeCode.IntervalDT && to.IsDateTime);

    /// <summary>Gives an expression a type, as CAST does: what does not fit is cut off.</summary>
    public X ToMy(X x, SqlType to)
    {
        var source = x.Type;
        if (source == to || to.IsNull) return x;
        if (source.IsNull || x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, to);
        if (source.Code == SqlTypeCode.Boolean) { x = ValueMy(x); source = x.Type; }
        if (source.IsString && to.IsString && to.Code != SqlTypeCode.Char && (to.Length < 0 || source.Length >= 0 && source.Length <= to.Length))
        {
            var mark = MySqlText.MarkOf(to);
            return x is XConst s ? new XConst(s.Value.Marked(mark), to) : source.Variant == to.Variant ? x : new XMarked(x, mark, to);
        }
        if (source.IsInteger && to.IsInteger && source.Code <= to.Code && !MySqlText.IsUnsigned(to) && to.Variant != Variant.Year) return x;
        if (x is XConst k && IsFixed(source, to)) return new XConst(MySqlText.To(k.Value, source, to, Fit.Loose), to);
        return new XCall($"AS {MySqlText.NameOf(to)}", to, [x], (c, v) => MySqlText.To(v[0], source, to, Fit.Loose, c.Zone));
    }

    public X TextMy(X x) => x.Type.IsString || x.Type.IsNull ? x : ToMy(x, SqlType.VarChar);

    private X CastMy(X x, SqlType to)
    {
        var source = x.Type;
        if (source.IsString && to.IsNumber)
            return new XCall($"CAST {MySqlText.NameOf(to)}", to, [x], (c, v) =>
            {
                if (c.Fit == Fit.Strict) Clean(c, v[0], source);
                return MySqlText.To(v[0], source, to, Fit.Loose, c.Zone);
            });
        // Without its own length, a text keeps all
        return to.IsString && source.IsString && to.Length < 0 && source.Variant == to.Variant ? new XUnary("CAST", source with { Code = source.Code == SqlTypeCode.Clob ? SqlTypeCode.Clob : SqlTypeCode.VarChar }, x, v => v) : ToMy(x, to);
    }

    /// <summary>Into a column or variable. Whether a value that does not fit is an error, sql_mode and IGNORE say.</summary>
    private X AssignedMy(X x, SqlType to)
    {
        if (x.Type.Code == SqlTypeCode.Boolean) x = ValueMy(x);
        var source = x.Type;
        if (source.IsNull || x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, to);
        if (x is XConst k && IsFixed(source, to))
        {
            try { return new XConst(MySqlText.To(k.Value, source, to, Fit.Strict), to); }
            catch (DnpDbException) { }
        }
        if (source == to && !source.IsString) return x;
        return new XCall($"INTO {MySqlText.NameOf(to)}", to, [x], (c, v) => MySqlText.To(v[0], source, to, c.Fit == Fit.Loose ? Fit.Nearest : c.Fit, c.Zone));
    }

    // ---- Comparisons

    private (X, X) MatchMy(X l, X r, int position)
    {
        if (l.Type.Code == SqlTypeCode.Boolean) l = ValueMy(l);
        if (r.Type.Code == SqlTypeCode.Boolean) r = ValueMy(r);
        SqlType a = l.Type, b = r.Type;
        if (a.IsNull || b.IsNull) return (l, r);
        if (a.IsNumber && b.IsNumber) return (l, r);
        // The column as it is stored, so that an index serves
        if (l is XLocal lt && r is XLocal rt) return (lt.Raw, rt.Raw);
        if (l is XLocal { Raw: XCol } lc && Fixed(r)) { var (_, k) = MatchMy(new XCol(0, 0, l.Type, ""), r, position); return (lc.Raw, Zoned(k)); }
        if (r is XLocal { Raw: XCol } rc && Fixed(l)) { var (_, k) = MatchMy(new XCol(0, 0, r.Type, ""), l, position); return (Zoned(k), rc.Raw); }
        if (a.IsString && b.IsString)
        {
            Variant to;
            if (l is XMarked { Explicit: true } != r is XMarked { Explicit: true }) to = (l is XMarked { Explicit: true } ? a : b).Variant;
            else to = MySqlText.Stronger(a.Variant, b.Variant);
            return (Collated(l, to), Collated(r, to));
        }
        if (a.Code == SqlTypeCode.Json || b.Code == SqlTypeCode.Json) return (MySqlJson.Comparable(this, l), MySqlJson.Comparable(this, r));
        if (a.IsBinary || b.IsBinary)
        {
            if (a.IsNumber || b.IsNumber) return (NumberMy(l), NumberMy(r));
            return (ToMy(l, SqlType.VarBinary), ToMy(r, SqlType.VarBinary));
        }
        if (a.Code == SqlTypeCode.Enum || b.Code == SqlTypeCode.Enum)
        {
            if (a == b) return (l, r);
            if (a.IsNumber || b.IsNumber) return (NumberMy(l), NumberMy(r));
            if (r is XConst { Value.Kind: Kind.String } s && LabelOf(s, a) is { } x) return (l, x);
            if (l is XConst { Value.Kind: Kind.String } t && LabelOf(t, b) is { } y) return (y, r);
            return (ValueMy(TextMy(l)), ValueMy(TextMy(r)));
        }
        if (a.IsNumber || b.IsNumber)
        {
            // A number that is a date lets an index on the date serve
            if (a.Code == SqlTypeCode.Date && AsDate(r) is { } d) return (l, d);
            if (b.Code == SqlTypeCode.Date && AsDate(l) is { } e) return (e, r);
            return (NumberMy(l), NumberMy(r));
        }
        // Dates and times
        if (a.IsString) { var (y, x) = Moments(r, l, position); return (x, y); }
        if (b.IsString) return Moments(l, r, position);
        if (a.Code == b.Code) return (l, r);
        var stamp = new SqlType(SqlTypeCode.Timestamp, -1, 6);
        return (a.Code == SqlTypeCode.Timestamp ? l : ToMy(l, stamp), b.Code == SqlTypeCode.Timestamp ? r : ToMy(r, stamp));

        static bool Fixed(X x) => x.Slots.IsEmpty && !x.Volatile && (x.Type.IsString || x.Type.IsDateTime);
        static X Zoned(X x) => new XCall("ZONED", new SqlType(SqlTypeCode.TimestampTz, -1, 6), [x], (c, v) => Convert.FromLocal(v[0].Bits, c.Zone));
        X Collated(X x, Variant to) => x.Type.Variant == to || !MySqlText.IsCollation(to) && !MySqlText.IsCollation(x.Type.Variant) ? x : ToMy(x, new SqlType(SqlTypeCode.VarChar) { Variant = to });
        static X? LabelOf(XConst s, SqlType type) => type.Code == SqlTypeCode.Enum && type.Variant != Variant.Set && Array.FindIndex(type.Enum!.Values, v => MySqlText.Same(v.Label, s.Value.AsString)) is >= 0 and var i ? new XConst(type.Enum[i], type) : null;
        static X? AsDate(X x) => x is XConst { Value: { Kind: Kind.Integer, Bits: > 19000000 } v } && MySqlText.To(v, SqlType.BigInt, SqlType.Date, Fit.Loose) is { IsNull: false } day ? new XConst(day, SqlType.Date) : null;
    }

    // A date or time and a string
    private (X, X) Moments(X at, X s, int position)
    {
        var type = at.Type.Code == SqlTypeCode.IntervalDT ? MySqlText.Time(6) : new SqlType(SqlTypeCode.Timestamp, -1, 6);
        if (s is XConst { Value: var v })
        {
            if (at.Type.Code == SqlTypeCode.Date && MySqlText.Moment(v.AsString, SqlType.Date, true) is { } day) return (at, new XConst(day, SqlType.Date));
            return (ToMy(at, type), new XConst(Known(v), type));
        }
        // A parameter is like a constant, and a column can hold anything
        var given = s.Slots.IsEmpty;
        var source = s.Type;
        return (ToMy(at, type), new XCall("MOMENT", type, [s], (c, a) => given ? Known(a[0]) : MySqlText.To(a[0], source, type, Fit.Loose, c.Zone)));

        SqlValue Known(in SqlValue text) => text.Kind == Kind.String ? MySqlText.Moment(text.AsString, type) ?? (type.Code == SqlTypeCode.IntervalDT ? SqlValue.Null
            : throw Err.Make("HY000", $"'{MySqlText.Short(text.AsString)}' is not a valid {(at.Type.Code == SqlTypeCode.Date ? "DATE" : "DATETIME")}.", position).As(1525)) : MySqlText.To(text, MySqlText.TypeOfAny(text), type, Fit.Loose);
    }

    // ---- Arithmetic

    private enum Numbers : byte { Whole, Unsigned, Decimal, Double }

    private static Numbers NumbersOf(SqlType t) => t.IsNull ? Numbers.Whole : t.IsFloat ? Numbers.Double : t.IsDecimal && !MySqlText.IsWhole(t) ? Numbers.Decimal : MySqlText.IsUnsigned(t) ? Numbers.Unsigned : Numbers.Whole;

    /// <summary>+, -, *, /, DIV and %.</summary>
    public X ArithmeticMy(string op, X l, X r)
    {
        (l, r) = (NumberMy(l), NumberMy(r));
        if (l is XConst { Value.IsNull: true } || r is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, op == "/" ? SqlType.Numeric : l.Type.IsNull ? r.Type.IsNull ? SqlType.BigInt : r.Type : l.Type);
        Numbers a = NumbersOf(l.Type), b = NumbersOf(r.Type);
        var how = a > b ? a : b;
        int x = MySqlText.Scale(l.Type), y = MySqlText.Scale(r.Type), scale = 0;
        SqlType type;
        if (op == "DIV") type = how is Numbers.Unsigned || a == Numbers.Unsigned || b == Numbers.Unsigned ? MySqlText.UnsignedLong : SqlType.BigInt;
        else if (how == Numbers.Double) type = SqlType.Double;
        else if (op == "/") { type = MySqlText.Decimals(scale = Math.Min(x + 4, SqlType.MaxPrecision)); how = Numbers.Decimal; }
        else if (how == Numbers.Decimal) type = MySqlText.Decimals(scale = op == "*" ? x + y : Math.Max(x, y));
        else if (op == "%") type = a == Numbers.Unsigned ? MySqlText.UnsignedLong : SqlType.BigInt;
        else type = how == Numbers.Unsigned ? MySqlText.UnsignedLong : SqlType.BigInt;
        return new XCall(op, type, [l, r], (c, v) =>
        {
            SqlValue p = v[0], q = v[1];
            if (op is "/" or "DIV" or "%" && (q.Kind == Kind.Integer ? q.Bits == 0 : q.AsDouble == 0))
                return c.Fit == Fit.Strict ? throw Err.Make("22012", "Division by 0.").As(1365) : SqlValue.Null;
            try
            {
                if (how == Numbers.Whole && p.Kind == Kind.Integer && q.Kind == Kind.Integer)
                {
                    long m = p.Bits, n = q.Bits;
                    return SqlValue.Int(op switch { "+" => checked(m + n), "-" => checked(m - n), "*" => checked(m * n), "%" => n == -1 ? 0 : m % n, _ => checked(m / n) });
                }
                if (how == Numbers.Double)
                {
                    double d = p.AsDouble, e = q.AsDouble;
                    var f = op switch { "+" => d + e, "-" => d - e, "*" => d * e, "%" => d % e, _ => d / e };
                    if (op == "DIV") return Whole((decimal)Math.Truncate(f));
                    return double.IsFinite(f) ? SqlValue.Dbl(f) : throw new OverflowException();
                }
                decimal g = p.AsDecimal, h = q.AsDecimal;
                var s = op switch { "+" => g + h, "-" => g - h, "*" => g * h, "%" => g % h, _ => g / h };
                if (op == "DIV") return Whole(decimal.Truncate(s));
                return how == Numbers.Decimal ? SqlValue.Dec(op == "/" ? Convert.Rescale(s, scale) : s) : Whole(s);
            }
            catch (OverflowException) { throw Err.Make("22003", $"The result of {MySqlText.Text(p, l.Type)} {op} {MySqlText.Text(q, r.Type)} is out of range for {MySqlText.NameOf(type)}.").As(1690); }
        });

        SqlValue Whole(decimal d) => type.IsInteger ? SqlValue.Int(checked((long)d)) : d is >= 0 and <= ulong.MaxValue ? SqlValue.Dec(d) : throw new OverflowException();
    }

    private X NegatedMy(X x)
    {
        x = NumberMy(x);
        if (NumbersOf(x.Type) != Numbers.Unsigned) return ArithmeticMy("-", new XConst(SqlValue.Int(0), SqlType.BigInt), x);
        return new XCall("-", SqlType.BigInt, [x], (_, v) => -v[0].AsDecimal is var d && d >= long.MinValue ? SqlValue.Int((long)d) : throw Err.Make("22003", $"{d} is out of range for bigint.").As(1690));
    }

    /// <summary>&amp;, |, ^, &lt;&lt; and >>, whose result has no sign.</summary>
    public X BitsMy(string op, X[] a) => new XCall(op, MySqlText.UnsignedLong, Array.ConvertAll(a, NumberMy), (_, v) =>
    {
        ulong x = Bits(v[0]), y = v.Length > 1 ? Bits(v[1]) : 0;
        return SqlValue.Dec(op switch { "&" => x & y, "|" => x | y, "^" => x ^ y, "<<" => y > 63 ? 0 : x << (int)y, ">>" => y > 63 ? 0 : x >> (int)y, _ => ~x });
    });

    public static ulong Bits(in SqlValue v)
    {
        if (v.Kind == Kind.Integer) return unchecked((ulong)v.Bits);
        var d = v.Kind == Kind.Double ? Math.Abs(v.AsDouble) < 1e25 ? (decimal)Math.Round(v.AsDouble) : v.AsDouble < 0 ? long.MinValue : ulong.MaxValue : decimal.Round(v.AsDecimal, 0, MidpointRounding.AwayFromZero);
        return d < 0 ? unchecked((ulong)(long)Math.Max(d, long.MinValue)) : (ulong)Math.Min(d, ulong.MaxValue);
    }

    // ---- Functions of rows

    // Groups with their subtotals behind them
    private static SortKey[] WithSubtotals(Grouping g) => [.. g.Keys.SelectMany((k, i) => new[]
    {
        new SortKey(new XCall($"SUBTOTAL {i}", SqlType.Integer, [new XCol(g.Slot, 0, SqlType.BigInt, "sets")], (_, v) => SqlValue.Int(v[0].Bits >> i & 1)), false, false),
        new SortKey(new XCol(g.KeySlot, i, k.Type, "key"), false, true)
    })];

    // A column above GROUP BY. In some modes, it can be any, and is that of the first row.
    private X GroupedMy(XCol c, Scope s, int position)
    {
        try { return Grouped(c, s, position); }
        catch (DnpDbException) when (AnyOfGroup)
        {
            var g = s.Group!;
            var name = $"FIRST {c}";
            var at = g.Calls.FindIndex(k => k.Name == name);
            if (at < 0) { at = g.Calls.Count; g.Calls.Add(new AggCall(name, [c], c.Type) { Own = () => new FirstMy() }); }
            return new XCol(g.Slot, at + 1, c.Type, c.Name);
        }
        catch (DnpDbException) when (s.Group!.Whole) { throw Err.Make("42000", $"Without GROUP BY, {c.Name} does not go with an aggregate function.", position).As(1140); }
    }

    private AggCall AggregateMy(FunctionExpr f, Scope scope)
    {
        var args = f.Args.Select(a => Bind(a, scope)).ToArray();
        if (f.Star && f.Name != "COUNT" || !f.Star && args.Length == 0 || args.Length > 1 && !(f.Name == "COUNT" && f.Distinct) && f.Name is not ("GROUP_CONCAT" or "JSON_OBJECTAGG"))
            throw Err.Make("42000", $"{f.Name} does not take {args.Length} arguments.", f.Pos).As(1064);
        var order = (f.WithinGroup ?? []).Select(o => Key(o, Bind(o.E, scope))).ToArray();
        SqlType type;
        Func<Accumulator>? own = null;
        switch (f.Name)
        {
            case "COUNT":
                type = SqlType.BigInt;
                // Rows with a NULL do not count
                if (args.Length > 1) args = [new XCall("ROW", SqlType.ArrayOf(SqlType.Null), args, (_, v) => SqlValue.Array([.. v]))];
                break;
            case "SUM" or "AVG":
                args[0] = NumberMy(args[0]);
                var scale = MySqlText.Scale(args[0].Type) + (f.Name == "AVG" ? 4 : 0);
                type = args[0].Type.IsFloat ? SqlType.Double : MySqlText.Decimals(scale);
                if (f.Name == "AVG") { var result = type; own = () => new AverageMy(result); }
                break;
            case "MIN" or "MAX" or "ANY_VALUE": type = args[0].Type; break;
            case "BIT_AND" or "BIT_OR" or "BIT_XOR":
                args[0] = NumberMy(args[0]);
                type = MySqlText.UnsignedLong;
                own = () => new BitsOf(f.Name);
                break;
            case "GROUP_CONCAT":
            {
                var separator = (string)f.Options!["SEPARATOR"]!;
                X[] all = [.. args.Select(a => ValueMy(TextMy(a)))];
                args = [all.Length == 1 ? all[0] : ValueMy(new XCall("CONCAT", SqlType.VarChar, all, (_, v) => SqlValue.Str(string.Concat(v.Select(s => s.AsString)))))];
                type = args[0].Type.IsString ? args[0].Type with { Length = -1 } : SqlType.VarChar;
                own = () => new ConcatOf(separator);
                break;
            }
            case "JSON_ARRAYAGG": type = SqlType.Jsonb; args[0] = MySqlJson.Value(args[0]); own = () => new JsonOf(false); break;
            case "JSON_OBJECTAGG": type = SqlType.Jsonb; args = [TextMy(args[0]), MySqlJson.Value(args[1])]; own = () => new JsonOf(true); break;
            default: args[0] = NumberMy(args[0]); type = SqlType.Double; break;
        }
        var name = f.Name switch { "STD" or "STDDEV" => "STDDEV_POP", "VARIANCE" => "VAR_POP", _ => f.Name };
        return new AggCall(name, args, type) { Distinct = f.Distinct && name is not ("MIN" or "MAX"), Order = order, Own = own };
    }

    // ---- Names

    /// <summary>In GROUP BY, what is a number or the name of a selected value stands for that value, unless a table has such a column.</summary>
    private Expr SelectedMy(Expr e, SelectBody s, Scope scope)
    {
        if (e is LiteralExpr { Value: { Kind: Kind.Integer, Bits: var n } })
            return n >= 1 && n <= s.Items.Count && s.Items[(int)n - 1] is { E: { } item } ? item : throw Err.Make("42S22", $"GROUP BY {n}: the query has {s.Items.Count} column(s).", e.Pos).As(1054);
        if (e is ColumnExpr { Parts: [var name] } && !scope.Sources.Exists(f => Array.Exists(f.Cols, c => Same(c.Name, name))) && s.Items.Find(i => Same(i.Alias, name))?.E is { } named) return named;
        return e;
    }
}

internal sealed class AverageMy(SqlType type) : Accumulator
{
    private long _n;
    private decimal _d;
    private double _f;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        _n++;
        if (type.IsFloat) _f += v[0].AsDouble;
        else _d += v[0].AsDecimal;
    }
    public override SqlValue Result() => _n == 0 ? SqlValue.Null : type.IsFloat ? SqlValue.Dbl(_f / _n) : SqlValue.Dec(Convert.Rescale(_d / _n, type.Scale));
}

internal sealed class BitsOf(string name) : Accumulator
{
    private ulong _bits = name == "BIT_AND" ? ulong.MaxValue : 0;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        var b = Binder.Bits(v[0]);
        _bits = name switch { "BIT_AND" => _bits & b, "BIT_OR" => _bits | b, _ => _bits ^ b };
    }
    public override SqlValue Result() => SqlValue.Dec(_bits);
}

internal sealed class FirstMy : Accumulator
{
    private SqlValue? _v;
    public override void Add(SqlValue[] v) => _v ??= v[0];
    public override SqlValue Result() => _v ?? SqlValue.Null;
}

internal sealed class ConcatOf(string separator) : Accumulator
{
    // What group_concat_max_len is without a setting
    private const int Most = 1024;
    private readonly System.Text.StringBuilder _s = new();
    private bool _any;
    private short _mark;
    public override void Add(SqlValue[] v)
    {
        if (v[0].IsNull) return;
        if (_any) _s.Append(separator);
        _any = true;
        _mark = v[0].Mark;
        _s.Append(v[0].AsString);
    }
    public override SqlValue Result() => _any ? SqlValue.Str(_s.Length > Most ? _s.ToString(0, Most) : _s.ToString()).Marked(_mark) : SqlValue.Null;
}

internal sealed class JsonOf(bool pairs) : Accumulator
{
    private readonly List<string> _items = [];
    public override void Add(SqlValue[] v)
    {
        if (!pairs) { _items.Add(v[0].IsNull ? "null" : v[0].AsString); return; }
        if (v[0].IsNull) throw Err.Make("22032", "A JSON object cannot have NULL as a key.").As(3158);
        _items.Add($"{MySqlJson.Quoted(v[0].AsString)}: {(v[1].IsNull ? "null" : v[1].AsString)}");
    }
    public override SqlValue Result() => _items.Count == 0 ? SqlValue.Null : MySqlJson.Read(pairs ? $"{{{string.Join(", ", _items)}}}" : $"[{string.Join(", ", _items)}]");
}
