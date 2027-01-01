namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Definitions of Oracle. What says how data is stored has no effect here, and is skipped.</summary>
internal sealed partial class Parser
{
    private Statement? OracleDefinition()
    {
        if (Current.Kind != TokenKind.Word) return null;
        switch (Current.Text)
        {
            case "CREATE": _i++; _writes = true; return OracleCreate();
            case "ALTER" when !IsAt(1, "SESSION"): _i++; _writes = true; return OracleAlter();
            case "DROP": _i++; _writes = true; return OracleDrop();
            case "TRUNCATE":
                _i++;
                _writes = true;
                Expect("TABLE");
                var target = QualifiedName("a table name");
                if (Try("PRESERVE") || Try("PURGE")) { Expect("MATERIALIZED"); Expect("VIEW"); Expect("LOG"); }
                if (Try("REUSE") || Try("DROP")) { Try("ALL"); Expect("STORAGE"); }
                return new TruncateStatement(target, false) { Cascade = Try("CASCADE") };
            case "RENAME":
                _i++;
                _writes = true;
                var from = QualifiedName("a table name");
                Expect("TO");
                return new RenameStatement("ANY", from, Name());
            case "COMMENT":
            {
                _i++;
                _writes = true;
                Expect("ON");
                if (!Try("TABLE") && !Try("MATERIALIZED", "VIEW"))
                {
                    Expect("COLUMN");
                    var parts = new List<string> { Name("a column name") };
                    while (TrySymbol(".")) parts.Add(Name("a column name"));
                    if (parts.Count is < 2 or > 3) throw Err.Syntax("COMMENT ON COLUMN takes table.column.", Previous.Start).As(1748);
                    Expect("IS");
                    return new CommentStatement(new ObjectName(parts.Count == 3 ? parts[0] : null, parts[^2]), parts[^1], Text());
                }
                var name = QualifiedName("a table name");
                Expect("IS");
                return new CommentStatement(name, null, Text());

                string Text() => Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a string").As(1780);
            }
            case "GRANT" or "REVOKE" or "ANALYZE" or "PURGE" or "AUDIT" or "NOAUDIT" or "ADMINISTER": SkipStatement(); return new NoStatement();
            case "FLASHBACK": throw Err.Unsupported("FLASHBACK", Current.Start);
            case "SET" when IsAt(1, "ROLE"): SkipStatement(); return new NoStatement();
            case "SET" when IsAt(1, "CONSTRAINT") || IsAt(1, "CONSTRAINTS"):
            {
                _i += 2;
                var names = Try("ALL") ? null : Separated(() => QualifiedName("a constraint name").Name);
                var deferred = Try("DEFERRED");
                if (!deferred) Expect("IMMEDIATE");
                return new SetStatement("CONSTRAINTS", (names, deferred));
            }
            case "SET" when IsAt(1, "TRANSACTION"):
                _i += 2;
                if (Try("READ", "ONLY")) { TransactionName(); return new SetStatement("TRANSACTION", System.Data.IsolationLevel.Serializable); }
                if (Is("NAME")) { TransactionName(); return new NoStatement(); }
                var level = TransactionModes();
                TransactionName();
                return new SetStatement("TRANSACTION", level);
            default: return null;
        }

        void TransactionName() { if (Try("NAME")) _i++; }
    }

    private void SkipStatement()
    {
        while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
    }

    private static HashSet<string> OracleStorageWords => OracleStorageWords_.All;
    private static class OracleStorageWords_
    {
        public static readonly HashSet<string> All = new(
            ("PCTFREE PCTUSED INITRANS MAXTRANS STORAGE TABLESPACE LOGGING NOLOGGING FILESYSTEM_LIKE_LOGGING COMPRESS NOCOMPRESS ROW COLUMN COMPUTE ONLINE REVERSE NOREVERSE SORT NOSORT PARALLEL NOPARALLEL CACHE NOCACHE " +
             "RESULT_CACHE MONITORING NOMONITORING SEGMENT PARTITION SUBPARTITION PARTITIONS LOCAL GLOBAL LOB ENABLE DISABLE ROWDEPENDENCIES NOROWDEPENDENCIES ORGANIZATION OVERFLOW INCLUDING PCTTHRESHOLD MAPPING NOMAPPING " +
             "INMEMORY NO MEMOPTIMIZE ILM INDEXING NESTED VARRAY VISIBLE INVISIBLE UNUSABLE USABLE DEFAULT PCTVERSION RETENTION STATISTICS SUPPLEMENTAL PRESERVE DEFINITION FLASHBACK ALLOW").Split(' '));
    }

