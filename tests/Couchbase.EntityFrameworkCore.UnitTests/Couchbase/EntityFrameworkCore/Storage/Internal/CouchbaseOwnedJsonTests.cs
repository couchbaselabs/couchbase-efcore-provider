using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// Owned types are stored as nested JSON in their owner's document (CBEF-136): every owned
/// navigation is mapped to a JSON container by convention, the save path writes it from the change
/// tracker's entries, and EF Core's JSON shaper reads it back.
/// </summary>
public class CouchbaseOwnedJsonTests
{
    [Fact]
    public void OwnedNavigations_AreMappedToJson_ByConvention()
    {
        using var ctx = CreateContext();

        var address = ctx.Model.FindEntityType(typeof(Address))!;
        var country = ctx.Model.FindEntityType(typeof(Country))!;
        var contactMethod = ctx.Model.FindEntityType(typeof(ContactMethod))!;

        Assert.Equal("Address", address.GetContainerColumnName());
        Assert.Equal("ContactMethods", contactMethod.GetContainerColumnName());
        // A nested owned type is part of its root's container.
        Assert.True(country.IsMappedToJson());
        Assert.Equal("Address", country.GetContainerColumnName());
    }

    [Fact]
    public void OwnedCollection_GetsAnOrdinalKey_NotAKeyOfItsOwn()
    {
        using var ctx = CreateContext();

        var key = ctx.Model.FindEntityType(typeof(ContactMethod))!.FindPrimaryKey()!;

        // The owner's key, then the synthesized ordinal; the item's own "Id" property is just data.
        Assert.Equal(2, key.Properties.Count);
        Assert.DoesNotContain(key.Properties, p => p.Name == nameof(ContactMethod.Id));
    }

    [Fact]
    public void Save_WritesOwnedData_AsNestedJson()
    {
        using var ctx = CreateContext();
        var customer = NewCustomer();
        ctx.Add(customer);

        var doc = Hydrate(ctx, customer);

        Assert.Equal("Ann", doc[nameof(Customer.Name)]);
        var address = Assert.IsType<JsonObject>(doc["Address"]);
        Assert.Equal("1 Main St", (string?)address["Street"]);
        Assert.Equal("FR", (string?)address["Country"]!["Code"]);
        Assert.False(doc.ContainsKey("Street"));

        var methods = Assert.IsType<JsonArray>(doc["ContactMethods"]);
        Assert.Equal(2, methods.Count);
        Assert.Equal("email", (string?)methods[0]!["Kind"]);
        // The item's "Id" is not a key, so it is stored as data; the ordinal key is not stored.
        Assert.Equal(7, (int?)methods[0]!["Id"]);
        Assert.Equal(["Id", "Kind", "Tags"], ((JsonObject)methods[0]!).Select(p => p.Key).Order());
        Assert.Equal("work", (string?)methods[1]!["Tags"]![0]!["Name"]);
    }

    [Fact]
    public void Save_NullOwnedReference_DoesNotTouchTheOwnersFields()
    {
        using var ctx = CreateContext();
        var customer = NewCustomer();
        customer.Address = null;
        ctx.Add(customer);

        var doc = Hydrate(ctx, customer);

        // Flattened owned fields used to overwrite the owner's own fields of the same name.
        Assert.Equal(1, doc[nameof(Customer.Id)]);
        Assert.Equal("Ann", doc[nameof(Customer.Name)]);
        Assert.True(doc.ContainsKey("Address"));
        Assert.Null(doc["Address"]);
    }

    [Fact]
    public void Save_OwnedCollectionItems_GetTheirOrdinalKeys()
    {
        using var ctx = CreateContext();
        var customer = NewCustomer();
        ctx.Add(customer);

        Hydrate(ctx, customer);

        var entry = ctx.Entry(customer.ContactMethods[1]);
        var ordinal = entry.Metadata.FindPrimaryKey()!.Properties.Last();
        Assert.Equal(2, entry.Property(ordinal.Name).CurrentValue);
        Assert.False(entry.Property(ordinal.Name).IsTemporary);
    }

    [Fact]
    public void ChangingOnlyOwnedData_RewritesTheOwnersDocument()
    {
        using var ctx = CreateContext();
        var customer = NewCustomer();
        ctx.Add(customer);
        PlanWrites(ctx);
        ctx.ChangeTracker.AcceptAllChanges();

        customer.Address!.Street = "2 High St";
        customer.ContactMethods.RemoveAt(0);
        ctx.ChangeTracker.DetectChanges();

        Assert.Equal(EntityState.Unchanged, ctx.Entry(customer).State);
        var writes = PlanWrites(ctx);

        var write = Assert.Single(writes);
        Assert.Equal("1", write.Key);
        var doc = Assert.IsType<Dictionary<string, object?>>(write.Document);
        Assert.Equal("2 High St", (string?)((JsonObject)doc["Address"]!)["Street"]);
        Assert.Single((JsonArray)doc["ContactMethods"]!);
    }

