namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>PSQL: blocks, procedures, functions, triggers and packages of Firebird.</summary>
internal sealed partial class Parser
{
    /// <summary>What is being read. Inside of it, :name is a variable and no parameter.</summary>
    private sealed class FbReading
    {
        public bool Suspends;
        public bool IsTrigger;
    }

    private FbReading? _fb;
    // What ends a statement after SET TERM
    private string? _term;
    // SET TERM takes the sign that ends it with it
    private bool _changedTerm;

    private T InPsql<T>(FbReading reading, Func<T> read)
    {
        var before = _fb;
        _fb = reading;
        try { return read(); }
        finally { _fb = before; }
    }

    /// <summary>Reads what CREATE has kept.</summary>
    public static PsUnit ParseFbUnit(string sql)
    {
        var p = new Parser(sql, Dialect.FirebirdServer, false);
        if (!p.Try("RECREATE") && !p.Try("ALTER")) { p.Expect("CREATE"); if (p.Try("OR")) p.Expect("ALTER"); }
        return p.FbUnitOf();
    }

    // SET TERM ^ ;
    private NoStatement FirebirdTerm()
    {
        _i += 2;
        var from = Current.Start;
        while (Current.Kind != TokenKind.End && !AtTerm) _i++;
        // Where the new sign holds the old one, as in SET TERM ; ^
        if (_i < _tokens.Count && Previous.Start < from) throw Unexpected("what ends a statement");
        var sign = _sql[from..Previous.End];
        EndStatement();
        _term = sign == ";" ? null : sign;
        _changedTerm = true;
        return new NoStatement();
    }

    /// <summary>Whether what SET TERM named is next.</summary>
    private bool AtTerm => _term == null ? IsSymbol(";") : Current.Kind != TokenKind.End && string.CompareOrdinal(_sql, Current.Start, _term, 0, _term.Length) == 0;

    private bool EndStatement()
    {
        if (!AtTerm) return false;
        var end = Current.Start + (_term?.Length ?? 1);
        while (Current.Kind != TokenKind.End && Current.Start < end) _i++;
        return true;
    }

    // ---- EXECUTE

    private FbRunStatement FirebirdExecute()
    {
        var position = Current.Start;
        _i++;
        _writes = false;
        if (Try("PROCEDURE"))
        {
            var call = Called(position);
            _writes = false;
            return new FbRunStatement(null, call, _sql, position);
        }
        Expect("BLOCK");
        // The values of its parameters come from the client
        var inputs = IsSymbol("(") ? FbParameters(ParameterMode.In) : [];
        if (inputs.Find(p => p.Default == null) is { } bare) throw Err.Syntax($"The parameter {bare.Name} of EXECUTE BLOCK needs a value, as in ({bare.Name} INTEGER = ?).", bare.Pos);
        var reading = new FbReading();
        var routine = InPsql(reading, () =>
        {
            var outputs = Try("RETURNS") ? FbParameters(ParameterMode.Out) : [];
            return new PsRoutine(new PsHead("", false, [.. inputs, .. outputs], null, position), FbBody());
        });
        _writes = false;
        return new FbRunStatement(routine with { Head = routine.Head with { Suspends = reading.Suspends } }, null, _sql, position);
    }

    private FbCall Called(int position)
    {
        var name = Name("a procedure");
        string? package = null;
        if (TrySymbol(".")) (package, name) = (name, Name("a procedure"));
        List<Expr> args = [];
        if (!(Current.Kind == TokenKind.End || IsSymbol(";") || AtTerm || Is("RETURNING_VALUES")))
        {
            // The parentheses can be left out, and can also be part of the first value
            var mark = _i;
            var whole = TrySymbol("(");
            if (whole && !TrySymbol(")")) { args = Separated(ParseExpr); whole = TrySymbol(")"); }
            if (!whole || !(Current.Kind == TokenKind.End || IsSymbol(";") || AtTerm || Is("RETURNING_VALUES")))
            {
                _i = mark;
                args = Separated(ParseExpr);
            }
        }
        List<Expr>? into = null;
        if (Try("RETURNING_VALUES"))
        {
            var within = TrySymbol("(");
            into = Separated(FbTarget);
            if (within) ExpectSymbol(")");
        }
        return new FbCall(package, name, args, into, position);
    }

