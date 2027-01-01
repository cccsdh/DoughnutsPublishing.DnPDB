namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The definitions of Firebird.</summary>
internal sealed partial class Parser
{
    /// <summary>The character set that the last type named.</summary>
    private string? _charset;

    private Statement? FirebirdDefinition()
    {
        var first = _i;
        switch (Current.Text)
        {
            case "CREATE" or "RECREATE":
            {
                var mode = _tokens[_i++].Text == "RECREATE" ? FbMode.Recreate : Try("OR") ? FbMode.CreateOrAlter : FbMode.Create;
                if (mode == FbMode.CreateOrAlter) Expect("ALTER");
                return Current.Kind == TokenKind.Word && Current.Text is "PROCEDURE" or "FUNCTION" or "TRIGGER" or "PACKAGE" ? FbCreate(mode, first) : Created(mode);
            }
            case "ALTER" when Peek() is { Kind: TokenKind.Word, Text: "PROCEDURE" or "FUNCTION" or "PACKAGE" }: _i++; return FbCreate(FbMode.Alter, first);
            case "ALTER" when IsAt(1, "TRIGGER"): _i++; _writes = true; return FbAlterTrigger();
            case "ALTER": _i++; return Altered();
            case "DROP": _i++; return Dropped();
            case "COMMENT": _i++; Expect("ON"); return Commented();
        }
        return null;
    }

    private Statement Created(FbMode mode)
    {
        _writes = true;
        switch (Current.Kind == TokenKind.Word ? Current.Text : "")
        {
            case "TABLE" when mode != FbMode.CreateOrAlter: _i++; return Again("TABLE", FirebirdTable(false));
            case "GLOBAL" when mode != FbMode.CreateOrAlter:
                _i++;
                Expect("TEMPORARY");
                Expect("TABLE");
                return Again("TABLE", FirebirdTable(true));
            case "VIEW":
            {
                _i++;
                var view = FirebirdView(mode == FbMode.CreateOrAlter, false);
                return mode == FbMode.Recreate ? Again("VIEW", view) : view;
            }
            case "UNIQUE" or "ASC" or "ASCENDING" or "DESC" or "DESCENDING" or "INDEX" when mode == FbMode.Create: return FirebirdIndex();
            case "SEQUENCE" or "GENERATOR":
            {
                _i++;
                var name = QualifiedName("a sequence");
                var (options, _) = Numbers();
                var made = new CreateSequenceStatement(name, options, false) { Replace = mode == FbMode.CreateOrAlter };
                return Again("SEQUENCE", made);
            }
            case "DOMAIN" when mode == FbMode.Create: _i++; return FirebirdDomain();
            case "EXCEPTION":
                _i++;
                return new FbObjectStatement('X', Name("an exception"), StringLiteral(), mode);
            case "COLLATION" when mode == FbMode.Create:
            {
                _i++;
                var name = Name("a collation");
                Expect("FOR");
                Name("a character set");
                var like = name;
                if (Try("FROM")) like = Is("EXTERNAL") ? Skipped() : Name("a collation");
                while (Current.Kind is not (TokenKind.End or TokenKind.Symbol))
                {
                    if (Try("NO")) { Expect("PAD"); continue; }
                    if (Try("PAD")) { Expect("SPACE"); continue; }
                    if (Current.Kind == TokenKind.String) { _i++; continue; }
                    var what = Try("CASE") ? "_CI" : Try("ACCENT") ? "_CI_AI" : throw Unexpected("CASE or ACCENT");
                    if (Try("SENSITIVE")) continue;
                    Expect("INSENSITIVE");
                    like = like.Replace("_CI_AI", "").Replace("_CI", "") + what;
                }
                return new FbObjectStatement('L', name, like, mode);
            }
            case "ROLE" or "USER" or "SHADOW" or "MAPPING" or "GLOBAL": return Nothing();
        }
        throw Unexpected("what to create");

        string Skipped() { _i++; ExpectSymbol("("); var s = StringLiteral(); ExpectSymbol(")"); return s; }
        Statement Again(string kind, Statement made)
        {
            if (mode != FbMode.Recreate) return made;
            var name = made switch { CreateTableStatement t => t.Name, CreateViewStatement v => v.Name, _ => ((CreateSequenceStatement)made).Name };
            return new SeveralStatement([new DropStatement(kind, name, true, false), made]);
        }
    }

    private NoStatement Nothing()
    {
        _writes = false;
        SkipStatement();
        return new NoStatement();
    }

    private string StringLiteral() => Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a string");

