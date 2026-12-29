namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>What makes a program of statements: variables, IF, WHILE, TRY, EXEC and procedures.</summary>
internal sealed partial class Parser
{
    private readonly Dictionary<string, (int Slot, SqlType Type)> _declared = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> _assigned = [];
    // In a procedure every variable must be declared; elsewhere others are parameters of the command
    private bool _closed;
    private bool _procedural;
    private int _batch, _line, _counted;

    private List<Statement> TSqlScript()
    {
        var statements = new List<Statement>();
        while (true)
        {
            while (TrySymbol(";")) { }
            if (Current.Kind == TokenKind.End) return statements;
            if (IsSymbol("GO")) { _i++; continue; }
            _declared.Clear();
            _procedural = false;
            var batch = TSqlBatch();
            var times = IsSymbol("GO") ? Current.Value.Bits : 1;
            for (var n = 0; n < times; n++) statements.AddRange(_procedural ? [batch] : batch.Body);
        }
    }

    // Up to GO or the end
    private BatchStatement TSqlBatch()
    {
        var start = Current.Start;
        // Lines count from the start of the batch, or of the statement that makes the procedure
        var from = _closed || _i == 0 ? 0 : _tokens.FindLastIndex(_i - 1, t => t is { Kind: TokenKind.Symbol, Text: "GO" }) is >= 0 and var go ? _sql.IndexOf('\n', _tokens[go].Start) + 1 : 0;
        (_batch, _counted, _line) = (_i, from, 1);
        var body = new List<Statement>();
        while (true)
        {
            while (TrySymbol(";")) { }
            if (Current.Kind == TokenKind.End || IsSymbol("GO")) break;
            body.Add(TSqlOne());
        }
        return new BatchStatement(body, [.. _declared.Values], [.. _assigned]) { Writes = body.Exists(s => s.Writes), Text = _sql[start..Previous.End] };
    }

    private Statement TSqlOne()
    {
        var before = _writes;
        _writes = false;
        var start = Current.Start;
        for (; _counted < start; _counted++) if (_sql[_counted] == '\n') _line++;
        var line = _line;
        var s = ParseStatement();
        if (Current.Kind != TokenKind.End && !IsSymbol(";") && !StartsTSqlStatement) throw Unexpected();
        var temp = s.Temporary || _writes && IsTemporary(s);
        if (s is SeveralStatement several && several.Parts.Exists(IsTemporary) && !temp)
        {
            // Those of the session and those of the database do not go together
            _procedural = true;
            s = new BlockStatement([.. several.Parts.Select(p => p with { Writes = true, Temporary = IsTemporary(p), Line = line })]);
        }
        s = s with { Writes = _writes && !temp, Temporary = temp, Line = line, Text = _sql[start..Previous.End] };
        _writes |= before;
        return s;
    }

    /// <summary>Whether a name is that of a temporary table or a table variable, which belong to the session.</summary>
    public static bool IsTemporary(string name) => name.Length > 0 && name[0] is '#' or '@';

    // Whether a statement changes nothing but these
    private bool IsTemporary(Statement s) => s switch
    {
        ChangeStatement c => IsTemporary(TargetOf(c, c switch { InsertStatement x => x.Table, UpdateStatement x => x.Table, DeleteStatement x => x.Table, _ => ((MergeStatement)c).Table })) && (c.OutputInto?.Into is not { } into || IsTemporary(into.Name)),
        CreateTableStatement x => IsTemporary(x.Name.Name),
        CreateIndexStatement x => IsTemporary(x.Table.Name),
        AlterTableStatement x => IsTemporary(x.Name.Name),
        TruncateStatement x => IsTemporary(x.Table.Name),
        DropStatement x => IsTemporary(x.On?.Name ?? x.Name.Name),
        SeveralStatement x => x.Parts.TrueForAll(IsTemporary),
        _ => false
    };

    // UPDATE t ... FROM #a AS t, or through WITH
    private string TargetOf(ChangeStatement c, ObjectName name)
    {
        if (name.Schema != null || IsTemporary(name.Name)) return name.Name;
        foreach (var t in c.From ?? []) if (In(t) is { } found) return found;
        if (c.With?.Find(w => _dialect.Same(w.Name, name.Name)) is { Query.Body: SelectBody { From: [NamedTable only] } }) return only.Name.Name;
        return name.Name;

        string? In(TableRef t) => t switch
        {
            JoinTable j => In(j.L) ?? In(j.R),
            NamedTable n when _dialect.Same(n.Alias, name.Name) => n.Name.Name,
            _ => null
        };
    }

