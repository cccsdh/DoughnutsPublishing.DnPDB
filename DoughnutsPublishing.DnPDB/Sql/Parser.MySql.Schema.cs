namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Definitions as MySQL, mysqldump and Workbench write them.</summary>
internal sealed partial class Parser
{
    private Statement? MyDefinition()
    {
        var first = _i;
        var statement = Defined();
        if (statement == null) _i = first;
        else _writes = true;
        return statement;

        Statement? Defined()
        {
            switch (Current.Text)
            {
                case "CREATE": _i++; return MyCreate();
                case "ALTER": _i++; return MyAlter();
                case "DROP": _i++; return MyDrop();
                case "TRUNCATE": _i++; Try("TABLE"); return new TruncateStatement(QualifiedName("a table name"), true);
                case "RENAME" when IsAt(1, "TABLE") || IsAt(1, "TABLES"):
                {
                    _i += 2;
                    return new SeveralStatement(Separated<Statement>(() =>
                    {
                        var from = QualifiedName("a table name");
                        Expect("TO");
                        return new AlterTableStatement(from, [new RenameTable(QualifiedName("a table name"))]);
                    }));
                }
            }
            return null;
        }
    }

    private Statement? MyCreate()
    {
        var position = Current.Start;
        var replace = TryWords("OR", "REPLACE");
        MyDefiner();
        if (Try("VIEW"))
        {
            var exists = IfNotExists();
            return MyView(replace, exists, false);
        }
        if (Try("DATABASE") || Try("SCHEMA"))
        {
            var exists = IfNotExists();
            var name = Name("a database name");
            MyDatabaseOptions();
            return new CreateSchemaStatement(name, exists);
        }
        if (Is("USER") || Is("ROLE")) { MySkip(); return new NoStatement(); }
        if (IsProgram) return MyCreateProgram();
        var temporary = Try("TEMPORARY");
        if (Try("TABLE")) return MyTable(temporary);
        var kind = Current.Text;
        var unique = Try("UNIQUE");
        var method = Try("FULLTEXT") ? "FULLTEXT" : Is("SPATIAL") ? throw Err.Unsupported("A spatial index", position) : "";
        if (Try("INDEX"))
        {
            var name = Name("an index name");
            MyMethod();
            Expect("ON");
            var table = QualifiedName("a table name");
            var key = new MyKeySpec(MyKeys(), unique, false, method) { Name = name };
            MyIndexOptions();
            MyLocking();
            return new AlterTableStatement(table, [new AddConstraint(key)]);
        }
        throw kind is "EVENT" or "SERVER" or "TABLESPACE" or "RESOURCE" or "LOGFILE" ? Err.Unsupported("CREATE " + kind, position) : Unexpected("TABLE, VIEW, INDEX, PROCEDURE, FUNCTION, TRIGGER or DATABASE");
    }

    // ALGORITHM, DEFINER and SQL SECURITY, which have no effect
    private void MyDefiner()
    {
        while (true)
        {
            if (Try("ALGORITHM")) { ExpectSymbol("="); _i++; }
            else if (Try("DEFINER")) { ExpectSymbol("="); MyUser(); }
            else if (TryWords("SQL", "SECURITY")) { if (!Try("DEFINER")) Expect("INVOKER"); }
            else return;
        }
    }

    // 'name'@'host', `name`@`host` or CURRENT_USER
    private void MyUser()
    {
        _i++;
        if (TrySymbol("(")) ExpectSymbol(")");
        if (Current.Kind == TokenKind.Parameter) _i++;
    }

    private void MySkip() { while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++; }

    private CreateViewStatement MyView(bool replace, bool exists, bool must)
    {
        var position = Current.Start;
        var name = QualifiedName("a view name");
        var names = IsSymbol("(") ? NameList() : null;
        Expect("AS");
        var first = _i;
        var count = _parameters.Count;
        var query = ParseQueryExpression();
        if (_parameters.Count > count) throw Err.Make("HY000", "A view cannot have variables or parameters.", position).As(1351);
        var sql = Slice(first);
        if (Try("WITH")) { if (!Try("CASCADED")) Try("LOCAL"); Expect("CHECK"); Expect("OPTION"); }
        return new CreateViewStatement(name, names, query, sql, replace || must) { MustExist = must, IfNotExists = exists };
    }

    private void MyDatabaseOptions()
    {
        while (true)
        {
            Try("DEFAULT");
            if (TryWords("CHARACTER", "SET") || Try("CHARSET") || Try("COLLATE") || Try("ENCRYPTION")) { TrySymbol("="); _i++; }
            else if (TryWords("READ", "ONLY")) { TrySymbol("="); _i++; }
            else return;
        }
    }

