using Couchbase.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Query;

/// <summary>
/// SQL++ that SQL Server-shaped generation gets wrong without an error (CBEF-144): null checks
/// that miss MISSING, scalar subqueries that return objects, Skip without Take, and projections
/// without an alias.
/// </summary>
public class CouchbaseQueryResultSqlGenerationTests
{
    [Fact]
    public void EqualsNull_IsNotValued_SoMissingFieldsMatch()
    {
        using var ctx = CreateContext();

        var sql = ctx.Posts.Where(p => p.Subtitle == null).ToQueryString();

        Assert.Contains("`Subtitle` IS NOT VALUED", sql);
        Assert.DoesNotContain("IS NULL", sql);
    }

    [Fact]
    public void NotEqualsNull_IsValued_SoMissingFieldsDoNotMatch()
    {
        using var ctx = CreateContext();

        var sql = ctx.Posts.Where(p => p.Subtitle != null).ToQueryString();

        Assert.Contains("`Subtitle` IS VALUED", sql);
        Assert.DoesNotContain("IS NOT NULL", sql);
    }

    [Fact]
    public void ScalarSubquery_InPredicate_SelectsRawValue()
    {
        using var ctx = CreateContext();

        var sql = ctx.Blogs.Where(b => b.Posts.Max(p => p.Rating) > 3).ToQueryString();

        Assert.Contains("SELECT RAW MAX(`b0`.`Rating`)", sql);
        Assert.Contains(")[0] > 3", sql);
    }

    [Fact]
    public void ScalarSubquery_InProjection_SelectsRawValueAndIsAliased()
    {
        using var ctx = CreateContext();

        var sql = ctx.Blogs.Select(b => b.Posts.Max(p => p.Rating)).ToQueryString();

        Assert.Contains("SELECT RAW MAX(`b0`.`Rating`)", sql);
        Assert.Contains(")[0] AS `c`", sql);
    }

    [Fact]
    public void Skip_WithoutTake_WritesOffsetOnly()
    {
        using var ctx = CreateContext();

        var sql = ctx.Posts.OrderBy(p => p.PostId).Skip(5).ToQueryString();

        Assert.Contains("OFFSET $p", sql);
        Assert.DoesNotContain("LIMIT", sql);
    }

    [Fact]
    public void Skip_WithTake_WritesLimitThenOffset()
    {
        using var ctx = CreateContext();

        var sql = ctx.Posts.OrderBy(p => p.PostId).Skip(5).Take(10).ToQueryString();

        Assert.Contains("LIMIT $p1 OFFSET $p", sql);
    }

    [Fact]
    public void UnnamedScalarProjection_IsAliased()
    {
        // Without AS the server names the value $1, and the reader, which reads by alias, gets null.
        using var ctx = CreateContext();

        var sql = ctx.Posts.Select(p => p.Rating + 1).ToQueryString();

        Assert.Contains("`b`.`Rating` + 1 AS `c`", sql);
    }

    [Fact]
    public void TopLevelCount_SelectsRawWithoutAlias()
    {
        // SELECT RAW takes no alias; the reader gives the bare value to every slot.
        using var ctx = CreateContext();

        var sql = ctx.Posts.GroupBy(p => p.BlogId).Select(g => g.Count()).ToQueryString();

        Assert.Contains("SELECT RAW COUNT(*)", sql);
        Assert.DoesNotContain("AS `c`", sql);
    }

    private static BlogContext CreateContext()
    {
        var clusterOptions = new ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");

        var builder = new DbContextOptionsBuilder<BlogContext>();
        builder.UseCouchbaseProvider(clusterOptions);
        return new BlogContext(builder.Options);
    }

    private class Blog
    {
        public int BlogId { get; set; }
        public List<Post> Posts { get; set; } = [];
    }

    private class Post
    {
        public int PostId { get; set; }
        public int BlogId { get; set; }
        public int Rating { get; set; }
        public string? Subtitle { get; set; }
    }

    private class BlogContext(DbContextOptions<BlogContext> options) : DbContext(options)
    {
        public DbSet<Blog> Blogs { get; set; } = null!;
        public DbSet<Post> Posts { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Blog>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "blog");
                b.HasMany(x => x.Posts).WithOne().HasForeignKey(p => p.BlogId);
            });
            modelBuilder.Entity<Post>(b => b.ToCouchbaseCollection("bucket", "scope", "post"));
        }
    }
}
