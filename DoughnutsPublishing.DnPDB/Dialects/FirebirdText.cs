using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Types, texts and numbers as Firebird has them.</summary>
internal static class FirebirdText
{
    /// <summary>INT128, of which .NET's decimal holds 28 digits.</summary>
    public static readonly SqlType Int128 = new(SqlTypeCode.Numeric, 38) { Variant = Variant.Scaled };
    public static readonly SqlType DecFloat16 = SqlType.DecFloat with { Length = 16 };
    /// <summary>Times have four decimals.</summary>
    public static readonly SqlType Time = new(SqlTypeCode.Time, -1, 4), Timestamp = new(SqlTypeCode.Timestamp, -1, 4), TimestampTz = new(SqlTypeCode.TimestampTz, -1, 4);
    public const long Tick = TimeSpan.TicksPerMillisecond / 10;

    // ---- Names

    /// <summary>The name of a type as the provider for .NET gives it.</summary>
    public static string NameOf(SqlType t) => t.Code switch
    {
        SqlTypeCode.Null or SqlTypeCode.Char or SqlTypeCode.Binary => "CHAR",
        SqlTypeCode.VarChar or SqlTypeCode.VarBinary => "VARCHAR",
        SqlTypeCode.Clob => "BLOB SUB_TYPE 1",
        SqlTypeCode.Blob => "BLOB",
        SqlTypeCode.Real => "FLOAT",
        SqlTypeCode.Double => "DOUBLE PRECISION",
        SqlTypeCode.Numeric => t.Variant == Variant.Scaled && t.Scale == 0 ? "INT128" : t.Variant is Variant.Scaled or Variant.Decimal ? "DECIMAL" : "NUMERIC",
        SqlTypeCode.TimestampTz => "TIMESTAMP WITH TIME ZONE",
        _ => t.Code.ToString().ToUpperInvariant()
    };

    /// <summary>The type as a definition has it.</summary>
    public static string Declared(SqlType t) => t.Code switch
    {
        SqlTypeCode.Char => $"CHAR({t.Length})",
        SqlTypeCode.VarChar => t.Length < 0 ? "VARCHAR" : $"VARCHAR({t.Length})",
        SqlTypeCode.Binary => $"CHAR({t.Length}) CHARACTER SET OCTETS",
        SqlTypeCode.VarBinary => t.Length < 0 ? "VARBINARY" : $"VARCHAR({t.Length}) CHARACTER SET OCTETS",
        SqlTypeCode.Clob => "BLOB SUB_TYPE TEXT",
        SqlTypeCode.DecFloat => t.Length == 16 ? "DECFLOAT(16)" : "DECFLOAT(34)",
        SqlTypeCode.Numeric when NameOf(t) is var name && name != "INT128" => $"{name}({t.Length}, {t.Scale})",
        _ => NameOf(t)
    };

    // ---- Exact numbers

    /// <summary>In how many bytes a whole or decimal number is kept: 1 for up to four, 2 for eight and 3 for sixteen.</summary>
    public static int Size(SqlType t) => t.Code switch { SqlTypeCode.SmallInt or SqlTypeCode.Integer => 1, SqlTypeCode.BigInt => 2, _ => t.Length is >= 0 and <= 9 ? 1 : t.Length is >= 0 and <= 18 ? 2 : 3 };

    public static bool IsExact(SqlType t) => t.IsInteger || t.Code == SqlTypeCode.Numeric;

    // Whether it was declared as NUMERIC or DECIMAL, or came from literals and whole numbers; the later counts more
    private static int Kindred(SqlType t) => t.IsInteger || t.Variant == Variant.Scaled ? 0 : t.Variant == Variant.Decimal ? 2 : 1;