    // ---- Units

    private PsUnit FbUnitOf()
    {
        var position = Current.Start;
        var kind = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("PROCEDURE, FUNCTION, TRIGGER or PACKAGE");
        switch (kind)
        {
            case "PROCEDURE" or "FUNCTION":
            {
                var r = FbRoutine(kind == "FUNCTION", position, true);
                return new PsUnit(kind, r.Name) { Routine = r };
            }
            case "TRIGGER":
            {
                var g = FbTrigger();
                return new PsUnit(kind, g.Name) { Trigger = g };
            }
            case "PACKAGE":
            {
                var body = Try("BODY");
                var name = Name("a package");
                _definer = null;
                Security();
                var definer = _definer;
                Expect("AS");
                var at = Current.Start;
                Expect("BEGIN");
                var all = new List<PsDeclaration>();
                while (!Try("END"))
                {
                    var start = Current.Start;
                    var function = Try("FUNCTION");
                    if (!function) Expect("PROCEDURE");
                    all.Add(FbRoutine(function, start, null));
                    TrySymbol(";");
                }
                return new PsUnit(body ? "PACKAGE BODY" : "PACKAGE", name) { Package = new PsPackage(name, all, null, []) { At = at, Definer = definer } };
            }
        }
        _i--;
        throw Unexpected("PROCEDURE, FUNCTION, TRIGGER or PACKAGE");
    }

    // With a body, without one, or, for null, either of them
    private PsRoutine FbRoutine(bool function, int position, bool? whole)
    {
        var name = Name(function ? "a function" : "a procedure");
        var reading = new FbReading();
        return InPsql(reading, () =>
        {
            var parameters = IsSymbol("(") ? FbParameters(ParameterMode.In) : [];
            PsType? returns = null;
            var (strict, same) = (false, false);
            if (function)
            {
                Expect("RETURNS");
                returns = FbTypeOf();
                strict = Ends();
                same = Try("DETERMINISTIC");
            }
            else if (Try("RETURNS")) parameters = [.. parameters, .. FbParameters(ParameterMode.Out)];
            _definer = null;
            Security();
            var head = new PsHead(name, function, parameters, returns, position) { Deterministic = same, ReturnsValue = strict, Definer = _definer };
            if (Is("EXTERNAL")) throw Err.Unsupported("A routine in another language", Current.Start);
            if (whole == false || whole == null && !Is("AS")) return new PsRoutine(head, null);
            var at = Current.Start;
            var body = FbBody();
            return new PsRoutine(head with { Suspends = reading.Suspends }, body) { BodyAt = at, BodyEnd = Previous.End };
        });
    }

    // NOT NULL and COLLATE, in any order
    private bool Ends()
    {
        var strict = false;
        while (true)
        {
            if (Try("NOT", "NULL")) strict = true;
            else if (Try("COLLATE")) Name("a collation");
            else return strict;
        }
    }

    private PsType FbTypeOf()
    {
        var position = Current.Start;
        return new PsType(FirebirdType(), [], null, position);
    }

    private List<PsParameter> FbParameters(ParameterMode mode)
    {
        ExpectSymbol("(");
        var all = Separated(() =>
        {
            var position = Current.Start;
            var name = Name("a parameter");
            var type = FbTypeOf();
            var strict = Ends();
            var from = _i;
            var given = mode == ParameterMode.In && (TrySymbol("=") || Try("DEFAULT")) ? ParseExpr() : null;
            if (!strict) strict = Ends();
            return new PsParameter(name, mode, type, given, position) { NotNull = strict, Source = given == null ? null : Slice(from) };
        });
        ExpectSymbol(")");
        return all;
    }

