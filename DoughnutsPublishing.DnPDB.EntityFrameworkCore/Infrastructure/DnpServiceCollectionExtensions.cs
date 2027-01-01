using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Infrastructure;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Metadata;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Migrations;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Query;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Storage;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore.Update;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

namespace Microsoft.Extensions.DependencyInjection;

public static class DnpServiceCollectionExtensions
{
    /// <summary>Adds the services of the DnPDB provider. Only needed with UseInternalServiceProvider.</summary>
    public static IServiceCollection AddEntityFrameworkDnPDB(this IServiceCollection services)
    {
        new EntityFrameworkRelationalServicesBuilder(services)
            .TryAdd<LoggingDefinitions, DnpLoggingDefinitions>()
            .TryAdd<IDatabaseProvider, DatabaseProvider<DnpOptionsExtension>>()
            .TryAdd<IRelationalTypeMappingSource, DnpTypeMappingSource>()
            .TryAdd<ISqlGenerationHelper, DnpSqlGenerationHelper>()
            .TryAdd<IModelValidator, DnpModelValidator>()
            .TryAdd<IHistoryRepository, DnpHistoryRepository>()
            .TryAdd<IAggregateMethodCallTranslatorProvider, DnpAggregateMethodCallTranslatorProvider>()
            .TryAdd<IRelationalAnnotationProvider, DnpAnnotationProvider>()
            .TryAdd<IProviderConventionSetBuilder, DnpConventionSetBuilder>()
            .TryAdd<IUpdateSqlGenerator, DnpUpdateSqlGenerator>()
            .TryAdd<IModificationCommandBatchFactory, DnpModificationCommandBatchFactory>()
            .TryAdd<IRelationalConnection, DnpRelationalConnection>()
            .TryAdd<IRelationalDatabaseCreator, DnpDatabaseCreator>()
            .TryAdd<IMigrationsSqlGenerator, DnpMigrationsSqlGenerator>()
            .TryAdd<IMethodCallTranslatorProvider, DnpMethodCallTranslatorProvider>()
            .TryAdd<IMemberTranslatorProvider, DnpMemberTranslatorProvider>()
            .TryAdd<IQuerySqlGeneratorFactory, DnpQuerySqlGeneratorFactory>()
            .TryAdd<IRelationalSqlTranslatingExpressionVisitorFactory, DnpSqlTranslatingExpressionVisitorFactory>()
            .TryAdd<ISingletonOptions, DnpSingletonOptions>(p => p.GetRequiredService<DnpSingletonOptions>())
            .TryAddProviderSpecificServices(s => s.TryAddSingleton<DnpSingletonOptions, DnpSingletonOptions>())
            .TryAddCoreServices();
        return services;
    }
}
