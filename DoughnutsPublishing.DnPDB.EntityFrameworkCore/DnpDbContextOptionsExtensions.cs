using System.Data.Common;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;

// The namespace users of UseSqlServer and the like already have in scope
namespace Microsoft.EntityFrameworkCore;

public static class DnpDbContextOptionsExtensions
{
    /// <summary>Uses a DnPDB database: <c>Database=name</c> in memory, or <c>File=path</c>. A database that belongs to one connection (<c>:memory:</c>)
    /// is new for every context; to share one, pass an open connection.</summary>
    public static DbContextOptionsBuilder UseDnPDB(this DbContextOptionsBuilder options, string connectionString, Action<DnpDbContextOptionsBuilder>? configure = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return Apply(options, (DnpOptionsExtension)Current(options).WithConnectionString(connectionString), configure);
    }

    /// <summary>Uses an existing connection, which the caller disposes.</summary>
    public static DbContextOptionsBuilder UseDnPDB(this DbContextOptionsBuilder options, DbConnection connection, Action<DnpDbContextOptionsBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Apply(options, (DnpOptionsExtension)Current(options).WithConnection(connection), configure);
    }

    public static DbContextOptionsBuilder<TContext> UseDnPDB<TContext>(this DbContextOptionsBuilder<TContext> options, string connectionString,
        Action<DnpDbContextOptionsBuilder>? configure = null) where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)UseDnPDB((DbContextOptionsBuilder)options, connectionString, configure);

    public static DbContextOptionsBuilder<TContext> UseDnPDB<TContext>(this DbContextOptionsBuilder<TContext> options, DbConnection connection,
        Action<DnpDbContextOptionsBuilder>? configure = null) where TContext : DbContext =>
        (DbContextOptionsBuilder<TContext>)UseDnPDB((DbContextOptionsBuilder)options, connection, configure);

    private static DnpOptionsExtension Current(DbContextOptionsBuilder options) => options.Options.FindExtension<DnpOptionsExtension>() ?? new DnpOptionsExtension();

    private static DbContextOptionsBuilder Apply(DbContextOptionsBuilder options, DnpOptionsExtension extension, Action<DnpDbContextOptionsBuilder>? configure)
    {
        ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(extension);
        configure?.Invoke(new DnpDbContextOptionsBuilder(options));
        return options;
    }
}