    /// <summary>Skips what says where and how something is stored: words, their numbers and names, and all in parentheses.</summary>
    private void OracleStorage()
    {
        while (Current.Kind == TokenKind.Word && OracleStorageWords.Contains(Current.Text))
        {
            var word = _tokens[_i++].Text;
            switch (word)
            {
                case "TABLESPACE": Name(); break;
                case "ORGANIZATION":
                    if (Try("EXTERNAL")) throw Err.Unsupported("An external table", Previous.Start);
                    if (!Try("HEAP")) Expect("INDEX");
                    break;
                // PARTITION BY RANGE (a) INTERVAL (1) (PARTITION p VALUES LESS THAN (1) TABLESPACE x, ...), LOB (c) STORE AS SECUREFILE x (...)
                case "PARTITION" or "SUBPARTITION" or "LOB" or "NESTED" or "VARRAY" or "LOCAL" or "GLOBAL" or "SUPPLEMENTAL" or "INMEMORY" or "ILM" or "COMPRESS" or "ROW" or "COLUMN" or "OVERFLOW" or "NO" or "FLASHBACK":
                    while (Current.Kind is TokenKind.Number or TokenKind.Quoted or TokenKind.String or TokenKind.Word && !(Is("AS") && !(Previous is { Kind: TokenKind.Word, Text: "STORE" })) || IsSymbol("(") || IsSymbol("."))
                        if (IsSymbol("(")) SkipParentheses(); else _i++;
                    break;
                default:
                    while (Current.Kind is TokenKind.Number || Current is { Kind: TokenKind.Word, Text: "CREATION" or "IMMEDIATE" or "DEFERRED" or "MOVEMENT" or "STATISTICS" or "FOR" or "BASIC" or "ADVANCED" or "ALL" or "QUERY" or "ARCHIVE" or "LOW" or "HIGH" })
                        _i++;
                    if (IsSymbol("(")) SkipParentheses();
                    break;
            }
        }
    }

    /// <summary>What stands behind a constraint: its index, whether it holds, and when it is looked at. Without one, behind NOT NULL.</summary>
    private void OracleTiming(ConstraintSpec? c)
    {
        while (true)
        {
            if (Try("ENABLE") || Try("VALIDATE") || Try("RELY") || Try("NORELY") || Try("NOT", "DEFERRABLE") || Try("INITIALLY", "IMMEDIATE")) continue;
            var position = Current.Start;
            if (Try("DISABLE")) { if (c == null) throw Err.Unsupported("NOT NULL DISABLE", position); c.Off = true; }
            else if (Try("NOVALIDATE")) { if (c != null) c.Trusts = true; }
            else if (Try("DEFERRABLE")) { if (c != null) c.Deferrable = true; }
            else if (Try("INITIALLY", "DEFERRED")) { if (c != null) c.Deferrable = c.Deferred = true; }
            else if (Try("USING", "INDEX")) UsingIndex();
            else if (Try("EXCEPTIONS")) { Expect("INTO"); QualifiedName(); }
            else return;
            if (c is CheckSpec && c.Deferrable) throw Err.Unsupported("A deferred check", position);
        }

        void UsingIndex()
        {
            if (IsSymbol("(")) { SkipParentheses(); return; }
            if (IsName && !(Current.Kind == TokenKind.Word && (OracleStorageWords.Contains(Current.Text) || Current.Text is "VALIDATE" or "NOVALIDATE" or "RELY" or "NORELY" or "DEFERRABLE" or "INITIALLY" or "EXCEPTIONS"))) { QualifiedName(); return; }
            while (Current.Kind == TokenKind.Word && !Is("ENABLE") && !Is("DISABLE") && OracleStorageWords.Contains(Current.Text))
            {
                if (Try("TABLESPACE")) { Name(); continue; }
                _i++;
                while (Current.Kind == TokenKind.Number || Is("STATISTICS")) _i++;
                if (IsSymbol("(")) SkipParentheses();
            }
        }
    }

