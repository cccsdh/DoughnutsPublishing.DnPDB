namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Definitions as PostgreSQL, pg_dump and migrations write them.</summary>
internal sealed partial class Parser
{
    // Names of schemas do not begin with pg_, so that PUBLIC and pg_temp are clear
    private static HashSet<string> Extensions => Extensions_.All;
    private static class Extensions_
    {
        public static readonly HashSet<string> All = ["plpgsql", "uuid-ossp", "pgcrypto", "citext", "pg_trgm", "btree_gin", "btree_gist", "pg_stat_statements", "unaccent", "fuzzystrmatch", "intarray", "tablefunc"];
    }

    private Statement? PgDefinition()
    {
        var t = Current;
        switch (t.Text)
        {
            case "CREATE": _i++; _writes = true; return PgCreate(t.Start);
            case "ALTER": _i++; _writes = true; return PgAlter(t.Start);
            case "DROP": _i++; _writes = true; return PgDrop();
            case "TRUNCATE":
            {
                _i++;
                _writes = true;
                Try("TABLE");
                var tables = Separated(() => { Try("ONLY"); var n = QualifiedName("a table name"); PgStar(); return n; });
                var restart = Try("RESTART", "IDENTITY");
                if (!restart) Try("CONTINUE", "IDENTITY");
                return new TruncateStatement(tables[0], restart) { Also = tables[1..], Cascade = Cascade() };
            }
            case "REFRESH":
            {
                _i++;
                _writes = true;
                Expect("MATERIALIZED");
                Expect("VIEW");
                Try("CONCURRENTLY");
                return new RefreshStatement(QualifiedName("a view name"), PgData());
            }
            case "COPY": _i++; return PgCopy(t.Start);
            // There is one user, and nothing to tune
            case "GRANT" or "REVOKE" or "ANALYZE" or "ANALYSE" or "VACUUM" or "REINDEX" or "CLUSTER" or "CHECKPOINT" or "LOCK" or "REASSIGN" or "SECURITY" or "LOAD": return PgSkip();
            case "COMMENT" when IsAt(1, "ON"): return PgSkip();
            case "DISCARD": _i++; return new SetStatement("DISCARD", _tokens[_i++].Text);
            case "DO": _i++; return PgDo(t.Start);
            case "CALL": _i++; return PgCall();
            case "LISTEN" or "NOTIFY" or "UNLISTEN" or "PREPARE" or "EXECUTE" or "DEALLOCATE" or "DECLARE" or "FETCH" or "MOVE" or "CLOSE" or "IMPORT": throw Err.Unsupported(t.Text, t.Start);
        }
        return null;
    }

    // Passes over a statement that has no effect here
    private NoStatement PgSkip()
    {
        while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
        return new NoStatement();
    }

    private void PgStar() => TrySymbol("*");
    private bool PgData() { if (!Try("WITH")) return true; var data = !Try("NO"); Expect("DATA"); return data; }

    // Options in parentheses that change nothing: WITH (fillfactor=70)
    private void PgParentheses()
    {
        ExpectSymbol("(");
        for (var depth = 1; depth > 0; _i++)
        {
            if (Current.Kind == TokenKind.End) throw Unexpected("')'");
            if (IsSymbol("(")) depth++;
            else if (IsSymbol(")")) depth--;
        }
    }

    // ---- CREATE

    private Statement PgCreate(int position)
    {
        var replace = Try("OR", "REPLACE");
        if (Is("FUNCTION") || Is("PROCEDURE")) return PgCreateRoutine(position, replace);
        if (Is("TRIGGER") || Is("CONSTRAINT") && IsAt(1, "TRIGGER")) return PgCreateTrigger(position, replace);
        var own = PgTemporary();
        if (Is("VIEW") || Is("RECURSIVE")) return PgCreateView(position, replace, own);
        if (replace) throw Unexpected("VIEW, FUNCTION, PROCEDURE or TRIGGER");
        if (Try("MATERIALIZED", "VIEW"))
        {
            var exists = IfNotExists();
            var name = QualifiedName("a view name");
            var names = IsSymbol("(") ? NameList() : null;
            if (Try("USING")) Name();
            if (Try("WITH")) PgParentheses();
            if (Try("TABLESPACE")) Name();
            Expect("AS");
            var (query, sql) = PgQueryText(position, "A view");
            return new CreateTableStatement(name, [], [], exists) { As = query, AsColumns = names, WithData = PgData(), Materialized = sql };
        }
        if (Try("SCHEMA"))
        {
            var exists = IfNotExists();
            var name = Is("AUTHORIZATION") ? null : Name("a schema name");
            if (Try("AUTHORIZATION")) { var owner = Name(); name ??= owner; }
            return new CreateSchemaStatement(name!, exists);
        }
        if (Try("SEQUENCE"))
        {
            var exists = IfNotExists();
            var name = QualifiedName("a sequence name");
            var given = new HashSet<string>();
            var (options, owner) = PgSequence(given);
            return new CreateSequenceStatement(name, options, exists) { Owner = owner, OwnSession = own };
        }
        if (Is("UNIQUE") || Is("INDEX")) return PgCreateIndex();
        if (Try("TYPE"))
        {
            var name = QualifiedName("a type name");
            if (!Try("AS")) throw Err.Unsupported("A type of its own making", position);
            if (!Try("ENUM")) throw Err.Unsupported(Is("RANGE") ? "A range type" : "A composite type", position);
            ExpectSymbol("(");
            var labels = IsSymbol(")") ? [] : Separated(() => PgString("the name of a value"));
            ExpectSymbol(")");
            return new CreateEnumStatement(name, labels);
        }
        if (Try("DOMAIN")) return PgCreateDomain();
        if (Try("EXTENSION"))
        {
            IfNotExists();
            var name = Current.Kind == TokenKind.String ? PgString("a name") : Name();
            if (!Extensions.Contains(name)) throw Err.Unsupported($"The extension {name}", position);
            return PgSkip();
        }
        if (Try("TABLE")) return PgCreateTable(own);
        // Users and their like do not exist here
        if (Is("ROLE") || Is("USER") || Is("GROUP") || Is("TABLESPACE") || Is("DATABASE") || Is("STATISTICS") || Is("COLLATION")) return PgSkip();
        if (Current.Kind == TokenKind.Word) throw Err.Unsupported("CREATE " + Current.Text, position);
        throw Unexpected("TABLE, VIEW, INDEX, SEQUENCE, SCHEMA, TYPE, FUNCTION or TRIGGER");
    }

