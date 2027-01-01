using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The functions of MySQL that work on the values of one row.</summary>
internal static class MySqlFunctions
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly SqlType Stamp = new(SqlTypeCode.Timestamp, -1, 6);

    private static readonly Dictionary<string, Func<double, double>> Floats = new()
    {
        ["EXP"] = Math.Exp, ["SIN"] = Math.Sin, ["COS"] = Math.Cos, ["TAN"] = Math.Tan, ["ATAN"] = Math.Atan, ["COT"] = x => 1 / Math.Tan(x), ["RADIANS"] = x => x * Math.PI / 180, ["DEGREES"] = x => x * 180 / Math.PI,
        // Outside of what they are defined for, these give NULL
        ["LN"] = x => x <= 0 ? double.NaN : Math.Log(x), ["LOG10"] = x => x <= 0 ? double.NaN : Math.Log10(x), ["LOG2"] = x => x <= 0 ? double.NaN : Math.Log2(x), ["SQRT"] = Math.Sqrt, ["ASIN"] = Math.Asin, ["ACOS"] = Math.Acos
    };

    private static readonly HashSet<string> OnBytes = ["UPPER", "UCASE", "LOWER", "LCASE", "LEFT", "RIGHT", "SUBSTRING_INDEX", "REPLACE", "INSERT", "TRIM", "LTRIM", "RTRIM", "LPAD", "RPAD", "REVERSE"];

    public static X? Bind(Binder b, FunctionExpr f, X[] a)
    {
        if (Floats.TryGetValue(f.Name, out var math) && !(f.Name == "ATAN" && a.Length == 2))
        {
            Need(1);
            var one = N(0);
            return Call(SqlType.Double, [one], v => Finite(math(v[0].AsDouble), f.Name));
        }
        if (OnBytes.Contains(f.Name) && Array.Exists(a, x => x.Type.IsBinary))
        {
            // Bytes have no case, and in between they are characters, so that each stays what it is
            if (f.Name is "UPPER" or "UCASE" or "LOWER" or "LCASE") return a[0];
            var each = SqlType.VarChar with { Variant = Variant.Bin0900 };
            // The side for TRIM is a constant, and stays one
            var texts = Array.ConvertAll(a, x => f.Name == "TRIM" && a.Length == 3 && ReferenceEquals(x, a[2]) ? x : x.Type.IsBinary || x.Type.IsString ? new XCall("BYTES", each, [b.ToMy(x, SqlType.VarBinary)], (_, v) => SqlValue.Str(Encoding.Latin1.GetString(v[0].AsBytes))) : x);
            return new XCall(f.Name, SqlType.VarBinary, [Bind(b, f, texts)!], (_, v) => SqlValue.Bytes(Encoding.Latin1.GetBytes(v[0].AsString)));
        }
        switch (f.Name)
        {
            // ---- Operators
            case "XOR": return new XCall("XOR", SqlType.Boolean, [b.TruthMy(a[0]), b.TruthMy(a[1])], (_, v) => SqlValue.Bool(v[0].IsTrue != v[1].IsTrue));
            case "DIV" or "%": return b.ArithmeticMy(f.Name, a[0], a[1]);
            case "MOD": Need(2); return b.ArithmeticMy("%", a[0], a[1]);
            case "&" or "|" or "^" or "<<" or ">>" or "~": return b.BitsMy(f.Name, a);
            case ":=":
            {
                var name = ((XConst)a[0]).Value.AsString;
                var type = a[1].Type.IsNull ? SqlType.VarChar : a[1].Type;
                return new XCall(":=", type, [a[1]], (c, v) => { c.Session.SetVariable(name, v[0], type); return v[0]; }, false, true);
            }
            case "@@": { var name = ((XConst)a[0]).Value.AsString; return Setting(name); }

            // ---- Choices
            case "IF":
            {
                Need(3);
                var both = b.Unify([a[1], a[2]], f.Pos, out var type);
                return new XCase([(b.TruthMy(a[0]), both[0])], both[1], type);
            }
            case "IFNULL": Need(2); goto case "COALESCE";
            case "COALESCE": { Need(1, 999); var all = b.Unify(a, f.Pos, out var type); return new XCoalesce(all, type); }
            case "NULLIF":
            {
                Need(2);
                var same = b.Compare(BinOp.Eq, a[0], a[1], f.Pos);
                return new XCase([(same, new XConst(SqlValue.Null, a[0].Type))], a[0], a[0].Type);
            }
            case "ISNULL": Need(1); return XUnary.IsNull(a[0], false);
            case "GREATEST" or "LEAST":
            {
                Need(2, 999);
                var all = b.Unify(a, f.Pos, out var type);
                // Dates and strings compare as dates
                var sign = f.Name == "LEAST" ? -1 : 1;
                return Call(type, all, v => { var best = v[0]; foreach (var x in v) if (SqlValue.Compare(x, best) * sign > 0) best = x; return best; });
            }
            case "INTERVAL":
            {
                Need(2, 999);
                return new XCall("INTERVAL", SqlType.BigInt, Array.ConvertAll(a, b.NumberMy), (_, v) =>
                {
                    if (v[0].IsNull) return SqlValue.Int(-1);
                    var n = 1;
                    while (n < v.Length && (v[n].IsNull || SqlValue.Compare(v[n], v[0]) <= 0)) n++;
                    return SqlValue.Int(n - 1);
                }, strict: false);
            }
            case "ELT":
            {
                Need(2, 999);
                var all = b.Unify(a[1..], f.Pos, out var type);
                return new XCall("ELT", type, [I(0), .. all], (_, v) => !v[0].IsNull && v[0].Bits > 0 && v[0].Bits < v.Length ? v[v[0].Bits] : SqlValue.Null, strict: false);
            }
            case "FIELD":
            {
                Need(2, 999);
                var all = Array.TrueForAll(a, x => x.Type.IsString || x.Type.IsNull) ? a : Array.TrueForAll(a, x => x.Type.IsNumber || x.Type.IsNull) ? a : Array.ConvertAll(a, b.NumberMy);
                return new XCall("FIELD", SqlType.BigInt, all, (_, v) => { for (var i = 1; i < v.Length; i++) if (!v[0].IsNull && !v[i].IsNull && SqlValue.Compare(v[0], v[i]) == 0) return SqlValue.Int(i); return SqlValue.Int(0); }, strict: false);
            }

            // ---- Numbers
            case "ABS":
            {
                Need(1);
                var x = N(0);
                return Call(x.Type.IsInteger ? SqlType.BigInt : x.Type, [x], v => v[0].Kind switch
                {
                    Kind.Integer => v[0].Bits == long.MinValue ? throw Err.Make("22003", "The result of ABS is out of range for bigint.").As(1690) : SqlValue.Int(Math.Abs(v[0].Bits)),
                    Kind.Decimal => SqlValue.Dec(Math.Abs(v[0].AsDecimal)), _ => SqlValue.Dbl(Math.Abs(v[0].AsDouble))
                });
            }
            case "SIGN": Need(1); return Call(SqlType.BigInt, [N(0)], v => SqlValue.Int(v[0].Kind == Kind.Integer ? Math.Sign(v[0].Bits) : Math.Sign(v[0].AsDouble)));
            case "CEIL" or "CEILING" or "FLOOR":
            {
                Need(1);
                var x = N(0);
                if (MySqlText.IsWhole(x.Type)) return x;
                var up = f.Name != "FLOOR";
                if (x.Type.IsFloat) return Call(SqlType.Double, [x], v => SqlValue.Dbl(up ? Math.Ceiling(v[0].AsDouble) : Math.Floor(v[0].AsDouble)));
                return Call(MySqlText.Decimals(0) is var whole && x.Type.Length - x.Type.Scale < 18 ? SqlType.BigInt : whole, [x], v => { var d = up ? decimal.Ceiling(v[0].AsDecimal) : decimal.Floor(v[0].AsDecimal); return Math.Abs(d) < long.MaxValue ? SqlValue.Int((long)d) : SqlValue.Dec(d); });
            }
            case "ROUND" or "TRUNCATE":
            {
                if (f.Name == "ROUND") Need(1, 2); else Need(2);
                var x = N(0);
                var cuts = f.Name == "TRUNCATE";
                var places = a.Length == 1 ? new XConst(SqlValue.Int(0), SqlType.BigInt) : I(1);
                if (x.Type.IsFloat) return Call(SqlType.Double, [x, places], v => SqlValue.Dbl(Round(v[0].AsDouble, v[1].Bits, cuts)));
                if (MySqlText.IsWhole(x.Type)) return Call(x.Type.IsInteger ? SqlType.BigInt : x.Type, [x, places], v => { var d = Round(v[0].AsDecimal, v[1].Bits, cuts, 0); return x.Type.IsInteger ? SqlValue.Int((long)d) : SqlValue.Dec(d); });
                var most = x.Type.Scale;
                var scale = places is XConst { Value: { IsNull: false } n } ? (int)Math.Clamp(n.Bits, 0, most) : most;
                return Call(MySqlText.Decimals(scale), [x, places], v => SqlValue.Dec(Round(v[0].AsDecimal, v[1].Bits, cuts, scale)));
            }
            // As Math.Round of .NET, for EF Core
            case "DNPDB_ROUND":
            {
                Need(1, 2);
                var x = N(0);
                var places = a.Length == 1 ? new XConst(SqlValue.Int(0), SqlType.BigInt) : I(1);
                if (x.Type.IsFloat) return Call(SqlType.Double, [x, places], v => SqlValue.Dbl(Math.Round(v[0].AsDouble, (int)Math.Clamp(v[1].Bits, 0, 15))));
                return MySqlText.IsWhole(x.Type) ? x : Call(x.Type, [x, places], v => SqlValue.Dec(Convert.Rescale(decimal.Round(v[0].AsDecimal, (int)Math.Clamp(v[1].Bits, 0, 28)), x.Type.Scale)));
            }
            case "POW" or "POWER":
                Need(2);
                return Call(SqlType.Double, [N(0), N(1)], v => Math.Pow(v[0].AsDouble, v[1].AsDouble) is var p && double.IsInfinity(p) ? throw Err.Make("22003", $"The result of {f.Name} is out of range for double.").As(1690) : Finite(p, f.Name));
            case "ATAN" or "ATAN2":
                if (a.Length == 1) return Call(SqlType.Double, [N(0)], v => SqlValue.Dbl(Math.Atan(v[0].AsDouble)));
                Need(2);
                return Call(SqlType.Double, [N(0), N(1)], v => SqlValue.Dbl(Math.Atan2(v[0].AsDouble, v[1].AsDouble)));
            case "LOG":
                Need(1, 2);
                if (a.Length == 1) return Call(SqlType.Double, [N(0)], v => v[0].AsDouble <= 0 ? SqlValue.Null : SqlValue.Dbl(Math.Log(v[0].AsDouble)));
                return Call(SqlType.Double, [N(0), N(1)], v => v[0].AsDouble is <= 0 or 1 || v[1].AsDouble <= 0 ? SqlValue.Null : SqlValue.Dbl(Math.Log(v[1].AsDouble) / Math.Log(v[0].AsDouble)));
            case "PI": Need(0); return new XConst(SqlValue.Dbl(Math.PI), SqlType.Double);
            case "RAND": Need(0, 1); return new XCall("RAND", SqlType.Double, [.. a.Select(b.NumberMy)], (c, v) => SqlValue.Dbl(v.Length == 0 || v[0].IsNull ? Random.Shared.NextDouble() : new Random((int)v[0].AsDouble).NextDouble()), false, true);
            case "CONV":
                Need(3);
                return Call(SqlType.VarChar, [T(0), I(1), I(2)], v => Conv(v[0].AsString, (int)v[1].Bits, (int)v[2].Bits));
            case "BIN" or "OCT": { Need(1); var radix = f.Name == "BIN" ? 2 : 8; return Call(SqlType.VarChar, [N(0)], v => SqlValue.Str(InBase(Binder.Bits(v[0]), radix))); }
            case "BIT_COUNT": Need(1); return Call(SqlType.BigInt, [N(0)], v => SqlValue.Int(System.Numerics.BitOperations.PopCount(Binder.Bits(v[0]))));
            case "CRC32": Need(1); return Call(SqlType.BigInt, [B(0)], v => SqlValue.Int(Crc(v[0].AsBytes)));
            case "FORMAT":
                Need(2, 3);
                return Call(SqlType.VarChar, [N(0), I(1)], v => SqlValue.Str(v[0].Kind == Kind.Double && Math.Abs(v[0].AsDouble) > 1e27 ? v[0].AsDouble.ToString("N" + Math.Clamp(v[1].Bits, 0, 30), Inv)
                    : decimal.Round(v[0].AsDecimal, (int)Math.Clamp(v[1].Bits, 0, 28), MidpointRounding.AwayFromZero).ToString("N" + Math.Clamp(v[1].Bits, 0, 30), Inv)));

            // ---- Strings
            case "CONCAT":
                Need(1, 999);
                if (Array.Exists(a, x => x.Type.IsBinary)) return Call(SqlType.VarBinary, Array.ConvertAll(a, x => b.ToMy(x, SqlType.VarBinary)), v => SqlValue.Bytes([.. v.SelectMany(x => x.AsBytes)]));
                return Call(OfTexts(), Texts(), v => SqlValue.Str(string.Concat(v.Select(x => x.AsString))));
            case "CONCAT_WS":
                Need(2, 999);
                return new XCall("CONCAT_WS", OfTexts(), Texts(), (_, v) => v[0].IsNull ? SqlValue.Null : SqlValue.Str(string.Join(v[0].AsString, v.Skip(1).Where(x => !x.IsNull).Select(x => x.AsString))), strict: false);
            case "LENGTH" or "OCTET_LENGTH": Need(1); return Call(SqlType.BigInt, [B(0)], v => SqlValue.Int(v[0].AsBytes.Length));
            case "BIT_LENGTH": Need(1); return Call(SqlType.BigInt, [B(0)], v => SqlValue.Int(v[0].AsBytes.Length * 8));
            case "CHAR_LENGTH" or "CHARACTER_LENGTH":
                Need(1);
                if (a[0].Type.IsBinary) return Call(SqlType.BigInt, [a[0]], v => SqlValue.Int(v[0].AsBytes.Length));
                return Call(SqlType.BigInt, [T(0)], v => SqlValue.Int(MySqlText.Characters(v[0].AsString)));
            case "UPPER" or "UCASE": Need(1); return Call(OfText(0), [T(0)], v => SqlValue.Str(v[0].AsString.ToUpperInvariant()));
            case "LOWER" or "LCASE": Need(1); return Call(OfText(0), [T(0)], v => SqlValue.Str(v[0].AsString.ToLowerInvariant()));
            case "LEFT" or "RIGHT":
            {
                Need(2);
                var left = f.Name == "LEFT";
                return Call(OfText(0), [T(0), I(1)], v =>
                {
                    var (s, n) = (v[0].AsString, (int)Math.Clamp(v[1].Bits, 0, int.MaxValue));
                    return SqlValue.Str(left ? MySqlText.Left(s, n) : s[MySqlText.Place(s, Math.Max(0, MySqlText.Characters(s) - n))..]);
                });
            }
            case "SUBSTRING":
            {
                Need(2, 3);
                if (a[0].Type.IsBinary)
                    return Call(SqlType.VarBinary, [a[0], .. a.Skip(1).Select((_, i) => I(i + 1))], v => { var (x, n) = Part(v[0].AsBytes.Length, v[1].Bits, v.Length > 2 ? v[2].Bits : long.MaxValue); return SqlValue.Bytes(v[0].AsBytes[x..(x + n)]); });
                return Call(OfText(0), [T(0), .. a.Skip(1).Select((_, i) => I(i + 1))], v =>
                {
                    var s = v[0].AsString;
                    var (from, n) = Part(MySqlText.Characters(s), v[1].Bits, v.Length > 2 ? v[2].Bits : long.MaxValue);
                    return SqlValue.Str(s[MySqlText.Place(s, from)..MySqlText.Place(s, from + n)]);
                });
            }
            case "SUBSTRING_INDEX":
                Need(3);
                return Call(OfText(0), [T(0), T(1), I(2)], v =>
                {
                    var (s, by, n) = (v[0].AsString, v[1].AsString, v[2].Bits);
                    if (n == 0 || by.Length == 0) return SqlValue.Str("");
                    var at = n > 0 ? -by.Length : s.Length;
                    for (var i = Math.Abs(n); i > 0; i--)
                    {
                        at = n > 0 ? s.IndexOf(by, at + by.Length, StringComparison.Ordinal) : at == 0 ? -1 : s.LastIndexOf(by, at - 1, StringComparison.Ordinal);
                        if (at < 0) return v[0];
                    }
                    return SqlValue.Str(n > 0 ? s[..at] : s[(at + by.Length)..]);
                });
            case "LOCATE" or "INSTR":
            {
                if (f.Name == "LOCATE") Need(2, 3); else Need(2);
                // In bytes, a character without a meaning counts too
                if (a[0].Type.IsBinary || a[1].Type.IsBinary)
                {
                    X[] bytes = f.Name == "LOCATE" ? [B(0), B(1)] : [B(1), B(0)];
                    return Call(SqlType.BigInt, a.Length == 3 ? [.. bytes, I(2)] : bytes, v =>
                    {
                        var (w, s, from) = (v[0].AsBytes, v[1].AsBytes, v.Length == 3 ? v[2].Bits - 1 : 0);
                        return SqlValue.Int(from < 0 || from > s.Length || s.AsSpan((int)from).IndexOf(w) is not (>= 0 and var at) ? 0 : from + at + 1);
                    });
                }
                var (what, where) = f.Name == "LOCATE" ? (T(0), T(1)) : (T(1), T(0));
                return Call(SqlType.BigInt, a.Length == 3 ? [what, where, I(2)] : [what, where], v =>
                {
                    var (w, s) = (v[0].AsString, v[1].AsString);
                    var from = v.Length == 3 ? v[2].Bits - 1 : 0;
                    if (from < 0 || from > MySqlText.Characters(s)) return SqlValue.Int(0);
                    var start = MySqlText.Place(s, (int)from);
                    if (w.Length == 0) return SqlValue.Int(from + 1);
                    var at = Find(s, w, start, v[0].Mark | v[1].Mark);
                    return SqlValue.Int(at < 0 ? 0 : MySqlText.Characters(s[..at]) + 1);
                });
            }
            case "REPLACE": Need(3); return Call(OfText(0), [T(0), T(1), T(2)], v => v[1].AsString.Length == 0 ? v[0] : SqlValue.Str(v[0].AsString.Replace(v[1].AsString, v[2].AsString, StringComparison.Ordinal)));
            case "INSERT":
                Need(4);
                return Call(OfText(0), [T(0), I(1), I(2), T(3)], v =>
                {
                    var (s, at, n) = (v[0].AsString, v[1].Bits, v[2].Bits);
                    var length = MySqlText.Characters(s);
                    if (at < 1 || at > length) return v[0];
                    if (n < 0 || at + n > length) n = length - at + 1;
                    return SqlValue.Str(s[..MySqlText.Place(s, (int)at - 1)] + v[3].AsString + s[MySqlText.Place(s, (int)(at - 1 + n))..]);
                });
            case "TRIM":
            {
                var side = a.Length == 3 ? ((XConst)a[2]).Value.AsString : "";
                return Call(OfText(0), a.Length == 1 ? [T(0)] : [T(0), T(1)], v => SqlValue.Str(Trimmed(v[0].AsString, v.Length == 1 ? " " : v[1].AsString, side != "TRAILING", side != "LEADING")));
            }
            case "LTRIM": Need(1); return Call(OfText(0), [T(0)], v => SqlValue.Str(v[0].AsString.TrimStart(' ')));
            case "RTRIM": Need(1); return Call(OfText(0), [T(0)], v => SqlValue.Str(v[0].AsString.TrimEnd(' ')));
            case "LPAD" or "RPAD":
            {
                Need(3);
                var left = f.Name == "LPAD";
                return Call(OfText(0), [T(0), I(1), T(2)], v =>
                {
                    if (v[2].AsString.Length == 0 && v[1].Bits > v[0].AsString.Length) return v[0];
                    var (s, n, by) = (v[0].AsString, v[1].Bits, v[2].AsString);
                    if (n < 0) return SqlValue.Null;
                    Limit(n);
                    var missing = (int)n - MySqlText.Characters(s);
                    if (missing <= 0) return SqlValue.Str(MySqlText.Left(s, (int)n));
                    if (by.Length == 0) return SqlValue.Str("");
                    var pad = MySqlText.Left(string.Concat(Enumerable.Repeat(by, missing / MySqlText.Characters(by) + 1)), missing);
                    return SqlValue.Str(left ? pad + s : s + pad);
                });
            }
            case "REPEAT": Need(2); return Call(OfText(0), [T(0), I(1)], v => { Limit(v[0].AsString.Length * Math.Max(0, v[1].Bits)); return SqlValue.Str(v[1].Bits <= 0 ? "" : new StringBuilder().Insert(0, v[0].AsString, (int)v[1].Bits).ToString()); });
            case "SPACE": Need(1); return Call(SqlType.VarChar, [I(0)], v => { Limit(v[0].Bits); return SqlValue.Str(new string(' ', (int)Math.Max(0, v[0].Bits))); });
            case "REVERSE":
                Need(1);
                return Call(OfText(0), [T(0)], v => { var e = StringInfo.GetTextElementEnumerator(v[0].AsString); var s = new Stack<string>(); while (e.MoveNext()) s.Push(e.GetTextElement()); return SqlValue.Str(string.Concat(s)); });
            case "STRCMP" when a.Length == 2 && (a[0].Type.IsBinary || a[1].Type.IsBinary): return Call(SqlType.BigInt, [B(0), B(1)], v => SqlValue.Int(Math.Sign(v[0].AsBytes.AsSpan().SequenceCompareTo(v[1].AsBytes))));
            case "STRCMP": { Need(2); var (l, r) = b.MatchTexts(a[0], a[1], f.Pos); return Call(SqlType.BigInt, [l, r], v => SqlValue.Int(Math.Sign(SqlValue.Compare(v[0], v[1])))); }
            case "ASCII": Need(1); return Call(SqlType.BigInt, [B(0)], v => SqlValue.Int(v[0].AsBytes is [var c, ..] ? c : 0));
            case "ORD":
                Need(1);
                return Call(SqlType.BigInt, [T(0)], v => { long n = 0; if (v[0].AsString.Length > 0) foreach (var x in Encoding.UTF8.GetBytes(MySqlText.Left(v[0].AsString, 1))) n = n << 8 | x; return SqlValue.Int(n); });
            case "CHAR" or "CHAR USING":
            {
                var text = f.Name != "CHAR";
                return new XCall("CHAR", text ? SqlType.VarChar : SqlType.VarBinary, [.. a.Select((_, i) => I(i))], (_, v) =>
                {
                    var bytes = new List<byte>();
                    foreach (var x in v)
                    {
                        if (x.IsNull) continue;
                        var n = unchecked((uint)x.Bits);
                        for (var shift = n > 0xFFFFFF ? 24 : n > 0xFFFF ? 16 : n > 0xFF ? 8 : 0; shift >= 0; shift -= 8) bytes.Add((byte)(n >> shift));
                    }
                    return text ? SqlValue.Str(Encoding.UTF8.GetString([.. bytes])) : SqlValue.Bytes([.. bytes]);
                }, strict: false);
            }
            case "HEX":
                Need(1);
                if (a[0].Type.IsNumber) return Call(SqlType.VarChar, [N(0)], v => SqlValue.Str(Binder.Bits(v[0]).ToString("X", Inv)));
                return Call(SqlType.VarChar, [B(0)], v => SqlValue.Str(System.Convert.ToHexString(v[0].AsBytes)));
            case "UNHEX": Need(1); return Call(SqlType.VarBinary, [T(0)], v => { var s = v[0].AsString; try { return SqlValue.Bytes(System.Convert.FromHexString(s.Length % 2 == 0 ? s : "0" + s)); } catch (FormatException) { return SqlValue.Null; } });
            case "QUOTE":
                Need(1);
                return new XCall("QUOTE", SqlType.VarChar, [T(0)], (_, v) => SqlValue.Str(v[0].IsNull ? "NULL" : $"'{v[0].AsString.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\0", "\\0").Replace("\u001A", "\\Z")}'"), strict: false);
            case "FIND_IN_SET":
                Need(2);
                return Call(SqlType.BigInt, [T(0), T(1)], v =>
                {
                    if (v[1].AsString.Length == 0) return SqlValue.Int(0);
                    var mark = (short)(v[0].Mark | v[1].Mark);
                    return SqlValue.Int(Array.FindIndex(v[1].AsString.Split(','), s => SqlValue.Same(SqlValue.Str(s).Marked(mark), v[0].Marked(mark))) + 1);
                });
            case "MAKE_SET":
                Need(2, 999);
                return new XCall("MAKE_SET", SqlType.VarChar, [I(0), .. a.Skip(1).Select(x => b.TextMy(x))], (_, v) => v[0].IsNull ? SqlValue.Null : SqlValue.Str(string.Join(',', v.Skip(1).Where((x, i) => !x.IsNull && (v[0].Bits >> i & 1) == 1).Select(x => x.AsString))), strict: false);
            case "EXPORT_SET":
            {
                Need(3, 5);
                return Call(SqlType.VarChar, [I(0), T(1), T(2), .. a.Length > 3 ? new[] { T(3) } : [], .. a.Length > 4 ? new[] { I(4) } : []], v =>
                    SqlValue.Str(string.Join(v.Length > 3 ? v[3].AsString : ",", Enumerable.Range(0, v.Length > 4 ? (int)Math.Clamp(v[4].Bits, 0, 64) : 64).Select(i => (v[0].Bits >> i & 1) == 1 ? v[1].AsString : v[2].AsString))));
            }
            case "SOUNDEX": Need(1); return Call(SqlType.VarChar, [T(0)], v => SqlValue.Str(Soundex(v[0].AsString)));
            case "TO_BASE64": Need(1); return Call(SqlType.VarChar, [B(0)], v => SqlValue.Str(string.Join('\n', System.Convert.ToBase64String(v[0].AsBytes).Chunk(76).Select(p => new string(p)))));
            case "FROM_BASE64": Need(1); return Call(SqlType.VarBinary, [T(0)], v => { try { return SqlValue.Bytes(System.Convert.FromBase64String(v[0].AsString)); } catch (FormatException) { return SqlValue.Null; } });
            case "MD5": Need(1); return Call(SqlType.VarChar, [B(0)], v => Hex(MD5.HashData(v[0].AsBytes)));
            case "SHA" or "SHA1": Need(1); return Call(SqlType.VarChar, [B(0)], v => Hex(SHA1.HashData(v[0].AsBytes)));
            case "SHA2":
                Need(2);
                return Call(SqlType.VarChar, [B(0), I(1)], v => v[1].Bits switch
                {
                    0 or 256 => Hex(SHA256.HashData(v[0].AsBytes)), 384 => Hex(SHA384.HashData(v[0].AsBytes)), 512 => Hex(SHA512.HashData(v[0].AsBytes)), 224 => throw Err.Unsupported("SHA2 with 224 bits"), _ => SqlValue.Null
                });
            case "RANDOM_BYTES": Need(1); return new XCall("RANDOM_BYTES", SqlType.VarBinary, [I(0)], (_, v) => v[0].Bits is >= 1 and <= 1024 ? SqlValue.Bytes(RandomNumberGenerator.GetBytes((int)v[0].Bits)) : throw Err.Make("22003", "RANDOM_BYTES gives 1 to 1024 bytes.").As(1690), true, true);
            case "UUID": Need(0); return new XCall("UUID", new SqlType(SqlTypeCode.VarChar, 36), [], (_, _) => SqlValue.Str(Guid.CreateVersion7().ToString()), true, true);
            case "UUID_SHORT": Need(0); return new XCall("UUID_SHORT", MySqlText.UnsignedLong, [], (_, _) => SqlValue.Dec(Random.Shared.NextInt64(1L << 56, long.MaxValue)), true, true);
            case "IS_UUID": Need(1); return Call(SqlType.BigInt, [T(0)], v => SqlValue.Int(IsUuid(v[0].AsString, out _) ? 1 : 0));
            case "UUID_TO_BIN":
                Need(1, 2);
                return Call(new SqlType(SqlTypeCode.VarBinary, 16), a.Length == 1 ? [T(0)] : [T(0), I(1)], v =>
                {
                    if (!IsUuid(v[0].AsString, out var g)) throw Err.Make("HY000", $"'{MySqlText.Short(v[0].AsString)}' is not a valid UUID.").As(1411);
                    var x = g.ToByteArray(true);
                    return SqlValue.Bytes(v.Length > 1 && v[1].Bits != 0 ? [.. x[6..8], .. x[4..6], .. x[..4], .. x[8..]] : x);
                });
            case "BIN_TO_UUID":
                Need(1, 2);
                return Call(new SqlType(SqlTypeCode.VarChar, 36), a.Length == 1 ? [B(0)] : [B(0), I(1)], v =>
                {
                    var x = v[0].AsBytes;
                    if (x.Length != 16) throw Err.Make("HY000", "The value of BIN_TO_UUID must have 16 bytes.").As(1411);
                    return SqlValue.Str(new Guid(v.Length > 1 && v[1].Bits != 0 ? [.. x[4..8], .. x[2..4], .. x[..2], .. x[8..]] : x, true).ToString());
                });
            case "INET_ATON":
                Need(1);
                return Call(SqlType.BigInt, [T(0)], v =>
                {
                    var p = v[0].AsString.Split('.');
                    long n = 0;
                    if (p.Length > 4) return SqlValue.Null;
                    for (var i = 0; i < p.Length; i++) { if (!byte.TryParse(p[i], NumberStyles.None, Inv, out var x)) return SqlValue.Null; if (i == p.Length - 1) for (var k = p.Length; k < 4; k++) n <<= 8; n = n << 8 | x; }
                    return SqlValue.Int(n);
                });
            case "INET_NTOA": Need(1); return Call(SqlType.VarChar, [I(0)], v => v[0].Bits is >= 0 and <= uint.MaxValue ? SqlValue.Str($"{v[0].Bits >> 24}.{v[0].Bits >> 16 & 255}.{v[0].Bits >> 8 & 255}.{v[0].Bits & 255}") : SqlValue.Null);
            case "INET6_ATON": Need(1); return Call(SqlType.VarBinary, [T(0)], v => System.Net.IPAddress.TryParse(v[0].AsString, out var ip) ? SqlValue.Bytes(ip.GetAddressBytes()) : SqlValue.Null);
            case "INET6_NTOA": Need(1); return Call(SqlType.VarChar, [B(0)], v => v[0].AsBytes.Length is 4 or 16 ? SqlValue.Str(new System.Net.IPAddress(v[0].AsBytes).ToString()) : SqlValue.Null);
            case "IS_IPV4": Need(1); return new XCall("IS_IPV4", SqlType.BigInt, [T(0)], (_, v) => SqlValue.Int(!v[0].IsNull && v[0].AsString.Split('.') is { Length: 4 } p && Array.TrueForAll(p, x => byte.TryParse(x, NumberStyles.None, Inv, out byte _)) ? 1 : 0), strict: false);
            case "IS_IPV6": Need(1); return new XCall("IS_IPV6", SqlType.BigInt, [T(0)], (_, v) => SqlValue.Int(!v[0].IsNull && v[0].AsString.Contains(':') && System.Net.IPAddress.TryParse(v[0].AsString, out System.Net.IPAddress? _) ? 1 : 0), strict: false);
            case "CHARSET" or "COLLATION":
            {
                Need(1);
                var type = a[0].Type;
                return new XConst(SqlValue.Str(type.IsBinary || type.IsNumber || type.IsNull ? "binary" : f.Name == "CHARSET" ? "utf8mb4" : MySqlText.CollationName(type)), SqlType.VarChar);
            }
            case "REGEXP_LIKE": Need(2, 3); return Regex(v => SqlValue.Bool(MySqlRegex.Of(v[1], v.Length > 2 ? v[2].AsString : null, v[0].Mark).IsMatch(v[0].AsString)), SqlType.Boolean, a.Length > 2 ? [T(2)] : []);
            case "REGEXP_REPLACE":
                Need(3, 6);
                return Call(OfText(0), [T(0), T(1), T(2), .. a.Length > 3 ? new[] { I(3) } : [], .. a.Length > 4 ? new[] { I(4) } : [], .. a.Length > 5 ? new[] { T(5) } : []], v =>
                    SqlValue.Str(MySqlRegex.Replace(v[0], v[1], v[2].AsString, v.Length > 3 ? v[3].Bits : 1, v.Length > 4 ? v[4].Bits : 0, v.Length > 5 ? v[5].AsString : null)));
            case "REGEXP_SUBSTR":
                Need(2, 5);
                return Call(OfText(0), [T(0), T(1), .. a.Length > 2 ? new[] { I(2) } : [], .. a.Length > 3 ? new[] { I(3) } : [], .. a.Length > 4 ? new[] { T(4) } : []], v =>
                    MySqlRegex.Find(v[0], v[1], v.Length > 2 ? v[2].Bits : 1, v.Length > 3 ? v[3].Bits : 1, v.Length > 4 ? v[4].AsString : null) is { } m ? SqlValue.Str(m.Value) : SqlValue.Null);
            case "REGEXP_INSTR":
                Need(2, 6);
                return Call(SqlType.BigInt, [T(0), T(1), .. a.Length > 2 ? new[] { I(2) } : [], .. a.Length > 3 ? new[] { I(3) } : [], .. a.Length > 4 ? new[] { I(4) } : [], .. a.Length > 5 ? new[] { T(5) } : []], v =>
                    MySqlRegex.Find(v[0], v[1], v.Length > 2 ? v[2].Bits : 1, v.Length > 3 ? v[3].Bits : 1, v.Length > 5 ? v[5].AsString : null) is { } m ? SqlValue.Int(m.Index + 1 + (v.Length > 4 && v[4].Bits == 1 ? m.Length : 0)) : SqlValue.Int(0));

            // ---- The session
            case "DATABASE" or "SCHEMA": Need(0); return Session(SqlType.VarChar, c => SqlValue.Str(c.Root.Catalog.Shown(c.Session.Schema)));
            case "VERSION": Need(0); return new XConst(SqlValue.Str("9.7.0"), SqlType.VarChar);
            case "USER" or "CURRENT_USER" or "SESSION_USER" or "SYSTEM_USER": return new XConst(SqlValue.Str(f.Name == "CURRENT_USER" ? "root@%" : "root@localhost"), SqlType.VarChar);
            case "CURRENT_ROLE": return new XConst(SqlValue.Str("NONE"), SqlType.VarChar);
            case "CONNECTION_ID": Need(0); return Session(MySqlText.UnsignedLong, c => SqlValue.Dec(c.Session.ConnectionId));
            case "LAST_INSERT_ID":
                Need(0, 1);
                if (a.Length == 0) return Session(MySqlText.UnsignedLong, c => SqlValue.Dec((ulong)c.Session.LastInsertId));
                return new XCall("LAST_INSERT_ID", MySqlText.UnsignedLong, [I(0)], (c, v) => { c.Session.LastInsertId = v[0].IsNull ? 0 : v[0].Bits; return v[0].IsNull ? v[0] : SqlValue.Dec((ulong)v[0].Bits); }, false, true);
            case "ROW_COUNT": Need(0); return Session(SqlType.BigInt, c => SqlValue.Int(c.Session.RowCount));
            case "FOUND_ROWS": Need(0); return Session(SqlType.BigInt, c => SqlValue.Int(c.Session.FoundRows));
            case "SLEEP": Need(1); return new XCall("SLEEP", SqlType.BigInt, [N(0)], (c, v) => { c.Cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Clamp(v[0].AsDouble, 0, 86400))); return SqlValue.Int(0); }, true, true);
            case "BENCHMARK": Need(2); return new XConst(SqlValue.Int(0), SqlType.BigInt);
            case "GET_LOCK": Need(2); return new XCall("GET_LOCK", SqlType.BigInt, [T(0), N(1)], (c, v) => SqlValue.Int(c.Session.TakeName(v[0].AsString, v[1].AsDouble, c) ? 1 : 0), true, true);
            case "RELEASE_LOCK": Need(1); return new XCall("RELEASE_LOCK", SqlType.BigInt, [T(0)], (c, v) => c.Session.LeaveName(v[0].AsString) is { } left ? SqlValue.Int(left ? 1 : 0) : SqlValue.Null, true, true);
            case "RELEASE_ALL_LOCKS": Need(0); return new XCall("RELEASE_ALL_LOCKS", SqlType.BigInt, [], (c, _) => SqlValue.Int(c.Session.LeaveNames()), true, true);
            case "IS_FREE_LOCK": Need(1); return new XCall("IS_FREE_LOCK", SqlType.BigInt, [T(0)], (c, v) => SqlValue.Int(c.Session.HolderOf(v[0].AsString) == null ? 1 : 0), true, true);
            case "IS_USED_LOCK": Need(1); return new XCall("IS_USED_LOCK", SqlType.BigInt, [T(0)], (c, v) => c.Session.HolderOf(v[0].AsString) is { } id ? SqlValue.Int(id) : SqlValue.Null, true, true);
        }
        return MySqlDates.Bind(b, f, a) ?? MySqlJson.Bind(b, f, a);

        void Need(int least, int most = -1)
        {
            if (most < 0) most = least;
            if (a.Length < least || a.Length > most) throw Err.Make("42000", $"{f.Name} takes {(least == most ? $"{least}" : most == 999 ? $"at least {least}" : $"{least} to {most}")} argument(s), not {a.Length}.", f.Pos).As(1582);
        }

        X T(int i) => b.TextMy(a[i]);
        X N(int i) => b.NumberMy(a[i]);
        X I(int i) => b.ToMy(a[i], SqlType.BigInt);
        X B(int i) => b.ToMy(a[i].Type.IsString || a[i].Type.IsBinary ? a[i] : b.TextMy(a[i]), SqlType.VarBinary);
        SqlType OfText(int i) => a[i].Type.IsString ? a[i].Type with { Code = SqlTypeCode.VarChar, Length = -1 } : SqlType.VarChar;
        X[] Texts() => Array.ConvertAll(a, b.TextMy);
        SqlType OfTexts() => SqlType.VarChar with { Variant = a.Aggregate(Variant.None, (v, x) => x.Type.IsString ? MySqlText.Stronger(v, x.Type.Variant) : v) };
        X Call(SqlType type, X[] args, Func<SqlValue[], SqlValue> g) => new XCall(f.Name, type, args, (_, v) => g(v));
        X Regex(Func<SqlValue[], SqlValue> g, SqlType type, X[] more) => Call(type, [T(0), T(1), .. more], g);
        X Session(SqlType type, Func<Ctx, SqlValue> g) => new XCall(f.Name, type, [], (c, _) => g(c), true, true);
        X Setting(string name) => new XCall("@@" + name, Engine.Session.SettingType(name, f.Pos), [], (c, _) => c.Session.SettingMy(name), true, true);
    }

    private static SqlValue Finite(double d, string name) => double.IsNaN(d) ? SqlValue.Null : double.IsInfinity(d) ? throw Err.Make("22003", $"The result of {name} is out of range for double.").As(1690) : SqlValue.Dbl(d);
    private static SqlValue Hex(byte[] b) => SqlValue.Str(System.Convert.ToHexStringLower(b));
    private static void Limit(long n) { if (n > 64 << 20) throw Err.Make("HY000", "The result is larger than max_allowed_packet.").As(1301); }

    private static double Round(double d, long places, bool cuts)
    {
        var unit = Math.Pow(10, Math.Clamp(Math.Abs(places), 0, 300));
        var x = places >= 0 ? d * unit : d / unit;
        if (!double.IsFinite(x)) return d;
        x = cuts ? Math.Truncate(x) : Math.Round(x, MidpointRounding.ToEven);
        return places >= 0 ? x / unit : x * unit;
    }

    private static decimal Round(decimal d, long places, bool cuts, int scale)
    {
        var how = cuts ? MidpointRounding.ToZero : MidpointRounding.AwayFromZero;
        if (places >= 0) return Convert.Rescale(places >= d.Scale ? d : decimal.Round(d, (int)places, how), scale);
        if (places < -28) return Convert.Rescale(0, scale);
        var unit = Convert.Power10((int)-places);
        return Convert.Rescale(decimal.Round(d / unit, 0, how) * unit, scale);
    }

    // The first character and the number of them
    private static (int, int) Part(int length, long from, long n)
    {
        if (from == 0 || n <= 0) return (0, 0);
        var start = from > 0 ? from - 1 : length + from;
        return start < 0 || start >= length ? (0, 0) : ((int)start, (int)Math.Min(n, length - start));
    }

    private static int Find(string s, string what, int start, int mark)
    {
        if ((mark & SqlValue.ByCharacter) != 0) return s.IndexOf(what, start, StringComparison.Ordinal);
        return Inv.CompareInfo.IndexOf(s, what, start, SqlValue.Options(mark));
    }

    private static string Trimmed(string s, string what, bool start, bool end)
    {
        if (what.Length == 0) return s;
        if (start) while (s.StartsWith(what, StringComparison.Ordinal)) s = s[what.Length..];
        if (end) while (s.EndsWith(what, StringComparison.Ordinal)) s = s[..^what.Length];
        return s;
    }

    private static string InBase(ulong n, int radix)
    {
        if (n == 0) return "0";
        var s = new StringBuilder();
        for (; n > 0; n /= (ulong)radix) s.Insert(0, "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[(int)(n % (ulong)radix)]);
        return s.ToString();
    }

    private static SqlValue Conv(string s, int from, int to)
    {
        if (Math.Abs(from) is < 2 or > 36 || Math.Abs(to) is < 2 or > 36) return SqlValue.Null;
        s = s.Trim();
        var negative = s.StartsWith('-');
        ulong n = 0;
        foreach (var c in s.TrimStart('-', '+').ToUpperInvariant())
        {
            var digit = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetterUpper(c) ? c - 'A' + 10 : 99;
            if (digit >= Math.Abs(from)) break;
            n = unchecked(n * (ulong)Math.Abs(from) + (ulong)digit);
        }
        if (negative) n = unchecked((ulong)-(long)n);
        return SqlValue.Str(to < 0 && (long)n < 0 ? "-" + InBase(unchecked((ulong)-(long)n), -to) : InBase(n, Math.Abs(to)));
    }

    private static uint Crc(byte[] bytes)
    {
        var crc = uint.MaxValue;
        foreach (var x in bytes)
        {
            crc ^= x;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    private static bool IsUuid(string s, out Guid g)
    {
        g = default;
        return s.Length switch { 36 => Guid.TryParseExact(s, "D", out g), 32 => Guid.TryParseExact(s, "N", out g), 38 => Guid.TryParseExact(s, "B", out g), _ => false };
    }

    private static string Soundex(string s)
    {
        var sb = new StringBuilder();
        var last = '0';
        foreach (var c in s.ToUpperInvariant())
        {
            if (!char.IsLetter(c)) continue;
            var code = char.IsAsciiLetterUpper(c) ? "01230120022455012623010202"[c - 'A'] : '0';
            if (sb.Length == 0) sb.Append(c);
            else if (code != '0' && code != last) sb.Append(code);
            // H and W do not separate equal codes, vowels do
            if (c is not ('H' or 'W')) last = code;
        }
        return sb.Length == 0 ? "" : sb.ToString().PadRight(4, '0');
    }
}

/// <summary>The regular expressions of MySQL, which are those of ICU and nearly those of .NET.</summary>
internal static class MySqlRegex
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string?, bool), System.Text.RegularExpressions.Regex> Known = new();

    public static System.Text.RegularExpressions.Regex Of(in SqlValue pattern, string? flags, short mark)
    {
        var exact = ((mark | pattern.Mark) & (SqlValue.ByCharacter | SqlValue.Case)) != 0;
        var key = (pattern.AsString, flags, exact);
        if (Known.TryGetValue(key, out var known)) return known;
        if (Known.Count > 500) Known.Clear();
        return Known[key] = Make(pattern.AsString, flags, exact);
    }

    private static System.Text.RegularExpressions.Regex Make(string pattern, string? flags, bool exact)
    {
        if (pattern.Length == 0) throw Err.Make("HY000", "The regular expression is empty.").As(3685);
        var options = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        if (!exact) options |= System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        foreach (var f in flags ?? "")
            options = f switch
            {
                'i' => options | System.Text.RegularExpressions.RegexOptions.IgnoreCase, 'c' => options & ~System.Text.RegularExpressions.RegexOptions.IgnoreCase, 'm' => options | System.Text.RegularExpressions.RegexOptions.Multiline,
                'n' => options | System.Text.RegularExpressions.RegexOptions.Singleline, 'u' => options, _ => throw Err.Make("HY000", $"'{f}' is not a flag of a regular expression.").As(1210)
            };
        // [[:alpha:]]
        foreach (var (name, set) in Classes) pattern = pattern.Replace($"[:{name}:]", set);
        try { return new(pattern, options, TimeSpan.FromSeconds(5)); }
        catch (ArgumentException ex) { throw Err.Make("HY000", $"The regular expression is not valid: {ex.Message}").As(3691); }
    }

    private static readonly (string, string)[] Classes = [("alpha", "\\p{L}"), ("digit", "\\d"), ("alnum", "\\p{L}\\d"), ("upper", "\\p{Lu}"), ("lower", "\\p{Ll}"), ("space", "\\s"), ("punct", "\\p{P}"), ("xdigit", "0-9A-Fa-f"), ("blank", " \\t"), ("word", "\\w")];

    public static System.Text.RegularExpressions.Match? Find(in SqlValue s, in SqlValue pattern, long from, long occurrence, string? flags)
    {
        Check(s, from);
        var m = Of(pattern, flags, s.Mark).Match(s.AsString, (int)from - 1);
        while (m.Success && --occurrence > 0) m = m.NextMatch();
        return m.Success ? m : null;
    }

    public static string Replace(in SqlValue s, in SqlValue pattern, string by, long from, long occurrence, string? flags)
    {
        Check(s, from);
        var n = 0;
        // $1 is the same in both, and \$ stands for $
        by = by.Replace("\\$", "$$");
        return Of(pattern, flags, s.Mark).Replace(s.AsString, m => occurrence == 0 || ++n == occurrence ? m.Result(by) : m.Value, -1, (int)from - 1);
    }

    private static void Check(in SqlValue s, long from) { if (from < 1 || from > s.AsString.Length + 1) throw Err.Make("HY000", "The regular expression starts outside of the text.").As(3686); }
}
