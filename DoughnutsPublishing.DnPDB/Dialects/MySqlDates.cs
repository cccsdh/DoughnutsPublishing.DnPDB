using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions of MySQL for dates and times.</summary>
internal static class MySqlDates
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly SqlType Stamp = new(SqlTypeCode.Timestamp, -1, 6);

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- Now. All in one statement are the same, except SYSDATE
            case "NOW" or "CURRENT_TIMESTAMP" or "LOCALTIME" or "LOCALTIMESTAMP" or "SYSDATE" or "UTC_TIMESTAMP":
            {
                Need(0, 1);
                var (scale, utc, clock) = (Places(0), f.Name == "UTC_TIMESTAMP", f.Name == "SYSDATE");
                return Now(new SqlType(SqlTypeCode.Timestamp, -1, scale), (c, _) => SqlValue.Timestamp(Cut(At(c, utc, clock), scale)));
            }
            case "CURDATE" or "CURRENT_DATE" or "UTC_DATE": { Need(0); var utc = f.Name == "UTC_DATE"; return Now(SqlType.Date, (c, _) => SqlValue.Date(DateOnly.FromDateTime(new DateTime(At(c, utc, false))))); }
            case "CURTIME" or "CURRENT_TIME" or "UTC_TIME": { Need(0, 1); var (scale, utc) = (Places(0), f.Name == "UTC_TIME"); return Now(MySqlText.Time(scale), (c, _) => SqlValue.Span(Cut(At(c, utc, false) % TimeSpan.TicksPerDay, scale))); }
            case "UNIX_TIMESTAMP":
            {
                Need(0, 1);
                if (a.Length == 0) return Now(SqlType.BigInt, (c, _) => SqlValue.Int(c.Now.ToUnixTimeSeconds()));
                var scale = a[0].Type.Code == SqlTypeCode.Timestamp ? a[0].Type.Scale : a[0].Type.IsString ? a[0] is XConst { Value: { IsNull: false } s } ? MySqlText.Digits(s.AsString) : 6 : 0;
                return new XCall(f.Name, scale == 0 ? SqlType.BigInt : MySqlText.Decimals(scale), [D(0)], (c, v) =>
                {
                    var ticks = Convert.FromLocal(v[0].Bits, c.Zone).Bits - DateTime.UnixEpoch.Ticks;
                    if (ticks < 0) ticks = 0;
                    return scale == 0 ? SqlValue.Int(ticks / TimeSpan.TicksPerSecond) : SqlValue.Dec(Convert.Rescale(ticks / 10_000_000m, scale));
                });
            }
            case "FROM_UNIXTIME":
            {
                Need(1, 2);
                var x = b.NumberMy(a[0]);
                var scale = x.Type.IsFloat ? 6 : Math.Min(6, MySqlText.Scale(x.Type));
                X at = new XCall(f.Name, new SqlType(SqlTypeCode.Timestamp, -1, scale), [x], (c, v) => v[0].AsDecimal is >= 0 and < 32536771200m and var d ? SqlValue.Timestamp(Convert.ToZone(SqlValue.TimestampTz(DateTime.UnixEpoch.Ticks + (long)(d * 10_000_000m), 0), c.Zone).LocalTicks) : SqlValue.Null);
                return a.Length == 1 ? at : new XCall("DATE_FORMAT", SqlType.VarChar, [b.ToMy(at, Stamp), T(1)], (_, v) => Format(v[0].Bits, v[1].AsString));
            }
            case "CONVERT_TZ":
                Need(3);
                return Call(new SqlType(SqlTypeCode.Timestamp, -1, a[0].Type.Code == SqlTypeCode.Timestamp ? a[0].Type.Scale : ScaleOf(0)), [D(0), T(1), T(2)], v =>
                {
                    if (ZoneOf(v[1].AsString) is not { } from || ZoneOf(v[2].AsString) is not { } to) return SqlValue.Null;
                    return SqlValue.Timestamp(Convert.ToZone(Convert.FromLocal(v[0].Bits, from), to).LocalTicks);
                });

            // ---- Parts
            case "YEAR": return Part(d => d.Year);
            case "QUARTER": return Part(d => (d.Month + 2) / 3);
            case "MONTH": return Part(d => d.Month);
            case "DAY" or "DAYOFMONTH": return Part(d => d.Day);
            case "DAYOFYEAR": return Part(d => d.DayOfYear);
            case "DAYOFWEEK": return Part(d => (int)d.DayOfWeek + 1);
            case "WEEKDAY": return Part(d => ((int)d.DayOfWeek + 6) % 7);
            case "WEEKOFYEAR": return Part(d => ISOWeek.GetWeekOfYear(d));
            case "TO_DAYS": return Part(d => DateOnly.FromDateTime(d).DayNumber + 366);
            case "TO_SECONDS": return Part(d => (DateOnly.FromDateTime(d).DayNumber + 366L) * 86400 + (long)d.TimeOfDay.TotalSeconds);
            case "WEEK" or "YEARWEEK":
            {
                Need(1, 2);
                var years = f.Name == "YEARWEEK";
                return Call(SqlType.BigInt, a.Length == 1 ? [D(0)] : [D(0), I(1)], v =>
                {
                    var week = Week(new DateTime(v[0].Bits), (int)(v.Length > 1 ? v[1].Bits : 0) & 7 | (years ? 2 : 0), out var year);
                    return SqlValue.Int(years ? year * 100 + week : week);
                });
            }
            case "HOUR": return Clock(t => t / TimeSpan.TicksPerHour);
            case "MINUTE": return Clock(t => t / TimeSpan.TicksPerMinute % 60);
            case "SECOND": return Clock(t => t / TimeSpan.TicksPerSecond % 60);
            case "MICROSECOND": return Clock(t => t % TimeSpan.TicksPerSecond / 10);
            case "TIME_TO_SEC": Need(1); return Call(SqlType.BigInt, [Span(0)], v => SqlValue.Int(v[0].Bits / TimeSpan.TicksPerSecond));
            case "DAYNAME": Need(1); return Call(SqlType.VarChar, [D(0)], v => SqlValue.Str(new DateTime(v[0].Bits).ToString("dddd", Inv)));
            case "MONTHNAME": Need(1); return Call(SqlType.VarChar, [D(0)], v => SqlValue.Str(new DateTime(v[0].Bits).ToString("MMMM", Inv)));
            case "LAST_DAY": Need(1); return Call(SqlType.Date, [D(0)], v => { var d = new DateTime(v[0].Bits); return SqlValue.Date(new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month))); });
            case "EXTRACT":
            {
                var unit = ((XConst)a[0]).Value.AsString;
                var clock = unit is "HOUR" or "MINUTE" or "SECOND" or "MICROSECOND" || unit.StartsWith("HOUR_") || unit.StartsWith("MINUTE_") || unit.StartsWith("SECOND_");
                if (clock || unit.StartsWith("DAY_") && a[1].Type.Code == SqlTypeCode.IntervalDT) return Call(SqlType.BigInt, [Span(1)], v => SqlValue.Int(Math.Sign(v[0].Bits) * Extract(unit, null, Math.Abs(v[0].Bits))));
                return Call(SqlType.BigInt, [D(1)], v => SqlValue.Int(Extract(unit, new DateTime(v[0].Bits), v[0].Bits % TimeSpan.TicksPerDay)));
            }

            // ---- Making and changing
            case "DATE": Need(1); return b.ToMy(a[0], SqlType.Date);
            case "TIME": Need(1); return b.ToMy(a[0], MySqlText.Time(ScaleOf(0)));
            case "TIMESTAMP":
            {
                Need(1, 2);
                var type = new SqlType(SqlTypeCode.Timestamp, -1, Math.Max(ScaleOf(0), a.Length > 1 ? ScaleOf(1) : 0));
                return a.Length == 1 ? b.ToMy(a[0], type) : Call(type, [D(0), Span(1)], v => Shifted(v[0].Bits + v[1].Bits));
            }
            case "MAKEDATE": Need(2); return Call(SqlType.Date, [I(0), I(1)], v =>
            {
                var y = v[0].Bits is >= 0 and < 70 ? v[0].Bits + 2000 : v[0].Bits is >= 70 and < 100 ? v[0].Bits + 1900 : v[0].Bits;
                if (y is < 1 or > 9999 || v[1].Bits <= 0) return SqlValue.Null;
                var n = new DateOnly((int)y, 1, 1).DayNumber + v[1].Bits - 1;
                return n <= DateOnly.MaxValue.DayNumber ? SqlValue.Date(DateOnly.FromDayNumber((int)n)) : SqlValue.Null;
            });
            case "MAKETIME":
            {
                Need(3);
                var seconds = b.NumberMy(a[2]);
                var scale = seconds.Type.IsFloat ? 6 : Math.Min(6, MySqlText.Scale(seconds.Type));
                return Call(MySqlText.Time(scale), [I(0), I(1), seconds], v =>
                {
                    if (v[1].Bits is < 0 or > 59 || v[2].AsDecimal is < 0 or >= 60) return SqlValue.Null;
                    var t = Math.Abs(v[0].Bits) * TimeSpan.TicksPerHour + v[1].Bits * TimeSpan.TicksPerMinute + (long)(v[2].AsDecimal * TimeSpan.TicksPerSecond);
                    return SqlValue.Span(MySqlText.Rounded(Math.Min(t, MySqlText.MaxTime), scale) * (v[0].Bits < 0 ? -1 : 1));
                });
            }
            case "SEC_TO_TIME":
            {
                Need(1);
                var x = b.NumberMy(a[0]);
                var scale = x.Type.IsFloat ? 6 : Math.Min(6, MySqlText.Scale(x.Type));
                return Call(MySqlText.Time(scale), [x], v => SqlValue.Span(MySqlText.Rounded(Math.Clamp((long)(Math.Clamp(v[0].AsDouble, -4e6, 4e6) * TimeSpan.TicksPerSecond), -MySqlText.MaxTime, MySqlText.MaxTime), scale)));
            }
            case "FROM_DAYS": Need(1); return Call(SqlType.Date, [I(0)], v => v[0].Bits - 366 is >= 0 and <= 3652058 and var n ? SqlValue.Date(DateOnly.FromDayNumber((int)n)) : SqlValue.Null);
            case "DATEDIFF": Need(2); return Call(SqlType.BigInt, [D(0), D(1)], v => SqlValue.Int(v[0].Bits / TimeSpan.TicksPerDay - v[1].Bits / TimeSpan.TicksPerDay));
            // What .NET has and MySQL has not, for EF Core. A span has no limit here
            case "DNPDB_SECONDS": Need(1); return Call(SqlType.Double, [Span(0)], v => SqlValue.Dbl(v[0].Bits / (double)TimeSpan.TicksPerSecond));
            case "DNPDB_SPAN": Need(1); return Call(MySqlText.Time(6), [b.NumberMy(a[0])], v => SqlValue.Span((long)Math.Round(v[0].AsDouble * 1_000_000) * TimeSpan.TicksPerMicrosecond));
            case "DNPDB_CLOCK": Need(1); return Call(MySqlText.Time(6), [Span(0)], v => SqlValue.Span((v[0].Bits % TimeSpan.TicksPerDay + TimeSpan.TicksPerDay) % TimeSpan.TicksPerDay));
            case "TIMEDIFF" or "DNPDB_DIFFERENCE":
            {
                Need(2);
                var type = MySqlText.Time(Math.Max(ScaleOf(0), ScaleOf(1)));
                bool Dated(X x) => x.Type.IsDateTime || x is XConst { Value: { Kind: Kind.String } s } && s.AsString.IndexOf('-', 1) > 0;
                var dated = a[0].Type.IsNull || a[1].Type.IsNull || Dated(a[0]) || Dated(a[1]);
                if (dated && (a[0].Type.Code == SqlTypeCode.IntervalDT || a[1].Type.Code == SqlTypeCode.IntervalDT)) return new XConst(SqlValue.Null, type);
                if (f.Name != "TIMEDIFF") return Call(type, dated ? [D(0), D(1)] : [Span(0), Span(1)], v => SqlValue.Span(v[0].Bits - v[1].Bits));
                return Call(type, dated ? [D(0), D(1)] : [Span(0), Span(1)], v => SqlValue.Span(Math.Clamp(v[0].Bits - v[1].Bits, -MySqlText.MaxTime, MySqlText.MaxTime)));
            }
            case "TIMESTAMPDIFF":
            {
                var unit = ((XConst)a[0]).Value.AsString;
                return Call(SqlType.BigInt, [D(1), D(2)], v => SqlValue.Int(Between(unit, new DateTime(v[0].Bits), new DateTime(v[1].Bits))));
            }
            case "PERIOD_ADD": Need(2); return Call(SqlType.BigInt, [I(0), I(1)], v => { var n = Months(v[0].Bits) + v[1].Bits; return SqlValue.Int(n / 12 * 100 + n % 12 + 1); });
            case "PERIOD_DIFF": Need(2); return Call(SqlType.BigInt, [I(0), I(1)], v => SqlValue.Int(Months(v[0].Bits) - Months(v[1].Bits)));
            case "ADDTIME" or "SUBTIME":
            {
                Need(2);
                var minus = f.Name == "SUBTIME";
                var scale = Math.Max(ScaleOf(0), ScaleOf(1));
                if (a[0].Type.IsDateTime) return Call(new SqlType(SqlTypeCode.Timestamp, -1, scale), [D(0), Span(1)], v => Shifted(v[0].Bits + (minus ? -v[1].Bits : v[1].Bits)));
                if (a[0].Type.Code == SqlTypeCode.IntervalDT) return Call(MySqlText.Time(scale), [a[0], Span(1)], v => SqlValue.Span(Math.Clamp(v[0].Bits + (minus ? -v[1].Bits : v[1].Bits), -MySqlText.MaxTime, MySqlText.MaxTime)));
                return Call(SqlType.VarChar, [T(0), Span(1)], v =>
                {
                    var by = minus ? -v[1].Bits : v[1].Bits;
                    var s = v[0].AsString;
                    if (s.IndexOf('-', Math.Min(1, s.Length)) > 0) return MySqlText.Moment(s, Stamp) is { } at && Shifted(at.Bits + by) is { IsNull: false } r ? SqlValue.Str(MySqlText.Text(r, Stamp with { Scale = r.Bits % TimeSpan.TicksPerSecond == 0 ? 0 : 6 })) : SqlValue.Null;
                    return MySqlText.Moment(s, MySqlText.Time(6)) is { } t ? SqlValue.Str(MySqlText.Clock(t.Bits + by, (t.Bits + by) % TimeSpan.TicksPerSecond == 0 ? 0 : 6)) : SqlValue.Null;
                });
            }
            case "DATE_ADD" or "DATE_SUB": return Add(f.Name == "DATE_SUB");
            case "DATE_FORMAT": Need(2); return Call(SqlType.VarChar, [D(0), T(1)], v => Format(v[0].Bits, v[1].AsString));
            case "TIME_FORMAT": Need(2); return Call(SqlType.VarChar, [Span(0), T(1)], v => Format(v[0].Bits, v[1].AsString, true));
            case "STR_TO_DATE":
            {
                Need(2);
                var type = Stamp;
                if (a[1] is XConst { Value: { Kind: Kind.String } p })
                {
                    var fraction = p.AsString.Contains("%f");
                    bool dated = p.AsString.IndexOfAnyOf("YymMcbdeDjUuVvXxaWw"), timed = p.AsString.IndexOfAnyOf("HhIikl" + "SsTrpf");
                    type = dated ? timed ? Stamp with { Scale = fraction ? 6 : 0 } : SqlType.Date : timed ? MySqlText.Time(fraction ? 6 : 0) : SqlType.Date;
                }
                var how = type;
                return new XCall(f.Name, type, [T(0), T(1)], (c, v) => Parse(v[0].AsString, v[1].AsString, how.Code == SqlTypeCode.IntervalDT) is { } t
                    ? how.Code == SqlTypeCode.Date ? SqlValue.Date(DateOnly.FromDateTime(new DateTime(t))) : how.Code == SqlTypeCode.Timestamp ? SqlValue.Timestamp(t) : SqlValue.Span(t)
                    : c.Fit == Fit.Strict ? throw Err.Make("HY000", $"'{MySqlText.Short(v[0].AsString)}' does not match '{v[1].AsString}'.").As(1411) : SqlValue.Null);
            }
            case "GET_FORMAT": return Call(SqlType.VarChar, [a[0], T(1)], v => (v[0].AsString[0], v[1].AsString.ToUpperInvariant()) switch
            {
                ('D', "USA") when v[0].AsString == "DATE" => SqlValue.Str("%m.%d.%Y"), ('D', "EUR") when v[0].AsString == "DATE" => SqlValue.Str("%d.%m.%Y"), ('D', "INTERNAL") when v[0].AsString == "DATE" => SqlValue.Str("%Y%m%d"),
                ('D', "ISO" or "JIS") when v[0].AsString == "DATE" => SqlValue.Str("%Y-%m-%d"), ('T', "USA") when v[0].AsString == "TIME" => SqlValue.Str("%h:%i:%s %p"), ('T', "EUR") when v[0].AsString == "TIME" => SqlValue.Str("%H.%i.%s"),
                ('T', "INTERNAL") when v[0].AsString == "TIME" => SqlValue.Str("%H%i%s"), ('T', "ISO" or "JIS") when v[0].AsString == "TIME" => SqlValue.Str("%H:%i:%s"),
                (_, "USA" or "EUR") => SqlValue.Str("%Y-%m-%d %H.%i.%s"), (_, "INTERNAL") => SqlValue.Str("%Y%m%d%H%i%s"), (_, "ISO" or "JIS") => SqlValue.Str("%Y-%m-%d %H:%i:%s"), _ => SqlValue.Null
            });
        }
        return null;

        void Need(int least, int most = -1)
        {
            if (most < 0) most = least;
            if (a.Length < least || a.Length > most) throw Err.Make("42000", $"{f.Name} takes {(least == most ? $"{least}" : $"{least} to {most}")} argument(s), not {a.Length}.", f.Pos).As(1582);
        }

        X T(int i) => b.TextMy(a[i]);
        X I(int i) => b.ToMy(a[i], SqlType.BigInt);
        X D(int i) => Checked(i, Stamp);
        X Span(int i) => a[i].Type.IsNumber || a[i].Type.IsString || !a[i].Type.IsDateTime ? Checked(i, MySqlText.Time(6)) : b.ToMy(a[i], MySqlText.Time(6));
        X Call(SqlType type, X[] args, Func<SqlValue[], SqlValue> g) => new XCall(f.Name, type, args, (_, v) => g(v));
        X Now(SqlType type, Func<Ctx, SqlValue[], SqlValue> g) => new XCall(f.Name + (a.Length > 0 ? $"({a[0]})" : ""), type, [], g, true, true);
        X Part(Func<DateTime, long> g) { Need(1); return Call(SqlType.BigInt, [D(0)], v => SqlValue.Int(g(new DateTime(v[0].Bits)))); }
        X Clock(Func<long, long> g) { Need(1); return Call(SqlType.BigInt, [Span(0)], v => SqlValue.Int(g(Math.Abs(v[0].Bits)))); }
        int Places(int i) => a.Length <= i ? 0 : a[i] is XConst { Value: { Kind: Kind.Integer, Bits: >= 0 and <= 6 } n } ? (int)n.Bits : throw Err.Make("42000", $"{f.Name} has at most 6 decimals.", f.Pos).As(1426);
        int ScaleOf(int i) => a[i].Type.Code is SqlTypeCode.IntervalDT or SqlTypeCode.Timestamp ? a[i].Type.Scale : a[i].Type.IsString ? a[i] is XConst { Value: { IsNull: false } s } ? MySqlText.Digits(s.AsString) : 6 : 0;

        // In a statement that changes data, a text that is no date is an error
        X Checked(int i, SqlType to)
        {
            var from = a[i].Type;
            if (!from.IsString) return b.ToMy(a[i], to);
            return new XCall("MOMENT", to, [a[i]], (c, v) => MySqlText.To(v[0], from, to, Fit.Loose, c.Zone) is { IsNull: false } at ? at : c.Fit == Fit.Strict
                ? throw Err.Make("22007", $"'{MySqlText.Short(v[0].AsString)}' is not a valid date or time.").As(1292) : SqlValue.Null);
        }

        X Add(bool minus)
        {
            var unit = ((XConst)a[2]).Value.AsString;
            var amount = unit.Contains('_') ? T(1) : unit == "SECOND" ? b.NumberMy(a[1]) : a[1].Type.IsInteger ? a[1] : b.NumberMy(a[1]);
            var clock = unit.Contains("HOUR") || unit.Contains("MINUTE") || unit.Contains("SECOND");
            var digits = unit.Contains("MICROSECOND") ? 6 : unit == "SECOND" ? amount.Type.IsFloat ? a[1] is XConst { Value: { Kind: Kind.String } n } ? MySqlText.Digits(n.AsString) : 6 : Math.Min(6, MySqlText.Scale(amount.Type)) : 0;
            var type = a[0].Type;
            if (type.Code == SqlTypeCode.IntervalDT)
            {
                if (unit is "DAY" or "WEEK" or "HOUR" or "MINUTE" or "SECOND" or "MICROSECOND" || clock)
                    return Call(MySqlText.Time(Math.Max(type.Scale, digits)), [a[0], amount], v => SqlValue.Span(Math.Clamp(v[0].Bits + (minus ? -1 : 1) * Ticks(unit, v[1]), -MySqlText.MaxTime, MySqlText.MaxTime)));
                type = Stamp with { Scale = type.Scale };
            }
            if (type.Code == SqlTypeCode.Date && !clock) return Call(type, [D(0), amount], v => Moved(v[0].Bits, unit, v[1], minus) is { IsNull: false } r ? SqlValue.Date(DateOnly.FromDateTime(new DateTime(r.Bits))) : SqlValue.Null);
            if (type.IsDateTime) return Call(new SqlType(SqlTypeCode.Timestamp, -1, Math.Max(type.Code == SqlTypeCode.Date ? 0 : type.Scale, digits)), [D(0), amount], v => Moved(v[0].Bits, unit, v[1], minus));
            // A text stays one, with a time only if there is one
            var given = T(0);
            var parsed = D(0);
            return new XCall(f.Name, SqlType.VarChar, [given, parsed, amount], (_, v) =>
            {
                if (Moved(v[1].Bits, unit, v[2], minus) is not { IsNull: false } r) return SqlValue.Null;
                var timed = clock || v[0].Kind == Kind.String && v[0].AsString.Contains(':');
                return SqlValue.Str(timed ? MySqlText.Text(r, Stamp with { Scale = r.Bits % TimeSpan.TicksPerSecond == 0 ? 0 : 6 }) : new DateTime(r.Bits).ToString("yyyy-MM-dd", Inv));
            }) { };
        }
    }

    private static bool IndexOfAnyOf(this string format, string letters)
    {
        for (var i = 0; i + 1 < format.Length; i++) if (format[i] == '%' && letters.Contains(format[++i])) return true;
        return false;
    }

    private static long At(Ctx c, bool utc, bool clock) => TimeZoneInfo.ConvertTime(clock ? DateTimeOffset.UtcNow : c.Now, utc ? TimeZoneInfo.Utc : c.Zone).DateTime.Ticks;
    private static long Cut(long ticks, int scale) => Convert.Cut(ticks, scale);
    private static long Months(long period) => (period / 100 is var y && y < 70 ? y + 2000 : y < 100 ? y + 1900 : y) * 12 + period % 100 - 1;
    private static SqlValue Shifted(long ticks) => ticks >= 0 && ticks <= DateTime.MaxValue.Ticks ? SqlValue.Timestamp(ticks) : SqlValue.Null;

    public static TimeZoneInfo? ZoneOf(string name)
    {
        if (name.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase)) return TimeZoneInfo.Utc;
        if (name.Length > 1 && name[0] is '+' or '-') return Convert.TryOffset(name, out var minutes) ? TimeZoneInfo.CreateCustomTimeZone(name, TimeSpan.FromMinutes(minutes), name, name) : null;
        return TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone : null;
    }

    private static long Extract(string unit, DateTime? d, long t)
    {
        long day = d?.Day ?? t / TimeSpan.TicksPerDay, h = t / TimeSpan.TicksPerHour % (d == null && !unit.StartsWith("DAY") ? long.MaxValue : 24), m = t / TimeSpan.TicksPerMinute % 60, s = t / TimeSpan.TicksPerSecond % 60, f = t % TimeSpan.TicksPerSecond / 10;
        return unit switch
        {
            "YEAR" => d!.Value.Year, "QUARTER" => (d!.Value.Month + 2) / 3, "MONTH" => d!.Value.Month, "WEEK" => Week(d!.Value, 0, out _), "DAY" => day, "HOUR" => h, "MINUTE" => m, "SECOND" => s, "MICROSECOND" => f,
            "YEAR_MONTH" => d!.Value.Year * 100L + d.Value.Month, "DAY_HOUR" => day * 100 + h, "DAY_MINUTE" => (day * 100 + h) * 100 + m, "DAY_SECOND" => ((day * 100 + h) * 100 + m) * 100 + s,
            "DAY_MICROSECOND" => (((day * 100 + h) * 100 + m) * 100 + s) * 1000000 + f, "HOUR_MINUTE" => h * 100 + m, "HOUR_SECOND" => (h * 100 + m) * 100 + s, "HOUR_MICROSECOND" => ((h * 100 + m) * 100 + s) * 1000000 + f,
            "MINUTE_SECOND" => m * 100 + s, "MINUTE_MICROSECOND" => (m * 100 + s) * 1000000 + f, _ => s * 1000000 + f
        };
    }

    // The time of an amount, for units that have a fixed length
    private static long Ticks(string unit, in SqlValue amount)
    {
        if (!unit.Contains('_'))
        {
            if (unit == "SECOND") return (long)(Math.Clamp(amount.AsDecimal, -1e13m, 1e13m) * TimeSpan.TicksPerSecond);
            var n = (decimal)Whole(amount);
            return (long)Math.Clamp(n * unit switch { "MICROSECOND" => 10, "MINUTE" => TimeSpan.TicksPerMinute, "HOUR" => TimeSpan.TicksPerHour, "WEEK" => TimeSpan.TicksPerDay * 7, _ => TimeSpan.TicksPerDay }, -9e18m, 9e18m);
        }
        var p = Parts(unit, amount.AsString, out var sign);
        return sign * (((p[0] * 24 + p[1]) * 60 + p[2]) * 60 + p[3]) * TimeSpan.TicksPerSecond + sign * p[4] * 10;
    }

    private static long Whole(in SqlValue v) => v.Kind == Kind.Integer ? v.Bits : (long)decimal.Round(Math.Clamp(v.AsDecimal, long.MinValue, long.MaxValue), 0, MidpointRounding.AwayFromZero);

    // '1 10:30' for DAY_MINUTE: days, hours, minutes, seconds and microseconds, of which the last ones are given
    private static long[] Parts(string unit, string text, out int sign)
    {
        sign = text.TrimStart().StartsWith('-') ? -1 : 1;
        var numbers = System.Text.RegularExpressions.Regex.Matches(text, "[0-9]+");
        string[] names = ["DAY", "HOUR", "MINUTE", "SECOND", "MICROSECOND"];
        var split = unit.IndexOf('_');
        int first = Array.IndexOf(names, unit[..split]), last = Array.IndexOf(names, unit[(split + 1)..]);
        var parts = new long[5];
        var n = Math.Min(numbers.Count, last - first + 1);
        for (var i = 0; i < n; i++)
        {
            var s = numbers[i].Value;
            // .5 are 500000 microseconds
            if (last - n + 1 + i == 4) s = s.PadRight(6, '0')[..6];
            parts[last - n + 1 + i] = long.TryParse(s, NumberStyles.None, Inv, out var x) ? x : 0;
        }
        return parts;
    }

    private static SqlValue Moved(long ticks, string unit, in SqlValue amount, bool minus)
    {
        long months;
        switch (unit)
        {
            case "MONTH": months = Whole(amount); break;
            case "QUARTER": months = Whole(amount) * 3; break;
            case "YEAR": months = Whole(amount) * 12; break;
            case "YEAR_MONTH":
                var n = System.Text.RegularExpressions.Regex.Matches(amount.AsString, "[0-9]+");
                months = n.Count == 0 ? 0 : n.Count == 1 ? long.Parse(n[0].Value, Inv) : long.Parse(n[0].Value, Inv) * 12 + long.Parse(n[1].Value, Inv);
                if (amount.AsString.TrimStart().StartsWith('-')) months = -months;
                break;
            default:
                var t = Ticks(unit, amount);
                var sum = (Int128)ticks + (minus ? -(Int128)t : t);
                return sum >= 0 && sum <= DateTime.MaxValue.Ticks ? SqlValue.Timestamp((long)sum) : SqlValue.Null;
        }
        if (Math.Abs(months) > 120000) return SqlValue.Null;
        try { return SqlValue.Timestamp(new DateTime(ticks).AddMonths((int)(minus ? -months : months)).Ticks); }
        catch (ArgumentOutOfRangeException) { return SqlValue.Null; }
    }

    private static long Between(string unit, DateTime a, DateTime b)
    {
        if (unit is "MONTH" or "QUARTER" or "YEAR")
        {
            var (x, y, sign) = a <= b ? (a, b, 1) : (b, a, -1);
            var n = (y.Year - x.Year) * 12 + y.Month - x.Month;
            if (y.Day < x.Day || y.Day == x.Day && y.TimeOfDay < x.TimeOfDay) n--;
            return sign * n / (unit == "MONTH" ? 1 : unit == "QUARTER" ? 3 : 12);
        }
        return (b.Ticks - a.Ticks) / unit switch { "MICROSECOND" => 10, "SECOND" => TimeSpan.TicksPerSecond, "MINUTE" => TimeSpan.TicksPerMinute, "HOUR" => TimeSpan.TicksPerHour, "DAY" => TimeSpan.TicksPerDay, _ => TimeSpan.TicksPerDay * 7 };
    }

    /// <summary>The week as MySQL counts it: bit 0 says that it starts on Monday, bit 1 that weeks go from 1, and bit 2 how the first is found.</summary>
    public static int Week(DateTime d, int mode, out int year)
    {
        if ((mode & 1) == 0) mode ^= 4;
        bool monday = (mode & 1) != 0, whole = (mode & 2) != 0, first = (mode & 4) != 0;
        int day = DateOnly.FromDateTime(d).DayNumber, start = new DateOnly(d.Year, 1, 1).DayNumber;
        var weekday = (start + (monday ? 0 : 1)) % 7;
        year = d.Year;
        int days;
        if (d.Month == 1 && d.Day <= 7 - weekday)
        {
            if (!whole && (first && weekday != 0 || !first && weekday >= 4)) return 0;
            whole = true;
            year--;
            days = DateTime.IsLeapYear(Math.Max(year, 1)) ? 366 : 365;
            start -= days;
            weekday = (weekday + 53 * 7 - days) % 7;
        }
        days = first && weekday != 0 || !first && weekday >= 4 ? day - (start + 7 - weekday) : day - (start - weekday);
        if (whole && days >= 52 * 7)
        {
            weekday = (weekday + (DateTime.IsLeapYear(Math.Max(year, 1)) ? 366 : 365)) % 7;
            if (!first && weekday < 4 || first && weekday == 0) { year++; return 1; }
        }
        return days / 7 + 1;
    }

    private static SqlValue Format(long ticks, string format, bool time = false)
    {
        var sb = new StringBuilder();
        var d = time ? default : new DateTime(ticks);
        var t = Math.Abs(time ? ticks : ticks % TimeSpan.TicksPerDay);
        long h = t / TimeSpan.TicksPerHour, m = t / TimeSpan.TicksPerMinute % 60, s = t / TimeSpan.TicksPerSecond % 60;
        var twelve = (h % 12 + 11) % 12 + 1;
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%' || i + 1 == format.Length) { sb.Append(format[i]); continue; }
            var c = format[++i];
            if (time && "abcDdejMmUuVvWwXxYy".Contains(c))
            {
                if (c is 'c' or 'e') sb.Append('0'); else if (c is 'd' or 'm' or 'y') sb.Append("00"); else if (c == 'Y') sb.Append("0000"); else return SqlValue.Null;
                continue;
            }
            switch (c)
            {
                case 'a': sb.Append(d.ToString("ddd", Inv)); break;
                case 'b': sb.Append(d.ToString("MMM", Inv)); break;
                case 'c': sb.Append(d.Month); break;
                case 'D': sb.Append(d.Day).Append(d.Day is 11 or 12 or 13 ? "th" : (d.Day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" }); break;
                case 'd': sb.Append(d.ToString("dd", Inv)); break;
                case 'e': sb.Append(d.Day); break;
                case 'f': sb.Append((t % TimeSpan.TicksPerSecond / 10).ToString("000000", Inv)); break;
                case 'H': sb.Append(h.ToString("00", Inv)); break;
                case 'h' or 'I': sb.Append(twelve.ToString("00", Inv)); break;
                case 'i': sb.Append(m.ToString("00", Inv)); break;
                case 'j': sb.Append(d.DayOfYear.ToString("000", Inv)); break;
                case 'k': sb.Append(h); break;
                case 'l': sb.Append(twelve); break;
                case 'M': sb.Append(d.ToString("MMMM", Inv)); break;
                case 'm': sb.Append(d.ToString("MM", Inv)); break;
                case 'p': sb.Append(h % 24 < 12 ? "AM" : "PM"); break;
                case 'r': sb.Append($"{twelve:00}:{m:00}:{s:00} {(h % 24 < 12 ? "AM" : "PM")}"); break;
                case 'S' or 's': sb.Append(s.ToString("00", Inv)); break;
                case 'T': sb.Append($"{h:00}:{m:00}:{s:00}"); break;
                case 'U': sb.Append(Week(d, 0, out _).ToString("00", Inv)); break;
                case 'u': sb.Append(Week(d, 1, out _).ToString("00", Inv)); break;
                case 'V': sb.Append(Week(d, 2, out _).ToString("00", Inv)); break;
                case 'v': sb.Append(Week(d, 3, out _).ToString("00", Inv)); break;
                case 'W': sb.Append(d.ToString("dddd", Inv)); break;
                case 'w': sb.Append((int)d.DayOfWeek); break;
                case 'X': { Week(d, 2, out var y); sb.Append(y.ToString("0000", Inv)); break; }
                case 'x': { Week(d, 3, out var y); sb.Append(y.ToString("0000", Inv)); break; }
                case 'Y': sb.Append(d.ToString("yyyy", Inv)); break;
                case 'y': sb.Append(d.ToString("yy", Inv)); break;
                default: sb.Append(c); break;
            }
        }
        return SqlValue.Str(sb.ToString());
    }

    private static readonly string[] MonthNames = Inv.DateTimeFormat.MonthNames[..12], ShortMonths = Inv.DateTimeFormat.AbbreviatedMonthNames[..12];
    private static readonly string[] DayNames = Inv.DateTimeFormat.DayNames, ShortDays = Inv.DateTimeFormat.AbbreviatedDayNames;

    // STR_TO_DATE: the ticks, or null if the text is not in that form
    private static long? Parse(string s, string format, bool time)
    {
        int i = 0, year = 0, month = 0, day = 0, dayOfYear = 0;
        long h = 0, m = 0, sec = 0, micro = 0;
        bool? afternoon = null;
        var twelve = false;
        for (var k = 0; k < format.Length; k++)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]) && !(format[k] == ' ')) i++;
            // What is missing at the end is 0
            if (i >= s.Length && !char.IsWhiteSpace(format[k])) break;
            var c = format[k];
            if (char.IsWhiteSpace(c)) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; continue; }
            if (c != '%' || k + 1 == format.Length) { if (s[i] != c) return null; i++; continue; }
            switch (c = format[++k])
            {
                case 'Y': { var from = i; if (Digits(4) is not { } y) return null; year = i - from <= 2 ? y + (y < 70 ? 2000 : 1900) : y; break; }
                case 'y': { if (Digits(2) is not { } y) return null; year = y + (y < 70 ? 2000 : 1900); break; }
                case 'm' or 'c': if (Digits(2) is not { } mo) return null; month = mo; break;
                case 'd' or 'e': if (Digits(2) is not { } dd) return null; day = dd; break;
                case 'D': if (Digits(2) is not { } dn || i + 2 > s.Length) return null; day = dn; i += 2; break;
                case 'M': if (Named(MonthNames) is not { } mn) return null; month = mn + 1; break;
                case 'b': if (Named(ShortMonths) is not { } ms) return null; month = ms + 1; break;
                case 'W': if (Named(DayNames) == null) return null; break;
                case 'a': if (Named(ShortDays) == null) return null; break;
                case 'w': if (Digits(1) == null) return null; break;
                case 'j': if (Digits(3) is not { } j) return null; dayOfYear = j; break;
                case 'H' or 'k': if (Digits(2) is not { } hh) return null; h = hh; break;
                case 'h' or 'I' or 'l': if (Digits(2) is not { } hl || hl is < 1 or > 12) return null; h = hl; twelve = true; break;
                case 'i': if (Digits(2) is not { } mi) return null; m = mi; break;
                case 'S' or 's': if (Digits(2) is not { } ss) return null; sec = ss; break;
                case 'f': { var from = i; if (Digits(6) is not { } f) return null; micro = f; for (var n = i - from; n < 6; n++) micro *= 10; break; }
                case 'p':
                    if (i + 2 > s.Length) return null;
                    var half = s[i..(i + 2)].ToUpperInvariant();
                    if (half is not ("AM" or "PM")) return null;
                    afternoon = half == "PM";
                    i += 2;
                    break;
                case 'T' or 'r':
                    if (Digits(2) is not { } th || !Skip(':') || Digits(2) is not { } tm || !Skip(':') || Digits(2) is not { } ts) return null;
                    (h, m, sec) = (th, tm, ts);
                    if (c == 'r') { twelve = true; while (i < s.Length && s[i] == ' ') i++; if (i + 2 > s.Length) return null; afternoon = char.ToUpperInvariant(s[i]) == 'P'; i += 2; }
                    break;
                case '%': if (!Skip('%')) return null; break;
                default: return null;
            }
        }
        if (twelve) h = h % 12 + (afternoon == true ? 12 : 0);
        if (h > (time ? 838 : 23) || m > 59 || sec > 59) return null;
        var clock = ((h * 60 + m) * 60 + sec) * TimeSpan.TicksPerSecond + micro * 10;
        if (time) return clock;
        if (dayOfYear > 0 && year > 0 && month == 0) return new DateTime(year, 1, 1).AddDays(dayOfYear - 1).Ticks + clock;
        if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day).Ticks + clock;

        int? Digits(int most)
        {
            var from = i;
            while (i < s.Length && i - from < most && char.IsAsciiDigit(s[i])) i++;
            return i == from ? null : int.Parse(s.AsSpan(from, i - from), Inv);
        }

        bool Skip(char c) { if (i >= s.Length || s[i] != c) return false; i++; return true; }

        int? Named(string[] names)
        {
            for (var n = 0; n < names.Length; n++) if (s.AsSpan(i).StartsWith(names[n], StringComparison.OrdinalIgnoreCase)) { i += names[n].Length; return n; }
            return null;
        }
    }
}
