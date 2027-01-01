using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class Lexer
{
    private const string OperatorCharacters = "+-*/<>=~!@#%^&|`?";

    // Whether the statement that ends here is COPY ... FROM stdin
    private static bool Copies(List<Token> tokens)
    {
        var from = tokens.FindLastIndex(t => t is { Kind: TokenKind.Symbol, Text: ";" }) + 1;
        if (from >= tokens.Count || tokens[from] is not { Kind: TokenKind.Word, Text: "COPY" }) return false;
        for (var i = from; i + 1 < tokens.Count; i++) if (tokens[i] is { Kind: TokenKind.Word, Text: "FROM" } && tokens[i + 1] is { Kind: TokenKind.Word, Text: "STDIN" }) return true;
        return false;
    }

    /// <summary>What PostgreSQL writes in its own way: $1, $$text$$, E'text', numbers, and operators of any characters. True when it added a token.</summary>
    private static bool Postgres(string sql, ref int i, List<Token> tokens)
    {
        var (c, start) = (sql[i], i);
        var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
        if (c == ';' && Copies(tokens))
        {
            // The data of COPY ... FROM stdin follows, up to a line with \.
            tokens.Add(new(TokenKind.Symbol, ";", i, ++i));
            var end = sql.IndexOf('\n', i);
            var first = end < 0 ? sql.Length : end + 1;
            var line = first;
            for (; line < sql.Length; line = end + 1)
            {
                end = sql.IndexOf('\n', line) is >= 0 and var n ? n : sql.Length;
                if (sql.AsSpan(line, end - line).TrimEnd('\r') is "\\.") break;
            }
            var data = sql[first..Math.Min(line, sql.Length)];
            tokens.Add(new(TokenKind.String, data, i, i = line < sql.Length ? Math.Min(end + 1, sql.Length) : sql.Length));
            tokens.Add(new(TokenKind.Symbol, ";", i, i));
            return true;
        }
        // Commands of psql, such as \connect, stand on a line of their own
        if (c == '\\' && (tokens.Count == 0 || tokens[^1] is { Kind: TokenKind.Symbol, Text: ";" } || sql.LastIndexOf('\n', i) is var before && sql.AsSpan(before + 1, i - before - 1).IsWhiteSpace()))
        {
            i = sql.IndexOf('\n', i) is >= 0 and var end ? end + 1 : sql.Length;
            return true;
        }
        if (c == '$')
        {
            if (char.IsAsciiDigit(next))
            {
                i++;
                while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
                if (!int.TryParse(sql.AsSpan(start + 1, i - start - 1), out var n) || n is < 1 or > 65535) throw Err.Make("42P02", $"There is no parameter {sql[start..i]}.", start);
                tokens.Add(new(TokenKind.Parameter, sql[start..i], start, i, SqlValue.Int(n)));
                return true;
            }
            var end = i + 1;
            while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_')) end++;
            if (end >= sql.Length || sql[end] != '$') throw Err.Syntax("Unexpected character '$'.", start);
            var tag = sql[start..(end + 1)];
            var close = sql.IndexOf(tag, end + 1, StringComparison.Ordinal);
            if (close < 0) throw Err.Syntax($"The string that begins with {tag} is not closed.", start);
            i = close + tag.Length;
            tokens.Add(new(TokenKind.String, sql[(end + 1)..close], start, i));
            return true;
        }
        if (c is 'E' or 'e' && next == '\'')
        {
            tokens.Add(new(TokenKind.String, Escaped(sql, ref i), start, i));
            return true;
        }
        if (c is 'B' or 'b' or 'X' or 'x' && next == '\'') throw Err.Unsupported("A bit string", start);
        if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next))
        {
            tokens.Add(PostgresNumber(sql, ref i));
            return true;
        }
        if (c == '?' || OperatorCharacters.Contains(c) && !(c == '@' && (char.IsLetter(next) || next == '_')))
        {
            while (i < sql.Length && OperatorCharacters.Contains(sql[i]))
            {
                var after = i + 1 < sql.Length ? sql[i + 1] : '\0';
                if (sql[i] == '-' && after == '-' || sql[i] == '/' && after == '*') break;
                // =@name
                if (sql[i] == '@' && (char.IsLetter(after) || after == '_')) break;
                i++;
            }
            // =-1 is two operators, and @- is one
            if (sql.AsSpan(start, i - start).IndexOfAny("~!@#%^&|`?") < 0) while (i - start > 1 && sql[i - 1] is '+' or '-' && i - start > 1) i--;
            var symbol = sql[start..i];
            tokens.Add(new(TokenKind.Symbol, symbol == "!=" ? "<>" : symbol, start, i));
            return true;
        }
        if (c == ':')
        {
            // In a[1:n], a colon stands alone
            var symbol = next == ':' ? "::" : next == '=' ? ":=" : InBrackets(tokens) ? ":" : null;
            if (symbol == null) return false;
            i += symbol.Length;
            tokens.Add(new(TokenKind.Symbol, symbol, start, i));
            return true;
        }
        if (c is '[' or ']' || c == '.' && next == '.')
        {
            i += c == '.' ? 2 : 1;
            tokens.Add(new(TokenKind.Symbol, sql[start..i], start, i));
            return true;
        }
        return false;
    }

    private static bool InBrackets(List<Token> tokens)
    {
        var depth = 0;
        for (var k = tokens.Count - 1; k >= 0; k--)
        {
            if (tokens[k].Kind != TokenKind.Symbol) continue;
            if (tokens[k].Text is "]" or ")") depth++;
            else if (tokens[k].Text is "[" or "(" && depth-- == 0) return tokens[k].Text == "[";
            else if (tokens[k].Text == ";") return false;
        }
        return false;
    }

    // E'a\n\'b\''
    private static string Escaped(string sql, ref int i)
    {
        var start = i;
        var sb = new StringBuilder();
        for (i += 2; ; i++)
        {
            if (i >= sql.Length) throw Err.Syntax("The string is not closed.", start);
            var c = sql[i];
            if (c == '\'')
            {
                if (i + 1 < sql.Length && sql[i + 1] == '\'') { sb.Append('\''); i++; continue; }
                i++;
                return sb.ToString();
            }
            if (c != '\\' || i + 1 >= sql.Length) { sb.Append(c); continue; }
            c = sql[++i];
            switch (c)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'x' when i + 1 < sql.Length && char.IsAsciiHexDigit(sql[i + 1]): sb.Append((char)Digits(sql, ref i, 2, 16)); break;
                case 'u': sb.Append((char)Digits(sql, ref i, 4, 16)); break;
                case 'U': sb.Append(char.ConvertFromUtf32(Digits(sql, ref i, 8, 16))); break;
                case >= '0' and <= '7': i--; sb.Append((char)Digits(sql, ref i, 3, 8)); break;
                default: sb.Append(c); break;
            }
        }
    }

    // Reads up to so many digits, and ends on the last
    private static int Digits(string sql, ref int i, int most, int radix)
    {
        int n = 0, k = 0;
        while (k < most && i + 1 < sql.Length && char.IsAsciiHexDigit(sql[i + 1]) && (radix == 16 || sql[i + 1] < '8')) { n = n * radix + System.Convert.ToInt32(sql[++i].ToString(), 16); k++; }
        return radix == 16 && most > 2 && k < most || n > 0x10FFFF ? throw Err.Make("22025", "Invalid Unicode escape.", i) : n;
    }

    // 1e3 is a numeric, and 1..10 a range
    private static Token PostgresNumber(string sql, ref int i)
    {
        var start = i;
        if (sql[i] == '0' && i + 1 < sql.Length && char.ToLowerInvariant(sql[i + 1]) is 'x' or 'o' or 'b') return Number(sql, ref i, false);
        while (i < sql.Length && Digit(i)) i++;
        if (i < sql.Length && sql[i] == '.' && !(i + 1 < sql.Length && sql[i + 1] == '.'))
        {
            i++;
            while (i < sql.Length && Digit(i)) i++;
        }
        var exponent = false;
        if (i + 1 < sql.Length && sql[i] is 'e' or 'E' && i + 1 < sql.Length && (char.IsAsciiDigit(sql[i + 1]) || sql[i + 1] is '+' or '-' && i + 2 < sql.Length && char.IsAsciiDigit(sql[i + 2])))
        {
            exponent = true;
            i += 2;
            while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
        }
        if (i < sql.Length && (char.IsLetter(sql[i]) || sql[i] == '_')) throw Err.Syntax($"Invalid number '{sql[start..(i + 1)]}'.", start);
        var text = sql[start..i].Replace("_", "");
        if (!exponent && !text.Contains('.') && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return new(TokenKind.Number, text, start, i, SqlValue.Int(n));
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) throw Err.Make("22003", $"{text} has more than {SqlType.MaxPrecision} digits.", start);
        return new(TokenKind.Number, text, start, i, SqlValue.Dec(d));

        bool Digit(int k) => char.IsAsciiDigit(sql[k]) || sql[k] == '_' && k > start && k + 1 < sql.Length && char.IsAsciiDigit(sql[k + 1]);
    }
}
