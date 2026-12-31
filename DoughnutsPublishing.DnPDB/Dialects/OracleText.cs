using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How a session of Oracle writes and reads dates.</summary>
internal sealed record OracleNls(string Date, string Timestamp, string TimestampTz)
{
    public static readonly OracleNls Usual = new("DD-MON-RR", "DD-MON-RR HH.MI.SSXFF AM", "DD-MON-RR HH.MI.SSXFF AM TZR");
}

/// <summary>Types of Oracle, and how its values become text and numbers.</summary>
internal static class OracleText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The length that says a NUMBER is an INTEGER: any number of digits, but no decimals.</summary>
    public const int WholeLength = 39;
    public static readonly SqlType Whole = SqlType.Number with { Length = WholeLength };

    // ---- Types

    public static string NameOf(SqlType t)
    {
        var chars = t.Variant == Variant.Characters ? " CHAR" : "";
        return t.Code switch
        {
            SqlTypeCode.TinyInt or SqlTypeCode.SmallInt or SqlTypeCode.Integer or SqlTypeCode.BigInt or SqlTypeCode.DecFloat => "NUMBER",
            SqlTypeCode.Numeric when t.Length == WholeLength => "INTEGER",
            SqlTypeCode.Numeric when t.Length < 0 => t.Scale > 0 && t.Variant == Variant.Number ? $"FLOAT({t.Scale})" : "NUMBER",
            SqlTypeCode.Numeric => t.Scale == 0 ? $"NUMBER({t.Length})" : $"NUMBER({t.Length},{t.Scale})",
            SqlTypeCode.Real => "BINARY_FLOAT",
            SqlTypeCode.Double => "BINARY_DOUBLE",
            SqlTypeCode.Char => (t.Variant == Variant.National ? "NCHAR" : "CHAR") + (t.Length < 0 ? "" : $"({t.Length}{chars})"),
            SqlTypeCode.VarChar => (t.Variant == Variant.National ? "NVARCHAR2" : "VARCHAR2") + (t.Length < 0 ? "" : $"({t.Length}{chars})"),
            SqlTypeCode.Clob => t.Variant == Variant.National ? "NCLOB" : "CLOB",
            SqlTypeCode.Binary or SqlTypeCode.VarBinary => t.Length < 0 ? "RAW" : $"RAW({t.Length})",
            SqlTypeCode.Blob => "BLOB",
            SqlTypeCode.Date => "DATE",
            SqlTypeCode.Timestamp => t.Variant == Variant.OracleDate ? "DATE" : $"TIMESTAMP({t.Scale})",
            SqlTypeCode.TimestampTz => $"TIMESTAMP({t.Scale}) WITH {(t.Variant == Variant.LocalZone ? "LOCAL " : "")}TIME ZONE",
            SqlTypeCode.IntervalYM => $"INTERVAL YEAR({t.Length}) TO MONTH",
            SqlTypeCode.IntervalDT => $"INTERVAL DAY({t.Length}) TO SECOND({t.Scale})",
            _ => t.Name
        };
    }

    public static bool IsDate(SqlType t) => t.Variant == Variant.OracleDate;

    /// <summary>The type that holds values of both. Numbers and strings do not go together.</summary>
    public static SqlType? Common(SqlType a, SqlType b)
    {
        if (a == b || b.IsNull) return a;
        if (a.IsNull) return b;
        if (a.IsNumber && b.IsNumber) return a.Code == SqlTypeCode.Double || b.Code == SqlTypeCode.Double ? SqlType.Double : a.IsFloat || b.IsFloat ? SqlType.Real : SqlType.Number;
        if (a.IsString && b.IsString)
        {
            var national = a.Variant == Variant.National || b.Variant == Variant.National ? Variant.National : a.Variant == Variant.Characters || b.Variant == Variant.Characters ? Variant.Characters : Variant.None;
            if (a.Code == SqlTypeCode.Clob || b.Code == SqlTypeCode.Clob) return SqlType.Clob with { Variant = national == Variant.National ? national : Variant.None };
            var code = a.Code == SqlTypeCode.Char && b.Code == SqlTypeCode.Char && a.Length == b.Length ? SqlTypeCode.Char : SqlTypeCode.VarChar;
            return new SqlType(code, a.Length < 0 || b.Length < 0 ? -1 : Math.Max(a.Length, b.Length)) { Variant = national };
        }
        if (a.IsDateTime && b.IsDateTime) return IsDate(a) && b.Code == SqlTypeCode.Timestamp ? b : IsDate(b) && a.Code == SqlTypeCode.Timestamp ? a : SqlType.Common(a, b);
        return SqlType.Common(a, b);
    }

    // ---- Numbers

    /// <summary>With 28 digits at most, and without zeros at the end: 1.50 is 1.5.</summary>
    public static decimal Strip(decimal d)
    {
        if (d.Scale == 0) return d;
        d /= 1.0000000000000000000000000000m;
        // Some numbers of 29 digits fit in a decimal, but not all
        if (d.Scale == 0 || Math.Abs(d) < 0.7m) return d;
        Span<int> parts = stackalloc int[4];
        decimal.GetBits(d, parts);
        return new decimal(parts[0], parts[1], parts[2], false, 0) >= 10000000000000000000000000000m ? decimal.Round(d, d.Scale - 1, MidpointRounding.AwayFromZero) / 1.0000000000000000000000000000m : d;
    }

    public static decimal? TryNumber(string text) => decimal.TryParse(text, NumberStyles.Float & ~NumberStyles.AllowTrailingWhite | NumberStyles.AllowTrailingWhite, Inv, out var d) ? Strip(d) : null;

    public static SqlValue Number(string text) => TryNumber(text) is { } d ? SqlValue.Dec(d)
        : text.Trim() is { Length: > 0 } t && (char.IsAsciiDigit(t[^1]) || t[^1] == '.') && double.TryParse(t, NumberStyles.Float, Inv, out _) ? throw Err.Make("22003", $"{t} is too large. DnPDB keeps numbers of up to {SqlType.MaxPrecision} digits.").As(1426)
        : throw Err.Make("22018", $"unable to convert string value '{text}' to a number.").As(1722);

    /// <summary>A number as a column of the type holds it.</summary>
    public static SqlValue Fit(decimal d, SqlType to)
    {
        if (to.Variant == Variant.Number && to.Length < 0 && to.Scale > 0)
        {
            // FLOAT(n) has n binary digits
            var digits = (int)Math.Ceiling(to.Scale * 0.30103);
            if (d != 0 && digits < SqlType.MaxPrecision) d = Round(d, digits - 1 - (int)Math.Floor(Math.Log10((double)Math.Abs(d))));
            return SqlValue.Dec(Strip(d));
        }
        if (to.Code != SqlTypeCode.Numeric || to.Length < 0) return SqlValue.Dec(Strip(d));
        d = Round(d, to.Scale);
        var whole = to.Length - to.Scale;
        if (to.Length != WholeLength && d != 0 && (whole <= 0 ? Math.Abs(d) >= (-whole > SqlType.MaxPrecision ? 0 : 1 / Convert.Power10(-whole)) : whole <= SqlType.MaxPrecision && Math.Abs(d) >= Convert.Power10(whole)))
            throw Err.Make("22003", $"value {Text(d)} is larger than the precision of {NameOf(to)} allows.").As(1438);
        return SqlValue.Dec(Strip(d));
    }

    /// <summary>Rounds halves away from zero, and with less than 0 decimals to tens, hundreds and so on.</summary>
    public static decimal Round(decimal d, int decimals)
    {
        if (decimals >= 0) return decimals >= d.Scale ? d : decimal.Round(d, decimals, MidpointRounding.AwayFromZero);
        if (-decimals > SqlType.MaxPrecision) return 0;
        var unit = Convert.Power10(-decimals);
        return decimal.Round(d / unit, 0, MidpointRounding.AwayFromZero) * unit;
    }

    /// <summary>Oracle writes no zero before the point: .5</summary>
    public static string Text(decimal d)
    {
        var s = Strip(d).ToString(Inv);
        return s.StartsWith("0.") ? s[1..] : s.StartsWith("-0.") ? "-" + s[2..] : s;
    }

    private static string Text(double d, bool single)
    {
        if (double.IsNaN(d)) return "Nan";
        if (double.IsInfinity(d)) return d > 0 ? "Inf" : "-Inf";
        if (d == 0) return "0";
        var s = single ? ((float)d).ToString("E8", Inv) : d.ToString("E16", Inv);
        var e = s.IndexOf('E');
        var mantissa = s[..e].TrimEnd('0');
        return (mantissa.EndsWith('.') ? mantissa + "0" : mantissa) + s[e..];
    }

    // ---- Text

    /// <summary>What a value becomes where a string is wanted.</summary>
    public static string Text(in SqlValue v, SqlType type, OracleNls nls, TimeZoneInfo zone)
    {
        switch (v.Kind)
        {
            case Kind.String or Kind.Json or Kind.Enum: return v.AsString;
            case Kind.Integer or Kind.Decimal: return Text(v.AsDecimal);
            case Kind.Double: return Text(v.AsDouble, type.Code == SqlTypeCode.Real);
            case Kind.Boolean: return v.IsTrue ? "TRUE" : "FALSE";
            case Kind.Binary: return System.Convert.ToHexString(v.AsBytes);
            case Kind.Timestamp: return OracleFormat.Write(IsDate(type) ? nls.Date : nls.Timestamp, v, type, zone);
            case Kind.Date: return OracleFormat.Write(nls.Date, SqlValue.Timestamp(v.Bits * TimeSpan.TicksPerDay), SqlType.OracleDate, zone);
            case Kind.TimestampTz: return OracleFormat.Write(type.Variant == Variant.LocalZone ? nls.Timestamp : nls.TimestampTz, v, type, zone);
            case Kind.IntervalYM:
            {
                var n = Math.Abs(v.Bits);
                return $"{(v.Bits < 0 ? '-' : '+')}{(n / 12).ToString(Inv).PadLeft(Math.Clamp(type.Length, 1, 9), '0')}-{n % 12:00}";
            }
            case Kind.IntervalDT:
            {
                var n = Math.Abs(v.Bits);
                var t = new TimeSpan(n % TimeSpan.TicksPerDay);
                var text = $"{(v.Bits < 0 ? '-' : '+')}{(n / TimeSpan.TicksPerDay).ToString(Inv).PadLeft(Math.Clamp(type.Length, 1, 9), '0')} {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}";
                return type.Scale == 0 ? text : text + "." + Fraction(n, type.Scale);
            }
            default: return Convert.ToText(v, type);
        }
    }

    /// <summary>The decimals of the second. .NET knows seven of them.</summary>
    public static string Fraction(long ticks, int digits) => (ticks % TimeSpan.TicksPerSecond).ToString("0000000", Inv).PadRight(9, '0')[..Math.Clamp(digits, 0, 9)];

    /// <summary>How many bytes or characters count for the length of a type.</summary>
    public static int LengthOf(string s, SqlType type) => type.Variant is Variant.Characters or Variant.National ? s.Length : Encoding.UTF8.GetByteCount(s);

    public static byte[] Bytes(string hex)
    {
        try { return System.Convert.FromHexString(hex.Length % 2 == 0 ? hex : "0" + hex); }
        catch (FormatException) { throw Err.Make("22018", $"'{hex}' is not a hexadecimal number.").As(1465); }
    }

    /// <summary>What CAST and assignment make of text and numbers for BOOLEAN.</summary>
    public static SqlValue Boolean(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "t" or "yes" or "y" or "on" or "1" => SqlValue.True,
        "false" or "f" or "no" or "n" or "off" or "0" => SqlValue.False,
        _ => throw Err.Make("22018", $"'{text}' is no BOOLEAN.").As(61800)
    };
}
