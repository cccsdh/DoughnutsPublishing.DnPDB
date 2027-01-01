namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>PL/SQL: blocks, procedures, functions, triggers and packages of Oracle.</summary>
internal sealed partial class Parser
{
    /// <summary>What is being read. In a trigger, :NEW and :OLD are rows, and no parameters.</summary>
    private sealed class PsReading
    {
        public (string New, string Old)? Rows;
        public List<Expr>? Into;
        public bool Bulk;
        /// <summary>Whether a statement of SQL is being read, where other words are reserved.</summary>
        public bool InSql;
    }

    private static HashSet<string> PlSqlReserved => PlSqlReserved_.All;
    private static class PlSqlReserved_
    {
        public static readonly HashSet<string> All = new(
            ("ALL ALTER AND ANY AS ASC AT BEGIN BETWEEN BY CASE CHECK CLUSTERS CLUSTER COLAUTH COLUMNS COMPRESS CONNECT CRASH CREATE CURSOR DECLARE DEFAULT DESC DISTINCT DROP ELSE END EXCEPTION EXCLUSIVE FETCH FOR FROM " +
             "FUNCTION GOTO GRANT GROUP HAVING IDENTIFIED IF IN INDEX INDEXES INSERT INTERSECT INTO IS LIKE LOCK MINUS MODE NOCOMPRESS NOT NOWAIT NULL OF ON OPTION OR ORDER OVERLAPS PROCEDURE PUBLIC RESOURCE REVOKE SELECT " +
             "SHARE SIZE START SUBTYPE TABAUTH TABLE THEN TO TYPE UNION UNIQUE UPDATE VALUES VIEW VIEWS WHEN WHERE WITH").Split(' '));
    }

    private PsReading? _ps;

    private static DnpDbException Pls(int number, string message, int position) => Err.Make("42601", $"PLS-{number:00000}: {message}", position).As(6550);

    private T InPlSql<T>(PsReading reading, Func<T> read)
    {
        var before = _ps;
        _ps = reading;
        try { return read(); }
        catch (DnpDbException ex) when (ex.SqlState == "42601" && ex.Number is not 6550 and not (>= 4080 and <= 4099) && before == null)
        {
            throw Err.Make("42601", ex.IsNumbered && ex.Number != 933 ? $"PL/SQL: ORA-{ex.Number:00000}: {ex.Message}" : $"PLS-00103: {ex.Message}", ex.Position).As(6550);
        }
        finally { _ps = before; }
    }

    /// <summary>Reads what CREATE has kept.</summary>
    public static PsUnit ParseUnit(string sql)
    {
        var p = new Parser(sql, Dialect.OracleServer, false);
        var unit = p.InPlSql(new PsReading(), p.PsUnitOf);
        while (p.TrySymbol(";")) { }
        return p.Current.Kind == TokenKind.End ? unit : throw p.Unexpected();
    }

    /// <summary>Reads the head of a function that is built in.</summary>
    public static PsHead ParseHead(string sql)
    {
        var p = new Parser(sql, Dialect.OracleServer, false);
        return p.InPlSql(new PsReading(), () => p.PsHeadOf(p._tokens[p._i++].Text == "FUNCTION"));
    }

    // ---- In a script

    private Statement? PsStatementOf()
    {
        var position = Current.Start;
        if (IsSymbol("<<") || Is("DECLARE") || Is("BEGIN"))
        {
            var block = InPlSql(new PsReading(), () => (PsBlock)PsPart());
            _writes = false;
            return new PsBlockStatement(block);
        }
        if (Is("CALL") || Is("EXEC") || Is("EXECUTE"))
        {
            _i++;
            var node = InPlSql(new PsReading(), () =>
            {
                var call = ParsePrimary();
                if (TrySymbol(":=")) return (PsNode)new PsAssign(call, ParseExpr(), position);
                return Try("INTO") ? new PsAssign(ParsePrimary(), call, position) : new PsCall(call, position);
            });
            _writes = false;
            return new PsBlockStatement(new PsBlock(null, [], [node], [], position));
        }
        return null;
    }

    // WITH FUNCTION f(...) ... SELECT f(x)
    private QueryStatement PsWith()
    {
        _i++;
        var autonomous = false;
        var routines = InPlSql(new PsReading(), () => PsDeclarations(() => !Is("FUNCTION") && !Is("PROCEDURE"), ref autonomous));
        // Another query with a name can follow without WITH
        if (!StartsQuery()) { _i--; _tokens[_i] = new Token(TokenKind.Word, "WITH", Previous.Start, Previous.End); }
        return new QueryStatement(ParseQueryExpression()) { Locals = routines };
    }

    // WHERE CURRENT OF c
    private BinaryExpr? PsCurrent()
    {
        if (_ps == null || !Is("CURRENT") || !IsAt(1, "OF")) return null;
        var position = Current.Start;
        _i += 2;
        return new BinaryExpr(BinOp.Eq, new ColumnExpr(["ROWID"]) { Pos = position }, new PsCurrentExpr(PsDotted("a cursor")) { Pos = position }) { Pos = position };
    }

    private static HashSet<string> UnitKinds => UnitKinds_.All;
    private static class UnitKinds_
    {
        public static readonly HashSet<string> All = ["PROCEDURE", "FUNCTION", "PACKAGE", "TRIGGER", "TYPE"];
    }
    private bool IsUnit => Current.Kind == TokenKind.Word && UnitKinds.Contains(Current.Text);

