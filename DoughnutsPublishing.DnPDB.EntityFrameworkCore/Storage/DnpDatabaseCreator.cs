using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

/// <summary>Creates and deletes databases. One in memory that is created here stays until it is deleted, also without connections.</summary>
public sealed class DnpDatabaseCreator(RelationalDatabaseCreatorDependencies dependencies) : RelationalDatabaseCreator(dependencies)
{
    private DnpDbConnection Connection => (DnpDbConnection)Dependencies.Connection.DbConnection;

    public override bool Exists() => Connection.DatabaseExists();
    public override void Create() => DnpDatabase.Create(Connection.ConnectionString);
    public override void Delete() => Connection.DeleteDatabase();

    public override bool HasTables()
    {
        Dependencies.Connection.Open();
        try
        {
            using var command = Connection.CreateCommand();
            command.CommandText = Connection.Dialect == DnpDialect.Firebird ? "SELECT COUNT(*) FROM RDB$RELATIONS WHERE RDB$SYSTEM_FLAG = 0" : "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE UPPER(TABLE_SCHEMA) NOT IN ('INFORMATION_SCHEMA', 'PG_CATALOG')";
            return Convert.ToInt64(command.ExecuteScalar()) > 0;
        }
        finally { Dependencies.Connection.Close(); }
    }

    // Nothing here waits for anything but the processor
    public override Task<bool> ExistsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Exists());
    public override Task<bool> HasTablesAsync(CancellationToken cancellationToken = default) => Task.FromResult(HasTables());
    public override Task CreateAsync(CancellationToken cancellationToken = default) { Create(); return Task.CompletedTask; }
    public override Task DeleteAsync(CancellationToken cancellationToken = default) { Delete(); return Task.CompletedTask; }
}
