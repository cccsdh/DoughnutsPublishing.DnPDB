using System.Globalization;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What DuckDB adds to queries and changes.</summary>
internal sealed partial class Parser
{
    // Whether LIMIT had a percentage
    private bool _percent;

    // ---- Queries

    // FROM t SELECT a, FROM t alone, and PIVOT as a query of its own
    private SelectBody? DuckQuery()
    {
        var position = Current.Start;
        if (Try("FROM"))
        {
            var from = Separated(ParseTableRef);
            return Try("SELECT") ? ParseSelect(from) : ParseSelectEnd(new SelectBody { Items = [All()], From = from });
        }
        if (Try("PIVOT") || Try("PIVOT_WIDER")) return new SelectBody { Items = [All()], From = [Pivot()] };
        if (Try("UNPIVOT") || Try("PIVOT_LONGER")) return new SelectBody { Items = [All()], From = [Unpivot()] };
        return null;

        SelectItem All() => new(null, null, true, null, position);

        DuckPivot Pivot()
        {
            var source = ParseTableRef();
            List<PivotKey> on = Try("ON") ? Separated(() => PivotOn(false)) : [];
            var calls = Try("USING") ? DuckAliased() : [];
            return new DuckPivot(source, on, calls, Try("GROUP", "BY") ? Is("ALL") ? throw DuckUnexpected() : Separated(ParseExpr) : null, null, null) { Pos = position };
        }

        DuckUnpivot Unpivot()
        {
            var source = ParseTableRef();
            Expect("ON");
            var on = Separated(UnpivotOn);
            var (name, values) = ("name", new List<string> { "value" });
            if (Try("INTO"))
            {
                Expect("NAME");
                name = Name();
                if (!Try("VALUE")) Expect("VALUES");
                values = Separated(() => Name());
            }
            return new DuckUnpivot(source, Nulls(), on, name, values, null, null) { Pos = position };
        }
    }

    private bool Nulls()
    {
        if (Try("INCLUDE")) { Expect("NULLS"); return true; }
        if (Try("EXCLUDE")) Expect("NULLS");
        return false;
    }

    // sum(n) AS total, count(*)
    private List<(Expr E, string? Alias)> DuckAliased() => Separated(() =>
    {
        var e = ParseExpr();
        return (e, Try("AS") ? NameOf(_tokens[_i++]) : IsAlias && !Is("FOR") ? Name() : null);
    });

    // yr, or yr IN (2000, 2010 AS later), or (yr, city) IN ((2000, 'A'), ...)
    private PivotKey PivotOn(bool needsValues)
    {
        // IN belongs to PIVOT, not to the expression
        var key = ParseAdditive();
        List<Expr> keys = key is RowExpr row ? row.Items : [key];
        if (!Try("IN")) return needsValues ? throw DuckUnexpected() : new PivotKey(keys, null, null) { Tuple = keys.Count > 1 };
        if (!needsValues) keys = [key];
        ExpectSymbol("(");
        if (StartsQuery())
        {
            var q = ParseQueryExpression();
            ExpectSymbol(")");
            return new PivotKey(keys, null, q);
        }
        var values = Separated(() =>
        {
            var e = ParseExpr();
            return (e is RowExpr r ? r.Items : [e], Try("AS") ? Name() : IsAlias ? Name() : null);
        });
        ExpectSymbol(")");
        foreach (var (v, _) in values) if (v.Count != keys.Count) throw Err.Make("42601", $"Binder Error: PIVOT IN list - inconsistent amount of rows - expected {keys.Count} but got {v.Count}", key.Pos);
        return new PivotKey(keys, values, null);
    }

    private (List<Expr>, string?) UnpivotOn()
    {
        List<Expr> items;
        if (IsSymbol("*")) { var position = Current.Start; _i++; var star = DuckStar(null, position); items = [star.E ?? new ColumnsExpr(star, null) { Pos = position }]; }
        else { var e = ParseExpr(); items = e is RowExpr row ? row.Items : [e]; }
        return (items, Try("AS") ? NameOf(_tokens[_i++]) : IsAlias ? Name() : null);
    }