    // ---- CREATE

    private Statement OracleCreate()
    {
        var position = Current.Start;
        var replace = Try("OR", "REPLACE");
        var force = false;
        while (true)
        {
            if (Try("FORCE")) force = true;
            else if (Try("NO", "FORCE")) { }
            else if (!Try("NOFORCE") && !Try("EDITIONABLE") && !Try("NONEDITIONABLE") && !Try("EDITIONING")) break;
        }
        if (Try("VIEW")) return OracleView(replace, force);
        if (Is("SYNONYM") || Is("PUBLIC") && IsAt(1, "SYNONYM"))
        {
            var all = Try("PUBLIC");
            _i++;
            var missing = IfNotExists();
            var name = QualifiedName("a synonym name");
            Expect("FOR");
            var target = QualifiedName("a name");
            if (IsSymbol("@")) throw Err.Unsupported("A database link", Current.Start);
            return new CreateSynonymStatement(all ? new ObjectName("PUBLIC", name.Name) : name, target, replace, missing);
        }
        if (IsUnit) return PsCreate(replace);
        if (Is("CONTEXT") || Is("ROLE") || Is("PROFILE") || Is("TABLESPACE") || Is("BIGFILE") || Is("SMALLFILE") || Is("DIRECTORY") || Is("TEMPORARY") && IsAt(1, "TABLESPACE"))
        {
            _writes = false;
            SkipStatement();
            return new NoStatement();
        }
        if (replace) throw Unexpected("VIEW, SYNONYM, PROCEDURE, FUNCTION, PACKAGE, TRIGGER or TYPE").As(922);
        if (Try("USER"))
        {
            var missing = IfNotExists();
            var name = Name("a user name");
            SkipStatement();
            return new CreateSchemaStatement(name, missing);
        }
        // CREATE SCHEMA AUTHORIZATION user holds other statements
        if (Is("SCHEMA")) throw Err.Unsupported("CREATE SCHEMA", position);
        if (Try("SEQUENCE"))
        {
            var missing = IfNotExists();
            var name = QualifiedName("a sequence name");
            if (Try("SHARING")) { ExpectSymbol("="); _i++; }
            return new CreateSequenceStatement(name, ParseSequenceOptions(false, []), missing);
        }
        if (Try("MATERIALIZED"))
        {
            if (Try("VIEW")) return Try("LOG") ? Skipped() : OracleMaterialized();
            throw Unexpected("VIEW");
        }
        var unique = Try("UNIQUE");
        var bitmap = !unique && Try("BITMAP");
        if (Try("INDEX")) return OracleIndex(unique, bitmap);
        if (unique || bitmap) throw Unexpected("INDEX");
        var global = Try("GLOBAL", "TEMPORARY");
        var own = !global && Try("PRIVATE", "TEMPORARY");
        while (Try("IMMUTABLE") || Try("BLOCKCHAIN") || Try("SHARDED") || Try("DUPLICATED")) throw Err.Unsupported($"A table that is {Previous.Text}", Previous.Start);
        if (Try("TABLE")) return OracleTable(global, own);
        if (Current is { Kind: TokenKind.Word, Text: "CLUSTER" or "JAVA" or "LIBRARY" or "DATABASE" or "DOMAIN" or "OPERATOR" or "INDEXTYPE" or "DIMENSION" or "OUTLINE" or "VECTOR" or "ASSERTION" }) throw Err.Unsupported($"CREATE {Current.Text}", position);
        throw Unexpected("the kind of what to create").As(901);

        Statement Skipped() { _writes = false; SkipStatement(); return new NoStatement(); }
    }

