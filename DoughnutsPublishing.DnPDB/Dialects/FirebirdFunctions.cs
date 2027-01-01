using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions of Firebird.</summary>
internal static class FirebirdFunctions
{
    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        switch (f.Name)
        {
            // ---- The session
            case "CURRENT_DATE": return new XCall(f.Name, SqlType.Date, [], (c, _) => SqlValue.Date(DateOnly.FromDateTime(Binder.Today(c))));
            case "LOCALTIMESTAMP": return new XCall(f.Name, FirebirdText.Timestamp, a, (c, v) => SqlValue.Timestamp(Cut(Binder.Today(c).Ticks, v[0].Bits)));
            case "CURRENT_TIME" or "LOCALTIME": return new XCall(f.Name, FirebirdText.Time, a, (c, v) => SqlValue.Time(Cut(Binder.Today(c).TimeOfDay.Ticks, v[0].Bits)));
            case "CURRENT_TIMESTAMP": return new XCall(f.Name, FirebirdText.TimestampTz, a, (c, v) => SqlValue.TimestampTz(Cut(c.Now.UtcTicks, v[0].Bits), (int)c.Zone.GetUtcOffset(c.Now).TotalMinutes));
            case "CURRENT_USER" or "USER": return new XConst(b.Dialect.String("SYSDBA"), new SqlType(SqlTypeCode.VarChar, 63));
            case "CURRENT_ROLE": return new XConst(b.Dialect.String("NONE"), new SqlType(SqlTypeCode.VarChar, 63));
            case "CURRENT_CONNECTION" or "CURRENT_TRANSACTION": return new XCall(f.Name, SqlType.BigInt, [], (c, _) => SqlValue.Int(f.Name == "CURRENT_CONNECTION" ? 1 : c.Now.UtcTicks / TimeSpan.TicksPerMillisecond % 1_000_000_000), true, true);
            case "RDB$GET_CONTEXT": Need(2); return new XCall(f.Name, new SqlType(SqlTypeCode.VarChar, 255), [Text(a[0]), Text(a[1])], (c, v) => Context(c, v[0].AsString, v[1].AsString), true, true);
            case "RDB$SET_CONTEXT":
                Need(3);
                return new XCall(f.Name, SqlType.Integer, [Text(a[0]), Text(a[1]), Text(a[2])], (c, v) =>
                    v[0].IsNull || v[1].IsNull ? SqlValue.Null : SqlValue.Int(c.Session.SetContext(v[0].AsString, v[1].AsString, v[2].IsNull ? null : v[2].AsString) ? 1 : 0), false, true);
            case "RDB$ROLE_IN_USE" or "RDB$SYSTEM_PRIVILEGE": Need(1); return new XConst(SqlValue.True, SqlType.Boolean);

            // ---- Conditions
            case "CONTAINING" or "STARTING":
            {
                var (s, p) = (Text(a[0]), Text(a[1]));
                var inside = f.Name == "CONTAINING";
                // Without regard to case, and with a collation that says so also to accents
                var how = Binder.MarkFb(s);
                return new XCall(f.Name, SqlType.Boolean, [s, p], (_, v) => SqlValue.Bool(inside ? v[0].AsString.Contains(v[1].AsString, StringComparison.InvariantCultureIgnoreCase)
                    : how == SqlValue.Padded ? v[0].AsString.StartsWith(v[1].AsString, StringComparison.Ordinal) : System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IsPrefix(v[0].AsString, v[1].AsString, SqlValue.Options(how))));
            }
            case "SIMILAR":
            {
                var escape = a.Length > 2 ? Text(a[2]) : new XConst(SqlValue.Str(""), SqlType.VarChar);
                return new XCall(f.Name, SqlType.Boolean, [Text(a[0]), Text(a[1]), escape], (_, v) => SqlValue.Bool(FirebirdPattern.Of(v[1].AsString, v[2].AsString).IsMatch(v[0].AsString)));
            }

            // ---- Any type
            case "COALESCE" when a.Length < 2: throw FirebirdErrors.Wrong("Dynamic SQL Error: COALESCE takes at least 2 values", f.Pos);
            case "COALESCE" or "NULLIF": return null;
            case "IIF":
            {
                Need(3);
                var values = b.Unify([a[1], a[2]], f.Pos, out var type);
                return new XCase([(a[0], values[0])], values[1], type);
            }
            case "DECODE":
            {
                if (a.Length < 3) throw Unmatched();
                var values = b.Unify([.. Enumerable.Range(0, (a.Length - 1) / 2).Select(i => a[i * 2 + 2]), .. a.Length % 2 == 0 ? new[] { a[^1] } : []], f.Pos, out var type);
                // NULL finds NULL, as in Oracle
                return new XCase([.. Enumerable.Range(0, (a.Length - 1) / 2).Select(i => (b.Equal(a[0], a[i * 2 + 1]), values[i]))], a.Length % 2 == 0 ? values[^1] : null, type);
            }
            case "MAXVALUE" or "MINVALUE":
            {
                if (a.Length == 0) throw Unmatched();
                a = b.Unify(a, f.Pos, out var type);
                var sign = f.Name == "MAXVALUE" ? 1 : -1;
                return Call(type, v =>
                {
                    var best = v[0];
                    for (var i = 1; i < v.Length; i++) if (SqlValue.Compare(v[i], best) * sign > 0) best = v[i];
                    return best;
                });
            }

            // ---- Numbers
            case "ABS":
            {
                var x = Number();
                var type = x.Type.Code == SqlTypeCode.SmallInt ? SqlType.Integer : FirebirdText.IsExact(x.Type) ? FirebirdText.Exact(Math.Max(2, FirebirdText.Size(x.Type)), x.Type.Scale, Kin(x.Type)) : Wide(x.Type);
                return new XUnary(f.Name, type, x, v => v.Kind switch
                {
                    Kind.Null => v, Kind.Double => SqlValue.Dbl(Math.Abs(v.AsDouble)), Kind.Decimal => SqlValue.Dec(Math.Abs(v.AsDecimal)), _ => v.Bits == long.MinValue ? throw FirebirdText.Overflow() : SqlValue.Int(Math.Abs(v.Bits))
                });
            }
            case "SIGN": return new XUnary(f.Name, SqlType.SmallInt, Number(), v => v.IsNull ? v : SqlValue.Int(v.Kind == Kind.Double ? Math.Sign(v.AsDouble) : Math.Sign(v.AsDecimal)));
            case "CEIL" or "CEILING" or "FLOOR" or "ROUND" or "TRUNC":
            {
                var x = Number(f.Name is "ROUND" or "TRUNC" ? 2 : 1);
                var exact = FirebirdText.IsExact(x.Type);
                var type = !exact ? Wide(x.Type) : a.Length > 1 || x.Type.IsInteger ? x.Type : x.Type.Scale == 0 ? x.Type : FirebirdText.Exact(Math.Max(2, FirebirdText.Size(x.Type)), 0);
                var digits = a.Length > 1 ? b.ToFb(a[1], SqlType.Integer) : new XConst(SqlValue.Int(0), SqlType.Integer);
                var name = f.Name[0];
                return new XCall(f.Name, type, [x, digits], (_, v) =>
                {
                    var n = (int)Math.Clamp(v[1].Bits, -28, 28);
                    if (v[0].Kind == Kind.Double)
                    {
                        var (power, d) = (Math.Pow(10, Math.Abs(n)), v[0].AsDouble);
                        var moved = n >= 0 ? d * power : d / power;
                        moved = name switch { 'C' => Math.Ceiling(moved), 'F' => Math.Floor(moved), 'T' => Math.Truncate(moved), _ => Math.Round(moved, MidpointRounding.AwayFromZero) };
                        return SqlValue.Dbl(n >= 0 ? moved / power : moved * power);
                    }
                    var m = v[0].AsDecimal;
                    if (n < m.Scale)
                    {
                        var mode = name switch { 'C' => MidpointRounding.ToPositiveInfinity, 'F' => MidpointRounding.ToNegativeInfinity, 'T' => MidpointRounding.ToZero, _ => MidpointRounding.AwayFromZero };
                        m = n >= 0 ? decimal.Round(m, n, mode) : decimal.Round(m / Convert.Power10(-n), 0, mode) * Convert.Power10(-n);
                    }
                    return type.Code == SqlTypeCode.DecFloat ? SqlValue.Dec(m) : FirebirdText.Fit(SqlValue.Dec(m), type);
                });
            }
            case "MOD":
            {
                Need(2);
                var type = a[0].Type.Code is SqlTypeCode.SmallInt or SqlTypeCode.Integer ? SqlType.Integer : FirebirdText.IsExact(a[0].Type) && FirebirdText.Size(a[0].Type) == 3 ? FirebirdText.Int128 : SqlType.BigInt;
                return CallOf(type, [Whole(a[0]), Whole(a[1])], v =>
                {
                    if (v[1].AsDecimal == 0) throw Err.Make("22012", "Integer divide by zero. The code attempted to divide an integer value by an integer divisor of zero.");
                    var n = v[0].AsDecimal % v[1].AsDecimal;
                    return type.IsInteger ? SqlValue.Int((long)n) : SqlValue.Dec(n);
                });
            }
            case "SQRT": return Real(x => x >= 0 ? Math.Sqrt(x) : throw Evaluation("Argument for SQRT must be zero or positive"));
            case "EXP": return Real(Math.Exp);
            case "LN": return Real(x => x > 0 ? Math.Log(x) : throw Evaluation("Argument for LN must be positive"));
            case "LOG10": return Real(x => x > 0 ? Math.Log10(x) : throw Evaluation("Argument for LOG10 must be positive"));
            case "SIN": return Real(Math.Sin);
            case "COS": return Real(Math.Cos);
            case "TAN": return Real(Math.Tan);
            case "COT": return Real(x => x != 0 ? 1 / Math.Tan(x) : throw Evaluation("Argument for COT must be different than zero"));
            case "ASIN": return Real(x => Math.Abs(x) <= 1 ? Math.Asin(x) : throw Evaluation("Argument for ASIN must be in the range [-1, 1]"));
            case "ACOS": return Real(x => Math.Abs(x) <= 1 ? Math.Acos(x) : throw Evaluation("Argument for ACOS must be in the range [-1, 1]"));
            case "ATAN": return Real(Math.Atan);
            case "SINH": return Real(Math.Sinh);
            case "COSH": return Real(Math.Cosh);
            case "TANH": return Real(Math.Tanh);
            case "ASINH": return Real(Math.Asinh);
            case "ACOSH": return Real(x => x >= 1 ? Math.Acosh(x) : throw Evaluation("Argument for ACOSH must be greater or equal than 1"));
            case "ATANH": return Real(x => Math.Abs(x) < 1 ? Math.Atanh(x) : throw Evaluation("Argument for ATANH must be in the range ]-1, 1["));
            case "ATAN2": return Real2(Math.Atan2);
            case "POWER":
                return Real2((x, y) => x == 0 && y < 0 ? throw Evaluation("Invalid power. The base is zero and the exponent is negative") : x < 0 && y != Math.Floor(y) ? throw Evaluation("Invalid power. The base is negative and the exponent is not an integer") : Math.Pow(x, y));
            case "LOG": return Real2((x, y) => x <= 0 ? throw Evaluation("Base for LOG must be positive") : y <= 0 ? throw Evaluation("Argument for LOG must be positive") : Math.Log(y) / Math.Log(x) is var l && Math.Round(l) is var near && Math.Abs(l - near) < 1e-15 ? near : Math.Log(y) / Math.Log(x));
            case "PI": Need(0); return new XConst(SqlValue.Dbl(Math.PI), SqlType.Double);
            case "RAND": Need(0); return new XCall(f.Name, SqlType.Double, a, (_, _) => SqlValue.Dbl(Random.Shared.NextDouble()), true, true);
            case "BIN_AND" or "BIN_OR" or "BIN_XOR":
            {
                if (a.Length < 2) throw Unmatched();
                var type = Bits();
                return CallOf(type, Array.ConvertAll(a, x => b.ToFb(x, type)), v => SqlValue.Int(f.Name switch { "BIN_AND" => v.Aggregate(-1L, (n, x) => n & x.Bits), "BIN_OR" => v.Aggregate(0L, (n, x) => n | x.Bits), _ => v.Aggregate(0L, (n, x) => n ^ x.Bits) }));
            }
            case "BIN_NOT": { Need(1); var type = Bits(); return CallOf(type, [b.ToFb(a[0], type)], v => SqlValue.Int(~v[0].Bits)); }
            case "BIN_SHL" or "BIN_SHR":
                Need(2);
                return CallOf(SqlType.BigInt, [b.ToFb(a[0], SqlType.BigInt), b.ToFb(a[1], SqlType.Integer)], v =>
                {
                    if (v[1].Bits < 0) throw Evaluation($"Argument for {f.Name} must be zero or positive");
                    var (n, by) = (v[0].Bits, (int)Math.Min(v[1].Bits, 64));
                    return SqlValue.Int(f.Name == "BIN_SHR" ? n >> Math.Min(by, 63) : by > 63 ? 0 : n << by);
                });
            case "COMPARE_DECFLOAT" or "TOTALORDER":
                Need(2);
                return CallOf(SqlType.SmallInt, [Dec(a[0]), Dec(a[1])], v =>
                {
                    var n = v[0].AsDecimal.CompareTo(v[1].AsDecimal);
                    if (f.Name == "COMPARE_DECFLOAT") return SqlValue.Int(n == 0 ? 0 : n < 0 ? 1 : 2);
                    return SqlValue.Int(n != 0 ? n : v[1].AsDecimal.Scale.CompareTo(v[0].AsDecimal.Scale));
                });
            case "QUANTIZE": Need(2); return CallOf(SqlType.DecFloat, [Dec(a[0]), Dec(a[1])], v => SqlValue.Dec(FirebirdText.Scaled(decimal.Round(v[0].AsDecimal, v[1].AsDecimal.Scale, MidpointRounding.AwayFromZero), v[1].AsDecimal.Scale)));
            case "NORMALIZE_DECFLOAT": Need(1); return CallOf(SqlType.DecFloat, [Dec(a[0])], v => SqlValue.Dec(OracleText.Strip(v[0].AsDecimal)));

            // ---- Strings
            case "UPPER" or "LOWER":
            {
                Need(1);
                var s = Text(a[0]);
                var up = f.Name == "UPPER";
                return b.Like(s, CallOf(s.Type, [s], v => SqlValue.Str(up ? v[0].AsString.ToUpperInvariant() : v[0].AsString.ToLowerInvariant())));
            }
            case "CHAR_LENGTH" or "CHARACTER_LENGTH" or "OCTET_LENGTH" or "BIT_LENGTH":
            {
                Need(1);
                var s = a[0].Type.IsBinary ? a[0] : Text(a[0]);
                var (chars, times) = (f.Name.StartsWith("CHAR"), f.Name == "BIT_LENGTH" ? 8 : 1);
                return new XCall(f.Name, a[0].Type.Code is SqlTypeCode.Clob or SqlTypeCode.Blob ? SqlType.BigInt : SqlType.Integer, [s], (_, v) =>
                    SqlValue.Int((v[0].Kind == Kind.Binary ? v[0].AsBytes.Length : chars ? v[0].AsString.Length : Encoding.UTF8.GetByteCount(v[0].AsString)) * (long)times));
            }
            case "TRIM" or "TRIM LEADING" or "TRIM TRAILING":
            {
                if (a.Length is not (1 or 2)) throw Unmatched();
                var s = Text(a[0]);
                var what = a.Length > 1 ? Text(a[1]) : new XConst(SqlValue.Str(" "), SqlType.VarChar);
                return b.Like(s, CallOf(Varying(s.Type), [s, what], v =>
                {
                    var text = v[0].AsString.AsSpan();
                    var cut = v[1].AsString;
                    if (cut.Length == 0) return v[0];
                    if (f.Name != "TRIM TRAILING") while (text.StartsWith(cut, StringComparison.Ordinal)) text = text[cut.Length..];
                    if (f.Name != "TRIM LEADING") while (text.EndsWith(cut, StringComparison.Ordinal)) text = text[..^cut.Length];
                    return SqlValue.Str(text.ToString());
                }));
            }
            case "LPAD" or "RPAD":
            {
                if (a.Length is not (2 or 3)) throw Unmatched();
                var left = f.Name == "LPAD";
                var type = a[1] is XConst { Value: { Kind: Kind.Integer, Bits: >= 0 and <= 32765 and var wanted } } ? new SqlType(SqlTypeCode.VarChar, (int)wanted) : new SqlType(SqlTypeCode.VarChar, 32765);
                return CallOf(type, [Text(a[0]), b.ToFb(a[1], SqlType.Integer), a.Length > 2 ? Text(a[2]) : new XConst(SqlValue.Str(" "), SqlType.VarChar)], v =>
                {
                    var (s, n, fill) = (v[0].AsString, (int)v[1].Bits, v[2].AsString);
                    if (n < 0) throw Evaluation($"Length argument for {f.Name} must be zero or positive");
                    if (n <= s.Length) return SqlValue.Str(s[..n]);
                    if (fill.Length == 0) return v[0];
                    var pad = new StringBuilder(n);
                    while (pad.Length < n - s.Length) pad.Append(fill);
                    pad.Length = n - s.Length;
                    return SqlValue.Str(left ? pad + s : s + pad);
                });
            }
            case "LEFT" or "RIGHT" or "SUBSTRING":
            {
                if (a.Length is not (2 or 3) || f.Name != "SUBSTRING" && a.Length != 2) throw Unmatched();
                var bytes = a[0].Type.IsBinary;
                var s = bytes ? a[0] : Text(a[0]);
                var type = a[0].Type.Code is SqlTypeCode.Clob or SqlTypeCode.Blob ? a[0].Type : new SqlType(bytes ? SqlTypeCode.VarBinary : SqlTypeCode.VarChar, s.Type.Length);
                var (one, all) = (new XConst(SqlValue.Int(1), SqlType.Integer), new XConst(SqlValue.Int(int.MaxValue), SqlType.Integer));
                X from = f.Name == "SUBSTRING" ? b.ToFb(a[1], SqlType.BigInt) : one, count = f.Name != "SUBSTRING" ? b.ToFb(a[1], SqlType.BigInt) : a.Length > 2 ? b.ToFb(a[2], SqlType.BigInt) : all;
                var right = f.Name == "RIGHT";
                return b.Like(s, CallOf(type, [s, from, count], v =>
                {
                    long length = bytes ? v[0].AsBytes.Length : v[0].AsString.Length, n = v[2].Bits;
                    if (n < 0) throw Err.Make("22011", $"Invalid length parameter {n} to SUBSTRING. Negative integers are not allowed.");
                    var start = right ? Math.Max(0, length - n) : v[1].Bits - 1;
                    var end = Math.Clamp(start + n, 0, length);
                    start = Math.Clamp(start, 0, end);
                    return bytes ? SqlValue.Bytes(v[0].AsBytes[(int)start..(int)end]) : SqlValue.Str(v[0].AsString[(int)start..(int)end]);
                }));
            }
            case "SUBSTRING SIMILAR": return CallOf(SqlType.VarChar with { Length = Text(a[0]).Type.Length }, [Text(a[0]), Text(a[1]), Text(a[2])], v => FirebirdPattern.Part(v[0].AsString, v[1].AsString, v[2].AsString) is { } part ? SqlValue.Str(part) : SqlValue.Null);
            case "POSITION":
            {
                if (a.Length is not (2 or 3)) throw Unmatched();
                var start = a.Length > 2 ? b.ToFb(a[2], SqlType.Integer) : new XConst(SqlValue.Int(1), SqlType.Integer);
                return CallOf(SqlType.Integer, [Text(a[0]), Text(a[1]), start], v =>
                {
                    if (v[2].Bits <= 0) throw Evaluation("Start argument for POSITION must be positive");
                    var (text, from) = (v[1].AsString, (int)v[2].Bits - 1);
                    if (from > text.Length) return SqlValue.Int(0);
                    return SqlValue.Int(text.IndexOf(v[0].AsString, from, StringComparison.Ordinal) + 1);
                });
            }
            case "REPLACE":
                Need(3);
                return CallOf(new SqlType(SqlTypeCode.VarChar, Text(a[0]).Type.Length < 0 ? -1 : 32765), [Text(a[0]), Text(a[1]), Text(a[2])], v => v[1].AsString.Length == 0 ? v[0] : SqlValue.Str(v[0].AsString.Replace(v[1].AsString, v[2].AsString, StringComparison.Ordinal)));
            case "OVERLAY":
                if (a.Length is not (3 or 4)) throw Unmatched();
                return CallOf(new SqlType(SqlTypeCode.VarChar, Sum(Text(a[0]).Type.Length, Text(a[1]).Type.Length)), [Text(a[0]), Text(a[1]), b.ToFb(a[2], SqlType.Integer), .. a.Length > 3 ? new[] { b.ToFb(a[3], SqlType.Integer) } : []], v =>
                {
                    var s = v[0].AsString;
                    if (v[2].Bits <= 0) throw Evaluation("Start argument for OVERLAY must be positive");
                    var from = (int)Math.Min(v[2].Bits - 1, s.Length);
                    var n = v.Length > 3 ? v[3].Bits : v[1].AsString.Length;
                    if (n < 0) throw Evaluation("Length argument for OVERLAY must be zero or positive");
                    return SqlValue.Str(s[..from] + v[1].AsString + s[(int)Math.Min(from + n, s.Length)..]);
                });
            case "REVERSE":
                Need(1);
                return CallOf(Varying(Text(a[0]).Type), [Text(a[0])], v =>
                {
                    var chars = v[0].AsString.ToCharArray();
                    Array.Reverse(chars);
                    return SqlValue.Str(new string(chars));
                });
            case "ASCII_CHAR": Need(1); return CallOf(new SqlType(SqlTypeCode.Char, 1), [b.ToFb(a[0], SqlType.Integer)], v => v[0].Bits is >= 0 and <= 255 ? SqlValue.Str(((char)v[0].Bits).ToString()) : throw Evaluation("Argument for ASCII_CHAR must be between 0 and 255"));
            case "ASCII_VAL": Need(1); return CallOf(SqlType.SmallInt, [Text(a[0])], v => SqlValue.Int(v[0].AsString is not [var c, ..] ? 0 : c < 128 ? c : throw Evaluation("The first character of ASCII_VAL is not ASCII")));
            case "UNICODE_CHAR": Need(1); return CallOf(new SqlType(SqlTypeCode.Char, 1), [b.ToFb(a[0], SqlType.Integer)], v => Rune.TryCreate((int)v[0].Bits, out var rune) ? SqlValue.Str(rune.ToString()) : throw Evaluation("Invalid argument for UNICODE_CHAR"));
            case "UNICODE_VAL": Need(1); return CallOf(SqlType.Integer, [Text(a[0])], v => SqlValue.Int(v[0].AsString.Length == 0 ? 0 : Rune.GetRuneAt(v[0].AsString, 0).Value));
            case "BLOB_APPEND":
            {
                if (a.Length < 2) throw Unmatched();
                var binary = a[0].Type.IsBinary;
                return new XCall(f.Name, binary ? SqlType.Blob : SqlType.Clob, Array.ConvertAll(a, x => binary ? b.ToFb(x, SqlType.VarBinary) : Text(x)), (_, v) => Array.TrueForAll(v, x => x.IsNull) ? SqlValue.Null
                    : binary ? SqlValue.Bytes([.. v.Where(x => !x.IsNull).SelectMany(x => x.AsBytes)]) : SqlValue.Str(string.Concat(v.Where(x => !x.IsNull).Select(x => x.AsString))), strict: false);
            }

            // ---- Bytes
            case "GEN_UUID": Need(0); return new XCall(f.Name, new SqlType(SqlTypeCode.Binary, 16), a, (_, _) => SqlValue.Bytes(Guid.NewGuid().ToByteArray(true)), true, true);
            case "UUID_TO_CHAR":
                Need(1);
                return CallOf(new SqlType(SqlTypeCode.Char, 36), [b.ToFb(a[0], SqlType.VarBinary)], v => v[0].AsBytes.Length == 16 ? SqlValue.Str(new Guid(v[0].AsBytes, true).ToString().ToUpperInvariant()) : throw Evaluation("Binary UUID argument for UUID_TO_CHAR must use 16 bytes"));
            case "CHAR_TO_UUID":
                Need(1);
                return CallOf(new SqlType(SqlTypeCode.Binary, 16), [Text(a[0])], v => v[0].AsString.TrimEnd() is not { Length: 36 } s ? throw Evaluation("Human readable UUID argument for CHAR_TO_UUID must be of exact length 36")
                    : Guid.TryParseExact(s, "D", out var id) ? SqlValue.Bytes(id.ToByteArray(true)) : throw Evaluation("Human readable UUID argument for CHAR_TO_UUID must have hex digits"));
            case "BASE64_ENCODE" or "HEX_ENCODE":
                Need(1);
                return CallOf(SqlType.VarChar with { Length = 32765 }, [b.ToFb(a[0], SqlType.VarBinary)], v => SqlValue.Str(f.Name[0] == 'B' ? System.Convert.ToBase64String(v[0].AsBytes) : System.Convert.ToHexString(v[0].AsBytes)));
            case "BASE64_DECODE" or "HEX_DECODE":
                Need(1);
                return CallOf(SqlType.VarBinary with { Length = 32767 }, [Text(a[0])], v =>
                {
                    try { return SqlValue.Bytes(f.Name[0] == 'B' ? System.Convert.FromBase64String(v[0].AsString) : System.Convert.FromHexString(v[0].AsString)); }
                    catch (FormatException) { throw Evaluation($"Invalid text for {f.Name}"); }
                });
            case "HASH":
            {
                var x = b.ToFb(a[0], SqlType.VarBinary);
                if (a.Length == 1) return CallOf(SqlType.BigInt, [x], v =>
                {
                    var h = 0UL;
                    foreach (var c in v[0].AsBytes)
                    {
                        h = (h << 4) + c;
                        if ((h & 0xF000000000000000) is > 0 and var high) h = (h ^ high >> 56) & ~high;
                    }
                    return SqlValue.Int((long)h);
                });
                if (((XConst)a[1]).Value.AsString != "CRC32") throw Evaluation("Unknown algorithm of HASH");
                return CallOf(SqlType.Integer, [x], v => SqlValue.Int((int)Crc32(v[0].AsBytes)));
            }
            case "CRYPT_HASH":
            {
                Need(2);
                Func<byte[], byte[]> hash = ((XConst)a[1]).Value.AsString switch
                {
                    "MD5" => MD5.HashData, "SHA1" => SHA1.HashData, "SHA256" => SHA256.HashData, "SHA512" => SHA512.HashData,
                    "SHA3_224" or "SHA3_256" or "SHA3_384" or "SHA3_512" => throw Err.Unsupported("SHA3", f.Pos), _ => throw Evaluation("Unknown algorithm of CRYPT_HASH")
                };
                var n = hash([]).Length;
                return CallOf(new SqlType(n == 16 ? SqlTypeCode.Binary : SqlTypeCode.VarBinary, n), [b.ToFb(a[0], SqlType.VarBinary)], v => SqlValue.Bytes(hash(v[0].AsBytes)));
            }

            // ---- Dates
            case "DATEADD": Need(3); return Added(((XConst)a[0]).Value.AsString, a[1], a[2]);
            case "DATEDIFF": Need(3); return Apart(((XConst)a[0]).Value.AsString, a[1], a[2]);
            case "FIRST_DAY" or "LAST_DAY":
            {
                Need(2);
                var (unit, last, x) = (((XConst)a[0]).Value.AsString, f.Name == "LAST_DAY", Moment(a[1]));
                if (unit is not ("YEAR" or "QUARTER" or "MONTH" or "WEEK") || x.Type.Code == SqlTypeCode.Time) throw Evaluation($"Invalid part for {f.Name}");
                return CallOf(x.Type, [x], v => Moved(v[0], d =>
                {
                    var day = d.Date;
                    var first = unit switch
                    {
                        "YEAR" => new DateTime(day.Year, 1, 1), "QUARTER" => new DateTime(day.Year, (day.Month - 1) / 3 * 3 + 1, 1), "MONTH" => new DateTime(day.Year, day.Month, 1), _ => day.AddDays(-(int)day.DayOfWeek)
                    };
                    if (last) first = unit switch { "YEAR" => first.AddYears(1), "QUARTER" => first.AddMonths(3), "MONTH" => first.AddMonths(1), _ => first.AddDays(7) } - TimeSpan.FromDays(1);
                    return first + d.TimeOfDay;
                }));
            }
        }
        throw FirebirdErrors.Wrong($"Dynamic SQL Error: Function unknown {f.Name}", f.Pos);

