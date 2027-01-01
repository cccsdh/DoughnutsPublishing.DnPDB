using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

internal sealed partial class Parser
{
    private string? TargetSchema() => Try("CURRENT_SCHEMA") ? null : Name();

    private Statement ParseStatement()
    {
        var t = Current;
        if (_dialect.TSql && TSqlStatement() is { } other) return other;
        if (_dialect.Postgres && PgStatement() is { } own) return own;
        if (_dialect.MySql && MyStatement() is { } mine) return mine;
        if (_dialect.Duck && DuckStatement() is { } duck) return duck;
        if (_dialect.Oracle && OracleStatement() is { } theirs) return theirs;
        if (_dialect.Firebird && FirebirdStatement() is { } fire) return fire;
        if (IsSymbol("(") || StartsQuery()) return OfQuery(ParseQueryExpression());
        if (t.Kind != TokenKind.Word) throw Unexpected("a statement");
        if (_dialect.Db2Syntax && Db2Statement() is { } special) return special;
        _i++;
        switch (t.Text)
        {
            case "INSERT": _writes = true; return _dialect.TSql ? TSqlInsertOrCall() : ParseInsert();
            case "UPDATE": _writes = true; return _dialect.TSql ? TSqlUpdate(null) : ParseUpdate();
            case "DELETE": _writes = true; return _dialect.TSql ? TSqlDelete(null) : ParseDelete();
            case "MERGE": _writes = true; return _dialect.TSql ? TSqlMerge(null) : ParseMerge();
            case "TRUNCATE":
                _writes = true;
                Expect("TABLE");
                var target = QualifiedName("a table name");
                var restart = Try("RESTART", "IDENTITY");
                if (!restart) Try("CONTINUE", "IDENTITY");
                if (_dialect.Db2Syntax) restart |= Db2TruncateOptions();
                restart |= _dialect.TSql;
                return new TruncateStatement(target, restart);
            case "CREATE": _writes = true; return ParseCreate();
            case "ALTER": _writes = true; return ParseAlter();
            case "DROP": _writes = true; return ParseDrop();
            case "EXPLAIN": return new ExplainStatement(ParseStatement());
            case "START": Expect("TRANSACTION"); return new TransactionStatement(TxAction.Begin, null, TransactionModes());
            case "BEGIN": Extension("BEGIN", t.Start); if (!Try("TRANSACTION")) Try("WORK"); return new TransactionStatement(TxAction.Begin, null, TransactionModes());
            case "COMMIT": Try("WORK"); if (Is("AND")) NoChain(); return new TransactionStatement(TxAction.Commit, null, null);
            case "ROLLBACK":
                Try("WORK");
                if (Is("AND")) NoChain();
                if (!Try("TO")) return new TransactionStatement(TxAction.Rollback, null, null);
                Try("SAVEPOINT");
                return new TransactionStatement(TxAction.RollbackTo, Name(), null);
            case "SAVEPOINT": return new TransactionStatement(TxAction.Savepoint, Name(), null);
            case "RELEASE": Expect("SAVEPOINT"); return new TransactionStatement(TxAction.Release, Name(), null);
            case "SET": return ParseSet();
            case "GRANT" or "REVOKE" or "CALL" or "DECLARE": throw Err.Unsupported(t.Text, t.Start);
        }
        _i--;
        throw Unexpected("a statement");
    }

    private void NoChain()
    {
        _i++;
        if (!Try("NO")) throw Err.Unsupported("AND CHAIN", Current.Start);
        Expect("CHAIN");
    }

    private IsolationLevel? TransactionModes()
    {
        IsolationLevel? level = null;
        do
        {
            if (Try("ISOLATION", "LEVEL"))
            {
                if (_dialect.TSql && Try("SNAPSHOT")) level = IsolationLevel.Snapshot;
                else if (Try("READ", "COMMITTED")) level = IsolationLevel.ReadCommitted;
                else if (Try("READ", "UNCOMMITTED")) level = IsolationLevel.ReadUncommitted;
                else if (Try("REPEATABLE", "READ")) level = IsolationLevel.RepeatableRead;
                else { Expect("SERIALIZABLE"); level = IsolationLevel.Serializable; }
            }
            else if (Try("READ", "WRITE")) { }
            else if (Is("READ")) throw Err.Unsupported("READ ONLY", Current.Start);
            else break;
        } while (TrySymbol(","));
        return level;
    }

