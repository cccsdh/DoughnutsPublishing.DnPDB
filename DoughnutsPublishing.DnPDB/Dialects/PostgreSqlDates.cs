using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Dates, times and intervals as PostgreSQL reads them and calculates with them.</summary>
internal static class PostgreSqlDates
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const long Day = TimeSpan.TicksPerDay, Hour = TimeSpan.TicksPerHour, Minute = TimeSpan.TicksPerMinute, Second = TimeSpan.TicksPerSecond;

    private static readonly long[] Units = [Second, Second / 10, Second / 100, Second / 1000, Second / 10_000, Second / 100_000, 10];

    /// <summary>Rounds to a number of decimals of a second, of which there are at most six.</summary>
    public static long Round(long ticks, int scale)
    {
        var unit = Units[Math.Min(scale, 6)];
        var rest = ticks % unit;
        if (rest == 0) return ticks;
        return ticks - rest + (Math.Abs(rest) * 2 >= unit ? Math.Sign(rest) * unit : 0);
    }

    private static DnpDbException Bad(string s, SqlType to) => Err.Make("22007", $"'{s}' is not a valid {PostgreSqlText.NameOf(to, true)}.");
    private static DnpDbException Range(string s) => Err.Make("22008", $"'{s}' has a field that is out of range.");

    // ---- Reading dates and times

    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    private static readonly string[] Weekdays = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];
    private static readonly Dictionary<string, int> Zones = new() { ["z"] = 0, ["utc"] = 0, ["gmt"] = 0, ["est"] = -300, ["edt"] = -240, ["cst"] = -360, ["cdt"] = -300, ["mst"] = -420, ["mdt"] = -360, ["pst"] = -480, ["pdt"] = -420, ["cet"] = 60, ["cest"] = 120, ["bst"] = 60, ["wet"] = 0, ["eet"] = 120 };

    public static SqlValue Read(string s, SqlType to, TimeZoneInfo? zone)
    {
        int? year = null, month = null, day = null, offset = null;
        long? time = null;
        TimeZoneInfo? named = null;
        bool pm = false, am = false;
        long? special = null;
        var numbers = new List<int>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
            if (char.IsAsciiDigit(c))
            {
                var start = i;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] is ':' or '.' or '-' or '/' || char.IsAsciiLetter(s[i]) && s[i] is not ('T' or 't') && i > start && s[i - 1] == '-' || char.IsAsciiLetter(s[i]) && char.IsAsciiLetter(s[i - 1]) && s.AsSpan(start, i - start).Contains('-')))
                {
                    // What follows a time is an offset: 10:00-05
                    if (s[i] == '-' && (s.AsSpan(start, i - start).Contains(':') || time != null)) break;
                    i++;
                }
                var part = s[start..i];
                if (part.Contains(':')) { time = Clock(part, s, to); continue; }
                if (part.Contains('-') || part.Contains('/') || part.Count(x => x == '.') == 2) { Date(part); continue; }
                if (part.Length == 8 && year == null) { Set(part[..4], part[4..6], part[6..]); continue; }
                // 20240102T030405
                if (part.Length >= 6 && year != null && time == null) { time = Clock($"{part[..2]}:{part[2..4]}:{part[4..]}", s, to); continue; }
                if (!int.TryParse(part, NumberStyles.None, Inv, out var n)) throw Bad(s, to);
                numbers.Add(n);
                continue;
            }
            if (c is '+' or '-' && time != null && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))
            {
                var start = i++;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == ':')) i++;
                offset = Offset(s[start..i]) ?? throw Err.Make("22009", $"The time zone of '{s}' is out of range.");
                continue;
            }
            if (char.IsAsciiLetter(c))
            {
                var start = i;
                while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] is '/' or '_')) i++;
                var word = s[start..i];
                var low = word.ToLowerInvariant();
                if (low == "t" && i < s.Length && char.IsAsciiDigit(s[i])) continue;
                if (low.Length > 1 && low[0] == 't' && char.IsAsciiDigit(low[1])) { i = start + 1; continue; }
                switch (low)
                {
                    case "am": am = true; continue;
                    case "pm": pm = true; continue;
                    case "ad": continue;
                    case "bc" or "infinity": throw Err.Make("0A000", $"'{s}': dates before the year 1 and infinity are not supported.");
                    case "epoch": special = DateTime.UnixEpoch.Ticks; offset = 0; continue;
                    case "now": special = DateTime.UtcNow.Ticks; offset = 0; continue;
                    case "today" or "yesterday" or "tomorrow":
                        special = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone ?? TimeZoneInfo.Utc).Date.Ticks + (low == "today" ? 0 : low == "tomorrow" ? Day : -Day);
                        continue;
                    case "allballs": time = 0; offset = 0; continue;
                }
                if (low.Length >= 3 && Array.FindIndex(Months, m => low.StartsWith(m)) is >= 0 and var at && month == null && IsMonth(low, at)) { month = at + 1; continue; }
                if (low.Length >= 3 && Array.Exists(Weekdays, w => low.StartsWith(w))) continue;
                if (Zones.TryGetValue(low, out var known)) { offset = known; continue; }
                if (TimeZoneInfo.TryFindSystemTimeZoneById(word, out named)) continue;
                throw low.Contains('/') ? Err.Make("22023", $"There is no time zone '{word}'.") : Bad(s, to);
            }
            throw Bad(s, to);
        }
        if (special is { } known2 && time == null)
        {
            // A moment in UTC, or a day here
            var local = offset == 0 ? known2 + (to.Code == SqlTypeCode.TimestampTz || s.Trim().Equals("epoch", StringComparison.OrdinalIgnoreCase) ? 0 : (zone ?? TimeZoneInfo.Utc).GetUtcOffset(new DateTime(known2, DateTimeKind.Utc)).Ticks) : known2;
            return to.Code switch
            {
                SqlTypeCode.Date => SqlValue.Date(DateOnly.FromDateTime(new DateTime(local))),
                SqlTypeCode.Time => SqlValue.Time(Round(local % Day, 6)),
                SqlTypeCode.Timestamp => SqlValue.Timestamp(Round(local, 6)),
                _ => offset == 0 ? SqlValue.TimestampTz(Round(local, 6), 0) : PostgreSqlText.FromLocal(local, zone)
            };
        }
        if (special is { } dayOnly) { var d = new DateTime(dayOnly); (year, month, day) = (d.Year, d.Month, d.Day); }
        // Jan 2 2024, 2 Jan 2024
        foreach (var n in numbers)
        {
            if (year == null && n > 31) year = n;
            else if (day == null && month != null) day = n;
            else if (year == null && month != null) year = n < 70 ? 2000 + n : n < 100 ? 1900 + n : n;
            else throw Bad(s, to);
        }
        if (am || pm)
        {
            if (time is not { } t || t / Hour is 0 or > 12) throw time == null ? Bad(s, to) : Range(s);
            if (pm && t < 12 * Hour) time = t + 12 * Hour;
            if (am && t >= 12 * Hour) time = t - 12 * Hour;
        }
        if (to.Code == SqlTypeCode.Time) return time is { } clock ? clock == Day ? SqlValue.Time(Day - 1) : SqlValue.Time(clock) : throw Bad(s, to);
        if (year == null || month == null || day == null) throw Bad(s, to);
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year.Value, month.Value)) throw Range(s);
        var date = new DateTime(year.Value, month.Value, day.Value).Ticks;
        if (to.Code == SqlTypeCode.Date) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(date)));
        var ticks = date + (time ?? 0);
        if (to.Code == SqlTypeCode.Timestamp) return SqlValue.Timestamp(ticks);
        return offset is { } o ? SqlValue.TimestampTz(ticks - o * Minute, 0) : PostgreSqlText.FromLocal(ticks, named ?? zone);

        static bool IsMonth(string word, int at) => word.Length == 3 || word == "sept" || CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[at].StartsWith(word, StringComparison.OrdinalIgnoreCase);

        void Date(string part)
        {
            var p = part.Split('-', '/', '.');
            if (p.Length != 3) throw Bad(s, to);
            if (char.IsAsciiLetter(p[1].FirstOrDefault()))
            {
                var m = Array.FindIndex(Months, x => p[1].StartsWith(x, StringComparison.OrdinalIgnoreCase));
                if (m < 0) throw Bad(s, to);
                p[1] = (m + 1).ToString(Inv);
                if (p[0].Length <= 2) (p[0], p[2]) = (p[2], p[0]);
            }
            // Month first, unless the year is
            else if (p[0].Length <= 2) p = [p[2], p[0], p[1]];
            if (p[0].Length == 2) p[0] = (int.TryParse(p[0], out var y) && y < 70 ? "20" : "19") + p[0];
            Set(p[0], p[1], p[2]);
        }

        void Set(string y, string m, string d)
        {
            if (!int.TryParse(y, NumberStyles.None, Inv, out var a) || !int.TryParse(m, NumberStyles.None, Inv, out var b) || !int.TryParse(d, NumberStyles.None, Inv, out var c)) throw Bad(s, to);
            (year, month, day) = (a, b, c);
        }
    }

    private static long Clock(string part, string whole, SqlType to)
    {
        var p = part.Split(':');
        if (p.Length is < 2 or > 3 || !int.TryParse(p[0], NumberStyles.None, Inv, out var h) || !int.TryParse(p[1], NumberStyles.None, Inv, out var m)) throw Bad(whole, to);
        decimal seconds = 0;
        if (p.Length == 3 && !decimal.TryParse(p[2], NumberStyles.AllowDecimalPoint, Inv, out seconds)) throw Bad(whole, to);
        if (h > 24 || m > 59 || seconds > 60 || h == 24 && (m > 0 || seconds > 0)) throw Range(whole);
        return Round(h * Hour + m * Minute + (long)(seconds * Second), 6);
    }

    private static int? Offset(string s)
    {
        var digits = s[1..];
        int h, m = 0;
        if (digits.Split(':') is { Length: > 1 } parts) { if (!int.TryParse(parts[0], out h) || !int.TryParse(parts[1], out m)) return null; }
        else if (digits.Length > 2) { h = int.Parse(digits[..^2], Inv); m = int.Parse(digits[^2..], Inv); }
        else h = int.Parse(digits, Inv);
        if (h > 15 || m > 59) return null;
        return (h * 60 + m) * (s[0] == '-' ? -1 : 1);
    }

    /// <summary>A time zone by name or offset; null when there is none.</summary>
    public static TimeZoneInfo? Zone(string name)
    {
        name = name.Trim();
        if (name.Length > 1 && name[0] is '+' or '-' && name.Skip(1).All(c => char.IsAsciiDigit(c) || c == ':') && Offset(name) is { } given) return Fixed(given);
        // In names such as UTC+3, positive is west of Greenwich
        if (Zones.TryGetValue(name.ToLowerInvariant(), out var known)) return known == 0 ? TimeZoneInfo.Utc : Fixed(known);
        return TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone : null;
    }

    public static TimeZoneInfo Fixed(int minutes) => TimeZoneInfo.CreateCustomTimeZone(Convert.Offset(minutes), TimeSpan.FromMinutes(minutes), null, null);

    // ---- Reading intervals

    /// <summary>The fields of a type such as INTERVAL DAY TO MINUTE, which are kept in its length.</summary>
    public static SqlType IntervalOf(IntervalField from, IntervalField to, int scale) => new(SqlTypeCode.Interval, (int)from * 8 + (int)to, Math.Min(scale, 6));

    public static SqlValue? ReadInterval(string text, SqlType type)
    {
        var s = text.Trim();
        if (s.Length == 0) return null;
        // What a number without a unit counts in
        var unit = type.Length < 0 ? "second" : ((IntervalField)(type.Length % 8)).ToString().ToLowerInvariant();
        decimal months = 0, days = 0, ticks = 0;
        if (s[0] == 'P' && s.Length > 1) return Iso(s[1..]);
        if (s[0] == '@') s = s[1..].TrimStart();
        var i = 0;
        var any = false;
        while (i < s.Length)
        {
            if (char.IsWhiteSpace(s[i]) || s[i] == ',') { i++; continue; }
            var sign = 1;
            if (s[i] is '+' or '-') { sign = s[i] == '-' ? -1 : 1; i++; while (i < s.Length && s[i] == ' ') i++; }
            if (i >= s.Length) return null;
            if (!char.IsAsciiDigit(s[i]) && s[i] != '.')
            {
                if (any && s[i..].Trim().Equals("ago", StringComparison.OrdinalIgnoreCase)) { (months, days, ticks) = (-months, -days, -ticks); break; }
                return null;
            }
            var start = i;
            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] is '.' or ':' || s[i] == '-' && i > start && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))) i++;
            var part = s[start..i];
            any = true;
            if (part.Contains(':'))
            {
                var p = part.Split(':');
                decimal x = 0, y = 0, z = 0;
                if (p.Length > 3 || !decimal.TryParse(p[0], NumberStyles.None, Inv, out x) || !decimal.TryParse(p[1], NumberStyles.AllowDecimalPoint, Inv, out y) || p.Length == 3 && !decimal.TryParse(p[2], NumberStyles.AllowDecimalPoint, Inv, out z)) return null;
                if (y >= 60 || z > 60) throw Err.Make("22008", $"'{text}' has a field that is out of range.");
                // 04:05 is hours and minutes, unless the type ends with minutes and seconds
                ticks += sign * (p.Length == 2 && type.Length == (int)IntervalField.Minute * 8 + (int)IntervalField.Second ? x * Minute + y * Second : x * Hour + y * Minute + z * Second);
                continue;
            }
            if (part.Contains('-'))
            {
                var p = part.Split('-');
                if (p.Length != 2 || !int.TryParse(p[0], out var y) || !int.TryParse(p[1], out var m)) return null;
                months += sign * (y * 12 + m);
                continue;
            }
            if (!decimal.TryParse(part, NumberStyles.AllowDecimalPoint, Inv, out var n)) return null;
            var at = i;
            while (i < s.Length && s[i] == ' ') i++;
            var from = i;
            while (i < s.Length && char.IsAsciiLetter(s[i])) i++;
            var name = s[from..i].ToLowerInvariant();
            if (name is "" or "ago")
            {
                i = at;
                // A number before a time is days
                var next = s[i..].TrimStart();
                name = next.Length > 0 && (char.IsAsciiDigit(next[0]) || next[0] is '-' or '+') && next.Contains(':') ? "day" : unit;
            }
            if (!Add(name, sign * n)) return null;
        }
        return any ? Make() : null;

        bool Add(string name, decimal n)
        {
            switch (name)
            {
                case "millennium" or "millennia" or "mil" or "mils": months += n * 12000; return true;
                case "century" or "centuries" or "c" or "cent": months += n * 1200; return true;
                case "decade" or "decades" or "dec" or "decs": months += n * 120; return true;
                // What is left of a year is whole months
                case "year" or "years" or "y" or "yr" or "yrs": months += decimal.Round(n * 12, MidpointRounding.ToEven); return true;
                case "month" or "months" or "mon" or "mons": months += n; return true;
                case "week" or "weeks" or "w": days += n * 7; return true;
                case "day" or "days" or "d": days += n; return true;
                case "hour" or "hours" or "h" or "hr" or "hrs": ticks += n * Hour; return true;
                case "minute" or "minutes" or "m" or "min" or "mins": ticks += n * Minute; return true;
                case "second" or "seconds" or "s" or "sec" or "secs": ticks += n * Second; return true;
                case "millisecond" or "milliseconds" or "ms" or "msec" or "msecs": ticks += n * Second / 1000; return true;
                case "microsecond" or "microseconds" or "us" or "usec" or "usecs": ticks += n * 10; return true;
                default: return false;
            }
        }

        SqlValue Make()
        {
            var wholeMonths = decimal.Truncate(months);
            days += (months - wholeMonths) * 30;
            var wholeDays = decimal.Truncate(days);
            ticks += (days - wholeDays) * Day;
            return OfParts(wholeMonths, wholeDays, ticks);
        }

        SqlValue? Iso(string p)
        {
            var time = false;
            for (var k = 0; k < p.Length;)
            {
                if (p[k] == 'T') { time = true; k++; continue; }
                var start = k;
                while (k < p.Length && (char.IsAsciiDigit(p[k]) || p[k] is '.' or '-' or '+')) k++;
                if (k == start || k >= p.Length || !decimal.TryParse(p[start..k], NumberStyles.Float, Inv, out var n)) return null;
                if (!Add(p[k++] switch { 'Y' => "year", 'M' => time ? "minute" : "month", 'W' => "week", 'D' => "day", 'H' => "hour", 'S' => "second", _ => "" }, n)) return null;
            }
            return Make();
        }
    }

    private static SqlValue OfParts(decimal months, decimal days, decimal ticks)
    {
        try { return SqlValue.Interval(checked((int)months), checked((int)days), Round(checked((long)decimal.Round(ticks, MidpointRounding.ToEven)), 6)); }
        catch (OverflowException) { throw Err.Make("22008", "The interval is out of range."); }
    }

    /// <summary>Leaves out the fields that the type does not have.</summary>
    public static SqlValue Fit(in SqlValue v, SqlType to)
    {
        if (to.Length < 0) return to.Scale >= 6 ? v : SqlValue.Interval(v.IntervalMonths, v.IntervalDays, Round(v.Bits, to.Scale));
        return (IntervalField)(to.Length % 8) switch
        {
            IntervalField.Year => SqlValue.Interval(v.IntervalMonths / 12 * 12, 0, 0),
            IntervalField.Month => SqlValue.Interval(v.IntervalMonths, 0, 0),
            IntervalField.Day => SqlValue.Interval(v.IntervalMonths, v.IntervalDays, 0),
            IntervalField.Hour => SqlValue.Interval(v.IntervalMonths, v.IntervalDays, v.Bits - v.Bits % Hour),
            IntervalField.Minute => SqlValue.Interval(v.IntervalMonths, v.IntervalDays, v.Bits - v.Bits % Minute),
            _ => SqlValue.Interval(v.IntervalMonths, v.IntervalDays, Round(v.Bits, to.Scale))
        };
    }

    // ---- Calculating

    private static DnpDbException TooFar() => Err.Make("22008", "The timestamp is out of range.");

    public static long Shift(long ticks, in SqlValue by, int sign)
    {
        try
        {
            var d = new DateTime(ticks);
            if (by.IntervalMonths != 0) d = d.AddMonths(sign * by.IntervalMonths);
            return d.AddDays(sign * (double)by.IntervalDays).AddTicks(sign * by.Bits).Ticks;
        }
        catch (ArgumentOutOfRangeException) { throw TooFar(); }
    }

    /// <summary>Adds an interval to a date, timestamp or time. Days are those of the time zone, which can have 23 or 25 hours.</summary>
    public static SqlValue Add(in SqlValue v, in SqlValue by, int sign, TimeZoneInfo? zone)
    {
        switch (v.Kind)
        {
            case Kind.Time: return SqlValue.Time((((v.Bits + sign * by.Bits) % Day) + Day) % Day);
            case Kind.Date: return SqlValue.Timestamp(Shift(v.Bits * Day, by, sign));
            case Kind.Timestamp: return SqlValue.Timestamp(Shift(v.Bits, by, sign));
            case Kind.Interval:
                try { return SqlValue.Interval(checked(v.IntervalMonths + sign * by.IntervalMonths), checked(v.IntervalDays + sign * by.IntervalDays), checked(v.Bits + sign * by.Bits)); }
                catch (OverflowException) { throw Err.Make("22008", "The interval is out of range."); }
            default:
                var at = v.Bits;
                // Within a day of the first and the last the local time may not exist
                if (at < Day || at > DateTime.MaxValue.Ticks - Day) at = Shift(at, SqlValue.Interval(by.IntervalMonths, by.IntervalDays, 0), sign);
                else if (by.IntervalMonths != 0 || by.IntervalDays != 0) at = PostgreSqlText.FromLocal(Shift(PostgreSqlText.Local(v, zone), SqlValue.Interval(by.IntervalMonths, by.IntervalDays, 0), sign), zone).Bits;
                at += sign * by.Bits;
                return at >= 0 && at <= DateTime.MaxValue.Ticks ? SqlValue.TimestampTz(at, 0) : throw TooFar();
        }
    }

    /// <summary>The time between two timestamps, in days and hours.</summary>
    public static SqlValue Between(long a, long b) => SqlValue.Interval(0, (int)((a - b) / Day), (a - b) % Day);

    public static SqlValue Multiply(in SqlValue v, double by)
    {
        double months = v.IntervalMonths * by, days = v.IntervalDays * by;
        if (!double.IsFinite(months + days)) throw Err.Make("22008", "The interval is out of range.");
        double wholeMonths = Math.Truncate(months), wholeDays = Math.Truncate(days);
        // What is left of a month is days, and what is left of those is time
        var more = Rounded((months - wholeMonths) * 30);
        var rest = Rounded(days - wholeDays + more - Math.Truncate(more)) * 86400;
        return OfParts((decimal)wholeMonths, (decimal)(wholeDays + Math.Truncate(more)), (decimal)v.Bits * 1 == 0 ? (decimal)rest * Second : (decimal)(v.Bits * by) + (decimal)rest * Second);

        static double Rounded(double d) => Math.Round(d * 1e6) / 1e6;
    }

    /// <summary>The difference in years, months and days.</summary>
    public static SqlValue Age(long a, long b)
    {
        DateTime x = new(a), y = new(b);
        var sign = a < b ? -1 : 1;
        int months = sign * ((x.Year - y.Year) * 12 + x.Month - y.Month), days = sign * (x.Day - y.Day);
        var time = sign * (x.TimeOfDay.Ticks - y.TimeOfDay.Ticks);
        if (time < 0) { time += Day; days--; }
        if (days < 0)
        {
            // Days of the month that the earlier one is in
            months--;
            days += sign < 0 ? DateTime.DaysInMonth(x.Year, x.Month) : DateTime.DaysInMonth(y.Year, y.Month);
        }
        return SqlValue.Interval(sign * months, sign * days, sign * time);
    }

    // ---- Fields

    private static string Field(string field) => field.ToLowerInvariant() switch
    {
        "years" or "y" or "yr" or "yrs" => "year", "months" or "mon" or "mons" => "month", "days" or "d" => "day", "hours" or "h" or "hr" or "hrs" => "hour", "minutes" or "min" or "mins" or "m" => "minute", "seconds" or "sec" or "secs" or "s" => "second",
        "weeks" or "w" => "week", "decades" => "decade", "centuries" => "century", "millenniums" or "millennia" => "millennium", "quarters" => "quarter", "millisecond" or "ms" or "msec" => "milliseconds", "microsecond" or "us" or "usec" => "microseconds", var f => f
    };

    public static SqlValue Extract(string name, in SqlValue v, SqlType type, TimeZoneInfo? zone)
    {
        var field = Field(name);
        if (v.Kind == Kind.Interval)
        {
            var (months, days) = (v.IntervalMonths, v.IntervalDays);
            return field switch
            {
                "epoch" => Decimals((decimal)v.Bits / Second + days * 86400m + months / 12 * 31557600m + months % 12 * 2592000m, 6),
                "millennium" => N(months / 12000), "century" => N(months / 1200), "decade" => N(months / 120), "year" => N(months / 12), "quarter" => N(months % 12 / 3 + 1), "month" => N(months % 12), "week" => N(days / 7), "day" => N(days),
                "hour" => N(v.Bits / Hour), "minute" => N(v.Bits / Minute % 60),
                _ => Seconds(field, v.Bits % Minute, name, type)
            };
        }
        var ticks = v.Kind switch { Kind.Date => v.Bits * Day, Kind.TimestampTz => PostgreSqlText.Local(v, zone), _ => v.Bits };
        var time = ticks % Day;
        if (v.Kind == Kind.Time) return field switch
        {
            "epoch" => Decimals((decimal)time / Second, 6), "hour" => N(time / Hour), "minute" => N(time / Minute % 60), "second" or "milliseconds" or "microseconds" => Seconds(field, time % Minute, name, type),
            "year" or "month" or "day" or "week" or "dow" or "doy" or "quarter" or "century" or "decade" => throw NotHere(name, type),
            _ => throw NoField(name, type)
        };
        var d = new DateTime(ticks);
        switch (field)
        {
            case "epoch":
                var seconds = (decimal)((v.Kind == Kind.TimestampTz ? v.Bits : ticks) - DateTime.UnixEpoch.Ticks) / Second;
                return v.Kind == Kind.Date ? SqlValue.Dec(seconds) : Decimals(seconds, 6);
            case "millennium": return N((d.Year + 999) / 1000);
            case "century": return N((d.Year + 99) / 100);
            case "decade": return N(d.Year / 10);
            case "year": return N(d.Year);
            case "isoyear": return N(ISOWeek.GetYear(d));
            case "quarter": return N((d.Month + 2) / 3);
            case "month": return N(d.Month);
            case "week": return N(ISOWeek.GetWeekOfYear(d));
            case "day": return N(d.Day);
            case "dow": return N((int)d.DayOfWeek);
            case "isodow": return N(d.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)d.DayOfWeek);
            case "doy": return N(d.DayOfYear);
            case "julian": return v.Kind == Kind.Date ? N(v.Bits + 1721426) : SqlValue.Dec(ticks / Day + 1721426 + (decimal)time / Day);
        }
        if (v.Kind == Kind.Date) throw field is "hour" or "minute" or "second" or "milliseconds" or "microseconds" or "timezone" or "timezone_hour" or "timezone_minute" ? NotHere(name, type) : NoField(name, type);
        if (v.Kind == Kind.TimestampTz && field is "timezone" or "timezone_hour" or "timezone_minute" && v.Kind == Kind.TimestampTz)
        {
            var offset = (ticks - v.Bits) / Second;
            return N(field == "timezone" ? offset : field == "timezone_hour" ? offset / 3600 : offset / 60 % 60);
        }
        return field switch { "hour" => N(time / Hour), "minute" => N(time / Minute % 60), _ => Seconds(field, time % Minute, name, type) };

        static SqlValue N(long n) => SqlValue.Dec(n);
        static SqlValue Decimals(decimal d, int n) => SqlValue.Dec(Convert.Rescale(d, n));
        static SqlValue Seconds(string field, long ticks, string name, SqlType type) => field switch
        {
            "second" => Decimals((decimal)ticks / Second, 6), "milliseconds" => Decimals((decimal)ticks / 10_000, 3), "microseconds" => N(ticks / 10), _ => throw NoField(name, type)
        };
    }

    private static DnpDbException NoField(string name, SqlType type) => Err.Make("22023", $"There is no {name} in a {PostgreSqlText.NameOf(type, true)}.");
    private static DnpDbException NotHere(string name, SqlType type) => Err.Make("0A000", $"There is no {name} in a {PostgreSqlText.NameOf(type, true)}.");

    /// <summary>Cuts off everything below a field.</summary>
    public static SqlValue Truncate(string name, in SqlValue v, SqlType type, TimeZoneInfo? zone)
    {
        var field = Field(name);
        if (v.Kind == Kind.Interval)
        {
            var (m, days, t) = (v.IntervalMonths, v.IntervalDays, v.Bits);
            return field switch
            {
                "millennium" => SqlValue.Interval(m / 12000 * 12000, 0, 0), "century" => SqlValue.Interval(m / 1200 * 1200, 0, 0), "decade" => SqlValue.Interval(m / 120 * 120, 0, 0), "year" => SqlValue.Interval(m / 12 * 12, 0, 0),
                "quarter" => SqlValue.Interval(m / 3 * 3, 0, 0), "month" => SqlValue.Interval(m, 0, 0), "day" => SqlValue.Interval(m, days, 0),
                "week" => throw NotHere(name, type), _ => SqlValue.Interval(m, days, t - t % Unit())
            };
        }
        var ticks = v.Kind == Kind.TimestampTz ? PostgreSqlText.Local(v, zone) : v.Bits;
        var d = new DateTime(ticks);
        var result = field switch
        {
            "millennium" => new DateTime((d.Year - 1) / 1000 * 1000 + 1, 1, 1).Ticks, "century" => new DateTime((d.Year - 1) / 100 * 100 + 1, 1, 1).Ticks, "decade" => new DateTime(Math.Max(1, d.Year / 10 * 10), 1, 1).Ticks,
            "year" => new DateTime(d.Year, 1, 1).Ticks, "quarter" => new DateTime(d.Year, (d.Month - 1) / 3 * 3 + 1, 1).Ticks, "month" => new DateTime(d.Year, d.Month, 1).Ticks,
            "week" => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)).Ticks, "day" => d.Date.Ticks, _ => ticks - ticks % Unit()
        };
        if (v.Kind != Kind.TimestampTz) return SqlValue.Timestamp(result);
        // Within an hour, a change of the clocks does not matter
        return field is "hour" or "minute" or "second" or "milliseconds" or "microseconds" ? SqlValue.TimestampTz(v.Bits - (ticks - result), 0) : PostgreSqlText.FromLocal(result, zone);

        long Unit() => field switch { "hour" => Hour, "minute" => Minute, "second" => Second, "milliseconds" => Second / 1000, "microseconds" => 10, _ => throw NoField(name, type) };
    }
}
