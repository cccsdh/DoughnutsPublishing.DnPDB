using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Dates and times as DuckDB reads them.</summary>
internal static class DuckDbDates
{
    /// <summary>What a timestamp keeps: whole seconds and milliseconds are rounded, and microseconds cut off.</summary>
    public static long Fit(long ticks, int scale)
    {
        if (scale >= 7) return ticks;
        if (scale == 6) return ticks - ticks % 10;
        var unit = scale == 0 ? TimeSpan.TicksPerSecond : TimeSpan.TicksPerMillisecond;
        return (ticks + unit / 2) / unit * unit;
    }

    public static SqlValue Read(string s, SqlType to, TimeZoneInfo? zone)
    {
        var i = 0;
        Blank();
        if (to.Code == SqlTypeCode.Time)
        {
            if (Clock() is not { } time) throw Err.Make("22007", $"Conversion Error: time field value out of range: \"{s}\", expected format is ([YYYY-MM-DD ]HH:MM:SS[.MS])");
            Blank();
            return i == s.Length && time <= TimeSpan.TicksPerDay ? SqlValue.Time(Math.Min(time - time % 10, TimeSpan.TicksPerDay - 1)) : throw Err.Make("22007", $"Conversion Error: time field value out of range: \"{s}\", expected format is ([YYYY-MM-DD ]HH:MM:SS[.MS])");
        }
        var word = s.Trim().ToLowerInvariant();
        if (word is "infinity" or "-infinity" or "inf" or "-inf") throw Err.Unsupported("An infinite date");
        if (word == "epoch") return Of(DateTime.UnixEpoch.Ticks, false);
        if (Day() is not { } day) throw Bad("invalid");
        var date = to.Code == SqlTypeCode.Date;
        if (i == s.Length || s.AsSpan(i).IsWhiteSpace()) return Of(day * TimeSpan.TicksPerDay, true);
        if (s[i] is not (' ' or 'T')) throw Bad("invalid");
        i++;
        Blank();
        if (Clock() is not { } at || at > TimeSpan.TicksPerDay) throw Bad("range");
        var ticks = day * TimeSpan.TicksPerDay + at;
        Blank();
        if (i == s.Length) return Of(ticks, true);
        // A zone. TIMESTAMP reads it, and does nothing with it.
        var rest = s[i..].Trim();
        if (rest is "Z" or "z" || rest.Equals("UTC", StringComparison.OrdinalIgnoreCase)) return Of(ticks, false);
        if (rest[0] is '+' or '-')
        {
            if (Offset(rest) is not { } minutes) throw Bad("range");
            return to.Code == SqlTypeCode.TimestampTz ? Of(ticks - minutes * TimeSpan.TicksPerMinute, false) : Of(ticks, false);
        }
        if (PostgreSqlDates.Zone(rest) is not { } named) throw to.Code == SqlTypeCode.TimestampTz ? Err.Make("22007", $"Not implemented Error: Unknown TimeZone '{rest}'!") : Bad("range");
        return to.Code == SqlTypeCode.TimestampTz ? PostgreSqlText.FromLocal(ticks, named) : Of(ticks, false);

        SqlValue Of(long t, bool local) => t is < 0 or >= 3155378976000000000 ? throw Bad("range") : to.Code switch
        {
            SqlTypeCode.Date => SqlValue.Date(DateOnly.FromDateTime(new DateTime(t))),
            SqlTypeCode.TimestampTz => local ? PostgreSqlText.FromLocal(t - t % 10, zone) : SqlValue.TimestampTz(t - t % 10, 0),
            _ => SqlValue.Timestamp(Fit(t, to.Scale))
        };

        DnpDbException Bad(string why) => Err.Make("22007", date_() ? why == "invalid" ? $"Conversion Error: invalid date field format: \"{s}\", expected format is (YYYY-MM-DD)" : $"Conversion Error: date field value out of range: \"{s}\""
            : why == "invalid" ? $"Conversion Error: invalid timestamp field format: \"{s}\", expected format is (YYYY-MM-DD HH:MM[:SS[.US]][±HH[:MM[:SS]]| ZONE])" : $"Conversion Error: timestamp field value out of range: \"{s}\"");
        bool date_() => to.Code == SqlTypeCode.Date;

        void Blank() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        int? Number(int most)
        {
            int n = 0, from = i;
            while (i < s.Length && char.IsAsciiDigit(s[i]) && i - from < most) n = n * 10 + (s[i++] - '0');
            return i == from ? null : n;
        }

        long? Day()
        {
            if (Number(6) is not { } y || i >= s.Length || s[i] is not ('-' or '/' or '\\' or ' ')) return null;
            var separator = s[i++];
            if (Number(2) is not { } m || i >= s.Length || s[i] != separator) return null;
            i++;
            if (Number(2) is not { } d || i < s.Length && char.IsAsciiDigit(s[i])) return null;
            return y is >= 1 and <= 9999 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, d).DayNumber : throw Bad("range");
        }

        long? Clock()
        {
            if (Number(2) is not { } h || i >= s.Length || s[i] != ':') return null;
            i++;
            if (Number(2) is not { } m) return null;
            long second = 0, fraction = 0;
            if (i < s.Length && s[i] == ':')
            {
                i++;
                if (Number(2) is not { } sec) return null;
                second = sec;
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    var unit = TimeSpan.TicksPerSecond / 10;
                    for (; i < s.Length && char.IsAsciiDigit(s[i]); i++, unit /= 10) fraction += (s[i] - '0') * unit;
                }
            }
            return h > 24 || m > 59 || second > 59 ? null : h * TimeSpan.TicksPerHour + m * TimeSpan.TicksPerMinute + second * TimeSpan.TicksPerSecond + fraction;
        }
    }

    // +02, +02:30, +0230
    private static int? Offset(string s)
    {
        var digits = s[1..].Replace(":", "");
        if (digits.Length is not (1 or 2 or 4) || !digits.All(char.IsAsciiDigit)) return null;
        var n = int.Parse(digits, CultureInfo.InvariantCulture);
        var minutes = digits.Length <= 2 ? n * 60 : n / 100 * 60 + n % 100;
        return s[0] == '-' ? -minutes : minutes;
    }
}