        XCall Call(SqlType type, Func<SqlValue[], SqlValue> g) => new(f.Name, type, a, (_, v) => g(v));
        XCall CallOf(SqlType type, X[] args, Func<SqlValue[], SqlValue> g) => new(f.Name, type, args, (_, v) => g(v));
        X Number(int most = 1)
        {
            if (a.Length < 1 || a.Length > most) throw Unmatched();
            return a[0].Type.IsNumber ? a[0] : b.ToFb(a[0], SqlType.Double);
        }
        XCall Real(Func<double, double> g)
        {
            Need(1);
            return CallOf(Wide(a[0].Type), [b.ToFb(a[0], SqlType.Double)], v => Given(g(v[0].AsDouble), a[0].Type));
        }
        XCall Real2(Func<double, double, double> g)
        {
            Need(2);
            var type = a[0].Type.Code == SqlTypeCode.DecFloat || a[1].Type.Code == SqlTypeCode.DecFloat ? SqlType.DecFloat : SqlType.Double;
            return CallOf(type, [b.ToFb(a[0], SqlType.Double), b.ToFb(a[1], SqlType.Double)], v => Given(g(v[0].AsDouble, v[1].AsDouble), type));
        }
        SqlType Bits()
        {
            foreach (var x in a) if (!FirebirdText.IsExact(x.Type) && !x.Type.IsNull) throw Evaluation($"Arguments for {f.Name} must be integral types or NUMERIC/DECIMAL without scale");
            return Array.Exists(a, x => !x.Type.IsNull && FirebirdText.Size(x.Type) > 1) ? SqlType.BigInt : SqlType.Integer;
        }
        X Dec(X x) => b.ToFb(x, SqlType.DecFloat);
        X Moment(X x) => x.Type.IsDateTime ? x : x.Type.IsNull ? b.ToFb(x, FirebirdText.Timestamp) : throw Evaluation($"Argument for {f.Name} must be a date/time type");
        void Need(int n) { if (a.Length != n) throw Unmatched(); }
        // Those that the grammar knows are a matter of syntax
        DnpDbException Unmatched() => f.Name is "UPPER" or "LOWER" or "CHAR_LENGTH" or "CHARACTER_LENGTH" or "OCTET_LENGTH" or "BIT_LENGTH" or "IIF" or "DECODE"
            ? FirebirdErrors.Wrong($"Dynamic SQL Error: wrong number of arguments of {f.Name}", f.Pos) : Err.Make("39000", $"function {f.Name} could not be matched", f.Pos).As(335544439);
        X Whole(X x) => FirebirdText.IsExact(x.Type) && x.Type.Scale == 0 || x.Type.IsInteger ? x : b.ToFb(x, FirebirdText.Int128);
        X Text(X x) => b.ToFb(x, SqlType.VarChar);

