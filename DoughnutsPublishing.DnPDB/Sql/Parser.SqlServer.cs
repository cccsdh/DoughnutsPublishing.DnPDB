namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>
/// What SQL Server writes differently (T-SQL), turned into the same tree as ISO SQL. Hints about locks and plans say nothing about
/// results, and are skipped.
/// </summary>
internal sealed partial class Parser
{
    // Statements can follow each other without a semicolon, so that these words must end what stands before them
    private static HashSet<string> TSqlReserved => TSqlReserved_.All;
    private static class TSqlReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ADD ALL ALTER AND ANY AS ASC AUTHORIZATION BACKUP BEGIN BETWEEN BREAK BROWSE BULK BY CASCADE CASE CHECK CHECKPOINT CLOSE CLUSTERED COALESCE COLLATE COLUMN COMMIT COMPUTE " +
             "CONSTRAINT CONTAINS CONTAINSTABLE CONTINUE CONVERT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER CURSOR DATABASE DBCC DEALLOCATE DECLARE DEFAULT " +
             "DELETE DENY DESC DISK DISTINCT DISTRIBUTED DOUBLE DROP DUMP ELSE END ERRLVL ESCAPE EXCEPT EXEC EXECUTE EXISTS EXIT EXTERNAL FALSE FETCH FILE FILLFACTOR FOR FOREIGN FREETEXT " +
             "FREETEXTTABLE FROM FULL FUNCTION GOTO GRANT GROUP HAVING HOLDLOCK IDENTITY IDENTITY_INSERT IDENTITYCOL IF IN INDEX INNER INSERT INTERSECT INTO IS JOIN KEY KILL LEFT LIKE LINENO " +
             "LOAD MERGE NATIONAL NOCHECK NONCLUSTERED NOT NULL NULLIF OF OFF OFFSETS ON OPEN OPENDATASOURCE OPENQUERY OPENROWSET OPENXML OPTION OR ORDER OUTER OVER PERCENT PIVOT PLAN PRECISION " +
             "PRIMARY PRINT PROC PROCEDURE PUBLIC RAISERROR READ READTEXT RECONFIGURE REFERENCES REPLICATION RESTORE RESTRICT RETURN REVERT REVOKE RIGHT ROLLBACK ROWCOUNT ROWGUIDCOL RULE SAVE " +
             "SCHEMA SECURITYAUDIT SELECT SESSION_USER SET SETUSER SHUTDOWN SOME STATISTICS SYSTEM_USER TABLE TABLESAMPLE TEXTSIZE THEN TO TOP TRAN TRANSACTION TRIGGER TRUE TRUNCATE " +
             "TRY_CONVERT TSEQUAL UNION UNIQUE UNPIVOT UPDATE UPDATETEXT USE USER VALUES VARYING VIEW WAITFOR WHEN WHERE WHILE WITH WRITETEXT").Split(' '));
    }

    private bool StartsTSqlStatement => IsSymbol("GO") || Current is { Kind: TokenKind.Word, Text: "SELECT" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "WITH" or "CREATE" or "ALTER" or "DROP" or "TRUNCATE"
        or "BEGIN" or "COMMIT" or "ROLLBACK" or "SAVE" or "SAVEPOINT" or "RELEASE" or "START" or "SET" or "DECLARE" or "IF" or "ELSE" or "END" or "WHILE" or "EXEC" or "EXECUTE" or "PRINT" or "RAISERROR" or "THROW"
        or "RETURN" or "BREAK" or "CONTINUE" or "WAITFOR" or "USE" or "GRANT" or "REVOKE" or "DENY" or "DBCC" or "GOTO" or "EXPLAIN" or "CHECKPOINT" };

    // Words that would otherwise be taken for an alias
    private bool StartsTSqlClause => Is("OUTPUT") || Is("USING") || Is("THROW") || Is("WINDOW") && IsAt(2, "AS");

    /// <summary>Whether a collation such as Latin1_General_CS_AS compares with regard to case.</summary>
    private static bool IsExact(string collation, int position)
    {
        var parts = collation.ToUpperInvariant().Split('_');
        if (parts.Contains("CS") || parts.Contains("BIN") || parts.Contains("BIN2")) return true;
        return parts.Contains("CI") || collation.Equals("DATABASE_DEFAULT", StringComparison.OrdinalIgnoreCase) ? false : throw Err.Make("42704", $"There is no collation {collation}.", position);
    }

    // table, schema.table, database.schema.table and database..table; also @table, a variable
    private ObjectName TSqlName(string what)
    {
        if (Current is { Kind: TokenKind.Parameter, Value.IsTrue: true }) return new ObjectName(null, "@" + _tokens[_i++].Text);
        var position = Current.Start;
        var parts = new List<string> { Name(what) };
        while (TrySymbol("."))
        {
            if (IsSymbol(".")) { parts.Add(""); continue; }
            if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected(what);
            parts.Add(NameOf(_tokens[_i++]));
        }
        if (parts.Count > 3) throw Err.Unsupported("A table on another server", position);
        return new ObjectName(parts.Count > 1 && parts[^2].Length > 0 ? parts[^2] : null, parts[^1]);
    }

    // ---- Types

    private SqlType? TSqlType()
    {
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) return null;
        var (start, position) = (_i, Current.Start);
        if (Current.Text.Equals("SYS", StringComparison.OrdinalIgnoreCase) && IsSymbolAt(1, ".")) _i += 2;
        var quoted = Current.Kind == TokenKind.Quoted;
        var word = _tokens[_i++].Text.ToUpperInvariant();
        switch (word)
        {
            case "BIT": return new SqlType(SqlTypeCode.Boolean) { Variant = Variant.Bit };
            case "TINYINT": return new SqlType(SqlTypeCode.TinyInt) { Variant = Variant.Byte };
            case "SMALLINT": return SqlType.SmallInt;
            case "INT" or "INTEGER": return SqlType.Integer;
            case "BIGINT": return SqlType.BigInt;
            case "REAL": return SqlType.Real;
            case "FLOAT":
                var bits = 53;
                if (TrySymbol("(")) { bits = Size(); ExpectSymbol(")"); }
                return bits <= 24 ? SqlType.Real : SqlType.Double;
            case "DECIMAL" or "NUMERIC" or "DEC":
                int precision = 18, scale = 0;
                if (TrySymbol("("))
                {
                    precision = Size();
                    if (TrySymbol(",")) scale = Size();
                    ExpectSymbol(")");
                }
                if (precision is < 1 or > 38) throw Err.Make("42611", $"{word} has 1 to 38 digits, not {precision}.", position);
                if (scale > precision) throw Err.Make("42611", "The scale is larger than the precision.", position);
                return new SqlType(SqlTypeCode.Numeric, precision, scale);
            case "MONEY": return SqlServerTypes.Money;
            case "SMALLMONEY": return new SqlType(SqlTypeCode.Numeric, 10, 4) { Variant = Variant.SmallMoney };
            case "DATE": return SqlType.Date;
            case "TIME": return new SqlType(SqlTypeCode.Time, -1, Decimals());
            case "DATETIME2": return new SqlType(SqlTypeCode.Timestamp, -1, Decimals());
            case "DATETIMEOFFSET": return new SqlType(SqlTypeCode.TimestampTz, -1, Decimals());
            case "DATETIME": return SqlServerTypes.DateTime;
            case "SMALLDATETIME": return new SqlType(SqlTypeCode.Timestamp) { Variant = Variant.SmallDateTime };
            // Without a length, VARCHAR has none: EF Core writes it so
            case "CHAR": return Limited(SqlTypeCode.Char, 1, Variant.None);
            case "NCHAR": return Limited(SqlTypeCode.Char, 1, Variant.National);
            case "VARCHAR": return Limited(SqlTypeCode.VarChar, -1, Variant.None);
            case "NVARCHAR": return Limited(SqlTypeCode.VarChar, -1, Variant.National);
            case "SYSNAME": return new SqlType(SqlTypeCode.VarChar, 128) { Variant = Variant.National };
            case "TEXT": return SqlType.VarChar;
            case "NTEXT": return SqlType.VarChar with { Variant = Variant.National };
            case "BINARY" when !Is("LARGE") && !Is("VARYING"): return Limited(SqlTypeCode.Binary, 1, Variant.None);
            case "VARBINARY": return Limited(SqlTypeCode.VarBinary, -1, Variant.None);
            case "IMAGE": return SqlType.VarBinary;
            case "UNIQUEIDENTIFIER": return SqlType.Uuid;
            // Without brackets, TIMESTAMP is that of ISO SQL, which EF Core writes
            case "ROWVERSION": case "TIMESTAMP" when quoted: return new SqlType(SqlTypeCode.Binary, 8) { Variant = Variant.RowVersion };
            case "XML" or "SQL_VARIANT" or "HIERARCHYID" or "GEOGRAPHY" or "GEOMETRY" or "CURSOR": throw Err.Unsupported($"The type {word}", position);
        }
        _i = start;
        return quoted ? throw Err.Make("42704", $"There is no type {Current.Text}.", position) : null;

        int Decimals()
        {
            if (!TrySymbol("(")) return 7;
            var n = Size();
            ExpectSymbol(")");
            return n <= 7 ? n : throw Err.Make("42611", "Seconds have at most 7 decimals.", position);
        }

        SqlType Limited(SqlTypeCode code, int normal, Variant variant)
        {
            var length = normal;
            if (TrySymbol("("))
            {
                if (Try("MAX")) length = -1;
                else if ((length = Size()) < 1) throw Err.Make("42611", "The length must be at least 1.", position);
                ExpectSymbol(")");
            }
            return new SqlType(code, length) { Variant = variant };
        }
    }

    // Without a length, CHAR has 30 characters here, and 1 elsewhere
    private SqlType TSqlCastType()
    {
        var start = _i;
        var type = ParseType();
        return type.Code is SqlTypeCode.Char or SqlTypeCode.Binary && type.Length == 1 && _i == start + 1 ? type with { Length = 30 } : type;
    }

    private static SqlType TSqlNumberType(Token t)
    {
        if (t.Text[0] == '$') return SqlServerTypes.Money;
        if (t.Value.Kind != Kind.Decimal) return NumberType(t.Value);
        var dot = t.Text.IndexOf('.');
        var scale = dot < 0 ? 0 : t.Text.Length - dot - 1;
        var whole = (dot < 0 ? t.Text : t.Text[..dot]).TrimStart('0').Length;
        return new SqlType(SqlTypeCode.Numeric, Math.Max(1, whole + scale), scale);
    }

    // ---- Expressions

    private Expr? TSqlPrimary(Token t)
    {
        if (t.Text is "@@ROWCOUNT" or "@@ERROR") _procedural = true;
        if (t.Text.StartsWith("@@")) { _i++; return new FunctionExpr(t.Text, []) { Pos = t.Start }; }
        switch (t.Text)
        {
            case "$ACTION": _i++; return new ColumnExpr(["$action"]) { Pos = t.Start };
            case "CONVERT" or "TRY_CONVERT" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var type = TSqlCastType();
                ExpectSymbol(",");
                var value = ParseExpr();
                var style = TrySymbol(",") ? ParseExpr() : null;
                ExpectSymbol(")");
                return new ConvertExpr(value, type, style, t.Text == "TRY_CONVERT") { Pos = t.Start };
            }
            case "TRY_CAST" or "PARSE" or "TRY_PARSE" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var value = ParseExpr();
                Expect("AS");
                var type = TSqlCastType();
                // First to what a CAST understands
                if (Try("USING")) value = new FunctionExpr("$PARSE", [value, ParseExpr(), new LiteralExpr(SqlValue.Int(type.IsDateTime ? 1 : 0), SqlType.Integer)]) { Pos = t.Start };
                ExpectSymbol(")");
                return new ConvertExpr(value, type, null, t.Text != "PARSE") { Pos = t.Start };
            }
            case "CURRENT_TIMESTAMP" when !IsSymbolAt(1, "("): _i++; return new FunctionExpr("GETDATE", []) { Pos = t.Start };
            case "USER" when !IsSymbolAt(1, "(") && !IsSymbolAt(1, "."): _i++; return new FunctionExpr("CURRENT_USER", []) { Pos = t.Start };
            case "IDENTITY" when IsSymbolAt(1, "("): throw Err.Unsupported("IDENTITY in a query", t.Start);
            // Reserved words, but also functions
            case "COALESCE" or "NULLIF" when IsSymbolAt(1, "("): return ParseNameOrCall();
        }
        return null;
    }

    private static bool TakesDatePart(string function) => function is "DATEADD" or "DATEDIFF" or "DATEDIFF_BIG" or "DATENAME" or "DATEPART" or "DATETRUNC";

    // The first is a word, such as DAY
    private List<Expr> DatePartArguments()
    {
        if (Current.Kind != TokenKind.Word) throw Unexpected("a part of a date, such as DAY");
        var part = _tokens[_i++];
        ExpectSymbol(",");
        return [new LiteralExpr(SqlValue.Str(part.Text), SqlType.VarChar) { Pos = part.Start }, .. Separated(ParseExpr)];
    }

    private static string TSqlAggregate(string name) => name switch
    {
        "STDEV" => "STDDEV_SAMP", "STDEVP" => "STDDEV_POP", "VAR" => "VAR_SAMP", "VARP" => "VAR_POP", "STRING_AGG" => "LISTAGG", "COUNT_BIG" or "APPROX_COUNT_DISTINCT" => "COUNT", _ => name
    };

    private Expr TSqlTail(FunctionExpr call, string name) => name switch
    {
        "COUNT_BIG" => new CastExpr(ParseTail(call), SqlType.BigInt) { Pos = call.Pos },
        "APPROX_COUNT_DISTINCT" => new CastExpr(ParseTail(call with { Distinct = true }), SqlType.BigInt) { Pos = call.Pos },
        _ => ParseTail(call)
    };

    // ---- Queries

    private TopClause? ParseTop()
    {
        if (!Try("TOP")) return null;
        Expr count;
        if (TrySymbol("(")) { count = ParseExpr(); ExpectSymbol(")"); }
        else count = Current.Kind is TokenKind.Number or TokenKind.Parameter ? ParsePrimary() : throw Unexpected("a number");
        var percent = Try("PERCENT");
        return new TopClause(count, percent, Try("WITH", "TIES"));
    }

    // FOR JSON, FOR XML and OPTION
    private ForClause? TSqlQueryEnd()
    {
        ForClause? result = null;
        if (Is("FOR") && (IsAt(1, "JSON") || IsAt(1, "XML")))
        {
            var (kind, position) = (Peek().Text, Current.Start);
            _i += 2;
            string? row = null, root = null;
            var (nulls, wrapper) = (false, true);
            if (kind == "JSON" && Try("AUTO")) row = "AUTO";
            else if (Try("PATH")) { if (kind == "XML") row = TrySymbol("(") ? Closed() : "row"; }
            else throw Err.Unsupported($"FOR {kind} {Current.Text}", position);
            while (TrySymbol(","))
            {
                if (Try("ROOT")) root = TrySymbol("(") ? Closed() : "root";
                else if (kind == "JSON" && Try("INCLUDE_NULL_VALUES")) nulls = true;
                else if (kind == "JSON" && Try("WITHOUT_ARRAY_WRAPPER")) wrapper = false;
                else if (kind == "XML" && (Try("TYPE") || Try("ELEMENTS"))) { }
                else throw Unexpected("an option");
            }
            result = new ForClause(kind, row, root, nulls, wrapper);
        }
        TSqlOption();
        return result;

        string Closed()
        {
            if (Current.Kind != TokenKind.String) throw Unexpected("a string");
            var text = _tokens[_i++].Text;
            ExpectSymbol(")");
            return text;
        }
    }

    private void TSqlOption() { if (Is("OPTION") && IsSymbolAt(1, "(")) { _i++; SkipParentheses(); } }

    private void SkipParentheses()
    {
        ExpectSymbol("(");
        for (var depth = 1; depth > 0; _i++)
        {
            if (Current.Kind == TokenKind.End) throw Unexpected("')'");
            if (IsSymbol("(")) depth++;
            else if (IsSymbol(")")) depth--;
        }
    }

    private static HashSet<string> TableHints => TableHints_.All;
    private static class TableHints_
    {
        public static readonly HashSet<string> All = new(("NOLOCK READUNCOMMITTED READCOMMITTED READCOMMITTEDLOCK REPEATABLEREAD SERIALIZABLE HOLDLOCK UPDLOCK XLOCK ROWLOCK PAGLOCK TABLOCK TABLOCKX " +
            "READPAST NOWAIT NOEXPAND FORCESEEK FORCESCAN SNAPSHOT INDEX KEEPIDENTITY KEEPDEFAULTS IGNORE_CONSTRAINTS IGNORE_TRIGGERS").Split(' '));
    }

    private bool StartsTableHints => IsSymbol("(") && Peek() is { Kind: TokenKind.Word } hint && TableHints.Contains(hint.Text) && Peek(2) is { Kind: TokenKind.Symbol, Text: ")" or "," or "(" or "=" };

    private void TSqlTableHints()
    {
        if (Is("WITH") && IsSymbolAt(1, "(")) { _i++; if (!StartsTableHints) throw Unexpected("a table hint"); }
        if (StartsTableHints) SkipParentheses();
        if (Is("TABLESAMPLE")) throw Err.Unsupported("TABLESAMPLE", Current.Start);
    }

    private void TSqlJoinHint()
    {
        if (_dialect.TSql && Current is { Kind: TokenKind.Word, Text: "LOOP" or "HASH" or "MERGE" or "REMOTE" } && IsAt(1, "JOIN")) _i++;
    }

    // What can follow a table: APPLY, PIVOT and UNPIVOT
    private TableRef? TSqlTable(TableRef left, int position)
    {
        if (Try("CROSS", "APPLY")) return new JoinTable(JoinKind.Inner, left, ParseTablePrimary(true), null, null, false) { Pos = position };
        if (Try("OUTER", "APPLY")) return new JoinTable(JoinKind.Left, left, ParseTablePrimary(true), new LiteralExpr(SqlValue.True, SqlType.Boolean), null, false) { Pos = position };
        if (Try("PIVOT"))
        {
            ExpectSymbol("(");
            if (ParsePrimary() is not FunctionExpr { Args.Count: 1 } call) throw Err.Syntax("PIVOT takes an aggregate function of a column.", position);
            Expect("FOR");
            if (ParseNameOrCall() is not ColumnExpr column) throw Unexpected("a column name");
            Expect("IN");
            var values = NameList();
            ExpectSymbol(")");
            return new PivotTable(left, call, column, values, TableAlias()) { Pos = position };
        }
        if (Try("UNPIVOT"))
        {
            ExpectSymbol("(");
            var value = Name("a column name");
            Expect("FOR");
            var name = Name("a column name");
            Expect("IN");
            var columns = NameList();
            ExpectSymbol(")");
            return new UnpivotTable(left, value, name, columns, TableAlias()) { Pos = position };
        }
        return null;

        string TableAlias() { Try("AS"); return Name("an alias"); }
    }

    private FunctionTable? TSqlTableFunction()
    {
        if (!IsSymbolAt(1, "(") || Current.Kind != TokenKind.Word || Current.Text is not ("OPENJSON" or "STRING_SPLIT" or "GENERATE_SERIES")) return null;
        var t = _tokens[_i];
        _i += 2;
        var args = Separated(ParseExpr);
        ExpectSymbol(")");
        List<(string, SqlType, string?, bool)>? with = null;
        if (t.Text == "OPENJSON" && Try("WITH"))
        {
            ExpectSymbol("(");
            with = Separated(() =>
            {
                var name = Name("a column name");
                var type = ParseType();
                var path = Current.Kind == TokenKind.String ? _tokens[_i++].Text : null;
                return (name, type, path, Try("AS", "JSON"));
            });
            ExpectSymbol(")");
        }
        var (alias, columns) = Correlation();
        return new FunctionTable(t.Text, args, with, alias, columns) { Pos = t.Start };
    }

    // ---- Statements

    private Statement? TSqlStatement()
    {
        if (Is("WITH"))
        {
            var q = ParseQueryExpression();
            if (q.Body is not ValuesBody { Rows.Count: 0 }) return OfQuery(q);
            _writes = true;
            if (Try("INSERT")) return TSqlInsert(q.With);
            if (Try("UPDATE")) return TSqlUpdate(q.With);
            if (Try("DELETE")) return TSqlDelete(q.With);
            Expect("MERGE");
            return TSqlMerge(q.With);
        }
        if (IsSymbol("(") || StartsQuery()) return OfQuery(ParseQueryExpression());
        return Current.Kind is TokenKind.Word or TokenKind.Quoted ? TSqlProgram(Current.Start) ?? TSqlDefinition(Current.Start) : null;
    }

    // SELECT ... INTO makes a table
    private static Statement OfQuery(Query q)
    {
        var first = q.Body;
        while (first is SetBody s) first = s.L;
        return first is SelectBody { Into: { } name } ? new CreateTableStatement(name.Schema == "pg_temp" ? name with { Schema = null } : name, [], [], false) { As = q, WithData = true, OwnSession = name.Schema == "pg_temp" } : new QueryStatement(q);
    }

    private OutputClause ParseOutput()
    {
        var items = Separated(ParseSelectItem);
        if (!Try("INTO")) return new OutputClause(items, null, null);
        var table = QualifiedName("a table name");
        return new OutputClause(items, table, IsSymbol("(") && !StartsNestedQuery() ? NameList() : null);
    }

    // One clause can fill a table, and another give rows
    private T WithOutput<T>(T s) where T : ChangeStatement
    {
        while (Try("OUTPUT"))
        {
            var output = ParseOutput();
            s = output.Into != null ? s with { OutputInto = output } : s with { Output = output };
        }
        return s;
    }

    private InsertStatement TSqlInsert(List<Cte>? with)
    {
        var top = ParseTop();
        Try("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        TSqlTableHints();
        var columns = IsSymbol("(") && !StartsNestedQuery() ? NameList() : null;
        var s = WithOutput(new InsertStatement(table, columns, null, null) { Pos = position, With = with, Top = top });
        if (Try("DEFAULT")) { Expect("VALUES"); return s; }
        bool? overriding = null;
        if (Try("OVERRIDING"))
        {
            overriding = Try("SYSTEM");
            if (overriding == false) Expect("USER");
            Expect("VALUE");
        }
        _fromCall = Is("EXEC") || Is("EXECUTE");
        return _fromCall ? s : s with { Source = ParseQueryExpression(), OverridingSystem = overriding };
    }

    private bool _fromCall;

    private Statement TSqlInsertOrCall()
    {
        _fromCall = false;
        var s = TSqlInsert(null);
        if (!_fromCall) return s;
        _i++;
        _procedural = true;
        var temporary = IsTemporary(s);
        return new InsertCallStatement(s with { Writes = !temporary, Temporary = temporary }, (CallStatement)TSqlCall());
    }

    private UpdateStatement TSqlUpdate(List<Cte>? with)
    {
        var top = ParseTop();
        var position = Current.Start;
        var table = QualifiedName("a table name");
        TSqlTableHints();
        var alias = Alias();
        Expect("SET");
        var s = WithOutput(new UpdateStatement(table, alias, ParseAssignments(), null) { Pos = position, With = with, Top = top });
        s = s with { From = Try("FROM") ? Separated(ParseTableRef) : null, Where = Try("WHERE") ? ParseExpr() : null };
        TSqlOption();
        return s;
    }

    private DeleteStatement TSqlDelete(List<Cte>? with)
    {
        var top = ParseTop();
        Try("FROM");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        TSqlTableHints();
        var s = WithOutput(new DeleteStatement(table, Alias(), null) { Pos = position, With = with, Top = top });
        s = s with { From = Try("FROM") ? Separated(ParseTableRef) : null, Where = Try("WHERE") ? ParseExpr() : null };
        TSqlOption();
        return s;
    }

    private MergeStatement TSqlMerge(List<Cte>? with)
    {
        var top = ParseTop();
        Try("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        TSqlTableHints();
        var alias = Try("AS") || IsAlias ? Name() : null;
        Expect("USING");
        var source = ParseTableRef();
        Expect("ON");
        var on = ParseExpr();
        var clauses = new List<MergeClause>();
        while (Try("WHEN"))
        {
            var matched = !Try("NOT");
            Expect("MATCHED");
            var bySource = false;
            if (!matched && Try("BY")) { bySource = Try("SOURCE"); if (!bySource) Expect("TARGET"); }
            var condition = Try("AND") ? ParseExpr() : null;
            Expect("THEN");
            if (matched || bySource)
            {
                if (Try("DELETE")) clauses.Add(new MergeClause(true, condition, null, null, null) { BySource = bySource });
                else { Expect("UPDATE"); Expect("SET"); clauses.Add(new MergeClause(true, condition, ParseAssignments(), null, null) { BySource = bySource }); }
                continue;
            }
            Expect("INSERT");
            var columns = IsSymbol("(") ? NameList() : null;
            if (Try("DEFAULT")) { Expect("VALUES"); clauses.Add(new MergeClause(false, condition, null, [], [])); continue; }
            Expect("VALUES");
            ExpectSymbol("(");
            var values = Separated(ParseExprOrDefault);
            ExpectSymbol(")");
            clauses.Add(new MergeClause(false, condition, null, columns, values));
        }
        if (clauses.Count == 0) throw Unexpected("WHEN");
        var s = WithOutput(new MergeStatement(table, alias, source, on, clauses) { Pos = position, With = with, Top = top });
        TSqlOption();
        return s;
    }
}
