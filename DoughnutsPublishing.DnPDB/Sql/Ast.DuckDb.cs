namespace DoughnutsPublishing.DnPDB.Engine;

// What only queries of DuckDB have

/// <summary>* EXCLUDE (a) REPLACE (x + 1 AS b) RENAME (c AS d).</summary>
internal sealed record StarChange(List<string[]> Exclude, List<(Expr E, string Name)> Replace, List<(string From, string To)> Rename);

/// <summary>COLUMNS(...): all columns of a star, or those that a pattern, a list or a function picks. It stands for one expression for each of them.</summary>
internal sealed record ColumnsExpr(SelectItem? Star, Expr? Pattern) : Expr
{
    /// <summary>*COLUMNS(...), which is a list of arguments.</summary>
    public bool Unpack { get; init; }
    /// <summary>* LIKE 'a%' and its kind: the operator between a name and the pattern.</summary>
    public string? Like { get; init; }
    public bool Not { get; init; }
}

/// <summary>ALL, in GROUP BY and ORDER BY.</summary>
internal sealed record AllExpr : Expr;

/// <summary>lambda x, y: x + y</summary>
internal sealed record LambdaExpr(List<string> Params, Expr Body) : Expr { public override IEnumerable<Expr> Kids => [Body]; }

/// <summary>Expressions that take the place of one, while COLUMNS is replaced.</summary>
internal sealed record SpreadExpr(List<Expr> Items) : Expr { public override IEnumerable<Expr> Kids => Items; }

/// <summary>USING SAMPLE and TABLESAMPLE: a number of rows, or a part of them.</summary>
internal sealed record SampleClause(double Size, bool Percent, string? Method, int? Seed);
internal sealed record SampledTable(TableRef Source, SampleClause Sample) : TableRef;

/// <summary>PIVOT. Without values, the data has them.</summary>
internal sealed record DuckPivot(TableRef Source, List<PivotKey> On, List<(Expr E, string? Alias)> Using, List<Expr>? GroupBy, string? Alias, List<string>? Columns) : TableRef;
internal sealed record PivotKey(List<Expr> Keys, List<(List<Expr> Values, string? Alias)>? In, Query? Query)
{
    /// <summary>Whether the keys are one value, as in PIVOT t ON (a, b).</summary>
    public bool Tuple { get; init; }
}
internal sealed record DuckUnpivot(TableRef Source, bool Nulls, List<(List<Expr> Items, string? Alias)> On, string Name, List<string> Values, string? Alias, List<string>? Columns) : TableRef;

// ---- Definitions

/// <summary>NOT NULL, in its place among the constraints of a column.</summary>
internal sealed record NotNullSpec : ConstraintSpec;

/// <summary>A type ('Y') or macro ('M' gives a value, 'F' rows) of DuckDB. A macro is kept as its text from the first parenthesis on.</summary>
internal sealed record CreateDuckStatement(char Kind, ObjectName Name, string Sql) : Statement
{
    public bool Replace { get; init; }
    public bool IfNotExists { get; init; }
    public bool OwnSession { get; init; }
    public SqlType? Type { get; init; }
    /// <summary>The query whose rows are the values of an ENUM.</summary>
    public Query? Labels { get; init; }
}

/// <summary>A trigger of DuckDB: one change, which sees the rows that fired it.</summary>
internal sealed record CreateDuckTriggerStatement(string Name, ObjectName Table, TriggerDef Def) : Statement
{
    public bool Replace { get; init; }
    public bool IfNotExists { get; init; }
}

/// <summary>COMMENT ON in DuckDB. Without a text, the comment goes away.</summary>
internal sealed record CommentDuckStatement(string Kind, ObjectName Name, string? Column, string? Comment) : Statement;

/// <summary>One of the forms of a macro: its parameters, and the text of an expression or query.</summary>
internal sealed record DuckMacro(List<(string Name, SqlType? Type, string? Default)> Params, string Body);

/// <summary>The parameter of a macro, while the macro is being defined.</summary>
internal sealed record ParameterExpr(string Name) : Expr;

/// <summary>DESCRIBE, SHOW and SUMMARIZE, as statements and in FROM.</summary>
internal sealed record DuckShow(string Kind, string? Name, Query? Query, string? Alias) : TableRef;

// ---- What the session does itself, mostly by running other statements

internal abstract record DuckStatement : Statement;

/// <summary>An option of COPY, EXPORT or ATTACH. Without a value it is on.</summary>
internal sealed record DuckOption(string Name, Expr? Value);
/// <summary>COPY: from a file into a table, or a table or query into a file.</summary>
internal sealed record CopyDuckStatement(ObjectName? Table, List<string>? Columns, Query? Query, bool From, Expr Path, List<DuckOption> Options) : DuckStatement;
/// <summary>EXPORT DATABASE and IMPORT DATABASE.</summary>
internal sealed record ExportDuckStatement(bool Import, Expr Path, List<DuckOption> Options) : DuckStatement;
internal sealed record PrepareDuckStatement(string Name, Script Script) : DuckStatement;
internal sealed record ExecuteDuckStatement(string Name, List<(string? Name, Expr Value)> Values) : DuckStatement;
internal sealed record DeallocateDuckStatement(string Name) : DuckStatement;
/// <summary>SET VARIABLE, and RESET VARIABLE without a value.</summary>
internal sealed record VariableDuckStatement(string Name, Expr? Value) : DuckStatement;
internal sealed record AttachDuckStatement(Expr Path, string? Name, bool IfNotExists, bool Replace, List<DuckOption> Options) : DuckStatement;
internal sealed record DetachDuckStatement(string Name, bool IfExists) : DuckStatement;