    public static SqlType Exact(int size, int scale, int kindred = 0)
    {
        if (scale == 0 && kindred == 0) return size switch { 1 => SqlType.Integer, 2 => SqlType.BigInt, _ => Int128 };
        return new SqlType(SqlTypeCode.Numeric, size switch { 1 => 9, 2 => 18, _ => 38 }, Math.Min(scale, SqlType.MaxPrecision)) { Variant = kindred switch { 0 => Variant.Scaled, 2 => Variant.Decimal, _ => Variant.None } };
    }

    /// <summary>The type of a sum, product or quotient.</summary>
    public static SqlType Result(BinOp op, SqlType a, SqlType b)
    {
        if (a.IsNull && b.IsNull) return SqlType.Integer;
        if (a.IsNull) a = SqlType.Integer;
        if (b.IsNull) b = SqlType.Integer;
        if (a.Code == SqlTypeCode.DecFloat || b.Code == SqlTypeCode.DecFloat) return SqlType.DecFloat;
        if (a.IsFloat || b.IsFloat) return SqlType.Double;
        var kindred = Math.Max(Kindred(a), Kindred(b));
        if (op is BinOp.Add or BinOp.Sub) return Exact(Math.Max(2, Math.Max(Size(a), Size(b))), Math.Max(a.Scale, b.Scale), kindred);
        var size = Size(a) == 1 && Size(b) == 1 ? 2 : 3;
        return Exact(size, a.Scale + b.Scale, op == BinOp.Div && size == 2 ? 0 : kindred);
    }

    /// <summary>The type that holds both, as in CASE and UNION; null when there is none.</summary>
    public static SqlType? Common(SqlType a, SqlType b)
    {
        if (a == b || b.IsNull) return a;
        if (a.IsNull) return b;
        if (a.IsNumber && b.IsNumber)
        {
            if (a.Code == SqlTypeCode.DecFloat || b.Code == SqlTypeCode.DecFloat) return a.Code == SqlTypeCode.DecFloat && b.Code == SqlTypeCode.DecFloat && a.Length == 16 && b.Length == 16 ? a : SqlType.DecFloat;
            if (a.IsFloat || b.IsFloat) return a.Code == SqlTypeCode.Double || b.Code == SqlTypeCode.Double ? SqlType.Double : SqlType.Real;
            if (a.IsInteger && b.IsInteger) return a.Code > b.Code ? a : b;
            return Exact(Math.Max(Size(a), Size(b)), Math.Max(a.Scale, b.Scale), Math.Max(Kindred(a), Kindred(b)));
        }
        if (a.IsBinary && b.IsBinary || a.IsString && b.IsString)
        {
            var (fix, varying, large) = a.IsString ? (SqlTypeCode.Char, SqlTypeCode.VarChar, SqlTypeCode.Clob) : (SqlTypeCode.Binary, SqlTypeCode.VarBinary, SqlTypeCode.Blob);
            if (a.Code == large || b.Code == large) return new SqlType(large);
            return new SqlType(a.Code == fix && b.Code == fix ? fix : varying, Longer(a.Length, b.Length));
        }
        if (a.IsString || b.IsString)
        {
            var (text, other) = a.IsString ? (a, b) : (b, a);
            if (text.Code == SqlTypeCode.Clob) return text;
            return new SqlType(other.IsBinary ? SqlTypeCode.VarBinary : SqlTypeCode.VarChar, Longer(text.Length, LengthOf(other)));
        }
        return a.Code == b.Code ? a : null;

        static int Longer(int x, int y) => x < 0 || y < 0 ? -1 : Math.Max(x, y);
    }

    /// <summary>How long the text of a value can be.</summary>
    public static int LengthOf(SqlType t) => t.Code switch
    {
        SqlTypeCode.Null => 0, SqlTypeCode.Boolean => 5, SqlTypeCode.SmallInt => 6, SqlTypeCode.Integer => 11, SqlTypeCode.BigInt => 20, SqlTypeCode.Numeric => Size(t) switch { 1 => 12, 2 => 21, _ => 47 },
        SqlTypeCode.Real => 15, SqlTypeCode.Double => 24, SqlTypeCode.DecFloat => t.Length == 16 ? 23 : 42, SqlTypeCode.Date => 10, SqlTypeCode.Time => 13, SqlTypeCode.Timestamp => 24, SqlTypeCode.TimestampTz => 57, _ => t.Length
    };