    // t PIVOT (sum(n) FOR yr IN (2000, 2010) GROUP BY city)
    private TableRef? DuckTurned(TableRef left, int position)
    {
        if (Try("PIVOT"))
        {
            ExpectSymbol("(");
            var calls = DuckAliased();
            Expect("FOR");
            var on = new List<PivotKey>();
            do on.Add(PivotOn(true)); while (!Is("GROUP") && !IsSymbol(")"));
            var group = Try("GROUP", "BY") ? Separated(ParseExpr) : null;
            ExpectSymbol(")");
            var (alias, columns) = Correlation();
            return new DuckPivot(left, on, calls, group, alias, columns) { Pos = position };
        }
        if (Try("UNPIVOT"))
        {
            var nulls = Nulls();
            ExpectSymbol("(");
            List<string> values = IsSymbol("(") ? NameList() : [Name("a column name")];
            Expect("FOR");
            var name = Name("a column name");
            Expect("IN");
            ExpectSymbol("(");
            var on = Separated(UnpivotOn);
            ExpectSymbol(")");
            ExpectSymbol(")");
            var (alias, columns) = Correlation();
            return new DuckUnpivot(left, nulls, on, name, values, alias, columns) { Pos = position };
        }
        return null;
    }

    private TableRef? DuckJoin(TableRef left, int position)
    {
        if (DuckTurned(left, position) is { } turned) return turned;
        var n = Is("NATURAL") ? 1 : 0;
        if (Peek(n) is not { Kind: TokenKind.Word, Text: "ASOF" or "SEMI" or "ANTI" or "POSITIONAL" }) return null;
        _i += n + 1;
        var how = Previous.Text;
        var kind = how switch { "SEMI" => JoinKind.Semi, "ANTI" => JoinKind.Anti, "POSITIONAL" => JoinKind.Positional, _ => JoinKind.Inner };
        if (how == "ASOF")
        {
            if (Is("LEFT") || Is("RIGHT") || Is("FULL")) { kind = _tokens[_i++].Text switch { "LEFT" => JoinKind.Left, "RIGHT" => JoinKind.Right, _ => JoinKind.Full }; Try("OUTER"); }
            else Try("INNER");
        }
        Expect("JOIN");
        var right = ParseTablePrimary();
        var join = new JoinTable(kind, left, right, null, null, n == 1) { Pos = position, Asof = how == "ASOF" };
        if (n == 1 || kind == JoinKind.Positional) return join;
        if (Try("USING")) return join with { Using = NameList() };
        Expect("ON");
        return join with { On = ParseExpr() };
    }

    private TableRef DuckTable()
    {
        var position = Current.Start;
        // 'file.csv'
        if (Current.Kind == TokenKind.String) _tokens[_i] = Current with { Kind = TokenKind.Quoted };
        var t = TablePrimary(false);
        return Try("TABLESAMPLE") ? new SampledTable(t, DuckSample()) { Pos = position } : t;
    }

    // 10%, 5 ROWS, 10% (bernoulli, 42), or reservoir(5 ROWS) REPEATABLE (42)
    private SampleClause DuckSample()
    {
        string? method = null;
        int? seed = null;
        double size;
        bool percent;
        var position = Current.Start;
        if (Current.Kind == TokenKind.Word || IsSymbol("("))
        {
            if (!IsSymbol("(")) method = _tokens[_i++].Text;
            ExpectSymbol("(");
            (size, percent) = Count();
            ExpectSymbol(")");
            if (Try("REPEATABLE")) { ExpectSymbol("("); seed = Size(); ExpectSymbol(")"); }
        }
        else
        {
            (size, percent) = Count();
            if (TrySymbol("("))
            {
                method = Name("a method");
                if (TrySymbol(",")) seed = Size();
                ExpectSymbol(")");
            }
        }
        method = method?.ToUpperInvariant();
        if (method is not (null or "RESERVOIR" or "BERNOULLI" or "SYSTEM")) throw Err.Syntax($"Parser Error: Unrecognized sampling method {method.ToLowerInvariant()}, expected system, bernoulli or reservoir", position);
        if (!percent && method is "BERNOULLI" or "SYSTEM")
            throw Err.Syntax($"Parser Error: Sample method {method[0]}{method[1..].ToLowerInvariant()} cannot be used with a discrete sample count, either switch to reservoir sampling or use a sample_size", position);
        if (percent && size > 100) throw Err.Syntax($"Parser Error: Sample sample_size {size.ToString(CultureInfo.InvariantCulture)} out of range, must be between 0 and 100", position);
        return new SampleClause(size, percent, method, seed);

        (double, bool) Count()
        {
            if (Current.Kind != TokenKind.Number) throw Unexpected("a number");
            var n = _tokens[_i++].Value.AsDouble;
            return (n, TrySymbol("%") || Try("PERCENT") || Try("ROWS") && false);
        }
    }

