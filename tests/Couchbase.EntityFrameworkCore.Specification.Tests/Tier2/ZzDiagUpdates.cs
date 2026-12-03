// TEMPORARY DIAGNOSTIC — never merge. Repeats UpdatesTestBase.Ignore_before_save_property_is_still_generated_graph
// and dumps the Ingredients written when it fails.
using System.Text;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestModels.UpdatesModel;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Tier2;

public class ZzDiagUpdates(UpdatesCouchbaseTest.UpdatesCouchbaseFixture fixture)
    : IClassFixture<UpdatesCouchbaseTest.UpdatesCouchbaseFixture>
{
    [Fact]
    public async Task Repeat_ignore_before_save_graph()
    {
        var log = new StringBuilder();
        var failures = 0;
        for (var i = 0; i < 20; i++)
        {
            var async = i % 2 == 1;
            var run = new StringBuilder($"===== run {i} async={async}\n");
            var probe = new Probe(fixture, run);
            try
            {
                await probe.Ignore_before_save_property_is_still_generated_graph(async);
            }
            catch (Exception e)
            {
                failures++;
                run.AppendLine($"FAILED: {e.Message.Replace("\n", " ")}");
                log.Append(run);
            }
        }

        log.Insert(0, $"{failures} of 20 runs failed\n");
        Assert.Fail(log.ToString());
    }

    private sealed class Probe(UpdatesCouchbaseTest.UpdatesCouchbaseFixture fixture, StringBuilder log)
        : UpdatesCouchbaseTest(fixture)
    {
        protected override Task ExecuteWithStrategyInTransactionAsync(
            Func<UpdatesContext, Task> testOperation,
            Func<UpdatesContext, Task>? nestedTestOperation1 = null,
            Func<UpdatesContext, Task>? nestedTestOperation2 = null)
            => base.ExecuteWithStrategyInTransactionAsync(Wrap("save", testOperation)!, Wrap("assert", nestedTestOperation1), Wrap("op2", nestedTestOperation2));

        private Func<UpdatesContext, Task>? Wrap(string name, Func<UpdatesContext, Task>? op)
            => op == null ? null : async c =>
            {
                if (name == "assert")
                {
                    await Raw(c, "before assert");
                }

                await op(c);
                if (name == "save")
                {
                    log.AppendLine("  tracked after save: " + string.Join(", ",
                        c.ChangeTracker.Entries<Ingredient>().Select(e => $"{e.Entity.IngredientName}:Id={e.Entity.Id},BakedId={e.Entity.BakedId}")));
                    log.AppendLine("  baked after save: " + string.Join(", ",
                        c.ChangeTracker.Entries<Baked>().Select(e => $"{e.Entity.Name}:Id={e.Entity.Id}")));
                    await Raw(c, "after save");
                }
            };

        private async Task Raw(UpdatesContext c, string label)
        {
            var table = c.Model.FindEntityType(typeof(Ingredient))!.GetTableName()!.Split('.')[^1];
            var cluster = await Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
            try
            {
                var q = $"SELECT RAW META(d).id || ' BakedId=' || TOSTRING(d.BakedId) || ' ' || IFMISSINGORNULL(d.IngredientName, '?') FROM `{CouchbaseTestEnvironment.Bucket}`.`{fixture.TestStore.Name}`.`{table}` AS d";
                var result = await cluster.QueryAsync<string>(q, new Couchbase.Query.QueryOptions().ScanConsistency(Couchbase.Query.QueryScanConsistency.RequestPlus));
                var rows = new List<string>();
                await foreach (var row in result.Rows) rows.Add(row);
                log.AppendLine($"  raw {table} {label}: [{string.Join("; ", rows)}]");
            }
            finally
            {
                await cluster.DisposeAsync();
            }
        }
    }
}