    public static DnpDbException OutOfRange() => Err.Make("22003", "numeric value is out of range").As(335544321);
    public static DnpDbException Overflow() => Err.Make("22003", "Integer overflow. The result of an integer operation caused the most significant bit of the result to carry.").As(335544779);
    public static DnpDbException NotConverted(string text) => Err.Make("22018", $"conversion error from string \"{text}\"").As(335544334);
    public static DnpDbException Truncated(int expected, int actual) => Err.Make("22001", $"string right truncation: expected length {expected}, actual {actual}").As(335544321);

    /// <summary>A number as its type keeps it, rounded half away from zero.</summary>
    public static SqlValue Fit(in SqlValue v, SqlType to)
    {
        if (to.Code == SqlTypeCode.Real) return SqlValue.Dbl(v.AsDouble is var wide && Math.Abs(wide) > float.MaxValue && !double.IsInfinity(wide) ? throw OutOfRange() : (float)wide);
        if (to.Code == SqlTypeCode.Double) return v.Kind == Kind.Double ? v : SqlValue.Dbl(v.AsDouble);
        decimal d;
        if (v.Kind == Kind.Integer && to.IsInteger) return v.Bits >= Least(to) && v.Bits <= Greatest(to) ? v : throw OutOfRange();
        if (v.Kind == Kind.Double && to.Code != SqlTypeCode.DecFloat)
        {
            // As Firebird does: the number is scaled first and then rounded
            var scaled = v.AsDouble * Math.Pow(10, to.Scale);
            if (double.IsNaN(scaled) || Math.Abs(scaled) >= 7.9e28) throw OutOfRange();
            d = decimal.Round((decimal)scaled, 0, MidpointRounding.AwayFromZero) / Convert.Power10(to.Scale);
        }
        else
        {
            try { d = v.AsDecimal; }
            catch (DnpDbException) { throw OutOfRange(); }
        }
        if (to.Code == SqlTypeCode.DecFloat) return SqlValue.Dec(d);
        d = decimal.Round(d, Math.Min(to.Scale, 28), MidpointRounding.AwayFromZero);
        if (to.IsInteger) return d >= Least(to) && d <= Greatest(to) ? SqlValue.Int((long)d) : throw OutOfRange();
        if (!Holds(d, to)) throw OutOfRange();
        return SqlValue.Dec(Scaled(d, to.Scale));
    }

    /// <summary>Whether the bytes of the type are enough. NUMERIC(4,2) holds 327.67, because it has two of them.</summary>
    public static bool Holds(decimal d, SqlType t)
    {
        if (Size(t) == 3) return true;
        try
        {
            var n = Math.Abs(d) * Convert.Power10(t.Scale);
            return n <= (Size(t) == 2 ? long.MaxValue : t.Length <= 4 && t.Variant != Variant.Decimal ? short.MaxValue : int.MaxValue);
        }
        catch (OverflowException) { return false; }
    }

    private static long Least(SqlType t) => t.Code switch { SqlTypeCode.SmallInt => short.MinValue, SqlTypeCode.Integer => int.MinValue, _ => long.MinValue };
    private static long Greatest(SqlType t) => t.Code switch { SqlTypeCode.SmallInt => short.MaxValue, SqlTypeCode.Integer => int.MaxValue, _ => long.MaxValue };

    /// <summary>The number with that many decimals, as far as 28 digits go.</summary>
    public static decimal Scaled(decimal d, int scale)
    {
        if (d.Scale >= scale) return d.Scale == scale ? d : decimal.Round(d, scale, MidpointRounding.AwayFromZero);
        try { return d + new decimal(0, 0, 0, false, (byte)Math.Min(scale, 28)); }
        catch (OverflowException) { return d; }
    }

