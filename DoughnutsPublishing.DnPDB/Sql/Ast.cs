namespace DoughnutsPublishing.DnPDB.Engine;

// ---- Expressions

internal enum BinOp : byte { Add, Sub, Mul, Div, Concat, Eq, Ne, Lt, Le, Gt, Ge, And, Or }

internal abstract record Expr
{
    public int Pos { get; init; } = -1;
    /// <summary>The expressions directly below, leaving out subqueries.</summary>
    public virtual IEnumerable<Expr> Kids => [];
}

internal sealed record LiteralExpr(SqlValue Value, SqlType Type) : Expr;
internal sealed record ParamExpr(int Index) : Expr;
internal sealed record ColumnExpr(string[] Parts) : Expr { public string Name => Parts[^1]; }
internal sealed record DefaultExpr : Expr;
internal sealed record NegateExpr(Expr E) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record NotExpr(Expr E) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record BinaryExpr(BinOp Op, Expr L, Expr R) : Expr { public override IEnumerable<Expr> Kids => [L, R]; }
internal sealed record IsNullExpr(Expr E, bool Not) : Expr { public override IEnumerable<Expr> Kids => [E]; }
/// <summary>IS [NOT] TRUE, FALSE or UNKNOWN (null).</summary>
internal sealed record IsTruthExpr(Expr E, bool? Truth, bool Not) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record IsDistinctExpr(Expr L, Expr R, bool Not) : Expr { public override IEnumerable<Expr> Kids => [L, R]; }
internal sealed record IsJsonExpr(Expr E, string Item, bool Not) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record BetweenExpr(Expr E, Expr Low, Expr High, bool Symmetric, bool Not) : Expr { public override IEnumerable<Expr> Kids => [E, Low, High]; }
internal sealed record LikeExpr(Expr E, Expr Pattern, Expr? Escape, bool Not, bool Regex) : Expr
{
    public override IEnumerable<Expr> Kids => Escape == null ? [E, Pattern] : [E, Pattern, Escape];
}
internal sealed record InListExpr(Expr E, List<Expr> Items, bool Not) : Expr { public override IEnumerable<Expr> Kids => [E, .. Items]; }
internal sealed record InQueryExpr(Expr E, Query Query, bool Not) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record QuantifiedExpr(Expr E, BinOp Op, bool All, Query Query) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record ExistsExpr(Query Query) : Expr;
internal sealed record SubqueryExpr(Query Query) : Expr;
internal sealed record RowExpr(List<Expr> Items) : Expr { public override IEnumerable<Expr> Kids => Items; }
internal sealed record CaseExpr(Expr? Operand, List<(Expr When, Expr Then)> Branches, Expr? Else) : Expr
{
    public override IEnumerable<Expr> Kids => [.. Operand == null ? [] : new[] { Operand }, .. Branches.SelectMany(b => new[] { b.When, b.Then }), .. Else == null ? [] : new[] { Else }];
}
/// <summary>COLLATE. Exact compares with regard to case, whatever the dialect does.</summary>
internal sealed record CollateExpr(Expr E, bool Exact) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record CastExpr(Expr E, SqlType Type) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record ExtractExpr(string Field, Expr E) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record AtZoneExpr(Expr E, Expr? Zone) : Expr { public override IEnumerable<Expr> Kids => Zone == null ? [E] : [E, Zone]; }
/// <summary>(a - b) DAY TO SECOND</summary>
internal sealed record IntervalOfExpr(Expr E, SqlType Type) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record NextValueExpr(ObjectName Sequence) : Expr;
/// <summary>The number that this session took from a sequence last.</summary>
internal sealed record PreviousValueExpr(ObjectName Sequence) : Expr;
internal sealed record OverlapsExpr(RowExpr L, RowExpr R) : Expr { public override IEnumerable<Expr> Kids => [L, R]; }
internal sealed record FunctionExpr(string Name, List<Expr> Args) : Expr
{
    public bool Star { get; init; }
    public bool Distinct { get; init; }
    public Expr? Filter { get; init; }
    public List<SortItem>? WithinGroup { get; init; }
    public WindowSpec? Over { get; init; }
    public bool IgnoreNulls { get; init; }
    /// <summary>Options of the JSON functions, such as ABSENT ON NULL.</summary>
    public Dictionary<string, object?>? Options { get; init; }
    public override IEnumerable<Expr> Kids =>
    [
        .. Args, .. Filter == null ? [] : new[] { Filter }, .. (WithinGroup ?? []).Select(s => s.E),
        .. (Over?.Partition ?? []), .. (Over?.Order ?? []).Select(s => s.E)
    ];
}