    // After CREATE OR REPLACE. What has an error goes to the next line with only a slash, and is kept as it is.
    private CreateUnitStatement PsCreate(bool replace)
    {
        var first = _i;
        var kind = _tokens[_i++].Text;
        if (kind is "PACKAGE" or "TYPE" && Try("BODY")) kind += " BODY";
        var exists = IfNotExists();
        var at = _i;
        var name = QualifiedName("a name");
        var parameters = _parameters.Count;
        try
        {
            _i = first;
            InPlSql(new PsReading(), PsUnitOf);
            TrySymbol(";");
        }
        catch (DnpDbException ex) when (!(ex.SqlState == "0A000" && kind.StartsWith("TYPE")))
        {
            _i = at;
            while (Current.Kind != TokenKind.End && !(Current is { Kind: TokenKind.Symbol, Text: ";" } && Current.Value.IsTrue)) _i++;
        }
        _parameters.RemoveRange(parameters, _parameters.Count - parameters);
        return new CreateUnitStatement(name, kind, Slice(first), replace, exists);
    }

    private Statement PsAlter()
    {
        var kind = _tokens[_i++].Text;
        IfExists();
        var name = QualifiedName("a name");
        if (kind == "TRIGGER" && (Is("ENABLE") || Is("DISABLE"))) return new AlterUnitStatement(name, kind, _tokens[_i++].Text == "ENABLE", null);
        if (kind == "TRIGGER" && Try("RENAME", "TO")) return new AlterUnitStatement(name, kind, null, Name());
        if (kind == "TYPE" && !Is("COMPILE")) throw Err.Unsupported("ALTER TYPE", Current.Start);
        SkipStatement();
        return new AlterUnitStatement(name, kind, null, null);
    }

    // ---- Programs of the catalog

    private PsUnit PsUnitOf()
    {
        var kind = _tokens[_i++].Text;
        switch (kind)
        {
            case "PROCEDURE" or "FUNCTION":
            {
                IfNotExists();
                if (IsSymbolAt(1, ".")) _i += 2;
                var head = PsHeadOf(kind == "FUNCTION");
                var routine = PsBodyOf(head);
                return new PsUnit(kind, head.Name) { Routine = routine };
            }
            case "TRIGGER": IfNotExists(); return PsTriggerOf();
            case "PACKAGE":
            {
                var body = Try("BODY");
                IfNotExists();
                var package = PsPackageOf(body);
                return new PsUnit(body ? "PACKAGE BODY" : kind, package.Name) { Package = package };
            }
            default:
            {
                if (Try("BODY")) throw Err.Unsupported("A type with methods", Previous.Start);
                IfNotExists();
                var type = PsObjectOf();
                return new PsUnit(kind, type.Type.Name) { Type = type };
            }
        }
    }

    private void PsRights(ref bool invoker)
    {
        if (Try("AUTHID")) { invoker = Try("CURRENT_USER"); if (!invoker) Expect("DEFINER"); }
        else if (Try("ACCESSIBLE")) { Expect("BY"); SkipParentheses(); }
        else if (Try("DEFAULT", "COLLATION")) _i++;
        else throw Unexpected("IS or AS");
    }

    private PsHead PsHeadOf(bool function)
    {
        var position = Current.Start;
        var name = Name("a name");
        var parameters = IsSymbol("(") ? PsParameters() : [];
        PsType? returns = null;
        if (function) { Expect("RETURN"); returns = PsTypeOf(true); }
        var (deterministic, pipelined, invoker) = (false, false, false);
        while (!Is("IS") && !Is("AS") && !IsSymbol(";") && Current.Kind != TokenKind.End)
        {
            if (Try("DETERMINISTIC")) deterministic = true;
            else if (Try("PIPELINED")) pipelined = true;
            else if (Try("PARALLEL_ENABLE")) { if (IsSymbol("(")) SkipParentheses(); }
            else if (Try("RESULT_CACHE")) { if (Try("RELIES_ON")) SkipParentheses(); }
            else if (Is("AGGREGATE") || Is("LANGUAGE") || Is("EXTERNAL") || Is("SQL_MACRO")) throw Err.Unsupported(Current.Text, Current.Start);
            else PsRights(ref invoker);
        }
        return new PsHead(name, function, parameters, returns, position) { Deterministic = deterministic, Pipelined = pipelined, AsInvoker = invoker };
    }

    private List<PsParameter> PsParameters()
    {
        ExpectSymbol("(");
        var all = Separated(() =>
        {
            var position = Current.Start;
            var name = Name("a parameter name");
            var mode = ParameterMode.In;
            if (Try("IN")) mode = Try("OUT") ? ParameterMode.InOut : mode;
            else if (Try("OUT")) mode = ParameterMode.Out;
            Try("NOCOPY");
            var type = PsTypeOf(true);
            return new PsParameter(name, mode, type, TrySymbol(":=") || Try("DEFAULT") ? ParseExpr() : null, position);
        });
        ExpectSymbol(")");
        return all;
    }

    // IS, the declarations and the block, or a semicolon if it is only announced
    private PsRoutine PsBodyOf(PsHead head)
    {
        if (!Try("IS")) Expect("AS");
        if (Is("LANGUAGE") || Is("EXTERNAL") || Is("MLE")) throw Err.Unsupported("A program in another language than PL/SQL", Current.Start);
        var body = PsBlockOf(null, head.Name, false, head.Pos);
        return new PsRoutine(head, body) { Autonomous = body.Autonomous };
    }

    private static HashSet<string> Unconstrained => Unconstrained_.All;
    private static class Unconstrained_
    {
        public static readonly HashSet<string> All = ["VARCHAR2", "VARCHAR", "NVARCHAR2", "CHAR", "NCHAR", "CHARACTER", "RAW", "STRING"];
    }
    private static HashSet<string> SqlTypes => SqlTypes_.All;
    private static class SqlTypes_
    {
        public static readonly HashSet<string> All =
        [
            "NUMBER", "NUMERIC", "DECIMAL", "DEC", "INTEGER", "INT", "SMALLINT", "FLOAT", "REAL", "DOUBLE", "BINARY_FLOAT", "BINARY_DOUBLE", "CHAR", "CHARACTER", "NCHAR", "NATIONAL", "VARCHAR2", "VARCHAR", "NVARCHAR2",
            "LONG", "CLOB", "NCLOB", "BLOB", "RAW", "DATE", "TIMESTAMP", "INTERVAL", "BOOLEAN", "JSON", "XMLTYPE", "BFILE"
        ];
    }

