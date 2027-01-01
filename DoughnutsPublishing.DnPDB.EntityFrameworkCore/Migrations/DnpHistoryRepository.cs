using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Migrations;

/// <summary>The table of applied migrations, and the lock that lets one migrator work at a time.</summary>
public sealed class DnpHistoryRepository(HistoryRepositoryDependencies dependencies, DnpSingletonOptions options) : HistoryRepository(dependencies)
{
    protected override string ExistsSql => options.Firebird ? $"SELECT COUNT(*) FROM RDB$RELATIONS WHERE RDB$RELATION_NAME = {Literal(TableName)}" : options.Oracle ? $"SELECT COUNT(*) FROM ALL_TABLES WHERE TABLE_NAME = {Literal(TableName)} AND OWNER = {(TableSchema == null ? "SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA')" : Literal(TableSchema))}" : $"""
        SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = {Literal(TableName)} AND TABLE_SCHEMA = {(TableSchema == null ? (options.MySql ? "DATABASE()" : "CURRENT_SCHEMA") : Literal(TableSchema))}
        """;

    private string Literal(string s) => Dependencies.TypeMappingSource.GetMapping(typeof(string)).GenerateSqlLiteral(s);

    protected override bool InterpretExistsResult(object? value) => Convert.ToInt64(value) > 0;

    // Firebird has no IF NOT EXISTS
    public override string GetCreateIfNotExistsScript() => options.Firebird
        ? $"EXECUTE BLOCK AS BEGIN IF (NOT EXISTS (SELECT 1 FROM RDB$RELATIONS WHERE RDB$RELATION_NAME = {Literal(TableName)})) THEN EXECUTE STATEMENT {Literal(GetCreateScript().Trim().TrimEnd(';'))}; END;{Environment.NewLine}"
        : GetCreateScript().Replace("CREATE TABLE", "CREATE TABLE IF NOT EXISTS").Replace("CREATE SCHEMA IF NOT EXISTS IF NOT EXISTS", "CREATE SCHEMA IF NOT EXISTS");

    public override string GetBeginIfNotExistsScript(string migrationId) => throw NoConditions();
    public override string GetBeginIfExistsScript(string migrationId) => throw NoConditions();
    public override string GetEndIfScript() => throw NoConditions();
    private static NotSupportedException NoConditions() => new("DnPDB has no statements that run on a condition, so scripts cannot be idempotent. Generate one between two migrations: dotnet ef migrations script From To.");

    // Not a lock that ends with the transaction: EF commits after every migration, and another migrator could come in between
    private const string LockName = "EF Core migrations";

    public override LockReleaseBehavior LockReleaseBehavior => LockReleaseBehavior.Connection;

    public override IMigrationsDatabaseLock AcquireDatabaseLock()
    {
        Dependencies.Connection.Open();
        try { return new Lock(this, Dependencies.Connection, ((DnpDbConnection)Dependencies.Connection.DbConnection).AcquireLock(LockName)); }
        catch { Dependencies.Connection.Close(); throw; }
    }

    public override async Task<IMigrationsDatabaseLock> AcquireDatabaseLockAsync(CancellationToken cancellationToken = default)
    {
        await Dependencies.Connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var held = await ((DnpDbConnection)Dependencies.Connection.DbConnection).AcquireLockAsync(LockName, cancellationToken).ConfigureAwait(false);
            return new Lock(this, Dependencies.Connection, held);
        }
        catch { await Dependencies.Connection.CloseAsync().ConfigureAwait(false); throw; }
    }

    // Keeps the connection open, because the lock ends with it
    private sealed class Lock(IHistoryRepository repository, IRelationalConnection connection, IDisposable held) : IMigrationsDatabaseLock
    {
        private IDisposable? _held = held;
        public IHistoryRepository HistoryRepository => repository;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _held, null) is not { } held) return;
            held.Dispose();
            connection.Close();
        }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
