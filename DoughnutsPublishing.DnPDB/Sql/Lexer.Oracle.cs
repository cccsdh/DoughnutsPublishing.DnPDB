using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class Lexer
{
    private static readonly string[] OracleSymbols = ["<>", "<=", ">=", "||", "=>", ":=", "**", "..", "<<", ">>"];

    private static bool InOracleName(char c) => char.IsLetterOrDigit(c) || c is '_' or '$' or '#';

    private static List<Token> ReadOracle(string sql)
    {
        var tokens = new List<Token>(sql.Length / 4 + 4);
        var i = 0;
        while (true)
        {
            i = SkipOracle(sql, i);
            if (i >= sql.Length) break;
            var (start, c) = (i, sql[i]);
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            var national = c is 'n' or 'N';
            // 'it''s', N'x', q'[it's]' and Nq'[it's]'
            if (c == '\'' || national && next == '\'')
            {
                if (national) i++;
                tokens.Add(new(TokenKind.String, Quoted(sql, ref i, '\''), start, i));
                continue;
            }
            var mark = national && next is 'q' or 'Q' && national ? i + 1 : i;
            if (sql[mark] is 'q' or 'Q' && mark + 1 < sql.Length && sql[mark + 1] == '\'')
            {
                i = mark + 2;
                if (i >= sql.Length || char.IsWhiteSpace(sql[i])) throw Err.Syntax("The string is not closed.", start);
                var close = sql[i] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var other => other };
                var end = sql.IndexOf(close + "'", ++i, StringComparison.Ordinal);
                if (end < 0) throw Err.Syntax("The string is not closed.", start);
                tokens.Add(new(TokenKind.String, sql[i..end], start, i = end + 2));
                continue;
            }
            if (c == '"')
            {
                var name = Quoted(sql, ref i, '"');
                if (name.Length == 0) throw Err.Syntax("A quoted name cannot be empty.", start).As(1741);
                tokens.Add(new(TokenKind.Quoted, name, start, i));
            }
            else if (char.IsLetter(c))
            {
                while (i < sql.Length && InOracleName(sql[i])) i++;
                tokens.Add(new(TokenKind.Word, sql[start..i].ToUpperInvariant(), start, i));
            }
            else if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next)) tokens.Add(OracleNumber(sql, ref i));
            // :name and :1; @name comes from .NET
            else if (c is ':' or '@' && (char.IsLetterOrDigit(next) || next == '_'))
            {
                i++;
                while (i < sql.Length && InOracleName(sql[i])) i++;
                tokens.Add(new(TokenKind.Parameter, sql[(start + 1)..i], start, i, SqlValue.False));
            }
            // A slash on a line of its own ends a statement for SQL*Plus
            else if (c == '/' && IsAlone(sql, i)) tokens.Add(new(TokenKind.Symbol, ";", start, ++i));
            else
            {
                var two = i + 1 < sql.Length ? sql.AsSpan(i, 2) : default;
                var symbol = two is "!=" or "^=" or "~=" ? "<>" : null;
                foreach (var s in OracleSymbols) if (two.SequenceEqual(s)) symbol = s;
                if (symbol != null) i += 2;
                else if ("()+-*/,.;<>=:|%@[]{}?".Contains(c)) { symbol = c.ToString(); i++; }
                else throw Err.Syntax($"Unexpected character '{c}'.", start).As(911);
                tokens.Add(new(TokenKind.Symbol, symbol, start, i));
            }
        }
        tokens.Add(new(TokenKind.End, "end of statement", sql.Length, sql.Length));
        return tokens;
    }

    private static bool IsAlone(string sql, int i)
    {
        for (var k = i - 1; k >= 0 && sql[k] != '\n'; k--) if (!char.IsWhiteSpace(sql[k])) return false;
        for (var k = i + 1; k < sql.Length && sql[k] != '\n'; k++) if (!char.IsWhiteSpace(sql[k])) return false;
        return true;
    }

    // Comments do not nest here
    private static int SkipOracle(string sql, int i)
    {
        while (i < sql.Length)
        {
            if (char.IsWhiteSpace(sql[i])) { i++; continue; }
            var two = i + 1 < sql.Length ? sql.AsSpan(i, 2) : default;
            if (two is "--")
            {
                i = sql.IndexOf('\n', i);
                if (i < 0) return sql.Length;
            }
            else if (two is "/*")
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) throw Err.Syntax("The comment is not closed.", i).As(1742);
                i = end + 2;
            }
            else break;
        }
        return i;
    }

    private static Token OracleNumber(string sql, ref int i)
    {
        var start = i;
        while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
        // 1..10 is a range
        if (i < sql.Length && sql[i] == '.' && !(i + 1 < sql.Length && sql[i + 1] == '.'))
        {
            i++;
            while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
        }
        if (i < sql.Length && sql[i] is 'e' or 'E')
        {
            var k = i + 1;
            if (k < sql.Length && sql[k] is '+' or '-') k++;
            if (k < sql.Length && char.IsAsciiDigit(sql[k]))
            {
                i = k;
                while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
            }
        }
        var text = sql[start..i];
        if (i < sql.Length && sql[i] is 'f' or 'F' or 'd' or 'D' && (i + 1 == sql.Length || !InOracleName(sql[i + 1])))
        {
            var d = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
            var single = sql[i++] is 'f' or 'F';
            return new(TokenKind.Number, sql[start..i], start, i, SqlValue.Dbl(single ? (float)d : d));
        }
        if (long.TryParse(text, System.Globalization.NumberStyles.None, null, out var n)) return new(TokenKind.Number, text, start, i, SqlValue.Int(n));
        return new(TokenKind.Number, text, start, i, SqlValue.Dec(OracleText.TryNumber(text) ?? throw Err.Make("22003", $"{text} is too large. DnPDB keeps numbers of up to {SqlType.MaxPrecision} digits.", start)));
    }
}
