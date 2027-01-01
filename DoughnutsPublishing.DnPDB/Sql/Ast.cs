namespace DoughnutsPublishing.DnPDB.Engine;

// ---- Expressions

internal enum BinOp : byte { Add, Sub, Mul, Div, Concat, Eq, Ne, Lt, Le, Gt, Ge, And, Or }

internal abstract record Expr
{
    public int Pos { get; init; } = -1;
    /// <summary>The expressions directly below, leaving out subqueries.</summary>
    public virtual IEnumerable<Expr> Kids => [];
}

internal sealed record LiteralExpr(SqlValue Value, SqlType Type) : Expr
{
    /// <summary>In DuckDB, a number as it was written, which is the name of its column.</summary>
    public string? Text { get; init; }
}
internal sealed record ParamExpr(int Index) : Expr
{
    /// <summary>In MySQL, the variable that it is when the command has no parameter of this name.</summary>
    public string? Name { get; init; }
}
internal sealed record ColumnExpr(string[] Parts) : Expr
{
    public string Name => Parts[^1];
    /// <summary>Whether it was written with .*, and stands for all columns in a list of values.</summary>
    public bool Star { get; init; }
    /// <summary>Whether (+) follows, the older way of Oracle to write an outer join.</summary>
    public bool Outer { get; init; }
    /// <summary>In Oracle, the path that follows alias.column, such as .addr.city or .tags[0]. With three names, the last may also be the column.</summary>
    public string? Json { get; init; }
}
/// <summary>(expression).name</summary>
internal sealed record FieldExpr(Expr E, string Name) : Expr { public override IEnumerable<Expr> Kids => [E]; }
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
internal sealed record CollateExpr(Expr E, bool Exact) : Expr { public string? Called { get; init; } public Variant Collation { get; init; } public override IEnumerable<Expr> Kids => [E]; }
internal sealed record CastExpr(Expr E, SqlType Type) : Expr { public override IEnumerable<Expr> Kids => [E]; }
/// <summary>CONVERT with a style, and TRY_CAST, TRY_CONVERT and TRY_PARSE, which give NULL for what cannot be converted.</summary>
internal sealed record ConvertExpr(Expr E, SqlType Type, Expr? Style, bool Try) : Expr { public override IEnumerable<Expr> Kids => Style == null ? [E] : [E, Style]; }
internal sealed record ExtractExpr(string Field, Expr E) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record AtZoneExpr(Expr E, Expr? Zone) : Expr { public override IEnumerable<Expr> Kids => Zone == null ? [E] : [E, Zone]; }
/// <summary>(a - b) DAY TO SECOND</summary>
internal sealed record IntervalOfExpr(Expr E, SqlType Type) : Expr { public override IEnumerable<Expr> Kids => [E]; }
internal sealed record NextValueExpr(ObjectName Sequence) : Expr
{
    /// <summary>GEN_ID of Firebird, which adds this to the last number.</summary>
    public Expr? Step { get; init; }
    public override IEnumerable<Expr> Kids => Step == null ? [] : [Step];
}
/// <summary>The number that this session took from a sequence last.</summary>
internal sealed record PreviousValueExpr(ObjectName Sequence) : Expr;
internal sealed record OverlapsExpr(RowExpr L, RowExpr R) : Expr { public override IEnumerable<Expr> Kids => [L, R]; }
/// <summary>ARRAY[a, b].</summary>
internal sealed record ArrayExpr(List<Expr> Items) : Expr
{
    /// <summary>Whether DuckDB read it with the word ARRAY in front.</summary>
    public bool Spelled { get; init; }
    public override IEnumerable<Expr> Kids => Items;
}
/// <summary>ARRAY(SELECT ...).</summary>
internal sealed record ArrayQueryExpr(Query Query) : Expr;
/// <summary>a[n], and a[from:to] with Slice, where either side can be missing.</summary>
internal sealed record IndexExpr(Expr E, Expr? From, Expr? To, bool Slice) : Expr
{
    /// <summary>In DuckDB, how far it is from one element of a slice to the next.</summary>
    public Expr? Step { get; init; }
    public override IEnumerable<Expr> Kids => [E, .. From == null ? [] : new[] { From }, .. To == null ? [] : new[] { To }, .. Step == null ? [] : new[] { Step }];
}
/// <summary>value op ANY (array), or ALL.</summary>
internal sealed record AnyArrayExpr(Expr E, string Op, bool All, bool Not, Expr Array) : Expr
{
    /// <summary>Whether one parameter can stand for a list of one.</summary>
    public bool One { get; init; }
    /// <summary>In DuckDB, value IN list without parentheses.</summary>
    public bool In { get; init; }
    public override IEnumerable<Expr> Kids => [E, Array];
}
internal sealed record FunctionExpr(string Name, List<Expr> Args) : Expr
{
    /// <summary>The name it gives to a column, if that is another.</summary>
    public string? Shown { get; init; }
    /// <summary>The name as it was written, with its schema, for functions of a database's own.</summary>
    public ObjectName? Called { get; init; }
    /// <summary>In Oracle, the parts of a name such as package.function.</summary>
    public string[]? Path { get; init; }
    /// <summary>The names of arguments that were given by name; null for those before them.</summary>
    public List<string?>? Names { get; init; }
    /// <summary>In PL/SQL, the places in a(1 => x, 5 => y).</summary>
    public List<Expr>? Keys { get; init; }
    public bool Variadic { get; init; }
    /// <summary>In DuckDB, whether it is INTERVAL 1 DAY, which makes a number of whatever is given.</summary>
    public bool Unit { get; init; }
    public bool Star { get; init; }
    public bool Distinct { get; init; }
    public Expr? Filter { get; init; }
    public List<SortItem>? WithinGroup { get; init; }
    public WindowSpec? Over { get; init; }
    public bool IgnoreNulls { get; init; }
    /// <summary>KEEP (DENSE_RANK FIRST ORDER BY ...) of Oracle: only the rows that come first count, or with Last those that come last.</summary>
    public (List<SortItem> Order, bool Last)? Keep { get; init; }
    /// <summary>Options of the JSON functions, such as ABSENT ON NULL.</summary>
    public Dictionary<string, object?>? Options { get; init; }
    public override IEnumerable<Expr> Kids =>
    [
        .. Args, .. Filter == null ? [] : new[] { Filter }, .. (WithinGroup ?? []).Select(s => s.E), .. (Keep?.Order ?? []).Select(s => s.E),
        .. (Over?.Partition ?? []), .. (Over?.Order ?? []).Select(s => s.E)
    ];
}

