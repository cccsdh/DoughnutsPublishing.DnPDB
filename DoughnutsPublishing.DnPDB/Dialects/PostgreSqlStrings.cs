using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class PostgreSqlFunctions
{
    private static void Strings()
    {
        foreach (var name in new[] { "length", "char_length", "character_length" }) Add(name + "(text) int", v => N(v[0].AsString.Length));
        Add("length(bytea) int", v => N(v[0].AsBytes.Length));
        Add("octet_length(text) int", v => N(Encoding.UTF8.GetByteCount(v[0].AsString)));
        Add("octet_length(bytea) int", v => N(v[0].AsBytes.Length));
        Add("bit_length(text) int", v => N(Encoding.UTF8.GetByteCount(v[0].AsString) * 8));
        Add("upper(text) text", v => S(v[0].AsString.ToUpperInvariant()));
        Add("lower(text) text", v => S(v[0].AsString.ToLowerInvariant()));
        Add("initcap(text) text", v =>
        {
            var s = v[0].AsString.ToCharArray();
            for (var i = 0; i < s.Length; i++) s[i] = i > 0 && char.IsLetterOrDigit(s[i - 1]) ? char.ToLowerInvariant(s[i]) : char.ToUpperInvariant(s[i]);
            return S(new string(s));
        });
        foreach (var name in new[] { "btrim", "ltrim", "rtrim" }) Add(name + "(text|text) text", v =>
        {
            var chars = v.Length > 1 ? v[1].AsString.ToCharArray() : [' '];
            if (chars.Length == 0) return v[0];
            var s = v[0].AsString;
            return S(name switch { "ltrim" => s.TrimStart(chars), "rtrim" => s.TrimEnd(chars), _ => s.Trim(chars) });
        });
        foreach (var name in new[] { "lpad", "rpad" }) Add(name + "(text,int|text) text", v =>
        {
            var (s, n, fill) = (v[0].AsString, (int)Math.Clamp(v[1].Bits, 0, 100_000_000), v.Length > 2 ? v[2].AsString : " ");
            if (n <= s.Length) return S(s[..n]);
            if (fill.Length == 0) return v[0];
            var pad = new StringBuilder(n);
            while (pad.Length < n - s.Length) pad.Append(fill);
            pad.Length = n - s.Length;
            return S(name == "lpad" ? pad + s : s + pad);
        });
        foreach (var name in new[] { "substring", "substr" })
        {
            Add(name + "(text,int|int) text", v => Range(v, v[0].AsString.Length) is var (from, to) ? S(v[0].AsString[from..to]) : default);
            Add(name + "(bytea,int|int) bytea", v => Range(v, v[0].AsBytes.Length) is var (from, to) ? SqlValue.Bytes(v[0].AsBytes[from..to]) : default);
        }
        Add("substring(text,text) text", v => PostgreSqlRegex.Of(v[1].AsString, "").Match(v[0].AsString) is { Success: true } m ? m.Groups.Count > 1 ? m.Groups[1].Success ? S(m.Groups[1].Value) : SqlValue.Null : S(m.Value) : SqlValue.Null);
        Add("left(text,int) text", v => S(v[0].AsString[..(int)(v[1].Bits < 0 ? Math.Max(0, v[0].AsString.Length + v[1].Bits) : Math.Min(v[0].AsString.Length, v[1].Bits))]));
        Add("right(text,int) text", v => S(v[0].AsString[(int)(v[1].Bits < 0 ? Math.Min(v[0].AsString.Length, -v[1].Bits) : Math.Max(0, v[0].AsString.Length - v[1].Bits))..]));
        Add("position(text,text) int", v => N(v[1].AsString.IndexOf(v[0].AsString, StringComparison.Ordinal) + 1));
        Add("strpos(text,text) int", v => N(v[0].AsString.IndexOf(v[1].AsString, StringComparison.Ordinal) + 1));
        Add("overlay(text,text,int|int) text", v =>
        {
            var s = v[0].AsString;
            if (v[2].Bits <= 0) throw Err.Make("22011", "The start of overlay must be above 0.");
            var from = Math.Min(v[2].Bits - 1, s.Length);
            var to = Math.Clamp(from + (v.Length > 3 ? v[3].Bits : v[1].AsString.Length), 0, s.Length);
            return S(s[..(int)from] + v[1].AsString + s[(int)to..]);
        });
        Add("replace(text,text,text) text", v => v[1].AsString.Length == 0 ? v[0] : S(v[0].AsString.Replace(v[1].AsString, v[2].AsString, StringComparison.Ordinal)));
        Add("translate(text,text,text) text", v =>
        {
            var sb = new StringBuilder();
            foreach (var c in v[0].AsString)
            {
                var i = v[1].AsString.IndexOf(c);
                if (i < 0) sb.Append(c);
                else if (i < v[2].AsString.Length) sb.Append(v[2].AsString[i]);
            }
            return S(sb.ToString());
        });
        Add("repeat(text,int) text", v => v[1].Bits <= 0 ? S("") : v[1].Bits * v[0].AsString.Length > 500_000_000 ? throw Err.Make("54000", "The string is too long.") : S(new StringBuilder().Insert(0, v[0].AsString, (int)v[1].Bits).ToString()));
        Add("reverse(text) text", v => { var s = v[0].AsString.ToCharArray(); Array.Reverse(s); return S(new string(s)); });
        Add("split_part(text,text,int) text", v =>
        {
            if (v[2].Bits == 0) throw Bad("The field of split_part cannot be zero.");
            var parts = v[1].AsString.Length == 0 ? [v[0].AsString] : v[0].AsString.Split(v[1].AsString);
            var at = v[2].Bits > 0 ? v[2].Bits - 1 : parts.Length + v[2].Bits;
            return S(at >= 0 && at < parts.Length ? parts[at] : "");
        });
        Add("starts_with(text,text) bool", v => B(v[0].AsString.StartsWith(v[1].AsString, StringComparison.Ordinal)));
        Add("^@(text,text) bool", v => B(v[0].AsString.StartsWith(v[1].AsString, StringComparison.Ordinal)));
        Add("ascii(text) int", v => N(v[0].AsString.Length == 0 ? 0 : char.IsHighSurrogate(v[0].AsString[0]) ? char.ConvertToUtf32(v[0].AsString, 0) : v[0].AsString[0]));
        Add("chr(int) text", v => v[0].Bits is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? S(char.ConvertFromUtf32((int)v[0].Bits)) : throw Err.Make("54000", $"There is no character {v[0].Bits}."));
        Add("to_hex(int) text", v => S(((int)v[0].Bits).ToString("x", Inv)));
        Add("to_hex(bigint) text", v => S(v[0].Bits.ToString("x", Inv)));
        Add("concat(...any) text", (c, v, t) => S(string.Concat(v.Select((x, i) => PostgreSqlText.Write(x, t[i], c.Zone) is var s && x.Kind == Kind.Boolean ? s[..1] : PostgreSqlText.Write(x, t[i], c.Zone)))), strict: false);
        Add("concat_ws(text,...any) text", (c, v, t) => v[0].IsNull ? v[0] : S(string.Join(v[0].AsString, v.Select((x, i) => (x, i)).Skip(1).Where(p => !p.x.IsNull).Select(p => PostgreSqlText.Write(p.x, t[p.i], c.Zone) is var s && p.x.Kind == Kind.Boolean ? s[..1] : PostgreSqlText.Write(p.x, t[p.i], c.Zone)))), strict: false);
        Add("format(text|...any) text", (c, v, t) => v[0].IsNull ? v[0] : S(Formatted(v, t, c.Zone)), strict: false);
        Add("quote_ident(text) text", v => S(Identifier(v[0].AsString)));
        Add("quote_literal(text) text", v => S(Literal(v[0].AsString)));
        Add("quote_literal(any) text", (c, v, t) => S(Literal(PostgreSqlText.Write(v[0], t[0], c.Zone))));
        Add("quote_nullable(any) text", (c, v, t) => S(v[0].IsNull ? "NULL" : Literal(PostgreSqlText.Write(v[0], t[0], c.Zone))), strict: false);
        Add("quote_nullable(text) text", v => S(v[0].IsNull ? "NULL" : Literal(v[0].AsString)), strict: false);
        Add("md5(text) text", v => S(System.Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(v[0].AsString)))));
        Add("md5(bytea) text", v => S(System.Convert.ToHexStringLower(MD5.HashData(v[0].AsBytes))));
        Add("sha256(bytea) bytea", v => SqlValue.Bytes(SHA256.HashData(v[0].AsBytes)));
        Add("sha384(bytea) bytea", v => SqlValue.Bytes(SHA384.HashData(v[0].AsBytes)));
        Add("sha512(bytea) bytea", v => SqlValue.Bytes(SHA512.HashData(v[0].AsBytes)));
        Add("convert_to(text,text) bytea", v => SqlValue.Bytes(Encoding.UTF8.GetBytes(v[0].AsString)));
        Add("convert_from(bytea,text) text", v => S(Encoding.UTF8.GetString(v[0].AsBytes)));
        Add("encode(bytea,text) text", v => S(v[1].AsString.ToLowerInvariant() switch
        {
            "hex" => System.Convert.ToHexStringLower(v[0].AsBytes),
            // Lines have 76 characters
            "base64" => string.Join('\n', System.Convert.ToBase64String(v[0].AsBytes).Chunk(76).Select(p => new string(p))),
            "escape" => string.Concat(v[0].AsBytes.Select(b => b == '\\' ? "\\\\" : b is 0 or > 127 ? "\\" + System.Convert.ToString(b, 8).PadLeft(3, '0') : ((char)b).ToString())),
            var how => throw Bad($"Unknown encoding: \"{how}\".")
        }));
        Add("decode(text,text) bytea", v =>
        {
            try
            {
                return v[1].AsString.ToLowerInvariant() switch
                {
                    "hex" => SqlValue.Bytes(System.Convert.FromHexString(v[0].AsString.Replace(" ", "").Replace("\n", ""))),
                    "base64" => SqlValue.Bytes(System.Convert.FromBase64String(v[0].AsString)),
                    "escape" => PostgreSqlText.Read(v[0].AsString.StartsWith("\\x") ? "\\" + v[0].AsString : v[0].AsString, SqlType.VarBinary, null),
                    var how => throw Bad($"Unknown encoding: \"{how}\".")
                };
            }
            catch (FormatException) { throw Bad("The text does not have this encoding."); }
        });

        // ---- Patterns
        Add("like(text,text|text) bool", _ => throw Err.Internal("LIKE"));
        Add("similar(text,text|text) bool", v => B(PostgreSqlRegex.Similar(v[1].AsString, v.Length > 2 ? v[2].AsString : "\\").IsMatch(v[0].AsString)));
        foreach (var (op, flags, not) in new[] { ("~", "", false), ("~*", "i", false), ("!~", "", true), ("!~*", "i", true) }) Add(op + "(text,text) bool", v => B(PostgreSqlRegex.Of(v[1].AsString, flags).IsMatch(v[0].AsString) != not));
        foreach (var (op, how) in new[] { ("~~", "LIKE"), ("~~*", "ILIKE"), ("!~~", "LIKE"), ("!~~*", "ILIKE") }) Add(op + "(text,text) bool", v => B(PostgreSqlRegex.Like(v[1].AsString, how == "ILIKE").IsMatch(v[0].AsString) != (op[0] == '!')));
        Add("regexp_like(text,text|text) bool", v => B(PostgreSqlRegex.Of(v[1].AsString, v.Length > 2 ? v[2].AsString : "").IsMatch(v[0].AsString)));
        Add("regexp_count(text,text|int,text) int", v => N(PostgreSqlRegex.Of(v[1].AsString, v.Length > 3 ? v[3].AsString : "").Matches(v[0].AsString, v.Length > 2 ? (int)Math.Min(v[2].Bits - 1, v[0].AsString.Length) : 0).Count));
        Add("regexp_match(text,text|text) text[]", v => PostgreSqlRegex.Of(v[1].AsString, v.Length > 2 ? v[2].AsString : "").Match(v[0].AsString) is { Success: true } m ? PostgreSqlRegex.Groups(m) : SqlValue.Null);
        Add("regexp_replace(text,text,text|text) text", v => S(PostgreSqlRegex.Replace(v[0].AsString, v[1].AsString, v[2].AsString, v.Length > 3 ? v[3].AsString : "", 0)));
        Add("regexp_replace(text,text,text,int|int,text) text", v => S(PostgreSqlRegex.Replace(v[0].AsString, v[1].AsString, v[2].AsString, (v.Length > 5 ? v[5].AsString : "") + (v.Length > 4 && v[4].Bits == 0 ? "g" : ""), (int)v[3].Bits - 1, v.Length > 4 ? (int)v[4].Bits : 1)));
        Add("regexp_substr(text,text|int,int,text,int) text", v =>
        {
            var m = Found(v, out _);
            var group = v.Length > 5 ? (int)v[5].Bits : 0;
            return m is { Success: true } && m.Groups[group].Success ? S(m.Groups[group].Value) : SqlValue.Null;
        });
        Add("regexp_instr(text,text|int,int,int,text,int) int", v =>
        {
            var m = Found([.. v[..Math.Min(4, v.Length)], .. v.Length > 5 ? [v[5]] : Array.Empty<SqlValue>()], out _);
            var g = m is { Success: true } ? m.Groups[v.Length > 6 ? (int)v[6].Bits : 0] : null;
            return N(g is not { Success: true } ? 0 : v.Length > 4 && v[4].Bits == 1 ? g.Index + g.Length + 1 : g.Index + 1);
        });
        Add("regexp_split_to_array(text,text|text) text[]", v => A(PostgreSqlRegex.Split(v[0].AsString, v[1].AsString, v.Length > 2 ? v[2].AsString : "").Select(S)));
        Add("substring_similar(text,text,text) text", v => PostgreSqlRegex.Part(v[0].AsString, v[1].AsString, v[2].AsString) is { } s ? S(s) : SqlValue.Null);

        static Match? Found(SqlValue[] v, out int n)
        {
            var from = v.Length > 2 ? (int)v[2].Bits - 1 : 0;
            n = v.Length > 3 ? (int)v[3].Bits : 1;
            if (from < 0 || n < 1) throw Bad("The start and the number of the match must be above 0.");
            if (from > v[0].AsString.Length) return null;
            var m = PostgreSqlRegex.Of(v[1].AsString, v.Length > 4 ? v[4].AsString : "").Match(v[0].AsString, from);
            for (var i = 1; i < n && m.Success; i++) m = m.NextMatch();
            return m;
        }
    }

    // Counted from 1, and what is before the start uses up the length
    private static (int From, int To) Range(SqlValue[] v, int length)
    {
        long from = v[1].Bits, to = v.Length > 2 ? from + v[2].Bits : (long)length + 1;
        if (v.Length > 2 && v[2].Bits < 0) throw Err.Make("22011", "The length of a substring cannot be negative.");
        var start = (int)Math.Clamp(from - 1, 0, length);
        return (start, (int)Math.Clamp(to - 1, start, length));
    }

    public static string Identifier(string s) => s.Length > 0 && !char.IsAsciiDigit(s[0]) && s.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_') && !Parser.IsPostgresReserved(s) ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
    public static string Literal(string s) => s.Contains('\\') ? "E'" + s.Replace("\\", "\\\\").Replace("'", "''") + "'" : "'" + s.Replace("'", "''") + "'";

    // format('%s of %I, %L', a, b, c), %2$s, and %-10s
    private static string Formatted(SqlValue[] v, SqlType[] t, TimeZoneInfo zone)
    {
        var (s, sb, next) = (v[0].AsString, new StringBuilder(), 1);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '%') { sb.Append(s[i]); continue; }
            if (++i >= s.Length) throw Bad("The format ends within a %.");
            if (s[i] == '%') { sb.Append('%'); continue; }
            var at = -1;
            var digits = i;
            while (digits < s.Length && char.IsAsciiDigit(s[digits])) digits++;
            if (digits > i && digits < s.Length && s[digits] == '$') { at = int.Parse(s[i..digits], Inv); i = digits + 1; if (at == 0) throw Bad("The arguments of format are counted from 1."); }
            var left = false;
            while (i < s.Length && s[i] == '-') { left = true; i++; }
            var width = 0;
            if (i < s.Length && s[i] == '*')
            {
                i++;
                var star = Take(-1);
                width = v[star].IsNull ? 0 : (int)v[star].Bits;
                if (width < 0) { left = true; width = -width; }
            }
            else while (i < s.Length && char.IsAsciiDigit(s[i])) width = width * 10 + s[i++] - '0';
            if (i >= s.Length) throw Bad("The format ends within a %.");
            if (s[i] is not ('s' or 'I' or 'L')) throw Bad($"Unknown format %{s[i]}. There are %s, %I and %L.");
            var n = Take(at);
            var text = v[n].IsNull ? s[i] switch { 'I' => throw Err.Make("22004", "NULL cannot be written as a name."), 'L' => "NULL", _ => "" } : PostgreSqlText.Write(v[n], t[n], zone);
            if (v[n].Kind == Kind.Boolean) text = text[..1];
            if (!v[n].IsNull) text = s[i] switch { 'I' => Identifier(text), 'L' => Literal(text), _ => text };
            sb.Append(left ? text.PadRight(width) : text.PadLeft(width));
        }
        return sb.ToString();

        int Take(int at)
        {
            if (at > 0) next = at + 1;
            else at = next++;
            return at < v.Length ? at : throw Bad("format has fewer arguments than its text asks for.");
        }
    }
}

