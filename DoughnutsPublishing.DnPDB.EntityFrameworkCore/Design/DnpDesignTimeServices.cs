using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Scaffolding;
using Microsoft.Extensions.DependencyInjection;

[assembly: DesignTimeProviderServices("DoughnutsPublishing.DnPDB.EntityFrameworkCore.Design.DnpDesignTimeServices")]

namespace DoughnutsPublishing.DnPDB.EntityFrameworkCore.Design;

/// <summary>For the dotnet ef tool.</summary>
public sealed class DnpDesignTimeServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection services)
    {
        services.AddEntityFrameworkDnPDB();
        new EntityFrameworkRelationalDesignServicesBuilder(services)
            .TryAdd<IDatabaseModelFactory, DnpDatabaseModelFactory>()
            .TryAdd<IProviderConfigurationCodeGenerator, DnpCodeGenerator>()
            .TryAddCoreServices();
    }
}