    private CreateTableStatement OracleTable(bool global, bool own)
    {
        var exists = IfNotExists();
        var name = QualifiedName("a table name");
        if (Is("OF")) throw Err.Unsupported("A table of objects", Current.Start);
        var (columns, constraints) = (new List<ColumnSpec>(), new List<ConstraintSpec>());
        List<string>? names = null;
        if (IsSymbol("(") && Peek(2) is { Kind: TokenKind.Symbol, Text: "," or ")" }) names = NameList();
        else if (IsSymbol("(")) (columns, constraints) = TableElements();
        var end = global || own ? "DELETE" : "PRESERVE";
        // The rows, or for a private table all of it
        if (own) end = "DROP";
        while (true)
        {
            var at = _i;
            OracleStorage();
            if ((global || own) && Try("ON", "COMMIT"))
            {
                end = Try("DELETE") ? "DELETE" : Try("DROP") ? "DROP" : Try("PRESERVE") ? "PRESERVE" : throw Unexpected("DELETE or PRESERVE");
                if (!Try("ROWS")) Expect("DEFINITION");
            }
            if (_i == at) break;
        }
        var made = new CreateTableStatement(name, columns, constraints, exists) { OwnSession = own, Global = global, OnCommit = end };
        if (columns.Count > 0 && !Is("AS"))
            return columns.Find(c => c.Type.IsNull && c is { Generated: null, Identity: null }) is { } bare ? throw Err.Make("42601", $"Column {bare.Name} needs a type.", Current.Start).As(902) : made;
        if (Is("USAGE") || Is("CLUSTER")) throw Err.Unsupported("CLUSTER", Current.Start);
        if (!Try("AS")) throw (names == null ? Unexpected("'('") : Unexpected("AS")).As(names == null ? 922 : 902);
        return made with { As = ParseQueryExpression(), AsColumns = names, WithData = true };
    }

    private CreateTableStatement OracleMaterialized()
    {
        var exists = IfNotExists();
        var name = QualifiedName("a view name");
        var names = IsSymbol("(") ? NameList() : null;
        var (data, always) = (true, false);
        while (!Is("AS") || Previous is { Kind: TokenKind.Word, Text: "STORE" })
        {
            if (Current.Kind == TokenKind.End || IsSymbol(";")) throw Unexpected("AS").As(905);
            if (Try("BUILD")) { data = !Try("DEFERRED"); if (data) Expect("IMMEDIATE"); }
            else if (Try("ON", "COMMIT")) always = true;
            else if (Try("ON", "PREBUILT")) throw Err.Unsupported("ON PREBUILT TABLE", Previous.Start);
            else if (IsSymbol("(")) SkipParentheses();
            else _i++;
        }
        _i++;
        var first = _i;
        var query = ParseQueryExpression();
        return new CreateTableStatement(name, [], [], exists) { As = query, AsColumns = names, WithData = data, Materialized = Slice(first), OnCommit = always ? "REFRESH" : "PRESERVE" };
    }

    private CreateViewStatement OracleView(bool replace, bool force)
    {
        var exists = IfNotExists();
        var view = QualifiedName("a view name");
        if (Is("OF")) throw Err.Unsupported("A view of objects", Current.Start);
        List<string>? names = null;
        // Names, and constraints that only describe
        if (TrySymbol("("))
        {
            do
            {
                if (StartsConstraint) { ParseTableConstraint(); continue; }
                (names ??= []).Add(Name("a column name"));
                Try("VISIBLE");
                while (Is("CONSTRAINT") || Is("PRIMARY") || Is("UNIQUE") || Is("RELY") || Is("DISABLE") || Is("NOVALIDATE") || Is("KEY")) { if (Try("CONSTRAINT")) Name(); else _i++; }
            } while (TrySymbol(","));
            ExpectSymbol(")");
        }
        if (Try("BEQUEATH") && !Try("DEFINER")) Expect("CURRENT_USER");
        Expect("AS");
        var first = _i;
        var count = _parameters.Count;
        var query = ParseQueryExpression();
        if (_parameters.Count > count) throw Err.Make("42P02", "A view cannot have parameters.", _tokens[first].Start).As(1027);
        var sql = Slice(first);
        string? check = null, checkName = null;
        if (Try("WITH"))
        {
            check = Try("READ") ? "READ" : "CHECK";
            if (check == "READ") Expect("ONLY");
            else { Expect("CHECK"); Expect("OPTION"); }
            if (Try("CONSTRAINT")) checkName = Name("a constraint name");
        }
        return new CreateViewStatement(view, names, query, sql, replace) { Force = force, Check = check, CheckName = checkName, IfNotExists = exists };
    }