    // ---- Variables

    private int Declare(string name, SqlType type, int position)
    {
        if (_declared.ContainsKey(name)) throw Err.Make("42P13", $"The variable @{name} is declared already.", position);
        var slot = _parameters.Count;
        // No parameter of a command has such a name
        _parameters.Add("\0" + name);
        _declared[name] = (slot, type);
        return slot;
    }

    private int TSqlVariable(Token t)
    {
        if (_declared.TryGetValue(t.Text, out var known)) return known.Slot;
        if (_closed) throw Err.Make("42P02", $"The variable @{t.Text} is not declared.", t.Start);
        var slot = _parameters.FindIndex(p => string.Equals(p, t.Text, StringComparison.OrdinalIgnoreCase));
        if (slot >= 0) return slot;
        _parameters.Add(t.Text);
        return _parameters.Count - 1;
    }

    private bool IsVariable => Current is { Kind: TokenKind.Parameter, Value.IsTrue: true };

    private int Target()
    {
        if (!IsVariable) throw Unexpected("a variable");
        var slot = TSqlVariable(_tokens[_i++]);
        _assigned.Add(slot);
        return slot;
    }

    private SqlType? TypeOf(int slot)
    {
        foreach (var (s, type) in _declared.Values) if (s == slot) return type;
        return null;
    }

    // The operator of = or += and the like
    private string? AssignmentOp(int at)
    {
        if (Peek(at) is not { Kind: TokenKind.Symbol } t) return null;
        return t.Text is "=" ? "" : t.Text is "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" ? t.Text[..1] : null;
    }

    private static Expr Combined(string op, Expr l, Expr r) => op switch
    {
        "" => r,
        "+" => new BinaryExpr(BinOp.Add, l, r) { Pos = r.Pos }, "-" => new BinaryExpr(BinOp.Sub, l, r) { Pos = r.Pos }, "*" => new BinaryExpr(BinOp.Mul, l, r) { Pos = r.Pos }, "/" => new BinaryExpr(BinOp.Div, l, r) { Pos = r.Pos },
        _ => new FunctionExpr(op, [l, r]) { Pos = r.Pos }
    };

    private Expr Into(int slot, string op, Expr e)
    {
        e = Combined(op, new ParamExpr(slot), e);
        return TypeOf(slot) is { IsNull: false } type ? new ConvertExpr(e, type, null, false) { Pos = e.Pos } : e;
    }

    private static QueryStatement Value(Expr e) => new(new Query(new SelectBody { Items = [new SelectItem(e, "", false, null, e.Pos)] }));
    private static QueryStatement Condition(Expr e) => Value(new CaseExpr(null, [(e, new LiteralExpr(SqlValue.Int(1), SqlType.Integer))], new LiteralExpr(SqlValue.Int(0), SqlType.Integer)));

    // ---- Statements