internal sealed record SortItem(Expr E, bool Descending, bool? NullsFirst)
{
    /// <summary>Without ASC and DESC, which a setting of DuckDB can change.</summary>
    public bool Bare { get; init; }
}

internal enum FrameUnit : byte { Rows, Range, Groups }
internal enum BoundKind : byte { UnboundedPreceding, Preceding, CurrentRow, Following, UnboundedFollowing }
internal enum FrameExclusion : byte { NoOthers, CurrentRow, Group, Ties }
internal sealed record FrameBound(BoundKind Kind, Expr? Offset);
internal sealed record WindowSpec(string? Base, List<Expr>? Partition, List<SortItem>? Order, FrameUnit Unit, FrameBound? Start, FrameBound? End, FrameExclusion Exclusion);

// ---- Queries

internal sealed record ObjectName(string? Schema, string Name)
{
    /// <summary>In DuckDB, the database in front of the schema.</summary>
    public string? Database { get; init; }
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
    /// <summary>FOR JSON and FOR XML: all rows as one text.</summary>
    public ForClause? For { get; init; }
}

internal sealed record ForClause(string Kind, string? Row, string? Root, bool Nulls, bool Wrapper);

internal sealed record Cte(string Name, List<string>? Columns, Query Query) { public ChangeStatement? Change { get; init; } }

internal abstract record QueryBody;
internal sealed record NestedBody(Query Query) : QueryBody;
internal sealed record ValuesBody(List<List<Expr>> Rows) : QueryBody;
internal enum SetKind : byte { Union, Intersect, Except }
internal sealed record SetBody(SetKind Kind, bool All, QueryBody L, QueryBody R) : QueryBody { public bool ByName { get; init; } }
internal sealed record SelectBody : QueryBody
{
    public bool Distinct { get; init; }
    public List<Expr>? DistinctOn { get; init; }
    public required List<SelectItem> Items { get; init; }
    public List<TableRef> From { get; init; } = [];
    public Expr? Where { get; init; }
    /// <summary>One list of keys for each grouping set, or null without GROUP BY.</summary>
    public List<List<Expr>>? GroupBy { get; init; }
    public Expr? Having { get; init; }
    public Dictionary<string, WindowSpec>? Windows { get; init; }
    public TopClause? Top { get; init; }
    public Expr? Skip { get; init; }
    /// <summary>The table to make, for SELECT INTO.</summary>
    public ObjectName? Into { get; init; }
    public ConnectClause? Connect { get; init; }
    /// <summary>In DuckDB, a condition on window functions, and which rows to take by chance.</summary>
    public Expr? Qualify { get; init; }
    public SampleClause? Sample { get; init; }
}

