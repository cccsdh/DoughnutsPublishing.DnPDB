using System.Text;
using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The scalar functions. Aggregates and window functions are in <see cref="Binder"/>.</summary>
internal static class Functions
{
    private static readonly Dictionary<string, string> Hints = new()
    {
        ["GETDATE"] = "LOCALTIMESTAMP", ["SYSDATETIME"] = "LOCALTIMESTAMP", ["GETUTCDATE"] = "CURRENT_TIMESTAMP AT TIME ZONE 'UTC'", ["NOW"] = "CURRENT_TIMESTAMP",
        ["SYSDATETIMEOFFSET"] = "CURRENT_TIMESTAMP", ["ISNULL"] = "COALESCE(a, b)", ["IFNULL"] = "COALESCE(a, b)", ["NVL"] = "COALESCE(a, b)",
        ["LEN"] = "CHAR_LENGTH(s)", ["LENGTH"] = "CHAR_LENGTH(s)", ["DATALENGTH"] = "OCTET_LENGTH(s)", ["CONCAT"] = "a || b", ["IIF"] = "CASE WHEN ... THEN ... ELSE ... END", ["IF"] = "CASE WHEN ... THEN ... ELSE ... END",
        ["DATEADD"] = "ts + INTERVAL '1' DAY", ["DATE_ADD"] = "ts + INTERVAL '1' DAY", ["DATEDIFF"] = "(a - b) DAY", ["DATEPART"] = "EXTRACT(YEAR FROM ts)", ["YEAR"] = "EXTRACT(YEAR FROM ts)",
        ["MONTH"] = "EXTRACT(MONTH FROM ts)", ["DAY"] = "EXTRACT(DAY FROM ts)", ["CHARINDEX"] = "POSITION(a IN b)", ["INSTR"] = "POSITION(a IN b)", ["LOCATE"] = "POSITION(a IN b)", ["CONVERT"] = "CAST(a AS type)",
        ["STRING_AGG"] = "LISTAGG(a, ',') WITHIN GROUP (ORDER BY a)", ["GROUP_CONCAT"] = "LISTAGG(a, ',') WITHIN GROUP (ORDER BY a)", ["NEWID"] = "RANDOM_UUID()", ["GEN_RANDOM_UUID"] = "RANDOM_UUID()",
        ["TO_CHAR"] = "CAST(a AS VARCHAR)", ["SCOPE_IDENTITY"] = "SELECT id FROM FINAL TABLE (INSERT ...)", ["LAST_INSERT_ID"] = "SELECT id FROM FINAL TABLE (INSERT ...)", ["NEXTVAL"] = "NEXT VALUE FOR sequence"
    };

    /// <summary>What Strict=true rejects: useful, but not in ISO SQL.</summary>
    private static readonly HashSet<string> Extensions = ["BITAND", "BITOR", "BITXOR", "BITNOT", "REPLACE", "LEFT", "RIGHT", "ROUND", "ROUND_HALF_EVEN", "TRUNC", "SIGN", "ATAN2", "RANDOM_UUID", "RAND"];

    private static readonly Dictionary<string, Func<double, double>> Floats = new()
    {
        ["LN"] = Math.Log, ["LOG10"] = Math.Log10, ["EXP"] = Math.Exp, ["SQRT"] = Math.Sqrt, ["SIN"] = Math.Sin, ["COS"] = Math.Cos, ["TAN"] = Math.Tan, ["ASIN"] = Math.Asin,
        ["ACOS"] = Math.Acos, ["ATAN"] = Math.Atan, ["SINH"] = Math.Sinh, ["COSH"] = Math.Cosh, ["TANH"] = Math.Tanh
    };

