using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The formats of dates in TO_CHAR, TO_DATE and NLS_DATE_FORMAT.</summary>
internal static class OracleFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly string[] Days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    private static readonly string[] Romans = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    // The longer ones first
    private static readonly string[] Fields =
    [
        "SSSSS", "SYYYY", "SYEAR", "Y,YYY", "MONTH", "YYYY", "YEAR", "RRRR", "IYYY", "HH24", "HH12", "A.D.", "B.C.", "A.M.", "P.M.", "DAY", "DDD", "MON", "YYY", "IYY", "SCC", "TZH", "TZM", "TZR", "TZD",
        "FF1", "FF2", "FF3", "FF4", "FF5", "FF6", "FF7", "FF8", "FF9", "FF", "HH", "MI", "MM", "SS", "DD", "DY", "DS", "DL", "TS", "YY", "RR", "RM", "IY", "IW", "WW", "CC", "AD", "BC", "AM", "PM", "Y", "I", "D", "Q", "W", "J", "X"
    ];

    // Only for writing
    private static readonly HashSet<string> Shown = ["YEAR", "SYEAR", "IYYY", "IYY", "IY", "I", "IW", "WW", "W", "Q", "CC", "SCC", "D", "TZD"];

    /// <summary>Text, or a field with the way it is written, whether it has no blanks and zeros, and TH, SP or both behind it.</summary>
    private readonly record struct Part(string? Field, string Text, bool Short, bool Exact, string Suffix);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Part[]> Known = new();

    private static Part[] Parts(string format)
    {
        if (Known.TryGetValue(format, out var known)) return known;
        var parts = new List<Part>();
        var (brief, exact) = (false, false);
        for (var i = 0; i < format.Length;)
        {
            var c = format[i];
            if (c == '"')
            {
                var end = format.IndexOf('"', i + 1);
                if (end < 0) throw Err.Make("22007", "The quote in the date format is not closed.").As(1821);
                parts.Add(new Part(null, format[(i + 1)..end], brief, exact, ""));
                i = end + 1;
                continue;
            }
            if (!char.IsAsciiLetterOrDigit(c)) { parts.Add(new Part(null, c.ToString(), brief, exact, "")); i++; continue; }
            if (At("FM")) { brief = !brief; i += 2; continue; }
            if (At("FX")) { exact = !exact; i += 2; continue; }
            var field = Array.Find(Fields, At) ?? throw Unknown();
            var text = format.Substring(i, field.Length);
            i += field.Length;
            if (field is "DS" or "DL" or "TS")
            {
                parts.AddRange(Parts(field switch { "DS" => "fmMM/DD/RRRR", "DL" => "fmDay, Month fmDD, YYYY", _ => "HH:MI:SS AM" }));
                continue;
            }
            var suffix = At("SPTH") || At("THSP") ? "SPTH" : At("SP") ? "SP" : At("TH") ? "TH" : "";
            i += suffix.Length;
            parts.Add(new Part(field, text, brief, exact, suffix));

            bool At(string word) => string.Compare(format, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }
        if (Known.Count > 1000) Known.Clear();
        return Known[format] = [.. parts];
    }

    private static DnpDbException Unknown() => Err.Make("22007", "date format not recognized").As(1821);

    // A word in the case of its field: MONTH, Month or month
    private static string Cased(string word, string like) =>
        char.IsLower(like[0]) ? word.ToLowerInvariant() : like.Length > 1 && char.IsLower(like[1]) ? Inv.TextInfo.ToTitleCase(word.ToLowerInvariant()) : word.ToUpperInvariant();

    public static string Write(string format, in SqlValue v, SqlType type, TimeZoneInfo zone)
    {
        var offset = 0;
        var ticks = v.Bits;
        if (v.Kind == Kind.TimestampTz)
        {
            offset = type.Variant == Variant.LocalZone ? Convert.ToZone(v, zone).OffsetMinutes : v.OffsetMinutes;
            ticks += offset * TimeSpan.TicksPerMinute;
        }
        var isDate = OracleText.IsDate(type);
        var d = new DateTime(ticks);
        var sb = new StringBuilder();
        foreach (var p in Parts(format))
        {
            if (p.Field == null) { sb.Append(p.Text); continue; }
            var hour = d.Hour % 12 == 0 ? 12 : d.Hour % 12;
            var iso = ISOWeek.GetYear(d);
            switch (p.Field)
            {
                case "SYYYY": sb.Append(p.Short ? "" : " "); Digits(d.Year, 4); break;
                case "YYYY" or "RRRR": Digits(d.Year, 4); break;
                case "YYY": Digits(d.Year % 1000, 3); break;
                case "YY" or "RR": Digits(d.Year % 100, 2); break;
                case "Y": Digits(d.Year % 10, 1); break;
                case "Y,YYY": sb.Append(d.Year.ToString("0,000", Inv)); break;
                case "YEAR" or "SYEAR": sb.Append(Cased(YearInWords(d.Year), p.Text)); break;
                case "IYYY": Digits(iso, 4); break;
                case "IYY": Digits(iso % 1000, 3); break;
                case "IY": Digits(iso % 100, 2); break;
                case "I": Digits(iso % 10, 1); break;
                case "MONTH": Word(Months[d.Month - 1], 9); break;
                case "MON": Word(Months[d.Month - 1][..3], 3); break;
                case "MM": Digits(d.Month, 2); break;
                case "RM": Word(Romans[d.Month - 1], 4); break;
                case "DAY": Word(Days[(int)d.DayOfWeek], 9); break;
                case "DY": Word(Days[(int)d.DayOfWeek][..3], 3); break;
                case "DDD": Digits(d.DayOfYear, 3); break;
                case "DD": Digits(d.Day, 2); break;
                case "D": Digits((int)d.DayOfWeek + 1, 1); break;
                case "HH24": Digits(d.Hour, 2); break;
                case "HH" or "HH12": Digits(hour, 2); break;
                case "MI": Digits(d.Minute, 2); break;
                case "SS": Digits(d.Second, 2); break;
                case "SSSSS": Digits((int)d.TimeOfDay.TotalSeconds, 5); break;
                case "WW": Digits((d.DayOfYear - 1) / 7 + 1, 2); break;
                case "W": Digits((d.Day - 1) / 7 + 1, 1); break;
                case "IW": Digits(ISOWeek.GetWeekOfYear(d), 2); break;
                case "Q": Digits((d.Month + 2) / 3, 1); break;
                case "CC": Digits((d.Year + 99) / 100, 2); break;
                case "SCC": sb.Append(p.Short ? "" : " "); Digits((d.Year + 99) / 100, 2); break;
                case "J": Digits((int)(d.Date - DateTime.MinValue).TotalDays + 1721426, 7); break;
                case "AM" or "PM": sb.Append(Cased(d.Hour < 12 ? "AM" : "PM", p.Text)); break;
                case "A.M." or "P.M.": sb.Append(char.IsLower(p.Text[0]) ? d.Hour < 12 ? "a.m." : "p.m." : d.Hour < 12 ? "A.M." : "P.M."); break;
                case "AD" or "BC": sb.Append(Cased("AD", p.Text)); break;
                case "A.D." or "B.C.": sb.Append(char.IsLower(p.Text[0]) ? "a.d." : "A.D."); break;
                case "X": sb.Append('.'); break;
                case "TZH" or "TZM" or "TZR" or "TZD" when isDate: throw Unknown();
                case "TZH": sb.Append(Convert.Offset(Zoned())[..3]); break;
                case "TZM": sb.Append(Convert.Offset(Zoned())[4..]); break;
                case "TZR": sb.Append(Convert.Offset(Zoned())); break;
                case "TZD": break;
                default:
                    if (isDate) throw Unknown();
                    sb.Append(OracleText.Fraction(ticks, p.Field.Length > 2 ? p.Field[2] - '0' : type.Scale == 0 ? 0 : type.Scale));
                    break;
            }

            // A timestamp without a zone is in that of the session
            int Zoned() => type.Code == SqlTypeCode.TimestampTz ? offset : (int)zone.GetUtcOffset(new DateTime(ticks, DateTimeKind.Unspecified)).TotalMinutes;
            void Word(string word, int width) => sb.Append(Cased(word, p.Text).PadRight(p.Short ? 0 : width));
            void Digits(int n, int width)
            {
                if (p.Suffix.StartsWith("SP")) { sb.Append(Cased(p.Suffix == "SP" ? InWords(n) : Ordinal(InWords(n)), p.Text)); return; }
                sb.Append(p.Short ? n.ToString(Inv) : n.ToString(Inv).PadLeft(width, '0'));
                if (p.Suffix == "TH") sb.Append(Cased(n % 100 is >= 11 and <= 13 ? "TH" : (n % 10) switch { 1 => "ST", 2 => "ND", 3 => "RD", _ => "TH" }, p.Text));
            }
        }
        return sb.ToString();
    }

    private static readonly string[] Small = ["Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen", "Sixteen", "Seventeen", "Eighteen", "Nineteen"];
    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    private static string InWords(int n)
    {
        if (n < 20) return Small[n];
        if (n < 100) return Tens[n / 10] + (n % 10 == 0 ? "" : "-" + Small[n % 10]);
        var (unit, name) = n < 1000 ? (100, " Hundred") : n < 1000000 ? (1000, " Thousand") : (1000000, " Million");
        return InWords(n / unit) + name + (n % unit == 0 ? "" : " " + InWords(n % unit));
    }

    private static string YearInWords(int year) => year % 1000 < 10 ? InWords(year) : InWords(year / 100) + (year % 100 == 0 ? " Hundred" : year % 100 < 10 ? " Oh-" + InWords(year % 100) : " " + InWords(year % 100));

    private static string Ordinal(string words)
    {
        var at = words.LastIndexOfAny([' ', '-']) + 1;
        var last = words[at..];
        return words[..at] + last switch
        {
            "One" => "First", "Two" => "Second", "Three" => "Third", "Five" => "Fifth", "Eight" => "Eighth", "Nine" => "Ninth", "Twelve" => "Twelfth",
            _ => last.EndsWith('y') ? last[..^1] + "ieth" : last + "th"
        };
    }

    /// <summary>Reads a date. <paramref name="now"/> gives the year and month if the format has none. A DATE knows neither fractions nor zones.</summary>
    /// <returns>The local time, and the offset if there was one.</returns>
    public static (long Ticks, int? Offset) Read(string text, string format, DateTime now, bool isDate)
    {
        int? year = null, month = null, day = null, dayOfYear = null, hour24 = null, hour12 = null, seconds = null, zoneHour = null, zoneMinute = null, zone = null;
        int minute = 0, second = 0;
        long fraction = 0;
        long? julian = null;
        bool? afternoon = null;
        var (before, skipped) = (false, false);
        var parts = Parts(format);
        text = text.TrimEnd();
        var i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        for (var k = 0; k < parts.Length; k++)
        {
            var p = parts[k];
            if (p.Field == null)
            {
                if (char.IsLetterOrDigit(p.Text.FirstOrDefault()))
                {
                    if (string.CompareOrdinal(text, i, p.Text, 0, p.Text.Length) != 0) throw i >= text.Length ? TooShort() : Wrong(1861, "literal does not match format string");
                    i += p.Text.Length;
                }
                // Another sign will do, and so will none
                else if (p.Text == " ") { while (i < text.Length && char.IsWhiteSpace(text[i])) i++; if (i < text.Length && IsMark(text[i]) && text[i] is not ('+' or '-')) i++; }
                else if (i < text.Length && IsMark(text[i])) i++;
                else if (p.Exact) throw Wrong(1861, "literal does not match format string");
                else skipped = true;
                continue;
            }
            if (Shown.Contains(p.Field)) throw Wrong(1820, "format code cannot appear in date input format");
            if (isDate && (p.Field.StartsWith("FF") || p.Field.StartsWith("TZ"))) throw Unknown();
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length)
            {
                // The time may be missing, but no part of the date
                if (p.Field is "HH24" or "HH" or "HH12" or "MI" or "SS" or "SSSSS" or "AM" or "PM" or "A.M." or "P.M." or "X" || p.Field.StartsWith("FF") || p.Field.StartsWith("TZ")) continue;
                throw TooShort();
            }
            switch (p.Field)
            {
                case "YYYY" or "SYYYY" or "RRRR" or "Y,YYY":
                {
                    if (p.Field == "Y,YYY" && text.IndexOf(',', i) is var comma && comma >= 0 && comma <= i + 1) text = text.Remove(comma, 1);
                    var from = i;
                    var n = Digits(4, 1841, "(full) year must be between -4713 and +9999, and not be 0");
                    year = p.Field == "RRRR" && i - from <= 2 ? Round(n) : n;
                    if (year == 0) throw Wrong(1841, "(full) year must be between -4713 and +9999, and not be 0");
                    break;
                }
                case "YYY": year = now.Year / 1000 * 1000 + Digits(3, 1841, "(full) year must be between -4713 and +9999, and not be 0"); break;
                case "YY" or "RR":
                {
                    var from = i;
                    var n = Digits(p.Exact || Next(k) ? 2 : 4, 1841, "(full) year must be between -4713 and +9999, and not be 0");
                    year = i - from > 2 ? n : p.Field == "RR" ? Round(n) : now.Year / 100 * 100 + n;
                    break;
                }
                case "Y": year = now.Year / 10 * 10 + Digits(1, 1841, "(full) year must be between -4713 and +9999, and not be 0"); break;
                case "MM" when char.IsAsciiDigit(text[i]): month = Range(Digits(2, 1843, "An invalid month was specified."), 1, 12, 1843, "An invalid month was specified."); break;
                case "MM" or "MON" or "MONTH":
                {
                    var at = Array.FindIndex(Months, m => string.Compare(text, i, m, 0, m.Length, StringComparison.OrdinalIgnoreCase) == 0);
                    if (at >= 0) i += Months[at].Length;
                    else if ((at = Array.FindIndex(Months, m => string.Compare(text, i, m, 0, 3, StringComparison.OrdinalIgnoreCase) == 0)) >= 0) i += 3;
                    else throw skipped ? Wrong(1861, "literal does not match format string") : Wrong(1843, "An invalid month was specified.");
                    month = at + 1;
                    break;
                }
                case "RM":
                {
                    var from = i;
                    while (i < text.Length && char.ToUpperInvariant(text[i]) is 'I' or 'V' or 'X') i++;
                    month = Array.IndexOf(Romans, text[from..i].ToUpperInvariant()) is >= 0 and var at ? at + 1 : throw Wrong(1843, "An invalid month was specified.");
                    break;
                }
                case "DAY" or "DY":
                {
                    var at = Array.FindIndex(Days, m => string.Compare(text, i, m, 0, m.Length, StringComparison.OrdinalIgnoreCase) == 0);
                    if (at >= 0) i += Days[at].Length;
                    else if (Array.Exists(Days, m => string.Compare(text, i, m, 0, 3, StringComparison.OrdinalIgnoreCase) == 0)) i += 3;
                    else throw Wrong(1846, "not a valid day of the week");
                    break;
                }
                case "DD": day = Range(Digits(2, 1847), 1, 31, 1847, "day of month must be between 1 and last day of month"); break;
                case "DDD": dayOfYear = Range(Digits(3, 1848), 1, 366, 1848, "day of year must be between 1 and 365 (366 for leap year)"); break;
                case "J": julian = Range(Digits(7, 1854), 1, 5373484, 1854, "julian date must be between 1 and 5373484"); break;
                case "HH24": hour24 = Range(Digits(2, 1850), 0, 23, 1850, "hour must be between 0 and 23"); break;
                case "HH" or "HH12": hour12 = Range(Digits(2, 1849), 1, 12, 1849, "hour must be between 1 and 12"); break;
                case "MI": minute = Range(Digits(2, 1851), 0, 59, 1851, "minutes must be between 0 and 59"); break;
                case "SS": second = Range(Digits(2, 1852), 0, 59, 1852, "seconds must be between 0 and 59"); break;
                case "SSSSS": seconds = Range(Digits(5, 1853), 0, 86399, 1853, "seconds in day must be between 0 and 86399"); break;
                case "AM" or "PM" or "A.M." or "P.M.":
                {
                    var word = p.Field.Length == 2 ? text[i..Math.Min(i + 2, text.Length)] : text[i..Math.Min(i + 4, text.Length)];
                    afternoon = word.Replace(".", "").ToUpperInvariant() switch { "AM" => false, "PM" => true, _ => throw Wrong(1855, "AM/A.M. or PM/P.M. required") };
                    i += word.Length;
                    break;
                }
                case "AD" or "BC" or "A.D." or "B.C.":
                {
                    var word = p.Field.Length == 2 ? text[i..Math.Min(i + 2, text.Length)] : text[i..Math.Min(i + 4, text.Length)];
                    before = word.Replace(".", "").ToUpperInvariant() switch { "AD" => false, "BC" => true, _ => throw Wrong(1856, "BC/B.C. or AD/A.D. required") };
                    i += word.Length;
                    break;
                }
                case "X": if (IsMark(text[i])) i++; break;
                case "TZR":
                {
                    var from = i;
                    while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                    var name = text[from..i];
                    zone = Convert.TryOffset(name, out var minutes) ? minutes : -1;
                    if (zone == -1 && !Convert.TryOffset(name, out _))
                        try { zone = (int)Binder.Zone(name).GetUtcOffset(Local()).TotalMinutes; }
                        catch (DnpDbException) { throw Wrong(1882, "timezone region not found"); }
                    break;
                }
                case "TZH":
                {
                    var minus = text[i] == '-';
                    if (text[i] is '+' or '-') i++;
                    var n = Range(Digits(2, 1874), 0, 15, 1874, "time zone hour must be between -15 and 15");
                    zoneHour = minus ? -n : n;
                    zone = minus ? -n * 60 : n * 60;
                    zoneMinute = minus ? -1 : 1;
                    break;
                }
                case "TZM":
                {
                    if (text[i] == ':') i++;
                    zone = (zone ?? 0) + (zoneMinute ?? 1) * Range(Digits(2, 1875), 0, 59, 1875, "time zone minute must be between -59 and 59");
                    break;
                }
                default:
                {
                    var from = i;
                    while (i < text.Length && char.IsAsciiDigit(text[i]) && i - from < 9) i++;
                    if (i == from) throw Wrong(1858, "A non-numeric character was found instead of a numeric character.");
                    fraction = long.Parse(text[from..i].PadRight(7, '0')[..7], Inv);
                    if (i - from > 7 && text[from + 7] >= '5') fraction++;
                    break;
                }
            }
        }
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        if (i < text.Length) throw Wrong(1830, "Date format picture ends before converting entire input string.");
        if (before) throw Err.Unsupported("A year before Christ");
        return (Local().Ticks + fraction, zone);

        DateTime Local()
        {
            DateTime date;
            if (julian is { } j) date = j >= 1721426 ? DateTime.MinValue.AddDays(j - 1721426) : throw Err.Unsupported("A year before Christ");
            else if (dayOfYear is { } n)
            {
                var y = year ?? now.Year;
                if (n > (DateTime.IsLeapYear(y) ? 366 : 365)) throw Wrong(1848, "day of year must be between 1 and 365 (366 for leap year)");
                date = new DateTime(y, 1, 1).AddDays(n - 1);
            }
            else
            {
                var (y, m, d) = (year ?? now.Year, month ?? now.Month, day ?? 1);
                if (d > DateTime.DaysInMonth(y, m)) throw Wrong(1839, "date not valid for month specified");
                date = new DateTime(y, m, d);
            }
            if (seconds is { } s) return date.AddSeconds(s);
            var hour = hour24 ?? (hour12 is { } h ? h % 12 + (afternoon == true ? 12 : 0) : 0);
            return date.AddSeconds(hour * 3600 + minute * 60 + second);
        }

        // Whether digits of the next field follow at once, so that a year cannot take more than two
        bool Next(int k) => k + 1 < parts.Length && parts[k + 1].Field != null;
        int Round(int n) => n >= 100 ? n : n < 50 ? now.Year % 100 < 50 ? now.Year / 100 * 100 + n : (now.Year / 100 + 1) * 100 + n : now.Year % 100 < 50 ? (now.Year / 100 - 1) * 100 + n : now.Year / 100 * 100 + n;
        static bool IsMark(char c) => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c);
        static DnpDbException TooShort() => Wrong(1840, "input value not long enough for date format");
        static DnpDbException Wrong(int number, string message) => Err.Make("22007", message).As(number);
        static int Range(int n, int low, int high, int number, string message) => n >= low && n <= high ? n : throw Wrong(number, message);
        int Digits(int most, int number, string? message = null)
        {
            var from = i;
            while (i < text.Length && i - from < most && char.IsAsciiDigit(text[i])) i++;
            if (i == from) throw message == null ? Wrong(1858, "A non-numeric character was found instead of a numeric character.") : Wrong(number, message);
            return int.Parse(text.AsSpan(from, i - from), Inv);
        }
    }
}