/// <summary>START WITH and CONNECT BY of Oracle, with ORDER SIBLINGS BY.</summary>
internal sealed record ConnectClause(Expr? Start, Expr By, bool NoCycle, List<SortItem>? Siblings, int Pos);

internal sealed record TopClause(Expr Count, bool Percent, bool Ties);

/// <summary>An expression, or with <c>Star</c> all columns, of one table if <c>Qualifier</c> is given.</summary>
internal sealed record SelectItem(Expr? E, string? Alias, bool Star, string[]? Qualifier, int Pos)
{
    /// <summary>In Oracle, whether the alias is only the text of the expression. Tables and views need a real one.</summary>
    public bool Unnamed { get; init; }
    /// <summary>In DuckDB, what is different from all columns.</summary>
    public StarChange? Change { get; init; }
}

internal abstract record TableRef { public int Pos { get; init; } = -1; }
internal sealed record NamedTable(ObjectName Name, string? Alias, List<string>? Columns) : TableRef;
internal sealed record DerivedTable(Query Query, bool Lateral, string? Alias, List<string>? Columns) : TableRef;
internal enum JoinKind : byte { Inner, Left, Right, Full, Semi, Anti, Positional }
internal sealed record JoinTable(JoinKind Kind, TableRef L, TableRef R, Expr? On, List<string>? Using, bool Natural) : TableRef
{
    /// <summary>ASOF JOIN of DuckDB, which takes only the nearest row.</summary>
    public bool Asof { get; init; }
}
/// <summary>A function that gives rows. With names columns, their types, and where they are in the JSON.</summary>
internal sealed record FunctionTable(string Name, List<Expr> Args, List<(string Name, SqlType Type, string? Path, bool Json)>? With, string? Alias, List<string>? Columns) : TableRef
{
    /// <summary>In PostgreSQL, the call, and whether the rows are numbered.</summary>
    public Expr? Call { get; init; }
    public bool Ordinality { get; init; }
    /// <summary>In COPY of DuckDB, the columns that the file fills, whose types are known.</summary>
    public (string Name, SqlType Type)[]? Known { get; init; }
    /// <summary>For JSON_TABLE of MySQL and Oracle.</summary>
    public List<JsonColumn>? Json { get; init; }
    /// <summary>In Oracle, whether a text that is not JSON is an error, and not no rows.</summary>
    public bool JsonFails { get; init; }
}
/// <summary>A column of JSON_TABLE. Without a type it counts the rows, or with Nested stands for columns of its own. Empty and Error are ERROR, or a text, or null for NULL.</summary>
internal sealed record JsonColumn(string Name, SqlType? Type, string Path, List<JsonColumn>? Nested)
{
    public bool Exists { get; init; }
    public (bool Fails, string? Text) Empty { get; init; }
    public (bool Fails, string? Text) Error { get; init; }
    /// <summary>In Oracle, FORMAT JSON: the column has the JSON itself.</summary>
    public bool Format { get; init; }
    public string? Wrapper { get; init; }
}
/// <summary>What SHOW of MySQL gives: of a table or another thing, in a database, and only what is like a text.</summary>
internal sealed record ShowTable(string Kind, ObjectName? Of, string? Db, string? Like) : TableRef;
internal sealed record PivotTable(TableRef Source, FunctionExpr Call, ColumnExpr For, List<string> Values, string Alias) : TableRef;
internal sealed record UnpivotTable(TableRef Source, string Value, string For, List<string> Columns, string Alias) : TableRef;
/// <summary>PIVOT of Oracle: several aggregates, for several columns. The name of a value is its alias or its text.</summary>
internal sealed record OraclePivot(TableRef Source, List<(FunctionExpr Call, string? Alias)> Calls, List<ColumnExpr> For, List<(List<Expr> Values, string Name)> In, string? Alias) : TableRef;
internal sealed record OracleUnpivot(TableRef Source, bool Nulls, List<string> Values, List<string> For, List<(List<string> Columns, List<Expr>? As)> In, string? Alias) : TableRef;
internal enum DeltaKind : byte { Final, New, Old }
internal sealed record DeltaTable(DeltaKind Kind, Statement Change, string? Alias, List<string>? Columns) : TableRef;

// ---- Statements

