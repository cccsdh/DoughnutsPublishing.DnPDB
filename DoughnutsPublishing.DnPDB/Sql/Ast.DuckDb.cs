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
