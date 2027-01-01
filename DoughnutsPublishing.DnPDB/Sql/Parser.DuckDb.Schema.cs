namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Definitions of DuckDB, its macros, and the statements that show what there is.</summary>
internal sealed partial class Parser
{
    private Statement? DuckDefinition()
    {
        var t = Current;
        switch (t.Text)
        {
            case "CREATE": _i++; _writes = true; return DuckCreate(t.Start);
            case "ALTER": _i++; _writes = true; return DuckAlter(t.Start);
            case "DROP": _i++; _writes = true; return DuckDrop();
            case "COMMENT" when IsAt(1, "ON"): _i += 2; _writes = true; return DuckComment();
            case "USE":
            {
                _i++;
                var name = QualifiedName("a name");
                return new SetStatement("SETTING", ("schema", (SqlValue?)SqlValue.Str(name.ToString())));
            }
            case "DESCRIBE" or "DESC" or "SHOW" or "SUMMARIZE": return OfQuery(new Query(new SelectBody { Items = [new SelectItem(null, null, true, null, t.Start)], From = [DuckShown()] }));
            case "CALL":
            {
                _i++;
                var call = PgPrimary();
                if (call is not FunctionExpr f) throw DuckUnexpected();
                return OfQuery(new Query(new SelectBody { Items = [new SelectItem(null, null, true, null, t.Start)], From = [new FunctionTable(f.Name.ToLowerInvariant(), [], null, null, null) { Call = f, Pos = t.Start }] }));
            }
        }
        return null;
    }

    // ---- CREATE

    private Statement DuckCreate(int position)
    {
        var replace = Try("OR", "REPLACE");
        var own = Try("TEMPORARY") || Try("TEMP");
        if (!own && Try("PERSISTENT")) { }
        if (Try("TABLE"))
        {
            var exists = IfNotExists();
            return DuckTable(QualifiedName("a table name"), exists, replace, own);
        }
        if (Is("VIEW") || Is("RECURSIVE") && IsAt(1, "VIEW"))
        {
            var recursive = Try("RECURSIVE");
            _i++;
            var exists = IfNotExists();
            var name = QualifiedName("a view name");
            var names = IsSymbol("(") ? NameList() : null;
            Expect("AS");
            var (query, sql) = PgQueryText(position, "A view");
            if (recursive)
            {
                if (names == null) throw DuckUnexpected();
                sql = $"WITH RECURSIVE {DuckDbWriter.Name(name.Name)}({string.Join(", ", names.Select(n => DuckDbWriter.Name(n)))}) AS ({sql}) SELECT * FROM {DuckDbWriter.Name(name.Name)}";
                query = ParseQuery(sql, _dialect);
            }
            return new CreateViewStatement(name, names, query, sql, replace) { IfNotExists = exists, OwnSession = own };
        }
        if (Is("UNIQUE") || Is("INDEX")) return DuckIndex(position);
        if (Try("SEQUENCE"))
        {
            var exists = IfNotExists();
            var name = QualifiedName("a sequence name");
            var (options, _) = DuckSequence();
            return new CreateSequenceStatement(name, options, exists) { OwnSession = own, Replace = replace };
        }
        if (Try("SCHEMA"))
        {
            var exists = IfNotExists();
            var name = QualifiedName("a schema name");
            if (name.Schema != null && !_dialect.Same(name.Schema, "memory")) return new CreateSchemaStatement(name.Name, exists) { Database = name.Schema };
            return new CreateSchemaStatement(name.Name, exists);
        }
        if (Try("TYPE"))
        {
            var exists = IfNotExists();
            var name = QualifiedName("a type name");
            Expect("AS");
            var made = new CreateDuckStatement('Y', name, "") { Replace = replace, IfNotExists = exists, OwnSession = own };
            if (!Is("ENUM") || !IsSymbolAt(1, "(") || !StartsQuery(2)) return made with { Type = ParseType() };
            _i += 2;
            var query = ParseQueryExpression();
            ExpectSymbol(")");
            return made with { Labels = query };
        }
        if (Try("MACRO") || Try("FUNCTION"))
        {
            var exists = IfNotExists();
            var name = QualifiedName("a name");
            var first = _i;
            var table = DuckMacros().Table;
            return new CreateDuckStatement(table ? 'F' : 'M', name, Slice(first)) { Replace = replace, IfNotExists = exists, OwnSession = own };
        }
        if (Try("TRIGGER")) return DuckTrigger(position, replace);
        if (Is("SECRET") || Is("PERSISTENT")) throw Err.Unsupported("CREATE SECRET", position);
        throw DuckUnexpected();
    }