internal abstract record Statement
{
    /// <summary>Whether it needs the write lock.</summary>
    public bool Writes { get; init; }
    public string Text { get; init; } = "";
    /// <summary>The variables of the function it stands in.</summary>
    public NameBlock? Names { get; init; }
    /// <summary>What names mean in PL/SQL.</summary>
    public PsScope? Scope { get; init; }
    /// <summary>Whether it sets variables of the session while it runs.</summary>
    public bool Assigns { get; init; }
    /// <summary>Whether it changes only temporary tables, which needs no lock.</summary>
    public bool Temporary { get; init; }
    /// <summary>Its line in the batch or procedure, counted from 1.</summary>
    public int Line { get; init; }
}

internal sealed record QueryStatement(Query Query) : Statement
{
    /// <summary>WITH FUNCTION of Oracle.</summary>
    public List<PsDeclaration>? Locals { get; init; }
    /// <summary>Whether FOR UPDATE stands behind it, so that WHERE CURRENT OF can ask for its rows.</summary>
    public bool Locks { get; init; }
}
/// <summary>Accepted, but without an effect here, such as GRANT in some dialects.</summary>
internal sealed record NoStatement : Statement;
/// <summary>Definitions that stand in one statement.</summary>
internal sealed record SeveralStatement(List<Statement> Parts) : Statement;
internal sealed record ExplainStatement(Statement Inner) : Statement;

/// <summary>INSERT, UPDATE, DELETE and MERGE, with what SQL Server adds to them.</summary>
internal abstract record ChangeStatement : Statement
{
    public int Pos { get; init; } = -1;
    public List<Cte>? With { get; init; }
    public TopClause? Top { get; init; }
    /// <summary>UPDATE ... FROM and DELETE ... FROM.</summary>
    public List<TableRef>? From { get; init; }
    public OutputClause? Output { get; init; }
    public OutputClause? OutputInto { get; init; }
    /// <summary>For IGNORE of MySQL, which makes errors warnings.</summary>
    public bool Ignores { get; init; }
    /// <summary>The other name of the table in INSERT, and what to do with rows that exist.</summary>
    public string? As { get; init; }
    public ConflictClause? Conflict { get; init; }
    /// <summary>The parameters that RETURNING ... INTO of Oracle fills.</summary>
    public int[]? ReturnsInto { get; init; }
}
/// <summary>ON CONFLICT: which keys or constraint, and what to set; nothing without Set.</summary>
internal sealed record ConflictClause(List<Expr>? Keys, Expr? KeysWhere, string? Constraint, List<Assignment>? Set, Expr? Where)
{
    public int Pos { get; init; }
    /// <summary>The keys as they were written, to find an index on an expression.</summary>
    public List<string> Texts { get; init; } = [];
    /// <summary>INSERT OR REPLACE of DuckDB, which sets all columns that are given.</summary>
    public bool Replaces { get; init; }
}
internal sealed record OutputClause(List<SelectItem> Items, ObjectName? Into, List<string>? Columns);
internal sealed record InsertStatement(ObjectName Table, List<string>? Columns, Query? Source, bool? OverridingSystem) : ChangeStatement
{
    /// <summary>REPLACE of MySQL, and the names that it gives the columns of the new row.</summary>
    public bool Replaces { get; init; }
    /// <summary>UPDATE OR INSERT of Firebird: the columns that find a row which is there; none for the primary key.</summary>
    public List<string>? Matching { get; init; }
    public List<string>? AsColumns { get; init; }
    /// <summary>BY NAME of DuckDB: the columns of the query say where its values go.</summary>
    public bool ByName { get; init; }
}
/// <summary>With an operator, the value is one side of it and the column the other, as in a += 1.</summary>
internal sealed record Assignment(List<string> Columns, Expr Value, int Pos) 
{
    public string? Op { get; init; }
    public string? Table { get; init; }
    /// <summary>The place in an array.</summary>
    public Expr? At { get; init; }
}
/// <summary>An expression that is bound already.</summary>
internal sealed record BoundExpr(X X) : Expr { public string? Text { get; init; } }
internal sealed record UpdateStatement(ObjectName Table, string? Alias, List<Assignment> Set, Expr? Where) : ChangeStatement { public List<SortItem>? OrderBy { get; init; } public Expr? Limit { get; init; } public Expr? Skip { get; init; } }
internal sealed record DeleteStatement(ObjectName Table, string? Alias, Expr? Where) : ChangeStatement
{
    public List<SortItem>? OrderBy { get; init; }
    public Expr? Limit { get; init; }
    public Expr? Skip { get; init; }
    /// <summary>The tables whose rows go, if several are joined.</summary>
    public List<ObjectName>? Targets { get; init; }
}
/// <summary>SELECT ... INTO of MySQL. Variables of the session have an @ in front.</summary>
internal sealed record SelectIntoStatement(QueryStatement Query, List<string> Variables) : Statement;
internal sealed record MergeStatement(ObjectName Table, string? Alias, TableRef Source, Expr On, List<MergeClause> Clauses) : ChangeStatement { public List<string>? Using { get; init; } }
/// <summary>Set updates, neither deletes, and Values inserts.</summary>
internal sealed record MergeClause(bool Matched, Expr? Condition, List<Assignment>? Set, List<string>? Columns, List<Expr>? Values)
{
    /// <summary>For rows of the target that no row of the source matches.</summary>
    public bool BySource { get; init; }
    /// <summary>DO NOTHING.</summary>
    public bool Nothing { get; init; }
    /// <summary>DELETE WHERE of Oracle: which of the rows just changed go.</summary>
    public Expr? Gone { get; init; }
    /// <summary>In DuckDB, whether the columns of the source are all set or inserted, by their NAME or POSITION.</summary>
    public string? Whole { get; init; }
    /// <summary>ERROR of DuckDB, perhaps with a message.</summary>
    public bool Fails { get; init; }
    public Expr? Message { get; init; }
}
/// <summary>INSERT ALL and INSERT FIRST of Oracle. A branch without a condition takes every row, or as ELSE those that no other took.</summary>
internal sealed record InsertAllStatement(bool First, List<InsertBranch> Branches, Query Source) : ChangeStatement;
internal sealed record InsertBranch(Expr? When, bool Else, List<(ObjectName Table, List<string>? Columns, List<Expr>? Values, int Pos)> Into);
internal sealed record TruncateStatement(ObjectName Table, bool RestartIdentity) : Statement
{
    public List<ObjectName>? Also { get; init; }
    public bool Cascade { get; init; }
}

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
    /// <summary>In PostgreSQL, the name that an identity column gives its sequence.</summary>
    public string? Sequence { get; init; }
    /// <summary>Whether the numbers go over the whole range of the type, and start at its end if no start is given.</summary>
    public bool Full { get; init; }
}

