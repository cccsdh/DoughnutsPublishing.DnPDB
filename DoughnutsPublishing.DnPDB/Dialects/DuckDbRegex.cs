using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Regular expressions as DuckDB knows them, which are those of RE2: no looking around, no references, and classes of ASCII.</summary>
internal static class DuckDbRegex
{
    private static readonly ConcurrentDictionary<(string, RegexOptions, bool), Regex> Known = new();

    public static Regex Of(string pattern, string? flags)
    {
        var options = RegexOptions.CultureInvariant;
        foreach (var f in flags ?? "")
            options |= f switch { 'i' => RegexOptions.IgnoreCase, 's' => RegexOptions.Singleline, 'm' or 'n' or 'p' or 'c' or 'g' or 'l' => 0, _ => throw Err.Make("2201S", $"Invalid Input Error: Unrecognized Regex option {f}") };
        if (Known.Count > 500) Known.Clear();
        return Known.GetOrAdd((pattern, options, flags?.Contains('l') == true), k =>
        {
            try { return new Regex(k.Item3 ? Regex.Escape(k.Item1) : Translated(k.Item1), k.Item2, TimeSpan.FromSeconds(5)); }
            catch (RegexParseException ex)
            {
                throw Bad(ex.Error switch
                {
                    RegexParseError.QuantifierAfterNothing => "no argument for repetition operator: " + pattern[Math.Clamp(ex.Offset - 1, 0, pattern.Length - 1)],
                    RegexParseError.NestedQuantifiersNotParenthesized => "bad repetition operator: " + pattern,
                    _ => ex.Message
                });
            }
        });
    }

    private static DnpDbException Bad(string why) => Err.Make("2201B", "Invalid Input Error: " + why);