    private bool PgTemporary()
    {
        if (Try("GLOBAL") || Try("LOCAL")) { }
        if (Try("TEMPORARY") || Try("TEMP")) return true;
        Try("UNLOGGED");
        return false;
    }

    private string PgString(string what) => Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected(what);

    private (Query, string) PgQueryText(int position, string what)
    {
        var first = _i;
        var count = _parameters.Count;
        var query = ParseQueryExpression();
        if (_parameters.Count > count) throw Err.Make("42P02", $"{what} cannot have parameters.", position);
        return (query, Slice(first));
    }

    private CreateViewStatement PgCreateView(int position, bool replace, bool own)
    {
        if (own) throw Err.Unsupported("A temporary view", position);
        if (!Try("VIEW")) throw Err.Unsupported("CREATE RECURSIVE VIEW", position);
        var view = QualifiedName("a view name");
        var names = IsSymbol("(") ? NameList() : null;
        if (Try("WITH")) PgParentheses();
        Expect("AS");
        var (query, sql) = PgQueryText(position, "A view");
        if (Is("WITH")) throw Err.Unsupported("WITH CHECK OPTION", Current.Start);
        return new CreateViewStatement(view, names, query, sql, replace);
    }

    private CreateIndexStatement PgCreateIndex()
    {
        var unique = Try("UNIQUE");
        Expect("INDEX");
        Try("CONCURRENTLY");
        var exists = IfNotExists();
        var name = Is("ON") ? "" : Name("an index name");
        Expect("ON");
        Try("ONLY");
        var table = QualifiedName("a table name");
        var method = Try("USING") ? Name().ToLowerInvariant() : "btree";
        if (method is not ("btree" or "hash" or "gin" or "gist" or "brin" or "spgist")) throw Err.Make("42704", $"There is no access method {method}.", Previous.Start);
        ExpectSymbol("(");
        var keys = Separated(PgIndexKey);
        ExpectSymbol(")");
        var include = Try("INCLUDE") ? NameList() : null;
        var distinct = NullsDistinct();
        if (Try("WITH")) PgParentheses();
        if (Try("TABLESPACE")) Name();
        var filter = Try("WHERE") ? Source(ParseExpr) : null;
        return new CreateIndexStatement(name, table, [], unique, exists) { Keys = keys, Include = include, Filter = filter, Method = method, ExcludeNulls = distinct };
    }

    // A column, a call, or anything in parentheses, with how it is sorted
    private IndexKey PgIndexKey()
    {
        SourceExpr e;
        if (TrySymbol("(")) { e = Source(ParseExpr); ExpectSymbol(")"); }
        else e = Source(PgPrimary);
        var options = new List<string>();
        if (Try("COLLATE")) options.Add("COLLATE " + PostgreSqlText.Quoted(QualifiedName().Name));
        if (IsName && !Is("ASC") && !Is("DESC") && !Is("NULLS")) options.Add(QualifiedName().Name);
        if (IsSymbol("(")) PgParentheses();
        var down = Try("DESC");
        if (down) options.Add("DESC");
        else Try("ASC");
        if (Try("NULLS"))
        {
            var first = Try("FIRST");
            if (!first) Expect("LAST");
            if (first != down) options.Add(first ? "NULLS FIRST" : "NULLS LAST");
        }
        return new IndexKey(e, string.Join(' ', options));
    }