    private Statement? TSqlProgram(int position)
    {
        if (IsSymbol("GO")) return null;
        var word = Current.Text;
        if (word == "SET" && Peek().Kind == TokenKind.Parameter) { _i++; _procedural = true; return TSqlAssign(); }
        if (word is "CREATE" or "ALTER" && IsAt(1, "PROC") || word is "CREATE" or "ALTER" && IsAt(1, "PROCEDURE") || word == "CREATE" && IsAt(1, "OR") && IsAt(2, "ALTER") && Peek(3).Text is "PROC" or "PROCEDURE" && word == "CREATE") return TSqlCreateProcedure(position);
        if (word == "DROP" && (IsAt(1, "PROC") || IsAt(1, "PROCEDURE")))
        {
            _i += 2;
            _writes = true;
            var exists = IfExists();
            var drops = Separated<Statement>(() => new DropStatement("PROCEDURE", QualifiedName(), exists, false));
            return drops.Count == 1 ? drops[0] : new SeveralStatement(drops);
        }
        if (word is "COMMIT" or "ROLLBACK" or "SAVE" || word == "BEGIN" && (IsAt(1, "TRAN") || IsAt(1, "TRANSACTION"))) return TSqlTransaction();
        var program = word is "DECLARE" or "IF" or "WHILE" or "BREAK" or "CONTINUE" or "BEGIN" or "RETURN" or "PRINT" or "THROW" or "RAISERROR" or "WAITFOR" or "EXEC" or "EXECUTE";
        if (!program)
        {
            // The first statement of a batch can call a procedure without EXEC
            if (_i != _batch || !IsName || StartsTSqlStatement || word is "CHECKPOINT" or "START" or "SAVEPOINT" or "RELEASE" or "EXPLAIN") return null;
            _procedural = true;
            return TSqlCall();
        }
        _procedural = true;
        _i++;
        switch (word)
        {
            case "DECLARE": return TSqlDeclare();
            case "IF":
            {
                var condition = Condition(ParseExpr());
                TrySymbol(";");
                var then = TSqlOne();
                // A semicolon can stand before ELSE
                if (IsSymbol(";") && IsAt(1, "ELSE")) _i++;
                return new IfStatement(condition, then, Try("ELSE") ? TSqlOne() : null);
            }
            case "WHILE": return new WhileStatement(Condition(ParseExpr()), TSqlOne());
            case "BREAK": return new JumpStatement(Jump.Break, null);
            case "CONTINUE": return new JumpStatement(Jump.Continue, null);
            case "RETURN": return new JumpStatement(Jump.Return, Current.Kind == TokenKind.End || IsSymbol(";") || StartsTSqlStatement ? null : Value(ParseExpr()));
            case "BEGIN":
                if (Try("TRY"))
                {
                    var body = Block("TRY");
                    TrySymbol(";");
                    Expect("BEGIN");
                    Expect("CATCH");
                    return new TryStatement(body, Block("CATCH"));
                }
                if (Is("DISTRIBUTED") || Is("ATOMIC") || Is("DIALOG")) throw Err.Unsupported("BEGIN " + Current.Text, position);
                return new BlockStatement(Block(null));
            case "PRINT": return new PrintStatement(Value(ParseExpr()));
            case "THROW":
            {
                if (Current.Kind == TokenKind.End || IsSymbol(";") || StartsTSqlStatement) return new ThrowStatement(null);
                var parts = Separated(ParseExpr);
                return parts.Count == 3 ? new ThrowStatement([.. parts.Select(Value)]) : throw Err.Syntax("THROW takes a number, a message and a state.", position);
            }
            case "RAISERROR":
            {
                ExpectSymbol("(");
                var parts = Separated(ParseExpr);
                ExpectSymbol(")");
                if (parts.Count < 3) throw Err.Syntax("RAISERROR takes a message, a severity and a state.", position);
                if (Try("WITH")) Separated(() => Try("NOWAIT") || Try("LOG") || Try("SETERROR") ? true : throw Unexpected("NOWAIT"));
                return new RaiseStatement([.. parts.Select(Value)]);
            }
            case "WAITFOR":
                if (!Try("DELAY")) throw Err.Unsupported("WAITFOR " + Current.Text, position);
                return new WaitStatement(Value(ParseExpr()));
            default: return TSqlCall();
        }

        List<Statement> Block(string? kind)
        {
            var body = new List<Statement>();
            while (true)
            {
                while (TrySymbol(";")) { }
                if (Try("END")) break;
                if (Current.Kind == TokenKind.End || IsSymbol("GO")) throw Unexpected("END");
                body.Add(TSqlOne());
            }
            if (kind != null) Expect(kind);
            return body;
        }
    }

    private Statement TSqlTransaction()
    {
        var word = _tokens[_i++].Text;
        var named = Try("TRANSACTION") || Try("TRAN");
        if (!named) Try("WORK");
        string? name = null;
        if (named && IsVariable) throw Err.Unsupported("A variable as the name of a transaction", Current.Start);
        if (named && IsName && !StartsTSqlStatement) name = Name();
        if (Is("WITH") && IsSymbolAt(1, "(")) { _i++; SkipParentheses(); }
        else if (Try("WITH", "MARK")) { if (Current.Kind == TokenKind.String) _i++; }
        if (word == "SAVE") return new TransactionStatement(TxAction.Savepoint, name ?? throw Unexpected("a name"), null);
        return new TransactionStatement(word switch { "BEGIN" => TxAction.Begin, "COMMIT" => TxAction.Commit, _ => TxAction.Rollback }, name, null);
    }

