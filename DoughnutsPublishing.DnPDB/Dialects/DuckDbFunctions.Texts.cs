using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>More functions of DuckDB for strings, bytes, bits and numbers.</summary>
internal static partial class DuckDbFunctions
{
    private static SqlValue Strings(IEnumerable<string> items) => SqlValue.Array([.. items.Select(SqlValue.Str)]);

    private static void Texts()
    {
        // ---- Parts
        Add("split string_split str_split string_to_array(varchar,varchar) varchar[]", v => Strings(v[1].AsString.Length == 0 ? v[0].AsString.EnumerateRunes().Select(r => r.ToString()) : v[0].AsString.Split(v[1].AsString)));
        Add("string_split_regex str_split_regex regexp_split_to_array(varchar,varchar|varchar) varchar[]", v =>
        {
            var (s, from, parts) = (v[0].AsString, 0, new List<string>());
            foreach (Match m in DuckDbText.Expression(v[1].AsString, v.Length == 3 ? v[2].AsString : null).Matches(s)) if (m.Length > 0) { parts.Add(s[from..m.Index]); from = m.Index + m.Length; }
            parts.Add(s[from..]);
            return Strings(parts);
        });
        Add("split_part(varchar,varchar,bigint) varchar", v =>
        {
            var parts = v[1].AsString.Length == 0 ? [v[0].AsString] : v[0].AsString.Split(v[1].AsString);
            var n = v[2].Bits < 0 ? v[2].Bits + parts.Length + 1 : v[2].Bits;
            return SqlValue.Str(n < 1 || n > parts.Length ? "" : parts[n - 1]);
        });
        Add("contains(varchar,varchar) boolean", v => SqlValue.Bool(v[0].AsString.Contains(v[1].AsString, StringComparison.Ordinal)));
        Add("prefix(varchar,varchar) boolean", v => SqlValue.Bool(v[0].AsString.StartsWith(v[1].AsString, StringComparison.Ordinal)));
        Add("suffix ends_with(varchar,varchar) boolean", v => SqlValue.Bool(v[0].AsString.EndsWith(v[1].AsString, StringComparison.Ordinal)));
        Add("bit_length(varchar) bigint", v => SqlValue.Int(8L * Encoding.UTF8.GetByteCount(v[0].AsString)));
        Add("bit_length(bit) bigint", v => SqlValue.Int(v[0].AsString.Length));
        Add("octet_length(bit) bigint", v => SqlValue.Int((v[0].AsString.Length + 7) / 8));
        Add("length_grapheme(varchar) bigint", v => SqlValue.Int(new StringInfo(v[0].AsString).LengthInTextElements));
        Add("left_grapheme(varchar,bigint) varchar", v => SqlValue.Str(Graphemes(v[0].AsString, 1, v[1].Bits >= 0 ? v[1].Bits : Math.Max(0, new StringInfo(v[0].AsString).LengthInTextElements + v[1].Bits))));
        Add("right_grapheme(varchar,bigint) varchar", v => SqlValue.Str(Graphemes(v[0].AsString, v[1].Bits >= 0 ? Math.Max(1, new StringInfo(v[0].AsString).LengthInTextElements - v[1].Bits + 1) : 1 - v[1].Bits, null)));
        Add("substring_grapheme(varchar,bigint|bigint) varchar", v => SqlValue.Str(Graphemes(v[0].AsString, v[1].Bits, v.Length == 3 ? v[2].Bits : null)));
        Add("reverse(varchar) varchar", v => { var info = StringInfo.GetTextElementEnumerator(v[0].AsString); var parts = new List<string>(); while (info.MoveNext()) parts.Add(info.GetTextElement()); parts.Reverse(); return SqlValue.Str(string.Concat(parts)); });
        Add("repeat(varchar,bigint) varchar", v => SqlValue.Str(string.Concat(Enumerable.Repeat(v[0].AsString, (int)Math.Clamp(v[1].Bits, 0, int.MaxValue)))));
        Add("repeat(blob,bigint) blob", v => SqlValue.Bytes([.. Enumerable.Repeat(v[0].AsBytes, (int)Math.Clamp(v[1].Bits, 0, int.MaxValue)).SelectMany(x => x)]));
        Add("lpad(varchar,integer,varchar) varchar", v => Padded(v, true));
        Add("rpad(varchar,integer,varchar) varchar", v => Padded(v, false));
        Add("concat_ws(varchar,...any) varchar", (c, v, t) => v[0].IsNull ? SqlValue.Null : SqlValue.Str(string.Join(v[0].AsString, v.Select((x, i) => (X: x, T: t[i])).Skip(1).Where(p => !p.X.IsNull).Select(p => DuckDbText.Write(p.X, p.T, c.Zone)))), false);
        Add("overlay(varchar,varchar,bigint|bigint) varchar", v =>
        {
            string s = v[0].AsString, by = v[1].AsString;
            long from = v[2].Bits, length = v.Length == 4 ? v[3].Bits : Count(by);
            return SqlValue.Str((from > 1 ? Part(s, 1, from - 1) : "") + by + (from + length <= Count(s) ? Part(s, Math.Max(1, from + length), null) : ""));
        });
        Add("translate(varchar,varchar,varchar) varchar", v =>
        {
            Rune[] from = [.. v[1].AsString.EnumerateRunes()], to = [.. v[2].AsString.EnumerateRunes()];
            var sb = new StringBuilder();
            foreach (var r in v[0].AsString.EnumerateRunes()) { var at = Array.IndexOf(from, r); if (at < 0) sb.Append(r.ToString()); else if (at < to.Length) sb.Append(to[at].ToString()); }
            return SqlValue.Str(sb.ToString());
        });
        Add("strip_accents(varchar) varchar", v => SqlValue.Str(string.Concat(v[0].AsString.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Normalize(NormalizationForm.FormC)));
        Add("nfc_normalize(varchar) varchar", v => SqlValue.Str(v[0].AsString.Normalize(NormalizationForm.FormC)));

        // ---- Regular expressions
        Add("regexp_replace(varchar,varchar,varchar|varchar) varchar", v =>
        {
            var flags = v.Length == 4 ? v[3].AsString : null;
            var to = Regex.Replace(v[2].AsString.Replace("$", "$$"), @"\\(\d|\\)", m => m.Value == "\\\\" ? "\\" : m.Value == "\\0" ? "$0" : $"${{{m.Value[1]}}}");
            // Nothing right after something is not found again
            var end = -1;
            return SqlValue.Str(DuckDbText.Expression(v[1].AsString, flags).Replace(v[0].AsString, m => { var again = m.Length == 0 && m.Index == end; if (m.Length > 0) end = m.Index + m.Length; return again ? "" : m.Result(to); }, flags?.Contains('g') == true ? -1 : 1));
        });
        Add("regexp_extract(varchar,varchar|integer,varchar) varchar", v => DuckDbText.Expression(v[1].AsString, v.Length == 4 ? v[3].AsString : null).Match(v[0].AsString) is { Success: true } m ? SqlValue.Str(m.Groups[v.Length > 2 ? (int)v[2].Bits : 0].Value) : SqlValue.Str(""));
        Add("regexp_extract_all(varchar,varchar|integer,varchar) varchar[]", v => Strings(DuckDbText.Expression(v[1].AsString, v.Length == 4 ? v[3].AsString : null).Matches(v[0].AsString).Select(m => m.Groups[v.Length > 2 ? (int)v[2].Bits : 0].Value)));
        Add("regexp_escape(varchar) varchar", v => SqlValue.Str(string.Concat(v[0].AsString.Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c > 127 ? c.ToString() : "\\" + c))));

        // ---- Codes
        Add("ascii ord unicode(varchar) integer", v => SqlValue.Int(v[0].AsString.Length == 0 ? 0 : Rune.GetRuneAt(v[0].AsString, 0).Value));
        Add("chr(integer) varchar", v => Rune.IsValid((int)v[0].Bits) ? SqlValue.Str(new Rune((int)v[0].Bits).ToString()) : throw Invalid($"Invalid UTF8 Codepoint {v[0].Bits}"));
        Add("hex to_hex(varchar) varchar", v => SqlValue.Str(System.Convert.ToHexString(Encoding.UTF8.GetBytes(v[0].AsString))));
        Add("hex to_hex(blob) varchar", v => SqlValue.Str(System.Convert.ToHexString(v[0].AsBytes)));
        Add("bin to_binary(varchar) varchar", v => SqlValue.Str(string.Concat(Encoding.UTF8.GetBytes(v[0].AsString).Select(b => System.Convert.ToString(b, 2).PadLeft(8, '0')))));
        Add("bin to_binary(blob) varchar", v => SqlValue.Str(string.Concat(v[0].AsBytes.Select(b => System.Convert.ToString(b, 2).PadLeft(8, '0')))));
        foreach (var t in new[] { "bigint", "ubigint", "hugeint" })
        {
            Add($"hex to_hex({t}) varchar", v => SqlValue.Str(Based(Unsigned(v[0]), 16)));
            Add($"bin to_binary({t}) varchar", v => SqlValue.Str(Based(Unsigned(v[0]), 2)));
        }
        Add("unhex from_hex(varchar) blob", v =>
        {
            var s = v[0].AsString;
            foreach (var c in s) if (!char.IsAsciiHexDigit(c)) throw Invalid($"Invalid input for hex digit: {c}");
            return SqlValue.Bytes(System.Convert.FromHexString(s.Length % 2 == 0 ? s : "0" + s));
        });
        Add("unbin from_binary(varchar) blob", v =>
        {
            var s = v[0].AsString;
            foreach (var c in s) if (c is not ('0' or '1')) throw Invalid($"Invalid input for binary digit: {c}");
            s = s.PadLeft((s.Length + 7) / 8 * 8, '0');
            return SqlValue.Bytes([.. Enumerable.Range(0, s.Length / 8).Select(i => System.Convert.ToByte(s.Substring(i * 8, 8), 2))]);
        });
        Add("to_base(bigint,integer|integer) varchar", v =>
        {
            if (v[0].Bits < 0) throw Invalid("'to_base' number must be greater than or equal to 0");
            if (v[1].Bits is < 2 or > 36) throw Invalid("'to_base' radix must be between 2 and 36");
            return SqlValue.Str(Based((UInt128)v[0].Bits, (int)v[1].Bits).PadLeft(v.Length == 3 ? (int)v[2].Bits : 0, '0'));
        });
        Hash("md5", MD5.HashData); Hash("sha1", SHA1.HashData); Hash("sha256", SHA256.HashData);
        Add("base64 to_base64(blob) varchar", v => SqlValue.Str(System.Convert.ToBase64String(v[0].AsBytes)));
        Add("from_base64(varchar) blob", v => { try { return SqlValue.Bytes(System.Convert.FromBase64String(v[0].AsString)); } catch (FormatException) { throw Err.Make("22018", $"Conversion Error: Could not decode string \"{v[0].AsString}\" as base64"); } });
        Add("encode(varchar) blob", v => SqlValue.Bytes(Encoding.UTF8.GetBytes(v[0].AsString)));
        Add("decode(blob) varchar", v => { try { return SqlValue.Str(new UTF8Encoding(false, true).GetString(v[0].AsBytes)); } catch (DecoderFallbackException) { throw Err.Make("22021", "Conversion Error: Failure in decode: could not convert blob to UTF8 string, the blob contained invalid UTF8 characters"); } });
        Add("url_encode(varchar) varchar", v => SqlValue.Str(Uri.EscapeDataString(v[0].AsString)));
        Add("url_decode(varchar) varchar", v => SqlValue.Str(Uri.UnescapeDataString(v[0].AsString)));

        // ---- How alike two strings are
        Add("levenshtein editdist3(varchar,varchar) bigint", v => SqlValue.Int(Distance(v[0].AsString, v[1].AsString, false)));
        Add("damerau_levenshtein(varchar,varchar) bigint", v => SqlValue.Int(Distance(v[0].AsString, v[1].AsString, true)));
        Add("hamming mismatches(varchar,varchar) bigint", v => v[0].AsString.Length == v[1].AsString.Length ? SqlValue.Int(v[0].AsString.Where((c, i) => c != v[1].AsString[i]).Count()) : throw Invalid("Mismatch Function: Strings must be of equal length!"));
        Add("jaccard(varchar,varchar) double", v =>
        {
            if (v[0].AsString.Length == 0 || v[1].AsString.Length == 0) throw Invalid("Jaccard Function: An argument too short!");
            HashSet<char> a = [.. v[0].AsString], b = [.. v[1].AsString];
            double both = a.Count(b.Contains);
            return SqlValue.DblHigh(both / (a.Count + b.Count - both));
        });
        Add("jaro_similarity(varchar,varchar|double) double", v => SqlValue.DblHigh(Jaro(v[0].AsString, v[1].AsString) is var j && v.Length == 3 && j < v[2].AsDouble ? 0 : j));
        Add("jaro_winkler_similarity(varchar,varchar|double) double", v =>
        {
            string a = v[0].AsString, b = v[1].AsString;
            var (j, same) = (Jaro(a, b), 0);
            while (same < Math.Min(4, Math.Min(a.Length, b.Length)) && a[same] == b[same]) same++;
            if (j > 0.7) j += same * 0.1 * (1 - j);
            return SqlValue.DblHigh(v.Length == 3 && j < v[2].AsDouble ? 0 : j);
        });

        // ---- For people to read
        Add("bar(double,double,double|double) varchar", v =>
        {
            double x = v[0].AsDouble, low = v[1].AsDouble, high = v[2].AsDouble, width = v.Length == 4 ? v[3].AsDouble : 80;
            if (!(high > low)) throw Invalid("Max bar value must be > min value");
            if (width is < 1 or > 1000) throw Invalid("Max bar width must be >= 1 and <= 1000");
            var eighths = (int)(Math.Clamp((x - low) / (high - low), 0, 1) * width * 8);
            var s = new string('█', eighths / 8) + (eighths % 8 == 0 ? "" : "▏▎▍▌▋▊▉"[eighths % 8 - 1].ToString());
            return SqlValue.Str(s.PadRight((int)width));
        });
        Add("format_bytes formatreadablesize(bigint) varchar", v => SqlValue.Str(Size(v[0].Bits, 1024, ["KiB", "MiB", "GiB", "TiB", "PiB"])));
        Add("formatreadabledecimalsize(bigint) varchar", v => SqlValue.Str(Size(v[0].Bits, 1000, ["kB", "MB", "GB", "TB", "PB"])));
        Add("parse_path(varchar|varchar) varchar[]", v => Strings(Pieces(v, 1)));
        Add("parse_filename(varchar|boolean,varchar) varchar", v =>
        {
            var name = Pieces(v, 2) is { Count: > 0 } p ? p[^1] : "";
            return SqlValue.Str(v.Length > 1 && v[1].IsTrue && name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : name);
        });
        Add("parse_filename(varchar,varchar) varchar", v => SqlValue.Str(Pieces(v, 1) is { Count: > 0 } p ? p[^1] : ""));
        Add("parse_dirname(varchar|varchar) varchar", v => SqlValue.Str(Pieces(v, 1) is { Count: > 1 } p ? p[0] : ""));
        Add("parse_dirpath(varchar|varchar) varchar", v => { var s = v[0].AsString; var at = s.LastIndexOfAny(Separators(v, 1)); return SqlValue.Str(at < 0 ? "" : at == 0 ? s[..1] : s[..at]); });
        Add("printf(varchar,...any) varchar", (c, v, t) => SqlValue.Str(Printf(v, t, c)));
        Add("format(varchar,...any) varchar", (c, v, t) => SqlValue.Str(Format(v, t, c)));
        Add("printf format(varchar) varchar", (c, v, t) => SqlValue.Str(v[0].AsString.Contains('{') || v[0].AsString.Contains('}') ? Format(v, t, c) : Printf(v, t, c)));

        // ---- BIT
        Add("bitstring(varchar,integer) bit", v => DuckDbText.Read(v[0].AsString, DuckDbText.Bit, null) is var b && b.AsString.Length <= v[1].Bits ? SqlValue.Str(b.AsString.PadLeft((int)v[1].Bits, '0')) : throw Invalid("Length must be equal or larger than input string"));
        Add("bitstring(bit,integer) bit", v => v[0].AsString.Length <= v[1].Bits ? SqlValue.Str(v[0].AsString.PadLeft((int)v[1].Bits, '0')) : throw Invalid("Length must be equal or larger than input string"));
        Add("get_bit(bit,integer) integer", v => SqlValue.Int(v[0].AsString[Bit(v)] - '0'));
        Add("set_bit(bit,integer,integer) bit", v => v[2].Bits is 0 or 1 ? SqlValue.Str(v[0].AsString[..Bit(v)] + v[2].Bits + v[0].AsString[(Bit(v) + 1)..]) : throw Invalid("The new bit must be 1 or 0"));
        Add("bit_position(bit,bit) integer", v => SqlValue.Int(v[1].AsString.IndexOf(v[0].AsString, StringComparison.Ordinal) + 1));
        Add("bit_count(bit) bigint", v => SqlValue.Int(v[0].AsString.Count(c => c == '1')));
        Add("&(bit,bit) bit", v => Both(v, "AND", (a, b) => a & b));
        Add("|(bit,bit) bit", v => Both(v, "OR", (a, b) => a | b));
        Add("xor(bit,bit) bit", v => Both(v, "XOR", (a, b) => a ^ b));
        Add("~(bit) bit", v => SqlValue.Str(string.Concat(v[0].AsString.Select(c => c == '1' ? '0' : '1'))));
        Add("<<(bit,integer) bit", v => v[0].AsString is var s && v[1].Bits is >= 0 and var n ? SqlValue.Str(n >= s.Length ? new string('0', s.Length) : s[(int)n..].PadRight(s.Length, '0')) : throw Err.Make("22003", $"Out of Range Error: Cannot left-shift by negative number {v[1].Bits}"));
        Add(">>(bit,integer) bit", v => v[0].AsString is var s && v[1].Bits is >= 0 and var n ? SqlValue.Str(n >= s.Length ? new string('0', s.Length) : s[..^(int)n].PadLeft(s.Length, '0')) : throw Err.Make("22003", $"Out of Range Error: Cannot right-shift by negative number {v[1].Bits}"));

        // ---- Numbers
        foreach (var t in new[] { "tinyint", "smallint", "integer", "bigint", "hugeint" }) Add($"bit_count({t}) tinyint", v => SqlValue.Int((long)Int128.PopCount((Int128)v[0].AsDecimal) - (v[0].AsDecimal < 0 ? t switch { "tinyint" => 120, "smallint" => 112, "integer" => 96, "bigint" => 64, _ => 0 } : 0)));
        Add("even(double) double", v => SqlValue.DblHigh(v[0].AsDouble is var d && d >= 0 ? Math.Ceiling(d / 2) * 2 : Math.Floor(d / 2) * 2));
        foreach (var t in new[] { "bigint", "hugeint" })
        {
            Add($"gcd greatest_common_divisor({t},{t}) {t}", v => Whole(Gcd(v[0].AsDecimal, v[1].AsDecimal), v[0].Kind));
            Add($"lcm least_common_multiple({t},{t}) {t}", v => Whole(Gcd(v[0].AsDecimal, v[1].AsDecimal) is var g && g == 0 ? 0 : Math.Abs(v[0].AsDecimal / g * v[1].AsDecimal), v[0].Kind));
        }
        Add("gamma(double) double", v => SqlValue.DblHigh(v[0].AsDouble == 0 ? throw Err.Make("22003", "Out of Range Error: cannot take gamma of zero") : Gamma(v[0].AsDouble)));
        Add("lgamma(double) double", v => SqlValue.DblHigh(v[0].AsDouble == 0 ? throw Err.Make("22003", "Out of Range Error: cannot take log gamma of zero") : LogGamma(v[0].AsDouble)));
        Add("nextafter(double,double) double", v => SqlValue.DblHigh(v[1].AsDouble > v[0].AsDouble ? Math.BitIncrement(v[0].AsDouble) : v[1].AsDouble < v[0].AsDouble ? Math.BitDecrement(v[0].AsDouble) : v[0].AsDouble));
        Add("signbit(double) boolean", v => SqlValue.Bool(double.IsNegative(v[0].AsDouble) && !double.IsNaN(v[0].AsDouble)));
        Add("equi_width_bins(bigint,bigint,bigint,boolean) bigint[]", v => SqlValue.Array([.. Bins(v[0].Bits, v[1].Bits, v[2].Bits, v[3].IsTrue, true).Select(d => (long)d).Distinct().Select(SqlValue.Int)]));
        Add("equi_width_bins(date,date,bigint,boolean) date[]", v => SqlValue.Array([.. Bins(v[0].Bits, v[1].Bits, v[2].Bits, false, true).Select(d => SqlValue.Date(DateOnly.FromDayNumber((int)Math.Floor(d)))).Distinct()]));
        Add("equi_width_bins(double,double,bigint,boolean) double[]", v =>
        {
            double low = v[0].AsDouble, high = v[1].AsDouble;
            if (!v[3].IsTrue)
            {
                Bins(0, high < low ? -1 : 1, v[2].Bits, false, false);
                var (step, ends) = ((high - low) / v[2].Bits, new List<SqlValue>());
                for (var d = high; d > low && ends.Count < v[2].Bits; d -= step) ends.Insert(0, SqlValue.Dbl(d));
                return SqlValue.Array([.. ends]);
            }
            return SqlValue.Array([.. Bins((decimal)low, (decimal)high, v[2].Bits, true, false).Select(d => SqlValue.Dbl((double)d))]);
        });

        // The upper ends of bins of equal width. Nice ones are 1, 2 or 5 times a power of ten wide
        static List<decimal> Bins(decimal low, decimal high, long n, bool nice, bool whole)
        {
            if (n < 1) throw Invalid("Invalid input for bin function - there must be > 0 bins");
            if (high < low) throw Invalid("Invalid input for bin function - max value is smaller than min value");
            if (whole && high - low < n) return [.. Enumerable.Range(0, (int)(high - low) + 1).Select(i => low + i)];
            var step = (high - low) / n;
            if (nice && step > 0)
            {
                var power = 1m;
                while (power > step) power /= 10;
                while (power * 10 <= step) power *= 10;
                step = power * ((step / power) switch { < 1.5m => 1, < 3 => 2, < 7.5m => 5, _ => 10 });
                (high, low, n) = (Math.Ceiling(high / step) * step, Math.Floor(low / step) * step, n * 2);
            }
            var ends = new List<decimal>();
            for (var d = high; d > low && ends.Count < n; d -= step) ends.Insert(0, d);
            return ends;
        }

        static string Graphemes(string s, long from, long? length)
        {
            var info = new StringInfo(s);
            long count = info.LengthInTextElements;
            if (from < 0) from = count + from + 1;
            var to = length == null ? count : Math.Min(count, from + length.Value - 1);
            from = Math.Max(1, from);
            return to < from ? "" : info.SubstringByTextElements((int)from - 1, (int)(to - from + 1));
        }
        static SqlValue Padded(SqlValue[] v, bool left)
        {
            var (s, size, by) = (v[0].AsString, v[1].Bits, v[2].AsString);
            long n = Count(s);
            if (size <= n) return SqlValue.Str(size <= 0 ? "" : Part(s, 1, size));
            if (by.Length == 0) throw Invalid($"Insufficient padding in {(left ? "LPAD" : "RPAD")}.");
            var fill = Part(string.Concat(Enumerable.Repeat(by, (int)((size - n) / Count(by) + 1))), 1, size - n);
            return SqlValue.Str(left ? fill + s : s + fill);
        }
        static UInt128 Unsigned(SqlValue x) => x.Kind == Kind.Integer ? unchecked((ulong)x.Bits) : x.AsDecimal >= 0 ? (UInt128)x.AsDecimal : unchecked((UInt128)(Int128)x.AsDecimal);
        static string Based(UInt128 n, int radix)
        {
            if (n == 0) return "0";
            var sb = new StringBuilder();
            for (; n > 0; n /= (uint)radix) sb.Insert(0, "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"[(int)(n % (uint)radix)]);
            return sb.ToString();
        }
        static void Hash(string name, Func<byte[], byte[]> f)
        {
            Add($"{name}(varchar) varchar", v => SqlValue.Str(System.Convert.ToHexStringLower(f(Encoding.UTF8.GetBytes(v[0].AsString)))));
            Add($"{name}(blob) varchar", v => SqlValue.Str(System.Convert.ToHexStringLower(f(v[0].AsBytes))));
        }
        static int Distance(string a, string b, bool swaps)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (var j = 0; j <= b.Length; j++) d[0, j] = j;
            for (var i = 1; i <= a.Length; i++)
                for (var j = 1; j <= b.Length; j++)
                {
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                    if (swaps && i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            return d[a.Length, b.Length];
        }
        static double Jaro(string a, string b)
        {
            if (a.Length == 0 && b.Length == 0) return 1;
            if (a.Length == 0 || b.Length == 0) return 0;
            var reach = Math.Max(0, Math.Max(a.Length, b.Length) / 2 - 1);
            var (x, y, same) = (new bool[a.Length], new bool[b.Length], 0);
            for (var i = 0; i < a.Length; i++)
                for (var j = Math.Max(0, i - reach); j < Math.Min(b.Length, i + reach + 1); j++)
                    if (!y[j] && a[i] == b[j]) { x[i] = y[j] = true; same++; break; }
            if (same == 0) return 0;
            var (moved, k) = (0, 0);
            for (var i = 0; i < a.Length; i++) if (x[i]) { while (!y[k]) k++; if (a[i] != b[k++]) moved++; }
            return ((double)same / a.Length + (double)same / b.Length + (same - moved / 2.0) / same) / 3;
        }
        static string Size(long bytes, int step, string[] units)
        {
            var n = Math.Abs((double)bytes);
            if (n < step) return $"{bytes} byte{(Math.Abs(bytes) == 1 ? "" : "s")}";
            var i = -1;
            while (n >= step && i < units.Length - 1) { n /= step; i++; }
            return (bytes < 0 ? "-" : "") + (Math.Floor(n * 10) / 10).ToString("0.0", Inv) + " " + units[i];
        }
        static char[] Separators(SqlValue[] v, int at) => v.Length <= at ? ['/'] : v[at].AsString switch { "system" => [Path.DirectorySeparatorChar], "both_slash" => ['/', '\\'], "forward_slash" => ['/'], "backslash" => ['\\'], _ => ['/'] };
        static List<string> Pieces(SqlValue[] v, int at)
        {
            var (s, by) = (v[0].AsString, Separators(v, at));
            List<string> parts = [.. s.Split(by, StringSplitOptions.RemoveEmptyEntries)];
            if (s.Length > 0 && by.Contains(s[0])) parts.Insert(0, s[..1]);
            return parts;
        }
        static int Bit(SqlValue[] v) => v[1].Bits >= 0 && v[1].Bits < v[0].AsString.Length ? (int)v[1].Bits : throw Err.Make("22003", $"Out of Range Error: bit index {v[1].Bits} out of valid range (0..{v[0].AsString.Length - 1})");
        static SqlValue Both(SqlValue[] v, string what, Func<int, int, int> f) => v[0].AsString.Length == v[1].AsString.Length ? SqlValue.Str(string.Concat(v[0].AsString.Zip(v[1].AsString, (a, b) => (char)(f(a - '0', b - '0') + '0')))) : throw Invalid($"Cannot {what} bit strings of different sizes");
        static SqlValue Whole(decimal d, Kind like) => like == Kind.Integer ? SqlValue.Int((long)d) : SqlValue.Dec(d);
        static decimal Gcd(decimal a, decimal b) { (a, b) = (Math.Abs(a), Math.Abs(b)); while (b != 0) (a, b) = (b, a % b); return a; }
    }

    // Lanczos
    private static readonly double[] Terms = [0.99999999999980993, 676.5203681218851, -1259.1392167224028, 771.32342877765313, -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7];

    private static double Gamma(double x)
    {
        if (x == Math.Floor(x) && x is > 0 and < 171) { var f = 1.0; for (var i = 2; i < x; i++) f *= i; return f; }
        if (x < 0.5) return Math.PI / (Math.Sin(Math.PI * x) * Gamma(1 - x));
        x--;
        var (a, t) = (Terms[0], x + 7.5);
        for (var i = 1; i < 9; i++) a += Terms[i] / (x + i);
        return Math.Sqrt(2 * Math.PI) * Math.Pow(t, x + 0.5) * Math.Exp(-t) * a;
    }

    private static double LogGamma(double x)
    {
        if (x is > 0 and < 100) return Math.Log(Math.Abs(Gamma(x)));
        if (x < 0.5) return Math.Log(Math.PI / Math.Abs(Math.Sin(Math.PI * x))) - LogGamma(1 - x);
        x--;
        var (a, t) = (Terms[0], x + 7.5);
        for (var i = 1; i < 9; i++) a += Terms[i] / (x + i);
        return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(a);
    }

    // ---- printf and format

    private static string Printf(SqlValue[] v, SqlType[] t, Ctx c)
    {
        var (format, sb, next) = (v[0].AsString, new StringBuilder(), 1);
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%') { sb.Append(format[i]); continue; }
            if (++i < format.Length && format[i] == '%') { sb.Append('%'); continue; }
            var (left, zero, sign, other, group) = (false, false, "", false, '\0');
            for (; i < format.Length && "-0+ #,'_".Contains(format[i]); i++)
                switch (format[i]) { case '-': left = true; break; case '0': zero = true; break; case '+': sign = "+"; break; case ' ': sign = " "; break; case '#': other = true; break; case '_': group = '_'; break; default: group = ','; break; }
            int width = 0, digits = -1;
            while (i < format.Length && char.IsAsciiDigit(format[i])) width = width * 10 + format[i++] - '0';
            if (i < format.Length && format[i] == '.') for (i++, digits = 0; i < format.Length && char.IsAsciiDigit(format[i]); i++) digits = digits * 10 + format[i] - '0';
            while (i < format.Length && format[i] is 'l' or 'h') i++;
            if (i >= format.Length) throw Invalid("invalid format string");
            if (next >= v.Length) throw Invalid($"Argument index \"{next - 1}\" out of range");
            sb.Append(One(v[next], t[next], c, format[i], left ? '<' : '>', zero && !left ? '0' : ' ', sign, other, group, width, digits, zero && !left));
            next++;
        }
        return sb.ToString();
    }

