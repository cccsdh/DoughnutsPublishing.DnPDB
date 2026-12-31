using System.Text;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What Oracle writes differently, turned into the same tree as ISO SQL.</summary>
internal sealed partial class Parser
{
    private static readonly HashSet<string> OracleReserved = new(
        ("ACCESS ADD ALL ALTER AND ANY AS ASC AUDIT BETWEEN BY CHAR CHECK CLUSTER COLUMN COLUMN_VALUE COMMENT COMPRESS CONNECT CREATE CURRENT DATE DECIMAL DEFAULT DELETE DESC DISTINCT DROP ELSE EXCLUSIVE EXISTS " +
         "FILE FLOAT FOR FROM GRANT GROUP HAVING IDENTIFIED IMMEDIATE IN INCREMENT INDEX INITIAL INSERT INTEGER INTERSECT INTO IS LEVEL LIKE LOCK LONG MAXEXTENTS MINUS MLSLABEL MODE MODIFY NESTED_TABLE_ID " +
         "NOAUDIT NOCOMPRESS NOT NOWAIT NULL NUMBER OF OFFLINE ON ONLINE OPTION OR ORDER PCTFREE PRIOR PUBLIC RAW RENAME RESOURCE REVOKE ROW ROWID ROWNUM ROWS SELECT SESSION SET SHARE SIZE SMALLINT START " +
         "SUCCESSFUL SYNONYM SYSDATE TABLE THEN TO TRIGGER UID UNION UNIQUE UPDATE USER VALIDATE VALUES VARCHAR VARCHAR2 VIEW WHENEVER WHERE WITH").Split(' '));

    // Names of columns otherwise, but not aliases without AS
    private bool StartsOracleClause => Current.Kind == TokenKind.Word &&
        Current.Text is "JOIN" or "LEFT" or "RIGHT" or "FULL" or "INNER" or "CROSS" or "NATURAL" or "USING" or "FETCH" or "OFFSET" or "EXCEPT" or "RETURNING" or "RETURN" or "WHEN" or "END" or "PIVOT" or "UNPIVOT" or "MODEL" or "LOG" or "WINDOW" or "QUALIFY";

    /// <summary>The name of a column without an alias: its text, without blanks and in upper case.</summary>
    private string Unnamed(int first)
    {
        var sb = new StringBuilder();
        for (var i = first; i < _i; i++) sb.Append(_sql, _tokens[i].Start, _tokens[i].End - _tokens[i].Start);
        var text = _tokens[first..].Take(_i - first).Any(t => t.Kind == TokenKind.Quoted) ? sb.ToString() : sb.ToString().ToUpperInvariant();
        return new string([.. text.Where(c => !char.IsWhiteSpace(c))]);
    }

    // * stands alone, and FROM or the end follows
    private void CheckOracleItems(List<SelectItem> items)
    {
        if (items.Count > 1 && items.Find(i => i.Star && i.Qualifier == null) is { } star) throw Err.Syntax("* can only stand alone. Put the name of a table in front.", star.Pos).As(923);
        if (Current.Kind is TokenKind.Number or TokenKind.String or TokenKind.Quoted || Current.Kind == TokenKind.Word && !IsReserved(Current.Text) && !StartsOracleClause) throw Unexpected("FROM").As(923);
    }

    private static SqlType OracleNumberType(Token t) => t.Value.Kind == Kind.Double ? t.End > t.Start && t.Text[^1] is 'f' or 'F' ? SqlType.Real : SqlType.Double : SqlType.Number;

    // ---- Types

