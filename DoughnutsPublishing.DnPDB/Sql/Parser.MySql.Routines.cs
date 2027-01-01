namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>Procedures, functions and triggers of MySQL, and the statements that they have.</summary>
internal sealed partial class Parser
{
    /// <summary>What a block of a program sees.</summary>
    private sealed class MyScope(MyScope? parent, string? label, bool repeats)
    {
        public MyScope? Parent => parent;
        public string? Label => label;
        public bool Repeats => repeats;
        /// <summary>Whether it is a handler, from which no jump leads out.</summary>
        public bool Ends { get; init; }
        public Dictionary<string, int> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, MyCondition> Conditions { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, (int Number, QueryStatement Query)> Cursors { get; } = new(StringComparer.OrdinalIgnoreCase);

        public T? Find<T>(Func<MyScope, Dictionary<string, T>> of, string name) where T : struct
        {
            for (var s = this; s != null; s = s.Parent) if (of(s).TryGetValue(name, out var found)) return found;
            return null;
        }
    }

    /// <summary>The program that is being read.</summary>
    private sealed class MyMaking(char kind)
    {
        public char Kind => kind;
        public MyScope Scope = new(null, null, false);
        public List<PlVariable> Variables { get; } = [];
        public List<MyRowColumn> Row { get; } = [];
        public HashSet<(char, ObjectName)> Called { get; } = [];
        public int Cursors;
        public bool Returns, Writes;
        public TriggerTime Time;
        public TriggerEvent Event;

        public int Add(string name, SqlType type)
        {
            Variables.Add(new PlVariable(name, type));
            return Variables.Count - 1;
        }
    }

    private MyMaking? _making;

    public static MyProgram ParseProgram(string sql, Dialect dialect)
    {
        if (sql.StartsWith("/*m:")) dialect = dialect.With((LexModes)(sql[4] - '0'));
        var p = new Parser(sql, dialect, false);
        var program = p.MyProgramOf(p._tokens[p._i++].Text, out _);
        return p.Current.Kind == TokenKind.End ? program : throw p.Unexpected();
    }

    private static DnpDbException My(int number, string state, string message, int position) => Err.Make(state, message, position).As(number);

    private bool IsProgram => Is("PROCEDURE") || Is("FUNCTION") || Is("TRIGGER");

    private CreateProgramStatement MyCreateProgram()
    {
        if (_making != null) throw My(1303, "2F003", $"Can't create a {Current.Text} from within another stored routine.", Current.Start);
        var first = _i;
        var program = MyProgramOf(_tokens[_i++].Text, out var exists);
        return new CreateProgramStatement(program, Slice(first), exists);
    }

    private MyProgram MyProgramOf(string word, out bool exists)
    {
        exists = IfNotExists();
        var position = Current.Start;
        var name = QualifiedName("a name");
        var kind = word == "PROCEDURE" ? MyProgram.Procedure : word == "FUNCTION" ? MyProgram.Function : MyProgram.Trigger;
        var m = _making = new MyMaking(kind);
        try
        {
            var made = new MyProgram(name, kind, new NoStatement(), "");
            if (kind == MyProgram.Trigger)
            {
                m.Time = Try("BEFORE") ? TriggerTime.Before : Try("AFTER") ? TriggerTime.After : throw Unexpected("BEFORE or AFTER");
                m.Event = Try("INSERT") ? TriggerEvent.Insert : Try("UPDATE") ? TriggerEvent.Update : Try("DELETE") ? TriggerEvent.Delete : throw Unexpected("INSERT, UPDATE or DELETE");
                Expect("ON");
                var table = QualifiedName("a table name");
                Expect("FOR");
                Expect("EACH");
                Expect("ROW");
                made = made with { Table = table, Time = m.Time, Event = m.Event };
                if (Is("FOLLOWS") || Is("PRECEDES")) { var before = _tokens[_i++].Text == "PRECEDES"; made = made with { Place = (Name("a trigger name"), before) }; }
            }
            else made = MyHead(made, m);
            var first = _i;
            var body = MyPart();
            if (kind == MyProgram.Function && !m.Returns) throw My(1320, "42000", $"No RETURN found in FUNCTION {name}.", position);
            return made with
            {
                Body = body, BodyText = _sql[_tokens[first].Start.._tokens[_i - 1].End], Variables = [.. m.Variables], Cursors = m.Cursors, Called = [.. m.Called], Writes = m.Writes, Row = [.. m.Row]
            };
        }
        finally { _making = null; }
    }