    private CreateDomainStatement PgCreateDomain()
    {
        var name = QualifiedName("a domain name");
        Try("AS");
        var type = PostgresType();
        var notNull = false;
        SourceExpr? normal = null;
        var checks = new List<(string?, SourceExpr)>();
        while (true)
        {
            if (Try("DEFAULT")) { normal = Source(PgOther); continue; }
            if (Try("COLLATE")) { QualifiedName(); continue; }
            var constraint = Try("CONSTRAINT") ? Name("a constraint name") : null;
            if (Try("NOT", "NULL")) notNull = true;
            else if (Try("CHECK")) checks.Add((constraint, InParentheses()));
            else if (constraint == null && !Try("NULL")) return new CreateDomainStatement(name, type, notNull, normal, checks);
            else if (constraint != null) throw Unexpected("CHECK or NOT NULL");
        }
    }

    // ---- CREATE TABLE

    private CreateTableStatement PgCreateTable(bool own)
    {
        var exists = IfNotExists();
        var name = QualifiedName("a table name");
        if (name.Schema == "pg_temp") (own, name) = (true, new ObjectName(null, name.Name));
        if (Is("PARTITION") || Is("OF")) throw Err.Unsupported(Is("OF") ? "A table of a type" : "A partition", Current.Start);
        var columns = new List<ColumnSpec>();
        var constraints = new List<ConstraintSpec>();
        List<string>? names = null;
        var made = Is("AS") || Is("USING") || Is("WITH") || Is("ON") || IsSymbol("(") && Peek(2) is { Kind: TokenKind.Symbol, Text: "," or ")" } && !IsSymbolAt(1, ")");
        if (made) names = IsSymbol("(") ? NameList() : null;
        else
        {
            ExpectSymbol("(");
            if (!IsSymbol(")"))
                do
                {
                    if (Try("LIKE")) columns.Add(PgLike());
                    else if (StartsConstraint || Is("EXCLUDE")) constraints.Add(ParseTableConstraint());
                    else columns.Add(PgColumn());
                } while (TrySymbol(","));
            ExpectSymbol(")");
        }
        var end = "PRESERVE";
        while (true)
        {
            if (Is("INHERITS")) throw Err.Unsupported("Inheritance", Current.Start);
            if (Is("PARTITION")) throw Err.Unsupported("A partitioned table", Current.Start);
            if (Try("USING")) Name();
            else if (Is("WITH") && IsSymbolAt(1, "(")) { _i++; PgParentheses(); }
            else if (Try("WITHOUT")) Expect("OIDS");
            else if (Try("TABLESPACE")) Name();
            else if (Try("ON"))
            {
                Expect("COMMIT");
                if (!own) throw Err.Make("42P16", "ON COMMIT can only be used on temporary tables.", Previous.Start);
                end = Try("DROP") ? "DROP" : Try("DELETE", "ROWS") ? "DELETE" : Try("PRESERVE", "ROWS") ? "PRESERVE" : throw Unexpected("PRESERVE ROWS, DELETE ROWS or DROP");
            }
            else break;
        }
        if (!made) return new CreateTableStatement(name, columns, constraints, exists) { OwnSession = own, OnCommit = end };
        Expect("AS");
        var query = ParseQueryExpression();
        return new CreateTableStatement(name, columns, constraints, exists) { As = query, AsColumns = names, WithData = PgData(), OwnSession = own, OnCommit = end };
    }

    private ColumnSpec PgLike()
    {
        var table = QualifiedName("a table name");
        var including = new HashSet<string>();
        string[] all = ["DEFAULTS", "CONSTRAINTS", "INDEXES", "IDENTITY", "GENERATED"];
        while (Is("INCLUDING") || Is("EXCLUDING"))
        {
            var with = Try("INCLUDING");
            if (!with) _i++;
            var what = _tokens[_i++].Text;
            foreach (var w in what == "ALL" ? all : [what]) if (with) including.Add(w); else including.Remove(w);
        }
        return new ColumnSpec("", SqlType.Null) { Like = table, Including = including };
    }

    private ColumnSpec PgColumn()
    {
        var name = Name("a column name");
        ColumnSpec column;
        if (Current.Kind == TokenKind.Word && Current.Text is "SERIAL" or "SERIAL4" or "BIGSERIAL" or "SERIAL8" or "SMALLSERIAL" or "SERIAL2")
            column = new ColumnSpec(name, _tokens[_i++].Text switch { "SERIAL" or "SERIAL4" => SqlType.Integer, "SMALLSERIAL" or "SERIAL2" => SqlType.SmallInt, _ => SqlType.BigInt }) { Serial = true, NotNull = true };
        else column = new ColumnSpec(name, PostgresType());
        while (true)
        {
            var constraint = Try("CONSTRAINT") ? Name("a constraint name") : null;
            ConstraintSpec c;
            if (Try("NOT", "NULL")) { column = column with { NotNull = true }; if (Try("NO")) Expect("INHERIT"); continue; }
            if (Try("NULL")) continue;
            if (Try("DEFAULT")) { column = column with { Default = Source(PgOther) }; continue; }
            if (Try("GENERATED"))
            {
                var always = Try("ALWAYS");
                if (!always) { Expect("BY"); Expect("DEFAULT"); }
                Expect("AS");
                if (Try("IDENTITY")) column = column with { Identity = PgIdentity(), IdentityAlways = always, NotNull = true };
                else
                {
                    column = column with { Generated = InParentheses() };
                    // Virtual ones are stored here too, which only shows in the space they take
                    if (!Try("STORED")) Try("VIRTUAL");
                }
                continue;
            }
            if (Try("COLLATE")) { QualifiedName(); continue; }
            if (Try("STORAGE") || Try("COMPRESSION")) { _i++; continue; }
            if (Try("PRIMARY")) { Expect("KEY"); c = new KeySpec(true, [name], true); PgKeyTail(); }
            else if (Try("UNIQUE")) { c = new KeySpec(false, [name], NullsDistinct()); PgKeyTail(); }
            else if (Try("CHECK")) { c = new CheckSpec(InParentheses()); if (Try("NO")) Expect("INHERIT"); }
            else if (Is("REFERENCES")) c = ParseReferences([name]);
            else if (constraint != null) throw Unexpected("a constraint");
            else return column;
            (c.Name, c.Column) = (constraint, name);
            PgTiming(c);
            column.Constraints.Add(c);
        }
    }