    [Fact]
    public void Query_SelectsTheOwnedContainers()
    {
        using var ctx = CreateContext();

        var sql = ctx.Set<Customer>().ToQueryString();

        Assert.True(sql.Contains("`b`.`Address`") && sql.Contains("`b`.`ContactMethods`"), sql);
        Assert.False(sql.Contains("Street"), sql);
    }

    [Fact]
    public void Query_FiltersOnAnOwnedMember_ThroughThePath()
    {
        using var ctx = CreateContext();

        var sql = ctx.Set<Customer>().Where(c => c.Address!.Country.Code == "FR").ToQueryString();

        Assert.True(sql.Contains("`b`.`Address`.`Country`.`Code`"), sql);
    }

    [Fact]
    public void FieldNamingPolicy_NamesEveryDocumentField()
    {
        using var ctx = CreateContext(JsonNamingPolicy.CamelCase);
        var customer = NewCustomer();
        ctx.Add(customer);

        var doc = Hydrate(ctx, customer);
        var sql = ctx.Set<Customer>().Where(c => c.Address!.Country.Code == "FR").ToQueryString();

        Assert.Equal(["address", "contactMethods", "id", "name"], doc.Keys.Order());
        Assert.Equal("FR", (string?)((JsonObject)doc["address"]!)["country"]!["code"]);
        Assert.Equal("work", (string?)((JsonArray)doc["contactMethods"]!)[1]!["tags"]![0]!["name"]);
        Assert.True(sql.Contains("`b`.`address`.`country`.`code`") && sql.Contains("`b`.`name`"), sql);
    }

    [Fact]
    public void FieldNamingPolicy_KeepsExplicitNames()
    {
        using var ctx = CreateContext(JsonNamingPolicy.CamelCase, explicitNames: true);
        var customer = NewCustomer();
        ctx.Add(customer);

        var doc = Hydrate(ctx, customer);

        Assert.True(doc.ContainsKey("FullName"));
        var address = Assert.IsType<JsonObject>(doc["home"]);
        Assert.Equal("1 Main St", (string?)address["Street_Line"]);
    }

    private static Customer NewCustomer() => new()
    {
        Id = 1,
        Name = "Ann",
        Address = new Address { Street = "1 Main St", Country = new Country { Code = "FR" } },
        ContactMethods =
        [
            new ContactMethod { Id = 7, Kind = "email" },
            new ContactMethod { Id = 8, Kind = "phone", Tags = [new Tag { Name = "work" }] },
        ],
    };

    private static Dictionary<string, object?> Hydrate(DbContext ctx, object entity)
    {
        var entry = (IUpdateEntry)ctx.Entry(entity).GetInfrastructure();
        return Assert.IsType<Dictionary<string, object?>>(CouchbaseDatabaseWrapper.HydrateObjectFromEntity(entry));
    }

    private static IReadOnlyList<CouchbaseDatabaseWrapper.PendingWrite> PlanWrites(DbContext ctx)
    {
        // As in SaveChanges: an owned item's ordinal key may change (an earlier item was removed),
        // which EF Core allows only while saving.
        var stateManager = (StateManager)ctx.GetService<IStateManager>();
        stateManager.SavingChanges = true;
        try
        {
            return ((CouchbaseDatabaseWrapper)ctx.GetService<IDatabase>()).PlanWrites(stateManager.GetEntriesToSave(cascadeChanges: true));
        }
        finally
        {
            stateManager.SavingChanges = false;
        }
    }

    private static CustomerContext CreateContext(JsonNamingPolicy? policy = null, bool explicitNames = false)
    {
        var clusterOptions = new ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");

        var builder = new DbContextOptionsBuilder<CustomerContext>();
        builder.UseCouchbaseProvider(clusterOptions, o => o.FieldNamingPolicy = policy);
        return new CustomerContext(builder.Options, explicitNames);
    }

    private class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public Address? Address { get; set; }
        public List<ContactMethod> ContactMethods { get; set; } = [];
    }

    private class Address
    {
        public string Street { get; set; } = "";
        public Country Country { get; set; } = new();
    }

    private class Country
    {
        public string Code { get; set; } = "";
    }

    private class ContactMethod
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public List<Tag> Tags { get; set; } = [];
    }

    private class Tag
    {
        public string Name { get; set; } = "";
    }

    private class CustomerContext(DbContextOptions<CustomerContext> options, bool explicitNames) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Customer>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "customers");
                b.Property(c => c.Id).ValueGeneratedNever();
                b.OwnsOne(c => c.Address, a =>
                {
                    a.OwnsOne(x => x.Country);
                    if (explicitNames)
                    {
                        a.ToJson("home");
                        a.Property(x => x.Street).HasJsonPropertyName("Street_Line");
                    }
                });
                b.OwnsMany(c => c.ContactMethods, m => m.OwnsMany(x => x.Tags));
                if (explicitNames)
                {
                    b.Property(c => c.Name).HasColumnName("FullName");
                }
            });

        // The model differs by option, so each combination needs its own cached model.
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, KeyFactory>();

        private sealed class KeyFactory : Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory
        {
            public object Create(DbContext context, bool designTime)
                => (context.GetType(), ((CustomerContext)context).ExplicitNames, designTime);
        }

        public bool ExplicitNames { get; } = explicitNames;
    }
}