    private MyProgram MyHead(MyProgram made, MyMaking m)
    {
        ExpectSymbol("(");
        var first = _i;
        var parameters = new List<MyParameter>();
        if (!IsSymbol(")"))
            do
            {
                var mode = ParameterMode.In;
                if (m.Kind == MyProgram.Procedure && !Try("IN")) mode = Try("OUT") ? ParameterMode.Out : Try("INOUT") ? ParameterMode.InOut : mode;
                var position = Current.Start;
                var name = Name("a parameter name");
                var type = MyVariableType();
                if (!m.Scope.Variables.TryAdd(name, m.Add(name, type))) throw My(1330, "42000", $"Duplicate parameter: {name}.", position);
                parameters.Add(new MyParameter(name, type, mode));
            } while (TrySymbol(","));
        var text = _i > first ? _sql[_tokens[first].Start.._tokens[_i - 1].End] : "";
        ExpectSymbol(")");
        made = made with { Parameters = [.. parameters], ParameterText = text };
        if (m.Kind == MyProgram.Function) { Expect("RETURNS"); made = made with { Returns = MyVariableType() }; }
        while (true)
        {
            if (Try("DETERMINISTIC")) made = made with { Deterministic = true };
            else if (TryWords("NOT", "DETERMINISTIC")) made = made with { Deterministic = false };
            else if (MyTrait() is not { } trait) return made;
            else made = made with { Comment = trait.Comment ?? made.Comment, Access = trait.Access ?? made.Access, AsInvoker = trait.AsInvoker ?? made.AsInvoker };
        }
    }

    // What ALTER can change, too
    private (string? Comment, string? Access, bool? AsInvoker)? MyTrait()
    {
        if (Try("COMMENT")) return (MyString(), null, null);
        if (Try("LANGUAGE")) return Try("SQL") ? (null, null, null) : throw Err.Unsupported("A program in another language than SQL", Previous.Start);
        if (TryWords("CONTAINS", "SQL")) return (null, "CONTAINS SQL", null);
        if (TryWords("NO", "SQL")) return (null, "NO SQL", null);
        if (TryWords("READS", "SQL", "DATA")) return (null, "READS SQL DATA", null);
        if (TryWords("MODIFIES", "SQL", "DATA")) return (null, "MODIFIES SQL DATA", null);
        if (TryWords("SQL", "SECURITY", "DEFINER")) return (null, null, false);
        if (TryWords("SQL", "SECURITY", "INVOKER")) return (null, null, true);
        return null;
    }

    private AlterProgramStatement MyAlterProgram()
    {
        var kind = _tokens[_i++].Text == "PROCEDURE" ? MyProgram.Procedure : MyProgram.Function;
        var s = new AlterProgramStatement(kind, QualifiedName("a name"), null, null, null);
        while (MyTrait() is { } trait) s = s with { Comment = trait.Comment ?? s.Comment, Access = trait.Access ?? s.Access, AsInvoker = trait.AsInvoker ?? s.AsInvoker };
        return s;
    }

    // A variable of the type TIMESTAMP holds the time of the session's zone
    private SqlType MyVariableType()
    {
        var type = MySqlType();
        var (variant, _) = Collation(false);
        if (variant != Variant.None) type = type with { Variant = variant };
        return type.Code == SqlTypeCode.TimestampTz ? type with { Code = SqlTypeCode.Timestamp } : type;
    }

    // ---- Names