    private KeySpec PgKey()
    {
        var primary = Try("PRIMARY");
        if (primary) Expect("KEY");
        else Expect("UNIQUE");
        var distinct = primary || NullsDistinct();
        if (Try("USING", "INDEX")) return new KeySpec(primary, [], distinct) { Index = Name("an index name") };
        var columns = NameList();
        var include = Try("INCLUDE") ? NameList() : null;
        PgKeyTail();
        return new KeySpec(primary, columns, distinct) { Include = include };
    }

    private void PgKeyTail()
    {
        if (Try("WITH")) PgParentheses();
        if (Try("USING", "INDEX")) { Expect("TABLESPACE"); Name(); }
    }

    private void PgTiming(ConstraintSpec c)
    {
        while (true)
        {
            if (Try("NOT", "DEFERRABLE")) c.Deferrable = false;
            else if (Try("DEFERRABLE")) c.Deferrable = true;
            else if (Try("INITIALLY", "IMMEDIATE")) c.Deferred = false;
            else if (Try("INITIALLY", "DEFERRED")) c.Deferrable = c.Deferred = true;
            else if (Try("ENFORCED")) { }
            else if (Is("NOT") && IsAt(1, "ENFORCED")) throw Err.Unsupported("A constraint that is not enforced", Current.Start);
            else return;
        }
    }

    private SequenceOptions PgIdentity()
    {
        if (!TrySymbol("(")) return new SequenceOptions();
        var (o, _) = PgSequence([]);
        ExpectSymbol(")");
        return o;
    }

    // The options of a sequence, and the column that owns it
    private (SequenceOptions, (ObjectName, string)?) PgSequence(HashSet<string> given)
    {
        var o = new SequenceOptions();
        (ObjectName, string)? owner = null;
        while (true)
        {
            var position = Current.Start;
            if (Try("SEQUENCE")) { Expect("NAME"); o = o with { Sequence = QualifiedName().Name }; }
            else if (Try("LOGGED") || Try("UNLOGGED")) { }
            else if (Try("AS")) { o = o with { Type = PostgresType() }; given.Add("AS"); }
            else if (Try("START")) { Try("WITH"); o = o with { Start = Whole() }; given.Add("START"); }
            else if (Try("INCREMENT"))
            {
                Try("BY");
                o = o with { Increment = Whole() };
                if (o.Increment == 0) throw Err.Make("22023", "The increment cannot be 0.", position);
                given.Add("INCREMENT");
            }
            else if (Try("MINVALUE")) { o = o with { Min = Whole() }; given.Add("MIN"); }
            else if (Try("MAXVALUE")) { o = o with { Max = Whole() }; given.Add("MAX"); }
            else if (Try("CYCLE")) { o = o with { Cycle = true }; given.Add("CYCLE"); }
            else if (Try("CACHE")) Whole();
            else if (Try("NO"))
            {
                if (Try("MINVALUE")) given.Add("MIN");
                else if (Try("MAXVALUE")) given.Add("MAX");
                else { Expect("CYCLE"); given.Add("CYCLE"); }
            }
            else if (Try("RESTART")) { var with = Try("WITH"); o = o with { Restart = true, RestartWith = with || Current.Kind == TokenKind.Number || IsSymbol("-") ? Whole() : null }; given.Add("RESTART"); }
            else if (Try("OWNED"))
            {
                Expect("BY");
                given.Add("OWNER");
                if (Try("NONE")) continue;
                var parts = new List<string> { Name() };
                while (TrySymbol(".")) parts.Add(Name());
                if (parts.Count < 2) throw Err.Syntax("OWNED BY takes a column, such as table.column.", position);
                owner = (new ObjectName(parts.Count > 2 ? parts[^3] : null, parts[^2]), parts[^1]);
            }
            else return (o, owner);
        }
    }

    // ---- ALTER