internal sealed record SortItem(Expr E, bool Descending, bool? NullsFirst);

internal enum FrameUnit : byte { Rows, Range, Groups }
internal enum BoundKind : byte { UnboundedPreceding, Preceding, CurrentRow, Following, UnboundedFollowing }
internal enum FrameExclusion : byte { NoOthers, CurrentRow, Group, Ties }
internal sealed record FrameBound(BoundKind Kind, Expr? Offset);
internal sealed record WindowSpec(string? Base, List<Expr>? Partition, List<SortItem>? Order, FrameUnit Unit, FrameBound? Start, FrameBound? End, FrameExclusion Exclusion);

// ---- Queries

internal sealed record ObjectName(string? Schema, string Name)
{
    public override string ToString() => Schema == null ? Name : $"{Schema}.{Name}";
}

internal sealed record Query(QueryBody Body)
{
    public List<Cte>? With { get; init; }
    public bool Recursive { get; init; }
    public List<SortItem>? OrderBy { get; init; }
    public Expr? Offset { get; init; }
    public Expr? Fetch { get; init; }
    public bool FetchPercent { get; init; }
    public bool WithTies { get; init; }
}

internal sealed record Cte(string Name, List<string>? Columns, Query Query);

internal abstract record QueryBody;
internal sealed record NestedBody(Query Query) : QueryBody;
internal sealed record ValuesBody(List<List<Expr>> Rows) : QueryBody;
internal enum SetKind : byte { Union, Intersect, Except }
internal sealed record SetBody(SetKind Kind, bool All, QueryBody L, QueryBody R) : QueryBody;
internal sealed record SelectBody : QueryBody
{
    public bool Distinct { get; init; }
    public required List<SelectItem> Items { get; init; }
    public List<TableRef> From { get; init; } = [];
    public Expr? Where { get; init; }
    /// <summary>One list of keys for each grouping set, or null without GROUP BY.</summary>
    public List<List<Expr>>? GroupBy { get; init; }
    public Expr? Having { get; init; }
    public Dictionary<string, WindowSpec>? Windows { get; init; }
}

/// <summary>An expression, or with <c>Star</c> all columns, of one table if <c>Qualifier</c> is given.</summary>
internal sealed record SelectItem(Expr? E, string? Alias, bool Star, string[]? Qualifier, int Pos);

internal abstract record TableRef { public int Pos { get; init; } = -1; }
internal sealed record NamedTable(ObjectName Name, string? Alias, List<string>? Columns) : TableRef;
internal sealed record DerivedTable(Query Query, bool Lateral, string? Alias, List<string>? Columns) : TableRef;
internal enum JoinKind : byte { Inner, Left, Right, Full }
internal sealed record JoinTable(JoinKind Kind, TableRef L, TableRef R, Expr? On, List<string>? Using, bool Natural) : TableRef;
internal enum DeltaKind : byte { Final, New, Old }
internal sealed record DeltaTable(DeltaKind Kind, Statement Change, string? Alias, List<string>? Columns) : TableRef;

// ---- Statements

internal abstract record Statement
{
    /// <summary>Whether it needs the write lock.</summary>
    public bool Writes { get; init; }
    public string Text { get; init; } = "";
}

internal sealed record QueryStatement(Query Query) : Statement;
/// <summary>Accepted, but without an effect here, such as GRANT in some dialects.</summary>
internal sealed record NoStatement : Statement;
internal sealed record ExplainStatement(Statement Inner) : Statement;
internal sealed record InsertStatement(ObjectName Table, List<string>? Columns, Query? Source, bool? OverridingSystem) : Statement { public int Pos { get; init; } = -1; }
internal sealed record Assignment(List<string> Columns, Expr Value, int Pos);
internal sealed record UpdateStatement(ObjectName Table, string? Alias, List<Assignment> Set, Expr? Where) : Statement { public int Pos { get; init; } = -1; }
internal sealed record DeleteStatement(ObjectName Table, string? Alias, Expr? Where) : Statement { public int Pos { get; init; } = -1; }
internal sealed record MergeStatement(ObjectName Table, string? Alias, TableRef Source, Expr On, List<MergeClause> Clauses) : Statement { public int Pos { get; init; } = -1; }
/// <summary>Set updates, neither deletes, and Values inserts.</summary>
internal sealed record MergeClause(bool Matched, Expr? Condition, List<Assignment>? Set, List<string>? Columns, List<Expr>? Values);
internal sealed record TruncateStatement(ObjectName Table, bool RestartIdentity) : Statement;

