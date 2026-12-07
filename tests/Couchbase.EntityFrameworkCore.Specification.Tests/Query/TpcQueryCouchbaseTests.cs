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
        var trivial = new Dictionary<string, int>();
        var sameType = new Dictionary<string, int>();
        using (var q = Fixture.CreateContext())
        {
            log.AppendLine("trivial SQL: " + q.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Name != "Ephyra")
                .Select(g => new { g.Nickname }).ToQueryString());
            log.AppendLine("sameType SQL: " + q.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Nation == "Tyrus")
                .Select(g => new { g.Nickname, g.FullName }).ToQueryString());
            log.AppendLine("expected trivial: " + string.Join(",", q.Gears.AsEnumerable()
                .Where(g => true).Select(g => g.Nickname).OrderBy(x => x)) + " (all gears)");
        }

        for (var i = 0; i < 50; i++)
        {
            using var ctx = Fixture.CreateContext();
            var a = await ctx.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Name != "Ephyra")
                .Select(g => g.Nickname + "/" + (g.AssignedCity != null ? g.AssignedCity.Name : "-") + "/" + g.CityOfBirth.Name).ToListAsync();
            var k = string.Join(",", a.OrderBy(x => x));
            trivial[k] = trivial.GetValueOrDefault(k) + 1;
            var b = await ctx.Gears.Where(g => (g.AssignedCity != null ? g.AssignedCity : g.CityOfBirth).Nation == "Tyrus")
                .Select(g => g.Nickname).ToListAsync();
            k = string.Join(",", b.OrderBy(x => x));
            sameType[k] = sameType.GetValueOrDefault(k) + 1;
        }

        log.AppendLine("trivial: " + string.Join(" | ", trivial.Select(p => $"{p.Value}x [{p.Key}]")));
        log.AppendLine("sameType: " + string.Join(" | ", sameType.Select(p => $"{p.Value}x [{p.Key}]")));
        try { await Raw(log); } catch (Exception d) { log.AppendLine("raw dump failed: " + d.Message); }
        Xunit.Assert.Fail(log.ToString());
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
            log.AppendLine("SQL: " + string.Join("\n---\n", Fixture.TestSqlLoggerFactory.SqlStatements));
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