    // AS, declarations and BEGIN ... END
    private PsBlock FbBody()
    {
        Expect("AS");
        var position = Current.Start;
        var all = new List<PsDeclaration>();
        while (Try("DECLARE"))
        {
            var start = Previous.Start;
            if (Is("PROCEDURE") || Is("FUNCTION"))
            {
                all.Add(FbRoutine(_tokens[_i++].Text == "FUNCTION", start, null));
                TrySymbol(";");
                continue;
            }
            if (Is("VARIABLE") && !(IsAt(1, "CURSOR") || IsAt(1, "SCROLL"))) _i++;
            var name = Name("a variable");
            var scrolls = Try("SCROLL") || Try("NO", "SCROLL") && false;
            if (Try("CURSOR"))
            {
                Expect("FOR");
                var within = TrySymbol("(");
                var query = FbQuery();
                if (within) ExpectSymbol(")");
                all.Add(new PsCursorDeclaration(name, [], query, null, start));
            }
            else
            {
                if (scrolls) throw Unexpected("CURSOR");
                var type = FbTypeOf();
                var strict = Ends();
                var first = TrySymbol("=") || Try("DEFAULT") ? ParseExpr() : null;
                all.Add(new PsVariable(name, type, false, strict || Ends(), first, start));
            }
            ExpectSymbol(";");
        }
        return FbBlock() with { Declarations = all, Pos = position };
    }

    private PsBlock FbBlock()
    {
        var position = Current.Start;
        Expect("BEGIN");
        var body = new List<PsNode>();
        while (!Is("END") && !Is("WHEN")) body.Add(FbNode());
        var handlers = new List<PsHandler>();
        while (Is("WHEN"))
        {
            var at = _tokens[_i++].Start;
            var names = Separated<string[]>(() =>
            {
                if (Try("ANY")) return ["ANY"];
                if (Try("SQLCODE")) return ["SQLCODE", Whole().ToString()];
                if (Try("SQLSTATE")) return ["SQLSTATE", StringLiteral()];
                if (Try("EXCEPTION")) return ["EXCEPTION", Name("an exception")];
                Expect("GDSCODE");
                return ["GDSCODE", Name("the name of an error")];
            });
            Expect("DO");
            handlers.Add(new PsHandler(names, [FbNode()], at));
        }
        Expect("END");
        return new PsBlock(null, [], body, handlers, position);
    }

    // ---- Statements

    private List<PsNode> One() => FbNode() is PsBlock { Handlers.Count: 0 } b ? b.Body : [_last!];
    private PsNode? _last;

    private PsNode FbNode()
    {
        var made = FbNodeOf();
        // A block has no semicolon behind it, and neither has what ends with one
        if (made is not (PsBlock or PsIf or PsLoop or FbForRows or FbAlone)) ExpectSymbol(";");
        return _last = made;
    }