    private CreateIndexStatement OracleIndex(bool unique, bool bitmap)
    {
        var exists = IfNotExists();
        var name = QualifiedName("an index name");
        Expect("ON");
        if (Is("CLUSTER")) throw Err.Unsupported("CLUSTER", Current.Start);
        var table = QualifiedName("a table name");
        if (IsName) Name();
        ExpectSymbol("(");
        var keys = Separated(() =>
        {
            var e = Source(ParseExpr);
            return new IndexKey(e, Try("DESC") ? "DESC" : Try("ASC") ? "" : "");
        });
        ExpectSymbol(")");
        if (Is("FROM") || Is("INDEXTYPE")) throw Err.Unsupported("INDEXTYPE", Current.Start);
        OracleStorage();
        return new CreateIndexStatement(name.Name, table, [], unique, exists) { Keys = keys, Method = bitmap ? "bitmap" : "btree" };
    }

    // ---- ALTER

    private Statement OracleAlter()
    {
        var position = Previous.Start;
        if (Try("TABLE"))
        {
            IfExists();
            var table = QualifiedName("a table name");
            if (Try("RENAME", "TO")) return new RenameStatement("TABLE", table, Name());
            var actions = new List<AlterAction>();
            while (Current.Kind != TokenKind.End && !IsSymbol(";")) OracleAlterAction(actions);
            return new AlterTableStatement(table, actions);
        }
        if (Try("INDEX"))
        {
            IfExists();
            var index = QualifiedName("an index name");
            if (Try("RENAME")) { Expect("TO"); return new RenameStatement("INDEX", index, Name()); }
            SkipStatement();
            return new TouchStatement("INDEX", index);
        }
        if (Try("SEQUENCE"))
        {
            IfExists();
            var sequence = QualifiedName("a sequence name");
            var given = new HashSet<string>();
            var options = ParseSequenceOptions(false, given);
            if (options is { Start: not null, Restart: false }) throw Err.Make("42601", "The START WITH of a sequence cannot change.", position).As(2283);
            return new AlterSequenceStatement(sequence, options, given);
        }
        if (Is("VIEW") || Is("MATERIALIZED") || Is("SYNONYM") || Is("PUBLIC"))
        {
            Try("PUBLIC");
            var kind = Try("MATERIALIZED") ? "MATERIALIZED VIEW" : Is("VIEW") ? "VIEW" : "SYNONYM";
            _i++;
            if (Is("LOG")) { SkipStatement(); return new NoStatement(); }
            var name = QualifiedName("a view name");
            SkipStatement();
            return new TouchStatement(kind, name);
        }
        if (IsUnit) return PsAlter();
        if (Current is { Kind: TokenKind.Word, Text: "USER" or "ROLE" or "PROFILE" or "TABLESPACE" or "SYSTEM" or "DATABASE" or "PLUGGABLE" }) { _writes = false; SkipStatement(); return new NoStatement(); }
        throw Unexpected("the kind of what to change").As(940);
    }

