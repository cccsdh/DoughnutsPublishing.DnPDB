namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The bodies of functions: statements of SQL, or PL/pgSQL.</summary>
internal sealed partial class Parser
{
    // While PL/pgSQL is read: what is known of the variables, and the names in view
    private List<PlVariable>? _variables;
    private NameBlock? _names;
    private CreateRoutineStatement? _routine;
    // The loops and blocks around, with whether it is a loop
    private readonly List<(string? Label, bool Loop)> _labels = [];

    /// <summary>What a trigger's function knows, in the order of the slots.</summary>
    public static readonly (string Name, SqlType Type)[] TriggerVariables =
    [
        ("new", SqlType.Null), ("old", SqlType.Null), ("tg_name", SqlType.Clob), ("tg_when", SqlType.Clob), ("tg_level", SqlType.Clob), ("tg_op", SqlType.Clob), ("tg_relid", SqlType.BigInt),
        ("tg_relname", SqlType.Clob), ("tg_table_name", SqlType.Clob), ("tg_table_schema", SqlType.Clob), ("tg_nargs", SqlType.Integer), ("tg_argv", SqlType.ArrayOf(SqlType.Clob))
    ];

    public static RoutineBody ParseBody(CreateRoutineStatement s, Dialect dialect)
    {
        var p = new Parser(s.Body, dialect, false) { _routine = s };
        try { return p.Body(s); }
        // The place is one in the body, which nobody sees
        catch (DnpDbException ex) when (ex.Position >= 0) { throw Err.Make(ex.SqlState, ex.Locate(s.Body).Message.Replace("(line ", "(in the function, line ")); }
    }

    private RoutineBody Body(CreateRoutineStatement s)
    {
        var plain = s.Language == "sql";
        var names = new NameBlock(null, s.Name.Name) { ColumnsWin = plain };
        _variables = [];
        // $1 is the first that comes in
        foreach (var q in s.Parameters.Where(q => q.IsInput).Concat(plain ? [] : s.Parameters.Where(q => !q.IsInput))) Declare(names, new PlVariable(q.Name, q.Type), -1);
        var inputs = s.Parameters.Count(q => q.IsInput);
        if (plain)
        {
            var statements = new List<Statement>();
            while (true)
            {
                while (TrySymbol(";")) { }
                if (Current.Kind == TokenKind.End) break;
                statements.Add(PlSql(names));
                if (Current.Kind != TokenKind.End && !IsSymbol(";")) throw Unexpected();
            }
            CheckParameters();
            return new RoutineBody([.. _variables], statements.Exists(x => x.Writes)) { Statements = statements };
        }
        if (s.IsTrigger) foreach (var (name, type) in TriggerVariables) Declare(names, new PlVariable(name, type), -1);
        var found = Declare(names, new PlVariable("found", SqlType.Boolean), -1);
        while (TrySymbol("#"))
        {
            var option = Name();
            var value = Current.Kind is TokenKind.Word or TokenKind.Quoted ? NameOf(_tokens[_i++]) : throw Unexpected("a value");
            if (option == "variable_conflict") names.ColumnsWin = value == "use_column";
        }
        _names = names;
        var block = PlBlockOf(PlLabel(), names);
        TrySymbol(";");
        if (Current.Kind != TokenKind.End) throw Unexpected("the end");
        CheckParameters();
        return new RoutineBody([.. _variables], _writes) { Block = block, Found = found };

        void CheckParameters() { if (_parameters.Count > inputs) throw Err.Make("42P02", $"There is no parameter ${_parameters.Count}."); }
    }

    private int Declare(NameBlock names, PlVariable v, int position)
    {
        _variables!.Add(v);
        if (v.Name != null && !names.Variables.TryAdd(v.Name, _variables.Count - 1)) throw Err.Make(position < 0 ? "42P13" : "42601", $"\"{v.Name}\" is there twice.", position);
        return _variables.Count - 1;
    }

    // ---- Expressions and targets