    // ---- CREATE TABLE

    private Statement MyTable(bool temporary)
    {
        var exists = IfNotExists();
        var name = QualifiedName("a table name");
        var columns = new List<ColumnSpec>();
        var constraints = new List<ConstraintSpec>();
        if (Try("LIKE")) return Like();
        if (IsSymbol("(") && IsAt(1, "LIKE")) { _i += 2; var like = Like(); ExpectSymbol(")"); return like; }
        if (IsSymbol("(") && !StartsNestedQuery())
        {
            _i++;
            do
            {
                if (IsConstraint()) constraints.Add(MyConstraint());
                else columns.Add(MyColumn());
            } while (TrySymbol(","));
            ExpectSymbol(")");
        }
        var options = MyTableOptions();
        MyPartitions();
        Query? query = null;
        if (!Try("IGNORE")) Try("REPLACE");
        if (Try("AS") || Is("SELECT") || Is("WITH") || Is("TABLE") || Is("VALUES") || IsSymbol("(")) query = ParseQueryExpression();
        if (columns.Count == 0 && query == null) throw Err.Make("42000", $"Table {name.Name} has no columns.", Current.Start).As(1113);
        return new CreateTableStatement(name, columns, constraints, exists) { OwnSession = temporary, Options = options, As = query, WithData = query != null };

        CreateTableStatement Like() => new(name, [], [], exists) { OwnSession = temporary, Like = QualifiedName("a table name") };
    }

    private bool IsConstraint() => Current.Kind == TokenKind.Word && Current.Text is "CONSTRAINT" or "PRIMARY" or "UNIQUE" or "INDEX" or "KEY" or "FULLTEXT" or "SPATIAL" or "FOREIGN" or "CHECK";

    private ConstraintSpec MyConstraint()
    {
        string? name = null;
        if (Try("CONSTRAINT") && !Is("PRIMARY") && !Is("UNIQUE") && !Is("FOREIGN") && !Is("CHECK")) name = Name("a constraint name");
        if (Try("PRIMARY"))
        {
            Expect("KEY");
            MyMethod();
            var keys = MyKeys();
            MyIndexOptions();
            return new MyKeySpec(keys, true, true, "");
        }
        if (Try("FOREIGN"))
        {
            Expect("KEY");
            var other = IsSymbol("(") ? null : Name("an index name");
            var f = ParseReferences(NameList());
            f.Name = name ?? other;
            return f;
        }
        if (Try("CHECK")) return MyCheck(name);
        var unique = Try("UNIQUE");
        var method = Try("FULLTEXT") ? "FULLTEXT" : Is("SPATIAL") ? throw Err.Unsupported("A spatial index", Current.Start) : "";
        if (!Try("INDEX")) Try("KEY");
        if (!IsSymbol("(") && !Is("USING")) name = Name("an index name");
        MyMethod();
        var parts = MyKeys();
        MyIndexOptions();
        return new MyKeySpec(parts, unique, false, method) { Name = name };
    }

    private CheckSpec MyCheck(string? name)
    {
        var condition = InParentheses();
        var on = !TryWords("NOT", "ENFORCED");
        if (on) Try("ENFORCED");
        return new CheckSpec(condition) { Name = name, Disabled = !on };
    }

    // (a, b(10) DESC, (a + b))
    private List<IndexKey> MyKeys()
    {
        ExpectSymbol("(");
        var keys = Separated(() =>
        {
            SourceExpr e;
            var options = "";
            if (IsSymbol("(")) e = InParentheses();
            else
            {
                var position = Current.Start;
                var name = Name("a column name");
                e = new SourceExpr(new ColumnExpr([name]) { Pos = position }, name);
                if (TrySymbol("("))
                {
                    var length = Size();
                    if (length == 0) throw Err.Make("HY000", $"The part of column {name} has no length.", position).As(1391);
                    options = $"({length})";
                    ExpectSymbol(")");
                }
            }
            if (Try("DESC")) options += " DESC";
            else Try("ASC");
            return new IndexKey(e, options);
        });
        ExpectSymbol(")");
        return keys;
    }

    private void MyMethod() { if (Try("USING") || Try("TYPE")) _i++; }