    private SqlType OracleType()
    {
        var position = Current.Start;
        if (Current.Kind != TokenKind.Word) throw Unexpected("a type");
        var word = _tokens[_i++].Text;
        switch (word)
        {
            case "NUMBER" or "NUMERIC" or "DECIMAL" or "DEC":
            {
                if (!TrySymbol("(")) return word == "NUMBER" ? SqlType.Number : OracleText.Whole;
                var precision = 38;
                var any = TrySymbol("*");
                if (!any) precision = Size();
                int? scale = TrySymbol(",") ? (int)Whole() : null;
                ExpectSymbol(")");
                if (any && scale is null or 0) return OracleText.Whole;
                if (precision is < 1 or > 38) throw Err.Make("42611", "numeric precision specifier is out of range (1 to 38)", position).As(1727);
                if (scale is < -84 or > 127) throw Err.Make("42611", "numeric scale specifier is out of range (-84 to 127)", position).As(1728);
                return SqlType.Number with { Length = precision, Scale = scale ?? 0 };
            }
            case "INTEGER" or "INT" or "SMALLINT": return OracleText.Whole;
            case "FLOAT":
            {
                var bits = 126;
                if (TrySymbol("(")) { bits = Size(); ExpectSymbol(")"); }
                if (bits is < 1 or > 126) throw Err.Make("42611", "floating point precision is out of range (1 to 126)", position).As(1724);
                return SqlType.Number with { Scale = bits };
            }
            case "REAL": return SqlType.Number with { Scale = 63 };
            case "DOUBLE": Expect("PRECISION"); return SqlType.Number with { Scale = 126 };
            case "BINARY_FLOAT": return SqlType.Real;
            case "BINARY_DOUBLE": return SqlType.Double;
            case "CHAR" or "CHARACTER" or "NCHAR" or "NATIONAL":
            {
                var national = word is "NCHAR" or "NATIONAL";
                if (word == "NATIONAL" && !Try("CHARACTER")) Expect("CHAR");
                return Text(Try("VARYING") ? SqlTypeCode.VarChar : SqlTypeCode.Char, national);
            }
            case "VARCHAR2" or "VARCHAR" or "NVARCHAR2": return Text(SqlTypeCode.VarChar, word[0] == 'N');
            case "LONG": return Try("RAW") ? SqlType.Blob : SqlType.Clob;
            case "CLOB": return SqlType.Clob;
            case "NCLOB": return SqlType.Clob with { Variant = Variant.National };
            case "BLOB": return SqlType.Blob;
            case "RAW":
            {
                if (!TrySymbol("(")) { if (IsIn("CAST")) return SqlType.VarBinary; throw Err.Make("42611", "missing left parenthesis", position).As(906); }
                var n = Size();
                ExpectSymbol(")");
                return n is >= 1 and <= 32767 ? new SqlType(SqlTypeCode.VarBinary, n) : throw Err.Make("42611", "specified length too long for its datatype", position).As(910);
            }
            case "DATE": return SqlType.OracleDate;
            case "TIMESTAMP":
            {
                var digits = Fraction(6);
                if (!Try("WITH")) return new SqlType(SqlTypeCode.Timestamp, -1, digits);
                var local = Try("LOCAL");
                Expect("TIME");
                Expect("ZONE");
                return new SqlType(SqlTypeCode.TimestampTz, -1, digits) { Variant = local ? Variant.LocalZone : Variant.None };
            }
            case "INTERVAL":
            {
                if (Try("YEAR"))
                {
                    var years = Fraction(2);
                    Expect("TO");
                    Expect("MONTH");
                    return new SqlType(SqlTypeCode.IntervalYM, years, 0, IntervalField.Year, IntervalField.Month);
                }
                Expect("DAY");
                var days = Fraction(2);
                Expect("TO");
                Expect("SECOND");
                return new SqlType(SqlTypeCode.IntervalDT, days, Fraction(6), IntervalField.Day, IntervalField.Second);
            }
            case "BOOLEAN" or "BOOL": return SqlType.Boolean;
            case "JSON": return SqlType.Json;
            case "XMLTYPE" or "SDO_GEOMETRY" or "VECTOR" or "BFILE": throw Err.Unsupported($"The type {word}", position);
        }
        throw Err.Make("42704", $"Unknown type {word}.", position).As(902);

        int Fraction(int normal)
        {
            if (!TrySymbol("(")) return normal;
            var n = Size();
            ExpectSymbol(")");
            return n <= 9 ? n : throw Err.Make("42611", "datetime/interval precision is out of range (0 to 9)", position).As(30088);
        }

        bool IsIn(string _) => IsSymbol(")");

        SqlType Text(SqlTypeCode code, bool national)
        {
            if (!TrySymbol("("))
            {
                if (code == SqlTypeCode.VarChar && !IsSymbol(")")) throw Err.Make("42611", "missing left parenthesis", position).As(906);
                return new SqlType(code, code == SqlTypeCode.Char ? 1 : 4000) { Variant = national ? Variant.National : Variant.None };
            }
            var n = Size();
            var chars = Try("CHAR");
            if (!chars) Try("BYTE");
            ExpectSymbol(")");
            if (n == 0) throw Err.Make("42611", "zero-length columns are not allowed", position).As(1723);
            if (n > (code == SqlTypeCode.Char ? 2000 : 32767)) throw Err.Make("42611", "specified length too long for its datatype", position).As(910);
            return new SqlType(code, n) { Variant = national ? Variant.National : chars ? Variant.Characters : Variant.None };
        }
    }