    private Statement PgAlter(int position)
    {
        if (Try("SEQUENCE"))
        {
            var missing = IfExists();
            var sequence = QualifiedName("a sequence name");
            if (PgCommon("SEQUENCE", sequence, missing) is { } common) return common;
            var given = new HashSet<string>();
            var (options, owner) = PgSequence(given);
            return new AlterSequenceStatement(sequence, options, given) { IfExists = missing, Owner = owner };
        }
        if (Try("INDEX"))
        {
            var missing = IfExists();
            var index = QualifiedName("an index name");
            if (Try("ON")) index = index with { Schema = QualifiedName("a table name").Schema ?? index.Schema };
            return PgCommon("INDEX", index, missing) ?? PgSkip();
        }
        if (Try("TYPE"))
        {
            var type = QualifiedName("a type name");
            if (Try("ADD", "VALUE"))
            {
                var exists = IfNotExists();
                var label = PgString("the name of a value");
                var before = Try("BEFORE");
                return new AlterEnumStatement(type, label, null, before || Try("AFTER") ? PgString("the name of a value") : null, before, exists);
            }
            if (Try("RENAME", "VALUE")) { var from = PgString("the name of a value"); Expect("TO"); return new AlterEnumStatement(type, from, PgString("the name of a value"), null, false, false); }
            return PgCommon("TYPE", type, false) ?? throw Err.Unsupported("This change of a type", position);
        }
        if (Try("DOMAIN")) return PgAlterDomain(position);
        if (Try("SCHEMA"))
        {
            var schema = Name("a schema name");
            if (Try("OWNER")) return PgSkip();
            Expect("RENAME");
            Expect("TO");
            return new RenameStatement("SCHEMA", new ObjectName(null, schema), Name());
        }
        if (Is("FUNCTION") || Is("PROCEDURE") || Is("ROUTINE"))
        {
            var kind = _tokens[_i++].Text;
            var name = QualifiedName("a function name");
            var types = IsSymbol("(") ? PgArgumentTypes() : null;
            if (Try("RENAME")) { Expect("TO"); return new RenameStatement(kind, name, Name()) { Types = types }; }
            if (Try("SET", "SCHEMA")) return new MoveStatement(kind, name, Name("a schema name")) { Types = types };
            if (Is("OWNER") || Is("DEPENDS") || Is("NO")) return PgSkip();
            if (!(Is("IMMUTABLE") || Is("STABLE") || Is("VOLATILE") || Is("STRICT") || Is("CALLED") || Is("RETURNS") || Is("LEAKPROOF") || Is("NOT") || Is("SECURITY") || Is("EXTERNAL") || Is("PARALLEL") || Is("COST") || Is("ROWS") || Is("SET") || Is("RESET"))) throw Unexpected("a change of the function");
            var from = _i;
            while (Current.Kind != TokenKind.End && !IsSymbol(";")) _i++;
            return new AlterRoutineStatement(kind, name, types, Slice(from));
        }
        if (Try("TRIGGER"))
        {
            var name = Name("a trigger name");
            Expect("ON");
            var on = QualifiedName("a table name");
            Expect("RENAME");
            Expect("TO");
            return new RenameStatement("TRIGGER", new ObjectName(on.Schema, on.Name + "\0" + name), Name());
        }
        var materialized = Try("MATERIALIZED");
        if (materialized && !Is("VIEW")) throw Unexpected("VIEW");
        if (Try("VIEW"))
        {
            var missing = IfExists();
            var view = QualifiedName("a view name");
            if (PgCommon(materialized ? "TABLE" : "VIEW", view, missing) is { } common) return common;
            if (Is("ALTER") || Is("RENAME")) throw Err.Unsupported("This change of a view", position);
            return PgSkip();
        }
        // Users, rights and settings of the server
        if (!Is("TABLE")) return Is("ROLE") || Is("USER") || Is("GROUP") || Is("DATABASE") || Is("DEFAULT") || Is("SYSTEM") || Is("EXTENSION") || Is("TABLESPACE") || Is("LARGE") || Is("LANGUAGE") ? PgSkip() : throw Err.Unsupported("ALTER " + Current.Text, position);
        _i++;
        var absent = IfExists();
        Try("ONLY");
        var table = QualifiedName("a table name");
        PgStar();
        if (PgCommon("TABLE", table, absent) is { } whole) return whole;
        var actions = Separated(PgAlterAction).OfType<AlterAction>().ToList();
        return new AlterTableStatement(table, actions) { IfExists = absent };
    }

    // What can be done to anything: another name, another schema, another owner
    private Statement? PgCommon(string kind, ObjectName name, bool missing)
    {
        if (Is("RENAME") && IsAt(1, "TO")) { _i += 2; return new RenameStatement(kind, name, Name()) { IfExists = missing }; }
        if (Is("SET") && IsAt(1, "SCHEMA")) { _i += 2; return new MoveStatement(kind, name, Name()) { IfExists = missing }; }
        if (Is("OWNER") && IsAt(1, "TO")) { _i += 3; return new NoStatement(); }
        return null;
    }

