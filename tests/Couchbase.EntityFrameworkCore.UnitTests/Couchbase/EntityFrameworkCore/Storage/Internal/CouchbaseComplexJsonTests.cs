using System.Text.Json.Nodes;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Metadata;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Update;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// Complex types are stored as nested JSON in the document (CBEF-136): the model maps them to a
/// JSON container field by convention, the save path writes the nested object, and queries read
/// and filter through SQL++ member access.
/// </summary>
public class CouchbaseComplexJsonTests
{
    [Fact]
    public void ComplexProperty_IsMappedToJson_ByConvention()
    {
        using var ctx = CreateContext();

        var complexType = ctx.Model.FindEntityType(typeof(Hotel))!.FindComplexProperty(nameof(Hotel.Address))!.ComplexType;

        Assert.True(complexType.IsMappedToJson());
        Assert.Equal("Address", complexType.GetContainerColumnName());
    }

    [Fact]
    public void ComplexProperty_ExplicitToJsonName_WinsOverConvention()
    {
        using var ctx = CreateContext();

        var complexType = ctx.Model.FindEntityType(typeof(Hotel))!.FindComplexProperty(nameof(Hotel.Geo))!.ComplexType;

        Assert.Equal("geo", complexType.GetContainerColumnName());
    }

    [Fact]
    public void Save_WritesComplexPropertiesNested_NotFlattened()
    {
        using var ctx = CreateContext();
        var hotel = new Hotel
        {
            Id = 1,
            Name = "Le Meurice",
            Address = new Address { City = "Paris", Zip = 75001, Country = new Country { Code = "FR" } },
            Geo = new Geo { Lat = 48.86, Lon = 2.33 },
            Reviews = [new Review { Author = "Ann", Rating = 5 }, new Review { Author = "Bob", Rating = 4 }],
        };
        ctx.Add(hotel);

        var doc = Hydrate(ctx, hotel);

        Assert.DoesNotContain(doc.Keys, k => k.Contains('_'));
        var address = Assert.IsType<JsonObject>(doc["Address"]);
        Assert.Equal("Paris", (string?)address["City"]);
        Assert.Equal(75001, (int?)address["Zip"]);
        Assert.Equal("FR", (string?)address["Country"]!["Code"]);
        var geo = Assert.IsType<JsonObject>(doc["geo"]);
        Assert.Equal(48.86, (double?)geo["Lat"]);
        var reviews = Assert.IsType<JsonArray>(doc["Reviews"]);
        Assert.Equal(2, reviews.Count);
        Assert.Equal("Bob", (string?)reviews[1]!["Author"]);
    }

    [Fact]
    public void Save_NullOptionalComplexProperty_IsWrittenAsNull()
    {
        using var ctx = CreateContext();
        var hotel = new Hotel
        {
            Id = 2,
            Name = "Nowhere",
            Address = new Address { City = "X", Country = new Country { Code = "ZZ" } },
            Geo = null,
        };
        ctx.Add(hotel);

        var doc = Hydrate(ctx, hotel);

        Assert.True(doc.ContainsKey("geo"));
        Assert.Null(doc["geo"]);
    }

    [Fact]
    public void Query_FilterOnComplexProperty_UsesMemberAccess()
    {
        using var ctx = CreateContext();

        var sql = ctx.Hotels.Where(h => h.Address.Country.Code == "FR").ToQueryString();

        Assert.Contains("(`b`.`Address`.`Country`.`Code`) = 'FR'", sql);
        Assert.DoesNotContain("Address_", sql);
    }

    [Fact]
    public void Query_EntityWithComplexProperty_SelectsTheContainerField()
    {
        using var ctx = CreateContext();

        var sql = ctx.Hotels.ToQueryString();

        Assert.Contains("`b`.`Address`, `b`.`Billing`, `b`.`geo`, `b`.`Reviews`", sql);
        Assert.DoesNotContain("Address_", sql);
    }

    [Fact]
    public void Query_ProjectComplexScalar_ReadsThePath()
    {
        using var ctx = CreateContext();

        var sql = ctx.Hotels.Select(h => h.Address.Zip).ToQueryString();

        Assert.Contains("`b`.`Address`.`Zip`", sql);
    }

    [Fact]
    public void Query_CompareComplexValueToParameter_DecodesTheJsonParameter()
    {
        using var ctx = CreateContext();
        var address = new Address { City = "Paris", Zip = 75001, Country = new Country { Code = "FR" } };

        var sql = ctx.Hotels.Where(h => h.Address == address).ToQueryString();

        Assert.Contains("ENCODE_JSON(`b`.`Address`) = ENCODE_JSON(DECODE_JSON($entity_equality_address))", sql);
    }

    [Fact]
    public void Query_CompareTwoComplexValues_ComparesTheirJsonEncodings()
    {
        using var ctx = CreateContext();

        var sql = ctx.Hotels.Where(h => h.Address == h.Billing).ToQueryString();

        // Object comparison in SQL++ is NULL when a field is null, so equal values with a null
        // field would not match.
        Assert.Contains("ENCODE_JSON(`b`.`Address`) = ENCODE_JSON(`b`.`Billing`)", sql);
    }