    // ---- Expressions

    private Expr? OraclePrimary(Token t)
    {
        switch (t.Text)
        {
            case "SYSDATE" or "SYSTIMESTAMP" or "USER" or "UID" or "SESSIONTIMEZONE" or "DBTIMEZONE" or "CURRENT_DATE" when !IsSymbolAt(1, ".") && !IsSymbolAt(1, "("):
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "SYSTIMESTAMP" when IsSymbolAt(1, "("):
                _i += 2;
                Size();
                ExpectSymbol(")");
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "DATE" when Peek().Kind == TokenKind.String:
                _i += 2;
                return Convert.TryDate(Previous.Text, out var date) ? new LiteralExpr(SqlValue.Timestamp(date.Bits * TimeSpan.TicksPerDay), SqlType.OracleDate) { Pos = t.Start }
                    : throw Err.Make("22007", $"'{Previous.Text}' is not a valid DATE.", t.Start).As(1861);
            case "TIMESTAMP" when Peek().Kind == TokenKind.String:
            {
                _i += 2;
                var text = Previous.Text;
                if (!Convert.TryTimestamp(text, out var ticks, out var offset)) throw Err.Make("22007", $"'{text}' is not a valid TIMESTAMP.", t.Start).As(1861);
                return offset is { } o ? new LiteralExpr(SqlValue.TimestampTz(ticks - o * TimeSpan.TicksPerMinute, o), new SqlType(SqlTypeCode.TimestampTz, -1, 9)) { Pos = t.Start }
                    : new LiteralExpr(SqlValue.Timestamp(ticks), new SqlType(SqlTypeCode.Timestamp, -1, 9)) { Pos = t.Start };
            }
        }
        return null;
    }

    // ---- Definitions

    private bool OracleSequenceOption(bool identity, HashSet<string> given, ref SequenceOptions o)
    {
        if (Try("NOCACHE") || Try("NOORDER") || Try("ORDER") || Try("NOKEEP") || Try("KEEP") || Try("NOSCALE") || Try("GLOBAL") || Try("NOPARTITION")) return true;
        if (Try("NOCYCLE")) { o = o with { Cycle = false }; given.Add("CYCLE"); return true; }
        if (Try("NOMINVALUE")) { given.Add("MIN"); return true; }
        if (Try("NOMAXVALUE")) { given.Add("MAX"); return true; }
        // Exported scripts say MAXVALUE 9999999999999999999999999999
        if ((Is("MAXVALUE") || Is("MINVALUE")) && (Peek().Kind == TokenKind.Number && Peek().Value.Kind == Kind.Decimal || IsSymbolAt(1, "-") && Peek(2).Value.Kind == Kind.Decimal))
        {
            given.Add(_tokens[_i++].Text[..3]);
            TrySymbol("-");
            _i++;
            return true;
        }
        if (identity && Try("LIMIT")) { Expect("VALUE"); return true; }
        return false;
    }

