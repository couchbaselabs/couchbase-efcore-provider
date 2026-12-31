using Couchbase.EntityFrameworkCode.IntegrationTests.Models;
using Microsoft.EntityFrameworkCore;

namespace Couchbase.EntityFrameworkCode.IntegrationTests.Fixtures;

public class OwnedTypeFixture : CouchbaseFixture<OwnedTypeDbContext>
{
    public override string ScopeName { get; } = "ownedtypes";

    public override OwnedTypeDbContext GetDbContext()
        => new OwnedTypeDbContext(CreateDbContextOptions<OwnedTypeDbContext>());

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await using var ctx = GetDbContext();
        await ctx.Database.EnsureCreatedAsync();
        await LoadDataAsync();
    }

    public override async Task LoadDataAsync()
    {
        // Delete the seed documents a previous test left (possibly changed), then add them again.
        // Update() would not do: an owned collection stored as JSON is keyed by its position,
        // which EF Core cannot know for a detached graph.
        await using (var cleanup = GetDbContext())
        {
            var existing = await cleanup.Customers.Where(c => c.CustomerId >= 1 && c.CustomerId <= 3).ToListAsync();
            if (existing.Count > 0)
            {
                cleanup.RemoveRange(existing);
                await cleanup.SaveChangesAsync();
            }
        }

        await using var ctx = GetDbContext();
        ctx.AddRange(
            new Customer
            {
                CustomerId = 1,
                Name = "Alice",
                Address = new Address { Street = "1 Main St", City = "Springfield" },
                ContactMethods =
                [
                    new ContactMethod { Id = 1, Type = "email", Value = "alice@example.com" },
                    new ContactMethod { Id = 2, Type = "phone", Value = "555-0100" }
                ]
            },
            new Customer
            {
                CustomerId = 2,
                Name = "Bob",
                Address = new Address { Street = "2 Elm St", City = "Shelbyville" },
                ContactMethods =
                [
                    new ContactMethod { Id = 1, Type = "email", Value = "bob@example.com" }
                ]
            },
            new Customer
            {
                CustomerId = 3,
                Name = "Carol",
                Address = new Address { Street = "3 Oak Ave", City = "Shelbyville" },
                ContactMethods =
                [
                    new ContactMethod
                    {
                        Id = 1,
                        Type = "email",
                        Value = "carol@example.com",
                        Label = new ContactLabel { DisplayName = "Work Email" },
                        Tags =
                        [
                            new ContactTag
                            {
                                Id = 1, Key = "priority", Val = "high",
                                Audits =
                                [
                                    new TagAudit { Id = 1, Note = "set by admin" },
                                    new TagAudit { Id = 2, Note = "confirmed" }
                                ]
                            },
                            new ContactTag { Id = 2, Key = "verified", Val = "true", Audits = [] }
                        ]
                    },
                    new ContactMethod
                    {
                        Id = 2,
                        Type = "phone",
                        Value = "555-0303",
                        Label = new ContactLabel { DisplayName = "Mobile" },
                        Tags = []
                    }
                ]
            });
        await ctx.SaveChangesAsync();
    }

    public class Customer
    {
        public int CustomerId { get; set; }
        public string Name { get; set; } = "";
        public Address Address { get; set; } = new();
        public List<ContactMethod> ContactMethods { get; set; } = [];
    }

    public class Address
    {
        public string? Street { get; set; }
        public string? City { get; set; }
    }

    public class ContactMethod
    {
        public int Id { get; set; }
        public string Type { get; set; } = "";
        public string Value { get; set; } = "";
        public ContactLabel? Label { get; set; }
        public List<ContactTag> Tags { get; set; } = [];
    }

    public class ContactLabel
    {
        public string? DisplayName { get; set; }
    }

    public class ContactTag
    {
        public int Id { get; set; }
        public string Key { get; set; } = "";
        public string Val { get; set; } = "";
        /// <summary>
        /// Depth-3 OwnsMany — exercises the recursive <c>IsAllOwnedTablesSelect</c> path.
        /// </summary>
        public List<TagAudit> Audits { get; set; } = [];
    }

    /// <summary>
    /// Owned entity at depth 3 (Customer → ContactMethod → ContactTag → TagAudit).
    /// Used to verify that <c>IsAllOwnedTablesSelect</c> recurses correctly and does
    /// not leave an empty FROM clause or dangling ORDER BY alias in the generated N1QL.
    /// </summary>
    public class TagAudit
    {
        public int Id { get; set; }
        public string Note { get; set; } = "";
    }

    // -------------------------------------------------------------------------
    // Field-access / get-only model
    // Exercises FieldInfo fallback in MaterializeOwnedItem (read) and
    // SerializeOwnedItem / FillOwnsOneIntoDoc (write).
    // -------------------------------------------------------------------------

    /// <summary>
    /// Root entity whose OwnsOne and OwnsMany items have get-only scalar properties
    /// (no setter) so EF Core must read/write them via the compiler-generated backing
    /// field — the code path hardened by the FieldInfo fallback fixes.
    /// <para>
    /// <see cref="FieldContact.Tags"/> is a <see cref="HashSet{T}"/> nested inside
    /// an OwnsMany item, exercising the <c>ICollection&lt;T&gt;</c> non-<c>IList</c>
    /// clear path inside <c>MaterializeOwnedItem</c>'s nested navigation loop.
    /// </para>
    /// </summary>
    public class FieldAccessCustomer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public FieldAddress Address { get; set; } = new();
        public List<FieldContact> Contacts { get; set; } = [];
    }

    /// <summary>OwnsOne with get-only scalars — written via backing field.</summary>
    public class FieldAddress
    {
        public string? Street { get; }
        public string? City { get; }

        // Parameterless ctor required for EF Core materialisation.
        public FieldAddress() { }
        public FieldAddress(string? street, string? city) { Street = street; City = city; }
    }

    /// <summary>OwnsMany item with a get-only scalar and a HashSet nested OwnsMany.</summary>
    public class FieldContact
    {
        public int Id { get; set; }
        public string? Label { get; }
        /// <summary>Non-IList nested collection — exercises the ICollection&lt;T&gt; clear path.</summary>
        public HashSet<FieldTag> Tags { get; set; } = [];

        public FieldContact() { }
        public FieldContact(int id, string? label) { Id = id; Label = label; }
    }

    public class FieldTag
    {
        public int Id { get; set; }
        public string Key { get; set; } = "";
    }

    // -------------------------------------------------------------------------
    // HasConversion model — exercises value-converter round-trip on owned scalars
    // -------------------------------------------------------------------------

    public enum ContactStatus { Active, Inactive, Pending }

    /// <summary>
    /// Customer whose OwnsMany items have a <see cref="ContactStatus"/> property
    /// stored as a string via <c>HasConversion&lt;string&gt;</c>.
    /// Verifies that <see cref="CouchbaseOwnedCollectionMaterializer.ConvertFromJson"/> and
    /// <see cref="CouchbaseDatabaseWrapper.SerializeOwnedItem"/> both apply the converter.
    /// </summary>
    public class ConvertedCustomer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<ConvertedContact> Contacts { get; set; } = [];
    }

    public class ConvertedContact
    {
        public int Id { get; set; }
        public string Label { get; set; } = "";
        public ContactStatus Status { get; set; }
    }

    // -------------------------------------------------------------------------
    // ConvertsNulls model — exercises ValueConverter.ConvertsNulls on owned scalars
    // -------------------------------------------------------------------------

    /// <summary>
    /// Converter that maps <c>null</c> ↔ the sentinel string <c>"NULL_VALUE"</c>.
    /// <see cref="Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter.ConvertsNulls"/>
    /// is <see langword="true"/>, so the converter is called even when the model or
    /// stored value is <c>null</c>.
    /// </summary>
    public sealed class NullToSentinelConverter
        : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<string?, string>
    {
        public NullToSentinelConverter()
            : base(v => v ?? "NULL_VALUE", v => v == "NULL_VALUE" ? null : v) { }
        public override bool ConvertsNulls => true;
    }

    public class NullSentinelCustomer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public List<NullSentinelContact> Contacts { get; set; } = [];
    }

    public class NullSentinelContact
    {
        public int     Id    { get; set; }
        /// <summary>null in the model is stored as "NULL_VALUE" via <see cref="NullToSentinelConverter"/>.</summary>
        public string? Note  { get; set; }
    }

    // -------------------------------------------------------------------------
    // HashSet<T>-backed model — used by OwnedCollectionClearIntegrationTests
    // -------------------------------------------------------------------------

    /// <summary>
    /// An entity whose OwnsMany navigation uses HashSet&lt;T&gt; instead of List&lt;T&gt;.
    /// This exercises the ICollection&lt;T&gt; fallback clear path in MaterializeOwnedItem.
    /// </summary>
    public class HashSetCustomer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        /// <summary>Intentionally HashSet, not List — tests the non-IList clear path.</summary>
        public HashSet<HashSetTag> Tags { get; set; } = [];
    }

    public class HashSetTag
    {
        public int Id { get; set; }
        public string Value { get; set; } = "";
    }
}
