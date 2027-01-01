using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What Firebird writes differently, turned into the same tree as ISO SQL.</summary>
internal sealed partial class Parser
{
    private static HashSet<string> FirebirdReserved => FirebirdReserved_.All;
    private static class FirebirdReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ADD ADMIN ALL ALTER AND ANY AS AT AVG BEGIN BETWEEN BIGINT BINARY BIT_LENGTH BLOB BOOLEAN BOTH BY CASE CAST CHAR CHARACTER CHARACTER_LENGTH CHAR_LENGTH CHECK CLOSE COLLATE COLUMN COMMENT COMMIT CONNECT " +
             "CONSTRAINT CORR COUNT COVAR_POP COVAR_SAMP CREATE CROSS CURRENT CURRENT_CONNECTION CURRENT_DATE CURRENT_ROLE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_TRANSACTION CURRENT_USER CURSOR DATE DAY DEC DECFLOAT " +
             "DECIMAL DECLARE DEFAULT DELETE DELETING DETERMINISTIC DISCONNECT DISTINCT DOUBLE DROP ELSE END ESCAPE EXECUTE EXISTS EXTERNAL EXTRACT FALSE FETCH FILTER FLOAT FOR FOREIGN FROM FULL FUNCTION GDSCODE GLOBAL " +
             "GRANT GROUP HAVING HOUR IN INDEX INNER INSENSITIVE INSERT INSERTING INT INT128 INTEGER INTO IS JOIN LATERAL LEADING LEFT LIKE LOCAL LOCALTIME LOCALTIMESTAMP LONG LOWER MAX MERGE MIN MINUTE MONTH NATIONAL " +
             "NATURAL NCHAR NO NOT NULL NUMERIC OCTET_LENGTH OF OFFSET ON ONLY OPEN OR ORDER OUTER OVER PARAMETER PLAN POSITION POST_EVENT PRECISION PRIMARY PROCEDURE PUBLICATION RDB$DB_KEY RDB$ERROR RDB$GET_CONTEXT " +
             "RDB$GET_TRANSACTION_CN RDB$RECORD_VERSION RDB$RESET_CONTEXT RDB$ROLE_IN_USE RDB$SET_CONTEXT RDB$SYSTEM_PRIVILEGE REAL RECORD_VERSION RECREATE RECURSIVE REFERENCES REGR_AVGX REGR_AVGY REGR_COUNT " +
             "REGR_INTERCEPT REGR_R2 REGR_SLOPE REGR_SXX REGR_SXY REGR_SYY RELEASE RESETTING RETURN RETURNING_VALUES RETURNS REVOKE RIGHT ROLLBACK ROW ROWS ROW_COUNT SAVEPOINT SCHEMA SCROLL SECOND SELECT SENSITIVE SET " +
             "SIMILAR SMALLINT SOME SQLCODE SQLSTATE START STDDEV_POP STDDEV_SAMP SUM TABLE THEN TIME TIMESTAMP TIMEZONE_HOUR TIMEZONE_MINUTE TO TRAILING TRIGGER TRIM TRUE UNBOUNDED UNION UNIQUE UNKNOWN UPDATE UPDATING " +
             "UPPER USER USING VALUE VALUES VARBINARY VARCHAR VARIABLE VARYING VAR_POP VAR_SAMP VIEW WHEN WHERE WHILE WINDOW WITH WITHOUT YEAR").Split(' '));
    }

    /// <summary>The name of the query in SINGULAR, whose columns need no names.</summary>
    internal const string Counted = "$SINGULAR";

    // Reserved words that are functions, too
    private static HashSet<string> FirebirdCallable => FirebirdCallable_.All;
    private static class FirebirdCallable_
    {
        public static readonly HashSet<string> All = new(
            ("AVG BIT_LENGTH CHARACTER_LENGTH CHAR_LENGTH CORR COUNT COVAR_POP COVAR_SAMP EXTRACT LEFT LOWER MAX MIN OCTET_LENGTH POSITION RDB$GET_CONTEXT RDB$GET_TRANSACTION_CN RDB$RESET_CONTEXT RDB$ROLE_IN_USE " +
             "RDB$SET_CONTEXT RDB$SYSTEM_PRIVILEGE REGR_AVGX REGR_AVGY REGR_COUNT REGR_INTERCEPT REGR_R2 REGR_SLOPE REGR_SXX REGR_SXY REGR_SYY RIGHT STDDEV_POP STDDEV_SAMP SUM TRIM UPPER VAR_POP VAR_SAMP").Split(' '));
    }

    private static SqlType FirebirdNumberType(Token t) => t.Value.Kind switch
    {
        Kind.Double => SqlType.Double,
        Kind.Integer => t.Value.Bits == (int)t.Value.Bits && !(t.Text.StartsWith("0X", StringComparison.OrdinalIgnoreCase) && t.Text.Length > 10) ? SqlType.Integer : SqlType.BigInt,
        _ => FirebirdText.Exact(t.Value.AsDecimal is var d && Math.Abs(new decimal(decimal.GetBits(d)[0], decimal.GetBits(d)[1], decimal.GetBits(d)[2], false, 0)) <= long.MaxValue && d.Scale > 0 ? 2 : 3, d.Scale)
    };

    // ---- Types

    private SqlType FirebirdType()
    {
        var position = Current.Start;
        if (Current.Kind == TokenKind.Quoted) return Domain(NameOf(_tokens[_i++]));
        if (Current.Kind != TokenKind.Word) throw Unexpected("a type");
        var word = _tokens[_i++].Text;
        switch (word)
        {
            case "SMALLINT": return SqlType.SmallInt;
            case "INTEGER" or "INT": return SqlType.Integer;
            case "BIGINT": return SqlType.BigInt;
            case "INT128": return FirebirdText.Int128;
            case "BOOLEAN": return SqlType.Boolean;
            case "REAL": return SqlType.Real;
            case "DOUBLE": Expect("PRECISION"); return SqlType.Double;
            case "FLOAT":
            {
                if (!TrySymbol("(")) return SqlType.Real;
                var bits = Size();
                ExpectSymbol(")");
                return bits is < 1 or > 53 ? throw Err.Make("42611", "The precision of FLOAT is 1 to 53.", position) : bits <= 24 ? SqlType.Real : SqlType.Double;
            }
            case "LONG":
                Expect("FLOAT");
                if (TrySymbol("(")) { Size(); ExpectSymbol(")"); }
                return SqlType.Double;
            case "DECFLOAT":
            {
                if (!TrySymbol("(")) return SqlType.DecFloat;
                var digits = Size();
                ExpectSymbol(")");
                return digits switch { 16 => FirebirdText.DecFloat16, 34 => SqlType.DecFloat, _ => throw Err.Make("42611", "DECFLOAT has 16 or 34 digits.", position) };
            }
            case "NUMERIC" or "DECIMAL" or "DEC":
            {
                int precision = 9, scale = 0;
                if (TrySymbol("("))
                {
                    precision = Size();
                    if (TrySymbol(",")) scale = Size();
                    ExpectSymbol(")");
                }
                if (precision is < 1 or > 38) throw Err.Make("42611", "Precision must be from 1 to 38", position);
                if (scale > precision) throw Err.Make("42611", "Scale must be between zero and precision", position);
                return new SqlType(SqlTypeCode.Numeric, precision, scale) { Variant = word == "NUMERIC" ? Variant.None : Variant.Decimal };
            }
            case "DATE": return SqlType.Date;
            case "TIME":
                return Zoned() ? throw Err.Unsupported("TIME WITH TIME ZONE", position) : FirebirdText.Time;
            case "TIMESTAMP": return Zoned() ? FirebirdText.TimestampTz : FirebirdText.Timestamp;
            case "CHAR" or "CHARACTER" or "NCHAR" or "NATIONAL":
                if (word == "NATIONAL" && !Try("CHARACTER")) Expect("CHAR");
                return Text(Try("VARYING"), word is "NCHAR" or "NATIONAL");
            case "VARCHAR": return Text(true, false);
            case "BINARY": return Bytes(Try("VARYING"));
            case "VARBINARY": return Bytes(true);
            case "BLOB":
            {
                var text = false;
                if (TrySymbol("("))
                {
                    // BLOB(80, 1)
                    Size();
                    if (TrySymbol(",")) text = Whole() == 1;
                    ExpectSymbol(")");
                }
                if (Try("SUB_TYPE")) text = Current.Kind == TokenKind.Word ? _tokens[_i++].Text is "TEXT" : Whole() == 1;
                if (Try("SEGMENT")) { Expect("SIZE"); Size(); }
                if (CharacterSet() == "OCTETS") text = false;
                return text ? SqlType.Clob : SqlType.Blob;
            }
            // TYPE OF COLUMN t.c, and TYPE OF a domain without its checks
            case "TYPE" when Try("OF"):
            {
                if (!Try("COLUMN")) return SqlType.Null with { Wanted = new WantedType(new ObjectName(null, Name("a domain")), "", position) };
                var table = Name("a table name");
                ExpectSymbol(".");
                return SqlType.Null with { Wanted = new WantedType(new ObjectName(null, table), Name("a column name"), position) };
            }
        }
        if (IsReserved(word)) { _i--; throw Unexpected("a type"); }
        return Domain(word);

        SqlType Domain(string name) => SqlType.Null with { Wanted = new WantedType(new ObjectName(null, name), null, position) };

        bool Zoned()
        {
            if (!(Is("WITH") || Is("WITHOUT")) || !IsAt(1, "TIME")) return false;
            var with = Is("WITH");
            _i += 2;
            Expect("ZONE");
            return with;
        }

        int Length(bool needed)
        {
            if (!TrySymbol("(")) return needed ? throw Unexpected("'('") : 1;
            var n = Size();
            ExpectSymbol(")");
            if (n > 32767) throw Err.Make("42611", "Short integer expected", position);
            return n >= 1 ? n : throw Err.Make("42611", "Positive value expected", position);
        }

        SqlType Text(bool varying, bool national)
        {
            var n = Length(varying);
            var binary = !national && CharacterSet() is "OCTETS" or "BINARY";
            if (binary) return new SqlType(varying ? SqlTypeCode.VarBinary : SqlTypeCode.Binary, n);
            if (n > 32765) throw Err.Make("42611", "The length of a string is at most 32765 bytes.", position);
            return new SqlType(varying ? SqlTypeCode.VarChar : SqlTypeCode.Char, n);
        }

        SqlType Bytes(bool varying) => new(varying ? SqlTypeCode.VarBinary : SqlTypeCode.Binary, Length(varying));

        // All text is Unicode here, whatever it says
        string? CharacterSet()
        {
            if (!(Is("CHARACTER") && IsAt(1, "SET"))) return null;
            _i += 2;
            var at = Current.Start;
            var set = Current.Kind is TokenKind.Word or TokenKind.Quoted ? NameOf(_tokens[_i++]) : throw Unexpected("a character set");
            set = set switch { "BINARY" => "OCTETS", "UTF_8" => "UTF8", "LATIN1" or "ANSI" or "ISO88591" => "ISO8859_1", "ASCII7" or "USASCII" => "ASCII", "WIN_1252" => "WIN1252", _ => set };
            _charset = set;
            return FirebirdText.CharacterSets.Contains(set) ? set : throw Err.Make("42704", $"CHARACTER SET {set} is not defined", at);
        }
    }

    // ---- Expressions

    private Expr? FirebirdPrimary(Token t)
    {
        if (_fb != null && FbPrimary(t) is { } own) return own;
        switch (t.Text)
        {
            // In the check of a domain
            case "VALUE": _i++; return new ColumnExpr(["VALUE"]) { Pos = t.Start };
            case "CURRENT_DATE" or "CURRENT_USER" or "USER" or "CURRENT_ROLE" or "CURRENT_CONNECTION" or "CURRENT_TRANSACTION":
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "CURRENT_TIMESTAMP" or "LOCALTIMESTAMP" or "CURRENT_TIME" or "LOCALTIME":
            {
                _i++;
                // Three decimals of a timestamp are usual, and none of a time
                var digits = t.Text.EndsWith("STAMP") ? 3 : 0;
                if (TrySymbol("(")) { digits = Size(); ExpectSymbol(")"); }
                if (digits > 3) throw Err.Make("42611", "Time precision exceeds allowed range (0-3)", t.Start);
                return new FunctionExpr(t.Text, [new LiteralExpr(SqlValue.Int(digits), SqlType.Integer)]) { Pos = t.Start };
            }
            case "DATE" or "TIME" or "TIMESTAMP" when Peek().Kind == TokenKind.String:
            {
                _i += 2;
                var text = Previous.Text;
                var type = t.Text switch { "DATE" => SqlType.Date, "TIME" => FirebirdText.Time, _ => FirebirdText.Timestamp };
                // A zone is the last word, or an offset after the time
                var colon = text.IndexOf(':');
                var zoned = t.Text != "DATE" && colon > 0 && text.AsSpan(colon).IndexOfAnyExcept(":.0123456789 ") >= 0;
                if (zoned && t.Text == "TIME") throw Err.Unsupported("TIME WITH TIME ZONE", t.Start);
                if (zoned) type = FirebirdText.TimestampTz;
                try { return new LiteralExpr(FirebirdText.ReadMoment(text, type, DateTimeOffset.UnixEpoch.AddYears(DateTime.Now.Year - 1970), TimeZoneInfo.Utc, true), type) { Pos = t.Start }; }
                catch (DnpDbException ex) when (ex.Position < 0) { throw Err.Make(ex.SqlState, ex.Message, t.Start).As(ex.Number); }
            }
            case "SINGULAR" when IsSymbolAt(1, "("):
                _i++;
                // Exactly one row: the count is 1
                var count = new SelectItem(new FunctionExpr("COUNT", []) { Star = true, Pos = t.Start }, null, false, null, t.Start);
                var counted = new SelectBody { Items = [count], From = [new DerivedTable(ParenthesizedQuery(), false, Counted, null) { Pos = t.Start }] };
                return new BinaryExpr(BinOp.Eq, new SubqueryExpr(new Query(counted)) { Pos = t.Start }, new LiteralExpr(SqlValue.Int(1), SqlType.Integer) { Pos = t.Start }) { Pos = t.Start };
        }
        if (FirebirdCall(t) is { } call) return call;
        return IsSymbolAt(1, "(") && FirebirdCallable.Contains(t.Text) ? ParseNameOrCall() : null;
    }

    /// <summary>CONTAINING, STARTING WITH and SIMILAR TO.</summary>
    private Expr? FirebirdPredicate(Expr left)
    {
        var position = Current.Start;
        var not = Is("NOT");
        if (Peek(not ? 1 : 0) is not { Kind: TokenKind.Word, Text: "CONTAINING" or "STARTING" or "SIMILAR" } word) return null;
        _i += not ? 2 : 1;
        if (word.Text == "STARTING") Try("WITH");
        else if (word.Text == "SIMILAR") Expect("TO");
        List<Expr> args = [left, ParseAdditive()];
        if (word.Text == "SIMILAR" && Try("ESCAPE")) args.Add(ParseAdditive());
        Expr result = new FunctionExpr(word.Text, args) { Pos = position };
        return not ? new NotExpr(result) { Pos = position } : result;
    }

    private CollateExpr FirebirdCollate(Expr e)
    {
        var position = Current.Start;
        return new CollateExpr(e, false) { Called = Name("a collation"), Pos = position };
    }

    // * stands alone
    private void CheckFirebirdItems(List<SelectItem> items)
    {
        if (items.Count > 1 && items.Find(i => i.Star && i.Qualifier == null) is { } star) throw Err.Syntax("* can only stand alone. Put the name of a table in front.", star.Pos);
        if (Current.Kind == TokenKind.End || IsSymbol(";") || IsSymbol(")")) throw Err.Syntax("Unexpected end of command: a query needs FROM. One row without a table comes from RDB$DATABASE.", Current.Start);
    }

    // ---- Statements

    private Statement? FirebirdStatement()
    {
        if (Current.Kind != TokenKind.Word) return null;
        switch (Current.Text)
        {
            case "VALUES" or "TRUNCATE" or "TABLE": throw Unexpected("a statement");
            case "INSERT": _i++; _writes = true; return FirebirdInsert(false);
            case "UPDATE": _i++; _writes = true; return FirebirdUpdate();
            case "DELETE": _i++; _writes = true; return FirebirdDelete();
            case "MERGE": _i++; _writes = true; return FirebirdMerge();
            case "SET" when IsAt(1, "GENERATOR"):
            {
                _i += 2;
                var sequence = QualifiedName("a generator");
                Expect("TO");
                _writes = true;
                return new AlterSequenceStatement(sequence, new SequenceOptions { Restart = true, RestartWith = Whole() }, []) { IsGiven = true };
            }
            case "SET" when IsAt(1, "TRANSACTION"):
            {
                _i += 2;
                var level = (IsolationLevel?)null;
                var only = false;
                while (Current.Kind == TokenKind.Word) Mode(ref level, ref only);
                return new TransactionStatement(TxAction.Begin, null, level ?? IsolationLevel.Snapshot) { ReadOnly = only };
            }
            case "SET" when IsAt(1, "TERM"): return FirebirdTerm();
            case "EXECUTE": return FirebirdExecute();
            case "SET" when IsAt(1, "STATISTICS") && IsAt(2, "INDEX"):
                _i += 3;
                _writes = true;
                return new FbSwitchStatement(Name("an index"), null);
            // Of isql, which scripts have
            case "SET" when IsAt(1, "NAMES") || IsAt(1, "SQL") && IsAt(2, "DIALECT") || IsAt(1, "ROLE") || IsAt(1, "TRUSTED") || IsAt(1, "AUTODDL") || IsAt(1, "ECHO") || IsAt(1, "BAIL") || IsAt(1, "STATISTICS") || IsAt(1, "BIND")
                || IsAt(1, "DECFLOAT") || IsAt(1, "STATEMENT") || IsAt(1, "SESSION") || IsAt(1, "OPTIMIZE") || IsAt(1, "LIST") || IsAt(1, "HEADING") || IsAt(1, "COUNT") || IsAt(1, "STATS") || IsAt(1, "PLAN"):
                if (IsAt(1, "SQL") && Peek(3) is { Value: { Kind: Kind.Integer, Bits: not 3 } } other) throw Err.Unsupported("An SQL dialect other than 3", other.Start);
                SkipStatement();
                return new NoStatement();
            case "GRANT" or "REVOKE":
                SkipStatement();
                return new NoStatement();
            case "COMMIT" or "ROLLBACK":
            {
                var commit = _tokens[_i++].Text == "COMMIT";
                Try("WORK");
                if (!commit && Try("TO"))
                {
                    Try("SAVEPOINT");
                    return new TransactionStatement(TxAction.RollbackTo, Name(), null);
                }
                var retain = Try("RETAIN") || Try("RETAINING");
                if (retain) Try("SNAPSHOT");
                return new TransactionStatement(commit ? TxAction.Commit : TxAction.Rollback, null, null) { Chain = retain };
            }
            case "RELEASE":
            {
                _i++;
                Expect("SAVEPOINT");
                var name = Name();
                Try("ONLY");
                return new TransactionStatement(TxAction.Release, name, null);
            }
        }
        return FirebirdDefinition();

        void Mode(ref IsolationLevel? level, ref bool only)
        {
            if (Try("ISOLATION")) { Expect("LEVEL"); return; }
            if (Try("SNAPSHOT"))
            {
                level = IsolationLevel.Snapshot;
                if (Try("TABLE")) { Try("STABILITY"); level = IsolationLevel.Serializable; }
                else if (Try("AT")) { Expect("NUMBER"); throw Err.Unsupported("SNAPSHOT AT NUMBER", Previous.Start); }
                return;
            }
            if (Try("READ"))
            {
                if (Try("WRITE")) return;
                if (Try("ONLY")) { only = true; return; }
                if (!Try("COMMITTED")) Expect("UNCOMMITTED");
                level = IsolationLevel.ReadCommitted;
                if (Try("NO")) Expect("RECORD_VERSION");
                else if (!Try("RECORD_VERSION") && Is("READ") && IsAt(1, "CONSISTENCY")) _i += 2;
                return;
            }
            if (Try("WAIT")) return;
            if (Try("NO")) { if (!Try("WAIT")) { Expect("AUTO"); Expect("UNDO"); } return; }
            if (Try("LOCK")) { Expect("TIMEOUT"); Size(); return; }
            if (Try("IGNORE")) { Expect("LIMBO"); return; }
            if (Try("RESTART")) { Expect("REQUESTS"); return; }
            if (Try("AUTO")) { Expect("COMMIT"); return; }
            throw Unexpected("a mode of the transaction");
        }
    }

}
