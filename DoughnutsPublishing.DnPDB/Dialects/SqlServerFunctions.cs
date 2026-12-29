using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArrayNode = System.Text.Json.Nodes.JsonArray;
using ObjectNode = System.Text.Json.Nodes.JsonObject;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions that SQL Server has and ISO SQL does not, or that do something else there. What is not here is in <see cref="Functions"/>.</summary>
internal static class SqlServerFunctions
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly SqlType Precise = SqlType.Timestamp;

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- Operators
            case "%": return b.ArithmeticTSql("%", a[0], a[1], f.Pos);
            case "~":
                if (a[0].Type.Code == SqlTypeCode.Boolean) return Call(SqlServerTypes.Bit, v => SqlValue.Bool(!v[0].IsTrue));
                Integer(0);
                return Call(a[0].Type, v => SqlValue.Int(a[0].Type.Variant == Variant.Byte ? (byte)~v[0].Bits : ~v[0].Bits));
            case "&" or "|" or "^":
            {
                var both = a[0].Type.Code == SqlTypeCode.Boolean && a[1].Type.Code == SqlTypeCode.Boolean;
                if (!both) { Integer(0); Integer(1); }
                var op = f.Name;
                return Call(both ? SqlServerTypes.Bit : SqlServerTypes.Common(a[0].Type, a[1].Type)!, v =>
                {
                    var n = op switch { "&" => v[0].Bits & v[1].Bits, "|" => v[0].Bits | v[1].Bits, _ => v[0].Bits ^ v[1].Bits };
                    return both ? SqlValue.Bool(n != 0) : SqlValue.Int(n);
                });
            }

            // ---- NULL and choices
            case "ISNULL":
                Need(2);
                if (a[0].Type.IsNull) return a[1];
                return new XCoalesce([a[0], b.Cast(a[1], a[0].Type, f.Pos)], a[0].Type);
            case "IIF":
            {
                Need(3);
                if (a[0].Type.Code is not (SqlTypeCode.Boolean or SqlTypeCode.Null)) throw Wrong(0, "a condition");
                var both = b.Unify([a[1], a[2]], f.Pos, out var type);
                return new XCase([(a[0], both[0])], both[1], type);
            }
            case "CHOOSE":
            {
                Need(2, int.MaxValue);
                Integer(0);
                var choices = b.Unify(a[1..], f.Pos, out var type);
                return new XCase([.. choices.Select((x, i) => (b.Compare(BinOp.Eq, a[0], new XConst(SqlValue.Int(i + 1), SqlType.Integer), f.Pos), x))], null, type);
            }
            case "GREATEST" or "LEAST":
            {
                // Unlike in ISO SQL, NULL does not count
                Need(1, int.MaxValue);
                a = b.Unify(a, f.Pos, out var type);
                var sign = f.Name == "GREATEST" ? 1 : -1;
                return new XCall(f.Name, type, a, (_, v) => v.Aggregate(SqlValue.Null, (best, x) => x.IsNull || !best.IsNull && SqlValue.Compare(x, best) * sign <= 0 ? best : x), strict: false);
            }

            // ---- Strings
            case "LEN": Need(1); Text(0); return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsString.AsSpan().TrimEnd(' ').Length));
            case "DATALENGTH":
            {
                Need(1);
                var t = a[0].Type;
                if (t.IsString) return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsString.Length * (t.Variant is Variant.National or Variant.Json ? 2 : 1)));
                if (t.IsBinary) return Call(SqlType.Integer, v => SqlValue.Int(v[0].AsBytes.Length));
                return Call(SqlType.Integer, _ => SqlValue.Int(Size(t)));
            }
            case "CHARINDEX":
                Need(2, 3);
                Text(0);
                Text(1);
                if (a.Length > 2) Number(2);
                return Call(SqlType.Integer, v =>
                {
                    var from = v.Length > 2 ? (int)Math.Clamp(Whole(v[2]) - 1, 0, int.MaxValue) : 0;
                    return SqlValue.Int(v[0].AsString.Length == 0 || from >= v[1].AsString.Length ? 0 : Index(v[1].AsString, v[0].AsString, from) + 1);
                });
            case "PATINDEX": Need(2); Text(0); Text(1); return Call(SqlType.Integer, v => SqlValue.Int(XLike.Position(v[0].AsString, v[1].AsString)));
            case "REPLACE":
                Need(3);
                for (var i = 0; i < 3; i++) Text(i);
                return Call(Long(0), v =>
                {
                    var (s, old, made) = (v[0].AsString, v[1].AsString, v[2].AsString);
                    if (old.Length == 0) return v[0];
                    var sb = new StringBuilder();
                    var at = 0;
                    for (int next; (next = Index(s, old, at)) >= 0; at = next + old.Length) sb.Append(s, at, next - at).Append(made);
                    return SqlValue.Str(sb.Append(s, at, s.Length - at).ToString());
                });
            case "STUFF":
                Need(4);
                Text(0);
                Number(1);
                Number(2);
                Text(3);
                return new XCall("STUFF", Long(0), a, (_, v) =>
                {
                    if (v[0].IsNull || v[1].IsNull || v[2].IsNull) return SqlValue.Null;
                    var (s, start, n) = (v[0].AsString, Whole(v[1]) - 1, Whole(v[2]));
                    if (start < 0 || start >= s.Length || n < 0) return SqlValue.Null;
                    return SqlValue.Str(s[..(int)start] + (v[3].IsNull ? "" : v[3].AsString) + s[(int)Math.Min(s.Length, start + n)..]);
                }, strict: false);
            case "LEFT" or "RIGHT":
            {
                Need(2);
                Text(0);
                Number(1);
                var left = f.Name == "LEFT";
                return Call(Long(0), v =>
                {
                    var (s, n) = (v[0].AsString, Whole(v[1]));
                    if (n < 0) throw Err.Make("22011", $"The length for {f.Name} cannot be negative.");
                    return SqlValue.Str(n >= s.Length ? s : left ? s[..(int)n] : s[^(int)n..]);
                });
            }
            case "REPLICATE":
                Need(2);
                Text(0);
                Number(1);
                return Call(Long(0), v => Whole(v[1]) is var n and >= 0 ? SqlValue.Str(new StringBuilder().Insert(0, v[0].AsString, (int)Math.Min(n, 100_000_000)).ToString()) : SqlValue.Null);
            case "SPACE": Need(1); Number(0); return Call(SqlType.VarChar, v => Whole(v[0]) is var n and >= 0 ? SqlValue.Str(new string(' ', (int)Math.Min(n, 100_000_000))) : SqlValue.Null);
            case "REVERSE": Need(1); Text(0); return Call(a[0].Type, v => { var c = v[0].AsString.ToCharArray(); Array.Reverse(c); return SqlValue.Str(new string(c)); });
            case "CONCAT" or "CONCAT_WS":
            {
                var separated = f.Name == "CONCAT_WS";
                Need(separated ? 3 : 2, int.MaxValue);
                for (var i = 0; i < a.Length; i++) Text(i);
                var national = Array.Exists(a, x => x.Type.Variant is Variant.National or Variant.Json);
                // NULL counts as nothing, and as a part of CONCAT_WS it gets no separator
                return new XCall(f.Name, national ? SqlServerTypes.NVarChar : SqlType.VarChar, a, (_, v) => SqlValue.Str(separated
                    ? string.Join(v[0].IsNull ? "" : v[0].AsString, v.Skip(1).Where(x => !x.IsNull).Select(x => x.AsString)) : string.Concat(v.Select(x => x.IsNull ? "" : x.AsString))), strict: false);
            }
            case "QUOTENAME":
                Need(1, 2);
                Text(0);
                if (a.Length > 1) Text(1);
                return Call(new SqlType(SqlTypeCode.VarChar, 258) { Variant = Variant.National }, v =>
                {
                    if (v[0].AsString.Length > 128) return SqlValue.Null;
                    var (open, close) = (v.Length > 1 ? v[1].AsString : "[") switch
                    {
                        "[" or "]" => ('[', ']'), "(" or ")" => ('(', ')'), "<" or ">" => ('<', '>'), "{" or "}" => ('{', '}'), "'" => ('\'', '\''), "\"" => ('"', '"'), "`" => ('`', '`'), _ => default
                    };
                    return open == 0 ? SqlValue.Null : SqlValue.Str(open + v[0].AsString.Replace(close.ToString(), $"{close}{close}") + close);
                });
            case "ASCII" or "UNICODE":
                Need(1);
                Text(0);
                return Call(SqlType.Integer, v => v[0].AsString.Length == 0 ? SqlValue.Null : SqlValue.Int(f.Name == "ASCII" ? SqlServerText.Encode(v[0].AsString[..1], false)[0] : v[0].AsString[0]));
            case "CHAR" or "NCHAR":
            {
                Need(1);
                Number(0);
                var limit = f.Name == "CHAR" ? 255 : 65535;
                return Call(new SqlType(SqlTypeCode.VarChar, 1) { Variant = limit == 255 ? Variant.None : Variant.National }, v => Whole(v[0]) is var n and >= 0 && n <= limit ? SqlValue.Str(((char)n).ToString()) : SqlValue.Null);
            }
            case "STR":
                Need(1, 3);
                for (var i = 0; i < a.Length; i++) Number(i);
                return Call(SqlType.VarChar, v =>
                {
                    var (n, scale) = (v.Length > 1 ? (int)Whole(v[1]) : 10, v.Length > 2 ? (int)Math.Clamp(Whole(v[2]), 0, 16) : 0);
                    var s = Convert.Rescale(v[0].AsDecimal, scale).ToString(Inv);
                    // Decimals go before the number does not fit at all
                    if (s.Length > n && scale > 0 && s.IndexOf('.') is var dot && dot <= n) s = Convert.Rescale(v[0].AsDecimal, Math.Max(0, n - dot - 1)).ToString(Inv);
                    return SqlValue.Str(s.Length > n ? new string('*', n) : s.PadLeft(n));
                });
            case "TRANSLATE":
                Need(3);
                for (var i = 0; i < 3; i++) Text(i);
                return Call(a[0].Type, v =>
                {
                    var (from, to) = (v[1].AsString, v[2].AsString);
                    if (from.Length != to.Length) throw Err.Make("22023", "The second and third argument of TRANSLATE must have the same length.");
                    return SqlValue.Str(string.Concat(v[0].AsString.Select(c => Index(from, c.ToString(), 0) is var i and >= 0 ? to[i] : c)));
                });
            case "SOUNDEX": Need(1); Text(0); return Call(new SqlType(SqlTypeCode.VarChar, 4), v => SqlValue.Str(Soundex(v[0].AsString)));
            case "DIFFERENCE": Need(2); Text(0); Text(1); return Call(SqlType.Integer, v => SqlValue.Int(Soundex(v[0].AsString).Zip(Soundex(v[1].AsString)).Count(p => p.First == p.Second)));
            case "FORMAT":
                Need(2, 3);
                Text(1);
                if (a.Length > 2) Text(2);
                if (!a[0].Type.IsNumber && !a[0].Type.IsDateTime && !a[0].Type.IsNull) throw Wrong(0, "a number or a date");
                return Call(SqlServerTypes.NVarChar with { Length = 4000 }, v => Formatted(v));
            case "XMLTEXT": Need(1); return Call(SqlServerTypes.NVarChar, v => SqlValue.Str(SqlServerRows.XmlText(v[0].AsString)));

            // ---- Numbers
            case "ROUND":
            {
                Need(1, 3);
                Number(0);
                // EF Core writes it with one argument
                if (a.Length == 1) a = [a[0], new XConst(SqlValue.Int(0), SqlType.Integer)];
                Number(1);
                if (a.Length > 2) Number(2);
                var t = a[0].Type.IsInteger && a[0].Type.Code < SqlTypeCode.Integer ? SqlType.Integer : a[0].Type.Code == SqlTypeCode.Real ? SqlType.Double : a[0].Type;
                return Call(t, v =>
                {
                    var (n, cut) = ((int)Math.Clamp(Whole(v[1]), -28, 28), v.Length > 2 && Whole(v[2]) != 0);
                    if (v[0].Kind == Kind.Double && Math.Abs(v[0].AsDouble) > 1e27) return v[0];
                    var d = v[0].AsDecimal;
                    var mode = cut ? MidpointRounding.ToZero : MidpointRounding.AwayFromZero;
                    d = n >= 0 ? decimal.Round(d, n, mode) : decimal.Round(d / Convert.Power10(-n), mode) * Convert.Power10(-n);
                    return v[0].Kind switch { Kind.Integer => Convert.Cast(SqlValue.Dec(d), t), Kind.Double => SqlValue.Dbl((double)d), _ => SqlValue.Dec(t.Length >= 0 ? Convert.Rescale(d, Math.Min(t.Scale, SqlType.MaxPrecision)) : d) };
                });
            }
            case "CEILING" or "FLOOR" when a.Length == 1 && a[0].Type is { Code: SqlTypeCode.Numeric, Length: >= 0 }:
            {
                var up = f.Name == "CEILING";
                var money = SqlServerTypes.IsMoney(a[0].Type);
                return Call(money ? a[0].Type : new SqlType(SqlTypeCode.Numeric, a[0].Type.Length), v => SqlValue.Dec(Convert.Rescale(up ? Math.Ceiling(v[0].AsDecimal) : Math.Floor(v[0].AsDecimal), money ? 4 : 0)));
            }
            case "SIGN":
                Need(1);
                Number(0);
                return Call(a[0].Type, v => v[0].Kind switch { Kind.Integer => SqlValue.Int(Math.Sign(v[0].Bits)), Kind.Double => SqlValue.Dbl(Math.Sign(v[0].AsDouble)), _ => SqlValue.Dec(Convert.Rescale(Math.Sign(v[0].AsDecimal), Math.Clamp(a[0].Type.Scale, 0, SqlType.MaxPrecision))) });
            case "POWER":
            {
                Need(2);
                Number(0);
                Number(1);
                // The result has the type of the first argument
                var t = a[0].Type.IsInteger ? a[0].Type.Code == SqlTypeCode.BigInt ? SqlType.BigInt : SqlType.Integer : a[0].Type.IsFloat ? SqlType.Double : a[0].Type.Length < 0 ? SqlType.Numeric : new SqlType(SqlTypeCode.Numeric, 38, a[0].Type.Scale);
                return Call(t, v =>
                {
                    if (v[0].Kind != Kind.Double && Whole(v[1]) is var n and >= 0 and < 100 && v[1].AsDecimal == n)
                    {
                        try
                        {
                            var d = 1m;
                            for (var i = 0; i < n; i++) d *= v[0].AsDecimal;
                            return Convert.Cast(SqlValue.Dec(d), t);
                        }
                        catch (OverflowException) { throw Err.Make("22003", "The result of POWER is out of range."); }
                    }
                    var p = Math.Pow(v[0].AsDouble, v[1].AsDouble);
                    return double.IsFinite(p) ? Convert.Cast(SqlValue.Dbl(p), t) : throw Err.Make("22003", "The result of POWER is out of range.");
                });
            }
            case "SQUARE": Need(1); return Float(x => x * x);
            case "SQRT": Need(1); return Float(x => x >= 0 ? Math.Sqrt(x) : throw Err.Make("2201F", "The square root of a negative number does not exist."));
            case "LOG" when a.Length == 1: return Float(x => x > 0 ? Math.Log(x) : throw NoLogarithm());
            // The base comes second
            case "LOG": Need(1, 2); Number(0); Number(1); return Call(SqlType.Double, v => v[0].AsDouble > 0 && v[1].AsDouble > 0 ? SqlValue.Dbl(Math.Log(v[0].AsDouble) / Math.Log(v[1].AsDouble)) : throw NoLogarithm());
            case "PI": Need(0); return new XConst(SqlValue.Dbl(Math.PI), SqlType.Double);
            case "COT": Need(1); return Float(x => 1 / Math.Tan(x));
            case "ATN2": return Functions.Bind(b, f with { Name = "ATAN2" }, a);
            case "DEGREES" or "RADIANS":
            {
                Need(1);
                Number(0);
                var degrees = f.Name == "DEGREES";
                var t = a[0].Type.IsInteger ? a[0].Type : a[0].Type.IsFloat || a[0].Type.IsNull ? SqlType.Double : new SqlType(SqlTypeCode.Numeric, 38, 18);
                return Call(t, v => Convert.Cast(SqlValue.Dbl(degrees ? v[0].AsDouble * 180 / Math.PI : v[0].AsDouble * Math.PI / 180), t));
            }
            case "RAND":
                Need(0, 1);
                if (a.Length == 0) return new XCall("RAND", SqlType.Double, a, (_, _) => SqlValue.Dbl(Random.Shared.NextDouble()), true, true);
                Number(0);
                return Call(SqlType.Double, v => SqlValue.Dbl(new Random((int)Whole(v[0])).NextDouble()));
            case "ISNUMERIC":
                Need(1);
                if (a[0].Type.IsNumber) return new XCall("ISNUMERIC", SqlType.Integer, a, (_, v) => SqlValue.Int(v[0].IsNull ? 0 : 1), strict: false);
                Text(0);
                return new XCall("ISNUMERIC", SqlType.Integer, a, (_, v) => SqlValue.Int(!v[0].IsNull && IsNumeric(v[0].AsString.Trim()) ? 1 : 0), strict: false);

            // ---- Dates and times
            case "GETDATE": Need(0); return Now(SqlServerTypes.DateTime, false);
            case "GETUTCDATE": Need(0); return Now(SqlServerTypes.DateTime, true);
            case "SYSDATETIME": Need(0); return Now(Precise, false);
            case "SYSUTCDATETIME": Need(0); return Now(Precise, true);
            case "SYSDATETIMEOFFSET": Need(0); return new XCall("SYSDATETIMEOFFSET", SqlType.TimestampTz, [], (c, _) => TimeZoneInfo.ConvertTime(c.Now, c.Zone) is var n ? SqlValue.TimestampTz(n.UtcTicks, (int)n.Offset.TotalMinutes) : default);
            case "DATEADD":
            {
                Need(3);
                var part = Part();
                Number(1);
                var t = Date(2);
                if (part is "NANOSECOND" or "MICROSECOND" or "MILLISECOND" or "SECOND" or "MINUTE" or "HOUR" ? t.Code == SqlTypeCode.Date : t.Code == SqlTypeCode.Time) throw Err.Make("42804", $"DATEADD has no {part} for {t}.", f.Pos);
                a = a[1..];
                return new XCall($"DATEADD {part}", t, a, (_, v) => Add(part, Whole(v[0]), v[1], t));
            }
            case "DATEDIFF" or "DATEDIFF_BIG":
            {
                Need(3);
                var part = Part();
                Date(1);
                Date(2);
                a = a[1..];
                var t = f.Name == "DATEDIFF" ? SqlType.Integer : SqlType.BigInt;
                return new XCall($"DATEDIFF {part}", t, a, (_, v) => Difference(part, Ticks(v[0]), Ticks(v[1])) is var n && (t.Code == SqlTypeCode.BigInt || n == (int)n) ? SqlValue.Int(n)
                    : throw Err.Make("22003", "The difference is too large for DATEDIFF. Use DATEDIFF_BIG or a larger part."));
            }
            case "DATEPART" or "DATENAME":
            {
                Need(2);
                var part = Part();
                var t = Date(1);
                a = a[1..];
                if (f.Name == "DATEPART") return new XCall($"DATEPART {part}", SqlType.Integer, a, (_, v) => SqlValue.Int(PartOf(part, v[0], t)));
                return new XCall($"DATENAME {part}", new SqlType(SqlTypeCode.VarChar, 30) { Variant = Variant.National }, a, (_, v) => SqlValue.Str(part switch
                {
                    "MONTH" => new DateTime(Local(v[0])).ToString("MMMM", Inv), "WEEKDAY" => new DateTime(Local(v[0])).ToString("dddd", Inv),
                    "TZOFFSET" => Convert.Offset(v[0].OffsetMinutes), _ => PartOf(part, v[0], t).ToString(Inv)
                }));
            }
            case "YEAR" or "MONTH" or "DAY":
            {
                Need(1);
                var part = f.Name;
                var t = Date(0);
                return Call(SqlType.Integer, v => SqlValue.Int(PartOf(part, v[0], t)));
            }
            case "DATETRUNC":
            {
                Need(2);
                var part = Part();
                var t = Date(1);
                a = a[1..];
                return new XCall($"DATETRUNC {part}", t, a, (_, v) => Ended(Truncated(part, Local(v[0])), v[0], t));
            }
            case "EOMONTH":
                Need(1, 2);
                Date(0);
                if (a.Length > 1) Number(1);
                return new XCall("EOMONTH", SqlType.Date, a, (_, v) =>
                {
                    if (v[0].IsNull) return SqlValue.Null;
                    var d = new DateTime(Local(v[0])).AddMonths(v.Length > 1 && !v[1].IsNull ? (int)Whole(v[1]) : 0);
                    return SqlValue.Date(new DateOnly(d.Year, d.Month, DateTime.DaysInMonth(d.Year, d.Month)));
                }, strict: false);
            case "DATEFROMPARTS": Need(3); return FromParts(SqlType.Date, 0);
            case "DATETIMEFROMPARTS": Need(7); return FromParts(SqlServerTypes.DateTime, 3);
            case "SMALLDATETIMEFROMPARTS": Need(5); return FromParts(new SqlType(SqlTypeCode.Timestamp) { Variant = Variant.SmallDateTime }, 0);
            case "DATETIME2FROMPARTS": Need(8); return FromParts(new SqlType(SqlTypeCode.Timestamp, -1, Constant(7)), Constant(7));
            case "DATETIMEOFFSETFROMPARTS": Need(10); return FromParts(new SqlType(SqlTypeCode.TimestampTz, -1, Constant(9)), Constant(9));
            case "TIMEFROMPARTS": Need(5); return FromParts(new SqlType(SqlTypeCode.Time, -1, Constant(4)), Constant(4));
            case "SWITCHOFFSET" or "TODATETIMEOFFSET":
            {
                Need(2);
                var keeps = f.Name == "SWITCHOFFSET";
                if (keeps ? a[0].Type.Code != SqlTypeCode.TimestampTz : a[0].Type.Code != SqlTypeCode.Timestamp) a[0] = b.Cast(a[0], keeps ? SqlType.TimestampTz : Precise, f.Pos);
                return Call(new SqlType(SqlTypeCode.TimestampTz, -1, a[0].Type.Scale), v =>
                {
                    var minutes = v[1].Kind == Kind.Integer ? (int)v[1].Bits : v[1].Kind == Kind.String && Convert.TryOffset(v[1].AsString, out var m) ? m : throw Err.Make("22009", $"'{v[1]}' is not a valid offset.");
                    return SqlValue.TimestampTz(keeps ? v[0].Bits : v[0].Bits - minutes * TimeSpan.TicksPerMinute, minutes);
                });
            }
            case "ISDATE":
                Need(1);
                if (a[0].Type.IsDateTime) return new XCall("ISDATE", SqlType.Integer, a, (_, v) => SqlValue.Int(v[0].IsNull ? 0 : 1), strict: false);
                Text(0);
                return new XCall("ISDATE", SqlType.Integer, a, (_, v) => SqlValue.Int(!v[0].IsNull && v[0].AsString.Trim().Length > 0 && SqlServerText.Read(v[0].AsString, SqlServerTypes.DateTime, -1, out var ticks, out int? _) && ticks >= new DateTime(1753, 1, 1).Ticks ? 1 : 0), strict: false);

            // ---- Identifiers, hashes
            case "STRING_ESCAPE":
                Need(2);
                Text(0);
                Text(1);
                return Call(SqlServerTypes.NVarChar, v => v[1].AsString.Equals("json", StringComparison.OrdinalIgnoreCase) ? SqlValue.Str(SqlServerRows.Quoted(v[0].AsString)[1..^1]) : throw Err.Make("22023", $"STRING_ESCAPE does not know {v[1].AsString}."));
            case "$PARSE": Text(0); Text(1); return Call(SqlType.VarChar, v => SqlValue.Str(Parsed(v[0].AsString, v[1].AsString, v[2].Bits != 0)));
            case "CRYPT_GEN_RANDOM":
                Need(1);
                Number(0);
                return new XCall(f.Name, new SqlType(SqlTypeCode.VarBinary, 8000), a, (_, v) => SqlValue.Bytes(RandomNumberGenerator.GetBytes((int)Math.Clamp(Whole(v[0]), 1, 8000))), true);
            case "NEWID" or "NEWSEQUENTIALID": Need(0); return new XCall("NEWID", SqlType.Uuid, a, (_, _) => SqlValue.Uuid(Guid.NewGuid()), true, true);
            case "CHECKSUM" or "BINARY_CHECKSUM":
            {
                // Not the numbers of SQL Server, but the same for the same values
                Need(1, int.MaxValue);
                var exact = f.Name != "CHECKSUM";
                return new XCall(f.Name, SqlType.Integer, a, (_, v) =>
                {
                    var h = 17;
                    foreach (var x in v)
                        foreach (var ch in x.IsNull ? "\0" : exact || x.Kind != Kind.String ? x.ToString() : x.AsString.TrimEnd(' ').ToUpperInvariant()) h = unchecked(h * 31 + ch);
                    return SqlValue.Int(h);
                }, strict: false);
            }
            case "HASHBYTES":
                Need(2);
                Text(0);
                if (!a[1].Type.IsBinary) { Text(1); a[1] = b.Cast(a[1], SqlType.VarBinary, f.Pos); }
                return Call(new SqlType(SqlTypeCode.VarBinary, 8000), v => SqlValue.Bytes(v[0].AsString.ToUpperInvariant() switch
                {
                    "MD5" => MD5.HashData(v[1].AsBytes), "SHA" or "SHA1" => SHA1.HashData(v[1].AsBytes), "SHA2_256" => SHA256.HashData(v[1].AsBytes), "SHA2_512" => SHA512.HashData(v[1].AsBytes),
                    var other => throw Err.Make("22023", $"HASHBYTES does not know {other}.")
                }));

            // ---- JSON
            case "ISJSON":
                Need(1);
                if (!a[0].Type.IsString && !a[0].Type.IsNull) return new XConst(SqlValue.Int(0), SqlType.Integer);
                return Call(SqlType.Integer, v =>
                {
                    try { using var d = JsonDocument.Parse(v[0].AsString); return SqlValue.Int(d.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? 1 : 0); }
                    catch (JsonException) { return SqlValue.Int(0); }
                });
            case "JSON_VALUE" or "JSON_QUERY" when f.Options is not { } options || options.Keys.All(k => k == "RETURNING" && f.Name == "JSON_VALUE"):
            {
                Need(1, 2);
                if (a[0].Type.Code != SqlTypeCode.Json) Text(0);
                if (a.Length > 1) Text(1);
                var scalar = f.Name == "JSON_VALUE";
                var x = Call(scalar ? SqlServerTypes.NVarChar with { Length = 4000 } : SqlServerTypes.Json, v =>
                {
                    using var d = SqlServerRows.Parse(v[0].AsString);
                    if (SqlServerRows.Find(d.RootElement, v.Length > 1 ? v[1].AsString : "$", out var strict) is not { } e) return SqlValue.Null;
                    if (e.ValueKind is JsonValueKind.Object or JsonValueKind.Array != scalar) return (scalar ? SqlServerRows.Text(e) : e.GetRawText()) is { } text ? SqlValue.Str(text) : SqlValue.Null;
                    return strict ? throw Err.Make("22034", $"{f.Name} found {(scalar ? "an object or array" : "a single value")}.") : SqlValue.Null;
                });
                // EF Core says which type it wants
                return f.Options?.GetValueOrDefault("RETURNING") is SqlType type ? b.To(x, type) : x;
            }
            case "JSON_MODIFY":
            {
                Need(3);
                Text(0);
                Text(1);
                var t = a[2].Type;
                return new XCall("JSON_MODIFY", SqlServerTypes.NVarChar, a, (_, v) => v[0].IsNull || v[1].IsNull ? SqlValue.Null : SqlValue.Str(Modified(v[0].AsString, v[1].AsString, v[2], t)), strict: false);
            }

            // ---- Session
            case "@@VERSION": return new XConst(SqlValue.Str("Microsoft SQL Server (DnPDB)"), SqlServerTypes.NVarChar);
            case "SCOPE_IDENTITY" or "@@IDENTITY": Need(0); return new XCall(f.Name, new SqlType(SqlTypeCode.Numeric, 38), [], (c, _) => (f.Name == "@@IDENTITY" ? c.Session.LastIdentity : c.Session.ScopeIdentity) is { } n ? SqlValue.Dec(n) : SqlValue.Null, true, true);
        }
        return SqlServerErrors.Bind(f, a) ?? SqlServerCatalog.Bind(b, f, a);

        X Call(SqlType type, Func<SqlValue[], SqlValue> run) => new XCall(f.Name, type, a, (_, v) => run(v));
        X Float(Func<double, double> run)
        {
            Number(0);
            return Call(SqlType.Double, v => run(v[0].AsDouble) is var d && double.IsFinite(d) ? SqlValue.Dbl(d) : throw Err.Make("22003", $"The result of {f.Name} is out of range."));
        }
        void Need(int min, int? max = null)
        {
            if (a.Length < min || a.Length > (max ?? min)) throw Err.Make("42883", $"{f.Name} takes {(max is null ? min : max == int.MaxValue ? $"at least {min}" : $"{min} to {max}")} argument(s), not {a.Length}.", f.Pos);
        }
        void Text(int i) => a[i] = (a[i] = b.Assigned(a[i], SqlType.VarChar)).Type.IsString || a[i].Type.IsNull ? a[i] : throw Wrong(i, "a string");
        void Number(int i)
        {
            if (a[i].Type.IsString || a[i].Type.IsBinary) a[i] = b.To(a[i], a[i].Type.IsString ? SqlType.Double : SqlType.BigInt);
            if (a[i].Type.Code == SqlTypeCode.Boolean) a[i] = b.To(a[i], SqlType.Integer);
            if (!a[i].Type.IsNumber && !a[i].Type.IsNull) throw Wrong(i, "a number");
        }
        void Integer(int i)
        {
            if (a[i].Type.IsString || a[i].Type.IsBinary || a[i].Type.Code == SqlTypeCode.Boolean) a[i] = b.To(a[i], SqlType.Integer);
            if (!a[i].Type.IsInteger && !a[i].Type.IsNull) throw Wrong(i, "a whole number");
        }
        // Strings and numbers become dates
        SqlType Date(int i)
        {
            if (a[i].Type.IsString || a[i].Type.IsNull) a[i] = b.To(a[i], f.Name is "DATEADD" or "DATETRUNC" ? SqlServerTypes.DateTime : a[i] is XConst ? SqlType.TimestampTz : Precise);
            else if (a[i].Type.IsNumber) a[i] = b.To(a[i], SqlServerTypes.DateTime);
            return a[i].Type.IsDateTime ? a[i].Type : throw Wrong(i, "a date");
        }
        SqlType Long(int i) => new(SqlTypeCode.VarChar) { Variant = a[i].Type.Variant is Variant.National or Variant.Json ? Variant.National : Variant.None };
        DnpDbException Wrong(int i, string wanted) => Err.Make("42804", $"Argument {i + 1} of {f.Name} must be {wanted}, not {a[i].Type}.", f.Pos);
        int Constant(int i) => a[i] is XConst { Value: { Kind: Kind.Integer, Bits: >= 0 and <= 7 and var n } } ? (int)n : throw Err.Make("42815", $"The precision of {f.Name} must be a number from 0 to 7.", f.Pos);

        string Part()
        {
            var name = ((XConst)a[0]).Value.AsString;
            return name.ToUpperInvariant() switch
            {
                "YEAR" or "YY" or "YYYY" => "YEAR", "QUARTER" or "QQ" or "Q" => "QUARTER", "MONTH" or "MM" or "M" => "MONTH", "DAYOFYEAR" or "DY" or "Y" => "DAYOFYEAR", "DAY" or "DD" or "D" => "DAY",
                "WEEK" or "WK" or "WW" => "WEEK", "WEEKDAY" or "DW" or "W" => "WEEKDAY", "HOUR" or "HH" => "HOUR", "MINUTE" or "MI" or "N" => "MINUTE", "SECOND" or "SS" or "S" => "SECOND",
                "MILLISECOND" or "MS" => "MILLISECOND", "MICROSECOND" or "MCS" => "MICROSECOND", "NANOSECOND" or "NS" => "NANOSECOND", "TZOFFSET" or "TZ" => "TZOFFSET", "ISO_WEEK" or "ISOWK" or "ISOWW" => "ISO_WEEK",
                _ => throw Err.Make("42601", $"{name} is not a part of a date.", f.Pos)
            };
        }

        X Now(SqlType type, bool utc) => new XCall(f.Name, type, [], (c, _) => SqlServerText.Fit((utc ? c.Now.UtcDateTime : TimeZoneInfo.ConvertTime(c.Now, c.Zone).DateTime).Ticks, 0, type));

        X FromParts(SqlType type, int digits)
        {
            for (var i = 0; i < a.Length; i++) Number(i);
            return Call(type, v =>
            {
                var n = Array.ConvertAll(v, x => Whole(x));
                try
                {
                    var day = type.Code == SqlTypeCode.Time ? 0 : new DateTime((int)n[0], (int)n[1], (int)n[2]).Ticks;
                    var at = type.Code == SqlTypeCode.Time ? 0 : 3;
                    if (n.Length <= at) return SqlServerText.Fit(day, 0, type);
                    var time = new TimeOnly((int)n[at], (int)n[at + 1], n.Length > at + 2 ? (int)n[at + 2] : 0).Ticks;
                    if (n.Length > at + 3)
                    {
                        if (n[at + 3] < 0 || n[at + 3] >= (long)Convert.Power10(digits)) throw new ArgumentOutOfRangeException();
                        time += (long)(n[at + 3] * TimeSpan.TicksPerSecond / Convert.Power10(digits));
                    }
                    return SqlServerText.Fit(day + time, type.Code == SqlTypeCode.TimestampTz ? (int)(n[7] * 60 + n[8]) : 0, type);
                }
                catch (ArgumentOutOfRangeException) { throw Err.Make("22008", $"{f.Name} cannot make a valid value of these."); }
            });
        }
    }

    private static DnpDbException NoLogarithm() => Err.Make("2201E", "The argument of a logarithm must be positive.");
    private static long Whole(in SqlValue v) => Convert.Cast(v, SqlType.BigInt).Bits;

    private static readonly CompareInfo Culture = CultureInfo.InvariantCulture.CompareInfo;
    private static int Index(string s, string part, int from) => part.Length == 0 ? -1 : Culture.IndexOf(s, part, from, CompareOptions.OrdinalIgnoreCase);

    private static int Size(SqlType t) => t.Code switch
    {
        SqlTypeCode.Boolean or SqlTypeCode.TinyInt => 1, SqlTypeCode.SmallInt => 2, SqlTypeCode.Integer or SqlTypeCode.Real => 4, SqlTypeCode.BigInt or SqlTypeCode.Double => 8, SqlTypeCode.Uuid => 16, SqlTypeCode.Date => 3,
        SqlTypeCode.Numeric => t.Variant switch { Variant.Money => 8, Variant.SmallMoney => 4, _ => t.Length switch { <= 9 and >= 0 => 5, <= 19 and >= 0 => 9, <= 28 and >= 0 => 13, _ => 17 } },
        SqlTypeCode.Time => t.Scale <= 2 ? 3 : t.Scale <= 4 ? 4 : 5,
        SqlTypeCode.Timestamp => t.Variant switch { Variant.DateTime => 8, Variant.SmallDateTime => 4, _ => t.Scale <= 2 ? 6 : t.Scale <= 4 ? 7 : 8 },
        SqlTypeCode.TimestampTz => t.Scale <= 2 ? 8 : t.Scale <= 4 ? 9 : 10, _ => 0
    };

    private static bool IsNumeric(string s)
    {
        if (s.Length == 0) return false;
        s = s.TrimStart('+', '-', '$', ' ');
        return s.Length > 0 && double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent | NumberStyles.AllowThousands, Inv, out _) || s is "" or "." or ",";
    }

    private static string Soundex(string s)
    {
        const string codes = "01230120022455012623010202";
        var result = new StringBuilder();
        var last = '0';
        foreach (var c in s.ToUpperInvariant())
        {
            if (c is < 'A' or > 'Z') { if (result.Length == 0) return "0000"; break; }
            var code = codes[c - 'A'];
            if (result.Length == 0) result.Append(c);
            else if (code != '0' && code != last) result.Append(code);
            if (c is not ('H' or 'W')) last = code;
            if (result.Length == 4) break;
        }
        return result.ToString().PadRight(4, '0');
    }

    private static CultureInfo CultureOf(string name)
    {
        try { return CultureInfo.GetCultureInfo(name); }
        catch (CultureNotFoundException) { throw Err.Make("22023", $"There is no culture '{name}'."); }
    }

    // Text that is wrong stays as it is, and fails when it is converted
    private static string Parsed(string text, string culture, bool date) =>
        date ? DateTime.TryParse(text, CultureOf(culture), DateTimeStyles.NoCurrentDateDefault, out var d) ? d.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.') : text
            : decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowCurrencySymbol, CultureOf(culture), out var n) ? n.ToString(CultureInfo.InvariantCulture) : text;

    private static SqlValue Formatted(SqlValue[] v)
    {
        var culture = CultureOf(v.Length > 2 ? v[2].AsString : "en-US");
        IFormattable value = v[0].Kind switch
        {
            Kind.Integer => v[0].Bits, Kind.Decimal => v[0].AsDecimal, Kind.Double => v[0].AsDouble, Kind.Time => new TimeSpan(v[0].Bits), Kind.TimestampTz => v[0].AsDateTimeOffset, _ => new DateTime(Local(v[0]))
        };
        try { return SqlValue.Str(value.ToString(v[1].AsString, culture)); }
        // SQL Server gives NULL for a format that does not fit
        catch (FormatException) { return SqlValue.Null; }
    }

    // ---- Dates

    private static long Local(in SqlValue v) => v.Kind switch { Kind.Date => v.Bits * TimeSpan.TicksPerDay, Kind.TimestampTz => v.LocalTicks, Kind.Time => SqlServerText.Base + v.Bits, _ => v.Bits };
    // DATEDIFF compares in UTC
    private static long Ticks(in SqlValue v) => v.Kind == Kind.TimestampTz ? v.Bits : Local(v);

    private static SqlValue Ended(long ticks, in SqlValue from, SqlType type) =>
        type.Code == SqlTypeCode.Time ? SqlServerText.Fit(((ticks - SqlServerText.Base) % TimeSpan.TicksPerDay + TimeSpan.TicksPerDay) % TimeSpan.TicksPerDay, 0, type) : SqlServerText.Fit(ticks, from.Kind == Kind.TimestampTz ? from.OffsetMinutes : 0, type);

    private static SqlValue Add(string part, long n, in SqlValue v, SqlType type)
    {
        var d = new DateTime(Local(v));
        try
        {
            return Ended(part switch
            {
                "YEAR" => d.AddMonths(checked((int)(n * 12))), "QUARTER" => d.AddMonths(checked((int)(n * 3))), "MONTH" => d.AddMonths(checked((int)n)), "WEEK" => d.AddDays(n * 7), "DAY" or "DAYOFYEAR" or "WEEKDAY" => d.AddDays(n),
                "HOUR" => d.AddHours(n), "MINUTE" => d.AddMinutes(n), "SECOND" => d.AddSeconds(n), "MILLISECOND" => d.AddTicks(checked(n * TimeSpan.TicksPerMillisecond)), "MICROSECOND" => d.AddTicks(checked(n * 10)), "NANOSECOND" => d.AddTicks((long)Math.Round(n / 100.0, MidpointRounding.AwayFromZero)),
                _ => throw Err.Make("42601", $"DATEADD does not take {part}.")
            } is var moved ? moved.Ticks : 0, v, type);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException) { throw Err.Make("22008", "The result of DATEADD is out of range."); }
    }

    // Counts the borders between two moments, not the time that has gone by
    private static long Difference(string part, long from, long to)
    {
        DateTime a = new(from), b = new(to);
        switch (part)
        {
            case "YEAR": return b.Year - a.Year;
            case "QUARTER": return (b.Year - a.Year) * 4 + (b.Month - 1) / 3 - (a.Month - 1) / 3;
            case "MONTH": return (b.Year - a.Year) * 12 + b.Month - a.Month;
            // Weeks begin on Sunday, whatever DATEFIRST says
            case "WEEK": return Sunday(to) - Sunday(from);
        }
        var unit = part switch
        {
            "DAY" or "DAYOFYEAR" or "WEEKDAY" => TimeSpan.TicksPerDay, "HOUR" => TimeSpan.TicksPerHour, "MINUTE" => TimeSpan.TicksPerMinute, "SECOND" => TimeSpan.TicksPerSecond, "MILLISECOND" => TimeSpan.TicksPerMillisecond, "MICROSECOND" => 10,
            "NANOSECOND" => 1, _ => throw Err.Make("42601", $"DATEDIFF does not take {part}.")
        };
        return part == "NANOSECOND" ? checked((to - from) * 100) : to / unit - from / unit;

        // The first day of the calendar is a Monday
        static long Sunday(long ticks) => (ticks / TimeSpan.TicksPerDay + 1) / 7;
    }

    private static long PartOf(string part, in SqlValue v, SqlType type)
    {
        if (type.Code == SqlTypeCode.Time && part is not ("HOUR" or "MINUTE" or "SECOND" or "MILLISECOND" or "MICROSECOND" or "NANOSECOND")) throw Err.Make("42804", $"There is no {part} in a value of type {type}.");
        var d = new DateTime(Local(v));
        var fraction = d.Ticks % TimeSpan.TicksPerSecond;
        return part switch
        {
            "YEAR" => d.Year, "QUARTER" => (d.Month + 2) / 3, "MONTH" => d.Month, "DAYOFYEAR" => d.DayOfYear, "DAY" => d.Day,
            "WEEK" => (d.DayOfYear - 1 + (int)new DateTime(d.Year, 1, 1).DayOfWeek) / 7 + 1, "WEEKDAY" => (int)d.DayOfWeek + 1, "ISO_WEEK" => ISOWeek.GetWeekOfYear(d),
            "HOUR" => d.Hour, "MINUTE" => d.Minute, "SECOND" => d.Second, "MILLISECOND" => fraction / TimeSpan.TicksPerMillisecond, "MICROSECOND" => fraction / 10, "NANOSECOND" => fraction * 100,
            _ => v.Kind == Kind.TimestampTz ? v.OffsetMinutes : throw Err.Make("42804", $"There is no {part} in a value of type {type}.")
        };
    }

    private static long Truncated(string part, long ticks)
    {
        var d = new DateTime(ticks);
        return part switch
        {
            "YEAR" => new DateTime(d.Year, 1, 1).Ticks, "QUARTER" => new DateTime(d.Year, (d.Month - 1) / 3 * 3 + 1, 1).Ticks, "MONTH" => new DateTime(d.Year, d.Month, 1).Ticks,
            "WEEK" => d.Date.AddDays(-(int)d.DayOfWeek).Ticks, "ISO_WEEK" => d.Date.AddDays(-((int)d.DayOfWeek + 6) % 7).Ticks, "DAY" or "DAYOFYEAR" => d.Date.Ticks,
            "HOUR" => ticks - ticks % TimeSpan.TicksPerHour, "MINUTE" => ticks - ticks % TimeSpan.TicksPerMinute, "SECOND" => ticks - ticks % TimeSpan.TicksPerSecond,
            "MILLISECOND" => ticks - ticks % TimeSpan.TicksPerMillisecond, "MICROSECOND" => ticks - ticks % 10, _ => throw Err.Make("42601", $"DATETRUNC does not take {part}.")
        };
    }

    // ---- JSON

    private static string Modified(string json, string path, in SqlValue v, SqlType type)
    {
        path = path.Trim();
        var append = path.StartsWith("append ", StringComparison.OrdinalIgnoreCase);
        if (append) path = path[7..];
        using (SqlServerRows.Parse(json)) { }
        var root = JsonNode.Parse(json);
        var steps = SqlServerRows.Steps(path, out var strict);
        if (steps.Count == 0 && !append) throw Err.Make("42601", "JSON_MODIFY cannot replace the whole text.");
        var at = root;
        foreach (var step in append ? steps : steps[..^1])
        {
            at = step is string name ? at is ObjectNode o ? o[name] : null : at is ArrayNode array && (int)step < array.Count ? array[(int)step] : null;
            if (at == null) return strict ? throw Err.Make("22035", $"The JSON path '{path}' found nothing.") : Text(root);
        }
        var made = v.IsNull ? null : JsonNode.Parse(SqlServerRows.Value(v, type));
        if (append) (at as ArrayNode)?.Add(made);
        else if (steps[^1] is string key && at is ObjectNode target)
        {
            if (strict && !target.ContainsKey(key)) throw Err.Make("22035", $"The JSON path '{path}' found nothing.");
            // NULL takes the member away
            if (v.IsNull && !strict) target.Remove(key);
            else target[key] = made;
        }
        else if (steps[^1] is int n && at is ArrayNode list && n < list.Count) list[n] = made;
        return Text(root);

        static string Text(JsonNode? n) => n!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