    // A variable, or a column of NEW and OLD; -1 for anything else
    private int MyVariable(bool assigned = false)
    {
        if (_making is not { } m || Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) return -1;
        var name = NameOf(Current);
        if (!IsSymbolAt(1, "."))
        {
            if (!IsName || IsSymbolAt(1, "(") || m.Scope.Find(s => s.Variables, name) is not { } slot) return -1;
            _i++;
            return slot;
        }
        var row = name.ToUpperInvariant();
        if (m.Kind != MyProgram.Trigger || row is not ("NEW" or "OLD") || Peek(2).Kind is not (TokenKind.Word or TokenKind.Quoted)) return -1;
        var position = Current.Start;
        var isNew = row == "NEW";
        if (m.Event == (isNew ? TriggerEvent.Delete : TriggerEvent.Insert)) throw My(1363, "HY000", $"There is no {row} row in on {m.Event.ToString().ToUpperInvariant()} trigger.", position);
        if (assigned && (!isNew || m.Time == TriggerTime.After)) throw My(1362, "HY000", $"Updating of {row} row is not allowed in {(isNew ? "after " : "")}trigger.", position);
        _i += 3;
        var column = NameOf(Previous);
        var at = m.Row.FindIndex(r => r.New == isNew && r.Column.Equals(column, StringComparison.OrdinalIgnoreCase));
        if (at < 0) { at = m.Row.Count; m.Row.Add(new MyRowColumn(m.Add($"{row}.{column}", SqlType.Null), isNew, column, false)); }
        if (assigned) m.Row[at] = m.Row[at] with { Assigned = true };
        return m.Row[at].Slot;
    }

    private ParamExpr? MyVariableValue()
    {
        var position = Current.Start;
        return MyVariable() is >= 0 and var slot ? new ParamExpr(slot) { Pos = position } : null;
    }

    // Where a value goes: a variable of the program or the session
    private int MyTarget()
    {
        if (Current is { Kind: TokenKind.Parameter, Text.Length: > 0 } t) { _i++; return MyParameter(t); }
        if (MyVariable(true) is >= 0 and var slot) return slot;
        throw My(1327, "42000", $"Undeclared variable: {Name("a variable")}.", Previous.Start);
    }

    private int MySlotOf(string name, int position) => name[0] == '@' ? MyParameter(new Token(TokenKind.Parameter, name[1..], position, position))
        : _making!.Scope.Find(s => s.Variables, name) ?? throw My(1327, "42000", $"Undeclared variable: {name}.", position);

    // ---- Statements

    private QueryStatement MyValue()
    {
        var (writes, assigns) = (_writes, _assigns);
        _writes = _assigns = false;
        var value = Asking(ParseExpr());
        (_writes, _assigns) = (writes, assigns);
        return value;
    }

    private List<Statement> MyParts(Func<bool> ends)
    {
        var parts = new List<Statement>();
        while (!ends())
        {
            parts.Add(MyPart());
            ExpectSymbol(";");
        }
        return parts;
    }

    private List<Statement> MySome(Func<bool> ends) => MyParts(ends) is { Count: > 0 } some ? some : throw Unexpected("a statement");

    private void MyEnd(string word, string? label)
    {
        Expect("END");
        if (word.Length > 0) Expect(word);
        if (Current.Kind is TokenKind.Word or TokenKind.Quoted && !IsReserved(Current.Text) && !NameOf(Current).Equals(label, StringComparison.OrdinalIgnoreCase))
            throw My(1310, "42000", $"End-label {NameOf(Current)} without match.", Current.Start);
        if (label != null && Current.Kind is TokenKind.Word or TokenKind.Quoted) _i++;
    }

    private T Within<T>(MyScope scope, Func<T> read)
    {
        var before = _making!.Scope;
        _making.Scope = scope;
        try { return read(); }
        finally { _making.Scope = before; }
    }