/// <summary>Patterns as PostgreSQL writes them, for .NET's regular expressions.</summary>
internal static class PostgreSqlRegex
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), Regex> Known = new();

    private static Regex Get(string key, string flags, Func<(string, RegexOptions)> make)
    {
        if (Known.TryGetValue((key, flags), out var r)) return r;
        var (pattern, options) = make();
        try { r = new Regex(pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)); }
        catch (ArgumentException ex) { throw Err.Make("2201B", $"Invalid regular expression: {ex.Message}"); }
        if (Known.Count > 1000) Known.Clear();
        return Known[(key, flags)] = r;
    }

    public static Regex Of(string pattern, string flags)
    {
        flags = flags.Replace("g", "");
        return Get(pattern, "~" + flags, () =>
        {
            var options = RegexOptions.Singleline;
            foreach (var f in flags)
                switch (f)
                {
                    case 'i': options |= RegexOptions.IgnoreCase; break;
                    case 'c': options &= ~RegexOptions.IgnoreCase; break;
                    case 'n' or 'm': options = options & ~RegexOptions.Singleline | RegexOptions.Multiline; break;
                    case 's' or 't' or 'p' or 'w': break;
                    case 'x': options |= RegexOptions.IgnorePatternWhitespace; break;
                    case 'q': return (Regex.Escape(pattern), options);
                    default: throw Err.Make("22023", $"Unknown option of a regular expression: \"{f}\".");
                }
            return (Translated(pattern, options.HasFlag(RegexOptions.Multiline)), options);
        });
    }

    private static string Translated(string p, bool lines)
    {
        var sb = new StringBuilder();
        var set = false;
        for (var i = 0; i < p.Length; i++)
        {
            var c = p[i];
            if (c == '\\' && i + 1 < p.Length)
            {
                c = p[++i];
                sb.Append(set ? "\\" + c : c switch { 'm' => @"\b(?=\w)", 'M' => @"\b(?<=\w)", 'y' => @"\b", 'Y' => @"\B", 'Z' => @"\z", _ => "\\" + c });
            }
            else if (set)
            {
                if (c == '[' && i + 1 < p.Length && p[i + 1] == ':' && p.IndexOf(":]", i + 2, StringComparison.Ordinal) is > 0 and var end)
                {
                    sb.Append(p[(i + 2)..end] switch
                    {
                        "alpha" => @"\p{L}", "digit" => @"\d", "alnum" => @"\p{L}\d", "upper" => @"\p{Lu}", "lower" => @"\p{Ll}", "space" => @"\s", "punct" => @"!-/:-@\[-`{-~", "blank" => @" \t",
                        "xdigit" => "0-9A-Fa-f", "word" => @"\w", "cntrl" => @"\x00-\x1f\x7f", "print" => @"\x20-\x7e", "graph" => @"\x21-\x7e", var name => throw Err.Make("2201B", $"There is no class of characters [:{name}:].")
                    });
                    i = end + 1;
                }
                else if (c == '[') sb.Append(@"\[");
                else { sb.Append(c); if (c == ']') set = false; }
            }
            else if (c == '[')
            {
                set = true;
                sb.Append(c);
                if (i + 1 < p.Length && p[i + 1] == '^') { sb.Append('^'); i++; }
                // A bracket that comes first is meant itself
                if (i + 1 < p.Length && p[i + 1] == ']') { sb.Append(@"\]"); i++; }
            }
            else if (c == '$' && !lines) sb.Append(@"\z");
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // SQL's own patterns: % and _, and otherwise as regular expressions, but always for the whole string
    private static string Whole(string p, string escape)
    {
        if (escape.Length > 1) throw Err.Make("22025", "The escape must be one character.");
        var sb = new StringBuilder();
        var set = false;
        for (var i = 0; i < p.Length; i++)
        {
            var c = p[i];
            if (escape.Length == 1 && c == escape[0]) { if (++i < p.Length) sb.Append(Regex.Escape(p[i].ToString())); }
            else if (set) { sb.Append(c == '\\' ? @"\\" : c.ToString()); if (c == ']') set = false; }
            else if (c == '[') { set = true; sb.Append(c); }
            else sb.Append(c switch { '%' => ".*", '_' => ".", '(' => "(?:", '.' or '^' or '$' or '\\' => "\\" + c, _ => c.ToString() });
        }
        return sb.ToString();
    }

    public static Regex Similar(string pattern, string escape) => Get(pattern, "S" + escape, () => (Translated($"^(?:{Whole(pattern, escape)})$", false), RegexOptions.Singleline));

    public static Regex Like(string pattern, bool ignoreCase) => Get(pattern, ignoreCase ? "L*" : "L", () =>
    {
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
            sb.Append(pattern[i] switch { '%' => ".*", '_' => ".", '\\' when ++i < pattern.Length => Regex.Escape(pattern[i].ToString()), '\\' => throw Err.Make("22025", "LIKE pattern must not end with escape character"), var c => Regex.Escape(c.ToString()) });
        return (sb + @"\z", RegexOptions.Singleline | (ignoreCase ? RegexOptions.IgnoreCase : 0));
    });

    // substring('Thomas' similar '%#"o_a#"_' escape '#')
    public static string? Part(string s, string pattern, string escape)
    {
        var parts = pattern.Split(escape + "\"");
        if (parts.Length != 3) throw Err.Make("2200C", "The pattern needs two separators.");
        var r = Get(pattern, "P" + escape, () => (Translated($"^(?:{Whole(parts[0], escape)})", false) + Translated($"({Whole(parts[1], escape)})", false) + Translated($"(?:{Whole(parts[2], escape)})$", false), RegexOptions.Singleline));
        return r.Match(s) is { Success: true } m ? m.Groups[1].Value : null;
    }

    public static SqlValue Groups(Match m) => SqlValue.Array(m.Groups.Count == 1 ? [SqlValue.Str(m.Value)] : [.. m.Groups.Cast<Group>().Skip(1).Select(g => g.Success ? SqlValue.Str(g.Value) : SqlValue.Null)]);

    public static string Replace(string s, string pattern, string with, string flags, int from, int which = 1)
    {
        var r = Of(pattern, flags);
        if (from < 0) throw Err.Make("22023", "The start must be above 0.");
        if (from > s.Length) return s;
        var n = 0;
        return r.Replace(s, m =>
        {
            if (!flags.Contains('g') && ++n != which) return m.Value;
            var sb = new StringBuilder();
            for (var i = 0; i < with.Length; i++)
            {
                if (with[i] != '\\' || ++i >= with.Length) { sb.Append(i < with.Length ? with[i] : '\\'); continue; }
                sb.Append(with[i] switch { '&' => m.Value, >= '1' and <= '9' and var d => m.Groups[d - '0'].Value, '\\' => "\\", var c => "\\" + c });
            }
            return sb.ToString();
        }, -1, from);
    }

    public static IEnumerable<string> Split(string s, string pattern, string flags)
    {
        var at = 0;
        foreach (Match m in Of(pattern, flags).Matches(s))
        {
            // What matches nothing separates characters, but not at the ends
            if (m.Length == 0 && (m.Index == 0 || m.Index >= s.Length || m.Index == at)) continue;
            yield return s[at..m.Index];
            at = m.Index + m.Length;
        }
        yield return s[at..];
    }
}