    private Statement PgAlterDomain(int position)
    {
        var name = QualifiedName("a domain name");
        if (PgCommon("DOMAIN", name, false) is { } common) return common;
        if (Try("SET"))
        {
            if (Try("DEFAULT")) return new AlterDomainStatement(name, "SET DEFAULT", null, Source(PgOther), false);
            Expect("NOT");
            Expect("NULL");
            return new AlterDomainStatement(name, "SET NOT NULL", null, null, false);
        }
        if (Try("DROP"))
        {
            if (Try("DEFAULT")) return new AlterDomainStatement(name, "DROP DEFAULT", null, null, false);
            if (Try("NOT", "NULL")) return new AlterDomainStatement(name, "DROP NOT NULL", null, null, false);
            Expect("CONSTRAINT");
            var missing = IfExists();
            var constraint = Name("a constraint name");
            Cascade();
            return new AlterDomainStatement(name, "DROP", constraint, null, missing);
        }
        if (!Try("ADD")) throw Err.Unsupported("This change of a domain", position);
        var added = Try("CONSTRAINT") ? Name("a constraint name") : null;
        Expect("CHECK");
        var check = InParentheses();
        if (Try("NOT")) Expect("VALID");
        return new AlterDomainStatement(name, "ADD", added, check, false);
    }

    private AlterAction? PgAlterAction()
    {
        var position = Current.Start;
        if (Try("ADD"))
        {
            if (StartsConstraint || Is("EXCLUDE"))
            {
                var c = ParseTableConstraint();
                var valid = !Try("NOT");
                if (!valid) Expect("VALID");
                return new AddConstraint(c) { NoCheck = !valid };
            }
            Try("COLUMN");
            var exists = IfNotExists();
            return new AddColumn(PgColumn(), exists);
        }
        if (Try("DROP"))
        {
            if (Try("CONSTRAINT")) { var none = IfExists(); return new DropConstraint(Name("a constraint name"), none, Cascade()); }
            Try("COLUMN");
            var missing = IfExists();
            return new DropColumn(Name("a column name"), missing, Cascade());
        }
        if (Try("RENAME"))
        {
            if (Try("CONSTRAINT")) { var old = Name("a constraint name"); Expect("TO"); return new RenameConstraint(old, Name()); }
            Try("COLUMN");
            var from = Name("a column name");
            Expect("TO");
            return new RenameColumn(from, Name());
        }
        if (Try("VALIDATE")) { Expect("CONSTRAINT"); return new EnableConstraints([Name("a constraint name")], true, true); }
        if (Is("ENABLE") || Is("DISABLE"))
        {
            var on = Try("ENABLE");
            if (!on) _i++;
            if (on && !Try("REPLICA")) Try("ALWAYS");
            if (!Try("TRIGGER")) throw Err.Unsupported(Is("ROW") ? "Row-level security" : "Switching this on or off", position);
            return new EnableTrigger(Try("ALL") || Try("USER") ? null : Name("a trigger name"), on);
        }
        if (Is("INHERIT") || Is("NO") || Is("ATTACH") || Is("DETACH") || Is("FORCE") || Is("OF")) throw Err.Unsupported("ALTER TABLE ... " + Current.Text, position);
        if (Is("SET") || Is("RESET") || Is("CLUSTER") || Is("REPLICA") || Is("OWNER"))
        {
            // Storage and the like, up to the next action
            for (; Current.Kind != TokenKind.End && !IsSymbol(";") && !IsSymbol(","); _i++) if (IsSymbol("(")) { PgParentheses(); _i--; }
            return null;
        }
        Expect("ALTER");
        if (Try("CONSTRAINT"))
        {
            var c = new KeySpec(false, [], true);
            var name = Name("a constraint name");
            PgTiming(c);
            return new DeferConstraint(name, c.Deferrable, c.Deferred);
        }
        Try("COLUMN");
        var column = Name("a column name");
        if (Is("TYPE") || Is("SET") && IsAt(1, "DATA"))
        {
            if (Try("SET")) Expect("DATA");
            Expect("TYPE");
            var type = PostgresType();
            if (Try("COLLATE")) QualifiedName();
            return new AlterColumn(column, ColumnChange.Type) { Type = type, Using = Try("USING") ? Source(ParseExpr) : null };
        }
        if (Try("DROP"))
        {
            if (Try("DEFAULT")) return new AlterColumn(column, ColumnChange.DropDefault);
            if (Try("NOT", "NULL")) return new AlterColumn(column, ColumnChange.DropNotNull);
            var identity = Try("IDENTITY");
            if (!identity) Expect("EXPRESSION");
            return new AlterColumn(column, identity ? ColumnChange.DropIdentity : ColumnChange.DropExpression) { IfExists = IfExists() };
        }
        if (Try("ADD"))
        {
            Expect("GENERATED");
            var always = Try("ALWAYS");
            if (!always) { Expect("BY"); Expect("DEFAULT"); }
            Expect("AS");
            Expect("IDENTITY");
            return new AlterColumn(column, ColumnChange.AddIdentity) { Identity = PgIdentity(), Always = always };
        }
        if (Is("RESTART")) return new AlterColumn(column, ColumnChange.RestartIdentity) { Identity = PgSequence([]).Item1 };
        if (Is("SET") && Peek() is { Kind: TokenKind.Word, Text: "GENERATED" or "START" or "INCREMENT" or "MINVALUE" or "MAXVALUE" or "NO" or "CYCLE" or "CACHE" or "RESTART" }) return PgSetIdentity(column);
        if (Is("RESET")) { _i++; PgParentheses(); return null; }
        Expect("SET");
        if (Try("DEFAULT")) return new AlterColumn(column, ColumnChange.SetDefault) { Default = Source(PgOther) };
        if (Try("NOT", "NULL")) return new AlterColumn(column, ColumnChange.SetNotNull);
        if (Is("EXPRESSION")) throw Err.Unsupported("SET EXPRESSION", position);
        // STATISTICS, STORAGE, COMPRESSION and options
        if (IsSymbol("(")) PgParentheses();
        else { _i++; TrySymbol("-"); _i++; }
        return null;
    }