    // START WITH 5 INCREMENT BY 2, and RESTART WITH 5
    private (SequenceOptions Options, HashSet<string> Given) Numbers()
    {
        var (o, given) = (new SequenceOptions(), new HashSet<string>());
        while (true)
        {
            if (Try("START")) { Try("WITH"); o = o with { Start = Whole() }; given.Add("START"); }
            else if (Try("INCREMENT")) { Try("BY"); o = o with { Increment = Whole() }; given.Add("INCREMENT"); }
            else if (Try("RESTART")) o = o with { Restart = true, RestartWith = Try("WITH") ? Whole() : null };
            else return (o, given);
        }
    }

    // ---- Tables

    private CreateTableStatement FirebirdTable(bool global)
    {
        var name = QualifiedName("a table name");
        ExpectSymbol("(");
        var (columns, constraints) = (new List<ColumnSpec>(), new List<ConstraintSpec>());
        do
        {
            if (Is("CONSTRAINT") || Is("PRIMARY") || Is("UNIQUE") || Is("CHECK") || Is("FOREIGN")) constraints.Add(FirebirdConstraint(null));
            else columns.Add(FirebirdColumn());
        } while (TrySymbol(","));
        ExpectSymbol(")");
        var end = "DELETE";
        while (global && (Is("ON") || Is("SQL") || IsSymbol(",")))
        {
            TrySymbol(",");
            if (Security()) continue;
            Expect("ON");
            Expect("COMMIT");
            if (Try("PRESERVE")) end = "PRESERVE"; else Expect("DELETE");
            Expect("ROWS");
        }
        while (!global && (Is("SQL") || Is("ENABLE") || Is("DISABLE") || IsSymbol(",")))
        {
            TrySymbol(",");
            if (Security()) continue;
            if (!Try("ENABLE")) Expect("DISABLE");
            Expect("PUBLICATION");
        }
        return new CreateTableStatement(name, columns, constraints, false) { Global = global, OnCommit = end };
    }

    // SQL SECURITY DEFINER: there are no rights here, and only the catalog shows it
    private bool? _definer;
    private bool Security()
    {
        if (!Try("SQL")) return false;
        Expect("SECURITY");
        _definer = Try("DEFINER");
        if (_definer == false) Expect("INVOKER");
        return true;
    }

    private ColumnSpec FirebirdColumn()
    {
        var name = Name("a column name");
        _charset = null;
        var type = Is("COMPUTED") || Is("GENERATED") ? SqlType.Null : FirebirdType();
        var c = new ColumnSpec(name, type) { Charset = _charset };
        while (true)
        {
            if (Try("DEFAULT")) c = c with { Default = Source(ParseAdditive) };
            else if (Try("NOT", "NULL")) c = c with { NotNull = true };
            else if (Try("COLLATE")) c = c with { Collation = Name("a collation") };
            else if (Try("COMPUTED")) { Try("BY"); c = c with { Generated = InParentheses() }; }
            else if (Try("GENERATED"))
            {
                var always = Try("ALWAYS");
                if (!always) { Expect("BY"); Expect("DEFAULT"); }
                Expect("AS");
                if (always && IsSymbol("(")) { c = c with { Generated = InParentheses() }; continue; }
                Expect("IDENTITY");
                var options = new SequenceOptions();
                if (TrySymbol("(")) { (options, _) = Numbers(); ExpectSymbol(")"); }
                c = c with { Identity = options, IdentityAlways = always };
            }
            else if (Is("CONSTRAINT") && IsAt(2, "NOT"))
            {
                _i++;
                c = c with { NotNullName = Name("a constraint name"), NotNull = true };
                Expect("NOT");
                Expect("NULL");
            }
            else if (Is("CONSTRAINT") || Is("PRIMARY") || Is("UNIQUE") || Is("CHECK") || Is("REFERENCES")) c = c with { Constraints = [.. c.Constraints, FirebirdConstraint(name)] };
            else return c;
        }
    }

    private ConstraintSpec FirebirdConstraint(string? column)
    {
        var name = Try("CONSTRAINT") ? Name("a constraint name") : null;
        ConstraintSpec k;
        if (Try("CHECK")) k = new CheckSpec(InParentheses());
        else if (Try("UNIQUE")) k = new KeySpec(false, column != null ? [column] : NameList(), true);
        else if (Is("PRIMARY")) { _i++; Expect("KEY"); k = new KeySpec(true, column != null ? [column] : NameList(), true); }
        else if (column != null) k = ParseReferences([column]);
        else { Expect("FOREIGN"); Expect("KEY"); k = ParseReferences(NameList()); }
        (k.Name, k.Column) = (name, column);
        if (Try("USING"))
        {
            var down = Try("DESC") || Try("DESCENDING");
            if (!down && !Try("ASC")) Try("ASCENDING");
            Expect("INDEX");
            k.Using = (down ? "DESC:" : ":") + Name("an index");
        }
        return k;
    }