    private CreateTableStatement DuckTable(ObjectName name, bool exists, bool replace, bool own)
    {
        var columns = new List<ColumnSpec>();
        var constraints = new List<ConstraintSpec>();
        List<string>? names = null;
        var made = Is("AS") || IsSymbol("(") && Peek().Kind is TokenKind.Word or TokenKind.Quoted && Peek(2) is { Kind: TokenKind.Symbol, Text: "," or ")" };
        if (made && IsSymbol("(")) names = NameList();
        if (!made)
        {
            ExpectSymbol("(");
            if (IsSymbol(")")) throw Err.Make("42601", "Parser Error: Table must have at least one column!", Current.Start);
            do
            {
                // A list can end with a comma
                if (IsSymbol(")")) break;
                if (StartsConstraint && !(Is("CHECK") && !IsSymbolAt(1, "("))) constraints.Add(DuckConstraint());
                else columns.Add(DuckColumn());
            } while (TrySymbol(","));
            ExpectSymbol(")");
        }
        if (Try("WITH")) { PgParentheses(); throw Err.Make("42601", "Catalog Error: WITH clause is not supported for tables in a duckdb catalog"); }
        var end = "PRESERVE";
        if (Try("ON", "COMMIT")) { end = Try("DELETE") ? "DELETE" : Try("DROP") ? "DROP" : Try("PRESERVE") ? end : throw DuckUnexpected(); if (end != "DROP") Expect("ROWS"); }
        if (end != "PRESERVE") throw Err.Make("0A000", "Not implemented Error: Only ON COMMIT PRESERVE ROWS is supported");
        if (!made) return new CreateTableStatement(name, columns, constraints, exists) { OwnSession = own, Replace = replace };
        Expect("AS");
        var query = ParseQueryExpression();
        return new CreateTableStatement(name, columns, constraints, exists) { As = query, AsColumns = names, WithData = PgData(), OwnSession = own, Replace = replace };
    }

    private static string[] AfterName => AfterName_.All;
    private static class AfterName_
    {
        public static readonly string[] All = ["AS", "GENERATED", "NOT", "NULL", "DEFAULT", "PRIMARY", "UNIQUE", "CHECK", "REFERENCES", "COLLATE", "CONSTRAINT", "USING"];
    }

    // What stands behind VARCHAR
    private string? _collation;
    private string DuckCollationName() => QualifiedName("a collation").ToString().ToUpperInvariant();

    private ColumnSpec DuckColumn()
    {
        var name = Name("a column name");
        _collation = null;
        var typed = Current.Kind is TokenKind.Word or TokenKind.Quoted && !(Current.Kind == TokenKind.Word && AfterName.Contains(Current.Text));
        var column = new ColumnSpec(name, typed ? ParseType() : SqlType.Null);
        column = column with { Collation = _collation };
        while (true)
        {
            var constraint = Try("CONSTRAINT") ? Name("a constraint name") : null;
            ConstraintSpec c;
            if (Try("NOT", "NULL")) { column = column with { NotNull = true }; column.Constraints.Add(new NotNullSpec()); continue; }
            if (Try("NULL")) continue;
            if (Try("DEFAULT")) { column = column with { Default = Source(PgOther) }; continue; }
            if (Is("GENERATED") || Is("AS"))
            {
                var always = true;
                if (Try("GENERATED")) { if (!Try("ALWAYS")) { Expect("BY"); Expect("DEFAULT"); always = false; } }
                Expect("AS");
                // DuckDB has none, but ISO SQL has, and EF Core needs them
                if (Try("IDENTITY")) { column = column with { Identity = IdentityOptions(), IdentityAlways = always, NotNull = true }; continue; }
                column = column with { Generated = InParentheses() };
                if (Try("STORED")) throw Err.Make("42601", "Invalid Input Error: Can not create a STORED generated column!");
                Try("VIRTUAL");
                continue;
            }
            if (Try("COLLATE")) { column = column with { Collation = DuckCollationName() }; continue; }
            if (Is("USING") && IsAt(1, "COMPRESSION")) { _i += 3; continue; }
            if (Try("PRIMARY")) { Expect("KEY"); c = new KeySpec(true, [name], true); }
            else if (Try("UNIQUE")) c = new KeySpec(false, [name], true);
            else if (Try("CHECK")) c = new CheckSpec(InParentheses());
            else if (Is("REFERENCES")) c = DuckReferences([name]);
            else if (constraint != null) throw DuckUnexpected();
            else break;
            c.Column = name;
            c.Name = constraint;
            column.Constraints.Add(c);
        }
        return !typed && column.Generated == null ? throw DuckUnexpected() : column;
    }

