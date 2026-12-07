// TEMPORARY DIAGNOSTIC — never merge. Do batched NEXT VALUE queries fail on their own?
using System.Text;
using Couchbase.EntityFrameworkCore.SpecificationTests.TestUtilities;
using Couchbase.Query;
using Xunit;

namespace Couchbase.EntityFrameworkCore.SpecificationTests.Tier2;

public class ZzDiagSeq
{
    [Fact]
    public async Task Batched_next_value()
    {
        var log = new StringBuilder();
        var cluster = await Cluster.ConnectAsync(CouchbaseTestEnvironment.ConnectionString, CouchbaseTestEnvironment.Username, CouchbaseTestEnvironment.Password);
        try
        {
            var b = CouchbaseTestEnvironment.Bucket;
            await Case(cluster, log, $"`{b}`.`_default`.`zzdiag_c1`", "CACHE 1", 4, 300, null);
            await Case(cluster, log, $"`{b}`.`_default`.`zzdiag_c1b`", "CACHE 1", 20, 100, null);
            await Case(cluster, log, $"`{b}`.`_default`.`zzdiag_c50`", "", 60, 100, null);
            await Case(cluster, log, $"`{b}`.`_default`.`zzdiag_c1p`", "CACHE 1", 20, 100, 1);
        }
        finally
        {
            await cluster.DisposeAsync();
        }

        Assert.Fail(log.ToString());
    }

    private static async Task Case(ICluster cluster, StringBuilder log, string seq, string cache, int batch, int queries, int? maxParallelism)
    {
        try { await cluster.QueryAsync<object>($"DROP SEQUENCE {seq}"); } catch { }
        await cluster.QueryAsync<object>($"CREATE SEQUENCE {seq} {cache}");
        var failures = 0;
        var nodes = new Dictionary<string, int>();
        string? first = null;
        for (var i = 0; i < queries; i++)
        {
            var opts = new QueryOptions();
            if (maxParallelism != null) opts.Raw("max_parallelism", maxParallelism.Value);
            try
            {
                var r = await cluster.QueryAsync<long>($"SELECT RAW NEXT VALUE FOR {seq} FROM ARRAY_RANGE(0, {batch}) AS x", opts);
                await foreach (var _ in r.Rows) { }
            }
            catch (CouchbaseException e)
            {
                failures++;
                first ??= e.Message;
            }
        }

        log.AppendLine($"{seq} {cache} batch={batch} maxpar={maxParallelism}: {failures} of {queries} queries failed. first: {first}");
        try { await cluster.QueryAsync<object>($"DROP SEQUENCE {seq}"); } catch { }
    }
}