    private Statement Altered()
    {
        _writes = true;
        switch (Current.Kind == TokenKind.Word ? Current.Text : "")
        {
            case "TABLE":
            {
                _i++;
                var table = QualifiedName("a table name");
                return new AlterTableStatement(table, Separated(FirebirdAction));
            }
            case "VIEW": _i++; return FirebirdView(true, true);
            case "INDEX":
            {
                _i++;
                var index = Name("an index");
                var on = Try("ACTIVE");
                if (!on) Expect("INACTIVE");
                return new FbSwitchStatement(index, on);
            }
            case "SEQUENCE" or "GENERATOR":
            {
                _i++;
                var name = QualifiedName("a sequence");
                var (options, given) = Numbers();
                if (given.Contains("START") || !options.Restart && given.Count == 0) throw Unexpected("RESTART or INCREMENT");
                return new AlterSequenceStatement(name, options, given);
            }
            case "DOMAIN":
            {
                _i++;
                var name = Name("a domain");
                var steps = new List<FbDomainStep>();
                do steps.Add(Step()); while (Current.Kind is not (TokenKind.End or TokenKind.Symbol));
                return new FbDomainStatement(name, steps);
            }
            case "EXCEPTION": _i++; return new FbObjectStatement('X', Name("an exception"), StringLiteral(), FbMode.Alter);
            case "DATABASE" or "CHARACTER" or "ROLE" or "USER" or "CURRENT" or "EXTERNAL" or "MAPPING" or "SESSION": return Nothing();
        }
        throw Unexpected("what to alter");

        FbDomainStep Step()
        {
            if (Try("TO")) return new("TO", To: Name("a domain"));
            if (Try("TYPE")) return new("TYPE", Type: FirebirdType());
            if (Try("SET"))
            {
                if (Try("DEFAULT")) return new("DEFAULT", Source(ParseAdditive));
                Expect("NOT");
                Expect("NULL");
                return new("NOT NULL");
            }
            if (Try("DROP"))
            {
                if (Try("DEFAULT")) return new("DROP DEFAULT");
                if (Try("CONSTRAINT")) return new("DROP CHECK");
                Expect("NOT");
                Expect("NULL");
                return new("DROP NOT NULL");
            }
            Expect("ADD");
            Try("CONSTRAINT");
            Expect("CHECK");
            return new("CHECK", InParentheses());
        }
    }

    private AlterAction FirebirdAction()
    {
        if (Try("ADD"))
            return Is("CONSTRAINT") || Is("PRIMARY") || Is("UNIQUE") || Is("CHECK") || Is("FOREIGN") ? new AddConstraint(FirebirdConstraint(null)) : new AddColumn(FirebirdColumn(), false);
        if (Try("DROP")) return Try("CONSTRAINT") ? new DropConstraint(Name("a constraint name"), false, false) : new DropColumn(Name("a column name"), false, false);
        Expect("ALTER");
        if (Is("SQL") || Is("PUBLICATION")) throw Err.Unsupported(Current.Text, Current.Start);
        Try("COLUMN");
        var name = Name("a column name");
        if (Try("TO")) return new RenameColumn(name, Name("a column name"));
        if (Try("POSITION")) return new PlaceColumn(name, (int)Whole());
        if (Try("TYPE"))
        {
            var type = FirebirdType();
            return Try("COMPUTED") || Is("GENERATED") && IsAt(1, "ALWAYS") && Try("GENERATED", "ALWAYS") && Try("AS") ? Computed(type) : new AlterColumn(name, ColumnChange.Type) { Type = type };
        }
        if (Try("COMPUTED")) return Computed(null);
        if (Is("GENERATED")) { _i++; Expect("ALWAYS"); Expect("AS"); return Computed(null); }
        if (Try("DROP"))
        {
            if (Try("DEFAULT")) return new AlterColumn(name, ColumnChange.DropDefault);
            if (Try("IDENTITY")) return new AlterColumn(name, ColumnChange.DropIdentity);
            Expect("NOT");
            Expect("NULL");
            return new AlterColumn(name, ColumnChange.DropNotNull);
        }
        if (Is("SET") && IsAt(1, "DEFAULT")) { _i += 2; return new AlterColumn(name, ColumnChange.SetDefault) { Default = Source(ParseAdditive) }; }
        if (Is("SET") && IsAt(1, "NOT")) { _i += 2; Expect("NULL"); return new AlterColumn(name, ColumnChange.SetNotNull); }
        bool? always = null;
        long? increment = null, with = null;
        var restart = false;
        var any = false;
        for (; ; any = true)
        {
            if (Try("RESTART")) { restart = true; if (Try("WITH")) with = Whole(); }
            else if (Try("SET"))
            {
                if (Try("INCREMENT")) { Try("BY"); increment = Whole(); continue; }
                Expect("GENERATED");
                always = Try("ALWAYS");
                if (always == false) { Expect("BY"); Expect("DEFAULT"); }
            }
            else if (any) return new NumberColumn(name, always, increment, restart, with);
            else throw Unexpected("TO, TYPE, POSITION, SET, DROP or RESTART");
        }

        ComputeColumn Computed(SqlType? type) { Try("BY"); return new(name, type, InParentheses()); }
    }