        // The count is rounded, except for milliseconds
        X Added(string unit, X count, X to)
        {
            to = Moment(to);
            count = unit == "MILLISECOND" ? b.ToFb(count, FirebirdText.Exact(2, 1)) : b.ToFb(count, SqlType.BigInt);
            if (to.Type.Code == SqlTypeCode.Time && unit is "YEAR" or "QUARTER" or "MONTH" or "WEEK" or "DAY") throw Evaluation("Only HOUR, MINUTE, SECOND and MILLISECOND make sense with TIME");
            return CallOf(to.Type, [to, count], v =>
            {
                var n = v[1].AsDecimal;
                return Moved(v[0], d => unit switch
                {
                    "YEAR" => d.AddMonths((int)Math.Clamp(n * 12, -240000, 240000)), "QUARTER" => d.AddMonths((int)Math.Clamp(n * 3, -240000, 240000)), "MONTH" => d.AddMonths((int)Math.Clamp(n, -240000, 240000)),
                    _ => d.AddTicks((long)(n * unit switch
                    {
                        "WEEK" => 7 * TimeSpan.TicksPerDay, "DAY" => TimeSpan.TicksPerDay, "HOUR" => TimeSpan.TicksPerHour, "MINUTE" => TimeSpan.TicksPerMinute, "SECOND" => TimeSpan.TicksPerSecond, _ => TimeSpan.TicksPerMillisecond
                    }))
                });
            });
        }

