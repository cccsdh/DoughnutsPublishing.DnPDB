using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Regular expressions as Oracle writes them, turned into those of .NET.</summary>
internal static class OracleRegex
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), Regex> Known = new();

    private static readonly (string, string)[] Classes =
        [("alpha", "\\p{L}"), ("digit", "0-9"), ("alnum", "\\p{L}0-9"), ("upper", "\\p{Lu}"), ("lower", "\\p{Ll}"), ("space", "\\s"), ("blank", " \\t"), ("punct", "\\p{P}\\p{S}"), ("xdigit", "0-9A-Fa-f"), ("cntrl", "\\p{Cc}"), ("print", "\\P{Cc}"), ("graph", "\\S")];

    public static Regex Of(string pattern, string flags)
    {
        if (Known.TryGetValue((pattern, flags), out var known)) return known;
        var options = RegexOptions.CultureInvariant;
        var lines = false;
        foreach (var f in flags)
            switch (f)
            {
                case 'i': options |= RegexOptions.IgnoreCase; break;
                case 'c': options &= ~RegexOptions.IgnoreCase; break;
                case 'n': options |= RegexOptions.Singleline; break;
                case 'm': lines = true; break;
                case 'x': options |= RegexOptions.IgnorePatternWhitespace; break;
                default: throw Err.Make("2201B", "illegal argument for function").As(1760);
            }
        Regex r;
        try { r = new Regex(Translated(pattern, lines), options, TimeSpan.FromSeconds(5)); }
        catch (ArgumentException ex) { throw Err.Make("2201B", $"The regular expression is not valid: {ex.Message}").As(pattern.Count(c => c == '(') != pattern.Count(c => c == ')') ? 12725 : 12728); }
        if (Known.Count > 500) Known.Clear();
        return Known[(pattern, flags)] = r;
    }

    private static string Translated(string p, bool lines)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < p.Length; i++)
        {
            switch (p[i])
            {
                case '\\' when i + 1 < p.Length: sb.Append('\\').Append(p[++i]); break;
                case '^' when lines: sb.Append("(?<=\\A|\\n)"); break;
                case '$': sb.Append(lines ? "(?=\\n|\\z)" : "\\z"); break;
                case '[': i = Set(p, i, sb); break;
                default: sb.Append(p[i]); break;
            }
        }
        return sb.ToString();
    }

    // In brackets, a backslash is a character like any other
    private static int Set(string p, int i, StringBuilder sb)
    {
        sb.Append('[');
        i++;
        if (i < p.Length && p[i] == '^') { sb.Append('^'); i++; }
        for (var first = true; ; first = false, i++)
        {
            if (i >= p.Length) throw Err.Make("2201B", "unmatched bracket in regular expression").As(12726);
            if (p[i] == ']' && !first) { sb.Append(']'); return i; }
            if (p[i] == '[' && i + 1 < p.Length && p[i + 1] is ':' or '.' or '=')
            {
                var end = p.IndexOf(p[i + 1] + "]", i + 2, StringComparison.Ordinal);
                if (end < 0) throw Err.Make("2201B", "unmatched bracket in regular expression").As(12726);
                var name = p[(i + 2)..end];
                sb.Append(p[i + 1] != ':' ? Regex.Escape(name) : Array.Find(Classes, c => c.Item1 == name).Item2 ?? throw Err.Make("2201B", "invalid character class in regular expression").As(12729));
                i = end + 1;
                continue;
            }
            if (p[i] is '\\' or '[' or ']') sb.Append('\\');
            sb.Append(p[i]);
        }
    }

    private static T Timed<T>(Func<T> f)
    {
        try { return f(); }
        catch (RegexMatchTimeoutException) { throw Err.Make("2201B", "The regular expression takes too long.").As(12733); }
    }

    public static bool Like(string s, string pattern, string flags) => Timed(() => Of(pattern, flags).IsMatch(s));

    public static int Count(string s, string pattern, int from, string flags) => Timed(() => from > s.Length ? 0 : Of(pattern, flags).Matches(s, from - 1).Count);

    public static Match? Find(string s, string pattern, int from, int occurrence, string flags) => Timed(() =>
    {
        if (from > s.Length + 1) return null;
        var m = Of(pattern, flags).Match(s, from - 1);
        while (m.Success && --occurrence > 0) m = m.NextMatch();
        return m.Success ? m : null;
    });

    public static string Replace(string s, string pattern, string by, int from, int occurrence, string flags) => Timed(() =>
    {
        if (from > s.Length) return s;
        var n = 0;
        return Of(pattern, flags).Replace(s, m => occurrence == 0 || ++n == occurrence ? Filled(m, by) : m.Value, -1, from - 1);
    });

    // \1 is what the first pair of parentheses found
    private static string Filled(Match m, string by)
    {
        if (!by.Contains('\\')) return by;
        var sb = new StringBuilder();
        for (var i = 0; i < by.Length; i++)
        {
            if (by[i] != '\\' || i + 1 == by.Length) sb.Append(by[i]);
            else if (by[i + 1] is >= '1' and <= '9') sb.Append(m.Groups[by[++i] - '0'].Value);
            else if (by[i + 1] == '\\') { sb.Append('\\'); i++; }
            else sb.Append('\\');
        }
        return sb.ToString();
    }
}