    private CreateDomainStatement FirebirdDomain()
    {
        var name = QualifiedName("a domain");
        Try("AS");
        _charset = null;
        var type = FirebirdType();
        if (type.Wanted != null) throw Unexpected("a type");
        var (notNull, normal, checks) = (false, (SourceExpr?)null, new List<(string?, SourceExpr)>());
        string? collation = null;
        while (true)
        {
            if (Try("DEFAULT")) normal = Source(ParseAdditive);
            else if (Try("NOT", "NULL")) notNull = true;
            else if (Try("CHECK")) checks.Add((null, InParentheses()));
            else if (Try("COLLATE")) collation = Name("a collation");
            else return new CreateDomainStatement(name, type, notNull, normal, checks) { Collation = collation, Charset = _charset };
        }
    }

    // ---- Views and indexes

    private CreateViewStatement FirebirdView(bool replace, bool must)
    {
        var name = QualifiedName("a view");
        var columns = IsSymbol("(") ? NameList() : null;
        Expect("AS");
        var first = _i;
        var query = ParseQueryExpression();
        var sql = Slice(first);
        string? check = null;
        if (Try("WITH")) { Expect("CHECK"); Expect("OPTION"); check = "CHECK"; }
        return new CreateViewStatement(name, columns, query, sql, replace) { MustExist = must, Check = check };
    }

    private FbIndexStatement FirebirdIndex()
    {
        var unique = Try("UNIQUE");
        var down = Try("DESC") || Try("DESCENDING");
        if (!down && !Try("ASC")) Try("ASCENDING");
        Expect("INDEX");
        var name = Name("an index");
        Expect("ON");
        var table = QualifiedName("a table name");
        List<string>? columns = null;
        SourceExpr? e = null;
        if (Try("COMPUTED")) { Try("BY"); e = InParentheses(); }
        else columns = NameList();
        return new FbIndexStatement(name, table, columns, e, unique, down, Try("WHERE") ? Source(ParseExpr) : null);
    }

    private Statement Dropped()
    {
        _writes = true;
        var kind = Current.Kind == TokenKind.Word ? Current.Text : "";
        switch (kind)
        {
            case "TABLE" or "VIEW" or "INDEX" or "SEQUENCE" or "GENERATOR" or "DOMAIN" or "EXCEPTION" or "COLLATION":
                _i++;
                return new DropStatement(kind == "GENERATOR" ? "SEQUENCE" : kind, QualifiedName("a name"), false, false);
            case "PROCEDURE" or "FUNCTION" or "TRIGGER" or "PACKAGE":
                _i++;
                if (kind == "PACKAGE" && Try("BODY")) kind += " BODY";
                return new DropStatement(kind, QualifiedName("a name"), false, false);
            case "ROLE" or "USER" or "SHADOW" or "MAPPING" or "GLOBAL": return Nothing();
        }
        throw Unexpected("what to drop");
    }

    private FbCommentStatement Commented()
    {
        _writes = true;
        var kind = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("what the comment is on");
        string name = "";
        string? part = null;
        if (kind is "PROCEDURE" or "FUNCTION" && Try("PARAMETER")) kind += " PARAMETER";
        switch (kind)
        {
            case "DATABASE": break;
            case "CHARACTER": Expect("SET"); name = Name(); break;
            case "COLUMN" or "PARAMETER" or "PROCEDURE PARAMETER" or "FUNCTION PARAMETER":
                name = Name();
                ExpectSymbol(".");
                part = Name();
                // One of a package
                if (kind != "COLUMN" && TrySymbol(".")) (name, part) = ($"{name}.{part}", Name());
                break;
            case "TABLE" or "VIEW" or "DOMAIN" or "SEQUENCE" or "GENERATOR" or "INDEX" or "EXCEPTION" or "ROLE" or "USER" or "COLLATION" or "TRIGGER" or "PROCEDURE" or "FUNCTION" or "PACKAGE" or "FILTER" or "MAPPING":
                name = Name();
                if (kind is "PROCEDURE" or "FUNCTION" && TrySymbol(".")) name += "." + Name();
                break;
            default: _i--; throw Unexpected("what the comment is on");
        }
        Expect("IS");
        return new FbCommentStatement(kind == "GENERATOR" ? "SEQUENCE" : kind, name, part, Try("NULL") ? null : StringLiteral());
    }
}
