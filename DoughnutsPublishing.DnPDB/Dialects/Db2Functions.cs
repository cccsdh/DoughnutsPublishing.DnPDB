using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions that Db2 has and ISO SQL does not, or that do something else there. What is not here is in <see cref="Functions"/>.</summary>
internal static class Db2Functions
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- NULL and choices
            case "VALUE" or "NVL" or "IFNULL": return Again("COALESCE");
            case "NVL2":
            {
                Need(3);
                var both = b.Unify([a[1], a[2]], f.Pos, out var type);
                return new XCase([(XUnary.IsNull(a[0], true), both[0])], both[1], type);
            }
            case "DECODE":
            {
                Need(3, int.MaxValue);
                // The results, and at the end the one for everything else
                var results = b.Unify([.. a.Skip(1).Where((_, i) => i % 2 == 1), .. a.Length % 2 == 0 ? new[] { a[^1] } : []], f.Pos, out var type);
                var branches = new List<(X, X)>();
                for (var i = 1; i + 1 < a.Length; i += 2) branches.Add((b.Same(a[0], a[i], f.Pos), results[(i - 1) / 2]));
                return new XCase([.. branches], a.Length % 2 == 0 ? results[^1] : null, type);
            }

            // ---- Strings
            case "REPLACE" when a.Length == 2: return Functions.Bind(b, f, [.. a, new XConst(SqlValue.Str(""), SqlType.VarChar)]);
            case "REGEXP_LIKE" or "REGEXP_REPLACE" or "REGEXP_SUBSTR" or "REGEXP_EXTRACT" or "REGEXP_COUNT" or "REGEXP_MATCH_COUNT" or "REGEXP_INSTR": return RegularExpression();
            case "UCASE": return Again("UPPER");
            case "TRANSLATE" when a.Length == 1: return Again("UPPER");
            case "LCASE": return Again("LOWER");
            case "CHARACTER_LENGTH": return Again("CHAR_LENGTH");
            case "SUBSTR":
            {
                Need(2, 3);
                Number(1);
                if (a.Length > 2) Number(2);
                if (a[0].Type.IsBinary) return Again("SUBSTRING");
                Text(0);
                var max = a[0].Type.Length;
                return Call(new SqlType(SqlTypeCode.VarChar, a[0].Type.Length), v =>
                {
                    var (s, from) = (v[0].AsString, Whole(v[1]));
                    var limit = max < 0 ? int.MaxValue : max;
                    if (from < 1 || from > Math.Max(limit, 1)) throw Out("start", from);
                    if (v.Length < 3) return SqlValue.Str(from > s.Length ? "" : s[(int)(from - 1)..]);
                    var n = Whole(v[2]);
                    if (n < 0 || from + n - 1 > limit) throw Out("length", n);
                    // The part always exists: blanks fill up what the string does not have
                    var part = from > s.Length ? "" : s.Substring((int)from - 1, (int)Math.Min(n, s.Length - from + 1));
                    return SqlValue.Str(part.PadRight((int)n));
                });
                static DnpDbException Out(string what, long n) => Err.Make("22011", $"SUBSTR cannot have the {what} {n} here. SUBSTRING and LEFT take any.");
            }
            case "LEFT" or "RIGHT":
            {
                Need(2, 3);
                Text(0);
                Number(1);
                var left = f.Name == "LEFT";
                return Call(SqlType.VarChar, v =>
                {
                    var (s, n) = (v[0].AsString, Count(v[1], 1));
                    return SqlValue.Str(n > s.Length ? s.PadRight(n) : left ? s[..n] : s[^n..]);
                });
            }
            case "LENGTH":
            {
                Need(1, 2);
                var unit = a.Length > 1 ? Constant(1) : "OCTETS";
                var t = a[0].Type;
                if (t.IsString || t.IsNull) return Call(SqlType.Integer, v => SqlValue.Int(unit switch
                {
                    "CODEUNITS16" => v[0].AsString.Length,
                    "CODEUNITS32" => v[0].AsString.EnumerateRunes().Count(),
                    "OCTETS" => Encoding.UTF8.GetByteCount(v[0].AsString),
                    _ => throw Err.Make("42815", $"LENGTH does not count {unit}.")
                }));
                if (t.IsBinary) return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsBytes.Length));
                var size = t.Code switch
                {
                    SqlTypeCode.TinyInt or SqlTypeCode.SmallInt => 2, SqlTypeCode.Integer or SqlTypeCode.Real or SqlTypeCode.Date => 4, SqlTypeCode.BigInt or SqlTypeCode.Double => 8, SqlTypeCode.Time => 3,
                    SqlTypeCode.Timestamp => 7 + (t.Scale + 1) / 2, SqlTypeCode.Boolean => 1, SqlTypeCode.Numeric when t.Length >= 0 => t.Length / 2 + 1, _ => 16
                };
                return Call(SqlType.Integer, _ => SqlValue.Int(size));
            }
            case "LOCATE":
            {
                // LOCATE(search, source, start)
                Need(2, 4);
                Text(0);
                Text(1);
                var start = Start(2);
                return Call(SqlType.Integer, v => SqlValue.Int(Find(v[1].AsString, v[0].AsString, start(v), 1)));
            }
            case "POSSTR": Need(2); Text(0); Text(1); return Call(SqlType.Integer, v => SqlValue.Int(Find(v[0].AsString, v[1].AsString, 1, 1)));
            case "INSTR" or "LOCATE_IN_STRING":
            {
                Need(2, 5);
                Text(0);
                Text(1);
                var start = Start(2);
                if (a.Length > 3) Number(3);
                return Call(SqlType.Integer, v => SqlValue.Int(Find(v[0].AsString, v[1].AsString, start(v), v.Length > 3 ? Whole(v[3]) : 1)));
            }
            case "REPEAT":
                Need(2);
                Text(0);
                Number(1);
                return Call(SqlType.VarChar, v => SqlValue.Str(new StringBuilder().Insert(0, v[0].AsString, Count(v[1], v[0].AsString.Length)).ToString()));
            case "SPACE": Need(1); Number(0); return Call(SqlType.VarChar, v => SqlValue.Str(new string(' ', Count(v[0], 1))));
            case "CONCAT":
                Need(2);
                if (a[0].Type.IsBinary) return null;
                Text(0);
                Text(1);
                return Call(new SqlType(SqlTypeCode.VarChar, a[0].Type.Length < 0 || a[1].Type.Length < 0 ? -1 : a[0].Type.Length + a[1].Type.Length), v => SqlValue.Str(v[0].AsString + v[1].AsString));
            case "INSERT":
                Need(4);
                Text(0);
                Number(1);
                Number(2);
                Text(3);
                return Call(SqlType.VarChar, v =>
                {
                    var (s, from, n) = (v[0].AsString, Whole(v[1]), Whole(v[2]));
                    if (from < 1 || from > s.Length + 1 || n < 0) throw Err.Make("22011", "INSERT starts within the string, and replaces 0 or more characters.");
                    return SqlValue.Str(s[..(int)(from - 1)] + v[3].AsString + s[(int)Math.Min(s.Length, from - 1 + n)..]);
                });
            case "TRANSLATE":
                Need(3, 4);
                for (var i = 0; i < a.Length; i++) Text(i);
                return Call(SqlType.VarChar, v =>
                {
                    // TRANSLATE(source, to, from, pad)
                    var (to, from, pad) = (v[1].AsString, v[2].AsString, v.Length > 3 && v[3].AsString.Length > 0 ? v[3].AsString[0] : ' ');
                    return SqlValue.Str(string.Concat(v[0].AsString.Select(c => from.IndexOf(c) is var i and >= 0 ? i < to.Length ? to[i] : pad : c)));
                });
            case "INITCAP":
                Need(1);
                Text(0);
                return Call(SqlType.VarChar, v =>
                {
                    var chars = v[0].AsString.ToCharArray();
                    for (var i = 0; i < chars.Length; i++) chars[i] = i == 0 || !char.IsLetterOrDigit(chars[i - 1]) ? char.ToUpperInvariant(chars[i]) : char.ToLowerInvariant(chars[i]);
                    return SqlValue.Str(new string(chars));
                });
            case "ASCII": Need(1); Text(0); return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsString.Length == 0 ? 0 : Encoding.UTF8.GetBytes(v[0].AsString)[0]));
            case "CHR": Need(1); Number(0); return Call(SqlType.VarChar, v => SqlValue.Str(((char)Math.Clamp(Whole(v[0]), 0, 255)).ToString()));
            case "HEX":
                Need(1);
                if (a[0].Type.IsBinary) return Call(SqlType.VarChar, v => SqlValue.Str(System.Convert.ToHexString(v[0].AsBytes)));
                // The bytes of a number, the lowest first
                if (a[0].Type.IsInteger)
                {
                    var bytes = a[0].Type.Code switch { SqlTypeCode.BigInt => 8, SqlTypeCode.Integer => 4, _ => 2 };
                    return Call(SqlType.VarChar, v => SqlValue.Str(System.Convert.ToHexString(BitConverter.GetBytes(v[0].Bits), 0, bytes)));
                }
                if (a[0].Type.Code == SqlTypeCode.Date) return Call(SqlType.VarChar, v => SqlValue.Str(v[0].AsDate.ToString("yyyyMMdd", Inv)));
                if (!a[0].Type.IsString && !a[0].Type.IsNull) throw Err.Unsupported($"HEX of {a[0].Type}", f.Pos);
                return Call(SqlType.VarChar, v => SqlValue.Str(System.Convert.ToHexString(Encoding.UTF8.GetBytes(v[0].AsString))));
            case "DIGITS":
            {
                Need(1);
                var t = a[0].Type;
                var width = t.Code switch { SqlTypeCode.SmallInt => 5, SqlTypeCode.Integer => 10, SqlTypeCode.BigInt => 19, SqlTypeCode.Numeric when t.Length > 0 => t.Length, _ => throw Wrong(0, "a whole number or a DECIMAL") };
                return Call(new SqlType(SqlTypeCode.Char, width), v => SqlValue.Str(Convert.ToText(v[0], t).Replace("-", "").Replace(".", "").PadLeft(width, '0')));
            }

            // ---- Numbers
            case "LOG" when a.Length == 1: return Again("LN");
            // Db2 has the coordinates in the order x, y
            case "ATAN2": Need(2); Number(0); Number(1); return Call(SqlType.Double, v => SqlValue.Dbl(Math.Atan2(v[1].AsDouble, v[0].AsDouble)));
            case "DEGREES": Need(1); Number(0); return Call(SqlType.Double, v => SqlValue.Dbl(v[0].AsDouble * 180 / Math.PI));
            case "RADIANS": Need(1); Number(0); return Call(SqlType.Double, v => SqlValue.Dbl(v[0].AsDouble * Math.PI / 180));
            case "ABSVAL": return Again("ABS");
            case "POWER" when a.Length == 2 && a[0].Type.IsInteger && a[1].Type.IsInteger:
            {
                var type = a[0].Type.Code == SqlTypeCode.BigInt || a[1].Type.Code == SqlTypeCode.BigInt ? SqlType.BigInt : SqlType.Integer;
                return Call(type, v => Convert.Cast(SqlValue.Dbl(Math.Pow(v[0].AsDouble, v[1].AsDouble)), type));
            }
            case "ROUND" or "ROUND_TIMESTAMP" when a.Length is 1 or 2 && a[0].Type.IsDateTime:
            {
                var unit = a.Length > 1 ? Constant(1).ToUpperInvariant() : "DD";
                var type = f.Name == "ROUND_TIMESTAMP" ? new SqlType(SqlTypeCode.Timestamp, -1, 6) : a[0].Type;
                return Call(type, v => Result(Nearest(Moment(v[0]), unit), type));
            }
            case "ROUND" when a.Length is 1 or 2 && a[0].Type.IsFloat:
                if (a.Length > 1) Number(1);
                return Call(SqlType.Double, v =>
                {
                    // By what the number is in binary, as Db2 does it: 2.55 is a little less, and becomes 2.5
                    var digits = v.Length > 1 ? (int)Math.Clamp(Whole(v[1]), -300, 300) : 0;
                    if (digits is >= 0 and <= 10 && Math.Abs(v[0].AsDouble) < 1e8) return SqlValue.Dbl((double)decimal.Round(decimal.Parse(v[0].AsDouble.ToString("F19", Inv), Inv), digits, MidpointRounding.AwayFromZero));
                    var power = Math.Pow(10, digits);
                    var d = Math.Round(v[0].AsDouble * power, MidpointRounding.AwayFromZero) / power;
                    return SqlValue.Dbl(double.IsFinite(d) ? d : v[0].AsDouble);
                });
            case "ROUND" when a.Length is 1 or 2 && a[0].Type is { Code: SqlTypeCode.Numeric, Length: >= 0 }:
            {
                if (a.Length > 1) Number(1);
                // As many decimals as before: ROUND(873.726, 2) is 873.730
                var t = a[0].Type;
                return Call(t with { Length = Math.Min(SqlType.MaxPrecision, t.Length + 1) }, v =>
                {
                    var digits = v.Length > 1 ? (int)Math.Clamp(Whole(v[1]), -28, 28) : 0;
                    var d = digits >= 0 ? decimal.Round(v[0].AsDecimal, digits, MidpointRounding.AwayFromZero) : decimal.Round(v[0].AsDecimal / Convert.Power10(-digits), MidpointRounding.AwayFromZero) * Convert.Power10(-digits);
                    return SqlValue.Dec(Convert.Rescale(d, t.Scale));
                });
            }
            case "TRUNC" or "TRUNCATE" or "TRUNC_TIMESTAMP":
            {
                Need(1, 2);
                if (a[0].Type.IsDateTime)
                {
                    var unit = a.Length > 1 ? Constant(1).ToUpperInvariant() : "DD";
                    var type = f.Name == "TRUNC_TIMESTAMP" ? new SqlType(SqlTypeCode.Timestamp, -1, 6) : a[0].Type;
                    return Call(type, v => Result(Floor(Moment(v[0]), unit), type));
                }
                Number(0);
                if (a.Length > 1) Number(1);
                var number = a[0].Type;
                return Call(number, v =>
                {
                    var digits = v.Length > 1 ? (int)Math.Clamp(Whole(v[1]), -28, 28) : 0;
                    var d = digits >= 0 ? decimal.Round(v[0].AsDecimal, digits, MidpointRounding.ToZero) : decimal.Truncate(v[0].AsDecimal / Convert.Power10(-digits)) * Convert.Power10(-digits);
                    return number.IsInteger ? SqlValue.Int((long)d) : number.IsFloat ? SqlValue.Dbl((double)d) : SqlValue.Dec(number is { Code: SqlTypeCode.Numeric, Length: >= 0 } ? Convert.Rescale(d, number.Scale) : d);
                });
            }

            // ---- Types as functions
            case "SMALLINT": return To(SqlType.SmallInt);
            case "INTEGER" or "INT": return To(SqlType.Integer);
            case "BIGINT": return To(SqlType.BigInt);
            case "REAL": return To(SqlType.Real);
            case "DOUBLE" or "DOUBLE_PRECISION" or "FLOAT": return To(SqlType.Double);
            case "TO_NUMBER" or "DECFLOAT_FORMAT" when a.Length == 2:
                Text(0);
                Text(1);
                return Call(SqlType.DecFloat, v => SqlValue.Dec(Db2Text.ParseNumber(v[0].AsString, v[1].AsString)));
            case "DECFLOAT" or "TO_NUMBER" or "DECFLOAT_FORMAT": return To(SqlType.DecFloat);
            case "CLOB" or "DBCLOB": Need(1, 2); return b.Cast(a[0], a.Length > 1 ? new SqlType(SqlTypeCode.Clob, Size(1)) : SqlType.Clob, f.Pos);
            case "BLOB": Need(1); return b.Assigned(a[0], SqlType.Blob);
            case "BOOLEAN": return To(SqlType.Boolean);
            case "DECIMAL" or "DEC" or "NUMERIC":
            {
                Need(1, 3);
                var t = a[0].Type;
                var (precision, scale) = a.Length > 1 ? (Size(1), a.Length > 2 ? Size(2) : 0)
                    : t.Code switch { SqlTypeCode.Numeric when t.Length >= 0 => (t.Length, t.Scale), SqlTypeCode.BigInt => (19, 0), SqlTypeCode.Integer => (11, 0), SqlTypeCode.SmallInt => (5, 0), _ => (15, 0) };
                if (precision is < 1 or > 31 || scale > precision) throw Err.Make("42611", $"DECIMAL has 1 to 31 digits, not {precision} with {scale} decimals.", f.Pos);
                return b.Cast(a[0], new SqlType(SqlTypeCode.Numeric, Math.Min(precision, SqlType.MaxPrecision), Math.Min(scale, SqlType.MaxPrecision)), f.Pos);
            }
            case "CHAR" or "VARCHAR":
            {
                Need(1, 2);
                var t = a[0].Type;
                var varying = f.Name == "VARCHAR";
                if (t.IsDateTime)
                {
                    var format = a.Length > 1 ? Constant(1) : "ISO";
                    var width = t.Code switch { SqlTypeCode.Date => 10, SqlTypeCode.Time => 8, _ => t.Scale == 0 ? 19 : 20 + t.Scale };
                    return Call(new SqlType(varying ? SqlTypeCode.VarChar : SqlTypeCode.Char, width), v => SqlValue.Str(Shown(v[0], t, format).PadRight(varying ? 0 : width)));
                }
                if (varying) return a.Length > 1 ? b.Cast(a[0], new SqlType(SqlTypeCode.VarChar, Size(1)), f.Pos) : b.ToText(a[0]);
                var length = a.Length > 1 ? Size(1) : t.Code switch
                {
                    SqlTypeCode.SmallInt => 6, SqlTypeCode.Integer => 11, SqlTypeCode.BigInt => 20, SqlTypeCode.Numeric when t.Length >= 0 => t.Length + 2, SqlTypeCode.Numeric => 33, SqlTypeCode.DecFloat => 42,
                    SqlTypeCode.Boolean => 5, _ => t.IsNumber ? 24 : t.Length is > 0 and <= 255 ? t.Length : 255
                };
                return b.Cast(a[0], new SqlType(SqlTypeCode.Char, length), f.Pos);
            }

            // ---- Dates and times
            case "DATE":
                Need(1);
                if (a[0].Type.IsNumber) return Call(SqlType.Date, v =>
                {
                    var n = Whole(v[0]);
                    return n is >= 1 and <= 3652059 ? SqlValue.Date(DateOnly.FromDayNumber((int)n - 1)) : throw Err.Make("22008", $"There is no date with the number {n}.");
                });
                Dated(0);
                return Call(SqlType.Date, v => Result(Moment(v[0]), SqlType.Date));
            case "TIME":
                Need(1);
                Dated(0);
                return Call(new SqlType(SqlTypeCode.Time), v => SqlValue.Time(Clock(v[0]) / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond));
            case "TIMESTAMP":
            {
                Need(1, 2);
                Dated(0);
                var type = new SqlType(SqlTypeCode.Timestamp, -1, 6);
                if (a.Length == 1) return Call(type, v => Result(Moment(v[0]), type));
                if (a[1].Type.IsNumber) return b.Cast(a[0], type with { Scale = Math.Min(Size(1), 7) }, f.Pos);
                Dated(1);
                return Call(type, v => Result(Moment(v[0]).Date.AddTicks(Clock(v[1])), type));
            }
            case "YEAR": return Part(d => d.Year, 0);
            case "MONTH": return Part(d => d.Month, 1);
            case "DAY" or "DAYOFMONTH": return Part(d => d.Day, 2);
            case "HOUR": return Part(d => d.Hour, 3);
            case "MINUTE": return Part(d => d.Minute, 4);
            case "SECOND": return Part(d => d.Second, 5);
            case "MICROSECOND": return Part(d => d.Ticks % TimeSpan.TicksPerSecond / 10, 6);
            case "DAYS": return Part(d => d.Ticks / TimeSpan.TicksPerDay + 1);
            case "DAYOFWEEK": return Part(d => (int)d.DayOfWeek + 1);
            case "DAYOFWEEK_ISO": return Part(d => d.DayOfWeek == 0 ? 7 : (int)d.DayOfWeek);
            case "DAYOFYEAR": return Part(d => d.DayOfYear);
            case "WEEK": return Part(d => (d.DayOfYear - 1 + (int)new DateTime(d.Year, 1, 1).DayOfWeek) / 7 + 1);
            case "WEEK_ISO": return Part(d => ISOWeek.GetWeekOfYear(d));
            case "QUARTER": return Part(d => (d.Month + 2) / 3);
            case "JULIAN_DAY": return Part(d => d.Ticks / TimeSpan.TicksPerDay + 1721426);
            case "MIDNIGHT_SECONDS": Need(1); Dated(0); return Call(SqlType.Integer, v => SqlValue.Int(Clock(v[0]) / TimeSpan.TicksPerSecond));
            case "DAYNAME": Need(1); Dated(0); return Call(SqlType.VarChar, v => SqlValue.Str(Inv.DateTimeFormat.GetDayName(Moment(v[0]).DayOfWeek)));
            case "MONTHNAME": Need(1); Dated(0); return Call(SqlType.VarChar, v => SqlValue.Str(Inv.DateTimeFormat.GetMonthName(Moment(v[0]).Month)));
            case "LAST_DAY": return Moved(1, (d, _) => d.AddDays(DateTime.DaysInMonth(d.Year, d.Month) - d.Day));
            case "FIRST_DAY": return Moved(1, (d, _) => d.AddDays(1 - d.Day));
            case "ADD_YEARS": return Moved(2, (d, n) => d.AddYears(checked((int)n)));
            // The last day of a month stays one
            case "ADD_MONTHS": return Moved(2, (d, n) => d.AddMonths(checked((int)n)) is var r && d.Day == DateTime.DaysInMonth(d.Year, d.Month) ? r.AddDays(DateTime.DaysInMonth(r.Year, r.Month) - r.Day) : r);
            case "ADD_DAYS": return Moved(2, (d, n) => d.AddDays(n));
            case "ADD_HOURS": return Moved(2, (d, n) => d.AddTicks(checked(n * TimeSpan.TicksPerHour)));
            case "ADD_MINUTES": return Moved(2, (d, n) => d.AddTicks(checked(n * TimeSpan.TicksPerMinute)));
            case "ADD_SECONDS": return Moved(2, (d, n) => d.AddTicks(checked(n * TimeSpan.TicksPerSecond)));
            case "NEXT_DAY":
            {
                Need(2);
                Dated(0);
                Text(1);
                var type = a[0].Type.IsString ? new SqlType(SqlTypeCode.Timestamp, -1, 6) : a[0].Type;
                return Call(type, v =>
                {
                    var name = v[1].AsString.Trim();
                    var day = Array.FindIndex(Inv.DateTimeFormat.DayNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase) || name.Length == 3 && n.StartsWith(name, StringComparison.OrdinalIgnoreCase));
                    if (day < 0) throw Err.Make("22007", $"'{name}' is not the name of a day.");
                    var d = Moment(v[0]);
                    return Result(d.AddDays((day - (int)d.DayOfWeek + 6) % 7 + 1), type);
                });
            }
            case "DATE_PART" or "DATE_TRUNC":
            {
                Need(2);
                var unit = Constant(0).ToUpperInvariant();
                if (f.Name == "DATE_PART") return unit is "YEAR" or "QUARTER" or "MONTH" or "DAY" or "HOUR" or "MINUTE" or "SECOND" ? Bind(b, f with { Name = unit }, [a[1]])! : throw Err.Unsupported($"DATE_PART('{unit}', ...)", f.Pos);
                var format = unit switch { "YEAR" => "YYYY", "QUARTER" => "Q", "MONTH" => "MM", "WEEK" => "IW", "DAY" => "DD", "HOUR" => "HH", "MINUTE" => "MI", "SECOND" => "SS", _ => throw Err.Unsupported($"DATE_TRUNC('{unit}', ...)", f.Pos) };
                Dated(1);
                var stamp = new SqlType(SqlTypeCode.Timestamp, -1, 6);
                return Call(stamp, v => Result(Floor(Moment(v[1]), format), stamp));
            }
            case "WEEKS_BETWEEN": return Between(TimeSpan.TicksPerDay * 7);
            case "YEARS_BETWEEN":
                Need(2);
                Dated(0);
                Dated(1);
                return Call(SqlType.BigInt, v =>
                {
                    var (x, y) = (Moment(v[0]), Moment(v[1]));
                    var months = (x.Year - y.Year) * 12 + x.Month - y.Month;
                    // Only whole ones count
                    var rest = (x.Day - y.Day) * TimeSpan.TicksPerDay + x.TimeOfDay.Ticks - y.TimeOfDay.Ticks;
                    if (months > 0 && rest < 0) months--;
                    else if (months < 0 && rest > 0) months++;
                    return SqlValue.Int(months / 12);
                });
            case "DAYS_BETWEEN": return Between(TimeSpan.TicksPerDay);
            case "HOURS_BETWEEN": return Between(TimeSpan.TicksPerHour);
            case "MINUTES_BETWEEN": return Between(TimeSpan.TicksPerMinute);
            case "SECONDS_BETWEEN": return Between(TimeSpan.TicksPerSecond);
            case "MONTHS_BETWEEN":
                Need(2);
                Dated(0);
                Dated(1);
                return Call(new SqlType(SqlTypeCode.Numeric, SqlType.MaxPrecision, 15), v =>
                {
                    DateTime x = Moment(v[0]), y = Moment(v[1]);
                    decimal months = (x.Year - y.Year) * 12 + x.Month - y.Month;
                    var last = x.Day == DateTime.DaysInMonth(x.Year, x.Month) && y.Day == DateTime.DaysInMonth(y.Year, y.Month);
                    if (x.Day != y.Day && !last) months += (x.Day - y.Day + (decimal)(x.TimeOfDay.Ticks - y.TimeOfDay.Ticks) / TimeSpan.TicksPerDay) / 31;
                    return SqlValue.Dec(Convert.Rescale(decimal.Round(months, 15, MidpointRounding.ToZero), 15));
                });
            case "TIMESTAMPDIFF":
            {
                Need(2);
                Number(0);
                // A duration as text or as a number; months count as 30 days and years as 365, as in Db2
                var duration = b.Assigned(a[1], SqlType.DecFloat);
                if (!duration.Type.IsNumber && !duration.Type.IsNull) throw Wrong(1, "the difference of two timestamps, as in CHAR(a - b)");
                return new XCall(f.Name, SqlType.Integer, [a[0], duration], (_, v) =>
                {
                    var n = v[1].AsDecimal;
                    var whole = Math.Abs(decimal.Truncate(n));
                    long time = (long)(whole % 1_000_000), date = (long)(whole / 1_000_000);
                    long months = date / 10000 * 12 + date / 100 % 100, days = date / 10000 * 365 + date / 100 % 100 * 30 + date % 100;
                    var seconds = days * 86400 + time / 10000 * 3600 + time / 100 % 100 * 60 + time % 100;
                    var result = Whole(v[0]) switch
                    {
                        1 => seconds * 1_000_000 + (long)((Math.Abs(n) - whole) * 1_000_000), 2 => seconds, 4 => seconds / 60, 8 => seconds / 3600, 16 => days, 32 => days / 7, 64 => months, 128 => months / 3, 256 => months / 12,
                        var other => throw Err.Make("42815", $"TIMESTAMPDIFF has no unit {other}. It takes 1 for microseconds, 2 seconds, 4 minutes, 8 hours, 16 days, 32 weeks, 64 months, 128 quarters, 256 years.")
                    };
                    return Convert.Cast(SqlValue.Int(n < 0 ? -result : result), SqlType.Integer);
                });
            }
            case "VARCHAR_FORMAT" or "TO_CHAR":
                Need(1, 2);
                if (a.Length == 1) return a[0].Type.IsNumber || a[0].Type.IsNull ? b.ToText(a[0]) : throw NoFormat();
                Text(1);
                if (a[0].Type.IsNumber) return Call(SqlType.VarChar, v => SqlValue.Str(Db2Text.Format(v[0].AsDecimal, v[1].AsString)));
                Dated(0);
                return Call(SqlType.VarChar, v => SqlValue.Str(Db2Text.Format(Moment(v[0]), v[1].AsString)));
            case "TIMESTAMP_FORMAT" or "TO_DATE" or "TO_TIMESTAMP":
            {
                Need(1, 3);
                Text(0);
                if (a.Length == 1) throw NoFormat();
                Text(1);
                var type = new SqlType(SqlTypeCode.Timestamp, -1, a.Length > 2 ? Math.Min(Size(2), 7) : 6);
                return Call(type, v => Convert.Cast(SqlValue.Timestamp(Db2Text.Parse(v[0].AsString, v[1].AsString).Ticks), type));
            }

            // ---- Session
            case "IDENTITY_VAL_LOCAL": Need(0); return new XCall(f.Name, SqlType.Numeric, [], (c, _) => c.Session.LastIdentity is { } n ? SqlValue.Dec(n) : SqlValue.Null, false, true);
            case "GENERATE_UNIQUE": Need(0); return new XCall(f.Name, new SqlType(SqlTypeCode.Binary, 13), [], (_, _) => SqlValue.Bytes([.. Guid.CreateVersion7().ToByteArray(true).AsSpan(0, 13)]), true, true);
            case "RAISE_ERROR":
                Need(2);
                Text(0);
                Text(1);
                return new XCall(f.Name, SqlType.Null, a, (_, v) => throw Err.Make(v[0].AsString, v[1].AsString), true, true);
        }
        return null;

        // Db2 takes it from the locale: 'Mar 2, 2024, 1:04:05 PM'
        DnpDbException NoFormat() => Err.Unsupported($"{f.Name} of a date without a format", f.Pos);

        // (source, pattern, ...): what follows differs, and any of it can be left out
        X RegularExpression()
        {
            var replaces = f.Name == "REGEXP_REPLACE";
            var instr = f.Name == "REGEXP_INSTR";
            var like = f.Name == "REGEXP_LIKE";
            var counts = f.Name is "REGEXP_COUNT" or "REGEXP_MATCH_COUNT";
            // Where the start, the occurrence, what INSTR returns, the flags and the group are
            var start = replaces ? 3 : 2;
            var nth = like || counts ? -1 : start + 1;
            var after = instr ? nth + 1 : -1;
            var flags = instr ? after + 1 : nth < 0 ? start + 1 : nth + 1;
            var group = like || counts || replaces ? -1 : flags + 1;
            Need(2, Math.Max(flags, group) + 1);
            Text(0);
            Text(1);
            if (replaces && a.Length > 2) Text(2);
            // The start can be left out before flags
            if (a.Length == start + 1 && a[start].Type.IsString) (flags, start) = (start, -1);
            for (var i = replaces ? 3 : 2; i < a.Length; i++)
                if (i == flags) Text(i);
                else Number(i);
            return Call(like ? SqlType.Boolean : replaces || !counts && !instr ? SqlType.VarChar : SqlType.Integer, v =>
            {
                var s = v[0].AsString;
                var from = At(start, 1);
                if (from < 1) throw Err.Make("22011", $"{f.Name} starts at 1 or later.");
                var regex = XLike.Expression(v[1].AsString, flags < v.Length ? v[flags].AsString.Replace("c", "").Replace('n', 's') : null);
                try
                {
                    if (from > s.Length + 1) return like ? SqlValue.Bool(false) : counts || instr ? SqlValue.Int(0) : replaces ? v[0] : SqlValue.Null;
                    if (like) return SqlValue.Bool(regex.IsMatch(s, (int)from - 1));
                    if (counts) return SqlValue.Int(regex.Count(s.AsSpan(), (int)from - 1));
                    var which = At(nth, replaces ? 0 : 1);
                    if (replaces)
                    {
                        // \1 and $1 stand for a group
                        var by = System.Text.RegularExpressions.Regex.Replace(v.Length > 2 ? v[2].AsString : "", @"\\(\d)", "$${$1}");
                        var seen = 0;
                        return SqlValue.Str(regex.Replace(s, m => which == 0 || ++seen == which ? m.Result(by) : m.Value, -1, (int)from - 1));
                    }
                    var match = regex.Match(s, (int)from - 1);
                    for (; which > 1 && match.Success; which--) match = match.NextMatch();
                    var part = match.Groups[(int)At(group, 0)];
                    if (instr) return SqlValue.Int(part.Success ? part.Index + 1 + (At(after, 0) == 1 ? part.Length : 0) : 0);
                    return part.Success ? SqlValue.Str(part.Value) : SqlValue.Null;
                }
                catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { throw Err.Make("2201B", "The regular expression takes too long."); }

                long At(int i, long other) => i >= 0 && i < v.Length ? Whole(v[i]) : other;
            });
        }

        X Again(string name) => Functions.Bind(b, f with { Name = name }, a);
        X Call(SqlType type, Func<SqlValue[], SqlValue> run) => new XCall(f.Name, type, a, (_, v) => run(v));
        X To(SqlType type) { Need(1); return b.Cast(a[0], type, f.Pos); }

        void Need(int min, int? max = null)
        {
            if (a.Length < min || a.Length > (max ?? min)) throw Err.Make("42884", $"{f.Name} takes {(max is null ? $"{min}" : max == int.MaxValue ? $"at least {min}" : $"{min} to {max}")} argument(s), not {a.Length}.", f.Pos);
        }
        void Text(int i) { a[i] = b.Assigned(a[i], SqlType.VarChar); if (!a[i].Type.IsString && !a[i].Type.IsNull) throw Wrong(i, "a string"); }
        void Number(int i) { if (a[i].Type.IsString) a[i] = b.Assigned(a[i], SqlType.DecFloat); if (!a[i].Type.IsNumber && !a[i].Type.IsNull) throw Wrong(i, "a number"); }
        // Strings are read when they arrive, because the format decides whether they are a date, a time or both
        void Dated(int i) { if (!a[i].Type.IsDateTime && !a[i].Type.IsString && !a[i].Type.IsNull) throw Wrong(i, "a date or time"); }
        DnpDbException Wrong(int i, string wanted) => Err.Make("42815", $"Argument {i + 1} of {f.Name} must be {wanted}, not {a[i].Type}.", f.Pos);
        int Size(int i) => a[i] is XConst { Value: { Kind: Kind.Integer, Bits: >= 0 and <= int.MaxValue } n } ? (int)n.Bits : throw Err.Make("42815", $"Argument {i + 1} of {f.Name} must be a number that is written out.", f.Pos);
        string Constant(int i) => a[i] is XConst { Value.Kind: Kind.String } s ? s.Value.AsString : throw Err.Make("42815", $"Argument {i + 1} of {f.Name} must be a text that is written out.", f.Pos);

        // Where to start, unless the argument is the unit to count in
        Func<SqlValue[], long> Start(int i)
        {
            if (a.Length <= i || a[i] is XConst { Value.Kind: Kind.String }) return _ => 1;
            Number(i);
            return v => Whole(v[i]);
        }

        // Durations, which are numbers, have parts too
        X Part(Func<DateTime, long> part, int field = -1)
        {
            Need(1);
            if (field >= 0 && a[0].Type is { Code: SqlTypeCode.Numeric, Length: >= 0 } t && (t is { Length: 8 or 6, Scale: 0 } || t.Length == 14 + t.Scale))
            {
                return Call(SqlType.Integer, v =>
                {
                    var d = v[0].AsDecimal;
                    var whole = (long)decimal.Truncate(d);
                    var (date, time) = t.Length == 8 ? (whole, 0) : (whole / 1_000_000, whole % 1_000_000);
                    return SqlValue.Int(field switch { 0 => date / 10000, 1 => date / 100 % 100, 2 => date % 100, 3 => time / 10000, 4 => time / 100 % 100, 5 => time % 100, _ => (long)((d - whole) * 1_000_000) });
                });
            }
            Dated(0);
            if (a[0].Type.Code == (field is >= 3 ? SqlTypeCode.Date : SqlTypeCode.Time)) throw Wrong(0, field >= 3 ? "a time or timestamp" : "a date or timestamp");
            return Call(SqlType.Integer, v => SqlValue.Int(part(field >= 3 ? new DateTime(Clock(v[0])) : Moment(v[0]))));
        }

        X Moved(int args, Func<DateTime, long, DateTime> move)
        {
            Need(args);
            Dated(0);
            if (args > 1) Number(1);
            var type = a[0].Type.IsString ? new SqlType(SqlTypeCode.Timestamp, -1, 6) : a[0].Type;
            return Call(type, v =>
            {
                try { return Result(move(Moment(v[0]), v.Length > 1 ? Whole(v[1]) : 0), type); }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException) { throw Err.Make("22008", $"The result of {f.Name} is out of range."); }
            });
        }

        X Between(long unit)
        {
            Need(2);
            Dated(0);
            Dated(1);
            return Call(SqlType.BigInt, v => SqlValue.Int((Moment(v[0]).Ticks - Moment(v[1]).Ticks) / unit));
        }
    }

    private static long Whole(in SqlValue v) => Convert.Cast(v, SqlType.BigInt).Bits;

    private static int Count(in SqlValue v, int each)
    {
        var n = Whole(v);
        return n < 0 || n * Math.Max(1, each) > 100_000_000 ? throw Err.Make("22011", $"A string cannot be repeated {n} times.") : (int)n;
    }

    /// <summary>The position of the n-th occurrence from a start on, or 0. A negative start counts from the end, and searches backwards.</summary>
    private static long Find(string s, string what, long start, long nth)
    {
        if (start == 0 || nth < 1) throw Err.Make("22011", "The search starts at 1, or at -1 from the end, and looks for the first occurrence or a later one.");
        if (what.Length == 0) return 1;
        var step = start > 0 ? 1 : -1;
        for (var i = start > 0 ? start - 1 : s.Length + start; i >= 0 && i < s.Length; i += step)
            if (string.CompareOrdinal(s, (int)i, what, 0, what.Length) == 0 && --nth == 0) return i + 1;
        return 0;
    }

    private static DateTime Moment(in SqlValue v) => v.Kind switch
    {
        Kind.Date => new DateTime(v.Bits * TimeSpan.TicksPerDay),
        Kind.TimestampTz => new DateTime(v.LocalTicks),
        Kind.String => Db2Text.TryTimestamp(v.AsString, out var ticks) ? new DateTime(ticks) : throw Err.Make("22007", $"'{v.AsString}' is not a valid date or timestamp."),
        _ => new DateTime(v.Bits)
    };

    private static long Clock(in SqlValue v) => v.Kind == Kind.Time ? v.Bits
        : v.Kind == Kind.String && Db2Text.TryTime(v.AsString, out var ticks) ? ticks : Moment(v).TimeOfDay.Ticks;

    private static SqlValue Result(DateTime d, SqlType type) => Convert.Cast(SqlValue.Timestamp(d.Ticks), type);

    private static DateTime Floor(DateTime d, string unit) => unit switch
    {
        "YYYY" or "YEAR" or "YY" or "Y" or "SYYYY" or "YYY" => new DateTime(d.Year, 1, 1),
        "Q" => new DateTime(d.Year, (d.Month - 1) / 3 * 3 + 1, 1),
        "MONTH" or "MON" or "MM" or "RM" => new DateTime(d.Year, d.Month, 1),
        "IW" => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7)),
        "DAY" or "DY" or "D" => d.Date.AddDays(-(int)d.DayOfWeek),
        "DD" or "DDD" or "J" => d.Date,
        "HH" or "HH24" or "HH12" => d.Date.AddHours(d.Hour),
        "MI" => d.Date.AddHours(d.Hour).AddMinutes(d.Minute),
        "SS" => d.AddTicks(-(d.Ticks % TimeSpan.TicksPerSecond)),
        _ => throw Err.Unsupported($"Truncating to '{unit}'")
    };

    private static DateTime Nearest(DateTime d, string unit)
    {
        var low = Floor(d, unit);
        var (half, next) = unit switch
        {
            // Months from the 16th on, years from July on
            "YYYY" or "YEAR" or "YY" or "Y" or "SYYYY" or "YYY" => (low.AddMonths(6), low.AddYears(1)),
            "Q" => (low.AddMonths(1).AddDays(15), low.AddMonths(3)),
            "MONTH" or "MON" or "MM" or "RM" => (low.AddDays(15), low.AddMonths(1)),
            "IW" or "DAY" or "DY" or "D" => (low.AddDays(3.5), low.AddDays(7)),
            "HH" or "HH24" or "HH12" => (low.AddMinutes(30), low.AddHours(1)),
            "MI" => (low.AddSeconds(30), low.AddMinutes(1)),
            "SS" => (low.AddMilliseconds(500), low.AddSeconds(1)),
            _ => (low.AddHours(12), low.AddDays(1))
        };
        return d >= half ? next : low;
    }

    private static string Shown(in SqlValue v, SqlType type, string format)
    {
        if (v.Kind == Kind.Date) return v.AsDate.ToString(format switch { "USA" => "MM/dd/yyyy", "EUR" => "dd.MM.yyyy", _ => "yyyy-MM-dd" }, Inv);
        if (v.Kind == Kind.Time) return new TimeOnly(v.Bits).ToString(format switch { "USA" => "hh:mm tt", "JIS" => "HH:mm:ss", _ => "HH.mm.ss" }, Inv);
        return Db2Text.Write(v, type);
    }
}
