using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

internal enum TokenKind : byte { End, Word, Quoted, Number, String, Binary, Parameter, Symbol }

/// <summary>Words are in upper case, quoted names and strings are unescaped, and parameters are without their mark.</summary>
internal readonly record struct Token(TokenKind Kind, string Text, int Start, int End, SqlValue Value = default);

internal static partial class Lexer
{
    private static readonly string[] Symbols2 = ["<>", "<=", ">=", "||", "=>", "->"];

    private static readonly string[] TSqlSymbols = ["+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "::"];

    public static List<Token> Read(string sql, Dialect dialect)
    {
        if (dialect.MySql) return ReadMySql(sql, dialect.Modes);
        if (dialect.Oracle) return ReadOracle(sql);
        if (dialect.Firebird) return ReadFirebird(sql);
        var tokens = new List<Token>(sql.Length / 4 + 4);
        var i = 0;
        char? terminator = null;
        while (true)
        {
            var before = i;
            i = SkipBlank(sql, i);
            if (dialect.Db2Syntax && i > before) terminator = Terminator(sql[before..i]) ?? terminator;
            if (i >= sql.Length) break;
            var c = sql[i];
            var start = i;
            // db2 -td@, with or without --#SET TERMINATOR @
            if (dialect.Db2Syntax && (c == terminator || c == '@' && terminator == null && (i + 1 == sql.Length || char.IsWhiteSpace(sql[i + 1]))))
            {
                tokens.Add(new(TokenKind.Symbol, ";", start, ++i));
                continue;
            }
            if (dialect.TSql && TSql(sql, ref i, tokens)) continue;
            if (dialect.Postgres && Postgres(sql, ref i, tokens)) continue;
            if (dialect.Duck && Duck(sql, ref i, tokens)) continue;
            if (char.IsLetter(c) || c == '_')
            {
                if (i + 1 < sql.Length && sql[i + 1] == '\'' && c is 'N' or 'n' or 'X' or 'x' && i + 1 < sql.Length && sql[i + 1] == '\'')
                {
                    i++;
                    var text = Quoted(sql, ref i, '\'');
                    if (c is 'N' or 'n') { tokens.Add(new(TokenKind.String, text, start, i)); continue; }
                    try { tokens.Add(new(TokenKind.Binary, text, start, i, SqlValue.Bytes(System.Convert.FromHexString(text.Replace(" ", ""))))); }
                    catch (FormatException) { throw Err.Syntax("A binary literal holds pairs of hexadecimal digits.", start); }
                    continue;
                }
                if (c is 'U' or 'u' && i + 2 < sql.Length && sql[i + 1] == '&' && sql[i + 2] is '\'' or '"')
                {
                    var quote = sql[i + 2];
                    i += 2;
                    var text = Unescape(Quoted(sql, ref i, quote), start);
                    tokens.Add(new(quote == '"' ? TokenKind.Quoted : TokenKind.String, text, start, i));
                    continue;
                }
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$' || dialect.TSql && sql[i] is '#' or '@')) i++;
                tokens.Add(new(TokenKind.Word, sql[start..i].ToUpperInvariant(), start, i));
            }
            else if (char.IsAsciiDigit(c) || c == '.' && i + 1 < sql.Length && char.IsAsciiDigit(sql[i + 1]))
            {
                tokens.Add(Number(sql, ref i, dialect.Db2Syntax));
            }
            else if (c == '\'')
            {
                var text = Quoted(sql, ref i, '\'');
                // ISO joins literals that are separated by a line break
                while (!dialect.TSql)
                {
                    var next = SkipBlank(sql, i);
                    if (next >= sql.Length || sql[next] != '\'' || sql.AsSpan(i, next - i).IndexOf('\n') < 0) break;
                    i = next;
                    text += Quoted(sql, ref i, '\'');
                }
                tokens.Add(new(TokenKind.String, text, start, i));
            }
            else if (c == '"')
            {
                var text = Quoted(sql, ref i, '"');
                if (text.Length == 0) throw Err.Syntax("A quoted name cannot be empty.", start);
                // db2look fills names up with blanks, which do not count
                tokens.Add(new(TokenKind.Quoted, dialect.Db2Syntax && text.TrimEnd(' ') is { Length: > 0 } name ? name : text, start, i));
            }
            else if (c is '@' or ':' && i + 1 < sql.Length && (char.IsLetterOrDigit(sql[i + 1]) || sql[i + 1] == '_'))
            {
                i++;
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                tokens.Add(new(TokenKind.Parameter, sql[(start + 1)..i], start, i, SqlValue.Bool(c == '@')));
            }
            else if (c == '?')
            {
                i++;
                tokens.Add(new(TokenKind.Parameter, "", start, i));
            }
            else
            {
                var two = i + 1 < sql.Length ? sql.AsSpan(i, 2) : default;
                var hint = c switch
                {
                    '[' => "ISO SQL quotes names with double quotes: \"name\".",
                    '`' => "ISO SQL quotes names with double quotes: \"name\".",
                    '%' => "ISO SQL has the function MOD(a, b) instead of %.",
                    '!' => "ISO SQL writes 'not equal' as <>.",
                    _ => two is "::" ? "ISO SQL converts with CAST(value AS type) instead of ::." : null
                };
                if (dialect.Db2Syntax && two is "!=" or "^=")
                {
                    i += 2;
                    tokens.Add(new(TokenKind.Symbol, "<>", start, i));
                    continue;
                }
                if (hint != null) throw Err.Syntax(hint, start);
                string? symbol = null;
                foreach (var s in Symbols2)
                    if (two.SequenceEqual(s)) symbol = s;
                symbol ??= "()+-*/,.;<>=:|{}".Contains(c) ? c.ToString() : throw Err.Syntax($"Unexpected character '{c}'.", start);
                i += symbol.Length;
                tokens.Add(new(TokenKind.Symbol, symbol, start, i));
            }
        }
        tokens.Add(new(TokenKind.End, "end of statement", sql.Length, sql.Length));
        return tokens;
    }

    // What only T-SQL has. True when it added a token.
    private static bool TSql(string sql, ref int i, List<Token> tokens)
    {
        var (c, start) = (sql[i], i);
        var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
        if (c == '[')
        {
            var text = Quoted(sql, ref i, ']');
            if (text.Length == 0) throw Err.Syntax("A name in brackets cannot be empty.", start);
            tokens.Add(new(TokenKind.Quoted, text, start, i));
            return true;
        }
        if (c == '0' && next is 'x' or 'X' && c == '0')
        {
            i += 2;
            while (i < sql.Length && char.IsAsciiHexDigit(sql[i])) i++;
            var digits = sql[(start + 2)..i];
            tokens.Add(new(TokenKind.Binary, digits, start, i, SqlValue.Bytes(System.Convert.FromHexString(digits.Length % 2 == 0 ? digits : "0" + digits))));
            return true;
        }
        // $12.50 is money, and $action a word
        if (c == '$' && (char.IsAsciiDigit(next) || next == '.'))
        {
            i++;
            var number = Number(sql, ref i, false);
            tokens.Add(number with { Text = "$" + number.Text, Start = start, Value = SqlValue.Dec(number.Value.AsDecimal + 0.0000m) });
            return true;
        }
        if (c == '#' || c == '$' && char.IsLetter(next) || c == '@' && next == '@')
        {
            i++;
            while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$' or '#' or '@')) i++;
            tokens.Add(new(TokenKind.Word, sql[start..i].ToUpperInvariant(), start, i));
            return true;
        }
        if (c is 'G' or 'g' && next is 'O' or 'o' && c is 'G' or 'g' && EndsBatch(sql, ref i, out var times))
        {
            tokens.Add(new(TokenKind.Symbol, "GO", start, i, SqlValue.Int(times)));
            return true;
        }
        var two = i + 1 < sql.Length ? sql.AsSpan(i, 2) : default;
        var symbol = two is "!=" ? "<>" : two is "!<" ? ">=" : two is "!>" ? "<=" : null;
        foreach (var s in TSqlSymbols) if (two.SequenceEqual(s)) symbol = s;
        if (symbol != null) i += 2;
        else if (c is '%' or '&' or '^' or '~') { symbol = c.ToString(); i++; }
        else return false;
        tokens.Add(new(TokenKind.Symbol, symbol, start, i));
        return true;
    }

    // GO alone on a line, perhaps with a number
    private static bool EndsBatch(string sql, ref int i, out int times)
    {
        times = 1;
        var line = sql.LastIndexOf('\n', i, i + 1) + 1;
        if (!sql.AsSpan(line, i - line).IsWhiteSpace()) return false;
        var end = sql.IndexOf('\n', i);
        if (end < 0) end = sql.Length;
        var rest = sql.AsSpan(i + 2, end - i - 2);
        if (rest.IndexOf("--") is var comment and >= 0) rest = rest[..comment];
        rest = rest.Trim().TrimEnd(';').TrimEnd();
        if (rest.Length > 0 && !(sql[i + 2] is ' ' or '\t' && int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out times))) return false;
        i = end;
        return true;
    }

