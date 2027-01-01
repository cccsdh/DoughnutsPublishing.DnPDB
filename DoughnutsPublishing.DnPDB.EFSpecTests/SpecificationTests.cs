using System.Data.Common;
using DoughnutsPublishing.DnPDB.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.BulkUpdates;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Translations;
using Microsoft.EntityFrameworkCore.Query.Translations.Operators;
using Microsoft.EntityFrameworkCore.Query.Translations.Temporal;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestModels.NullSemanticsModel;
using Microsoft.EntityFrameworkCore.TestModels.UpdatesModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.EntityFrameworkCore.Update;
using Xunit;
using Xunit.Abstractions;

namespace DoughnutsPublishing.DnPDB.EFSpecTests;

// Microsoft's tests for providers. The classes only connect them to DnPDB.

public class DnpNorthwindContext(DbContextOptions options) : NorthwindRelationalContext(options)
{
    // The suite writes its own SQL with [brackets]
    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        foreach (var type in model.Model.GetEntityTypes())
            if (type.GetSqlQuery() is { } sql) type.SetSqlQuery((DnpTestStore.Oracle ? sql.Replace(" AS ", " ") : sql).Replace('[', '"').Replace(']', '"'));
    }

    /// <summary>What the model leaves out, and some tests use in SQL.</summary>
    public async Task SeedAsync()
    {
        await NorthwindData.SeedAsync(this);
        await Database.ExecuteSqlRawAsync(DnpTestStore.InDialect("""
            CREATE TABLE "ProductViews"("ProductID" INTEGER, "ProductName" VARCHAR, "CategoryName" VARCHAR);
            CREATE VIEW "Alphabetical list of products" AS SELECT * FROM "ProductViews";
            ALTER TABLE "Products" ADD COLUMN "UnitsOnOrder" INTEGER DEFAULT 0;
            ALTER TABLE "Products" ADD COLUMN "ReorderLevel" INTEGER DEFAULT 0;
            """));
        foreach (var p in new NorthwindData().Set<ProductView>())
            await Database.ExecuteSqlRawAsync(DnpTestStore.InDialect("INSERT INTO \"ProductViews\" VALUES ({0}, {1}, {2})"), p.ProductID, p.ProductName, p.CategoryName);
    }
}

public class NorthwindFixture<T> : NorthwindQueryRelationalFixture<T> where T : ITestModelCustomizer, new()
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
    protected override Type ContextType => typeof(DnpNorthwindContext);
    protected override Task SeedAsync(NorthwindContext context) => ((DnpNorthwindContext)context).SeedAsync();
}

public partial class NorthwindAggregateOperatorsQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindAggregateOperatorsQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindGroupByQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindGroupByQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindIncludeQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindIncludeQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindJoinQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindJoinQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindKeylessEntitiesQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindKeylessEntitiesQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindMiscellaneousQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindMiscellaneousQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindNavigationsQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindNavigationsQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindSelectQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindSelectQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindSetOperationsQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindSetOperationsQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindWhereQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindWhereQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindFunctionsQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindFunctionsQueryRelationalTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindSplitIncludeQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindSplitIncludeQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindSplitIncludeNoTrackingQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindSplitIncludeNoTrackingQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindAsNoTrackingQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindAsNoTrackingQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindEFPropertyIncludeQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindEFPropertyIncludeQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindStringIncludeQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindStringIncludeQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindCompiledQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindCompiledQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class NorthwindChangeTrackingQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindChangeTrackingQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture);
public partial class FromSqlTests(NorthwindFixture<NoopModelCustomizer> fixture) : FromSqlQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture)
{
    protected override DbParameter CreateDbParameter(string name, object value) => new DnpDbParameter(name, value);
}
public partial class NorthwindSqlQueryTests(NorthwindFixture<NoopModelCustomizer> fixture) : NorthwindSqlQueryTestBase<NorthwindFixture<NoopModelCustomizer>>(fixture)
{
    protected override DbParameter CreateDbParameter(string name, object value) => new DnpDbParameter(name, value);
}