    /// <summary>A value, which may also be the select list of a query: count(*) FROM t.</summary>
    private QueryStatement PlValue()
    {
        var first = _i;
        var before = _writes;
        _writes = false;
        var e = ParseExpr();
        Query query;
        if (Is("FROM") || Is("WHERE"))
        {
            _tokens.Insert(first, new Token(TokenKind.Word, "SELECT", _tokens[first].Start, _tokens[first].Start));
            _i = first;
            query = ParseQueryExpression();
        }
        else query = new Query(new SelectBody { Items = [new SelectItem(e, null, false, null, e.Pos)] });
        var s = new QueryStatement(query) { Names = _names, Writes = _writes };
        _writes |= before;
        return s;
    }

    private static QueryStatement ValueOf(Expr e, NameBlock? names) => new(new Query(new SelectBody { Items = [new SelectItem(e, null, false, null, e.Pos)] })) { Names = names };

    private List<QueryStatement> PlUsing() => Try("USING") ? Separated(PlValue) : [];

    // Whether an assignment begins here: x, x.y or x[1], and then := or =
    private bool StartsAssignment
    {
        get
        {
            if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.Parameter)) return false;
            var n = 1;
            while (true)
            {
                if (IsSymbolAt(n, ".") && Peek(n + 1).Kind is TokenKind.Word or TokenKind.Quoted) n += 2;
                else if (IsSymbolAt(n, "["))
                {
                    var depth = 0;
                    do { if (IsSymbolAt(n, "[")) depth++; else if (IsSymbolAt(n, "]")) depth--; n++; } while (depth > 0 && Peek(n).Kind != TokenKind.End);
                }
                else return IsSymbolAt(n, ":=") || IsSymbolAt(n, "=");
            }
        }
    }

    private PlTarget PlTargetOf(bool assigns = true)
    {
        var t = Current;
        int slot;
        string? field = null;
        if (t.Kind == TokenKind.Parameter)
        {
            _i++;
            slot = (int)t.Value.Bits - 1;
        }
        else
        {
            if (t.Kind is not (TokenKind.Word or TokenKind.Quoted)) throw Unexpected("a variable");
            var name = NameOf(_tokens[_i++]);
            slot = _names!.Find(name);
            if (TrySymbol("."))
            {
                field = NameOf(_tokens[_i++]);
                if (slot < 0)
                {
                    slot = _names.Find(name, field);
                    field = slot >= 0 && TrySymbol(".") ? NameOf(_tokens[_i++]) : null;
                }
            }
            if (slot < 0) throw Err.Syntax($"\"{name}\" is no known variable.", t.Start);
        }
        if (assigns && slot < _variables!.Count && _variables[slot].Constant) throw Err.Make("22005", $"The variable \"{_variables[slot].Name}\" is declared CONSTANT.", t.Start);
        QueryStatement? at = null;
        if (TrySymbol("[")) { at = PlValue(); ExpectSymbol("]"); }
        return new PlTarget(slot, field, at);
    }

    private (List<PlTarget>, bool Strict) PlInto()
    {
        var strict = Try("STRICT");
        return (Separated(() => PlTargetOf()), strict);
    }

    // ---- Statements of SQL

    private Statement PlSql(NameBlock names)
    {
        var (before, start) = (_writes, Current.Start);
        _writes = false;
        var s = ParseStatement();
        s = s with { Names = names, Writes = _writes, Text = _sql[start.._tokens[_i - 1].End] };
        _writes |= before;
        return s;
    }

    // INTO can stand almost anywhere, so it is taken out before the statement is read
    private PlRun PlSqlInto(bool perform)
    {
        var targets = new List<PlTarget>();
        var (strict, first, depth) = (false, _i, 0);
        for (var k = _i; _tokens[k].Kind != TokenKind.End; k++)
        {
            var t = _tokens[k];
            if (t.Kind == TokenKind.Symbol)
            {
                if (t.Text == ";" && depth == 0) break;
                if (t.Text is "(" or "[") depth++;
                else if (t.Text is ")" or "]") depth--;
            }
            else if (depth == 0 && t is { Kind: TokenKind.Word, Text: "INTO" } && !(k > 0 && _tokens[k - 1] is { Kind: TokenKind.Word, Text: "INSERT" or "MERGE" }))
            {
                _i = k + 1;
                (targets, strict) = PlInto();
                _tokens.RemoveRange(k, _i - k);
                break;
            }
        }
        _i = first;
        if (perform) _tokens[_i] = _tokens[_i] with { Text = "SELECT" };
        return new PlRun(new PlSource(PlSql(_names!), null, []), targets, strict, perform);
    }

    // ---- Blocks

    private string? PlLabel()
    {
        if (!TrySymbol("<<")) return null;
        var label = PlLabelName();
        ExpectSymbol(">>");
        return label;
    }

    // Reserved words can be labels too
    private string PlLabelName() => Current.Kind is TokenKind.Word or TokenKind.Quoted ? NameOf(_tokens[_i++]) : throw Unexpected("a label");

    // The label may be repeated at the end
    private void PlEndLabel(string? label)
    {
        if (IsSymbol(";") || Current.Kind == TokenKind.End) return;
        var position = Current.Start;
        if (PlLabelName() != label) throw Err.Syntax("The label at the end is not the one at the beginning.", position);
    }

    private PlBlock PlBlockOf(string? label, NameBlock outer)
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var names = _names = new NameBlock(outer, label);
        var declared = new List<int>();
        if (Try("DECLARE")) while (!Is("BEGIN")) if (!Try("DECLARE")) PlDeclaration(names, declared);
        Expect("BEGIN");
        _labels.Add((label, false));
        var body = PlBody();
        List<PlHandler>? handlers = null;
        var state = 0;
        if (Try("EXCEPTION"))
        {
            handlers = [];
            _names = new NameBlock(names, null);
            state = Declare(_names, new PlVariable("sqlstate", SqlType.Clob), 0);
            Declare(_names, new PlVariable("sqlerrm", SqlType.Clob), 0);
            while (Try("WHEN"))
            {
                var (states, others) = (new HashSet<string>(), false);
                do
                {
                    var position = Current.Start;
                    if (Try("SQLSTATE")) states.Add(PgString("a SQLSTATE"));
                    else if (Name("a condition") is var name && name == "others") others = true;
                    else states.UnionWith(PostgreSqlErrors.StatesOf(name) ?? throw Err.Make("42704", $"There is no condition \"{name}\".", position));
                } while (Try("OR"));
                Expect("THEN");
                handlers.Add(new PlHandler(states, others, PlBody()));
            }
            if (handlers.Count == 0) throw Unexpected("WHEN");
        }
        _labels.RemoveAt(_labels.Count - 1);
        Expect("END");
        PlEndLabel(label);
        _names = outer;
        return new PlBlock(label, [.. declared], body, handlers) { State = state };
    }

    private void PlDeclaration(NameBlock names, List<int> declared)
    {
        var position = Current.Start;
        var name = Name("a variable, or BEGIN");
        if (Try("ALIAS"))
        {
            Expect("FOR");
            if (!names.Variables.TryAdd(name, PlTargetOf(false).Slot)) throw Err.Syntax($"\"{name}\" is there twice.", position);
            ExpectSymbol(";");
            return;
        }
        if (Is("CURSOR") || Is("SCROLL") || Is("NO") && IsAt(1, "SCROLL"))
        {
            Try("NO");
            Try("SCROLL");
            Expect("CURSOR");
            var inside = _names = new NameBlock(names, name);
            var arguments = new List<int>();
            if (TrySymbol("("))
            {
                do { var at = Current.Start; var argument = Name(); arguments.Add(Declare(inside, new PlVariable(argument, PostgresType()), at)); } while (TrySymbol(","));
                ExpectSymbol(")");
            }
            if (!Try("FOR")) Expect("IS");
            var query = PlSql(inside);
            _names = names;
            declared.Add(Declare(names, new PlVariable(name, SqlType.Clob) { Cursor = query, Arguments = [.. arguments] }, position));
            ExpectSymbol(";");
            return;
        }
        var constant = Try("CONSTANT");
        SqlType type;
        // The type of another variable
        if (Current.Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(1, "%") && IsAt(2, "TYPE") && names.Find(NameOf(Current)) is >= 0 and var other) { type = _variables![other].Type; _i += 3; }
        else type = PostgresType();
        if (Try("COLLATE")) QualifiedName();
        var notNull = Try("NOT", "NULL");
        QueryStatement? value = null;
        if (Try("DEFAULT") || TrySymbol(":=") || TrySymbol("=")) value = PlValue();
        if (notNull && value == null) throw Err.Make("22004", $"The variable \"{name}\" is NOT NULL and needs a value to begin with.", position);
        ExpectSymbol(";");
        declared.Add(Declare(names, new PlVariable(name, type) { Constant = constant, NotNull = notNull, Default = value }, position));
    }

    private List<Statement> PlBody()
    {
        var body = new List<Statement>();
        while (true)
        {
            while (TrySymbol(";")) { }
            if (Is("END") || Is("EXCEPTION") || Is("ELSIF") || Is("ELSEIF") || Is("ELSE") || Is("WHEN")) return body;
            if (Current.Kind == TokenKind.End) throw Unexpected("END");
            body.Add(PlStatement());
            ExpectSymbol(";");
        }
    }

    private List<Statement> PlLoopBody(string? label)
    {
        Expect("LOOP");
        _labels.Add((label, true));
        var body = PlBody();
        _labels.RemoveAt(_labels.Count - 1);
        Expect("END");
        Expect("LOOP");
        PlEndLabel(label);
        return body;
    }

    private Statement PlStatement()
    {
        var label = PlLabel();
        if (StartsAssignment)
        {
            var target = PlTargetOf();
            _i++;
            return new PlAssign(target, PlValue());
        }
        var t = Current;
        if (t.Kind != TokenKind.Word) return IsSymbol("(") ? PlSqlInto(false) : throw Unexpected("a statement");
        switch (t.Text)
        {
            case "DECLARE" or "BEGIN": return PlBlockOf(label, _names!);
            case "NULL": _i++; return new NoStatement();
            case "IF": _i++; return PlIfOf();
            case "CASE": _i++; return PlCaseOf();
            case "LOOP": return new PlLoop(label, null, PlLoopBody(label));
            case "WHILE": _i++; var condition = PlValue(); return new PlLoop(label, condition, PlLoopBody(label));
            case "FOR": _i++; return PlForOf(label);
            case "FOREACH":
            {
                _i++;
                var target = PlTargetOf();
                if (Try("SLICE")) throw Err.Unsupported("FOREACH ... SLICE", t.Start);
                Expect("IN");
                Expect("ARRAY");
                var array = PlValue();
                return new PlForEach(label, target, array, PlLoopBody(label));
            }
            case "EXIT" or "CONTINUE":
            {
                _i++;
                var to = Is("WHEN") || IsSymbol(";") ? null : PlLabelName();
                if (to == null ? !_labels.Exists(l => l.Loop) : !_labels.Exists(l => l.Label == to && (l.Loop || t.Text == "EXIT"))) throw Err.Syntax(to == null ? $"{t.Text} stands in no loop." : $"There is no label \"{to}\" around this statement.", t.Start);
                return new PlExit(to, t.Text == "CONTINUE", Try("WHEN") ? PlValue() : null);
            }
            case "RETURN": _i++; return PlReturnOf(t.Start);
            case "RAISE": _i++; return PlRaiseOf(t.Start);
            case "ASSERT": _i++; var holds = PlValue(); return new PlAssert(holds, TrySymbol(",") ? PlValue() : null);
            case "PERFORM": return PlSqlInto(true);
            case "EXECUTE":
            {
                _i++;
                _writes = true;
                var text = PlValue();
                List<PlTarget> targets = [];
                var strict = false;
                if (Try("INTO")) (targets, strict) = PlInto();
                var values = PlUsing();
                if (targets.Count == 0 && Try("INTO")) (targets, strict) = PlInto();
                return new PlRun(new PlSource(null, text, values), targets, strict, true);
            }
            case "GET":
            {
                _i++;
                var stacked = Try("STACKED");
                if (!stacked) Try("CURRENT");
                Expect("DIAGNOSTICS");
                return new PlDiagnostics(stacked, Separated(() =>
                {
                    var target = PlTargetOf();
                    if (!TrySymbol(":=")) ExpectSymbol("=");
                    var item = Current;
                    if ((stacked ? item.Text is "RETURNED_SQLSTATE" or "MESSAGE_TEXT" or "PG_EXCEPTION_DETAIL" or "PG_EXCEPTION_HINT" or "PG_EXCEPTION_CONTEXT" or "COLUMN_NAME" or "CONSTRAINT_NAME" or "PG_DATATYPE_NAME" or "TABLE_NAME" or "SCHEMA_NAME"
                        : item.Text is "ROW_COUNT" or "PG_CONTEXT" or "PG_ROUTINE_OID") == false) throw Err.Syntax($"{item.Text} is nothing that GET DIAGNOSTICS knows here.", item.Start);
                    _i++;
                    return (target, item.Text);
                }));
            }
            case "OPEN":
            {
                _i++;
                var slot = PlTargetOf(false).Slot;
                if (_variables![slot].Cursor != null)
                {
                    if (Is("FOR")) throw Err.Syntax("This cursor has a query already.", Current.Start);
                    return new PlOpen(slot, null, PlCursorArguments(_variables[slot]));
                }
                Try("NO");
                Try("SCROLL");
                Expect("FOR");
                return new PlOpen(slot, Try("EXECUTE") ? new PlSource(null, PlValue(), PlUsing()) : new PlSource(PlSql(_names!), null, []), []);
            }
            case "FETCH" or "MOVE":
            {
                _i++;
                var direction = "NEXT";
                QueryStatement? count = null;
                if (Current.Text is "NEXT" or "PRIOR" or "FIRST" or "LAST" or "FORWARD" or "BACKWARD" or "ABSOLUTE" or "RELATIVE" && (Peek().Kind != TokenKind.Symbol && !IsAt(1, "INTO")))
                {
                    direction = _tokens[_i++].Text;
                    if (direction is "ABSOLUTE" or "RELATIVE" || direction is "FORWARD" or "BACKWARD" && !Is("FROM") && !Is("IN")) count = Try("ALL") ? ValueOf(new LiteralExpr(SqlValue.Int(int.MaxValue), SqlType.Integer), null) : ValueOf(PgSigned(), _names);
                }
                if (!Try("FROM")) Try("IN");
                var slot = PlTargetOf(false).Slot;
                return new PlFetch(slot, direction, count, t.Text == "FETCH" && Try("INTO") ? PlInto().Item1 : t.Text == "MOVE" ? [] : throw Unexpected("INTO"), t.Text == "MOVE");
            }
            case "CLOSE": _i++; return new PlClose(PlTargetOf(false).Slot);
            case "CALL":
            {
                _i++;
                _writes = true;
                var call = PgCall();
                // What an INOUT parameter gives goes back into the variable
                return new PlCall(call with { Names = _names }, call.Call.Args.ConvertAll(a => a is ColumnExpr { Parts: [var name] } && _names!.Find(name) is >= 0 and var slot ? new PlTarget(slot, null, null) : null));
            }
            case "COMMIT" or "ROLLBACK": _writes = true; return PlSql(_names!);
        }
        return PlSqlInto(false);
    }

    private PlIf PlIfOf()
    {
        var branches = new List<(QueryStatement, List<Statement>)>();
        do { var condition = PlValue(); Expect("THEN"); branches.Add((condition, PlBody())); } while (Try("ELSIF") || Try("ELSEIF"));
        var other = Try("ELSE") ? PlBody() : null;
        Expect("END");
        Expect("IF");
        return new PlIf(branches, other);
    }

    private Statement PlCaseOf()
    {
        var operand = Is("WHEN") ? null : PlValue();
        var slot = operand == null ? -1 : Declare(new NameBlock(null, null), new PlVariable(null, SqlType.Null), 0);
        var branches = new List<(QueryStatement, List<Statement>)>();
        while (Try("WHEN"))
        {
            var position = Current.Start;
            QueryStatement condition;
            if (operand == null) condition = PlValue();
            else condition = ValueOf(Separated(ParseExpr).Select(e => (Expr)new BinaryExpr(BinOp.Eq, new ParamExpr(slot), e) { Pos = position }).Aggregate((a, b) => new BinaryExpr(BinOp.Or, a, b) { Pos = position }), _names);
            Expect("THEN");
            branches.Add((condition, PlBody()));
        }
        var other = Try("ELSE") ? PlBody() : null;
        Expect("END");
        Expect("CASE");
        var test = new PlIf(branches, other) { Complete = true };
        return operand == null ? test : new BlockStatement([new PlAssign(new PlTarget(slot, null, null), operand), test]);
    }

    private List<QueryStatement> PlCursorArguments(PlVariable cursor)
    {
        var given = new QueryStatement?[cursor.Arguments.Length];
        var position = Current.Start;
        if (TrySymbol("("))
        {
            var n = 0;
            do
            {
                var at = n++;
                if (Current.Kind is TokenKind.Word or TokenKind.Quoted && (IsSymbolAt(1, ":=") || IsSymbolAt(1, "=>")))
                {
                    var name = NameOf(Current);
                    at = Array.FindIndex(cursor.Arguments, a => _variables![a].Name == name);
                    _i += 2;
                }
                if (at < 0 || at >= given.Length) throw Err.Syntax($"The cursor \"{cursor.Name}\" has no such argument.", position);
                given[at] = PlValue();
            } while (TrySymbol(","));
            ExpectSymbol(")");
        }
        return Array.IndexOf(given, null) < 0 ? [.. given.OfType<QueryStatement>()] : throw Err.Syntax($"The cursor \"{cursor.Name}\" needs {given.Length} argument(s).", position);
    }

    private Statement PlForOf(string? label)
    {
        var position = Current.Start;
        // The targets are read again when it is clear what they are
        var first = _i;
        while (!Is("IN")) { if (Current.Kind == TokenKind.End || IsSymbol(";")) throw Unexpected("IN"); _i++; }
        var last = _i++;
        var outer = _names!;
        if (Try("EXECUTE")) { _writes = true; var text = PlValue(); return Rows(new PlSource(null, text, PlUsing())); }
        if (StartsQuery() || StartsChange || IsSymbol("(") && StartsNestedQuery()) return Rows(new PlSource(PlSql(outer), null, []));
        if (Current.Kind is TokenKind.Word or TokenKind.Quoted && outer.Find(NameOf(Current)) is >= 0 and var cursor && _variables![cursor].Cursor != null)
        {
            _i++;
            var arguments = PlCursorArguments(_variables[cursor]);
            _names = new NameBlock(outer, label);
            var row = Declare(_names, new PlVariable(NameOf(_tokens[first]), RecordType), position);
            var over = new PlForRows(label, [new PlTarget(row, null, null)], new PlSource(null, null, arguments) { Cursor = cursor }, PlLoopBody(label));
            _names = outer;
            return over;
        }
        var reverse = Is("REVERSE") && Peek() is not { Kind: TokenKind.Symbol, Text: ".." };
        if (reverse) _i++;
        var from = PlValue();
        ExpectSymbol("..");
        var to = PlValue();
        var by = Try("BY") ? PlValue() : null;
        if (last != first + 1) throw Err.Syntax("A loop over numbers has one variable.", position);
        _names = new NameBlock(outer, label);
        var slot = Declare(_names, new PlVariable(NameOf(_tokens[first]), SqlType.Integer), position);
        var numbers = new PlFor(label, slot, from, to, by, reverse, PlLoopBody(label));
        _names = outer;
        return numbers;

        PlForRows Rows(PlSource source)
        {
            var end = _i;
            _i = first;
            var targets = Separated(() => PlTargetOf());
            _i = end;
            return new PlForRows(label, targets, source, PlLoopBody(label));
        }
    }

    /// <summary>A row whose columns only show when it gets a value.</summary>
    private static SqlType RecordType => new(SqlTypeCode.Array) { Variant = Variant.Row };

    private Statement PlReturnOf(int position)
    {
        var s = _routine!;
        var gives = s.Parameters.Exists(p => !p.IsInput || p.Mode == ParameterMode.InOut);
        if (Try("NEXT") || Try("QUERY"))
        {
            if (!s.IsSet) throw Err.Make("42804", "RETURN NEXT and RETURN QUERY need a function that returns SETOF or TABLE.", position);
            if (Previous.Text == "NEXT")
            {
                if (IsSymbol(";")) return gives ? new PlReturnNext(null) : throw Unexpected("a value");
                return gives ? throw Err.Make("42804", "RETURN NEXT takes no value in a function with OUT parameters.", position) : new PlReturnNext(PlValue());
            }
            if (!Try("EXECUTE")) return new PlReturnQuery(new PlSource(PlSql(_names!), null, []));
            _writes = true;
            var text = PlValue();
            return new PlReturnQuery(new PlSource(null, text, PlUsing()));
        }
        if (IsSymbol(";")) return s.IsProcedure || s.IsSet || gives || s.IsVoid ? new PlReturn(null) : throw Unexpected("a value");
        if (s.IsProcedure) throw Err.Syntax("RETURN takes no value in a procedure.", position);
        if (s.IsVoid || s.IsSet || gives) throw Err.Make("42804", s.IsVoid ? "RETURN takes no value in a function that returns void." : s.IsSet ? "RETURN takes no value in a function that returns rows. Use RETURN NEXT." : "RETURN takes no value in a function with OUT parameters.", position);
        return new PlReturn(PlValue());
    }

    private PlRaise PlRaiseOf(int position)
    {
        var level = Current is { Kind: TokenKind.Word, Text: "DEBUG" or "LOG" or "INFO" or "NOTICE" or "WARNING" or "EXCEPTION" } ? _tokens[_i++].Text : "EXCEPTION";
        string? format = null, state = null;
        var values = new List<QueryStatement>();
        var options = new List<(string, QueryStatement)>();
        if (Current.Kind == TokenKind.String)
        {
            format = _tokens[_i++].Text;
            while (TrySymbol(",")) values.Add(PlValue());
            var wanted = format.Replace("%%", "").Count(c => c == '%');
            if (wanted != values.Count) throw Err.Syntax($"RAISE has {values.Count} value(s) for {wanted} place(s) with %.", position);
        }
        else if (Try("SQLSTATE"))
        {
            state = PgString("a SQLSTATE");
            if (state.Length != 5) throw Err.Syntax($"\"{state}\" is no SQLSTATE.", position);
        }
        else if (!IsSymbol(";") && !Is("USING"))
        {
            var name = Name("a condition");
            state = PostgreSqlErrors.StatesOf(name)?[0] ?? throw Err.Make("42704", $"There is no condition \"{name}\".", position);
            options.Add(("NAME", ValueOf(new LiteralExpr(SqlValue.Str(name), SqlType.Clob), null)));
        }
        if (Try("USING"))
            options.AddRange(Separated(() =>
            {
                var option = Current;
                if (option.Text is not ("MESSAGE" or "DETAIL" or "HINT" or "ERRCODE" or "COLUMN" or "CONSTRAINT" or "DATATYPE" or "TABLE" or "SCHEMA")) throw Unexpected("an option such as MESSAGE");
                _i++;
                if (!TrySymbol("=")) ExpectSymbol(":=");
                return (option.Text, PlValue());
            }));
        return new PlRaise(level, format, values, state, options);
    }
}
