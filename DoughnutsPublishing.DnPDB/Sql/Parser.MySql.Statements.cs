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

    private FunctionTable MyJsonTable()
    {
        var position = Current.Start;
        _i += 2;
        var value = MyExpr();
        ExpectSymbol(",");
        var path = Word();
        var columns = Columns();
        ExpectSymbol(")");
        if (!Try("AS") && !IsAlias) throw Err.Make("42000", "Every table function must have an alias.", position).As(3667);
        return new FunctionTable("JSON_TABLE", [value, new LiteralExpr(SqlValue.Str(path), SqlType.VarChar)], null, Name(), null) { Pos = position, Json = columns };

        string Word() => Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a text");

        List<JsonColumn> Columns()
        {
            Expect("COLUMNS");
            ExpectSymbol("(");
            var list = Separated(Column);
            ExpectSymbol(")");
            return list;
        }

        JsonColumn Column()
        {
            if (Is("NESTED") && (IsAt(1, "PATH") || Peek().Kind == TokenKind.String)) { _i++; Try("PATH"); return new JsonColumn("", null, Word(), Columns()); }
            var name = Name("a column name");
            if (TryWords("FOR", "ORDINALITY")) return new JsonColumn(name, null, "", null);
            var type = MySqlType();
            var exists = Try("EXISTS");
            Expect("PATH");
            var at = Word();
            (bool, string?) empty = default, error = default;
            while (Is("NULL") || Is("ERROR") || Is("DEFAULT"))
            {
                var word = _tokens[_i++].Text;
                var choice = (word == "ERROR", word == "DEFAULT" ? Word() : null);
                Expect("ON");
                if (Try("EMPTY")) empty = choice;
                else { Expect("ERROR"); error = choice; }
            }
            return new JsonColumn(name, type, at, null) { Exists = exists, Empty = empty, Error = error };
        }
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
        if (MyStepOf() is { } step) return step;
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
            case "LOAD" or "HANDLER" or "XA": throw Err.Unsupported(t.Text, t.Start);
            case "SHOW": _i++; return MyShow();
            case "DESCRIBE" or "DESC" or "EXPLAIN":
            {
                _i++;
                while (Is("ANALYZE") || Is("EXTENDED") || Is("FORMAT")) if (_tokens[_i++].Text == "FORMAT") { ExpectSymbol("="); _i++; }
                if (IsSymbol("(") || StartsQuery() || Is("INSERT") || Is("REPLACE") || Is("UPDATE") || Is("DELETE")) return new ExplainStatement(ParseStatement());
                var table = QualifiedName("a table name");
                var like = Current.Kind == TokenKind.String ? _tokens[_i++].Text : IsName ? Name() : null;
                return Shown("COLUMNS", table, null, like, null, t.Start);
            }
            // These also give rows, though nothing is done
            case "ANALYZE" or "OPTIMIZE" or "CHECK" or "REPAIR":
            {
                _i++;
                if (!Try("LOCAL")) Try("NO_WRITE_TO_BINLOG");
                if (!Try("TABLES")) Expect("TABLE");
                var table = QualifiedName("a table name");
                if (IsSymbol(",")) throw Err.Unsupported($"{t.Text} of several tables", t.Start);
                MySkip();
                return Shown(t.Text, table, null, null, null, t.Start);
            }
            // The transaction ends, and the rest has no effect
            case "LOCK" when IsAt(1, "TABLES") || IsAt(1, "TABLE"): MySkip(); _writes = true; return new NoStatement();
            case "UNLOCK" or "GRANT" or "REVOKE" or "FLUSH" or "RESET" or "INSTALL" or "UNINSTALL": MySkip(); return new NoStatement();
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

    private static QueryStatement Shown(string kind, ObjectName? of, string? db, string? like, Expr? where, int position) =>
        new(new Query(new SelectBody { Items = [new SelectItem(null, null, true, null, position)], From = [new ShowTable(kind, of, db, like) { Pos = position }], Where = where }));

    private QueryStatement MyShow()
    {
        var position = Current.Start;
        ObjectName? of = null;
        string? db = null, like = null;
        Expr? where = null;
        var full = false;
        while (Is("FULL") || Is("EXTENDED") || Is("GLOBAL") || Is("SESSION") || Is("LOCAL") || Is("STORAGE")) full |= _tokens[_i++].Text == "FULL";
        string kind;
        if (Try("CREATE"))
        {
            kind = Try("SCHEMA") ? "DATABASE" : _tokens[_i++].Text;
            IfNotExists();
            if (kind is not ("TABLE" or "VIEW" or "DATABASE" or "PROCEDURE" or "FUNCTION" or "TRIGGER")) throw Err.Unsupported("SHOW CREATE " + kind, position);
            return Shown("CREATE " + kind, QualifiedName("a name"), null, null, null, position);
        }
        if (Is("COUNT") && IsSymbolAt(1, "(")) { _i += 4; return Shown("COUNT " + _tokens[_i++].Text, null, null, null, null, position); }
        kind = TryWords("TABLE", "STATUS") ? "TABLE STATUS" : TryWords("PROCEDURE", "STATUS") ? "PROCEDURE STATUS" : TryWords("FUNCTION", "STATUS") ? "FUNCTION STATUS" : TryWords("CHARACTER", "SET") ? "CHARACTER SET" : _tokens[_i++].Text;
        kind = kind switch { "FIELDS" => "COLUMNS", "INDEXES" or "KEYS" => "INDEX", "SCHEMAS" => "DATABASES", "CHARSET" => "CHARACTER SET", _ => kind };
        if (full && kind is "TABLES" or "COLUMNS" && full) kind = "FULL " + kind;
        if (kind is "COLUMNS" or "FULL COLUMNS" or "INDEX")
        {
            if (!Try("FROM")) Expect("IN");
            of = QualifiedName("a table name");
        }
        if (kind == "GRANTS") MySkip();
        if (Try("FROM") || Try("IN")) db = Name("a database name");
        if (Try("LIKE")) like = Current.Kind == TokenKind.String ? _tokens[_i++].Text : throw Unexpected("a text");
        else if (Try("WHERE")) where = ParseExpr();
        else if (kind is "WARNINGS" or "ERRORS" && Try("LIMIT")) MySkip();
        return Shown(kind, of, db, like, where, position);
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