    private AlterColumn PgSetIdentity(string column)
    {
        var given = new HashSet<string>();
        var options = new SequenceOptions();
        var always = false;
        while (Is("SET") || Is("RESTART"))
        {
            if (Try("SET") && Try("GENERATED"))
            {
                always = Try("ALWAYS");
                if (!always) { Expect("BY"); Expect("DEFAULT"); }
                given.Add("ALWAYS");
                continue;
            }
            var before = given.ToHashSet();
            var (o, _) = PgSequence(given);
            if (given.Count == before.Count) throw Unexpected("an option of a sequence");
            options = options with
            {
                Start = o.Start ?? options.Start, Min = o.Min ?? options.Min, Max = o.Max ?? options.Max, Increment = given.Contains("INCREMENT") && !before.Contains("INCREMENT") ? o.Increment : options.Increment,
                Cycle = o.Cycle || options.Cycle, Restart = o.Restart || options.Restart, RestartWith = o.RestartWith ?? options.RestartWith
            };
        }
        return new AlterColumn(column, ColumnChange.SetIdentity) { Identity = options, Always = always, Given = given };
    }

    // ---- DROP

    private Statement PgDrop()
    {
        var position = Current.Start;
        var kind = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("TABLE, VIEW, INDEX, SEQUENCE or SCHEMA");
        if (kind == "MATERIALIZED") { Expect("VIEW"); kind = "MATERIALIZED VIEW"; }
        if (kind is "ROLE" or "USER" or "GROUP" or "TABLESPACE" or "DATABASE" or "OWNED" or "STATISTICS" or "COLLATION" or "EXTENSION") return PgSkip();
        if (kind is not ("TABLE" or "VIEW" or "MATERIALIZED VIEW" or "INDEX" or "SEQUENCE" or "SCHEMA" or "TYPE" or "DOMAIN" or "FUNCTION" or "PROCEDURE" or "ROUTINE" or "TRIGGER" or "AGGREGATE")) throw Err.Unsupported("DROP " + kind, position);
        if (kind == "INDEX") Try("CONCURRENTLY");
        var exists = IfExists();
        if (kind == "TRIGGER")
        {
            var trigger = Name("a trigger name");
            Expect("ON");
            return new DropStatement(kind, new ObjectName(null, trigger), exists, false) { On = QualifiedName("a table name") } is var drop ? drop with { Cascade = Cascade() } : drop;
        }
        if (kind is "FUNCTION" or "PROCEDURE" or "ROUTINE" or "AGGREGATE")
        {
            var routines = Separated(() => (Name: QualifiedName(), Types: IsSymbol("(") ? PgArgumentTypes() : null));
            var all = Cascade();
            var drops = routines.ConvertAll<Statement>(r => new DropStatement(kind, r.Name, exists, all) { Types = r.Types });
            return drops.Count == 1 ? drops[0] : new SeveralStatement(drops);
        }
        var names = Separated(() => QualifiedName());
        // EF Core's provider for DnPDB names the table, too
        if (kind == "INDEX" && Try("ON")) names[0] = names[0] with { Schema = QualifiedName("a table name").Schema ?? names[0].Schema };
        return new DropStatement(kind, names[0], exists, Cascade()) { Also = names[1..] };
    }

    // The types of (a integer, OUT b text, integer), without those that only go out
    private List<SqlType> PgArgumentTypes()
    {
        var types = new List<SqlType>();
        ExpectSymbol("(");
        while (!IsSymbol(")"))
        {
            var output = Try("OUT");
            if (!output && !Try("INOUT") && !Try("VARIADIC")) Try("IN");
            // A name can stand before the type
            if (!IsSymbolAt(1, ",") && !IsSymbolAt(1, ")") && !IsSymbolAt(1, "(") && !IsSymbolAt(1, "[") && !IsSymbolAt(1, ".") && !(Is("DOUBLE") || Is("CHARACTER") || Is("TIMESTAMP") || Is("TIME") || Is("NATIONAL") || Is("INTERVAL"))) _i++;
            var type = PostgresType();
            if (!output) types.Add(type);
            if (!TrySymbol(",")) break;
        }
        ExpectSymbol(")");
        return types;
    }

    // ---- COPY