    // LIMIT 50%, where nothing stands behind the sign
    private Expr? DuckPercent()
    {
        if (Current.Kind != TokenKind.Number || !IsSymbolAt(1, "%") || !(Peek(2).Kind == TokenKind.End || IsSymbolAt(2, ")") || IsSymbolAt(2, ";") || IsAt(2, "OFFSET"))) return null;
        var n = PgPrimary();
        _i++;
        return n;
    }

    // ---- Stars

    // What follows *: EXCLUDE, REPLACE, RENAME, and LIKE with a pattern
    private SelectItem DuckStar(string[]? qualifier, int position)
    {
        var (exclude, replace, rename) = (new List<string[]>(), new List<(Expr, string)>(), new List<(string, string)>());
        if (Try("EXCLUDE") || Is("EXCEPT") && IsSymbolAt(1, "(") && !StartsQuery(2) && ++_i > 0)
            Listed(() =>
            {
                var path = new List<string> { Name("a column name") };
                while (TrySymbol(".")) path.Add(Name("a column name"));
                if (exclude.Exists(x => string.Equals(x[^1], path[^1], StringComparison.OrdinalIgnoreCase) && x.Length == path.Count)) throw Err.Syntax($"Parser Error: Duplicate entry \"{path[^1]}\" in EXCLUDE list", Previous.Start);
                exclude.Add([.. path]);
            });
        if (Try("REPLACE"))
            Listed(() =>
            {
                var e = ParseExpr();
                Expect("AS");
                var name = Name("a column name");
                if (replace.Exists(x => string.Equals(x.Item2, name, StringComparison.OrdinalIgnoreCase))) throw Err.Syntax($"Parser Error: Duplicate entry \"{name}\" in REPLACE list", Previous.Start);
                if (exclude.Exists(x => string.Equals(x[^1], name, StringComparison.OrdinalIgnoreCase))) throw Err.Syntax($"Parser Error: Column \"{name}\" cannot occur in both EXCLUDE and REPLACE list", Previous.Start);
                replace.Add((e, name));
            });
        if (Try("RENAME"))
            Listed(() =>
            {
                var path = Name("a column name");
                while (TrySymbol(".")) path = Name("a column name");
                Expect("AS");
                rename.Add((path, Name("a column name")));
            });
        var star = new SelectItem(null, null, true, qualifier, position) { Change = exclude.Count + replace.Count + rename.Count == 0 ? null : new StarChange(exclude, replace, rename) };
        var not = Is("NOT") && Peek() is { Kind: TokenKind.Word, Text: "LIKE" or "ILIKE" or "SIMILAR" } && ++_i > 0;
        var like = Try("LIKE") ? "~~" : Try("ILIKE") ? "~~*" : Try("GLOB") ? "~~~" : Try("SIMILAR", "TO") ? "REGEXP_FULL_MATCH" : null;
        return like == null ? star : new SelectItem(new ColumnsExpr(star, ParseAdditive()) { Like = like, Not = not, Pos = position }, null, false, null, position);

        void Listed(Action one)
        {
            if (!TrySymbol("(")) { one(); return; }
            do one(); while (TrySymbol(","));
            ExpectSymbol(")");
        }
    }

    private ColumnsExpr DuckColumns(bool unpack)
    {
        var position = Current.Start;
        _i++;
        ExpectSymbol("(");
        ColumnsExpr result;
        if (IsSymbol("*") || Current.Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(1, ".") && IsSymbolAt(2, "*"))
        {
            var item = ParseSelectItem();
            result = item.E as ColumnsExpr ?? new ColumnsExpr(item, null);
        }
        else result = new ColumnsExpr(null, ParseExpr());
        ExpectSymbol(")");
        return result with { Unpack = unpack, Pos = position };
    }

    // ---- Changes

    private ChangeStatement DuckChange(List<Cte>? with)
    {
        _writes = true;
        var word = _tokens[_i++].Text;
        if (word == "TRUNCATE")
        {
            Try("TABLE");
            var position = Current.Start;
            return new DeleteStatement(QualifiedName("a table name"), null, null) { Pos = position };
        }
        var s = word switch { "INSERT" => DuckInsert(), "UPDATE" => PgUpdate(), "DELETE" => PgDelete(), _ => DuckMerge() };
        return Try("RETURNING") ? s with { With = with, Output = new OutputClause(Separated(ParseSelectItem), null, null) } : s with { With = with };
    }

