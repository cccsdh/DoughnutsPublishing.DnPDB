namespace DoughnutsPublishing.DnPDB.Engine;

// PL/SQL of Oracle as it is written. What its names mean is found out by PsCompiler, which has the catalog.

/// <summary>A type: one that is known, or the name of one, also as in t.c%TYPE and t%ROWTYPE.</summary>
internal sealed record PsType(SqlType? Known, string[] Name, string? Percent, int Pos);

internal sealed record PsParameter(string Name, ParameterMode Mode, PsType Type, Expr? Default, int Pos)
{
    public bool NotNull { get; init; }
    /// <summary>The default of Firebird as it is written, with = or DEFAULT.</summary>
    public string? Source { get; init; }
}

/// <summary>The head of a procedure or function.</summary>
internal sealed record PsHead(string Name, bool IsFunction, List<PsParameter> Parameters, PsType? Returns, int Pos)
{
    public bool Deterministic { get; init; }
    public bool Pipelined { get; init; }
    public bool AsInvoker { get; init; }
    /// <summary>In Firebird, whether it has SUSPEND, and whether its value must not be NULL.</summary>
    public bool Suspends { get; init; }
    public bool ReturnsValue { get; init; }
    /// <summary>In Firebird, SQL SECURITY DEFINER or INVOKER, if it says so.</summary>
    public bool? Definer { get; init; }
}

internal abstract record PsDeclaration(string Name, int Pos);
internal sealed record PsVariable(string Name, PsType Type, bool Constant, bool NotNull, Expr? Default, int Pos) : PsDeclaration(Name, Pos);
/// <summary>A cursor; without a query, only its head in the specification of a package.</summary>
internal sealed record PsCursorDeclaration(string Name, List<PsParameter> Parameters, QueryStatement? Query, PsType? Returns, int Pos) : PsDeclaration(Name, Pos);
internal sealed record PsException(string Name, int Pos) : PsDeclaration(Name, Pos);
/// <summary>PRAGMA EXCEPTION_INIT.</summary>
internal sealed record PsExceptionNumber(string Name, int Number, int Pos) : PsDeclaration(Name, Pos);
/// <summary>TYPE x IS ..., or SUBTYPE: a record with fields, a collection of an element, or another name for a type.</summary>
internal sealed record PsTypeDeclaration(string Name, char Kind, List<PsVariable> Fields, PsType? Of, int Pos) : PsDeclaration(Name, Pos)
{
    public const char Record = 'r', Table = 't', Varray = 'v', Indexed = 'i', Cursor = 'c', Subtype = 's';
    public int Limit { get; init; }
    /// <summary>For SUBTYPE ... RANGE.</summary>
    public (Expr Low, Expr High)? Range { get; init; }
    /// <summary>For INDEX BY, the type of the keys.</summary>
    public PsType? Key { get; init; }
    public bool NotNull { get; init; }
}
/// <summary>A procedure or function; without a body it is only announced.</summary>
internal sealed record PsRoutine(PsHead Head, PsBlock? Body) : PsDeclaration(Head.Name, Head.Pos)
{
    /// <summary>In Firebird, where AS begins, and the end.</summary>
    public int BodyAt { get; init; }
    public int BodyEnd { get; init; }
    public bool Autonomous { get; init; }
}

internal sealed record PsHandler(List<string[]> Names, List<PsNode> Body, int Pos)
{
    /// <summary>Whether it is WHEN OTHERS.</summary>
    public bool Others => Names.Count == 0;
}

internal abstract record PsNode(int Pos)
{
    /// <summary>The labels in front of it.</summary>
    public List<string>? Labels { get; init; }
}
internal sealed record PsBlock(string? Label, List<PsDeclaration> Declarations, List<PsNode> Body, List<PsHandler> Handlers, int Pos) : PsNode(Pos)
{
    public bool Autonomous { get; init; }
}
internal sealed record PsNull(int Pos) : PsNode(Pos);
internal sealed record PsAssign(Expr Target, Expr Value, int Pos) : PsNode(Pos);
internal sealed record PsCall(Expr Call, int Pos) : PsNode(Pos);
internal sealed record PsIf(List<(Expr Condition, List<PsNode> Then)> Branches, List<PsNode>? Else, int Pos) : PsNode(Pos)
{
    /// <summary>For CASE x WHEN ..., the x. Without ELSE, one branch must hold.</summary>
    public Expr? Operand { get; init; }
    public bool Complete { get; init; }
}
internal sealed record PsLoop(string? Label, Expr? While, List<PsNode> Body, int Pos) : PsNode(Pos);
internal sealed record PsFor(string? Label, string Name, Expr From, Expr To, bool Reverse, List<PsNode> Body, int Pos) : PsNode(Pos);
/// <summary>FOR r IN (SELECT ...), or IN c(...).</summary>
internal sealed record PsForRows(string? Label, string Name, QueryStatement? Query, Expr? Cursor, List<PsNode> Body, int Pos) : PsNode(Pos);
/// <summary>FOR i IN 1 .. 10 BY 2, 20, VALUES OF c: everything beyond one plain range.</summary>
internal sealed record PsForEach(string? Label, string Name, string? Second, PsType? Type, List<PsControl> Controls, List<PsNode> Body, int Pos) : PsNode(Pos);
internal enum PsWalk : byte { Range, Value, Values, Indices, Pairs }
internal sealed record PsControl(PsWalk Walk, Expr From, Expr? To, Expr? By, bool Reverse, Expr? While, Expr? When);
internal sealed record PsForAll(string Name, Expr? From, Expr? To, Expr? Of, bool Values, bool SaveExceptions, PsNode Body, int Pos) : PsNode(Pos);
internal sealed record PsExit(string? Label, bool Again, Expr? When, int Pos) : PsNode(Pos);
internal sealed record PsGoto(string Label, int Pos) : PsNode(Pos);
internal sealed record PsReturn(Expr? Value, int Pos) : PsNode(Pos);
internal sealed record PsRaise(string[]? Name, int Pos) : PsNode(Pos);
/// <summary>A statement of SQL, and where its first or, with Bulk, all rows go.</summary>
internal sealed record PsSql(Statement Statement, List<Expr>? Into, bool Bulk, int Pos) : PsNode(Pos);
internal sealed record PsExecute(Expr Text, List<Expr>? Into, bool Bulk, List<(ParameterMode Mode, Expr Value)> Using, List<Expr>? Returning, int Pos) : PsNode(Pos);
/// <summary>OPEN c(...), or OPEN c FOR with a query or its text.</summary>
internal sealed record PsOpen(Expr Cursor, QueryStatement? Query, Expr? Text, List<Expr> Using, int Pos) : PsNode(Pos);
internal sealed record PsFetch(Expr Cursor, List<Expr> Into, bool Bulk, Expr? Limit, int Pos) : PsNode(Pos);
internal sealed record PsClose(Expr Cursor, int Pos) : PsNode(Pos);
internal sealed record PsPipe(Expr Row, int Pos) : PsNode(Pos);