    // ---- Texts of values

    public static string Write(in SqlValue v, SqlType from, TimeZoneInfo? zone = null)
    {
        switch (v.Kind)
        {
            case Kind.String: return v.AsString;
            case Kind.Boolean: return v.IsTrue ? "TRUE" : "FALSE";
            case Kind.Integer when !(from.Code == SqlTypeCode.Numeric && from.Scale > 0): return v.Bits.ToString(CultureInfo.InvariantCulture);
            case Kind.Integer or Kind.Decimal:
                var d = v.AsDecimal;
                return from.Code == SqlTypeCode.Numeric ? d.ToString("F" + from.Scale, CultureInfo.InvariantCulture) : d.ToString(CultureInfo.InvariantCulture);
            case Kind.Double: return from.Code == SqlTypeCode.Real ? Digits(v.AsDouble, 8) : Digits(v.AsDouble, 16);
            case Kind.Binary: return Encoding.UTF8.GetString(v.AsBytes);
            case Kind.Date: return v.AsDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case Kind.Time: return new DateTime(v.Bits).ToString("HH:mm:ss.ffff", CultureInfo.InvariantCulture);
            case Kind.Timestamp: return new DateTime(v.Bits).ToString("yyyy-MM-dd HH:mm:ss.ffff", CultureInfo.InvariantCulture);
            case Kind.TimestampTz: return new DateTime(v.LocalTicks).ToString("yyyy-MM-dd HH:mm:ss.ffff ", CultureInfo.InvariantCulture) + Offset(v.OffsetMinutes);
            default: return Convert.ToText(v, null);
        }
    }

    public static string Offset(int minutes) => $"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}";