    private ConstraintSpec DuckConstraint()
    {
        if (Try("CONSTRAINT")) { var name = Name("a constraint name"); var named = DuckConstraint(); named.Name = name; return named; }
        if (Try("PRIMARY")) { Expect("KEY"); return new KeySpec(true, NameList(), true); }
        if (Try("UNIQUE")) return new KeySpec(false, NameList(), true);
        if (Try("CHECK")) return new CheckSpec(InParentheses());
        Expect("FOREIGN");
        Expect("KEY");
        return DuckReferences(NameList());
    }

    private ForeignSpec DuckReferences(List<string> columns)
    {
        var f = ParseReferences(columns);
        if (f.TargetColumns != null && f.TargetColumns.Count != columns.Count) throw Err.Make("42830", "Parser Error: The number of referencing and referenced columns for foreign keys must be the same");
        return f with { OnDelete = f.OnDelete == RefAction.Restrict ? RefAction.NoAction : f.OnDelete, OnUpdate = f.OnUpdate == RefAction.Restrict ? RefAction.NoAction : f.OnUpdate };
    }

    private CreateIndexStatement DuckIndex(int position)
    {
        var unique = Try("UNIQUE");
        Expect("INDEX");
        Try("CONCURRENTLY");
        var exists = IfNotExists();
        if (Is("ON")) throw Err.Make("0A000", "Not implemented Error: Please provide an index name, e.g., CREATE INDEX my_name ...", position);
        var name = QualifiedName("an index name");
        Expect("ON");
        var table = QualifiedName("a table name");
        if (Try("USING") && Name().ToUpperInvariant() is not "ART" and var method) throw Err.Make("42704", $"Binder Error: Unknown index type: {method}");
        ExpectSymbol("(");
        var keys = Separated(PgIndexKey);
        ExpectSymbol(")");
        if (Try("WITH")) PgParentheses();
        if (Is("WHERE")) throw Err.Make("0A000", "Not implemented Error: Creating partial indexes is not supported currently", Current.Start);
        return new CreateIndexStatement(name.Name, table, [], unique, exists) { Keys = keys };
    }

    private (SequenceOptions, HashSet<string>) DuckSequence()
    {
        var given = new HashSet<string>();
        if (Current is { Kind: TokenKind.Word, Text: "RESTART" or "OWNED" or "AS" }) throw DuckUnexpected();
        SequenceOptions o;
        try { (o, _) = PgSequence(given); }
        catch (DnpDbException ex) when (ex.SqlState == "22023") { throw Err.Make("22023", "Parser Error: Increment must not be zero"); }
        if (o.Start is { } start)
        {
            if (o.Max is { } max && start > max) throw Err.Make("2200H", $"Parser Error: START value ({start}) cannot be greater than MAXVALUE ({max})");
            if (o.Min is { } min && start < min) throw Err.Make("2200H", $"Parser Error: START value ({start}) cannot be less than MINVALUE ({min})");
        }
        if (o is { Min: { } low, Max: { } high } && low >= high) throw Err.Make("2200H", $"Parser Error: MINVALUE ({low}) must be less than MAXVALUE ({high})");
        return (o, given);
    }

    // ---- Triggers

