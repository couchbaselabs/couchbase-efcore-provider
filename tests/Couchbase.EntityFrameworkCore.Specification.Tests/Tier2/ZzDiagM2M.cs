// TEMPORARY DIAGNOSTIC — never merge. Reproduces ManyToManyTracking
// Can_Attach_or_Update_a_many_to_many_with_mixed_set_and_unset_keys and dumps what was written.
using System.Text;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestModels.ManyToManyModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Tier2;

public class ZzDiagM2M(ManyToManyTrackingCouchbaseTest.ManyToManyTrackingCouchbaseFixture fixture)
    : IClassFixture<ManyToManyTrackingCouchbaseTest.ManyToManyTrackingCouchbaseFixture>
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Diag(bool useUpdate, bool async)
    {
        await fixture.ReseedAsync();
        fixture.TestSqlLoggerFactory.Clear();
        var log = new StringBuilder($"useUpdate={useUpdate} async={async}\n");

        int existingLeftId, existingRightId;
        await using (var c1 = fixture.CreateContext())
        {
            var left = new GeneratedKeysLeft { Name = "L0" };
            var right = new GeneratedKeysRight { Name = "R0" };
            if (!useUpdate) left.Rights.Add(right);
            c1.AddRange(left, right);
            Dump(log, "ctx1 before save", c1);
            if (async) await c1.SaveChangesAsync(); else c1.SaveChanges();
            Dump(log, "ctx1 after save", c1);
            existingLeftId = left.Id;
            existingRightId = right.Id;
        }

        await using (var c2 = fixture.CreateContext())
        {
            var lefts = new[] { new GeneratedKeysLeft { Id = existingLeftId, Name = "L0" }, new GeneratedKeysLeft { Name = "L1" }, new GeneratedKeysLeft { Name = "L2" } };
            var rights = new[] { new GeneratedKeysRight { Id = existingRightId, Name = "R0" }, new GeneratedKeysRight { Name = "R1" }, new GeneratedKeysRight { Name = "R2" } };
            lefts[0].Rights.Add(rights[0]);
            lefts[0].Rights.Add(rights[1]);
            lefts[0].Rights.Add(rights[2]);
            rights[0].Lefts.Add(lefts[0]);
            rights[0].Lefts.Add(lefts[1]);
            rights[0].Lefts.Add(lefts[2]);
            if (useUpdate) c2.Update(lefts[0]); else c2.Attach(lefts[0]);
            Dump(log, "ctx2 before save", c2);
            try
            {
                if (async) await c2.SaveChangesAsync(); else c2.SaveChanges();
            }
            catch (Exception e)
            {
                log.AppendLine($"ctx2 save threw: {e.GetType().Name}: {e.Message}");
            }

            Dump(log, "ctx2 after save", c2);
        }

        log.AppendLine("SQL sent:");
        foreach (var sql in fixture.TestSqlLoggerFactory.SqlStatements)
        {
            log.AppendLine("  " + sql.Replace("\n", " "));
        }

        await using (var c3 = fixture.CreateContext())
        {
            var table = c3.Model.FindEntityType(typeof(GeneratedKeysLeft))!.GetTableName()!.Split('.')[^1];
            var cluster = await Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
            try
            {
                var q = $"SELECT META(d).id AS k, d AS doc FROM `{CouchbaseTestEnvironment.Bucket}`.`{fixture.TestStore.Name}`.`{table}` AS d";
                var result = await cluster.QueryAsync<object>(q, new Couchbase.Query.QueryOptions().ScanConsistency(Couchbase.Query.QueryScanConsistency.RequestPlus));
                log.AppendLine($"Raw rows in {table}:");
                await foreach (var row in result.Rows)
                {
                    log.AppendLine("  " + row);
                }
            }
            finally
            {
                await cluster.DisposeAsync();
            }

            var results = async ? await c3.Set<GeneratedKeysLeft>().Include(e => e.Rights).ToListAsync() : c3.Set<GeneratedKeysLeft>().Include(e => e.Rights).ToList();
            log.AppendLine($"EF query returned {results.Count} lefts: {string.Join(", ", results.Select(r => $"{r.Id}:{r.Name}[{r.Rights.Count}]"))}");
        }

        Assert.Fail(log.ToString());
    }

    [Fact]
    public async Task Probe_real_test_sequence()
    {
        var log = new StringBuilder();
        foreach (var (useUpdate, async) in new[] { (false, true), (false, false), (true, false), (true, true), (false, true) })
        {
            log.AppendLine($"===== real test useUpdate={useUpdate} async={async}");
            var probe = new Probe(fixture, log);
            try
            {
                await probe.Can_Attach_or_Update_a_many_to_many_with_mixed_set_and_unset_keys(useUpdate, async);
                log.AppendLine("PASSED");
            }
            catch (Exception e)
            {
                log.AppendLine($"FAILED: {e.GetType().Name}: {e.Message.Replace("\n", " ")}");
            }
        }

        Assert.Fail(log.ToString());
    }

    internal static async Task RawRows(StringBuilder log, string scope, string table)
    {
        var cluster = await Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
        try
        {
            var q = $"SELECT RAW META(d).id FROM `{CouchbaseTestEnvironment.Bucket}`.`{scope}`.`{table}` AS d";
            var result = await cluster.QueryAsync<string>(q, new Couchbase.Query.QueryOptions().ScanConsistency(Couchbase.Query.QueryScanConsistency.RequestPlus));
            var keys = new List<string>();
            await foreach (var row in result.Rows) keys.Add(row);
            log.AppendLine($"    raw {table}: [{string.Join(", ", keys)}]");
        }
        finally
        {
            await cluster.DisposeAsync();
        }
    }

    private sealed class Probe(ManyToManyTrackingCouchbaseTest.ManyToManyTrackingCouchbaseFixture fixture, StringBuilder log)
        : ManyToManyTrackingCouchbaseTest(fixture)
    {
        protected override Task ExecuteWithStrategyInTransactionAsync(
            Func<ManyToManyContext, Task> testOperation,
            Func<ManyToManyContext, Task>? nestedTestOperation1 = null,
            Func<ManyToManyContext, Task>? nestedTestOperation2 = null,
            Func<ManyToManyContext, Task>? nestedTestOperation3 = null)
            => base.ExecuteWithStrategyInTransactionAsync(
                Wrap("op0", testOperation, false)!,
                Wrap("op1", nestedTestOperation1, false),
                Wrap("op2 (asserts)", nestedTestOperation2, true),
                Wrap("op3", nestedTestOperation3, true));

        private Func<ManyToManyContext, Task>? Wrap(string name, Func<ManyToManyContext, Task>? op, bool before)
            => op == null ? null : async c =>
            {
                var scope = fixture.TestStore.Name;
                if (before)
                {
                    log.AppendLine($"  before {name}: tx={c.Database.CurrentTransaction?.GetType().Name ?? "none"}");
                    await RawRows(log, scope, "GeneratedKeysLefts");
                }

                await op(c);
                log.AppendLine($"  after {name}: tx={c.Database.CurrentTransaction?.GetType().Name ?? "none"}");
                foreach (var e in c.ChangeTracker.Entries().Where(e => e.Metadata.ClrType == typeof(GeneratedKeysLeft)))
                {
                    log.AppendLine($"    tracked {e.State} Id={e.Property("Id").CurrentValue}");
                }

                await RawRows(log, scope, "GeneratedKeysLefts");
            };
    }

    private static void Dump(StringBuilder log, string label, DbContext context)
    {
        log.AppendLine(label + ":");
        foreach (var e in context.ChangeTracker.Entries())
        {
            var key = e.Metadata.FindPrimaryKey()!.Properties.Select(p => $"{p.Name}={e.Property(p.Name).CurrentValue}{(e.Property(p.Name).IsTemporary ? "(temp)" : "")}");
            log.AppendLine($"  {e.Metadata.DisplayName()} {e.State} {string.Join(",", key)}");
        }
    }
}
