using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Functions of DuckDB for dates and times, and its formats.</summary>
internal static partial class DuckDbFunctions
{
    private const long Day = TimeSpan.TicksPerDay, Epoch = 621355968000000000;

    private static DnpDbException NoPart(string s) => Err.Make("22023", $"Conversion Error: extract specifier \"{s}\" not recognized");

    private static string PartOf(string s) => s.ToLowerInvariant() switch
    {
        "year" or "years" or "y" or "yr" or "yrs" => "year", "month" or "months" or "mon" or "mons" => "month", "day" or "days" or "d" or "dayofmonth" => "day", "decade" or "decades" or "dec" or "decs" => "decade",
        "century" or "centuries" or "cent" or "c" => "century", "millennium" or "millennia" or "mil" or "millenium" or "mils" => "millennium", "quarter" or "quarters" => "quarter", "week" or "weeks" or "w" or "weekofyear" => "week",
        "dow" or "dayofweek" or "weekday" => "dow", "isodow" => "isodow", "doy" or "dayofyear" => "doy", "isoyear" => "isoyear", "yearweek" => "yearweek", "era" => "era", "julian" => "julian", "epoch" => "epoch",
        "hour" or "hours" or "hr" or "hrs" or "h" => "hour", "minute" or "minutes" or "min" or "mins" or "m" => "minute", "second" or "seconds" or "sec" or "secs" or "s" => "second",
        "millisecond" or "milliseconds" or "ms" or "msec" or "msecs" => "ms", "microsecond" or "microseconds" or "us" or "usec" or "usecs" => "us", "nanosecond" or "nanoseconds" or "ns" => "ns",
        "timezone" => "timezone", "timezone_hour" => "timezone_hour", "timezone_minute" => "timezone_minute", _ => throw NoPart(s)
    };

    private static bool IsReal(string part) => part is "epoch" or "julian";

    // The day number of the Monday of a week
    private static long Monday(long day) => day - day % 7;
    private static (int Year, int Week) Iso(DateTime d) => (ISOWeek.GetYear(d), ISOWeek.GetWeekOfYear(d));

    private static SqlValue Field(string part, in SqlValue v, TimeZoneInfo? zone)
    {
        if (v.Kind == Kind.Interval)
        {
            int months = v.IntervalMonths, years = months / 12;
            long time = v.Bits, rest = time % TimeSpan.TicksPerMinute;
            return part switch
            {
                "year" => SqlValue.Int(years), "month" => SqlValue.Int(months % 12), "day" => SqlValue.Int(v.IntervalDays), "decade" => SqlValue.Int(years / 10), "century" => SqlValue.Int(years / 100), "millennium" => SqlValue.Int(years / 1000), "quarter" => SqlValue.Int(months % 12 / 3 + 1),
                "hour" => SqlValue.Int(time / TimeSpan.TicksPerHour), "minute" => SqlValue.Int(time % TimeSpan.TicksPerHour / TimeSpan.TicksPerMinute), "second" => SqlValue.Int(rest / TimeSpan.TicksPerSecond), "ms" => SqlValue.Int(rest / 10000), "us" => SqlValue.Int(rest / 10), "ns" => SqlValue.Int(rest * 100),
                "epoch" => SqlValue.DblHigh((years * 365.25 + months % 12 * 30 + v.IntervalDays) * 86400 + time / 1e7), _ => throw Err.Make("0A000", $"Not implemented Error: interval units \"{part}\" not recognized")
            };
        }
        var ticks = v.Kind switch { Kind.Date => v.Bits * Day, Kind.TimestampTz => PostgreSqlText.Local(v, zone), _ => v.Bits };
        if (v.Kind == Kind.Time && part is not ("hour" or "minute" or "second" or "ms" or "us" or "ns" or "epoch")) throw Err.Make("0A000", $"Not implemented Error: \"time\" units \"{part}\" not recognized");
        var d = new DateTime(ticks);
        var within = ticks % TimeSpan.TicksPerMinute;
        switch (part)
        {
            case "epoch": return SqlValue.DblHigh((v.Kind == Kind.Time ? ticks : (v.Kind == Kind.TimestampTz ? v.Bits : ticks) - Epoch) / 1e7);
            case "julian": return SqlValue.DblHigh(ticks / Day + 1721426 + ticks % Day / (double)Day);
            case "timezone" or "timezone_hour" or "timezone_minute":
            {
                var offset = v.Kind == Kind.TimestampTz ? (ticks - v.Bits) / TimeSpan.TicksPerSecond : 0;
                return SqlValue.Int(part switch { "timezone" => offset, "timezone_hour" => offset / 3600, _ => offset % 3600 / 60 });
            }
        }
        return SqlValue.Int(part switch
        {
            "year" => d.Year, "month" => d.Month, "day" => d.Day, "decade" => d.Year / 10, "century" => (d.Year - 1) / 100 + 1, "millennium" => (d.Year - 1) / 1000 + 1, "quarter" => (d.Month + 2) / 3, "week" => Iso(d).Week, "dow" => (int)d.DayOfWeek, "isodow" => ((int)d.DayOfWeek + 6) % 7 + 1,
            "doy" => d.DayOfYear, "isoyear" => Iso(d).Year, "yearweek" => Iso(d).Year * 100 + Iso(d).Week, "era" => 1, "hour" => d.Hour, "minute" => d.Minute, "second" => d.Second, "ms" => within / 10000, "us" => within / 10, _ => within * 100
        });
    }