    private static string Format(SqlValue[] v, SqlType[] t, Ctx c)
    {
        var (format, sb, next) = (v[0].AsString, new StringBuilder(), 0);
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] == '{' && i + 1 < format.Length && format[i + 1] == '{') { sb.Append('{'); i++; continue; }
            if (format[i] == '}') { if (i + 1 < format.Length && format[i + 1] == '}') i++; sb.Append('}'); continue; }
            if (format[i] != '{') { sb.Append(format[i]); continue; }
            var end = format.IndexOf('}', i);
            if (end < 0) throw Invalid("invalid format string");
            var inside = format[(i + 1)..end];
            i = end;
            var colon = inside.IndexOf(':');
            var (which, how) = colon < 0 ? (inside, "") : (inside[..colon], inside[(colon + 1)..]);
            var index = which.Length == 0 ? next++ : int.TryParse(which, NumberStyles.None, Inv, out var n) ? n : throw Invalid("Argument with name \"" + which + "\" not found, did you mean it as a positional argument?");
            if (index + 1 >= v.Length) throw Invalid($"Argument index \"{index}\" out of range");
            var (at, fill, align) = (0, ' ', '\0');
            if (how.Length > 1 && how[1] is '<' or '>' or '^') (fill, align, at) = (how[0], how[1], 2);
            else if (how.Length > 0 && how[0] is '<' or '>' or '^') (align, at) = (how[0], 1);
            var (sign, other, zero, width, digits, group) = ("", false, false, 0, -1, '\0');
            if (at < how.Length && how[at] is '+' or '-' or ' ') { sign = how[at] == '-' ? "" : how[at].ToString(); at++; }
            if (at < how.Length && how[at] == '#') { other = true; at++; }
            if (at < how.Length && how[at] == '0') { zero = true; at++; }
            while (at < how.Length && char.IsAsciiDigit(how[at])) width = width * 10 + how[at++] - '0';
            if (at < how.Length && how[at] is ',' or '_' or '\'') group = how[at++] == '\'' ? ',' : how[at - 1];
            if (at < how.Length && how[at] == 't' && at + 1 < how.Length) { group = how[at + 1]; at += 2; }
            if (at < how.Length && how[at] == '.') for (at++, digits = 0; at < how.Length && char.IsAsciiDigit(how[at]); at++) digits = digits * 10 + how[at] - '0';
            sb.Append(One(v[index + 1], t[index + 1], c, at < how.Length ? how[at] : '\0', align, zero && align == '\0' ? '0' : fill, sign, other, group, width, digits, zero && align == '\0'));
        }
        return sb.ToString();
    }

    private static string One(SqlValue x, SqlType t, Ctx c, char type, char align, char fill, string sign, bool other, char group, int width, int digits, bool zero)
    {
        string body, before = "";
        if (DuckDbText.IsWhole(t) && type is not ('e' or 'E' or 'f' or 'F' or 'g' or 'G' or 's'))
        {
            var n = (BigInteger)x.AsDecimal;
            before = n < 0 ? "-" : sign;
            n = BigInteger.Abs(n);
            body = type switch
            {
                '\0' or 'd' or 'i' or 'u' or 'n' => Grouped(n.ToString(Inv), group), 'x' => (other ? "0x" : "") + Bits(n, 16).ToLowerInvariant(), 'X' => (other ? "0X" : "") + Bits(n, 16), 'o' => Bits(n, 8), 'b' or 'B' => (other ? "0b" : "") + Bits(n, 2), 'c' => ((char)(int)n).ToString(),
                _ => throw Invalid($"Invalid type specifier \"{type}\" for formatting a value of type int")
            };
            if (digits >= 0) body = body.PadLeft(digits, '0');
        }
        else if (t.IsNumber)
        {
            if (type is 's' && DuckDbText.IsWhole(t)) { body = DuckDbText.Write(x, t, c.Zone); return Aligned(); }
            var d = x.AsDouble;
            before = double.IsNegative(d) ? "-" : sign;
            d = Math.Abs(d);
            body = type switch
            {
                '\0' when digits < 0 => double.IsFinite(d) ? DuckDbText.Double(d, false) : d.ToString(Inv).ToLowerInvariant(),
                'f' or 'F' => Grouped(d.ToString("F" + (digits < 0 ? 6 : digits), Inv), group),
                'e' or 'E' => d.ToString((digits == 0 ? "0" : "0." + new string('0', digits < 0 ? 6 : digits)) + type + "+00", Inv),
                '\0' or 'g' or 'G' => d.ToString("G" + (digits < 0 ? 6 : Math.Max(1, digits)), Inv).ToLowerInvariant(),
                _ => throw Invalid($"Invalid type specifier \"{type}\" for formatting a value of type float")
            };
            if (type == '\0' && digits < 0 && group != '\0') body = Grouped(body, group);
        }
        else
        {
            if (type is not ('\0' or 's')) throw Invalid($"Invalid type specifier \"{type}\" for formatting a value of type string");
            body = DuckDbText.Write(x, t, c.Zone);
            if (digits >= 0) body = Part(body, 1, digits);
            if (align == '\0') align = '<';
            if (zero) (fill, zero) = (' ', false);
        }
        return Aligned();

        string Aligned()
        {
            var missing = width - Count(body) - before.Length;
            if (missing <= 0) return before + body;
            if (zero) return before + new string('0', missing) + body;
            return align switch { '<' => before + body + new string(fill, missing), '^' => new string(fill, missing / 2) + before + body + new string(fill, missing - missing / 2), _ => new string(fill, missing) + before + body };
        }

        static string Bits(BigInteger n, int radix)
        {
            var sb = new StringBuilder();
            do { sb.Insert(0, "0123456789ABCDEF"[(int)(n % radix)]); n /= radix; } while (n > 0);
            return sb.ToString();
        }

        static string Grouped(string s, char by)
        {
            if (by == '\0') return s;
            var dot = s.IndexOf('.');
            var (whole, rest) = dot < 0 ? (s, "") : (s[..dot], s[dot..]);
            for (var i = whole.Length - 3; i > 0; i -= 3) whole = whole.Insert(i, by.ToString());
            return whole + rest;
        }
    }

    private static X? More(Binder b, FunctionExpr f, string name, X[] a)
    {
        switch (f.Name)
        {
            case "REGEXP_EXTRACT" when a.Length is 3 or 4 && a[2] is XConst { Type.Element: not null, Value: { IsNull: false } names }:
            {
                string[] of = [.. names.AsArray.Select(n => n.AsString)];
                return Binder.FoldedDuck(new XCall("REGEXP_EXTRACT " + string.Join(' ', of), DuckDbText.StructOf(of.Select(n => new Col(n, SqlType.VarChar))), [b.ToDuck(a[0], SqlType.VarChar), b.ToDuck(a[1], SqlType.VarChar)], (_, v) =>
                {
                    var m = DuckDbText.Expression(v[1].AsString).Match(v[0].AsString);
                    return SqlValue.Array([.. of.Select((_, i) => SqlValue.Str(m.Success ? m.Groups[i + 1].Value : ""))]);
                }));
            }
            case "IF" when a.Length == 3:
            {
                var values = Together(b, [a[1], a[2]], f.Pos, "CASE expression", out var type);
                return new XCase([(b.TruthDuck(a[0]), values[0])], values[1], type);
            }
            case "NVL" when a.Length == 2: { var all = Together(b, a, f.Pos, "COALESCE operator", out var type); return new XCoalesce(all, type); }
            case "TRY" when a.Length == 1:
                if (a[0].Volatile) throw Err.Make("42601", "Binder Error: TRY can not be used in combination with a volatile function", f.Pos);
                return new XOrNull(a[0]);
            case "ERROR" when a.Length == 1: return new XCall("ERROR", SqlType.Null, [b.ToDuck(a[0], SqlType.VarChar)], (_, v) => throw Invalid(v[0].AsString), true, true);
            case "ALIAS" when a.Length == 1: return new XConst(SqlValue.Str(DuckDbWriter.Write(f.Args[0])), SqlType.VarChar);
            case "PG_TYPEOF" when a.Length == 1: return new XConst(SqlValue.Str(DuckDbText.NameOf(DuckDbText.Plain(a[0].Type)).ToLowerInvariant()), SqlType.VarChar);
            case "HASH" when a.Length > 0:
            {
                a = Array.ConvertAll(a, x => b.ToDuck(x, DuckDbText.Plain(x.Type)));
                var types = Array.ConvertAll(a, x => x.Type);
                return Binder.FoldedDuck(new XCall("HASH", DuckDbText.Ubigint, a, (_, v) => SqlValue.Dec(BitConverter.ToUInt64(MD5.HashData(Encoding.UTF8.GetBytes(string.Join('\0', v.Select((x, i) => x.IsNull ? "\u0001" : DuckDbText.Write(x, types[i], null))))))), false));
            }
            case "CAST_TO_TYPE" when a.Length == 2: return b.ToDuck(a[0], DuckDbText.Plain(a[1].Type), true);
            case "CONSTANT_OR_NULL" when a.Length > 1: return Binder.FoldedDuck(new XCall(f.Name, DuckDbText.Plain(a[0].Type), [b.ToDuck(a[0], DuckDbText.Plain(a[0].Type)), .. a[1..]], (_, v) => v[0]));
            case "CAN_CAST_IMPLICITLY" when a.Length == 2: return new XConst(SqlValue.Bool(Cost(a[0].Type, a[1].Type) >= 0), SqlType.Boolean);
            case "UUID_EXTRACT_VERSION" when a.Length == 1: return Binder.FoldedDuck(new XCall(f.Name, DuckDbText.Uinteger, [b.ToDuck(a[0], SqlType.Uuid)], (_, v) => SqlValue.Int(v[0].AsGuid.Version)));
            case "UUID_EXTRACT_TIMESTAMP" when a.Length == 1:
                return new XCall(f.Name, DuckDbText.TimestampTz, [b.ToDuck(a[0], SqlType.Uuid)], (_, v) => v[0].AsGuid is { Version: 7 } g ? SqlValue.TimestampTz(Epoch + long.Parse(g.ToString("N")[..12], NumberStyles.HexNumber, Inv) * 10000, 0) : throw Invalid("Given UUID is with version " + v[0].AsGuid.Version + ", not version 7."));
        }
        return null;
    }
}

/// <summary>TRY(x): NULL where x fails.</summary>
internal sealed class XOrNull : X
{
    private readonly X _x;
    public XOrNull(X x) => (_x, Type, Slots, Volatile, HasSubquery) = (x, x.Type, x.Slots, x.Volatile, x.HasSubquery);
    public override SqlValue Eval(Ctx c) { try { return _x.Eval(c); } catch (DnpDbException ex) when (ex.SqlState is not ("57014" or "HYT00" or "40001")) { return SqlValue.Null; } }
    public override string ToString() => $"TRY({_x})";
}