    private InsertStatement DuckInsert()
    {
        ConflictClause? given = null;
        var start = Current.Start;
        if (Try("OR"))
        {
            var replaces = Try("REPLACE");
            if (!replaces) Expect("IGNORE");
            given = new ConflictClause(null, null, null, null, null) { Pos = start, Replaces = replaces };
        }
        Expect("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Try("AS") ? Name() : null;
        var columns = IsSymbol("(") && !StartsNestedQuery() ? NameList() : null;
        var byName = false;
        Query? source = null;
        if (Try("DEFAULT")) Expect("VALUES");
        else
        {
            if (columns == null && Try("BY")) { byName = Try("NAME"); if (!byName) Expect("POSITION"); }
            source = ParseQueryExpression();
        }
        var conflict = DuckConflict();
        if (given != null && conflict != null) throw Err.Syntax("Parser Error: You can not provide both OR REPLACE|IGNORE and an ON CONFLICT clause, please remove the first if you want to have more granular control", start);
        return new InsertStatement(table, columns, source, null) { Pos = position, As = alias, ByName = byName, Conflict = given ?? conflict };
    }

    private ConflictClause? DuckConflict()
    {
        var position = Current.Start;
        if (!Try("ON", "CONFLICT")) return null;
        List<Expr>? keys = null;
        if (IsSymbol("(")) { var at = Current.Start; keys = NameList().ConvertAll(n => (Expr)new ColumnExpr([n]) { Pos = at }); }
        if (Is("WHERE")) throw Err.Make("0A000", "Binder Error: ON CONFLICT WHERE clause is only supported in DO UPDATE SET ... WHERE ...", Current.Start);
        Expect("DO");
        if (Try("NOTHING")) return new ConflictClause(keys, null, null, null, null) { Pos = position };
        Expect("UPDATE");
        Expect("SET");
        var set = ParseAssignments();
        return new ConflictClause(keys, null, null, set, Try("WHERE") ? ParseExpr() : null) { Pos = position };
    }

    private MergeStatement DuckMerge()
    {
        Expect("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        var alias = Try("AS") || IsAlias && !Is("USING") ? Name() : null;
        Expect("USING");
        var source = ParseTableRef();
        List<string>? names = null;
        Expr on = new LiteralExpr(SqlValue.Bool(true), SqlType.Boolean);
        if (Try("USING")) names = NameList();
        else { Expect("ON"); on = ParseExpr(); }
        var clauses = new List<MergeClause>();
        while (Try("WHEN"))
        {
            var matched = !Try("NOT");
            Expect("MATCHED");
            var bySource = false;
            if (!matched && Try("BY")) { bySource = Try("SOURCE"); if (!bySource) Expect("TARGET"); }
            var condition = Try("AND") ? ParseExpr() : null;
            Expect("THEN");
            clauses.Add(Action(matched || bySource, condition) with { BySource = bySource });
        }
        if (clauses.Count == 0) throw DuckUnexpected();
        return new MergeStatement(table, alias, source, on, clauses) { Pos = position, Using = names };

        MergeClause Action(bool there, Expr? condition)
        {
            if (Try("DO")) { Expect("NOTHING"); return new MergeClause(there, condition, null, null, null) { Nothing = true }; }
            if (Try("ERROR")) return new MergeClause(there, condition, null, null, null) { Fails = true, Message = Is("WHEN") || Is("RETURNING") || IsSymbol(";") || Current.Kind == TokenKind.End ? null : ParseExpr() };
            if (there && Try("DELETE")) return new MergeClause(true, condition, null, null, null);
            if (there)
            {
                Expect("UPDATE");
                if (Try("SET") && !TrySymbol("*")) return new MergeClause(true, condition, ParseAssignments(), null, null);
                return new MergeClause(true, condition, [], null, null) { Whole = Whole() };
            }
            Expect("INSERT");
            if (Try("DEFAULT")) { Expect("VALUES"); return new MergeClause(false, condition, null, [], []); }
            if (TrySymbol("*")) return new MergeClause(false, condition, null, null, []) { Whole = "POSITION" };
            var columns = IsSymbol("(") ? NameList() : null;
            if (columns == null && !Is("VALUES")) return new MergeClause(false, condition, null, null, []) { Whole = Whole() };
            Expect("VALUES");
            ExpectSymbol("(");
            var values = Separated(ParseExprOrDefault);
            ExpectSymbol(")");
            return new MergeClause(false, condition, null, columns, values);
        }

        string Whole()
        {
            if (!Try("BY")) return "POSITION";
            if (Try("NAME")) return "NAME";
            Expect("POSITION");
            return "POSITION";
        }
    }
}
