using System.Text.Json;
using System.Text.Json.Serialization;
using Couchbase.EntityFrameworkCore.Diagnostics;
using Couchbase.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using NewtonsoftJson = Newtonsoft.Json;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Metadata.Conventions;

/// <summary>
/// A JSON serializer's name attributes ([JsonPropertyName], Newtonsoft's [JsonProperty]) name the
/// document field in the model, ahead of FieldNamingPolicy, since the provider writes the document
/// itself. A [JsonConverter] cannot be applied, so the provider warns about it.
/// </summary>
public class CouchbaseJsonAttributeNamingTests
{
    [Fact]
    public void NameAttributes_WinOverTheNamingPolicy()
    {
        using var ctx = new PersonContext(Options(JsonNamingPolicy.CamelCase));
        var person = ctx.Model.FindEntityType(typeof(Person))!;
        var address = ctx.Model.FindEntityType(typeof(Address))!;

        Assert.Equal("full_name", person.FindProperty(nameof(Person.FullName))!.GetColumnName());
        Assert.Equal("e_mail", person.FindProperty(nameof(Person.Email))!.GetColumnName());
        Assert.Equal("postCode", person.FindProperty(nameof(Person.PostCode))!.GetColumnName());
        Assert.Equal("street_line", address.FindProperty(nameof(Address.Street))!.GetJsonPropertyName());
        Assert.Equal("city", address.FindProperty(nameof(Address.City))!.GetJsonPropertyName());
    }

    [Fact]
    public void JsonPropertyWithoutAName_NamesNothing()
    {
        using var ctx = new PersonContext(Options(null));

        Assert.Equal(
            nameof(Person.PostCode),
            ctx.Model.FindEntityType(typeof(Person))!.FindProperty(nameof(Person.PostCode))!.GetColumnName());
    }

    [Fact]
    public void JsonConverterAttribute_IsReportedAsIgnored()
    {
        var builder = new DbContextOptionsBuilder<ConverterContext>();
        builder.UseCouchbaseProvider(ClusterOptions())
            .ConfigureWarnings(w => w.Throw(CouchbaseEventId.JsonConverterAttributeIgnoredWarning));
        using var ctx = new ConverterContext(builder.Options);

        var error = Assert.Throws<InvalidOperationException>(() => ctx.Model);

        Assert.Contains("WithConverter.Status", error.Message);
        Assert.Contains("HasConversion", error.Message);
    }

    private static DbContextOptions<PersonContext> Options(JsonNamingPolicy? policy)
    {
        var builder = new DbContextOptionsBuilder<PersonContext>();
        builder.UseCouchbaseProvider(ClusterOptions(), o => o.FieldNamingPolicy = policy);
        return builder.Options;
    }

    private static ClusterOptions ClusterOptions()
        => new ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");

    private class Person
    {
        public int Id { get; set; }

        [NewtonsoftJson.JsonProperty("full_name")]
        public string FullName { get; set; } = "";

        [JsonPropertyName("e_mail")]
        public string Email { get; set; } = "";

        [NewtonsoftJson.JsonProperty(Required = NewtonsoftJson.Required.Always)]
        public string PostCode { get; set; } = "";

        public Address? Address { get; set; }
    }

    private class Address
    {
        [JsonPropertyName("street_line")]
        public string Street { get; set; } = "";

        public string City { get; set; } = "";
    }

    private class PersonContext(DbContextOptions<PersonContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Person>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "people");
                b.OwnsOne(p => p.Address);
            });
    }

    private class WithConverter
    {
        public int Id { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter))]
        public DayOfWeek Status { get; set; }
    }

    private class ConverterContext(DbContextOptions<ConverterContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<WithConverter>().ToCouchbaseCollection("bucket", "scope", "items");
    }
}
