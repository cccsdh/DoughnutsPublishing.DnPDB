namespace DoughnutsPublishing.DnPDB.Engine;

internal static class DateMath
{
    /// <summary>Adds or subtracts: numbers, or an interval and a date, time or interval.</summary>
    public static SqlValue Shift(in SqlValue v, in SqlValue by, bool minus)
    {
        try
        {
            var n = minus ? checked(-by.Bits) : by.Bits;
            switch (v.Kind)
            {
                case Kind.Integer when by.Kind == Kind.Integer: return SqlValue.Int(checked(v.Bits + n));
                case Kind.Integer or Kind.Decimal when by.Kind != Kind.Double: return SqlValue.Dec(minus ? v.AsDecimal - by.AsDecimal : v.AsDecimal + by.AsDecimal);
                case Kind.Integer or Kind.Decimal or Kind.Double: return SqlValue.Dbl(minus ? v.AsDouble - by.AsDouble : v.AsDouble + by.AsDouble);
                case Kind.IntervalDT: return SqlValue.Span(checked(v.Bits + n));
                case Kind.IntervalYM: return SqlValue.Months(checked(v.Bits + n));
                case Kind.Time:
                    var time = (v.Bits + n % TimeSpan.TicksPerDay) % TimeSpan.TicksPerDay;
                    return SqlValue.Time(time < 0 ? time + TimeSpan.TicksPerDay : time);
            }
            if (by.Kind == Kind.IntervalYM)
            {
                // A day that the month does not have becomes its last one
                var months = checked((int)n);
                return v.Kind switch
                {
                    Kind.Date => SqlValue.Date(v.AsDate.AddMonths(months)),
                    Kind.Timestamp => SqlValue.Timestamp(new DateTime(v.Bits).AddMonths(months).Ticks),
                    _ => SqlValue.TimestampTz(new DateTime(v.LocalTicks).AddMonths(months).Ticks - v.OffsetMinutes * TimeSpan.TicksPerMinute, v.OffsetMinutes)
                };
            }
            return v.Kind switch
            {
                Kind.Date => SqlValue.Date(v.AsDate.AddDays(checked((int)Math.Floor((double)n / TimeSpan.TicksPerDay)))),
                Kind.Timestamp => SqlValue.Timestamp(new DateTime(v.Bits).AddTicks(n).Ticks),
                _ => SqlValue.TimestampTz(new DateTime(v.Bits).AddTicks(n).Ticks, v.OffsetMinutes)
            };
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException) { throw Err.Make(v.Kind is >= Kind.Date and <= Kind.TimestampTz ? "22008" : "22003", "The result is out of range."); }
    }

    private static long Ticks(in SqlValue v) => v.Kind == Kind.Date ? v.Bits * TimeSpan.TicksPerDay : v.Bits;

    /// <summary>The time between two values of the same type.</summary>
    public static SqlValue Between(in SqlValue a, in SqlValue b) => SqlValue.Span(Ticks(a) - Ticks(b));

    /// <summary>The whole months between two values.</summary>
    public static SqlValue MonthsBetween(in SqlValue a, in SqlValue b)
    {
        static long Local(in SqlValue v) => v.Kind == Kind.TimestampTz ? v.LocalTicks : Ticks(v);
        DateTime x = new(Local(a)), y = new(Local(b));
        var months = (x.Year - y.Year) * 12 + x.Month - y.Month;
        var (dx, dy) = (x - new DateTime(x.Year, x.Month, 1), y - new DateTime(y.Year, y.Month, 1));
        if (months > 0 && dx < dy) months--;
        else if (months < 0 && dx > dy) months++;
        return SqlValue.Months(months);
    }

    // ---- Durations as numbers: 10203 is 1 year, 2 months and 3 days, or 1 hour, 2 minutes and 3 seconds; for timestamps, all six and a fraction

    /// <summary>The difference of two values of the same type.</summary>
    public static X Duration((X L, X R) sides)
    {
        var t = sides.L.Type;
        var scale = Math.Min(t.Scale, 7);
        var type = t.Code switch { SqlTypeCode.Date => new SqlType(SqlTypeCode.Numeric, 8), SqlTypeCode.Time => new SqlType(SqlTypeCode.Numeric, 6), _ => new SqlType(SqlTypeCode.Numeric, 14 + scale, scale) };
        return new XCall("-", type, [sides.L, sides.R], (_, v) =>
        {
            var (a, b) = (v[0], v[1]);
            var negative = SqlValue.Compare(a, b) < 0;
            if (negative) (a, b) = (b, a);
            var d = a.Kind == Kind.Time ? Clock(a.Bits - b.Bits) : Days(new DateTime(Ticks(a)), new DateTime(Ticks(b)), a.Kind != Kind.Date);
            return SqlValue.Dec(Convert.Rescale(negative ? -d : d, type.Scale));
        });

        static decimal Clock(long ticks)
        {
            var s = new TimeSpan(ticks);
            return s.Hours * 10000 + s.Minutes * 100 + s.Seconds + (decimal)(ticks % TimeSpan.TicksPerSecond) / TimeSpan.TicksPerSecond;
        }

        // A day that is missing is borrowed from the month of the earlier date
        static decimal Days(DateTime a, DateTime b, bool time)
        {
            var clock = a.TimeOfDay.Ticks - b.TimeOfDay.Ticks;
            var (year, month, day) = (a.Year - b.Year, a.Month - b.Month, a.Day - b.Day);
            if (clock < 0) { clock += TimeSpan.TicksPerDay; day--; }
            if (day < 0) { day += DateTime.DaysInMonth(b.Year, b.Month); month--; }
            if (month < 0) { month += 12; year--; }
            var date = year * 10000m + month * 100 + day;
            return time ? date * 1000000 + Clock(clock) : date;
        }
    }

