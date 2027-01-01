using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How DuckDB names types, writes values as text, reads them, and converts between types.</summary>
internal static class DuckDbText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---- Types

    public static readonly SqlType
        Hugeint = new(SqlTypeCode.Numeric, 38) { Variant = Variant.Hugeint }, Uhugeint = new(SqlTypeCode.Numeric, 38) { Variant = Variant.Uhugeint }, Utinyint = SqlType.TinyInt with { Variant = Variant.Byte },
        Usmallint = SqlType.SmallInt with { Variant = Variant.Unsigned }, Uinteger = SqlType.Integer with { Variant = Variant.Unsigned }, Ubigint = new(SqlTypeCode.Numeric, 20) { Variant = Variant.Unsigned },
        Bit = SqlType.VarChar with { Variant = Variant.BitString }, Time = new(SqlTypeCode.Time, -1, 6), Timestamp = TimestampOf(6), TimestampTz = new(SqlTypeCode.TimestampTz, -1, 6);

    public static SqlType Decimal(int width, int scale) => new(SqlTypeCode.Numeric, Math.Min(width, 38), scale);
    /// <summary>TIMESTAMP_S, _MS, without an ending and _NS have 0, 3, 6 and 7 digits. The last of them keeps 100 ns here.</summary>
    public static SqlType TimestampOf(int digits) => new(SqlTypeCode.Timestamp, -1, digits);

    public static bool IsUnknown(SqlType t) => t.Variant == Variant.Unknown;
    /// <summary>A whole number that was written, which takes the type of what it meets. Its value is the length of the type.</summary>
    public static bool IsLiteral(SqlType t) => t.Variant == Variant.WholeLiteral;
    public static SqlType Literal(long value) => SqlType.Integer with { Variant = Variant.WholeLiteral, Length = (int)value };
    /// <summary>The type that is left when nothing gives a literal another one.</summary>
    public static SqlType Plain(SqlType t) => IsUnknown(t) ? SqlType.VarChar : IsLiteral(t) ? SqlType.Integer : t.Element is { } e && Plain(e) is var p && p != e ? t with { Element = p } : t;

    public static bool IsText(SqlType t) => t.IsString && t.Variant != Variant.BitString;
    /// <summary>Whole numbers, of any size.</summary>
    public static bool IsWhole(SqlType t) => t.IsInteger || t is { Code: SqlTypeCode.Numeric, Variant: not Variant.None };
    public static bool IsDecimal(SqlType t) => t is { Code: SqlTypeCode.Numeric or SqlTypeCode.DecFloat, Variant: Variant.None };
    private static bool IsUnsigned(SqlType t) => t.Variant is Variant.Byte or Variant.Unsigned or Variant.Uhugeint;
    /// <summary>The bits of a whole number.</summary>
    private static int Size(SqlType t) => t.Code switch { SqlTypeCode.TinyInt => 8, SqlTypeCode.SmallInt => 16, SqlTypeCode.Integer => 32, SqlTypeCode.BigInt => 64, _ => t.Variant == Variant.Unsigned ? 64 : 128 };
    private static SqlType Signed(int size) => size switch { 8 => SqlType.TinyInt, 16 => SqlType.SmallInt, 32 => SqlType.Integer, 64 => SqlType.BigInt, _ => Hugeint };

    private static readonly decimal Most = decimal.MaxValue;
    private static (decimal Low, decimal High) Range(SqlType t) => (Size(t), IsUnsigned(t)) switch
    {
        (8, true) => (0, byte.MaxValue), (16, true) => (0, ushort.MaxValue), (32, true) => (0, uint.MaxValue), (64, true) => (0, ulong.MaxValue), (_, true) => (0, Most),
        (8, _) => (sbyte.MinValue, sbyte.MaxValue), (16, _) => (short.MinValue, short.MaxValue), (32, _) => (int.MinValue, int.MaxValue), (64, _) => (long.MinValue, long.MaxValue), _ => (-Most, Most)
    };

    /// <summary>The type of a number as it is written: 1 is INTEGER, 1.50 DECIMAL(3,2), and 1e3 DOUBLE.</summary>
    public static SqlType OfLiteral(string text, in SqlValue v)
    {
        if (v.Kind == Kind.Double) return SqlType.Double;
        if (v.Kind == Kind.Integer) return v.Bits <= int.MaxValue ? SqlType.Integer : SqlType.BigInt;
        var dot = text.IndexOf('.');
        return dot < 0 ? Hugeint : Decimal(Math.Max(1, text.Length - 1), text.Length - dot - 1);
    }

    public static SqlType OfDecimal(decimal d)
    {
        var digits = Math.Abs(d).ToString(Inv).Replace(".", "").TrimStart('0').Length;
        return Decimal(Math.Max(Math.Max(digits, d.Scale), 1), d.Scale);
    }

    /// <summary>The name of a type, as typeof gives it. In errors about functions, what is written in the statement has names of its own.</summary>
    public static string NameOf(SqlType t, bool literal = false) => t.Code switch
    {
        SqlTypeCode.Null => "\"NULL\"",
        SqlTypeCode.TinyInt => t.Variant == Variant.Byte ? "UTINYINT" : "TINYINT",
        SqlTypeCode.SmallInt => t.Variant == Variant.Unsigned ? "USMALLINT" : "SMALLINT",
        SqlTypeCode.Integer => t.Variant == Variant.Unsigned ? "UINTEGER" : literal && IsLiteral(t) ? "INTEGER_LITERAL" : "INTEGER",
        SqlTypeCode.Numeric => t.Variant switch { Variant.Hugeint => "HUGEINT", Variant.Uhugeint => "UHUGEINT", Variant.Unsigned => "UBIGINT", _ => t.Length < 0 ? "DECIMAL" : $"DECIMAL({t.Length},{t.Scale})" },
        SqlTypeCode.DecFloat => "DECIMAL",
        SqlTypeCode.Real => "FLOAT",
        SqlTypeCode.Double => "DOUBLE",
        SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob => t.Variant == Variant.BitString ? "BIT" : literal && IsUnknown(t) ? "STRING_LITERAL" : "VARCHAR",
        SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob => "BLOB",
        SqlTypeCode.Time => "TIME",
        SqlTypeCode.Timestamp => t.Scale switch { 0 => "TIMESTAMP_S", <= 3 => "TIMESTAMP_MS", <= 6 => "TIMESTAMP", _ => "TIMESTAMP_NS" },
        SqlTypeCode.TimestampTz => "TIMESTAMP WITH TIME ZONE",
        SqlTypeCode.IntervalYM or SqlTypeCode.IntervalDT or SqlTypeCode.Interval => "INTERVAL",
        SqlTypeCode.Array => $"{NameOf(t.Element ?? SqlType.Null)}[{(t.Length < 0 ? "" : t.Length.ToString(Inv))}]",
        SqlTypeCode.Enum => $"ENUM({string.Join(", ", t.Enum!.Values.Select(v => $"'{v.Label.Replace("'", "''")}'"))})",
        _ => t.Code.ToString().ToUpperInvariant()
    };

    // The names that errors about numbers use
    private static string Short(SqlType t) => t.Code switch
    {
        SqlTypeCode.Double => "DOUBLE", SqlTypeCode.Real => "FLOAT", SqlTypeCode.Boolean => "BOOL",
        _ when IsWhole(t) => (IsUnsigned(t) ? "UINT" : "INT") + Size(t),
        _ => NameOf(t)
    };

    // ---- Values as text

    public static string Write(in SqlValue v, SqlType type, TimeZoneInfo? zone)
    {
        switch (v.Kind)
        {
            case Kind.Null: return "NULL";
            case Kind.Boolean: return v.IsTrue ? "true" : "false";
            case Kind.Integer: return v.Bits.ToString(Inv);
            case Kind.Decimal:
            {
                var text = v.AsDecimal.ToString(Inv);
                // .5 as DECIMAL(1,1) has no digit in front
                return type is { Variant: Variant.None, Scale: > 0 } && type.Length == type.Scale ? text.Replace("0.", ".") : text;
            }
            case Kind.Double: return Double(v.AsDouble, type.Code == SqlTypeCode.Real);
            case Kind.String or Kind.Json or Kind.Enum: return v.AsString;
            case Kind.Binary: return Blob(v.AsBytes);
            case Kind.Date: return v.AsDate.ToString("yyyy-MM-dd", Inv);
            case Kind.Time: return Clock(v.Bits);
            case Kind.Timestamp: return new DateTime(v.Bits).ToString("yyyy-MM-dd ", Inv) + Clock(v.Bits % TimeSpan.TicksPerDay);
            case Kind.TimestampTz:
                var local = PostgreSqlText.Local(v, zone);
                var minutes = (int)((local - v.Bits) / TimeSpan.TicksPerMinute);
                return new DateTime(local).ToString("yyyy-MM-dd ", Inv) + Clock(local % TimeSpan.TicksPerDay) + $"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}{(minutes % 60 == 0 ? "" : $":{Math.Abs(minutes) % 60:00}")}";
            case Kind.Interval: return Interval(v);
            case Kind.Array: return "[" + string.Join(", ", v.AsArray.Select(x => Write(x, type.Element ?? SqlType.VarChar, zone))) + "]";
            default: return Convert.ToText(v, type);
        }
    }

    private static string Clock(long ticks) => new TimeOnly(ticks).ToString("HH:mm:ss.FFFFFFF", Inv);

    private static string Blob(byte[] bytes)
    {
        var sb = new StringBuilder();
        foreach (var b in bytes)
            if (b is >= 32 and < 127 and not ((byte)'\\' or (byte)'\'' or (byte)'"')) sb.Append((char)b);
            else sb.Append(Inv, $"\\x{b:X2}");
        return sb.ToString();
    }

    public static string Double(double d, bool single)
    {
        if (double.IsNaN(d)) return double.IsNegative(d) ? "-nan" : "nan";
        if (double.IsInfinity(d)) return d < 0 ? "-inf" : "inf";
        if (d == 0) return double.IsNegative(d) ? "-0.0" : "0.0";
        var shortest = single ? ((float)d).ToString("E8", Inv) : null;
        // The shortest digits that give the same value, as digits and a power of ten
        shortest = single ? ((float)d).ToString("R", Inv) : d.ToString("R", Inv);
        var negative = shortest[0] == '-';
        if (negative) shortest = shortest[1..];
        var e = shortest.IndexOf('E');
        var exponent = e < 0 ? 0 : int.Parse(shortest.AsSpan(e + 1), NumberStyles.AllowLeadingSign, Inv);
        var mantissa = e < 0 ? shortest : shortest[..e];
        var dot = mantissa.IndexOf('.');
        var digits = mantissa.Replace(".", "");
        var point = (dot < 0 ? mantissa.Length : dot) + exponent;
        var zeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits[zeros..].TrimEnd('0');
        point -= zeros;
        var power = point - 1;
        string result;
        if (power is < -4 or >= 16) result = digits[..1] + (digits.Length > 1 ? "." + digits[1..] : "") + $"e{(power < 0 ? '-' : '+')}{Math.Abs(power):00}";
        else if (point <= 0) result = "0." + new string('0', -point) + digits;
        else if (digits.Length <= point) result = digits.PadRight(point, '0') + ".0";
        else result = digits[..point] + "." + digits[point..];
        return negative ? "-" + result : result;
    }

    public static string Interval(in SqlValue v)
    {
        var sb = new StringBuilder();
        Part(v.IntervalMonths / 12, "year");
        Part(v.IntervalMonths % 12, "month");
        Part(v.IntervalDays, "day");
        if (sb.Length > 0 && v.Bits == 0) return sb.ToString();
        if (sb.Length > 0) sb.Append(' ');
        if (v.Bits < 0) sb.Append('-');
        var ticks = Math.Abs(v.Bits);
        sb.Append(Inv, $"{ticks / TimeSpan.TicksPerHour:00}:{ticks / TimeSpan.TicksPerMinute % 60:00}:{ticks / TimeSpan.TicksPerSecond % 60:00}");
        var fraction = (ticks % TimeSpan.TicksPerSecond / 10).ToString("000000", Inv).TrimEnd('0');
        if (fraction.Length > 0) sb.Append('.').Append(fraction);
        return sb.ToString();

        void Part(int n, string unit)
        {
            if (n == 0) return;
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(Inv, $"{n} {unit}");
            if (Math.Abs(n) != 1) sb.Append('s');
        }
    }

    // ---- Text as values

    private static DnpDbException Bad(string s, SqlType to) => Err.Make(to.IsDateTime ? "22007" : "22018", $"Conversion Error: Could not convert string '{s}' to {Short(to)}");

    public static SqlValue Read(string s, SqlType to, TimeZoneInfo? zone)
    {
        switch (to.Code)
        {
            case SqlTypeCode.Null: return SqlValue.Str(s);
            case SqlTypeCode.Boolean:
                return s.Trim().ToLowerInvariant() switch { "true" or "t" or "yes" or "y" or "1" => SqlValue.True, "false" or "f" or "no" or "n" or "0" => SqlValue.False, _ => throw Bad(s, to) };
            case SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob:
                if (to.Variant != Variant.BitString) return SqlValue.Str(s);
                if (s.FirstOrDefault(c => c is not ('0' or '1')) is not '\0' and var odd) throw Err.Make("22018", $"Conversion Error: Invalid character encountered in string -> bit conversion: '{odd}'");
                return s.Length == 0 ? throw Err.Make("22018", "Conversion Error: Cannot cast empty string to BIT") : SqlValue.Str(s);
            case SqlTypeCode.Real or SqlTypeCode.Double:
            {
                var text = s.Trim();
                var d = text.TrimStart('+').ToLowerInvariant() switch
                {
                    "nan" => BitConverter.Int64BitsToDouble(0x7FF8000000000000), "infinity" or "inf" => double.PositiveInfinity, "-infinity" or "-inf" => double.NegativeInfinity,
                    _ => double.TryParse(Joined(text), NumberStyles.Float, Inv, out var x) && !double.IsInfinity(x) ? x : throw Bad(s, to)
                };
                return SqlValue.DblHigh(to.Code == SqlTypeCode.Real ? (float)d : d);
            }
            case SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob: return SqlValue.Bytes(Bytes(s));
            case SqlTypeCode.Uuid: return Guid.TryParse(s.Trim().Trim('{', '}').Replace("-", ""), out var guid) ? SqlValue.Uuid(guid) : throw Bad(s, to);
            case SqlTypeCode.Json: return SqlValue.Json(Json(s));
            case SqlTypeCode.Interval: return PostgreSqlDates.ReadInterval(s, SqlType.Interval) ?? throw Bad(s, to);
            case SqlTypeCode.Date or SqlTypeCode.Time or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz: return DuckDbDates.Read(s, to, zone);
            case SqlTypeCode.Enum when to.Enum is { } e: return e.Find(s) ?? throw Bad(s, to);
            case SqlTypeCode.Array: return Sized(SqlValue.Array([.. Items(s, to).Select(x => x == null ? SqlValue.Null : Read(x, to.Element!, zone))]), to);
        }
        if (!to.IsNumber) throw NoCast(SqlType.VarChar, to);
        var number = Joined(s.Trim());
        if (!decimal.TryParse(number, NumberStyles.Float, Inv, out var m))
        {
            if (!IsDecimal(to) || !double.TryParse(number, NumberStyles.Float, Inv, out _)) throw IsDecimal(to) ? Err.Make("22018", $"Conversion Error: Could not convert string \"{s}\" to {NameOf(to)}") : Bad(s, to);
            throw Err.Make("22003", $"Conversion Error: Could not convert string \"{s}\" to {NameOf(to)}");
        }
        if (IsDecimal(to)) return Fit(m, to, () => $"Could not convert string \"{s}\" to {NameOf(to)}");
        m = decimal.Round(m, MidpointRounding.AwayFromZero);
        var (low, high) = Range(to);
        return m >= low && m <= high ? Whole(m, to) : throw Bad(s, to);

        // 1_000
        static string Joined(string s) => s.Contains('_') && Regex.IsMatch(s, @"\d_\d") && !Regex.IsMatch(s, @"(^|\D)_|_(\D|$)") ? s.Replace("_", "") : s;
    }

    public static string Json(string s)
    {
        try { using (System.Text.Json.JsonDocument.Parse(s)) return s; }
        catch (System.Text.Json.JsonException ex)
        {
            throw Err.Make("22032", $"Conversion Error: Malformed JSON at byte {ex.BytePositionInLine ?? 0} of input: {(s.Trim().Length == 0 ? "input length is 0" : ex.BytePositionInLine >= s.Length || ex.Message.Contains("reached end of data") || ex.Message.Contains("end of data") ? "unexpected end of data" : "unexpected character")}.  Input: \"{s}\"");
        }
    }

    private static byte[] Bytes(string s)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\')
            {
                if (i + 3 >= s.Length || s[i + 1] != 'x' || !char.IsAsciiHexDigit(s[i + 2]) || !char.IsAsciiHexDigit(s[i + 3])) throw Err.Make("22018", "Conversion Error: Invalid hex escape code encountered in string -> blob conversion of string \"" + s + "\": hex escape codes must be in the form \\xAA");
                bytes.Add(System.Convert.ToByte(s.Substring(i + 2, 2), 16));
                i += 3;
            }
            else if (s[i] < 128) bytes.Add((byte)s[i]);
            else throw Err.Make("22018", $"Conversion Error: Invalid byte encountered in STRING -> BLOB conversion of string \"{s}\". All non-ascii characters must be escaped with hex codes (e.g. \\xAA)");
        }
        return [.. bytes];
    }

    // [1, NULL, 'a b', [2]]: the text of each item, or null for NULL
    private static List<string?> Items(string s, SqlType to)
    {
        var text = s.Trim();
        if (text.Length < 2 || text[0] != '[' || text[^1] != ']') throw Err.Make("22018", $"Conversion Error: Type VARCHAR with value '{s}' can't be cast to the destination type {NameOf(to)}");
        var items = new List<string?>();
        var (sb, depth, quote, quoted, any) = (new StringBuilder(), 0, '\0', false, false);
        for (var i = 1; i < text.Length - 1; i++)
        {
            var c = text[i];
            any |= !char.IsWhiteSpace(c);
            if (quote != '\0')
            {
                if (c == '\\' && i + 1 < text.Length - 1) { if (depth > 0) sb.Append(c); sb.Append(text[++i]); continue; }
                if (c == quote) { quote = '\0'; if (depth > 0) sb.Append(c); continue; }
                sb.Append(c);
                continue;
            }
            if (c is '\'' or '"' && (depth > 0 || sb.ToString().Trim().Length == 0)) { quote = c; if (depth > 0) sb.Append(c); else { sb.Clear(); quoted = true; } continue; }
            if (c is '[' or '{' or '(') depth++;
            if (c is ']' or '}' or ')') depth--;
            if (c == ',' && depth == 0) { End(); continue; }
            if (quoted && char.IsWhiteSpace(c)) continue;
            sb.Append(c);
        }
        if (any) End();
        return items;

        void End()
        {
            var item = quoted ? sb.ToString() : sb.ToString().Trim();
            items.Add(!quoted && item.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? null : item);
            sb.Clear();
            quoted = false;
        }
    }

    // ---- Conversions

    public static DnpDbException NoCast(SqlType from, SqlType to) => Err.Make("42846", $"Conversion Error: Unimplemented type for cast ({NameOf(from)} -> {NameOf(to)})");

    private static SqlValue Whole(decimal d, SqlType to) => to.IsInteger ? SqlValue.Int((long)d) : SqlValue.Dec(decimal.Truncate(d));

    // INTEGER[3] holds three
    private static SqlValue Sized(in SqlValue v, SqlType to) => to.Length < 0 || v.AsArray.Length == to.Length ? v : throw Err.Make("22018", $"Conversion Error: Cannot cast list with length {v.AsArray.Length} to array with length {to.Length}");

    private static SqlValue Fit(decimal d, SqlType to, Func<string> message)
    {
        if (to.Length < 0) return SqlValue.Dec(d);
        try { d = Convert.Rescale(d, Math.Min(to.Scale, SqlType.MaxPrecision)); }
        catch (OverflowException) { throw Err.Make("22003", "Conversion Error: " + message()); }
        return to.Length - to.Scale >= SqlType.MaxPrecision || Math.Abs(d) < Convert.Power10(to.Length - to.Scale) ? SqlValue.Dec(d) : throw Err.Make("22003", "Conversion Error: " + message());
    }

    /// <summary>Whether there is a conversion at all.</summary>
    public static bool CanCast(SqlType a, SqlType b)
    {
        if (a.IsNull || b.IsNull || IsText(a) || IsText(b) || a.Code == SqlTypeCode.Json || b.Code == SqlTypeCode.Json) return true;
        if (a.Variant == Variant.BitString || b.Variant == Variant.BitString) return a.Variant == b.Variant || a.IsNumber || b.IsNumber || a.IsBinary || b.IsBinary;
        if (a.IsNumber && b.IsNumber || a.Code == SqlTypeCode.Boolean && b.IsNumber || a.IsNumber && b.Code == SqlTypeCode.Boolean) return true;
        if (a.Element is { } x && b.Element is { } y) return CanCast(x, y);
        if (a.IsBinary && b.IsBinary || PostgreSqlText.IsInterval(a) && PostgreSqlText.IsInterval(b) || a.Code == b.Code) return true;
        return (a.Code, b.Code) is (SqlTypeCode.Date, SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz) or (SqlTypeCode.Timestamp, SqlTypeCode.Date or SqlTypeCode.Time or SqlTypeCode.TimestampTz)
            or (SqlTypeCode.TimestampTz, SqlTypeCode.Date or SqlTypeCode.Time or SqlTypeCode.Timestamp);
    }

    // The text of a JSON value, without quotes
    private static string? Inner(string json)
    {
        using var d = System.Text.Json.JsonDocument.Parse(json);
        return d.RootElement.ValueKind switch { System.Text.Json.JsonValueKind.Null => null, System.Text.Json.JsonValueKind.String => d.RootElement.GetString(), _ => d.RootElement.GetRawText() };
    }

    /// <summary>Converts as CAST does.</summary>
    public static SqlValue Cast(in SqlValue v, SqlType from, SqlType to, TimeZoneInfo? zone)
    {
        if (v.IsNull || to.IsNull) return v;
        if (v.Kind == Kind.String && from.Variant != Variant.BitString) return Read(v.AsString, to, zone);
        if (to.IsString && to.Variant != Variant.BitString) return SqlValue.Str(Write(v, from, zone));
        if (v.Kind == Kind.Json && to.Code != SqlTypeCode.Json) return Inner(v.AsString) is { } inner ? Read(inner, to, zone) : SqlValue.Null;
        switch (to.Code)
        {
            case SqlTypeCode.Boolean:
                if (v.Kind is Kind.Integer or Kind.Decimal or Kind.Double) return SqlValue.Bool(v.AsDouble != 0);
                break;
            case SqlTypeCode.VarChar when from.IsInteger: return SqlValue.Str(System.Convert.ToString(v.Bits, 2).PadLeft(64, '0')[^Size(from)..]);
            case SqlTypeCode.VarChar when v.Kind == Kind.Binary: return SqlValue.Str(string.Concat(v.AsBytes.Select(b => System.Convert.ToString(b, 2).PadLeft(8, '0'))));
            case SqlTypeCode.Real or SqlTypeCode.Double:
                if (v.Kind == Kind.Boolean) return SqlValue.DblHigh(v.IsTrue ? 1 : 0);
                if (v.Kind is not (Kind.Integer or Kind.Decimal or Kind.Double)) break;
                if (to.Code == SqlTypeCode.Double) return SqlValue.DblHigh(v.AsDouble);
                return float.IsInfinity((float)v.AsDouble) && !double.IsInfinity(v.AsDouble) ? throw OutOfRange(v) : SqlValue.DblHigh((float)v.AsDouble);
            case SqlTypeCode.TinyInt or SqlTypeCode.SmallInt or SqlTypeCode.Integer or SqlTypeCode.BigInt or SqlTypeCode.Numeric or SqlTypeCode.DecFloat:
            {
                decimal d;
                switch (v.Kind)
                {
                    case Kind.Boolean: d = v.IsTrue ? 1 : 0; break;
                    case Kind.Integer or Kind.Decimal: d = v.AsDecimal; break;
                    case Kind.Double:
                        var x = v.AsDouble;
                        if (!double.IsFinite(x) || Math.Abs(x) >= 7.9e28) throw IsDecimal(to) ? Err.Make("22003", $"Conversion Error: Could not cast value {Double(x, false)} to {NameOf(to)}") : OutOfRange(v);
                        d = IsDecimal(to) ? decimal.Parse(x.ToString(from.Code == SqlTypeCode.Real ? "G7" : "G15", Inv), NumberStyles.Float, Inv) : (decimal)Math.Round(x, MidpointRounding.ToEven);
                        break;
                    case Kind.String: return Read(v.AsString.Length is > 0 and <= 64 ? System.Convert.ToInt64(v.AsString, 2).ToString(Inv) : throw NoCast(from, to), to, zone);
                    default: throw NoCast(from, to);
                }
                var value = v;
                if (IsDecimal(to)) return Fit(d, to, () => IsDecimal(from) ? $"Casting value \"{Write(value, from, null)}\" to type {NameOf(to)} failed: value is out of range!" : $"Could not cast value {(value.Kind == Kind.Double ? value.AsDouble.ToString("F6", Inv) : Write(value, from, null))} to {NameOf(to)}");
                d = decimal.Round(d, MidpointRounding.AwayFromZero);
                var (low, high) = Range(to);
                return d >= low && d <= high ? Whole(d, to) : throw (IsDecimal(from) ? Err.Make("22003", $"Conversion Error: Failed to cast decimal value {Write(v, from, null)} to type {Short(to)}") : OutOfRange(v));
            }
            case SqlTypeCode.Date:
                if (v.Kind == Kind.Timestamp) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(v.Bits)));
                if (v.Kind == Kind.TimestampTz) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(PostgreSqlText.Local(v, zone))));
                break;
            case SqlTypeCode.Time:
                if (v.Kind is Kind.Timestamp or Kind.Time) return SqlValue.Time(Micro(v.Bits % TimeSpan.TicksPerDay));
                if (v.Kind == Kind.TimestampTz) return SqlValue.Time(PostgreSqlText.Local(v, zone) % TimeSpan.TicksPerDay);
                break;
            case SqlTypeCode.Timestamp:
                if (v.Kind == Kind.Date) return SqlValue.Timestamp(v.Bits * TimeSpan.TicksPerDay);
                if (v.Kind == Kind.Timestamp) return SqlValue.Timestamp(DuckDbDates.Fit(v.Bits, to.Scale));
                if (v.Kind == Kind.TimestampTz) return SqlValue.Timestamp(DuckDbDates.Fit(PostgreSqlText.Local(v, zone), to.Scale));
                break;
            case SqlTypeCode.TimestampTz:
                if (v.Kind == Kind.Date) return PostgreSqlText.FromLocal(v.Bits * TimeSpan.TicksPerDay, zone);
                if (v.Kind == Kind.Timestamp) return PostgreSqlText.FromLocal(Micro(v.Bits), zone);
                if (v.Kind == Kind.TimestampTz) return SqlValue.TimestampTz(Micro(v.Bits), 0);
                break;
            case SqlTypeCode.Interval:
                if (v.Kind == Kind.IntervalDT) return SqlValue.Interval(0, (int)(v.Bits / TimeSpan.TicksPerDay), v.Bits % TimeSpan.TicksPerDay);
                if (v.Kind == Kind.IntervalYM) return SqlValue.Interval((int)v.Bits, 0, 0);
                break;
            case SqlTypeCode.Enum when v.Kind == Kind.Enum: return Read(v.AsString, to, zone);
            case SqlTypeCode.Json: return v.Kind == Kind.Json ? v : SqlValue.Json(ToJson(v, from, zone));
            case SqlTypeCode.Array when v.Kind == Kind.Array:
                return Sized(SqlValue.Array(Array.ConvertAll(v.AsArray, x => Cast(x, from.Element!, to.Element!, zone))), to);
        }
        return v.Kind == to.Kind ? v : throw NoCast(from, to);

        DnpDbException OutOfRange(in SqlValue v) => Err.Make("22003", $"Conversion Error: Type {Short(from)} with value {(v.Kind == Kind.Double && double.IsFinite(v.AsDouble) ? Double(v.AsDouble, from.Code == SqlTypeCode.Real) : Write(v, from, null))} can't be cast because the value is out of range for the destination type {Short(to)}");
    }

    private static long Micro(long ticks) => ticks - ticks % 10;

    public static string ToJson(in SqlValue v, SqlType type, TimeZoneInfo? zone) => v.Kind switch
    {
        Kind.Null => "null",
        Kind.Boolean or Kind.Integer or Kind.Decimal => Write(v, type, zone),
        Kind.Double => double.IsFinite(v.AsDouble) ? Write(v, type, zone) : $"\"{Write(v, type, zone)}\"",
        Kind.Json => v.AsString,
        Kind.Array => "[" + string.Join(",", v.AsArray.Select(x => ToJson(x, type.Element!, zone))) + "]",
        _ => Quote(Write(v, type, zone))
    };

    public static string Quote(string s) => System.Text.Json.JsonSerializer.Serialize(s, Relaxed);
    private static readonly System.Text.Json.JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---- Types together

    private static bool Holds(SqlType t, SqlType literal) => Range(t) is var (low, high) && literal.Length >= low && literal.Length <= high;
    /// <summary>The type of a whole number that was written, next to one of another type.</summary>
    public static SqlType Beside(SqlType literal, SqlType other) => IsWhole(other) && !IsLiteral(other) && Holds(other, literal) ? other : SqlType.Integer;

    /// <summary>How many digits a number has as a decimal.</summary>
    public static SqlType AsDecimal(SqlType t) => IsDecimal(t) ? t.Length < 0 ? Decimal(38, Math.Max(t.Scale, 0)) : t : Decimal(Size(t) switch { 8 => 3, 16 => 5, 32 => 10, 64 => IsUnsigned(t) ? 20 : 19, _ => 38 }, 0);

    private static SqlType Wholes(SqlType a, SqlType b, bool operands)
    {
        if (IsUnsigned(a) == IsUnsigned(b)) return Size(a) >= Size(b) ? a : b;
        var (signed, other) = IsUnsigned(a) ? (b, a) : (a, b);
        if (Size(signed) > Size(other)) return signed;
        if (Size(other) == 128) return SqlType.Double;
        // Operators are only there for some types
        return operands ? Size(other) == 64 ? Hugeint : SqlType.BigInt : Signed(Size(other) * 2);
    }

    /// <summary>The type in which two numbers meet; with an operator, others can be in the way.</summary>
    public static SqlType Numbers(SqlType a, SqlType b, bool operands)
    {
        if (IsLiteral(a)) a = Beside(a, b);
        if (IsLiteral(b)) b = Beside(b, a);
        if (a.Code == SqlTypeCode.Double || b.Code == SqlTypeCode.Double) return SqlType.Double;
        if (a.Code == SqlTypeCode.Real || b.Code == SqlTypeCode.Real) return SqlType.Real;
        if (!IsDecimal(a) && !IsDecimal(b)) return Wholes(a, b, operands);
        var (x, y) = (AsDecimal(a), AsDecimal(b));
        var scale = Math.Max(x.Scale, y.Scale);
        return Decimal(Math.Max(x.Length - x.Scale, y.Length - y.Scale) + scale, scale);
    }

    /// <summary>The type that holds values of both, for CASE, lists and the like; null when there is none. UNION makes text of everything else.</summary>
    public static SqlType? Common(SqlType a, SqlType b)
    {
        if (b.IsNull) return a;
        if (a.IsNull) return b;
        if (a == b) return IsLiteral(a) ? SqlType.Integer : a;
        if (IsUnknown(a)) return b;
        if (IsUnknown(b)) return a;
        if (a.IsNumber && b.IsNumber) return Numbers(a, b, false);
        if (a.Code == SqlTypeCode.Boolean && b.IsNumber) return Plain(b);
        if (b.Code == SqlTypeCode.Boolean && a.IsNumber) return Plain(a);
        if (IsText(a) && IsText(b)) return SqlType.VarChar;
        if (a.Code == SqlTypeCode.Enum || b.Code == SqlTypeCode.Enum) return (a.Code == b.Code || IsText(a) || IsText(b)) ? a.Enum != null && a.Enum == b.Enum ? a : SqlType.VarChar : null;
        if (a.Code == SqlTypeCode.Json && IsText(b) || b.Code == SqlTypeCode.Json && IsText(a)) return SqlType.Json;
        if (a.IsBinary && b.IsBinary) return SqlType.Blob;
        if (PostgreSqlText.IsInterval(a) && PostgreSqlText.IsInterval(b)) return SqlType.Interval;
        if (a.IsDateTime && b.IsDateTime && a.Code != SqlTypeCode.Time && b.Code != SqlTypeCode.Time)
            return a.Code == SqlTypeCode.TimestampTz || b.Code == SqlTypeCode.TimestampTz ? TimestampTz : a.Code == SqlTypeCode.Date ? b : b.Code == SqlTypeCode.Date ? a : a.Scale >= b.Scale ? a : b;
        if (a.Element is { } x && b.Element is { } y) return Common(x, y) is { } e ? SqlType.ArrayOf(e) with { Length = a.Length == b.Length ? a.Length : -1 } : null;
        return a.Code == b.Code && a.Variant == b.Variant ? a : null;
    }

    public static string InvalidRange(string what, SqlType type, in SqlValue a, string op, in SqlValue b) => IsDecimal(type)
        ? $"Out of Range Error: Overflow in {what} of DECIMAL({type.Length}) ({Write(a, type, null)} {op} {Write(b, type, null)}). You might want to add an explicit cast to a bigger decimal."
        : $"Out of Range Error: Overflow in {what} of {Short(type)} ({Write(a, type, null)} {op} {Write(b, type, null)})!";

    /// <summary>A result that has to fit its type.</summary>
    public static SqlValue Within(decimal d, SqlType type, string what, in SqlValue a, string op, in SqlValue b)
    {
        if (IsDecimal(type)) return type.Length - type.Scale >= SqlType.MaxPrecision || Math.Abs(d) < Convert.Power10(type.Length - type.Scale) ? SqlValue.Dec(d.Scale == type.Scale ? d : Convert.Rescale(d, Math.Min(type.Scale, 28))) : throw Err.Make("22003", InvalidRange(what, type, a, op, b));
        var (low, high) = Range(type);
        return d >= low && d <= high ? Whole(d, type) : throw Err.Make("22003", InvalidRange(what, type, a, op, b));
    }

    // ---- Regular expressions

    private static readonly ConcurrentDictionary<(string, RegexOptions), Regex> Known = new();

    public static Regex Expression(string pattern, string? flags = null)
    {
        var options = RegexOptions.CultureInvariant;
        foreach (var f in flags ?? "")
            options |= f switch { 'i' => RegexOptions.IgnoreCase, 's' => RegexOptions.Singleline, 'm' or 'n' or 'p' => RegexOptions.Multiline, 'c' or 'g' or 'l' => 0, _ => throw Err.Make("2201S", $"Invalid Input Error: Unrecognized Regex option {f}") };
        if (Known.Count > 500) Known.Clear();
        try { return Known.GetOrAdd((flags?.Contains('l') == true ? Regex.Escape(pattern) : pattern, options), k => new Regex(k.Item1, k.Item2, TimeSpan.FromSeconds(5))); }
        catch (ArgumentException ex) { throw Err.Make("2201B", $"Invalid Input Error: {ex.Message}"); }
    }

    // ---- Errors

    private static readonly string[] Categories = ["Binder", "Catalog", "Parser", "Conversion", "Constraint", "Out of Range", "Invalid Input", "TransactionContext", "Not implemented", "IO", "Dependency", "INTERNAL", "Permission", "Syntax", "Interrupt", "Invalid"];

    /// <summary>The error with DuckDB's category in front, which is all that it has in place of a state.</summary>
    public static DnpDbException Translated(DnpDbException ex)
    {
        if (ex.SqlState is "57014" or "HYT00" or "40001" || Array.Exists(Categories, c => ex.Message.StartsWith(c + " Error: ", StringComparison.Ordinal))) return ex;
        var category = ex.SqlState switch
        {
            "42601" => "Parser", "0A000" => "Not implemented", "42P01" or "42P06" or "42P07" or "42710" or "42704" or "3F000" or "42809" or "42883" => "Catalog", "42P10" or "42846" => "Binder",
            ['2', '2', ..] => ex.SqlState is "22003" ? "Out of Range" : ex.SqlState is "22012" or "22023" ? "Invalid Input" : "Conversion", ['2', '3', ..] => "Constraint", ['2', '5', ..] or ['4', '0', ..] => "TransactionContext", ['2', '1', ..] => "Invalid Input",
            ['2', 'B', ..] => "Dependency", ['4', '2', ..] => "Binder", ['X', 'X', ..] => "INTERNAL", _ => "Invalid Input"
        };
        var message = ex.Message.Replace("The string is not closed.", "unterminated string literal").Replace("The quoted name is not closed.", "unterminated quoted identifier");
        return ex.Said($"{category} Error: {message}");
    }
}
