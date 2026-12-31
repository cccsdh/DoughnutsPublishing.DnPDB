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
        if (((DnpDbConnection)DbConnection).Dialect == DnpDialect.MySql == options.MySql) return;
        DbConnection.Close();
        throw new InvalidOperationException(options.MySql ? "The connection string says Dialect=MYSQL, but the database has another dialect." : "The database has the dialect of MySQL, for which EF Core writes other SQL. Add Dialect=MYSQL to the connection string.");
    }
}
