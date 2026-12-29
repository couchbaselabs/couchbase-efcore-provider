using System.Reflection;
using Couchbase.EntityFrameworkCore.Infrastructure.Internal;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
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

    // Features Couchbase or the provider does not have (see NotSupported). These expect the store
    // to cascade a delete, set a foreign key to null, or reject a second dependent; the
    // cascade_detached_when_Added tests expect the store to delete a row EF Core detached instead
    // of deleting.
    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Optional_many_to_one_dependents_are_orphaned_in_store(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Optional_many_to_one_dependents_with_alternate_key_are_orphaned_in_store(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_with_alternate_key_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalFact(Skip = NotSupported.StoreConstraints)]
    public override Task Optional_one_to_one_relationships_are_one_to_one()
        => base.Optional_one_to_one_relationships_are_one_to_one();

    [ConditionalFact(Skip = NotSupported.StoreConstraints)]
    public override Task Optional_one_to_one_with_AK_relationships_are_one_to_one()
        => base.Optional_one_to_one_with_AK_relationships_are_one_to_one();

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_many_to_one_dependents_are_cascade_deleted_in_store(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_non_PK_one_to_one_are_cascade_detached_when_Added(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_non_PK_one_to_one_with_alternate_key_are_cascade_detached_when_Added(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_with_alternate_key_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_one_to_one_are_cascade_detached_when_Added(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalFact(Skip = NotSupported.StoreConstraints)]
    public override Task Required_one_to_one_with_AK_relationships_are_one_to_one()
        => base.Required_one_to_one_with_AK_relationships_are_one_to_one();

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_one_to_one_with_alternate_key_are_cascade_deleted_in_store(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never)]
    public override Task Required_one_to_one_with_alternate_key_are_cascade_detached_when_Added(CascadeTiming cascadeDeleteTiming, CascadeTiming deleteOrphansTiming)
        => base.Required_one_to_one_with_alternate_key_are_cascade_detached_when_Added(cascadeDeleteTiming, deleteOrphansTiming);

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