    private ColumnSpec? OracleColumnOption(ColumnSpec column)
    {
        if (Is("DEFAULT") && IsAt(1, "ON") && IsAt(2, "NULL"))
        {
            _i += 3;
            if (Try("FOR", "INSERT")) { if (Try("AND")) throw Err.Unsupported("DEFAULT ON NULL FOR INSERT AND UPDATE", Previous.Start); Expect("ONLY"); }
            return column with { Default = Source(ParseAdditive), Stored = true, NotNull = true };
        }
        if (Is("GENERATED") || Is("AS") && IsSymbolAt(1, "("))
        {
            var always = false;
            var onNull = false;
            if (Try("GENERATED"))
            {
                always = Try("ALWAYS");
                if (!always)
                {
                    Expect("BY");
                    Expect("DEFAULT");
                    if (Try("ON")) { Expect("NULL"); onNull = true; }
                }
            }
            Expect("AS");
            if (Try("IDENTITY")) return column with { Identity = OracleIdentity(), IdentityAlways = always, Stored = onNull, NotNull = true };
            column = column with { Generated = InParentheses() };
            Try("VIRTUAL");
            return column;
        }
        if (Try("NOT", "NULL")) { OracleConstraintState(); return column with { NotNull = true }; }
        if (Try("VISIBLE")) return column;
        if (Is("INVISIBLE")) throw Err.Unsupported("INVISIBLE", Current.Start);
        return null;
    }

    private SequenceOptions OracleIdentity()
    {
        if (!TrySymbol("(")) return ParseSequenceOptions(false, []);
        var o = ParseSequenceOptions(true, []);
        ExpectSymbol(")");
        return o;
    }

    // What says that a constraint holds, as exported scripts do
    private bool OracleConstraintState()
    {
        var any = false;
        while (Try("ENABLE") || Try("VALIDATE") || Try("NORELY")) any = true;
        return any;
    }

    // ---- Statements

    private Statement? OracleStatement()
    {
        if (Is("ALTER") && IsAt(1, "SESSION"))
        {
            _i += 2;
            if (Try("ENABLE") || Try("DISABLE") || Try("ADVISE") || Try("CLOSE"))
            {
                // PARALLEL DML, RESUMABLE, COMMIT IN PROCEDURE and the like
                while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
                return new NoStatement();
            }
            Expect("SET");
            var settings = new List<(string, string)>();
            do
            {
                var name = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("a setting");
                if (name == "EVENTS") { _i++; continue; }
                ExpectSymbol("=");
                var t = _tokens[_i++];
                if (t.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.String or TokenKind.Number)) { _i--; throw Unexpected("a value"); }
                settings.Add((name, t.Kind == TokenKind.Number ? _sql[t.Start..t.End] : t.Text));
            } while (Current.Kind == TokenKind.Word);
            return new SetStatement("ORACLE", settings.ToArray());
        }
        if (Is("COMMIT") || Is("ROLLBACK") && !IsAt(1, "TO") && !IsAt(2, "TO"))
        {
            var commit = Is("COMMIT");
            _i++;
            Try("WORK");
            if (commit && Try("COMMENT")) _i++;
            if (commit && Try("WRITE")) while (Current is { Kind: TokenKind.Word, Text: "WAIT" or "NOWAIT" or "IMMEDIATE" or "BATCH" }) _i++;
            return new TransactionStatement(commit ? TxAction.Commit : TxAction.Rollback, null, null);
        }
        if (Is("BEGIN") || Is("DECLARE") || Is("CALL")) throw Err.Unsupported("PL/SQL", Current.Start);
        return null;
    }
}