    // A statement of a program
    private Statement MyPart()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var m = _making!;
        var t = Current;
        string? label = null;
        if (t.Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(1, ":"))
        {
            label = Name("a label");
            _i++;
            for (var s = m.Scope; s != null; s = s.Ends ? null : s.Parent) if (label.Equals(s.Label, StringComparison.OrdinalIgnoreCase)) throw My(1309, "42000", $"Redefining label {label}.", t.Start);
            t = Current;
            if (!Is("BEGIN") && !Is("LOOP") && !Is("WHILE") && !Is("REPEAT")) throw Unexpected("BEGIN, LOOP, WHILE or REPEAT");
        }
        if (t.Kind == TokenKind.Word) switch (t.Text)
        {
            case "BEGIN": _i++; return MyBlockOf(label);
            case "LOOP": _i++; return Loop(null);
            case "WHILE":
            {
                _i++;
                var condition = MyValue();
                Expect("DO");
                return Loop(condition);
            }
            case "REPEAT":
            {
                _i++;
                var body = Within(new MyScope(m.Scope, label, true), () => MySome(() => Is("UNTIL")));
                _i++;
                var until = MyValue();
                MyEnd("REPEAT", label);
                return new MyLoop(label, null, body, until);
            }
            case "IF": return MyIfOf();
            case "CASE": return MyCase();
            case "LEAVE" or "ITERATE":
            {
                _i++;
                var name = Name("a label");
                for (var s = m.Scope; s != null; s = s.Ends ? null : s.Parent)
                    if (name.Equals(s.Label, StringComparison.OrdinalIgnoreCase) && (t.Text == "LEAVE" || s.Repeats)) return new MyJump(s.Label!, t.Text == "ITERATE");
                throw My(1308, "42000", $"{t.Text} with no matching label: {name}.", t.Start);
            }
            case "RETURN":
                if (m.Kind != MyProgram.Function) throw My(1313, "42000", "RETURN is only allowed in a FUNCTION.", t.Start);
                _i++;
                m.Returns = true;
                return new MyReturn(MyValue());
            case "OPEN": { _i++; var (cursor, query) = MyCursor(); return new MyOpen(cursor, query); }
            case "CLOSE": _i++; return new MyClose(MyCursor().Number);
            case "FETCH":
            {
                _i++;
                if (Try("NEXT")) Expect("FROM");
                else Try("FROM");
                var cursor = MyCursor().Number;
                Expect("INTO");
                return new MyFetch(cursor, Separated(() => MyVariable() is >= 0 and var slot ? slot : throw My(1327, "42000", $"Undeclared variable: {Name("a variable")}.", Previous.Start)));
            }
            case "SET": return MySetPart();
            case "DECLARE": throw Err.Syntax("DECLARE has to stand at the beginning of a block.", t.Start);
            case "USE" or "LOCK" or "UNLOCK": throw My(1314, "0A000", $"{t.Text} is not allowed in stored procedures.", t.Start);
        }
        (_writes, _assigns, _into) = (false, false, null);
        Statement made;
        try { made = ParseStatement(); }
        finally { _into = null; }
        made = made with { Writes = _writes, Assigns = _assigns, Text = _sql[t.Start..Previous.End] };
        m.Writes |= _writes;
        if (made is SelectIntoStatement into) return new MyInto(into.Query with { Writes = made.Writes, Assigns = made.Assigns, Text = made.Text }, into.Variables.ConvertAll(v => MySlotOf(v, t.Start)));
        if (m.Kind != MyProgram.Procedure) MyRefuse(made, m.Kind, t.Start);
        return made;

        MyLoop Loop(QueryStatement? condition)
        {
            var body = Within(new MyScope(m.Scope, label, true), () => MySome(() => Is("END")));
            MyEnd(condition == null ? "LOOP" : "WHILE", label);
            return new MyLoop(label, condition, body, null);
        }
    }

    /// <summary>Whether a statement ends the transaction.</summary>
    public static bool EndsMy(Statement s) => s is TransactionStatement { Action: TxAction.Begin or TxAction.Commit or TxAction.Rollback }
        || s.Writes && s is not (QueryStatement or ChangeStatement or MyStep or CreateTableStatement { OwnSession: true } or DropStatement { OnlyTemporary: true });

    private static void MyRefuse(Statement s, char kind, int position)
    {
        if (s is QueryStatement or ExplainStatement) throw NoRowsMy(kind == MyProgram.Trigger, position);
        if (EndsMy(s)) throw NoCommitMy(position);
        if (s is MyPrepare or MyExecute or MyDeallocate) throw NoDynamicMy(position);
    }

    public static DnpDbException NoRowsMy(bool trigger, int position = -1) => My(1415, "0A000", $"Not allowed to return a result set from a {(trigger ? "trigger" : "function")}.", position);
    public static DnpDbException NoCommitMy(int position = -1) => My(1422, "HY000", "Explicit or implicit commit is not allowed in stored function or trigger.", position);
    public static DnpDbException NoDynamicMy(int position = -1) => My(1336, "0A000", "Dynamic SQL is not allowed in stored function or trigger.", position);

    private (int Number, QueryStatement Query) MyCursor()
    {
        var position = Current.Start;
        var name = Name("a cursor name");
        return _making!.Scope.Find(s => s.Cursors, name) ?? throw My(1324, "42000", $"Undefined CURSOR: {name}.", position);
    }