    // As printf("%#.16g") writes it, with all its zeros
    private static string Digits(double d, int digits)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsInfinity(d)) return d > 0 ? "Infinity" : "-Infinity";
        if (d == 0) return "0." + new string('0', digits - 1);
        var s = d.ToString("E" + (digits - 1), CultureInfo.InvariantCulture);
        var exponent = int.Parse(s[(s.IndexOf('E') + 1)..], CultureInfo.InvariantCulture);
        if (exponent < -4 || exponent >= digits) return $"{s[..s.IndexOf('E')]}e{(exponent < 0 ? '-' : '+')}{Math.Abs(exponent):00}";
        var sign = s[0] == '-' ? "-" : "";
        var plain = s[sign.Length..s.IndexOf('E')].Replace(".", "");
        return sign + (exponent < 0 ? "0." + new string('0', -exponent - 1) + plain : plain[..(exponent + 1)] + "." + plain[(exponent + 1)..]);
    }

    // ---- Values out of texts

    /// <summary>A string as a number.</summary>
    public static SqlValue ReadNumber(string text, SqlType to)
    {
        var s = text.AsSpan().Trim(' ');
        if (s.Length > 2 && s[0] == '0' && s[1] is 'x' or 'X' && s.Length > 2 && System.Int128.TryParse(s[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hex))
            return Fit(SqlValue.Dec((decimal)(s.Length <= 10 ? (int)(uint)hex : s.Length <= 18 ? (long)(ulong)hex : hex)), to);
        if (s.Length == 0 || !char.IsAsciiDigit(s[^1]) && s[^1] != '.') throw NotConverted(text);
        if (!to.IsFloat && decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d)) return Fit(SqlValue.Dec(d), to);
        if (!double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var f)) throw NotConverted(text);
        return Fit(SqlValue.Dbl(f), to);
    }

    private static readonly string[] Months = ["JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC"];

    /// <summary>A string as a date, time or timestamp. Zones and the words NOW, TODAY, TOMORROW and YESTERDAY are for the session to know.</summary>
    public static SqlValue ReadMoment(string text, SqlType to, DateTimeOffset now, TimeZoneInfo zone, bool literal = false)
    {
        var s = text.Trim(' ', '\t');
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        local = local.AddTicks(-(local.Ticks % Tick));
        if (!literal && s.ToUpperInvariant() is "NOW" or "TODAY" or "TOMORROW" or "YESTERDAY" && !literal)
        {
            var word = s.ToUpperInvariant();
            if (word != "NOW" && to.Code == SqlTypeCode.Time) throw NotConverted(text);
            return Of(word switch { "NOW" => local, "TODAY" => local.Date, "TOMORROW" => local.Date.AddDays(1), _ => local.Date.AddDays(-1) }, null);
        }
        var i = 0;
        var day = DateTime.MinValue.Ticks;
        if (to.Code != SqlTypeCode.Time || HasDate())
        {
            if (!Day(out day)) throw NotConverted(text);
            if (to.Code == SqlTypeCode.Date) return i == s.Length ? Of(new DateTime(day), null) : throw NotConverted(text);
            while (i < s.Length && s[i] is ' ' or ',') i++;
        }
        else if (s.Length == 0) throw NotConverted(text);
        long time = 0;
        if (i < s.Length && char.IsAsciiDigit(s[i]) && !Clock(out time)) throw NotConverted(text);
        while (i < s.Length && s[i] == ' ') i++;
        TimeZoneInfo? named = null;
        if (i < s.Length)
        {
            named = Zone(s[i..]);
            i = s.Length;
        }
        return Of(new DateTime(day + time), named);

        SqlValue Of(DateTime t, TimeZoneInfo? given)
        {
            if (to.Code == SqlTypeCode.Date) return SqlValue.Date(DateOnly.FromDateTime(t));
            var at = given ?? zone;
            if (to.Code == SqlTypeCode.TimestampTz) return Convert.FromLocal(t.Ticks, at);
            // The time of another zone becomes that of the session
            if (given != null) { var utc = Convert.FromLocal(t.Ticks, given); t = new DateTime(Convert.ToZone(utc, zone).LocalTicks); }
            return to.Code == SqlTypeCode.Time ? SqlValue.Time(t.TimeOfDay.Ticks) : SqlValue.Timestamp(t.Ticks);
        }

        bool HasDate() => s.Length > 5 && (s.IndexOf('-') is > 0 and <= 4 || s.IndexOf('/') is > 0 and <= 4 || s.IndexOf('.') is > 0 and <= 2 && s.IndexOf(':') < 0) && s.IndexOf(':') is var colon && (colon < 0 || colon > 8);

        bool Number(out int n, out int length)
        {
            var start = i;
            n = 0;
            while (i < s.Length && char.IsAsciiDigit(s[i]) && i - start < 9) n = n * 10 + (s[i++] - '0');
            length = i - start;
            return length > 0;
        }

        // 2024-12-31, 2024/12/31, 31.12.2024, 12/31/2024, 12-31-2024, 31-DEC-2024, DEC/31/2024 and 2024-DEC-31
        bool Day(out long ticks)
        {
            ticks = 0;
            Span<int> part = stackalloc int[3], length = stackalloc int[3];
            int month = -1, k = 0;
            var separator = '\0';
            for (; k < 3; k++)
            {
                if (k > 0)
                {
                    while (i < s.Length && s[i] == ' ') i++;
                    if (i >= s.Length || s[i] is not ('-' or '/' or '.' or ',')) return false;
                    if (k == 1) separator = s[i];
                    i++;
                    while (i < s.Length && s[i] == ' ') i++;
                }
                if (i < s.Length && char.IsAsciiLetter(s[i]))
                {
                    var start = i;
                    while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
                    var word = s[start..i].ToUpperInvariant();
                    if (word.Length < 3 || month >= 0) return false;
                    month = k;
                    part[k] = Array.FindIndex(Months, m => word.StartsWith(m)) + 1;
                    if (part[k] == 0) return false;
                }
                else if (!Number(out part[k], out length[k])) return false;
            }
            int y, m, d, digits;
            if (length[0] > 2) (y, m, d, digits) = (part[0], part[1], part[2], length[0]);
            else if (month == 1 || separator == '.' && month < 0) (d, m, y, digits) = (part[0], part[1], part[2], length[2]);
            else (m, d, y, digits) = (part[0], part[1], part[2], length[2]);
            // The century that is nearest
            if (digits <= 2)
            {
                y += local.Year / 100 * 100;
                if (y > local.Year + 50) y -= 100;
                else if (y < local.Year - 50) y += 100;
            }
            if (y is < 1 or > 9999 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
            ticks = new DateTime(y, m, d).Ticks;
            return true;
        }

        bool Clock(out long ticks)
        {
            ticks = 0;
            int minute = 0, second = 0, fraction = 0;
            if (!Number(out var hour, out _) || i >= s.Length || s[i] != ':') return false;
            i++;
            if (!Number(out minute, out _)) return false;
            if (i < s.Length && s[i] == ':')
            {
                i++;
                if (!Number(out second, out _)) return false;
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    if (!Number(out fraction, out var n) || n > 4) return false;
                    for (; n < 4; n++) fraction *= 10;
                }
            }
            if (hour > 23 || minute > 59 || second > 59) return false;
            ticks = new TimeSpan(hour, minute, second).Ticks + fraction * Tick;
            return true;
        }
    }

    public static TimeZoneInfo Zone(string name)
    {
        name = name.Trim();
        if (name.Equals("LOCAL", StringComparison.OrdinalIgnoreCase)) return TimeZoneInfo.Utc;
        try { return Binder.Zone(name); }
        catch (Exception ex) when (ex is DnpDbException or ArgumentException or InvalidTimeZoneException) { throw Err.Make("22009", $"Invalid time zone region: {name}").As(335545214); }
    }

    public static string NameOf(TimeZoneInfo zone) => zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime && !zone.HasIanaId ? "UTC"
        : zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;

    public static bool ReadBoolean(string s) => s.Trim().ToUpperInvariant() switch { "TRUE" => true, "FALSE" => false, _ => throw NotConverted(s) };

    // ---- Names of character sets and collations

    public static readonly string[] CharacterSets =
    [
        "NONE", "OCTETS", "ASCII", "UNICODE_FSS", "UTF8", "SJIS_0208", "EUCJ_0208", "DOS737", "DOS437", "DOS850", "DOS865", "DOS860", "DOS863", "DOS775", "DOS858", "DOS862", "DOS864", "NEXT",
        "ISO8859_1", "ISO8859_2", "ISO8859_3", "ISO8859_4", "ISO8859_5", "ISO8859_6", "ISO8859_7", "ISO8859_8", "ISO8859_9", "ISO8859_13", "KSC_5601", "DOS852", "DOS857", "DOS861", "DOS866", "DOS869", "CYRL",
        "WIN1250", "WIN1251", "WIN1252", "WIN1253", "WIN1254", "BIG_5", "GB_2312", "WIN1255", "WIN1256", "WIN1257", "KOI8R", "KOI8U", "WIN1258", "TIS620", "GBK", "CP943C", "GB18030"
    ];

    /// <summary>A string in upper case, and perhaps without its accents.</summary>
    public static string Folded(string s, bool accents)
    {
        if (accents) s = string.Concat(s.Normalize(System.Text.NormalizationForm.FormD).Where(ch => char.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)).Normalize();
        return s.ToUpperInvariant();
    }

    /// <summary>How strings of a collation compare. Those that only order otherwise are as they are without one.</summary>
    public static short MarkOf(Variant collation) => collation switch
    {
        Variant.UnicodeNoAccent => SqlValue.MySql | SqlValue.Padded,
        Variant.UnicodeNoCase => SqlValue.MySql | SqlValue.Accents | SqlValue.Padded,
        Variant.Unicode => SqlValue.MySql | SqlValue.Accents | SqlValue.Case | SqlValue.Padded,
        _ => SqlValue.Padded
    };
}
