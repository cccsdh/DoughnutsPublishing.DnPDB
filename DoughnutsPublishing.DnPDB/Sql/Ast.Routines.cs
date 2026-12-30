namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>The variables that a block of a function sees by name, each with its slot, together with those of the blocks around it.</summary>
internal sealed class NameBlock(NameBlock? parent, string? label)
{
    public NameBlock? Parent => parent;
    public string? Label => label;
    public Dictionary<string, int> Variables { get; } = [];
    /// <summary>Whether a column goes before a variable of the same name. Otherwise that is an error.</summary>
    public bool ColumnsWin { get; set; } = parent?.ColumnsWin ?? false;

    public int Find(string name)
    {
        for (var b = this; b != null; b = b.Parent) if (b.Variables.TryGetValue(name, out var slot)) return slot;
        return -1;
    }

    public int Find(string label, string name)
    {
        for (var b = this; b != null; b = b.Parent) if (b.Label == label) return b.Variables.TryGetValue(name, out var slot) ? slot : -1;
        return -1;
    }
}

internal enum ParameterMode : byte { In, Out, InOut, Variadic, Table }
internal sealed record RoutineParameter(string? Name, SqlType Type, ParameterMode Mode, SourceExpr? Default)
{
    public bool IsInput => Mode is ParameterMode.In or ParameterMode.InOut or ParameterMode.Variadic;
}

/// <summary>CREATE FUNCTION and CREATE PROCEDURE. Without Returns, what the OUT parameters say.</summary>
internal sealed record CreateRoutineStatement(ObjectName Name, bool IsProcedure, List<RoutineParameter> Parameters, SqlType? Returns, bool IsSet, string Sql) : Statement
{
    public bool Replace { get; init; }
    public string Language { get; init; } = "sql";
    public string Body { get; init; } = "";
    public bool Strict { get; init; }
    /// <summary>i for IMMUTABLE, s for STABLE and v for VOLATILE.</summary>
    public char Volatility { get; init; } = 'v';
    /// <summary>Settings that hold while it runs.</summary>
    public List<(string Name, string? Value)> Settings { get; init; } = [];
    public bool IsTrigger => Returns?.Wanted is { Column: null, Name: { Schema: null or "pg_catalog", Name: "trigger" } };
    public bool IsVoid => Returns?.Wanted is { Column: null, Name: { Schema: null or "pg_catalog", Name: "void" } };
}

/// <summary>ALTER FUNCTION with other options, which are written like those of CREATE FUNCTION.</summary>
internal sealed record AlterRoutineStatement(string Kind, ObjectName Name, List<SqlType>? Types, string Options) : Statement;

internal sealed record DoStatement(CreateRoutineStatement Routine) : Statement;
/// <summary>CALL.</summary>
internal sealed record CallRoutineStatement(FunctionExpr Call) : Statement;

[Flags] internal enum TriggerEvent : byte { None, Insert = 1, Update = 2, Delete = 4, Truncate = 8 }
internal enum TriggerTime : byte { Before, After, InsteadOf }
internal sealed record CreateTriggerStatement(ObjectName Table, TriggerDef Def, bool Replace) : Statement;

// ---- PL/pgSQL

/// <summary>What runs when a function is called.</summary>
internal sealed record RoutineBody(PlVariable[] Variables, bool Writes)
{
    /// <summary>In SQL, one after the other; the last gives the result.</summary>
    public List<Statement> Statements { get; init; } = [];
    public PlBlock? Block { get; init; }
    /// <summary>The slot of FOUND.</summary>
    public int Found { get; init; } = -1;
}

internal sealed record PlVariable(string? Name, SqlType Type)
{
    public bool Constant { get; init; }
    public bool NotNull { get; init; }
    public QueryStatement? Default { get; init; }
    /// <summary>The query of a cursor, and the slots of its arguments.</summary>
    public Statement? Cursor { get; init; }
    public int[] Arguments { get; init; } = [];
}

/// <summary>Where a value goes: a variable, a field of a row, or an element of an array.</summary>
internal sealed record PlTarget(int Slot, string? Field, QueryStatement? At);
internal sealed record PlHandler(HashSet<string> States, bool Others, List<Statement> Body);
internal sealed record PlBlock(string? Label, int[] Variables, List<Statement> Body, List<PlHandler>? Handlers) : Statement
{
    /// <summary>The slots of SQLSTATE and SQLERRM while an error is handled.</summary>
    public int State { get; init; }
}
internal sealed record PlAssign(PlTarget Target, QueryStatement Value) : Statement;
internal sealed record PlIf(List<(QueryStatement Condition, List<Statement> Then)> Branches, List<Statement>? Else) : Statement
{
    /// <summary>Whether it is a CASE, one of whose branches must hold.</summary>
    public bool Complete { get; init; }
}
/// <summary>LOOP, or WHILE with a condition.</summary>
internal sealed record PlLoop(string? Label, QueryStatement? While, List<Statement> Body) : Statement;
internal sealed record PlFor(string? Label, int Slot, QueryStatement From, QueryStatement To, QueryStatement? By, bool Reverse, List<Statement> Body) : Statement;
internal sealed record PlForRows(string? Label, List<PlTarget> Targets, PlSource Source, List<Statement> Body) : Statement;
internal sealed record PlForEach(string? Label, PlTarget Target, QueryStatement Array, List<Statement> Body) : Statement;
/// <summary>Where rows come from: a statement, the text of one, or a cursor.</summary>
internal sealed record PlSource(Statement? Statement, QueryStatement? Text, List<QueryStatement> Using)
{
    public int Cursor { get; init; } = -1;
}
internal sealed record PlExit(string? Label, bool Continue, QueryStatement? When) : Statement;
internal sealed record PlReturn(QueryStatement? Value) : Statement;
internal sealed record PlReturnNext(QueryStatement? Value) : Statement;
internal sealed record PlReturnQuery(PlSource Source) : Statement;
internal sealed record PlRaise(string Level, string? Format, List<QueryStatement> Values, string? State, List<(string Option, QueryStatement Value)> Options) : Statement;
internal sealed record PlAssert(QueryStatement Condition, QueryStatement? Message) : Statement;
/// <summary>A statement of SQL, with the variables that take its first row. PERFORM needs none.</summary>
internal sealed record PlRun(PlSource Source, List<PlTarget> Targets, bool Strict, bool Perform) : Statement;
internal sealed record PlDiagnostics(bool Stacked, List<(PlTarget Target, string Item)> Items) : Statement;
internal sealed record PlOpen(int Slot, PlSource? Source, List<QueryStatement> Arguments) : Statement;
/// <summary>FETCH, or MOVE without targets.</summary>
internal sealed record PlFetch(int Slot, string Direction, QueryStatement? Count, List<PlTarget> Targets, bool Move) : Statement;
internal sealed record PlClose(int Slot) : Statement;
internal sealed record PlCall(CallRoutineStatement Call, List<PlTarget?> Targets) : Statement;
