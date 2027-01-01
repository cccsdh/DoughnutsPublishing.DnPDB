namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How DuckDB gives types to values, and what its operators do.</summary>
internal sealed partial class Binder
{
    private static readonly HashSet<string> DuckAggregates =
    [
        "COUNT", "SUM", "AVG", "MEAN", "MIN", "MAX", "BOOL_AND", "BOOL_OR", "ANY_VALUE", "STDDEV", "STDDEV_POP", "STDDEV_SAMP", "VARIANCE", "VAR_POP", "VAR_SAMP", "COVAR_POP", "COVAR_SAMP", "CORR",
        "STRING_AGG", "LISTAGG", "GROUP_CONCAT", "EVERY"
    ];

    // ---- Types

    private static XConst LiteralDuck(LiteralExpr l) => l.Value is { Kind: Kind.Integer, Bits: >= int.MinValue and <= int.MaxValue } v && l.Type.Code == SqlTypeCode.Integer ? new XConst(v, DuckDbText.Literal(v.Bits)) : new XConst(l.Value, l.Type);

    /// <summary>What nobody gave a type is VARCHAR or INTEGER in the end.</summary>
    private static X PlainDuck(X x)
    {
        var type = DuckDbText.Plain(x.Type);
        if (type == x.Type) return x;
        return x switch { XConst k => new XConst(k.Value, type), XCol c => new XCol(c.Slot, c.Ordinal, type, c.Name), _ => new XUnary("AS IT IS", type, x, v => v) };
    }

    private static Bound_ SettledDuck(Bound_ b) => Array.Exists(b.Cols, c => DuckDbText.Plain(c.Type) != c.Type) ? b with { Cols = Array.ConvertAll(b.Cols, c => c with { Type = DuckDbText.Plain(c.Type) }) } : b;

    /// <summary>A column has the name that its table gave it, and all else its text.</summary>
    private static string NameDuck(Expr e, X x) => e is ColumnExpr c ? x is XCol { Name: { } name } && string.Equals(name, c.Name, StringComparison.OrdinalIgnoreCase) ? name : c.Name : DuckDbWriter.Write(e);

    private SortKey KeyDuck(SortItem item, X x)
    {
        if (item.E is LiteralExpr { Value: { Kind: not (Kind.Integer or Kind.Null) } }) throw Err.Make("42P10", "Binder Error: ORDER BY non-integer literal has no effect.", item.E.Pos);
        return new SortKey(PlainDuck(x), item.Descending || item.Bare && Sorting.Contains('\u0004'), item.NullsFirst ?? Sorting.Contains('\u0003'));
    }

    private static string DuckName(SqlType t) => DuckDbText.NameOf(t, true);

    private static DnpDbException NoMatch(string name, IEnumerable<SqlType> types, int position) =>
        Err.Make("42883", $"Binder Error: No function matches the given name and argument types '{name}({string.Join(", ", types.Select(DuckName))})'. You might need to add explicit type casts.", position);
    private static DnpDbException NoBest(string name, IEnumerable<SqlType> types, int position) =>
        Err.Make("42725", $"Binder Error: Could not choose a best candidate function for the function call \"{name}({string.Join(", ", types.Select(DuckName))})\". In order to select one, please add explicit type casts.", position);
    /// <summary>The error for an operator: strings could be anything, and all else is nothing that it knows.</summary>
    private static DnpDbException NoOperatorDuck(string op, int position, params SqlType[] types) => Array.Exists(types, DuckDbText.IsUnknown) ? NoBest(op, types, position) : NoMatch(op, types, position);

    // ---- Conversions

