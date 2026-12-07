using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.TestModels.GearsOfWarModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit.Abstractions;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Query;

// TPC (table-per-concrete-type): each concrete type in its own collection, base-type queries become
// UNION ALL. The provider was never designed or tested for TPC; these suites measure how much works
// today, against the TPH versions of the same suites (TPHInheritanceQuery, GearsOfWarQuery).

public class TPCInheritanceQueryCouchbaseFixture : TPCInheritanceQueryFixture
{
    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
        => base.AddOptions(builder).AddInterceptors(NoOpTransactionInterceptor.Instance)
            // The harness gives TPC keys unique client-side values (CouchbaseSpecModel); EF warns that
            // a store-generated key may collide across TPC tables, which does not apply to them.
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.TpcStoreGeneratedIdentityWarning));

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        CouchbaseSpecModel.Apply(modelBuilder, context);
    }
}

public class TPCInheritanceQueryCouchbaseTest(TPCInheritanceQueryCouchbaseFixture fixture, ITestOutputHelper output)
    : TPCInheritanceQueryTestBase<TPCInheritanceQueryCouchbaseFixture>(fixture, output)
{
    // As for TPHInheritanceQuery: the cross-context transaction join is a no-op.
    protected override void UseTransaction(DatabaseFacade facade, IDbContextTransaction transaction) { }
}

public class TPCGearsOfWarQueryCouchbaseFixture : TPCGearsOfWarQueryRelationalFixture
{
    protected override ITestStoreFactory TestStoreFactory => SqlLoggingCouchbaseTestStoreFactory.ForStore(StoreName);

    public override DbContextOptionsBuilder AddOptions(DbContextOptionsBuilder builder)
        => base.AddOptions(builder).ConfigureWarnings(w => w.Ignore(RelationalEventId.MultipleCollectionIncludeWarning));

    protected override void OnModelCreating(ModelBuilder modelBuilder, DbContext context)
    {
        base.OnModelCreating(modelBuilder, context);
        CouchbaseSpecModel.Apply(modelBuilder, context);
    }
}

