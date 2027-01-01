using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// The functions of DuckDB. Each one says what it takes, and a call goes to the one whose conversions cost least, by DuckDB's own table.
/// </summary>
internal static partial class DuckDbFunctions
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private enum Pseudo : byte { None, Any, Element, List }
    private readonly record struct Slot(SqlType Type, Pseudo Pseudo);
    internal delegate SqlValue Body(Ctx c, SqlValue[] v, SqlType[] t);

    private sealed record Function(string Name, Slot[] Params, int Min, bool Variadic, Slot Result, Body Run)
    {
        public bool Strict { get; init; } = true;
        public bool Volatile { get; init; }
        public Slot At(int i) => Params[Math.Min(i, Params.Length - 1)];
        public bool Takes(int n) => n >= Min && (Variadic || n <= Params.Length);
    }

    private static readonly Dictionary<string, List<Function>> All = [];

    static DuckDbFunctions()
    {
        Numbers();
        Strings();
        Dates();
        Others();
        Lists();
        Texts();
        MoreDates();
        Jsons();
    }

    public static IEnumerable<(string Name, string Type)> Listed => All.Keys.Select(n => (n.ToLowerInvariant(), "scalar")).Concat(Binder.AggregatesOfDuck.Select(n => (n.ToLowerInvariant(), "aggregate")))
        .Concat(new[] { "range", "generate_series", "unnest", "repeat", "repeat_row", "json_each", "json_tree" }.Select(n => (n, "table"))).OrderBy(f => f.Item1, StringComparer.Ordinal);

    public static bool Has(string name) => All.ContainsKey(name);

    // name/other name(type, type|optional, ...variadic) result
    private static void Add(string signature, Body run, bool strict = true, bool isVolatile = false)
    {
        int open = signature.IndexOf('('), close = signature.LastIndexOf(')');
        var inside = signature[(open + 1)..close];
        var required = inside.Split('|')[0];
        var variadic = inside.Contains("...");
        var slots = inside.Replace("...", "").Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Read).ToArray();
        var min = variadic && !inside.Contains('|') ? slots.Length : required.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        var result = Read(signature[(close + 1)..].Trim());
        foreach (var name in open == 0 || signature[0] == '/' ? [signature[..open]] : signature[..open].Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var key = name.ToUpperInvariant();
            if (!All.TryGetValue(key, out var list)) All[key] = list = [];
            list.Add(new Function(key, slots, min, variadic, result, run) { Strict = strict, Volatile = isVolatile });
        }

        static Slot Read(string s) => s switch
        {
            "any" => new(SqlType.Null, Pseudo.Any),
            "T" => new(SqlType.Null, Pseudo.Element),
            "T[]" => new(SqlType.Null, Pseudo.List),
            _ when s.EndsWith("[]") => new(SqlType.ArrayOf(Of(s[..^2])), Pseudo.None),
            _ => new(Of(s), Pseudo.None)
        };

        static SqlType Of(string s) => s switch
        {
            "varchar" => SqlType.VarChar, "tinyint" => SqlType.TinyInt, "smallint" => SqlType.SmallInt, "integer" => SqlType.Integer, "bigint" => SqlType.BigInt, "hugeint" => DuckDbText.Hugeint, "ubigint" => DuckDbText.Ubigint,
            "double" => SqlType.Double, "float" => SqlType.Real, "decimal" => SqlType.Numeric, "boolean" => SqlType.Boolean, "date" => SqlType.Date, "time" => DuckDbText.Time, "timestamp" => DuckDbText.Timestamp,
            "timestamptz" => DuckDbText.TimestampTz, "interval" => SqlType.Interval, "uuid" => SqlType.Uuid, "blob" => SqlType.Blob, "bit" => DuckDbText.Bit, "json" => SqlType.Json, _ => throw Err.Internal(s)
        };
    }

    private static void Add(string signature, Func<SqlValue[], SqlValue> run, bool strict = true) => Add(signature, (_, v, _) => run(v), strict);

    // ---- Finding the function

    // What an implicit conversion to a type costs
    private static int To(SqlType t) => t.Code switch
    {
        SqlTypeCode.BigInt => 101, SqlTypeCode.Integer when t.Variant == Variant.None => 102, SqlTypeCode.Numeric when t.Variant == Variant.Hugeint => 103, SqlTypeCode.Double => 104, SqlTypeCode.Numeric when t.Variant == Variant.None => 105,
        SqlTypeCode.Timestamp => t.Scale switch { 7 => 119, 6 => 120, 3 => 122, _ => 123 }, SqlTypeCode.TimestampTz => 121, SqlTypeCode.VarChar when t.Variant == Variant.None => 149, SqlTypeCode.Array => 160, _ => 110
    };

    private static readonly Dictionary<string, string> Widens = new()
    {
        ["TINYINT"] = "SMALLINT INTEGER BIGINT HUGEINT FLOAT DOUBLE DECIMAL", ["SMALLINT"] = "INTEGER BIGINT HUGEINT FLOAT DOUBLE DECIMAL", ["INTEGER"] = "BIGINT HUGEINT FLOAT DOUBLE DECIMAL", ["BIGINT"] = "FLOAT DOUBLE HUGEINT DECIMAL",
        ["UTINYINT"] = "USMALLINT UINTEGER UBIGINT SMALLINT INTEGER BIGINT FLOAT DOUBLE UHUGEINT HUGEINT DECIMAL", ["USMALLINT"] = "UINTEGER UBIGINT INTEGER BIGINT FLOAT DOUBLE UHUGEINT HUGEINT DECIMAL",
        ["UINTEGER"] = "UBIGINT BIGINT FLOAT DOUBLE UHUGEINT HUGEINT DECIMAL", ["UBIGINT"] = "FLOAT DOUBLE UHUGEINT HUGEINT DECIMAL", ["HUGEINT"] = "FLOAT DOUBLE DECIMAL", ["UHUGEINT"] = "FLOAT DOUBLE DECIMAL", ["FLOAT"] = "DOUBLE", ["DECIMAL"] = "FLOAT DOUBLE",
        ["DATE"] = "TIMESTAMP TIMESTAMP WITH TIME ZONE TIMESTAMP_S TIMESTAMP_MS TIMESTAMP_NS", ["TIMESTAMP"] = "TIMESTAMP_NS TIMESTAMP WITH TIME ZONE", ["TIMESTAMP_S"] = "TIMESTAMP TIMESTAMP_MS TIMESTAMP_NS", ["TIMESTAMP_MS"] = "TIMESTAMP TIMESTAMP_NS", ["TIMESTAMP_NS"] = "TIMESTAMP"
    };

    private static string Plain(SqlType t) => DuckDbText.IsDecimal(t) ? "DECIMAL" : DuckDbText.NameOf(t);

    /// <summary>What it costs to convert without being asked; -1 when it is not done.</summary>
    public static int Cost(SqlType from, SqlType to)
    {
        if (from.IsNull) return To(to);
        if (DuckDbText.IsUnknown(from)) return DuckDbText.IsText(to) ? 1 : 20;
        if (DuckDbText.IsLiteral(from)) return DuckDbText.IsWhole(to) ? DuckDbText.Beside(from, to) == to ? to == SqlType.Integer ? 0 : To(to) - 90 : -1 : to.IsNumber ? To(to) : -1;
        string a = Plain(from), b = Plain(to);
        if (a == b) return 0;
        if (from.Element is { } x && to.Element is { } y) return Cost(x, y) is >= 0 and var inner ? inner + (from.Length == to.Length ? 0 : 1) : -1;
        if (from.Code == SqlTypeCode.Enum && DuckDbText.IsText(to)) return 1;
        if (from.Code == SqlTypeCode.Json && DuckDbText.IsText(to)) return 1;
        return Widens.TryGetValue(a, out var all) && (b == "TIMESTAMP" ? a is "DATE" or "TIMESTAMP_S" or "TIMESTAMP_MS" or "TIMESTAMP_NS" : $" {all} ".Contains($" {b} ")) ? To(to) : -1;
    }

    private static DnpDbException NoMatch(string name, SqlType[] types, int position) =>
        Err.Make("42883", $"Binder Error: No function matches the given name and argument types '{name}({string.Join(", ", types.Select(t => DuckDbText.NameOf(t, true)))})'. You might need to add explicit type casts.", position);

    private static Function Choose(FunctionExpr f, string name, SqlType[] types)
    {
        if (!All.TryGetValue(f.Name, out var list)) throw Missing(name, f.Pos);
        var (best, cost, several) = ((Function?)null, int.MaxValue, false);
        foreach (var x in list)
        {
            if (!x.Takes(types.Length)) continue;
            var sum = 0;
            for (var i = 0; i < types.Length && sum >= 0; i++)
            {
                var p = x.At(i);
                var one = p.Pseudo switch { Pseudo.Any or Pseudo.Element => 0, Pseudo.List => DuckDbText.IsList(types[i]) || types[i].IsNull ? 0 : DuckDbText.IsUnknown(types[i]) ? 20 : -1, _ => Cost(types[i], p.Type) };
                sum = one < 0 ? -1 : sum + one;
            }
            if (sum < 0 || sum > cost) continue;
            several = sum == cost;
            (best, cost) = (x, sum);
        }
        if (best == null) throw NoMatch(name, types, f.Pos);
        // NULL alone does not choose, and need not
        if (several && !Array.Exists(types, t => t.IsNull))
            throw Err.Make("42725", $"Binder Error: Could not choose a best candidate function for the function call \"{name}({string.Join(", ", types.Select(t => DuckDbText.NameOf(t, true)))})\". In order to select one, please add explicit type casts.", f.Pos);
        return best;
    }

    public static DnpDbException Missing(string name, int position) => Err.Make("42883", $"Catalog Error: Scalar Function with name {name} does not exist!", position);

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        var name = f.Called?.Name.ToLowerInvariant() ?? f.Name.ToLowerInvariant();
        if (Special(b, f, name, a) is { } special) return special;
        if (!All.ContainsKey(f.Name)) return IsIso(f.Name) ? null : throw Missing(name, f.Pos);
        var types = Array.ConvertAll(a, x => x.Type);
        var chosen = Choose(f, name, types);
        // The elements of all lists are of one type
        var element = SqlType.Null;
        for (var i = 0; i < a.Length; i++)
        {
            var p = chosen.At(i).Pseudo;
            if (p is not (Pseudo.Element or Pseudo.List) || types[i].IsNull) continue;
            var one = p == Pseudo.List ? types[i].Element ?? SqlType.VarChar : types[i];
            element = DuckDbText.Common(element, one) ?? throw Err.Make("42804", $"Binder Error: {name}: Cannot match element of type '{DuckDbText.NameOf(types[^1], true)}' in a list of type '{DuckDbText.NameOf(types[0], true)}' - an explicit cast is required", f.Pos);
        }
        element = DuckDbText.Plain(element);
        for (var i = 0; i < a.Length; i++)
            a[i] = chosen.At(i) switch
            {
                { Pseudo: Pseudo.Any } => b.ToDuck(a[i], DuckDbText.Plain(types[i])),
                { Pseudo: Pseudo.Element } => b.ToDuck(a[i], element),
                { Pseudo: Pseudo.List } => b.ToDuck(a[i], SqlType.ArrayOf(element)),
                // Any DECIMAL will do
                var p => DuckDbText.IsDecimal(p.Type) && p.Type == SqlType.Numeric ? DuckDbText.IsDecimal(types[i]) || types[i].IsNull ? a[i] : b.ToDuck(a[i], DuckDbText.AsDecimal(types[i])) : b.ToDuck(a[i], p.Type)
            };
        var given = Array.ConvertAll(a, x => x.Type);
        var run = chosen.Run;
        var type = chosen.Result.Pseudo switch { Pseudo.Element => element, Pseudo.List => SqlType.ArrayOf(element), Pseudo.Any => given[0], _ => chosen.Result.Type };
        return Binder.FoldedDuck(new XCall(f.Name, type, a, (c, v) => run(c, v, given), chosen.Strict, chosen.Volatile));
    }

    // Functions of ISO SQL that DuckDB does not know, and that EF Core writes
    private static bool IsIso(string name) => name is "CHAR_LENGTH" or "LOCATE" or "PARAMETER" or "BITAND" or "BITOR" or "BITXOR" or "BITNOT" or "ROUND_HALF_EVEN" or "BTRIM" or "RANDOM_UUID" or "RAND" or "ISO_INTERVAL";

    // ---- Those whose type depends on more than the types of their arguments

    private static X? Special(Binder b, FunctionExpr f, string name, X[] a)
    {
        if ((Nested(b, f, name, a) ?? Json(b, f, name, a) ?? Date(b, f, name, a) ?? More(b, f, name, a)) is { } other) return other;
        string Text() => DuckDbWriter.Write(f);
        switch (f.Name)
        {
            case "POSITION" when a is [{ Type.IsBinary: true }, { Type.IsBinary: true }]: return new XCall("POSITION", SqlType.BigInt, a, (_, v) => v[0].IsNull || v[1].IsNull ? SqlValue.Null : SqlValue.Int(v[0].AsBytes.AsSpan().IndexOf(v[1].AsBytes) + 1));
            // (a - b) DAY TO SECOND, which ISO SQL has also for times
            case "ISO_INTERVAL" when a is [{ Type.Code: SqlTypeCode.Time }, { Type.Code: SqlTypeCode.Time }]: return new XCall("ISO_INTERVAL", SqlType.Interval, a, (_, v) => SqlValue.Interval(0, 0, v[0].Bits - v[1].Bits));
            case "ISO_INTERVAL" when a.Length == 2: return b.ArithmeticDuck("-", a[0].Type.Code == SqlTypeCode.Date ? b.ToDuck(a[0], DuckDbText.Timestamp) : a[0], a[1], f.Pos, () => "-");
            case "ISO_INTERVAL" when a is [{ Type.Code: SqlTypeCode.Interval }]: return a[0];
            case "+" when a.Length == 1:
                if (!a[0].Type.IsNumber && !a[0].Type.IsNull) throw a[0].Type is var t && DuckDbText.IsUnknown(t) ? Best() : NoMatch(name, [a[0].Type], f.Pos);
                return b.ToDuck(a[0], DuckDbText.Plain(a[0].Type));
            case "%" or "//" when a.Length == 2: return b.ArithmeticDuck(f.Name, a[0], a[1], f.Pos, Text);
            case "ADD" or "SUBTRACT" or "MULTIPLY" or "DIVIDE" or "MOD" when a.Length == 2:
                return b.ArithmeticDuck(f.Name switch { "ADD" => "+", "SUBTRACT" => "-", "MULTIPLY" => "*", "DIVIDE" => "//", _ => "%" }, a[0], a[1], f.Pos, Text);
            case "COALESCE" or "IFNULL":
            {
                if (a.Length == 0 || f.Name == "IFNULL" && a.Length != 2) throw Err.Syntax("Wrong number of arguments to IFNULL.", f.Pos);
                var all = Together(b, a, f.Pos, "COALESCE operator", out var type);
                return new XCoalesce(all, type);
            }
            case "NULLIF" when a.Length == 2:
            {
                var (l, r) = (a[0], a[1]);
                var same = b.Compare(BinOp.Eq, l, r, f.Pos);
                var type = DuckDbText.Plain(l.Type);
                return new XCase([(same, new XConst(SqlValue.Null, type))], b.ToDuck(l, type), type);
            }
            case "GREATEST" or "LEAST":
            {
                if (a.Length == 0) throw NoMatch(name, [], f.Pos);
                for (var i = 1; i < a.Length; i++)
                    if (DuckDbText.Common(a[0].Type, a[i].Type) == null) throw Err.Make("42804", $"Binder Error: Cannot combine types of {DuckDbText.NameOf(a[0].Type, true)} and {DuckDbText.NameOf(a[i].Type, true)} - an explicit cast is required", f.Pos);
                var all = Together(b, a, f.Pos, name, out var type);
                var sign = f.Name == "GREATEST" ? 1 : -1;
                return Binder.FoldedDuck(new XCall(f.Name, type, all, (_, v) =>
                {
                    var best = SqlValue.Null;
                    foreach (var x in v) if (!x.IsNull && (best.IsNull || SqlValue.Compare(x, best) * sign > 0)) best = x;
                    return best;
                }, strict: false));
            }
            case "SETSEED" when a.Length == 1: return new XConst(SqlValue.Null, SqlType.Null);
            case "CONCAT" when Array.Exists(a, x => x.Type.Code == SqlTypeCode.Array):
                if (!Array.TrueForAll(a, x => DuckDbText.IsList(x.Type) || x.Type.IsNull))
                    throw Err.Make("42804", $"Binder Error: Cannot concatenate types {string.Join(", ", a[..^1].Select(x => DuckDbText.NameOf(DuckDbText.Plain(x.Type))))} and {DuckDbText.NameOf(DuckDbText.Plain(a[^1].Type))} - an explicit cast is required", f.Pos);
                return Bind(b, f with { Name = "LIST_CONCAT" }, a);
            case "TYPEOF" when a.Length == 1: return new XConst(SqlValue.Str(DuckDbText.NameOf(DuckDbText.Plain(a[0].Type))), SqlType.VarChar);
            case "ABS" or "@" when a is [{ Type: { IsNumber: true } n }]:
            {
                n = DuckDbText.Plain(n);
                return Binder.FoldedDuck(new XCall("ABS", n, a, (_, v) => n.IsFloat ? SqlValue.DblHigh(Math.Abs(v[0].AsDouble)) : Of(Math.Abs(v[0].AsDecimal), n, $"Overflow on abs({v[0].AsDecimal})")));
            }
            case "ROUND" or "FLOOR" or "CEIL" or "CEILING" or "TRUNC" or "ROUND_EVEN" when a.Length is 1 or 2 && a[0].Type.IsNumber: return a.Length == 2 && a[1].Type.IsNull ? new XConst(SqlValue.Null, SqlType.Null) : Rounded(b, f, name, a);
            case "ROUND" or "FLOOR" or "CEIL" or "CEILING" or "TRUNC" or "ROUND_EVEN":
            {
                var down = f.Name is "FLOOR" or "CEIL" or "CEILING";
                if (a.Length == 1 && DuckDbText.IsUnknown(a[0].Type) && f.Name != "ROUND_EVEN") throw Best();
                if (a.Length == 0 || a.Length > (down ? 1 : 2) || !a[0].Type.IsNull || a.Length == 1 && f.Name == "ROUND_EVEN") throw NoMatch(name, Array.ConvertAll(a, x => x.Type), f.Pos);
                return new XConst(SqlValue.Null, down ? SqlType.Double : SqlType.BigInt);
            }
            case "GETVARIABLE" when a is [XConst { Value: { IsNull: false } variable }]: return b.VariableDuck(variable.AsString);
            case "CURRENT_SETTING" when a is [XConst { Value: { IsNull: false } setting }]:
            {
                var key = setting.AsString.ToLowerInvariant();
                var type = Session.TypeOfSetting(key) ?? throw Err.Make("42704", $"Catalog Error: unrecognized configuration parameter \"{setting.AsString}\"", f.Pos);
                return new XCall($"CURRENT_SETTING {key}", type, [], (c, _) => c.Session.SettingDuck(key) is { } s ? DuckDbText.Read(s, type, null) : SqlValue.Null, true, true);
            }
            case "~~" or "!~~" or "LIKE_ESCAPE" or "NOT_LIKE_ESCAPE" when Texts(a):
            {
                X like = new XLike(b.ToDuck(a[0], SqlType.VarChar), b.ToDuck(a[1], SqlType.VarChar), a.Length == 3 ? b.ToDuck(a[2], SqlType.VarChar) : null, false, b.Dialect);
                return f.Name is "~~" or "LIKE_ESCAPE" ? like : XUnary.Not(like);
            }
            case "~~*" or "!~~*" or "ILIKE_ESCAPE" or "NOT_ILIKE_ESCAPE" when Texts(a):
            {
                X like = new XLike(Lower(a[0]), Lower(a[1]), a.Length == 3 ? b.ToDuck(a[2], SqlType.VarChar) : null, false, b.Dialect);
                return f.Name is "~~*" or "ILIKE_ESCAPE" ? like : XUnary.Not(like);
            }
        }
        return null;

        X Lower(X x) => Binder.FoldedDuck(new XCall("LOWER", SqlType.VarChar, [b.ToDuck(x, SqlType.VarChar)], (_, v) => SqlValue.Str(v[0].AsString.ToLowerInvariant())));
        bool Texts(X[] xs) => Array.TrueForAll(xs, x => DuckDbText.IsText(x.Type) || x.Type.IsNull || x.Type.Code == SqlTypeCode.Enum) ? true : throw NoMatch(name, Array.ConvertAll(xs, x => x.Type), f.Pos);
        DnpDbException Best() => Err.Make("42725", $"Binder Error: Could not choose a best candidate function for the function call \"{name}({DuckDbText.NameOf(a[0].Type, true)})\". In order to select one, please add explicit type casts.", f.Pos);
    }

    private static X[] Together(Binder b, X[] a, int position, string where, out SqlType type)
    {
        type = SqlType.Null;
        foreach (var x in a) type = DuckDbText.Common(type, x.Type) ?? throw Err.Make("42804", $"Binder Error: Cannot mix values of type {DuckDbText.NameOf(type, true)} and {DuckDbText.NameOf(x.Type, true)} in {where} - an explicit cast is required", position);
        var t = type = DuckDbText.Plain(type);
        return Array.ConvertAll(a, x => t.IsNull ? x : b.ToDuck(x, t));
    }

    private static SqlValue Of(decimal d, SqlType type, string error)
    {
        try { return DuckDbText.Within(d, type, "", default, "", default); }
        catch (DnpDbException) { throw Err.Make("22003", "Out of Range Error: " + error); }
    }

    // round(DECIMAL(4,3), 2) is a DECIMAL(4,2)
    private static X Rounded(Binder b, FunctionExpr f, string name, X[] a)
    {
        var type = DuckDbText.Plain(a[0].Type);
        var how = f.Name switch { "FLOOR" => MidpointRounding.ToNegativeInfinity, "CEIL" or "CEILING" => MidpointRounding.ToPositiveInfinity, "TRUNC" => MidpointRounding.ToZero, "ROUND_EVEN" => MidpointRounding.ToEven, _ => MidpointRounding.AwayFromZero };
        if (a.Length == 2 && Cost(a[1].Type, SqlType.Integer) < 0 || a.Length == 2 && f.Name is "FLOOR" or "CEIL" or "CEILING" && a.Length == 2) throw NoMatch(name, Array.ConvertAll(a, x => x.Type), f.Pos);
        if (a.Length == 2) a[1] = b.ToDuck(a[1], SqlType.Integer);
        if (type.IsFloat)
            return Binder.FoldedDuck(new XCall(f.Name, type, a, (_, v) =>
            {
                var d = v[0].AsDouble;
                if (v.Length == 1 || v[1].Bits == 0) return SqlValue.DblHigh(Math.Round(d, how));
                var factor = Math.Pow(10, Math.Abs(v[1].Bits));
                var r = v[1].Bits > 0 ? Math.Round(d * factor, how) / factor : Math.Round(d / factor, how) * factor;
                return SqlValue.DblHigh(double.IsFinite(r) ? type.Code == SqlTypeCode.Real ? (float)r : r : d);
            }));
        if (!DuckDbText.IsDecimal(type) && f.Name is "FLOOR" or "CEIL" or "CEILING") return b.ToDuck(a[0], SqlType.Double);
        if (!DuckDbText.IsDecimal(type))
            return Binder.FoldedDuck(new XCall(f.Name, type, a, (_, v) =>
            {
                if (v.Length == 1 || v[1].Bits >= 0) return v[0];
                if (v[1].Bits < -28) return SqlValue.Int(0);
                var factor = Convert.Power10((int)-v[1].Bits);
                return Of(decimal.Round(v[0].AsDecimal / factor, how) * factor, type, "Overflow in round");
            }));
        var places = a.Length == 1 ? 0 : a[1] is XConst { Value: { IsNull: false, Bits: var n } } ? (int)n : a[1].Type.IsNull ? 0 : throw Err.Unsupported("ROUND(DECIMAL, INTEGER) with non-constant precision", f.Pos);
        if (places >= type.Scale) return a[0];
        var result = DuckDbText.Decimal(places < 0 ? type.Length : Math.Max(type.Length, 1), Math.Max(places, 0));
        if (a.Length == 1) result = DuckDbText.Decimal(type.Length, 0);
        return Binder.FoldedDuck(new XCall(f.Name, result, [a[0]], (_, v) =>
        {
            var d = v[0].AsDecimal;
            if (places >= 0) return Of(Convert.Rescale(decimal.Round(d, places, how), places), result, "Overflow in round");
            var factor = Convert.Power10(-places);
            return Of(decimal.Round(d / factor, how) * factor, result, "Overflow in round");
        }));
    }

    // ---- Numbers

    private static void Numbers()
    {
        foreach (var t in new[] { "tinyint", "smallint", "integer", "bigint", "hugeint", "ubigint" })
        {
            Add($"&({t},{t}) {t}", (_, v, _) => Bits(v, (a, b) => a & b));
            Add($"|({t},{t}) {t}", (_, v, _) => Bits(v, (a, b) => a | b));
            Add($"xor({t},{t}) {t}", (_, v, _) => Bits(v, (a, b) => a ^ b));
            Add($"~({t}) {t}", v => v[0].Kind == Kind.Integer ? SqlValue.Int(~v[0].Bits) : SqlValue.Dec(-v[0].AsDecimal - 1));
            Add($"<<({t},{t}) {t}", (_, v, types) => ShiftLeft(v, types[0]));
            Add($">>({t},{t}) {t}", v => v[1].AsDecimal is < 0 or >= 128 ? SqlValue.Int(0) : v[0].Kind == Kind.Integer ? SqlValue.Int(v[1].Bits > 63 ? 0 : v[0].Bits >> (int)v[1].Bits) : SqlValue.Dec((decimal)((Int128)v[0].AsDecimal >> (int)v[1].AsDecimal)));
        }
        Add("factorial(integer) hugeint", v =>
        {
            decimal d = 1;
            try { for (var i = 2; i <= v[0].Bits; i++) d *= i; }
            catch (OverflowException) { throw Err.Make("22003", "Out of Range Error: Value out of range"); }
            return SqlValue.Dec(d);
        });
        foreach (var name in new[] { "^", "**", "pow", "power" }) Add($"{name}(double,double) double", v => SqlValue.DblHigh(Math.Pow(v[0].AsDouble, v[1].AsDouble)));
        Real("sqrt", x => x < 0 ? throw Err.Make("2201F", "Out of Range Error: cannot take square root of a negative number") : Math.Sqrt(x));
        Real("cbrt", PostgreSqlMath.Cbrt); Real("exp", Math.Exp); Real("sin", Math.Sin); Real("cos", Math.Cos); Real("tan", Math.Tan); Real("asin", Math.Asin); Real("acos", Math.Acos); Real("atan", Math.Atan);
        Real("sinh", Math.Sinh); Real("cosh", Math.Cosh); Real("tanh", Math.Tanh); Real("asinh", Math.Asinh); Real("acosh", Math.Acosh); Real("atanh", Math.Atanh); Real("cot", x => 1 / Math.Tan(x));
        Real("degrees", x => x * (180 / Math.PI)); Real("radians", x => x * (Math.PI / 180));
        Real("ln", x => Math.Log(Positive(x))); Real("log log10", x => Math.Log10(Positive(x))); Real("log2", x => Math.Log2(Positive(x)));
        Add("log(double,double) double", v => SqlValue.DblHigh(Math.Log10(Positive(v[1].AsDouble)) / Math.Log10(Positive(v[0].AsDouble))));
        Add("atan2(double,double) double", v => SqlValue.DblHigh(Math.Atan2(v[0].AsDouble, v[1].AsDouble)));
        Add("pi() double", _ => SqlValue.DblHigh(Math.PI));
        Add("fdiv(double,double) double", v => SqlValue.DblHigh(Math.Floor(v[0].AsDouble / v[1].AsDouble)));
        Add("fmod(double,double) double", v => SqlValue.DblHigh(v[0].AsDouble - Math.Floor(v[0].AsDouble / v[1].AsDouble) * v[1].AsDouble));
        foreach (var t in new[] { "bigint", "hugeint", "double", "decimal" }) Add($"sign({t}) tinyint", v => SqlValue.Int(v[0].Kind == Kind.Double ? double.IsNaN(v[0].AsDouble) ? 0 : Math.Sign(v[0].AsDouble) : Math.Sign(v[0].AsDecimal)));
        Add("isnan(double) boolean", v => SqlValue.Bool(double.IsNaN(v[0].AsDouble)));
        Add("isinf(double) boolean", v => SqlValue.Bool(double.IsInfinity(v[0].AsDouble)));
        Add("isfinite(double) boolean", v => SqlValue.Bool(double.IsFinite(v[0].AsDouble)));
        Add("random() double", (_, _, _) => SqlValue.DblHigh(Random.Shared.NextDouble()), true, true);

        static void Real(string name, Func<double, double> f) => Add($"{name}(double) double", v => SqlValue.DblHigh(f(v[0].AsDouble)));
        static double Positive(double x) => x > 0 ? x : throw Err.Make("2201E", x == 0 ? "Out of Range Error: cannot take logarithm of zero" : "Out of Range Error: cannot take logarithm of a negative number");
        static SqlValue Bits(SqlValue[] v, Func<Int128, Int128, Int128> f) => v[0].Kind == Kind.Integer && v[1].Kind == Kind.Integer ? SqlValue.Int((long)f(v[0].Bits, v[1].Bits)) : SqlValue.Dec((decimal)f((Int128)v[0].AsDecimal, (Int128)v[1].AsDecimal));
        static SqlValue ShiftLeft(SqlValue[] v, SqlType t)
        {
            var (a, n) = ((Int128)v[0].AsDecimal, v[1].AsDecimal);
            if (a < 0) throw Err.Make("22003", $"Out of Range Error: Cannot left-shift negative number {a}");
            if (n < 0) throw Err.Make("22003", $"Out of Range Error: Cannot left-shift by negative number {n}");
            if (n >= 100) return a == 0 ? SqlValue.Int(0) : throw Err.Make("22003", $"Out of Range Error: Left-shift value {n} is out of range");
            return Of((decimal)(a << (int)n), t, $"Overflow in left shift ({a} << {n})");
        }
    }

    // ---- Strings

    private static void Strings()
    {
        Add("length len char_length character_length(varchar) bigint", v => SqlValue.Int(Count(v[0].AsString)));
        Add("length(bit) bigint", v => SqlValue.Int(v[0].AsString.Length));
        Add("strlen(varchar) bigint", v => SqlValue.Int(Encoding.UTF8.GetByteCount(v[0].AsString)));
        Add("octet_length(blob) bigint", v => SqlValue.Int(v[0].AsBytes.Length));
        Add("lower lcase(varchar) varchar", v => SqlValue.Str(v[0].AsString.ToLowerInvariant()));
        Add("upper ucase(varchar) varchar", v => SqlValue.Str(v[0].AsString.ToUpperInvariant().Replace('ß', 'ẞ')));
        Trim("trim", s => s.Trim(' '), (s, c) => s.Trim(c));
        Trim("ltrim", s => s.TrimStart(' '), (s, c) => s.TrimStart(c));
        Trim("rtrim", s => s.TrimEnd(' '), (s, c) => s.TrimEnd(c));
        Add("substring substr(varchar,bigint|bigint) varchar", v => SqlValue.Str(Part(v[0].AsString, v[1].Bits, v.Length == 3 ? v[2].Bits : null)));
        Add("position strpos instr(varchar,varchar) bigint", v => SqlValue.Int(v[0].AsString.IndexOf(v[1].AsString, StringComparison.Ordinal) + 1));
        Add("left(varchar,bigint) varchar", v => SqlValue.Str(v[1].Bits >= 0 ? Part(v[0].AsString, 1, v[1].Bits) : Part(v[0].AsString, 1, Math.Max(0, Count(v[0].AsString) + v[1].Bits))));
        Add("right(varchar,bigint) varchar", v => SqlValue.Str(v[1].Bits >= 0 ? Part(v[0].AsString, Math.Max(1, Count(v[0].AsString) - v[1].Bits + 1), null) : Part(v[0].AsString, 1 - v[1].Bits, null)));
        Add("replace(varchar,varchar,varchar) varchar", v => SqlValue.Str(v[1].AsString.Length == 0 ? v[0].AsString : v[0].AsString.Replace(v[1].AsString, v[2].AsString)));
        Add("concat(...any) varchar", (c, v, t) => SqlValue.Str(string.Concat(v.Select((x, i) => x.IsNull ? "" : DuckDbText.Write(x, t[i], c.Zone)))), false);
        Add("starts_with ^@(varchar,varchar) boolean", v => SqlValue.Bool(v[0].AsString.StartsWith(v[1].AsString, StringComparison.Ordinal)));
        Add("~~~(varchar,varchar) boolean", v => SqlValue.Bool(DuckDbText.Expression(Glob(v[1].AsString)).IsMatch(v[0].AsString)));
        Add("regexp_full_match(varchar,varchar|varchar) boolean", v => SqlValue.Bool(DuckDbText.Expression($"^(?:{v[1].AsString})$", v.Length == 3 ? v[2].AsString : null).IsMatch(v[0].AsString)));
        Add("regexp_matches ~(varchar,varchar|varchar) boolean", v => SqlValue.Bool(DuckDbText.Expression(v[1].AsString, v.Length == 3 ? v[2].AsString : null).IsMatch(v[0].AsString)));
        Add("!~(varchar,varchar) boolean", v => SqlValue.Bool(!DuckDbText.Expression(v[1].AsString).IsMatch(v[0].AsString)));

        static void Trim(string name, Func<string, string> blanks, Func<string, char[], string> those)
        {
            Add($"{name}(varchar) varchar", v => SqlValue.Str(blanks(v[0].AsString)));
            Add($"{name}(varchar,varchar) varchar", v => SqlValue.Str(v[1].AsString.Length == 0 ? v[0].AsString : those(v[0].AsString, v[1].AsString.ToCharArray())));
        }
    }

    /// <summary>Characters, not the halves that .NET makes of some.</summary>
    public static int Count(string s)
    {
        var n = s.Length;
        foreach (var c in s) if (char.IsLowSurrogate(c)) n--;
        return n;
    }

    // From the end for a negative start
    public static string Part(string s, long start, long? length)
    {
        long count = Count(s), from = start > 0 ? start - 1 : start < 0 ? count + start : 0;
        var to = length == null ? count : start == 0 ? length.Value - 1 : from + length.Value;
        if (length < 0) (from, to) = (to, from);
        (from, to) = (Math.Clamp(from, 0, count), Math.Clamp(to, 0, count));
        if (from >= to) return "";
        if (count == s.Length) return s[(int)from..(int)to];
        var info = s.EnumerateRunes().Skip((int)from).Take((int)(to - from));
        return string.Concat(info.Select(r => r.ToString()));
    }

    // *.[ch] as a regular expression
    private static string Glob(string pattern)
    {
        var sb = new StringBuilder("(?s)^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == '*') sb.Append(".*");
            else if (c == '?') sb.Append('.');
            else if (c == '\\' && i + 1 < pattern.Length) sb.Append(System.Text.RegularExpressions.Regex.Escape(pattern[++i].ToString()));
            else if (c == '[' && pattern.IndexOf(']', i + 2 <= pattern.Length ? i + 2 : i) is > 0 and var end)
            {
                var inside = pattern[(i + 1)..end];
                sb.Append('[').Append(inside[0] == '!' ? "^" + inside[1..].Replace("\\", "\\\\").Replace("[", "\\[") : inside.Replace("\\", "\\\\").Replace("[", "\\[").Replace("^", "\\^")).Append(']');
                i = end;
            }
            else sb.Append(System.Text.RegularExpressions.Regex.Escape(c.ToString()));
        }
        return sb.Append('$').ToString();
    }

    // ---- Dates

    private static void Dates()
    {
        Add("now get_current_timestamp transaction_timestamp current_timestamp() timestamptz", (c, _, _) => Now(c), true, true);
        Add("current_timestamp(integer) timestamptz", (c, _, _) => Now(c), true, true);
        Add("current_localtimestamp localtimestamp() timestamp", (c, _, _) => SqlValue.Timestamp(PostgreSqlText.Local(Now(c), c.Zone)), true, true);
        Add("current_query() varchar", (c, _, _) => SqlValue.Str(c.Session.Query), true, true);
        Add("current_date today() date", (c, _, _) => SqlValue.Date(DateOnly.FromDateTime(new DateTime(PostgreSqlText.Local(Now(c), c.Zone)))), true, true);
        Add("current_localtime localtime current_time get_current_time() time", (c, _, _) => SqlValue.Time(PostgreSqlText.Local(Now(c), c.Zone) % TimeSpan.TicksPerDay), true, true);
        Unit("to_millennia", n => SqlValue.Interval(Months(n, 12000), 0, 0)); Unit("to_centuries", n => SqlValue.Interval(Months(n, 1200), 0, 0)); Unit("to_decades", n => SqlValue.Interval(Months(n, 120), 0, 0));
        Unit("to_years", n => SqlValue.Interval(Months(n, 12), 0, 0)); Unit("to_quarters", n => SqlValue.Interval(Months(n, 3), 0, 0)); Unit("to_months", n => SqlValue.Interval(Months(n, 1), 0, 0));
        Unit("to_weeks", n => SqlValue.Interval(0, Months(n, 7), 0)); Unit("to_days", n => SqlValue.Interval(0, Months(n, 1), 0));
        Long("to_hours", TimeSpan.TicksPerHour); Long("to_minutes", TimeSpan.TicksPerMinute); Long("to_microseconds", 10);
        Add("to_seconds(double) interval", v => Ticks(v[0].AsDouble * TimeSpan.TicksPerSecond));
        Add("to_milliseconds(double) interval", v => Ticks(v[0].AsDouble * TimeSpan.TicksPerMillisecond));

        static void Unit(string name, Func<long, SqlValue> f) => Add($"{name}(integer) interval", v => f(v[0].Bits));
        static void Long(string name, long unit) => Add($"{name}(bigint) interval", v => { try { return SqlValue.Interval(0, 0, checked(v[0].Bits * unit)); } catch (OverflowException) { throw Err.Make("22015", $"Out of Range Error: Interval value {v[0].Bits} out of range"); } });
        static int Months(long n, int by) => n * by is var m && m == (int)m ? (int)m : throw Err.Make("22015", $"Out of Range Error: Interval value {n} out of range");
        static SqlValue Ticks(double d) => Math.Abs(d) < 9.2e18 ? SqlValue.Interval(0, 0, (long)Math.Round(d / 10) * 10) : throw Err.Make("22015", "Out of Range Error: Interval value out of range");
    }

    private static SqlValue Now(Ctx c) => SqlValue.TimestampTz(c.Now.UtcTicks - c.Now.UtcTicks % 10, 0);

    // ---- Others

    private static void Others()
    {
        Add("txid_current() ubigint", (c, _, _) => SqlValue.Int(c.Session.GetHashCode() & 0xFFFFF | 1), true, true);
        Add("current_schemas(boolean) varchar[]", (c, v, _) => Strings(v[0].IsTrue ? [c.Session.ShownSchema, "main", "main", "pg_catalog"] : [c.Session.ShownSchema]), true, true);
        Add("in_search_path(varchar,varchar) boolean", (c, v, _) => SqlValue.Bool(v[1].AsString is "main" or "pg_catalog" || v[1].AsString == c.Session.Schema), true, true);
                Add("version() varchar", _ => SqlValue.Str("v2.0.1"));
        Add("current_user session_user user current_role() varchar", _ => SqlValue.Str("duckdb"));
        Add("current_schema() varchar", (c, _, _) => SqlValue.Str(c.Session.ShownSchema), true, true);
        Add("current_database current_catalog() varchar", (c, _, _) => SqlValue.Str(c.Session.DatabaseName), true, true);
        Add("uuid gen_random_uuid uuidv4() uuid", (_, _, _) => SqlValue.Uuid(Guid.NewGuid()), true, true);
        Add("uuidv7() uuid", (_, _, _) => SqlValue.Uuid(Guid.CreateVersion7()), true, true);
    }
}