    private Statement TSqlDeclare()
    {
        var parts = Separated<Statement>(() =>
        {
            if (!IsVariable) throw IsAt(1, "CURSOR") || IsAt(1, "INSENSITIVE") || IsAt(1, "SCROLL") ? Err.Unsupported("A cursor", Current.Start) : Unexpected("a variable");
            var t = _tokens[_i++];
            Try("AS");
            if (Try("TABLE"))
            {
                var (columns, constraints) = TableElements();
                return new CreateTableStatement(new ObjectName(null, "@" + t.Text), columns, constraints, true) { Temporary = true };
            }
            if (Is("CURSOR")) throw Err.Unsupported("A cursor", Current.Start);
            var type = TSqlVariableType();
            // The value does not see the variable itself
            var value = TrySymbol("=") ? ParseExpr() : null;
            var slot = Declare(t.Text, type, t.Start);
            return value == null ? new NoStatement() : new AssignStatement(slot, Value(Into(slot, "", value)));
        });
        return parts.Count == 1 ? parts[0] : new BlockStatement(parts);
    }

    // VARCHAR without a length is one character here, unlike in a column of EF Core
    private SqlType TSqlVariableType()
    {
        // Whatever value comes first
        if (Try("SQL_VARIANT")) return SqlType.Null;
        var first = _i;
        var type = ParseType();
        return _i == first + 1 && type is { Code: SqlTypeCode.VarChar or SqlTypeCode.VarBinary, Length: < 0 } && _tokens[first].Text.ToUpperInvariant() is "VARCHAR" or "NVARCHAR" or "VARBINARY" ? type with { Length = 1 } : type;
    }

    private AssignStatement TSqlAssign()
    {
        var slot = Target();
        var op = AssignmentOp(0) ?? throw Unexpected("'='");
        _i++;
        return new AssignStatement(slot, Value(Into(slot, op, ParseExpr())));
    }

    // SELECT @a = x, @b = y: each row gives its values in turn, so that they can add up
    private SelectItem? TSqlAssignment()
    {
        if (!IsVariable || AssignmentOp(1) is not { } op) return null;
        var position = Current.Start;
        var slot = Target();
        _i++;
        _procedural = true;
        return new SelectItem(new AssignExpr(slot, Into(slot, op, ParseExpr())) { Pos = position }, "", false, null, position);
    }

    // ---- EXEC

    private Statement TSqlCall()
    {
        var position = Current.Start;
        if (TrySymbol("("))
        {
            var text = Value(ParseExpr());
            ExpectSymbol(")");
            if (Is("AT")) throw Err.Unsupported("EXEC ... AT", Current.Start);
            return new CallStatement(null, text, [], -1) { Pos = position };
        }
        var result = -1;
        if (IsVariable && IsSymbolAt(1, "=")) { result = Target(); _i++; }
        ObjectName? name = null;
        QueryStatement? variable = null;
        if (IsVariable) variable = Value(new ParamExpr(TSqlVariable(_tokens[_i++])));
        else name = QualifiedName("a procedure name");
        if (TrySymbol(";")) { if (Current.Kind == TokenKind.Number) _i++; else _i--; }
        var arguments = new List<Argument>();
        if (Current.Kind != TokenKind.End && !IsSymbol(";") && !StartsTSqlStatement && !Is("WITH"))
        {
            do
            {
                string? given = null;
                if (IsVariable && IsSymbolAt(1, "=")) { given = Current.Text; _i += 2; }
                else if (arguments.Count > 0 && arguments[^1].Name != null) throw Err.Syntax("After an argument with a name, all others need one too.", Current.Start);
                if (Try("DEFAULT")) { arguments.Add(new Argument(given, null, -1)); continue; }
                var slot = -1;
                var token = Current;
                Expr e;
                // A word is a string
                if (IsName && !IsSymbolAt(1, "(") && Current.Text != "NULL" && !Current.Text.StartsWith("@@")) { var word = NameOf(_tokens[_i++]); e = new LiteralExpr(SqlValue.Str(word), new SqlType(SqlTypeCode.VarChar, word.Length)); }
                else e = ParseAdditive();
                if (Try("OUTPUT") || Try("OUT"))
                {
                    if (e is not ParamExpr p) throw Err.Syntax("Only a variable takes what OUTPUT gives.", token.Start);
                    _assigned.Add(slot = p.Index);
                }
                arguments.Add(new Argument(given, Value(e), slot));
            } while (TrySymbol(","));
        }
        if (Try("WITH")) { if (Is("RESULT")) throw Err.Unsupported("WITH RESULT SETS", Current.Start); Expect("RECOMPILE"); }
        return new CallStatement(name, variable, arguments, result) { Pos = position, NamesProcedure = variable != null };
    }