    private CreateDuckTriggerStatement DuckTrigger(int position, bool replace)
    {
        var exists = IfNotExists();
        var name = Name("a trigger name");
        var time = Try("BEFORE") ? TriggerTime.Before : Try("AFTER") ? TriggerTime.After : Try("INSTEAD", "OF") ? TriggerTime.InsteadOf : throw DuckUnexpected();
        var e = Try("INSERT") ? TriggerEvent.Insert : Try("DELETE") ? TriggerEvent.Delete : Try("UPDATE") ? TriggerEvent.Update : throw DuckUnexpected();
        string[] columns = e == TriggerEvent.Update && Try("OF") ? [.. Separated(() => Name("a column name"))] : [];
        Expect("ON");
        var table = QualifiedName("a table name");
        string? old = null, made = null;
        if (Try("REFERENCING"))
            while (Is("OLD") || Is("NEW"))
            {
                var isOld = Try("OLD");
                if (!isOld) _i++;
                Expect("TABLE");
                Try("AS");
                if (isOld) old = Name(); else made = Name();
            }
        var row = false;
        if (Try("FOR", "EACH")) { row = Try("ROW"); if (!row) Expect("STATEMENT"); }
        if (time == TriggerTime.InsteadOf) throw Err.Make("0A000", "Not implemented Error: INSTEAD OF triggers are not yet supported", position);
        if (row && time == TriggerTime.Before) throw Err.Make("0A000", "Not implemented Error: BEFORE FOR EACH ROW triggers are not yet supported", position);
        if (row && e == TriggerEvent.Update) throw Err.Make("0A000", "Not implemented Error: UPDATE FOR EACH ROW triggers are not yet supported", position);
        var first = _i;
        if (!Is("INSERT") && !Is("UPDATE") && !Is("DELETE") && !Is("MERGE") && !Is("WITH")) throw DuckUnexpected();
        if (row && !Is("INSERT")) throw Err.Make("0A000", $"Not implemented Error: {Current.Text} trigger bodies in FOR EACH ROW triggers are not yet supported", position);
        DuckStatement();
        return new CreateDuckTriggerStatement(name, table, new TriggerDef(name, time, e, row, "", "") { Columns = columns, OldTable = old, NewTable = made, When = Slice(first) }) { Replace = replace, IfNotExists = exists };
    }

    // ---- Macros

    // What the names of parameters stand for, while the body of a macro is read
    private Dictionary<string, Expr>? _given;

    /// <summary>The forms of a macro, from the text that the catalog keeps.</summary>
    public static (bool Table, DuckMacro[] Forms) ParseMacros(string sql, Dialect dialect)
    {
        var p = new Parser(sql, dialect, false);
        var (table, forms) = p.DuckMacros();
        return (table, [.. forms]);
    }

    /// <summary>The body of a macro, with expressions in the place of its parameters.</summary>
    public static Expr MacroValue(string body, Dialect dialect, Dictionary<string, Expr> given) => new Parser(body, dialect, false) { _given = given }.ParseExpr();
    public static Query MacroQuery(string body, Dialect dialect, Dictionary<string, Expr> given) => new Parser(body, dialect, false) { _given = given }.ParseQueryExpression();
    /// <summary>The change that a trigger makes, with the values of the row in it.</summary>
    public static ChangeStatement ParseChange(string body, Dialect dialect, Dictionary<string, Expr>? given = null) => (ChangeStatement)new Parser(body, dialect, false) { _given = given }.DuckStatement()!;

    private (bool Table, List<DuckMacro> Forms) DuckMacros()
    {
        var forms = new List<DuckMacro>();
        bool? table = null;
        do
        {
            ExpectSymbol("(");
            var given = new List<(string Name, SqlType? Type, string? Default)>();
            if (!IsSymbol(")"))
                do
                {
                    var name = Name("the name of a parameter");
                    var type = IsSymbol(",") || IsSymbol(")") || IsSymbol(":=") || Is("DEFAULT") ? null : ParseType();
                    var normal = TrySymbol(":=") || Try("DEFAULT") ? Source(ParseExpr).Sql : null;
                    if (given.Exists(g => _dialect.Same(g.Name, name))) throw Err.Make("42601", $"Parser Error: Duplicate parameter \"{name}\" in macro definition");
                    if (normal == null && given.Exists(g => g.Default != null)) throw Err.Make("42601", "Parser Error: Parameter without a default follows parameter with a default");
                    given.Add((name, type, normal));
                } while (TrySymbol(","));
            ExpectSymbol(")");
            Expect("AS");
            var rows = Try("TABLE");
            if (table != null && table != rows) throw Err.Make("42601", "Parser Error: Cannot mix table and scalar macro function definitions");
            table = rows;
            var first = _i;
            if (rows) ParseQueryExpression(); else ParseExpr();
            forms.Add(new DuckMacro(given, Slice(first)));
        } while (TrySymbol(","));
        return (table == true, forms);
    }

    // x, x.field and x.function() in the body of a macro, where x is a parameter
    private Expr? DuckGiven(List<string> parts, int position)
    {
        if (_given == null || !_given.TryGetValue(parts[0], out var value)) return null;
        if (IsSymbol("("))
        {
            if (parts.Count < 2) return null;
            for (var i = 1; i < parts.Count - 1; i++) value = new FieldExpr(value, parts[i]) { Pos = position };
            return PgCall(new ObjectName(null, parts[^1]), position) is FunctionExpr f ? f with { Args = [value, .. f.Args], Names = f.Names == null ? null : [null, .. f.Names] } : throw DuckUnexpected();
        }
        foreach (var field in parts.Skip(1)) value = new FieldExpr(value, field) { Pos = position };
        return value;
    }