    // The last --#SET TERMINATOR in what stands between two tokens
    private static char? Terminator(string blank)
    {
        var at = blank.LastIndexOf("--#SET TERMINATOR", StringComparison.OrdinalIgnoreCase);
        var rest = at < 0 ? [] : blank.AsSpan(at + 17).TrimStart(' ');
        return rest.Length == 0 || char.IsWhiteSpace(rest[0]) ? null : rest[0];
    }

    private static int SkipBlank(string sql, int i)
    {
        while (i < sql.Length)
        {
            if (char.IsWhiteSpace(sql[i])) i++;
            else if (sql[i] == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                i = sql.IndexOf('\n', i);
                if (i < 0) return sql.Length;
            }
            else if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var start = i;
                var depth = 1;
                for (i += 2; depth > 0; )
                {
                    if (i + 1 >= sql.Length) throw Err.Syntax("The comment is not closed.", start);
                    if (sql[i] == '*' && sql[i + 1] == '/') { depth--; i += 2; }
                    else if (sql[i] == '/' && sql[i + 1] == '*') { depth++; i += 2; }
                    else i++;
                }
            }
            else break;
        }
        return i;
    }

    private static string Quoted(string sql, ref int i, char quote)
    {
        var start = i++;
        StringBuilder? sb = null;
        var from = i;
        while (true)
        {
            var end = sql.IndexOf(quote, i);
            if (end < 0) throw Err.Syntax(quote == '\'' ? "The string is not closed." : "The quoted name is not closed.", start);
            if (end + 1 < sql.Length && sql[end + 1] == quote)
            {
                (sb ??= new StringBuilder()).Append(sql, from, end + 1 - from);
                i = from = end + 2;
                continue;
            }
            i = end + 1;
            return sb == null ? sql[from..end] : sb.Append(sql, from, end - from).ToString();
        }
    }

    // U&'\00e9' and U&'\+01F600'
    private static string Unescape(string s, int position)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\') { sb.Append(s[i]); continue; }
            if (i + 1 < s.Length && s[i + 1] == '\\') { sb.Append('\\'); i++; continue; }
            var plus = i + 1 < s.Length && s[i + 1] == '+';
            int from = i + (plus ? 2 : 1), n = plus ? 6 : 4;
            if (from + n > s.Length || !int.TryParse(s.AsSpan(from, n), NumberStyles.AllowHexSpecifier, null, out var code)) throw Err.Syntax("Invalid Unicode escape.", position);
            if (plus) sb.Append(char.ConvertFromUtf32(code));
            else sb.Append((char)code);
            i = from + n - 1;
        }
        return sb.ToString();
    }

    private static Token Number(string sql, ref int i, bool units)
    {
        var start = i;
        if (sql[i] == '0' && i + 1 < sql.Length && char.ToLowerInvariant(sql[i + 1]) is 'x' or 'o' or 'b')
        {
            var radix = char.ToLowerInvariant(sql[i + 1]) switch { 'x' => 16, 'o' => 8, _ => 2 };
            i += 2;
            var from = i;
            while (i < sql.Length && (char.IsAsciiHexDigit(sql[i]) || sql[i] == '_')) i++;
            try
            {
                var value = System.Convert.ToUInt64(sql[from..i].Replace("_", ""), radix);
                return new(TokenKind.Number, sql[start..i], start, i, value <= long.MaxValue ? SqlValue.Int((long)value) : SqlValue.Dec(value));
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException) { throw Err.Syntax("Invalid number.", start); }
        }
        var (dot, exponent) = (false, false);
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsAsciiDigit(c) || c == '_' && i + 1 < sql.Length && char.IsAsciiDigit(sql[i + 1])) i++;
            else if (c == '.' && !dot && !exponent) { dot = true; i++; }
            else if (c is 'e' or 'E' && !exponent && i + 1 < sql.Length && (char.IsAsciiDigit(sql[i + 1]) || sql[i + 1] is '+' or '-' && i + 2 < sql.Length && char.IsAsciiDigit(sql[i + 2])))
            {
                exponent = true;
                i += 2;
            }
            else break;
        }
        // CLOB(1M)
        if (units && i + 1 < sql.Length && char.ToUpperInvariant(sql[i]) is 'K' or 'M' or 'G' && sql[i + 1] is ')' or ' ') units = false;
        else if (i < sql.Length && (char.IsLetter(sql[i]) || sql[i] == '_')) throw Err.Syntax($"Invalid number '{sql[start..(i + 1)]}'.", start);
        var text = sql[start..i].Replace("_", "");
        SqlValue v;
        if (exponent) v = SqlValue.Dbl(double.Parse(text, CultureInfo.InvariantCulture));
        else if (!dot && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) v = SqlValue.Int(n);
        else if (text.Count(char.IsAsciiDigit) - (text.StartsWith("0.") ? 1 : 0) <= 29 && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)) v = SqlValue.Dec(d);
        else throw Err.Make("22003", $"{text} has more than {SqlType.MaxPrecision} digits.", start);
        return new(TokenKind.Number, text, start, i, v);
    }
}
