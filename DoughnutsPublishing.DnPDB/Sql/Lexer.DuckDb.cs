using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class Lexer
{
    /// <summary>What DuckDB writes in its own way: $name, $$text$$, E'text', blobs, bit strings, numbers, and operators of any characters. True when it added a token.</summary>
    private static bool Duck(string sql, ref int i, List<Token> tokens)
    {
        var (c, start) = (sql[i], i);
        var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
        if (c == '$')
        {
            var end = i + 1;
            while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_')) end++;
            if (end < sql.Length && sql[end] == '$' && !char.IsAsciiDigit(next))
            {
                var tag = sql[start..(end + 1)];
                var close = sql.IndexOf(tag, end + 1, StringComparison.Ordinal);
                if (close < 0) throw Err.Syntax("unterminated dollar-quoted string", start);
                i = close + tag.Length;
                tokens.Add(new(TokenKind.String, sql[(end + 1)..close], start, i));
                return true;
            }
            if (end == i + 1) throw Err.Syntax("syntax error at or near \"$\"", start);
            i = end;
            var name = sql[(start + 1)..end];
            if (!char.IsAsciiDigit(next)) tokens.Add(new(TokenKind.Parameter, name, start, i, SqlValue.True));
            else if (int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 65535) tokens.Add(new(TokenKind.Parameter, sql[start..i], start, i, SqlValue.Int(n)));
            else throw Err.Syntax("Parameter numbers begin with 1.", start);
            return true;
        }
        if (c is 'E' or 'e' && next == '\'')
        {
            tokens.Add(new(TokenKind.String, Escaped(sql, ref i), start, i));
            return true;
        }
        if (c is 'X' or 'x' && next == '\'')
        {
            i++;
            var digits = Quoted(sql, ref i, '\'');
            if (digits.Length % 2 != 0) throw Err.Syntax("Hex string literal must have an even number of hex digits", start);
            try { tokens.Add(new(TokenKind.Binary, digits, start, i, SqlValue.Bytes(System.Convert.FromHexString(digits)))); }
            catch (FormatException) { throw Err.Syntax("Invalid hex string literal", start); }
            return true;
        }
        if (c is 'B' or 'b' && next == '\'')
        {
            i++;
            tokens.Add(new(TokenKind.Binary, "B" + Quoted(sql, ref i, '\''), start, i));
            return true;
        }
        if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next) && !(tokens.Count > 0 && tokens[^1].End == i && tokens[^1].Kind is TokenKind.Word or TokenKind.Quoted))
        {
            tokens.Add(DuckNumber(sql, ref i));
            return true;
        }
        if (c == '?')
        {
            tokens.Add(new(TokenKind.Parameter, "", start, ++i));
            return true;
        }
        if (OperatorCharacters.Contains(c) && !(c == '@' && (char.IsLetter(next) || next == '_')))
        {
            while (i < sql.Length && OperatorCharacters.Contains(sql[i]) && sql[i] != '?')
            {
                var after = i + 1 < sql.Length ? sql[i + 1] : '\0';
                if (sql[i] == '-' && after == '-' || sql[i] == '/' && after == '*') break;
                // =@name
                if (sql[i] == '@' && i > start && (char.IsLetter(after) || after == '_')) break;
                i++;
            }
            if (sql.AsSpan(start, i - start).IndexOfAny("~!@#%^&|`") < 0) while (i - start > 1 && sql[i - 1] is '+' or '-' && i - start > 1) i--;
            var symbol = sql[start..i];
            tokens.Add(new(TokenKind.Symbol, symbol switch { "!=" => "<>", "==" => "=", _ => symbol }, start, i));
            return true;
        }
        if (c == ':')
        {
            // {'a': 1}, [1:2], lambda x: x + 1 and a: 42. A parameter stands where a value can begin.
            var symbol = next == ':' ? "::" : next == '=' ? ":=" : (char.IsLetter(next) || next == '_') && (i == 0 || char.IsWhiteSpace(sql[i - 1]) || "(,=<>+-*/|".Contains(sql[i - 1])) ? null : ":";
            if (symbol == null) return false;
            i += symbol.Length;
            tokens.Add(new(TokenKind.Symbol, symbol, start, i));
            return true;
        }
        if (c is '[' or ']')
        {
            tokens.Add(new(TokenKind.Symbol, sql[start..++i], start, i));
            return true;
        }
        return false;
    }

    // 1_000, .5, 5. and 1e3, which alone is a DOUBLE. What does not fit is left to what follows: 1a is 1 AS a.
    private static Token DuckNumber(string sql, ref int i)
    {
        var start = i;
        while (i < sql.Length && Digit(i)) i++;
        if (i < sql.Length && sql[i] == '.')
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
        var text = sql[start..i].Replace("_", "");
        SqlValue v;
        if (exponent) v = SqlValue.Dbl(double.Parse(text, CultureInfo.InvariantCulture));
        else if (!text.Contains('.') && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) v = SqlValue.Int(n);
        // More than 38 digits are a DOUBLE
        else if (text.Contains('.') && text.Count(char.IsAsciiDigit) > 38) v = SqlValue.Dbl(double.Parse(text, CultureInfo.InvariantCulture));
        else if (text.Count(char.IsAsciiDigit) <= 29 && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)) v = SqlValue.Dec(d);
        else throw Err.Make("22003", $"Out of Range Error: {text} has more than {SqlType.MaxPrecision} digits, which is the most that a number has here.", start);
        return new(TokenKind.Number, text, start, i, v);

        bool Digit(int k) => char.IsAsciiDigit(sql[k]) || sql[k] == '_' && k > start && char.IsAsciiDigit(sql[k - 1]) && k + 1 < sql.Length && char.IsAsciiDigit(sql[k + 1]);
    }
}