    // ---- ALTER

    private Statement DuckAlter(int position)
    {
        if (Try("SEQUENCE"))
        {
            var missing = IfExists();
            var name = QualifiedName("a sequence name");
            if (Try("RENAME", "TO")) throw Err.Make("0A000", "Not implemented Error: Renaming sequences is not yet supported");
            if (!Try("OWNED")) throw DuckUnexpected();
            Expect("BY");
            var owner = QualifiedName("a table name");
            return new AlterSequenceStatement(name, new SequenceOptions(), ["OWNER"]) { IfExists = missing, Owner = (owner, "") };
        }
        if (Try("VIEW"))
        {
            var missing = IfExists();
            var name = QualifiedName("a view name");
            if (!Try("RENAME", "TO")) throw DuckUnexpected();
            return new RenameStatement("VIEW", name, Name()) { IfExists = missing };
        }
        if (Is("SCHEMA") || Is("INDEX")) throw Err.Make("0A000", "Not implemented Error: Altering schemas is not yet supported", position);
        Expect("TABLE");
        var absent = IfExists();
        var table = QualifiedName("a table name");
        if (Try("RENAME", "TO")) return new RenameStatement("TABLE", table, Name()) { IfExists = absent };
        var action = Action();
        if (IsSymbol(",")) throw Err.Make("42601", "Parser Error: Only one ALTER command per statement is supported");
        return new AlterTableStatement(table, [action]) { IfExists = absent };

        // s.field
        string Path() => string.Join('\0', Dotted());
        List<string> Dotted() { var parts = new List<string> { Name("a column name") }; while (TrySymbol(".")) parts.Add(Name("the name of a field")); return parts; }

        AlterAction Action()
        {
            if (Try("ADD"))
            {
                if (StartsConstraint) return new AddConstraint(DuckConstraint());
                Try("COLUMN");
                var exists = IfNotExists();
                List<string> inside = [];
                while (IsSymbolAt(1, ".")) { inside.Add(Name()); _i++; }
                var column = DuckColumn();
                if (column.Generated != null) throw Err.Make("0A000", "Parser Error: Adding generated columns after table creation is not supported yet");
                if (column.Constraints.Exists(c => c is CheckSpec)) throw Err.Make("0A000", "Parser Error: Adding columns with CHECK constraints is not supported yet");
                return new AddColumn(inside.Count == 0 ? column : column with { Name = string.Join('\0', [.. inside, column.Name]) }, exists);
            }
            if (Try("DROP"))
            {
                if (Try("CONSTRAINT")) { var unless = IfExists(); return new DropConstraint(Name(), unless, Cascade()); }
                Try("COLUMN");
                var exists = IfExists();
                return new DropColumn(Path(), exists, Cascade());
            }
            if (Try("RENAME"))
            {
                Try("COLUMN");
                var from = Path();
                Expect("TO");
                return new RenameColumn(from, Name("a column name"));
            }
            if (Try("SET")) { if (Is("PARTITIONED") || Is("SORTED") || IsSymbol("(")) throw Err.Make("0A000", "Not implemented Error: No support for that ALTER TABLE option yet!"); throw DuckUnexpected(); }
            if (!Try("ALTER")) throw DuckUnexpected();
            Try("COLUMN");
            var name = Path();
            if (Try("SET", "DEFAULT")) return new AlterColumn(name, ColumnChange.SetDefault) { Default = Source(ParseExpr) };
            if (Try("DROP", "DEFAULT")) return new AlterColumn(name, ColumnChange.DropDefault);
            if (Try("DROP", "NOT")) { Expect("NULL"); return new AlterColumn(name, ColumnChange.DropNotNull); }
            if (Is("SET") && IsAt(1, "NOT")) { _i += 2; Expect("NULL"); return new AlterColumn(name, ColumnChange.SetNotNull); }
            if (Try("SET")) Expect("DATA");
            Expect("TYPE");
            SqlType? type = Is("USING") ? null : ParseType();
            return new AlterColumn(name, ColumnChange.Type) { Type = type, Using = Try("USING") ? Source(ParseExpr) : type == null ? throw DuckUnexpected() : null };
        }
    }

    // ---- DROP and COMMENT

