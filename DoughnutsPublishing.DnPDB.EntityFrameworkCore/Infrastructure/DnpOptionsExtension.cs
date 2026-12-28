using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;

public sealed class DnpOptionsExtension : RelationalOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    public DnpOptionsExtension() { }
    private DnpOptionsExtension(DnpOptionsExtension copyFrom) : base(copyFrom) { }

    public override DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);
    protected override RelationalOptionsExtension Clone() => new DnpOptionsExtension(this);
    public override void ApplyServices(IServiceCollection services) => services.AddEntityFrameworkDnPDB();

    private sealed class ExtensionInfo(IDbContextOptionsExtension extension) : RelationalExtensionInfo(extension)
    {
        public override bool IsDatabaseProvider => true;
        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo) => debugInfo["DnPDB"] = "1";
    }
}
