using System.Text.Json;
using Couchbase.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Query;

/// <summary>
/// LINQ over a JSON collection inside a document (an owned or complex collection, CBEF-136): EF Core
/// expands the collection into rows, which SQL++ reads straight from the nested array. Only when the
/// query orders or pages by position does each element get its position added.
/// </summary>
public class CouchbaseJsonCollectionQueryTests
{
    private const string Positioned = "ARRAY OBJECT_ADD(__v, \"__ordinal\", __i) FOR __i:__v IN `b`.`ContactMethods` END AS `c`";

    [Fact]
    public void Any_WithPredicate_IsExistsOverTheArray()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.Any(m => m.Kind == "email")),
            """
            WHERE EXISTS (
                SELECT 1
                FROM `b`.`ContactMethods` AS `c`
                WHERE `c`.`Kind` = 'email')
            """);

    [Fact]
    public void Any_WithoutPredicate_IsExistsOverTheArray()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.Any()),
            """
            WHERE EXISTS (
                SELECT 1
                FROM `b`.`ContactMethods` AS `c`)
            """);

    [Fact]
    public void All_IsNotExistsOfTheNegation()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.All(m => m.Kind != "fax")),
            """
            WHERE NOT EXISTS (
                SELECT 1
                FROM `b`.`ContactMethods` AS `c`
                WHERE `c`.`Kind` = 'fax')
            """);

    [Fact]
    public void Count_WithPredicate_IsARawCountSubquery()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.Count(m => m.Kind == "email") > 1),
            """
            WHERE (
                SELECT RAW COUNT(*)
                FROM `b`.`ContactMethods` AS `c`
                WHERE `c`.`Kind` = 'email')[0] > 1
            """);

    [Fact]
    public void OtherAggregates_Translate()
        => AssertSql(
            q => q.Select(c => c.ContactMethods.Max(m => m.Priority)),
            """
            SELECT (
                SELECT RAW MAX(`c`.`Priority`)
                FROM `b`.`ContactMethods` AS `c`)[0] AS `c`
            """);

    [Fact]
    public void Contains_OverProjectedValues_ComparesBareValues()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.Select(m => m.Kind).Contains("fax")),
            """
            WHERE 'fax' IN (
                SELECT RAW `c`.`Kind`
                FROM `b`.`ContactMethods` AS `c`
            )
            """);

    [Fact]
    public void Indexer_IsANativeSubscript()
        => AssertSql(
            q => q.Where(c => c.ContactMethods[1].Kind == "email"),
            "WHERE (`b`.`ContactMethods`[1].`Kind`) = 'email'");

    [Fact]
    public void ChainedIndexers_AreNativeSubscripts()
        => AssertSql(
            q => q.Where(c => c.ContactMethods[1].Tags[0].Name == "work"),
            "WHERE (`b`.`ContactMethods`[1].`Tags`[0].`Name`) = 'work'");

    [Fact]
    public void NestedAny_ReadsTheInnerArrayFromTheOuterElement()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.Any(m => m.Tags.Any(t => t.Name == "work"))),
            """
            WHERE EXISTS (
                SELECT 1
                FROM `b`.`ContactMethods` AS `c`
                WHERE EXISTS (
                    SELECT 1
                    FROM `c`.`Tags` AS `t`
                    WHERE `t`.`Name` = 'work'))
            """);

    [Fact]
    public void OrderedFirst_OrdersByTheElementValue()
        => AssertSql(
            q => q.Select(c => c.ContactMethods.OrderBy(m => m.Priority).Select(m => m.Kind).FirstOrDefault()),
            """
            SELECT (
                SELECT RAW `c`.`Kind`
                FROM `b`.`ContactMethods` AS `c`
                ORDER BY `c`.`Priority`
                LIMIT 1)[0] AS `c`
            """);

    [Fact]
    public void SelectMany_IsAnUnnest()
        => AssertSql(
            q => q.SelectMany(c => c.ContactMethods.Select(m => m.Kind)),
            """
            SELECT `c`.`Kind`
            FROM `bucket`.`scope`.`customers` AS `b`
            UNNEST `b`.`ContactMethods` AS `c`
            """);

    [Fact]
    public void ProjectedCollection_IsALeftUnnestInArrayOrder()
        => AssertSql(
            q => q.Select(c => c.ContactMethods.Select(m => m.Kind).ToList()),
            $"""
            SELECT `b`.`Id`, `c`.`Kind`, `c`.`__ordinal`
            FROM `bucket`.`scope`.`customers` AS `b`
            LEFT UNNEST {Positioned}
            ORDER BY `b`.`Id`, `c`.`__ordinal`
            """);

    [Fact]
    public void ProjectedFilteredCollection_UnnestsAPerDocumentSubquery()
        => AssertSql(
            q => q.AsNoTracking().Select(c => c.ContactMethods.Where(m => m.Kind == "email").ToList()),
            $"""
            LEFT UNNEST (
                SELECT `b`.`Id`, `c`.`Kind`, `c`.`Priority`, `c`.`Tags` AS `c`, `c`.`__ordinal`
                FROM {Positioned}
                WHERE `c`.`Kind` = 'email'
            ) AS `c0`
            ORDER BY `b`.`Id`, `c0`.`__ordinal`
            """);

    [Fact]
    public void ProjectedPage_OrdersAndPagesByPosition()
        => AssertSql(
            q => q.AsNoTracking().Select(c => c.ContactMethods.Skip(1).Take(1).ToList()),
            $"""
                FROM {Positioned}
                ORDER BY `c`.`__ordinal`
                LIMIT 1 OFFSET 1
            """);

    [Fact]
    public void ComplexCollection_TranslatesTheSameWay()
        => AssertSql(
            q => q.Where(c => c.Reviews.Any(r => r.Rating > 4)),
            """
            WHERE EXISTS (
                SELECT 1
                FROM `b`.`Reviews` AS `r`
                WHERE `r`.`Rating` > 4)
            """);

    [Fact]
    public void FieldNamingPolicy_NamesTheArrayAndItsFields()
        => AssertSql(
            q => q.Where(c => c.ContactMethods.Any(m => m.Tags.Any(t => t.Name == "work"))),
            """
            WHERE EXISTS (
                SELECT 1
                FROM `b`.`contactMethods` AS `c`
                WHERE EXISTS (
                    SELECT 1
                    FROM `c`.`tags` AS `t`
                    WHERE `t`.`name` = 'work'))
            """,
            JsonNamingPolicy.CamelCase);

    private static void AssertSql<T>(Func<IQueryable<Customer>, IQueryable<T>> query, string expected, JsonNamingPolicy? policy = null)
    {
        using var ctx = CreateContext(policy);
        var sql = query(ctx.Set<Customer>()).ToQueryString().ReplaceLineEndings("\n");
        Assert.Contains(expected.ReplaceLineEndings("\n"), sql);
    }

    private static CustomerContext CreateContext(JsonNamingPolicy? policy)
    {
        var clusterOptions = new ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");

        var builder = new DbContextOptionsBuilder<CustomerContext>();
        builder.UseCouchbaseProvider(clusterOptions, o => o.FieldNamingPolicy = policy);
        return new CustomerContext(builder.Options);
    }

    private class Customer
    {
        public int Id { get; set; }
        public List<ContactMethod> ContactMethods { get; set; } = [];
        public List<Review> Reviews { get; set; } = [];
    }

    private class ContactMethod
    {
        public string Kind { get; set; } = "";
        public int Priority { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    private class Tag
    {
        public string Name { get; set; } = "";
    }

    private class Review
    {
        public int Rating { get; set; }
    }

    private class CustomerContext(DbContextOptions<CustomerContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "customers");
                b.OwnsMany(c => c.ContactMethods, m => m.OwnsMany(x => x.Tags));
                b.ComplexCollection(c => c.Reviews);
            });

        // The model differs by naming policy, so each policy needs its own cached model.
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, KeyFactory>();

        private sealed class KeyFactory : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
        {
            public object Create(DbContext context, bool designTime)
                => (context.GetType(),
                    Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>(context)
                        .FindExtension<global::Couchbase.EntityFrameworkCore.Infrastructure.Internal.CouchbaseOptionsExtension>()?
                        .CouchbaseDbContextOptionsBuilder?.FieldNamingPolicy,
                    designTime);
        }
    }
}
