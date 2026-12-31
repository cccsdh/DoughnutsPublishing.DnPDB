namespace DoughnutsPublishing.DnPDB.Engine;

/// <summary>A procedure, function or trigger of MySQL, as its text says.</summary>
internal sealed record MyProgram(ObjectName Name, char Kind, Statement Body, string BodyText)
{
    public const char Procedure = 'p', Function = 'f', Trigger = 't';

    public string KindName => Kind switch { Procedure => "PROCEDURE", Function => "FUNCTION", _ => "TRIGGER" };
    /// <summary>The parameters, which have the first slots, and their text.</summary>
    public MyParameter[] Parameters { get; init; } = [];
    public string ParameterText { get; init; } = "";
    public SqlType? Returns { get; init; }
    /// <summary>The variables of all blocks. Those of the session begin with @.</summary>
    public PlVariable[] Variables { get; init; } = [];
    public int Cursors { get; init; }
    /// <summary>What it calls: functions and procedures, some of which may be MySQL's own.</summary>
    public (char Kind, ObjectName Name)[] Called { get; init; } = [];
    /// <summary>Whether a statement of it changes data.</summary>
    public bool Writes { get; init; }

    public string Comment { get; init; } = "";
    public string Access { get; init; } = "CONTAINS SQL";
    public bool Deterministic { get; init; }
    public bool AsInvoker { get; init; }

    // ---- Triggers

    public ObjectName? Table { get; init; }
    public TriggerTime Time { get; init; }
    public TriggerEvent Event { get; init; }
    /// <summary>The columns of NEW and OLD that it uses, with their slots.</summary>
    public MyRowColumn[] Row { get; init; } = [];
    /// <summary>The trigger next to which it goes.</summary>
    public (string Name, bool Before)? Place { get; init; }
}

internal sealed record MyParameter(string Name, SqlType Type, ParameterMode Mode);
internal sealed record MyRowColumn(int Slot, bool New, string Column, bool Assigned);

internal sealed record CreateProgramStatement(MyProgram Program, string Sql, bool IfNotExists) : Statement;
/// <summary>ALTER PROCEDURE and ALTER FUNCTION. What it does not name stays.</summary>
internal sealed record AlterProgramStatement(char Kind, ObjectName Name, string? Comment, string? Access, bool? AsInvoker) : Statement;

/// <summary>A statement that programs have, and some of which clients can send, too.</summary>
internal abstract record MyStep : Statement;

internal sealed record MyBlock(string? Label, List<(int[] Slots, QueryStatement? Default)> Variables, List<int> Cursors, List<MyHandler> Handlers, List<Statement> Body) : MyStep;
internal sealed record MyHandler(bool Exits, List<MyCondition> Conditions, Statement Body);
/// <summary>An error by its number, its state, or as one of a class: w for warnings, n for NOT FOUND and e for all others.</summary>
internal sealed record MyCondition(int Number, string? State, char Class);
internal sealed record MyIf(List<(QueryStatement Condition, List<Statement> Then)> Branches, List<Statement>? Else) : MyStep
{
    /// <summary>For CASE, one of whose branches must hold: where its operand is kept, if it has one.</summary>
    public bool Complete { get; init; }
    public (int Slot, QueryStatement Value)? Operand { get; init; }
}
internal sealed record MyLoop(string? Label, QueryStatement? While, List<Statement> Body, QueryStatement? Until) : MyStep;
internal sealed record MyJump(string Label, bool Again) : MyStep;
internal sealed record MyReturn(QueryStatement Value) : MyStep;
internal sealed record MyAssign(int Slot, QueryStatement Value) : MyStep;
/// <summary>Several statements that were written as one.</summary>
internal sealed record MyBoth(List<Statement> Parts) : MyStep;
internal sealed record MyInto(QueryStatement Query, List<int> Slots) : MyStep;
internal sealed record MyOpen(int Cursor, QueryStatement Query) : MyStep;
internal sealed record MyFetch(int Cursor, List<int> Slots) : MyStep;
internal sealed record MyClose(int Cursor) : MyStep;
/// <summary>SIGNAL and RESIGNAL.</summary>
internal sealed record MySignal(bool Again, string? State, List<(string Item, QueryStatement Value)> Items) : MyStep;
internal sealed record MyDiagnostics(bool Stacked, QueryStatement? Condition, List<(int Slot, string Item)> Items) : MyStep;
/// <summary>CALL. An argument that is a variable has its slot, to which the procedure can give a value; a function has one for its result.</summary>
internal sealed record MyCallStatement(ObjectName Name, List<(string? Name, QueryStatement Value, int Slot)> Arguments, int Result) : MyStep;
internal sealed record MyPrepare(string Name, string? Source, int Slot) : MyStep;
internal sealed record MyExecute(string Name, List<int> Slots) : MyStep;
internal sealed record MyDeallocate(string Name) : MyStep;
