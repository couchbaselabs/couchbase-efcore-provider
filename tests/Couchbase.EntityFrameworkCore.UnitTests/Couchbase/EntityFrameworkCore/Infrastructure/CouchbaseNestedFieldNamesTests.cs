using System.Text.Json;
using Couchbase.EntityFrameworkCore.Diagnostics;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Infrastructure;

/// <summary>
/// A naming convention that renames relational columns (EFCore.NamingConventions) renames the
/// document's root fields but not the fields inside nested JSON. The model is rejected rather than
/// left to read nested fields under names the documents do not have.
/// </summary>
public class CouchbaseNestedFieldNamesTests
{
    [Fact]
    public void LowerCaseConvention_WithNestedJson_Throws()
    {
        using var ctx = CreateContext(b => b.UseLowerCaseNamingConvention());

        var e = Assert.Throws<InvalidOperationException>(() => ctx.Model);

        Assert.Contains(CouchbaseEventId.NestedFieldNamesNotRenamedWarning.Name!, e.Message);
        Assert.Contains("'Route.SourceAirport' as 'sourceairport'", e.Message);
        Assert.Contains("'Airport.Geo.Lat'", e.Message);
        Assert.Contains("'Route.Schedule.Day'", e.Message);
        Assert.Contains("'Airport.Contact.Phone'", e.Message);
        Assert.Contains("name.ToLowerInvariant()", e.Message);
    }

    [Fact]
    public void SnakeCaseConvention_SuggestsTheMatchingPolicy()
    {
        using var ctx = CreateContext(b => b.UseSnakeCaseNamingConvention());

        var e = Assert.Throws<InvalidOperationException>(() => ctx.Model);

        Assert.Contains("'Route.SourceAirport' as 'source_airport'", e.Message);
        Assert.Contains("JsonNamingPolicy.SnakeCaseLower", e.Message);
    }

    [Fact]
    public void Convention_LoggedInsteadOfThrown_BuildsTheModel()
    {
        using var ctx = CreateContext(b => b
            .UseLowerCaseNamingConvention()
            .ConfigureWarnings(w => w.Log(CouchbaseEventId.NestedFieldNamesNotRenamedWarning)));

        var geo = ctx.Model.FindEntityType(typeof(Airport))!.FindNavigation(nameof(Airport.Geo))!.TargetEntityType;

        Assert.Equal("Lat", geo.FindProperty(nameof(Geo.Lat))!.GetJsonPropertyName());
    }

    [Fact]
    public void Convention_WithNestedFieldsNamedExplicitly_BuildsTheModel()
    {
        using var ctx = CreateContext(b => b.UseLowerCaseNamingConvention(), nameNestedFields: true);

        var geo = ctx.Model.FindEntityType(typeof(Airport))!.FindNavigation(nameof(Airport.Geo))!.TargetEntityType;

        Assert.Equal("lat", geo.FindProperty(nameof(Geo.Lat))!.GetJsonPropertyName());
    }

    [Fact]
    public void Convention_WithoutNestedJson_BuildsTheModel()
    {
        var builder = new DbContextOptionsBuilder<FlatContext>().EnableServiceProviderCaching(false).UseLowerCaseNamingConvention();
        builder.UseCouchbaseProvider(ClusterOptions());
        using var ctx = new FlatContext(builder.Options);

        Assert.Equal("airportname", ctx.Model.FindEntityType(typeof(Flat))!.FindProperty(nameof(Flat.AirportName))!.GetColumnName());
    }

    [Fact]
    public void FieldNamingPolicy_NamesEveryField()
    {
        using var ctx = CreateContext(_ => { }, couchbase => couchbase.FieldNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

        var airport = ctx.Model.FindEntityType(typeof(Airport))!;
        var geo = airport.FindNavigation(nameof(Airport.Geo))!.TargetEntityType;
        var day = ctx.Model.FindEntityType(typeof(Route))!.FindNavigation(nameof(Route.Schedule))!.TargetEntityType
            .FindProperty(nameof(ScheduledFlight.Day))!;

        Assert.Equal("airport_name", airport.FindProperty(nameof(Airport.AirportName))!.GetColumnName());
        Assert.Equal("lat", geo.FindProperty(nameof(Geo.Lat))!.GetJsonPropertyName());
        Assert.Equal("day", day.GetJsonPropertyName());
    }

    [Fact]
    public void ColumnNamesConfiguredExplicitly_AreNotANamingConvention()
    {
        using var ctx = CreateContext(_ => { }, renameRootExplicitly: true);

        var airport = ctx.Model.FindEntityType(typeof(Airport))!;

        Assert.Equal("airportname", airport.FindProperty(nameof(Airport.AirportName))!.GetColumnName());
    }

    private static ClusterOptions ClusterOptions()
        => new ClusterOptions().WithConnectionString("couchbase://localhost").WithPasswordAuthentication("Administrator", "password");

    private static TravelContext CreateContext(
        Action<DbContextOptionsBuilder<TravelContext>> configure,
        Action<CouchbaseDbContextOptionsBuilder>? couchbase = null,
        bool nameNestedFields = false,
        bool renameRootExplicitly = false)
    {
        // Each test's options differ (naming convention, warnings, policy). Without caching, EF Core
        // builds a service provider (and model) for this context alone, instead of adding one to its
        // shared cache, which other tests' contexts count toward ManyServiceProvidersCreatedWarning.
        var builder = new DbContextOptionsBuilder<TravelContext>().EnableServiceProviderCaching(false);
        configure(builder);
        builder.UseCouchbaseProvider(ClusterOptions(), couchbase);
        return new TravelContext(builder.Options, nameNestedFields, renameRootExplicitly);
    }

    private class Airport
    {
        public int Id { get; set; }
        public string AirportName { get; set; } = "";
        public Geo Geo { get; set; } = new();
        public Contact Contact { get; set; } = new();
    }

    private class Geo
    {
        public double Lat { get; set; }
        public double Lon { get; set; }
    }

    private class Contact
    {
        public string? Phone { get; set; }
    }

    private class Route
    {
        public int Id { get; set; }
        public string SourceAirport { get; set; } = "";
        public List<ScheduledFlight> Schedule { get; set; } = [];
    }

    private class ScheduledFlight
    {
        public int Day { get; set; }
        public string Flight { get; set; } = "";
    }

    private class Flat
    {
        public int Id { get; set; }
        public string AirportName { get; set; } = "";
    }

    private class TravelContext(DbContextOptions<TravelContext> options, bool nameNestedFields, bool renameRootExplicitly)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Airport>(airport =>
            {
                airport.OwnsOne(a => a.Geo, geo =>
                {
                    if (nameNestedFields)
                    {
                        geo.Property(g => g.Lat).HasJsonPropertyName("lat");
                        geo.Property(g => g.Lon).HasJsonPropertyName("lon");
                    }
                });
                airport.ComplexProperty(a => a.Contact, contact =>
                {
                    if (nameNestedFields)
                    {
                        contact.Property(c => c.Phone).HasJsonPropertyName("phone");
                    }
                });
                if (renameRootExplicitly)
                {
                    airport.Property(a => a.AirportName).HasColumnName("airportname");
                }
            });
            modelBuilder.Entity<Route>().OwnsMany(r => r.Schedule, flight =>
            {
                if (nameNestedFields)
                {
                    flight.Property(f => f.Day).HasJsonPropertyName("day");
                    flight.Property(f => f.Flight).HasJsonPropertyName("flight");
                }
            });
        }
    }

    private class FlatContext(DbContextOptions<FlatContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Flat>();
    }
}
