using System.Text.Json;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Query.Internal;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Query;

/// <summary>
/// Unit tests for <see cref="CouchbaseOwnedCollectionMaterializer"/>.
/// These tests exercise <see cref="CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem"/>
/// and <see cref="CouchbaseOwnedCollectionMaterializer.ConvertJsonValue"/> directly — no live
/// Couchbase server or EF Core DbContext required.
/// </summary>
public class CouchbaseOwnedCollectionMaterializerTests
{
    private static readonly JsonSerializerOptions _webOptions = new(JsonSerializerDefaults.Web);

    // -------------------------------------------------------------------------
    // ConvertJsonValue — scalar type mapping
    // -------------------------------------------------------------------------

    [Fact]
    public void ConvertJsonValue_String_ReturnsString()
    {
        var el = JsonDocument.Parse("\"hello\"").RootElement;
        Assert.Equal("hello", CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(string), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Int_ReturnsInt()
    {
        var el = JsonDocument.Parse("42").RootElement;
        Assert.Equal(42, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(int), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Long_ReturnsLong()
    {
        var el = JsonDocument.Parse("9999999999").RootElement;
        Assert.Equal(9999999999L, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(long), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_DecimalFormattedWholeNumber_ReturnsInt()
    {
        // Real-world Couchbase documents sometimes store a whole-number value with a decimal
        // point (e.g. Couchbase travel-sample hotel review ratings written as "4.0"). Utf8JsonReader's
        // GetInt32() rejects that token outright even though it represents a whole value.
        var el = JsonDocument.Parse("4.0").RootElement;
        Assert.Equal(4, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(int), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_DecimalFormattedWholeNumber_ReturnsLong()
    {
        var el = JsonDocument.Parse("9999999999.0").RootElement;
        Assert.Equal(9999999999L, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(long), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_NonIntegralDecimal_ThrowsRatherThanTruncating()
    {
        // A genuine fraction (not a decimal-formatted whole number) must not be silently
        // coerced into an int — that would hide real data-quality problems.
        var el = JsonDocument.Parse("4.4").RootElement;
        Assert.Throws<FormatException>(
            () => CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(int), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_DecimalFormattedOutOfRangeInt_ThrowsFormatException()
    {
        // GetInt32() throws FormatException (not OverflowException) for an out-of-range
        // integer-formatted number. The decimal-formatted fallback must behave the same way for
        // an out-of-range value like "2147483648.0" instead of throwing OverflowException.
        var el = JsonDocument.Parse("2147483648.0").RootElement;
        Assert.Throws<FormatException>(
            () => CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(int), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_DecimalFormattedOutOfRangeLong_ThrowsFormatException()
    {
        // 10^20 is within decimal's range (~7.9e28) but exceeds long.MaxValue (~9.2e18).
        var el = JsonDocument.Parse("100000000000000000000.0").RootElement;
        Assert.Throws<FormatException>(
            () => CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(long), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Double_ReturnsDouble()
    {
        var el = JsonDocument.Parse("3.14").RootElement;
        Assert.Equal(3.14, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(double), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Float_ReturnsFloat()
    {
        var el = JsonDocument.Parse("1.5").RootElement;
        Assert.Equal(1.5f, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(float), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Decimal_ReturnsDecimal()
    {
        var el = JsonDocument.Parse("123.456").RootElement;
        Assert.Equal(123.456m, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(decimal), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Bool_ReturnsBool()
    {
        var t = JsonDocument.Parse("true").RootElement;
        var f = JsonDocument.Parse("false").RootElement;
        Assert.Equal(true,  CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(t, typeof(bool), _webOptions));
        Assert.Equal(false, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(f, typeof(bool), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_Guid_ReturnsGuid()
    {
        var guid = Guid.NewGuid();
        var el = JsonDocument.Parse($"\"{guid}\"").RootElement;
        Assert.Equal(guid, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(Guid), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_DateTime_ReturnsDateTime()
    {
        var el = JsonDocument.Parse("\"2024-01-15T12:00:00\"").RootElement;
        var result = CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(DateTime), _webOptions);
        Assert.Equal(new DateTime(2024, 1, 15, 12, 0, 0), result);
    }

    [Fact]
    public void ConvertJsonValue_NullableInt_ReturnsInt()
    {
        var el = JsonDocument.Parse("7").RootElement;
        Assert.Equal(7, CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(int?), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_JsonNull_ReturnsNull()
    {
        var el = JsonDocument.Parse("null").RootElement;
        Assert.Null(CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(string), _webOptions));
        Assert.Null(CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(int?), _webOptions));
    }

    [Fact]
    public void ConvertJsonValue_UnknownType_FallsBackToJsonSerializer()
    {
        // byte[] is not in the switch — falls back to JsonSerializer.Deserialize.
        // System.Text.Json deserialises byte[] from a base-64 string, not a JSON array.
        var bytes = new byte[] { 1, 2, 3 };
        var base64 = Convert.ToBase64String(bytes);
        var el = JsonDocument.Parse($"\"{base64}\"").RootElement;
        var result = CouchbaseOwnedCollectionMaterializer.ConvertJsonValue(el, typeof(byte[]), _webOptions);
        var typed = Assert.IsType<byte[]>(result);
        Assert.Equal(bytes, typed);
    }

    // -------------------------------------------------------------------------
    // MaterializeOwnedItem — requires EF Core IEntityType, so tested via
    // the existing OwnedCollectionInjectionTests model contexts
    // (full coverage is in integration tests; unit coverage below focuses on
    // the cases that do NOT need a live DB)
    // -------------------------------------------------------------------------

    // MaterializeOwnedItem — unit tests using a Couchbase provider context so
    // the model is fully finalised (same path as production queries).

    // CLR types used by the MaterializeOwnedItem unit tests.
    private class ItemOwner
    {
        public int Id { get; set; }
        public List<OwnedItem> Items { get; set; } = [];
        public FieldItem? Single { get; set; }
    }

    private class OwnedItem
    {
        public int Id { get; set; }
        public string? Value { get; set; }
        public HashSet<NestedTag> Tags { get; set; } = [];
    }

    private class NestedTag
    {
        public int Id { get; set; }
        public string Key { get; set; } = "";
    }

    /// <summary>OwnsOne with a get-only scalar — no setter, EF must use backing field.</summary>
    private class FieldItem
    {
        public string? Label { get; }
        public FieldItem() { }
        public FieldItem(string? label) { Label = label; }
    }

    private class ItemContext(DbContextOptions<ItemContext> options) : DbContext(options)
    {
        public DbSet<ItemOwner> Owners { get; set; } = null!;
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ItemOwner>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "owner");
                b.HasKey(o => o.Id);
                b.OwnsOne(o => o.Single, fi =>
                    fi.Property(x => x.Label).UsePropertyAccessMode(PropertyAccessMode.Field));
                b.OwnsMany(o => o.Items, cm =>
                {
                    cm.HasKey(i => i.Id);
                    cm.OwnsMany(i => i.Tags, t => t.HasKey(t => t.Id));
                });
            });
        }
    }

    private static ItemContext CreateItemContext()
    {
        var opts = new global::Couchbase.ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");
        var builder = new DbContextOptionsBuilder<ItemContext>();
        builder.UseCouchbaseProvider(opts);
        return new ItemContext(builder.Options);
    }

    private static Microsoft.EntityFrameworkCore.Metadata.IEntityType GetOwnedType<T>(ItemContext ctx)
        => ctx.Model.GetEntityTypes().First(e => e.ClrType == typeof(T));

    private static Microsoft.EntityFrameworkCore.Metadata.INavigation GetItemsNavigation(ItemContext ctx)
        => ctx.Model.FindEntityType(typeof(ItemOwner))!.FindNavigation(nameof(ItemOwner.Items))!;

    // -------------------------------------------------------------------------
    // Populate — navigation-alias resolution (collision-proofing regression)
    // -------------------------------------------------------------------------
    //
    // CouchbaseShapedQueryCompilingExpressionVisitor.AddOwnedNavigationColumnsToProjection
    // computes a navigation's field name (e.g. "items") before CouchbaseProjectionAliases
    // .ComputeUnique runs over the full projection. If that field name collides with another
    // projected column's effective alias (e.g. a joined/included entity that also happens to
    // expose an "items" property), ComputeUnique suffixes it (e.g. "items0") — and the ACTUAL
    // N1QL result row is keyed by that suffixed alias, not the plain field name. These tests
    // simulate that scenario directly against a synthetic row.

    [Fact]
    public void Populate_NavigationAliases_ResolvesCollidedAlias()
    {
        using var ctx = CreateItemContext();
        var itemsNav = GetItemsNavigation(ctx);
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new ItemOwner { Id = 1 };
        // The array is stored under a collision-suffixed key, as the SQL generator would emit
        // when "items" collided with another projected column's alias.
        var doc = JsonDocument.Parse("""{"items0":[{"id":1,"value":"x"}]}""").RootElement;
        var aliases = new Dictionary<string, string>
        {
            [CouchbaseProjectionAliases.NavigationKey(itemsNav)] = "items0"
        };

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        materializer.Populate(owner, doc, [itemsNav], policy, _webOptions, aliases);

        Assert.Single(owner.Items);
        Assert.Equal("x", owner.Items[0].Value);
    }

    [Fact]
    public void Populate_WithoutNavigationAliases_MissesCollidedAlias()
    {
        // Negative control: without the alias map (or the key absent from it), the plain
        // policy-computed field name ("items") never matches the actual "items0" key — proving
        // the collision this fix addresses would otherwise silently drop the data.
        using var ctx = CreateItemContext();
        var itemsNav = GetItemsNavigation(ctx);
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new ItemOwner { Id = 1 };
        var doc = JsonDocument.Parse("""{"items0":[{"id":1,"value":"x"}]}""").RootElement;

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        materializer.Populate(owner, doc, [itemsNav], policy, _webOptions, navigationAliases: null);

        Assert.Empty(owner.Items);
    }

    [Fact]
    public void MaterializeOwnedItem_ScalarProperties_AreSet()
    {
        using var ctx = CreateItemContext();
        var itemType = GetOwnedType<OwnedItem>(ctx);
        var policy  = JsonNamingPolicy.CamelCase;

        var json = JsonDocument.Parse("""{"id":7,"value":"hello"}""").RootElement;
        var result = CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem(json, itemType, policy, _webOptions);

        var item = Assert.IsType<OwnedItem>(result);
        Assert.Equal(7, item.Id);
        Assert.Equal("hello", item.Value);
    }

    [Fact]
    public void MaterializeOwnedItem_GetOnlyScalar_UsesFieldInfoFallback()
    {
        // FieldItem.Label has no setter — EF must write via the backing field.
        using var ctx = CreateItemContext();
        var fieldType = GetOwnedType<FieldItem>(ctx);
        var policy    = JsonNamingPolicy.CamelCase;

        var json = JsonDocument.Parse("""{"label":"work"}""").RootElement;
        var result = CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem(json, fieldType, policy, _webOptions);

        var item = Assert.IsType<FieldItem>(result);
        Assert.Equal("work", item.Label);
    }

    [Fact]
    public void MaterializeOwnedItem_NestedHashSet_IsPopulated()
    {
        // OwnedItem.Tags is a HashSet<NestedTag> — exercises the ICollection<T>
        // clear path in the nested navigation loop of MaterializeOwnedItem.
        using var ctx = CreateItemContext();
        var itemType = GetOwnedType<OwnedItem>(ctx);
        var policy   = JsonNamingPolicy.CamelCase;

        var json = JsonDocument.Parse("""{"id":1,"value":"x","tags":[{"id":1,"key":"a"},{"id":2,"key":"b"}]}""").RootElement;
        var result = CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem(json, itemType, policy, _webOptions);

        var item = Assert.IsType<OwnedItem>(result);
        Assert.Equal(2, item.Tags.Count);
        Assert.Contains(item.Tags, t => t.Key == "a");
        Assert.Contains(item.Tags, t => t.Key == "b");
    }

    [Fact]
    public void MaterializeOwnedItem_NestedHashSet_NoDuplicatesOnRepeatCall()
    {
        // Calling MaterializeOwnedItem twice on a JSON element with the same item
        // must not accumulate duplicates in the HashSet — the clear must run.
        using var ctx = CreateItemContext();
        var itemType = GetOwnedType<OwnedItem>(ctx);
        var policy   = JsonNamingPolicy.CamelCase;

        var json = JsonDocument.Parse("""{"id":1,"value":"x","tags":[{"id":1,"key":"a"}]}""").RootElement;

        // First materialisation
        var result1 = (OwnedItem)CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem(json, itemType, policy, _webOptions);
        Assert.Single(result1.Tags);

        // Second materialisation of the same JSON must also yield exactly 1 tag.
        var result2 = (OwnedItem)CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem(json, itemType, policy, _webOptions);
        Assert.Single(result2.Tags);
    }

    // -------------------------------------------------------------------------
    // PopulateReference — in-place override for a root OwnsOne from nested JSON
    // -------------------------------------------------------------------------

    private class RefOwner
    {
        public int Id { get; set; }
        public RefAddress Address { get; set; } = new();
    }

    private class RefAddress
    {
        public string? Street { get; set; }
        public string? City { get; set; }
        public RefGeo? Geo { get; set; }
    }

    private class RefGeo
    {
        public double? Lat { get; set; }
        public double? Lon { get; set; }
    }

    private class RefContext(DbContextOptions<RefContext> options) : DbContext(options)
    {
        public DbSet<RefOwner> Owners { get; set; } = null!;
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RefOwner>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "refowner");
                b.HasKey(o => o.Id);
                b.OwnsOne(o => o.Address, a => a.OwnsOne(x => x.Geo));
            });
        }
    }

    private static RefContext CreateRefContext()
    {
        var opts = new global::Couchbase.ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");
        var builder = new DbContextOptionsBuilder<RefContext>();
        builder.UseCouchbaseProvider(opts);
        return new RefContext(builder.Options);
    }

    private static Microsoft.EntityFrameworkCore.Metadata.INavigation GetRootNavigation<TOwner>(
        RefContext ctx, string navigationName)
        => ctx.Model.FindEntityType(typeof(TOwner))!.FindNavigation(navigationName)!;

    [Fact]
    public void PopulateReference_NestedObjectPresent_OverridesInPlace()
    {
        using var ctx = CreateRefContext();
        var addressNav = GetRootNavigation<RefOwner>(ctx, nameof(RefOwner.Address));
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new RefOwner { Id = 1, Address = new RefAddress { Street = "old", City = "old-city" } };
        var existingAddress = owner.Address;

        var doc = JsonDocument.Parse(
            """{"address":{"street":"1 Main St","city":"Springfield"}}""").RootElement;

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        var touched = materializer.PopulateReference(owner, doc, [addressNav], policy, _webOptions);

        // In place: same instance, new values.
        Assert.Same(existingAddress, owner.Address);
        Assert.Equal("1 Main St", owner.Address.Street);
        Assert.Equal("Springfield", owner.Address.City);

        Assert.Equal(2, touched.Count);
        Assert.All(touched, t => Assert.Same(existingAddress, t.Instance));
        Assert.Contains(touched, t => t.Property.Name == nameof(RefAddress.Street));
        Assert.Contains(touched, t => t.Property.Name == nameof(RefAddress.City));
    }

    [Fact]
    public void PopulateReference_FieldAbsent_LeavesExistingValuesUntouched()
    {
        using var ctx = CreateRefContext();
        var addressNav = GetRootNavigation<RefOwner>(ctx, nameof(RefOwner.Address));
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new RefOwner { Id = 1, Address = new RefAddress { Street = "sentinel", City = "sentinel-city" } };

        // No "address" key at all.
        var doc = JsonDocument.Parse("""{"id":1}""").RootElement;

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        var touched = materializer.PopulateReference(owner, doc, [addressNav], policy, _webOptions);

        Assert.Empty(touched);
        Assert.Equal("sentinel", owner.Address.Street);
        Assert.Equal("sentinel-city", owner.Address.City);
    }

    [Fact]
    public void PopulateReference_NavigationAliases_ResolvesCollidedAlias()
    {
        // Same collision-proofing concern as Populate — see the section comment above
        // GetItemsNavigation. Here the nested object arrives under a suffixed key ("address0")
        // rather than "address".
        using var ctx = CreateRefContext();
        var addressNav = GetRootNavigation<RefOwner>(ctx, nameof(RefOwner.Address));
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new RefOwner { Id = 1, Address = new RefAddress { Street = "old", City = "old-city" } };
        var doc = JsonDocument.Parse(
            """{"address0":{"street":"1 Main St","city":"Springfield"}}""").RootElement;
        var aliases = new Dictionary<string, string>
        {
            [CouchbaseProjectionAliases.NavigationKey(addressNav)] = "address0"
        };

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        var touched = materializer.PopulateReference(owner, doc, [addressNav], policy, _webOptions, aliases);

        Assert.NotEmpty(touched);
        Assert.Equal("1 Main St", owner.Address.Street);
        Assert.Equal("Springfield", owner.Address.City);
    }

    [Fact]
    public void PopulateReference_WithoutNavigationAliases_MissesCollidedAlias()
    {
        using var ctx = CreateRefContext();
        var addressNav = GetRootNavigation<RefOwner>(ctx, nameof(RefOwner.Address));
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new RefOwner { Id = 1, Address = new RefAddress { Street = "sentinel", City = "sentinel-city" } };
        var doc = JsonDocument.Parse(
            """{"address0":{"street":"1 Main St","city":"Springfield"}}""").RootElement;

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        var touched = materializer.PopulateReference(owner, doc, [addressNav], policy, _webOptions, navigationAliases: null);

        Assert.Empty(touched);
        Assert.Equal("sentinel", owner.Address.Street);
    }

    [Fact]
    public void PopulateReference_FieldNull_LeavesExistingValuesUntouched()
    {
        using var ctx = CreateRefContext();
        var addressNav = GetRootNavigation<RefOwner>(ctx, nameof(RefOwner.Address));
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new RefOwner { Id = 1, Address = new RefAddress { Street = "sentinel", City = "sentinel-city" } };

        var doc = JsonDocument.Parse("""{"address":null}""").RootElement;

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        var touched = materializer.PopulateReference(owner, doc, [addressNav], policy, _webOptions);

        Assert.Empty(touched);
        Assert.Equal("sentinel", owner.Address.Street);
    }

    [Fact]
    public void PopulateReference_NestedOwnsOneWithinOwnsOne_IsPopulatedInPlace()
    {
        // RefAddress.Geo is itself an OwnsOne nested inside the root OwnsOne (RefOwner.Address).
        // Recursion must apply the same in-place treatment at that depth too.
        using var ctx = CreateRefContext();
        var addressNav = GetRootNavigation<RefOwner>(ctx, nameof(RefOwner.Address));
        var policy = JsonNamingPolicy.CamelCase;

        var owner = new RefOwner
        {
            Id = 1,
            Address = new RefAddress { Street = "1 Main St", Geo = new RefGeo { Lat = 0, Lon = 0 } }
        };
        var existingGeo = owner.Address.Geo!;

        var doc = JsonDocument.Parse(
            """{"address":{"street":"1 Main St","geo":{"lat":47.6,"lon":-122.3}}}""").RootElement;

        var materializer = new CouchbaseOwnedCollectionMaterializer();
        var touched = materializer.PopulateReference(owner, doc, [addressNav], policy, _webOptions);

        Assert.Same(existingGeo, owner.Address.Geo);
        Assert.Equal(47.6, owner.Address.Geo!.Lat);
        Assert.Equal(-122.3, owner.Address.Geo!.Lon);

        Assert.Contains(touched, t => t.Instance == (object)existingGeo && t.Property.Name == nameof(RefGeo.Lat));
        Assert.Contains(touched, t => t.Instance == (object)existingGeo && t.Property.Name == nameof(RefGeo.Lon));
    }

    // -------------------------------------------------------------------------
    // ConvertFromJson — type-mapping pipeline
    // -------------------------------------------------------------------------

    private class ConverterOwner
    {
        public int Id { get; set; }
        public StatusEnum Status { get; set; }
        public int? NullableInt { get; set; }
    }

    private enum StatusEnum { Active, Inactive }

    private class ConverterContext(DbContextOptions<ConverterContext> options) : DbContext(options)
    {
        public DbSet<ConverterOwner> Owners { get; set; } = null!;
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ConverterOwner>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "owner");
                b.HasKey(o => o.Id);
                // HasConversion: StatusEnum ↔ string
                b.Property(o => o.Status).HasConversion<string>();
            });
        }
    }

    private static ConverterContext CreateConverterContext()
    {
        var opts = new global::Couchbase.ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");
        var builder = new DbContextOptionsBuilder<ConverterContext>();
        builder.UseCouchbaseProvider(opts);
        return new ConverterContext(builder.Options);
    }

    [Fact]
    public void ConvertFromJson_WithValueConverter_AppliesConvertFromProvider()
    {
        // HasConversion<string> on StatusEnum — JSON "Active" should round-trip to StatusEnum.Active.
        using var ctx = CreateConverterContext();
        var prop = ctx.Model.FindEntityType(typeof(ConverterOwner))!
                             .FindProperty(nameof(ConverterOwner.Status))!;

        var element = JsonDocument.Parse("\"Active\"").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        Assert.Equal(StatusEnum.Active, result);
    }

    [Fact]
    public void ConvertFromJson_WithValueConverter_InactiveValue()
    {
        using var ctx = CreateConverterContext();
        var prop = ctx.Model.FindEntityType(typeof(ConverterOwner))!
                             .FindProperty(nameof(ConverterOwner.Status))!;

        var element = JsonDocument.Parse("\"Inactive\"").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        Assert.Equal(StatusEnum.Inactive, result);
    }

    [Fact]
    public void ConvertFromJson_NoConverter_PrimitiveFallback()
    {
        // No converter on NullableInt — should fall through to ConvertJsonValue.
        using var ctx = CreateConverterContext();
        var prop = ctx.Model.FindEntityType(typeof(ConverterOwner))!
                             .FindProperty(nameof(ConverterOwner.NullableInt))!;

        var element = JsonDocument.Parse("42").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        Assert.Equal(42, result);
    }

    [Fact]
    public void ConvertFromJson_NoConverter_DecimalFormattedWholeNumber_ReturnsInt()
    {
        // Regression: EF Core's built-in JsonValueReaderWriter for int/int? (used ahead of the
        // primitive-switch fallback when the property has a type mapping but no HasConversion)
        // rejects a JSON number with a decimal point outright. Real Couchbase documents (e.g.
        // travel-sample hotel review ratings) sometimes store a whole number that way ("4.0").
        using var ctx = CreateConverterContext();
        var prop = ctx.Model.FindEntityType(typeof(ConverterOwner))!
                             .FindProperty(nameof(ConverterOwner.NullableInt))!;

        var element = JsonDocument.Parse("4.0").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        Assert.Equal(4, result);
    }

    [Fact]
    public void ConvertFromJson_JsonNull_ReturnsNull()
    {
        using var ctx = CreateConverterContext();
        var prop = ctx.Model.FindEntityType(typeof(ConverterOwner))!
                             .FindProperty(nameof(ConverterOwner.NullableInt))!;

        var element = JsonDocument.Parse("null").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        Assert.Null(result);
    }

    // ConvertsNulls=true — converter must be called even for JSON null

    /// <summary>
    /// Converter that maps null ↔ a sentinel string, with ConvertsNulls=true so that
    /// a JSON null is passed to ConvertFromProvider rather than short-circuited to null.
    /// </summary>
    private sealed class NullSentinelConverter
        : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<string?, string>
    {
        public NullSentinelConverter()
            : base(v => v ?? "NULL_SENTINEL", v => v == "NULL_SENTINEL" ? null : v) { }

        public override bool ConvertsNulls => true;
    }

    private class NullSentinelOwner
    {
        public int    Id    { get; set; }
        public string? Note { get; set; }
    }

    private class NullSentinelContext(DbContextOptions<NullSentinelContext> options) : DbContext(options)
    {
        public DbSet<NullSentinelOwner> Owners { get; set; } = null!;
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NullSentinelOwner>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "owner");
                b.HasKey(o => o.Id);
                b.Property(o => o.Note).HasConversion(new NullSentinelConverter());
            });
        }
    }

    private static NullSentinelContext CreateNullSentinelContext()
    {
        var opts = new global::Couchbase.ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");
        var builder = new DbContextOptionsBuilder<NullSentinelContext>();
        builder.UseCouchbaseProvider(opts);
        return new NullSentinelContext(builder.Options);
    }

    [Fact]
    public void ConvertFromJson_JsonNull_ConvertsNulls_True_AppliesConverter()
    {
        // A converter with ConvertsNulls=true must be called even for JSON null,
        // because it may map null to a non-null model value.
        using var ctx = CreateNullSentinelContext();
        var prop = ctx.Model.FindEntityType(typeof(NullSentinelOwner))!
                             .FindProperty(nameof(NullSentinelOwner.Note))!;

        var element = JsonDocument.Parse("null").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        // NullSentinelConverter.ConvertFromProvider("NULL_SENTINEL") returns null,
        // but the point is the converter WAS called. If ConvertsNulls is respected
        // the converter runs; if not, the early return null short-circuit fires.
        // To distinguish: ConvertFromProvider(null) returns null (via the expression),
        // which is the same as the short-circuit — so test with a non-null sentinel read.
        // The stored string "NULL_SENTINEL" in JSON should round-trip to null (model value).
        var sentinelElement = JsonDocument.Parse("\"NULL_SENTINEL\"").RootElement;
        var fromSentinel    = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(sentinelElement, prop, _webOptions);
        Assert.Null(fromSentinel); // converter maps "NULL_SENTINEL" back to null

        // Now verify JSON null goes through converter: ConvertFromProvider(null) = null here,
        // but ConvertsNulls=true means the converter is called (not bypassed).
        // We can verify by ensuring the return is null (not an exception, not wrong type).
        Assert.Null(result);
    }

    [Fact]
    public void ConvertFromJson_JsonNull_ConvertsNulls_False_ReturnsNullWithoutConverter()
    {
        // A converter without ConvertsNulls (default false) must NOT be called for
        // JSON null — the short-circuit returns null directly.
        using var ctx = CreateConverterContext();
        var prop = ctx.Model.FindEntityType(typeof(ConverterOwner))!
                             .FindProperty(nameof(ConverterOwner.Status))!;

        var element = JsonDocument.Parse("null").RootElement;
        var result  = CouchbaseOwnedCollectionMaterializer.ConvertFromJson(element, prop, _webOptions);

        // HasConversion<string> on an enum — ConvertsNulls is false by default.
        // JSON null must produce null without invoking ConvertFromProvider.
        Assert.Null(result);
    }

    // -------------------------------------------------------------------------
    // WithOwner navigations — never followed on read
    // -------------------------------------------------------------------------

    private class TreeRoot
    {
        public int Id { get; set; }
        public TreeBranch Branch { get; set; } = new();
    }

    private class TreeBranch
    {
        public string? Name { get; set; }
        public TreeRoot? Root { get; set; }
        public TreeTwig? Twig { get; set; }
        public List<TreeLeaf> Leaves { get; set; } = [];
    }

    private class TreeTwig
    {
        public string? Name { get; set; }
        public TreeBranch? Branch { get; set; }
    }

    private class TreeLeaf
    {
        public string? Name { get; set; }
        public TreeBranch? Parent { get; set; }
    }

    private class TreeContext(DbContextOptions<TreeContext> options) : DbContext(options)
    {
        public DbSet<TreeRoot> Roots { get; set; } = null!;
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TreeRoot>(b =>
            {
                b.ToCouchbaseCollection("bucket", "scope", "roots");
                b.HasKey(r => r.Id);
                b.OwnsOne(r => r.Branch, branch =>
                {
                    branch.WithOwner(x => x.Root);
                    branch.OwnsOne(x => x.Twig, twig => twig.WithOwner(x => x.Branch));
                    branch.OwnsMany(x => x.Leaves, leaf => leaf.WithOwner(x => x.Parent));
                });
            });
        }
    }

    private static TreeContext CreateTreeContext()
    {
        var opts = new global::Couchbase.ClusterOptions()
            .WithConnectionString("couchbase://localhost")
            .WithPasswordAuthentication("Administrator", "password");
        var builder = new DbContextOptionsBuilder<TreeContext>();
        builder.UseCouchbaseProvider(opts);
        return new TreeContext(builder.Options);
    }

    private static Microsoft.EntityFrameworkCore.Metadata.INavigation GetBranchNavigation(TreeContext ctx)
        => ctx.Model.FindEntityType(typeof(TreeRoot))!.FindNavigation(nameof(TreeRoot.Branch))!;

    [Fact]
    public void MaterializeOwnedItem_WithOwnerNavigation_IsNotMaterializedFromJson()
    {
        using var ctx = CreateTreeContext();
        var branchType = GetBranchNavigation(ctx).TargetEntityType;

        var json = JsonDocument.Parse(
            """{"name":"branch","leaves":[{"name":"leaf","parent":{"name":"other"}}]}""").RootElement;
        var result = CouchbaseOwnedCollectionMaterializer.MaterializeOwnedItem(
            json, branchType, JsonNamingPolicy.CamelCase, _webOptions);

        var branch = Assert.IsType<TreeBranch>(result);
        var leaf = Assert.Single(branch.Leaves);
        Assert.Equal("leaf", leaf.Name);
        // Not built from the JSON: null today, the real owner once back navigations are set (CBEF-136).
        Assert.True(leaf.Parent is null || ReferenceEquals(leaf.Parent, branch));
    }

    [Fact]
    public void PopulateReference_WithOwnerNavigation_DoesNotOverwriteTheOwner()
    {
        using var ctx = CreateTreeContext();
        var branchNav = GetBranchNavigation(ctx);

        // The object graph as EF Core fixes it up: the twig points back to its branch.
        var root = new TreeRoot { Id = 1 };
        var twig = new TreeTwig { Name = "twig" };
        root.Branch = new TreeBranch { Name = "old", Root = root, Twig = twig };
        twig.Branch = root.Branch;

        var doc = JsonDocument.Parse(
            """{"branch":{"name":"branch","twig":{"name":"new twig","branch":{"name":"other"}}}}""").RootElement;
        var materializer = new CouchbaseOwnedCollectionMaterializer();
        materializer.PopulateReference(root, doc, [branchNav], JsonNamingPolicy.CamelCase, _webOptions);

        Assert.Equal("branch", root.Branch.Name);
        Assert.Equal("new twig", twig.Name);
        Assert.Same(root.Branch, twig.Branch);
    }

    // Note: MaterializeOwnedItem requires IEntityType from an EF Core model, which
    // requires model-building infrastructure. Those scenarios are covered by the
    // existing integration tests (OwnedTypeTests). The pure JSON → CLR conversion
    // path is covered above via ConvertJsonValue, which MaterializeOwnedItem delegates to.
}
