using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;

/// <summary>The dialect of the database, for which the SQL is written. EF keeps the services of each apart.</summary>
public sealed class DnpSingletonOptions : ISingletonOptions
{
    public DnpDialect Dialect { get; internal set; }

    /// <summary>MySQL is the one dialect that ISO SQL does not fit into: there "a" is a string, and || means OR.</summary>
    internal bool MySql => Dialect == DnpDialect.MySql;
    /// <summary>Oracle has types of its own, and '' is NULL.</summary>
    internal bool Oracle => Dialect == DnpDialect.Oracle;
    /// <summary>In DuckDB a quotient of whole numbers has decimals, and NULL comes last.</summary>
    internal bool Duck => Dialect == DnpDialect.DuckDb;
    /// <summary>Firebird has no intervals, no schemas and no SELECT without FROM.</summary>
    internal bool Firebird => Dialect == DnpDialect.Firebird;
    /// <summary>The dialects that get SQL of their own; all others count as ISO.</summary>
    internal static DnpDialect Written(DnpDialect dialect) => dialect is DnpDialect.MySql or DnpDialect.Oracle or DnpDialect.DuckDb or DnpDialect.Firebird ? dialect : DnpDialect.Iso;

    public void Initialize(IDbContextOptions options) => Dialect = DialectOf(options);

    public void Validate(IDbContextOptions options)
    {
        if (Written(DialectOf(options)) != Written(Dialect)) throw new InvalidOperationException("One internal service provider cannot serve databases with the dialect of MySQL, Oracle, DuckDB or Firebird and others.");
    }

    private static DnpDialect DialectOf(IDbContextOptions options) => options.FindExtension<DnpOptionsExtension>()?.Dialect ?? DnpDialect.Iso;
}
