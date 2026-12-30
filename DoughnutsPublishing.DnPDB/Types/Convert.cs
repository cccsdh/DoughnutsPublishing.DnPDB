using System.Globalization;
using System.Text;
using System.Text.Json;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Casts, stores and text forms of values.</summary>
internal static class Convert
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>An explicit CAST: strings are cut to length.</summary>
    public static SqlValue Cast(in SqlValue v, SqlType to, SqlType? from = null, TimeZoneInfo? zone = null) => To(v, to, from, zone, false, null);

    /// <summary>A value on its way into a column: strings that are too long are errors.</summary>
    public static SqlValue Store(in SqlValue v, SqlType to, string column, TimeZoneInfo? zone = null)
    {
        if (v.IsNull) return v;
        switch (to.Code)
        {
            case SqlTypeCode.BigInt when v.Kind == Kind.Integer:
            case SqlTypeCode.Integer when v.Kind == Kind.Integer && v.Bits == (int)v.Bits:
            case SqlTypeCode.VarChar or SqlTypeCode.Clob when v.Kind == Kind.String && (to.Length < 0 || v.AsString.Length <= to.Length):
            case SqlTypeCode.Boolean when v.Kind == Kind.Boolean:
            // The binder made them what they have to be
            case SqlTypeCode.Interval or SqlTypeCode.Array or SqlTypeCode.Enum when v.Kind is Kind.Interval or Kind.Array or Kind.Enum:
                return v;
        }
        return To(v, to, null, zone, true, column);
    }

    private static SqlValue To(in SqlValue v, SqlType to, SqlType? from, TimeZoneInfo? zone, bool store, string? column)
    {
        if (v.IsNull) return v;
        switch (to.Code)
        {
            case SqlTypeCode.Null: return v;
            case SqlTypeCode.Boolean:
                if (v.Kind == Kind.Boolean) return v;
                if (v.Kind == Kind.String)
                {
                    var s = v.AsString.Trim();
                    if (s.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return SqlValue.True;
                    if (s.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return SqlValue.False;
                    if (s.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase)) return SqlValue.Null;
                    throw Bad(s, to, column);
                }
                // Not in ISO, but the only way to read a boolean out of BITAND and the like
                if (v.Kind == Kind.Integer) return SqlValue.Bool(v.Bits != 0);
                break;
            case SqlTypeCode.TinyInt: return to.Variant == Variant.Byte ? Whole(v, 0, 255, to, column) : Whole(v, sbyte.MinValue, sbyte.MaxValue, to, column);
            case SqlTypeCode.SmallInt: return Whole(v, short.MinValue, short.MaxValue, to, column);
            case SqlTypeCode.Integer: return Whole(v, int.MinValue, int.MaxValue, to, column);
            case SqlTypeCode.BigInt: return Whole(v, long.MinValue, long.MaxValue, to, column);
            case SqlTypeCode.Numeric or SqlTypeCode.DecFloat: return Number(v, to, column, from);
            case SqlTypeCode.Real or SqlTypeCode.Double:
                double d;
                if (v.Kind is Kind.Integer or Kind.Decimal or Kind.Double) d = v.AsDouble;
                else if (v.Kind == Kind.String) d = double.TryParse(v.AsString, NumberStyles.Float, Inv, out var parsed) ? parsed : throw Bad(v.AsString, to, column);
                else break;
                if (to.Code == SqlTypeCode.Real)
                {
                    var f = (float)d;
                    if (float.IsInfinity(f) && !double.IsInfinity(d)) throw Range(d.ToString(Inv), to, column);
                    d = f;
                }
                return SqlValue.Dbl(d);
            case SqlTypeCode.Char or SqlTypeCode.VarChar or SqlTypeCode.Clob:
                if (store && v.Kind != Kind.String && v.Kind is Kind.Binary) break;
                var text = v.Kind == Kind.String ? v.AsString : ToText(v, from);
                if (to.Length >= 0 && text.Length > to.Length)
                {
                    if (store && text.AsSpan(to.Length).TrimEnd(' ').Length > 0 || v.Kind != Kind.String)
                        throw Err.Make("22001", $"The value{For(column)} is too long for {to}: '{Short(text)}' has {text.Length} characters.");
                    text = text[..to.Length];
                }
                if (to.Code == SqlTypeCode.Char && text.Length < to.Length) text = text.PadRight(to.Length);
                return v.Kind == Kind.String && ReferenceEquals(text, v.AsString) ? v : SqlValue.Str(text);
            case SqlTypeCode.Binary or SqlTypeCode.VarBinary or SqlTypeCode.Blob:
                byte[] bytes;
                if (v.Kind == Kind.Binary) bytes = v.AsBytes;
                else if (v.Kind == Kind.Uuid) bytes = v.AsGuid.ToByteArray(bigEndian: true);
                else break;
                if (to.Length >= 0 && bytes.Length > to.Length)
                {
                    if (store) throw Err.Make("22001", $"The value{For(column)} is too long for {to}: it has {bytes.Length} bytes.");
                    bytes = bytes[..to.Length];
                }
                if (to.Code == SqlTypeCode.Binary && bytes.Length < to.Length) Array.Resize(ref bytes, to.Length);
                return ReferenceEquals(bytes, v.Kind == Kind.Binary ? v.AsBytes : null) ? v : SqlValue.Bytes(bytes);
            case SqlTypeCode.Date:
                if (v.Kind == Kind.Date) return v;
                if (v.Kind == Kind.Timestamp) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(v.Bits)));
                if (v.Kind == Kind.TimestampTz) return SqlValue.Date(DateOnly.FromDateTime(new DateTime(v.LocalTicks)));
                if (v.Kind == Kind.String) return TryDate(v.AsString, out var date) ? date : throw Bad(v.AsString, to, column);
                break;
            case SqlTypeCode.Time:
                if (v.Kind == Kind.Time) return SqlValue.Time(Cut(v.Bits, to.Scale));
                if (v.Kind == Kind.Timestamp) return SqlValue.Time(Cut(v.Bits % TimeSpan.TicksPerDay, to.Scale));
                if (v.Kind == Kind.TimestampTz) return SqlValue.Time(Cut(v.LocalTicks % TimeSpan.TicksPerDay, to.Scale));
                if (v.Kind == Kind.String) return TryTime(v.AsString.Trim(), out var ticks) ? SqlValue.Time(Cut(ticks, to.Scale)) : throw Bad(v.AsString, to, column);
                break;
            case SqlTypeCode.Timestamp:
                if (v.Kind == Kind.Timestamp) return to.Scale >= 7 ? v : SqlValue.Timestamp(Cut(v.Bits, to.Scale));
                if (v.Kind == Kind.Date) return SqlValue.Timestamp(v.Bits * TimeSpan.TicksPerDay);
                if (v.Kind == Kind.TimestampTz) return SqlValue.Timestamp(Cut(v.LocalTicks, to.Scale));
                if (v.Kind == Kind.Time) return SqlValue.Timestamp(DateTime.Today.Ticks + Cut(v.Bits, to.Scale));
                if (v.Kind == Kind.String) return TryTimestamp(v.AsString, out var ts, out _) ? SqlValue.Timestamp(Cut(ts, to.Scale)) : throw Bad(v.AsString, to, column);
                break;
            case SqlTypeCode.TimestampTz:
                if (v.Kind == Kind.TimestampTz) return to.Scale >= 7 ? v : SqlValue.TimestampTz(Cut(v.Bits, to.Scale), v.OffsetMinutes);
                if (v.Kind is Kind.Timestamp or Kind.Date) return FromLocal(Cut(v.Kind == Kind.Date ? v.Bits * TimeSpan.TicksPerDay : v.Bits, to.Scale), zone);
                if (v.Kind == Kind.String)
                {
                    if (!TryTimestamp(v.AsString, out var local, out var offset)) throw Bad(v.AsString, to, column);
                    local = Cut(local, to.Scale);
                    return offset is { } o ? SqlValue.TimestampTz(local - o * TimeSpan.TicksPerMinute, o) : FromLocal(local, zone);
                }
                break;
            case SqlTypeCode.IntervalYM:
                if (v.Kind == Kind.IntervalYM) return SqlValue.Months(to.To == IntervalField.Year ? v.Bits / 12 * 12 : v.Bits);
                if (v.Kind == Kind.Integer && to.From == to.To) return SqlValue.Months(to.From == IntervalField.Year ? checked(v.Bits * 12) : v.Bits);
                if (v.Kind == Kind.String) return Interval(v.AsString, to) ?? throw Bad(v.AsString, to, column);
                break;
            case SqlTypeCode.IntervalDT:
                if (v.Kind == Kind.IntervalDT) return CheckInterval(SqlValue.Span(CutInterval(v.Bits, to)), to);
                if (v.Kind is Kind.Integer or Kind.Decimal && to.From == to.To) return CheckInterval(SqlValue.Span((long)(v.AsDecimal * Unit(to.From))), to);
                if (v.Kind == Kind.String) return Interval(v.AsString, to) ?? throw Bad(v.AsString, to, column);
                break;
            case SqlTypeCode.Uuid:
                if (v.Kind == Kind.Uuid) return v;
                if (v.Kind == Kind.String) return Guid.TryParse(v.AsString, out var guid) ? SqlValue.Uuid(guid) : throw Bad(v.AsString, to, column);
                if (v.Kind == Kind.Binary && v.AsBytes.Length == 16) return SqlValue.Uuid(new Guid(v.AsBytes, bigEndian: true));
                break;
            case SqlTypeCode.Json:
                if (v.Kind == Kind.Json) return v;
                if (v.Kind != Kind.String) return SqlValue.Json(ToJson(v));
                try { using var _ = JsonDocument.Parse(v.AsString); }
                catch (JsonException) { throw Err.Make("22032", $"The value{For(column)} is not JSON: '{Short(v.AsString)}'."); }
                return SqlValue.Json(v.AsString);
        }
        throw Err.Make("42846", $"Cannot convert {v.Kind} to {to}{(column == null ? "" : $" for column \"{column}\"")}.");
    }

    /// <summary>Whether a cast between two types can work at all.</summary>
    public static bool CanCast(SqlType from, SqlType to)
    {
        if (from.IsNull || to.IsNull || from.Code == to.Code || to.IsString && !from.IsBinary || to.Code == SqlTypeCode.Json && !from.IsBinary) return true;
        if (from.IsString) return !to.IsBinary;
        if (from.IsNumber) return to.IsNumber || to.IsInterval && to.From == to.To && !from.IsFloat || to.Code == SqlTypeCode.Boolean && from.IsInteger;
        if (from.IsBinary) return to.IsBinary || to.Code == SqlTypeCode.Uuid;
        if (from.Code == SqlTypeCode.Uuid) return to.IsBinary;
        if (from.Code == SqlTypeCode.Time) return to.Code == SqlTypeCode.Timestamp;
        if (from.Code == SqlTypeCode.Date) return to.Code is SqlTypeCode.Timestamp or SqlTypeCode.TimestampTz;
        return from.IsDateTime && to.IsDateTime || from.IsInterval && to.IsNumber && from.From == from.To;
    }

    /// <summary>Whether ISO lets a value of one type be stored in a column of another without a cast.</summary>
    public static bool CanAssign(SqlType from, SqlType to)
    {
        if (from.IsNull || from.Code == to.Code) return true;
        if (from.IsNumber && to.IsNumber || from.IsString && (to.IsString || to.Code == SqlTypeCode.Json) || from.IsBinary && to.IsBinary) return true;
        if (from.Code == SqlTypeCode.Json) return to.IsString;
        return from.IsDateTime && to.IsDateTime && CanCast(from, to);
    }

    private static SqlValue Whole(in SqlValue v, long min, long max, SqlType to, string? column)
    {
        long n;
        switch (v.Kind)
        {
            case Kind.Integer: n = v.Bits; break;
            case Kind.Decimal or Kind.Double:
                if (v.Kind == Kind.Double && !(Math.Abs(v.AsDouble) < 9.3e18)) throw Range(ToText(v, null), to, column);
                var whole = decimal.Truncate(v.AsDecimal);
                if (whole < min || whole > max) throw Range(ToText(v, null), to, column);
                return SqlValue.Int((long)whole);
            case Kind.String:
                if (!decimal.TryParse(v.AsString, NumberStyles.Float, Inv, out var parsed)) throw Bad(v.AsString, to, column);
                if (parsed < min || parsed > max) throw Range(v.AsString, to, column);
                n = (long)parsed;
                break;
            case Kind.Boolean: throw Err.Make("42846", $"Cannot convert BOOLEAN to {to}. Use CASE.");
            case Kind.IntervalYM: n = to.Length == -2 ? v.Bits : v.Bits; break;
            case Kind.IntervalDT: n = v.Bits / TimeSpan.TicksPerSecond; break;
            default: throw Err.Make("42846", $"Cannot convert {v.Kind} to {to}.");
        }
        if (n < min || n > max) throw Range(n.ToString(Inv), to, column);
        return SqlValue.Int(n);
    }

    private static SqlValue Number(in SqlValue v, SqlType to, string? column, SqlType? from)
    {
        decimal d;
        // A REAL has about 7 digits; as a DOUBLE PRECISION it would show more that mean nothing
        if (v.Kind == Kind.Double && from?.Code == SqlTypeCode.Real && Math.Abs(v.AsDouble) < 7.9e28) d = (decimal)(float)v.AsDouble;
        else if (v.Kind is Kind.Integer or Kind.Decimal or Kind.Double) d = v.AsDecimal;
        else if (v.Kind == Kind.String) d = decimal.TryParse(v.AsString, NumberStyles.Float, Inv, out var parsed) ? parsed : throw Bad(v.AsString, to, column);
        else throw Err.Make("42846", $"Cannot convert {v.Kind} to {to}.");
        if (to.Code == SqlTypeCode.Numeric && to.Length >= 0)
        {
            d = Rescale(d, Math.Min(to.Scale, SqlType.MaxPrecision));
            if (to.Variant == Variant.SmallMoney && Math.Abs(d) > 214748.3647m) throw Range(d.ToString(Inv), to, column);
            if (to.Length - to.Scale <= SqlType.MaxPrecision && Math.Abs(d) >= Power10(to.Length - to.Scale)) throw Range(d.ToString(Inv), to, column);
        }
        return SqlValue.Dec(d);
    }

    private static readonly decimal[] Powers = Enumerable.Range(0, 29).Select(i => decimal.Parse("1" + new string('0', i), Inv)).ToArray();
    private static readonly decimal[] Zeros = Enumerable.Range(0, 29).Select(i => new decimal(0, 0, 0, false, (byte)i)).ToArray();
    public static decimal Power10(int n) => Powers[n];

    /// <summary>Rounds to a number of decimals, halves away from zero, and shows exactly that many.</summary>
    public static decimal Rescale(decimal d, int scale)
    {
        if (d.Scale == scale) return d;
        if (d.Scale > scale) return decimal.Round(d, scale, MidpointRounding.AwayFromZero) is var r && r.Scale == scale ? r : r + Zeros[scale];
        return d + Zeros[scale];
    }

    private static string For(string? column) => column == null ? "" : $" for column \"{column}\"";
    private static string Short(string s) => s.Length <= 40 ? s : s[..40] + "...";
    private static DnpDbException Range(string v, SqlType to, string? column) => Err.Make("22003", $"{v} is out of range{For(column)} of type {to}.");
    private static DnpDbException Bad(string v, SqlType to, string? column) =>
        Err.Make(to.IsDateTime ? "22007" : to.IsInterval ? "22007" : "22018", $"'{Short(v)}' is not a valid {to}{For(column)}.");

    // ---- Dates and times

    public static SqlValue ToZone(in SqlValue v, TimeZoneInfo? zone) =>
        SqlValue.TimestampTz(v.Bits, (int)(zone ?? TimeZoneInfo.Local).GetUtcOffset(new DateTime(v.Bits, DateTimeKind.Utc)).TotalMinutes);

    public static SqlValue FromLocal(long ticks, TimeZoneInfo? zone)
    {
        var offset = (int)(zone ?? TimeZoneInfo.Local).GetUtcOffset(new DateTime(ticks, DateTimeKind.Unspecified)).TotalMinutes;
        return SqlValue.TimestampTz(ticks - offset * TimeSpan.TicksPerMinute, offset);
    }

    private static readonly long[] FractionUnits = [10_000_000, 1_000_000, 100_000, 10_000, 1_000, 100, 10, 1];
    public static long Cut(long ticks, int scale) => scale >= 7 ? ticks : ticks - ticks % FractionUnits[scale];

    public static long Unit(IntervalField f) => f switch
    {
        IntervalField.Day => TimeSpan.TicksPerDay,
        IntervalField.Hour => TimeSpan.TicksPerHour,
        IntervalField.Minute => TimeSpan.TicksPerMinute,
        _ => TimeSpan.TicksPerSecond
    };

    private static long CutInterval(long ticks, SqlType to) => to.To == IntervalField.Second ? Cut(ticks, to.Scale) : ticks - ticks % Unit(to.To);

    private static SqlValue CheckInterval(SqlValue v, SqlType to)
    {
        if (to.Length < 18 && Math.Abs(v.Bits / Unit(to.From)) >= (long)Math.Pow(10, to.Length)) throw Err.Make("22015", $"The interval has more than {to.Length} digits in {to.From.ToString().ToUpperInvariant()}.");
        return v;
    }

    public static bool TryDate(string s, out SqlValue v)
    {
        var ok = DateOnly.TryParseExact(s.Trim(), "yyyy-M-d", Inv, DateTimeStyles.None, out var d);
        v = ok ? SqlValue.Date(d) : default;
        return ok;
    }

    public static bool TryTime(ReadOnlySpan<char> s, out long ticks)
    {
        ticks = 0;
        var dot = s.IndexOf('.');
        var fraction = dot < 0 ? default : s[(dot + 1)..];
        var main = dot < 0 ? s : s[..dot];
        if (!TimeOnly.TryParseExact(main, ["H:m:s", "H:m"], Inv, DateTimeStyles.None, out var t) || !TryFraction(fraction, out var f)) return false;
        ticks = t.Ticks + f;
        return true;
    }

    private static bool TryFraction(ReadOnlySpan<char> digits, out long ticks)
    {
        ticks = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            if (!char.IsAsciiDigit(digits[i])) return false;
            if (i < 7) ticks = ticks * 10 + (digits[i] - '0');
        }
        for (var i = digits.Length; i < 7; i++) ticks *= 10;
        return true;
    }

    public static bool TryTimestamp(string text, out long ticks, out int? offset)
    {
        ticks = 0;
        offset = null;
        var s = text.AsSpan().Trim();
        var split = s.IndexOfAny(' ', 'T');
        if (!TryDate((split < 0 ? s : s[..split]).ToString(), out var date)) return false;
        ticks = date.Bits * TimeSpan.TicksPerDay;
        if (split < 0) return true;
        var rest = s[(split + 1)..].Trim();
        if (rest.EndsWith("Z")) { offset = 0; rest = rest[..^1]; }
        else if (rest.LastIndexOfAny('+', '-') is var sign and > 0)
        {
            if (!TryOffset(rest[sign..], out var minutes)) return false;
            offset = minutes;
            rest = rest[..sign].TrimEnd();
        }
        if (!TryTime(rest, out var time)) return false;
        ticks += time;
        return true;
    }

    public static bool TryOffset(ReadOnlySpan<char> s, out int minutes)
    {
        minutes = 0;
        var negative = s[0] == '-';
        if (s[0] is '+' or '-') s = s[1..];
        var colon = s.IndexOf(':');
        if (!int.TryParse(colon < 0 ? s : s[..colon], NumberStyles.None, Inv, out var h)) return false;
        var m = 0;
        if (colon >= 0 && !int.TryParse(s[(colon + 1)..], NumberStyles.None, Inv, out m)) return false;
        if (h > 14 || m > 59) return false;
        minutes = (h * 60 + m) * (negative ? -1 : 1);
        return true;
    }

    /// <summary>Reads what stands between the quotes of an interval literal.</summary>
    public static SqlValue? Interval(string text, SqlType type)
    {
        var s = text.Trim();
        // The whole literal is accepted too, so that a value turned into text can be turned back
        if (s.StartsWith("INTERVAL", StringComparison.OrdinalIgnoreCase))
        {
            int open = s.IndexOf('\''), close = s.LastIndexOf('\'');
            if (close <= open) return null;
            var before = s[8..open].Trim();
            s = before + s[(open + 1)..close];
        }
        var negative = false;
        while (s.Length > 0 && s[0] is '+' or '-')
        {
            negative ^= s[0] == '-';
            s = s[1..].TrimStart();
        }
        long total = 0;
        var parts = s.Split([' ', ':', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != type.To - type.From + 1) return null;
        for (var i = 0; i < parts.Length; i++)
        {
            var field = (IntervalField)((int)type.From + i);
            var part = parts[i];
            long fraction = 0;
            if (field == IntervalField.Second && part.IndexOf('.') is var dot and >= 0)
            {
                if (!TryFraction(part.AsSpan(dot + 1), out fraction)) return null;
                part = part[..dot];
            }
            if (!long.TryParse(part, NumberStyles.None, Inv, out var n)) return null;
            if (i > 0 && n >= field switch { IntervalField.Month => 12, IntervalField.Hour => 24, _ => 60 }) return null;
            total += type.Code == SqlTypeCode.IntervalYM ? field == IntervalField.Year ? n * 12 : n : checked(n * Unit(field)) + fraction;
        }
        if (negative) total = -total;
        return type.Code == SqlTypeCode.IntervalYM ? SqlValue.Months(total) : CheckInterval(SqlValue.Span(Cut(total, type.Scale)), type);
    }

    // ---- Text

    public static string ToText(in SqlValue v, SqlType? type)
    {
        switch (v.Kind)
        {
            case Kind.Null: return "";
            case Kind.Boolean: return v.IsTrue ? "TRUE" : "FALSE";
            case Kind.Integer: return v.Bits.ToString(Inv);
            case Kind.Decimal: return v.AsDecimal.ToString(Inv);
            case Kind.Double: return type?.Code == SqlTypeCode.Real ? ((float)v.AsDouble).ToString("R", Inv) : v.AsDouble.ToString("R", Inv);
            case Kind.String or Kind.Json: return v.AsString;
            case Kind.Binary: return System.Convert.ToHexString(v.AsBytes);
            case Kind.Date: return v.AsDate.ToString("yyyy-MM-dd", Inv);
            case Kind.Time: return Clock(v.Bits, type);
            case Kind.Timestamp: return Stamp(v.Bits, type);
            case Kind.TimestampTz: return Stamp(v.LocalTicks, type) + Offset(v.OffsetMinutes);
            case Kind.Uuid: return v.AsGuid.ToString();
            case Kind.IntervalYM: return IntervalText(v, type ?? SqlType.YearToMonth);
            default: return IntervalText(v, type ?? SqlType.DayToSecond);
        }
    }

    public static string Offset(int minutes) => $"{(minutes < 0 ? '-' : '+')}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}";
    private static string Stamp(long ticks, SqlType? type) => new DateTime(ticks).ToString("yyyy-MM-dd ", Inv) + Clock(ticks % TimeSpan.TicksPerDay, type);

    private static string Clock(long ticks, SqlType? type)
    {
        var text = new TimeOnly(ticks).ToString("HH:mm:ss", Inv);
        return text + Fraction(ticks % TimeSpan.TicksPerSecond, type?.Scale);
    }

    // Without a declared scale, only the digits that matter
    private static string Fraction(long ticks, int? scale)
    {
        var digits = ticks.ToString("0000000", Inv);
        digits = scale is { } n ? digits[..Math.Min(n, 7)] : digits.TrimEnd('0');
        return digits.Length == 0 ? "" : "." + digits;
    }

    public static string IntervalText(in SqlValue v, SqlType type)
    {
        var sb = new StringBuilder(v.Bits < 0 ? "-" : "");
        var rest = Math.Abs(v.Bits);
        for (var f = type.From; f <= type.To; f++)
        {
            if (f > type.From) sb.Append(f switch { IntervalField.Month => '-', IntervalField.Hour => ' ', _ => ':' });
            var unit = f switch { IntervalField.Year => 12, IntervalField.Month => 1, _ => Unit(f) };
            var n = rest / unit;
            rest %= unit;
            sb.Append(n.ToString(f > type.From && type.Code == SqlTypeCode.IntervalDT ? "00" : "0", Inv));
            if (f == IntervalField.Second) sb.Append(Fraction(rest, null));
        }
        return sb.ToString();
    }

    /// <summary>A value as a JSON fragment.</summary>
    public static string ToJson(in SqlValue v) => v.Kind switch
    {
        Kind.Null => "null",
        Kind.Boolean => v.IsTrue ? "true" : "false",
        Kind.Integer or Kind.Decimal or Kind.Double => ToText(v, null),
        Kind.Json => v.AsString,
        Kind.Timestamp or Kind.TimestampTz => $"\"{ToText(v, null).Replace(' ', 'T')}\"",
        _ => "\"" + JsonEncodedText.Encode(ToText(v, null), System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\""
    };
}
