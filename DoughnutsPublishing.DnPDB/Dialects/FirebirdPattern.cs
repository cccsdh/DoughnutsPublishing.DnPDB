using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The patterns of SIMILAR TO, as regular expressions of .NET.</summary>
internal static class FirebirdPattern
{
    private static readonly ConcurrentDictionary<(string, string), Regex> Known = new();

    /// <summary>A pattern for the whole text. Without ESCAPE, no character has that meaning.</summary>
    public static Regex Of(string pattern, string escape)
    {
        if (Known.TryGetValue((pattern, escape), out var known)) return known;
        if (Known.Count > 500) Known.Clear();
        return Known[(pattern, escape)] = Made($"^(?:{Translated(pattern, escape)})\\z");
    }

    public static Regex Made(string regex)
    {
        try { return new Regex(regex, RegexOptions.Singleline | RegexOptions.CultureInvariant); }
        catch (ArgumentException) { throw Invalid(); }
    }

    public static string Translated(string p, string escape)
    {
        if (escape.Length > 1) throw Err.Make("22019", "Invalid ESCAPE sequence");
        var sb = new StringBuilder();
        for (var i = 0; i < p.Length; i++)
        {
            var c = p[i];
            if (escape.Length == 1 && c == escape[0]) { if (++i >= p.Length) throw Invalid(); sb.Append(Regex.Escape(p[i].ToString())); }
            else if (c == '[') Set(sb, ref i);
            else sb.Append(c switch { '%' => ".*", '_' => ".", '(' => "(?:", ')' or '|' or '*' or '+' or '?' or '{' or '}' => c.ToString(), _ => Regex.Escape(c.ToString()) });
        }
        return sb.ToString();

        // [a-c^b] is all of the first part that is not in the second
        void Set(StringBuilder all, ref int i)
        {
            var (with, without) = (new StringBuilder(), new StringBuilder());
            var now = with;
            for (i++; i < p.Length && p[i] != ']'; i++)
            {
                if (p[i] == '^' && ReferenceEquals(now, with)) now = without;
                else if (p[i] == '[' && i + 1 < p.Length && p[i + 1] == ':')
                {
                    var end = p.IndexOf(":]", i, StringComparison.Ordinal);
                    if (end < 0) throw Invalid();
                    now.Append(p[(i + 2)..end].ToUpperInvariant() switch
                    {
                        "ALPHA" => "a-zA-Z", "UPPER" => "A-Z", "LOWER" => "a-z", "DIGIT" => "0-9", "ALNUM" => "a-zA-Z0-9", "SPACE" => " ", "WHITESPACE" => @"\s", _ => throw Invalid()
                    });
                    i = end + 1;
                }
                else if (p[i] == '-' && now.Length > 0 && i + 1 < p.Length && p[i + 1] != ']') now.Append('-');
                else
                {
                    if (escape.Length == 1 && p[i] == escape[0] && ++i >= p.Length) throw Invalid();
                    if (p[i] is '\\' or ']' or '[' or '^' or '-') now.Append('\\');
                    now.Append(p[i]);
                }
            }
            if (i >= p.Length || with.Length + without.Length == 0) throw Invalid();
            all.Append(without.Length == 0 ? $"[{with}]" : with.Length == 0 ? $"[^{without}]" : $"[{with}-[{without}]]");
        }
    }

    /// <summary>SUBSTRING(s SIMILAR 'a#"b#"c' ESCAPE '#'): the part between the marks.</summary>
    public static string? Part(string s, string pattern, string escape)
    {
        var parts = escape.Length == 1 ? pattern.Split(escape + "\"") : [];
        if (parts.Length != 3) throw Invalid();
        var m = Made($"^(?:{Translated(parts[0], escape)})({Translated(parts[1], escape)})(?:{Translated(parts[2], escape)})\\z").Match(s);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static DnpDbException Invalid() => FirebirdErrors.Wrong("Invalid SIMILAR TO pattern").As(335544884);
}