    private Statement PgCopy(int position)
    {
        if (IsSymbol("(")) throw Err.Unsupported("COPY of a query", position);
        var table = QualifiedName("a table name");
        var columns = IsSymbol("(") ? NameList() : null;
        if (!Try("FROM")) throw Err.Unsupported("COPY ... TO", position);
        if (!Try("STDIN")) throw Err.Unsupported("COPY from a file", position);
        _writes = true;
        var (delimiter, nothing, csv, header) = ((char?)null, (string?)null, false, false);
        Try("WITH");
        var inside = TrySymbol("(");
        while (Current.Kind == TokenKind.Word)
        {
            var option = _tokens[_i++].Text;
            TrySymbol("=");
            switch (option)
            {
                case "FORMAT": csv = Try("CSV") ? true : Try("TEXT") ? false : throw Err.Unsupported("This format of COPY", position); break;
                case "CSV": csv = true; break;
                case "HEADER": header = !Try("FALSE") && !Try("OFF"); if (header && !Try("TRUE")) Try("ON"); break;
                case "DELIMITER" or "DELIMITERS": Try("AS"); delimiter = PgString("a character")[0]; break;
                case "NULL": Try("AS"); nothing = PgString("a text"); break;
                case "ENCODING": PgString("an encoding"); break;
                default: throw Err.Unsupported($"The option {option} of COPY", position);
            }
            TrySymbol(",");
        }
        if (inside) ExpectSymbol(")");
        // The lexer has put the lines behind the semicolon into one token
        var data = IsSymbol(";") && Peek().Kind == TokenKind.String && Peek().Start == Current.End ? Peek().Text : throw Err.Unsupported("COPY without its data behind it", position);
        _i += 2;
        var rows = csv ? CsvRows(data, delimiter ?? ',', nothing ?? "") : TextRows(data, delimiter ?? '\t', nothing ?? "\\N");
        if (header && rows.Count > 0) rows.RemoveAt(0);
        if (rows.Count == 0) return new NoStatement();
        var width = columns?.Count ?? rows[0].Count;
        if (rows.Find(r => r.Count != width) is { } odd) throw Err.Make("22P04", $"A line of COPY has {odd.Count} values instead of {width}.", position);
        return new InsertStatement(table, columns, new Query(new ValuesBody(rows)), true) { Pos = position };
    }

    private static LiteralExpr CopyValue(string? s) => s == null ? new LiteralExpr(SqlValue.Null, SqlType.Null) : new LiteralExpr(SqlValue.Str(s), SqlType.Unknown);

    private static List<List<Expr>> TextRows(string data, char delimiter, string nothing)
    {
        var rows = new List<List<Expr>>();
        foreach (var line in data.Split('\n'))
        {
            var (text, row, from) = (line.TrimEnd('\r'), new List<Expr>(), 0);
            for (var i = 0; ; i++)
            {
                if (i < text.Length && text[i] != delimiter) { if (text[i] == '\\') i++; continue; }
                i = Math.Min(i, text.Length);
                var part = text[from..i];
                row.Add(CopyValue(part == nothing ? null : Plain(part)));
                from = i + 1;
                if (i == text.Length) break;
            }
            rows.Add(row);
        }
        // Behind the last line is nothing
        rows.RemoveAt(rows.Count - 1);
        return rows;

        static string Plain(string s)
        {
            if (!s.Contains('\\')) return s;
            var b = new System.Text.StringBuilder();
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 == s.Length) { b.Append(s[i]); continue; }
                var c = s[++i];
                if (c is >= '0' and <= '7' or 'x' && i + 1 < s.Length)
                {
                    var (start, count, digits) = c == 'x' ? (i + 1, 2, 16) : (i, 3, 8);
                    var end = start;
                    while (end < s.Length && end - start < count && (digits == 16 ? char.IsAsciiHexDigit(s[end]) : s[end] is >= '0' and <= '7')) end++;
                    if (end > start) { b.Append((char)System.Convert.ToInt32(s[start..end], digits)); i = end - 1; continue; }
                }
                b.Append(c switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', _ => c });
            }
            return b.ToString();
        }
    }

    private static List<List<Expr>> CsvRows(string data, char delimiter, string nothing)
    {
        var (rows, row, b, quoted) = (new List<List<Expr>>(), new List<Expr>(), new System.Text.StringBuilder(), false);
        for (var i = 0; i < data.Length; i++)
        {
            var c = data[i];
            if (c == '"')
            {
                quoted = true;
                for (i++; i < data.Length; i++)
                    if (data[i] != '"') b.Append(data[i]);
                    else if (i + 1 < data.Length && data[i + 1] == '"') b.Append(data[i++]);
                    else break;
            }
            else if (c == delimiter) Value();
            else if (c == '\n') { Value(); rows.Add(row); row = []; }
            else if (c != '\r' || i + 1 == data.Length || data[i + 1] != '\n') b.Append(c);
        }
        if (b.Length > 0 || quoted || row.Count > 0) { Value(); rows.Add(row); }
        return rows;

        void Value()
        {
            var s = b.ToString();
            row.Add(CopyValue(!quoted && s == nothing ? null : s));
            (quoted, _) = (false, b.Clear());
        }
    }
}