    private PsNode FbNodeOf()
    {
        var t = Current;
        var at = t.Start;
        string? label = null;
        // l: WHILE, where the lexer may have taken :WHILE for a variable
        if (IsName && (IsSymbolAt(1, ":") || Peek() is { Kind: TokenKind.Parameter } next && _sql[next.Start] == ':' && next.Text.ToUpperInvariant() is "WHILE" or "FOR"))
        {
            label = Name();
            if (!TrySymbol(":")) _tokens[_i] = new Token(TokenKind.Word, Current.Text.ToUpperInvariant(), Current.Start + 1, Current.End);
            if (!Is("WHILE") && !Is("FOR")) throw Unexpected("WHILE or FOR");
        }
        if (t.Kind == TokenKind.Parameter || t.Kind == TokenKind.Quoted || t.Kind == TokenKind.Word && (IsSymbolAt(1, "=") || IsSymbolAt(1, ".")))
        {
            var target = FbTarget();
            ExpectSymbol("=");
            return new PsAssign(target, ParseExpr(), at);
        }
        if (Current.Kind != TokenKind.Word) throw Unexpected("a statement");
        switch (Current.Text)
        {
            case "BEGIN": return FbBlock();
            case "IF":
            {
                _i++;
                ExpectSymbol("(");
                var condition = ParseExpr();
                ExpectSymbol(")");
                Expect("THEN");
                var then = One();
                return new PsIf([(condition, then)], Try("ELSE") ? One() : null, at);
            }
            case "WHILE":
            {
                _i++;
                ExpectSymbol("(");
                var condition = ParseExpr();
                ExpectSymbol(")");
                Expect("DO");
                return new PsLoop(label, condition, One(), at);
            }
            case "FOR": _i++; return Rows();
            case "LEAVE" or "BREAK" or "CONTINUE": return new PsExit(IsNameAt() ? Name() : null, _tokens[_i - 1].Text == "CONTINUE" || t.Text == "CONTINUE", null, at);
            case "EXIT": _i++; return new PsReturn(null, at);
            case "SUSPEND": _i++; _fb!.Suspends = true; return new FbSuspend(at);
            case "RETURN": _i++; return new PsReturn(ParseExpr(), at);
            case "EXCEPTION":
            {
                _i++;
                if (IsSymbol(";")) return new FbRaise(null, null, [], at);
                var name = Name("an exception");
                if (Try("USING"))
                {
                    ExpectSymbol("(");
                    var values = Separated(ParseExpr);
                    ExpectSymbol(")");
                    return new FbRaise(name, null, values, at);
                }
                return new FbRaise(name, IsSymbol(";") ? null : ParseExpr(), [], at);
            }
            case "POST_EVENT": _i++; ParseExpr(); return new PsNull(at);
            case "IN":
                _i++;
                Expect("AUTONOMOUS");
                Expect("TRANSACTION");
                Expect("DO");
                return new FbAlone(FbNode(), at);
            case "OPEN" or "CLOSE": return new FbOpen(NextName(), t.Text == "OPEN", at);
            case "FETCH":
            {
                _i++;
                var direction = "NEXT";
                Expr? by = null;
                if (!IsName || IsAt(1, "FROM") || IsSymbolAt(1, "(") || IsSymbolAt(1, "-") || Peek().Kind is TokenKind.Number or TokenKind.Parameter)
                {
                    direction = Current.Kind == TokenKind.Word && Current.Text is "NEXT" or "PRIOR" or "FIRST" or "LAST" or "ABSOLUTE" or "RELATIVE" ? _tokens[_i++].Text : throw Unexpected("a cursor");
                    if (direction is "ABSOLUTE" or "RELATIVE") by = ParseAdditive();
                    Expect("FROM");
                }
                var cursor = Name("a cursor");
                return new FbFetch(cursor, direction, by, Try("INTO") ? Separated(FbTarget) : null, at);
            }
            case "EXECUTE" when IsAt(1, "PROCEDURE"): _i += 2; return Called(at);
            case "EXECUTE" when IsAt(1, "STATEMENT"): _i += 2; return Dynamic(at);
            case "SELECT" or "WITH":
            {
                var query = FbQuery();
                Expect("INTO");
                return new PsSql(query, Separated(FbTarget), false, at);
            }
            case "INSERT" or "UPDATE" or "DELETE" or "MERGE":
            {
                var change = (ChangeStatement)FirebirdStatement()!;
                List<Expr>? into = null;
                if (change.Output != null) { Expect("INTO"); into = Separated(FbTarget); }
                return new PsSql(change with { Writes = true }, into, false, at);
            }
        }
        throw Unexpected("a statement");

        bool IsNameAt() { _i++; return IsName; }
        string NextName() { _i++; return Name("a cursor"); }

        FbForRows Rows()
        {
            PsNode source;
            List<Expr>? into = null;
            if (Is("EXECUTE") && IsAt(1, "STATEMENT"))
            {
                _i += 2;
                source = Dynamic(at);
                into = ((FbExecute)source).Into ?? throw Unexpected("INTO");
            }
            else
            {
                source = new PsSql(FbQuery(), null, false, Current.Start);
                if (Try("INTO")) into = Separated(FbTarget);
            }
            var cursor = Try("AS") ? Cursor() : null;
            if (into == null && cursor == null) throw Unexpected("INTO");
            Expect("DO");
            return new FbForRows(label, source, into, cursor, One(), at);

            string Cursor() { Expect("CURSOR"); return Name("a cursor"); }
        }
    }

    // A query, and whether it takes numbers from a sequence
    private QueryStatement FbQuery()
    {
        _writes = false;
        var query = ParseQueryExpression();
        return new QueryStatement(query) { Writes = _writes };
    }