/// <summary>An expression kept with the text it came from, because the catalog stores the text.</summary>
internal sealed record SourceExpr(Expr E, string Sql);

internal sealed record ColumnSpec(string Name, SqlType Type)
{
    public string? Collation { get; init; }
    public bool NotNull { get; init; }
    public SourceExpr? Default { get; init; }
    public string? DefaultName { get; init; }
    /// <summary>In MySQL, what the column gets when the row changes; whether it was called NULL; and whether a generated value is stored.</summary>
    public string? OnUpdate { get; init; }
    public bool SaysNull { get; init; }
    /// <summary>Whether it has a collation of its own.</summary>
    public bool Collated { get; init; }
    public bool Stored { get; init; }
    public string? Comment { get; init; }
    /// <summary>Whether rows that exist get the default even if the column can be NULL.</summary>
    public bool WithValues { get; init; }
    public SourceExpr? Generated { get; init; }
    /// <summary>INVISIBLE or VISIBLE, and the name that NOT NULL has as a constraint.</summary>
    public bool? Invisible { get; init; }
    public string? NotNullName { get; init; }
    public SequenceOptions? Identity { get; init; }
    public bool IdentityAlways { get; init; }
    /// <summary>Whether it takes its numbers from a sequence of its own: SERIAL.</summary>
    public bool Serial { get; init; }
    /// <summary>LIKE: the table whose columns stand here.</summary>
    public ObjectName? Like { get; init; }
    public HashSet<string> Including { get; init; } = [];
    public List<ConstraintSpec> Constraints { get; init; } = [];
    /// <summary>In Firebird, its character set.</summary>
    public string? Charset { get; init; }
}