    private void MyIndexOptions()
    {
        while (true)
        {
            if (Is("USING")) MyMethod();
            else if (Try("KEY_BLOCK_SIZE")) { TrySymbol("="); _i++; }
            else if (TryWords("WITH", "PARSER")) _i++;
            else if (Try("COMMENT") || Try("ENGINE_ATTRIBUTE") || Try("SECONDARY_ENGINE_ATTRIBUTE")) { TrySymbol("="); _i++; }
            else if (!Try("VISIBLE") && !Try("INVISIBLE")) return;
        }
    }

    // ALGORITHM=INPLACE LOCK=NONE
    private bool MyLocking()
    {
        var any = false;
        while (Is("ALGORITHM") || Is("LOCK") && !IsAt(1, "IN")) { _i++; TrySymbol("="); _i++; any = true; }
        return any;
    }

    private ColumnSpec MyColumn() => MyColumn(Name("a column name"));

    private ColumnSpec MyColumn(string name)
    {
        ColumnSpec c;
        _collated = false;
        if (Try("SERIAL")) c = new ColumnSpec(name, MySqlText.UnsignedLong) { NotNull = true, Identity = new SequenceOptions(), Constraints = [new MyKeySpec([Itself()], true, false, "")] };
        else c = new ColumnSpec(name, MySqlType());
        while (true)
        {
            if (TryWords("NOT", "NULL")) c = c with { NotNull = true };
            else if (Try("NULL")) c = c with { SaysNull = true };
            else if (Try("DEFAULT")) c = c with { Default = MyDefault() };
            else if (TryWords("ON", "UPDATE"))
            {
                var first = _i;
                MyNow();
                c = c with { OnUpdate = Slice(first) };
            }
            else if (Try("AUTO_INCREMENT")) c = c with { Identity = new SequenceOptions(), NotNull = true };
            else if (Try("UNIQUE")) { Try("KEY"); c.Constraints.Add(new MyKeySpec([Itself()], true, false, "")); }
            else if (TryWords("PRIMARY", "KEY") || Try("KEY")) { c.Constraints.Add(new MyKeySpec([Itself()], true, true, "")); c = c with { NotNull = true }; }
            else if (Try("COMMENT")) c = c with { Comment = MyString() };
            else if (Is("COLLATE") || Is("CHARACTER") || Is("CHARSET")) { var (variant, _) = Collation(false); if (c.Type.IsString) c = c with { Type = c.Type with { Variant = variant } }; }
            else if (Try("COLUMN_FORMAT") || Try("STORAGE") || Try("ENGINE_ATTRIBUTE") || Try("SECONDARY_ENGINE_ATTRIBUTE")) { TrySymbol("="); _i++; }
            else if (Try("VISIBLE")) { }
            else if (Is("INVISIBLE")) throw Err.Unsupported("An invisible column", Current.Start);
            else if (Is("REFERENCES")) c.Constraints.Add(ParseReferences([name]));
            else if (Is("CONSTRAINT") || Is("CHECK"))
            {
                var check = Try("CONSTRAINT") && !Is("CHECK") ? Name("a constraint name") : null;
                Expect("CHECK");
                c.Constraints.Add(MyCheck(check));
            }
            else if (Is("GENERATED") || Is("AS"))
            {
                if (Try("GENERATED")) Expect("ALWAYS");
                Expect("AS");
                c = c with { Generated = InParentheses(), Stored = Try("STORED") };
                if (!c.Stored) Try("VIRTUAL");
            }
            else return c with { Collated = _collated };
        }

        IndexKey Itself() => new(new SourceExpr(new ColumnExpr([name]), name), "");
    }

    private string MyString()
    {
        TrySymbol("=");
        return Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a string");
    }

    // CURRENT_TIMESTAMP(3) and what else means that
    private Expr MyNow() => Is("CURRENT_TIMESTAMP") || Is("NOW") || Is("LOCALTIME") || Is("LOCALTIMESTAMP") ? ParsePrimary() : throw Unexpected("CURRENT_TIMESTAMP");

    private SourceExpr MyDefault() => Source(() => Current.Kind == TokenKind.String || IsSymbol("(") ? ParsePrimary() : IsSymbol("-") || IsSymbol("+") ? ParseUnary() : ParsePrimary());

