using Couchbase.EntityFrameworkCore.Diagnostics;
using Couchbase.Core.Exceptions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.TestUtilities;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;

/// <summary>
/// A test store backed by one Couchbase scope. EF's spec fixtures name each store after the
/// database they would create on a relational engine; here that name becomes the scope.
/// </summary>
public class CouchbaseTestStore : TestStore
{
    public CouchbaseTestStore(string name, bool shared) : base(name, shared)
    {
    }

    public static CouchbaseTestStore GetOrCreate(string name) => new(name, shared: true);

    public static CouchbaseTestStore Create(string name) => new(name, shared: false);

    protected override async Task InitializeAsync(
        Func<DbContext> createContext,
        Func<DbContext, Task>? seed,
        Func<DbContext, Task>? clean)
    {
        await using var context = createContext();
        if (clean != null)
        {
            await clean(context);
        }

        await CleanAsync(context);

        if (seed != null)
        {
            await seed(context);
        }

        await DeleteOptimizerStatisticsAsync();
    }

    // Test-harness only: works around a query service bug (seen on 8.0.1 and 8.0.3). Setup runs
    // queries on the collections before the seed (for example, while it waits for the indexes),
    // and those queries give the cost-based optimizer statistics that say each collection is
    // empty. The statistics stay after the seed. With them, the optimizer can select a plan for a
    // LEFT JOIN followed by an INNER JOIN that drops the WHERE predicate, and the query returns
    // rows that the predicate excludes (TPCGearsOfWarQueryCouchbaseTest.Conditional_Navigation_*).
    // Each query node keeps its own copy, so the test failed only when the query went to an
    // affected node. Deleting the statistics after the seed makes every node plan without them.
    // Remove this when the server fix ships.
    private async Task DeleteOptimizerStatisticsAsync()
    {
        var cluster = await Cluster.ConnectAsync(
            CouchbaseTestEnvironment.ConnectionString,
            CouchbaseTestEnvironment.Username,
            CouchbaseTestEnvironment.Password);
        try
        {
            var bucket = await cluster.BucketAsync(CouchbaseTestEnvironment.Bucket);
            var scopeSpec = (await bucket.Collections.GetAllScopesAsync()).FirstOrDefault(s => s.Name == Name);
            if (scopeSpec == null) return;
            foreach (var collection in scopeSpec.Collections)
            {
                // Read the result to the end: QueryAsync returns when the response starts, not
                // when the statement completes.
                var result = await cluster.QueryAsync<object>(
                    $"UPDATE STATISTICS FOR `{CouchbaseTestEnvironment.Bucket}`.`{Name}`.`{collection.Name}` DELETE ALL");
                await foreach (var _ in result.Rows)
                {
                }
            }
        }
        finally
        {
            await cluster.DisposeAsync();
        }
    }

    /// <summary>
    /// Leaves the store's scope empty but with its collections created. Deliberately does not use
    /// <c>Database.EnsureDeleted()</c>: the provider implements that by dropping the whole bucket,
    /// which would take every other scope in the shared test bucket with it.
    /// </summary>
    public override async Task CleanAsync(DbContext context)
    {
        // Creating a scope's collections and indexes is slow (minutes for the larger models), and
        // every suite usually runs in its own test process. So an existing scope is reused: its
        // documents are deleted and EnsureCreated adds whatever the model needs that is missing.
        // Set COUCHBASE_SPEC_RESET_SCOPES=1 to drop and recreate each scope once per run instead,
        // for example after a model change left collections or indexes that conflict.
        bool first;
        lock (InitializedScopes)
        {
            first = InitializedScopes.Add(Name);
        }

        if (first && ResetScopes)
        {
            await DropScopeAsync();
            await EnsureCreatedAsync(context);
            return;
        }

        // A shared store keeps one model for the whole test class. Its first clean in this process
        // runs EnsureCreated; later cleans (suites that reseed after every test) only delete
        // documents, since re-checking every index costs seconds each once the bucket holds many
        // scopes. A non-shared store gets a different model in each test, so it also drops the
        // collections the current model doesn't use (otherwise the scope collects every test's
        // collections until the cluster's collection limit is reached) and runs EnsureCreated.
        // Documents go first: EnsureCreated's index check fails on a collection that still holds
        // documents (a provider bug), so it must run against empty collections.
        var keep = Shared ? null : ModelCollections(context);
        await DeleteAllDocumentsAsync(keep);
        if (first || !Shared)
        {
            await EnsureCreatedAsync(context);
        }
    }