internal enum RefAction : byte { NoAction, Restrict, Cascade, SetNull, SetDefault }
internal abstract record ConstraintSpec
{
    public string? Name { get; set; }
    public bool Deferrable { get; set; }
    public bool Deferred { get; set; }
    /// <summary>Whether it is defined, but does not hold, as with DISABLE; and whether rows that exist need not fit.</summary>
    public bool Off { get; set; }
    public bool Trusts { get; set; }
    /// <summary>Whether it was written behind a column.</summary>
    public string? Column { get; set; }
    /// <summary>USING INDEX of Firebird: DESC or nothing, a colon, and the name of the index.</summary>
    public string? Using { get; set; }
}
internal sealed record KeySpec(bool Primary, List<string> Columns, bool NullsDistinct) : ConstraintSpec
{
    public List<string>? Include { get; init; }
    /// <summary>The index that becomes the constraint.</summary>
    public string? Index { get; init; }
}
internal sealed record CheckSpec(SourceExpr Condition) : ConstraintSpec { public bool Disabled { get; init; } }
/// <summary>A key or index of MySQL, on columns, their beginnings, or expressions.</summary>
internal sealed record MyKeySpec(List<IndexKey> Keys, bool Unique, bool Primary, string Method) : ConstraintSpec;
internal sealed record TableOptions { public long? AutoIncrement { get; init; } public string? Comment { get; init; } public Variant? Collation { get; init; } }
/// <summary>An index that is defined with its table.</summary>
internal sealed record IndexSpec(List<string> Columns, bool Unique, SourceExpr? Filter, bool ExcludeNulls) : ConstraintSpec;
internal sealed record ForeignSpec(List<string> Columns, ObjectName Target, List<string>? TargetColumns, RefAction OnDelete, RefAction OnUpdate) : ConstraintSpec;

internal sealed record CreateTableStatement(ObjectName Name, List<ColumnSpec> Columns, List<ConstraintSpec> Constraints, bool IfNotExists) : Statement
{
    public Query? As { get; init; }
    public List<string>? AsColumns { get; init; }
    public bool WithData { get; init; }
    /// <summary>The text of the query, for a materialized view.</summary>
    public string? Materialized { get; init; }
    public bool OwnSession { get; init; }
    /// <summary>What COMMIT does to a temporary table: PRESERVE, DELETE or DROP.</summary>
    public string OnCommit { get; init; } = "PRESERVE";
    /// <summary>Whether the definition is for everybody, but the rows for one session.</summary>
    public bool Global { get; init; }
    /// <summary>OR REPLACE of DuckDB.</summary>
    public bool Replace { get; init; }
    public TableOptions? Options { get; init; }
    /// <summary>The table whose columns and indexes it gets.</summary>
    public ObjectName? Like { get; init; }
}
internal sealed record CreateViewStatement(ObjectName Name, List<string>? Columns, Query Query, string Sql, bool Replace) : Statement
{
    public bool MustExist { get; init; }
    public bool IfNotExists { get; init; }
    public bool OwnSession { get; init; }
    /// <summary>Whether it may refer to what is not there, and what it says about changes: CHECK or READ, and a name for that.</summary>
    public bool Force { get; init; }
    public string? Check { get; init; }
    public string? CheckName { get; init; }
}
internal sealed record CreateIndexStatement(string Name, ObjectName Table, List<string> Columns, bool Unique, bool IfNotExists) : Statement
{
    /// <summary>Whether rows with NULL are left out of the check that values are unique.</summary>
    public bool ExcludeNulls { get; init; }
    public SourceExpr? Filter { get; init; }
    /// <summary>In PostgreSQL, what it is on: columns or expressions, with what stands behind them.</summary>
    public List<IndexKey>? Keys { get; init; }
    public List<string>? Include { get; init; }
    public string Method { get; init; } = "btree";
}
internal sealed record IndexKey(SourceExpr E, string Options);
/// <summary>CREATE TYPE ... AS ENUM.</summary>
internal sealed record CreateEnumStatement(ObjectName Name, List<string> Labels) : Statement;
/// <summary>ALTER TYPE: adds a value, before or after another one if given, or renames one.</summary>
internal sealed record AlterEnumStatement(ObjectName Name, string Label, string? NewName, string? Neighbour, bool Before, bool IfNotExists) : Statement;
internal sealed record CreateDomainStatement(ObjectName Name, SqlType Type, bool NotNull, SourceExpr? Default, List<(string? Name, SourceExpr Condition)> Checks) : Statement
{
    public string? Collation { get; init; }
    public string? Charset { get; init; }
}
/// <summary>What: SET NOT NULL, DROP NOT NULL, SET DEFAULT, DROP DEFAULT, ADD or DROP.</summary>
internal sealed record AlterDomainStatement(ObjectName Name, string What, string? Constraint, SourceExpr? E, bool IfExists) : Statement;
internal sealed record RefreshStatement(ObjectName Name, bool WithData) : Statement;
internal sealed record CreateSequenceStatement(ObjectName Name, SequenceOptions Options, bool IfNotExists) : Statement
{
    public (ObjectName Table, string Column)? Owner { get; init; }
    public bool OwnSession { get; init; }
    public bool Replace { get; init; }
}
internal sealed record AlterSequenceStatement(ObjectName Name, SequenceOptions Options, HashSet<string> Given) : Statement
{
    /// <summary>SET GENERATOR of Firebird: the number counts as given already.</summary>
    public bool IsGiven { get; init; }
    public bool IfExists { get; init; }
    /// <summary>OWNED BY, or null for NONE.</summary>
    public (ObjectName Table, string Column)? Owner { get; init; }
}
internal sealed record CreateSchemaStatement(string Name, bool IfNotExists) : Statement { public string? Database { get; init; } }
internal sealed record DropStatement(string Kind, ObjectName Name, bool IfExists, bool Cascade) : Statement
{
    public ObjectName? On { get; init; }
    public List<ObjectName>? Also { get; init; }
    public bool OnlyTemporary { get; init; }
    /// <summary>The types that say which function of a name is meant.</summary>
    public List<SqlType>? Types { get; init; }
}
internal sealed record RenameStatement(string Kind, ObjectName Name, string To) : Statement
{
    public bool IfExists { get; init; }
    public List<SqlType>? Types { get; init; }
}
/// <summary>Without a schema, to that of the session.</summary>
internal sealed record MoveStatement(string Kind, ObjectName Name, string? Schema) : Statement
{
    public bool IfExists { get; init; }
    public List<SqlType>? Types { get; init; }
}

