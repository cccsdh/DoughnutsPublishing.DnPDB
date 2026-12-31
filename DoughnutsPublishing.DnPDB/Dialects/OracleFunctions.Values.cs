using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Strings, numbers and dates.</summary>
internal static partial class OracleFunctions
{
    private static readonly SqlType Text = SqlType.VarChar;

    private static DnpDbException OutOfRange(long n) => Err.Make("22003", $"Argument {n} is out of range.").As(1428);

    /// <summary>What a value of the function is, if <paramref name="b"/> knows it.</summary>
    private static X? Values(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- Strings
            case "INSTR" or "INSTRB" or "INSTRC" or "INSTR2" or "INSTR4":
                Need(2, 4);
                return new XCall(f.Name, SqlType.Number, [T(0), T(1), .. Numbers(2)], (_, v) => SqlValue.Int(InStr(v[0].AsString, v[1].AsString, v.Length > 2 ? Whole(v[2]) : 1, v.Length > 3 ? Whole(v[3]) : 1)));
            case "LENGTHB" or "VSIZE":
                Need(1);
                if (a[0].Type.IsBinary) return Call(SqlType.Number, [a[0]], v => SqlValue.Int(v[0].AsBytes.Length));
                return Call(SqlType.Number, [T(0)], v => SqlValue.Int(Encoding.UTF8.GetByteCount(v[0].AsString)));
            case "LENGTHC" or "LENGTH2" or "LENGTH4": Need(1); return Call(SqlType.Number, [T(0)], v => SqlValue.Int(v[0].AsString.Length));
            case "LPAD" or "RPAD":
            {
                Need(2, 3);
                var left = f.Name == "LPAD";
                return Call(Text, [T(0), N(1), .. a.Length > 2 ? new[] { T(2) } : []], v =>
                {
                    var (s, n, by) = (v[0].AsString, (int)Math.Clamp(Whole(v[1]), 0, 32767), v.Length > 2 ? v[2].AsString : " ");
                    if (n <= s.Length) return SqlValue.Str(s[..n]);
                    var fill = new StringBuilder();
                    while (fill.Length < n - s.Length) fill.Append(by);
                    fill.Length = n - s.Length;
                    return SqlValue.Str(left ? fill + s : s + fill);
                });
            }
            case "TRIM" or "LTRIM" or "RTRIM":
            {
                Need(1, 2);
                var side = f.Name;
                return Call(Text, [.. a.Select(b.ToText)], v =>
                {
                    var set = v.Length > 1 ? v[1].AsString.ToCharArray() : [' '];
                    if (side == "TRIM" && set.Length > 1) throw Err.Make("22027", "trim set should have only one character").As(30001);
                    return SqlValue.Str(side switch { "LTRIM" => v[0].AsString.TrimStart(set), "RTRIM" => v[0].AsString.TrimEnd(set), _ => v[0].AsString.Trim(set) });
                });
            }
            case "REPLACE":
                Need(2, 3);
                return new XCall(f.Name, Text, [.. a.Select(b.ToText)], (_, v) => v[0].IsNull || v[1].IsNull ? v[0]
                    : SqlValue.Str(v[0].AsString.Replace(v[1].AsString, v.Length > 2 && !v[2].IsNull ? v[2].AsString : "", StringComparison.Ordinal)), strict: false);
            case "TRANSLATE":
                Need(3);
                return Call(Text, [T(0), T(1), T(2)], v =>
                {
                    string from = v[1].AsString, to = v[2].AsString;
                    var sb = new StringBuilder();
                    foreach (var c in v[0].AsString)
                    {
                        var at = from.IndexOf(c);
                        if (at < 0) sb.Append(c);
                        else if (at < to.Length) sb.Append(to[at]);
                    }
                    return SqlValue.Str(sb.ToString());
                });
            case "INITCAP" or "NLS_INITCAP":
                Need(1, 2);
                return Call(Text, [T(0)], v =>
                {
                    var (sb, inside) = (new StringBuilder(), false);
                    foreach (var c in v[0].AsString)
                    {
                        sb.Append(inside ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c));
                        inside = char.IsLetterOrDigit(c);
                    }
                    return SqlValue.Str(sb.ToString());
                });
            case "NLS_UPPER" or "NLS_LOWER":
            {
                Need(1, 2);
                var up = f.Name == "NLS_UPPER";
                return Call(Text, [T(0)], v => SqlValue.Str(up ? v[0].AsString.ToUpperInvariant() : v[0].AsString.ToLowerInvariant()));
            }
            case "REVERSE": Need(1); return Call(Text, [T(0)], v => SqlValue.Str(new string([.. v[0].AsString.Reverse()])));
            case "CONCAT":
                Need(2, int.MaxValue);
                return new XCall(f.Name, Text, [.. a.Select(b.ToText)], (_, v) => SqlValue.Str(string.Concat(v.Where(x => !x.IsNull).Select(x => x.AsString))), strict: false);
            case "ASCII": Need(1); return Call(SqlType.Number, [T(0)], v => SqlValue.Int(Encoding.UTF8.GetBytes(v[0].AsString[..(char.IsHighSurrogate(v[0].AsString[0]) ? 2 : 1)]).Aggregate(0L, (n, x) => n << 8 | x)));
            case "CHR" or "NCHR":
            {
                Need(1);
                var national = f.Name == "NCHR";
                return Call(Text, [N(0)], v =>
                {
                    var n = Whole(v[0]);
                    if (n < 0 || n > uint.MaxValue) throw OutOfRange(n);
                    if (national) return SqlValue.Str(((char)n).ToString());
                    // The number has the bytes of UTF-8
                    var bytes = new List<byte>();
                    for (var x = n; x > 0 || bytes.Count == 0; x >>= 8) bytes.Insert(0, (byte)x);
                    return SqlValue.Str(Encoding.UTF8.GetString([.. bytes]));
                });
            }
            case "SUBSTRB" or "SUBSTRC" or "SUBSTR2" or "SUBSTR4": return Bind(b, f with { Name = "SUBSTR" }, a);
            case "SOUNDEX": Need(1); return Call(Text, [T(0)], v => SqlValue.Str(Soundex(v[0].AsString)));
            case "ASCIISTR": Need(1); return Call(Text, [T(0)], v => SqlValue.Str(string.Concat(v[0].AsString.Select(c => c is < (char)128 and not '\\' ? c.ToString() : $"\\{(int)c:X4}"))));
            case "UNISTR":
                Need(1);
                return Call(Text, [T(0)], v => SqlValue.Str(System.Text.RegularExpressions.Regex.Replace(v[0].AsString, @"\\(\\|[0-9A-Fa-f]{4})",
                    m => m.Value == "\\\\" ? "\\" : ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber)).ToString())));
            case "TO_SINGLE_BYTE" or "TO_MULTI_BYTE" or "COMPOSE" or "DECOMPOSE" or "CONVERT" or "TO_NCLOB" or "TO_LOB":
            {
                Need(1, 3);
                var name = f.Name;
                return Call(name is "TO_NCLOB" or "TO_LOB" ? SqlType.Clob : Text, [T(0)], v => name switch
                {
                    "COMPOSE" => SqlValue.Str(v[0].AsString.Normalize()), "DECOMPOSE" => SqlValue.Str(v[0].AsString.Normalize(NormalizationForm.FormD)), _ => v[0]
                });
            }
            case "EMPTY_CLOB": Need(0); return new XConst(SqlValue.Null, SqlType.Clob);
            case "EMPTY_BLOB": Need(0); return new XConst(SqlValue.Bytes([]), SqlType.Blob);
            case "NLSSORT":
                Need(1, 2);
                return Call(SqlType.VarBinary, [T(0), .. a.Length > 1 ? new[] { T(1) } : []], v =>
                {
                    var s = v[0].AsString;
                    var how = v.Length > 1 ? v[1].AsString.ToUpperInvariant() : "";
                    if (how.EndsWith("_CI") || how.EndsWith("_AI")) s = s.ToLowerInvariant();
                    if (how.EndsWith("_AI")) s = new string([.. s.Normalize(NormalizationForm.FormD).Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
                    return SqlValue.Bytes([.. Encoding.UTF8.GetBytes(s), 0]);
                });
            case "STANDARD_HASH":
                Need(1, 2);
                return Call(SqlType.VarBinary, [a[0].Type.IsBinary ? a[0] : T(0), .. a.Length > 1 ? new[] { T(1) } : []], v =>
                {
                    var bytes = v[0].Kind == Kind.Binary ? v[0].AsBytes : Encoding.UTF8.GetBytes(v[0].AsString);
                    return SqlValue.Bytes((v.Length > 1 ? v[1].AsString.ToUpperInvariant() : "SHA1") switch
                    {
                        "SHA1" => SHA1.HashData(bytes), "MD5" => MD5.HashData(bytes), "SHA256" => SHA256.HashData(bytes), "SHA384" => SHA384.HashData(bytes), "SHA512" => SHA512.HashData(bytes),
                        _ => throw Err.Make("22023", "invalid argument for STANDARD_HASH function").As(3052)
                    });
                });
            // The values are others than in Oracle, but they are spread as evenly
            case "ORA_HASH":
                Need(1, 3);
                return Call(SqlType.Number, [T(0), .. Numbers(1)], v =>
                {
                    var n = v.Length > 2 ? (uint)Whole(v[2]) : 0;
                    var hash = BitConverter.ToUInt32(MD5.HashData(Encoding.UTF8.GetBytes(v[0].AsString)), 0) ^ n;
                    return SqlValue.Int(v.Length > 1 ? hash % (Whole(v[1]) + 1) : hash);
                });
            case "ROWIDTOCHAR" or "ROWIDTONCHAR" or "CHARTOROWID": Need(1); return T(0);

            // ---- Regular expressions
            case "REGEXP_LIKE":
                Need(2, 3);
                return Matched(SqlType.Boolean, 2, 1, v => SqlValue.Bool(OracleRegex.Like(v[0].AsString, v[1].AsString, Flags(v, 2))));
            case "REGEXP_COUNT":
                Need(2, 4);
                return Matched(SqlType.Number, 3, 1, v => SqlValue.Int(OracleRegex.Count(v[0].AsString, v[1].AsString, Place(v, 2), Flags(v, 3))));
            case "REGEXP_SUBSTR":
                Need(2, 6);
                return Matched(Text, 4, 1, v =>
                {
                    var m = OracleRegex.Find(v[0].AsString, v[1].AsString, Place(v, 2), Place(v, 3), Flags(v, 4));
                    return m == null ? SqlValue.Null : SqlValue.Str(m.Groups[v.Length > 5 ? (int)Whole(v[5]) : 0].Value);
                });
            case "REGEXP_INSTR":
                Need(2, 7);
                return Matched(SqlType.Number, 5, 1, v =>
                {
                    var m = OracleRegex.Find(v[0].AsString, v[1].AsString, Place(v, 2), Place(v, 3), Flags(v, 5));
                    var g = m?.Groups[v.Length > 6 ? (int)Whole(v[6]) : 0];
                    return SqlValue.Int(g is not { Success: true } ? 0 : g.Index + 1 + (v.Length > 4 && Whole(v[4]) != 0 ? g.Length : 0));
                });
            case "REGEXP_REPLACE":
                Need(2, 6);
                return Matched(Text, 5, 2, v =>
                {
                    if (v[1].IsNull) return v[0];
                    var occurrence = v.Length > 4 ? Whole(v[4]) : 0;
                    if (occurrence < 0) throw OutOfRange(occurrence);
                    return SqlValue.Str(OracleRegex.Replace(v[0].AsString, v[1].AsString, v.Length > 2 && !v[2].IsNull ? v[2].AsString : "", Place(v, 3), (int)occurrence, Flags(v, 5)));
                });

            // ---- Numbers
            case "ABS": return One(Math.Abs, Math.Abs);
            case "CEIL": return One(decimal.Ceiling, Math.Ceiling);
            case "FLOOR": return One(decimal.Floor, Math.Floor);
            case "SIGN": Need(1); return Call(SqlType.Number, [N(0)], v => SqlValue.Int(v[0].Kind == Kind.Double ? Math.Sign(v[0].AsDouble) : Math.Sign(v[0].AsDecimal)));
            case "SQRT": return One(OracleMath.Sqrt, Math.Sqrt);
            case "EXP": return One(OracleMath.Exp, Math.Exp);
            case "LN": return One(OracleMath.Ln, Math.Log);
            case "SIN": return One(OracleMath.Sin, Math.Sin);
            case "COS": return One(OracleMath.Cos, Math.Cos);
            case "TAN": return One(OracleMath.Tan, Math.Tan);
            case "ASIN": return One(OracleMath.Asin, Math.Asin);
            case "ACOS": return One(OracleMath.Acos, Math.Acos);
            case "ATAN": return One(OracleMath.Atan, Math.Atan);
            case "SINH": return One(OracleMath.Sinh, Math.Sinh);
            case "COSH": return One(OracleMath.Cosh, Math.Cosh);
            case "TANH": return One(OracleMath.Tanh, Math.Tanh);
            case "ATAN2": return Two(OracleMath.Atan2, Math.Atan2);
            case "POWER": return Two(OracleMath.Power, Math.Pow);
            case "LOG": return Two(OracleMath.Log, (x, y) => Math.Log(y) / Math.Log(x));
            case "REMAINDER":
                return Two((x, y) => y == 0 ? throw Err.Make("22012", "divisor is equal to zero").As(1476) : x - y * decimal.Round(x / y, 0, MidpointRounding.ToEven), Math.IEEERemainder);
            case "ROUND_TIES_TO_EVEN":
                Need(1, 2);
                return Call(SqlType.Number, [N(0), .. Numbers(1)], v =>
                {
                    var n = v.Length > 1 ? (int)Whole(v[1]) : 0;
                    if (n >= 0) return Number(decimal.Round(v[0].AsDecimal, Math.Min(n, 28), MidpointRounding.ToEven));
                    return Number(decimal.Round(v[0].AsDecimal / Convert.Power10(-n), 0, MidpointRounding.ToEven) * Convert.Power10(-n));
                });
            case "NANVL":
                Need(2);
                return Call(a[0].Type.IsFloat || a[1].Type.IsFloat ? SqlType.Double : SqlType.Number, [N(0), N(1)], v => v[0].Kind == Kind.Double && double.IsNaN(v[0].AsDouble) ? v[1] : v[0]);
            case "BITAND": Need(2); return Call(SqlType.Number, [N(0), N(1)], v => SqlValue.Int(Whole(v[0]) & Whole(v[1])));
            case "BIN_TO_NUM": Need(1, 255); return Call(SqlType.Number, Numbers(0), v => SqlValue.Int(v.Aggregate(0L, (n, x) => n << 1 | Whole(x) & 1)));
            case "WIDTH_BUCKET":
                Need(4);
                return Call(SqlType.Number, Numbers(0), v =>
                {
                    decimal x = v[0].AsDecimal, low = v[1].AsDecimal, high = v[2].AsDecimal, n = decimal.Truncate(v[3].AsDecimal);
                    if (n <= 0) throw Err.Make("2201G", "the number of buckets must be positive").As(30494);
                    if (low == high) throw Err.Make("2201G", "low and high boundaries must differ").As(30493);
                    if (low < high ? x < low : x > low) return SqlValue.Int(0);
                    return low < high ? x >= high ? Number(n + 1) : Number(decimal.Floor((x - low) * n / (high - low)) + 1) : x <= high ? Number(n + 1) : Number(decimal.Floor((low - x) * n / (low - high)) + 1);
                });
            case "ROUND" or "TRUNC" when a.Length is 1 or 2 && a[0].Type.IsFloat:
            {
                var round = f.Name == "ROUND";
                if (a.Length == 1) return Call(a[0].Type, [a[0]], v => SqlValue.Dbl(round ? Math.Round(v[0].AsDouble, MidpointRounding.ToEven) : Math.Truncate(v[0].AsDouble)));
                return Bind(b, f, [b.ToOra(a[0], SqlType.Number, false), a[1]]);
            }

            // ---- Dates
            case "ROUND" or "TRUNC" when a.Length is 1 or 2 && a[0].Type.IsDateTime:
            {
                var round = f.Name == "ROUND";
                return Call(SqlType.OracleDate, [D(0), .. a.Length > 1 ? new[] { T(1) } : []], v => SqlValue.Timestamp(Cut(new DateTime(v[0].Bits), v.Length > 1 ? v[1].AsString.ToUpperInvariant() : "DD", round).Ticks));
            }
            case "ROUND" or "TRUNC": Need(1, 2); return null;
            case "ADD_MONTHS":
                Need(2);
                return Call(SqlType.OracleDate, [D(0), N(1)], v =>
                {
                    var d = new DateTime(v[0].Bits);
                    try
                    {
                        var moved = d.AddMonths((int)Whole(v[1]));
                        // The last day of a month stays the last
                        if (d.Day == DateTime.DaysInMonth(d.Year, d.Month)) moved = moved.AddDays(DateTime.DaysInMonth(moved.Year, moved.Month) - moved.Day);
                        return SqlValue.Timestamp(moved.Ticks);
                    }
                    catch (ArgumentOutOfRangeException) { throw Err.Make("22008", "(full) year must be between -4713 and +9999, and not be 0").As(1841); }
                });
            case "LAST_DAY":
                Need(1);
                return Call(SqlType.OracleDate, [D(0)], v => new DateTime(v[0].Bits) is var d ? SqlValue.Timestamp(d.AddDays(DateTime.DaysInMonth(d.Year, d.Month) - d.Day).Ticks) : default);
            case "MONTHS_BETWEEN":
                Need(2);
                return Call(SqlType.Number, [D(0), D(1)], v =>
                {
                    DateTime x = new(v[0].Bits), y = new(v[1].Bits);
                    var months = (x.Year - y.Year) * 12 + x.Month - y.Month;
                    if (x.Day == y.Day || x.Day == DateTime.DaysInMonth(x.Year, x.Month) && y.Day == DateTime.DaysInMonth(y.Year, y.Month)) return SqlValue.Int(months);
                    var seconds = (x.Day - y.Day) * 86400m + (decimal)(x.TimeOfDay - y.TimeOfDay).TotalSeconds;
                    return SqlValue.Dec(OracleMath.Ratio(new System.Numerics.BigInteger(months * 2678400m + seconds), 2678400));
                });
            case "NEXT_DAY":
                Need(2);
                return Call(SqlType.OracleDate, [D(0), T(1)], v =>
                {
                    var name = v[1].AsString.Trim();
                    var day = name.Length < 3 ? int.TryParse(name, out var n) && n is >= 1 and <= 7 ? n - 1 : -1
                        : Array.FindIndex(Enum.GetNames<DayOfWeek>(), x => string.Compare(x, 0, name, 0, 3, StringComparison.OrdinalIgnoreCase) == 0);
                    if (day < 0) throw Err.Make("22007", "not a valid day of the week").As(1846);
                    var d = new DateTime(v[0].Bits);
                    return SqlValue.Timestamp(d.AddDays((day - (int)d.DayOfWeek + 6) % 7 + 1).Ticks);
                });
            case "NEW_TIME":
                Need(3);
                return Call(SqlType.OracleDate, [D(0), T(1), T(2)], v => SqlValue.Timestamp(v[0].Bits + (long)((Hours(v[2].AsString) - Hours(v[1].AsString)) * TimeSpan.TicksPerHour)));
            case "NUMTODSINTERVAL":
                Need(2);
                return Call(SqlType.DayToSecond with { Length = 9, Scale = 9 }, [N(0), T(1)], v => SqlValue.Span((long)decimal.Round(v[0].AsDecimal * v[1].AsString.Trim().ToUpperInvariant() switch
                {
                    "DAY" => TimeSpan.TicksPerDay, "HOUR" => TimeSpan.TicksPerHour, "MINUTE" => TimeSpan.TicksPerMinute, "SECOND" => TimeSpan.TicksPerSecond, _ => throw Illegal()
                })));
            case "NUMTOYMINTERVAL":
                Need(2);
                return Call(SqlType.YearToMonth with { Length = 9 }, [N(0), T(1)], v => SqlValue.Months((long)OracleText.Round(v[0].AsDecimal * v[1].AsString.Trim().ToUpperInvariant() switch { "YEAR" => 12, "MONTH" => 1, _ => throw Illegal() }, 0)));
            case "TO_DSINTERVAL":
                Need(1);
                return Call(SqlType.DayToSecond with { Length = 9, Scale = 9 }, [T(0)], v => Read(v[0].AsString, false, SqlType.DayToSecond with { Length = 9, Scale = 9 }));
            case "TO_YMINTERVAL":
                Need(1);
                return Call(SqlType.YearToMonth with { Length = 9 }, [T(0)], v => Read(v[0].AsString, true, SqlType.YearToMonth with { Length = 9 }));
            case "FROM_TZ":
                Need(2);
                return Call(new SqlType(SqlTypeCode.TimestampTz, -1, 9), [b.ToOra(a[0], new SqlType(SqlTypeCode.Timestamp, -1, 9), false), T(1)], v => Convert.FromLocal(v[0].Bits, ZoneOf(v[1].AsString)));
            case "SYS_EXTRACT_UTC": Need(1); return Call(new SqlType(SqlTypeCode.Timestamp, -1, 9), [b.ToOra(a[0], new SqlType(SqlTypeCode.TimestampTz, -1, 9), false)], v => SqlValue.Timestamp(v[0].Bits));
            case "TZ_OFFSET":
                Need(1);
                return new XCall(f.Name, Text, [T(0)], (c, v) => SqlValue.Str(Convert.Offset((int)(v[0].AsString.Trim().ToUpperInvariant() switch { "SESSIONTIMEZONE" => c.Zone, "DBTIMEZONE" => TimeZoneInfo.Utc, _ => ZoneOf(v[0].AsString) }).GetUtcOffset(c.Now).TotalMinutes)));

            // ---- The session
            case "USERENV" or "SYS_CONTEXT":
            {
                Need(f.Name == "USERENV" ? 1 : 2, f.Name == "USERENV" ? 1 : 3);
                var own = f.Name == "USERENV";
                return new XCall(f.Name, Text, [T(0), .. own ? [] : new[] { T(1) }], (c, v) =>
                    !own && !v[0].AsString.Equals("USERENV", StringComparison.OrdinalIgnoreCase) ? SqlValue.Null : Environment(c, v[^1].AsString.ToUpperInvariant()), true, true);
            }
            case "LNNVL": Need(1); return new XCall(f.Name, SqlType.Boolean, a, (_, v) => SqlValue.Bool(v[0].IsNull || !v[0].IsTrue), strict: false);
            case "GROUP_ID": throw Err.Make("42803", "GROUP_ID needs GROUP BY.", f.Pos).As(30481);
        }
        return null;

        void Need(int least, int most = -1) => Count(f, a.Length, least, most);
        X T(int i) => b.ToText(a[i]);
        X N(int i) => b.NumberOra(a[i]);
        X[] Numbers(int from) => [.. a.Skip(from).Select(b.NumberOra)];
        X D(int i) => b.ToOra(a[i], SqlType.OracleDate, false);
        X Call(SqlType type, X[] args, Func<SqlValue[], SqlValue> g) => new XCall(f.Name, type, args, (_, v) => g(v));

        X One(Func<decimal, decimal> exact, Func<double, double> quick)
        {
            Need(1);
            if (a[0].Type.IsFloat) return Call(SqlType.Double, [a[0]], v => SqlValue.Dbl(quick(v[0].AsDouble)));
            return Call(SqlType.Number, [N(0)], v => Number(exact(v[0].AsDecimal)));
        }

        X Two(Func<decimal, decimal, decimal> exact, Func<double, double, double> quick)
        {
            Need(2);
            if (a[0].Type.IsFloat || a[1].Type.IsFloat) return Call(SqlType.Double, [N(0), N(1)], v => SqlValue.Dbl(quick(v[0].AsDouble, v[1].AsDouble)));
            return Call(SqlType.Number, [N(0), N(1)], v => Number(exact(v[0].AsDecimal, v[1].AsDecimal)));
        }

        // Only the first ones may not be NULL; the flags are a text, and what stands between them numbers
        X Matched(SqlType type, int flags, int needed, Func<SqlValue[], SqlValue> g)
        {
            var by = f.Name == "REGEXP_REPLACE" ? 2 : -1;
            var args = a.Select((x, i) => i < 2 || i == flags || i == by ? b.ToText(x) : b.NumberOra(x)).ToArray();
            return new XCall(f.Name, type, args, (_, v) =>
            {
                for (var i = 0; i < v.Length; i++) if (v[i].IsNull && i != flags && i != by && !(needed == 2 && i == 1)) return SqlValue.Null;
                return g(v);
            }, strict: false);
        }
    }

    private static DnpDbException Illegal() => Err.Make("22023", "illegal argument for function").As(1760);
    private static long Whole(in SqlValue v) => (long)decimal.Truncate(v.AsDecimal);
    private static SqlValue Number(decimal d) => SqlValue.Dec(OracleText.Strip(d));
    private static string Flags(SqlValue[] v, int i) => v.Length > i && !v[i].IsNull ? v[i].AsString : "";
    private static int Place(SqlValue[] v, int i) => v.Length <= i ? 1 : Whole(v[i]) is >= 1 and <= int.MaxValue and var n ? (int)n : throw OutOfRange(Whole(v[i]));

    private static void Count(FunctionExpr f, int n, int least, int most)
    {
        if (most < 0) most = least;
        // Some know only that the number is wrong
        if ((n < least || n > most) && (least == most && least <= 1 || f.Name is "NVL" or "NVL2" or "LENGTH")) throw Err.Make("42883", "invalid number of arguments", f.Pos).As(909);
        if (n < least) throw Err.Make("42883", $"{f.Name} has not enough arguments.", f.Pos).As(938);
        if (n > most) throw Err.Make("42883", $"{f.Name} has too many arguments.", f.Pos).As(939);
    }

    private static long InStr(string s, string what, long from, long occurrence)
    {
        if (occurrence < 1) throw OutOfRange(occurrence);
        if (from == 0) return 0;
        if (from > 0)
        {
            for (var at = (int)Math.Min(from - 1, s.Length); (at = s.IndexOf(what, at, StringComparison.Ordinal)) >= 0; at++) if (--occurrence == 0) return at + 1;
            return 0;
        }
        for (var at = s.Length + from; at >= 0; at--)
            if (string.CompareOrdinal(s, (int)at, what, 0, what.Length) == 0 && --occurrence == 0) return at + 1;
        return 0;
    }

    private static string Soundex(string s)
    {
        const string codes = "01230120022455012623010202";
        var sb = new StringBuilder();
        var last = '0';
        foreach (var c in s.ToUpperInvariant())
        {
            if (c is < 'A' or > 'Z') continue;
            var code = codes[c - 'A'];
            if (sb.Length == 0) sb.Append(c);
            else if (code != '0' && code != last) sb.Append(code);
            last = code;
            if (sb.Length == 4) break;
        }
        return sb.Length == 0 ? "" : sb.ToString().PadRight(4, '0');
    }

    /// <summary>The beginning of a year, month, week and so on, or the nearest one.</summary>
    private static DateTime Cut(DateTime d, string format, bool round)
    {
        var day = d.Date;
        switch (format)
        {
            case "CC" or "SCC": return new DateTime((d.Year - 1) / 100 * 100 + 1 + (round && (d.Year - 1) % 100 >= 50 ? 100 : 0), 1, 1);
            case "SYYYY" or "YYYY" or "YEAR" or "SYEAR" or "YYY" or "YY" or "Y": return new DateTime(d.Year + (round && d.Month >= 7 ? 1 : 0), 1, 1);
            case "IYYY" or "IYY" or "IY" or "I":
            {
                var year = ISOWeek.GetYear(d) + (round && d.Month >= 7 ? 1 : 0);
                return ISOWeek.ToDateTime(year, 1, DayOfWeek.Monday);
            }
            case "Q":
            {
                var start = new DateTime(d.Year, (d.Month - 1) / 3 * 3 + 1, 1);
                return round && d >= start.AddMonths(1).AddDays(15) ? start.AddMonths(3) : start;
            }
            case "MONTH" or "MON" or "MM" or "RM": return new DateTime(d.Year, d.Month, 1).AddMonths(round && d.Day >= 16 ? 1 : 0);
            case "WW": return Week(new DateTime(d.Year, 1, 1).DayOfWeek);
            case "W": return Week(new DateTime(d.Year, d.Month, 1).DayOfWeek);
            case "IW": return Week(DayOfWeek.Monday);
            case "DAY" or "DY" or "D": return Week(DayOfWeek.Sunday);
            case "DDD" or "DD" or "J": return day.AddDays(round && d.Hour >= 12 ? 1 : 0);
            case "HH" or "HH12" or "HH24": return day.AddHours(d.Hour + (round && d.Minute >= 30 ? 1 : 0));
            case "MI": return day.AddMinutes(d.Hour * 60 + d.Minute + (round && d.Second >= 30 ? 1 : 0));
            default: throw Err.Make("22007", "date format not recognized").As(1821);
        }

        DateTime Week(DayOfWeek first)
        {
            var start = day.AddDays(-(((int)d.DayOfWeek - (int)first + 7) % 7));
            return round && d >= start.AddDays(3.5) ? start.AddDays(7) : start;
        }
    }

    private static double Hours(string zone) => zone.Trim().ToUpperInvariant() switch
    {
        "GMT" => 0, "AST" => -4, "ADT" => -3, "BST" => -11, "BDT" => -10, "CST" => -6, "CDT" => -5, "EST" => -5, "EDT" => -4, "HST" => -10, "HDT" => -9,
        "MST" => -7, "MDT" => -6, "NST" => -3.5, "PST" => -8, "PDT" => -7, "YST" => -9, "YDT" => -8, _ => throw Err.Make("22009", "illegal time zone specified").As(1857)
    };

    private static TimeZoneInfo ZoneOf(string name)
    {
        try { return Binder.Zone(name.Trim()); }
        catch (DnpDbException) { throw Err.Make("22009", "timezone region not found").As(1882); }
    }

    // '1 02:03:04' and 'P1DT2H', '1-2' and 'P1Y2M'
    private static SqlValue Read(string text, bool months, SqlType type)
    {
        text = text.Trim();
        if (!text.TrimStart('-').StartsWith('P')) return Convert.Interval(text, type) ?? throw Err.Make("22007", "the interval is invalid").As(1867);
        try { return months ? SqlValue.Months(Months(text)) : SqlValue.Span(System.Xml.XmlConvert.ToTimeSpan(text).Ticks); }
        catch (Exception ex) when (ex is FormatException or OverflowException) { throw Err.Make("22007", "the interval is invalid").As(1867); }

        static long Months(string s)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s, @"^(-?)P(?:(\d+)Y)?(?:(\d+)M)?");
            var n = (m.Groups[2].Success ? long.Parse(m.Groups[2].Value) : 0) * 12 + (m.Groups[3].Success ? long.Parse(m.Groups[3].Value) : 0);
            return m.Groups[1].Length > 0 ? -n : n;
        }
    }

    private static SqlValue Environment(Ctx c, string name)
    {
        var user = c.Root.Catalog.Shown(c.Session.Dialect.DefaultSchema);
        return name switch
        {
            "CURRENT_SCHEMA" => SqlValue.Str(c.Root.Catalog.Shown(c.Session.Schema)),
            "SESSION_USER" or "CURRENT_USER" or "AUTHENTICATED_IDENTITY" => SqlValue.Str(user),
            "DB_NAME" or "CON_NAME" or "SERVICE_NAME" or "INSTANCE_NAME" or "DB_UNIQUE_NAME" => SqlValue.Str(user),
            "LANGUAGE" => SqlValue.Str("AMERICAN_AMERICA.AL32UTF8"), "LANG" => SqlValue.Str("US"),
            "NLS_DATE_FORMAT" => SqlValue.Str(c.Session.Nls.Date), "NLS_DATE_LANGUAGE" => SqlValue.Str("AMERICAN"), "NLS_TERRITORY" => SqlValue.Str("AMERICA"), "NLS_CURRENCY" => SqlValue.Str("$"),
            "NLS_CALENDAR" => SqlValue.Str("GREGORIAN"), "NLS_SORT" => SqlValue.Str("BINARY"),
            "ISDBA" => SqlValue.Str("FALSE"), "SID" or "SESSIONID" => SqlValue.Str("1"), "INSTANCE" or "CON_ID" or "ENTRYID" => SqlValue.Str("1"),
            "SESSION_USERID" or "CURRENT_USERID" or "CURRENT_SCHEMAID" => SqlValue.Str("100"),
            "HOST" or "SERVER_HOST" or "TERMINAL" => SqlValue.Str("localhost"), "IP_ADDRESS" => SqlValue.Str("127.0.0.1"), "OS_USER" => SqlValue.Str("dnpdb"), "NETWORK_PROTOCOL" => SqlValue.Str("tcp"),
            "MODULE" or "ACTION" or "CLIENT_IDENTIFIER" or "CLIENT_INFO" => c.Session.Notes.GetValueOrDefault(name),
            "PROXY_USER" or "CURRENT_SQL" or "CURRENT_EDITION_NAME" or "SESSION_EDITION_NAME" or "BG_JOB_ID" or "FG_JOB_ID" or "ACTION_NAME" => SqlValue.Null,
            _ => throw Err.Make("22023", "invalid USERENV attribute").As(2003)
        };
    }
}

/// <summary>A value, or another one if a conversion in it fails.</summary>
internal sealed class XTry : X
{
    private readonly X _e, _otherwise;
    public XTry(X e, X otherwise)
    {
        (_e, _otherwise, Type) = (e, otherwise, e.Type);
        (Slots, Volatile, HasSubquery) = (e.Slots | otherwise.Slots, e.Volatile || otherwise.Volatile, e.HasSubquery || otherwise.HasSubquery);
    }
    public override SqlValue Eval(Ctx c)
    {
        try { return _e.Eval(c); }
        catch (DnpDbException ex) when (ex.SqlState.StartsWith("22")) { return _otherwise.Eval(c); }
    }
    public override string ToString() => $"TRY({_e}, {_otherwise})";
}
