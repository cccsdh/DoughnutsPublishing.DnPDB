using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class Lexer
{
    private static readonly string[] MySqlSymbols = ["<=>", "->>", "->", "<>", "<=", ">=", "<<", ">>", ":="];
    // What stands before a string and says how it is written
    private static readonly HashSet<string> Charsets = ["_UTF8MB4", "_UTF8", "_UTF8MB3", "_LATIN1", "_ASCII", "_UTF16", "_UCS2", "_UTF32", "_CP1252"];

    /// <summary>What stands in front of a definition that was not written in the usual sql_mode.</summary>
    public static string MySqlMark(LexModes modes) => modes == LexModes.None ? "" : $"/*m:{(int)modes}*/";

    private static List<Token> ReadMySql(string sql, LexModes modes)
    {
        var tokens = new List<Token>(sql.Length / 4 + 4);
        var i = 0;
        if (sql.StartsWith("/*m:") && sql.Length > 6) { modes = (LexModes)(sql[4] - '0'); i = 7; }
        // Whether the text of /*!40101 ... */ is being read
        var conditional = false;
        // What ends a statement. Clients read DELIMITER themselves, and scripts are full of it.
        var delimiter = ";";
        while (true)
        {
            i = SkipMySql(sql, i, ref conditional);
            if (i >= sql.Length) break;
            int start = i;
            if (delimiter != ";" && string.CompareOrdinal(sql, i, delimiter, 0, delimiter.Length) == 0) { tokens.Add(new(TokenKind.Symbol, ";", start, i += delimiter.Length)); continue; }
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '\'' || c == '"' && (modes & LexModes.AnsiQuotes) == 0) { AddString(MySqlString(sql, ref i, modes), start); continue; }
            if (c is '`' or '"')
            {
                var name = Quoted(sql, ref i, c);
                if (name.Length == 0) throw Err.Syntax("A quoted name cannot be empty.", start);
                tokens.Add(new(TokenKind.Quoted, name, start, i));
                continue;
            }
            if (next == '\'' && c is 'x' or 'X' or 'b' or 'B' or 'n' or 'N' && next == '\'')
            {
                i++;
                if (c is 'n' or 'N') { AddString(MySqlString(sql, ref i, modes), start); continue; }
                var digits = Quoted(sql, ref i, '\'');
                tokens.Add(new(TokenKind.Binary, digits, start, i, Digits(digits, c is 'x' or 'X', start)));
                continue;
            }
            if (c == '0' && next is 'x' or 'b' && c == '0')
            {
                var end = i + 2;
                while (end < sql.Length && (next == 'x' ? char.IsAsciiHexDigit(sql[end]) : sql[end] is '0' or '1')) end++;
                if (end > i + 2 && !(end < sql.Length && IsNamePart(sql[end])))
                {
                    i = end;
                    var digits = sql[(start + 2)..i];
                    tokens.Add(new(TokenKind.Binary, digits, start, i, Digits(next == 'x' && digits.Length % 2 != 0 ? "0" + digits : digits, next == 'x', start)));
                    continue;
                }
            }
            if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next) && !(tokens.Count > 0 && tokens[^1].End == i && tokens[^1].Kind is TokenKind.Word or TokenKind.Quoted))
            {
                // A name can start with a digit: 1st
                var end = i;
                while (end < sql.Length && char.IsAsciiDigit(sql[end])) end++;
                var isName = end < sql.Length && IsNamePart(sql[end]) && !(sql[end] is 'e' or 'E' && end + 1 < sql.Length && (char.IsAsciiDigit(sql[end + 1]) || sql[end + 1] is '+' or '-'));
                if (!isName) { tokens.Add(MySqlNumber(sql, ref i)); continue; }
            }
            if (IsNamePart(c))
            {
                // $$ can stand right behind END
                while (i < sql.Length && IsNamePart(sql[i]) && !(delimiter[0] == sql[i] && delimiter != ";" && string.CompareOrdinal(sql, i, delimiter, 0, delimiter.Length) == 0)) i++;
                var word = sql[start..i].ToUpperInvariant();
                if (word == "DELIMITER" && (tokens.Count == 0 || tokens[^1] is { Kind: TokenKind.Symbol, Text: ";" }))
                {
                    var end = sql.IndexOf('\n', i);
                    if (end < 0) end = sql.Length;
                    var given = sql[i..end].Trim();
                    if (given.Length > 0 && !given.StartsWith('=')) { delimiter = given; i = end; continue; }
                }
                if (c == '_' && (word == "_BINARY" || Charsets.Contains(word)))
                {
                    var at = SkipMySql(sql, i, ref conditional);
                    if (at < sql.Length && sql[at] is '\'' or '"')
                    {
                        i = at;
                        var text = MySqlString(sql, ref i, modes);
                        if (word == "_BINARY") tokens.Add(new(TokenKind.Binary, text, start, i, SqlValue.Bytes(Encoding.UTF8.GetBytes(text))));
                        else tokens.Add(new(TokenKind.String, text, start, i));
                        continue;
                    }
                    // _utf8mb4 X'41' and _binary 0x41
                    if (at + 1 < sql.Length && (sql[at] is 'x' or 'X' && sql[at + 1] == '\'' || sql[at] == '0' && sql[at + 1] == 'x')) continue;
                }
                tokens.Add(new(TokenKind.Word, word, start, i));
                continue;
            }
            if (c == '@')
            {
                i++;
                if (next == '@')
                {
                    i++;
                    while (i < sql.Length && (IsNamePart(sql[i]) || sql[i] == '.')) i++;
                    tokens.Add(new(TokenKind.Word, sql[start..i].Replace("`", "").ToUpperInvariant(), start, i));
                    continue;
                }
                if (next is '`' or '\'' or '"')
                {
                    var name = Quoted(sql, ref i, next);
                    tokens.Add(new(TokenKind.Parameter, name, start, i, SqlValue.True));
                    continue;
                }
                while (i < sql.Length && (IsNamePart(sql[i]) || sql[i] == '.')) i++;
                if (i == start + 1) throw Err.Syntax("Unexpected character '@'.", start);
                tokens.Add(new(TokenKind.Parameter, sql[(start + 1)..i], start, i, SqlValue.True));
                continue;
            }
            if (c == '?') { tokens.Add(new(TokenKind.Parameter, "", start, ++i)); continue; }
            if (c == '|' && next == '|')
            {
                i += 2;
                tokens.Add((modes & LexModes.PipesAsConcat) != 0 ? new(TokenKind.Symbol, "||", start, i) : new(TokenKind.Word, "OR", start, i));
                continue;
            }
            if (c == '&' && next == '&') { i += 2; tokens.Add(new(TokenKind.Word, "AND", start, i)); continue; }
            if (c == '!' && next == '=') { i += 2; tokens.Add(new(TokenKind.Symbol, "<>", start, i)); continue; }
            var rest = sql.AsSpan(i);
            string? symbol = null;
            foreach (var s in MySqlSymbols) if (rest.StartsWith(s)) { symbol = s; break; }
            symbol ??= "()+-*/%^&|~!,.;<>=:{}".Contains(c) ? c.ToString() : throw Err.Syntax($"Unexpected character '{c}'.", start);
            i += symbol.Length;
            tokens.Add(new(TokenKind.Symbol, symbol, start, i));
        }
        tokens.Add(new(TokenKind.End, "end of statement", sql.Length, sql.Length));
        return tokens;

        // Strings that follow each other are one
        void AddString(string text, int start)
        {
            if (tokens.Count > 0 && tokens[^1] is { Kind: TokenKind.String } before) tokens[^1] = before with { Text = before.Text + text, End = i };
            else tokens.Add(new(TokenKind.String, text, start, i));
        }
    }

    private static bool IsNamePart(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c >= '\x80' && !char.IsWhiteSpace(c);

    private static int SkipMySql(string sql, int i, ref bool conditional)
    {
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (char.IsWhiteSpace(c) || c == '\0' || c == '\uFEFF') i++;
            else if (c == '#' || c == '-' && next == '-' && (i + 2 >= sql.Length || char.IsWhiteSpace(sql[i + 2]) || char.IsControl(sql[i + 2])))
            {
                i = sql.IndexOf('\n', i);
                if (i < 0) return sql.Length;
            }
            else if (c == '*' && next == '/' && conditional) { conditional = false; i += 2; }
            else if (c == '/' && next == '*')
            {
                var start = i;
                if (i + 2 < sql.Length && sql[i + 2] == '!')
                {
                    // The version from which on this is to be read
                    i += 3;
                    var digits = i;
                    while (i < sql.Length && char.IsAsciiDigit(sql[i]) && i - digits < 6) i++;
                    if (i == digits || int.Parse(sql.AsSpan(digits, i - digits), CultureInfo.InvariantCulture) <= 90700) { conditional = true; continue; }
                }
                i = sql.IndexOf("*/", start + 2, StringComparison.Ordinal);
                if (i < 0) throw Err.Syntax("The comment is not closed.", start);
                i += 2;
            }
            else break;
        }
        return i;
    }

    private static string MySqlString(string sql, ref int i, LexModes modes)
    {
        var quote = sql[i];
        if ((modes & LexModes.NoBackslashEscapes) != 0) return Quoted(sql, ref i, quote);
        var start = i++;
        var end = sql.AsSpan(i).IndexOfAny(quote, '\\');
        if (end >= 0 && sql[i + end] == quote && !(i + end + 1 < sql.Length && sql[i + end + 1] == quote))
        {
            var plain = sql.Substring(i, end);
            i += end + 1;
            return plain;
        }
        var sb = new StringBuilder();
        while (true)
        {
            if (i >= sql.Length) throw Err.Syntax("The string is not closed.", start);
            var c = sql[i++];
            if (c == quote)
            {
                if (i < sql.Length && sql[i] == quote) { sb.Append(quote); i++; continue; }
                return sb.ToString();
            }
            if (c != '\\') { sb.Append(c); continue; }
            if (i >= sql.Length) throw Err.Syntax("The string is not closed.", start);
            c = sql[i++];
            sb.Append(c switch { '0' => "\0", 'n' => "\n", 't' => "\t", 'r' => "\r", 'b' => "\b", 'Z' => "\u001A", '%' => "\\%", '_' => "\\_", _ => c.ToString() });
        }
    }

    private static SqlValue Digits(string digits, bool hex, int position)
    {
        try
        {
            if (hex) return SqlValue.Bytes(System.Convert.FromHexString(digits));
            if (digits.Length == 0) return SqlValue.Bytes([]);
            digits = digits.PadLeft((digits.Length + 7) / 8 * 8, '0');
            return SqlValue.Bytes([.. Enumerable.Range(0, digits.Length / 8).Select(k => System.Convert.ToByte(digits.Substring(k * 8, 8), 2))]);
        }
        catch (FormatException) { throw Err.Syntax(hex ? "A hexadecimal literal holds pairs of hexadecimal digits." : "A bit literal holds only 0 and 1.", position); }
    }

    private static Token MySqlNumber(string sql, ref int i)
    {
        var start = i;
        bool dot = false, exponent = false;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsAsciiDigit(c)) i++;
            else if (c == '.' && !dot && !exponent) { dot = true; i++; }
            else if (c is 'e' or 'E' && !exponent && i + 1 < sql.Length && (char.IsAsciiDigit(sql[i + 1]) || sql[i + 1] is '+' or '-' && i + 2 < sql.Length && char.IsAsciiDigit(sql[i + 2]))) { exponent = true; i += 2; }
            else break;
        }
        var text = sql[start..i];
        SqlValue v;
        if (exponent)
        {
            var d = double.Parse(text, CultureInfo.InvariantCulture);
            v = double.IsFinite(d) ? SqlValue.Dbl(d) : throw Err.Make("22007", $"{text} is out of range.", start).As(1367);
        }
        else if (!dot && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) v = SqlValue.Int(n);
        else if (text.TrimStart('0').Count(char.IsAsciiDigit) <= 29 && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var m)) v = SqlValue.Dec(m);
        else throw Err.Make("22003", $"{text} has more than {SqlType.MaxPrecision} digits.", start).As(1690);
        return new(TokenKind.Number, text, start, i, v);
    }
}