internal sealed record SequenceOptions
{
    public SqlType Type { get; init; } = SqlType.BigInt;
    public long? Start { get; init; }
    public long Increment { get; init; } = 1;
    public long? Min { get; init; }
    public long? Max { get; init; }
    public bool Cycle { get; init; }
    public bool Restart { get; init; }
    public long? RestartWith { get; init; }
}

/// <summary>An expression kept with the text it came from, because the catalog stores the text.</summary>
internal sealed record SourceExpr(Expr E, string Sql);

internal sealed record ColumnSpec(string Name, SqlType Type)
{
    public bool NotNull { get; init; }
    public SourceExpr? Default { get; init; }
    public SourceExpr? Generated { get; init; }
    public SequenceOptions? Identity { get; init; }
    public bool IdentityAlways { get; init; }
    public List<ConstraintSpec> Constraints { get; init; } = [];
}

internal enum RefAction : byte { NoAction, Restrict, Cascade, SetNull, SetDefault }
internal abstract record ConstraintSpec { public string? Name { get; set; } }
internal sealed record KeySpec(bool Primary, List<string> Columns, bool NullsDistinct) : ConstraintSpec;
internal sealed record CheckSpec(SourceExpr Condition) : ConstraintSpec;
internal sealed record ForeignSpec(List<string> Columns, ObjectName Target, List<string>? TargetColumns, RefAction OnDelete, RefAction OnUpdate) : ConstraintSpec;

internal sealed record CreateTableStatement(ObjectName Name, List<ColumnSpec> Columns, List<ConstraintSpec> Constraints, bool IfNotExists) : Statement
{
    public Query? As { get; init; }
    public List<string>? AsColumns { get; init; }
    public bool WithData { get; init; }
}
internal sealed record CreateViewStatement(ObjectName Name, List<string>? Columns, Query Query, string Sql, bool Replace) : Statement;
internal sealed record CreateIndexStatement(string Name, ObjectName Table, List<string> Columns, bool Unique, bool IfNotExists) : Statement
{
    /// <summary>Whether rows with NULL are left out of the check that values are unique.</summary>
    public bool ExcludeNulls { get; init; }
}
internal sealed record CreateSequenceStatement(ObjectName Name, SequenceOptions Options, bool IfNotExists) : Statement;
internal sealed record AlterSequenceStatement(ObjectName Name, SequenceOptions Options, HashSet<string> Given) : Statement;
internal sealed record CreateSchemaStatement(string Name, bool IfNotExists) : Statement;
internal sealed record DropStatement(string Kind, ObjectName Name, bool IfExists, bool Cascade) : Statement { public ObjectName? On { get; init; } }
internal sealed record RenameStatement(string Kind, ObjectName Name, string To) : Statement;
/// <summary>Without a schema, to that of the session.</summary>
internal sealed record MoveStatement(string Kind, ObjectName Name, string? Schema) : Statement;

internal abstract record AlterAction;
internal sealed record AddColumn(ColumnSpec Column, bool IfNotExists) : AlterAction;
internal sealed record DropColumn(string Name, bool IfExists, bool Cascade) : AlterAction;
internal sealed record AddConstraint(ConstraintSpec Constraint) : AlterAction;
/// <summary>Without a name, the primary key.</summary>
internal sealed record DropConstraint(string? Name, bool IfExists, bool Cascade) : AlterAction;
internal sealed record RenameColumn(string From, string To) : AlterAction;
internal enum ColumnChange : byte { Type, SetDefault, DropDefault, SetNotNull, DropNotNull, DropIdentity, AddIdentity, RestartIdentity, DropExpression }
internal sealed record AlterColumn(string Name, ColumnChange Change) : AlterAction
{
    public SqlType? Type { get; init; }
    public SourceExpr? Default { get; init; }
    public SequenceOptions? Identity { get; init; }
    public bool Always { get; init; }
}
internal sealed record AlterTableStatement(ObjectName Name, List<AlterAction> Actions) : Statement;

internal enum TxAction : byte { Begin, Commit, Rollback, Savepoint, RollbackTo, Release }
internal sealed record TransactionStatement(TxAction Action, string? Savepoint, System.Data.IsolationLevel? Isolation) : Statement;
internal sealed record SetStatement(string What, object? Value) : Statement;

/// <summary>Everything in one command text. Parameters are numbered in order of appearance; equal names share a number.</summary>
internal sealed record Script(string Text, List<Statement> Statements, List<string?> Parameters);