    /// <summary>Gives an expression a type, in any way that CAST can. What fails does so only when a row asks for it.</summary>
    public X ToDuck(X x, SqlType to, bool tries = false)
    {
        to = KnownDuck(to);
        var from = x.Type;
        if (from == to || to.IsNull) return x;
        if (from.IsNull || x is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, to);
        if (DuckDbText.IsUnknown(to) || DuckDbText.IsLiteral(to)) return PlainDuck(x);
        if (DuckDbText.IsText(from) && DuckDbText.IsText(to) || from.Code == to.Code && from.Variant == to.Variant && from.IsInteger || DuckDbText.IsLiteral(from) && to == SqlType.Integer)
            return x switch { XConst k => new XConst(k.Value, to), XCol c => new XCol(c.Slot, c.Ordinal, to, c.Name), _ => new XUnary("::" + DuckDbText.NameOf(to), to, x, v => v) };
        if (!DuckDbText.CanCast(from, to)) return tries ? new XConst(SqlValue.Null, to) : new XCall("::" + DuckDbText.NameOf(to), to, [x], (_, _) => throw DuckDbText.NoCast(from, to));
        from = DuckDbText.Plain(from);
        if (x is XConst { Value: var value } && !NeedsZone(DuckDbText.IsText(from) ? SqlType.VarChar : from, to))
        {
            try { return new XConst(DuckDbText.Cast(value, from, to, null), to); }
            catch (DnpDbException) { if (tries) return new XConst(SqlValue.Null, to); }
        }
        return new XCall((tries ? "TRY ::" : "::") + DuckDbText.NameOf(to), to, [x], (c, v) =>
        {
            try { return DuckDbText.Cast(v[0], from, to, c.Zone); }
            catch (DnpDbException) when (tries) { return SqlValue.Null; }
        });
    }

    /// <summary>The type that a name stands for.</summary>
    public SqlType KnownDuck(SqlType t)
    {
        if (t.Element is { } e && t.Code == SqlTypeCode.Array) return KnownDuck(e) is var known && ReferenceEquals(known, e) ? t : SqlType.ArrayOf(known) with { Length = t.Length };
        if (t.Wanted is not { } w) return t;
        foreach (var s in w.Name.Schema != null ? [w.Name.Schema] : PathDuck)
            if (root.Catalog.FindType(s, w.Name.Name) is EnumDef d) return new SqlType(SqlTypeCode.Enum) { Enum = d };
        throw Err.Make("42704", $"Catalog Error: Type with name {w.Name} does not exist!", w.Pos);
    }

    private string[] PathDuck => _path ??= [schema, _dialect.DefaultSchema];

    /// <summary>The type of a column of UNION. There, a string makes strings of the other side.</summary>
    private static SqlType EitherDuck(SqlType a, SqlType b)
    {
        (a, b) = (DuckDbText.Plain(a), DuckDbText.Plain(b));
        return DuckDbText.IsText(a) || DuckDbText.IsText(b) ? a.IsNull ? b : b.IsNull ? a : SqlType.VarChar : DuckDbText.Plain(DuckDbText.Common(a, b) ?? SqlType.VarChar);
    }

    // IN (SELECT ...) converts less than = does
    private static void AlikeDuck(SqlType a, SqlType b, int position)
    {
        if (a.IsNull || b.IsNull || DuckDbText.IsUnknown(a) || DuckDbText.IsUnknown(b)) return;
        if (DuckDbText.IsText(a) != DuckDbText.IsText(b) && a.Code != SqlTypeCode.Enum && b.Code != SqlTypeCode.Enum || DuckDbText.Common(a, b) == null)
            throw Err.Make("42804", $"Binder Error: Cannot compare values of type {DuckName(a)} and {DuckName(b)} in IN/ANY/ALL clause - an explicit cast is required", position);
    }

    private X TruthDuck(X x) => ToDuck(x, SqlType.Boolean);

    private X[] UnifyDuck(X[] xs, int position, string where, out SqlType type)
    {
        type = SqlType.Null;
        foreach (var x in xs)
            type = DuckDbText.Common(type, x.Type) ?? throw Err.Make("42804", $"Binder Error: Cannot mix values of type {DuckName(type)} and {DuckName(x.Type)} in {where} - an explicit cast is required", position);
        type = DuckDbText.Plain(type);
        var t = type;
        return Array.ConvertAll(xs, x => t.IsNull ? x : ToDuck(x, t));
    }

    private XCase CaseDuck(CaseExpr c, Scope scope)
    {
        var whens = c.Branches.ConvertAll(b => c.Operand == null ? Truth(b.When, scope) : Comparison(BinOp.Eq, c.Operand, b.When, scope, b.When.Pos));
        // The type of ELSE comes first
        X[] values = [c.Else == null ? new XConst(SqlValue.Null, SqlType.Null) : Bind(c.Else, scope), .. c.Branches.Select(b => Bind(b.Then, scope))];
        values = UnifyDuck(values, c.Pos, "CASE expression", out var type);
        return new XCase([.. whens.Select((w, i) => (w, values[i + 1]))], values[0], type);
    }

    // ---- Comparisons