    // The collections in this store's scope that the model maps entity types to. A table name is
    // either "collection" or "scope.collection"; other scopes are not this store's to manage.
    private HashSet<string> ModelCollections(DbContext context)
        => context.Model.GetEntityTypes()
            .Select(e => e.GetTableName())
            .OfType<string>()
            .Select(t => t.Split('.'))
            .Where(p => p.Length == 1 || p[^2] == Name)
            .Select(p => p[^1])
            .ToHashSet();

    // Management errors (e.g. creating a collection) carry the server's reason only in their
    // context, not the message; surface it so a failed fixture says why.
    private static async Task EnsureCreatedAsync(DbContext context)
    {
        try
        {
            await context.Database.EnsureCreatedAsync();
        }
        catch (CouchbaseException e) when (e.Context != null && string.IsNullOrEmpty(e.Message.Replace("Exception of type 'Couchbase.CouchbaseException' was thrown.", "")))
        {
            throw new InvalidOperationException($"EnsureCreated failed: {e.Context}", e);
        }
    }

    private static readonly HashSet<string> InitializedScopes = [];

    private static bool ResetScopes => Environment.GetEnvironmentVariable("COUCHBASE_SPEC_RESET_SCOPES") == "1";

    // Deletes every document in the scope. With keepCollections, collections outside that set are
    // dropped instead (the default collection can't be).
    private async Task DeleteAllDocumentsAsync(HashSet<string>? keepCollections)
    {
        var cluster = await Cluster.ConnectAsync(
            CouchbaseTestEnvironment.ConnectionString,
            CouchbaseTestEnvironment.Username,
            CouchbaseTestEnvironment.Password);
        try
        {
            var bucket = await cluster.BucketAsync(CouchbaseTestEnvironment.Bucket);
            var scopeSpec = (await bucket.Collections.GetAllScopesAsync()).FirstOrDefault(s => s.Name == Name);
            if (scopeSpec == null) return;
            foreach (var collection in scopeSpec.Collections)
            {
                if (keepCollections != null && !keepCollections.Contains(collection.Name) && collection.Name != "_default")
                {
                    await bucket.Collections.DropCollectionAsync(Name, collection.Name);
                    continue;
                }

                await cluster.QueryAsync<object>(
                    $"DELETE FROM `{CouchbaseTestEnvironment.Bucket}`.`{Name}`.`{collection.Name}`",
                    new global::Couchbase.Query.QueryOptions().ScanConsistency(global::Couchbase.Query.QueryScanConsistency.RequestPlus));
            }
        }
        finally
        {
            await cluster.DisposeAsync();
        }
    }

    private async Task DropScopeAsync()
    {
        var cluster = await Cluster.ConnectAsync(
            CouchbaseTestEnvironment.ConnectionString,
            CouchbaseTestEnvironment.Username,
            CouchbaseTestEnvironment.Password);
        try
        {
            var bucket = await cluster.BucketAsync(CouchbaseTestEnvironment.Bucket);
            await bucket.Collections.DropScopeAsync(Name);
        }
        catch (ScopeNotFoundException)
        {
            // Nothing to drop on a first run.
        }
        finally
        {
            await cluster.DisposeAsync();
        }
    }

    public override DbContextOptionsBuilder AddProviderOptions(DbContextOptionsBuilder builder)
        => builder.UseCouchbase(
            new ClusterOptions()
                .WithConnectionString(CouchbaseTestEnvironment.ConnectionString)
                .WithPasswordAuthentication(CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password),
            o =>
            {
                o.Bucket = CouchbaseTestEnvironment.Bucket;
                o.Scope = Name;
                o.AutoCreateScopes = true;
                // Long entity names produce index names the server can't create (a provider bug, recorded
                // separately); skip auto-indexing for that one suite's scope.
                o.AutoCreateIndexes = Name != "UpdateTest";
                // Spec tests seed and then immediately query through N1QL; wait for the index.
                o.ScanConsistency = global::Couchbase.Query.QueryScanConsistency.RequestPlus;
            }).ConfigureWarnings(w => w
                .Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)
                // EF's suites run sync variants of most tests; opt in to blocking sync I/O.
                .Ignore(CouchbaseEventId.SyncNotSupported));
}
