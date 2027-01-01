namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>INSERT, UPDATE, DELETE and MERGE as PostgreSQL writes them.</summary>
internal sealed partial class Parser
{
    private bool StartsChange => Is("INSERT") || Is("UPDATE") || Is("DELETE") || Is("MERGE");

    private ChangeStatement PgChange(List<Cte>? with)
    {
        _writes = true;
        var word = _tokens[_i++].Text;
        var s = word switch { "INSERT" => PgInsert(), "UPDATE" => PgUpdate(), "DELETE" => PgDelete(), _ => PgMerge() };
        return Try("RETURNING") ? s with { With = with, Output = new OutputClause(Separated(ParseSelectItem), null, null) } : s with { With = with };
    }

    private ChangeStatement PgInsert()
    {
        Expect("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Try("AS") ? Name() : null;
        if (Try("DEFAULT")) { Expect("VALUES"); return new InsertStatement(table, null, null, null) { Pos = position, As = alias, Conflict = PgConflict() }; }
        var columns = IsSymbol("(") && !StartsNestedQuery() ? NameList() : null;
        bool? overriding = null;
        if (Try("OVERRIDING"))
        {
            overriding = Try("SYSTEM");
            if (overriding == false) Expect("USER");
            Expect("VALUE");
        }
        return new InsertStatement(table, columns, ParseQueryExpression(), overriding) { Pos = position, As = alias, Conflict = PgConflict() };
    }

    private ConflictClause? PgConflict()
    {
        var position = Current.Start;
        if (!Try("ON", "CONFLICT")) return null;
        List<Expr>? keys = null;
        Expr? keysWhere = null, where = null;
        string? constraint = null;
        var texts = new List<string>();
        if (TrySymbol("("))
        {
            keys = Separated(() =>
            {
                var source = Source(ParseExpr);
                var e = source.E;
                texts.Add(source.Sql);
                // The operator class of an index
                if (Current.Kind is TokenKind.Word && IsName) _i++;
                return e is CollateExpr c ? c.E : e;
            });
            ExpectSymbol(")");
            if (Try("WHERE")) keysWhere = ParseExpr();
        }
        else if (Try("ON", "CONSTRAINT")) constraint = Name("a constraint name");
        Expect("DO");
        if (Try("NOTHING")) return new ConflictClause(keys, keysWhere, constraint, null, null) { Pos = position, Texts = texts };
        if (keys == null && constraint == null) throw Err.Syntax("ON CONFLICT DO UPDATE needs to know which columns or constraint.", position);
        Expect("UPDATE");
        Expect("SET");
        var set = ParseAssignments();
        if (Try("WHERE")) where = ParseExpr();
        return new ConflictClause(keys, keysWhere, constraint, set, where) { Pos = position, Texts = texts };
    }

    private ChangeStatement PgUpdate()
    {
        Try("ONLY");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        TrySymbol("*");
        var alias = Alias();
        Expect("SET");
        var s = new UpdateStatement(table, alias, ParseAssignments(), null) { Pos = position };
        return s with { From = Try("FROM") ? Separated(ParseTableRef) : null, Where = Try("WHERE") ? ParseExpr() : null };
    }

    private ChangeStatement PgDelete()
    {
        Expect("FROM");
        Try("ONLY");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        TrySymbol("*");
        var alias = Try("AS") || IsAlias && !Is("USING") ? Name() : null;
        return new DeleteStatement(table, alias, null) { Pos = position, From = Try("USING") ? Separated(ParseTableRef) : null } is var s && Try("WHERE") ? s with { Where = ParseExpr() } : s;
    }

    private ChangeStatement PgMerge()
    {
        Expect("INTO");
        Try("ONLY");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Try("AS") || IsAlias && !Is("USING") ? Name() : null;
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
            if (Try("DO")) { Expect("NOTHING"); clauses.Add(new MergeClause(matched || bySource, condition, null, null, null) { BySource = bySource, Nothing = true }); continue; }
            if (matched || bySource)
            {
                if (Try("DELETE")) clauses.Add(new MergeClause(true, condition, null, null, null) { BySource = bySource });
                else { Expect("UPDATE"); Expect("SET"); clauses.Add(new MergeClause(true, condition, ParseAssignments(), null, null) { BySource = bySource }); }
                continue;
            }
            Expect("INSERT");
            var columns = IsSymbol("(") ? NameList() : null;
            if (Try("OVERRIDING")) { if (!Try("SYSTEM")) Expect("USER"); Expect("VALUE"); }
            if (Try("DEFAULT")) { Expect("VALUES"); clauses.Add(new MergeClause(false, condition, null, [], [])); continue; }
            Expect("VALUES");
            ExpectSymbol("(");
            var values = Separated(ParseExprOrDefault);
            ExpectSymbol(")");
            clauses.Add(new MergeClause(false, condition, null, columns, values));
        }
        if (clauses.Count == 0) throw Unexpected("WHEN");
        return new MergeStatement(table, alias, source, on, clauses) { Pos = position };
    }

    // (a, b) = (1, DEFAULT), (a, b) = (SELECT ...), and items[2] = 5
    private Assignment PgAssignment()
    {
        var position = Current.Start;
        if (IsSymbol("("))
        {
            var columns = NameList();
            ExpectSymbol("=");
            if (IsSymbol("(") && !StartsNestedQuery() || Is("ROW") && IsSymbolAt(1, "("))
            {
                Try("ROW");
                _i++;
                var values = Separated(ParseExprOrDefault);
                ExpectSymbol(")");
                return new Assignment(columns, new RowExpr(values) { Pos = position }, position);
            }
            return new Assignment(columns, ParseExpr(), position);
        }
        var name = Name("a column name");
        Expr? at = null;
        if (IsSymbol(".") && _dialect.Duck) throw Err.Syntax("Parser Error: Qualified column names in UPDATE .. SET not supported", position);
        if (IsSymbol(".")) throw Err.Make("42703", $"Only the name of a column stands left of =, and no column {name} has parts.", position);
        if (TrySymbol("[")) { at = ParseExpr(); ExpectSymbol("]"); }
        ExpectSymbol("=");
        return new Assignment([name], ParseExprOrDefault(), position) { At = at };
    }
}