    private (X, X) MatchDuck(X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (a.IsNull) return (b.IsNull ? l : new XConst(SqlValue.Null, DuckDbText.Plain(b)), PlainDuck(r));
        if (b.IsNull) return (PlainDuck(l), new XConst(SqlValue.Null, DuckDbText.Plain(a)));
        if (a.IsNumber && b.IsNumber)
        {
            // Numbers compare whatever they are, but a FLOAT has fewer digits than what it was made of
            if (a.Code == SqlTypeCode.Real && b.Code is not (SqlTypeCode.Real or SqlTypeCode.Double)) r = ToDuck(r, SqlType.Real);
            else if (b.Code == SqlTypeCode.Real && a.Code is not (SqlTypeCode.Real or SqlTypeCode.Double)) l = ToDuck(l, SqlType.Real);
            return (l, r);
        }
        if (DuckDbText.IsText(a) && DuckDbText.IsText(b))
        {
            if (l is XMarked m != r is XMarked n) return (l is XMarked ? l : new XMarked(l, ((XMarked)r).Mark), r is XMarked ? r : new XMarked(r, ((XMarked)l).Mark));
            return (l, r);
        }
        if (a == b) return (l, r);
        // A string becomes what it meets, except for an enum
        var type = a.Code == SqlTypeCode.Enum && DuckDbText.IsText(b) || b.Code == SqlTypeCode.Enum && DuckDbText.IsText(a) ? SqlType.VarChar : DuckDbText.IsText(a) ? b : DuckDbText.IsText(b) ? a : DuckDbText.Common(a, b);
        if (type == null)
        {
            if (!DuckDbText.IsLiteral(a) && !DuckDbText.IsLiteral(b) && a.Code != SqlTypeCode.Array && b.Code != SqlTypeCode.Array) throw Err.Make("42804", $"Binder Error: Cannot compare values of type {DuckDbText.NameOf(a)} and type {DuckDbText.NameOf(b)} - an explicit cast is required", position);
            type = DuckDbText.IsLiteral(a) || b.Code == SqlTypeCode.Array ? b : a;
        }
        type = DuckDbText.Plain(type);
        return (ToDuck(l, type), ToDuck(r, type));
    }

    // ---- Operators

    private static readonly SqlValue DuckNaN = SqlValue.DblHigh(BitConverter.Int64BitsToDouble(0x7FF8000000000000));

