namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>INSERT, REPLACE, UPDATE and DELETE as MySQL has them.</summary>
internal sealed partial class Parser
{
    private Statement? MyChange()
    {
        List<Cte>? with = null;
        if (IsSymbol("(") || StartsQuery())
        {
            _into = null;
            var q = ParseQueryExpression();
            // WITH can stand before UPDATE and DELETE, too
            if (q.Body is not ValuesBody { Rows.Count: 0 }) return _into is { } variables ? new SelectIntoStatement(new QueryStatement(q), variables) : new QueryStatement(q);
            with = q.With;
            if (!Is("UPDATE") && !Is("DELETE")) throw Unexpected("a statement");
        }
        ChangeStatement? s = Current.Text switch
        {
            "INSERT" => MyInsert(false), "REPLACE" when !IsSymbolAt(1, "(") => MyInsert(true), "UPDATE" => MyUpdate(), "DELETE" => MyDelete(), _ => null
        };
        if (s == null) return null;
        _writes = true;
        return with == null ? s : s with { With = with };
    }

    private bool MyPriority()
    {
        var ignores = false;
        while (true)
        {
            if (Try("IGNORE")) ignores = true;
            else if (!Try("LOW_PRIORITY") && !Try("HIGH_PRIORITY") && !Try("DELAYED") && !(Is("QUICK") && !IsAt(1, "SET") && Try("QUICK"))) return ignores;
        }
    }

    private void MyPartition() { if (Is("PARTITION") && IsSymbolAt(1, "(")) { _i++; NameList(); } }

    private InsertStatement MyInsert(bool replace)
    {
        _i++;
        var ignores = MyPriority();
        Try("INTO");
        var position = Current.Start;
        var table = QualifiedName("a table name");
        MyPartition();
        List<string>? columns = null;
        Query? source = null;
        if (Try("SET"))
        {
            var set = ParseAssignments();
            columns = [.. set.Select(a => a.Columns[0])];
            source = new Query(new ValuesBody([[.. set.Select(a => a.Value)]]));
        }
        else
        {
            if (IsSymbol("(") && !StartsNestedQuery())
            {
                if (IsSymbolAt(1, ")")) { _i += 2; columns = []; }
                else
                {
                    _i++;
                    columns = Separated(() => { var name = Name("a column name"); while (TrySymbol(".")) name = Name("a column name"); return name; });
                    ExpectSymbol(")");
                }
            }
            if (Try("VALUES") || Try("VALUE"))
            {
                var rows = Separated(() =>
                {
                    Try("ROW");
                    ExpectSymbol("(");
                    var row = IsSymbol(")") ? [] : Separated(ParseExprOrDefault);
                    ExpectSymbol(")");
                    return row;
                });
                // Without any value, all columns get their defaults
                if (rows is [{ Count: 0 }]) columns = null;
                else source = new Query(new ValuesBody(rows));
            }
            else source = ParseQueryExpression();
        }
        string? alias = null;
        List<string>? names = null;
        if (Try("AS")) { alias = Name("a name for the new row"); if (IsSymbol("(")) names = NameList(); }
        ConflictClause? conflict = null;
        if (TryWords("ON", "DUPLICATE", "KEY", "UPDATE")) conflict = new ConflictClause(null, null, null, ParseAssignments(), null) { Pos = Previous.Start };
        return new InsertStatement(table, columns, source, null) { Pos = position, Ignores = ignores, Replaces = replace, As = alias, AsColumns = names, Conflict = conflict };
    }

    private (List<SortItem>? Order, Expr? Limit) MyOrderAndLimit() =>
        (Try("ORDER", "BY") ? ParseSortList() : null, Try("LIMIT") ? MySimple() : null);

    private UpdateStatement MyUpdate()
    {
        _i++;
        var ignores = MyPriority();
        var position = Current.Start;
        var tables = Separated(ParseTableRef);
        Expect("SET");
        var set = ParseAssignments();
        var where = Try("WHERE") ? ParseExpr() : null;
        var (order, limit) = MyOrderAndLimit();
        if ((order != null || limit != null) && tables is not [NamedTable]) throw Err.Make("HY000", "Incorrect usage of UPDATE and ORDER BY or LIMIT with several tables.", position).As(1221);
        return new UpdateStatement(NameOfFirst(tables), null, set, where) { Pos = position, Ignores = ignores, From = tables, OrderBy = order, Limit = limit };
    }

    private static ObjectName NameOfFirst(List<TableRef> tables)
    {
        var t = tables[0];
        while (t is JoinTable j) t = j.L;
        return t is NamedTable n ? n.Name : new ObjectName(null, "");
    }

    private DeleteStatement MyDelete()
    {
        _i++;
        var ignores = MyPriority();
        var position = Current.Start;
        List<ObjectName>? targets = null;
        List<TableRef> tables;
        if (Try("FROM"))
        {
            var first = _i;
            var names = Separated(MyTarget);
            if (Try("USING")) (targets, tables) = (names, Separated(ParseTableRef));
            else
            {
                _i = first;
                tables = [ParseTablePrimary()];
            }
        }
        else
        {
            targets = Separated(MyTarget);
            Expect("FROM");
            tables = Separated(ParseTableRef);
        }
        var where = Try("WHERE") ? ParseExpr() : null;
        var (order, limit) = targets == null ? MyOrderAndLimit() : default;
        return new DeleteStatement(NameOfFirst(tables), null, where) { Pos = position, Ignores = ignores, From = tables, Targets = targets, OrderBy = order, Limit = limit };

        ObjectName MyTarget()
        {
            var name = QualifiedName("a table name");
            if (TrySymbol(".")) ExpectSymbol("*");
            return name;
        }
    }

    // SELECT ... INTO @a, @b
    private void MyInto()
    {
        if (!Is("INTO") || _into != null) return;
        if (IsAt(1, "OUTFILE") || IsAt(1, "DUMPFILE")) throw Err.Make("HY000", $"INTO {Peek().Text} writes no files here.", Current.Start).As(1290);
        _i++;
        _into = Separated(() => Current is { Kind: TokenKind.Parameter, Text.Length: > 0 } ? "@" + _tokens[_i++].Text : Name("a variable"));
    }

    private List<string>? _into;
}
