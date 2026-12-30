using Couchbase.EntityFrameworkCore.SpecificationTests.Infrastructure;
using Couchbase.EntityFrameworkCore.SpecificationTests.Query;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.EntityFrameworkCore.Update;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Tier2;

// Group A: suites that exercise the save path (change tracking -> documents written).
// Same harness as the other Tier 2 suites: suites that isolate tests with a shared, rolled-back
// transaction run with no-op transactions (NoOpTransactionInterceptor) and reseed between tests.

// ---------- Graph updates (Added/Modified/Deleted graphs, fixup, cascades) ----------
public class GraphUpdatesCouchbaseTest(GraphUpdatesCouchbaseTest.GraphUpdatesCouchbaseFixture fixture)
    : GraphUpdatesTestBase<GraphUpdatesCouchbaseTest.GraphUpdatesCouchbaseFixture>(fixture)
{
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

    public class GraphUpdatesCouchbaseFixture : GraphUpdatesFixtureBase
    {
        protected override string StoreName => "GraphUpdatesTest";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder)
                .AddInterceptors(NoOpTransactionInterceptor.Instance)
                // Graph queries Include several collections; EF's test defaults turn this
                // performance warning into an error, which would fail nearly every test.
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.MultipleCollectionIncludeWarning));

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }

    // Features Couchbase or the provider does not have (see NotSupported).
    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Optional_many_to_one_dependents_are_orphaned_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Optional_many_to_one_dependents_with_alternate_key_are_orphaned_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Optional_many_to_one_dependents_with_alternate_key_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Optional_one_to_one_are_orphaned_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Optional_one_to_one_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate), InlineData(CascadeTiming.Never), InlineData(null)]
    public override Task Optional_one_to_one_relationships_are_one_to_one(CascadeTiming? deleteOrphansTiming)
        => base.Optional_one_to_one_relationships_are_one_to_one(deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate), InlineData(CascadeTiming.Never), InlineData(null)]
    public override Task Optional_one_to_one_with_AK_relationships_are_one_to_one(CascadeTiming? deleteOrphansTiming)
        => base.Optional_one_to_one_with_AK_relationships_are_one_to_one(deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Optional_one_to_one_with_alternate_key_are_orphaned_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Optional_one_to_one_with_alternate_key_are_orphaned_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Required_many_to_one_dependents_are_cascade_deleted_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Required_many_to_one_dependents_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Required_many_to_one_dependents_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Required_non_PK_one_to_one_are_cascade_deleted_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Required_non_PK_one_to_one_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Required_one_to_one_are_cascade_deleted_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Required_one_to_one_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate), InlineData(CascadeTiming.Never), InlineData(null)]
    public override Task Required_one_to_one_with_AK_relationships_are_one_to_one(CascadeTiming? deleteOrphansTiming)
        => base.Required_one_to_one_with_AK_relationships_are_one_to_one(deleteOrphansTiming);

    [ConditionalTheory(Skip = NotSupported.StoreConstraints), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Immediate), InlineData(CascadeTiming.OnSaveChanges, CascadeTiming.Never), InlineData(CascadeTiming.Immediate, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Immediate, CascadeTiming.Immediate), InlineData(CascadeTiming.Immediate, CascadeTiming.Never), InlineData(CascadeTiming.Never, CascadeTiming.OnSaveChanges), InlineData(CascadeTiming.Never, CascadeTiming.Immediate), InlineData(CascadeTiming.Never, CascadeTiming.Never), InlineData(null, null)]
    public override Task Required_one_to_one_with_alternate_key_are_cascade_deleted_in_store(CascadeTiming? cascadeDeleteTiming, CascadeTiming? deleteOrphansTiming)
        => base.Required_one_to_one_with_alternate_key_are_cascade_deleted_in_store(cascadeDeleteTiming, deleteOrphansTiming);
}

