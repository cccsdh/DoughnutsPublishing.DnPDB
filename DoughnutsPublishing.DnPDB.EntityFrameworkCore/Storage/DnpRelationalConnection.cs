using System.Data.Common;
using DoughnutsPublishing.DnPDB;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

public sealed class DnpRelationalConnection(RelationalConnectionDependencies dependencies, DnpSingletonOptions options) : RelationalConnection(dependencies)
{
    protected override DbConnection CreateDbConnection() => new DnpDbConnection(GetValidatedConnectionString());

    protected override void OpenDbConnection(bool errorsExpected)
    {
        base.OpenDbConnection(errorsExpected);
        Check();
    }

    protected override async Task OpenDbConnectionAsync(bool errorsExpected, CancellationToken cancellationToken)
    {
        await base.OpenDbConnectionAsync(errorsExpected, cancellationToken).ConfigureAwait(false);
        Check();
    }

    // The SQL is written before anything is opened
    private void Check()
    {
        var (has, writes) = (DnpSingletonOptions.Written(((DnpDbConnection)DbConnection).Dialect ?? DnpDialect.Iso), DnpSingletonOptions.Written(options.Dialect));
        if (has == writes) return;
        DbConnection.Close();
        throw new InvalidOperationException(writes != DnpDialect.Iso ? $"The connection string says Dialect={writes.ToString().ToUpperInvariant()}, but the database has another dialect."
            : $"The database has the dialect of {(has switch { DnpDialect.MySql => "MySQL", DnpDialect.Oracle => "Oracle", DnpDialect.Firebird => "Firebird", _ => "DuckDB" })}, for which EF Core writes other SQL. Add Dialect={has.ToString().ToUpperInvariant()} to the connection string.");
    }
}