    private static string Translated(string p)
    {
        var sb = new StringBuilder();
        var lines = new Stack<bool>([false]);
        var depth = 0;
        for (var i = 0; i < p.Length; i++)
        {
            switch (p[i])
            {
                case '\\':
                    Escape(ref i, false);
                    break;
                case '[':
                    Class(ref i);
                    break;
                case '(':
                    depth++;
                    lines.Push(lines.Peek());
                    if (i + 1 < p.Length && p[i + 1] == '?') Group(ref i);
                    else sb.Append('(');
                    break;
                case ')':
                    if (depth-- == 0) throw Bad("unexpected ): " + p);
                    lines.Pop();
                    sb.Append(')');
                    break;
                // The end is the very end, also after a last new line
                case '$': sb.Append(lines.Peek() ? "(?=\n|\\z)" : "\\z"); break;
                case '{' when Regex.Match(p[i..], @"^\{(\d+)(,(\d*))?\}") is { Success: true } m:
                    if (m.Groups[1].Length > 4 || int.Parse(m.Groups[1].Value) > 1000 || m.Groups[3].Length > 0 && (m.Groups[3].Length > 4 || int.Parse(m.Groups[3].Value) > 1000)) throw Bad("invalid repetition size: " + m.Value);
                    sb.Append(m.Value);
                    i += m.Length - 1;
                    break;
                case '#' or ' ': sb.Append('\\').Append(p[i]); break;
                default: sb.Append(p[i]); break;
            }
        }
        return depth > 0 ? throw Bad("missing ): " + p) : sb.ToString();

        void Group(ref int i)
        {
            var rest = p[(i + 2)..];
            // References to groups are by number, so names would only change the order
            if (Regex.Match(rest, @"^P<(\w+)>") is { Success: true } name) { sb.Append('('); i += 1 + name.Length; return; }
            if (Regex.Match(rest, "^([imsU]*)(-[imsU]+)?([:)])") is not { Success: true } m) throw Bad("invalid perl operator: " + p[i..Math.Min(p.Length, i + 3)]);
            string on = m.Groups[1].Value, off = m.Groups[2].Value;
            var ends = m.Groups[3].Value == ")";
            if (ends) { lines.Pop(); depth--; }
            if (on.Contains('m') || off.Contains('m')) { lines.Pop(); lines.Push(on.Contains('m')); }
            sb.Append("(?").Append(on.Replace("U", "")).Append(off.Replace("U", "") is "-" ? "" : off.Replace("U", "")).Append(m.Groups[3].Value);
            i += 1 + m.Length;
        }

        void Escape(ref int i, bool inside)
        {
            if (++i == p.Length) throw Bad("trailing \\");
            var c = p[i];
            switch (c)
            {
                case 'd': sb.Append(inside ? "0-9" : "[0-9]"); break;
                case 'w': sb.Append(inside ? "0-9A-Za-z_" : "[0-9A-Za-z_]"); break;
                case 's': sb.Append(inside ? @"\t\n\f\r\x20" : @"[\t\n\f\r\x20]"); break;
                case 'D': sb.Append(inside ? @"\x00-/:-\uffff" : "[^0-9]"); break;
                case 'W': sb.Append(inside ? @"\x00-/:-@\[-^`{-\uffff" : "[^0-9A-Za-z_]"); break;
                case 'S': sb.Append(inside ? @"\x00-\x08\x0b\x0e-\x1f!-\uffff" : @"[^\t\n\f\r\x20]"); break;
                case 'p' or 'P' when i + 1 < p.Length && p[i + 1] != '{': sb.Append('\\').Append(c).Append('{').Append(p[++i]).Append('}'); break;
                case 'p' or 'P' when i + 1 < p.Length && p.IndexOf('}', i) is > 0 and var end:
                {
                    var name = p[(i + 2)..end];
                    if (name.StartsWith('^')) (name, c) = (name[1..], c == 'p' ? 'P' : 'p');
                    sb.Append('\\').Append(c).Append('{').Append(name.Length <= 2 ? name : name is "Greek" ? "IsGreek" : "Is" + name).Append('}');
                    i = end;
                    break;
                }
                case 'x' when i + 1 < p.Length && p[i + 1] == '{' && p.IndexOf('}', i) is > 0 and var end && int.TryParse(p[(i + 2)..end], System.Globalization.NumberStyles.HexNumber, null, out var code) && code <= 0x10FFFF:
                    sb.Append(Regex.Escape(char.ConvertFromUtf32(code)));
                    i = end;
                    break;
                case 'Q' when !inside:
                {
                    var end = p.IndexOf("\\E", i, StringComparison.Ordinal);
                    sb.Append(Regex.Escape(end < 0 ? p[(i + 1)..] : p[(i + 1)..end]));
                    i = end < 0 ? p.Length : end + 1;
                    break;
                }
                case 'b' or 'B' when !inside: sb.Append(c == 'b' ? "(?:(?<=[0-9A-Za-z_])(?![0-9A-Za-z_])|(?<![0-9A-Za-z_])(?=[0-9A-Za-z_]))" : "(?:(?<=[0-9A-Za-z_])(?=[0-9A-Za-z_])|(?<![0-9A-Za-z_])(?![0-9A-Za-z_]))"); break;
                case 'A' or 'z' when !inside: sb.Append('\\').Append(c); break;
                case 'a' or 'f' or 'n' or 'r' or 't' or 'v' or 'x' or '0': sb.Append('\\').Append(c); break;
                default:
                    if (char.IsAsciiLetterOrDigit(c)) throw Bad("invalid escape sequence: \\" + c);
                    sb.Append('\\').Append(c);
                    break;
            }
        }

        void Class(ref int i)
        {
            var start = i++;
            sb.Append('[');
            if (i < p.Length && p[i] == '^') { sb.Append('^'); i++; }
            for (var first = true; ; first = false, i++)
            {
                if (i >= p.Length) throw Bad("missing ]: " + p[start..]);
                if (p[i] == ']' && !first) break;
                if (p[i] == '[' && Regex.Match(p[i..], @"^\[:(\^?)(\w+):\]") is { Success: true } named)
                {
                    var of = named.Groups[2].Value switch
                    {
                        "alpha" => "A-Za-z", "digit" => "0-9", "alnum" => "0-9A-Za-z", "upper" => "A-Z", "lower" => "a-z", "space" => @"\t-\r\x20", "blank" => @"\t\x20", "punct" => @"!-/:-@\[-`{-~",
                        "word" => "0-9A-Za-z_", "xdigit" => "0-9A-Fa-f", "cntrl" => @"\x00-\x1f\x7f", "print" => @"\x20-~", "graph" => "!-~", "ascii" => @"\x00-\x7f", _ => null
                    };
                    if (of == null || named.Groups[1].Length > 0) throw Bad("invalid character class range: " + named.Value);
                    sb.Append(of);
                    i += named.Length - 1;
                    continue;
                }
                if (i + 2 < p.Length && p[i + 1] == '-' && p[i + 2] is not (']' or '\\' or '[') && p[i] != '\\' && p[i] > p[i + 2]) throw Bad($"invalid character class range: {p[i..(i + 3)]}");
                if (p[i] == '\\') Escape(ref i, true);
                else if (p[i] is '[' or ']') sb.Append('\\').Append(p[i]);
                else sb.Append(p[i]);
            }
            sb.Append(']');
        }
    }
}