    // ---- Procedures

    // The body is read when it is needed, but mistakes in it show now
    private CreateProcedureStatement TSqlCreateProcedure(int position)
    {
        if (_i != _batch) throw Err.Syntax("CREATE PROCEDURE must be the first statement of its batch.", position);
        var replace = Try("ALTER");
        if (!replace) { _i++; if (Try("OR")) { _i++; replace = true; } }
        var exists = replace && _tokens[_batch].Text == "ALTER";
        _i++;
        var name = QualifiedName("a procedure name");
        while (Current.Kind != TokenKind.End && !IsSymbol("GO")) _i++;
        _writes = true;
        var text = _sql[position..Previous.End];
        // As SQL Server keeps it
        if (exists) text = "CREATE" + text[5..];
        else if (replace) text = "CREATE  " + _sql[_tokens[_batch + 2].End..Previous.End];
        try { ParseProcedure(text, _dialect); }
        catch (DnpDbException ex) when (ex.Position >= 0) { throw Err.Make(ex.SqlState, ex.Message, ex.Position + Previous.End - text.Length); }
        return new CreateProcedureStatement(name, text, replace, exists);
    }

    public static Procedure ParseProcedure(string sql, Dialect dialect)
    {
        var p = new Parser(sql, dialect, false) { _closed = true };
        if (!p.Try("ALTER")) { p.Expect("CREATE"); if (p.Try("OR")) p.Expect("ALTER"); }
        if (!p.Try("PROC")) p.Expect("PROCEDURE");
        p.QualifiedName("a procedure name");
        if (p.TrySymbol(";")) p.Whole();
        var parentheses = p.TrySymbol("(");
        var parameters = p.IsVariable ? p.ProcedureParameters() : [];
        if (parentheses) p.ExpectSymbol(")");
        if (p.Try("WITH"))
            p.Separated(() =>
            {
                if (p.Try("EXECUTE", "AS") || p.Try("EXEC", "AS")) { p._i++; return true; }
                return p.Try("RECOMPILE") || p.Try("ENCRYPTION") || p.Try("SCHEMABINDING") ? true : throw p.Unexpected("RECOMPILE");
            });
        if (p.Is("FOR")) throw Err.Unsupported("FOR REPLICATION", p.Current.Start);
        p.Expect("AS");
        return p.Body(parameters);
    }

    /// <summary>Statements in a string, with the parameters that sp_executesql declares for them.</summary>
    public static Procedure ParseDynamic(string sql, string? declarations, Dialect dialect)
    {
        var names = new Parser(declarations ?? "", dialect, false);
        var parameters = names.Current.Kind == TokenKind.End ? [] : names.ProcedureParameters();
        if (names.Current.Kind != TokenKind.End) throw names.Unexpected("','");
        var p = new Parser(sql, dialect, false) { _closed = true };
        foreach (var x in parameters) p.Declare(x.Name, x.Type, -1);
        return p.Body(parameters);
    }

    private Procedure Body(List<ProcedureParameter> parameters)
    {
        var batch = TSqlBatch();
        if (Current.Kind != TokenKind.End) throw Unexpected();
        return new Procedure(parameters, batch, _parameters.Count);
    }

    private List<ProcedureParameter> ProcedureParameters() => Separated(() =>
    {
        if (!IsVariable) throw Unexpected("a parameter");
        var t = _tokens[_i++];
        Try("AS");
        var type = TSqlVariableType();
        if (Try("VARYING")) throw Err.Unsupported("A cursor", Previous.Start);
        if (Try("NOT")) Expect("NULL");
        else Try("NULL");
        QueryStatement? value = null;
        if (TrySymbol("="))
        {
            if (Current.Kind == TokenKind.Word && !Is("NULL")) { var word = NameOf(_tokens[_i++]); value = Value(new LiteralExpr(SqlValue.Str(word), new SqlType(SqlTypeCode.VarChar, word.Length))); }
            else value = Value(ParseAdditive());
        }
        var output = Try("OUTPUT") || Try("OUT");
        if (Is("READONLY")) throw Err.Unsupported("A table as a parameter", Current.Start);
        return new ProcedureParameter(t.Text, Declare(t.Text, type, t.Start), type, value, output);
    });
}
