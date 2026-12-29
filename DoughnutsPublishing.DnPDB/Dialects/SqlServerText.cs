using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How SQL Server turns values into others: what CAST and CONVERT do, and what happens by itself.</summary>
internal static partial class SqlServerText
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // The day that is number 0
    public static readonly long Base = new DateTime(1900, 1, 1).Ticks;

    private static DnpDbException Bad(string text, SqlType to) =>
        Err.Make(to.IsDateTime ? "22007" : "22018", $"Conversion failed: '{(text.Length > 40 ? text[..40] + "..." : text)}' is not a valid {to}.");
    private static DnpDbException Range(string text, SqlType to) => Err.Make("22003", $"{text} is out of range for {to}.");

    /// <summary>Converts one value. Without a style (-1), dates get the text that CAST gives them.</summary>
    public static SqlValue Convert(in SqlValue v, SqlType from, SqlType to, int style = -1)
    {
        if (v.IsNull || to.IsNull) return v;
        if (from.IsInterval || to.IsInterval || to.Code == SqlTypeCode.Json) return Engine.Convert.Cast(v, to, from);
        if (to.IsString)
        {
            if (v.Kind == Kind.String) return Engine.Convert.Cast(v, to);
            var text = Write(v, from, to, style);
            if (to.Length < 0) return SqlValue.Str(text);
            if (text.Length > to.Length)
            {
                if (v.Kind == Kind.Integer && to.Variant == Variant.None) text = "*";
                else if (v.Kind is Kind.Integer or Kind.Decimal or Kind.Double or Kind.Uuid or Kind.Boolean) throw Range(text, to);
                else text = text[..to.Length];
            }
            return SqlValue.Str(to.Code == SqlTypeCode.Char ? text.PadRight(to.Length) : text);
        }
        if (to.IsBinary) return Engine.Convert.Cast(SqlValue.Bytes(ToBytes(v, from, to, style)), to);
        if (to.IsDateTime) return ToDateTime(v, to, style);
        if (to.Code == SqlTypeCode.Uuid)
        {
            if (v.Kind == Kind.Uuid) return v;
            if (v.Kind == Kind.Binary) { var b = v.AsBytes; if (b.Length != 16) Array.Resize(ref b, 16); return SqlValue.Uuid(new Guid(b)); }
            var s = v.AsString.Trim();
            return Guid.TryParse(s.Length > 36 && s[0] != '{' ? s[..36] : s, out var guid) ? SqlValue.Uuid(guid) : throw Bad(v.AsString, to);
        }
        return ToNumber(v, from, to);
    }

    // ---- Numbers

    private static SqlValue ToNumber(in SqlValue v, SqlType from, SqlType to)
    {
        var bit = to.Code == SqlTypeCode.Boolean;
        switch (v.Kind)
        {
            case Kind.String: return FromText(v.AsString, to);
            case Kind.Boolean when bit: return v;
            case Kind.Boolean: return Engine.Convert.Cast(SqlValue.Int(v.IsTrue ? 1 : 0), to);
            case Kind.Binary:
                long n = 0;
                foreach (var b in v.AsBytes.AsSpan(Math.Max(0, v.AsBytes.Length - 8))) n = n << 8 | b;
                if (bit) return SqlValue.Bool(n != 0);
                n = to.Code switch { SqlTypeCode.Integer => (int)n, SqlTypeCode.SmallInt => (short)n, SqlTypeCode.TinyInt => (byte)n, _ => n };
                return SqlServerTypes.IsMoney(to) ? SqlValue.Dec(new decimal(n) / 10000) : Engine.Convert.Cast(SqlValue.Int(n), to);
            case Kind.Timestamp:
                // The days since 1900, rounded
                if (to.IsFloat) return SqlValue.Dbl((v.Bits - Base) / (double)TimeSpan.TicksPerDay);
                var days = new decimal(v.Bits - Base) / TimeSpan.TicksPerDay;
                return Engine.Convert.Cast(SqlValue.Dec(to.IsInteger ? decimal.Round(days, MidpointRounding.AwayFromZero) : days), to);
        }
        if (bit) return SqlValue.Bool(v.AsDouble != 0);
        if (to.IsInteger && SqlServerTypes.IsMoney(from)) return Engine.Convert.Cast(SqlValue.Dec(decimal.Round(v.AsDecimal, MidpointRounding.AwayFromZero)), to);
        return Engine.Convert.Cast(v, to, from);
    }

    private static SqlValue FromText(string text, SqlType to)
    {
        var s = text.AsSpan().Trim();
        if (to.Code == SqlTypeCode.Boolean)
        {
            if (s.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return SqlValue.True;
            if (s.Length == 0 || s.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return SqlValue.False;
            return System.Numerics.BigInteger.TryParse(s, NumberStyles.AllowLeadingSign, Inv, out var n) ? SqlValue.Bool(!n.IsZero) : throw Bad(text, to);
        }
        if (to.IsInteger)
        {
            if (s.Length == 0) return SqlValue.Int(0);
            if (!System.Numerics.BigInteger.TryParse(s, NumberStyles.AllowLeadingSign, Inv, out var n)) throw Bad(text, to);
            return n >= long.MinValue && n <= long.MaxValue ? Engine.Convert.Cast(SqlValue.Int((long)n), to) : throw Range(text, to);
        }
        if (to.IsFloat)
        {
            if (s.Length == 0) return SqlValue.Dbl(0);
            return double.TryParse(s, NumberStyles.Float, Inv, out var d) && double.IsFinite(d) ? Engine.Convert.Cast(SqlValue.Dbl(d), to) : throw Bad(text, to);
        }
        var money = SqlServerTypes.IsMoney(to);
        if (money)
        {
            if (s.Length == 0) return SqlValue.Dec(0.0000m);
            s = s.ToString().Replace("$", "").Replace(",", "").Trim();
        }
        return decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Inv, out var m) ? Engine.Convert.Cast(SqlValue.Dec(m), to) : throw Bad(text, to);
    }

    // ---- Bytes

    private static byte[] ToBytes(in SqlValue v, SqlType from, SqlType to, int style)
    {
        switch (v.Kind)
        {
            case Kind.Binary: return v.AsBytes;
            case Kind.Uuid: return v.AsGuid.ToByteArray();
            case Kind.String:
                if (style is 1 or 2)
                {
                    var hex = v.AsString.Trim();
                    if (style == 1) hex = hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? hex[2..] : throw Bad(v.AsString, to);
                    try { return System.Convert.FromHexString(hex); }
                    catch (FormatException) { throw Bad(v.AsString, to); }
                }
                return Encode(v.AsString, from.Variant is Variant.National or Variant.Json);
        }
        var size = from.Code switch { SqlTypeCode.TinyInt or SqlTypeCode.Boolean => 1, SqlTypeCode.SmallInt => 2, SqlTypeCode.BigInt => 8, _ => 4 };
        long n;
        if (v.Kind is Kind.Integer) n = v.Bits;
        else if (v.Kind == Kind.Boolean) n = v.IsTrue ? 1 : 0;
        else if (v.Kind == Kind.Decimal && SqlServerTypes.IsMoney(from)) (n, size) = ((long)(v.AsDecimal * 10000), 8);
        else throw Err.Unsupported($"Converting {from} to {to}");
        var bytes = new byte[size];
        System.Buffers.Binary.BinaryPrimitives.TryWriteInt64BigEndian(bytes, n);
        for (var i = 0; i < size; i++) bytes[size - 1 - i] = (byte)(n >> 8 * i);
        if (to.Length < 0 || to.Code == SqlTypeCode.VarBinary && size <= to.Length) return bytes;
        // Numbers stand at the right
        var fitted = new byte[to.Length];
        for (var i = 0; i < Math.Min(size, fitted.Length); i++) fitted[^(i + 1)] = bytes[^(i + 1)];
        return fitted;
    }

    // VARCHAR has the characters of Windows-1252, of which only those that Latin 1 shares are known here
    public static byte[] Encode(string text, bool national) => national ? Encoding.Unicode.GetBytes(text) : Encoding.Latin1.GetBytes(text);

    // ---- Dates and times

    private static SqlValue ToDateTime(in SqlValue v, SqlType to, int style)
    {
        long ticks;
        var offset = 0;
        switch (v.Kind)
        {
            case Kind.String:
                if (!Read(v.AsString, to, style, out ticks, out var given)) throw Bad(v.AsString, to);
                offset = given ?? 0;
                break;
            case Kind.Date: ticks = v.Bits * TimeSpan.TicksPerDay; break;
            case Kind.Time: ticks = Base + v.Bits; break;
            case Kind.Timestamp: ticks = v.Bits; break;
            case Kind.TimestampTz: (ticks, offset) = (v.LocalTicks, v.OffsetMinutes); break;
            case Kind.Binary: throw Err.Unsupported($"Converting binary data to {to}");
            default:
                try { ticks = checked(Base + (v.Kind == Kind.Double ? (long)(v.AsDouble * TimeSpan.TicksPerDay) : (long)((v.Kind == Kind.Boolean ? v.IsTrue ? 1 : 0 : v.AsDecimal) * TimeSpan.TicksPerDay))); }
                catch (OverflowException) { throw Range(v.ToString(), to); }
                break;
        }
        return Fit(ticks, offset, to);
    }

    /// <summary>A date and time as a type holds it.</summary>
    public static SqlValue Fit(long ticks, int offset, SqlType to)
    {
        if (ticks < 0 || ticks > DateTime.MaxValue.Ticks) throw Err.Make("22008", $"The result is out of range for {to}.");
        switch (to.Code)
        {
            case SqlTypeCode.Date: return SqlValue.Date(DateOnly.FromDayNumber((int)(ticks / TimeSpan.TicksPerDay)));
            case SqlTypeCode.Time:
                var time = Rounded(ticks % TimeSpan.TicksPerDay, to.Scale);
                return SqlValue.Time(time < TimeSpan.TicksPerDay ? time : TimeSpan.TicksPerDay - Unit(to.Scale));
            case SqlTypeCode.TimestampTz: return SqlValue.TimestampTz(Rounded(ticks, to.Scale) - offset * TimeSpan.TicksPerMinute, offset);
        }
        if (to.Variant == Variant.None) ticks = Rounded(ticks, to.Scale);
        else
        {
            ticks = Steps(ticks);
            if (to.Variant == Variant.SmallDateTime)
            {
                var second = ticks % TimeSpan.TicksPerMinute;
                ticks += (second >= 29_9990000 ? TimeSpan.TicksPerMinute : 0) - second;
            }
            if (to.Variant == Variant.DateTime ? ticks < Oldest : ticks < Base || ticks > Newest) throw Err.Make("22007", $"{new DateTime(ticks):yyyy-MM-dd} is out of range for {to}.");
        }
        return ticks <= DateTime.MaxValue.Ticks ? SqlValue.Timestamp(ticks) : throw Err.Make("22008", $"The result is out of range for {to}.");
    }

    private static readonly long Oldest = new DateTime(1753, 1, 1).Ticks, Newest = new DateTime(2079, 6, 6, 23, 59, 0).Ticks;

    // DATETIME counts in 1/300 of a second, and shows them as milliseconds that end in 0, 3 or 7
    private static long Steps(long ticks)
    {
        var steps = ((ticks % TimeSpan.TicksPerDay) * 300 + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond;
        return ticks - ticks % TimeSpan.TicksPerDay + (steps * 10 + 1) / 3 * TimeSpan.TicksPerMillisecond;
    }

    private static long Unit(int scale) { long u = TimeSpan.TicksPerSecond; for (var i = 0; i < scale; i++) u /= 10; return Math.Max(u, 1); }
    private static long Rounded(long ticks, int scale) => scale >= 7 ? ticks : (ticks + Unit(scale) / 2) / Unit(scale) * Unit(scale);

    [GeneratedRegex(@"(?:^|[\sT])(?<h>\d{1,2})(?::(?<m>\d{1,2})(?::(?<s>\d{1,2})(?:[.:](?<f>\d+))?)?)?\s*(?<ap>[AP]M)?\s*(?<z>Z|[+-]\d{1,2}:\d{2})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Clock { get; }
    [GeneratedRegex(@"^(\d{1,4})\s*[-/.]\s*(\d{1,2})\s*[-/.]\s*(\d{1,4})$")]
    private static partial Regex Numbers { get; }
    [GeneratedRegex(@"^(?:(?<d>\d{1,2})[\s,.-]*)?(?<n>[A-Z]{3,9})\.?[\s,.-]*(?:(?<e>\d{1,2})(?!\d))?[\s,.-]*(?<y>\d{4}|\d{2})?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Named { get; }

    /// <summary>Reads a date, a time or both. Where 1/2/2024 is not clear, the style decides, and otherwise the month comes first.</summary>
    public static bool Read(string text, SqlType to, int style, out long ticks, out int? offset)
    {
        (ticks, offset) = (Base, null);
        var s = text.Trim();
        if (s.Length == 0) return true;
        var clock = Clock.Match(s);
        if (clock.Success && (clock.Groups["m"].Success || clock.Groups["ap"].Success))
        {
            int h = Number("h"), m = Number("m"), sec = Number("s");
            var fraction = clock.Groups["f"].Value;
            if (fraction.Length > (SqlServerTypes.IsDateTime(to) ? 3 : 7)) return false;
            if (clock.Groups["ap"].Success)
            {
                if (h is < 1 or > 12) return false;
                h = h % 12 + (char.ToUpperInvariant(clock.Groups["ap"].Value[0]) == 'P' ? 12 : 0);
            }
            if (h > 23 || m > 59 || sec > 59) return false;
            ticks += (h * 3600L + m * 60 + sec) * TimeSpan.TicksPerSecond + (fraction.Length == 0 ? 0 : long.Parse(fraction.PadRight(7, '0'), Inv));
            if (clock.Groups["z"] is { Success: true, Value: var zone })
            {
                if (zone is "Z" or "z") offset = 0;
                else if (Engine.Convert.TryOffset(zone, out var minutes)) offset = minutes;
                else return false;
            }
            s = s[..clock.Index].Trim();
            if (s.Length == 0) return true;
        }
        if (!Day(s, style, out var date)) return false;
        ticks += date.Ticks - Base;
        return true;

        int Number(string group) => clock.Groups[group].Success ? int.Parse(clock.Groups[group].Value, Inv) : 0;
    }

    private static bool Day(string s, int style, out DateTime date)
    {
        date = default;
        int y, m, d;
        if (s.All(char.IsAsciiDigit))
        {
            switch (s.Length)
            {
                case 8: (y, m, d) = (int.Parse(s[..4], Inv), int.Parse(s[4..6], Inv), int.Parse(s[6..], Inv)); break;
                case 6: (y, m, d) = (Century(int.Parse(s[..2], Inv)), int.Parse(s[2..4], Inv), int.Parse(s[4..], Inv)); break;
                case 4: (y, m, d) = (int.Parse(s, Inv), 1, 1); break;
                default: return false;
            }
        }
        else if (Numbers.Match(s) is { Success: true } n)
        {
            int a = int.Parse(n.Groups[1].Value, Inv), b = int.Parse(n.Groups[2].Value, Inv), c = int.Parse(n.Groups[3].Value, Inv);
            if (n.Groups[1].Length > 2) (y, m, d) = (a, b, c);
            else if (style is 2 or 11 or 102 or 111) (y, m, d) = (a, b, c);
            else if (style is 3 or 4 or 5 or 103 or 104 or 105 or 13 or 113) (y, m, d) = (c, b, a);
            else (y, m, d) = (c, a, b);
            if (y < 100) y = Century(y);
        }
        else if (Named.Match(s) is { Success: true } w)
        {
            var name = w.Groups["n"].Value;
            m = Array.FindIndex(Inv.DateTimeFormat.MonthNames, x => x.Length > 0 && (x.Equals(name, StringComparison.OrdinalIgnoreCase) || name.Length == 3 && x.StartsWith(name, StringComparison.OrdinalIgnoreCase))) + 1;
            if (m == 0) return false;
            var (before, after, year) = (w.Groups["d"], w.Groups["e"], w.Groups["y"]);
            if (before.Success && after.Success && !year.Success) (d, y) = (int.Parse(before.Value, Inv), int.Parse(after.Value, Inv));
            else if (year.Success) (d, y) = (before.Success ? int.Parse(before.Value, Inv) : after.Success ? int.Parse(after.Value, Inv) : 1, int.Parse(year.Value, Inv));
            else return false;
            if (y < 100) y = Century(y);
        }
        else return false;
        if (y is < 1 or > 9999 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m)) return false;
        date = new DateTime(y, m, d);
        return true;
    }

    private static int Century(int year) => year < 50 ? 2000 + year : 1900 + year;

    // ---- Text

    public static string Write(in SqlValue v, SqlType from, SqlType to, int style)
    {
        switch (v.Kind)
        {
            case Kind.Boolean: return v.IsTrue ? "1" : "0";
            case Kind.Decimal when SqlServerTypes.IsMoney(from): return Engine.Convert.Rescale(v.AsDecimal, style is 2 or 126 ? 4 : 2).ToString(style == 1 ? "#,##0.00" : null, Inv);
            case Kind.Double: return Float(v.AsDouble, from, style);
            case Kind.Uuid: return v.AsGuid.ToString().ToUpperInvariant();
            case Kind.Binary:
                if (style is 1 or 2) return (style == 1 ? "0x" : "") + System.Convert.ToHexString(v.AsBytes);
                return to.Variant is Variant.National or Variant.Json ? Encoding.Unicode.GetString(v.AsBytes) : Encoding.Latin1.GetString(v.AsBytes);
            case Kind.Date or Kind.Time or Kind.Timestamp or Kind.TimestampTz: return Moment(v, from, style);
            default: return Engine.Convert.ToText(v, from);
        }
    }

    public static string Float(double d, SqlType type, int style)
    {
        if (d == 0) d = 0;
        if (style is 1 or 2 or 3) return d.ToString(style == 1 ? "0.0000000e+000" : style == 2 ? "0.000000000000000e+000" : "0.0000000000000000e+000", Inv);
        if (type.Code == SqlTypeCode.Real) d = (float)d;
        // Six digits, as %g of C gives them
        var e = d.ToString("0.#####e+000", Inv);
        var exponent = int.Parse(e[(e.IndexOf('e') + 1)..], Inv);
        return exponent is < -4 or > 14 || exponent > 5 ? e : ((decimal)double.Parse(e, Inv)).ToString("0.##########", Inv);
    }

    private static string Moment(in SqlValue v, SqlType type, int style)
    {
        var old = SqlServerTypes.IsDateTime(type);
        if (style < 0) style = old ? 0 : 121;
        var (hasDate, hasTime) = (v.Kind != Kind.Time, v.Kind != Kind.Date);
        var t = new DateTime(v.Kind == Kind.Date ? v.Bits * TimeSpan.TicksPerDay : v.Kind == Kind.TimestampTz && style != 127 ? v.LocalTicks : v.Bits);
        var scale = old ? 3 : type.Scale;
        var digits = (t.Ticks % TimeSpan.TicksPerSecond).ToString("0000000", Inv)[..Math.Clamp(scale, 0, 7)];
        var fraction = digits.Length == 0 ? "" : "." + digits;
        var hour = t.ToString("%h", Inv);
        if (hasDate) hour = hour.PadLeft(2);
        var (date, time) = style switch
        {
            0 or 100 => (Month(), $"{hour}:{t.ToString("mmtt", Inv)}"),
            9 or 109 => (Month(), $"{hour}:{t.ToString("mm:ss", Inv)}{Old()}{t.ToString("tt", Inv)}"),
            1 or 101 => (Day("MM/dd/"), null), 2 or 102 => (style < 100 ? "yy.MM.dd" : "yyyy.MM.dd", null), 3 or 103 => (Day("dd/MM/"), null), 4 or 104 => (Day("dd.MM."), null), 5 or 105 => (Day("dd-MM-"), null),
            6 or 106 => (Day("dd MMM "), null), 7 or 107 => (Day("MMM dd, "), null), 10 or 110 => (Day("MM-dd-"), null), 11 or 111 => (style < 100 ? "yy/MM/dd" : "yyyy/MM/dd", null),
            12 or 112 => (style < 100 ? "yyMMdd" : "yyyyMMdd", null), 23 => ("yyyy-MM-dd", null),
            8 or 24 or 108 => (null, t.ToString("HH:mm:ss", Inv)),
            13 or 113 => ("dd MMM yyyy", t.ToString("HH:mm:ss", Inv) + Old()),
            14 or 114 => (null, t.ToString("HH:mm:ss", Inv) + Old()),
            20 or 120 => ("yyyy-MM-dd", t.ToString("HH:mm:ss", Inv)),
            21 or 25 or 121 => ("yyyy-MM-dd", t.ToString("HH:mm:ss", Inv) + fraction),
            22 => ("MM/dd/yy", $"{t.ToString("%h", Inv).PadLeft(2)}:{t.ToString("mm:ss tt", Inv)}"),
            126 or 127 => ("yyyy-MM-dd", (string?)(t.ToString("HH:mm:ss", Inv) + (t.Ticks % TimeSpan.TicksPerSecond == 0 ? "" : fraction))),
            130 or 131 => throw Err.Unsupported("The Hijri calendar"),
            _ => throw Err.Make("22007", $"{style} is not a valid style for {type}.")
        };
        if (!hasDate && time == null || !hasTime && date == null) throw Err.Make("22007", $"{style} is not a valid style for {type}.");
        var sb = new StringBuilder();
        if (hasDate && date != null) sb.Append(date[0] == '!' ? date[1..] : t.ToString(date, Inv));
        if (hasTime && time != null)
        {
            if (sb.Length > 0) sb.Append(style is 126 or 127 ? 'T' : ' ');
            sb.Append(time);
            if (v.Kind == Kind.TimestampTz) sb.Append(style == 127 ? "Z" : (style == 126 ? "" : " ") + Engine.Convert.Offset(v.OffsetMinutes));
        }
        return sb.ToString();

        // DATETIME has a colon before its milliseconds, and the later types a point
        string Old() => old ? ":" + digits : fraction;
        string Day(string pattern) => pattern + (style < 100 ? "yy" : "yyyy");
        string Month() => $"!{t.ToString("MMM", Inv)} {t.Day,2} {t.Year:0000}";
    }
}