    private static long Truncated(string part, long ticks)
    {
        var d = new DateTime(ticks);
        return part switch
        {
            "millennium" => Of(d.Year / 1000 * 1000), "century" => Of(d.Year / 100 * 100), "decade" => Of(d.Year / 10 * 10), "year" => Of(d.Year), "quarter" => new DateTime(d.Year, (d.Month - 1) / 3 * 3 + 1, 1).Ticks, "month" => new DateTime(d.Year, d.Month, 1).Ticks,
            "week" or "yearweek" => Monday(ticks / Day) * Day, "isoyear" => ISOWeek.ToDateTime(Iso(d).Year, 1, DayOfWeek.Monday).Ticks, "day" or "dow" or "isodow" or "doy" or "julian" => ticks - ticks % Day,
            "hour" => ticks - ticks % TimeSpan.TicksPerHour, "minute" => ticks - ticks % TimeSpan.TicksPerMinute, "second" or "epoch" => ticks - ticks % TimeSpan.TicksPerSecond, "ms" => ticks - ticks % TimeSpan.TicksPerMillisecond, _ => ticks
        };

        static long Of(int year) => new DateTime(Math.Max(year, 1), 1, 1).Ticks;
    }

    private static long UnitOf(string part) => part switch { "hour" => TimeSpan.TicksPerHour, "minute" => TimeSpan.TicksPerMinute, "second" or "epoch" => TimeSpan.TicksPerSecond, "ms" => TimeSpan.TicksPerMillisecond, "us" => 10, "ns" => 1, "week" or "yearweek" => 7 * Day, _ => Day };

    private static int MonthsOf(string part) => part switch { "millennium" => 12000, "century" => 1200, "decade" => 120, "year" or "isoyear" => 12, "quarter" => 3, "month" => 1, _ => 0 };

    /// <summary>How many borders of a unit lie between two times, or how many whole units.</summary>
    private static long Difference(string part, long a, long b, bool whole)
    {
        var months = MonthsOf(part);
        if (whole)
        {
            if (months == 0) return part == "ns" ? (b - a) * 100 : (b - a) / UnitOf(part);
            if (a > b) return -Difference(part, b, a, true);
            DateTime x = new(a), y = new(b);
            var n = (y.Year - x.Year) * 12 + y.Month - x.Month;
            if (n > 0 && x.AddMonths(n) > y) n--;
            return n / months;
        }
        if (months == 0) return part == "ns" ? (b - a) * 100 : part is "week" or "yearweek" ? (Monday(b / Day) - Monday(a / Day)) / 7 : b / UnitOf(part) - a / UnitOf(part);
        if (part == "isoyear") return Iso(new DateTime(b)).Year - Iso(new DateTime(a)).Year;
        return Index(b) - Index(a);

        long Index(long t) { var d = new DateTime(t); return part is "month" ? d.Year * 12 + d.Month : part is "quarter" ? d.Year * 4 + (d.Month - 1) / 3 : d.Year / (months / 12); }
    }

    // ---- Formats

    private static readonly DateTimeFormatInfo Names = Inv.DateTimeFormat;

    private static DnpDbException BadFormat(string format, string why) => Invalid($"Failed to parse format specifier {format}: {why}");

