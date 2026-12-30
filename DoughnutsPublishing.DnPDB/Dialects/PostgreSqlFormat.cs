using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>to_char, to_date, to_timestamp and to_number.</summary>
internal static class PostgreSqlFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Months = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
    private static readonly string[] Days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
    private static readonly string[] Romans = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    // The longer ones first
    private static readonly string[] Fields =
    [
        "SSSSS", "A.D.", "A.M.", "B.C.", "IDDD", "IYYY", "P.M.", "SSSS", "Y,YYY", "YYYY", "a.d.", "a.m.", "b.c.", "p.m.", "MONTH", "Month", "month", "HH24", "HH12", "DAY", "Day", "day", "DDD", "FF1", "FF2", "FF3", "FF4", "FF5", "FF6", "IYY", "MON", "Mon", "mon",
        "TZH", "TZM", "YYY", "AD", "AM", "BC", "CC", "DD", "DY", "Dy", "dy", "HH", "ID", "IW", "IY", "MI", "MM", "MS", "OF", "PM", "RM", "SS", "TZ", "US", "WW", "YY", "ad", "am", "bc", "pm", "rm", "tz", "D", "I", "J", "Q", "W", "Y"
    ];

    private readonly record struct Part(string? Field, string Text, bool Short, string Suffix);

    private static List<Part> Parts(string format)
    {
        var parts = new List<Part>();
        for (var i = 0; i < format.Length;)
        {
            if (format[i] == '"')
            {
                var sb = new StringBuilder();
                for (i++; i < format.Length && format[i] != '"'; i++) sb.Append(format[i] == '\\' && i + 1 < format.Length ? format[++i] : format[i]);
                i++;
                parts.Add(new Part(null, sb.ToString(), false, ""));
                continue;
            }
            if (format[i] == '\\' && i + 1 < format.Length && format[i + 1] == '"') { parts.Add(new Part(null, "\"", false, "")); i += 2; continue; }
            var at = i;
            var (brief, local) = (false, false);
            // One of these can stand before a field
            if (string.CompareOrdinal(format, at, "FM", 0, 2) == 0 || string.CompareOrdinal(format, at, "fm", 0, 2) == 0 || string.CompareOrdinal(format, at, "FX", 0, 2) == 0 || string.CompareOrdinal(format, at, "TM", 0, 2) == 0 || string.CompareOrdinal(format, at, "tm", 0, 2) == 0)
            {
                brief |= format[at] is 'F' or 'f' && format[at + 1] is 'M' or 'm' && format[at] is 'F' or 'f';
                local |= format[at] is 'T' or 't';
                at += 2;
            }
            var field = Array.Find(Fields, f => string.CompareOrdinal(format, at, f, 0, f.Length) == 0) ?? Array.Find(Fields, f => string.Compare(format, at, f, 0, f.Length, StringComparison.OrdinalIgnoreCase) == 0 && f.All(char.IsAsciiLetterUpper) && f is not ("AM" or "PM" or "AD" or "BC" or "DAY" or "DY" or "MON" or "MONTH" or "RM" or "TZ"));
            if (field == null)
            {
                var alone = at > i;
                i = at;
                // Quotes and the like after the prefix are looked at again
                if (i < format.Length && !(alone && format[i] is '"' or '\\')) parts.Add(new Part(null, format[i++].ToString(), false, ""));
                continue;
            }
            // Names in the language of the session are not padded
            brief |= local && field.ToUpperInvariant() is "MONTH" or "DAY";
            i = at + field.Length;
            var suffix = string.Compare(format, i, "TH", 0, 2, StringComparison.OrdinalIgnoreCase) == 0 ? format.Substring(i, 2) : "";
            i += suffix.Length;
            parts.Add(new Part(field, "", brief, suffix));
        }
        return parts;
    }

    // ---- Dates to text

    public static string Date(SqlValue v, string format, TimeZoneInfo zone)
    {
        var interval = v.Kind == Kind.Interval;
        var ticks = v.Kind switch { Kind.Date => v.Bits * TimeSpan.TicksPerDay, Kind.TimestampTz => PostgreSqlText.Local(v, zone), _ => v.Bits };
        var offset = v.Kind == Kind.TimestampTz ? new TimeSpan(ticks - v.Bits) : TimeSpan.Zero;
        var d = interval ? DateTime.MinValue : new DateTime(ticks);
        long year = interval ? v.IntervalMonths / 12 : d.Year, month = interval ? v.IntervalMonths % 12 : d.Month, day = interval ? v.IntervalDays : d.Day;
        long hour = interval ? ticks / TimeSpan.TicksPerHour : d.Hour, minute = ticks / TimeSpan.TicksPerMinute % 60, second = ticks / TimeSpan.TicksPerSecond % 60, micro = ticks / 10 % 1_000_000;
        var sb = new StringBuilder();
        foreach (var p in Parts(format))
        {
            if (p.Field == null) { sb.Append(p.Text); continue; }
            var text = Field(p);
            sb.Append(text);
            if (p.Suffix.Length > 0) sb.Append(Ordinal(text, p.Suffix));
        }
        return sb.ToString();

        string Number(long n, int width, bool brief) => brief ? n.ToString(Inv) : n < 0 ? "-" + (-n).ToString(Inv).PadLeft(width, '0') : n.ToString(Inv).PadLeft(width, '0');
        string Name(string name, string? field, int width, bool brief)
        {
            name = char.IsUpper(field![0]) ? char.IsUpper(field[1]) ? name.ToUpperInvariant() : name : name.ToLowerInvariant();
            return brief ? name : name.PadRight(width);
        }

        string Field(Part p)
        {
            var brief = p.Short;
            if (interval && p.Field is "MONTH" or "Month" or "month" or "MON" or "Mon" or "mon" or "DAY" or "Day" or "day" or "DY" or "Dy" or "dy" or "D" or "ID" or "TZ" or "tz" or "OF" && interval)
                throw Err.Make("22007", $"An interval has no {p.Field}.");
            switch (p.Field!)
            {
                case "HH" or "HH12": return Number(hour % 12 == 0 ? 12 : hour % 12, 2, brief);
                case "HH24": return Number(hour, 2, brief);
                case "MI": return Number(minute, 2, brief);
                case "SS": return Number(second, 2, brief);
                case "MS": return Number(micro / 1000, 3, brief);
                case "US": return Number(micro, 6, brief);
                case ['F', 'F', var n]: return micro.ToString("000000", Inv)[..(n - '0')];
                case "SSSS" or "SSSSS": return Number(ticks % TimeSpan.TicksPerDay / TimeSpan.TicksPerSecond, 1, true);
                case "AM" or "PM": return hour % 24 >= 12 ? "PM" : "AM";
                case "am" or "pm": return hour % 24 >= 12 ? "pm" : "am";
                case "A.M." or "P.M.": return hour % 24 >= 12 ? "P.M." : "A.M.";
                case "a.m." or "p.m.": return hour % 24 >= 12 ? "p.m." : "a.m.";
                case "AD" or "BC": return "AD";
                case "ad" or "bc": return "ad";
                case "A.D." or "B.C.": return "A.D.";
                case "a.d." or "b.c.": return "a.d.";
                case "Y,YYY": return $"{year / 1000},{year % 1000:000}";
                case "YYYY": return Number(year, 4, brief);
                case "YYY": return Number(year % 1000, 3, brief);
                case "YY": return Number(year % 100, 2, brief);
                case "Y": return Number(year % 10, 1, brief);
                case "IYYY": return Number(ISOWeek.GetYear(d), 4, brief);
                case "IYY": return Number(ISOWeek.GetYear(d) % 1000, 3, brief);
                case "IY": return Number(ISOWeek.GetYear(d) % 100, 2, brief);
                case "I": return Number(ISOWeek.GetYear(d) % 10, 1, brief);
                case "MONTH" or "Month" or "month": return Name(Months[month - 1], p.Field, 9, brief);
                case "MON" or "Mon" or "mon": return Name(Months[month - 1][..3], p.Field, 3, brief);
                case "MM": return Number(month, 2, brief);
                case "RM": return brief ? Romans[month - 1] : Romans[month - 1].PadRight(4);
                case "rm": return (brief ? Romans[month - 1] : Romans[month - 1].PadRight(4)).ToLowerInvariant();
                case "DAY" or "Day" or "day": return Name(Days[(int)d.DayOfWeek], p.Field, 9, brief);
                case "DY" or "Dy" or "dy": return Name(Days[(int)d.DayOfWeek][..3], p.Field, 3, brief);
                case "DDD": return Number(interval ? v.IntervalMonths * 30L + day : d.DayOfYear, 3, brief);
                case "IDDD": return Number((ISOWeek.GetWeekOfYear(d) - 1) * 7 + (d.DayOfWeek == 0 ? 7 : (int)d.DayOfWeek), 3, brief);
                case "DD": return Number(day, 2, brief);
                case "D": return Number((int)d.DayOfWeek + 1, 1, true);
                case "ID": return Number(d.DayOfWeek == 0 ? 7 : (int)d.DayOfWeek, 1, true);
                case "WW": return Number((d.DayOfYear - 1) / 7 + 1, 2, brief);
                case "W": return Number((d.Day - 1) / 7 + 1, 1, true);
                case "IW": return Number(ISOWeek.GetWeekOfYear(d), 2, brief);
                case "CC": return Number((year + 99) / 100, 2, brief);
                case "J": return Number(ticks / TimeSpan.TicksPerDay + 1721426, 1, true);
                case "Q": return month == 0 ? "" : Number((month - 1) / 3 + 1, 1, true);
                case "TZ": return v.Kind == Kind.TimestampTz ? Abbreviation() : "";
                case "tz": return v.Kind == Kind.TimestampTz ? Abbreviation().ToLowerInvariant() : "";
                case "TZH": return $"{(offset < TimeSpan.Zero ? "-" : "+")}{Math.Abs(offset.Hours):00}";
                case "TZM": return $"{Math.Abs(offset.Minutes):00}";
                default: return $"{(offset < TimeSpan.Zero ? "-" : "+")}{Math.Abs(offset.Hours):00}{(offset.Minutes == 0 ? "" : $":{Math.Abs(offset.Minutes):00}")}";
            }
        }

        // .NET knows no abbreviations, but these are the usual ones
        string Abbreviation()
        {
            if (offset == TimeSpan.Zero && zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime) return "UTC";
            var summer = zone.IsDaylightSavingTime(new DateTime(ticks));
            return (zone.Id, summer) switch
            {
                ("America/New_York", false) => "EST", ("America/New_York", true) => "EDT", ("America/Chicago", false) => "CST", ("America/Chicago", true) => "CDT", ("America/Denver", false) => "MST", ("America/Denver", true) => "MDT",
                ("America/Los_Angeles", false) => "PST", ("America/Los_Angeles", true) => "PDT", ("Europe/London", false) => "GMT", ("Europe/London", true) => "BST",
                ("Europe/Berlin" or "Europe/Paris" or "Europe/Madrid" or "Europe/Rome" or "Europe/Amsterdam" or "Europe/Vienna" or "Europe/Zurich", false) => "CET",
                ("Europe/Berlin" or "Europe/Paris" or "Europe/Madrid" or "Europe/Rome" or "Europe/Amsterdam" or "Europe/Vienna" or "Europe/Zurich", true) => "CEST", ("Asia/Tokyo", _) => "JST", ("Asia/Kolkata", _) => "IST",
                _ => $"{(offset < TimeSpan.Zero ? "-" : "+")}{Math.Abs(offset.Hours):00}{(offset.Minutes == 0 ? "" : Math.Abs(offset.Minutes).ToString("00", Inv))}"
            };
        }
    }

    private static string Ordinal(string number, string suffix)
    {
        var n = number.Length > 1 && number[^2] == '1' ? '0' : number[^1];
        var th = n switch { '1' => "st", '2' => "nd", '3' => "rd", _ => "th" };
        return suffix == "TH" ? th.ToUpperInvariant() : th;
    }

    // ---- Text to dates

    /// <summary>The time in ticks, and the offset if the text has one.</summary>
    public static (long Ticks, TimeSpan? Offset) Read(string s, string format)
    {
        int? year = null, month = null, day = null, hour = null, minute = null, second = null, dayOfYear = null, week = null, weekday = null, isoYear = null, century = null;
        long fraction = 0;
        int zoneHour = 0, zoneMinute = 0, sign = 1;
        bool? afternoon = null;
        bool twelve = false, zoned = false, before = false;
        long? julian = null, seconds = null;
        var i = 0;
        var parts = Parts(format);
        for (var k = 0; k < parts.Count; k++)
        {
            var p = parts[k];
            if (p.Field == null)
            {
                foreach (var c in p.Text)
                {
                    if (char.IsWhiteSpace(c) || !char.IsLetterOrDigit(c))
                    {
                        // Any separator stands for any other, and blanks can be missing
                        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                        if (!char.IsWhiteSpace(c) && i < s.Length && !char.IsLetterOrDigit(s[i]) && !(s[i] is '+' or '-' && k + 1 < parts.Count && parts[k + 1].Field is "TZH")) i++;
                    }
                    else if (i < s.Length) i++;
                }
                continue;
            }
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length) break;
            // Digits end at the field's width only when another field follows directly
            var tight = k + 1 < parts.Count && parts[k + 1].Field != null;
            switch (p.Field)
            {
                case "YYYY": year = Whole(tight ? 4 : 9); break;
                case "Y,YYY": { var a = Whole(3); if (i < s.Length && s[i] == ',') i++; year = a * 1000 + Whole(3); break; }
                case "YYY" or "YY" or "Y":
                {
                    var from = i;
                    var n = Whole(tight ? p.Field.Length : 4);
                    year = i - from >= 4 ? n : i - from == 3 ? n < 520 ? n + 2000 : n + 1000 : n < 70 ? n + 2000 : n + 1900;
                    break;
                }
                case "IYYY": isoYear = Whole(4); break;
                case "MM": month = Within(Whole(2), 1, 12); break;
                case "MONTH" or "Month" or "month": month = Name(Months, true); break;
                case "MON" or "Mon" or "mon": month = Name(Months, false); break;
                case "RM" or "rm":
                    var roman = Enumerable.Range(0, 12).OrderByDescending(n => Romans[n].Length).FirstOrDefault(n => string.Compare(s, i, Romans[n], 0, Romans[n].Length, StringComparison.OrdinalIgnoreCase) == 0, -1);
                    if (roman < 0) throw Wrong(p.Field);
                    i += Romans[roman].Length;
                    month = roman + 1;
                    break;
                case "DD": day = Within(Whole(2), 1, 31); break;
                case "DDD": dayOfYear = Within(Whole(3), 1, 366); break;
                case "DAY" or "Day" or "day": Name(Days, true); break;
                case "DY" or "Dy" or "dy": Name(Days, false); break;
                case "D": Whole(1); break;
                case "ID": weekday = Within(Whole(1), 1, 7); break;
                case "IW" or "WW": week = Within(Whole(2), 1, 53); break;
                case "CC": century = Whole(2); break;
                case "J": julian = Whole(9); break;
                case "HH24": hour = Within(Whole(2), 0, 24); break;
                case "HH" or "HH12": hour = Within(Whole(2), 1, 12); twelve = true; break;
                case "MI": minute = Within(Whole(2), 0, 59); break;
                case "SS": second = Within(Whole(2), 0, 59); break;
                case "SSSS" or "SSSSS": seconds = Within(Whole(5), 0, 86400); break;
                case "MS": fraction = Digits(3) * TimeSpan.TicksPerMillisecond; break;
                case "US": fraction = Digits(6) * 10; break;
                case ['F', 'F', var n]: { var d = n - '0'; fraction = Digits(d) * (long)Math.Pow(10, 7 - d); break; }
                case "AM" or "PM" or "am" or "pm" or "A.M." or "P.M." or "a.m." or "p.m.":
                    afternoon = char.ToUpperInvariant(s[i]) switch { 'A' => false, 'P' => true, _ => throw Wrong(p.Field) };
                    i += p.Field.Length;
                    break;
                case "AD" or "BC" or "ad" or "bc" or "A.D." or "B.C." or "a.d." or "b.c.": before = char.ToUpperInvariant(s[i]) == 'B'; i += p.Field.Length; break;
                case "TZH":
                    zoned = true;
                    if (s[i] is '+' or '-') sign = s[i++] == '-' ? -1 : 1;
                    zoneHour = Whole(2);
                    break;
                case "TZM": zoned = true; zoneMinute = Whole(2); break;
                case "TZ" or "tz" or "OF":
                {
                    var from = i;
                    while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
                    var zone = PostgreSqlDates.Zone(s[from..i]) ?? throw Wrong(p.Field);
                    zoned = true;
                    (zoneHour, zoneMinute, sign) = (Math.Abs(zone.BaseUtcOffset.Hours), Math.Abs(zone.BaseUtcOffset.Minutes), zone.BaseUtcOffset < TimeSpan.Zero ? -1 : 1);
                    break;
                }
                case "Q": Whole(1); break;
                default: throw Err.Unsupported($"{p.Field} in the format of a date");
            }
            if (p.Suffix.Length > 0) i = Math.Min(s.Length, i + 2);
        }
        if (before) throw Err.Make("22008", "A year before Christ is out of range.");
        if (century is { } cc) year = year is { } y ? y % 100 + (cc - 1) * 100 : (cc - 1) * 100 + 1;
        if (twelve && hour != null) hour = afternoon == true ? hour % 12 + 12 : hour % 12;
        else if (afternoon == true && hour < 12) hour += 12;
        DateTime date;
        try
        {
            if (julian is { } j) date = new DateTime((j - 1721426) * TimeSpan.TicksPerDay);
            else if (isoYear is { } iso) date = ISOWeek.ToDateTime(iso, week ?? 1, (weekday ?? 1) == 7 ? DayOfWeek.Sunday : (DayOfWeek)(weekday ?? 1));
            else
            {
                date = new DateTime(year ?? 1, month ?? 1, day ?? 1);
                if (dayOfYear is { } n) date = new DateTime(year ?? 1, 1, 1).AddDays(n - 1);
                else if (week is { } w && month == null) date = new DateTime(year ?? 1, 1, 1).AddDays((w - 1) * 7);
            }
        }
        catch (ArgumentException) { throw Err.Make("22008", $"'{s}' is not a date: out of range."); }
        var ticks = date.Ticks + (seconds ?? (hour ?? 0) * 3600L + (minute ?? 0) * 60 + (second ?? 0)) * TimeSpan.TicksPerSecond + fraction;
        return (ticks, zoned ? sign * new TimeSpan(zoneHour, zoneMinute, 0) : null);

        DnpDbException Wrong(string field) => Err.Make("22007", $"'{s}' does not fit the format at \"{field}\".");
        int Within(int n, int low, int high) => n >= low && n <= high ? n : throw Err.Make("22008", $"{n} is out of range in '{s}'.");
        int Whole(int max)
        {
            var from = i;
            if (i < s.Length && s[i] is '+' or '-' && max > 3) i++;
            while (i < s.Length && i - from < max && char.IsAsciiDigit(s[i])) i++;
            return i > from && int.TryParse(s.AsSpan(from, i - from), NumberStyles.AllowLeadingSign, Inv, out var n) ? n : throw Err.Make("22007", $"'{s}' does not fit the format: a number is missing at position {from + 1}.");
        }
        // As a fraction: .5 is 500 milliseconds
        long Digits(int width)
        {
            var from = i;
            while (i < s.Length && i - from < width && char.IsAsciiDigit(s[i])) i++;
            return i > from ? long.Parse(s.AsSpan(from, i - from), Inv) * (long)Math.Pow(10, width - (i - from)) : throw Err.Make("22007", $"'{s}' does not fit the format: a number is missing at position {from + 1}.");
        }
        int Name(string[] names, bool whole)
        {
            for (var n = 0; n < names.Length; n++)
            {
                var name = whole ? names[n] : names[n][..3];
                if (string.Compare(s, i, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                i += name.Length;
                return n + 1;
            }
            throw Err.Make("22007", $"'{s}' has no name of a {(names.Length == 12 ? "month" : "day")} at position {i + 1}.");
        }
    }

    // ---- Numbers

    private sealed class NumberFormat
    {
        public int Before, After, Shift = -1, FirstZero = int.MaxValue;
        public bool Short, Sign, Minus, Plus, Always, Angles, Roman, Scientific, SignFirst, HasPoint, HasDigits;
        public readonly List<(char Kind, string Text)> Items = [];

        public NumberFormat(string f)
        {
            for (var i = 0; i < f.Length;)
            {
                if (At("FM")) { Short = true; i += 2; continue; }
                if (At("EEEE")) { Scientific = true; Add('E', 4); continue; }
                if (At("MI")) { Minus = true; Add('M', 2); continue; }
                if (At("PL")) { Plus = true; Add('P', 2); continue; }
                if (At("SG")) { Always = true; Add('G', 2); continue; }
                if (At("PR")) { Angles = true; Add('R', 2); continue; }
                if (At("RN")) { Roman = true; Add('N', 2); continue; }
                if (At("TH")) { Add('T', 2); continue; }
                switch (f[i])
                {
                    case '"':
                        var end = f.IndexOf('"', i + 1);
                        if (end < 0) end = f.Length;
                        Items.Add(('"', f[(i + 1)..end]));
                        i = end + 1;
                        break;
                    case '9' or '0':
                        HasDigits = true;
                        if (f[i] == '0' && !HasPoint && Shift < 0) FirstZero = Math.Min(FirstZero, Before);
                        if (Shift >= 0) Shift++;
                        if (HasPoint) After++; else Before++;
                        Add(HasPoint ? f[i] == '0' ? 'z' : 'a' : '9', 1);
                        break;
                    case '.' or 'D' or 'd': if (HasPoint) throw Err.Make("42601", "A format has only one decimal point."); HasPoint = true; Add('.', 1); break;
                    case ',' or 'G' or 'g': Add(',', 1); break;
                    case 'S' or 's': Sign = true; if (!HasDigits) SignFirst = true; Add('S', 1); break;
                    case 'L' or 'l': Add('L', 1); break;
                    case 'V' or 'v': Shift = 0; i++; break;
                    default: Items.Add(('"', f[i].ToString())); i++; break;
                }

                bool At(string s) => string.Compare(f, i, s, 0, s.Length, StringComparison.OrdinalIgnoreCase) == 0;
                void Add(char kind, int n) { Items.Add((kind, f.Substring(i, n))); i += n; }
            }
        }
    }

    public static string Number(in SqlValue v, string format)
    {
        var f = new NumberFormat(format);
        var isFloat = v.Kind == Kind.Double;
        if (isFloat && !double.IsFinite(v.AsDouble)) return double.IsNaN(v.AsDouble) ? "NaN" : v.AsDouble > 0 ? "Infinity" : "-Infinity";
        if (f.Roman) return Roman(v.AsDecimal, f.Short, f.Items.Exists(i => i is { Kind: 'N', Text: "rn" }));
        if (f.Scientific)
        {
            var e = v.AsDouble.ToString("0." + new string('0', f.After) + "e+00", Inv);
            if (f.After == 0) e = e.Replace(".", "");
            return v.AsDouble < 0 || f.Short ? e : " " + e;
        }
        decimal number;
        try { number = v.AsDecimal; if (f.Shift > 0) number *= Convert.Power10(f.Shift); }
        catch (OverflowException) { return new string('#', f.Before + 1); }
        number = Convert.Rescale(decimal.Round(number, Math.Min(f.After, 28), MidpointRounding.AwayFromZero), Math.Min(f.After, 28));
        var negative = number < 0;
        var text = Math.Abs(number).ToString(Inv).Split('.');
        string whole = text[0], fraction = text.Length > 1 ? text[1] : "";
        var full = whole.Length > f.Before;
        if (whole == "0" && (f.After > 0 || f.HasPoint) && f.Before > 0) whole = "";
        if (f.Before == 0) { whole = ""; full = text[0] != "0"; }
        var start = Math.Min(f.Before - whole.Length, f.FirstZero);
        // The places of the fraction that are shown without a need
        var last = fraction.Length;
        if (f.Short)
        {
            last = fraction.TrimEnd('0').Length;
            var zero = f.Items.Where(i => i.Kind is 'a' or 'z').Select((i, n) => i.Kind == 'z' ? n + 1 : 0).DefaultIfEmpty(0).Max();
            last = Math.Max(last, zero);
        }
        // 0 without any other digit
        var bare = f.Short && whole.Length == 0 && last == 0 && f.FirstZero == int.MaxValue && f.Before > 0;
        if (bare) (whole, start) = ("0", f.Before - 1);
        var sb = new StringBuilder();
        var placed = f.Minus || f.Always || f.Sign && !f.SignFirst;
        int at = 0, after = 0;
        var done = false;
        foreach (var (kind, what) in f.Items)
        {
            switch (kind)
            {
                case '9':
                    if (at >= start || full) { Signed(); sb.Append(full ? '#' : at >= f.Before - whole.Length ? whole[at - (f.Before - whole.Length)] : '0'); }
                    else if (!f.Short) sb.Append(' ');
                    at++;
                    break;
                case ',':
                    if (at > start || full) sb.Append(full ? '#' : ',');
                    else if (!f.Short) sb.Append(' ');
                    break;
                case '.': Signed(); sb.Append('.'); break;
                case 'a' or 'z':
                    if (after < last || full) sb.Append(full ? '#' : fraction[after]);
                    after++;
                    break;
                case 'S': if (!f.SignFirst) sb.Append(negative ? '-' : '+'); break;
                case 'M': sb.Append(negative ? "-" : f.Short ? "" : " "); break;
                case 'P': sb.Append(!negative ? "+" : f.Short ? "" : " "); break;
                case 'G': sb.Append(negative ? '-' : '+'); break;
                case 'L': sb.Append('$'); break;
                case 'T': if (!negative && fraction.Length == 0) sb.Append(Ordinal(text[0], what)); break;
                case '"': sb.Append(what); break;
            }
        }
        if (f.Angles) sb.Append(negative ? ">" : f.Short ? "" : " ");
        return sb.ToString();

        // The sign stands before the first digit, and has a place of its own at the front
        void Signed()
        {
            if (done) return;
            done = true;
            if (f.Angles) { sb.Append(negative ? "<" : f.Short ? "" : " "); return; }
            if (f.SignFirst) { sb.Append(negative ? '-' : '+'); return; }
            if (placed) return;
            sb.Append(negative ? "-" : f.Short ? "" : " ");
        }
    }

    private static string Roman(decimal d, bool brief, bool lower)
    {
        var n = (long)decimal.Round(d, MidpointRounding.AwayFromZero);
        var sb = new StringBuilder();
        if (n is < 1 or > 3999) sb.Append('#', 15);
        else
            foreach (var (value, text) in new[] { (1000, "M"), (900, "CM"), (500, "D"), (400, "CD"), (100, "C"), (90, "XC"), (50, "L"), (40, "XL"), (10, "X"), (9, "IX"), (5, "V"), (4, "IV"), (1, "I") })
                for (; n >= value; n -= value) sb.Append(text);
        var s = lower ? sb.ToString().ToLowerInvariant() : sb.ToString();
        return brief ? s : s.PadLeft(15);
    }

    public static SqlValue ToNumber(string s, string format)
    {
        var f = new NumberFormat(format);
        var sb = new StringBuilder();
        var negative = false;
        var i = 0;
        foreach (var (kind, what) in f.Items)
        {
            while (i < s.Length && s[i] == ' ') i++;
            if (i >= s.Length) break;
            if (s[i] is '-' or '<' && kind is '9' or 'S' or 'M' or 'G' or '.' && s[i] is '-' or '<') { negative = true; i++; if (kind is 'S' or 'M' or 'G') continue; }
            else if (s[i] == '+') { i++; if (kind is 'S' or 'P' or 'G') continue; }
            if (i >= s.Length) break;
            switch (kind)
            {
                case '9' or 'a' or 'z': if (char.IsAsciiDigit(s[i])) sb.Append(s[i++]); break;
                case ',': if (s[i] == ',') i++; break;
                case '.': if (s[i] == '.') { sb.Append('.'); i++; } break;
                case 'L': if (s[i] == '$') i++; break;
                case '"': i += what.Length; break;
                case 'T': i += 2; break;
            }
        }
        if (i < s.Length && s[i] == '-') negative = true;
        if (!decimal.TryParse(sb.ToString(), NumberStyles.AllowDecimalPoint, Inv, out var d)) throw Err.Make("22P02", $"'{s}' is not a number of the format '{format}'.");
        if (f.Shift > 0) d /= Convert.Power10(f.Shift);
        return SqlValue.Dec(negative ? -d : d);
    }
}
