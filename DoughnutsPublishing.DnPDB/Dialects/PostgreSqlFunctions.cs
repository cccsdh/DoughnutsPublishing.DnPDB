using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// The functions and operators of PostgreSQL. Each one says what it takes, and a call goes to the one that fits best, by PostgreSQL's
/// own rules: what fits exactly, then what a type prefers to become.
/// </summary>
internal static partial class PostgreSqlFunctions
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private enum Pseudo : byte { None, Any, Element, Array }
    private readonly record struct Slot(string? Name, SqlType Type, Pseudo Pseudo);
    internal delegate SqlValue Body(Ctx c, SqlValue[] v, SqlType[] t);

    private sealed record Function(string Name, Slot[] Params, int Min, bool Variadic, Slot Result, Body Run)
    {
        public bool Strict { get; init; } = true;
        public bool Volatile { get; init; }
        public Slot At(int i) => Params[Math.Min(i, Params.Length - 1)];
        public bool Takes(int n) => n >= Min && (Variadic || n <= Params.Length);
    }

    private static readonly Dictionary<string, List<Function>> All = [];

    static PostgreSqlFunctions()
    {
        Numbers();
        Strings();
        Dates();
        Arrays();
        Json();
        Others();
    }

    // name(type, type|optional, ...variadic) result
    private static void Add(string signature, Body run, bool strict = true, bool isVolatile = false)
    {
        int open = signature.IndexOf('('), close = signature.LastIndexOf(')');
        var name = signature[..open].ToUpperInvariant();
        var inside = signature[(open + 1)..close];
        var required = inside.Split('|')[0];
        var variadic = inside.Contains("...");
        var slots = inside.Replace("...", "").Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Read).ToArray();
        var min = variadic && !inside.Contains('|') ? slots.Length : required.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        if (!All.TryGetValue(name, out var list)) All[name] = list = [];
        list.Add(new Function(name, slots, min, variadic, Read(signature[(close + 1)..].Trim()), run) { Strict = strict, Volatile = isVolatile });

        static Slot Read(string s)
        {
            string? name = null;
            if (s.IndexOf(':') is >= 0 and var colon) (name, s) = (s[..colon], s[(colon + 1)..]);
            return s switch
            {
                "any" => new(name, SqlType.Null, Pseudo.Any),
                "anyelement" => new(name, SqlType.Null, Pseudo.Element),
                "anyarray" => new(name, SqlType.Null, Pseudo.Array),
                _ when s.EndsWith("[]") => new(name, SqlType.ArrayOf(Of(s[..^2])), Pseudo.None),
                _ => new(name, Of(s), Pseudo.None)
            };
        }

        static SqlType Of(string s) => s switch
        {
            "text" => SqlType.Clob, "int" => SqlType.Integer, "bigint" => SqlType.BigInt, "smallint" => SqlType.SmallInt, "numeric" => SqlType.Numeric, "float" => SqlType.Double, "real" => SqlType.Real,
            "bool" => SqlType.Boolean, "date" => SqlType.Date, "time" => SqlType.Time with { Scale = 6 }, "timestamp" => SqlType.Timestamp with { Scale = 6 }, "timestamptz" => SqlType.TimestampTz with { Scale = 6 },
            "regclass" => new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegClass }, "regtype" => new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegType },
            "regproc" => new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegProc }, "regprocedure" => new SqlType(SqlTypeCode.Enum) { Variant = Variant.RegProcedure }, "interval" => SqlType.Interval, "uuid" => SqlType.Uuid, "bytea" => SqlType.VarBinary, "json" => SqlType.Json, "jsonb" => SqlType.Jsonb,
            _ => throw Err.Internal(s)
        };
    }

    private static void Add(string signature, Func<SqlValue[], SqlValue> run, bool strict = true) => Add(signature, (_, v, _) => run(v), strict);

    // ---- Finding the function

    private static char Category(SqlType t) => t.IsNumber ? 'N' : t.IsString ? 'S' : t.Code == SqlTypeCode.Array ? 'A' : t.Code == SqlTypeCode.Boolean ? 'B' : PostgreSqlText.IsInterval(t) ? 'T' : t.IsDateTime ? t.Code == SqlTypeCode.Time ? 'C' : 'D' : 'U';
    public static bool Preferred(SqlType t) => t.Code is SqlTypeCode.Double or SqlTypeCode.Clob or SqlTypeCode.Boolean or SqlTypeCode.TimestampTz or SqlTypeCode.Interval;
    public static bool Same(SqlType a, SqlType b) => a.Code == b.Code && a.Variant == b.Variant && (a.Element == null || Same(a.Element, b.Element!)) || a.IsString && b.IsString;

    /// <summary>Whether there is a function of this name.</summary>
    public static bool Has(string name) => All.ContainsKey(name) || name is "COALESCE" or "NULLIF" or "GREATEST" or "LEAST" or "LIKE" or "ILIKE" or "SIMILAR" or "MERGE_ACTION" or "PG_TYPEOF";

    public static DnpDbException Unknown(FunctionExpr f, X[] args) => Unknown(f.Name.Length == 0 ? f.Called!.ToString() : f.Name, Array.ConvertAll(args, a => a.Type), f.Pos);
    private static DnpDbException Unknown(string name, SqlType[] types, int position)
    {
        var known = string.Join(", ", types.Select(t => PostgreSqlText.NameOf(t)));
        if (char.IsLetter(name[0]) || name[0] == '_') return Err.Make("42883", $"There is no function {name.ToLowerInvariant()}({known}).{(All.ContainsKey(name) ? " One with other types exists; add casts." : "")}", position);
        return Err.Make("42883", $"There is no operator {(types.Length == 1 ? $"{name} {known}" : $"{PostgreSqlText.NameOf(types[0])} {name} {PostgreSqlText.NameOf(types[^1])}")}. Add a cast.", position);
    }

    private static bool Free(SqlType t) => t.IsNull || PostgreSqlText.IsUnknown(t);

    // The type of the elements that a call is about; null when they do not go together
    private static SqlType? ElementOf(Function f, SqlType[] types)
    {
        var e = SqlType.Null;
        for (var i = 0; i < types.Length; i++)
        {
            var p = f.At(i).Pseudo;
            if (p is Pseudo.None or Pseudo.Any || Free(types[i]) && p == Pseudo.Array) continue;
            if (p == Pseudo.Array && types[i].Element == null) return null;
            if (PostgreSqlText.Common(e, p == Pseudo.Array ? types[i].Element! : types[i]) is not { } both) return null;
            e = both;
        }
        return e.IsNull || PostgreSqlText.IsUnknown(e) ? SqlType.Clob : e;
    }

    private static Function? Choose(string name, SqlType[] types, int position)
    {
        if (!All.TryGetValue(name, out var list)) return null;
        var fit = list.FindAll(f => f.Takes(types.Length) && Fits(f));
        if (fit.Count > 1) Keep(f => Count(f, (t, p) => Same(t, p)));
        if (fit.Count > 1) Keep(f => Count(f, (t, p) => Same(t, p) || Preferred(p)));
        if (fit.Count > 1)
        {
            for (var i = 0; i < types.Length && fit.Count > 1; i++)
            {
                if (!Free(types[i])) continue;
                var at = i;
                if (fit.Exists(f => Category(f.At(at).Type) == 'S')) fit = fit.FindAll(f => Category(f.At(at).Type) == 'S');
                else if (fit.TrueForAll(f => Category(f.At(at).Type) == Category(fit[0].At(at).Type)) && fit.Exists(f => Preferred(f.At(at).Type)) && !Array.Exists(types, t => !Free(t))) fit = fit.FindAll(f => Preferred(f.At(at).Type));
            }
        }
        if (fit.Count > 1 && Array.Find(types, t => !Free(t)) is { } known)
        {
            var like = fit.FindAll(f => types.Select((_, i) => i).All(i => Same(f.At(i).Type, known)));
            if (like.Count > 0) fit = like;
            else if (fit.Exists(f => types.Select((t, i) => !Free(t) || PostgreSqlText.Conversion(known, f.At(i).Type) == 0).All(x => x))) fit = fit.FindAll(f => types.Select((t, i) => !Free(t) || PostgreSqlText.Conversion(known, f.At(i).Type) == 0).All(x => x));
        }
        return fit.Count switch
        {
            1 => fit[0],
            0 => throw Unknown(name, types, position),
            _ => throw Err.Make("42725", $"{(char.IsLetter(name[0]) ? "The function" : "The operator")} {name.ToLowerInvariant()} with {string.Join(", ", types.Select(t => PostgreSqlText.NameOf(t)))} could be several. Add casts.", position)
        };

        bool Fits(Function f)
        {
            for (var i = 0; i < types.Length; i++)
                if (f.At(i) is { Pseudo: Pseudo.None } p && PostgreSqlText.Conversion(types[i], p.Type) != 0) return false;
            return ElementOf(f, types) != null;
        }
        int Count(Function f, Func<SqlType, SqlType, bool> good) => types.Where((t, i) => !Free(t) && f.At(i).Pseudo == Pseudo.None && good(t, f.At(i).Type)).Count();
        void Keep(Func<Function, int> score) { var best = fit.Max(score); fit = fit.FindAll(f => score(f) == best); }
    }

    public static X Bind(Binder b, FunctionExpr f, X[] a)
    {
        if (f.Star || f.Distinct || f.Filter != null || f.WithinGroup != null) throw Err.Make("42809", $"{f.Name.ToLowerInvariant()} is not an aggregate function.", f.Pos);
        if (Special(b, f, a) is { } special) return special;
        if (f.Names != null) a = Ordered(f, a);
        var types = Array.ConvertAll(a, x => x.Type);
        if (f.Variadic && a.Length > 0) return Spread(b, f, a, types);
        if (Choose(f.Name, types, f.Pos) is not { } chosen) throw Unknown(f, a);
        var element = ElementOf(chosen, types)!;
        for (var i = 0; i < a.Length; i++)
            a[i] = chosen.At(i) switch { { Pseudo: Pseudo.Any } => b.Settled(a[i]), { Pseudo: Pseudo.Element } => b.ToPg(a[i], element), { Pseudo: Pseudo.Array } => b.ToPg(a[i], SqlType.ArrayOf(element)), var p => b.ToPg(a[i], p.Type) };
        var given = Array.ConvertAll(a, x => x.Type);
        var run = chosen.Run;
        var type = chosen.Result.Pseudo switch { Pseudo.Element => element, Pseudo.Array => SqlType.ArrayOf(element), _ => chosen.Result.Type };
        return new XCall(f.Name, type, a, (c, v) => run(c, v, given), chosen.Strict, chosen.Volatile);
    }

    // f(a, VARIADIC array)
    private static X Spread(Binder b, FunctionExpr f, X[] a, SqlType[] types)
    {
        if (types[^1].Element is not { } e || !All.TryGetValue(f.Name, out var list) || list.Find(x => x.Variadic && x.Params.Length == a.Length) is not { } chosen) throw Unknown(f, a);
        for (var i = 0; i < a.Length - 1; i++) a[i] = chosen.At(i).Pseudo == Pseudo.None ? b.ToPg(a[i], chosen.At(i).Type) : b.Settled(a[i]);
        var given = Array.ConvertAll(a, x => x.Type)[..^1];
        return new XCall(f.Name, chosen.Result.Type, a, (c, v) => v[^1].IsNull ? SqlValue.Null : chosen.Run(c, [.. v[..^1], .. v[^1].AsArray], [.. given, .. v[^1].AsArray.Select(_ => e)]), chosen.Strict, chosen.Volatile);
    }

    // Arguments by name; those left out get 0, which is the default of the only functions with names
    private static X[] Ordered(FunctionExpr f, X[] a)
    {
        if (!All.TryGetValue(f.Name, out var list) || list.Find(x => Array.TrueForAll(x.Params, p => p.Name != null)) is not { } chosen) throw Unknown(f, a);
        var all = new X[chosen.Params.Length];
        for (var i = 0; i < a.Length; i++)
        {
            var at = f.Names![i] is { } name ? Array.FindIndex(chosen.Params, p => p.Name == name) : i;
            if (at < 0 || all[at] != null) throw Unknown(f, a);
            all[at] = a[i];
        }
        return Array.ConvertAll(all, x => x ?? new XConst(SqlValue.Int(0), SqlType.Integer));
    }

    // ---- What does not fit in a list

    private static X? Special(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            case "COALESCE":
            {
                if (a.Length == 0) return null;
                var all = b.Unify(a, f.Pos, out var type);
                return new XCoalesce(all, type);
            }
            case "NULLIF":
            {
                if (a.Length != 2) return null;
                var same = b.Compare(BinOp.Eq, a[0], a[1], f.Pos);
                var value = b.Settled(a[0]);
                return new XCase([(same, new XConst(SqlValue.Null, value.Type))], value, value.Type);
            }
            case "GREATEST" or "LEAST":
            {
                if (a.Length == 0) return null;
                var all = b.Unify(a, f.Pos, out var type);
                var sign = f.Name == "GREATEST" ? 1 : -1;
                return new XCall(f.Name, type, all, (_, v) =>
                {
                    var best = SqlValue.Null;
                    foreach (var x in v) if (!x.IsNull && (best.IsNull || SqlValue.Compare(x, best) * sign > 0)) best = x;
                    return best;
                }, strict: false);
            }
            case "LIKE" or "ILIKE":
            {
                if (a.Length == 2 && a[0].Type.IsBinary) break;
                Choose("LIKE", Array.ConvertAll(a, x => x.Type), f.Pos);
                a = Array.ConvertAll(a, x => b.ToPg(x, SqlType.Clob));
                var escape = a.Length > 2 ? a[2] is XConst { Value: { Kind: Kind.String, AsString: "" } } ? null : a[2] : new XConst(SqlValue.Str("\\"), SqlType.Clob);
                if (f.Name == "ILIKE") for (var i = 0; i < 2; i++) a[i] = Lower(a[i]);
                return new XLike(a[0], a[1], escape, false, b.Dialect);
            }
            case "MERGE_ACTION": return b.MergeAction ?? throw Err.Make("42P20", "merge_action() can only be used in the RETURNING of MERGE.", f.Pos);
            case "PG_TYPEOF":
                if (a.Length != 1) return null;
                return new XConst(b.Dialect.String(PostgreSqlText.NameOf(a[0].Type, true)), SqlType.Clob);
        }
        return null;

        static X Lower(X x) => x is XConst { Value.Kind: Kind.String } c ? new XConst(SqlValue.Str(c.Value.AsString.ToLowerInvariant()), x.Type) : new XCall("LOWER", x.Type, [x], (_, v) => SqlValue.Str(v[0].AsString.ToLowerInvariant()));
    }

    // ---- Helpers

    private static DnpDbException Bad(string message) => Err.Make("22023", message);
    private static SqlValue N(long n) => SqlValue.Int(n);
    private static SqlValue S(string s) => SqlValue.Str(s);
    private static SqlValue F(double d) => SqlValue.Dbl(d);
    private static SqlValue D(decimal d) => SqlValue.Dec(d);
    private static SqlValue B(bool b) => SqlValue.Bool(b);
    private static SqlValue Checked(long n) => n == (int)n ? N(n) : throw Err.Make("22003", "The result is out of range for integer.");
    private static SqlValue Finite(double d, params ReadOnlySpan<double> from)
    {
        if (!double.IsInfinity(d)) return F(d);
        foreach (var x in from) if (double.IsInfinity(x)) return F(d);
        throw Err.Make("22003", "The value is out of range: overflow.");
    }

    public static TimeZoneInfo Zone(string name) => PostgreSqlDates.Zone(name) ?? throw Bad($"There is no time zone '{name}'.");

    // ---- Numbers

    private static void Numbers()
    {
        foreach (var name in new[] { "ABS", "@" })
        {
            Add($"{name}(smallint) smallint", v => N(Math.Abs(v[0].Bits)));
            Add($"{name}(int) int", v => Checked(Math.Abs(v[0].Bits)));
            Add($"{name}(bigint) bigint", v => v[0].Bits == long.MinValue ? throw Err.Make("22003", "The result is out of range for bigint.") : N(Math.Abs(v[0].Bits)));
            Add($"{name}(numeric) numeric", v => D(Math.Abs(v[0].AsDecimal)));
            Add($"{name}(float) float", v => F(Math.Abs(v[0].AsDouble)));
            Add($"{name}(real) real", v => F(Math.Abs(v[0].AsDouble)));
        }
        foreach (var name in new[] { "%", "MOD" })
        {
            foreach (var type in new[] { "smallint", "int", "bigint" }) Add($"{name}({type},{type}) {type}", v => v[1].Bits == 0 ? throw Zero() : v[1].Bits == -1 ? N(0) : N(v[0].Bits % v[1].Bits));
            Add($"{name}(numeric,numeric) numeric", v => D(PostgreSqlMath.Remainder(v[0].AsDecimal, v[1].AsDecimal)));
        }
        foreach (var name in new[] { "^", "POWER", "POW" })
        {
            Add($"{name}(float,float) float", v => Power(v[0].AsDouble, v[1].AsDouble));
            Add($"{name}(numeric,numeric) numeric", v => D(PostgreSqlMath.Power(v[0].AsDecimal, v[1].AsDecimal)));
        }
        foreach (var type in new[] { "smallint", "int", "bigint" })
        {
            Add($"&({type},{type}) {type}", v => N(v[0].Bits & v[1].Bits));
            Add($"|({type},{type}) {type}", v => N(v[0].Bits | v[1].Bits));
            Add($"#({type},{type}) {type}", v => N(v[0].Bits ^ v[1].Bits));
            Add($"~({type}) {type}", v => N(~v[0].Bits));
            var bits = type switch { "smallint" => 32, "int" => 32, _ => 64 };
            Add($"<<({type},int) {type}", v => N(bits == 64 ? v[0].Bits << (int)v[1].Bits : (int)v[0].Bits << (int)v[1].Bits));
            Add($">>({type},int) {type}", v => N(bits == 64 ? v[0].Bits >> (int)v[1].Bits : (int)v[0].Bits >> (int)v[1].Bits));
        }
        foreach (var name in new[] { "SQRT", "|/" })
        {
            Add($"{name}(float) float", v => v[0].AsDouble < 0 ? throw NoRoot() : F(Math.Sqrt(v[0].AsDouble)));
            if (name == "SQRT") Add("sqrt(numeric) numeric", v => v[0].AsDecimal < 0 ? throw NoRoot() : D(PostgreSqlMath.Sqrt(v[0].AsDecimal)));
        }
        foreach (var name in new[] { "CBRT", "||/" }) Add($"{name}(float) float", v => F(PostgreSqlMath.Cbrt(v[0].AsDouble)));

        Add("round(numeric|int) numeric", v => D(Rounded(v[0].AsDecimal, v.Length > 1 ? (int)Math.Clamp(v[1].Bits, -28, 28) : 0, MidpointRounding.AwayFromZero)));
        Add("round(float) float", v => F(Math.Round(v[0].AsDouble, MidpointRounding.ToEven)));
        Add("trunc(numeric|int) numeric", v => D(Rounded(v[0].AsDecimal, v.Length > 1 ? (int)Math.Clamp(v[1].Bits, -28, 28) : 0, MidpointRounding.ToZero)));
        Add("trunc(float) float", v => F(Math.Truncate(v[0].AsDouble)));
        foreach (var name in new[] { "CEIL", "CEILING" })
        {
            Add($"{name}(numeric) numeric", v => D(Math.Ceiling(v[0].AsDecimal)));
            Add($"{name}(float) float", v => F(Math.Ceiling(v[0].AsDouble)));
        }
        Add("floor(numeric) numeric", v => D(Math.Floor(v[0].AsDecimal)));
        Add("floor(float) float", v => F(Math.Floor(v[0].AsDouble)));
        Add("sign(numeric) numeric", v => D(Math.Sign(v[0].AsDecimal)));
        Add("sign(float) float", v => F(Math.Sign(v[0].AsDouble)));
        Add("div(numeric,numeric) numeric", v => v[1].AsDecimal == 0 ? throw Zero() : D(decimal.Truncate(v[0].AsDecimal / v[1].AsDecimal)));
        Add("exp(float) float", v => Finite(Math.Exp(v[0].AsDouble), v[0].AsDouble));
        Add("exp(numeric) numeric", v => D(PostgreSqlMath.ExpShown(v[0].AsDecimal)));
        Add("ln(float) float", v => v[0].AsDouble <= 0 ? throw NoLogarithm() : F(Math.Log(v[0].AsDouble)));
        Add("ln(numeric) numeric", v => v[0].AsDecimal <= 0 ? throw NoLogarithm() : D(PostgreSqlMath.LnShown(v[0].AsDecimal)));
        foreach (var name in new[] { "LOG", "LOG10" })
        {
            Add($"{name}(float) float", v => v[0].AsDouble <= 0 ? throw NoLogarithm() : F(Math.Log10(v[0].AsDouble)));
            Add($"{name}(numeric) numeric", v => v[0].AsDecimal <= 0 ? throw NoLogarithm() : D(PostgreSqlMath.Log(10, v[0].AsDecimal)));
        }
        Add("log(numeric,numeric) numeric", v => v[0].AsDecimal <= 0 || v[1].AsDecimal <= 0 ? throw NoLogarithm() : v[0].AsDecimal == 1 ? throw Zero() : D(PostgreSqlMath.Log(v[0].AsDecimal, v[1].AsDecimal)));
        foreach (var type in new[] { "int", "bigint" })
        {
            Add($"gcd({type},{type}) {type}", v => N(Divisor(v[0].Bits, v[1].Bits)));
            Add($"lcm({type},{type}) {type}", v => v[0].Bits == 0 || v[1].Bits == 0 ? N(0) : N(Math.Abs(v[0].Bits / Divisor(v[0].Bits, v[1].Bits) * v[1].Bits)));
        }
        Add("factorial(bigint) numeric", v =>
        {
            if (v[0].Bits < 0) throw Err.Make("22003", "The factorial of a negative number is undefined.");
            if (v[0].Bits > 27) throw Err.Make("22003", "The result is out of range for numeric.");
            var d = 1m;
            for (var i = 2; i <= v[0].Bits; i++) d *= i;
            return D(d);
        });
        Add("width_bucket(numeric,numeric,numeric,int) int", v => N(Bucket(v[0].AsDouble, v[1].AsDouble, v[2].AsDouble, v[3].Bits)));
        Add("width_bucket(float,float,float,int) int", v => N(Bucket(v[0].AsDouble, v[1].AsDouble, v[2].AsDouble, v[3].Bits)));
        Add("pi() float", _ => F(Math.PI));
        foreach (var (name, f) in new (string, Func<double, double>)[]
        {
            ("sin", Math.Sin), ("cos", Math.Cos), ("tan", Math.Tan), ("cot", x => 1 / Math.Tan(x)), ("asin", Math.Asin), ("acos", Math.Acos), ("atan", Math.Atan), ("sinh", Math.Sinh), ("cosh", Math.Cosh), ("tanh", Math.Tanh),
            ("asinh", Math.Asinh), ("acosh", Math.Acosh), ("atanh", Math.Atanh), ("degrees", x => x * (180 / Math.PI)), ("radians", x => x * (Math.PI / 180)),
            ("sind", x => Exact(Math.Sin(x * Math.PI / 180))), ("cosd", x => Exact(Math.Cos(x * Math.PI / 180))), ("tand", x => Exact(Math.Tan(x * Math.PI / 180)))
        }) Add($"{name}(float) float", v => f(v[0].AsDouble) is var d && double.IsNaN(d) && !double.IsNaN(v[0].AsDouble) ? throw Err.Make("22003", "The input is out of range.") : F(d));
        Add("atan2(float,float) float", v => F(Math.Atan2(v[0].AsDouble, v[1].AsDouble)));
        Add("random() float", (_, _, _) => F(Random.Shared.NextDouble()), isVolatile: true);
        foreach (var type in new[] { "int", "bigint" }) Add($"random({type},{type}) {type}", (_, v, _) => v[0].Bits > v[1].Bits ? throw Bad("The lower bound must not be above the upper bound.") : N(Random.Shared.NextInt64(v[0].Bits, v[1].Bits == long.MaxValue ? long.MaxValue : v[1].Bits + 1)), isVolatile: true);
        Add("setseed(float) text", _ => S(""));
        Add("scale(numeric) int", v => N(v[0].AsDecimal.Scale));
        Add("min_scale(numeric) int", v => N((v[0].AsDecimal / 1.0000000000000000000000000000m).Scale));
        Add("trim_scale(numeric) numeric", v => D(v[0].AsDecimal / 1.0000000000000000000000000000m));

        static double Exact(double d) => Math.Round(d, 15);
        static long Divisor(long a, long b) { while (b != 0) (a, b) = (b, a % b); return Math.Abs(a); }
        static long Bucket(double x, double low, double high, long n)
        {
            if (n <= 0 || low == high) throw Err.Make("2201G", "The bounds must differ, and the count must be above 0.");
            var at = (x - low) / (high - low);
            return at < 0 ? 0 : at >= 1 ? n + 1 : (long)(at * n) + 1;
        }
        static SqlValue Power(double x, double y)
        {
            if (x == 0 && y < 0) throw Err.Make("2201F", "Zero to a negative power is undefined.");
            if (x < 0 && Math.Truncate(y) != y) throw Err.Make("2201F", "A negative number to a power that is not whole is not a real number.");
            return Finite(Math.Pow(x, y), x, y);
        }
    }

    private static DnpDbException Zero() => Err.Make("22012", "Division by zero.");
    private static DnpDbException NoRoot() => Err.Make("2201F", "The square root of a negative number does not exist.");
    private static DnpDbException NoLogarithm() => Err.Make("2201E", "The argument of a logarithm must be positive.");

    // The result shows as many digits as asked for, and with -1 it is a multiple of 10
    private static decimal Rounded(decimal d, int digits, MidpointRounding how)
    {
        if (digits >= 0) return d.Scale <= digits ? Convert.Rescale(d, digits) : Convert.Rescale(decimal.Round(d, digits, how), digits);
        var unit = Convert.Power10(-digits);
        return decimal.Round(d / unit, 0, how) * unit;
    }

    // ---- Dates and times

    private static long Micro(long ticks) => ticks - ticks % 10;
    public static SqlValue Now(Ctx c) => SqlValue.TimestampTz(Micro(c.Now.UtcTicks), 0);
    private static SqlValue LocalNow(Ctx c) => SqlValue.Timestamp(PostgreSqlText.Local(Now(c), c.Zone));

    private static void Dates()
    {
        foreach (var name in new[] { "now", "transaction_timestamp", "statement_timestamp" }) Add(name + "() timestamptz", (c, _, _) => name == "statement_timestamp" ? SqlValue.TimestampTz(Micro(c.Session.StatementTime.UtcTicks), 0) : Now(c));
        Add("clock_timestamp() timestamptz", (_, _, _) => SqlValue.TimestampTz(Micro(DateTime.UtcNow.Ticks), 0), isVolatile: true);
        Add("timeofday() text", (_, _, _) => S(DateTime.UtcNow.ToString("ddd MMM dd HH:mm:ss.ffffff yyyy 'UTC'", Inv)), isVolatile: true);
        Add("current_timestamp(|int) timestamptz", (c, v, _) => SqlValue.TimestampTz(PostgreSqlDates.Round(Now(c).Bits, v.Length > 0 ? (int)v[0].Bits : 6), 0));
        Add("localtimestamp(|int) timestamp", (c, v, _) => SqlValue.Timestamp(PostgreSqlDates.Round(LocalNow(c).Bits, v.Length > 0 ? (int)v[0].Bits : 6)));
        foreach (var name in new[] { "current_time", "localtime" }) Add(name + "(|int) time", (c, v, _) => SqlValue.Time(PostgreSqlDates.Round(LocalNow(c).Bits % TimeSpan.TicksPerDay, v.Length > 0 ? (int)v[0].Bits : 6)));
        Add("current_date() date", (c, _, _) => SqlValue.Date(DateOnly.FromDateTime(new DateTime(LocalNow(c).Bits))));

        foreach (var type in new[] { "timestamp", "timestamptz", "interval", "time", "date" })
        {
            Add($"extract(text,{type}) numeric", (c, v, t) => PostgreSqlDates.Extract(v[0].AsString, v[1], t[1], c.Zone));
            if (type == "time") Add("date_part(text,time) float", (c, v, t) => PostgreSqlDates.Extract(v[0].AsString, v[1], t[1], c.Zone) is { IsNull: false } n ? F(n.AsDouble) : default);
            // A date becomes a timestamp first
            else Add($"date_part(text,{type}) float", (c, v, t) => PostgreSqlDates.Extract(v[0].AsString, type == "date" ? SqlValue.Timestamp(v[1].Bits * TimeSpan.TicksPerDay) : v[1], type == "date" ? SqlType.Timestamp : t[1], c.Zone) is { IsNull: false } n ? F(n.AsDouble) : default);
            if (type is "timestamp" or "timestamptz" or "interval") Add($"date_trunc(text,{type}) {type}", (c, v, t) => PostgreSqlDates.Truncate(v[0].AsString, v[1], t[1], c.Zone));
        }
        Add("date_trunc(text,timestamptz,text) timestamptz", (_, v, t) => PostgreSqlDates.Truncate(v[0].AsString, v[1], t[1], Zone(v[2].AsString)));
        Add("age(timestamp|timestamp) interval", (c, v, _) => v.Length > 1 ? PostgreSqlDates.Age(v[0].Bits, v[1].Bits) : PostgreSqlDates.Age(LocalNow(c).Bits / TimeSpan.TicksPerDay * TimeSpan.TicksPerDay, v[0].Bits));
        Add("age(timestamptz|timestamptz) interval", (c, v, _) => v.Length > 1 ? PostgreSqlDates.Age(PostgreSqlText.Local(v[0], c.Zone), PostgreSqlText.Local(v[1], c.Zone)) : PostgreSqlDates.Age(LocalNow(c).Bits / TimeSpan.TicksPerDay * TimeSpan.TicksPerDay, PostgreSqlText.Local(v[0], c.Zone)));
        Add("make_date(year:int,month:int,day:int) date", v => SqlValue.Date(DateOf(v[0].Bits, v[1].Bits, v[2].Bits)));
        Add("make_time(hour:int,min:int,sec:float) time", v => SqlValue.Time(TimeOf(v[0].Bits, v[1].Bits, v[2].AsDouble)));
        Add("make_timestamp(year:int,month:int,mday:int,hour:int,min:int,sec:float) timestamp", v => SqlValue.Timestamp(DateOf(v[0].Bits, v[1].Bits, v[2].Bits).DayNumber * TimeSpan.TicksPerDay + TimeOf(v[3].Bits, v[4].Bits, v[5].AsDouble)));
        Add("make_timestamptz(int,int,int,int,int,float|text) timestamptz", (c, v, _) => PostgreSqlText.FromLocal(DateOf(v[0].Bits, v[1].Bits, v[2].Bits).DayNumber * TimeSpan.TicksPerDay + TimeOf(v[3].Bits, v[4].Bits, v[5].AsDouble), v.Length > 6 ? Zone(v[6].AsString) : c.Zone));
        Add("make_interval(|years:int,months:int,weeks:int,days:int,hours:int,mins:int,secs:float) interval", v =>
        {
            long At(int i) => i < v.Length ? v[i].Bits : 0;
            return SqlValue.Interval((int)(At(0) * 12 + At(1)), (int)(At(2) * 7 + At(3)), At(4) * TimeSpan.TicksPerHour + At(5) * TimeSpan.TicksPerMinute + (v.Length > 6 ? (long)Math.Round(v[6].AsDouble * 1e6) * 10 : 0));
        });
        Add("justify_days(interval) interval", v => SqlValue.Interval(v[0].IntervalMonths + v[0].IntervalDays / 30, v[0].IntervalDays % 30, v[0].Bits));
        Add("justify_hours(interval) interval", v => SqlValue.Interval(v[0].IntervalMonths, v[0].IntervalDays + (int)(v[0].Bits / TimeSpan.TicksPerDay), v[0].Bits % TimeSpan.TicksPerDay));
        Add("justify_interval(interval) interval", v =>
        {
            long days = v[0].IntervalDays + v[0].Bits / TimeSpan.TicksPerDay, time = v[0].Bits % TimeSpan.TicksPerDay, months = v[0].IntervalMonths + days / 30;
            days %= 30;
            // All parts get the same sign
            if (months > 0 && (days < 0 || days == 0 && time < 0)) { days += 30; months--; }
            else if (months < 0 && (days > 0 || days == 0 && time > 0)) { days -= 30; months++; }
            if (days > 0 && time < 0) { time += TimeSpan.TicksPerDay; days--; }
            else if (days < 0 && time > 0) { time -= TimeSpan.TicksPerDay; days++; }
            return SqlValue.Interval((int)months, (int)days, time);
        });
        Add("to_timestamp(float) timestamptz", v => double.Abs(v[0].AsDouble) > 253402300799 ? throw Err.Make("22008", "The timestamp is out of range.") : SqlValue.TimestampTz(DateTime.UnixEpoch.Ticks + (long)Math.Round(v[0].AsDouble * 1e6) * 10, 0));
        foreach (var type in new[] { "timestamp", "timestamptz" })
        {
            Add($"date_bin(interval,{type},{type}) {type}", v =>
            {
                if (v[0].IntervalMonths != 0) throw Err.Make("0A000", "The stride cannot have months or years.");
                var step = v[0].IntervalDays * TimeSpan.TicksPerDay + v[0].Bits;
                if (step <= 0) throw Err.Make("22008", "The stride must be greater than zero.");
                var rest = (v[1].Bits - v[2].Bits) % step;
                var at = v[1].Bits - rest - (rest < 0 ? step : 0);
                return v[1].Kind == Kind.Timestamp ? SqlValue.Timestamp(at) : SqlValue.TimestampTz(at, 0);
            });
            foreach (var op in new[] { "+", "-" }) Add($"date_{(op == "+" ? "add" : "subtract")}({type},interval) {type}", (c, v, _) => PostgreSqlDates.Add(v[0], v[1], op == "+" ? 1 : -1, c.Zone));
        }
        foreach (var type in new[] { "date", "timestamp", "timestamptz", "interval" }) Add($"isfinite({type}) bool", _ => SqlValue.True);
        Add("timezone(text,timestamptz) timestamp", v => SqlValue.Timestamp(PostgreSqlText.Local(v[1], Zone(v[0].AsString))));
        Add("timezone(text,timestamp) timestamptz", v => PostgreSqlText.FromLocal(v[1].Bits, Zone(v[0].AsString)));

        static DateOnly DateOf(long y, long m, long d)
        {
            try { return new DateOnly(checked((int)y), checked((int)m), checked((int)d)); }
            catch (Exception ex) when (ex is ArgumentException or OverflowException) { throw Err.Make("22008", $"There is no date {y}-{m}-{d}."); }
        }
        static long TimeOf(long h, long m, double s) => h is < 0 or > 23 || m is < 0 or > 59 || s is < 0 or >= 60 ? throw Err.Make("22008", $"There is no time {h}:{m}:{s.ToString(Inv)}.") : h * TimeSpan.TicksPerHour + m * TimeSpan.TicksPerMinute + (long)Math.Round(s * 1e6) * 10;
    }

    // ---- Arrays

    private static SqlValue A(IEnumerable<SqlValue> items) => SqlValue.Array([.. items]);

    private static void Arrays()
    {
        Add("array_length(anyarray,int) int", v => v[1].Bits == 1 && v[0].AsArray.Length > 0 ? N(v[0].AsArray.Length) : SqlValue.Null);
        Add("array_upper(anyarray,int) int", v => v[1].Bits == 1 && v[0].AsArray.Length > 0 ? N(v[0].AsArray.Length) : SqlValue.Null);
        Add("array_lower(anyarray,int) int", v => v[1].Bits == 1 && v[0].AsArray.Length > 0 ? N(1) : SqlValue.Null);
        Add("array_ndims(anyarray) int", v => v[0].AsArray.Length > 0 ? N(1) : SqlValue.Null);
        Add("array_dims(anyarray) text", v => v[0].AsArray.Length > 0 ? S($"[1:{v[0].AsArray.Length}]") : SqlValue.Null);
        Add("cardinality(anyarray) int", v => N(v[0].AsArray.Length));
        Add("array_append(anyarray,anyelement) anyarray", v => A([.. Items(v[0]), v[1]]), strict: false);
        Add("array_prepend(anyelement,anyarray) anyarray", v => A([v[0], .. Items(v[1])]), strict: false);
        Add("array_cat(anyarray,anyarray) anyarray", v => v[0].IsNull ? v[1] : v[1].IsNull ? v[0] : A([.. v[0].AsArray, .. v[1].AsArray]), strict: false);
        Add("array_remove(anyarray,anyelement) anyarray", v => v[0].IsNull ? v[0] : A(v[0].AsArray.Where(x => !Alike(x, v[1]))), strict: false);
        Add("array_replace(anyarray,anyelement,anyelement) anyarray", v => v[0].IsNull ? v[0] : A(v[0].AsArray.Select(x => Alike(x, v[1]) ? v[2] : x)), strict: false);
        Add("array_position(anyarray,anyelement|int) int", v =>
        {
            if (v[0].IsNull) return SqlValue.Null;
            for (var i = v.Length > 2 && !v[2].IsNull ? (int)Math.Max(0, v[2].Bits - 1) : 0; i < v[0].AsArray.Length; i++) if (Alike(v[0].AsArray[i], v[1])) return N(i + 1);
            return SqlValue.Null;
        }, strict: false);
        Add("array_positions(anyarray,anyelement) int[]", v => v[0].IsNull ? SqlValue.Null : A(v[0].AsArray.Select((x, i) => (x, i)).Where(p => Alike(p.x, v[1])).Select(p => N(p.i + 1))), strict: false);
        Add("array_to_string(anyarray,text|text) text", (c, v, t) =>
        {
            if (v[0].IsNull || v[1].IsNull) return SqlValue.Null;
            var none = v.Length > 2 && !v[2].IsNull ? v[2].AsString : null;
            return S(string.Join(v[1].AsString, v[0].AsArray.Where(x => !x.IsNull || none != null).Select(x => x.IsNull ? none : PostgreSqlText.Write(x, t[0].Element!, c.Zone))));
        }, strict: false);
        Add("string_to_array(text,text|text) text[]", v => v[0].IsNull ? SqlValue.Null : A(Pieces(v)), strict: false);
        Add("array_fill(anyelement,int[]) anyarray", v => v[1].IsNull ? throw Err.Make("22004", "The dimensions cannot be NULL.") : v[1].AsArray.Length switch { 0 => A([]), 1 => A(Enumerable.Repeat(v[0], (int)Math.Max(0, v[1].AsArray[0].Bits))), _ => throw Err.Unsupported("An array with more than one dimension") }, strict: false);
        Add("array_reverse(anyarray) anyarray", v => A(v[0].AsArray.Reverse()));
        Add("array_sort(anyarray|bool,bool) anyarray", v =>
        {
            var down = v.Length > 1 && v[1].IsTrue;
            var first = v.Length > 2 ? v[2].IsTrue : down;
            var items = (SqlValue[])v[0].AsArray.Clone();
            Array.Sort(items, (a, b) => a.IsNull || b.IsNull ? a.IsNull && b.IsNull ? 0 : a.IsNull == first ? -1 : 1 : SqlValue.Compare(a, b) * (down ? -1 : 1));
            return SqlValue.Array(items);
        });
        Add("trim_array(anyarray,int) anyarray", v => v[1].Bits < 0 || v[1].Bits > v[0].AsArray.Length ? throw Err.Make("2202E", $"The number of elements to trim must be between 0 and {v[0].AsArray.Length}.") : A(v[0].AsArray[..^(int)v[1].Bits]));
        Add("array_shuffle(anyarray) anyarray", (_, v, _) => { var items = (SqlValue[])v[0].AsArray.Clone(); Random.Shared.Shuffle(items); return SqlValue.Array(items); }, isVolatile: true);
        Add("array_sample(anyarray,int) anyarray", (_, v, _) => { var items = (SqlValue[])v[0].AsArray.Clone(); Random.Shared.Shuffle(items); return v[1].Bits < 0 || v[1].Bits > items.Length ? throw Bad($"The size of the sample must be between 0 and {items.Length}.") : SqlValue.Array(items[..(int)v[1].Bits]); }, isVolatile: true);
        Add("@>(anyarray,anyarray) bool", v => B(Holds(v[0], v[1])));
        Add("<@(anyarray,anyarray) bool", v => B(Holds(v[1], v[0])));
        Add("&&(anyarray,anyarray) bool", v => B(v[0].AsArray.Any(x => !x.IsNull && v[1].AsArray.Any(y => !y.IsNull && SqlValue.Same(x, y)))));

        static SqlValue[] Items(in SqlValue v) => v.IsNull ? [] : v.AsArray;
        static bool Alike(in SqlValue a, in SqlValue b) => a.IsNull ? b.IsNull : !b.IsNull && SqlValue.Same(a, b);
        static bool Holds(in SqlValue all, in SqlValue some)
        {
            var set = all.AsArray;
            return Array.TrueForAll(some.AsArray, x => !x.IsNull && Array.Exists(set, y => !y.IsNull && SqlValue.Same(x, y)));
        }
    }

    /// <summary>The parts of a string between separators; each character by itself with NULL.</summary>
    public static IEnumerable<SqlValue> Pieces(SqlValue[] v)
    {
        var s = v[0].AsString;
        var none = v.Length > 2 && !v[2].IsNull ? v[2].AsString : null;
        if (s.Length == 0) return [];
        var parts = v[1].IsNull ? s.Select(c => c.ToString()) : v[1].AsString.Length == 0 ? [s] : s.Split(v[1].AsString);
        return parts.Select(p => p == none ? SqlValue.Null : S(p));
    }

    // ---- The rest

    private static SqlValue Try(Func<SqlValue> look)
    {
        try { return look(); }
        catch (DnpDbException) { return SqlValue.Null; }
    }

    private static void Others()
    {
        foreach (var type in new[] { "timestamp", "timestamptz", "interval" }) Add($"to_char({type},text) text", (c, v, _) => S(PostgreSqlFormat.Date(v[0], v[1].AsString, c.Zone)));
        foreach (var type in new[] { "int", "bigint", "numeric", "float", "real" }) Add($"to_char({type},text) text", v => S(PostgreSqlFormat.Number(v[0], v[1].AsString)));
        Add("to_number(text,text) numeric", v => PostgreSqlFormat.ToNumber(v[0].AsString, v[1].AsString));
        Add("to_date(text,text) date", v => SqlValue.Date(DateOnly.FromDayNumber((int)(PostgreSqlFormat.Read(v[0].AsString, v[1].AsString).Ticks / TimeSpan.TicksPerDay))));
        Add("to_timestamp(text,text) timestamptz", (c, v, _) => PostgreSqlFormat.Read(v[0].AsString, v[1].AsString) is var (ticks, offset) && offset is { } o ? SqlValue.TimestampTz(ticks - o.Ticks, 0) : PostgreSqlText.FromLocal(ticks, c.Zone));
        Add("version() text", _ => S("PostgreSQL 18.0 (DnPDB)"));
        foreach (var name in new[] { "current_user", "session_user", "current_role", "user", "system_user" }) Add(name + "() text", _ => S("postgres"));
        foreach (var name in new[] { "current_catalog", "current_database" }) Add(name + "() text", (c, _, _) => S(c.Session.Database.Name));
        Add("current_schema() text", (c, _, _) => c.Session.Schema is { Length: > 0 } s ? S(s) : SqlValue.Null);
        Add("current_schemas(bool) text[]", (c, v, _) => SqlValue.Array([.. (v[0].IsTrue ? c.Session.Path.Prepend("pg_catalog") : c.Session.Path).Where(s => s == "pg_catalog" || c.Root.Catalog.Schema(s) != null).Select(S)]));
        Add("pg_backend_pid() int", _ => N(Environment.ProcessId));
        Add("gen_random_uuid() uuid", (_, _, _) => SqlValue.Uuid(Guid.NewGuid()), isVolatile: true);
        Add("uuidv4() uuid", (_, _, _) => SqlValue.Uuid(Guid.NewGuid()), isVolatile: true);
        Add("uuidv7() uuid", (_, _, _) => SqlValue.Uuid(Guid.CreateVersion7()), isVolatile: true);
        Add("uuid_generate_v4() uuid", (_, _, _) => SqlValue.Uuid(Guid.NewGuid()), isVolatile: true);
        Add("num_nulls(...any) int", v => N(v.Count(x => x.IsNull)), strict: false);
        Add("num_nonnulls(...any) int", v => N(v.Count(x => !x.IsNull)), strict: false);
        Add("current_setting(text|bool) text", (c, v, _) => c.Session.Setting(v[0].AsString) is { } s ? S(s) : v.Length > 1 && v[1].IsTrue ? SqlValue.Null : throw Err.Make("42704", $"There is no setting \"{v[0].AsString}\"."));
        Add("set_config(text,text,bool) text", (c, v, _) => { c.Session.Configure(v[0].AsString.ToLowerInvariant(), v[1].IsNull ? null : v[1].AsString, v[2].IsTrue); return S(c.Session.Setting(v[0].AsString) ?? ""); }, strict: false, isVolatile: true);
        // What EF Core's provider for DnPDB writes, in ISO SQL or of its own
        foreach (var type in new[] { "int", "bigint" })
        {
            Add($"bitand({type},{type}) {type}", v => N(v[0].Bits & v[1].Bits));
            Add($"bitor({type},{type}) {type}", v => N(v[0].Bits | v[1].Bits));
            Add($"bitxor({type},{type}) {type}", v => N(v[0].Bits ^ v[1].Bits));
            Add($"bitnot({type}) {type}", v => N(~v[0].Bits));
        }
        Add("iso_interval(int) interval", v => SqlValue.Interval(0, (int)v[0].Bits, 0));
        Add("iso_interval(interval) interval", v => v[0]);
        Add("round_half_even(numeric|int) numeric", v => D(Math.Round(v[0].AsDecimal, v.Length > 1 ? (int)v[1].Bits : 0, MidpointRounding.ToEven)));
        Add("round_half_even(float|int) float", v => F(Math.Round(v[0].AsDouble, v.Length > 1 ? (int)v[1].Bits : 0, MidpointRounding.ToEven)));
        Add("random_uuid() uuid", (_, _, _) => SqlValue.Uuid(Guid.NewGuid()), isVolatile: true);
        Add("nextval(regclass) bigint", (c, v, _) => PostgreSqlCatalog.Next(c, v[0]), isVolatile: true);
        Add("currval(regclass) bigint", (c, v, _) => PostgreSqlCatalog.Current(c, v[0]), isVolatile: true);
        Add("setval(regclass,bigint|bool) bigint", (c, v, _) => PostgreSqlCatalog.Set(c, v[0], v[1].Bits, v.Length < 3 || v[2].IsTrue), isVolatile: true);
        Add("lastval() bigint", (c, _, _) => PostgreSqlCatalog.Last(c), isVolatile: true);
        Add("pg_get_serial_sequence(text,text) text", (c, v, _) => PostgreSqlCatalog.OwnedBy(c, v[0].AsString, v[1].AsString));
        Add("to_regclass(text) regclass", (c, v, _) => Try(() => PostgreSqlCatalog.Look(new Binder(c.Root, c.Session.SearchPath, [], false), v[0].AsString, Variant.RegClass)));
        Add("to_regtype(text) regtype", (c, v, _) => Try(() => PostgreSqlCatalog.Look(new Binder(c.Root, c.Session.SearchPath, [], false), v[0].AsString, Variant.RegType)));
        Add("to_regproc(text) regproc", (c, v, _) => Try(() => PostgreSqlCatalog.Look(new Binder(c.Root, c.Session.SearchPath, [], false), v[0].AsString, Variant.RegProc)));
        Add("to_regprocedure(text) regprocedure", (c, v, _) => Try(() => PostgreSqlCatalog.Look(new Binder(c.Root, c.Session.SearchPath, [], false), v[0].AsString, Variant.RegProcedure)));
        Add("pg_get_function_arguments(bigint) text", (c, v, _) => PostgreSqlCatalog.ArgumentsText(c, v[0].Bits, true));
        Add("pg_get_function_identity_arguments(bigint) text", (c, v, _) => PostgreSqlCatalog.ArgumentsText(c, v[0].Bits, false));
        Add("pg_get_function_result(bigint) text", (c, v, _) => PostgreSqlCatalog.ReturnedText(c, v[0].Bits));
        Add("pg_get_functiondef(bigint) text", (c, v, _) => PostgreSqlCatalog.RoutineText(c, v[0].Bits));
        Add("pg_get_triggerdef(bigint|bool) text", (c, v, _) => PostgreSqlCatalog.TriggerText(c, v[0].Bits));
        Add("pg_trigger_depth() int", (c, _, _) => N(c.Session.Triggers), isVolatile: true);
        Add("pg_function_is_visible(bigint) bool", _ => SqlValue.True);
        Add("format_type(bigint,int) text", (c, v, _) => PostgreSqlCatalog.TypeOf(c, v[0], v[1]), strict: false);
        Add("pg_get_indexdef(bigint) text", (c, v, _) => PostgreSqlCatalog.IndexText(c, v[0].Bits));
        Add("pg_get_indexdef(bigint,int,bool) text", (c, v, _) => PostgreSqlCatalog.IndexText(c, v[0].Bits, (int)v[1].Bits));
        Add("pg_get_constraintdef(bigint|bool) text", (c, v, _) => PostgreSqlCatalog.ConstraintText(c, v[0].Bits));
        Add("pg_get_viewdef(bigint|bool) text", (c, v, _) => PostgreSqlCatalog.ViewText(c, v[0].Bits));
        Add("pg_get_expr(text,bigint|bool) text", v => v[0]);
        Add("pg_get_userbyid(bigint) text", _ => S("postgres"));
        Add("pg_table_is_visible(bigint) bool", (c, v, _) => PostgreSqlCatalog.Visible(c, v[0].Bits));
        Add("pg_type_is_visible(bigint) bool", _ => SqlValue.True);
        foreach (var name in new[] { "pg_relation_size", "pg_table_size", "pg_total_relation_size" }) Add(name + "(regclass) bigint", (c, v, _) => PostgreSqlCatalog.Size(c, v[0].Bits));
        Add("pg_database_size(text) bigint", _ => N(8192));
        foreach (var name in new[] { "obj_description(bigint|text)", "col_description(bigint,int)", "shobj_description(bigint,text)" }) Add(name + " text", _ => SqlValue.Null);
        foreach (var name in new[] { "has_table_privilege", "has_schema_privilege", "has_database_privilege", "has_sequence_privilege" }) { Add(name + "(any,text) bool", _ => SqlValue.True); Add(name + "(any,any,text) bool", _ => SqlValue.True); }
        foreach (var name in new[] { "pg_advisory_lock", "pg_advisory_xact_lock", "pg_notify" }) Add(name + (name == "pg_notify" ? "(text,text) text" : "(bigint|int) text"), (_, _, _) => S(""), isVolatile: true);
        foreach (var name in new[] { "pg_try_advisory_lock", "pg_try_advisory_xact_lock", "pg_advisory_unlock" }) Add(name + "(bigint|int) bool", (_, _, _) => SqlValue.True, isVolatile: true);
        Add("enum_first(anyelement) anyelement", (_, _, t) => t[0].Enum is { } e ? e[0] : SqlValue.Null, strict: false);
        Add("enum_last(anyelement) anyelement", (_, _, t) => t[0].Enum is { } e ? e[e.Values.Length - 1] : SqlValue.Null, strict: false);
        Add("enum_range(anyelement) anyarray", (_, _, t) => t[0].Enum is { } e ? SqlValue.Array([.. e.Values.Select((_, i) => e[i])]) : SqlValue.Null, strict: false);
        Add("enum_range(anyelement,anyelement) anyarray", (_, v, t) => t[0].Enum is { } e ? SqlValue.Array([.. e.Values.Select((_, i) => e[i]).Where(x => (v[0].IsNull || x.Bits >= v[0].Bits) && (v[1].IsNull || x.Bits <= v[1].Bits))]) : SqlValue.Null, strict: false);
        Add("pg_sleep(float) text", (c, v, _) => { if (c.Cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Max(0, v[0].AsDouble)))) throw Ctx.Cancelled(); return S(""); }, isVolatile: true);
    }
}