    private PsType PsTypeOf(bool open = false)
    {
        var position = Current.Start;
        if (Try("REF")) { Try("CURSOR"); return new PsType(null, ["SYS_REFCURSOR"], null, position); }
        if (Current.Kind == TokenKind.Word && !IsSymbolAt(1, ".") && !IsSymbolAt(1, "%"))
        {
            if (Unconstrained.Contains(Current.Text) && !IsSymbolAt(1, "(") && !IsAt(1, "VARYING"))
            {
                var word = _tokens[_i++].Text;
                // Only parameters take text of any length
                if (!open && word is not ("CHAR" or "NCHAR" or "CHARACTER")) throw Pls(215, "String length constraints must be in range (1 .. 32767)", position);
                PsCharset();
                var known = word == "RAW" ? SqlType.VarBinary : word is "CHAR" or "NCHAR" or "CHARACTER" && !open ? new SqlType(SqlTypeCode.Char, 1) : SqlType.VarChar;
                return new PsType(word[0] == 'N' ? known with { Variant = Variant.National } : known, [], null, position);
            }
            if (Is("STRING")) { _i++; ExpectSymbol("("); var n = Size(); if (!Try("CHAR")) Try("BYTE"); ExpectSymbol(")"); return new PsType(new SqlType(SqlTypeCode.VarChar, n), [], null, position); }
            if (SqlTypes.Contains(Current.Text))
            {
                var type = OracleType();
                PsCharset();
                return new PsType(type, [], null, position);
            }
        }
        var name = new List<string> { Name("a type") };
        while (TrySymbol(".")) name.Add(Name("a type"));
        string? percent = null;
        if (TrySymbol("%")) percent = Try("TYPE") ? "TYPE" : Try("ROWTYPE") ? "ROWTYPE" : throw Unexpected("TYPE or ROWTYPE");
        // An own subtype can get a length here
        else if (IsSymbol("(")) { ExpectSymbol("("); Size(); if (TrySymbol(",")) Size(); ExpectSymbol(")"); }
        return new PsType(null, [.. name], percent, position);
    }

    private void PsCharset()
    {
        if (!Try("CHARACTER", "SET")) return;
        _i++;
        if (TrySymbol("%")) _i++;
    }

    // ---- Declarations

    private List<PsDeclaration> PsDeclarations(Func<bool> ends, ref bool autonomous)
    {
        var all = new List<PsDeclaration>();
        while (!ends())
        {
            var position = Current.Start;
            if (Current.Kind == TokenKind.End) throw Pls(103, "Encountered the symbol \"end-of-file\" when expecting a declaration or BEGIN", position);
            if (Try("PRAGMA"))
            {
                if (Try("AUTONOMOUS_TRANSACTION")) autonomous = true;
                else if (Try("EXCEPTION_INIT"))
                {
                    ExpectSymbol("(");
                    var name = Name("an exception");
                    ExpectSymbol(",");
                    var minus = TrySymbol("-");
                    var n = Current.Kind == TokenKind.String ? int.Parse(_tokens[_i++].Text) : Size();
                    ExpectSymbol(")");
                    all.Add(new PsExceptionNumber(name, minus ? -n : n, position));
                }
                // SERIALLY_REUSABLE, INLINE, UDF, RESTRICT_REFERENCES and DEPRECATE change nothing here
                else { _i++; if (IsSymbol("(")) SkipParentheses(); }
                PsSemicolon();
                continue;
            }
            if (Is("PROCEDURE") || Is("FUNCTION"))
            {
                var head = PsHeadOf(_tokens[_i++].Text == "FUNCTION");
                all.Add(IsSymbol(";") ? new PsRoutine(head, null) : PsBodyOf(head));
                PsSemicolon();
                continue;
            }
            if (Is("CURSOR") && Peek().Kind is TokenKind.Word or TokenKind.Quoted) { _i++; all.Add(PsCursorOf(position)); PsSemicolon(); continue; }
            if (Is("TYPE") && !IsSymbolAt(1, ".")) { _i++; all.Add(PsTypeDeclarationOf(position)); PsSemicolon(); continue; }
            if (Is("SUBTYPE"))
            {
                _i++;
                var name = Name("a type");
                Expect("IS");
                var of = PsTypeOf(true);
                (Expr, Expr)? range = null;
                if (Try("RANGE")) { var low = ParseAdditive(); ExpectSymbol(".."); range = (low, ParseAdditive()); }
                var strict = Try("NOT", "NULL");
                all.Add(new PsTypeDeclaration(name, PsTypeDeclaration.Subtype, [], of, position) { NotNull = strict, Range = range });
                PsSemicolon();
                continue;
            }
            all.Add(PsVariableOf(position));
            PsSemicolon();
        }
        return all;
    }

    private void PsSemicolon()
    {
        if (IsSymbol(";") && !Current.Value.IsTrue) { _i++; return; }
        var symbol = Current.Kind == TokenKind.End || Current.Value.IsTrue && IsSymbol(";") ? "end-of-file" : _sql[Current.Start..Current.End].ToUpperInvariant();
        throw Pls(103, $"Encountered the symbol \"{symbol}\" when expecting one of the following: ;", Current.Start);
    }