        // How many borders of the unit lie between the two
        X Apart(string unit, X from, X to)
        {
            (from, to) = (Moment(from), Moment(to));
            if (from.Type.Code != to.Type.Code && !from.Type.IsNull && !to.Type.IsNull)
            {
                if (from.Type.Code == SqlTypeCode.Time || to.Type.Code == SqlTypeCode.Time) throw Evaluation("DATEDIFF cannot compare a TIME with a DATE or TIMESTAMP");
                (from, to) = (b.ToFb(from, FirebirdText.Timestamp), b.ToFb(to, FirebirdText.Timestamp));
            }
            var type = unit == "MILLISECOND" ? FirebirdText.Exact(2, 1) : SqlType.BigInt;
            return CallOf(type, [from, to], v =>
            {
                DateTime x = new(Ticks(v[0])), y = new(Ticks(v[1]));
                return unit switch
                {
                    "YEAR" => SqlValue.Int(y.Year - x.Year), "QUARTER" => SqlValue.Int((y.Year * 12 + y.Month - 1) / 3 - (x.Year * 12 + x.Month - 1) / 3), "MONTH" => SqlValue.Int(y.Year * 12 + y.Month - x.Year * 12 - x.Month),
                    "WEEK" => SqlValue.Int((y.Date - x.Date).Days / 7), "DAY" => SqlValue.Int((y.Date - x.Date).Days),
                    "HOUR" => Whole_(TimeSpan.TicksPerHour), "MINUTE" => Whole_(TimeSpan.TicksPerMinute), "SECOND" => Whole_(TimeSpan.TicksPerSecond),
                    _ => SqlValue.Dec(FirebirdText.Scaled(new decimal(y.Ticks - x.Ticks) / TimeSpan.TicksPerMillisecond, 1))
                };
                SqlValue Whole_(long per) => SqlValue.Int(y.Ticks / per - x.Ticks / per);
            });
        }
    }

    private static long Ticks(in SqlValue v) => v.Kind == Kind.Date ? v.Bits * TimeSpan.TicksPerDay : v.Bits;
    private static int Kin(SqlType t) => t.Code != SqlTypeCode.Numeric || t.Variant == Variant.Scaled ? 0 : t.Variant == Variant.Decimal ? 2 : 1;
    private static SqlType Wide(SqlType t) => t.Code == SqlTypeCode.DecFloat ? SqlType.DecFloat : SqlType.Double;
    private static SqlType Varying(SqlType t) => t.Code == SqlTypeCode.Clob ? t : new SqlType(SqlTypeCode.VarChar, t.Length);
    private static int Sum(int x, int y) => x < 0 || y < 0 ? -1 : Math.Min(x + y, 32765);
    private static DnpDbException Evaluation(string text) => Err.Make("42000", "expression evaluation not supported: " + text).As(335544606);

    private static SqlValue Given(double d, SqlType of)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) throw Err.Make("22003", "Floating-point overflow. The exponent of a floating-point operation is greater than the magnitude allowed.");
        return of.Code == SqlTypeCode.DecFloat ? SqlValue.Dec((decimal)d) : SqlValue.Dbl(d);
    }

    // A date, time or timestamp as if it had all its parts
    private static SqlValue Moved(in SqlValue v, Func<DateTime, DateTime> move)
    {
        try
        {
            switch (v.Kind)
            {
                case Kind.Date: return SqlValue.Date(DateOnly.FromDateTime(move(new DateTime(v.Bits * TimeSpan.TicksPerDay))));
                case Kind.Time: return SqlValue.Time(move(new DateTime(v.Bits + TimeSpan.TicksPerDay * 100000)).TimeOfDay.Ticks);
                case Kind.Timestamp: return SqlValue.Timestamp(move(new DateTime(v.Bits)).Ticks);
                default: return SqlValue.TimestampTz(move(new DateTime(v.LocalTicks)).Ticks - v.OffsetMinutes * TimeSpan.TicksPerMinute, v.OffsetMinutes);
            }
        }
        catch (ArgumentOutOfRangeException) { throw Err.Make("22008", "value exceeds the range for valid dates"); }
    }

    private static long Cut(long ticks, long digits) => ticks - ticks % (TimeSpan.TicksPerSecond / (long)Math.Pow(10, digits));

    // The bytes of the usual CRC stand the other way around
    private static uint Crc32(byte[] bytes)
    {
        var crc = uint.MaxValue;
        foreach (var x in bytes)
        {
            crc ^= x;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(~crc);
    }

    private static SqlValue Context(Ctx c, string space, string name) => (space, name) switch
    {
        ("SYSTEM", "SESSION_TIMEZONE") => SqlValue.Str(FirebirdText.NameOf(c.Zone)),
        ("SYSTEM", "ENGINE_VERSION") => SqlValue.Str("5.0.4"),
        ("SYSTEM", "CURRENT_USER" or "EFFECTIVE_USER") => SqlValue.Str("SYSDBA"),
        ("SYSTEM", "CURRENT_ROLE") => SqlValue.Str("NONE"),
        ("SYSTEM", "DB_NAME") => SqlValue.Str(c.Session.Database.Name),
        ("SYSTEM", "NETWORK_PROTOCOL" or "CLIENT_ADDRESS" or "CLIENT_HOST" or "CLIENT_PID" or "CLIENT_PROCESS" or "WIRE_COMPRESSED" or "WIRE_ENCRYPTED" or "DECFLOAT_ROUND" or "DECFLOAT_TRAPS" or "GLOBAL_CN" or "SNAPSHOT_NUMBER") => SqlValue.Null,
        ("SYSTEM", "ISOLATION_LEVEL") => SqlValue.Str("SNAPSHOT"),
        ("SYSTEM", "SESSION_ID") => SqlValue.Str("1"),
        ("SYSTEM", "SESSION_IDLE_TIMEOUT" or "STATEMENT_TIMEOUT") => SqlValue.Str("0"),
        ("SYSTEM", _) => throw Err.Make("HY000", $"Context variable '{name}' is not found in namespace 'SYSTEM'").As(335544843),
        ("USER_SESSION" or "USER_TRANSACTION" or "DDL_TRIGGER", _) => c.Session.GetContext(space, name) is { } value ? SqlValue.Str(value) : SqlValue.Null,
        _ => throw Err.Make("HY000", $"Invalid namespace name '{space}' passed to RDB$GET_CONTEXT").As(335544844)
    };
}