    private MyBlock MyBlockOf(string? label)
    {
        var m = _making!;
        // ATOMIC is of no use, but NOT ATOMIC is what others write
        return Within(new MyScope(m.Scope, label, false), () =>
        {
            var scope = m.Scope;
            var variables = new List<(int[], QueryStatement?)>();
            var cursors = new List<int>();
            var handlers = new List<MyHandler>();
            var known = new HashSet<MyCondition>();
            while (Is("DECLARE"))
            {
                var position = Current.Start;
                _i++;
                if (Is("EXIT") || Is("CONTINUE"))
                {
                    var exits = _tokens[_i++].Text == "EXIT";
                    Expect("HANDLER");
                    Expect("FOR");
                    var conditions = Separated(MyConditionOf);
                    foreach (var c in conditions) if (!known.Add(c)) throw My(1413, "42000", "Duplicate handler declared in the same block.", position);
                    handlers.Add(new MyHandler(exits, conditions, Within(new MyScope(scope, null, false) { Ends = true }, MyPart)));
                }
                else
                {
                    var names = new List<string>();
                    do names.Add(Name("a variable name")); while (TrySymbol(","));
                    if (Try("CONDITION"))
                    {
                        Before(position, cursors.Count == 0);
                        Expect("FOR");
                        var condition = Is("SQLSTATE") || Current.Kind == TokenKind.Number ? MyConditionOf() : throw Unexpected("SQLSTATE or a number");
                        if (!scope.Conditions.TryAdd(names[0], condition)) throw My(1332, "42000", $"Duplicate condition: {names[0]}.", position);
                    }
                    else if (Try("CURSOR"))
                    {
                        if (handlers.Count > 0) throw My(1338, "42000", "Cursor declaration after handler declaration.", position);
                        Expect("FOR");
                        (_writes, _assigns, _into) = (false, false, null);
                        var start = Current.Start;
                        var query = new QueryStatement(ParseQueryExpression()) { Writes = _writes, Assigns = _assigns, Text = _sql[start..Previous.End] };
                        if (_into != null) throw My(1323, "42000", "Cursor SELECT must not have INTO.", position);
                        m.Writes |= _writes;
                        if (!scope.Cursors.TryAdd(names[0], (m.Cursors, query))) throw My(1333, "42000", $"Duplicate cursor: {names[0]}.", position);
                        cursors.Add(m.Cursors++);
                    }
                    else
                    {
                        Before(position, cursors.Count == 0);
                        var type = MyVariableType();
                        var value = Try("DEFAULT") ? MyValue() : null;
                        var slots = names.ConvertAll(n => m.Add(n, type));
                        for (var i = 0; i < names.Count; i++) if (!scope.Variables.TryAdd(names[i], slots[i])) throw My(1331, "42000", $"Duplicate variable: {names[i]}.", position);
                        variables.Add(([.. slots], value));
                    }
                }
                ExpectSymbol(";");
            }
            var body = MyParts(() => Is("END"));
            MyEnd("", label);
            return new MyBlock(label, variables, cursors, handlers, body);

            void Before(int position, bool noCursors) { if (!noCursors || handlers.Count > 0) throw My(1337, "42000", "Variable or condition declaration after cursor or handler declaration.", position); }
        });
    }

    private MyCondition MyConditionOf()
    {
        var position = Current.Start;
        if (Try("SQLWARNING")) return new MyCondition(0, null, 'w');
        if (Try("SQLEXCEPTION")) return new MyCondition(0, null, 'e');
        if (TryWords("NOT", "FOUND")) return new MyCondition(0, null, 'n');
        if (Is("SQLSTATE")) return new MyCondition(0, MyState(), 's');
        if (Current.Kind == TokenKind.Number) return Size() is > 0 and var n ? new MyCondition(n, null, '#') : throw My(1417, "HY000", "Incorrect CONDITION value: '0'.", position);
        return MyNamed();
    }

    private MyCondition MyNamed()
    {
        var position = Current.Start;
        var name = Name("a condition");
        MyCondition? found = null;
        for (var s = _making?.Scope; s != null && found == null; s = s.Parent) s.Conditions.TryGetValue(name, out found);
        return found ?? throw My(1319, "42000", $"Undefined CONDITION: {name}.", position);
    }

