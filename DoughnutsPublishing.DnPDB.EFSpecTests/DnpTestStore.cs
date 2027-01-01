using DoughnutsPublishing.DnPDB.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace DoughnutsPublishing.DnPDB.EFSpecTests;

/// <summary>A database in memory for each store that the suite asks for; with DNPDB_THROUGH_SERVER=1, behind a server.
/// DNPDB_DIALECT=MYSQL runs the suite on another dialect, where not everything can pass.</summary>
public sealed class DnpTestStore(string name, bool shared) : RelationalTestStore(name, shared, new DnpDbConnection($"Database={(shared ? name : name + Guid.NewGuid().ToString("N"))};Keep Alive=true{Server}{Dialect}"))
{
    private static readonly string Server = Environment.GetEnvironmentVariable("DNPDB_THROUGH_SERVER") == "1"
        ? $";Server=localhost;Port={DnpServer.Start(new DnpServerOptions { Port = 0 }).Port}" : "";

    protected override string OpenDelimiter => MySql ? "`" : base.OpenDelimiter;
    protected override string CloseDelimiter => MySql ? "`" : base.CloseDelimiter;
    internal static bool MySql => Dialect.EndsWith("=MYSQL");
    internal static bool Oracle => Dialect.EndsWith("=ORACLE");
    internal static bool Firebird => Dialect.EndsWith("=FIREBIRD");
    internal static string InDialect(string sql) => Firebird ? sql.Replace("VARCHAR", "VARCHAR(100)").Replace("ADD COLUMN", "ADD") : Oracle ? sql.Replace("VARCHAR", "VARCHAR2(100)").Replace("ADD COLUMN", "ADD") : MySql ? sql.Replace('"', '`').Replace("VARCHAR", "VARCHAR(100)") : sql;
    private static readonly string Dialect = Environment.GetEnvironmentVariable("DNPDB_DIALECT") is { Length: > 0 } dialect ? ";Dialect=" + dialect : "";

    protected override async Task InitializeAsync(Func<DbContext> createContext, Func<DbContext, Task>? seed, Func<DbContext, Task>? clean)
    {
        await using var context = createContext();
        if (clean != null) await clean(context);
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
        if (seed != null) await seed(context);
    }

    public override DbContextOptionsBuilder AddProviderOptions(DbContextOptionsBuilder builder) =>
        UseConnectionString ? builder.UseDnPDB(ConnectionString, Configure) : builder.UseDnPDB(Connection, Configure);

    // The suite is about results; without this, EF warns about joins that repeat rows
    private static void Configure(DnpDbContextOptionsBuilder options) => options.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery);

    public override async Task CleanAsync(DbContext context)
    {
        await context.Database.EnsureDeletedAsync();
        await context.Database.EnsureCreatedAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (!Shared) DnpDatabase.Delete(ConnectionString);
    }
}

public sealed class DnpTestStoreFactory : RelationalTestStoreFactory
{
    public static readonly DnpTestStoreFactory Instance = new();
    public override TestStore Create(string storeName) => new DnpTestStore(storeName, false);
    public override TestStore GetOrCreate(string storeName) => new DnpTestStore(storeName, true);
    public override IServiceCollection AddProviderServices(IServiceCollection services) => services.AddEntityFrameworkDnPDB();
}
