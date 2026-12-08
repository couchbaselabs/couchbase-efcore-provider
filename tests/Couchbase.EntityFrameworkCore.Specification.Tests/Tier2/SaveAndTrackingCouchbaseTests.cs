using Couchbase.EntityFrameworkCore.SpecificationTests.Query;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.BulkUpdates;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel;
using Microsoft.EntityFrameworkCore.TestModels.UpdatesModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Microsoft.EntityFrameworkCore.Update;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Tier2;

// Harness notes (see NoOpTransactionInterceptor): suites that isolate tests with a shared, rolled-back
// transaction run with no-op transactions and reseed the store between tests instead.

// ---------- Optimistic concurrency (F1 model, row versions mapped to Couchbase CAS) ----------
public class F1CouchbaseFixture : F1RelationalFixture<ulong>
{
    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);
    public override TestHelpers TestHelpers => CouchbaseTestHelpers.Instance;

    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
        => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance);

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        CouchbaseSpecModel.Apply(modelBuilder, context, mapRowVersionsToCas: true);
    }

    // The F1 model is built here (the fixture passes it to UseModel), not in OnModelCreating.
    // The provider rejects table splitting and TPT; this keeps the rest of the fixture's tests running.
    protected override void BuildModelExternal(ModelBuilder modelBuilder)
    {
        base.BuildModelExternal(modelBuilder);
        modelBuilder.MapF1ForCouchbase();
    }
}

public class OptimisticConcurrencyCouchbaseTest(F1CouchbaseFixture fixture)
    : OptimisticConcurrencyRelationalTestBase<F1CouchbaseFixture, ulong>(fixture), Xunit.IAsyncLifetime
{
    // xUnit runs this before every test (the class is constructed per test).
    public Task InitializeAsync() => Fixture.ReseedAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }
}

