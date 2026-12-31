using System.Data;

namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What queries of MySQL have besides, and its statements.</summary>
internal sealed partial class Parser
{
    // DISTINCT and hints, in any order
    private bool MySelectOptions()
    {
        var distinct = false;
        while (true)
        {
            if (Try("DISTINCT") || Try("DISTINCTROW")) distinct = true;
            else if (!(Try("ALL") || Try("HIGH_PRIORITY") || Try("STRAIGHT_JOIN") || Try("SQL_SMALL_RESULT") || Try("SQL_BIG_RESULT") || Try("SQL_BUFFER_RESULT") || Try("SQL_NO_CACHE") || Try("SQL_CALC_FOUND_ROWS"))) return distinct;
        }
    }

    // A value without a name has its text as one
    private SelectItem MySelectItem(Expr e, int position)
    {
        var end = Previous.End;
        string alias;
        if (Try("AS")) alias = Current.Kind is TokenKind.String or TokenKind.Word ? Current.Kind == TokenKind.String ? _tokens[_i++].Text : NameOf(_tokens[_i++]) : Name("a column name");
        else if (Current.Kind == TokenKind.String) alias = _tokens[_i++].Text;
        else if (IsAlias) alias = Name();
        else if (e is ColumnExpr c) alias = c.Name;
        else if (e is LiteralExpr { Value.Kind: Kind.String } s) alias = s.Value.AsString;
        else alias = _sql[position..end];
        return new SelectItem(e, alias, false, null, position);
    }

    private (Expr? Offset, Expr? Fetch) MyQueryEnd()
    {
        Expr? offset = null, fetch = null;
        if (Try("LIMIT"))
        {
            fetch = MySimple();
            if (TrySymbol(",")) (offset, fetch) = (fetch, MySimple());
            else if (Try("OFFSET")) offset = MySimple();
        }
        // Locks have no effect: there is one writer at a time
        while (true)
        {
            if (Is("FOR") && (IsAt(1, "UPDATE") || IsAt(1, "SHARE")))
            {
                _i += 2;
                if (Try("OF")) Separated(() => QualifiedName());
                if (!Try("NOWAIT") && Try("SKIP")) Expect("LOCKED");
            }
            else if (Is("INTO")) { if (_into != null) return (offset, fetch); MyInto(); }
            else if (!TryWords("LOCK", "IN", "SHARE", "MODE")) return (offset, fetch);
        }
    }

    // STRAIGHT_JOIN, and JOIN without a condition
    private TableRef? MyJoin(TableRef left, int position)
    {
        if (Is("LEFT") || Is("RIGHT") || Is("NATURAL")) return null;
        if (!Try("STRAIGHT_JOIN"))
        {
            var n = Is("INNER") || Is("CROSS") ? 1 : 0;
            if (!IsAt(n, "JOIN")) return null;
            _i += n + 1;
        }
        var right = ParseTablePrimary();
        // a JOIN b JOIN c ON ... ON ...
        while (Is("JOIN") || Is("INNER") || Is("CROSS") || Is("LEFT") || Is("RIGHT") || Is("STRAIGHT_JOIN"))
        {
            if (!ClosesTwice()) break;
            right = MyJoin(right, Current.Start) ?? throw Unexpected("JOIN");
        }
        if (Try("ON")) return new JoinTable(JoinKind.Inner, left, right, ParseExpr(), null, false) { Pos = position };
        return new JoinTable(JoinKind.Inner, left, right, null, Try("USING") ? NameList() : null, false) { Pos = position };
    }

    // Whether the condition of the join before stands behind the one of the next: a table, ON, a condition and ON again
    private bool ClosesTwice()
    {
        var (joins, conditions, depth) = (0, 0, 0);
        for (var n = 0; Peek(n) is { Kind: not TokenKind.End } t; n++)
        {
            if (t.Kind == TokenKind.Symbol)
            {
                if (t.Text == "(") depth++;
                else if (t.Text == ")" && --depth < 0) break;
                else if (t.Text == ";" || t.Text == "," && depth == 0) break;
            }
            if (depth > 0 || t.Kind != TokenKind.Word) continue;
            if (t.Text is "JOIN" or "STRAIGHT_JOIN") joins++;
            else if (t.Text is "ON" or "USING" && ++conditions > joins) return true;
            else if (t.Text is "WHERE" or "GROUP" or "ORDER" or "HAVING" or "LIMIT" or "UNION" or "SET") break;
        }
        return false;
    }

    // USE INDEX (a, b), which has no effect
    private void MyIndexHints()
    {
        string? first = null;
        while (Is("USE") || Is("FORCE") || Is("IGNORE"))
        {
            if (!IsAt(1, "INDEX") && !IsAt(1, "KEY")) return;
            if (first != "IGNORE" && Current.Text != "IGNORE") { if (first != null && first != Current.Text) throw Err.Make("HY000", "USE INDEX does not go with FORCE INDEX.", Current.Start).As(1221); first = Current.Text; }
            _i += 2;
            if (Try("FOR") && !Try("JOIN")) { if (!Try("ORDER")) Expect("GROUP"); Expect("BY"); }
            ExpectSymbol("(");
            if (!IsSymbol(")")) Separated(() => Is("PRIMARY") ? _tokens[_i++].Text : Name("an index name"));
            ExpectSymbol(")");
            TrySymbol(",");
        }
    }

    // ---- Statements