    /// <summary>Whether a number has the digits of a duration that goes with a date, time or timestamp.</summary>
    public static bool IsDuration(SqlType date, SqlType number) => date.Code switch
    {
        SqlTypeCode.Date => number is { Length: 8, Scale: 0 },
        SqlTypeCode.Time => number is { Length: 6, Scale: 0 },
        _ => number is { Length: 8, Scale: 0 } or { Length: 6, Scale: 0 } || number.Length == 14 + number.Scale
    };

    public static SqlValue ShiftBy(in SqlValue v, decimal duration, bool minus)
    {
        var whole = (long)decimal.Truncate(duration);
        var (date, time) = v.Kind == Kind.Date || v.Kind != Kind.Time && Math.Abs(whole) is >= 1_000_000 and < 100_000_000 ? (whole, 0L) : (whole / 1_000_000, whole % 1_000_000);
        var ticks = (time / 10000 * 3600 + time / 100 % 100 * 60 + time % 100) * TimeSpan.TicksPerSecond + (long)((duration - whole) * TimeSpan.TicksPerSecond);
        var result = v;
        if (date != 0)
        {
            result = Shift(result, SqlValue.Months(date / 10000 * 12 + date / 100 % 100), minus);
            result = Shift(result, SqlValue.Span(date % 100 * TimeSpan.TicksPerDay), minus);
        }
        return ticks == 0 ? result : Shift(result, SqlValue.Span(ticks), minus);
    }

    public static SqlType ExtractType(string field) => field == "SECOND" ? new SqlType(SqlTypeCode.Numeric, 19, 7) : SqlType.Integer;

    public static bool CanExtract(string field, SqlType t) => field switch
    {
        "YEAR" or "MONTH" => t.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.IntervalYM,
        "DAY" => t.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.IntervalDT,
        "HOUR" or "MINUTE" or "SECOND" => t.Code is SqlTypeCode.Time or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz or SqlTypeCode.IntervalDT,
        "TIMEZONE_HOUR" or "TIMEZONE_MINUTE" => t.Code == SqlTypeCode.TimestampTz,
        "DAY_OF_YEAR" or "ISO_DAY_OF_WEEK" => t.Code is SqlTypeCode.Date or SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz,
        _ => false
    };

    public static SqlValue Extract(string field, in SqlValue v, SqlType type)
    {
        if (v.IsNull) return v;
        // The first field of an interval has no upper limit: INTERVAL '26' HOUR has 26 hours
        var first = type.IsInterval && field == type.From.ToString().ToUpperInvariant();
        if (v.Kind == Kind.IntervalYM) return SqlValue.Int(field == "YEAR" ? v.Bits / 12 : first ? v.Bits : v.Bits % 12);
        if (v.Kind == Kind.IntervalDT)
        {
            return field switch
            {
                "DAY" => SqlValue.Int(v.Bits / TimeSpan.TicksPerDay),
                "HOUR" => SqlValue.Int(first ? v.Bits / TimeSpan.TicksPerHour : v.Bits / TimeSpan.TicksPerHour % 24),
                "MINUTE" => SqlValue.Int(first ? v.Bits / TimeSpan.TicksPerMinute : v.Bits / TimeSpan.TicksPerMinute % 60),
                _ => first ? SqlValue.Dec(new decimal(v.Bits) / TimeSpan.TicksPerSecond) : Seconds(v.Bits)
            };
        }
        if (field == "TIMEZONE_HOUR") return SqlValue.Int(v.OffsetMinutes / 60);
        if (field == "TIMEZONE_MINUTE") return SqlValue.Int(v.OffsetMinutes % 60);
        var d = new DateTime(v.Kind switch { Kind.Date => v.Bits * TimeSpan.TicksPerDay, Kind.TimestampTz => v.LocalTicks, _ => v.Bits });
        return field switch
        {
            "YEAR" => SqlValue.Int(d.Year),
            "MONTH" => SqlValue.Int(d.Month),
            "DAY" => SqlValue.Int(d.Day),
            "HOUR" => SqlValue.Int(d.Hour),
            "MINUTE" => SqlValue.Int(d.Minute),
            "DAY_OF_YEAR" => SqlValue.Int(d.DayOfYear),
            "ISO_DAY_OF_WEEK" => SqlValue.Int(d.DayOfWeek == 0 ? 7 : (int)d.DayOfWeek),
            _ => Seconds(d.Ticks)
        };

        static SqlValue Seconds(long ticks) => SqlValue.Dec(new decimal(ticks % TimeSpan.TicksPerMinute) / TimeSpan.TicksPerSecond);
    }
}