    private static string Formatted(long ticks, string format, TimeZoneInfo? zone, long? utc)
    {
        var (d, sb) = (new DateTime(ticks), new StringBuilder());
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%') { sb.Append(format[i]); continue; }
            if (++i == format.Length) throw BadFormat(format, "Trailing format character %");
            var plain = format[i] == '-' && i + 1 < format.Length;
            if (plain) i++;
            var hour = d.Hour % 12 == 0 ? 12 : d.Hour % 12;
            switch (format[i])
            {
                case 'a': sb.Append(Names.GetAbbreviatedDayName(d.DayOfWeek)); break;
                case 'A': sb.Append(Names.GetDayName(d.DayOfWeek)); break;
                case 'w': sb.Append((int)d.DayOfWeek); break;
                case 'u': sb.Append(((int)d.DayOfWeek + 6) % 7 + 1); break;
                case 'd': N(d.Day, 2); break;
                case 'b' or 'h': sb.Append(Names.GetAbbreviatedMonthName(d.Month)); break;
                case 'B': sb.Append(Names.GetMonthName(d.Month)); break;
                case 'm': N(d.Month, 2); break;
                case 'y': N(d.Year % 100, 2); break;
                case 'Y': sb.Append(d.Year); break;
                case 'H': N(d.Hour, 2); break;
                case 'I': N(hour, 2); break;
                case 'p': sb.Append(d.Hour < 12 ? "AM" : "PM"); break;
                case 'M': N(d.Minute, 2); break;
                case 'S': N(d.Second, 2); break;
                case 'f': N(ticks % TimeSpan.TicksPerSecond / 10, 6); break;
                case 'g': N(ticks % TimeSpan.TicksPerSecond / 10000, 3); break;
                case 'n': N(ticks % TimeSpan.TicksPerSecond * 100, 9); break;
                case 'j': N(d.DayOfYear, 3); break;
                case 'U': N((d.DayOfYear + 6 - (int)d.DayOfWeek) / 7, 2); break;
                case 'W': N((d.DayOfYear + 6 - ((int)d.DayOfWeek + 6) % 7) / 7, 2); break;
                case 'V': N(Iso(d).Week, 2); break;
                case 'G': sb.Append(Iso(d).Year.ToString("0000", Inv)); break;
                case 'c': sb.Append(d.ToString("yyyy-MM-dd HH:mm:ss", Inv)); break;
                case 'x': sb.Append(d.ToString("yyyy-MM-dd", Inv)); break;
                case 'X': sb.Append(d.ToString("HH:mm:ss", Inv)); break;
                case 'z':
                {
                    var minutes = (ticks - (utc ?? ticks)) / TimeSpan.TicksPerMinute;
                    sb.Append(minutes < 0 ? '-' : '+').Append((Math.Abs(minutes) / 60).ToString("00", Inv));
                    if (minutes % 60 != 0) sb.Append(':').Append((Math.Abs(minutes) % 60).ToString("00", Inv));
                    break;
                }
                case 'Z': if (utc != null) sb.Append(zone?.Id ?? "UTC"); break;
                case '%': sb.Append('%'); break;
                default: throw BadFormat(format, $"Unrecognized format for strftime/strptime: %{format[i]}");
            }

            void N(long n, int width) => sb.Append(plain ? n.ToString(Inv) : n.ToString(Inv).PadLeft(width, '0'));
        }
        return sb.ToString();
    }

    /// <summary>The time that a text says by a format, and its distance from UTC if it has one.</summary>
    private static (long Ticks, long? Offset)? Parsed(string s, string format)
    {
        int year = 1900, month = 1, day = 1, hour = 0, minute = 0, second = 0, at = 0;
        int? doy = null, half = null;
        long rest = 0;
        long? offset = null;
        for (var i = 0; i < format.Length; i++)
        {
            if (char.IsWhiteSpace(format[i])) { if (at >= s.Length || !char.IsWhiteSpace(s[at])) return null; while (at < s.Length && char.IsWhiteSpace(s[at])) at++; continue; }
            if (format[i] != '%') { if (at >= s.Length || s[at++] != format[i]) return null; continue; }
            if (++i == format.Length) throw BadFormat(format, "Trailing format character %");
            if (format[i] == '-' && i + 1 < format.Length) i++;
            switch (format[i])
            {
                case 'Y': if (N(4) is not { } y) return null; year = y; break;
                case 'y': if (N(2) is not { } y2) return null; year = y2 < 69 ? 2000 + y2 : 1900 + y2; break;
                case 'm': if (N(2) is not { } m || m is < 1 or > 12) return null; month = m; break;
                case 'd': if (N(2) is not { } d) return null; day = d; break;
                case 'H': if (N(2) is not { } h || h > 23) return null; hour = h; break;
                case 'I': if (N(2) is not { } h2 || h2 is < 1 or > 12) return null; hour = h2; half ??= 0; break;
                case 'M': if (N(2) is not { } mi || mi > 59) return null; minute = mi; break;
                case 'S': if (N(2) is not { } se || se > 59) return null; second = se; break;
                case 'j': if (N(3) is not { } dy) return null; doy = dy; break;
                case 'f' or 'g' or 'n':
                {
                    var start = at;
                    while (at < s.Length && char.IsAsciiDigit(s[at]) && at - start < 9) at++;
                    if (at == start) return null;
                    rest = long.Parse(s[start..at].PadRight(7, '0')[..7], Inv);
                    if (format[i] != 'n') rest -= rest % 10;
                    break;
                }
                case 'p': if (at + 2 > s.Length || s[at..(at + 2)].ToUpperInvariant() is not ("AM" or "PM")) return null; half = s[at] is 'P' or 'p' ? 12 : 0; at += 2; break;
                case 'a': if (Word(Names.AbbreviatedDayNames) < 0) return null; break;
                case 'A': if (Word(Names.DayNames) < 0) return null; break;
                case 'b' or 'h': if (Word(Names.AbbreviatedMonthNames) is var ab && ab < 0) return null; month = ab + 1; break;
                case 'B': if (Word(Names.MonthNames) is var mn && mn < 0) return null; month = mn + 1; break;
                case 'z':
                {
                    if (at < s.Length && s[at] is 'Z' or 'z') { at++; offset = 0; break; }
                    if (at >= s.Length || s[at] is not ('+' or '-')) return null;
                    var sign = s[at++] == '-' ? -1 : 1;
                    if (N(2) is not { } oh) return null;
                    if (at < s.Length && s[at] == ':') at++;
                    offset = sign * (oh * TimeSpan.TicksPerHour + (N(2) ?? 0) * TimeSpan.TicksPerMinute);
                    break;
                }
                case 'Z':
                {
                    var start = at;
                    while (at < s.Length && (char.IsLetterOrDigit(s[at]) || s[at] is '/' or '_' or '+' or '-')) at++;
                    if (at == start) return null;
                    offset = null;
                    if (PostgreSqlDates.Zone(s[start..at]) is not { } zone) return null;
                    offset = zone.BaseUtcOffset.Ticks;
                    break;
                }
                case 'c' or 'x' or 'X':
                {
                    var inner = format[i] switch { 'c' => "%Y-%m-%d %H:%M:%S", 'x' => "%Y-%m-%d", _ => "%H:%M:%S" };
                    format = format[..(i - 1)] + inner + format[(i + 1)..];
                    i -= 2;
                    break;
                }
                case '%': if (at >= s.Length || s[at++] != '%') return null; break;
                default: throw BadFormat(format, $"Unrecognized format for strftime/strptime: %{format[i]}");
            }
        }
        while (at < s.Length && char.IsWhiteSpace(s[at])) at++;
        if (at < s.Length) return null;
        if (half != null) hour = hour % 12 + half.Value;
        try
        {
            var date = doy is { } n ? new DateTime(year, 1, 1).AddDays(n - 1) : new DateTime(year, month, day);
            return (date.Ticks + hour * TimeSpan.TicksPerHour + minute * TimeSpan.TicksPerMinute + second * TimeSpan.TicksPerSecond + rest, offset);
        }
        catch (ArgumentOutOfRangeException) { return null; }

        int? N(int most)
        {
            var start = at;
            while (at < s.Length && at - start < most && char.IsAsciiDigit(s[at])) at++;
            return at == start ? null : int.Parse(s[start..at], Inv);
        }

        int Word(string[] names)
        {
            var found = Array.FindIndex(names, n => n.Length > 0 && string.Compare(s, at, n, 0, n.Length, StringComparison.OrdinalIgnoreCase) == 0);
            if (found >= 0) at += names[found].Length;
            return found;
        }
    }

    // ---- The functions

    private static void MoreDates()
    {
        Add("last_day(date) date", v => SqlValue.Date(Last(v[0].AsDate)));
        Add("last_day(timestamp) date", v => SqlValue.Date(Last(DateOnly.FromDateTime(new DateTime(v[0].Bits)))));
        foreach (var (t, of) in new (string, Func<SqlValue, Ctx?, DateTime>)[] { ("date", (v, _) => new DateTime(v.Bits * Day)), ("timestamp", (v, _) => new DateTime(v.Bits)), ("timestamptz", (v, c) => new DateTime(PostgreSqlText.Local(v, c?.Zone))) })
        {
            Add($"monthname({t}) varchar", (c, v, _) => SqlValue.Str(Names.GetMonthName(of(v[0], c).Month)));
            Add($"dayname({t}) varchar", (c, v, _) => SqlValue.Str(Names.GetDayName(of(v[0], c).DayOfWeek)));
            Add($"strftime({t},varchar) varchar", (c, v, _) => SqlValue.Str(Formatted(of(v[0], c).Ticks, v[1].AsString, c?.Zone, t == "timestamptz" ? v[0].Bits : null)));
            Add($"strftime(varchar,{t}) varchar", (c, v, _) => SqlValue.Str(Formatted(of(v[1], c).Ticks, v[0].AsString, c?.Zone, t == "timestamptz" ? v[1].Bits : null)));
            Add($"isfinite({t}) boolean", _ => SqlValue.True);
            Add($"isinf({t}) boolean", _ => SqlValue.False);
        }
        Add("make_date(bigint,bigint,bigint) date", v => SqlValue.Date(Made(v)));
        Add("make_date(integer) date", v => SqlValue.Date(DateOnly.FromDateTime(new DateTime(Epoch + v[0].Bits * Day))));
        Add("make_time(bigint,bigint,double) time", v => SqlValue.Time(Time(v, 0)));
        Add("make_timestamp(bigint,bigint,bigint,bigint,bigint,double) timestamp", v => SqlValue.Timestamp(Made(v).ToDateTime(default).Ticks + Time(v, 3)));
        Add("make_timestamptz(bigint,bigint,bigint,bigint,bigint,double|varchar) timestamptz", (c, v, _) => PostgreSqlText.FromLocal(Made(v).ToDateTime(default).Ticks + Time(v, 3), v.Length == 7 ? Binder.ZoneDuck(v[6].AsString) : c.Zone), true, true);
        Add("make_timestamptz(bigint) timestamptz", v => SqlValue.TimestampTz(Since(v[0].Bits, 10), 0));
        Add("make_timestamp(bigint) timestamp", v => SqlValue.Timestamp(Since(v[0].Bits, 10)));
        Add("make_timestamp_ms epoch_ms(bigint) timestamp", v => SqlValue.Timestamp(Since(v[0].Bits, 10000)));
        Add("to_timestamp(double) timestamptz", v => SqlValue.TimestampTz(Epoch + (long)Math.Round(v[0].AsDouble * 1e6) * 10, 0));
        foreach (var t in new[] { "timestamp", "timestamptz" })
        {
            Add($"epoch_ms({t}) bigint", v => SqlValue.Int((v[0].Bits - Epoch) / 10000));
            Add($"epoch_us({t}) bigint", v => SqlValue.Int((v[0].Bits - Epoch) / 10));
            Add($"epoch_ns({t}) bigint", v => SqlValue.Int(checked((v[0].Bits - Epoch) * 100)));
        }
        Add("epoch_ms(interval) bigint", v => SqlValue.Int((long)(Field("epoch", v[0], null).AsDouble * 1000)));
        Add("epoch_us(interval) bigint", v => SqlValue.Int((long)(Field("epoch", v[0], null).AsDouble * 1000000)));
        Add("age(timestamp,timestamp) interval", v => PostgreSqlDates.Age(v[0].Bits, v[1].Bits));
        Add("age(timestamptz,timestamptz) interval", (c, v, _) => PostgreSqlDates.Age(PostgreSqlText.Local(v[0], c?.Zone), PostgreSqlText.Local(v[1], c?.Zone)));
        Add("age(timestamp) interval", (c, v, _) => PostgreSqlDates.Age(PostgreSqlText.Local(Now(c), c.Zone) is var now ? now - now % Day : 0, v[0].Bits), true, true);
        Add("normalized_interval(interval) interval", v =>
        {
            long days = v[0].IntervalDays + v[0].Bits / Day, months = v[0].IntervalMonths + days / 30;
            return SqlValue.Interval((int)months, (int)(days % 30), v[0].Bits % Day);
        });
        Add("timezone(varchar,timestamp) timestamptz", v => PostgreSqlText.FromLocal(v[1].Bits, Binder.ZoneDuck(v[0].AsString)));
        Add("timezone(varchar,timestamptz) timestamp", v => SqlValue.Timestamp(PostgreSqlText.Local(v[1], Binder.ZoneDuck(v[0].AsString))));
        foreach (var t in new[] { "date", "timestamp", "timestamptz" })
        {
            Add($"time_bucket(interval,{t}) {t}", (c, v, _) => Bucket(v[0], v[1], null, default, c?.Zone));
            Add($"time_bucket(interval,{t},interval) {t}", (c, v, _) => Bucket(v[0], v[1], null, v[2], c?.Zone));
            Add($"time_bucket(interval,{t},{t}) {t}", (c, v, _) => Bucket(v[0], v[1], v[2], default, c?.Zone));
        }

        static DateOnly Last(DateOnly d) => new(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month));
        static long Since(long n, long unit) { try { return new DateTime(checked(Epoch + n * unit)).Ticks; } catch (Exception ex) when (ex is OverflowException or ArgumentOutOfRangeException) { throw Err.Make("22008", "Conversion Error: Timestamp out of range"); } }
        static long Time(SqlValue[] v, int i) => v[i].Bits is >= 0 and < 24 && v[i + 1].Bits is >= 0 and < 60 && v[i + 2].AsDouble is >= 0 and < 60 ? v[i].Bits * TimeSpan.TicksPerHour + v[i + 1].Bits * TimeSpan.TicksPerMinute + (long)Math.Round(v[i + 2].AsDouble * 1e6) * 10
            : throw Err.Make("22008", $"Conversion Error: Time out of range: {v[i].Bits}:{v[i + 1].Bits}:{v[i + 2].AsDouble.ToString(Inv)}");

        static SqlValue Bucket(SqlValue width, SqlValue at, SqlValue? origin, SqlValue offset, TimeZoneInfo? zone)
        {
            long ticks = Local(at);
            if (width.IntervalMonths != 0 && (width.IntervalDays != 0 || width.Bits != 0)) throw Err.Make("0A000", "Not implemented Error: Month intervals cannot have day or time component");
            long result;
            if (!offset.IsNull) ticks = PostgreSqlDates.Shift(ticks, offset, -1);
            if (width.IntervalMonths != 0)
            {
                if (width.IntervalMonths < 0) throw Err.Make("0A000", "Not implemented Error: Bucket width must be greater than 0");
                var from = new DateTime(origin is { } o ? Local(o) : new DateTime(2000, 1, 1).Ticks);
                var d = new DateTime(ticks);
                long start = from.Year * 12 + from.Month - 1, n = d.Year * 12 + d.Month - 1 - start;
                var month = start + Floor(n, width.IntervalMonths) * width.IntervalMonths;
                result = new DateTime((int)(month / 12), (int)(month % 12) + 1, 1).Ticks;
            }
            else
            {
                var size = width.IntervalDays * Day + width.Bits;
                if (size <= 0) throw Err.Make("0A000", "Not implemented Error: Bucket width must be greater than 0");
                var from = origin is { } o ? Local(o) : new DateTime(2000, 1, 3).Ticks;
                result = from + Floor(ticks - from, size) * size;
            }
            if (!offset.IsNull) result = PostgreSqlDates.Shift(result, offset, 1);
            return at.Kind switch { Kind.Date => SqlValue.Date(DateOnly.FromDayNumber((int)(result / Day))), Kind.Timestamp => SqlValue.Timestamp(result), _ => PostgreSqlText.FromLocal(result, zone) };

            long Local(SqlValue v) => v.Kind switch { Kind.Date => v.Bits * Day, Kind.Timestamp => v.Bits, _ => PostgreSqlText.Local(v, zone) };
            static long Floor(long a, long b) => a >= 0 ? a / b : -((-a + b - 1) / b);
        }
    }

    private static DateOnly Made(SqlValue[] v)
    {
        try { return new DateOnly((int)v[0].Bits, (int)v[1].Bits, (int)v[2].Bits); }
        catch (ArgumentOutOfRangeException) { throw Err.Make("22008", $"Conversion Error: Date out of range: {v[0].Bits}-{v[1].Bits}-{v[2].Bits}"); }
    }

    private static X? Date(Binder b, FunctionExpr f, string name, X[] a)
    {
        DnpDbException No() => NoMatch(name, Array.ConvertAll(a, x => x.Type), f.Pos);
        DnpDbException Best() => Err.Make("42725", $"Binder Error: Could not choose a best candidate function for the function call \"{name}({string.Join(", ", a.Select(x => DuckDbText.NameOf(x.Type, true)))})\". In order to select one, please add explicit type casts.", f.Pos);
        switch (f.Name)
        {
            case "MAKE_DATE" when a is [{ Type: { Variant: Variant.Struct, Fields.Length: 3 } }]:
            {
                var of = new[] { "year", "month", "day" }.Select(n => DuckDbText.FieldOf(a[0].Type, n)).ToArray();
                if (of.Contains(-1)) throw No();
                return Binder.FoldedDuck(new XCall(f.Name, SqlType.Date, a, (_, v) => SqlValue.Date(Made(Array.ConvertAll(of, i => v[0].AsArray[i])))));
            }
            case "EXTRACT" or "DATE_PART" or "DATEPART" when a.Length == 2:
            {
                if (Checked(a[1], f.Name == "EXTRACT" ? "date_part" : name).IsNull) throw Best();
                if (a[0].Type.Element != null && a[0] is XConst { Value: { IsNull: false } parts })
                {
                    string[] names = [.. parts.AsArray.Select(p => p.AsString)], of = Array.ConvertAll(names, PartOf);
                    return Binder.FoldedDuck(new XCall("DATE_PART " + string.Join(' ', of), DuckDbText.StructOf(names.Select((n, i) => new Col(n, IsReal(of[i]) ? SqlType.Double : SqlType.BigInt))), [a[1]], (c, v) => SqlValue.Array(Array.ConvertAll(of, p => Field(p, v[0], c?.Zone)))));
                }
                a[0] = b.ToDuck(a[0], SqlType.VarChar);
                var constant = a[0] is XConst { Value: { Kind: Kind.String } s } ? PartOf(s.AsString) : null;
                if (a[1] is XConst { Value.IsNull: true }) return new XConst(SqlValue.Null, SqlType.Double);
                if (constant != null) return Get(constant, a[1]);
                return new XCall("DATE_PART", SqlType.Double, a, (c, v) => SqlValue.DblHigh(Field(PartOf(v[0].AsString), v[1], c?.Zone).AsDouble));
            }
            case "YEAR" or "MONTH" or "DAY" or "DAYOFMONTH" or "DAYOFWEEK" or "ISODOW" or "WEEKDAY" or "DAYOFYEAR" or "WEEK" or "WEEKOFYEAR" or "ISOYEAR" or "YEARWEEK" or "QUARTER" or "CENTURY" or "DECADE" or "MILLENNIUM" or "ERA" or "JULIAN" or "HOUR" or "MINUTE" or "SECOND"
                or "MILLISECOND" or "MICROSECOND" or "NANOSECOND" or "EPOCH" or "TIMEZONE_HOUR" or "TIMEZONE_MINUTE":
            case "TIMEZONE" when a.Length == 1:
                if (a.Length != 1) throw No();
                return Checked(a[0], name).IsNull ? new XConst(SqlValue.Null, IsReal(PartOf(name)) ? SqlType.Double : SqlType.BigInt) : Get(PartOf(name), a[0]);
            case "DATE_TRUNC" or "DATETRUNC" when a.Length == 2:
            {
                a[0] = b.ToDuck(a[0], SqlType.VarChar);
                if (a[0] is XConst { Value: { Kind: Kind.String } s }) PartOf(s.AsString);
                var type = Checked(a[1], name);
                if (type.Code == SqlTypeCode.Time) throw No();
                var result = type.Code == SqlTypeCode.Date || type.IsNull ? DuckDbText.Timestamp : type;
                return Binder.FoldedDuck(new XCall("DATE_TRUNC", result, a, (c, v) =>
                {
                    var part = PartOf(v[0].AsString);
                    switch (v[1].Kind)
                    {
                        case Kind.Interval:
                        {
                            var i = v[1];
                            if (MonthsOf(part) is > 0 and var months) return SqlValue.Interval(i.IntervalMonths / months * months, 0, 0);
                            var unit = UnitOf(part);
                            return part == "week" ? SqlValue.Interval(i.IntervalMonths, i.IntervalDays / 7 * 7, 0) : SqlValue.Interval(i.IntervalMonths, i.IntervalDays, unit >= Day ? 0 : i.Bits / unit * unit);
                        }
                        case Kind.TimestampTz: return UnitOf(part) < Day && MonthsOf(part) == 0 ? SqlValue.TimestampTz(Truncated(part, v[1].Bits), 0) : PostgreSqlText.FromLocal(Truncated(part, PostgreSqlText.Local(v[1], c?.Zone)), c?.Zone);
                        default: return SqlValue.Timestamp(Truncated(part, v[1].Kind == Kind.Date ? v[1].Bits * Day : v[1].Bits));
                    }
                }));
            }
            case "DATE_DIFF" or "DATEDIFF" or "DATE_SUB" or "DATESUB" when a.Length == 3:
            {
                SqlType x = Checked(a[1], name), y = Checked(a[2], name);
                var type = x.IsNull ? y : y.IsNull ? x : DuckDbText.Common(x, y) ?? throw No();
                if (type.Code == SqlTypeCode.Interval) throw No();
                a = [b.ToDuck(a[0], SqlType.VarChar), b.ToDuck(a[1], type), b.ToDuck(a[2], type)];
                var whole = f.Name is "DATE_SUB" or "DATESUB";
                return Binder.FoldedDuck(new XCall(f.Name, SqlType.BigInt, a, (c, v) => SqlValue.Int(Difference(PartOf(v[0].AsString), Local(v[1], c), Local(v[2], c), whole))));
            }
            case "DATE_ADD" when a.Length == 2: return b.ArithmeticDuck("+", a[0], a[1], f.Pos, () => DuckDbWriter.Write(f));
            case "STRPTIME" or "TRY_STRPTIME" when a.Length == 2:
            {
                a[0] = b.ToDuck(a[0], SqlType.VarChar);
                var many = a[1].Type.Code == SqlTypeCode.Array;
                a[1] = b.ToDuck(a[1], many ? SqlType.ArrayOf(SqlType.VarChar) : SqlType.VarChar);
                var zoned = a[1] is XConst { Value: { IsNull: false } format } && (many ? Array.Exists(format.AsArray, x => x.AsString.Contains("%z") || x.AsString.Contains("%Z")) : format.AsString.Contains("%z") || format.AsString.Contains("%Z"));
                var strict = f.Name == "STRPTIME";
                return Binder.FoldedDuck(new XCall(f.Name, zoned ? DuckDbText.TimestampTz : DuckDbText.Timestamp, a, (c, v) =>
                {
                    string[] formats = many ? [.. v[1].AsArray.Select(x => x.AsString)] : [v[1].AsString];
                    foreach (var s in formats)
                        if (Parsed(v[0].AsString, s) is { } t) return !zoned ? SqlValue.Timestamp(t.Ticks) : t.Offset is { } offset ? SqlValue.TimestampTz(t.Ticks - offset, 0) : PostgreSqlText.FromLocal(t.Ticks, c?.Zone);
                    return strict ? throw Invalid($"Could not parse string \"{v[0].AsString}\" according to format specifier \"{formats[0]}\"") : SqlValue.Null;
                }));
            }
            case "MAKE_TIMESTAMP_NS" when a.Length == 1:
                return Binder.FoldedDuck(new XCall(f.Name, DuckDbText.TimestampOf(7), [b.ToDuck(a[0], SqlType.BigInt)], (_, v) => SqlValue.Timestamp(Epoch + v[0].Bits / 100)));
        }
        return null;

        X Get(string part, X x) => Binder.FoldedDuck(new XCall("DATE_PART " + part, IsReal(part) ? SqlType.Double : SqlType.BigInt, [x], (c, v) => Field(part, v[0], c?.Zone)));
        SqlType Checked(X x, string called) => DuckDbText.IsUnknown(x.Type) ? throw Best() : x.Type.IsNull || x.Type.IsDateTime || x.Type.Code is SqlTypeCode.Interval or SqlTypeCode.Time ? x.Type : throw NoMatch(called, Array.ConvertAll(a, i => i.Type), f.Pos);
        static long Local(SqlValue v, Ctx? c) => v.Kind switch { Kind.Date => v.Bits * Day, Kind.TimestampTz => PostgreSqlText.Local(v, c?.Zone), _ => v.Bits };
    }
}