// ---------- Updates ----------
public class UpdatesCouchbaseTest(UpdatesCouchbaseTest.UpdatesCouchbaseFixture fixture)
    : UpdatesRelationalTestBase<UpdatesCouchbaseTest.UpdatesCouchbaseFixture>(fixture)
{
    [Fact(Skip = "Not written yet: EF Core makes this test abstract so that each provider asserts the names it generates "
        + "for very long identifiers (tables, keys, indexes). The Couchbase names are not checked yet.")]
    public override void Identifiers_are_generated_correctly() { }

    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override async Task ExecuteWithStrategyInTransactionAsync(
        Func<UpdatesContext, Task> testOperation,
        Func<UpdatesContext, Task>? nestedTestOperation1 = null,
        Func<UpdatesContext, Task>? nestedTestOperation2 = null)
    {
        // TEMP diag: on failure, report what each step saw.
        var log = new System.Text.StringBuilder();
        log.AppendLine($"  previous reseed: {LastReseed}");
        try
        {
            await base.ExecuteWithStrategyInTransactionAsync(
                DiagWrap("op0", testOperation, log)!, DiagWrap("op1", nestedTestOperation1, log), DiagWrap("op2", nestedTestOperation2, log));
        }
        catch (Exception e)
        {
            try { await DiagRaw(log, "after failure", kvScan: true); } catch (Exception d) { log.AppendLine("raw dump failed: " + d.Message); }
            try { await Task.Delay(5000); await DiagRaw(log, "5 s later"); } catch (Exception d) { log.AppendLine("raw dump 2 failed: " + d.Message); }
            throw new Xunit.Sdk.XunitException("DIAG\n" + log + "\n---- " + e.Message, e);
        }
        finally
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                await Fixture.ReseedAsync();
                LastReseed = $"ok in {sw.ElapsedMilliseconds} ms";
            }
            catch (Exception r)
            {
                LastReseed = $"FAILED after {sw.ElapsedMilliseconds} ms: {r.GetType().Name}: {r.Message.Replace("\n", " ")}";
                throw;
            }
        }
    }

    private static string LastReseed = "none (first test)";

    private Func<UpdatesContext, Task>? DiagWrap(string name, Func<UpdatesContext, Task>? op, System.Text.StringBuilder log)
        => op == null ? null : async c =>
        {
            await op(c);
            var tracked = c.ChangeTracker.Entries()
                .Where(e => e.Metadata.ClrType.Name is "Ingredient" or "Baked" or "Cake" or "CupCake" or "Muffin" or "Tin" or "Top")
                .Select(e => $"{e.Metadata.ClrType.Name}:{e.State}:" + string.Join(",", e.Properties
                    .Where(p => p.Metadata.Name is "Id" or "BakedId" or "Name" or "IngredientName" or "TinName" or "MuffinId")
                    .Select(p => $"{p.Metadata.Name}={p.CurrentValue}")));
            log.AppendLine($"  {name} tracked: [{string.Join("; ", tracked)}]");
        };

    private async Task DiagRaw(System.Text.StringBuilder log, string label, bool kvScan = false)
    {
        using var ctx = CreateContext();
        var tables = ctx.Model.GetEntityTypes()
            .Where(t => t.ClrType.Name is "Baked" or "Cake" or "CupCake" or "Muffin" or "Ingredient" or "Tin" or "Top" or "Category" or "SpecialCategory" or "Product")
            .Select(t => t.GetTableName()).OfType<string>().Select(t => t.Split('.')[^1]).Distinct().ToList();
        var cluster = await Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
        try
        {
            foreach (var table in tables)
            {
                var q = $"SELECT RAW META(d).id || ' ' || ENCODE_JSON(d) FROM `{CouchbaseTestEnvironment.Bucket}`.`{Fixture.TestStore.Name}`.`{table}` AS d";
                var result = await cluster.QueryAsync<string>(q, new global::Couchbase.Query.QueryOptions().ScanConsistency(global::Couchbase.Query.QueryScanConsistency.RequestPlus));
                var rows = new List<string>();
                await foreach (var row in result.Rows) rows.Add(row);
                log.AppendLine($"  raw {table} {label} ({rows.Count}): [{string.Join("; ", rows)}]");
                if (kvScan)
                {
                    var bucket = await cluster.BucketAsync(CouchbaseTestEnvironment.Bucket);
                    var coll = bucket.Scope(Fixture.TestStore.Name).Collection(table);
                    var ids = new List<string>();
                    await foreach (var item in coll.ScanAsync(new global::Couchbase.KeyValue.RangeScan.RangeScan(), new global::Couchbase.KeyValue.RangeScan.ScanOptions().IdsOnly(true)))
                        ids.Add(item.Id);
                    log.AppendLine($"  kv scan {table} ({ids.Count}): [{string.Join("; ", ids)}]");
                    var ex = await cluster.QueryAsync<object>("EXPLAIN " + q);
                    await foreach (var row in ex.Rows)
                    {
                        var plan = row?.ToString() ?? "";
                        log.AppendLine($"  plan {table}: " + string.Join(",", System.Text.RegularExpressions.Regex.Matches(plan, "\"#operator\":\\s*\"(\\w+)\"").Select(m => m.Groups[1].Value)));
                    }
                }
            }
        }
        finally
        {
            await cluster.DisposeAsync();
        }
    }

    public class UpdatesCouchbaseFixture : UpdatesRelationalFixture
    {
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

// ---------- Store-generated values and fixup ----------
public class StoreGeneratedFixupCouchbaseTest(StoreGeneratedFixupCouchbaseTest.StoreGeneratedFixupCouchbaseFixture fixture)
    : StoreGeneratedFixupRelationalTestBase<StoreGeneratedFixupCouchbaseTest.StoreGeneratedFixupCouchbaseFixture>(fixture)
{
    protected override bool EnforcesFKs => false;

    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override async Task ExecuteWithStrategyInTransactionAsync(Func<DbContext, Task> testOperation)
    {
        try { await base.ExecuteWithStrategyInTransactionAsync(testOperation); }
        finally { await Fixture.ReseedAsync(); }
    }

    public class StoreGeneratedFixupCouchbaseFixture : StoreGeneratedFixupRelationalFixtureBase
    {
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

// ---------- Keys with value converters ----------
public class KeysWithConvertersCouchbaseTest(KeysWithConvertersCouchbaseTest.KeysWithConvertersCouchbaseFixture fixture)
    : KeysWithConvertersTestBase<KeysWithConvertersCouchbaseTest.KeysWithConvertersCouchbaseFixture>(fixture)
{
    public class KeysWithConvertersCouchbaseFixture : KeysWithConvertersFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).ConfigureWarnings(w => w.Ignore(CoreEventId.CollectionWithoutComparer));

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

// ---------- Find (blocked by the shadow-key bug; kept so it shows up when fixed) ----------
public abstract class FindCouchbaseTest(FindCouchbaseTest.FindCouchbaseFixture fixture)
    : FindTestBase<FindCouchbaseTest.FindCouchbaseFixture>(fixture)
{
    public class FindCouchbaseTestSet(FindCouchbaseFixture fixture) : FindCouchbaseTest(fixture)
    {
        protected override TestFinder Finder { get; } = new FindViaSetFinder();
    }

    public class FindCouchbaseTestContext(FindCouchbaseFixture fixture) : FindCouchbaseTest(fixture)
    {
        protected override TestFinder Finder { get; } = new FindViaContextFinder();
    }

    public class FindCouchbaseTestNonGeneric(FindCouchbaseFixture fixture) : FindCouchbaseTest(fixture)
    {
        protected override TestFinder Finder { get; } = new FindViaNonGenericContextFinder();
    }

    public class FindCouchbaseFixture : FindFixtureBase
    {
        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

// ---------- Many-to-many tracking ----------
public class ManyToManyTrackingCouchbaseTest(ManyToManyTrackingCouchbaseTest.ManyToManyTrackingCouchbaseFixture fixture)
    : ManyToManyTrackingRelationalTestBase<ManyToManyTrackingCouchbaseTest.ManyToManyTrackingCouchbaseFixture>(fixture)
{
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override async Task ExecuteWithStrategyInTransactionAsync(
        Func<ManyToManyContext, Task> testOperation,
        Func<ManyToManyContext, Task>? nestedTestOperation1 = null,
        Func<ManyToManyContext, Task>? nestedTestOperation2 = null,
        Func<ManyToManyContext, Task>? nestedTestOperation3 = null)
    {
        // TEMP DIAG: dump the Lefts collection around each step; put the dump in the failure message.
        var log = new System.Text.StringBuilder($"previous test: {_previous}\n");
        Func<ManyToManyContext, Task>? Wrap(string name, Func<ManyToManyContext, Task>? op)
            => op == null ? null : async c =>
            {
                log.AppendLine($"before {name}:");
                await Couchbase.EntityFrameworkCore.SpecificationTests.Tier2.ZzDiagM2M.RawRows(log, Fixture.TestStore.Name, "GeneratedKeysLefts");
                if (name == "op2")
                {
                    var joinTable = c.Model.FindEntityType("GeneratedKeysLeftGeneratedKeysRight")?.GetTableName()?.Split('.')[^1] ?? "?";
                    await Couchbase.EntityFrameworkCore.SpecificationTests.Tier2.ZzDiagM2M.RawRows(log, Fixture.TestStore.Name, joinTable);
                    var q = c.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights);
                    log.AppendLine("SQL: " + q.ToQueryString().Replace("\n", " "));
                    await using (var probe = CreateContext())
                    {
                        var n1 = (await probe.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights).AsNoTracking().ToListAsync()).Count;
                        var nPlain = (await probe.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().AsNoTracking().ToListAsync()).Count;
                        await Task.Delay(2000);
                        var n2 = (await probe.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights).AsNoTracking().ToListAsync()).Count;
                        log.AppendLine($"EF Include count now={n1}, plain count={nPlain}, Include count after 2 s={n2}");
                    }
                    await using (var probe2 = CreateContext())
                    {
                        var tAsync = await probe2.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights).ToListAsync();
                        log.AppendLine($"fresh context, tracking async: {tAsync.Count} [{string.Join(", ", tAsync.Select(l => $"{l.Id}:{l.Rights.Count}"))}]");
                    }
                    await using (var probe3 = CreateContext())
                    {
                        var tSync = probe3.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights).ToList();
                        log.AppendLine($"fresh context, tracking sync: {tSync.Count} [{string.Join(", ", tSync.Select(l => $"{l.Id}:{l.Rights.Count}"))}]");
                    }
                    var sc = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Couchbase.EntityFrameworkCore.Infrastructure.ICouchbaseDbContextOptionsBuilder>(c).ScanConsistency;
                    var ext = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>(c).FindExtension<Couchbase.EntityFrameworkCore.Infrastructure.Internal.CouchbaseOptionsExtension>();
                    log.AppendLine($"test context: scan consistency={sc}, splitting={ext?.QuerySplittingBehavior}, tracking default={c.ChangeTracker.QueryTrackingBehavior}");
                    var onCNoTrack = (await c.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights).AsNoTracking().ToListAsync()).Count;
                    var onCTrack = (await c.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Include(e => e.Rights).ToListAsync()).Count;
                    var onCPlain = (await c.Set<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().ToListAsync()).Count;
                    log.AppendLine($"on test context: Include no-tracking={onCNoTrack}, Include tracking={onCTrack}, plain tracking={onCPlain}");
                    c.ChangeTracker.Clear();
                    log.AppendLine($"test context already tracks {c.ChangeTracker.Entries().Count()} entries; same instance as earlier ops? {c.ContextId}");
                }
                try { await op(c); }
                catch { log.AppendLine($"{name} threw; test context tracks: {string.Join(", ", c.ChangeTracker.Entries().Select(e => $"{e.Metadata.ShortName()}:{e.State}"))}"); throw; }
                log.AppendLine($"after {name}: tracked Lefts [{string.Join(", ", c.ChangeTracker.Entries<Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.GeneratedKeysLeft>().Select(e => $"{e.State}:{e.Entity.Id}"))}]");
                await Couchbase.EntityFrameworkCore.SpecificationTests.Tier2.ZzDiagM2M.RawRows(log, Fixture.TestStore.Name, "GeneratedKeysLefts");
            };
        try
        {
            await base.ExecuteWithStrategyInTransactionAsync(Wrap("op0", testOperation)!, Wrap("op1", nestedTestOperation1), Wrap("op2", nestedTestOperation2), Wrap("op3", nestedTestOperation3));
        }
        catch (Exception e)
        {
            throw new Exception(e.Message + "\n---- DIAG ----\n" + log, e);
        }
        finally
        {
            _previous = _current; _current = "(another test)";
            await Fixture.ReseedAsync();
        }
    }

    private static string _previous = "(none)";
    private static string _current = "(none)";

    public override Task Can_Attach_or_Update_a_many_to_many_with_mixed_set_and_unset_keys(bool useUpdate, bool async)
    {
        _current = $"mixed_set_and_unset_keys({useUpdate},{async})";
        return base.Can_Attach_or_Update_a_many_to_many_with_mixed_set_and_unset_keys(useUpdate, async);
    }

    public class ManyToManyTrackingCouchbaseFixture : ManyToManyTrackingRelationalFixture, ITestSqlLoggerFactory
    {
        public TestSqlLoggerFactory TestSqlLoggerFactory => (TestSqlLoggerFactory)ListLoggerFactory;

        protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

        public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
            => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance);

        protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
        {
            base.OnModelCreating(modelBuilder, context);
            // EF maps EntityTableSharing1 and EntityTableSharing2 into one table. The provider rejects
            // table splitting; this keeps the rest of the fixture's tests running.
            modelBuilder.MapToOwnCollections(typeof(Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel.EntityTableSharing2));
            CouchbaseSpecModel.Apply(modelBuilder, context);
        }
    }
}

// ---------- Bulk updates: real Couchbase transactions roll ExecuteUpdate/Delete back; only the
// cross-context join is a no-op. ----------
public class NorthwindBulkUpdatesCouchbaseFixture<TModelCustomizer> : NorthwindBulkUpdatesRelationalFixture<TModelCustomizer>
    where TModelCustomizer : ITestModelCustomizer, new()
{
    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    public override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        CouchbaseSpecModel.Apply(modelBuilder, context);
    }
}

public class NorthwindBulkUpdatesCouchbaseTest(NorthwindBulkUpdatesCouchbaseFixture<NoopModelCustomizer> fixture, Xunit.Abstractions.ITestOutputHelper output)
    : NorthwindBulkUpdatesRelationalTestBase<NorthwindBulkUpdatesCouchbaseFixture<NoopModelCustomizer>>(fixture, output);