    private Statement? MyStatement()
    {
        var t = Current;
        if (t.Kind != TokenKind.Word) return IsSymbol("(") ? MyChange() : null;
        if (MyDefinition() is { } definition) return definition;
        if (MyChange() is { } change) return change;
        switch (t.Text)
        {
            case "START" when IsAt(1, "TRANSACTION"):
            {
                _i += 2;
                var only = false;
                while (Is("WITH") || Is("READ"))
                {
                    if (TryWords("READ", "ONLY")) only = true;
                    else if (!TryWords("READ", "WRITE") && !TryWords("WITH", "CONSISTENT", "SNAPSHOT")) throw Unexpected("READ ONLY, READ WRITE or WITH CONSISTENT SNAPSHOT");
                    TrySymbol(",");
                }
                return new TransactionStatement(TxAction.Begin, null, null) { ReadOnly = only };
            }
            case "BEGIN": _i++; Try("WORK"); return new TransactionStatement(TxAction.Begin, null, null);
            case "COMMIT" or "ROLLBACK":
            {
                _i++;
                Try("WORK");
                if (t.Text == "ROLLBACK" && Try("TO")) { Try("SAVEPOINT"); return new TransactionStatement(TxAction.RollbackTo, Name(), null); }
                var chain = false;
                if (Try("AND")) { chain = !Try("NO"); Expect("CHAIN"); }
                if (Try("NO")) Expect("RELEASE");
                else if (Is("RELEASE")) throw Err.Unsupported("RELEASE", Current.Start);
                return new TransactionStatement(t.Text == "COMMIT" ? TxAction.Commit : TxAction.Rollback, null, null) { Chain = chain };
            }
            case "SET": _i++; return MySet();
            case "USE": _i++; return new SetStatement("SCHEMA", Name("a database name"));
            // Runs expressions for what they do
            case "DO":
            {
                _i++;
                var items = Separated(ParseExpr);
                return new SettingsStatement(items.ConvertAll(e => ("", false, (QueryStatement?)Asking(e))));
            }
        }
        return null;
    }

    private QueryStatement Asking(Expr e) => new(new Query(new SelectBody { Items = [new SelectItem(e, "value", false, null, e.Pos)], From = [] })) { Assigns = _assigns, Writes = _writes };

    private Statement MySet()
    {
        var t = Current;
        if (Is("PASSWORD") || Is("ROLE") || Is("RESOURCE")) throw Err.Unsupported("SET " + t.Text, t.Start);
        var ahead = Is("GLOBAL") || Is("SESSION") || Is("LOCAL") || Is("PERSIST") ? 1 : 0;
        if (IsAt(ahead, "TRANSACTION"))
        {
            _i += ahead + 1;
            IsolationLevel? level = null;
            do
            {
                if (TryWords("ISOLATION", "LEVEL")) level = MyLevel();
                else if (!TryWords("READ", "WRITE") && !TryWords("READ", "ONLY")) throw Unexpected("ISOLATION LEVEL, READ ONLY or READ WRITE");
            } while (TrySymbol(","));
            return new SetStatement(ahead == 1 ? "ISOLATION" : "TRANSACTION", level);
        }
        return new SettingsStatement(Separated(MySetting));

        IsolationLevel MyLevel()
        {
            if (TryWords("READ", "COMMITTED")) return IsolationLevel.ReadCommitted;
            if (TryWords("READ", "UNCOMMITTED")) return IsolationLevel.ReadUncommitted;
            if (TryWords("REPEATABLE", "READ")) return IsolationLevel.RepeatableRead;
            Expect("SERIALIZABLE");
            return IsolationLevel.Serializable;
        }
    }

    private (string, bool, QueryStatement?) MySetting()
    {
        if (Current is { Kind: TokenKind.Parameter, Text.Length: > 0 } variable)
        {
            _i++;
            if (!TrySymbol(":=")) ExpectSymbol("=");
            _assigns = true;
            return (variable.Text, true, Asking(ParseExpr()));
        }
        if (Try("NAMES"))
        {
            var set = Try("DEFAULT") ? "utf8mb4" : Current.Kind == TokenKind.String || Is("BINARY") ? _tokens[_i++].Text : Name("a character set");
            if (Try("COLLATE")) CollationName();
            return ("names", false, Asking(Text(set)));
        }
        if (TryWords("CHARACTER", "SET") || Try("CHARSET")) return ("names", false, Asking(Text(Try("DEFAULT") ? "utf8mb4" : Current.Kind == TokenKind.String || Is("BINARY") ? _tokens[_i++].Text : Name("a character set"))));
        string name;
        if (Current is { Kind: TokenKind.Word, Text: ['@', '@', ..] } t) { _i++; name = t.Text[2..]; }
        else
        {
            if ((Is("GLOBAL") || Is("SESSION") || Is("LOCAL") || Is("PERSIST")) && Peek().Kind is TokenKind.Word or TokenKind.Quoted) _i++;
            name = Name("a variable");
        }
        name = name.ToLowerInvariant();
        if (name.IndexOf('.') is >= 0 and var dot && name[..dot] is "global" or "session" or "local" or "persist") name = name[(dot + 1)..];
        if (!TrySymbol(":=")) ExpectSymbol("=");
        if (Try("DEFAULT")) return (name, false, null);
        // Words are values here
        if (Is("ON") || Is("ALL") || Is("BINARY")) return (name, false, Asking(Text(_tokens[_i++].Text)));
        var e = ParseExpr();
        return (name, false, Asking(e is ColumnExpr { Parts: [var word] } ? Text(word) : e));
    }
}