    private PsDeclaration PsVariableOf(int position)
    {
        var name = Name("a variable");
        if (Try("EXCEPTION")) return new PsException(name, position);
        var constant = Try("CONSTANT");
        var type = PsTypeOf();
        var strict = Try("NOT", "NULL");
        if (!strict) Try("NULL");
        var value = TrySymbol(":=") || Try("DEFAULT") ? ParseExpr() : null;
        if (constant && value == null) throw Pls(322, $"declaration of a constant '{name}' must contain an initialization assignment", position);
        if (strict && value == null) throw Pls(218, "a variable declared NOT NULL must have an initialization assignment", position);
        return new PsVariable(name, type, constant, strict, value, position);
    }

    private PsCursorDeclaration PsCursorOf(int position)
    {
        var name = Name("a cursor");
        var parameters = IsSymbol("(") ? PsParameters() : [];
        var returns = Try("RETURN") ? PsTypeOf() : null;
        QueryStatement? query = null;
        if (Try("IS") || returns == null && Try("AS")) query = PsQuery();
        return new PsCursorDeclaration(name, parameters, query, returns, position);
    }

    private QueryStatement PsQuery()
    {
        var start = Current.Start;
        var (writes, updates) = (_writes, _forUpdate);
        (_writes, _forUpdate) = (false, false);
        var q = new QueryStatement(ParseQueryExpression()) { Text = _sql[start..Previous.End], Writes = _writes, Locks = _forUpdate };
        (_writes, _forUpdate) = (writes, updates);
        return q;
    }
    private bool _forUpdate;

    private PsTypeDeclaration PsTypeDeclarationOf(int position)
    {
        var name = Name("a type");
        if (!Try("IS")) Expect("AS");
        if (Try("RECORD"))
        {
            ExpectSymbol("(");
            var fields = Separated(() => PsVariableOf(Current.Start) as PsVariable ?? throw Unexpected("a field"));
            ExpectSymbol(")");
            return new PsTypeDeclaration(name, PsTypeDeclaration.Record, fields, null, position);
        }
        if (Try("REF"))
        {
            Expect("CURSOR");
            return new PsTypeDeclaration(name, PsTypeDeclaration.Cursor, [], Try("RETURN") ? PsTypeOf() : null, position);
        }
        return PsCollectionOf(name, position);
    }

    private PsTypeDeclaration PsCollectionOf(string name, int position)
    {
        if (Try("TABLE"))
        {
            Expect("OF");
            var of = PsTypeOf();
            var strict = Try("NOT", "NULL");
            if (!Try("INDEX")) return new PsTypeDeclaration(name, PsTypeDeclaration.Table, [], of, position) { NotNull = strict };
            Expect("BY");
            return new PsTypeDeclaration(name, PsTypeDeclaration.Indexed, [], of, position) { NotNull = strict, Key = PsTypeOf() };
        }
        if (!Try("VARRAY") && !Try("VARYING", "ARRAY")) throw Unexpected("a type");
        ExpectSymbol("(");
        var limit = Size();
        ExpectSymbol(")");
        Expect("OF");
        return new PsTypeDeclaration(name, PsTypeDeclaration.Varray, [], PsTypeOf(), position) { Limit = limit, NotNull = Try("NOT", "NULL") };
    }

    private PsObjectType PsObjectOf()
    {
        var position = Current.Start;
        var name = QualifiedName("a type").Name;
        if (Try("FORCE")) { }
        var invoker = false;
        while (!Is("IS") && !Is("AS")) PsRights(ref invoker);
        _i++;
        if (!Try("OBJECT")) return new PsObjectType(PsCollectionOf(name, position), false);
        ExpectSymbol("(");
        var fields = Separated(() =>
        {
            if (Current is { Kind: TokenKind.Word, Text: "MEMBER" or "STATIC" or "CONSTRUCTOR" or "MAP" or "ORDER" or "OVERRIDING" or "FINAL" or "NOT" } && Peek().Kind == TokenKind.Word && !SqlTypes.Contains(Peek().Text)) throw Err.Unsupported("A type with methods", Current.Start);
            return PsVariableOf(Current.Start) as PsVariable ?? throw Unexpected("a field");
        });
        ExpectSymbol(")");
        while (Try("NOT") || Try("FINAL") || Try("INSTANTIABLE") || Try("PERSISTABLE")) { }
        return new PsObjectType(new PsTypeDeclaration(name, PsTypeDeclaration.Record, fields, null, position), true);
    }

    private PsPackage PsPackageOf(bool body)
    {
        var name = QualifiedName("a package").Name;
        var invoker = false;
        while (!Is("IS") && !Is("AS")) PsRights(ref invoker);
        _i++;
        var autonomous = false;
        var all = PsDeclarations(() => Is("END") || body && Is("BEGIN"), ref autonomous);
        List<PsNode>? start = null;
        List<PsHandler> handlers = [];
        if (Try("BEGIN")) (start, handlers) = (PsParts(() => Is("END") || Is("EXCEPTION")), PsHandlers());
        PsEnd(null, name);
        return new PsPackage(name, all, start, handlers) { AsInvoker = invoker };
    }