/// <summary>Column is null for a comment on the table or view itself.</summary>
internal sealed record CommentStatement(ObjectName Name, string? Column, string Comment) : Statement;
internal sealed record CreateSynonymStatement(ObjectName Name, ObjectName Target, bool Replace, bool IfNotExists) : Statement;
/// <summary>Only makes sure that something is there, as for ALTER INDEX ... REBUILD.</summary>
internal sealed record TouchStatement(string Kind, ObjectName Name) : Statement;

internal abstract record AlterAction;
/// <summary>MODIFY of Oracle: what the column says, all else stays.</summary>
internal sealed record ModifyColumn(ColumnSpec Column, bool HasType, bool DropsIdentity) : AlterAction;
/// <summary>ENABLE and DISABLE of a constraint: by name, by columns, or without both the primary key.</summary>
internal sealed record SwitchConstraint(string? Name, List<string>? Columns, bool On, bool Checks, bool Cascade) : AlterAction;
internal sealed record DropUnique(List<string> Columns, bool Cascade) : AlterAction;
internal sealed record DropColumns(List<string> Names, bool Cascade) : AlterAction;
internal sealed record SetReadOnly(bool On) : AlterAction;
internal sealed record AddColumn(ColumnSpec Column, bool IfNotExists) : AlterAction
{
    /// <summary>In MySQL, the column behind which it goes; empty for the first place.</summary>
    public string? Place { get; init; }
}
/// <summary>MODIFY and CHANGE of MySQL, which define a column anew.</summary>
internal sealed record ReplaceColumn(string Old, ColumnSpec Column) : AlterAction { public string? Place { get; init; } }
/// <summary>Kind: PRIMARY, FOREIGN, INDEX, CHECK, or CONSTRAINT for whichever has the name.</summary>
internal sealed record DropKey(string Kind, string Name) : AlterAction;
internal sealed record RenameTable(ObjectName To) : AlterAction;
/// <summary>Converts also says that columns with text get the collation.</summary>
internal sealed record ChangeOptions(TableOptions Options, bool Converts) : AlterAction;
internal sealed record DropColumn(string Name, bool IfExists, bool Cascade) : AlterAction;
internal sealed record AddConstraint(ConstraintSpec Constraint) : AlterAction { public bool NoCheck { get; init; } }
/// <summary>Switches checks and foreign keys on or off; all of the table without names.</summary>
internal sealed record EnableConstraints(List<string>? Names, bool On, bool Check) : AlterAction;
/// <summary>Without a name, the primary key.</summary>
internal sealed record DropConstraint(string? Name, bool IfExists, bool Cascade) : AlterAction;
internal sealed record RenameColumn(string From, string To) : AlterAction;
internal sealed record RenameConstraint(string From, string To) : AlterAction;
internal sealed record DeferConstraint(string Name, bool Deferrable, bool Deferred) : AlterAction;
internal sealed record EnableTrigger(string? Name, bool On) : AlterAction;
internal enum ColumnChange : byte { Type, SetDefault, DropDefault, SetNotNull, DropNotNull, DropIdentity, AddIdentity, RestartIdentity, DropExpression, Reseed, SetIdentity }
internal sealed record AlterColumn(string Name, ColumnChange Change) : AlterAction
{
    public SqlType? Type { get; init; }
    public SourceExpr? Default { get; init; }
    /// <summary>What to make the new values of.</summary>
    public SourceExpr? Using { get; init; }
    public HashSet<string>? Given { get; init; }
    public bool IfExists { get; init; }
    public string? ConstraintName { get; init; }
    /// <summary>What a change of the type says about NULL.</summary>
    public bool? Nullable { get; init; }
    public SequenceOptions? Identity { get; init; }
    public bool Always { get; init; }
}
internal sealed record AlterTableStatement(ObjectName Name, List<AlterAction> Actions) : Statement { public bool IfExists { get; init; } }