    private void OracleAlterAction(List<AlterAction> actions)
    {
        var position = Current.Start;
        if (Try("ADD"))
        {
            if (Current is { Kind: TokenKind.Word, Text: "PARTITION" or "SUBPARTITION" or "SUPPLEMENTAL" }) { SkipStatement(); return; }
            if (TrySymbol("("))
            {
                do Element(); while (TrySymbol(","));
                ExpectSymbol(")");
            }
            else Element();
            OracleStorage();
            return;

            void Element()
            {
                if (StartsConstraint) { var c = ParseTableConstraint(); actions.Add(new AddConstraint(c) { NoCheck = c.Trusts || c.Off }); }
                else actions.Add(new AddColumn(ParseColumn(), false));
            }
        }
        if (Try("MODIFY"))
        {
            if (Current is { Kind: TokenKind.Word, Text: "PARTITION" or "SUBPARTITION" or "LOB" or "DEFAULT" or "NESTED" }) { SkipStatement(); return; }
            if (Is("CONSTRAINT") || Is("PRIMARY") || Is("UNIQUE")) { Switch(); return; }
            if (TrySymbol("("))
            {
                do Modified(); while (TrySymbol(","));
                ExpectSymbol(")");
            }
            else Modified();
            return;
        }
        if (Is("DROP") && Peek() is { Kind: TokenKind.Word, Text: "PARTITION" or "SUBPARTITION" or "SUPPLEMENTAL" }) throw Err.Unsupported("DROP PARTITION", position);
        if (Try("DROP"))
        {
            if (Try("CONSTRAINT")) { var missing = IfExists(); actions.Add(new DropConstraint(Name(), missing, Cascade())); KeepIndex(); return; }
            if (Try("PRIMARY", "KEY")) { actions.Add(new DropConstraint(null, false, Cascade())); KeepIndex(); return; }
            if (Try("UNIQUE")) { actions.Add(new DropUnique(NameList(), Cascade())); KeepIndex(); return; }
            if (Try("UNUSED") || Try("COLUMNS")) { SkipStatement(); return; }
            Columns();
            return;
        }
        if (Try("SET", "UNUSED")) { Columns(); return; }
        if (Try("RENAME"))
        {
            var constraint = Try("CONSTRAINT");
            if (!constraint) Expect("COLUMN");
            var from = Name();
            Expect("TO");
            actions.Add(constraint ? new RenameConstraint(from, Name()) : new RenameColumn(from, Name()));
            return;
        }
        if (Try("READ")) { var on = Try("ONLY"); if (!on) Expect("WRITE"); actions.Add(new SetReadOnly(on)); return; }
        if (Is("ENABLE") || Is("DISABLE"))
        {
            if (Peek() is { Kind: TokenKind.Word, Text: "ROW" or "TABLE" or "STORAGE" or "LOGICAL" }) { _i += 2; while (Current.Kind == TokenKind.Word && Current.Text is "MOVEMENT" or "LOCK" or "IN" or "ROW" or "REPLICATION") _i++; return; }
            if (Peek() is { Kind: TokenKind.Word, Text: "ALL" } && IsAt(2, "TRIGGERS")) { var on = Is("ENABLE"); _i += 3; actions.Add(new EnableTrigger(null, on)); return; }
            var enable = _tokens[_i++].Text == "ENABLE";
            var checks = !Try("NOVALIDATE");
            if (checks) Try("VALIDATE");
            var (name, columns) = Which();
            var cascade = Cascade();
            if (Try("USING", "INDEX")) OracleStorage();
            KeepIndex();
            actions.Add(new SwitchConstraint(name, columns, enable, checks, cascade));
            return;
        }
        if (Is("MOVE") || Is("SHRINK") || Is("SPLIT") || Is("MERGE") || Is("COALESCE") || Is("ALLOCATE") || Is("DEALLOCATE") || Is("MINIMIZE")) { SkipStatement(); return; }
        if (Is("TRUNCATE") || Is("EXCHANGE")) throw Err.Unsupported($"ALTER TABLE ... {Current.Text} PARTITION", position);
        var start = _i;
        OracleStorage();
        if (_i == start) throw Unexpected("ADD, MODIFY, DROP, RENAME, ENABLE or DISABLE").As(1735);

        void KeepIndex() { if (Try("KEEP") || Try("DROP")) Expect("INDEX"); Try("ONLINE"); }

        void Columns()
        {
            List<string> names;
            if (Try("COLUMN")) names = [Name("a column name")];
            else names = NameList();
            var cascade = Try("CASCADE");
            if (cascade) Expect("CONSTRAINTS");
            Try("INVALIDATE");
            if (Try("CHECKPOINT")) Size();
            Try("ONLINE");
            actions.Add(new DropColumns(names, cascade));
        }

        (string?, List<string>?) Which()
        {
            if (Try("CONSTRAINT")) return (Name("a constraint name"), null);
            if (Try("UNIQUE")) return (null, NameList());
            Expect("PRIMARY");
            Expect("KEY");
            return (null, null);
        }

        // MODIFY CONSTRAINT c DISABLE
        void Switch()
        {
            var (name, columns) = Which();
            bool? on = null;
            var checks = true;
            while (true)
            {
                if (Try("ENABLE")) on = true;
                else if (Try("DISABLE")) on = false;
                else if (Try("NOVALIDATE")) checks = false;
                else if (Try("INITIALLY")) { if (!Try("IMMEDIATE")) Expect("DEFERRED"); actions.Add(new DeferConstraint(name!, true, Previous.Text == "DEFERRED")); }
                else if (!Try("VALIDATE") && !Try("RELY") && !Try("NORELY")) break;
            }
            if (on is { } state) actions.Add(new SwitchConstraint(name, columns, state, checks, Cascade()));
        }

        void Modified()
        {
            var name = Name("a column name");
            if (Try("DROP", "IDENTITY")) { actions.Add(new ModifyColumn(new ColumnSpec(name, SqlType.Null), false, true)); return; }
            var plain = Current is { Kind: TokenKind.Word, Text: "DEFAULT" or "NOT" or "NULL" or "CONSTRAINT" or "PRIMARY" or "UNIQUE" or "CHECK" or "REFERENCES" or "GENERATED" or "AS" or "VISIBLE" or "INVISIBLE" };
            actions.Add(new ModifyColumn(ColumnOptions(new ColumnSpec(name, plain ? SqlType.Null : ParseType())), !plain, false));
        }
    }