    private PsUnit PsTriggerOf()
    {
        var name = QualifiedName("a trigger").Name;
        var (time, events, columns, row, compound) = (TriggerTime.Before, TriggerEvent.None, new List<string>(), false, false);
        if (Try("DEFAULT", "COLLATION")) _i++;
        if (Try("BEFORE")) { }
        else if (Try("AFTER")) time = TriggerTime.After;
        else if (Try("INSTEAD")) { Expect("OF"); time = TriggerTime.InsteadOf; row = true; }
        else { Expect("FOR"); compound = true; }
        do
        {
            if (Try("INSERT")) events |= TriggerEvent.Insert;
            else if (Try("DELETE")) events |= TriggerEvent.Delete;
            else if (Try("UPDATE")) { events |= TriggerEvent.Update; if (Try("OF")) columns.AddRange(Separated(() => Name("a column name"))); }
            else throw Err.Unsupported("A trigger that is not for INSERT, UPDATE or DELETE", Current.Start);
        } while (Try("OR"));
        Expect("ON");
        if (Is("SCHEMA") || Is("DATABASE") || IsAt(1, "SCHEMA")) throw Err.Unsupported("A trigger on the schema", Current.Start);
        var made = new PsTrigger(name, QualifiedName("a table name"), time, events, columns, row, null);
        var (fresh, old) = ("NEW", "OLD");
        if (Try("REFERENCING"))
            while (Is("NEW") || Is("OLD"))
            {
                var isNew = _tokens[_i++].Text == "NEW";
                Try("AS");
                if (isNew) fresh = Name("a name"); else old = Name("a name");
            }
        if (Try("FOR", "EACH")) { Expect("ROW"); row = true; }
        var follows = new List<string>();
        if (Try("FOLLOWS")) follows = Separated(() => QualifiedName("a trigger").Name);
        else if (Try("PRECEDES")) Separated(() => QualifiedName("a trigger").Name);
        var disabled = !Try("ENABLE") && Try("DISABLE");
        made = made with { Row = row, New = fresh, Old = old, Follows = follows, Disabled = disabled };
        _ps!.Rows = (fresh, old);
        if (Try("WHEN"))
        {
            ExpectSymbol("(");
            var first = _i;
            var condition = ParseExpr();
            made = made with { When = condition, WhenText = Slice(first) };
            ExpectSymbol(")");
        }
        made = made with { BodyAt = Current.Start };
        if (!compound)
        {
            if (Is("CALL"))
            {
                var at = Current.Start;
                _i++;
                return Unit(made with { Body = new PsBlock(null, [], [new PsCall(ParsePrimary(), at)], [], at) });
            }
            var body = PsBlockOf(null, name, true, Current.Start);
            return Unit(made with { Body = body });
        }
        Expect("COMPOUND");
        Expect("TRIGGER");
        var autonomous = false;
        var declared = PsDeclarations(() => Is("BEFORE") || Is("AFTER") || Is("INSTEAD"), ref autonomous);
        var parts = new List<(TriggerTime, bool, PsBlock)>();
        while (!Is("END"))
        {
            var at = Current.Start;
            var when = Try("BEFORE") ? TriggerTime.Before : Try("AFTER") ? TriggerTime.After : Try("INSTEAD", "OF") ? TriggerTime.InsteadOf : throw Unexpected("BEFORE or AFTER");
            var each = !Try("STATEMENT");
            if (each) { Expect("EACH"); Expect("ROW"); }
            if (!Try("IS")) Expect("AS");
            var block = PsBlockOf(null, null, false, at, true);
            // END BEFORE STATEMENT
            Expect(when == TriggerTime.Before ? "BEFORE" : when == TriggerTime.After ? "AFTER" : "INSTEAD");
            if (when == TriggerTime.InsteadOf) Expect("OF");
            if (each) { Expect("EACH"); Expect("ROW"); } else Expect("STATEMENT");
            PsSemicolon();
            parts.Add((when, each, block));
        }
        PsEnd(null, name);
        return Unit(made with { Compound = declared, Parts = parts });

        static PsUnit Unit(PsTrigger t) => new("TRIGGER", t.Name) { Trigger = t };
    }

    // ---- Statements

    // DECLARE or IS, then BEGIN ... EXCEPTION ... END
    private PsBlock PsBlockOf(string? label, string? name, bool declares, int position, bool bare = false)
    {
        var autonomous = false;
        var all = !declares || Try("DECLARE") ? PsDeclarations(() => Is("BEGIN"), ref autonomous) : [];
        Expect("BEGIN");
        var body = PsParts(() => Is("END") || Is("EXCEPTION"));
        if (body.Count == 0) throw Pls(103, $"Encountered the symbol \"{Current.Text}\" when expecting a statement", Current.Start);
        var handlers = PsHandlers();
        if (bare) Expect("END");
        else PsEnd(null, name ?? label);
        return new PsBlock(label, all, body, handlers, position) { Autonomous = autonomous };
    }

    private List<PsHandler> PsHandlers()
    {
        var all = new List<PsHandler>();
        if (!Try("EXCEPTION")) return all;
        while (Is("WHEN"))
        {
            var position = Current.Start;
            _i++;
            var names = new List<string[]>();
            if (!Try("OTHERS")) do names.Add(PsDotted("an exception")); while (Try("OR"));
            Expect("THEN");
            if (all.Exists(h => h.Others)) throw Pls(370, "OTHERS handler must be last among the exception handlers of a block", all.Find(h => h.Others)!.Pos);
            all.Add(new PsHandler(names, PsParts(() => Is("WHEN") || Is("END")), position));
        }
        return all.Count > 0 ? all : throw Unexpected("WHEN");
    }

    private string[] PsDotted(string what)
    {
        var parts = new List<string> { Name(what) };
        while (TrySymbol(".")) parts.Add(Name(what));
        return [.. parts];
    }

    private void PsEnd(string? word, string? name)
    {
        Expect("END");
        if (word != null && !Try(word)) throw Pls(103, $"Encountered the symbol \"{Current.Text}\" when expecting one of the following: {word.ToLowerInvariant()}", Current.Start);
        if (Current.Kind is TokenKind.Word or TokenKind.Quoted && name != null && NameOf(Current) == name) _i++;
        else if (Current.Kind is TokenKind.Quoted || Current.Kind == TokenKind.Word) throw Pls(113, $"END identifier '{Current.Text}' must match '{name}'", Current.Start);
    }

    private List<PsNode> PsParts(Func<bool> ends)
    {
        var all = new List<PsNode>();
        while (!ends())
        {
            all.Add(PsPart());
            PsSemicolon();
        }
        return all;
    }