    // SQLSTATE [VALUE] '45000'
    private string MyState()
    {
        Expect("SQLSTATE");
        Try("VALUE");
        var position = Current.Start;
        var state = MyString();
        return state.Length == 5 && state.All(char.IsAsciiLetterOrDigit) && !state.StartsWith("00") ? state : throw My(1407, "42000", $"Bad SQLSTATE: '{state}'.", position);
    }

    private MyIf MyIfOf()
    {
        var branches = new List<(QueryStatement, List<Statement>)>();
        do
        {
            _i++;
            var condition = MyValue();
            Expect("THEN");
            branches.Add((condition, MySome(() => Is("ELSEIF") || Is("ELSE") || Is("END"))));
        } while (Is("ELSEIF"));
        var other = Try("ELSE") ? MySome(() => Is("END")) : null;
        MyEnd("IF", null);
        return new MyIf(branches, other);
    }

    private MyIf MyCase()
    {
        var position = _tokens[_i++].Start;
        (int, QueryStatement)? operand = null;
        if (!Is("WHEN")) { var value = MyValue(); operand = (_making!.Add("CASE", SqlType.Null), value); }
        var branches = new List<(QueryStatement, List<Statement>)>();
        while (Try("WHEN"))
        {
            QueryStatement condition;
            if (operand is { } o)
            {
                var assigns = _assigns;
                _assigns = false;
                condition = Asking(new BinaryExpr(BinOp.Eq, new ParamExpr(o.Item1) { Pos = position }, ParseExpr()) { Pos = position });
                _assigns = assigns;
            }
            else condition = MyValue();
            Expect("THEN");
            branches.Add((condition, MySome(() => Is("WHEN") || Is("ELSE") || Is("END"))));
        }
        if (branches.Count == 0) throw Unexpected("WHEN");
        var other = Try("ELSE") ? MySome(() => Is("END")) : null;
        MyEnd("CASE", null);
        return new MyIf(branches, other) { Complete = true, Operand = operand };
    }

    // SET of variables, columns of NEW, and settings
    private Statement MySetPart()
    {
        var first = _i++;
        var ahead = Is("GLOBAL") || Is("SESSION") || Is("LOCAL") || Is("PERSIST") ? 1 : 0;
        if (Is("PASSWORD") || Is("ROLE") || Is("RESOURCE") || IsAt(ahead, "TRANSACTION")) return MySet();
        var parts = new List<Statement>();
        var settings = new List<(string, bool, QueryStatement?)>();
        do
        {
            var slot = MyVariable(true);
            if (slot < 0)
            {
                var position = Current.Start;
                _assigns = false;
                var setting = MySetting();
                if (!setting.Item2 && setting.Item1 is not ("names" or "")) Session.SettingType(setting.Item1, position);
                settings.Add(setting);
                Flush();
                continue;
            }
            if (!TrySymbol(":=")) ExpectSymbol("=");
            parts.Add(new MyAssign(slot, MyValue()));
        } while (TrySymbol(","));
        return parts.Count == 1 ? parts[0] : new MyBoth(parts);

        // In a program, each item sees those before it
        void Flush()
        {
            if (settings.Count > 0) parts.Add(new SettingsStatement([.. settings]) { Text = _sql[_tokens[first].Start..Previous.End] });
            settings.Clear();
        }
    }

    // ---- What clients can send, too