    private Statement DuckDrop()
    {
        string kind;
        if (Try("TABLE")) kind = "TABLE";
        else if (Try("VIEW")) kind = "VIEW";
        else if (Try("INDEX")) kind = "INDEX";
        else if (Try("SEQUENCE")) kind = "SEQUENCE";
        else if (Try("SCHEMA")) kind = "SCHEMA";
        else if (Try("TYPE")) kind = "TYPE";
        else if (Try("TRIGGER")) kind = "TRIGGER";
        else if (Try("MACRO") || Try("FUNCTION")) kind = Try("TABLE") ? "MACRO TABLE" : "MACRO";
        else throw DuckUnexpected();
        var exists = IfExists();
        var name = QualifiedName("a name");
        if (IsSymbol(",")) throw Err.Make("0A000", "Not implemented Error: Can only drop one object at a time");
        ObjectName? on = null;
        if (kind == "TRIGGER") { if (!Try("ON")) { _i--; throw DuckAt(_tokens[_i]); } on = QualifiedName("a table name"); }
        var cascade = Cascade();
        return new DropStatement(kind, name, exists, cascade) { On = on };
    }

    private CommentDuckStatement DuckComment()
    {
        var kind = Current.Text;
        _i++;
        if (kind is "MACRO" or "FUNCTION") kind = Try("TABLE") ? "MACRO TABLE" : "MACRO";
        else if (kind is not ("TABLE" or "COLUMN" or "VIEW" or "INDEX" or "SEQUENCE" or "TYPE" or "SCHEMA" or "DATABASE")) { _i--; throw DuckUnexpected(); }
        string? column = null;
        ObjectName name;
        if (kind == "COLUMN")
        {
            var parts = new List<string> { Name() };
            while (TrySymbol(".")) parts.Add(Name("a column name"));
            if (parts.Count < 2) throw DuckUnexpected();
            (name, column) = (new ObjectName(parts.Count > 2 ? parts[^3] : null, parts[^2]) { Database = parts.Count > 3 ? parts[^4] : null }, parts[^1]);
        }
        else name = QualifiedName("a name");
        Expect("IS");
        return new CommentDuckStatement(kind, name, column, Try("NULL") ? null : PgString("a comment"));
    }

    // ---- DESCRIBE, SHOW and SUMMARIZE

    private bool StartsShow(int at) => Peek(at) is { Kind: TokenKind.Word, Text: "DESCRIBE" or "DESC" or "SHOW" or "SUMMARIZE" };

    private DuckShow DuckShown()
    {
        var position = Current.Start;
        var word = _tokens[_i++].Text;
        var kind = word == "SUMMARIZE" ? word : "DESCRIBE";
        if (StartsQuery() || IsSymbol("(")) return new DuckShow(kind, null, ParseQueryExpression(), null) { Pos = position };
        if (kind == "DESCRIBE")
        {
            if (Current.Kind == TokenKind.End || IsSymbol(";") || IsSymbol(")") || Try("ALL", "TABLES")) return Shown("ALL TABLES");
            if (Is("TABLES"))
            {
                _i++;
                return new DuckShow("TABLES", Try("FROM") ? QualifiedName("a name").ToString() : null, null, null) { Pos = position };
            }
            if (Try("DATABASES")) return Shown("DATABASES");
            if (Try("SCHEMAS")) return Shown("SCHEMAS");
            if (Try("VARIABLES")) return Shown("VARIABLES");
        }
        if (Current.Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(1, "(") && PgTableFunction() is { } rows) return new DuckShow(kind, null, All(rows), null) { Pos = position };
        if (Current.Kind == TokenKind.String) { var file = new NamedTable(new ObjectName(null, _tokens[_i++].Text), null, null) { Pos = position }; return new DuckShow(kind, null, All(file), null) { Pos = position }; }
        var name = QualifiedName("a name");
        // SHOW threads shows a setting, unless there is a table
        return new DuckShow(kind, word == "SHOW" && name.Schema == null ? name.Name : null, All(new NamedTable(name, null, null) { Pos = position }), null) { Pos = position };

        DuckShow Shown(string what) => new(what, null, null, null) { Pos = position };
        Query All(TableRef from) => new(new SelectBody { Items = [new SelectItem(null, null, true, null, position)], From = [from] });
    }

    private DnpDbException DuckAt(Token t) => Err.Make("42601", $"Parser Error: syntax error at or near \"{_sql[t.Start..t.End]}\"", t.Start);
}