    private PsNode PsPart()
    {
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        List<string>? labels = null;
        while (TrySymbol("<<")) { (labels ??= []).Add(Name("a label")); ExpectSymbol(">>"); }
        var node = PsOne(labels?[^1]);
        return labels == null ? node : node with { Labels = labels };
    }

    private PsNode PsOne(string? label)
    {
        var t = Current;
        var at = t.Start;
        // A variable can have the name of a statement
        var named = t.Kind == TokenKind.Word && Peek() is { Kind: TokenKind.Symbol, Text: ":=" or "." or "%" };
        if (t.Kind == TokenKind.Word && !named) switch (t.Text)
        {
            case "DECLARE" or "BEGIN": return PsBlockOf(label, null, true, at);
            case "NULL": _i++; return new PsNull(at);
            case "IF":
            {
                _i++;
                var branches = new List<(Expr, List<PsNode>)>();
                do
                {
                    var condition = ParseExpr();
                    Expect("THEN");
                    branches.Add((condition, Some(() => Is("ELSIF") || Is("ELSE") || Is("END"))));
                } while (Try("ELSIF"));
                var other = Try("ELSE") ? Some(() => Is("END")) : null;
                PsEnd("IF", null);
                return new PsIf(branches, other, at);
            }
            case "CASE":
            {
                _i++;
                var operand = Is("WHEN") ? null : ParseExpr();
                var branches = new List<(Expr, List<PsNode>)>();
                while (Try("WHEN"))
                {
                    var condition = ParseExpr();
                    Expect("THEN");
                    branches.Add((condition, Some(() => Is("WHEN") || Is("ELSE") || Is("END"))));
                }
                var other = Try("ELSE") ? Some(() => Is("END")) : null;
                PsEnd("CASE", label);
                return new PsIf(branches, other, at) { Operand = operand, Complete = true };
            }
            case "LOOP": _i++; return new PsLoop(label, null, Loop(), at);
            case "WHILE":
            {
                _i++;
                var condition = ParseExpr();
                Expect("LOOP");
                return new PsLoop(label, condition, Loop(), at);
            }
            case "FOR": return PsForOf(label, at);
            case "FORALL": return PsForAllOf(at);
            case "EXIT" or "CONTINUE":
            {
                _i++;
                var to = Current.Kind is TokenKind.Word or TokenKind.Quoted && !Is("WHEN") ? Name("a label") : null;
                return new PsExit(to, t.Text == "CONTINUE", Try("WHEN") ? ParseExpr() : null, at);
            }
            case "GOTO": _i++; return new PsGoto(Name("a label"), at);
            case "RETURN": _i++; return new PsReturn(IsSymbol(";") ? null : ParseExpr(), at);
            case "RAISE": _i++; return new PsRaise(IsSymbol(";") ? null : PsDotted("an exception"), at);
            case "PIPE":
            {
                _i++;
                Expect("ROW");
                ExpectSymbol("(");
                var row = ParseExpr();
                ExpectSymbol(")");
                return new PsPipe(row, at);
            }
            case "EXECUTE" when IsAt(1, "IMMEDIATE"): return PsExecuteOf(at);
            case "OPEN":
            {
                _i++;
                var cursor = ParsePrimary();
                if (!Try("FOR")) return new PsOpen(cursor, null, null, [], at);
                if (StartsQuery() || IsSymbol("(") && StartsQuery(1)) return new PsOpen(cursor, PsQuery(), null, [], at);
                var text = ParseExpr();
                return new PsOpen(cursor, null, text, Try("USING") ? Separated(() => { Try("IN"); return ParseExpr(); }) : [], at);
            }
            case "FETCH":
            {
                _i++;
                var cursor = ParsePrimary();
                var bulk = Try("BULK", "COLLECT");
                Expect("INTO");
                var into = Separated(ParsePrimary);
                return new PsFetch(cursor, into, bulk, Try("LIMIT") ? ParseExpr() : null, at);
            }
            case "CLOSE": _i++; return new PsClose(ParsePrimary(), at);
            case "SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "COMMIT" or "ROLLBACK" or "SAVEPOINT" or "SET" or "LOCK": return PsSqlOf(at);
            case "CREATE" or "ALTER" or "DROP" or "TRUNCATE" or "GRANT" or "REVOKE" or "END" or "ELSE" or "ELSIF" or "EXCEPTION" or "WHEN":
                throw Pls(103, $"Encountered the symbol \"{t.Text}\" when expecting a statement", at);
        }
        if (IsSymbol("(")) return PsSqlOf(at);
        if (t.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.Parameter)) throw Pls(103, $"Encountered the symbol \"{(t.Kind == TokenKind.End ? "end-of-file" : _sql[t.Start..t.End])}\" when expecting a statement", at);
        var target = ParsePrimary();
        return TrySymbol(":=") ? new PsAssign(target, ParseExpr(), at) : target is ColumnExpr or FunctionExpr or FieldExpr or PsIndexExpr ? new PsCall(target, at) : throw Unexpected("a statement");

        List<PsNode> Some(Func<bool> ends) => PsParts(ends) is { Count: > 0 } some ? some : throw Pls(103, $"Encountered the symbol \"{Current.Text}\" when expecting a statement", Current.Start);

