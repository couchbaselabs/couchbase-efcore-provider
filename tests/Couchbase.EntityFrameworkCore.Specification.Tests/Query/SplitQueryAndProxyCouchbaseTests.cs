using System.Reflection;
using Couchbase.EntityFrameworkCore.Infrastructure.Internal;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Query;

// ---------- Split queries (AsSplitQuery: one query per included collection) ----------
public class NorthwindSplitIncludeQueryCouchbaseTest(NorthwindQueryCouchbaseFixture<NoopModelCustomizer> fixture)
    : NorthwindSplitIncludeQueryTestBase<NorthwindQueryCouchbaseFixture<NoopModelCustomizer>>(fixture);

public class NorthwindSplitIncludeNoTrackingQueryCouchbaseTest(NorthwindQueryCouchbaseFixture<NoopModelCustomizer> fixture)
    : NorthwindSplitIncludeNoTrackingQueryTestBase<NorthwindQueryCouchbaseFixture<NoopModelCustomizer>>(fixture);

public class ComplexNavigationsCollectionsSplitQueryCouchbaseTest(ComplexNavigationsQueryCouchbaseFixture fixture)
    : ComplexNavigationsCollectionsSplitQueryRelationalTestBase<ComplexNavigationsQueryCouchbaseFixture>(fixture);

public class CompositeKeysSplitQueryCouchbaseTest(CompositeKeysQueryCouchbaseFixture fixture)
    : CompositeKeysSplitQueryRelationalTestBase<CompositeKeysQueryCouchbaseFixture>(fixture);

public class AdHocQuerySplittingQueryCouchbaseTest(NonSharedFixture fixture)
    : AdHocQuerySplittingQueryTestBase(fixture), IClassFixture<NonSharedFixture>
{
    // EF's relational options keep the configured behavior in a private field; SQL Server's own
    // test clears it the same way.
    private static readonly FieldInfo QuerySplittingBehaviorField
        = typeof(RelationalOptionsExtension).GetField("_querySplittingBehavior", BindingFlags.NonPublic | BindingFlags.Instance)!;

    protected override string StoreName => "AdHocQuerySplittingQueryTest";

    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    protected override DbContextOptionsBuilder SetQuerySplittingBehavior(DbContextOptionsBuilder optionsBuilder, QuerySplittingBehavior splittingBehavior)
    {
        var extension = optionsBuilder.Options.FindExtension<CouchbaseOptionsExtension>()!;
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(
            (CouchbaseOptionsExtension)extension.WithUseQuerySplittingBehavior(splittingBehavior));
        return optionsBuilder;
    }

    protected override DbContextOptionsBuilder ClearQuerySplittingBehavior(DbContextOptionsBuilder optionsBuilder)
    {
        var extension = optionsBuilder.Options.FindExtension<CouchbaseOptionsExtension>();
        if (extension != null)
        {
            QuerySplittingBehaviorField.SetValue(extension, null);
            ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(extension);
        }

        return optionsBuilder;
    }
}

// ---------- Lazy loading and change tracking through EF's proxies ----------
public class LazyLoadProxyCouchbaseTest(LazyLoadProxyCouchbaseTest.LoadCouchbaseFixture fixture)
    : LazyLoadProxyRelationalTestBase<LazyLoadProxyCouchbaseTest.LoadCouchbaseFixture>(fixture)
{
    public class LoadCouchbaseFixture : LoadRelationalFixtureBase
    {
        protected override string StoreName => "LazyLoadProxyTest";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

public class ProxyGraphUpdatesWithLazyLoadingCouchbaseTest(ProxyGraphUpdatesWithLazyLoadingCouchbaseTest.ProxyGraphUpdatesCouchbaseFixture fixture)
    : ProxyGraphUpdatesTestBase<ProxyGraphUpdatesWithLazyLoadingCouchbaseTest.ProxyGraphUpdatesCouchbaseFixture>(fixture)
{
    protected override bool DoesLazyLoading => true;

    protected override bool DoesChangeTracking => false;

    // Same harness as GraphUpdatesCouchbaseTest: the test's changes are not rolled back by a
    // shared transaction (NoOpTransactionInterceptor), so the store is reseeded after each test.
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override async Task ExecuteWithStrategyInTransactionAsync(
        Func<DbContext, Task> testOperation,
        Func<DbContext, Task>? nestedTestOperation1 = null,
        Func<DbContext, Task>? nestedTestOperation2 = null,
        Func<DbContext, Task>? nestedTestOperation3 = null)
    {
        try { await base.ExecuteWithStrategyInTransactionAsync(testOperation, nestedTestOperation1, nestedTestOperation2, nestedTestOperation3); }
        finally { await Fixture.ReseedAsync(); }
    }

    public class ProxyGraphUpdatesCouchbaseFixture : ProxyGraphUpdatesFixtureBase
    {
        protected override string StoreName => "ProxyGraphLazyLoadingUpdatesTest";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder.UseLazyLoadingProxies())
                .AddInterceptors(NoOpTransactionInterceptor.Instance)
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.MultipleCollectionIncludeWarning));

        // UseLazyLoadingProxies needs the proxy services in the internal service provider, which
        // the fixture builds itself. EF's base fixture leaves that to each provider's subclass.
        protected override IServiceCollection AddServices(IServiceCollection serviceCollection)
            => base.AddServices(serviceCollection.AddEntityFrameworkProxies());

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}