    [Fact]
    public void Query_CompareNestedComplexValues_ComparesTheirJsonEncodings()
    {
        using var ctx = CreateContext();

        var sql = ctx.Hotels.Where(h => h.Address.Country == h.Billing!.Country).ToQueryString();

        Assert.Contains("ENCODE_JSON(`b`.`Address`.`Country`) = ENCODE_JSON(`b`.`Billing`.`Country`)", sql);
    }

    [Fact]
    public void ColumnNameInsideComplexType_IsTheNestedFieldName()
    {
        using var ctx = CreateContext();
        var lon = ctx.Model.FindEntityType(typeof(Hotel))!.FindComplexProperty(nameof(Hotel.Geo))!.ComplexType
            .FindProperty(nameof(Geo.Lon))!;
        var hotel = new Hotel
        {
            Id = 3,
            Address = new Address { Country = new Country() },
            Geo = new Geo { Lat = 1, Lon = 2 },
        };
        ctx.Add(hotel);

        var doc = Hydrate(ctx, hotel);
        var sql = ctx.Hotels.Where(h => h.Geo!.Lon > 1).ToQueryString();

        // EF Core rejects a column name on a property stored in JSON; in a document it is the field name.
        Assert.Null(lon.FindAnnotation(RelationalAnnotationNames.ColumnName));
        Assert.Equal("lng", lon.GetJsonPropertyName());
        Assert.Equal(2, (double?)((JsonObject)doc["geo"]!)["lng"]);
        Assert.Contains("`b`.`geo`.`lng`", sql);
    }

    [Fact]
    public void TphSiblings_WithSameComplexProperty_EachStoreItInTheirOwnField()
    {
        using var ctx = CreateFamilyContext();
        var father = new Father { Id = 1, Culture = new Culture { Rating = 7 } };
        ctx.Add(father);

        // EF Core's relational model cannot hold two "Culture" containers in one table.
        var relationalModel = ctx.Model.GetRelationalModel();
        var fatherCulture = ctx.Model.FindEntityType(typeof(Father))!.FindComplexProperty(nameof(Father.Culture))!.ComplexType;
        var doc = Hydrate(ctx, father);
        var sql = ctx.Set<Parent>().ToQueryString();

        Assert.NotNull(relationalModel);
        Assert.Equal("Culture", CouchbaseJsonFieldNames.GetFieldName(fatherCulture));
        Assert.Equal(7, (int?)((JsonObject)doc["Culture"]!)["Rating"]);
        // One sibling's container is renamed in the model; both read the document's "Culture" field.
        Assert.Matches("`b`.`Culture`, `b`.`Culture` AS `Culture_(Mother|Father)`", sql);
    }

    private static Dictionary<string, object?> Hydrate(DbContext ctx, object hotel)
    {
        var entry = (IUpdateEntry)ctx.Entry(hotel).GetInfrastructure();
        return Assert.IsType<Dictionary<string, object?>>(CouchbaseDatabaseWrapper.HydrateObjectFromEntity(entry));
    }

    private static HotelContext CreateContext()
    {
        var clusterOptions = new ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");

        var builder = new DbContextOptionsBuilder<HotelContext>();
        builder.UseCouchbaseProvider(clusterOptions);
        return new HotelContext(builder.Options);
    }

    private static FamilyContext CreateFamilyContext()
    {
        var clusterOptions = new ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");

        var builder = new DbContextOptionsBuilder<FamilyContext>();
        builder.UseCouchbaseProvider(clusterOptions);
        return new FamilyContext(builder.Options);
    }

    private abstract class Parent
    {
        public int Id { get; set; }
    }

    private class Mother : Parent
    {
        public Culture Culture { get; set; }
    }

    private class Father : Parent
    {
        public Culture Culture { get; set; }
    }

    private struct Culture
    {
        public int Rating { get; set; }
    }

    private class FamilyContext(DbContextOptions<FamilyContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Parent>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "parents");
                b.Property(p => p.Id).ValueGeneratedNever();
            });
            modelBuilder.Entity<Mother>().ComplexProperty(m => m.Culture);
            modelBuilder.Entity<Father>().ComplexProperty(f => f.Culture);
        }
    }

    private class Hotel
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Address Address { get; set; } = null!;
        public Geo? Geo { get; set; }
        public Address? Billing { get; set; }
        public List<Review> Reviews { get; set; } = [];
    }

    private class Address
    {
        public string City { get; set; } = "";
        public int Zip { get; set; }
        public Country Country { get; set; } = null!;
    }

    private class Country
    {
        public string Code { get; set; } = "";
    }

    private class Geo
    {
        public double Lat { get; set; }
        public double Lon { get; set; }
    }

    private class Review
    {
        public string Author { get; set; } = "";
        public int Rating { get; set; }
    }

    private class HotelContext(DbContextOptions<HotelContext> options) : DbContext(options)
    {
        public DbSet<Hotel> Hotels { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Hotel>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "hotels");
                b.Property(h => h.Id).ValueGeneratedNever();
                b.ComplexProperty(h => h.Address, a => a.ComplexProperty(x => x.Country));
                b.ComplexProperty(h => h.Geo, g =>
                {
                    g.ToJson("geo");
                    g.Property(x => x.Lon).HasColumnName("lng");
                });
                b.ComplexProperty(h => h.Billing, a => a.ComplexProperty(x => x.Country));
                b.ComplexCollection(h => h.Reviews);
            });
    }
}