    public static X Bind(Binder b, FunctionExpr f, X[] a)
    {
        if (b.Strict && Extensions.Contains(f.Name)) throw Err.Make("0A000", $"{f.Name} is not ISO SQL, and Strict=true allows nothing else.", f.Pos);
        if (f.Star || f.Distinct || f.Filter != null || f.WithinGroup != null) throw Err.Make("42809", $"{f.Name} is not an aggregate function.", f.Pos);
        if (b.Dialect.Functions?.Invoke(b, f, a) is { } own) return own;
        if (b.Dialect.MySql) throw Err.Make("42000", $"There is no function {f.Name}.", f.Pos).As(1305);
        if (Floats.TryGetValue(f.Name, out var math))
        {
            Need(1);
            Number(0);
            var name = f.Name;
            return Call(SqlType.Double, v =>
            {
                var x = v[0].AsDouble;
                if (name is "LN" or "LOG10" && x <= 0) throw Err.Make("2201E", "The argument of a logarithm must be positive.");
                if (name == "SQRT" && x < 0) throw Err.Make("2201F", "The square root of a negative number does not exist.");
                return Finite(math(x), name);
            });
        }
        switch (f.Name)
        {
            // ---- Strings
            case "UPPER": Need(1); Text(0); return Call(Varying(a[0].Type), v => SqlValue.Str(v[0].AsString.ToUpperInvariant()));
            case "LOWER": Need(1); Text(0); return Call(Varying(a[0].Type), v => SqlValue.Str(v[0].AsString.ToLowerInvariant()));
            case "CHAR_LENGTH": Need(1); Text(0); return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsString.Length));
            case "OCTET_LENGTH":
                Need(1);
                if (a[0].Type.IsBinary) return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsBytes.Length));
                Text(0);
                return Call(SqlType.Integer, v => SqlValue.Int(Encoding.UTF8.GetByteCount(v[0].AsString)));
            case "TRIM" or "BTRIM" or "LTRIM" or "RTRIM":
                Need(1, 2);
                Text(0);
                if (a.Length > 1) Text(1);
                var side = f.Name;
                return Call(Varying(a[0].Type), v =>
                {
                    var chars = v.Length > 1 ? v[1].AsString.ToCharArray() : [' '];
                    if (chars.Length == 0) return v[0];
                    return SqlValue.Str(side switch { "LTRIM" => v[0].AsString.TrimStart(chars), "RTRIM" => v[0].AsString.TrimEnd(chars), _ => v[0].AsString.Trim(chars) });
                });
            case "LPAD" or "RPAD":
                Need(2, 3);
                Text(0);
                Number(1);
                if (a.Length > 2) Text(2);
                var left = f.Name == "LPAD";
                return Call(SqlType.VarChar, v =>
                {
                    var (s, n, fill) = (v[0].AsString, (int)Math.Clamp(Whole(v[1]), 0, 100_000_000), v.Length > 2 ? v[2].AsString : " ");
                    if (n <= s.Length) return SqlValue.Str(s[..n]);
                    if (fill.Length == 0) return v[0];
                    var pad = new StringBuilder(n);
                    while (pad.Length < n - s.Length) pad.Append(fill);
                    pad.Length = n - s.Length;
                    return SqlValue.Str(left ? pad + s : s + pad);
                });
            case "SUBSTRING":
                Need(2, 3);
                Number(1);
                if (a.Length > 2) Number(2);
                if (a[0].Type.IsBinary) return Call(new SqlType(SqlTypeCode.VarBinary, a[0].Type.Length), v => Part(v, v[0].AsBytes.Length) is var (s, e) ? SqlValue.Bytes(v[0].AsBytes[s..e]) : default);
                Text(0);
                return Call(Varying(a[0].Type), v => Part(v, v[0].AsString.Length) is var (s, e) ? SqlValue.Str(v[0].AsString[s..e]) : default);
            case "POSITION":
                Need(2);
                if (a[0].Type.IsBinary && a[1].Type.IsBinary) return Call(SqlType.Integer, v => SqlValue.Int(v[1].AsBytes.AsSpan().IndexOf(v[0].AsBytes) + 1));
                Text(0);
                Text(1);
                return Call(SqlType.Integer, v => SqlValue.Int(v[1].AsString.IndexOf(v[0].AsString, StringComparison.Ordinal) + 1));
            case "OVERLAY":
                Need(3, 4);
                Text(0);
                Text(1);
                Number(2);
                if (a.Length > 3) Number(3);
                return Call(SqlType.VarChar, v =>
                {
                    var s = v[0].AsString;
                    var from = Math.Clamp(Whole(v[2]) - 1, 0, s.Length);
                    var n = v.Length > 3 ? Whole(v[3]) : v[1].AsString.Length;
                    var to = Math.Clamp(from + n, from, s.Length);
                    return SqlValue.Str(s[..(int)from] + v[1].AsString + s[(int)to..]);
                });
            case "NORMALIZE": Need(1); Text(0); return Call(Varying(a[0].Type), v => SqlValue.Str(v[0].AsString.Normalize()));
            case "REPLACE":
                Need(3);
                for (var i = 0; i < 3; i++) Text(i);
                return Call(SqlType.VarChar, v => v[1].AsString.Length == 0 ? v[0] : SqlValue.Str(v[0].AsString.Replace(v[1].AsString, v[2].AsString, StringComparison.Ordinal)));
            case "LEFT": Need(2); Text(0); Number(1); return Call(Varying(a[0].Type), v => SqlValue.Str(v[0].AsString[..(int)Math.Clamp(Whole(v[1]), 0, v[0].AsString.Length)]));
            case "RIGHT": Need(2); Text(0); Number(1); return Call(Varying(a[0].Type), v => SqlValue.Str(v[0].AsString[^(int)Math.Clamp(Whole(v[1]), 0, v[0].AsString.Length)..]));

            // ---- Numbers
            case "ABS":
                Need(1);
                if (a[0].Type.IsInterval) return Call(a[0].Type, v => v[0].Kind == Kind.IntervalYM ? SqlValue.Months(Math.Abs(v[0].Bits)) : SqlValue.Span(Math.Abs(v[0].Bits)));
                Number(0);
                return Call(a[0].Type, v => v[0].Kind switch
                {
                    Kind.Integer => v[0].Bits == long.MinValue ? throw Err.Make("22003", "The result is out of range.") : SqlValue.Int(Math.Abs(v[0].Bits)),
                    Kind.Decimal => SqlValue.Dec(Math.Abs(v[0].AsDecimal)),
                    _ => SqlValue.Dbl(Math.Abs(v[0].AsDouble))
                });
            case "MOD":
                Need(2);
                Number(0);
                Number(1);
                return Call(a[0].Type.IsInteger && a[1].Type.IsInteger ? a[1].Type : SqlType.Common(a[0].Type, a[1].Type)!, v =>
                {
                    if (v[0].Kind == Kind.Double || v[1].Kind == Kind.Double) return SqlValue.Dbl(v[0].AsDouble % v[1].AsDouble);
                    if (v[1].AsDecimal == 0) throw Err.Make("22012", "Division by zero.");
                    if (v[0].Kind == Kind.Integer && v[1].Kind == Kind.Integer) return SqlValue.Int(v[1].Bits == -1 ? 0 : v[0].Bits % v[1].Bits);
                    return SqlValue.Dec(v[0].AsDecimal % v[1].AsDecimal);
                });
            case "FLOOR" or "CEILING" or "CEIL" or "TRUNC":
                Need(1);
                Number(0);
                var way = f.Name[0];
                return Call(a[0].Type.IsDecimal ? new SqlType(SqlTypeCode.Numeric, a[0].Type.Length < 0 ? -1 : Math.Min(SqlType.MaxPrecision, a[0].Type.Length - a[0].Type.Scale + 1)) : a[0].Type, v => v[0].Kind switch
                {
                    Kind.Integer => v[0],
                    Kind.Decimal => SqlValue.Dec(way == 'F' ? Math.Floor(v[0].AsDecimal) : way == 'C' ? Math.Ceiling(v[0].AsDecimal) : Math.Truncate(v[0].AsDecimal)),
                    _ => SqlValue.Dbl(way == 'F' ? Math.Floor(v[0].AsDouble) : way == 'C' ? Math.Ceiling(v[0].AsDouble) : Math.Truncate(v[0].AsDouble))
                });
            case "ROUND" or "ROUND_HALF_EVEN":
                Need(1, 2);
                Number(0);
                if (a.Length > 1) Number(1);
                var mode = f.Name == "ROUND" ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven;
                return Call(a[0].Type.IsDecimal ? SqlType.Numeric : a[0].Type, v =>
                {
                    var digits = v.Length > 1 ? (int)Math.Clamp(Whole(v[1]), -28, 28) : 0;
                    if (v[0].Kind == Kind.Double) return SqlValue.Dbl(digits >= 0 ? Math.Round(v[0].AsDouble, Math.Min(digits, 15), mode) : Math.Round(v[0].AsDouble / Math.Pow(10, -digits), mode) * Math.Pow(10, -digits));
                    if (v[0].Kind == Kind.Integer && digits >= 0) return v[0];
                    var d = digits >= 0 ? decimal.Round(v[0].AsDecimal, digits, mode) : decimal.Round(v[0].AsDecimal / Convert.Power10(-digits), mode) * Convert.Power10(-digits);
                    return v[0].Kind == Kind.Integer ? SqlValue.Int((long)d) : SqlValue.Dec(d);
                });
            case "SIGN": Need(1); Number(0); return Call(SqlType.Integer, v => SqlValue.Int(v[0].Kind == Kind.Double ? Math.Sign(v[0].AsDouble) : Math.Sign(v[0].AsDecimal)));
            case "POWER":
                Need(2);
                Number(0);
                Number(1);
                return Call(SqlType.Double, v => Finite(Math.Pow(v[0].AsDouble, v[1].AsDouble), "POWER"));
            case "ATAN2": Need(2); Number(0); Number(1); return Call(SqlType.Double, v => SqlValue.Dbl(Math.Atan2(v[0].AsDouble, v[1].AsDouble)));
            case "LOG":
                Need(2);
                Number(0);
                Number(1);
                return Call(SqlType.Double, v => v[0].AsDouble > 0 && v[1].AsDouble > 0 ? Finite(Math.Log(v[1].AsDouble) / Math.Log(v[0].AsDouble), "LOG") : throw Err.Make("2201E", "The argument of a logarithm must be positive."));
            case "WIDTH_BUCKET":
                Need(4);
                for (var i = 0; i < 4; i++) Number(i);
                return Call(SqlType.Integer, v =>
                {
                    double x = v[0].AsDouble, low = v[1].AsDouble, high = v[2].AsDouble;
                    var n = Whole(v[3]);
                    if (n <= 0 || low == high) throw Err.Make("2201G", "WIDTH_BUCKET needs a positive count and two different bounds.");
                    if (low < high ? x < low : x > low) return SqlValue.Int(0);
                    if (low < high ? x >= high : x <= high) return SqlValue.Int(n + 1);
                    return SqlValue.Int((long)Math.Floor((x - low) / (high - low) * n) + 1);
                });
            case "BITAND" or "BITOR" or "BITXOR":
                Need(2);
                Integer(0);
                Integer(1);
                var bit = f.Name;
                return Call(SqlType.Common(a[0].Type, a[1].Type)!, v => SqlValue.Int(bit switch { "BITAND" => v[0].Bits & v[1].Bits, "BITOR" => v[0].Bits | v[1].Bits, _ => v[0].Bits ^ v[1].Bits }));
            case "BITNOT": Need(1); Integer(0); return Call(a[0].Type, v => SqlValue.Int(~v[0].Bits));
            case "RAND": Need(0); return new XCall("RAND", SqlType.Double, a, (_, _) => SqlValue.Dbl(Random.Shared.NextDouble()), true, true);
            case "RANDOM_UUID": Need(0); return new XCall("RANDOM_UUID", SqlType.Uuid, a, (_, _) => SqlValue.Uuid(Guid.NewGuid()), true, true);

            // ---- Any type
            case "COALESCE":
                Need(1, int.MaxValue);
                a = b.Unify(a, f.Pos, out var common);
                return new XCoalesce(a, common);
            case "NULLIF":
                Need(2);
                var original = a[0];
                return new XCase([(b.Compare(BinOp.Eq, a[0], a[1], f.Pos), new XConst(SqlValue.Null, original.Type))], original, original.Type);
            case "GREATEST" or "LEAST":
                Need(1, int.MaxValue);
                a = b.Unify(a, f.Pos, out var type);
                var sign = f.Name == "GREATEST" ? 1 : -1;
                return Call(type, v =>
                {
                    var best = v[0];
                    for (var i = 1; i < v.Length; i++) if (SqlValue.Compare(v[i], best) * sign > 0) best = v[i];
                    return best;
                });

            // ---- Session
            case "CURRENT_DATE": return new XCall(f.Name, SqlType.Date, [], (c, _) => SqlValue.Date(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(c.Now, c.Zone).DateTime)));
            case "CURRENT_TIME" or "LOCALTIME":
                if (f.Name == "CURRENT_TIME") throw Err.Make("0A000", "CURRENT_TIME, which has a time zone, is not supported. Use LOCALTIME.", f.Pos);
                return new XCast(new XCall(f.Name, SqlType.Time, [], (c, _) => SqlValue.Time(TimeZoneInfo.ConvertTime(c.Now, c.Zone).TimeOfDay.Ticks)), new SqlType(SqlTypeCode.Time, -1, Digits(0)));
            case "LOCALTIMESTAMP": return new XCast(new XCall(f.Name, SqlType.Timestamp, [], (c, _) => SqlValue.Timestamp(TimeZoneInfo.ConvertTime(c.Now, c.Zone).DateTime.Ticks)), new SqlType(SqlTypeCode.Timestamp, -1, Digits(6)));
            case "CURRENT_TIMESTAMP":
                return new XCast(new XCall(f.Name, SqlType.TimestampTz, [], (c, _) => TimeZoneInfo.ConvertTime(c.Now, c.Zone) is var n ? SqlValue.TimestampTz(n.UtcTicks, (int)n.Offset.TotalMinutes) : default), new SqlType(SqlTypeCode.TimestampTz, -1, Digits(6)));
            case "CURRENT_USER" or "SESSION_USER" or "SYSTEM_USER" or "CURRENT_ROLE": return new XConst(SqlValue.Str("PUBLIC"), SqlType.VarChar);
            case "CURRENT_SCHEMA": return new XCall(f.Name, SqlType.VarChar, [], (c, _) => SqlValue.Str(c.Session.Schema));
            case "CURRENT_CATALOG": return new XCall(f.Name, SqlType.VarChar, [], (c, _) => SqlValue.Str(c.Session.Database.Name));

            // ---- JSON
            case "JSON": Need(1); Text(0); return Call(SqlType.Json, v => Convert.Cast(v[0], SqlType.Json));
            case "JSON_SCALAR": Need(1); return Call(SqlType.Json, v => SqlValue.Json(Convert.ToJson(v[0])));
            case "JSON_SERIALIZE":
                Need(1);
                if (a[0].Type.Code != SqlTypeCode.Json) Text(0);
                return Call(SqlType.VarChar, v => SqlValue.Str(v[0].AsString));
            case "JSON_OBJECT" or "JSON_ARRAY" or "JSON_VALUE" or "JSON_QUERY" or "JSON_EXISTS": return Json(b, f, a);
        }
        var known = Hints.TryGetValue(f.Name, out var hint) ? $" ISO SQL writes {hint}." : "";
        throw Err.Make("42883", $"There is no function {f.Name}.{known}", f.Pos);

        int Digits(int normal) => a.Length == 0 ? normal : (int)Math.Min(7, ((XConst)a[0]).Value.Bits);
        X Call(SqlType type, Func<SqlValue[], SqlValue> run) => new XCall(f.Name, type, a, (_, v) => run(v));
        void Need(int min, int? max = null)
        {
            if (a.Length < min || a.Length > (max ?? min)) throw Err.Make("42883", $"{f.Name} takes {(max is null || max == min ? min : max == int.MaxValue ? $"at least {min}" : $"{min} to {max}")} argument(s), not {a.Length}.", f.Pos);
        }
        void Text(int i) => a[i] = (a[i] = b.Assigned(a[i], SqlType.VarChar)).Type.IsString || a[i].Type.IsNull ? a[i] : throw Wrong(i, "a string");
        void Number(int i) { if (a[i].Type.IsString) a[i] = b.Assigned(a[i], SqlType.DecFloat); if (!a[i].Type.IsNumber && !a[i].Type.IsNull) throw Wrong(i, "a number"); }
        void Integer(int i) { if (!a[i].Type.IsInteger && !a[i].Type.IsNull) throw Wrong(i, "a whole number"); }
        DnpDbException Wrong(int i, string wanted) => Err.Make("42804", $"Argument {i + 1} of {f.Name} must be {wanted}, not {a[i].Type}.", f.Pos);
    }

    private static SqlType Varying(SqlType t) => t.Code == SqlTypeCode.Clob ? t : new SqlType(SqlTypeCode.VarChar, t.Length);
    private static long Whole(SqlValue v) => Convert.Cast(v, SqlType.BigInt).Bits;
    private static SqlValue Finite(double d, string name) => double.IsFinite(d) ? SqlValue.Dbl(d) : throw Err.Make("22003", $"The result of {name} is out of range.");

    // The characters from position v[1] on, v[2] of them, where positions outside of the string count too
    private static (int Start, int End) Part(SqlValue[] v, int length)
    {
        var from = Whole(v[1]);
        var to = (long)length + 1;
        if (v.Length > 2)
        {
            var n = Whole(v[2]);
            if (n < 0) throw Err.Make("22011", "The length of a substring cannot be negative.");
            if (from <= long.MaxValue - n) to = Math.Min(to, from + n);
        }
        var start = Math.Clamp(from, 1, (long)length + 1);
        return ((int)start - 1, (int)Math.Max(start, to) - 1);
    }

    private static X Json(Binder b, FunctionExpr f, X[] a)
    {
        var options = f.Options!;
        var returning = options.GetValueOrDefault("RETURNING") as SqlType;
        if (f.Name is "JSON_OBJECT" or "JSON_ARRAY")
        {
            var (isObject, absent) = (f.Name == "JSON_OBJECT", options.GetValueOrDefault("NULLS") is "ABSENT");
            var unique = options.GetValueOrDefault("UNIQUE") is true;
            X x = new XCall(f.Name + (absent ? " ABSENT" : ""), SqlType.Json, a, (_, v) =>
            {
                var sb = new StringBuilder(isObject ? "{" : "[");
                var keys = unique ? new HashSet<string>() : null;
                for (var i = isObject ? 1 : 0; i < v.Length; i += isObject ? 2 : 1)
                {
                    if (absent && v[i].IsNull) continue;
                    if (sb.Length > 1) sb.Append(',');
                    if (isObject)
                    {
                        if (v[i - 1].IsNull) throw Err.Make("22004", "The key of a JSON object cannot be NULL.");
                        var key = Convert.ToText(v[i - 1], null);
                        if (keys?.Add(key) == false) throw Err.Make("22030", $"The JSON object has the key '{key}' twice.");
                        sb.Append(Convert.ToJson(SqlValue.Str(key))).Append(':');
                    }
                    sb.Append(Convert.ToJson(v[i]));
                }
                return SqlValue.Json(sb.Append(isObject ? '}' : ']').ToString());
            }, strict: false);
            return returning == null ? x : new XCast(x, returning);
        }

        if (!(a[0].Type.IsString || a[0].Type.IsNull || a[0].Type.Code == SqlTypeCode.Json)) throw Err.Make("42804", $"{f.Name} reads JSON or a string, not {a[0].Type}.", f.Pos);
        var type = f.Name == "JSON_EXISTS" ? SqlType.Boolean : returning ?? (f.Name == "JSON_QUERY" ? SqlType.Json : SqlType.VarChar);
        for (var i = 2; i < a.Length; i++) a[i] = b.Coerce(a[i], type);
        object? onEmpty = options.GetValueOrDefault("EMPTY"), onError = options.GetValueOrDefault("ERROR");
        var wrapper = options.GetValueOrDefault("WRAPPER") as string;
        var name = f.Name;
        return new XCall($"{name} {string.Join(' ', options)}", type, a, (_, v) =>
        {
            if (v[0].IsNull || v[1].IsNull) return SqlValue.Null;
            try
            {
                using var document = JsonPath.Parse(v[0]);
                var found = JsonPath.Get(v[1].AsString).Find(document.RootElement);
                if (name == "JSON_EXISTS") return SqlValue.Bool(found.Count > 0);
                if (found.Count == 0) return Otherwise(onEmpty, v, "22035", "The JSON path found nothing.");
                if (name == "JSON_VALUE") return found.Count == 1 ? JsonPath.Scalar(found[0], type) : throw Err.Make("22034", "JSON_VALUE found more than one item.");
                var wrap = wrapper == "WITH" || wrapper == "CONDITIONAL" && (found.Count > 1 || found[0].ValueKind is not (JsonValueKind.Object or JsonValueKind.Array));
                if (!wrap && found.Count > 1) throw Err.Make("22034", "JSON_QUERY found more than one item. Add WITH WRAPPER.");
                return Convert.Cast(SqlValue.Json(wrap ? JsonPath.Wrap(found) : found[0].GetRawText()), type);
            }
            catch (DnpDbException ex) when (ex.SqlState.StartsWith("22") && onError is not "ERROR")
            {
                return name == "JSON_EXISTS" ? onError switch { "TRUE" => SqlValue.True, "UNKNOWN" => SqlValue.Null, _ => SqlValue.False } : Otherwise(onError, v, ex.SqlState, ex.Message);
            }
        }, strict: false);

        SqlValue Otherwise(object? choice, SqlValue[] v, string state, string message) => choice switch
        {
            null or "NULL" => SqlValue.Null,
            "ERROR" => throw Err.Make(state, message),
            int i => v[i],
            _ => Convert.Cast(SqlValue.Json((string)choice), type)
        };
    }
}
