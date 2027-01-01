namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Firebird's FIRST, SKIP and ROWS, its changes with RETURNING, and the functions with words between their arguments.</summary>
internal sealed partial class Parser
{
    // ---- Queries

    private (TopClause? First, Expr? Skip) FirebirdFirst()
    {
        var first = Counts("FIRST") ? new TopClause(Count(), false, false) : null;
        return (first, Counts("SKIP") ? Count() : null);

        bool Counts(string word) => Is(word) && (Peek().Kind is TokenKind.Number or TokenKind.Parameter || IsSymbolAt(1, "(") || IsSymbolAt(1, "-") && Peek(2).Kind == TokenKind.Number);
        Expr Count()
        {
            _i++;
            if (!TrySymbol("(")) return ParsePrimary();
            var n = ParseExpr();
            ExpectSymbol(")");
            return n;
        }
    }

    // What may stand behind ORDER BY. ROWS 2 TO 3 are the second and third
    private (Expr? Offset, Expr? Fetch) FirebirdLimits()
    {
        if (Try("ROWS"))
        {
            var from = ParseAdditive();
            if (!Try("TO")) return (null, from);
            var to = ParseAdditive();
            LiteralExpr one = new(SqlValue.Int(1), SqlType.Integer), zero = new(SqlValue.Int(0), SqlType.Integer);
            var count = new BinaryExpr(BinOp.Add, new BinaryExpr(BinOp.Sub, to, from), one);
            return (new BinaryExpr(BinOp.Sub, from, one), new FunctionExpr("MAXVALUE", [count, zero]));
        }
        Expr? offset = null, fetch = null;
        if (Try("OFFSET"))
        {
            offset = ParsePrimary();
            if (!Try("ROWS")) Expect("ROW");
        }
        if (Try("FETCH"))
        {
            if (!Try("FIRST")) Expect("NEXT");
            fetch = Is("ROW") || Is("ROWS") ? new LiteralExpr(SqlValue.Int(1), SqlType.Integer) : ParsePrimary();
            if (!Try("ROWS")) Expect("ROW");
            Expect("ONLY");
        }
        return (offset, fetch);
    }

    private Query FirebirdQuery(QueryBody body, List<Cte>? with, bool recursive, List<SortItem>? order)
    {
        var start = Current.Start;
        var (offset, fetch) = FirebirdLimits();
        if (body is SelectBody b && (b.Top != null || b.Skip != null))
        {
            if (offset != null || fetch != null) throw Err.Syntax("FIRST/SKIP cannot be used with OFFSET/FETCH or ROWS", start);
            (offset, fetch) = (b.Skip, b.Top?.Count);
        }
        // Rows are not locked: a change that meets another one fails then
        if (Try("FOR"))
        {
            Expect("UPDATE");
            if (Try("OF")) Separated(() => QualifiedName("a column name"));
        }
        if (Is("WITH") && IsAt(1, "LOCK")) { _i += 2; if (Try("SKIP")) Expect("LOCKED"); }
        if (Try("OPTIMIZE")) { Expect("FOR"); if (!Try("ALL")) Expect("FIRST"); Expect("ROWS"); }
        return new Query(body) { With = with, Recursive = recursive, OrderBy = order, Offset = offset, Fetch = fetch };
    }

    // PLAN JOIN (a NATURAL, b INDEX (x)) says how to read, which DnPDB decides for itself
    private void FirebirdPlan()
    {
        if (!Try("PLAN")) return;
        while (Try("JOIN") || Try("SORT") || Try("MERGE") || Try("HASH")) { }
        ExpectSymbol("(");
        for (var depth = 1; depth > 0; _i++)
        {
            if (Current.Kind == TokenKind.End) throw Unexpected("')'");
            if (IsSymbol("(")) depth++;
            else if (IsSymbol(")")) depth--;
        }
    }

    // ---- Changes