    private SetStatement ParseSet()
    {
        if (_dialect.Db2Syntax && IsAt(1, "SCHEMA")) Try("CURRENT");
        if (Try("SCHEMA"))
        {
            if (_dialect.Db2Syntax) TrySymbol("=");
            if (Current.Kind == TokenKind.String) return new SetStatement("SCHEMA", _tokens[_i++].Text);
            return new SetStatement("SCHEMA", Name());
        }
        if (Try("TIME", "ZONE")) return new SetStatement("TIME ZONE", Try("LOCAL") ? null : ParsePrimary() is LiteralExpr l ? l.Value : throw Unexpected("a time zone"));
        if (Try("SESSION", "CHARACTERISTICS")) { Expect("AS"); Expect("TRANSACTION"); return new SetStatement("ISOLATION", TransactionModes()); }
        if (Try("TRANSACTION")) return new SetStatement("TRANSACTION", TransactionModes());
        throw Unexpected("SCHEMA, TIME ZONE, TRANSACTION or SESSION CHARACTERISTICS");
    }

    // ---- Data changes

    private InsertStatement ParseInsert()
    {
        Expect("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        if (Try("DEFAULT")) { Expect("VALUES"); return new InsertStatement(table, null, null, null) { Pos = position }; }
        var columns = IsSymbol("(") && !StartsNestedQuery() ? NameList() : null;
        bool? overriding = null;
        if (Try("OVERRIDING"))
        {
            overriding = Try("SYSTEM");
            if (overriding == false) Expect("USER");
            Expect("VALUE");
        }
        return new InsertStatement(table, columns, ParseQueryExpression(), overriding) { Pos = position };
    }

    private string? Alias() => Try("AS") || IsAlias && !Is("SET") ? Name() : null;

    private List<Assignment> ParseAssignments() => LikePg ? Separated(PgAssignment) : Separated(() =>
    {
        var position = Current.Start;
        if (IsSymbol("("))
        {
            var columns = NameList();
            ExpectSymbol("=");
            return new Assignment(columns, ParseExpr(), position);
        }
        if (_ps != null && Is("ROW") && IsSymbolAt(1, "=")) { _i += 2; return new Assignment(["\0ROW"], new PsSpreadExpr(ParsePrimary()) { Pos = position }, position); }
        var name = Name("a column name");
        // Some write the table's name in front
        string? table = null;
        while (TrySymbol(".")) (table, name) = (name, _dialect.Db2Syntax || _dialect.TSql || _dialect.MySql || _dialect.Oracle || _dialect.Firebird ? Name("a column name") : throw Err.Syntax("Only the column name stands left of =.", position));
        if (_dialect.TSql && Current is { Kind: TokenKind.Symbol, Text: "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" } op) { _i++; return new Assignment([name], ParseExpr(), position) { Op = op.Text[..1] }; }
        if (!(_dialect.MySql && TrySymbol(":="))) ExpectSymbol("=");
        return new Assignment([name], ParseExprOrDefault(), position) { Table = table };
    });

    private UpdateStatement ParseUpdate()
    {
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Alias();
        Expect("SET");
        var set = ParseAssignments();
        if (Is("FROM")) throw Err.Syntax("ISO SQL has no UPDATE ... FROM. Use MERGE, or a subquery.", Current.Start);
        var where = Try("WHERE") ? ParseExpr() : null;
        if (_dialect.Db2Syntax) Db2Isolation();
        return new UpdateStatement(table, alias, set, where) { Pos = position };
    }

    private DeleteStatement ParseDelete()
    {
        if (!Try("FROM") && !((_dialect.Db2Syntax || _dialect.Oracle) && IsName)) throw Unexpected("FROM");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Alias();
        var where = Try("WHERE") ? ParseExpr() : null;
        if (_dialect.Db2Syntax) Db2Isolation();
        return new DeleteStatement(table, alias, where) { Pos = position };
    }

    private MergeStatement ParseMerge()
    {
        Expect("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Try("AS") || IsName ? Name() : null;
        Expect("USING");
        var source = ParseTableRef();
        Expect("ON");
        var on = ParseExpr();
        var clauses = new List<MergeClause>();
        while (Try("WHEN"))
        {
            var matched = !Try("NOT");
            Expect("MATCHED");
            var condition = Try("AND") ? ParseExpr() : null;
            Expect("THEN");
            if (matched)
            {
                if (Try("DELETE")) clauses.Add(new MergeClause(true, condition, null, null, null));
                else { Expect("UPDATE"); Expect("SET"); clauses.Add(new MergeClause(true, condition, ParseAssignments(), null, null)); }
                continue;
            }
            Expect("INSERT");
            var columns = IsSymbol("(") ? NameList() : null;
            Expect("VALUES");
            ExpectSymbol("(");
            var values = Separated(ParseExprOrDefault);
            ExpectSymbol(")");
            clauses.Add(new MergeClause(false, condition, null, columns, values));
        }
        if (clauses.Count == 0) throw Unexpected("WHEN");
        if (_dialect.Db2Syntax && Try("ELSE")) Expect("IGNORE");
        return new MergeStatement(table, alias, source, on, clauses) { Pos = position };
    }

    // ---- Definitions

    private bool IfNotExists()
    {
        if (!Is("IF")) return false;
        Extension("IF NOT EXISTS", _tokens[_i++].Start);
        Expect("NOT");
        Expect("EXISTS");
        return true;
    }

    private bool IfExists()
    {
        if (!Is("IF")) return false;
        Extension("IF EXISTS", _tokens[_i++].Start);
        Expect("EXISTS");
        return true;
    }

    private bool Cascade()
    {
        if (Try("CASCADE")) return true;
        Try("RESTRICT");
        return false;
    }

    private Statement ParseCreate()
    {
        var position = Current.Start;
        var replace = Try("OR", "REPLACE");
        if (replace) Extension("OR REPLACE", position);
        if (Is("VIEW") || Is("RECURSIVE"))
        {
            if (!Try("VIEW")) throw Err.Unsupported("CREATE RECURSIVE VIEW", position);
            var view = QualifiedName("a view name");
            var names = IsSymbol("(") ? NameList() : null;
            Expect("AS");
            var first = _i;
            var count = _parameters.Count;
            var query = ParseQueryExpression();
            if (_parameters.Count > count) throw Err.Make("42P02", "A view cannot have parameters.", position);
            var sql = Slice(first);
            if (Is("WITH")) throw Err.Unsupported("WITH CHECK OPTION", Current.Start);
            return new CreateViewStatement(view, names, query, sql, replace);
        }
        if (replace) throw Unexpected("VIEW");
        if (Try("SCHEMA")) { var exists = IfNotExists(); var schema = Name("a schema name"); if ((_dialect.Db2Syntax || _dialect.TSql) && Try("AUTHORIZATION")) Name(); return new CreateSchemaStatement(schema, exists); }
        if (Try("SEQUENCE"))
        {
            var exists = IfNotExists();
            return new CreateSequenceStatement(QualifiedName("a sequence name"), ParseSequenceOptions(false, []), exists);
        }
        var unique = Try("UNIQUE");
        if (_dialect.TSql && !Try("CLUSTERED")) Try("NONCLUSTERED");
        if (Try("INDEX"))
        {
            Extension("CREATE INDEX", position);
            var exists = IfNotExists();
            var name = QualifiedName("an index name");
            Expect("ON");
            var table = QualifiedName("a table name");
            ExpectSymbol("(");
            var columns = Separated(() =>
            {
                if (IsSymbolAt(1, "(")) throw Err.Unsupported("An index on an expression", Current.Start);
                var c = Name("a column name");
                if (!Try("DESC")) Try("ASC");
                return c;
            });
            ExpectSymbol(")");
            if (_dialect.TSql)
            {
                var (filter, nulls) = TSqlFilter(columns);
                TSqlStorage();
                return new CreateIndexStatement(name.Name, table, columns, unique, exists) { ExcludeNulls = nulls, Filter = filter };
            }
            if (Is("WHERE")) throw Err.Unsupported("An index with a filter", Current.Start);
            var excludeNulls = false;
            if (_dialect.Db2Syntax)
            {
                Db2StorageOptions();
                if (Try("EXCLUDE", "NULL")) { Expect("KEYS"); excludeNulls = columns.Count == 1 ? true : throw Err.Unsupported("EXCLUDE NULL KEYS with several columns", Previous.Start); }
                else if (Try("INCLUDE", "NULL")) Expect("KEYS");
                Db2StorageOptions();
            }
            return new CreateIndexStatement(name.Name, table, columns, unique, exists) { ExcludeNulls = excludeNulls };
        }
        if (unique) throw Unexpected("INDEX");
        if (Is("GLOBAL") || Is("LOCAL") || Is("TEMPORARY")) throw Err.Unsupported("A temporary table", Current.Start);
        if (!Is("TABLE"))
        {
            if (Current.Kind == TokenKind.Word && Current.Text is "TRIGGER" or "PROCEDURE" or "FUNCTION" or "DOMAIN" or "TYPE" or "ROLE" or "USER") throw Err.Unsupported("CREATE " + Current.Text, position);
            throw Unexpected("TABLE, VIEW, INDEX, SEQUENCE or SCHEMA");
        }
        _i++;
        return ParseCreateTable();
    }

    private CreateTableStatement ParseCreateTable()
    {
        var exists = IfNotExists();
        var name = QualifiedName("a table name");
        var columns = new List<ColumnSpec>();
        var constraints = new List<ConstraintSpec>();
        List<string>? names = null;
        if (IsSymbol("(") && Peek(2) is { Kind: TokenKind.Symbol, Text: "," or ")" }) names = NameList();
        else if (!Is("AS"))
        {
            (columns, constraints) = TableElements();
            if (_dialect.Db2Syntax) Db2StorageOptions();
            if (_dialect.TSql) TSqlStorage();
            return new CreateTableStatement(name, columns, constraints, exists);
        }
        Expect("AS");
        var query = IsSymbol("(") ? ParenthesizedQuery() : ParseQueryExpression();
        var data = true;
        if (Try("WITH")) { data = !Try("NO"); Expect("DATA"); }
        else if (_dialect.Db2Syntax && Try("DEFINITION", "ONLY")) data = false;
        if (_dialect.Db2Syntax) Db2StorageOptions();
        return new CreateTableStatement(name, columns, constraints, exists) { As = query, AsColumns = names, WithData = data };
    }

    private (List<ColumnSpec>, List<ConstraintSpec>) TableElements()
    {
        var (columns, constraints) = (new List<ColumnSpec>(), new List<ConstraintSpec>());
        ExpectSymbol("(");
        do
        {
            if (_dialect.TSql && IsSymbol(")")) break;
            if (StartsConstraint) constraints.Add(ParseTableConstraint());
            else columns.Add(ParseColumn());
        } while (TrySymbol(","));
        ExpectSymbol(")");
        return (columns, constraints);
    }

    private SourceExpr Source(Func<Expr> parse)
    {
        var first = _i;
        var count = _parameters.Count;
        var e = parse();
        if (_parameters.Count > count) throw Err.Make("42P02", "A definition cannot have parameters.", _tokens[first].Start);
        return new SourceExpr(e, Slice(first));
    }

    private SourceExpr InParentheses()
    {
        ExpectSymbol("(");
        var e = Source(ParseExpr);
        ExpectSymbol(")");
        return e;
    }

    private ColumnSpec ParseColumn()
    {
        var name = Name("a column name");
        if (_dialect.Oracle && Current is { Kind: TokenKind.Word, Text: "VARCHAR2" or "VARCHAR" or "NVARCHAR2" or "RAW" } && !IsSymbolAt(1, "(")) throw Err.Make("42611", "missing left parenthesis", Current.Start).As(906);
        var column = _dialect.TSql && Try("AS") ? TSqlComputed(name) : new ColumnSpec(name, _dialect.Oracle && (IsSymbol(",") || IsSymbol(")") || Current is { Kind: TokenKind.Word, Text: "GENERATED" or "AS" or "PRIMARY" or "UNIQUE" or "DEFAULT" or "NOT" or "NULL" or "CONSTRAINT" or "CHECK" or "REFERENCES" }) ? SqlType.Null : ParseType());
        return ColumnOptions(column);
    }

    private ColumnSpec ColumnOptions(ColumnSpec column)
    {
        var name = column.Name;
        while (true)
        {
            if (_dialect.Db2Syntax && Db2ColumnOption(column) is { } changed) { column = changed; continue; }
            if (_dialect.TSql && TSqlColumnOption(column) is { } other) { column = other; continue; }
            if (_dialect.Oracle && OracleColumnOption(column) is { } theirs) { column = theirs; continue; }
            if (Try("DEFAULT")) { column = column with { Default = Source(ParseAdditive) }; continue; }
            if (Try("GENERATED"))
            {
                var always = Try("ALWAYS");
                if (!always) { Expect("BY"); Expect("DEFAULT"); }
                Expect("AS");
                if (Try("IDENTITY")) column = column with { Identity = IdentityOptions(), IdentityAlways = always, NotNull = true };
                else
                {
                    column = column with { Generated = InParentheses() };
                    if (Try("STORED")) { }
                }
                continue;
            }
            if (Try("NOT", "NULL")) { column = column with { NotNull = true }; continue; }
            if (Try("NULL")) { Extension("NULL as a constraint", Previous.Start); continue; }
            if (Is("COLLATE")) throw Err.Unsupported("COLLATE", Current.Start);
            if (Is("CONSTRAINT") || Is("PRIMARY") || Is("UNIQUE") || Is("CHECK") || Is("REFERENCES"))
            {
                var constraintName = Try("CONSTRAINT") ? Name("a constraint name") : null;
                if (constraintName != null && Try("NOT", "NULL")) { column = column with { NotNull = true }; continue; }
                ConstraintSpec c;
                if (Try("PRIMARY")) { Expect("KEY"); c = new KeySpec(true, [name], true); }
                else if (Try("UNIQUE")) c = new KeySpec(false, [name], NullsDistinct());
                else if (Try("CHECK")) c = new CheckSpec(InParentheses());
                else c = ParseReferences([name]);
                c.Name = constraintName;
                if (_dialect.Oracle) OracleTiming(c);
                else ConstraintTiming();
                column.Constraints.Add(c);
                continue;
            }
            return column;
        }
    }

    private bool NullsDistinct()
    {
        if (!Try("NULLS")) return !_dialect.UniqueNulls;
        var distinct = !Try("NOT");
        Expect("DISTINCT");
        return distinct;
    }

    private void ConstraintTiming()
    {
        while (true)
        {
            if (_dialect.TSql) TSqlStorage();
            if (_dialect.Db2Syntax && (Try("ENABLE", "QUERY") || Try("DISABLE", "QUERY"))) { Expect("OPTIMIZATION"); continue; }
            if (Try("NOT", "DEFERRABLE") || Try("INITIALLY", "IMMEDIATE") || Try("ENFORCED")) continue;
            if (Is("DEFERRABLE") || Is("INITIALLY") || Is("NOT") && IsAt(1, "ENFORCED")) throw Err.Unsupported("A deferred or unenforced constraint", Current.Start);
            return;
        }
    }

    private ConstraintSpec ParseTableConstraint()
    {
        if (_dialect.TSql && Try("INDEX")) return TSqlIndex(null);
        var name = Try("CONSTRAINT") ? Name("a constraint name") : null;
        ConstraintSpec c;
        if (_dialect.Postgres && Is("EXCLUDE")) throw Err.Unsupported("An exclusion constraint", Current.Start);
        if (_dialect.Postgres && (Is("PRIMARY") || Is("UNIQUE"))) c = PgKey();
        else if (Try("PRIMARY")) { Expect("KEY"); c = new KeySpec(true, KeyList(), true); }
        else if (Try("UNIQUE")) { var distinct = NullsDistinct(); c = new KeySpec(false, KeyList(), distinct); }
        else if (Try("CHECK")) { if (_dialect.TSql) TSqlStorage(); c = new CheckSpec(InParentheses()); }
        else
        {
            Expect("FOREIGN");
            Expect("KEY");
            var columns = NameList();
            if (!Is("REFERENCES")) throw Unexpected("REFERENCES");
            c = ParseReferences(columns);
        }
        c.Name = name;
        if (_dialect.Postgres) { if (Try("NO")) Expect("INHERIT"); PgTiming(c); }
        else if (_dialect.Oracle) OracleTiming(c);
        else ConstraintTiming();
        return c;
    }

    private List<string> KeyList() => _dialect.TSql ? TSqlKeys() : NameList();

    private ForeignSpec ParseReferences(List<string> columns)
    {
        Expect("REFERENCES");
        var target = QualifiedName("a table name");
        var targetColumns = IsSymbol("(") ? NameList() : null;
        if (Try("MATCH") && !Try("SIMPLE")) throw Err.Unsupported("MATCH " + Current.Text, Current.Start);
        RefAction delete = RefAction.NoAction, update = RefAction.NoAction;
        while (Try("ON"))
        {
            var isDelete = Try("DELETE");
            if (!isDelete) Expect("UPDATE");
            var action = Try("CASCADE") ? RefAction.Cascade : Try("RESTRICT") ? RefAction.Restrict : Try("SET", "NULL") ? RefAction.SetNull : Try("SET", "DEFAULT") ? RefAction.SetDefault
                : Try("NO", "ACTION") ? RefAction.NoAction : throw Unexpected("CASCADE, RESTRICT, SET NULL, SET DEFAULT or NO ACTION");
            if (isDelete) delete = action;
            else update = action;
        }
        return new ForeignSpec(columns, target, targetColumns, delete, update);
    }

    private SequenceOptions IdentityOptions()
    {
        if (!TrySymbol("(")) return new SequenceOptions();
        var o = ParseSequenceOptions(true, []);
        ExpectSymbol(")");
        return o;
    }

    private SequenceOptions ParseSequenceOptions(bool identity, HashSet<string> given)
    {
        var o = _dialect.Db2Syntax ? new SequenceOptions { Type = SqlType.Integer } : new SequenceOptions { Full = _dialect.TSql };
        while (true)
        {
            var position = Current.Start;
            if (Try("START")) { Expect("WITH"); o = o with { Start = Whole() }; given.Add("START"); }
            else if (Try("INCREMENT"))
            {
                Expect("BY");
                o = o with { Increment = Whole() };
                if (o.Increment == 0) throw Err.Make("2200H", "The increment cannot be 0.", position) is var no && _dialect.Oracle ? no.As(4002) : no;
                given.Add("INCREMENT");
            }
            else if (_dialect.Oracle && OracleSequenceOption(identity, given, ref o)) { }
            else if (Try("MINVALUE")) { o = o with { Min = Whole() }; given.Add("MIN"); }
            else if (Try("MAXVALUE")) { o = o with { Max = Whole() }; given.Add("MAX"); }
            else if (Try("CYCLE")) { o = o with { Cycle = true }; given.Add("CYCLE"); }
            else if (Is("NO") && Peek() is { Kind: TokenKind.Word, Text: "MINVALUE" or "MAXVALUE" or "CYCLE" })
            {
                _i++;
                given.Add(_tokens[_i++].Text switch { "MINVALUE" => "MIN", "MAXVALUE" => "MAX", _ => "CYCLE" });
            }
            else if (Try("RESTART")) o = o with { Restart = true, RestartWith = Try("WITH") ? Whole() : null };
            else if (!identity && Try("AS")) o = o with { Type = ParseType() };
            else if (_dialect.Db2Syntax && (Try("NO", "CACHE") || Try("NO", "ORDER") || Try("ORDER") || Try("NOCACHE") || Try("NOORDER"))) { }
            else if (_dialect.TSql && Try("NO", "CACHE")) { }
            else if (Try("CACHE")) { Extension("CACHE", position); if (!_dialect.TSql || Current.Kind == TokenKind.Number) Whole(); }
            else if (identity && TrySymbol(",")) { }
            else return o;
        }
    }

    private Statement ParseAlter()
    {
        if (Try("SEQUENCE"))
        {
            var sequence = QualifiedName("a sequence name");
            if (Try("RENAME")) { Extension("RENAME", Previous.Start); Expect("TO"); return new RenameStatement("SEQUENCE", sequence, Name()); }
            if (Try("SET", "SCHEMA")) return new MoveStatement("SEQUENCE", sequence, TargetSchema());
            var given = new HashSet<string>();
            return new AlterSequenceStatement(sequence, ParseSequenceOptions(false, given), given);
        }
        if (Try("INDEX"))
        {
            Extension("ALTER INDEX", Previous.Start);
            var index = QualifiedName("an index name");
            ObjectName? on = Try("ON") ? QualifiedName("a table name") : null;
            Expect("RENAME");
            Expect("TO");
            return new RenameStatement("INDEX", on == null ? index : new ObjectName(on.Schema, on.Name + "\0" + index.Name), Name());
        }
        Expect("TABLE");
        var table = QualifiedName("a table name");
        if (Is("RENAME") && IsAt(1, "TO")) { Extension("RENAME", Current.Start); _i += 2; return new RenameStatement("TABLE", table, Name()); }
        if (Try("SET", "SCHEMA")) { Extension("SET SCHEMA", Previous.Start); return new MoveStatement("TABLE", table, TargetSchema()); }
        return new AlterTableStatement(table, _dialect.Db2Syntax ? Db2AlterActions() : Separated(ParseAlterAction));
    }

    private AlterAction ParseAlterAction()
    {
        if (Try("ADD"))
        {
            if (Current.Kind == TokenKind.Word && Current.Text is "CONSTRAINT" or "PRIMARY" or "UNIQUE" or "CHECK" or "FOREIGN") return new AddConstraint(ParseTableConstraint());
            Try("COLUMN");
            var exists = IfNotExists();
            return new AddColumn(ParseColumn(), exists);
        }
        if (Try("DROP"))
        {
            if (_dialect.Db2Syntax)
            {
                if (Try("PRIMARY", "KEY")) return new DropConstraint(null, false, false);
                if (Try("FOREIGN", "KEY") || Try("UNIQUE") || Try("CHECK")) return new DropConstraint(Name(), false, false);
            }
            if (Try("CONSTRAINT")) { var missing = IfExists(); return new DropConstraint(Name(), missing, Cascade()); }
            Try("COLUMN");
            var exists = IfExists();
            return new DropColumn(Name(), exists, Cascade());
        }
        if (Is("RENAME"))
        {
            Extension("RENAME", _tokens[_i++].Start);
            Try("COLUMN");
            var from = Name();
            Expect("TO");
            return new RenameColumn(from, Name());
        }
        Expect("ALTER");
        Try("COLUMN");
        var column = Name("a column name");
        if (Try("SET"))
        {
            if (Try("DEFAULT")) return new AlterColumn(column, ColumnChange.SetDefault) { Default = Source(ParseAdditive) };
            if (Try("NOT", "NULL")) return new AlterColumn(column, ColumnChange.SetNotNull);
            Expect("DATA");
            Expect("TYPE");
            return new AlterColumn(column, ColumnChange.Type) { Type = ParseType() };
        }
        if (Try("DROP"))
        {
            if (Try("DEFAULT")) return new AlterColumn(column, ColumnChange.DropDefault);
            if (Try("NOT", "NULL")) return new AlterColumn(column, ColumnChange.DropNotNull);
            if (Try("IDENTITY")) return new AlterColumn(column, ColumnChange.DropIdentity);
            Expect("EXPRESSION");
            return new AlterColumn(column, ColumnChange.DropExpression);
        }
        if (Try("ADD"))
        {
            Expect("GENERATED");
            var always = Try("ALWAYS");
            if (!always) { Expect("BY"); Expect("DEFAULT"); }
            Expect("AS");
            Expect("IDENTITY");
            return new AlterColumn(column, ColumnChange.AddIdentity) { Identity = IdentityOptions(), Always = always };
        }
        if (Is("RESTART")) return new AlterColumn(column, ColumnChange.RestartIdentity) { Identity = ParseSequenceOptions(true, []) };
        throw Unexpected("SET, DROP, ADD or RESTART");
    }

    private DropStatement ParseDrop()
    {
        var kind = Current.Kind == TokenKind.Word ? Current.Text : "";
        if (kind is not ("TABLE" or "VIEW" or "INDEX" or "SEQUENCE" or "SCHEMA")) throw Unexpected("TABLE, VIEW, INDEX, SEQUENCE or SCHEMA");
        if (kind == "INDEX") Extension("DROP INDEX", Current.Start);
        _i++;
        var exists = IfExists();
        var name = QualifiedName();
        ObjectName? on = null;
        if (kind == "INDEX" && Try("ON")) on = QualifiedName("a table name");
        return new DropStatement(kind, name, exists, Cascade()) { On = on };
    }
}