    private FbExecute Dynamic(int position)
    {
        var within = IsSymbol("(");
        var text = within ? ParsePrimary() : ParseExpr();
        // The text goes on behind the parentheses
        if (!IsSymbol("(") && Current.Kind == TokenKind.Symbol && Current.Text == "||") { _i++; text = new BinaryExpr(BinOp.Concat, text, ParseExpr()) { Pos = position }; }
        List<(string?, Expr)> given = [];
        if (within && TrySymbol("("))
        {
            if (!IsSymbol(")"))
                given = Separated<(string?, Expr)>(() =>
                {
                    if (Is("EXCESS") && !IsSymbolAt(1, ":=")) _i++;
                    if (!IsSymbolAt(1, ":=")) return (null, ParseExpr());
                    var name = Name("a parameter");
                    _i++;
                    return (name, ParseExpr());
                });
            ExpectSymbol(")");
        }
        List<Expr>? into = null;
        var alone = false;
        while (true)
        {
            if (Try("INTO")) into = Separated(FbTarget);
            else if (Is("ON") && IsAt(1, "EXTERNAL")) throw Err.Unsupported("EXECUTE STATEMENT on another database", Current.Start);
            else if (Try("WITH"))
            {
                if (Try("CALLER")) { Expect("PRIVILEGES"); continue; }
                alone = Try("AUTONOMOUS");
                if (!alone) Expect("COMMON");
                Expect("TRANSACTION");
            }
            else if (Is("AS") && !IsAt(1, "CURSOR")) { _i++; Expect("USER"); ParsePrimary(); if (Try("PASSWORD")) ParsePrimary(); if (Try("ROLE")) ParsePrimary(); }
            else return new FbExecute(text, given, into, alone, position);
        }
    }

    // ---- Names

    /// <summary>:name, also of a field as in :NEW.id. The colon stays, since it says that no column is meant.</summary>
    private ColumnExpr FbVariable(Token t)
    {
        List<string> parts = [":" + (_sql[t.Start + 1] == '"' ? t.Text : t.Text.ToUpperInvariant())];
        if (IsSymbol(".") && Peek().Kind is TokenKind.Word or TokenKind.Quoted) { _i++; parts.Add(NameOf(_tokens[_i++])); }
        return new ColumnExpr([.. parts]) { Pos = t.Start };
    }

    private Expr FbTarget()
    {
        var t = Current;
        if (t.Kind == TokenKind.Parameter && _sql[t.Start] == ':' && _fb != null) { _i++; return FbVariable(t); }
        var name = Name("a variable");
        return TrySymbol(".") ? new ColumnExpr([":" + name, Name("a field")]) { Pos = t.Start } : new ColumnExpr([":" + name]) { Pos = t.Start };
    }

    /// <summary>What only programs know.</summary>
    private Expr? FbPrimary(Token t)
    {
        switch (t.Text)
        {
            case "ROW_COUNT" or "SQLCODE" or "SQLSTATE" or "GDSCODE" or "INSERTING" or "UPDATING" or "DELETING" or "RESETTING":
                _i++;
                return new FunctionExpr(t.Text, []) { Pos = t.Start };
            case "RDB$ERROR" when IsSymbolAt(1, "("):
            {
                _i += 2;
                var what = _tokens[_i++].Text;
                if (what is not ("GDSCODE" or "SQLCODE" or "SQLSTATE" or "EXCEPTION" or "MESSAGE")) { _i--; throw Unexpected("GDSCODE, SQLCODE, SQLSTATE, EXCEPTION or MESSAGE"); }
                ExpectSymbol(")");
                return new FunctionExpr("RDB$ERROR", [new LiteralExpr(SqlValue.Str(what), SqlType.VarChar)]) { Pos = t.Start };
            }
        }
        return null;
    }

    /// <summary>WHERE CURRENT OF a cursor, which only PSQL has.</summary>
    private Expr? FbCurrentRow()
    {
        if (_fb == null || !Is("CURRENT") || !IsAt(1, "OF")) return null;
        var position = Current.Start;
        _i += 2;
        var cursor = Name("a cursor");
        return new BinaryExpr(BinOp.Eq, new ColumnExpr(["RDB$DB_KEY"]) { Pos = position }, new FunctionExpr("CURRENT OF", [new LiteralExpr(SqlValue.Str(cursor), SqlType.VarChar)]) { Pos = position }) { Pos = position };
    }