    private ChangeStatement FirebirdInsert(bool updates)
    {
        Expect("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        if (!updates && Try("DEFAULT")) { Expect("VALUES"); return Returning(new InsertStatement(table, null, null, null) { Pos = position }); }
        var columns = IsSymbol("(") && !StartsNestedQuery() ? NameList() : null;
        bool? overriding = null;
        if (Try("OVERRIDING"))
        {
            overriding = Try("SYSTEM");
            if (overriding == false) Expect("USER");
            Expect("VALUE");
        }
        Query source;
        if (Try("VALUES"))
        {
            ExpectSymbol("(");
            source = new Query(new ValuesBody([Separated(ParseExprOrDefault)]));
            ExpectSymbol(")");
        }
        else if (updates) throw Unexpected("VALUES");
        else source = ParseQueryExpression();
        List<string>? matching = null;
        if (updates) matching = Try("MATCHING") ? NameList() : [];
        return Returning(new InsertStatement(table, columns, source, overriding) { Pos = position, Matching = matching });
    }

    private ChangeStatement FirebirdUpdate()
    {
        if (Is("OR") && IsAt(1, "INSERT")) { _i += 2; return FirebirdInsert(true); }
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Alias();
        Expect("SET");
        var set = ParseAssignments();
        var (where, order, skip, limit) = Which();
        return Returning(new UpdateStatement(table, alias, set, where) { Pos = position, OrderBy = order, Limit = limit, Skip = skip });
    }

    private ChangeStatement FirebirdDelete()
    {
        Expect("FROM");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Alias();
        var (where, order, skip, limit) = Which();
        return Returning(new DeleteStatement(table, alias, where) { Pos = position, OrderBy = order, Limit = limit, Skip = skip });
    }

    private (Expr? Where, List<SortItem>? Order, Expr? Skip, Expr? Limit) Which()
    {
        var where = Try("WHERE") ? PsCurrentRow() ?? ParseExpr() : null;
        FirebirdPlan();
        var order = Try("ORDER", "BY") ? ParseSortList() : null;
        var (skip, limit) = Is("ROWS") ? FirebirdLimits() : default;
        if (Try("SKIP")) Expect("LOCKED");
        return (where, order, skip, limit);
    }

    /// <summary>WHERE CURRENT OF a cursor, which only PSQL has.</summary>
    private Expr? PsCurrentRow() => null;

    private ChangeStatement FirebirdMerge()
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
            var missing = false;
            if (!matched && Try("BY") && !Try("TARGET")) { Expect("SOURCE"); missing = true; }
            var condition = Try("AND") ? ParseExpr() : null;
            Expect("THEN");
            if (matched || missing)
            {
                if (Try("DELETE")) clauses.Add(new MergeClause(true, condition, null, null, null) { BySource = missing });
                else { Expect("UPDATE"); Expect("SET"); clauses.Add(new MergeClause(true, condition, ParseAssignments(), null, null) { BySource = missing }); }
                continue;
            }
            Expect("INSERT");
            var columns = IsSymbol("(") ? NameList() : null;
            if (Try("OVERRIDING")) { if (!Try("SYSTEM")) Expect("USER"); Expect("VALUE"); }
            Expect("VALUES");
            ExpectSymbol("(");
            var values = Separated(ParseExprOrDefault);
            ExpectSymbol(")");
            clauses.Add(new MergeClause(false, condition, null, columns, values));
        }
        if (clauses.Count == 0) throw Unexpected("WHEN");
        FirebirdPlan();
        return Returning(new MergeStatement(table, alias, source, on, clauses) { Pos = position });
    }

    private ChangeStatement Returning(ChangeStatement s) => Try("RETURNING") ? s with { Output = new OutputClause(Separated(ParseSelectItem), null, null) } : s;

    // ---- Functions

    private Expr? FirebirdCall(Token t)
    {
        if (t.Text == "RDB$DB_KEY") { _i++; return new ColumnExpr([t.Text]) { Pos = t.Start }; }
        if (!IsSymbolAt(1, "(")) return null;
        switch (t.Text)
        {
            case "POSITION":
            {
                Open();
                List<Expr> args = [ParseAdditive()];
                if (Try("IN")) args.Add(ParseExpr());
                else while (TrySymbol(",")) args.Add(ParseExpr());
                return Close(args);
            }
            case "SUBSTRING":
            {
                Open();
                List<Expr> args = [ParseAdditive()];
                if (Try("SIMILAR"))
                {
                    args.Add(ParseAdditive());
                    Expect("ESCAPE");
                    args.Add(ParseAdditive());
                    return Close(args, "SUBSTRING SIMILAR");
                }
                Expect("FROM");
                args.Add(ParseExpr());
                if (Try("FOR")) args.Add(ParseExpr());
                return Close(args);
            }
            case "TRIM":
            {
                Open();
                var side = Try("LEADING") ? "TRIM LEADING" : Try("TRAILING") ? "TRIM TRAILING" : "TRIM";
                var given = side != "TRIM" || Try("BOTH");
                if (given && Try("FROM")) return Close([ParseExpr()], side, "TRIM");
                var first = ParseExpr();
                if (given) Expect("FROM");
                else if (!Try("FROM")) return Close([first], side, "TRIM");
                return Close([ParseExpr(), first], side, "TRIM");
            }
            case "DATEADD":
            {
                Open();
                if (IsUnit(0) && IsSymbolAt(1, ",")) { var unit = Unit(); _i++; var n = ParseExpr(); ExpectSymbol(","); return Close([unit, n, ParseExpr()]); }
                var count = ParseAdditive();
                var of = Unit();
                Expect("TO");
                return Close([of, count, ParseExpr()]);
            }
            case "DATEDIFF":
            {
                Open();
                var unit = Unit();
                var words = !TrySymbol(",");
                if (words) Expect("FROM");
                var from = ParseExpr();
                if (words) Expect("TO"); else ExpectSymbol(",");
                return Close([unit, from, ParseExpr()]);
            }
            case "FIRST_DAY" or "LAST_DAY":
            {
                Open();
                Expect("OF");
                var unit = Unit();
                Expect("FROM");
                return Close([unit, ParseExpr()]);
            }
            case "HASH" or "CRYPT_HASH":
            {
                Open();
                var value = ParseExpr();
                return Close(Try("USING") ? [value, Text(Name("an algorithm"))] : [value]);
            }
            case "GEN_ID":
            {
                Open();
                var sequence = QualifiedName("a generator");
                ExpectSymbol(",");
                var step = ParseExpr();
                ExpectSymbol(")");
                _writes = true;
                return new NextValueExpr(sequence) { Pos = t.Start, Step = step };
            }
            case "RDB$SYSTEM_PRIVILEGE":
                Open();
                return Close([Text(Name("a privilege"))]);
        }
        return null;

        void Open() => _i += 2;
        FunctionExpr Close(List<Expr> args, string? name = null, string? shown = null)
        {
            ExpectSymbol(")");
            return new FunctionExpr(name ?? t.Text, args) { Pos = t.Start, Shown = shown };
        }
        LiteralExpr Text(string s) => new(SqlValue.Str(s), new SqlType(SqlTypeCode.VarChar, s.Length));
        bool IsUnit(int at) => Peek(at) is { Kind: TokenKind.Word, Text: "YEAR" or "QUARTER" or "MONTH" or "WEEK" or "DAY" or "HOUR" or "MINUTE" or "SECOND" or "MILLISECOND" };
        LiteralExpr Unit() => IsUnit(0) ? Text(_tokens[_i++].Text) : throw Unexpected("YEAR, MONTH, WEEK, DAY, HOUR, MINUTE, SECOND or MILLISECOND");
    }
}
