using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What a conversion does with a value that does not fit.</summary>
internal enum Fit : byte
{
    /// <summary>CAST, and values that meet others: takes what can be used, and gives NULL for dates that are none.</summary>
    Loose,
    /// <summary>A column in the strict mode: an error.</summary>
    Strict,
    /// <summary>A column without it, or with IGNORE: the nearest value that fits.</summary>
    Nearest
}

/// <summary>MySQL's types, and how it reads and writes their values.</summary>
internal static class MySqlText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---- Types

    public static readonly SqlType UnsignedLong = new(SqlTypeCode.Numeric, 20) { Variant = Variant.Unsigned };
    public static SqlType Time(int scale) => new(SqlTypeCode.IntervalDT, 3, scale, IntervalField.Hour, IntervalField.Second);
    public static SqlType Decimals(int scale) => new(SqlTypeCode.Numeric, SqlType.MaxPrecision, Math.Min(scale, SqlType.MaxPrecision));

    public static SqlType EnumOf(List<string> labels, bool set)
    {
        // The labels are the name, so that two are the same type if they have the same values
        var name = $"{(set ? "set" : "enum")}({string.Join(',', labels.Select(l => $"'{l.Replace("'", "''")}'"))})";
        return new SqlType(SqlTypeCode.Enum) { Variant = set ? Variant.Set : Variant.None, Enum = new EnumDef("", name, [.. labels.Select((l, i) => (l, set ? 1L << i : i + 1L))]) };
    }

    public static bool IsUnsigned(SqlType t) => t.Variant is Variant.Unsigned or Variant.Byte or Variant.MediumUnsigned or Variant.Bits;
    /// <summary>Whether a type is a whole number of MySQL, whatever it is kept in.</summary>
    public static bool IsWhole(SqlType t) => t.IsInteger || t.Code == SqlTypeCode.Numeric && t.Variant is Variant.Unsigned or Variant.Bits;

    public static SqlType TypeOf(in SqlValue v)
    {
        if (v.Kind == Kind.Double) return SqlType.Double;
        if (v.Kind == Kind.Integer) return SqlType.BigInt;
        var d = v.AsDecimal;
        if (d.Scale == 0 && d is >= 0 and <= ulong.MaxValue) return UnsignedLong;
        return Decimals(d.Scale) with { Length = Math.Clamp(Math.Max(d.Scale, decimal.Truncate(Math.Abs(d)).ToString(Inv).Length + d.Scale), 1, SqlType.MaxPrecision) };
    }

    /// <summary>A type for a value whose own is not known.</summary>
    public static SqlType TypeOfAny(in SqlValue v) => v.Kind switch
    {
        Kind.Null => SqlType.Null, Kind.Integer or Kind.Decimal or Kind.Double => TypeOf(v), Kind.Binary => SqlType.VarBinary, Kind.Date => SqlType.Date, Kind.Timestamp => new(SqlTypeCode.Timestamp, -1, 6),
        Kind.TimestampTz => new(SqlTypeCode.TimestampTz, -1, 6), Kind.IntervalDT => Time(6), Kind.Json => SqlType.Jsonb, Kind.Boolean => SqlType.BigInt, _ => SqlType.VarChar
    };

    public static string Fraction(SqlType t) => t.Scale == 0 ? "" : $"({t.Scale})";

    /// <summary>The type as SHOW and information_schema write it.</summary>
    public static string NameOf(SqlType t) => t.Code switch
    {
        SqlTypeCode.Null => "null",
        SqlTypeCode.Boolean => "tinyint(1)",
        SqlTypeCode.TinyInt => t.Variant == Variant.Byte ? "tinyint unsigned" : t.Length == 1 ? "tinyint(1)" : "tinyint",
        SqlTypeCode.SmallInt => t.Variant == Variant.Year ? "year" : t.Variant == Variant.Unsigned ? "smallint unsigned" : "smallint",
        SqlTypeCode.Integer => t.Variant switch { Variant.Medium => "mediumint", Variant.MediumUnsigned => "mediumint unsigned", Variant.Unsigned => "int unsigned", _ => "int" },
        SqlTypeCode.BigInt => "bigint",
        SqlTypeCode.Numeric => t.Variant switch { Variant.Unsigned => "bigint unsigned", Variant.Bits => $"bit({t.Length})", _ => $"decimal({(t.Length < 0 ? 65 : t.Length)},{t.Scale})" },
        SqlTypeCode.DecFloat or SqlTypeCode.Double => "double",
        SqlTypeCode.Real => "float",
        SqlTypeCode.Char => $"char({t.Length})",
        SqlTypeCode.VarChar when t.Length >= 0 => $"varchar({t.Length})",
        SqlTypeCode.VarChar or SqlTypeCode.Clob => t.Length switch { 255 => "tinytext", 65535 => "text", 16777215 => "mediumtext", _ => "longtext" },
        SqlTypeCode.Binary => $"binary({t.Length})",
        SqlTypeCode.VarBinary when t.Length >= 0 => $"varbinary({t.Length})",
        SqlTypeCode.VarBinary or SqlTypeCode.Blob => t.Length switch { 255 => "tinyblob", 65535 => "blob", 16777215 => "mediumblob", _ => "longblob" },
        SqlTypeCode.Date => "date",
        SqlTypeCode.IntervalDT => "time" + Fraction(t),
        SqlTypeCode.Timestamp => "datetime" + Fraction(t),
        SqlTypeCode.TimestampTz => "timestamp" + Fraction(t),
        SqlTypeCode.Json => "json",
        SqlTypeCode.Enum => t.Enum?.Name ?? "enum",
        _ => t.Code.ToString().ToLowerInvariant(),
    };

    public static string Quoted(string name) => "`" + name.Replace("`", "``") + "`";

    /// <summary>What a column that cannot be NULL gets where no value is an error only in the strict mode.</summary>
    public static SqlValue Implicit(ColumnDef c) => c.Type.Code switch
    {
        SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz => throw Err.Make("22007", $"Column {c.Name} would become 0000-00-00, which is not supported.").As(1292),
        SqlTypeCode.Enum => c.Type.Variant == Variant.Set ? SqlValue.Enum(0, "") : SqlValue.Enum(1, c.Type.Enum!.Values[0].Label),
        SqlTypeCode.Json => MySqlJson.Read("null"),
        _ => c.Type.IsString ? SqlValue.Str("").Marked(MarkOf(c.Type)) : c.Type.IsBinary ? SqlValue.Bytes(new byte[c.Type.Code == SqlTypeCode.Binary ? c.Type.Length : 0]) : c.Type.Code == SqlTypeCode.IntervalDT ? SqlValue.Span(0)
            : c.Type.IsFloat ? SqlValue.Dbl(0) : c.Type.IsDecimal ? SqlValue.Dec(0) : SqlValue.Int(0)
    };

    // ---- Collations

    public static Variant? Collation(string name)
    {
        name = name.ToLowerInvariant();
        if (name is "binary" or "utf8mb4_0900_bin") return Variant.Bin0900;
        if (name.EndsWith("_bin")) return Variant.Bin;
        if (name.EndsWith("_as_cs") || name.EndsWith("_as_cs_ks") || name.EndsWith("_general_cs")) return Variant.AsCs;
        if (name.EndsWith("_as_ci")) return Variant.AsCi;
        if (name.EndsWith("_0900_ai_ci")) return Variant.None;
        if (name.EndsWith("_ci")) return name.Contains("unicode") ? Variant.UnicodeCi : Variant.GeneralCi;
        return null;
    }

    /// <summary>The usual collation of a character set.</summary>
    public static Variant OfCharset(string name) => name.ToLowerInvariant() is "utf8mb4" ? Variant.None : Variant.GeneralCi;

    public static bool IsCollation(Variant v) => v is >= Variant.AsCi and <= Variant.UnicodeCi;

    public static string CollationName(SqlType t) => t.Variant switch
    {
        Variant.AsCi => "utf8mb4_0900_as_ci", Variant.AsCs => "utf8mb4_0900_as_cs", Variant.Bin => "utf8mb4_bin", Variant.Bin0900 => "utf8mb4_0900_bin",
        Variant.GeneralCi => "utf8mb4_general_ci", Variant.UnicodeCi => "utf8mb4_unicode_ci", _ => "utf8mb4_0900_ai_ci"
    };

    /// <summary>How strings of a type compare.</summary>
    public static short MarkOf(SqlType t) => t.Variant switch
    {
        Variant.AsCi => SqlValue.MySql | SqlValue.Accents,
        Variant.AsCs => SqlValue.MySql | SqlValue.Accents | SqlValue.Case,
        Variant.Bin => SqlValue.MySql | SqlValue.ByCharacter | SqlValue.Padded,
        Variant.Bin0900 => SqlValue.MySql | SqlValue.ByCharacter,
        Variant.GeneralCi or Variant.UnicodeCi => SqlValue.MySql | SqlValue.Padded,
        _ => SqlValue.MySql
    };

    /// <summary>The collation of two strings that meet. One that compares characters as they are goes before others.</summary>
    public static Variant Stronger(Variant a, Variant b) => a == b || !IsCollation(b) ? a : !IsCollation(a) || b is Variant.Bin or Variant.Bin0900 ? b : a;

    // ---- The type of values that come together

    public static SqlType Common(SqlType a, SqlType b)
    {
        if (a == b || b.IsNull) return a;
        if (a.IsNull) return b;
        if (a.Code == SqlTypeCode.Boolean) a = SqlType.BigInt;
        if (b.Code == SqlTypeCode.Boolean) b = SqlType.BigInt;
        if (a.IsNumber && b.IsNumber)
        {
            if (a.IsFloat || b.IsFloat) return a.Code == b.Code ? a : SqlType.Double;
            if (IsWhole(a) && IsWhole(b))
            {
                if (IsUnsigned(a) != IsUnsigned(b)) return a.Code == SqlTypeCode.Numeric || b.Code == SqlTypeCode.Numeric ? Decimals(0) with { Length = 20 } : SqlType.BigInt;
                if (a.Variant is Variant.Bits or Variant.Year || b.Variant is Variant.Bits or Variant.Year) return IsUnsigned(a) ? UnsignedLong : SqlType.BigInt;
                return a.Code > b.Code ? a : a.Code == b.Code ? a with { Length = -1 } : b;
            }
            var scale = Math.Max(Scale(a), Scale(b));
            return new SqlType(SqlTypeCode.Numeric, Math.Min(Math.Max(Whole(a), Whole(b)) + scale, SqlType.MaxPrecision), scale);
        }
        if (a.IsBinary && b.IsBinary) return new SqlType(a.Code == SqlTypeCode.Blob || b.Code == SqlTypeCode.Blob ? SqlTypeCode.Blob : SqlTypeCode.VarBinary, a.Length < 0 || b.Length < 0 ? -1 : Math.Max(a.Length, b.Length));
        if (a.IsBinary || b.IsBinary) return SqlType.VarBinary;
        if (a.Code == SqlTypeCode.IntervalDT && b.Code == SqlTypeCode.IntervalDT) return Time(Math.Max(a.Scale, b.Scale));
        if (a.IsDateTime && b.IsDateTime)
            return a.Code == b.Code ? a with { Scale = Math.Max(a.Scale, b.Scale) } : new SqlType(SqlTypeCode.Timestamp, -1, Math.Max(a.Code == SqlTypeCode.Date ? 0 : a.Scale, b.Code == SqlTypeCode.Date ? 0 : b.Scale));
        if (a.IsDateTime && b.Code == SqlTypeCode.IntervalDT || b.IsDateTime && a.Code == SqlTypeCode.IntervalDT) return new SqlType(SqlTypeCode.Timestamp, -1, Math.Max(a.Scale, b.Scale));
        if (a.Code == SqlTypeCode.Json && b.Code == SqlTypeCode.Json) return a;
        int x = Width(a), y = Width(b);
        var large = a.Code == SqlTypeCode.Clob || b.Code == SqlTypeCode.Clob || a.Code == SqlTypeCode.Json || b.Code == SqlTypeCode.Json;
        return new SqlType(large ? SqlTypeCode.Clob : SqlTypeCode.VarChar, large || x < 0 || y < 0 ? -1 : Math.Max(x, y)) { Variant = Stronger(Of(a), Of(b)) };

        static Variant Of(SqlType t) => t.IsString && IsCollation(t.Variant) ? t.Variant : Variant.None;
    }

    private static int Width(SqlType t) => t.IsString ? t.Length : t.IsNumber ? t.IsFloat ? 22 : t.IsInteger ? 20 : 31 : t.Code switch { SqlTypeCode.Date => 10, SqlTypeCode.IntervalDT => 17, SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz => 26, _ => -1 };
    private static int Whole(SqlType t) => t.IsInteger ? t.Code switch { SqlTypeCode.TinyInt => 3, SqlTypeCode.SmallInt => 5, SqlTypeCode.Integer => 10, _ => 19 } : t.Length < 0 ? SqlType.MaxPrecision : t.Length - t.Scale;
    /// <summary>The decimals of a number that is no floating point one, or of a date as a number.</summary>
    public static int Scale(SqlType t) => t.IsDecimal && !IsWhole(t) || t.Code is SqlTypeCode.IntervalDT or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz ? t.Scale : 0;

    // ---- Numbers

    /// <summary>The number at the start of a text, or 0. Clean says whether there is nothing else.</summary>
    public static SqlValue Number(string s, out bool clean)
    {
        int i = 0, n = s.Length;
        while (i < n && char.IsWhiteSpace(s[i])) i++;
        var from = i;
        if (i < n && s[i] is '+' or '-') i++;
        var digits = i;
        var (dot, exponent) = (false, false);
        while (i < n && (char.IsAsciiDigit(s[i]) || s[i] == '.' && !dot)) { if (s[i] == '.') dot = true; i++; }
        if (i - digits - (dot ? 1 : 0) == 0) { clean = false; return SqlValue.Int(0); }
        if (i < n && s[i] is 'e' or 'E')
        {
            var k = i + 1;
            if (k < n && s[k] is '+' or '-') k++;
            if (k < n && char.IsAsciiDigit(s[k])) { exponent = true; while (k < n && char.IsAsciiDigit(s[k])) k++; i = k; }
        }
        clean = s.AsSpan(i).TrimEnd().Length == 0;
        var text = s.AsSpan(from, i - from);
        if (!exponent && !dot && long.TryParse(text, NumberStyles.AllowLeadingSign, Inv, out var whole)) return SqlValue.Int(whole);
        if (!exponent && text.Length <= 28 && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Inv, out var d)) return SqlValue.Dec(d);
        var f = double.Parse(text, NumberStyles.Float, Inv);
        return SqlValue.Dbl(double.IsFinite(f) ? f : f > 0 ? double.MaxValue : double.MinValue);
    }

    /// <summary>A value as a number: a date as 20240229, a time as 101112, and a text as what it starts with.</summary>
    public static SqlValue Number(in SqlValue v, SqlType from, out bool clean)
    {
        clean = true;
        switch (v.Kind)
        {
            case Kind.Null or Kind.Integer or Kind.Decimal or Kind.Double: return v;
            case Kind.Boolean: return SqlValue.Int(v.Bits);
            case Kind.Enum: return SqlValue.Int(v.Bits);
            case Kind.String: return Number(v.AsString, out clean);
            case Kind.Json: return v.AsString is "true" or "false" ? SqlValue.Int(v.AsString == "true" ? 1 : 0) : Number(v.AsString is ['"', .. var inner, '"'] ? inner : v.AsString, out clean);
            case Kind.Binary: return Number(Encoding.UTF8.GetString(v.AsBytes), out clean);
            case Kind.Date: { var d = v.AsDate; return SqlValue.Int(d.Year * 10000L + d.Month * 100 + d.Day); }
            case Kind.IntervalDT:
            {
                var t = Math.Abs(v.Bits);
                var n = t / TimeSpan.TicksPerHour * 10000 + t / TimeSpan.TicksPerMinute % 60 * 100 + t / TimeSpan.TicksPerSecond % 60;
                return WithFraction(v.Bits < 0 ? -n : n, v.Bits < 0 ? -(t % TimeSpan.TicksPerSecond) : t % TimeSpan.TicksPerSecond, from.Scale);
            }
            case Kind.Timestamp:
            {
                var d = new DateTime(v.Bits);
                return WithFraction(((d.Year * 100L + d.Month) * 100 + d.Day) * 1000000 + d.Hour * 10000 + d.Minute * 100 + d.Second, v.Bits % TimeSpan.TicksPerSecond, from.Scale);
            }
            default: throw Err.Make("42846", $"{NameOf(from)} cannot be used as a number.");
        }

        static SqlValue WithFraction(long n, long ticks, int scale) => scale == 0 ? SqlValue.Int(n) : SqlValue.Dec(Convert.Rescale(n + ticks / 10_000_000m, scale));
    }

    /// <summary>The bytes of 0x41 as a number.</summary>
    public static SqlValue OfBytes(byte[] b)
    {
        ulong n = 0;
        foreach (var x in b.AsSpan(Math.Max(0, b.Length - 8))) n = n << 8 | x;
        return SqlValue.Dec(n);
    }

    public static string Text(double d)
    {
        if (d == 0) return "0";
        var s = d.ToString("R", Inv);
        var e = s.IndexOf('E');
        var (digits, power) = (e < 0 ? s : s[..e], e < 0 ? 0 : int.Parse(s.AsSpan(e + 1), Inv));
        var sign = digits[0] == '-' ? "-" : "";
        digits = digits.TrimStart('-');
        var dot = digits.IndexOf('.');
        var whole = dot < 0 ? digits : digits[..dot];
        digits = dot < 0 ? digits : whole + digits[(dot + 1)..];
        power += whole.Length;
        var skipped = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');
        power -= skipped;
        // Now it is 0.digits * 10^power
        if (power is > 15 or < -14) return $"{sign}{digits[0]}{(digits.Length > 1 ? "." + digits[1..] : "")}e{power - 1}";
        if (power <= 0) return $"{sign}0.{new string('0', -power)}{digits}";
        return power >= digits.Length ? sign + digits.PadRight(power, '0') : $"{sign}{digits[..power]}.{digits[power..]}";
    }

    // ---- Dates and times

    /// <summary>The decimals of the seconds in a text.</summary>
    public static int Digits(string s)
    {
        var dot = s.LastIndexOf('.');
        return dot < 0 ? 0 : Math.Min(6, s.Skip(dot + 1).TakeWhile(char.IsAsciiDigit).Count());
    }

    /// <summary>A text or number as a date, time or datetime. Null if it is none, and with whole also if something else follows.</summary>
    public static SqlValue? Moment(string s, SqlType to, bool whole = false, TimeZoneInfo? zone = null)
    {
        if (to.Code == SqlTypeCode.IntervalDT)
        {
            if (Duration(s, out var t, out var rest) && !(whole && rest)) return Math.Abs(t) <= MaxTime ? SqlValue.Span(Rounded(t, to.Scale)) : whole ? null : SqlValue.Span(Math.Sign(t) * MaxTime);
            return LooksDated(s) && DateTimeOf(s, out var at, out _, out _, zone) ? SqlValue.Span(Rounded(at % TimeSpan.TicksPerDay, to.Scale)) : null;
        }
        if (!DateTimeOf(s, out var ticks, out var timed, out var garbage, zone) || garbage && whole) return null;
        if (to.Code == SqlTypeCode.Date) return whole && timed ? null : SqlValue.Date(DateOnly.FromDateTime(new DateTime(ticks)));
        ticks = Rounded(ticks, to.Scale);
        return ticks <= DateTime.MaxValue.Ticks ? SqlValue.Timestamp(ticks) : null;
    }

    public const long MaxTime = (838 * 3600L + 59 * 60 + 59) * TimeSpan.TicksPerSecond;

    private static bool LooksDated(string s) => s.AsSpan().Trim() is { Length: > 7 } t && (t.IndexOf('-') is > 0 and < 5 || t.IndexOf('/') is > 0 and < 5);

    /// <summary>Rounds to so many decimals of a second.</summary>
    public static long Rounded(long ticks, int scale)
    {
        var unit = (long)Convert.Power10(7 - Math.Min(scale, 6));
        var half = ticks < 0 ? -unit / 2 : unit / 2;
        return (ticks + half) / unit * unit;
    }

    private static bool DateTimeOf(string s, out long ticks, out bool timed, out bool garbage, TimeZoneInfo? zone)
    {
        (ticks, timed, garbage) = (0, false, false);
        s = s.Trim();
        Span<int> parts = stackalloc int[6];
        parts.Clear();
        int count = 0, i = 0;
        var fraction = 0L;
        var run = 0;
        while (run < s.Length && char.IsAsciiDigit(s[run])) run++;
        if (run is 6 or 8 or 12 or 14 && (run == s.Length || s[run] is '.' or 'T' or ' ' || run >= 8))
        {
            // 20240229 and 20240229101112
            var at = 0;
            var year = run is 8 or 14 ? 4 : 2;
            parts[0] = int.Parse(s.AsSpan(0, year), Inv);
            if (year == 2) parts[0] += parts[0] < 70 ? 2000 : 1900;
            at = year;
            count = 1;
            while (at < run) { parts[count++] = int.Parse(s.AsSpan(at, 2), Inv); at += 2; }
            i = run;
            if (count > 3) timed = true;
        }
        else
        {
            while (count < 6 && i < s.Length)
            {
                var from = i;
                while (i < s.Length && char.IsAsciiDigit(s[i]) && i - from < (count == 0 ? 4 : 2)) i++;
                if (i == from) break;
                parts[count] = int.Parse(s.AsSpan(from, i - from), Inv);
                if (count == 0 && i - from == 2) parts[0] += parts[0] < 70 ? 2000 : 1900;
                count++;
                if (count == 6 || i >= s.Length) break;
                var before = i;
                if (count == 3) { if (s[i] is 'T' or ' ') while (i < s.Length && s[i] is 'T' or ' ') i++; else break; }
                else if (char.IsPunctuation(s[i]) || char.IsSymbol(s[i])) { if (count > 3 && s[i] is '+' or '-' or '.' && count > 3) break; i++; }
                else break;
                if (i >= s.Length || !char.IsAsciiDigit(s[i])) { i = before; break; }
            }
            if (count < 3) return false;
            timed = count > 3;
        }
        if (timed && i < s.Length && s[i] == '.')
        {
            i++;
            var n = 0;
            for (; i < s.Length && char.IsAsciiDigit(s[i]); i++, n++) if (n < 7) fraction = fraction * 10 + (s[i] - '0');
            for (; n < 7; n++) fraction *= 10;
        }
        int? offset = null;
        if (timed && s.Length - i == 6 && s[i] is '+' or '-' && s.Length - i == 6 && Convert.TryOffset(s.AsSpan(i), out var minutes)) { offset = minutes; i = s.Length; }
        garbage = i < s.Length;
        if (parts[0] is < 1 or > 9999 || parts[1] is < 1 or > 12 || parts[2] < 1 || parts[2] > DateTime.DaysInMonth(parts[0], parts[1]) || parts[3] > 23 || parts[4] > 59 || parts[5] > 59) return false;
        ticks = new DateTime(parts[0], parts[1], parts[2], parts[3], parts[4], parts[5]).Ticks + fraction;
        if (offset is { } o)
        {
            var utc = ticks - o * TimeSpan.TicksPerMinute;
            ticks = utc + (zone ?? TimeZoneInfo.Utc).GetUtcOffset(new DateTime(utc, DateTimeKind.Utc)).Ticks;
        }
        return true;
    }

    // [-][days ]hours:minutes[:seconds[.fraction]], or digits alone
    private static bool Duration(string text, out long ticks, out bool garbage)
    {
        (ticks, garbage) = (0, false);
        var s = text.AsSpan().Trim();
        var negative = s.Length > 0 && s[0] == '-';
        if (negative) s = s[1..].TrimStart();
        if (s.Length == 0 || !char.IsAsciiDigit(s[0])) return false;
        if (LooksDated(text)) return false;
        long days = 0;
        var blank = s.IndexOf(' ');
        if (blank > 0 && int.TryParse(s[..blank], NumberStyles.None, Inv, out var d) && blank + 1 < s.Length) { days = d; s = s[(blank + 1)..].TrimStart(); }
        Span<long> parts = stackalloc long[3];
        parts.Clear();
        int i = 0, count = 0;
        while (count < 3)
        {
            var from = i;
            while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            if (i == from || !long.TryParse(s[from..i], NumberStyles.None, Inv, out parts[count])) return false;
            count++;
            if (count < 3 && i + 1 < s.Length && s[i] == ':' && char.IsAsciiDigit(s[i + 1])) i++;
            else break;
        }
        long hours = parts[0], minutes = parts[1], seconds = parts[2];
        // 101112 is a time without its colons, 12 are seconds, and after days hours come first
        if (count == 1 && days == 0 && blank < 0) (hours, minutes, seconds) = (parts[0] / 10000, parts[0] / 100 % 100, parts[0] % 100);
        long fraction = 0;
        if (i < s.Length && s[i] == '.')
        {
            var n = 0;
            for (i++; i < s.Length && char.IsAsciiDigit(s[i]); i++, n++) if (n < 7) fraction = fraction * 10 + (s[i] - '0');
            for (; n < 7; n++) fraction *= 10;
        }
        garbage = i < s.Length;
        if (minutes > 59 || seconds > 59 || hours > 100000) return false;
        ticks = (((days * 24 + hours) * 60 + minutes) * 60 + seconds) * TimeSpan.TicksPerSecond + fraction;
        if (negative) ticks = -ticks;
        return true;
    }

    public static string Clock(long ticks, int scale)
    {
        var t = Math.Abs(ticks);
        var s = $"{(ticks < 0 ? "-" : "")}{t / TimeSpan.TicksPerHour:00}:{t / TimeSpan.TicksPerMinute % 60:00}:{t / TimeSpan.TicksPerSecond % 60:00}";
        return scale == 0 ? s : s + "." + (t % TimeSpan.TicksPerSecond).ToString("0000000", Inv)[..Math.Min(scale, 6)];
    }

    // ---- Text

    public static string Text(in SqlValue v, SqlType type) => v.Kind switch
    {
        Kind.Null => "",
        Kind.Boolean => v.IsTrue ? "1" : "0",
        Kind.Integer when type.Variant == Variant.Year => v.Bits.ToString("0000", Inv),
        Kind.Integer => v.Bits.ToString(Inv),
        Kind.Decimal => v.AsDecimal.ToString(Inv),
        Kind.Double => type.Code == SqlTypeCode.Real ? Text(double.Parse(((float)v.AsDouble).ToString("R", Inv), Inv)) : Text(v.AsDouble),
        Kind.String or Kind.Json or Kind.Enum => v.AsString,
        Kind.Binary => Encoding.UTF8.GetString(v.AsBytes),
        Kind.Date => v.AsDate.ToString("yyyy-MM-dd", Inv),
        Kind.Timestamp => new DateTime(v.Bits).ToString("yyyy-MM-dd ", Inv) + Clock(v.Bits % TimeSpan.TicksPerDay, type.Scale),
        Kind.IntervalDT => Clock(v.Bits, type.Scale),
        Kind.Uuid => v.AsGuid.ToString(),
        _ => Convert.ToText(v, type)
    };

    // ---- Conversion

    /// <summary>Gives a value another type. Column is for messages.</summary>
    public static SqlValue To(in SqlValue v, SqlType from, SqlType to, Fit fit, TimeZoneInfo? zone = null, string? column = null)
    {
        if (v.IsNull) return v;
        switch (to.Code)
        {
            case SqlTypeCode.Null: return v;
            case SqlTypeCode.Boolean: return SqlValue.Bool(Number(v, from, out _).AsDouble != 0);
            case SqlTypeCode.TinyInt: return to.Variant == Variant.Byte ? Whole(v, 0, 255) : Whole(v, sbyte.MinValue, sbyte.MaxValue);
            case SqlTypeCode.SmallInt when to.Variant == Variant.Year: return YearOf(v);
            case SqlTypeCode.SmallInt: return to.Variant == Variant.Unsigned ? Whole(v, 0, ushort.MaxValue) : Whole(v, short.MinValue, short.MaxValue);
            case SqlTypeCode.Integer:
                return to.Variant switch { Variant.Unsigned => Whole(v, 0, uint.MaxValue), Variant.Medium => Whole(v, -8388608, 8388607), Variant.MediumUnsigned => Whole(v, 0, 16777215), _ => Whole(v, int.MinValue, int.MaxValue) };
            case SqlTypeCode.BigInt: return Whole(v, long.MinValue, long.MaxValue);
            case SqlTypeCode.Numeric when to.Variant == Variant.Unsigned: return Whole(v, 0, ulong.MaxValue);
            case SqlTypeCode.Numeric when to.Variant == Variant.Bits:
            {
                var n = v.Kind == Kind.Binary ? OfBytes(v.AsBytes) : v.Kind == Kind.String ? OfBytes(Encoding.UTF8.GetBytes(v.AsString)) : Whole(v, 0, ulong.MaxValue);
                var most = to.Length >= 64 ? ulong.MaxValue : (1UL << to.Length) - 1;
                return n.AsDecimal <= most ? SqlValue.Dec(n.AsDecimal) : fit == Fit.Strict ? throw Err.Make("22001", $"{n} is too long for {For()}{NameOf(to)}.").As(1406) : SqlValue.Dec(most);
            }
            case SqlTypeCode.Numeric or SqlTypeCode.DecFloat:
            {
                var n = Read(v, "decimal");
                if (to.Length < 0 || to.Code == SqlTypeCode.DecFloat) return n.Kind == Kind.Double ? SqlValue.Dec(Bounded(n.AsDouble)) : SqlValue.Dec(n.AsDecimal);
                var d = Convert.Rescale(n.Kind == Kind.Double ? Bounded(n.AsDouble) : n.AsDecimal, to.Scale);
                var digits = to.Length - to.Scale;
                if (digits > SqlType.MaxPrecision || Math.Abs(d) < Convert.Power10(digits)) return SqlValue.Dec(d);
                if (fit == Fit.Strict) throw OutOfRange(d.ToString(Inv));
                // 999.99
                var edge = (digits == 0 ? 1m : Convert.Power10(Math.Min(digits, 28 - to.Scale))) - 1 / Convert.Power10(to.Scale);
                return SqlValue.Dec(Convert.Rescale(d < 0 ? -edge : edge, to.Scale));
            }
            case SqlTypeCode.Real or SqlTypeCode.Double:
            {
                var d = Read(v, "DOUBLE").AsDouble;
                if (to.Code != SqlTypeCode.Real) return SqlValue.Dbl(d);
                var f = (float)d;
                return !float.IsInfinity(f) ? SqlValue.Dbl(f) : fit == Fit.Strict ? throw OutOfRange(Text(d)) : SqlValue.Dbl(f > 0 ? float.MaxValue : float.MinValue);
            }
            case SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob:
            {
                var s = Text(v, from);
                if (to.Code == SqlTypeCode.Char && fit != Fit.Loose) s = s.TrimEnd(' ');
                if (to.Length >= 0 && (to.Code == SqlTypeCode.Clob ? Encoding.UTF8.GetByteCount(s) : Characters(s)) > to.Length)
                {
                    if (fit == Fit.Strict && !(to.Code != SqlTypeCode.Clob && Characters(s.TrimEnd(' ')) <= to.Length)) throw Err.Make("22001", $"The value is too long for {For()}{NameOf(to)}: '{Short(s)}' has {Characters(s)} characters.").As(1406);
                    s = Left(s, to.Length);
                }
                return (ReferenceEquals(s, v.Kind == Kind.String ? v.AsString : null) ? v : SqlValue.Str(s)).Marked(MarkOf(to));
            }
            case SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob:
            {
                var b = v.Kind == Kind.Binary ? v.AsBytes : v.Kind == Kind.Uuid ? v.AsGuid.ToByteArray(bigEndian: true) : Encoding.UTF8.GetBytes(Text(v, from));
                if (to.Length >= 0 && b.Length > to.Length) b = fit == Fit.Strict ? throw Err.Make("22001", $"The value is too long for {For()}{NameOf(to)}: it has {b.Length} bytes.").As(1406) : b[..to.Length];
                if (to.Code == SqlTypeCode.Binary && b.Length < to.Length) { b = (byte[])b.Clone(); Array.Resize(ref b, to.Length); }
                return v.Kind == Kind.Binary && ReferenceEquals(b, v.AsBytes) ? v : SqlValue.Bytes(b);
            }
            case SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.IntervalDT: return At(v, to);
            case SqlTypeCode.TimestampTz:
            {
                if (v.Kind == Kind.TimestampTz) return SqlValue.TimestampTz(Rounded(v.Bits, to.Scale), 0);
                var at = At(v, new SqlType(SqlTypeCode.Timestamp, -1, to.Scale));
                if (at.IsNull) return at;
                var utc = Convert.FromLocal(at.Bits, zone ?? TimeZoneInfo.Utc);
                // From 1970 to 2038
                if (utc.Bits <= DateTime.UnixEpoch.Ticks || utc.Bits >= DateTime.UnixEpoch.Ticks + (1L << 31) * TimeSpan.TicksPerSecond) return fit == Fit.Strict ? throw BadMoment(v) : SqlValue.Null;
                return SqlValue.TimestampTz(utc.Bits, 0);
            }
            case SqlTypeCode.Enum: return Label(v);
            case SqlTypeCode.Json: return MySqlJson.From(v, from, fit != Fit.Loose);
            case SqlTypeCode.Uuid: return v.Kind == Kind.Uuid ? v : Convert.Cast(v, to);
        }
        throw Err.Make("42846", $"{NameOf(from)} cannot be converted to {NameOf(to)}.");

        string For() => column == null ? "" : $"column `{column}` of type ";
        DnpDbException OutOfRange(string s) => Err.Make("22003", $"{s} is out of range for {For()}{NameOf(to)}.").As(1264);
        DnpDbException BadMoment(in SqlValue x) => Err.Make("22007", $"'{Short(Text(x, from))}' is not a valid value for {For()}{NameOf(to)}.").As(1292);

        SqlValue Read(in SqlValue x, string what)
        {
            var n = x.Kind == Kind.Binary && from.IsBinary && from.Length is >= 0 and <= 8 && !IsDigits(x.AsBytes) ? OfBytes(x.AsBytes) : Number(x, from, out var clean) is var r && (clean || fit != Fit.Strict) ? r
                : throw Err.Make("HY000", $"'{Short(Text(x, from))}' is not a valid {what} value for {For()}{NameOf(to)}.").As(1366);
            return n;
        }

        SqlValue Whole(in SqlValue x, long min, decimal max)
        {
            var n = x.Kind == Kind.Integer ? x : x.Kind == Kind.Binary && from.IsBinary && !IsDigits(x.AsBytes) ? OfBytes(x.AsBytes) : Number(x, from, out var clean) is var r && (clean || fit != Fit.Strict) ? r
                : x.Kind == Kind.String && x.AsString.AsSpan().TrimStart() is [var first, ..] && (char.IsAsciiDigit(first) || first is '-' or '+' && x.AsString.TrimStart().Length > 1)
                    ? throw Err.Make("01000", $"'{Short(x.AsString)}' would be cut off for {For()}{NameOf(to)}.").As(1265)
                    : throw Err.Make("HY000", $"'{Short(Text(x, from))}' is not a valid integer value for {For()}{NameOf(to)}.").As(1366);
            if (n.Kind == Kind.Integer)
            {
                if (n.Bits >= min && (max > long.MaxValue || n.Bits <= max)) return min == 0 && max > long.MaxValue ? SqlValue.Dec(n.Bits) : n;
                // CAST(-1 AS UNSIGNED)
                if (fit == Fit.Loose && n.Bits < 0 && max > long.MaxValue) return SqlValue.Dec(unchecked((ulong)n.Bits));
                return fit == Fit.Strict ? throw OutOfRange(n.ToString()) : Edge(n.Bits < 0 ? min : max);
            }
            if (n.Kind == Kind.Double && Math.Abs(n.AsDouble) > 1e25) return fit == Fit.Strict ? throw OutOfRange(Text(n.AsDouble)) : Edge(n.AsDouble < 0 ? min : max);
            // CAST('1.9' AS SIGNED) cuts, CAST(1.9 AS SIGNED) rounds
            var d = fit == Fit.Loose && x.Kind == Kind.String ? decimal.Truncate(n.AsDecimal) : n.Kind == Kind.Double ? (decimal)Math.Round(n.AsDouble, MidpointRounding.ToEven) : decimal.Round(n.AsDecimal, 0, MidpointRounding.AwayFromZero);
            if (d >= min && d <= max) return max > long.MaxValue ? SqlValue.Dec(d) : SqlValue.Int((long)d);
            if (fit == Fit.Loose && max == ulong.MaxValue && d < 0 && d >= long.MinValue) return SqlValue.Dec(unchecked((ulong)(long)d));
            if (fit == Fit.Loose && min == long.MinValue && x.Kind == Kind.Decimal && IsUnsigned(from) && d <= ulong.MaxValue) return SqlValue.Int(unchecked((long)(ulong)d));
            return fit == Fit.Strict ? throw OutOfRange(d.ToString(Inv)) : Edge(d < min ? min : max);

            SqlValue Edge(decimal e) => max > long.MaxValue ? SqlValue.Dec(e) : SqlValue.Int((long)e);
        }

        SqlValue YearOf(in SqlValue x)
        {
            var text = x.Kind == Kind.String;
            var n = x.Kind is Kind.Date or Kind.Timestamp ? SqlValue.Int(x.Kind == Kind.Date ? x.AsDate.Year : new DateTime(x.Bits).Year) : Whole(x, long.MinValue, long.MaxValue);
            var y = n.Bits;
            if (text && x.AsString.Trim().Length < 4 || y != 0 && !text) y = y is >= 0 and < 70 ? y + 2000 : y is >= 70 and < 100 ? y + 1900 : y;
            return y == 0 || y is >= 1901 and <= 2155 ? SqlValue.Int(y) : fit == Fit.Strict ? throw OutOfRange(y.ToString(Inv)) : fit == Fit.Loose ? SqlValue.Null : SqlValue.Int(0);
        }

        SqlValue At(in SqlValue x, SqlType type)
        {
            SqlValue? found = x.Kind switch
            {
                Kind.Date => type.Code == SqlTypeCode.Date ? x : type.Code == SqlTypeCode.Timestamp ? SqlValue.Timestamp(x.Bits * TimeSpan.TicksPerDay) : SqlValue.Span(0),
                Kind.Timestamp => type.Code == SqlTypeCode.Date ? SqlValue.Date(DateOnly.FromDateTime(new DateTime(x.Bits)))
                    : type.Code == SqlTypeCode.Timestamp ? SqlValue.Timestamp(Rounded(x.Bits, type.Scale)) : SqlValue.Span(Rounded(x.Bits % TimeSpan.TicksPerDay, type.Scale)),
                Kind.TimestampTz => At(SqlValue.Timestamp(Convert.ToZone(x, zone ?? TimeZoneInfo.Utc).LocalTicks), type),
                Kind.IntervalDT when type.Code == SqlTypeCode.IntervalDT => SqlValue.Span(Rounded(x.Bits, type.Scale)),
                Kind.IntervalDT => At(SqlValue.Timestamp(Today() + x.Bits), type),
                Kind.Time => At(SqlValue.Span(x.Bits), type),
                Kind.String or Kind.Json => Moment(x.AsString.Trim('"'), type, fit == Fit.Strict && type.Code != SqlTypeCode.Date, zone),
                Kind.Binary => Moment(Encoding.UTF8.GetString(x.AsBytes), type, false, zone),
                Kind.Integer or Kind.Decimal or Kind.Double => Moment(OfNumber(Text(x, from), type), type, false, zone),
                _ => null
            };
            return found ?? (fit == Fit.Strict ? throw BadMoment(x) : SqlValue.Null);
        }

        long Today() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone ?? TimeZoneInfo.Utc).Date.Ticks;

        // 229 is 000229
        static string OfNumber(string s, SqlType type)
        {
            if (type.Code == SqlTypeCode.IntervalDT) return s;
            var n = s.IndexOf('.') is var dot and >= 0 ? dot : s.Length;
            return n is > 0 and < 6 ? s.PadLeft(s.Length + 6 - n, '0') : n == 7 ? "0" + s : n is > 8 and < 12 ? s.PadLeft(s.Length + 12 - n, '0') : n == 13 ? "0" + s : s;
        }

        SqlValue Label(in SqlValue x)
        {
            var e = to.Enum!;
            var set = to.Variant == Variant.Set;
            if (x.Kind is Kind.Integer or Kind.Decimal or Kind.Double)
            {
                var n = (long)x.AsDecimal;
                if (!set && n > 0 && n <= e.Values.Length) return e[(int)n - 1];
                if (set && n >= 0 && (e.Values.Length >= 63 || n < 1L << e.Values.Length)) return OfBits(e, n);
            }
            else
            {
                var s = Text(x, from).TrimEnd(' ');
                if (!set)
                {
                    var i = Array.FindIndex(e.Values, l => Same(l.Label, s));
                    if (i >= 0) return e[i];
                    // '2' is the second value, if none is called so
                    if (int.TryParse(s, NumberStyles.None, Inv, out var at) && at > 0 && at <= e.Values.Length) return e[at - 1];
                }
                else
                {
                    long bits = 0;
                    var all = true;
                    foreach (var part in s.Length == 0 ? [] : s.Split(','))
                    {
                        var i = Array.FindIndex(e.Values, l => Same(l.Label, part));
                        if (i < 0) all = false; else bits |= 1L << i;
                    }
                    if (all || fit != Fit.Strict) return OfBits(e, bits);
                }
            }
            return fit == Fit.Strict ? throw Err.Make("01000", $"'{Short(Text(x, from))}' is not a value of {For()}{NameOf(to)}.").As(1265) : SqlValue.Enum(0, "");
        }
    }

    public static bool Same(string a, string b) => SqlValue.Compare(SqlValue.Str(a).Marked(SqlValue.MySql), SqlValue.Str(b).Marked(SqlValue.MySql)) == 0;
    private static bool IsDigits(byte[] b) => b.Length > 0 && Array.TrueForAll(b, x => x is >= (byte)'0' and <= (byte)'9');
    private static SqlValue OfBits(EnumDef e, long bits) => SqlValue.Enum(bits, string.Join(',', e.Values.Where(v => (v.Order & bits) != 0).Select(v => v.Label)));
    private static decimal Bounded(double d) => Math.Abs(d) < 7.9e28 ? (decimal)d : d < 0 ? decimal.MinValue : decimal.MaxValue;
    public static string Short(string s) => s.Length <= 40 ? s : s[..40] + "...";

    /// <summary>The number of characters, where one outside the first 65536 counts once.</summary>
    public static int Characters(string s)
    {
        var n = s.Length;
        foreach (var c in s) if (char.IsLowSurrogate(c)) n--;
        return n;
    }

    /// <summary>The place of a character in the text.</summary>
    public static int Place(string s, int character)
    {
        if (character >= s.Length) return s.Length;
        var i = 0;
        for (; character > 0 && i < s.Length; character--) i += char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1;
        return i;
    }

    public static string Left(string s, int characters) => s[..Place(s, characters)];

    // ---- LIKE

    public static Func<string, bool> Like(string pattern, string? escape, int mark)
    {
        if (escape != null && Characters(escape) > 1) throw Err.Make("HY000", "The escape of LIKE must be one character.").As(1210);
        var esc = escape == null ? '\\' : escape.Length == 0 ? '\uFFFF' : escape[0];
        var (text, wild) = (new StringBuilder(), new List<bool>());
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            if (c == esc && i + 1 < pattern.Length) { text.Append(pattern[++i]); wild.Add(false); }
            else { text.Append(c); wild.Add(c is '%' or '_'); }
        }
        var (p, any) = (text.ToString(), wild.ToArray());
        var exact = (mark & SqlValue.ByCharacter) != 0;
        var culture = Inv.CompareInfo;
        var options = SqlValue.Options(mark);
        return s =>
        {
            // After a % that fails, try again one further
            int i = 0, k = 0, star = -1, back = 0;
            while (i < s.Length)
            {
                if (k < p.Length && any[k] && p[k] == '%') { star = k++; back = i; }
                else if (k < p.Length && (any[k] || Equal(s[i], p[k]))) { i += any[k] && char.IsHighSurrogate(s[i]) && i + 1 < s.Length ? 2 : 1; k++; }
                else if (star >= 0) { k = star + 1; i = ++back; }
                else return false;
            }
            while (k < p.Length && any[k] && p[k] == '%') k++;
            return k == p.Length;
        };

        bool Equal(char a, char b) => a == b || !exact && (a < 128 && b < 128 ? (mark & SqlValue.Case) == 0 && char.ToLowerInvariant(a) == char.ToLowerInvariant(b) : !char.IsSurrogate(a) && !char.IsSurrogate(b) && culture.Compare([a], [b], options) == 0);
    }
}
