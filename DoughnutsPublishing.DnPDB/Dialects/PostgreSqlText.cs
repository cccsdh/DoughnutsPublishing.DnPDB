using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How PostgreSQL names types, writes values as text, reads them, and converts between types.</summary>
internal static class PostgreSqlText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---- Types

    public static bool IsText(SqlType t) => t.IsString;
    public static bool IsUnknown(SqlType t) => t.Variant == Variant.Unknown;

    /// <summary>The name of a type, as format_type and error messages give it.</summary>
    public static string NameOf(SqlType t, bool plain = false) => t.Code switch
    {
        SqlTypeCode.Null => "unknown",
        SqlTypeCode.Array when t.Variant == Variant.Row => "record",
        SqlTypeCode.Clob => t.Variant == Variant.Inet ? "inet" : "text",
        SqlTypeCode.VarChar when t.Variant == Variant.Unknown => "unknown",
        SqlTypeCode.VarChar when t.Variant == Variant.Citext => "citext",
        SqlTypeCode.VarChar => "character varying" + Of(t.Length),
        SqlTypeCode.Char => "character" + Of(t.Length),
        SqlTypeCode.TinyInt or SqlTypeCode.SmallInt => "smallint",
        SqlTypeCode.Numeric when t.Variant == Variant.Money => "money",
        SqlTypeCode.Numeric => t.Length < 0 || plain ? "numeric" : $"numeric({t.Length},{t.Scale})",
        SqlTypeCode.DecFloat => "numeric",
        SqlTypeCode.Double => "double precision",
        SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob => "bytea",
        SqlTypeCode.Time => $"time{Digits(t)} without time zone",
        SqlTypeCode.Timestamp => $"timestamp{Digits(t)} without time zone",
        SqlTypeCode.TimestampTz => $"timestamp{Digits(t)} with time zone",
        SqlTypeCode.IntervalYM or SqlTypeCode.IntervalDT or SqlTypeCode.Interval => "interval",
        SqlTypeCode.Json => t.Variant == Variant.Jsonb ? "jsonb" : "json",
        SqlTypeCode.Array => NameOf(t.Element!, plain) + "[]",
        SqlTypeCode.Enum => t.Enum is not { } e ? t.Variant.ToString().ToLowerInvariant() : e.Schema == "public" ? Quoted(e.Name) : $"{Quoted(e.Schema)}.{Quoted(e.Name)}",
        _ => t.Code.ToString().ToLowerInvariant()
    };

    /// <summary>The name that a type has in pg_type, which a column gets that is only a cast.</summary>
    public static string ShortName(SqlType t) => t.Code switch
    {
        SqlTypeCode.TinyInt or SqlTypeCode.SmallInt => "int2",
        SqlTypeCode.Integer => "int4",
        SqlTypeCode.BigInt => "int8",
        SqlTypeCode.Real => "float4",
        SqlTypeCode.Double => "float8",
        SqlTypeCode.Boolean => "bool",
        SqlTypeCode.Char => "bpchar",
        SqlTypeCode.VarChar when t.Variant == Variant.None => "varchar",
        SqlTypeCode.Time => "time",
        SqlTypeCode.Timestamp => "timestamp",
        SqlTypeCode.TimestampTz => "timestamptz",
        SqlTypeCode.Array when t.Variant != Variant.Row => "_" + ShortName(t.Element!),
        _ => NameOf(t, true)
    };

    /// <summary>A name as it is written in SQL.</summary>
    public static string Quoted(string name) => PostgreSqlFunctions.Identifier(name);

    private static string Of(int length) => length < 0 ? "" : $"({length})";
    private static string Digits(SqlType t) => t.Scale >= 6 ? "" : $"({t.Scale})";

    // ---- Values as text

    public static string Write(in SqlValue v, SqlType type, TimeZoneInfo? zone)
    {
        switch (v.Kind)
        {
            case Kind.Null: return "";
            case Kind.Boolean: return v.IsTrue ? "true" : "false";
            case Kind.Integer: return v.Bits.ToString(Inv);
            case Kind.Decimal: return type.Variant == Variant.Money ? (v.AsDecimal < 0 ? "-$" : "$") + Math.Abs(v.AsDecimal).ToString("#,##0.00", Inv) : v.AsDecimal.ToString(Inv);
            case Kind.Double: return Double(v.AsDouble, type.Code == SqlTypeCode.Real);
            case Kind.String or Kind.Json or Kind.Enum: return v.AsString;
            case Kind.Binary: return "\\x" + System.Convert.ToHexStringLower(v.AsBytes);
            case Kind.Date: return v.AsDate.ToString("yyyy-MM-dd", Inv);
            case Kind.Time: return Clock(v.Bits);
            case Kind.Timestamp: return new DateTime(v.Bits).ToString("yyyy-MM-dd ", Inv) + Clock(v.Bits % TimeSpan.TicksPerDay);
            case Kind.TimestampTz:
                var local = Local(v, zone);
                return new DateTime(local).ToString("yyyy-MM-dd ", Inv) + Clock(local % TimeSpan.TicksPerDay) + Offset((int)((local - v.Bits) / TimeSpan.TicksPerMinute));
            case Kind.Interval: return Interval(v);
            case Kind.Array when type.Variant == Variant.Row: return "(" + string.Join(",", v.AsArray.Select((x, i) => x.IsNull ? "" : Field(Write(x, type.Fields![i].Type, zone)))) + ")";
            case Kind.Array: return Array(v.AsArray, type.Element ?? SqlType.VarChar, zone);
            default: return Convert.ToText(v, type);
        }
    }

    // A field of a row, with quotes if need be
    private static string Field(string s) => s.Length > 0 && !s.Any(c => c is '"' or '\\' or '(' or ')' or ',' || char.IsWhiteSpace(c)) ? s : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\"\"") + "\"";

    private static string Offset(int minutes) => $"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}{(minutes % 60 == 0 ? "" : $":{Math.Abs(minutes) % 60:00}")}";

    private static string Clock(long ticks)
    {
        var text = new TimeOnly(ticks).ToString("HH:mm:ss.ffffff", Inv).TrimEnd('0');
        return text[^1] == '.' ? text[..^1] : text;
    }

    public static long Local(in SqlValue v, TimeZoneInfo? zone) => v.Bits + (zone ?? TimeZoneInfo.Utc).GetUtcOffset(new DateTime(v.Bits, DateTimeKind.Utc)).Ticks is >= 0 and <= 3155378975999999999 and var ticks ? ticks
        : throw Err.Make("22008", "The timestamp is out of range in this time zone.");
    public static SqlValue FromLocal(long ticks, TimeZoneInfo? zone)
    {
        zone ??= TimeZoneInfo.Utc;
        var at = new DateTime(ticks, DateTimeKind.Unspecified);
        // An hour that the clocks skipped counts as the time before they were changed
        var offset = zone.IsInvalidTime(at) ? zone.GetUtcOffset(at.AddHours(-1)) : zone.IsAmbiguousTime(at) ? zone.GetAmbiguousTimeOffsets(at).Min() : zone.GetUtcOffset(at);
        return SqlValue.TimestampTz(ticks - offset.Ticks, 0);
    }

    public static string Double(double d, bool single)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsInfinity(d)) return d < 0 ? "-Infinity" : "Infinity";
        if (d == 0) return double.IsNegative(d) ? "-0" : "0";
        // The shortest digits that give the same value
        var text = single ? ((float)d).ToString("E8", Inv) : null;
        var shortest = single ? ((float)d).ToString("R", Inv) : d.ToString("R", Inv);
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
        if (power < -4 || power >= (single ? 6 : 15)) result = digits[..1] + (digits.Length > 1 ? "." + digits[1..] : "") + $"e{(power < 0 ? '-' : '+')}{Math.Abs(power):00}";
        else if (point <= 0) result = "0." + new string('0', -point) + digits;
        else if (digits.Length <= point) result = digits.PadRight(point, '0');
        else result = digits[..point] + "." + digits[point..];
        _ = text;
        return negative ? "-" + result : result;
    }

    public static string Interval(in SqlValue v)
    {
        var sb = new StringBuilder();
        var before = false;
        Part(v.IntervalMonths / 12, "year");
        Part(v.IntervalMonths % 12, "mon");
        Part(v.IntervalDays, "day");
        if (sb.Length > 0 && v.Bits == 0) return sb.ToString();
        if (sb.Length > 0) sb.Append(' ');
        if (v.Bits < 0) sb.Append('-');
        else if (before) sb.Append('+');
        var ticks = Math.Abs(v.Bits);
        sb.Append(Inv, $"{ticks / TimeSpan.TicksPerHour:00}:{ticks / TimeSpan.TicksPerMinute % 60:00}:{ticks / TimeSpan.TicksPerSecond % 60:00}");
        var fraction = (ticks % TimeSpan.TicksPerSecond / 10).ToString("000000", Inv).TrimEnd('0');
        if (fraction.Length > 0) sb.Append('.').Append(fraction);
        return sb.ToString();

        void Part(int n, string unit)
        {
            if (n == 0) return;
            if (sb.Length > 0) sb.Append(' ');
            if (before && n > 0) sb.Append('+');
            sb.Append(Inv, $"{n} {unit}");
            if (n != 1) sb.Append('s');
            before = n < 0;
        }
    }

    public static string Array(SqlValue[] items, SqlType element, TimeZoneInfo? zone)
    {
        var sb = new StringBuilder("{");
        foreach (var v in items)
        {
            if (sb.Length > 1) sb.Append(',');
            if (v.IsNull) { sb.Append("NULL"); continue; }
            // Booleans are shorter in arrays
            var text = v.Kind == Kind.Boolean ? v.IsTrue ? "t" : "f" : Write(v, element, zone);
            var quote = text.Length == 0 || text.Equals("NULL", StringComparison.OrdinalIgnoreCase) || text.AsSpan().IndexOfAny("{},\"\\") >= 0 || text.Any(char.IsWhiteSpace);
            if (quote) sb.Append('"').Append(text.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            else sb.Append(text);
        }
        return sb.Append('}').ToString();
    }

    // ---- Text as values

    private static string Short(string s) => s.Length <= 60 ? s : s[..60] + "...";
    private static DnpDbException Bad(string s, SqlType to) => Err.Make(to.IsDateTime || to.Code == SqlTypeCode.Interval ? "22007" : "22P02", $"'{Short(s)}' is not a valid {NameOf(to, true)}.");
    private static DnpDbException Range(string s, SqlType to) => Err.Make("22003", $"{Short(s)} is out of range for {NameOf(to)}.");

    public static SqlValue Read(string s, SqlType to, TimeZoneInfo? zone)
    {
        switch (to.Code)
        {
            case SqlTypeCode.Boolean: return Bool(s.Trim().ToLowerInvariant()) is { } b ? SqlValue.Bool(b) : throw Bad(s, to);
            case SqlTypeCode.TinyInt or SqlTypeCode.SmallInt or SqlTypeCode.Integer or SqlTypeCode.BigInt:
            {
                var text = s.Trim().Replace("_", "");
                if (!Int128.TryParse(text, NumberStyles.AllowLeadingSign, Inv, out var n)) throw text.Length > 30 && text.TrimStart('-', '+').All(char.IsAsciiDigit) ? Range(s, to) : Bad(s, to);
                return n >= long.MinValue && n <= long.MaxValue ? Whole((long)n, to) : throw Range(s, to);
            }
            case SqlTypeCode.Numeric or SqlTypeCode.DecFloat:
            {
                var text = to.Variant == Variant.Money ? s.Replace("$", "").Replace(",", "") : s.Trim();
                if (!decimal.TryParse(text, NumberStyles.Float, Inv, out var d))
                    throw double.TryParse(text, NumberStyles.Float, Inv, out var big) && double.IsFinite(big) ? Range(s, to) : Bad(s, to);
                return Decimal(d, to);
            }
            case SqlTypeCode.Real or SqlTypeCode.Double:
            {
                var text = s.Trim();
                double d;
                switch (text.ToLowerInvariant())
                {
                    case "nan": d = double.NaN; break;
                    case "infinity" or "inf" or "+infinity": d = double.PositiveInfinity; break;
                    case "-infinity" or "-inf": d = double.NegativeInfinity; break;
                    default:
                        if (!double.TryParse(text, NumberStyles.Float, Inv, out d)) throw Bad(s, to);
                        if (double.IsInfinity(d) || to.Code == SqlTypeCode.Real && float.IsInfinity((float)d)) throw Range(s, to);
                        break;
                }
                return SqlValue.Dbl(to.Code == SqlTypeCode.Real ? (float)d : d);
            }
            case SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob:
                if (to.Variant == Variant.Inet && s.Length > 0 && !System.Net.IPAddress.TryParse(s.Trim().Split('/')[0], out _)) throw Bad(s, to);
                return SqlValue.Str(s);
            case SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob: return SqlValue.Bytes(Bytes(s, to));
            case SqlTypeCode.Uuid: return Guid.TryParse(s.Trim().Replace("-", ""), out var guid) ? SqlValue.Uuid(guid) : throw Bad(s, to);
            case SqlTypeCode.Json: return PostgreSqlJson.Read(s, to.Variant == Variant.Jsonb);
            case SqlTypeCode.Interval: return Fit(PostgreSqlDates.ReadInterval(s, to) ?? throw Bad(s, to), to);
            case SqlTypeCode.Date or SqlTypeCode.Time or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz: return PostgreSqlDates.Read(s, to, zone);
            case SqlTypeCode.Array: return SqlValue.Array(Items(s, to.Element!, zone));
            case SqlTypeCode.Enum when to.Enum is { } e: return e.Find(s) ?? throw Err.Make("22P02", $"'{Short(s)}' is no value of {NameOf(to)}. It has {string.Join(", ", e.Values.Take(20).Select(x => x.Label))}.");
            default: throw Err.Make("42846", $"A string cannot be converted to {NameOf(to)}.");
        }
    }

    private static bool? Bool(string s)
    {
        if (s.Length == 0) return null;
        if (s == "on" || s == "1" || "true".StartsWith(s) || "yes".StartsWith(s)) return true;
        return s is "off" or "of" or "0" || "false".StartsWith(s) || "no".StartsWith(s) ? false : null;
    }

    private static byte[] Bytes(string s, SqlType to)
    {
        if (s.StartsWith("\\x", StringComparison.Ordinal))
        {
            try { return System.Convert.FromHexString(string.Concat(s.AsSpan(2).ToString().Where(c => !char.IsWhiteSpace(c)))); }
            catch (FormatException) { throw Err.Make("22023", $"'{Short(s)}' has something else than pairs of hexadecimal digits."); }
        }
        var bytes = new List<byte>();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\') { bytes.AddRange(Encoding.UTF8.GetBytes(s, i, 1)); continue; }
            if (i + 1 < s.Length && s[i + 1] == '\\') { bytes.Add((byte)'\\'); i++; continue; }
            if (i + 3 >= s.Length || !s.AsSpan(i + 1, 3).ToString().All(c => c is >= '0' and <= '7')) throw Bad(s, to);
            bytes.Add(System.Convert.ToByte(s.Substring(i + 1, 3), 8));
            i += 3;
        }
        return [.. bytes];
    }

    // {1,NULL,"a b"}
    private static SqlValue[] Items(string s, SqlType element, TimeZoneInfo? zone)
    {
        var i = 0;
        Blank();
        if (i >= s.Length || s[i++] != '{') throw Malformed();
        var items = new List<SqlValue>();
        Blank();
        if (i < s.Length && s[i] == '}') { i++; Blank(); return i == s.Length ? [] : throw Malformed(); }
        while (true)
        {
            Blank();
            if (i >= s.Length) throw Malformed();
            if (s[i] == '{') throw Err.Unsupported("An array with more than one dimension");
            var sb = new StringBuilder();
            var quoted = s[i] == '"';
            if (quoted)
            {
                for (i++; ; i++)
                {
                    if (i >= s.Length) throw Malformed();
                    if (s[i] == '"') { i++; break; }
                    if (s[i] == '\\' && ++i >= s.Length) throw Malformed();
                    sb.Append(s[i]);
                }
                Blank();
            }
            else
            {
                for (; i < s.Length && s[i] is not (',' or '}'); i++)
                {
                    if (s[i] is '{' or '"') throw Malformed();
                    if (s[i] == '\\' && ++i >= s.Length) throw Malformed();
                    sb.Append(s[i]);
                }
            }
            var text = quoted ? sb.ToString() : sb.ToString().TrimEnd();
            if (!quoted && text.Length == 0) throw Malformed();
            items.Add(!quoted && text.Equals("NULL", StringComparison.OrdinalIgnoreCase) ? SqlValue.Null : Fit(Read(text, element, zone), element));
            if (i >= s.Length) throw Malformed();
            if (s[i] == ',') { i++; continue; }
            if (s[i++] != '}') throw Malformed();
            Blank();
            return i == s.Length ? [.. items] : throw Malformed();
        }

        void Blank() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        DnpDbException Malformed() => Err.Make("22P02", $"'{Short(s)}' is not a valid array.");
    }

    // ---- Conversions

    private static SqlValue Whole(long n, SqlType to)
    {
        var fits = to.Code switch { SqlTypeCode.Integer => n == (int)n, SqlTypeCode.BigInt => true, _ => n == (short)n };
        return fits ? SqlValue.Int(n) : throw Range(n.ToString(Inv), to);
    }

    private static SqlValue Decimal(decimal d, SqlType to)
    {
        if (to.Variant == Variant.Money) return SqlValue.Dec(Convert.Rescale(d, 2));
        if (to.Length < 0) return SqlValue.Dec(d);
        d = Convert.Rescale(d, Math.Min(to.Scale, SqlType.MaxPrecision));
        return to.Length - to.Scale > SqlType.MaxPrecision || Math.Abs(d) < Convert.Power10(to.Length - to.Scale) ? SqlValue.Dec(d) : throw Range(d.ToString(Inv), to);
    }

    /// <summary>Rounds to the digits of a type, and cuts a string to its length.</summary>
    public static SqlValue Fit(in SqlValue v, SqlType to)
    {
        switch (v.Kind)
        {
            case Kind.String when to.Length >= 0:
                var s = v.AsString;
                if (s.Length > to.Length) return SqlValue.Str(s[..to.Length]);
                return to.Code == SqlTypeCode.Char && s.Length < to.Length ? SqlValue.Str(s.PadRight(to.Length)) : v;
            case Kind.Decimal: return Decimal(v.AsDecimal, to);
            case Kind.Time: return SqlValue.Time(Math.Min(PostgreSqlDates.Round(v.Bits, to.Scale), TimeSpan.TicksPerDay - 1));
            case Kind.Timestamp: return SqlValue.Timestamp(PostgreSqlDates.Round(v.Bits, to.Scale));
            case Kind.TimestampTz: return SqlValue.TimestampTz(PostgreSqlDates.Round(v.Bits, to.Scale), 0);
            case Kind.Interval: return PostgreSqlDates.Fit(v, to);
            default: return v;
        }
    }

    /// <summary>Converts as CAST does. Whether it is allowed at all is for the binder to say.</summary>
    public static SqlValue Cast(in SqlValue v, SqlType from, SqlType to, TimeZoneInfo? zone)
    {
        if (v.IsNull) return v;
        if (to.IsString) return Fit(v.Kind == Kind.String ? from.Code == SqlTypeCode.Char && to.Code != SqlTypeCode.Char ? SqlValue.Str(v.AsString.TrimEnd(' ')) : to.Variant == Variant.Inet ? Read(v.AsString, to, zone) : v : SqlValue.Str(Write(v, from, zone)), to);
        if (v.Kind == Kind.String) return Fit(Read(v.AsString, to, zone), to);
        switch (to.Code)
        {
            case SqlTypeCode.Boolean:
                if (v.Kind == Kind.Integer) return SqlValue.Bool(v.Bits != 0);
                break;
            case SqlTypeCode.TinyInt or SqlTypeCode.SmallInt or SqlTypeCode.Integer or SqlTypeCode.BigInt:
                switch (v.Kind)
                {
                    case Kind.Boolean: return SqlValue.Int(v.IsTrue ? 1 : 0);
                    case Kind.Integer: return Whole(v.Bits, to);
                    case Kind.Decimal: return decimal.Round(v.AsDecimal, MidpointRounding.AwayFromZero) is var d && d >= long.MinValue && d <= long.MaxValue ? Whole((long)d, to) : throw Range(Write(v, from, zone), to);
                    case Kind.Double: return Math.Round(v.AsDouble, MidpointRounding.ToEven) is >= -9.2233720368547758e18 and < 9.2233720368547758e18 and var f ? Whole((long)f, to) : throw Range(Write(v, from, zone), to);
                }
                break;
            case SqlTypeCode.Numeric or SqlTypeCode.DecFloat:
                if (v.Kind == Kind.Double)
                {
                    if (!double.IsFinite(v.AsDouble)) throw Err.Make("22003", "A numeric cannot hold NaN or infinity here.");
                    return Fit(decimal.TryParse(v.AsDouble.ToString(from.Code == SqlTypeCode.Real ? "G6" : "G15", Inv), NumberStyles.Float, Inv, out var n) ? SqlValue.Dec(n) : throw Range(Write(v, from, zone), to), to);
                }
                if (v.Kind is Kind.Integer or Kind.Decimal) return Fit(SqlValue.Dec(v.AsDecimal), to);
                break;
            case SqlTypeCode.Real or SqlTypeCode.Double:
                if (v.Kind is not (Kind.Integer or Kind.Decimal or Kind.Double)) break;
                if (to.Code == SqlTypeCode.Double) return SqlValue.Dbl(v.AsDouble);
                var single = (float)v.AsDouble;
                return float.IsInfinity(single) && !double.IsInfinity(v.AsDouble) ? throw Range(Write(v, from, zone), to) : SqlValue.Dbl(single);
            case SqlTypeCode.Date:
                if (v.Kind == Kind.Timestamp) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(v.Bits)));
                if (v.Kind == Kind.TimestampTz) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(Local(v, zone))));
                break;
            case SqlTypeCode.Time:
                if (v.Kind == Kind.Timestamp) return Fit(SqlValue.Time(v.Bits % TimeSpan.TicksPerDay), to);
                if (v.Kind == Kind.TimestampTz) return Fit(SqlValue.Time(Local(v, zone) % TimeSpan.TicksPerDay), to);
                if (v.Kind == Kind.Interval) return Fit(SqlValue.Time(((v.Bits % TimeSpan.TicksPerDay) + TimeSpan.TicksPerDay) % TimeSpan.TicksPerDay), to);
                break;
            case SqlTypeCode.Timestamp:
                if (v.Kind == Kind.Date) return SqlValue.Timestamp(v.Bits * TimeSpan.TicksPerDay);
                if (v.Kind == Kind.TimestampTz) return Fit(SqlValue.Timestamp(Local(v, zone)), to);
                break;
            case SqlTypeCode.TimestampTz:
                if (v.Kind == Kind.Date) return FromLocal(v.Bits * TimeSpan.TicksPerDay, zone);
                if (v.Kind == Kind.Timestamp) return Fit(FromLocal(v.Bits, zone), to);
                break;
            case SqlTypeCode.Interval:
                if (v.Kind == Kind.Time) return SqlValue.Interval(0, 0, v.Bits);
                if (v.Kind == Kind.IntervalDT) return SqlValue.Interval(0, (int)(v.Bits / TimeSpan.TicksPerDay), v.Bits % TimeSpan.TicksPerDay);
                if (v.Kind == Kind.IntervalYM) return SqlValue.Interval((int)v.Bits, 0, 0);
                break;
            case SqlTypeCode.Json when v.Kind == Kind.Json: return to.Variant == Variant.Jsonb && from.Variant != Variant.Jsonb ? PostgreSqlJson.Read(v.AsString, true) : v;
            case SqlTypeCode.Array when v.Kind == Kind.Array:
                var items = new SqlValue[v.AsArray.Length];
                for (var i = 0; i < items.Length; i++) items[i] = Cast(v.AsArray[i], from.Element!, to.Element!, zone);
                return SqlValue.Array(items);
        }
        if (v.Kind == Kind.Enum && to.IsNumber) return Whole(v.Bits, to);
        if (v.Kind == Kind.Enum && to.Enum is { } labels) return labels.Find(v.AsString) ?? v;
        if (v.Kind == Kind.Json) return PostgreSqlJson.Scalar(v.AsString, to, zone);
        return v.Kind == to.Kind ? Fit(v, to) : throw Err.Make("42846", $"{NameOf(from)} cannot be converted to {NameOf(to)}.");
    }

    /// <summary>How far a conversion goes without being asked for: 0 by itself, 1 into a column, 2 only with CAST, and 3 never.</summary>
    public static int Conversion(SqlType a, SqlType b)
    {
        if (a.IsNull || b.IsNull || a.Variant == Variant.Unknown) return 0;
        if (a.Code == SqlTypeCode.Enum && a.Enum == null) return b.IsInteger || a.Variant == b.Variant ? 0 : b.IsString ? 1 : 3;
        if (b.Code == SqlTypeCode.Enum && b.Enum == null) return a.IsInteger || a.IsString ? 0 : 3;
        if (a.Enum != null && b.Enum != null) return a.Enum == b.Enum ? 0 : 3;
        if (a.Variant == Variant.Row || b.Variant == Variant.Row) return b.Variant == a.Variant ? 0 : b.IsString ? 1 : 3;
        if (a.IsNumber && b.IsNumber)
        {
            // smallint, integer, bigint, numeric, real, double precision
            if (a.Variant == Variant.Money != (b.Variant == Variant.Money)) return 1;
            return Rank(a) <= Rank(b) ? 0 : 1;
        }
        if (a.IsString && b.IsString) return 0;
        if (a.IsBinary && b.IsBinary) return 0;
        if (a.Code == SqlTypeCode.Array && b.Code == SqlTypeCode.Array) return a.Element == b.Element ? 0 : Conversion(a.Element!, b.Element!) is var c && c == 0 && a.Element!.Kind != b.Element!.Kind ? 1 : c;
        if (a.Code == b.Code) return a.Variant == b.Variant ? 0 : 1;
        if (b.IsString) return 1;
        if (a.IsString) return 2;
        if (IsInterval(a) && IsInterval(b)) return 0;
        return (a.Code, b.Code) switch
        {
            (SqlTypeCode.Date, SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz) or (SqlTypeCode.Timestamp, SqlTypeCode.TimestampTz) or (SqlTypeCode.Time, SqlTypeCode.Interval) => 0,
            (SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz, SqlTypeCode.Date or SqlTypeCode.Time) or (SqlTypeCode.TimestampTz, SqlTypeCode.Timestamp) or (SqlTypeCode.Interval, SqlTypeCode.Time) => 1,
            (SqlTypeCode.Boolean, SqlTypeCode.Integer) or (SqlTypeCode.Integer, SqlTypeCode.Boolean) => 2,
            (SqlTypeCode.Json, SqlTypeCode.Boolean or SqlTypeCode.SmallInt or SqlTypeCode.Integer or SqlTypeCode.BigInt or SqlTypeCode.Numeric or SqlTypeCode.Real or SqlTypeCode.Double) when a.Variant == Variant.Jsonb => 2,
            _ => 3
        };
    }

    public static bool IsInterval(SqlType t) => t.IsInterval || t.Code == SqlTypeCode.Interval;
    private static int Rank(SqlType t) => t.Code switch { SqlTypeCode.TinyInt or SqlTypeCode.SmallInt => 0, SqlTypeCode.Integer => 1, SqlTypeCode.BigInt => 2, SqlTypeCode.Numeric or SqlTypeCode.DecFloat => 3, SqlTypeCode.Real => 4, _ => 5 };

    /// <summary>The type that holds values of both, for CASE, UNION, ARRAY and the like; null when there is none.</summary>
    public static SqlType? Common(SqlType a, SqlType b)
    {
        if (a == b || b.IsNull) return a;
        if (a.IsNull) return b;
        if (IsUnknown(a)) return b;
        if (IsUnknown(b)) return a;
        if (a.Variant == Variant.Row || b.Variant == Variant.Row) return null;
        if (a.Code == SqlTypeCode.Enum || b.Code == SqlTypeCode.Enum) return a.Code == b.Code && a.Enum == b.Enum && a.Variant == b.Variant ? a : a.Enum == null && b.Enum == null && (a.IsInteger || b.IsInteger || a.Code == b.Code) ? SqlType.BigInt : null;
        if (a.IsNumber && b.IsNumber)
        {
            var wider = Rank(a) >= Rank(b) ? a : b;
            return wider.IsDecimal && wider.Variant == Variant.None ? SqlType.Numeric : wider;
        }
        if (a.IsString && b.IsString) return a.Code == b.Code ? a with { Length = -1, Code = a.Code == SqlTypeCode.Char ? SqlTypeCode.VarChar : a.Code, Variant = a.Variant == b.Variant ? a.Variant : Variant.None } : SqlType.Clob;
        if (IsInterval(a) && IsInterval(b)) return SqlType.Interval;
        if (a.IsDateTime && b.IsDateTime && a.Code != SqlTypeCode.Time && b.Code != SqlTypeCode.Time) return new SqlType(a.Code > b.Code ? a.Code : b.Code, -1, 6);
        if (a.Code == SqlTypeCode.Array && b.Code == SqlTypeCode.Array) return a.Element!.Kind == b.Element!.Kind && Common(a.Element, b.Element) is { } e && Conversion(a, b) == 0 ? SqlType.ArrayOf(e) : null;
        if (a.IsBinary && b.IsBinary) return SqlType.VarBinary;
        return a.Code == b.Code && a.Variant == b.Variant ? a with { Scale = Math.Max(a.Scale, b.Scale) } : null;
    }
}
