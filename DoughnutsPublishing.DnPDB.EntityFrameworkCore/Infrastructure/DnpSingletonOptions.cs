using Microsoft.EntityFrameworkCore.Infrastructure;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;

/// <summary>The dialect of the database, for which the SQL is written. EF keeps the services of each apart.</summary>
public sealed class DnpSingletonOptions : ISingletonOptions
{
    public DnpDialect Dialect { get; internal set; }

    /// <summary>MySQL is the one dialect that ISO SQL does not fit into: there "a" is a string, and || means OR.</summary>
    internal bool MySql => Dialect == DnpDialect.MySql;

    public void Initialize(IDbContextOptions options) => Dialect = DialectOf(options);

    public void Validate(IDbContextOptions options)
    {
        if (DialectOf(options) == DnpDialect.MySql != MySql) throw new InvalidOperationException("One internal service provider cannot serve databases with the dialect of MySQL and others.");
    }

    private static DnpDialect DialectOf(IDbContextOptions options) => options.FindExtension<DnpOptionsExtension>()?.Dialect ?? DnpDialect.Iso;
}