    private Statement? MyStepOf()
    {
        var t = Current;
        switch (t.Text)
        {
            case "CALL":
            {
                _i++;
                var result = -1;
                // How the command of a function is written here
                if (Current is { Kind: TokenKind.Parameter, Text.Length: > 0 } given) { _i++; ExpectSymbol(":="); result = MyParameter(given); }
                var name = QualifiedName("the name of a procedure");
                var arguments = new List<(string?, QueryStatement, int)>();
                if (TrySymbol("("))
                {
                    if (!IsSymbol(")"))
                        do
                        {
                            string? called = null;
                            if (Current.Kind == TokenKind.Quoted && IsSymbolAt(1, "=") && IsSymbolAt(2, ">")) { called = Name(); _i += 2; }
                            var value = MyValue();
                            arguments.Add((called, value, value.Query.Body is SelectBody { Items: [{ E: ParamExpr p }] } ? Given(p.Index) : -1));
                        } while (TrySymbol(","));
                    ExpectSymbol(")");
                }
                _making?.Called.Add((MyProgram.Procedure, name));
                return new MyCallStatement(name, arguments, result);
            }
            case "SIGNAL" or "RESIGNAL": _i++; return MySignalOf(t.Text == "RESIGNAL");
            case "GET":
            {
                _i++;
                var stacked = Try("STACKED");
                if (!stacked) Try("CURRENT");
                Expect("DIAGNOSTICS");
                QueryStatement? condition = null;
                if (Try("CONDITION")) condition = MyValueOf(MySimple());
                return new MyDiagnostics(stacked, condition, Separated(() =>
                {
                    var slot = MyTarget();
                    ExpectSymbol("=");
                    var position = Current.Start;
                    var item = Current.Kind == TokenKind.Word ? _tokens[_i++].Text : throw Unexpected("what to get");
                    if (condition == null ? item is not ("NUMBER" or "ROW_COUNT") : item is not ("RETURNED_SQLSTATE" or "MYSQL_ERRNO" or "MESSAGE_TEXT") && !Signalled.Contains(item)) throw Err.Syntax($"Unexpected {item}.", position);
                    return (slot, item);
                }));
            }
            case "PREPARE":
            {
                _i++;
                var name = Name("a name");
                Expect("FROM");
                if (Current.Kind == TokenKind.String) return new MyPrepare(name, _tokens[_i++].Text, -1);
                if (Current is not { Kind: TokenKind.Parameter, Text.Length: > 0 } text) throw Unexpected("a text or a variable");
                _i++;
                return new MyPrepare(name, null, MyParameter(text));
            }
            case "EXECUTE":
            {
                _i++;
                var name = Name("a name");
                return new MyExecute(name, !Try("USING") ? [] : Separated(() => Current is { Kind: TokenKind.Parameter, Text.Length: > 0 } v && ++_i > 0 ? MyParameter(v) : throw Unexpected("a variable of the session")));
            }
            case "DEALLOCATE" or "DROP" when IsAt(1, "PREPARE"): _i += 2; return new MyDeallocate(Name("a name"));
        }
        return null;

        // Only a trigger that comes before can change the new row
        int Given(int slot)
        {
            if (_making is not { Kind: MyProgram.Trigger } m || m.Row.FindIndex(r => r.Slot == slot) is not (>= 0 and var at)) return slot;
            if (!m.Row[at].New || m.Time == TriggerTime.After) return -1;
            m.Row[at] = m.Row[at] with { Assigned = true };
            return slot;
        }
    }

    private static QueryStatement MyValueOf(Expr e) => new(new Query(new SelectBody { Items = [new SelectItem(e, "value", false, null, e.Pos)], From = [] }));

    private static HashSet<string> Signalled => Signalled_.All;
    private static class Signalled_
    {
        public static readonly HashSet<string> All =
        [
            "CLASS_ORIGIN", "SUBCLASS_ORIGIN", "MESSAGE_TEXT", "MYSQL_ERRNO", "CONSTRAINT_CATALOG", "CONSTRAINT_SCHEMA", "CONSTRAINT_NAME", "CATALOG_NAME", "SCHEMA_NAME", "TABLE_NAME", "COLUMN_NAME", "CURSOR_NAME"
        ];
    }

    private MySignal MySignalOf(bool again)
    {
        string? state = null;
        if (Is("SQLSTATE")) state = MyState();
        else if (!again || Current.Kind is TokenKind.Word or TokenKind.Quoted && !Is("SET"))
        {
            var position = Current.Start;
            state = MyNamed().State ?? throw My(1646, "HY000", "SIGNAL/RESIGNAL can only use a CONDITION defined with SQLSTATE.", position);
        }
        var items = new List<(string, QueryStatement)>();
        if (!Try("SET")) return new MySignal(again, state, items);
        do
        {
            var position = Current.Start;
            var item = Current.Kind == TokenKind.Word && Signalled.Contains(Current.Text) ? _tokens[_i++].Text : throw Unexpected("MESSAGE_TEXT, MYSQL_ERRNO or another item");
            if (items.Exists(i => i.Item1 == item)) throw My(1641, "42000", $"Duplicate condition information item '{item}'.", position);
            ExpectSymbol("=");
            items.Add((item, MyValue()));
        } while (TrySymbol(","));
        return new MySignal(again, state, items);
    }
}