    private TableOptions MyTableOptions()
    {
        var o = new TableOptions();
        while (true)
        {
            var normal = Try("DEFAULT");
            if (Try("AUTO_INCREMENT")) { TrySymbol("="); o = o with { AutoIncrement = Whole() }; }
            else if (Try("COMMENT")) o = o with { Comment = MyString() };
            else if (Is("CHARACTER") || Is("CHARSET") || Is("COLLATE")) o = o with { Collation = Collation(false).Item1 };
            else if (TryWords("DATA", "DIRECTORY") || TryWords("INDEX", "DIRECTORY")) { TrySymbol("="); _i++; }
            else if (Try("UNION")) { TrySymbol("="); NameList(); }
            else if (Current.Kind == TokenKind.Word && Current.Text is "ENGINE" or "ROW_FORMAT" or "KEY_BLOCK_SIZE" or "MAX_ROWS" or "MIN_ROWS" or "AVG_ROW_LENGTH" or "CHECKSUM" or "DELAY_KEY_WRITE" or "COMPRESSION" or "ENCRYPTION" or "CONNECTION"
                or "INSERT_METHOD" or "PACK_KEYS" or "PASSWORD" or "STATS_AUTO_RECALC" or "STATS_PERSISTENT" or "STATS_SAMPLE_PAGES" or "TABLESPACE" or "STORAGE" or "ENGINE_ATTRIBUTE" or "SECONDARY_ENGINE" or "SECONDARY_ENGINE_ATTRIBUTE" or "AUTOEXTEND_SIZE")
            {
                _i++;
                TrySymbol("=");
                _i++;
            }
            else if (normal) throw Unexpected("a table option");
            else if (!IsSymbol(",") || !IsOptionAt(1)) return o;
            else _i++;
        }
    }

    private bool IsOptionAt(int n) => IsAt(n, "ENGINE") || IsAt(n, "AUTO_INCREMENT") || IsAt(n, "DEFAULT") || IsAt(n, "CHARSET") || IsAt(n, "COMMENT") || IsAt(n, "COLLATE") || IsAt(n, "ROW_FORMAT");

    // They say where rows are kept, not what queries give
    private void MyPartitions()
    {
        if (!TryWords("PARTITION", "BY")) return;
        var depth = 0;
        while (Current.Kind != TokenKind.End && !IsSymbol(";") && !(depth == 0 && (Is("AS") || Is("SELECT"))))
        {
            if (IsSymbol("(")) depth++;
            else if (IsSymbol(")")) depth--;
            _i++;
        }
    }

    // ---- ALTER

    private Statement? MyAlter()
    {
        MyDefiner();
        if (Try("VIEW")) return MyView(true, false, true);
        if (Try("DATABASE") || Try("SCHEMA")) { if (!Is("DEFAULT") && !Is("CHARACTER") && !Is("CHARSET") && !Is("COLLATE")) Name(); MyDatabaseOptions(); return new NoStatement(); }
        if (Is("USER")) { MySkip(); return new NoStatement(); }
        if (Is("PROCEDURE") || Is("FUNCTION")) return MyAlterProgram();
        if (!Try("TABLE")) throw Unexpected("TABLE, VIEW or DATABASE");
        var table = QualifiedName("a table name");
        var actions = new List<AlterAction>();
        do MyAction(actions); while (TrySymbol(",") || Is("ORDER") || Is("ALGORITHM") || Is("LOCK"));
        MyPartitions();
        return new AlterTableStatement(table, actions);
    }

