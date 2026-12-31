using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;

public sealed class DnpOptionsExtension : RelationalOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    public DnpOptionsExtension() { }
    private DnpOptionsExtension(DnpOptionsExtension copyFrom) : base(copyFrom) { }

    /// <summary>The dialect that the connection string names, or that an open connection has.</summary>
    internal DnpDialect Dialect => _dialect ??= (Connection is DnpDbConnection c ? c.Dialect : ConnectionString is { } text ? new DnpDbConnectionStringBuilder(text).Dialect : null) ?? DnpDialect.Iso;
    private DnpDialect? _dialect;

    public override DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);
    protected override RelationalOptionsExtension Clone() => new DnpOptionsExtension(this);
    public override void ApplyServices(IServiceCollection services) => services.AddEntityFrameworkDnPDB();

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : RelationalExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => true;
        // Services know what they write for
        private DnpDialect Written => DnpSingletonOptions.Written(((DnpOptionsExtension)Extension).Dialect);
        public override int GetServiceProviderHashCode() => HashCode.Combine(base.GetServiceProviderHashCode(), Written);
        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other) => other is ExtensionInfo e && e.Written == Written && base.ShouldUseSameServiceProvider(other);
        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) => debugInfo["DnPDB"] = "1";
    }
}
