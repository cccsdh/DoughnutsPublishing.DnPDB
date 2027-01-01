using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

internal static partial class Lexer
{
    private static readonly (string, string)[] FirebirdSymbols =
        [("<>", "<>"), ("!=", "<>"), ("^=", "<>"), ("~=", "<>"), ("<=", "<="), (">=", ">="), ("!<", ">="), ("^<", ">="), ("~<", ">="), ("!>", "<="), ("^>", "<="), ("~>", "<="), ("||", "||"), (":=", ":="), ("=>", "=>")];

    private static bool InFirebirdName(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$';

    private static List<Token> ReadFirebird(string sql)
    {
        var tokens = new List<Token>(sql.Length / 4 + 4);
        var i = 0;
        while (true)
        {
            i = SkipOracle(sql, i);
            if (i >= sql.Length) break;
            var (start, c) = (i, sql[i]);
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '\'' || c is 'x' or 'X' or 'q' or 'Q' && next == '\'')
            {
                // Strings that follow each other are one
                var text = Text(sql, ref i);
                for (int at; (at = SkipOracle(sql, i)) < sql.Length && sql[at] == '\''; text += Quoted(sql, ref i, '\'')) i = at;
                if (c is not ('x' or 'X')) { tokens.Add(new(TokenKind.String, text, start, i)); continue; }
                try { tokens.Add(new(TokenKind.Binary, text, start, i, SqlValue.Bytes(System.Convert.FromHexString(text.Replace(" ", ""))))); }
                catch (FormatException) { throw Err.Syntax("A binary literal holds pairs of hexadecimal digits.", start); }
            }
            else if (c == '"')
            {
                // Blanks at the end do not count
                var name = Quoted(sql, ref i, '"').TrimEnd(' ');
                if (name.Length == 0) throw Err.Syntax("Zero length identifiers are not allowed", start);
                tokens.Add(new(TokenKind.Quoted, name, start, i));
            }
            else if (char.IsAsciiLetter(c))
            {
                while (i < sql.Length && InFirebirdName(sql[i])) i++;
                tokens.Add(new(TokenKind.Word, sql[start..i].ToUpperInvariant(), start, i));
            }
            // _UTF8 'text': the character set of a string, which is Unicode here anyway
            else if (c == '_' && char.IsAsciiLetter(next))
            {
                while (i < sql.Length && InFirebirdName(sql[i])) i++;
                var set = sql[(start + 1)..i].ToUpperInvariant();
                i = SkipOracle(sql, i);
                if (i >= sql.Length || sql[i] != '\'' || !FirebirdText.CharacterSets.Contains(set)) throw Err.Syntax($"Token unknown: _{set}", start);
                var text = Quoted(sql, ref i, '\'');
                tokens.Add(set == "OCTETS" ? new(TokenKind.Binary, text, start, i, SqlValue.Bytes(System.Text.Encoding.UTF8.GetBytes(text))) : new(TokenKind.String, text, start, i));
            }
            else if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next)) tokens.Add(FirebirdNumber(sql, ref i));
            // @name comes from .NET, and :name is a variable, too
            else if (c is ':' or '@' && (char.IsLetterOrDigit(next) || next is '_' or '"'))
            {
                i++;
                string name;
                if (next == '"') name = Quoted(sql, ref i, '"');
                else
                {
                    while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$')) i++;
                    name = sql[(start + 1)..i];
                }
                tokens.Add(new(TokenKind.Parameter, name, start, i, SqlValue.Bool(c == '@')));
            }
            else if (c == '?') tokens.Add(new(TokenKind.Parameter, "", start, ++i));
            else
            {
                var two = i + 1 < sql.Length ? sql.AsSpan(i, 2) : default;
                string? symbol = null;
                foreach (var (written, meant) in FirebirdSymbols) if (two.SequenceEqual(written)) symbol = meant;
                if (symbol != null) i += 2;
                else if ("()+-*/,.;<>=:[]{}^|!".Contains(c)) { symbol = c.ToString(); i++; }
                else throw Err.Syntax($"Token unknown: {c}", start);
                tokens.Add(new(TokenKind.Symbol, symbol, start, i));
            }
        }
        tokens.Add(new(TokenKind.End, "end of statement", sql.Length, sql.Length));
        return tokens;

        static string Text(string sql, ref int i)
        {
            if (sql[i] is '\'') return Quoted(sql, ref i, '\'');
            if (sql[i++] is 'x' or 'X') return Quoted(sql, ref i, '\'');
            // q'{it's}'
            var start = i - 1;
            if (++i >= sql.Length) throw Err.Syntax("The string is not closed.", start);
            var close = sql[i] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var other => other };
            var end = sql.IndexOf(close + "'", ++i, StringComparison.Ordinal);
            if (end < 0) throw Err.Syntax("The string is not closed.", start);
            var text = sql[i..end];
            i = end + 2;
            return text;
        }
    }

    private static Token FirebirdNumber(string sql, ref int i)
    {
        var start = i;
        if (sql[i] == '0' && i + 2 < sql.Length && sql[i + 1] is 'x' or 'X' && i + 2 < sql.Length && char.IsAsciiHexDigit(sql[i + 2]))
        {
            i += 2;
            while (i < sql.Length && char.IsAsciiHexDigit(sql[i])) i++;
            var digits = i - start - 2;
            if (digits > 32) throw Err.Syntax("Too many hexadecimal digits.", start);
            // Up to eight digits are an INTEGER, which can be negative, and up to sixteen a BIGINT
            var hex = System.Int128.Parse(sql.AsSpan(start + 2, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            if (digits <= 16) return new(TokenKind.Number, sql[start..i], start, i, SqlValue.Int(digits <= 8 ? (int)(uint)hex : (long)(ulong)hex));
            return new(TokenKind.Number, sql[start..i], start, i, Large(() => (decimal)hex));
        }
        while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
        var dot = i < sql.Length && sql[i] == '.';
        if (dot) { i++; while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++; }
        if (i < sql.Length && sql[i] is 'e' or 'E')
        {
            var k = i + 1;
            if (k < sql.Length && sql[k] is '+' or '-') k++;
            if (k < sql.Length && char.IsAsciiDigit(sql[k]))
            {
                i = k;
                while (i < sql.Length && char.IsAsciiDigit(sql[i])) i++;
                return new(TokenKind.Number, sql[start..i], start, i, SqlValue.Dbl(double.Parse(sql.AsSpan(start, i - start), CultureInfo.InvariantCulture)));
            }
        }
        if (i < sql.Length && InFirebirdName(sql[i])) throw Err.Syntax($"Token unknown: {sql[start..(i + 1)]}", start);
        var text = sql[start..i];
        if (!dot && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) return new(TokenKind.Number, text, start, i, SqlValue.Int(n));
        return new(TokenKind.Number, text, start, i, Large(() => decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)));

        SqlValue Large(Func<decimal> read)
        {
            try { return SqlValue.Dec(read()); }
            catch (OverflowException) { throw Err.Make("22003", $"{sql[start..]} is too large. DnPDB keeps numbers of up to {SqlType.MaxPrecision} digits.", start); }
        }
    }
}
