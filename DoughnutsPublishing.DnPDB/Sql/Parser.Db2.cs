namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// What Db2 writes differently, turned into the same tree as ISO SQL. Clauses about storage, locks and rights say nothing about results.
/// They are skipped, but only those that are listed here: anything else is an error, so that nothing is ignored unnoticed.
/// </summary>
internal sealed partial class Parser
{
    // Words that would otherwise be taken for the alias of a table
    private bool StartsDb2Clause => Is("OPTIMIZE") && IsAt(1, "FOR") || Is("MINUS") && (StartsQuery(1) || IsAt(1, "ALL") || IsSymbolAt(1, "(")) || Is("CONCAT") && !IsSymbolAt(1, "(");

    // ---- Expressions

    private Expr? Db2Primary(Token t)
    {
        switch (t.Text)
        {
            case "CURRENT" when Peek() is { Kind: TokenKind.Word, Text: "DATE" or "TIME" or "TIMESTAMP" or "SCHEMA" or "SQLID" or "USER" or "SERVER" }:
                _i++;
                return Register(_tokens[_i++].Text);
            case "CURRENT_DATE" or "CURRENT_TIME" or "CURRENT_TIMESTAMP" or "CURRENT_SCHEMA" or "CURRENT_USER" or "CURRENT_SERVER" when !IsSymbolAt(1, "."):
                _i++;
                return Register(t.Text[8..]);
            case "SYSDATE" when !IsSymbolAt(1, ".") && !IsSymbolAt(1, "("):
                _i++;
                return new FunctionExpr("LOCALTIMESTAMP", [Number(0)]) { Pos = t.Start };
            case "USER" when !IsSymbolAt(1, ".") && !IsSymbolAt(1, "("): _i++; return Register("USER");
            case "NEXTVAL" when IsAt(1, "FOR"):
                _i += 2;
                _writes = true;
                return new NextValueExpr(QualifiedName("a sequence name")) { Pos = t.Start };
            case "PREVVAL" when IsAt(1, "FOR"):
                _i += 2;
                return new PreviousValueExpr(QualifiedName("a sequence name")) { Pos = t.Start };
            case "PREVIOUS" when IsAt(1, "VALUE") && IsAt(2, "FOR"):
                _i += 3;
                return new PreviousValueExpr(QualifiedName("a sequence name")) { Pos = t.Start };
            // SYSCAT.COLUMNS has a column of this name
            case "DEFAULT" when !IsSymbolAt(1, "("): _i++; return new ColumnExpr(["DEFAULT"]) { Pos = t.Start };
            // A reserved word, but also a function
            case "INSERT" when IsSymbolAt(1, "("): return ParseNameOrCall();
            case "STRIP" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var args = new List<Expr> { ParseExpr() };
                var side = "TRIM";
                if (TrySymbol(","))
                {
                    if (Current.Kind != TokenKind.Word) throw Unexpected("BOTH, LEADING or TRAILING");
                    side = _tokens[_i++].Text switch { "B" or "BOTH" => "TRIM", "L" or "LEADING" => "LTRIM", "T" or "TRAILING" => "RTRIM", _ => throw Err.Syntax("STRIP takes BOTH, LEADING or TRAILING.", Previous.Start) };
                    if (TrySymbol(",")) args.Add(ParseExpr());
                }
                ExpectSymbol(")");
                return new FunctionExpr(side, args) { Pos = t.Start };
            }
            // CHAR(d, ISO)
            case "CHAR" or "VARCHAR" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var args = Separated(() => Current is { Kind: TokenKind.Word, Text: "ISO" or "JIS" or "USA" or "EUR" or "LOCAL" } f && IsSymbolAt(1, ")") ? Format(f) : ParseExpr());
                ExpectSymbol(")");
                return new FunctionExpr(t.Text, args) { Pos = t.Start };
            }
        }
        return null;

        Expr Format(Token f)
        {
            _i++;
            return f.Text == "LOCAL" ? throw Err.Unsupported("The format LOCAL", f.Start) : new LiteralExpr(SqlValue.Str(f.Text), SqlType.VarChar) { Pos = f.Start };
        }

        FunctionExpr Register(string name)
        {
            var args = new List<Expr>();
            if (name is "TIME" or "TIMESTAMP" && TrySymbol("("))
            {
                // Db2 has up to 12 decimals, .NET 7
                args.Add(Number(Math.Min(Size(), 7)));
                ExpectSymbol(")");
            }
            // None of them has a time zone
            return new FunctionExpr(name switch { "DATE" => "CURRENT_DATE", "TIME" => "LOCALTIME", "TIMESTAMP" => "LOCALTIMESTAMP", "SCHEMA" or "SQLID" => "CURRENT_SCHEMA", "USER" => "CURRENT_USER", _ => "CURRENT_CATALOG" }, args) { Pos = t.Start };
        }
    }

    private static LiteralExpr Number(long n) => new(SqlValue.Int(n), SqlType.Integer);

    /// <summary>The unit in <c>+ 3 MONTHS</c>, if one follows.</summary>
    private Expr? Db2Duration(Expr amount)
    {
        if (Current.Kind != TokenKind.Word) return null;
        SqlType? type;
        long unit = 1;
        switch (Current.Text)
        {
            case "YEAR" or "YEARS": (type, unit) = (Months(), 12); break;
            case "MONTH" or "MONTHS": type = Months(); break;
            case "DAY" or "DAYS": (type, unit) = (Time(IntervalField.Day), TimeSpan.TicksPerDay); break;
            case "HOUR" or "HOURS": (type, unit) = (Time(IntervalField.Hour), TimeSpan.TicksPerHour); break;
            case "MINUTE" or "MINUTES": (type, unit) = (Time(IntervalField.Minute), TimeSpan.TicksPerMinute); break;
            case "SECOND" or "SECONDS": (type, unit) = (Time(IntervalField.Second), TimeSpan.TicksPerSecond); break;
            case "MICROSECOND" or "MICROSECONDS": (type, unit) = (Time(IntervalField.Second), TimeSpan.TicksPerMicrosecond); break;
            default: return null;
        }
        _i++;
        var one = new LiteralExpr(type.Code == SqlTypeCode.IntervalYM ? SqlValue.Months(unit) : SqlValue.Span(unit), type) { Pos = amount.Pos };
        return new BinaryExpr(BinOp.Mul, amount, one) { Pos = amount.Pos };

        static SqlType Months() => new(SqlTypeCode.IntervalYM, 18, 0, IntervalField.Month, IntervalField.Month);
        static SqlType Time(IntervalField f) => new(SqlTypeCode.IntervalDT, 18, f == IntervalField.Second ? 7 : 0, f, f);
    }

    // Aggregates that are made of others
    private Expr Db2Tail(FunctionExpr call)
    {
        switch (call.Name)
        {
            case "MEDIAN" when call.Args.Count == 1:
                return ParseTail(call with { Name = "PERCENTILE_CONT", Args = [new LiteralExpr(SqlValue.Dec(0.5m), SqlType.Numeric)], WithinGroup = [new SortItem(call.Args[0], false, null)] });
            case "COUNT_BIG":
                return new CastExpr(ParseTail(call with { Name = "COUNT" }), new SqlType(SqlTypeCode.Numeric, SqlType.MaxPrecision)) { Pos = call.Pos };
            case "RATIO_TO_REPORT" or "RATIOTOREPORT" when call.Args.Count == 1:
                return new BinaryExpr(BinOp.Div, new CastExpr(call.Args[0], SqlType.DecFloat) { Pos = call.Pos }, ParseTail(call with { Name = "SUM" })) { Pos = call.Pos };
            default: return ParseTail(call);
        }
    }

    private static string Db2Aggregate(string name, int args, bool distinct) => name switch
    {
        "MIN" when args > 1 && !distinct => "LEAST",
        "MAX" when args > 1 && !distinct => "GREATEST",
        "STDDEV" => "STDDEV_POP",
        "VARIANCE" or "VAR" => "VAR_POP",
        "CORRELATION" => "CORR",
        "COVARIANCE" or "COVAR" => "COVAR_POP",
        "VARIANCE_SAMP" => "VAR_SAMP",
        "COVARIANCE_SAMP" => "COVAR_SAMP",
        _ => name
    };

    // ---- Types

    private SqlType? Db2Type(string word, int position)
    {
        SqlType type;
        switch (word)
        {
            case "DOUBLE": Try("PRECISION"); return SqlType.Double;
            case "GRAPHIC": return Sized(SqlTypeCode.Char, 1);
            case "VARGRAPHIC" or "NVARCHAR": return Sized(SqlTypeCode.VarChar);
            case "DBCLOB": return Sized(SqlTypeCode.Clob);
            case "LONG":
                if (!Try("VARCHAR")) Expect("VARGRAPHIC");
                type = new SqlType(SqlTypeCode.VarChar, 32700);
                break;
            case "NUMERIC" or "DECIMAL" or "DEC" or "NUM":
                // Without digits, there are 5 of them
                int precision = 5, scale = 0;
                if (TrySymbol("("))
                {
                    precision = Size();
                    if (TrySymbol(",")) scale = Size();
                    ExpectSymbol(")");
                }
                if (precision is < 1 or > 31) throw Err.Make("42611", $"{word} has 1 to 31 digits, not {precision}.", position);
                if (scale > precision) throw Err.Make("42611", "The scale is larger than the precision.", position);
                return new SqlType(SqlTypeCode.Numeric, Math.Min(precision, SqlType.MaxPrecision), Math.Min(scale, SqlType.MaxPrecision));
            case "CHAR" or "CHARACTER" when !Is("LARGE"):
                type = Try("VARYING") ? Sized(SqlTypeCode.VarChar) : Sized(SqlTypeCode.Char, 1);
                break;
            case "VARCHAR": type = Sized(SqlTypeCode.VarChar); break;
            default: return null;
        }
        if (Try("FOR"))
        {
            if (!Try("BIT")) { if (!Try("SBCS")) Expect("MIXED"); Expect("DATA"); return type; }
            Expect("DATA");
            return new SqlType(type.Code == SqlTypeCode.Char ? SqlTypeCode.Binary : SqlTypeCode.VarBinary, type.Length);
        }
        return type;
    }

    // ---- The end of queries

    private void Db2QueryEnd()
    {
        while (true)
        {
            if (Is("FOR") && (IsAt(1, "READ") || IsAt(1, "FETCH")) && IsAt(2, "ONLY")) { _i += 3; continue; }
            if (Is("FOR") && IsAt(1, "UPDATE"))
            {
                _i += 2;
                if (Try("OF")) Separated(() => Name("a column name"));
                continue;
            }
            if (Is("OPTIMIZE") && IsAt(1, "FOR"))
            {
                _i += 2;
                Whole();
                if (!Try("ROWS")) Expect("ROW");
                continue;
            }
            if (Db2Isolation()) continue;
            return;
        }
    }

    private bool Db2Isolation()
    {
        if (!Is("WITH") || Peek() is not { Kind: TokenKind.Word, Text: "UR" or "CS" or "RS" or "RR" }) return false;
        _i += 2;
        if (Try("USE", "AND"))
        {
            Expect("KEEP");
            if (!Try("SHARE") && !Try("UPDATE")) Expect("EXCLUSIVE");
            Expect("LOCKS");
        }
        return true;
    }

    // ---- Statements

    private Statement? Db2Statement()
    {
        if (Is("GRANT") || Is("REVOKE") || Is("COMMENT") && IsAt(1, "ON") || Is("LABEL") && IsAt(1, "ON"))
        {
            while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
            return new NoStatement();
        }
        // Commands of the db2 command line, which scripts for it have
        if (Is("TERMINATE") || Is("CONNECT") && (IsAt(1, "TO") || IsAt(1, "RESET")) || Is("LOCK") && IsAt(1, "TABLE") || Is("SET") && IsAt(1, "CURRENT") && (IsAt(2, "PATH") || IsAt(2, "LOCK") || IsAt(2, "ISOLATION")))
        {
            while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
            return new NoStatement();
        }
        if (Is("RENAME"))
        {
            _i++;
            _writes = true;
            var kind = Try("INDEX") ? "INDEX" : "TABLE";
            if (kind == "TABLE") Try("TABLE");
            var name = QualifiedName();
            Expect("TO");
            return new RenameStatement(kind, name, Name());
        }
        return null;
    }

    /// <returns>Whether identity columns start again.</returns>
    private bool Db2TruncateOptions()
    {
        var restart = false;
        while (true)
        {
            if (Try("DROP", "STORAGE") || Try("REUSE", "STORAGE") || Try("IMMEDIATE") || Try("CONTINUE", "IDENTITY")) continue;
            if (Try("RESTART", "IDENTITY")) { restart = true; continue; }
            if (Try("IGNORE", "DELETE")) { Expect("TRIGGERS"); continue; }
            return restart;
        }
    }

    private ColumnSpec? Db2ColumnOption(ColumnSpec column)
    {
        if (Is("WITH") && IsAt(1, "DEFAULT")) _i++;
        if (Is("DEFAULT") && (Peek().Kind is TokenKind.End || Peek() is { Kind: TokenKind.Symbol, Text: "," or ")" or ";" }
            || Peek() is { Kind: TokenKind.Word, Text: "NOT" or "PRIMARY" or "UNIQUE" or "CONSTRAINT" or "CHECK" or "REFERENCES" or "COMPRESS" or "ADD" or "ALTER" or "DROP" or "INLINE" }))
        {
            _i++;
            // The value that the type itself gives
            var text = column.Type.Code switch
            {
                SqlTypeCode.Date => "CURRENT_DATE",
                SqlTypeCode.Time => "CURRENT_TIME",
                SqlTypeCode.Timestamp => "CURRENT_TIMESTAMP",
                SqlTypeCode.Boolean => "FALSE",
                _ => column.Type.IsNumber ? "0" : column.Type.IsString ? "''" : column.Type.IsBinary ? "X''" : throw Err.Unsupported($"DEFAULT without a value for {column.Type}", Previous.Start)
            };
            return column with { Default = new SourceExpr(ParseExpression(text, _dialect), text) };
        }
        if (Try("LOGGED") || Try("NOT", "LOGGED") || Try("COMPACT") || Try("NOT", "COMPACT") || Try("NOT", "HIDDEN")) return column;
        if (Try("INLINE")) { Expect("LENGTH"); Whole(); return column; }
        if (Try("COMPRESS")) { Expect("SYSTEM"); Expect("DEFAULT"); return column; }
        return null;
    }

    /// <summary>Where and how Db2 stores a table or index.</summary>
    private void Db2StorageOptions()
    {
        while (true)
        {
            if (Try("IN") || Try("INDEX", "IN") || Try("LONG", "IN")) { Separated(() => Name("a tablespace")); continue; }
            if (Try("ORGANIZE", "BY"))
            {
                if (Try("ROW") || Try("COLUMN")) { if (Try("USING")) { Try("DIMENSIONS"); Parentheses(); } }
                else { Try("DIMENSIONS"); Parentheses(); }
                continue;
            }
            if (Try("DISTRIBUTE", "BY")) { if (!Try("REPLICATION") && !Try("RANDOM")) { Try("HASH"); Parentheses(); } continue; }
            if (Try("PARTITION", "BY")) { Try("RANGE"); Parentheses(); Parentheses(); continue; }
            if (Try("DATA", "CAPTURE")) { if (!Try("NONE")) Expect("CHANGES"); continue; }
            if (Try("VALUE", "COMPRESSION")) continue;
            if (Try("COMPRESS")) { if (Try("YES")) { if (!Try("ADAPTIVE")) Try("STATIC"); } else Expect("NO"); continue; }
            if (Try("NOT", "LOGGED")) { Expect("INITIALLY"); continue; }
            if (Try("PCTFREE") || Try("MINPCTUSED") || Try("LEVEL2", "PCTFREE")) { Whole(); continue; }
            if (Try("APPEND")) { if (!Try("ON")) Expect("OFF"); continue; }
            if (Try("CLUSTER") || Try("ALLOW", "REVERSE") || Try("DISALLOW", "REVERSE")) { if (Previous.Text == "REVERSE") Expect("SCANS"); continue; }
            if (Try("COLLECT")) { Try("SAMPLED"); Try("UNSAMPLED"); Try("DETAILED"); Expect("STATISTICS"); continue; }
            if (Try("LOCKSIZE")) { if (!Try("ROW") && !Try("TABLE")) Expect("BLOCKINSERT"); continue; }
            if (Try("VOLATILE") || Try("NOT", "VOLATILE")) { Try("CARDINALITY"); continue; }
            if (Try("ACTIVATE")) { Expect("NOT"); Expect("LOGGED"); Expect("INITIALLY"); continue; }
            if (Try("CCSID")) { if (!Try("UNICODE")) Expect("ASCII"); continue; }
            if (Is("INCLUDE") && IsSymbolAt(1, "(")) { _i++; Parentheses(); continue; }
            return;
        }

        void Parentheses()
        {
            ExpectSymbol("(");
            for (var depth = 1; depth > 0; _i++)
            {
                if (Current.Kind == TokenKind.End) throw Unexpected("')'");
                if (IsSymbol("(")) depth++;
                else if (IsSymbol(")")) depth--;
            }
        }
    }

    // Db2 puts no commas between the actions
    private List<AlterAction> Db2AlterActions()
    {
        var actions = new List<AlterAction>();
        while (Current.Kind != TokenKind.End && !IsSymbol(";"))
        {
            var before = _i;
            Db2StorageOptions();
            if (_i > before) continue;
            actions.Add(ParseAlterAction());
            TrySymbol(",");
        }
        return _i == 0 || Previous.Text == "," ? throw Unexpected("ADD, ALTER, DROP or RENAME") : actions;
    }
}