    // ---- Triggers

    private PsTrigger FbTrigger()
    {
        var name = Name("a trigger");
        var table = Try("FOR") ? QualifiedName("a table") : null;
        var disabled = Active() == false;
        var g = Event(name, table, out var what);
        if (Active() is { } late) disabled = !late;
        long position = 0;
        _definer = null;
        while (true)
        {
            if (Try("POSITION")) position = Whole();
            else if (table == null && Try("ON")) table = QualifiedName("a table");
            else if (!Security()) break;
        }
        if (table == null && what == null) throw Unexpected("ON and a table");
        var definer = _definer;
        var at = Current.Start;
        var body = InPsql(new FbReading { IsTrigger = true }, FbBody);
        return g with { Table = table ?? new ObjectName(null, ""), Disabled = disabled, Position = position, On = what, Body = body, BodyAt = at, BodyEnd = Previous.End, Definer = definer };
    }

    private bool? Active() => Try("ACTIVE") ? true : Try("INACTIVE") ? false : null;

    // BEFORE INSERT OR UPDATE, ON CONNECT, and AFTER CREATE TABLE OR ALTER TABLE
    private PsTrigger Event(string name, ObjectName? table, out string? what)
    {
        var start = _i;
        what = null;
        var (time, events) = (TriggerTime.Before, TriggerEvent.None);
        HashSet<string>? ddl = null;
        if (Try("ON"))
        {
            what = Try("CONNECT") ? "CONNECT" : Try("DISCONNECT") ? "DISCONNECT" : null;
            if (what == null)
            {
                Expect("TRANSACTION");
                what = Try("START") ? "TRANSACTION START" : Try("COMMIT") ? "TRANSACTION COMMIT" : Try("ROLLBACK") ? "TRANSACTION ROLLBACK" : throw Unexpected("START, COMMIT or ROLLBACK");
            }
        }
        else
        {
            if (Try("AFTER")) time = TriggerTime.After; else Expect("BEFORE");
            do
            {
                if (Try("INSERT")) events |= TriggerEvent.Insert;
                else if (Try("UPDATE")) events |= TriggerEvent.Update;
                else if (Try("DELETE")) events |= TriggerEvent.Delete;
                else if (table == null)
                {
                    what = "DDL";
                    ddl ??= [];
                    if (Try("ANY")) { Expect("DDL"); Expect("STATEMENT"); ddl.Add("ANY"); continue; }
                    var verb = Try("CREATE") ? "CREATE" : Try("ALTER") ? "ALTER" : Try("DROP") ? "DROP" : throw Unexpected("INSERT, UPDATE or DELETE");
                    var of = _tokens[_i++].Text;
                    if (of == "PACKAGE" && Try("BODY")) of = "PACKAGE BODY";
                    ddl.Add($"{verb} {(of == "GENERATOR" ? "SEQUENCE" : of)}");
                }
                else throw Unexpected("INSERT, UPDATE or DELETE");
            } while (Try("OR"));
        }
        return new PsTrigger(name, table ?? new ObjectName(null, ""), time, events, [], true, null) { Ddl = ddl, EventText = Slice(start) };
    }

    private Statement FbAlterTrigger()
    {
        var start = _i - 1;
        _i++;
        var name = Name("a trigger");
        var active = Active();
        string? what = null, body = null;
        long? position = null;
        if (Is("BEFORE") || Is("AFTER") || Is("ON")) what = Event(name, null, out _).EventText;
        active ??= Active();
        if (Try("POSITION")) position = Whole();
        Security();
        if (Is("AS"))
        {
            var at = _i;
            InPsql(new FbReading { IsTrigger = true }, FbBody);
            body = Slice(at);
        }
        if (_i == start + 3) throw Unexpected("ACTIVE, INACTIVE, POSITION or AS");
        return new FbTriggerStatement(name, active, what, position, body);
    }

    private FbUnitStatement FbCreate(FbMode mode, int first)
    {
        var unit = FbUnitOf();
        _writes = true;
        return new FbUnitStatement(unit.Kind, unit.Name, Slice(first), mode, unit);
    }
}