// ---------- Complex types change tracking ----------
public class ComplexTypesTrackingCouchbaseTest(ComplexTypesTrackingCouchbaseTest.ComplexTypesTrackingCouchbaseFixture fixture, ITestOutputHelper output)
    : ComplexTypesTrackingRelationalTestBase<ComplexTypesTrackingCouchbaseTest.ComplexTypesTrackingCouchbaseFixture>(fixture, output)
{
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

    public class ComplexTypesTrackingCouchbaseFixture : RelationalFixtureBase
    {
        protected override string StoreName => "ComplexTypesTrackingTest";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

// ---------- Property values (current/original/database values) ----------
public class PropertyValuesCouchbaseTest(PropertyValuesCouchbaseTest.PropertyValuesCouchbaseFixture fixture)
    : PropertyValuesRelationalTestBase<PropertyValuesCouchbaseTest.PropertyValuesCouchbaseFixture>(fixture)
{
    public class PropertyValuesCouchbaseFixture : PropertyValuesRelationalFixture
    {
        protected override string StoreName => "PropertyValues";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

// ---------- SaveChanges interception (the provider's own save interceptor runs alongside) ----------
public class SaveChangesInterceptionCouchbaseTest(SaveChangesInterceptionCouchbaseTest.InterceptionCouchbaseFixture fixture)
    : SaveChangesInterceptionTestBase(fixture),
        IClassFixture<SaveChangesInterceptionCouchbaseTest.InterceptionCouchbaseFixture>
{
    public class InterceptionCouchbaseFixture : InterceptionFixtureBase
    {
        protected override string StoreName => "SaveChangesInterception";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        protected override bool ShouldSubscribeToDiagnosticListener => false;

        protected override IServiceCollection InjectInterceptors(
            IServiceCollection serviceCollection,
            IEnumerable<IInterceptor> injectedInterceptors)
            => base.InjectInterceptors(
                SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName).AddProviderServices(serviceCollection),
                injectedInterceptors);
    }
}

// ---------- Store value generation (which values come back from the store, per operation) ----------
public class StoreValueGenerationCouchbaseTest(StoreValueGenerationCouchbaseTest.StoreValueGenerationCouchbaseFixture fixture)
    : StoreValueGenerationTestBase<StoreValueGenerationCouchbaseTest.StoreValueGenerationCouchbaseFixture>(fixture), IAsyncLifetime
{
    public Task InitializeAsync() => Fixture.ReseedAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    public class StoreValueGenerationCouchbaseFixture : StoreValueGenerationFixtureBase
    {
        protected override string StoreName => "StoreValueGenerationTest";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }

    // Features Couchbase or the provider does not have (see NotSupported).
    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_Add_with_different_entity_types_and_all_generated_values(bool async)
        => base.Add_Add_with_different_entity_types_and_all_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_Add_with_different_entity_types_and_generated_values(bool async)
        => base.Add_Add_with_different_entity_types_and_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_Add_with_different_entity_types_and_no_generated_values(bool async)
        => base.Add_Add_with_different_entity_types_and_no_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_Add_with_same_entity_type_and_all_generated_values(bool async)
        => base.Add_Add_with_same_entity_type_and_all_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_Add_with_same_entity_type_and_generated_values(bool async)
        => base.Add_Add_with_same_entity_type_and_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_Add_with_same_entity_type_and_no_generated_values(bool async)
        => base.Add_Add_with_same_entity_type_and_no_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_with_all_generated_values(bool async)
        => base.Add_with_all_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_with_generated_values(bool async)
        => base.Add_with_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Add_with_no_generated_values(bool async)
        => base.Add_with_no_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Delete(bool async)
        => base.Delete(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Delete_Add_with_same_entity_types(bool async)
        => base.Delete_Add_with_same_entity_types(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Delete_Delete_with_different_entity_types(bool async)
        => base.Delete_Delete_with_different_entity_types(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Delete_Delete_with_same_entity_type(bool async)
        => base.Delete_Delete_with_same_entity_type(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Modify_Modify_with_different_entity_types_and_generated_values(bool async)
        => base.Modify_Modify_with_different_entity_types_and_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Modify_Modify_with_different_entity_types_and_no_generated_values(bool async)
        => base.Modify_Modify_with_different_entity_types_and_no_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Modify_Modify_with_same_entity_type_and_generated_values(bool async)
        => base.Modify_Modify_with_same_entity_type_and_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Modify_Modify_with_same_entity_type_and_no_generated_values(bool async)
        => base.Modify_Modify_with_same_entity_type_and_no_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Modify_with_generated_values(bool async)
        => base.Modify_with_generated_values(async);

    [ConditionalTheory(Skip = NotSupported.SaveCommands), MemberData(nameof(IsAsyncData))]
    public override Task Modify_with_no_generated_values(bool async)
        => base.Modify_with_no_generated_values(async);
}

// ---------- Store-generated values (defaults, computed, identity, concurrency tokens) ----------
public class StoreGeneratedCouchbaseTest(StoreGeneratedCouchbaseTest.StoreGeneratedCouchbaseFixture fixture)
    : StoreGeneratedTestBase<StoreGeneratedCouchbaseTest.StoreGeneratedCouchbaseFixture>(fixture)
{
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

    public class StoreGeneratedCouchbaseFixture : StoreGeneratedFixtureBase
    {
        protected override string StoreName => "StoreGeneratedTest";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

// ---------- Data annotations ([Key], [ConcurrencyCheck], [Required], ...) ----------
public class DataAnnotationCouchbaseTest(DataAnnotationCouchbaseTest.DataAnnotationCouchbaseFixture fixture)
    : DataAnnotationRelationalTestBase<DataAnnotationCouchbaseTest.DataAnnotationCouchbaseFixture>(fixture)
{
    protected override TestHelpers TestHelpers => CouchbaseTestHelpers.Instance;

    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override async Task ExecuteWithStrategyInTransactionAsync(Func<DbContext, Task> testOperation)
    {
        try { await base.ExecuteWithStrategyInTransactionAsync(testOperation); }
        finally { await Fixture.ReseedAsync(); }
    }

    protected override async Task ExecuteWithStrategyInTransactionAsync(
        Func<DbContext, Task> testOperation, Func<DbContext, Task> nestedTestOperation)
    {
        try { await base.ExecuteWithStrategyInTransactionAsync(testOperation, nestedTestOperation); }
        finally { await Fixture.ReseedAsync(); }
    }

    public class DataAnnotationCouchbaseFixture : DataAnnotationRelationalFixtureBase
    {
        protected override string StoreName => "DataAnnotations";

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}
