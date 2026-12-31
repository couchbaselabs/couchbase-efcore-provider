using Couchbase.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// A complex property declared on an owned type is part of the owned type's JSON, like a complex
/// property of a complex type: a nested object under its own name, not a JSON container of its own.
/// The complex property is often discovered before the owned type is mapped to JSON (here through
/// ConfigureConventions), which must not leave it a container.
/// </summary>
public class CouchbaseComplexInOwnedTests
{
    [Fact]
    public void ComplexPropertyOfAnOwnedType_IsANestedObjectOfTheOwnedJson()
    {
        using var ctx = CreateContext();
        var writer = ctx.Model.FindEntityType(typeof(Blog))!.FindNavigation(nameof(Blog.Writer))!.TargetEntityType;
        var culture = writer.FindComplexProperty(nameof(Person.Culture))!.ComplexType;

        Assert.Equal("Writer", writer.GetContainerColumnName());
        // Culture lives in Writer's JSON, not in a container of its own.
        Assert.Equal("Writer", culture.GetContainerColumnName());
        Assert.Equal("Culture", culture.ComplexProperty.GetJsonPropertyName());
    }

    [Fact]
    public void QueryOverAnOwnedTypeWithAComplexProperty_Compiles()
    {
        using var ctx = CreateContext();

        var sql = ctx.Set<Blog>().ToQueryString();

        Assert.True(sql.Contains("`b`.`Writer`") && sql.Contains("`b`.`Host`"), sql);
        Assert.False(sql.Contains("`Culture`"), sql);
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
        public int Id { get; set; }
        public Person? Writer { get; set; }
        public Host? Host { get; set; }
    }

    private class Person
    {
        public string? FirstName { get; set; }
        public Culture Culture { get; set; }
    }

    private class Host
    {
        public string? HostName { get; set; }
        public Culture Culture { get; set; }
    }

    private struct Culture
    {
        public string Species { get; set; }
        public int Rating { get; set; }
    }

    private class BlogContext(DbContextOptions<BlogContext> options) : DbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
            => configurationBuilder.ComplexProperties<Culture>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Blog>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "blogs");
                b.OwnsOne(x => x.Writer);
                b.OwnsOne(x => x.Host);
            });
    }
}