// ---- Programs of statements

/// <summary>Statements that share variables. Slots of parameters that it assigns are given back to the client.</summary>
internal sealed record BatchStatement(List<Statement> Body, (int Slot, SqlType Type)[] Variables, int[] Assigned) : Statement;
internal sealed record BlockStatement(List<Statement> Body) : Statement;
internal sealed record AssignStatement(int Slot, QueryStatement Value) : Statement;
/// <summary>The condition gives 1 or 0.</summary>
internal sealed record IfStatement(QueryStatement Condition, Statement Then, Statement? Else) : Statement;
internal sealed record WhileStatement(QueryStatement Condition, Statement Body) : Statement;
internal enum Jump : byte { None, Break, Continue, Return }
internal sealed record JumpStatement(Jump Jump, QueryStatement? Value) : Statement;
internal sealed record TryStatement(List<Statement> Body, List<Statement> Handler) : Statement;
internal sealed record PrintStatement(QueryStatement Value) : Statement;
/// <summary>Without parts, the error that is being handled once more.</summary>
internal sealed record ThrowStatement(QueryStatement[]? Parts) : Statement;
internal sealed record RaiseStatement(QueryStatement[] Parts) : Statement;
internal sealed record WaitStatement(QueryStatement Delay) : Statement;
/// <summary>Without a name, the text is what runs.</summary>
internal sealed record CallStatement(ObjectName? Name, QueryStatement? Source, List<Argument> Arguments, int Result) : Statement
{
    public int Pos { get; init; }
    /// <summary>Whether the text is the name of a procedure, as in EXEC @name.</summary>
    public bool NamesProcedure { get; init; }
}
/// <summary>Without a value, the default. The slot takes what an output parameter gives.</summary>
internal sealed record Argument(string? Name, QueryStatement? Value, int Slot);
/// <summary>INSERT INTO ... EXEC.</summary>
internal sealed record InsertCallStatement(InsertStatement Insert, CallStatement Call) : Statement;
internal sealed record CreateProcedureStatement(ObjectName Name, string Sql, bool Replace, bool MustExist) : Statement;

internal sealed record ProcedureParameter(string Name, int Slot, SqlType Type, QueryStatement? Default, bool Output);
internal sealed record Procedure(List<ProcedureParameter> Parameters, BatchStatement Body, int Slots);

/// <summary>Sets a variable for each row, and has its value.</summary>
internal sealed record AssignExpr(int Slot, Expr E) : Expr { public override IEnumerable<Expr> Kids => [E]; }

internal enum TxAction : byte { Begin, Commit, Rollback, Savepoint, RollbackTo, Release }
internal sealed record TransactionStatement(TxAction Action, string? Savepoint, System.Data.IsolationLevel? Isolation) : Statement
{
    public bool ReadOnly { get; init; }
    /// <summary>Whether the next transaction begins at once.</summary>
    public bool Chain { get; init; }
}
internal sealed record SetStatement(string What, object? Value) : Statement;
/// <summary>SET of MySQL. Each value is a query of its own, or null for DEFAULT.</summary>
internal sealed record SettingsStatement(List<(string Name, bool Variable, QueryStatement? Value)> Items) : Statement;

/// <summary>Everything in one command text. Parameters are numbered in order of appearance; equal names share a number.</summary>
internal sealed record Script(string Text, List<Statement> Statements, List<string?> Parameters)
{
    public Dialect Dialect { get; init; } = Dialect.Iso;
    /// <summary>Whether a parameter is a variable of the script itself.</summary>
    public bool IsVariable(int i) => Parameters[i] is ['\0', ..];
}
