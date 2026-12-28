using System.Data.Common;
using DoughnutsPublishing.DnPDB;
using Microsoft.EntityFrameworkCore.Storage;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;

public sealed class DnpRelationalConnection(RelationalConnectionDependencies dependencies) : RelationalConnection(dependencies)
{
    protected override DbConnection CreateDbConnection() => new DnpDbConnection(GetValidatedConnectionString());
}