// ---- Expressions that only PL/SQL has

/// <summary>x(i), where x is not just a name.</summary>
internal sealed record PsIndexExpr(Expr E, List<Expr> Args) : Expr { public override IEnumerable<Expr> Kids => [E, .. Args]; }
/// <summary>c%FOUND, and SQL%ROWCOUNT without a cursor.</summary>
internal sealed record PsAttributeExpr(Expr? Cursor, string Name) : Expr { public override IEnumerable<Expr> Kids => Cursor == null ? [] : [Cursor]; }
/// <summary>CAST to a type that the catalog has, and MULTISET(SELECT ...) in it.</summary>
internal sealed record PsCastExpr(Expr E, string[] Type) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record PsRowsExpr(Query Query) : Expr;
/// <summary>All fields of a record, in INSERT ... VALUES r.</summary>
internal sealed record PsSpreadExpr(Expr Record) : Expr { public override IEnumerable<Expr> Kids => [Record]; }
/// <summary>The row that a cursor is at, for WHERE CURRENT OF.</summary>
internal sealed record PsCurrentExpr(string[] Cursor) : Expr;

// ---- What a script can have

/// <summary>A block that a client sends.</summary>
internal sealed record PsBlockStatement(PsBlock Block) : Statement
{
    // One object, so that other threads see all of it or nothing
    private Tuple<Catalog, Catalog?, string, PsCode>? _code;
    /// <summary>Ready to run, with the catalog and the types of the parameters that there are now.</summary>
    public PsCode Code(Root root, string schema, SqlType[] types)
    {
        var key = schema + "\0" + Database.KeyOf(types);
        if (_code is { } known && known.Item1 == root.Catalog && known.Item2 == root.Temporary?.Catalog && known.Item3 == key) return known.Item4;
        var made = PsCompiler.Block(Block, root, schema, types);
        _code = Tuple.Create(root.Catalog, root.Temporary?.Catalog, key, made);
        return made;
    }

    public bool Equals(PsBlockStatement? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>CREATE PROCEDURE, FUNCTION, PACKAGE, PACKAGE BODY, TRIGGER or TYPE. Those with errors are kept, too.</summary>
internal sealed record CreateUnitStatement(ObjectName Name, string Kind, string Sql, bool Replace, bool IfNotExists) : Statement;
/// <summary>ALTER TRIGGER ... ENABLE or DISABLE, with On null for COMPILE of anything.</summary>
internal sealed record AlterUnitStatement(ObjectName Name, string Kind, bool? On, string? To) : Statement;

/// <summary>A trigger as it is written.</summary>
internal sealed record PsTrigger(string Name, ObjectName Table, TriggerTime Time, TriggerEvent Events, List<string> Columns, bool Row, PsBlock? Body)
{
    public string New { get; init; } = "NEW";
    public string Old { get; init; } = "OLD";
    public Expr? When { get; init; }
    public string? WhenText { get; init; }
    public List<string> Follows { get; init; } = [];
    public bool Disabled { get; init; }
    /// <summary>What a COMPOUND TRIGGER declares, and its parts: before and after, for the statement and each row.</summary>
    public List<PsDeclaration>? Compound { get; init; }
    public List<(TriggerTime Time, bool Row, PsBlock Body)> Parts { get; init; } = [];
    /// <summary>Where the body begins.</summary>
    public int BodyAt { get; init; }
    public int BodyEnd { get; init; }
    /// <summary>In Firebird, its place among those for the same event, what it is for if not for a table, and the definitions that DDL means.</summary>
    public long Position { get; init; }
    public string? On { get; init; }
    public HashSet<string>? Ddl { get; init; }
    public string EventText { get; init; } = "";
    public bool? Definer { get; init; }
}

internal sealed record PsPackage(string Name, List<PsDeclaration> Declarations, List<PsNode>? Start, List<PsHandler> Handlers)
{
    public int At { get; init; }
    public bool? Definer { get; init; }
    public bool AsInvoker { get; init; }
}

/// <summary>CREATE TYPE ... AS OBJECT with its fields, or a collection.</summary>
internal sealed record PsObjectType(PsTypeDeclaration Type, bool IsObject);

/// <summary>A program of the catalog as its text says it; one of the parts is there.</summary>
internal sealed record PsUnit(string Kind, string Name)
{
    public PsRoutine? Routine { get; init; }
    public PsTrigger? Trigger { get; init; }
    public PsPackage? Package { get; init; }
    public PsObjectType? Type { get; init; }
}