    private void MyAction(List<AlterAction> actions)
    {
        if (Current.Kind == TokenKind.End || IsSymbol(";") || MyLocking()) return;
        if (Try("ADD"))
        {
            if (Is("PARTITION")) { MySkip(); return; }
            if (IsConstraint()) { actions.Add(new AddConstraint(MyConstraint())); return; }
            Try("COLUMN");
            if (TrySymbol("("))
            {
                do actions.Add(IsConstraint() ? new AddConstraint(MyConstraint()) : new AddColumn(MyColumn(), false)); while (TrySymbol(","));
                ExpectSymbol(")");
                return;
            }
            var column = MyColumn();
            actions.Add(new AddColumn(column, false) { Place = MyPlace() });
            return;
        }
        if (Try("MODIFY"))
        {
            Try("COLUMN");
            var column = MyColumn();
            actions.Add(new ReplaceColumn(column.Name, column) { Place = MyPlace() });
            return;
        }
        if (Try("CHANGE"))
        {
            Try("COLUMN");
            var old = Name("a column name");
            var column = MyColumn();
            actions.Add(new ReplaceColumn(old, column) { Place = MyPlace() });
            return;
        }
        if (Try("DROP"))
        {
            if (TryWords("PRIMARY", "KEY")) actions.Add(new DropKey("PRIMARY", Name: "PRIMARY"));
            else if (TryWords("FOREIGN", "KEY")) actions.Add(new DropKey("FOREIGN", Name("a constraint name")));
            else if (Try("INDEX") || Try("KEY")) actions.Add(new DropKey("INDEX", Is("PRIMARY") ? _tokens[_i++].Text : Name("an index name")));
            else if (Try("CHECK")) actions.Add(new DropKey("CHECK", Name("a constraint name")));
            else if (Try("CONSTRAINT")) actions.Add(new DropKey("CONSTRAINT", Is("PRIMARY") ? _tokens[_i++].Text : Name("a constraint name")));
            else if (Is("PARTITION")) MySkip();
            else { Try("COLUMN"); actions.Add(new DropColumn(Name("a column name"), false, false)); if (!Try("RESTRICT")) Try("CASCADE"); }
            return;
        }
        if (Try("ALTER"))
        {
            if (Try("INDEX")) { Name("an index name"); if (!Try("VISIBLE")) Expect("INVISIBLE"); return; }
            if (Try("CHECK") || Try("CONSTRAINT"))
            {
                var check = Name("a constraint name");
                var on = !Try("NOT");
                Expect("ENFORCED");
                actions.Add(new EnableConstraints([check], on, on));
                return;
            }
            Try("COLUMN");
            var column = Name("a column name");
            if (TryWords("DROP", "DEFAULT")) { actions.Add(new AlterColumn(column, ColumnChange.DropDefault)); return; }
            Expect("SET");
            if (Try("VISIBLE")) return;
            Expect("DEFAULT");
            actions.Add(new AlterColumn(column, ColumnChange.SetDefault) { Default = MyDefault() });
            return;
        }
        if (Try("RENAME"))
        {
            if (Try("COLUMN")) { var from = Name(); Expect("TO"); actions.Add(new RenameColumn(from, Name())); return; }
            if (Try("INDEX") || Try("KEY")) { var from = Name(); Expect("TO"); actions.Add(new RenameConstraint(from, Name())); return; }
            if (!Try("TO")) { if (!Try("AS")) TrySymbol("="); }
            actions.Add(new RenameTable(QualifiedName("a table name")));
            return;
        }
        if (Try("CONVERT"))
        {
            Expect("TO");
            actions.Add(new ChangeOptions(new TableOptions { Collation = Collation(false).Item1 }, true));
            return;
        }
        if (TryWords("ORDER", "BY")) { Separated(() => { Name(); if (!Try("DESC")) Try("ASC"); return 0; }); return; }
        if (TryWords("DISABLE", "KEYS") || TryWords("ENABLE", "KEYS") || Try("FORCE") || TryWords("WITH", "VALIDATION") || TryWords("WITHOUT", "VALIDATION")) return;
        if (Is("PARTITION") || Is("REMOVE") || Is("TRUNCATE") || Is("COALESCE") || Is("REORGANIZE") || Is("ANALYZE") || Is("OPTIMIZE") || Is("REBUILD")) { MySkip(); return; }
        var start = _i;
        var options = MyTableOptions();
        if (_i == start) throw Unexpected("ADD, DROP, MODIFY, CHANGE, ALTER, RENAME or a table option");
        actions.Add(new ChangeOptions(options, false));
    }

    // Before all others for FIRST
    private string? MyPlace() => Try("FIRST") ? "" : Try("AFTER") ? Name("a column name") : null;

    // ---- DROP

    private Statement? MyDrop()
    {
        var temporary = Try("TEMPORARY");
        if (Try("TABLE") || Try("TABLES") || Try("VIEW"))
        {
            var kind = Previous.Text == "VIEW" ? "VIEW" : "TABLE";
            var exists = IfExists();
            var names = Separated(() => QualifiedName());
            if (!Try("RESTRICT")) Try("CASCADE");
            return new DropStatement(kind, names[0], exists, false) { Also = names[1..], OnlyTemporary = temporary };
        }
        if (Try("DATABASE") || Try("SCHEMA")) { var exists = IfExists(); return new DropStatement("SCHEMA", new ObjectName(null, Name("a database name")), exists, true); }
        if (Try("INDEX"))
        {
            var name = Is("PRIMARY") ? _tokens[_i++].Text : Name("an index name");
            Expect("ON");
            var table = QualifiedName("a table name");
            MyLocking();
            return new AlterTableStatement(table, [new DropKey("INDEX", name)]);
        }
        if (Is("USER") || Is("ROLE")) { MySkip(); return new NoStatement(); }
        if (IsProgram) { var kind = _tokens[_i++].Text; var exists = IfExists(); return new DropStatement(kind, QualifiedName(), exists, false); }
        throw Is("EVENT") || Is("SERVER") || Is("TABLESPACE") ? Err.Unsupported("DROP " + Current.Text, Current.Start) : Unexpected("TABLE, VIEW, INDEX or DATABASE");
    }
}