public class NorthwindBulkUpdatesFixture<T> : NorthwindBulkUpdatesRelationalFixture<T> where T : ITestModelCustomizer, new()
{
    protected override Type ContextType => typeof(DnpNorthwindContext);
    protected override Task SeedAsync(NorthwindContext context) => ((DnpNorthwindContext)context).SeedAsync();
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class NorthwindBulkUpdatesTests(NorthwindBulkUpdatesFixture<NoopModelCustomizer> fixture, ITestOutputHelper output) : NorthwindBulkUpdatesRelationalTestBase<NorthwindBulkUpdatesFixture<NoopModelCustomizer>>(fixture, output);

public class GearsOfWarFixture : GearsOfWarQueryRelationalFixture
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class GearsOfWarTests(GearsOfWarFixture fixture) : GearsOfWarQueryRelationalTestBase<GearsOfWarFixture>(fixture);

public class ComplexNavigationsFixture : ComplexNavigationsQueryRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class ComplexNavigationsTests(ComplexNavigationsFixture fixture) : ComplexNavigationsQueryRelationalTestBase<ComplexNavigationsFixture>(fixture);

public class NullSemanticsFixture : NullSemanticsQueryFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class NullSemanticsTests(NullSemanticsFixture fixture) : NullSemanticsQueryTestBase<NullSemanticsFixture>(fixture)
{
    protected override NullSemanticsContext CreateContext(bool useRelationalNulls = false)
    {
        var options = new DbContextOptionsBuilder(Fixture.CreateOptions());
        if (useRelationalNulls) new DnpDbContextOptionsBuilder(options).UseRelationalNulls();
        var context = new NullSemanticsContext(options.Options);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return context;
    }
}

public class ManyToManyFixture : ManyToManyQueryRelationalFixture
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class ManyToManyTests(ManyToManyFixture fixture) : ManyToManyQueryRelationalTestBase<ManyToManyFixture>(fixture);

public class TphInheritanceFixture : TPHInheritanceQueryFixture
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class TphInheritanceTests(TphInheritanceFixture fixture, ITestOutputHelper output) : TPHInheritanceQueryTestBase<TphInheritanceFixture>(fixture, output);

public class TptInheritanceFixture : TPTInheritanceQueryFixture
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class TptInheritanceTests(TptInheritanceFixture fixture, ITestOutputHelper output) : TPTInheritanceQueryTestBase<TptInheritanceFixture>(fixture, output);

public class TpcInheritanceFixture : TPCInheritanceQueryFixture
{
    // Tables that share no parent would number their rows alike
    public override bool UseGeneratedKeys => false;
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class TpcInheritanceTests(TpcInheritanceFixture fixture, ITestOutputHelper output) : TPCInheritanceQueryTestBase<TpcInheritanceFixture>(fixture, output);

public class CompositeKeysFixture : CompositeKeysQueryRelationalFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class CompositeKeysTests(CompositeKeysFixture fixture) : CompositeKeysQueryRelationalTestBase<CompositeKeysFixture>(fixture);

public class StoreValueGenerationFixture : StoreValueGenerationFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class StoreValueGenerationTests(StoreValueGenerationFixture fixture) : StoreValueGenerationTestBase<StoreValueGenerationFixture>(fixture);
public partial class ComplexNavigationsCollectionsTests(ComplexNavigationsFixture fixture) : ComplexNavigationsCollectionsQueryRelationalTestBase<ComplexNavigationsFixture>(fixture);
public partial class ComplexNavigationsCollectionsSplitTests(ComplexNavigationsFixture fixture) : ComplexNavigationsCollectionsSplitQueryRelationalTestBase<ComplexNavigationsFixture>(fixture);

public class BasicTypesFixture : BasicTypesQueryFixtureBase
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        // An empty string is NULL there
        if (DnpTestStore.Oracle) modelBuilder.Entity<Microsoft.EntityFrameworkCore.TestModels.BasicTypesModel.BasicTypesEntity>().Property(e => e.String).IsRequired(false);
    }
}

public partial class ByteArrayTranslationsTests(BasicTypesFixture fixture) : ByteArrayTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class EnumTranslationsTests(BasicTypesFixture fixture) : EnumTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class GuidTranslationsTests(BasicTypesFixture fixture) : GuidTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class MathTranslationsTests(BasicTypesFixture fixture) : MathTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class DateOnlyTranslationsTests(BasicTypesFixture fixture) : DateOnlyTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class DateTimeOffsetTranslationsTests(BasicTypesFixture fixture) : DateTimeOffsetTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class DateTimeTranslationsTests(BasicTypesFixture fixture) : DateTimeTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class TimeOnlyTranslationsTests(BasicTypesFixture fixture) : TimeOnlyTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class TimeSpanTranslationsTests(BasicTypesFixture fixture) : TimeSpanTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class StringTranslationsTests(BasicTypesFixture fixture) : StringTranslationsRelationalTestBase<BasicTypesFixture>(fixture);
public partial class MiscellaneousTranslationsTests(BasicTypesFixture fixture) : MiscellaneousTranslationsRelationalTestBase<BasicTypesFixture>(fixture);
public partial class ArithmeticOperatorTests(BasicTypesFixture fixture) : ArithmeticOperatorTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class BitwiseOperatorTests(BasicTypesFixture fixture) : BitwiseOperatorTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class ComparisonOperatorTests(BasicTypesFixture fixture) : ComparisonOperatorTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class LogicalOperatorTests(BasicTypesFixture fixture) : LogicalOperatorTranslationsTestBase<BasicTypesFixture>(fixture);
public partial class MiscellaneousOperatorTests(BasicTypesFixture fixture) : MiscellaneousOperatorTranslationsTestBase<BasicTypesFixture>(fixture);

public partial class OperatorsQueryTests(NonSharedFixture fixture) : OperatorsQueryTestBase(fixture)
{
    protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
}

public partial class TransactionTests(TransactionTests.TransactionFixture fixture) : TransactionTestBase<TransactionTests.TransactionFixture>(fixture)
{
    protected override bool SnapshotSupported => true;
    protected override bool DirtyReadsOccur => false;
    protected override bool AmbientTransactionsSupported => false;

    protected override DbContext CreateContextWithConnectionString() =>
        new DbContext(Fixture.AddOptions(new DbContextOptionsBuilder().UseDnPDB(TestStore.ConnectionString)).UseInternalServiceProvider(Fixture.ServiceProvider).Options);

    public class TransactionFixture : TransactionFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
    }
}

public partial class UpdatesTests(UpdatesTests.UpdatesFixture fixture) : UpdatesRelationalTestBase<UpdatesTests.UpdatesFixture>(fixture)
{
    public override void Identifiers_are_generated_correctly() { /* about the limits for names, which DnPDB does not have */ }

    public class UpdatesFixture : UpdatesRelationalFixture
    {
        protected override void OnModelCreating(ModelBuilder model, DbContext context)
        {
            base.OnModelCreating(model, context);
            model.Entity<ProductBase>().Property(p => p.Id).HasDefaultValueSql(DnpTestStore.MySql ? "UUID()" : DnpTestStore.Oracle ? "SYS_GUID()" : DnpTestStore.Firebird ? "GEN_UUID()" : "RANDOM_UUID()");
        }

        protected override ITestStoreFactory TestStoreFactory => DnpTestStoreFactory.Instance;
    }
}