        List<PsNode> Loop()
        {
            var body = Some(() => Is("END"));
            PsEnd("LOOP", label);
            return body;
        }
    }

    private PsNode PsForOf(string? label, int at)
    {
        _i++;
        var name = Name("a variable");
        var second = TrySymbol(",") ? Name("a variable") : null;
        var type = Is("IN") ? null : PsTypeOf();
        Expect("IN");
        if (IsSymbol("(") && StartsQuery(1))
        {
            _i++;
            var query = PsQuery();
            ExpectSymbol(")");
            return new PsForRows(label, name, query, null, Body(), at);
        }
        var controls = Separated(Control);
        if (controls is [{ By: null, While: null, When: null } only] && second == null && type == null)
        {
            if (only.Walk == PsWalk.Value) return new PsForRows(label, name, null, only.From, Body(), at);
            if (only.Walk == PsWalk.Range) return new PsFor(label, name, only.From, only.To!, only.Reverse, Body(), at);
        }
        return new PsForEach(label, name, second, type, controls, Body(), at);

        PsControl Control()
        {
            var reverse = Try("REVERSE");
            var walk = IsAt(1, "OF") ? Current.Text switch { "VALUES" => PsWalk.Values, "INDICES" => PsWalk.Indices, "PAIRS" => PsWalk.Pairs, _ => PsWalk.Range } : PsWalk.Range;
            if (walk != PsWalk.Range) _i += 2;
            var from = ParseAdditive();
            Expr? to = null, by = null;
            if (walk == PsWalk.Range && TrySymbol("..")) { to = ParseAdditive(); if (Try("BY")) by = ParseAdditive(); }
            else if (walk == PsWalk.Range) walk = PsWalk.Value;
            return new PsControl(walk, from, to, by, reverse, Try("WHILE") ? ParseExpr() : null, Try("WHEN") ? ParseExpr() : null);
        }

        List<PsNode> Body()
        {
            Expect("LOOP");
            var body = PsParts(() => Is("END"));
            if (body.Count == 0) throw Pls(103, "Encountered the symbol \"END\" when expecting a statement", Current.Start);
            PsEnd("LOOP", label);
            return body;
        }
    }

    private PsForAll PsForAllOf(int at)
    {
        _i++;
        var name = Name("a variable");
        Expect("IN");
        Expr? from = null, to = null, of = null;
        var values = false;
        if (Try("INDICES")) { Expect("OF"); of = ParsePrimary(); if (Try("BETWEEN")) { from = ParseAdditive(); Expect("AND"); to = ParseAdditive(); } }
        else if (Try("VALUES")) { Expect("OF"); of = ParsePrimary(); values = true; }
        else { from = ParseAdditive(); ExpectSymbol(".."); to = ParseAdditive(); }
        var saves = Try("SAVE", "EXCEPTIONS");
        var start = Current.Start;
        return new PsForAll(name, from, to, of, values, saves, Is("EXECUTE") ? PsExecuteOf(start) : PsSqlOf(start), at);
    }

    private PsExecute PsExecuteOf(int at)
    {
        _i += 2;
        var text = ParseExpr();
        var bulk = false;
        List<Expr>? into = null, returning = null;
        var given = new List<(ParameterMode, Expr)>();
        if (Is("BULK") || Is("INTO")) { bulk = Try("BULK", "COLLECT"); Expect("INTO"); into = Separated(ParsePrimary); }
        if (Try("USING")) given = Separated(() =>
        {
            var mode = Try("IN") ? Try("OUT") ? ParameterMode.InOut : ParameterMode.In : Try("OUT") ? ParameterMode.Out : ParameterMode.In;
            return (mode, ParseExpr());
        });
        if (Try("RETURNING") || Try("RETURN")) { bulk = Try("BULK", "COLLECT"); Expect("INTO"); returning = Separated(ParsePrimary); }
        return new PsExecute(text, into, bulk, given, returning, at);
    }

    private PsSql PsSqlOf(int at)
    {
        var reading = _ps!;
        var (writes, before, bulk) = (_writes, reading.Into, reading.Bulk);
        (_writes, reading.Into, reading.Bulk, reading.InSql) = (false, null, false, true);
        try
        {
            var made = ParseStatement();
            made = made with { Writes = _writes || made is ChangeStatement, Text = _sql[at..Previous.End] };
            return new PsSql(made, reading.Into, reading.Bulk, at);
        }
        finally { (_writes, reading.Into, reading.Bulk, reading.InSql) = (writes, before, bulk, false); }
    }

    /// <summary>INTO behind what SELECT and RETURNING give.</summary>
    private void PsInto()
    {
        if (_ps is not { } reading || !Is("INTO") && !(Is("BULK") && IsAt(1, "COLLECT"))) return;
        reading.Bulk = Try("BULK", "COLLECT");
        Expect("INTO");
        reading.Into = Separated(ParsePrimary);
    }

    // ---- Expressions

    // Called behind a name or call: .field, (index), %FOUND and the power
    private Expr PsSuffix(Expr e)
    {
        while (true)
        {
            var at = Current.Start;
            if (IsSymbol("%") && Peek().Kind == TokenKind.Word && Peek().Text is "FOUND" or "NOTFOUND" or "ROWCOUNT" or "ISOPEN" or "BULK_ROWCOUNT" or "BULK_EXCEPTIONS")
            {
                _i += 2;
                e = new PsAttributeExpr(e is ColumnExpr { Parts: ["SQL"] } ? null : e, Previous.Text) { Pos = e.Pos };
            }
            else if (_ps != null && IsSymbol(".") && Peek().Kind is TokenKind.Word or TokenKind.Quoted)
            {
                _i += 2;
                e = new FieldExpr(e, NameOf(Previous)) { Pos = e.Pos };
            }
            else if (_ps != null && e is not ColumnExpr && IsSymbol("(") && !IsPlus)
            {
                _i++;
                var args = IsSymbol(")") ? [] : Separated(ParseExpr);
                ExpectSymbol(")");
                e = new PsIndexExpr(e, args) { Pos = e.Pos };
            }
            else if (_ps != null && TrySymbol("**")) e = new FunctionExpr("POWER", [e, ParsePrimary()]) { Pos = at };
            else return e;
        }
    }

    private static HashSet<string> JsonMethods => JsonMethods_.All;
    private static class JsonMethods_
    {
        public static readonly HashSet<string> All = ["NUMBER", "STRING", "DATE", "TIMESTAMP", "BOOLEAN", "SIZE", "TYPE", "LENGTH", "UPPER", "LOWER", "ABS", "CEILING", "FLOOR", "DOUBLE", "COUNT"];
    }

    // pkg.f(x) and schema.pkg.f(x)
    private FunctionExpr? PsPathCall(List<string> parts, Token first)
    {
        if (parts.Count < 2 && first.Kind != TokenKind.Quoted || !IsSymbol("(") || IsPlus) return null;
        if (parts.Count == 3 && JsonMethods.Contains(parts[2]) && (_ps == null || parts[2] != "COUNT" && IsSymbolAt(1, ")"))) return null;
        _i++;
        List<string?>? names = null;
        var args = IsSymbol(")") ? [] : PsNamed(out names);
        ExpectSymbol(")");
        return new FunctionExpr(parts[^1], args) { Pos = first.Start, Path = [.. parts], Names = names, Keys = names == null && args.Count > 0 ? _keys : null };
    }

    // :NEW.column in a trigger
    private ColumnExpr? PsRow(Token t)
    {
        var name = t.Text.ToUpperInvariant();
        var (made, old) = _ps!.Rows!.Value;
        if (name != made && name != old) return null;
        if (!TrySymbol(".")) return new ColumnExpr([name == made ? ":NEW" : ":OLD"]) { Pos = t.Start };
        return new ColumnExpr([name == made ? ":NEW" : ":OLD", Name("a column name")]) { Pos = t.Start };
    }

    // ---- Collections in SQL

    // TABLE(x), and f(x) alone. A query in the parentheses gives one collection.
    private FunctionTable? PsTableOf()
    {
        var position = Current.Start;
        Expr value;
        if (Is("TABLE") && IsSymbolAt(1, "("))
        {
            _i++;
            if (StartsQuery(1)) value = new SubqueryExpr(ParenthesizedQuery()) { Pos = position };
            else
            {
                _i++;
                value = ParseExpr();
                ExpectSymbol(")");
            }
        }
        else
        {
            var at = 0;
            while (Peek(at).Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(at + 1, ".")) at += 2;
            if (Peek(at).Kind is not (TokenKind.Word or TokenKind.Quoted) || !IsSymbolAt(at + 1, "(") || IsReserved(Current.Text) || Current.Text is "XMLTABLE" or "LATERAL" or "ONLY" or "GRAPH_TABLE" or "JSON_TABLE" or "CONTAINERS" or "EXTERNAL") return null;
            value = ParsePrimary();
        }
        TrySymbol("(+)");
        var (alias, columns) = Correlation();
        return new FunctionTable("TABLE", [value], null, alias, columns) { Pos = position };
    }

    private FunctionExpr? PsMultiset(Expr left)
    {
        if (!Is("MULTISET") || !(IsAt(1, "UNION") || IsAt(1, "EXCEPT") || IsAt(1, "INTERSECT"))) return null;
        var at = Current.Start;
        var name = "MULTISET " + Peek().Text;
        _i += 2;
        if (Try("DISTINCT")) name += " DISTINCT"; else Try("ALL");
        return new FunctionExpr(name, [left, ParseMultiplicative()]) { Pos = at };
    }

    // x MEMBER OF c, c SUBMULTISET OF c, c IS A SET, c IS EMPTY
    private Expr? PsMembers(Expr left)
    {
        var at = Current.Start;
        if (Is("IS"))
        {
            var n = IsAt(1, "NOT") ? 2 : 1;
            var what = IsAt(n, "A") && IsAt(n + 1, "SET") ? "IS A SET" : IsAt(n, "EMPTY") ? "IS EMPTY" : null;
            if (what == null) return null;
            _i += n + (what == "IS EMPTY" ? 1 : 2);
            return Said(new FunctionExpr(what, [left]) { Pos = at }, n == 2);
        }
        var not = Is("NOT");
        var next = not ? 1 : 0;
        if (!(IsAt(next, "MEMBER") || IsAt(next, "SUBMULTISET")) || !IsAt(next + 1, "OF")) return null;
        var name = Peek(next).Text;
        _i += next + 2;
        return Said(new FunctionExpr(name, [left, ParseAdditive()]) { Pos = at }, not);

        Expr Said(Expr e, bool negated) => negated ? new NotExpr(e) { Pos = at } : e;
    }

    // A type that is no built-in one, or null
    private string[]? PsNamedType()
    {
        if (Current.Kind is not (TokenKind.Word or TokenKind.Quoted)) return null;
        var (mark, position) = (_i, Current.Start);
        try
        {
            ParseType();
            _i = mark;
            return null;
        }
        catch (DnpDbException ex) when (ex.SqlState == "42704" && ex.Position == position) { _i = mark; }
        var all = new List<string>();
        do { all.Add(NameOf(_tokens[_i++])); } while (TrySymbol("."));
        return [.. all];
    }

    // Values, or name => value
    private List<Expr> PsNamed(out List<string?>? names)
    {
        var args = new List<Expr>();
        names = null;
        _keys = null;
        List<Expr>? keys = null;
        do
        {
            string? name = null;
            if (Current.Kind is TokenKind.Word or TokenKind.Quoted && IsSymbolAt(1, "=>")) { name = NameOf(Current); _i += 2; }
            args.Add(ParseExpr());
            // a(1 => x)
            if (name == null && _ps != null && TrySymbol("=>")) { (keys ??= []).Add(args[^1]); args[^1] = ParseExpr(); }
            if (name != null) names ??= [.. Enumerable.Repeat((string?)null, args.Count - 1)];
            names?.Add(name);
        } while (TrySymbol(","));
        if (keys?.Count == args.Count) _keys = keys;
        return args;
    }
    // The places of the values that were read last
    private List<Expr>? _keys;
}
