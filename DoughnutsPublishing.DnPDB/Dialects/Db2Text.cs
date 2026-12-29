using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>How Db2 reads and writes dates, times and numbers as text.</summary>
internal static class Db2Text
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static SqlValue? Read(string s, SqlType type)
    {
        switch (type.Code)
        {
            case SqlTypeCode.Date: return TryDate(s, out var date) ? date : null;
            case SqlTypeCode.Time: return TryTime(s, out var time) ? SqlValue.Time(time) : null;
            case SqlTypeCode.Timestamp when TryTimestamp(s, out var ticks): return SqlValue.Timestamp(ticks);
            default:
                if (!Convert.TryTimestamp(s, out var local, out var offset)) return null;
                return type.Code == SqlTypeCode.Timestamp ? SqlValue.Timestamp(local)
                    : offset is { } o ? SqlValue.TimestampTz(local - o * TimeSpan.TicksPerMinute, o) : Convert.FromLocal(local, null);
        }
    }

    /// <summary>ISO, USA and EUR formats.</summary>
    public static bool TryDate(string s, out SqlValue v)
    {
        var ok = DateOnly.TryParseExact(s.Trim(), ["yyyy-M-d", "M/d/yyyy", "d.M.yyyy", "yyyyMMdd"], Inv, DateTimeStyles.None, out var d);
        v = ok ? SqlValue.Date(d) : default;
        return ok;
    }

    public static bool TryTime(string s, out long ticks)
    {
        if (Convert.TryTime(s.Trim(), out ticks)) return true;
        var ok = TimeOnly.TryParseExact(s.Trim(), ["H.m.s", "H.m", "h:m tt", "h tt"], Inv, DateTimeStyles.None, out var t);
        ticks = t.Ticks;
        return ok;
    }

    /// <summary>2024-12-31-23.59.59.123456, 2024-12-31 23:59:59.123456, 20241231235959, or only a date.</summary>
    public static bool TryTimestamp(string text, out long ticks)
    {
        var s = text.Trim();
        ticks = 0;
        if (s.Length == 14 && DateTime.TryParseExact(s, "yyyyMMddHHmmss", Inv, DateTimeStyles.None, out var digits)) { ticks = digits.Ticks; return true; }
        // The third '-' stands before the time
        var third = s.IndexOf('-') is var a and > 0 && s.IndexOf('-', a + 1) is var b and > 0 ? s.IndexOfAny(['-', ' ', 'T'], b + 1) : -1;
        if (third < 0) { if (!TryDate(s, out var only)) return false; ticks = only.Bits * TimeSpan.TicksPerDay; return true; }
        if (!TryDate(s[..third], out var date)) return false;
        var time = s[(third + 1)..].Trim();
        // The first two dots stand for colons
        if (!time.Contains(':'))
        {
            var parts = time.Split('.');
            time = parts.Length switch { < 2 => time, 2 or 3 => string.Join(':', parts), _ => $"{parts[0]}:{parts[1]}:{string.Join('.', parts[2..])}" };
        }
        // 24:00 is the start of the next day
        if (time.StartsWith("24:00") && !time.Any(c => c is > '0' and <= '9' && c != '2' && c != '4')) { ticks = (date.Bits + 1) * TimeSpan.TicksPerDay; return true; }
        if (!Convert.TryTime(time, out var clock)) return false;
        ticks = date.Bits * TimeSpan.TicksPerDay + clock;
        return true;
    }

    public static string Write(SqlValue v, SqlType type) => v.Kind switch
    {
        Kind.Time => new TimeOnly(v.Bits).ToString("HH.mm.ss", Inv),
        Kind.Timestamp => new DateTime(v.Bits).ToString("yyyy-MM-dd-HH.mm.ss", Inv) + Fraction(v.Bits, type.Scale),
        Kind.Double => Float(type.Code == SqlTypeCode.Real ? ((float)v.AsDouble).ToString("E8", Inv) : v.AsDouble.ToString("E16", Inv), v.AsDouble, type.Code == SqlTypeCode.Real),
        // .5, without a leading zero
        Kind.Decimal when Math.Abs(v.AsDecimal) < 1 && Convert.ToText(v, type) is var s && s.Contains('.') => s.Replace("0.", s[0] == '-' || s[0] == '0' ? "." : "0."),
        _ => Convert.ToText(v, type)
    };

    private static string Fraction(long ticks, int scale)
    {
        var digits = (ticks % TimeSpan.TicksPerSecond).ToString("0000000", Inv)[..Math.Clamp(scale, 0, 7)];
        return digits.Length == 0 ? "" : "." + digits;
    }

    // 1.5E0
    private static string Float(string fallback, double d, bool real)
    {
        if (d == 0) return "0E0";
        if (!double.IsFinite(d)) return fallback;
        // A REAL shows what it is as a DOUBLE: 1.00000001490116E-1
        var shortest = real ? ((double)(float)d).ToString("G15", Inv) : d.ToString("R", Inv);
        var exponent = 0;
        if (shortest.IndexOf('E') is var e and >= 0) { exponent = int.Parse(shortest[(e + 1)..], Inv); shortest = shortest[..e]; }
        var sign = shortest[0] == '-' ? "-" : "";
        shortest = shortest.TrimStart('-');
        var dot = shortest.IndexOf('.');
        var digits = shortest.Replace(".", "");
        var point = dot < 0 ? shortest.Length : dot;
        var zeros = digits.Length - digits.TrimStart('0').Length;
        digits = digits.Trim('0');
        return $"{sign}{digits[0]}.{(digits.Length > 1 ? digits[1..] : "0")}E{exponent + point - zeros - 1}";
    }

    // ---- VARCHAR_FORMAT and TIMESTAMP_FORMAT

    // Longer elements first, since the first that fits is taken
    private static readonly string[] Elements = ["SYYYY", "YYYY", "RRRR", "MONTH", "HH24", "HH12", "NNNNNN", "MON", "DAY", "DDD", "FF12", "FF1", "FF2", "FF3", "FF4", "FF5", "FF6", "FF7", "FF8", "FF9", "FF", "YYY", "YY", "RR", "MM", "DD", "DY", "HH", "MI", "SSSSS", "SS", "AM", "PM", "IW", "WW", "Q", "D", "J", "Y"];
    private static readonly HashSet<string> Both = ["YYYY", "RRRR", "MONTH", "HH24", "HH12", "NNNNNN", "MON", "DDD", "FF1", "FF2", "FF3", "FF4", "FF5", "FF6", "FF7", "FF", "YY", "RR", "MM", "DD", "HH", "MI", "SS", "AM", "PM"];

    private static List<(string Text, bool Element)> Split(string format, bool reading)
    {
        var parts = new List<(string, bool)>();
        for (var i = 0; i < format.Length;)
        {
            if (format[i] == '"' && format.IndexOf('"', i + 1) is var end and > 0) { parts.Add((format[(i + 1)..end], false)); i = end + 1; continue; }
            if (!char.IsLetter(format[i])) { parts.Add((format[i].ToString(), false)); i++; continue; }
            if (format[i] == 'T' && i > 0) { parts.Add(("T", false)); i++; continue; }
            var element = Array.Find(Elements, e => string.Compare(format, i, e, 0, e.Length, StringComparison.OrdinalIgnoreCase) == 0);
            if (element == null || element is "FF8" or "FF9" or "FF12" or "SYYYY" || reading && !Both.Contains(element)) throw Err.Unsupported($"The format element at '{format[i..]}'");
            parts.Add((format.Substring(i, element.Length), true));
            i += element.Length;
        }
        return parts;
    }

    public static string Format(DateTime d, string format) => string.Concat(Split(format, false).Select(p => !p.Element ? p.Text : p.Text.ToUpperInvariant() switch
    {
        "YYYY" or "RRRR" => d.Year.ToString("0000", Inv),
        "YYY" => (d.Year % 1000).ToString("000", Inv),
        "YY" or "RR" => (d.Year % 100).ToString("00", Inv),
        "Y" => (d.Year % 10).ToString(Inv),
        "Q" => ((d.Month + 2) / 3).ToString(Inv),
        "MM" => d.Month.ToString("00", Inv),
        "MONTH" => Case(p.Text, Inv.DateTimeFormat.GetMonthName(d.Month)),
        "MON" => Case(p.Text, Inv.DateTimeFormat.GetAbbreviatedMonthName(d.Month)),
        "DDD" => d.DayOfYear.ToString("000", Inv),
        "DD" => d.Day.ToString("00", Inv),
        "D" => ((int)d.DayOfWeek + 1).ToString(Inv),
        "DAY" => Case(p.Text, Inv.DateTimeFormat.GetDayName(d.DayOfWeek)),
        "DY" => Case(p.Text, Inv.DateTimeFormat.GetAbbreviatedDayName(d.DayOfWeek)),
        "J" => (DateOnly.FromDateTime(d).DayNumber + 1721426).ToString(Inv),
        "IW" => ISOWeek.GetWeekOfYear(d).ToString("00", Inv),
        "WW" => ((d.DayOfYear - 1) / 7 + 1).ToString("00", Inv),
        "HH24" => d.Hour.ToString("00", Inv),
        "HH" or "HH12" => ((d.Hour + 11) % 12 + 1).ToString("00", Inv),
        "MI" => d.Minute.ToString("00", Inv),
        "SS" => d.Second.ToString("00", Inv),
        "SSSSS" => ((int)d.TimeOfDay.TotalSeconds).ToString("00000", Inv),
        "AM" or "PM" => Case(p.Text, d.Hour < 12 ? "AM" : "PM"),
        "NNNNNN" or "FF" => Digits(d, 6),
        var f => Digits(d, f[2] - '0')
    }));

    private static string Digits(DateTime d, int n) => (d.Ticks % TimeSpan.TicksPerSecond).ToString("0000000", Inv)[..n];

    // Month gives March, MONTH gives MARCH, month gives march
    private static string Case(string pattern, string text) => char.IsLower(pattern[0]) ? text.ToLowerInvariant() : pattern.Length > 1 && char.IsLower(pattern[1]) ? text : text.ToUpperInvariant();

    public static DateTime Parse(string text, string format)
    {
        int? year = null, month = null, day = null, dayOfYear = null;
        int hour = 0, minute = 0, second = 0;
        long fraction = 0;
        bool? afternoon = null;
        var s = text.Trim();
        var at = 0;
        foreach (var (part, element) in Split(format, true))
        {
            if (at >= s.Length) break;
            if (!element)
            {
                // Any separator goes for any other
                if (s[at] == part[0] || !char.IsLetterOrDigit(s[at]) && !char.IsLetterOrDigit(part[0])) { at += Math.Max(1, s[at] == part[0] ? part.Length : 1); continue; }
                throw Bad();
            }
            switch (part.ToUpperInvariant())
            {
                case "YYYY" or "RRRR": year = Number(4); break;
                case "YY": year = DateTime.UtcNow.Year / 100 * 100 + Number(2); break;
                case "RR": year = Number(2) is var r && r < 50 ? 2000 + r : 1900 + r; break;
                case "MM": month = Number(2); break;
                case "MONTH": month = Named(Inv.DateTimeFormat.MonthNames); break;
                case "MON": month = Named(Inv.DateTimeFormat.AbbreviatedMonthNames); break;
                case "DDD": dayOfYear = Number(3); break;
                case "DD": day = Number(2); break;
                case "HH24" or "HH" or "HH12": hour = Number(2); break;
                case "MI": minute = Number(2); break;
                case "SS": second = Number(2); break;
                case "AM" or "PM":
                    if (at + 2 > s.Length) throw Bad();
                    afternoon = s.Substring(at, 2).ToUpperInvariant() switch { "AM" => false, "PM" => true, _ => throw Bad() };
                    at += 2;
                    break;
                case var f:
                    var width = f is "FF" or "NNNNNN" ? 6 : f[2] - '0';
                    var from = at;
                    Number(width);
                    fraction = long.Parse(s[from..at].PadRight(7, '0'), Inv);
                    break;
            }
        }
        if (at < s.Length) throw Bad();
        if (afternoon is { } pm) hour = hour % 12 + (pm ? 12 : 0);
        var today = DateTime.Today;
        try
        {
            var date = dayOfYear is { } n ? new DateTime(year ?? today.Year, 1, 1).AddDays(n - 1) : new DateTime(year ?? today.Year, month ?? today.Month, day ?? 1);
            return date.Add(new TimeSpan(hour, minute, second)).AddTicks(fraction);
        }
        catch (ArgumentOutOfRangeException) { throw Bad(); }

        int Number(int digits)
        {
            var from = at;
            while (at < s.Length && at - from < digits && char.IsAsciiDigit(s[at])) at++;
            return at == from ? throw Bad() : int.Parse(s.AsSpan(from, at - from), Inv);
        }

        int Named(string[] names)
        {
            for (var i = 0; i < 12; i++)
                if (string.Compare(s, at, names[i], 0, names[i].Length, StringComparison.OrdinalIgnoreCase) == 0) { at += names[i].Length; return i + 1; }
            throw Bad();
        }

        DnpDbException Bad() => Err.Make("22007", $"'{text}' does not have the format '{format}'.");
    }

    public static decimal ParseNumber(string text, string format)
    {
        var f = format.ToUpperInvariant();
        if (f.Replace("MI", "").Any(c => c is not ('9' or '0' or ',' or '.' or 'S'))) throw Err.Unsupported($"The number format '{format}'");
        var s = text.Trim().Replace(",", "");
        if (s.EndsWith('-') || s.EndsWith('+')) s = s[^1] + s[..^1].TrimEnd();
        return decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Inv, out var d) ? d : throw Err.Make("22018", $"'{text}' does not have the format '{format}'.");
    }

    /// <summary>A number with a format of 9, 0, comma, point, and MI or S at an end.</summary>
    public static string Format(decimal n, string format)
    {
        var f = format.ToUpperInvariant();
        bool leading = f.StartsWith('S'), trailing = !leading && f.EndsWith('S'), minus = f.EndsWith("MI");
        var body = leading ? f[1..] : trailing ? f[..^1] : minus ? f[..^2] : f;
        if (body.Length == 0 || body.Any(c => c is not ('9' or '0' or ',' or '.')) || body.Count(c => c == '.') > 1) throw Err.Unsupported($"The number format '{format}'");
        var dot = body.IndexOf('.');
        var (whole, decimals) = dot < 0 ? (body, 0) : (body[..dot], body.Length - dot - 1);
        var value = decimal.Round(Math.Abs(n), decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals, Inv);
        var digits = decimals == 0 ? value : value[..^(decimals + 1)];
        if (digits == "0" && !whole.Contains('0') && decimals > 0) digits = "";
        var places = whole.Count(c => c != ',');
        var width = body.Length + (minus ? 0 : 1);
        if (digits.Length > places) return new string('#', width);
        // Zeros are shown from the first 0 on
        var zero = whole.Replace(",", "").IndexOf('0');
        var shown = new System.Text.StringBuilder();
        var place = 0;
        foreach (var c in whole)
        {
            if (c == ',') { if (shown.Length > 0) shown.Append(','); continue; }
            var i = place - (places - digits.Length);
            if (i >= 0) shown.Append(digits[i]);
            else if (zero >= 0 && place >= zero) shown.Append('0');
            place++;
        }
        if (decimals > 0) shown.Append(value[^(decimals + 1)..]);
        var text = shown.ToString();
        if (trailing) return (text + (n < 0 ? "-" : "+")).PadLeft(width);
        if (minus) return (text + (n < 0 ? "-" : " ")).PadLeft(body.Length + 1);
        return ((n < 0 ? "-" : leading ? "+" : "") + text).PadLeft(width);
    }
}