    /// <summary>+ - * / // % and the functions of the same meaning. The text is what the expression was, for errors.</summary>
    public X ArithmeticDuck(string op, X l, X r, int position, Func<string> text)
    {
        SqlType a = l.Type, b = r.Type;
        if (op == "||") return ConcatDuck(l, r, position);
        // NULL has the type of the other side
        if (a.IsNull && b.IsNull) return new XConst(SqlValue.Null, SqlType.Integer);
        if (a.IsNull && b.IsNumber) (l, a) = (new XConst(SqlValue.Null, DuckDbText.Plain(b)), DuckDbText.Plain(b));
        if (b.IsNull && a.IsNumber) (r, b) = (new XConst(SqlValue.Null, DuckDbText.Plain(a)), DuckDbText.Plain(a));
        if (a.IsNumber && b.IsNumber) return Numbers();
        if (a.IsInterval) (l, a) = (ToDuck(l, SqlType.Interval), SqlType.Interval);
        if (b.IsInterval) (r, b) = (ToDuck(r, SqlType.Interval), SqlType.Interval);
        bool interval = a.Code == SqlTypeCode.Interval, by = b.Code == SqlTypeCode.Interval;
        var sign = op == "-" ? -1 : 1;
        if (op is "+" or "-")
        {
            if (interval && by) return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Add(v[0], v[1], sign, null));
            if (interval && op == "+" && b.IsDateTime) { (l, r, a, b) = (r, l, b, a); by = true; }
            if (a.IsDateTime && by) return Call(a.Code == SqlTypeCode.Date ? DuckDbText.Timestamp : a, (c, v) => PostgreSqlDates.Add(v[0], v[1], sign, c.Zone));
            if (a.Code == SqlTypeCode.Date && IsDays(b)) return Call(SqlType.Date, (_, v) => Day(v[0].Bits + sign * v[1].Bits));
            if (op == "+" && b.Code == SqlTypeCode.Date && IsDays(a)) return Call(SqlType.Date, (_, v) => Day(v[0].Bits + v[1].Bits));
            if (op == "+" && a.Code == SqlTypeCode.Date && b.Code == SqlTypeCode.Time) return Call(DuckDbText.Timestamp, (_, v) => SqlValue.Timestamp(v[0].Bits * TimeSpan.TicksPerDay + v[1].Bits));
            if (op == "+" && a.Code == SqlTypeCode.Time && b.Code == SqlTypeCode.Date) return Call(DuckDbText.Timestamp, (_, v) => SqlValue.Timestamp(v[1].Bits * TimeSpan.TicksPerDay + v[0].Bits));
            if (op == "-" && a.Code == SqlTypeCode.Date && b.Code == SqlTypeCode.Date) return Call(SqlType.BigInt, (_, v) => SqlValue.Int(v[0].Bits - v[1].Bits));
            if (op == "-" && a.IsDateTime && b.IsDateTime && a.Code != SqlTypeCode.Time && b.Code != SqlTypeCode.Time)
            {
                var type = DuckDbText.Common(a, b)!;
                (l, r) = (ToDuck(l, type), ToDuck(r, type));
                return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Between(v[0].Bits, v[1].Bits));
            }
        }
        if (op == "*" && interval && b.IsNumber) return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Multiply(v[0], v[1].AsDouble));
        if (op == "*" && by && a.IsNumber) return Call(SqlType.Interval, (_, v) => PostgreSqlDates.Multiply(v[1], v[0].AsDouble));
        if (op == "/" && interval && b.IsNumber) return Call(SqlType.Interval, (c, v) => v[1].AsDouble == 0 ? ByZero(c, text) : PostgreSqlDates.Multiply(v[0], 1 / v[1].AsDouble));
        throw NoOperatorDuck(op, position, a, b);

        X Call(SqlType type, Func<Ctx, SqlValue[], SqlValue> f) => FoldedDuck(new XCall(op, type, [l, r], f));
        static bool IsDays(SqlType t) => t.Code is SqlTypeCode.Integer or SqlTypeCode.SmallInt or SqlTypeCode.TinyInt && t.Variant is Variant.None or Variant.WholeLiteral;
        static SqlValue Day(long n) => n >= 0 && n <= DateOnly.MaxValue.DayNumber ? SqlValue.Date(DateOnly.FromDayNumber((int)n)) : throw Err.Make("22008", "Out of Range Error: Date out of range");

        X Numbers()
        {
            var both = DuckDbText.Numbers(a, b, true);
            if (op == "/" || op == "//" && !DuckDbText.IsWhole(both))
            {
                var single = a.Code == SqlTypeCode.Real && b.Code != SqlTypeCode.Double || b.Code == SqlTypeCode.Real && a.Code != SqlTypeCode.Double;
                return Call(single ? SqlType.Real : SqlType.Double, (c, v) =>
                {
                    if (op == "//" && v[1].AsDouble == 0) return ByZero(c, text);
                    var d = v[0].AsDouble / v[1].AsDouble;
                    return SqlValue.DblHigh(single ? (float)d : d);
                });
            }
            if (both.IsFloat)
            {
                var single = both.Code == SqlTypeCode.Real;
                return Call(both, (_, v) =>
                {
                    double x = v[0].AsDouble, y = v[1].AsDouble;
                    if (single) (x, y) = ((float)x, (float)y);
                    if (op == "%") return y == 0 ? DuckNaN : SqlValue.DblHigh(x % y);
                    var d = op switch { "+" => x + y, "-" => x - y, _ => x * y };
                    return SqlValue.DblHigh(single ? (float)d : d);
                });
            }
            var type = both;
            if (DuckDbText.IsDecimal(both))
            {
                var (x, y) = (DuckDbText.AsDecimal(a), DuckDbText.AsDecimal(b));
                // A literal counts as the type that it has alone
                if (op is "+" or "-") type = DuckDbText.Decimal(Math.Min(both.Length + 1, 38), both.Scale);
                else if (op == "*")
                {
                    var (width, scale) = (x.Length + y.Length, x.Scale + y.Scale);
                    if (scale > 38) throw Err.Make("22003", $"Out of Range Error: Needed scale {scale} to accurately represent the multiplication result, but this is out of range of the DECIMAL type. Max scale is 38; could not perform an accurate multiplication. Either add a cast to DOUBLE, or add an explicit cast to a decimal with a lower scale.", position);
                    if (width > 18 && x.Length <= 18 && y.Length <= 18 && scale <= 18) width = 18;
                    type = DuckDbText.Decimal(Math.Min(width, 38), scale);
                }
            }
            return Call(type, (c, v) =>
            {
                if (op is "%" or "//" && v[1].AsDecimal == 0) return ByZero(c, text);
                decimal x = v[0].AsDecimal, y = v[1].AsDecimal;
                try
                {
                    return DuckDbText.Within(op switch { "+" => x + y, "-" => x - y, "*" => x * y, "%" => x % y, _ => decimal.Truncate(x / y) }, type, op switch { "+" => "addition", "-" => "subtraction", "*" => "multiplication", _ => "division" }, v[0], op, v[1]);
                }
                catch (OverflowException) { throw Err.Make("22003", DuckDbText.InvalidRange(op switch { "+" => "addition", "-" => "subtraction", _ => "multiplication" }, type, v[0], op, v[1])); }
            });
        }
    }

    public static SqlValue ByZero(Ctx c, Func<string> text) => c?.Session.SettingDuck("error_on_division_by_zero") == "false" ? SqlValue.Null
        : throw Err.Make("22012", $"Invalid Input Error: Division by zero in expression {text()}. Use TRY(...) to return NULL for this expression, or SET error_on_division_by_zero=false to return NULL for all divisions by zero.");

    /// <summary>A call whose arguments are all known becomes its value, unless it fails: it then does so for the row that needs it.</summary>
    public static X FoldedDuck(XCall x)
    {
        if (x.Volatile || !Array.TrueForAll(x.Args, a => a is XConst) || x.Type.Code == SqlTypeCode.TimestampTz || Array.Exists(x.Args, a => a.Type.Code == SqlTypeCode.TimestampTz)) return x;
        try { return new XConst(x.Eval(null!), x.Type); }
        catch (Exception ex) when (ex is DnpDbException or NullReferenceException) { return x; }
    }

    private X ConcatDuck(X l, X r, int position)
    {
        SqlType a = l.Type, b = r.Type;
        if (a.Element is { } x && b.Element is { } y || a.Code == SqlTypeCode.Array && b.IsNull || b.Code == SqlTypeCode.Array && a.IsNull)
        {
            var type = DuckDbText.Common(a, b) is { } c ? DuckDbText.Plain(c) with { Length = -1 } : throw Mixed();
            return FoldedDuck(new XCall("||", type, [ToDuck(l, type), ToDuck(r, type)], (_, v) => v[0].IsNull ? v[1] : v[1].IsNull ? v[0] : SqlValue.Array([.. v[0].AsArray, .. v[1].AsArray]), strict: false));
        }
        if (a.Code == SqlTypeCode.Array || b.Code == SqlTypeCode.Array) throw Mixed();
        if (a.IsNull || b.IsNull) return new XConst(SqlValue.Null, SqlType.Null);
        if (a.IsBinary && b.IsBinary) return FoldedDuck(new XCall("||", SqlType.Blob, [l, r], (_, v) => SqlValue.Bytes([.. v[0].AsBytes, .. v[1].AsBytes])));
        if (a.Variant == Variant.BitString && b.Variant == Variant.BitString) return FoldedDuck(new XCall("||", DuckDbText.Bit, [l, r], (_, v) => SqlValue.Str(v[0].AsString + v[1].AsString)));
        return FoldedDuck(new XCall("||", SqlType.VarChar, [ToDuck(l, SqlType.VarChar), ToDuck(r, SqlType.VarChar)], (_, v) => SqlValue.Str(v[0].AsString + v[1].AsString)));

        DnpDbException Mixed() => Err.Make("42804", $"Binder Error: Cannot concatenate types {DuckDbText.NameOf(a)} and {DuckDbText.NameOf(b)} - an explicit cast is required", position);
    }

    private X NegatedDuck(X x, int position)
    {
        var type = x.Type;
        if (type.IsNull) return new XConst(SqlValue.Null, SqlType.Integer);
        if (type.IsInterval || type.Code == SqlTypeCode.Interval) return FoldedDuck(new XCall("-", SqlType.Interval, [ToDuck(x, SqlType.Interval)], (_, v) => PostgreSqlDates.Add(SqlValue.Interval(0, 0, 0), v[0], -1, null)));
        if (!type.IsNumber) throw NoOperatorDuck("-", position, type);
        type = DuckDbText.Plain(type);
        if (type.IsFloat) return FoldedDuck(new XCall("-", type, [x], (_, v) => SqlValue.DblHigh(-v[0].AsDouble)));
        return FoldedDuck(new XCall("-", type, [x], (_, v) =>
        {
            try { return DuckDbText.Within(-v[0].AsDecimal, type, "", v[0], "", v[0]); }
            catch (DnpDbException) { throw Err.Make("22003", "Out of Range Error: Overflow in negation of numeric value!"); }
        }));
    }

    // ---- Lists

    private X ListDuck(ArrayExpr a, Scope scope)
    {
        var items = UnifyDuck([.. a.Items.Select(i => Bind(i, scope))], a.Pos, "list", out var type);
        return FoldedDuck(new XCall("LIST", SqlType.ArrayOf(type), items, (_, v) => SqlValue.Array((SqlValue[])v.Clone()), strict: false));
    }

    private X PartDuck(IndexExpr e, Scope scope)
    {
        var whole = Bind(e.E, scope);
        var type = DuckDbText.Plain(whole.Type);
        if (type.IsNull) return new XConst(SqlValue.Null, SqlType.Null);
        var list = type.Code == SqlTypeCode.Array;
        if (!list && !type.IsString) throw Err.Make("42804", $"Binder Error: Cannot extract field or element from a value of type {DuckDbText.NameOf(type)}", e.Pos);
        X from = Place(e.From) ?? new XConst(SqlValue.Int(1), SqlType.BigInt), to = Place(e.To) ?? new XConst(SqlValue.Int(long.MaxValue), SqlType.BigInt);
        if (!e.Slice)
            return FoldedDuck(new XCall("[]", list ? type.Element! : SqlType.VarChar, [whole, from], (_, v) =>
            {
                var n = v[1].Bits;
                var count = list ? v[0].AsArray.Length : v[0].AsString.Length;
                if (n < 0) n += count + 1;
                return n < 1 || n > count ? list ? SqlValue.Null : SqlValue.Str("") : list ? v[0].AsArray[n - 1] : SqlValue.Str(v[0].AsString[(int)(n - 1)].ToString());
            }));
        return FoldedDuck(new XCall("[:]", list ? type with { Length = -1 } : type, [whole, from, to], (_, v) =>
        {
            var count = list ? v[0].AsArray.Length : v[0].AsString.Length;
            long low = v[1].Bits, high = v[2].Bits;
            if (low < 0) low += count + 1;
            if (high < 0) high += count + 1;
            (low, high) = (Math.Max(1, low), Math.Min(count, high));
            if (list) return SqlValue.Array(low > high ? [] : v[0].AsArray[(int)(low - 1)..(int)high]);
            return SqlValue.Str(low > high ? "" : v[0].AsString[(int)(low - 1)..(int)high]);
        }));

        X? Place(Expr? p) => p == null ? null : ToDuck(Bind(p, scope), SqlType.BigInt);
    }

    private X AnyListDuck(AnyArrayExpr e, Scope scope)
    {
        X x = Bind(e.E, scope), list = Bind(e.Array, scope);
        if (list.Type.IsNull) return new XConst(SqlValue.Null, SqlType.Boolean);
        if (list.Type.Element is not { } element) throw Err.Make("42809", $"Binder Error: Cannot use {DuckDbText.NameOf(list.Type)} as a list", e.Pos);
        var slot = NewSlot();
        var op = Array.Find(Compares, c => c.Symbol == e.Op) is { Symbol: not null } known ? known.Op : throw Err.Syntax($"syntax error at or near \"{e.Op}\"", e.Pos);
        var (l, r) = MatchDuck(x, new XCol(slot, 0, element, "element"), e.Pos);
        return new XAnyElement(list, new XCmp(op, l, r), slot, e.All);
    }

    // ---- Names

    /// <summary>Words that are values where no column has their name.</summary>
    private X? WordDuck(ColumnExpr e, Scope scope)
    {
        if (e.Parts is not [var name]) return null;
        if (MergeAction != null && Same(name, "merge_action")) return MergeAction;
        var word = name.ToUpperInvariant();
        if (word is not ("CURRENT_DATE" or "CURRENT_TIME" or "CURRENT_TIMESTAMP" or "LOCALTIME" or "LOCALTIMESTAMP" or "CURRENT_USER" or "SESSION_USER" or "USER" or "CURRENT_ROLE" or "CURRENT_SCHEMA" or "CURRENT_CATALOG" or "CURRENT_DATABASE")) return null;
        return FunctionOf(new FunctionExpr(word, []) { Pos = e.Pos }, scope);
    }

    private static DnpDbException NoColumnDuck(ColumnExpr e, Scope? scope)
    {
        var any = false;
        for (var s = scope; s != null && e.Parts.Length == 1; s = s.Parent)
            if (s.Aliases?.Exists(a => string.Equals(a.Alias, e.Name, StringComparison.OrdinalIgnoreCase)) == true) return Err.Make("42703", $"Binder Error: Column \"{e.Name}\" referenced that exists in the SELECT clause - but this column cannot be referenced before it is defined", e.Pos);
        for (var s = scope; s != null; s = s.Parent)
        {
            any |= s.Sources.Count > 0;
            if (e.Parts.Length == 1 && s.Sources is [{ Alias: { } changed }, { Alias: "excluded" }]) return Err.Make("42703", $"Binder Error: Table \"{changed}\" does not have a column named \"{e.Name}\"", e.Pos);
            if (e.Parts.Length == 2 && s.Sources.Exists(f => string.Equals(f.Alias, e.Parts[^2], StringComparison.OrdinalIgnoreCase))) return Err.Make("42703", $"Binder Error: Table \"{e.Parts[^2]}\" does not have a column named \"{e.Name}\"", e.Pos);
        }
        if (e.Parts.Length > 1) return Err.Make("42P01", $"Binder Error: Referenced table \"{string.Join('.', e.Parts[..^1])}\" not found!", e.Pos);
        return Err.Make("42703", any ? $"Binder Error: Referenced column \"{e.Name}\" not found in FROM clause!" : $"Binder Error: Referenced column \"{e.Name}\" was not found because the FROM clause is missing", e.Pos);
    }

    private static DnpDbException AmbiguousDuck(ColumnExpr e, Scope s)
    {
        if (e.Parts.Length > 1) return Err.Make("42702", $"Binder Error: Ambiguous reference to table \"{e.Parts[^2]}\" (duplicate alias \"{e.Parts[^2]}\", explicitly alias one of the tables using \"AS my_alias\")", e.Pos);
        var twice = s.Sources.GroupBy(f => f.Alias, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1);
        var tables = s.Sources.Where(f => f.Alias != null && Array.Exists(f.Cols, c => string.Equals(c.Name, e.Name, StringComparison.OrdinalIgnoreCase))).Select(f => twice && f.Table is { } t ? $"'memory.{t.Schema}.{f.Alias}.{e.Name}'" : $"'{f.Alias}.{e.Name}'").ToList();
        return Err.Make("42702", $"Binder Error: Ambiguous reference to column name \"{e.Name}\" (use: {(tables.Count < 2 ? string.Concat(tables) : string.Join(", ", tables[..^1]) + " or " + tables[^1])})", e.Pos);
    }

    private X AtZoneDuck(AtZoneExpr z, Scope scope)
    {
        var x = Bind(z.E, scope);
        if (DuckDbText.IsText(x.Type) || x.Type.IsNull) x = ToDuck(x, DuckDbText.IsUnknown(x.Type) || x.Type.IsNull ? DuckDbText.Timestamp : throw NoMatch("timezone", [SqlType.VarChar, x.Type], z.Pos));
        if (x.Type.Code == SqlTypeCode.Date) x = ToDuck(x, DuckDbText.Timestamp);
        if (x.Type.Code is not (SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz)) throw NoMatch("timezone", [SqlType.VarChar, x.Type], z.Pos);
        var zone = z.Zone == null ? null : ToDuck(Bind(z.Zone, scope), SqlType.VarChar);
        var plain = x.Type.Code == SqlTypeCode.Timestamp;
        return new XCall("AT TIME ZONE", plain ? DuckDbText.TimestampTz : DuckDbText.Timestamp, zone == null ? [x] : [x, zone], (c, v) =>
        {
            var at = v.Length == 1 ? c.Zone : ZoneDuck(v[1].AsString);
            return plain ? PostgreSqlText.FromLocal(v[0].Bits, at) : SqlValue.Timestamp(PostgreSqlText.Local(v[0], at));
        });
    }

    public static TimeZoneInfo ZoneDuck(string name) => PostgreSqlDates.Zone(name) ?? throw Err.Make("22023", $"Not implemented Error: Unknown TimeZone '{name}'!");

    // ---- Aggregates

    private AggCall AggregateDuck(FunctionExpr f, Scope scope)
    {
        var args = f.Args.Select(a => PlainDuck(Bind(a, scope))).ToArray();
        var unknown = f.Args.Select(a => Bind(a, scope).Type).ToArray();
        var order = (f.WithinGroup ?? []).Select(o => Key(o, PlainDuck(Bind(o.E, scope)))).ToArray();
        SqlType type;
        Func<Accumulator>? own = null;
        var name = f.Name switch { "BOOL_AND" => "EVERY", "BOOL_OR" => "ANY", "STDDEV" => "STDDEV_SAMP", "VARIANCE" => "VAR_SAMP", "MEAN" => "AVG", "LISTAGG" or "GROUP_CONCAT" => "STRING_AGG", _ => f.Name };
        var called = (f.Called?.Name ?? f.Name).ToLowerInvariant();
        var one = args.Length > 0 ? args[0].Type : SqlType.Null;
        switch (name)
        {
            case "COUNT":
                if (!f.Star && args.Length != 1) { if (args.Length > 1) throw No(); return new AggCall("COUNT", [new XConst(SqlValue.Int(1), SqlType.Integer)], SqlType.BigInt) { Filter = f.Filter == null ? null : Truth(f.Filter, scope) }; }
                type = SqlType.BigInt;
                break;
            case "SUM":
                Need(1);
                if (one.Code == SqlTypeCode.Boolean) args[0] = ToDuck(args[0], one = SqlType.Integer);
                if (!one.IsNumber && !one.IsNull) throw No();
                type = one.IsFloat ? SqlType.Double : DuckDbText.IsDecimal(one) ? DuckDbText.Decimal(38, one.Scale) : one.Variant == Variant.Uhugeint ? SqlType.Double : one.IsNull ? SqlType.Double : DuckDbText.Hugeint;
                if (type.IsDecimal) own = () => new DuckSum(type);
                break;
            case "AVG":
                Need(1);
                if (one.Code == SqlTypeCode.Interval) { type = SqlType.Interval; own = () => new PgIntervals(true); break; }
                if (one.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.Time)
                {
                    if (one.Code == SqlTypeCode.Date) args[0] = ToDuck(args[0], one = DuckDbText.Timestamp);
                    type = one;
                    own = () => new DuckMeanTime(one);
                    break;
                }
                if (one.Code == SqlTypeCode.Boolean) args[0] = ToDuck(args[0], one = SqlType.Integer);
                if (!one.IsNumber && !one.IsNull) throw No();
                type = SqlType.Double;
                own = () => new DuckAverage();
                break;
            case "MIN" or "MAX" or "ANY_VALUE":
                Need(1);
                type = one;
                break;
            case "EVERY" or "ANY":
                Need(1);
                if (one.Code is not (SqlTypeCode.Boolean or SqlTypeCode.Null)) throw No();
                type = SqlType.Boolean;
                break;
            case "STDDEV_POP" or "STDDEV_SAMP" or "VAR_POP" or "VAR_SAMP":
                Need(1);
                if (!one.IsNumber && !one.IsNull) throw No();
                type = SqlType.Double;
                own = () => new DuckMoments(name);
                break;
            case "COVAR_POP" or "COVAR_SAMP" or "CORR":
                Need(2);
                if (Array.Exists(args, a => !a.Type.IsNumber && !a.Type.IsNull)) throw No();
                type = SqlType.Double;
                own = () => new PgMoments(name);
                break;
            case "STRING_AGG":
                if (args.Length is not (1 or 2)) throw No();
                args[0] = ToDuck(args[0], SqlType.VarChar);
                args = [args[0], args.Length == 2 ? ToDuck(args[1], SqlType.VarChar) : new XConst(SqlValue.Str(","), SqlType.VarChar)];
                type = SqlType.VarChar;
                own = () => new DuckJoined();
                break;
            default: throw Err.Unsupported(f.Name, f.Pos);
        }
        return new AggCall(name, args, type) { Distinct = f.Distinct && name is not ("MIN" or "MAX"), Filter = f.Filter == null ? null : Truth(f.Filter, scope), Order = order, Own = own };

        void Need(int n) { if (args.Length != n || f.Star) throw No(); if (Array.Exists(unknown, DuckDbText.IsUnknown) && name is not ("MIN" or "MAX" or "ANY_VALUE")) throw NoBest(called, unknown, f.Pos); }
        DnpDbException No() => NoMatch(called, unknown, f.Pos);
    }
}