    // ---- DROP

    private Statement OracleDrop()
    {
        var position = Previous.Start;
        var all = Try("PUBLIC");
        var kind = Current.Kind == TokenKind.Word ? Current.Text : "";
        if (all && kind != "SYNONYM") throw Unexpected("SYNONYM");
        if (kind is "ROLE" or "PROFILE" or "TABLESPACE" or "DIRECTORY" or "CONTEXT") { _writes = false; SkipStatement(); return new NoStatement(); }
        if (IsUnit)
        {
            _i++;
            if (kind is "PACKAGE" or "TYPE" && Try("BODY")) kind += " BODY";
            var missing = IfExists();
            var unit = QualifiedName("a name");
            var force = kind == "TYPE" && Try("FORCE");
            if (kind == "TYPE" && !force) Try("VALIDATE");
            return new DropStatement(kind, unit, missing, force);
        }
        if (kind is not ("TABLE" or "VIEW" or "INDEX" or "SEQUENCE" or "SYNONYM" or "MATERIALIZED" or "USER")) throw Unexpected("the kind of what to drop").As(950);
        _i++;
        if (kind == "MATERIALIZED")
        {
            Expect("VIEW");
            if (Is("LOG")) { _writes = false; SkipStatement(); return new NoStatement(); }
            kind = "MATERIALIZED VIEW";
        }
        var exists = IfExists();
        var name = QualifiedName(kind is "TABLE" ? "a table name" : "a name");
        var cascade = Try("CASCADE");
        if (cascade && kind != "USER") Expect("CONSTRAINTS");
        if (kind == "TABLE") Try("PURGE");
        if (kind == "SYNONYM") Try("FORCE");
        if (kind == "INDEX") while (Try("ONLINE") || Try("FORCE")) { }
        if (kind == "MATERIALIZED VIEW" && Try("PRESERVE")) throw Err.Unsupported("PRESERVE TABLE", Previous.Start);
        return new DropStatement(kind == "USER" ? "SCHEMA" : kind, all ? new ObjectName("PUBLIC", name.Name) : name, exists, cascade);
    }
}
