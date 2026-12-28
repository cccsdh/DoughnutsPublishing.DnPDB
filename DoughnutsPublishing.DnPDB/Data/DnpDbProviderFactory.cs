using System.Data.Common;

namespace DoughnutsPublishing.DnPDB;

public sealed class DnpDbProviderFactory : DbProviderFactory
{
    public static readonly DnpDbProviderFactory Instance = new();
    private DnpDbProviderFactory() { }
    public override DbConnection CreateConnection() => new DnpDbConnection();
    public override DbCommand CreateCommand() => new DnpDbCommand();
    public override DbParameter CreateParameter() => new DnpDbParameter();
    public override DbConnectionStringBuilder CreateConnectionStringBuilder() => new DnpDbConnectionStringBuilder();
}