public class TPCGearsOfWarQueryCouchbaseTest(TPCGearsOfWarQueryCouchbaseFixture fixture)
    : TPCGearsOfWarQueryRelationalTestBase<TPCGearsOfWarQueryCouchbaseFixture>(fixture)
{
    // TEMP diag: report the SQL, the rows and the stored documents when these fail.
    public override Task Conditional_Navigation_With_Trivial_Member_Access(bool async)
        => Diag(() => base.Conditional_Navigation_With_Trivial_Member_Access(async));

    public override Task Conditional_Navigation_With_Member_Access_On_Same_Type(bool async)
        => Diag(() => base.Conditional_Navigation_With_Member_Access_On_Same_Type(async));

    [Xunit.Fact]
    public async Task Diag_repeat_conditional_navigation()
    {
        var log = new System.Text.StringBuilder();
        using (var q = Fixture.CreateContext())
        {
            log.AppendLine("trivial SQL: " + q.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Name != "Ephyra")
                .Select(g => new { g.Nickname }).ToQueryString());
            log.AppendLine("sameType SQL: " + q.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Nation == "Tyrus")
                .Select(g => new { g.Nickname, g.FullName }).ToQueryString());
            log.AppendLine("expected trivial: " + string.Join(",", q.Gears.AsEnumerable()
                .Where(g => true).Select(g => g.Nickname).OrderBy(x => x)) + " (all gears)");
        }

        await Rerun(log, 50, explain: true);
        try { await Raw(log); } catch (Exception d) { log.AppendLine("raw dump failed: " + d.Message); }
        Xunit.Assert.Fail(log.ToString());
    }

    private async Task Rerun(System.Text.StringBuilder log, int times, bool explain)
    {
        var trivial = new Dictionary<string, int>();
        var sameType = new Dictionary<string, int>();
        var rawTrivial = new Dictionary<string, int>();
        string? sql = null;
        for (var i = 0; i < times; i++)
        {
            using var ctx = Fixture.CreateContext();
            var tq = ctx.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Name != "Ephyra").Select(g => new { g.Nickname });
            sql ??= tq.ToQueryString();
            var a = await tq.ToListAsync();
            var k = string.Join(",", a.Select(x => x.Nickname).OrderBy(x => x));
            trivial[k] = trivial.GetValueOrDefault(k) + 1;
            var b = await ctx.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Nation == "Tyrus")
                .Select(g => new { g.Nickname, g.FullName }).ToListAsync();
            k = string.Join(",", b.Select(x => x.Nickname).OrderBy(x => x));
            sameType[k] = sameType.GetValueOrDefault(k) + 1;
        }

        var cluster = await Couchbase.Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
        try
        {
            for (var i = 0; i < times; i++)
            {
                var r = await cluster.QueryAsync<Newtonsoft.Json.Linq.JToken>(sql!, new global::Couchbase.Query.QueryOptions().ScanConsistency(global::Couchbase.Query.QueryScanConsistency.RequestPlus));
                var rows = new List<string>();
                await foreach (var row in r.Rows) rows.Add(row.ToString(Newtonsoft.Json.Formatting.None));
                var k = string.Join(",", rows.OrderBy(x => x));
                rawTrivial[k] = rawTrivial.GetValueOrDefault(k) + 1;
            }

            if (explain)
            {
                var r = await cluster.QueryAsync<Newtonsoft.Json.Linq.JToken>("EXPLAIN " + sql);
                await foreach (var row in r.Rows) log.AppendLine("EXPLAIN trivial: " + row.ToString(Newtonsoft.Json.Formatting.None));
            }
        }
        finally
        {
            await cluster.DisposeAsync();
        }

        log.AppendLine($"rerun x{times} trivial (EF): " + string.Join(" | ", trivial.Select(p => $"{p.Value}x [{p.Key}]")));
        log.AppendLine($"rerun x{times} trivial (raw SQL): " + string.Join(" | ", rawTrivial.Select(p => $"{p.Value}x [{p.Key}]")));
        log.AppendLine($"rerun x{times} sameType (EF): " + string.Join(" | ", sameType.Select(p => $"{p.Value}x [{p.Key}]")));
    }

    private async Task Diag(Func<Task> test)
    {
        Fixture.TestSqlLoggerFactory.Clear();
        try
        {
            await test();
        }
        catch (Exception e)
        {
            var log = new System.Text.StringBuilder("DIAG\n");
            try { await Rerun(log, 5, explain: true); } catch (Exception d) { log.AppendLine("rerun failed: " + d.Message); }
            try { await Raw(log); } catch (Exception d) { log.AppendLine("raw dump failed: " + d.Message); }
            throw new Xunit.Sdk.XunitException(log + "\n---- " + e.Message, e);
        }
    }

    private async Task Raw(System.Text.StringBuilder log)
    {
        using var ctx = Fixture.CreateContext();
        var tables = ctx.Model.GetEntityTypes()
            .Where(t => t.ClrType.Name is "Gear" or "Officer" or "City")
            .Select(t => t.GetTableName()).OfType<string>().Select(t => t.Split('.')[^1]).Distinct().ToList();
        var cluster = await Couchbase.Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
        try
        {
            foreach (var table in tables)
            {
                var q = $"SELECT RAW META(d).id || ' ' || ENCODE_JSON(d) FROM `{CouchbaseTestEnvironment.Bucket}`.`{((SharedStoreFixtureBase<GearsOfWarContext>)Fixture).TestStore.Name}`.`{table}` AS d";
                var result = await cluster.QueryAsync<string>(q, new global::Couchbase.Query.QueryOptions().ScanConsistency(global::Couchbase.Query.QueryScanConsistency.RequestPlus));
                var rows = new List<string>();
                await foreach (var row in result.Rows) rows.Add(row);
                log.AppendLine($"raw {table} ({rows.Count}): [{string.Join("; ", rows)}]");
            }
        }
        finally
        {
            await cluster.DisposeAsync();
        }
    }
}
