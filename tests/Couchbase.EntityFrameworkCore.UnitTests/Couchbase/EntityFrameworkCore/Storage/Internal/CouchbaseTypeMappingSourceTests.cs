using System.Text.Json.Nodes;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Storage.Json;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Moq;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Storage.Internal;

public class CouchbaseTypeMappingSourceTests
{
    private readonly CouchbaseTypeMappingSource _typeMappingSource;

    public CouchbaseTypeMappingSourceTests()
    {
        var mockJsonReaderWriterSource = new Mock<IJsonValueReaderWriterSource>();
        mockJsonReaderWriterSource
            .Setup(x => x.FindReaderWriter(It.IsAny<Type>()))
            .Returns((JsonValueReaderWriter?)null);

        var mockValueConverterSelector = new Mock<IValueConverterSelector>();

        var dependencies = new TypeMappingSourceDependencies(
            mockValueConverterSelector.Object,
            mockJsonReaderWriterSource.Object,
            Array.Empty<ITypeMappingSourcePlugin>());

        var relationalDependencies = new RelationalTypeMappingSourceDependencies(
            Array.Empty<IRelationalTypeMappingSourcePlugin>());

        _typeMappingSource = new CouchbaseTypeMappingSource(dependencies, relationalDependencies, "yyyy-MM-ddTHH:mm:ss.FFFK");
    }

    // Inside a JSON container (an owned or complex type) EF Core reads and writes every value
    // through its mapping's JSON reader/writer, so a mapping without one cannot be materialized.
    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(long))]
    [InlineData(typeof(byte))]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(double))]
    [InlineData(typeof(bool))]
    [InlineData(typeof(string))]
    [InlineData(typeof(char))]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(DateOnly))]
    [InlineData(typeof(TimeOnly))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(byte[]))]
    public void EveryMapping_HasAJsonValueReaderWriter(Type clrType)
        => Assert.NotNull(_typeMappingSource.FindMapping(clrType)!.JsonValueReaderWriter);

    [Fact]
    public void ByteArray_JsonValue_IsTheSameBase64String()
    {
        var readerWriter = _typeMappingSource.FindMapping(typeof(byte[]))!.JsonValueReaderWriter!;

        Assert.Equal("\"AQID\"", readerWriter.ToJsonString(new byte[] { 1, 2, 3 }));
    }

    #region Numeric Types -> NUMBER

    [Fact]
    public void FindMapping_Int_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(int));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(int), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_UInt_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(uint));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(uint), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Long_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(long));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(long), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_ULong_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(ulong));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(ulong), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Short_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(short));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(short), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_UShort_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(ushort));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(ushort), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Byte_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(byte));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(byte), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_SByte_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(sbyte));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(sbyte), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Float_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(float));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(float), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Double_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(double));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(double), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Decimal_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(decimal));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
        Assert.Equal(typeof(decimal), mapping.ClrType);
    }

    #endregion

    #region Boolean -> BOOLEAN

    [Fact]
    public void FindMapping_Bool_ReturnsBooleanType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(bool));

        Assert.NotNull(mapping);
        Assert.Equal("BOOLEAN", mapping.StoreType);
        Assert.Equal(typeof(bool), mapping.ClrType);
    }

    #endregion

    #region String Types -> STRING

    [Fact]
    public void FindMapping_String_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(string));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(string), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_Char_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(char));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(char), mapping.ClrType);
    }

    #endregion

    #region Date/Time Types -> STRING

    [Fact]
    public void FindMapping_DateTime_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(DateTime));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(DateTime), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_DateTime_UsesConfiguredFormat_NotStockTimestampSyntax()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(DateTime));

        Assert.IsType<CouchbaseDateTimeTypeMapping>(mapping);

        var literal = mapping!.GenerateSqlLiteral(new DateTime(2026, 3, 14, 9, 26, 53, 123, DateTimeKind.Utc));
        Assert.DoesNotContain("TIMESTAMP", literal, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("'2026-03-14T09:26:53.123Z'", literal);
    }

    [Fact]
    public void FindMapping_DateTimeOffset_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(DateTimeOffset));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(DateTimeOffset), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_DateOnly_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(DateOnly));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(DateOnly), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_TimeOnly_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(TimeOnly));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(TimeOnly), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_TimeSpan_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(TimeSpan));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(TimeSpan), mapping.ClrType);
    }

    #endregion

    #region Other Types -> STRING

    [Fact]
    public void FindMapping_Guid_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(Guid));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(Guid), mapping.ClrType);
    }

    [Fact]
    public void FindMapping_ByteArray_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(byte[]));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
        Assert.Equal(typeof(byte[]), mapping.ClrType);
    }

    #endregion

    #region JSON Types

    [Fact]
    public void FindMapping_JsonObject_ReturnsObjectType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(JsonObject));

        Assert.NotNull(mapping);
        Assert.Equal(typeof(JsonObject), mapping.ClrType);
        Assert.Equal("OBJECT", mapping.StoreType);
        Assert.IsType<CouchbaseTypeMapping>(mapping);
    }

    [Fact]
    public void FindMapping_JsonArray_ReturnsArrayType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(JsonArray));

        Assert.NotNull(mapping);
        Assert.Equal(typeof(JsonArray), mapping.ClrType);
        Assert.Equal("ARRAY", mapping.StoreType);
        Assert.IsType<CouchbaseTypeMapping>(mapping);
    }

    #endregion

    #region Nullable Types

    [Fact]
    public void FindMapping_NullableInt_ReturnsNumberType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(int?));

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
    }

    [Fact]
    public void FindMapping_NullableBool_ReturnsBooleanType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(bool?));

        Assert.NotNull(mapping);
        Assert.Equal("BOOLEAN", mapping.StoreType);
    }

    [Fact]
    public void FindMapping_NullableDateTime_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(DateTime?));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
    }

    [Fact]
    public void FindMapping_NullableGuid_ReturnsStringType()
    {
        var mapping = _typeMappingSource.FindMapping(typeof(Guid?));

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
    }

    #endregion

    #region Theory Tests for All Numeric Types

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(uint))]
    [InlineData(typeof(long))]
    [InlineData(typeof(ulong))]
    [InlineData(typeof(short))]
    [InlineData(typeof(ushort))]
    [InlineData(typeof(byte))]
    [InlineData(typeof(sbyte))]
    [InlineData(typeof(float))]
    [InlineData(typeof(double))]
    [InlineData(typeof(decimal))]
    public void FindMapping_NumericTypes_AllMapToNumber(Type clrType)
    {
        var mapping = _typeMappingSource.FindMapping(clrType);

        Assert.NotNull(mapping);
        Assert.Equal("NUMBER", mapping.StoreType);
    }

    [Theory]
    [InlineData(typeof(DateTime))]
    [InlineData(typeof(DateTimeOffset))]
    [InlineData(typeof(DateOnly))]
    [InlineData(typeof(TimeOnly))]
    [InlineData(typeof(TimeSpan))]
    [InlineData(typeof(Guid))]
    [InlineData(typeof(string))]
    [InlineData(typeof(char))]
    [InlineData(typeof(byte[]))]
    public void FindMapping_StringSerializedTypes_AllMapToString(Type clrType)
    {
        var mapping = _typeMappingSource.FindMapping(clrType);

        Assert.NotNull(mapping);
        Assert.Equal("STRING", mapping.StoreType);
    }

    #endregion

    #region SQL Literal Generation Tests

    [Fact]
    public void StringMapping_GenerateSqlLiteral_ProducesSingleQuotedLiteral()
    {
        // Arrange - Get the actual mapping used by the provider for strings
        var mapping = _typeMappingSource.FindMapping(typeof(string));

        // Act
        var literal = mapping!.GenerateSqlLiteral("MyDiscriminator");

        // Assert - EF Core's StringTypeMapping uses single quotes for SQL
        Assert.Equal("'MyDiscriminator'", literal);
    }

    [Fact]
    public void StringMapping_GenerateSqlLiteral_EscapesSingleQuotes()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(string));

        // Act
        var literal = mapping!.GenerateSqlLiteral("It's a test");

        // Assert - Single quotes should be escaped by doubling
        Assert.Equal("'It''s a test'", literal);
    }

    [Fact]
    public void StringMapping_GenerateSqlLiteral_WithNull_ReturnsNull()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(string));

        // Act
        var literal = mapping!.GenerateSqlLiteral(null);

        // Assert
        Assert.Equal("NULL", literal);
    }

    [Fact]
    public void DecimalMapping_GenerateSqlLiteral_IsCultureInvariant()
    {
        // Uses the stock EF Core DecimalTypeMapping unmodified (CouchbaseTypeMappingSource.cs
        // registers it as-is), which already formats with CultureInfo.InvariantCulture -- but a
        // future change that reintroduces a bare ToString()/string.Format without an explicit
        // IFormatProvider would silently corrupt N1QL for any de-DE-style comma-decimal culture
        // (e.g. "19,99" is either a syntax error or two arguments, not one number). This guards
        // that regression class directly, mirroring Linq2Couchbase's own defensive test for the
        // exact same concern.
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            var mapping = _typeMappingSource.FindMapping(typeof(decimal));
            var literal = mapping!.GenerateSqlLiteral(19.99m);

            Assert.Contains("19.99", literal);
            Assert.DoesNotContain(",", literal);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void BoolMapping_GenerateSqlLiteral_ProducesTrueFalseLiterals()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(bool));

        // Act
        var trueLiteral = mapping!.GenerateSqlLiteral(true);
        var falseLiteral = mapping!.GenerateSqlLiteral(false);

        // Assert - Couchbase SQL++ uses TRUE/FALSE, not 1/0
        Assert.Equal("TRUE", trueLiteral);
        Assert.Equal("FALSE", falseLiteral);
    }

    [Fact]
    public void BoolMapping_ReturnsCouchbaseBoolTypeMapping()
    {
        // Arrange & Act
        var mapping = _typeMappingSource.FindMapping(typeof(bool));

        // Assert
        Assert.IsType<CouchbaseBoolTypeMapping>(mapping);
    }

    [Fact]
    public void IntMapping_GenerateSqlLiteral_ProducesUnquotedNumber()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(int));

        // Act
        var literal = mapping!.GenerateSqlLiteral(42);

        // Assert
        Assert.Equal("42", literal);
    }

    [Fact]
    public void JsonObjectMapping_GenerateSqlLiteral_ProducesRawJson()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(JsonObject));
        var jsonObject = new JsonObject { ["key"] = "value" };

        // Act
        var literal = mapping!.GenerateSqlLiteral(jsonObject);

        // Assert - Should be raw JSON, not quoted
        Assert.Equal("{\"key\":\"value\"}", literal);
    }

    [Fact]
    public void JsonArrayMapping_GenerateSqlLiteral_ProducesRawJson()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(JsonArray));
        var jsonArray = new JsonArray { 1, 2, 3 };

        // Act
        var literal = mapping!.GenerateSqlLiteral(jsonArray);

        // Assert - Should be raw JSON array, not quoted
        Assert.Equal("[1,2,3]", literal);
    }

    #endregion

    #region Null ClrType Handling

    [Fact]
    public void FindMapping_WithStoreTypeOnly_DoesNotThrow()
    {
        // When EF requests a mapping by store type only (e.g., during scaffolding),
        // ClrType is null. The provider should fall back to base implementation
        // rather than throwing an exception.

        // Act - Call FindMapping with store type name only (no CLR type)
        // This exercises the null ClrType code path in FindMapping(in RelationalTypeMappingInfo)
        var exception = Record.Exception(() => _typeMappingSource.FindMapping("STRING"));

        // Assert - Should not throw
        Assert.Null(exception);
    }

    [Fact]
    public void FindMapping_WithStoreTypeOnly_ReturnsMapping()
    {
        // When EF requests a mapping by store type only,
        // it falls back to base implementation which may return a mapping

        // Act
        var mapping = _typeMappingSource.FindMapping("NUMBER");

        // Assert - May return null or a mapping, but should not throw
        // The base implementation handles store-type-only lookups
        Assert.True(mapping == null || mapping.StoreType == "NUMBER");
    }

    [Theory]
    [InlineData("STRING")]
    [InlineData("NUMBER")]
    [InlineData("BOOLEAN")]
    [InlineData("OBJECT")]
    [InlineData("ARRAY")]
    [InlineData("UNKNOWN_TYPE")]
    public void FindMapping_WithVariousStoreTypes_DoesNotThrow(string storeType)
    {
        // The null ClrType code path should gracefully handle any store type

        // Act & Assert - Should not throw for any store type
        var exception = Record.Exception(() => _typeMappingSource.FindMapping(storeType));
        Assert.Null(exception);
    }

    #endregion

    #region SQL++ Literal Format Validation

    [Fact]
    public void JsonObjectLiteral_IsValidSqlPlusPlus_NotWrappedInQuotes()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(JsonObject));
        var jsonObject = new JsonObject { ["name"] = "test" };

        // Act
        var literal = mapping!.GenerateSqlLiteral(jsonObject);

        // Assert - SQL++ JSON object literals must NOT be wrapped in quotes
        // Valid SQL++: {"name":"test"}
        // Invalid SQL++: "{"name":"test"}" or '{"name":"test"}'
        Assert.StartsWith("{", literal);
        Assert.EndsWith("}", literal);
        Assert.DoesNotMatch("^[\"'].*[\"']$", literal); // Not wrapped in quotes
    }

    [Fact]
    public void JsonArrayLiteral_IsValidSqlPlusPlus_NotWrappedInQuotes()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(JsonArray));
        var jsonArray = new JsonArray { "a", "b" };

        // Act
        var literal = mapping!.GenerateSqlLiteral(jsonArray);

        // Assert - SQL++ JSON array literals must NOT be wrapped in quotes
        // Valid SQL++: ["a","b"]
        // Invalid SQL++: "["a","b"]" or '["a","b"]'
        Assert.StartsWith("[", literal);
        Assert.EndsWith("]", literal);
        Assert.DoesNotMatch("^[\"'].*[\"']$", literal); // Not wrapped in quotes
    }

    [Fact]
    public void StringLiteral_IsValidSqlPlusPlus_UsesSingleQuotes()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(string));

        // Act
        var literal = mapping!.GenerateSqlLiteral("MyDiscriminator");

        // Assert - SQL++ string literals use single quotes
        // Valid SQL++: 'MyDiscriminator'
        // NOT double quotes: "MyDiscriminator"
        Assert.StartsWith("'", literal);
        Assert.EndsWith("'", literal);
        Assert.Equal("'MyDiscriminator'", literal);
    }

    [Fact]
    public void StringLiteral_WithEmbeddedQuotes_EscapesCorrectly()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(string));

        // Act
        var literal = mapping!.GenerateSqlLiteral("It's a \"test\"");

        // Assert - Single quotes escaped by doubling, double quotes pass through
        Assert.StartsWith("'", literal);
        Assert.EndsWith("'", literal);
        Assert.Contains("''", literal); // Escaped single quote
    }

    [Fact]
    public void JsonObjectLiteral_CanBeUsedInSelectStatement()
    {
        // This test demonstrates the literal format is valid for SQL++ SELECT
        // Example: SELECT {"key": "value"} AS obj FROM bucket
        var mapping = _typeMappingSource.FindMapping(typeof(JsonObject));
        var jsonObject = new JsonObject { ["status"] = "active", ["count"] = 42 };

        var literal = mapping!.GenerateSqlLiteral(jsonObject);

        // The literal should be directly usable in SQL++ without additional escaping
        var sqlFragment = $"SELECT {literal} AS obj";

        // Valid SQL++: SELECT {"status":"active","count":42} AS obj
        Assert.Contains("{\"status\":\"active\",\"count\":42}", sqlFragment);
        Assert.DoesNotContain("\"{\\'", sqlFragment); // No double-escaping
    }

    [Fact]
    public void BooleanLiteral_IsValidSqlPlusPlus_UsesTrueFalse()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(bool));

        // Act
        var trueLiteral = mapping!.GenerateSqlLiteral(true);
        var falseLiteral = mapping!.GenerateSqlLiteral(false);

        // Assert - SQL++ uses TRUE/FALSE keywords, not 1/0
        // Valid SQL++: SELECT * FROM bucket WHERE active = TRUE
        // Invalid for Couchbase: WHERE active = 1 (works but not idiomatic)
        Assert.Equal("TRUE", trueLiteral);
        Assert.Equal("FALSE", falseLiteral);
    }

    [Fact]
    public void AllLiteralFormats_AreConsistentWithSqlPlusPlusGrammar()
    {
        // Comprehensive test verifying all literal types produce valid SQL++ syntax
        var stringMapping = _typeMappingSource.FindMapping(typeof(string));
        var intMapping = _typeMappingSource.FindMapping(typeof(int));
        var boolMapping = _typeMappingSource.FindMapping(typeof(bool));
        var jsonObjMapping = _typeMappingSource.FindMapping(typeof(JsonObject));
        var jsonArrMapping = _typeMappingSource.FindMapping(typeof(JsonArray));
        var byteArrMapping = _typeMappingSource.FindMapping(typeof(byte[]));

        // Build a WHERE clause with all types
        var stringLit = stringMapping!.GenerateSqlLiteral("test");
        var intLit = intMapping!.GenerateSqlLiteral(42);
        var boolLit = boolMapping!.GenerateSqlLiteral(true);
        var jsonObjLit = jsonObjMapping!.GenerateSqlLiteral(new JsonObject { ["x"] = 1 });
        var jsonArrLit = jsonArrMapping!.GenerateSqlLiteral(new JsonArray { 1, 2 });
        var byteArrLit = byteArrMapping!.GenerateSqlLiteral(new byte[] { 1, 2, 3 });

        // Assert each follows SQL++ grammar
        Assert.Equal("'test'", stringLit);       // Single-quoted string
        Assert.Equal("42", intLit);               // Unquoted number
        Assert.Equal("TRUE", boolLit);            // TRUE keyword
        Assert.Equal("{\"x\":1}", jsonObjLit);    // Raw JSON object
        Assert.Equal("[1,2]", jsonArrLit);        // Raw JSON array
        Assert.Equal("'AQID'", byteArrLit);       // Base64 encoded in single quotes
    }

    [Fact]
    public void ByteArrayMapping_ReturnsCouchbaseByteArrayTypeMapping()
    {
        // Arrange & Act
        var mapping = _typeMappingSource.FindMapping(typeof(byte[]));

        // Assert
        Assert.IsType<CouchbaseByteArrayTypeMapping>(mapping);
    }

    [Fact]
    public void ByteArrayLiteral_IsValidSqlPlusPlus_UsesBase64NotHex()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(byte[]));
        var bytes = new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F }; // "Hello"

        // Act
        var literal = mapping!.GenerateSqlLiteral(bytes);

        // Assert - Should be Base64 in single quotes, NOT hex format
        // Valid SQL++: 'SGVsbG8=' (Base64)
        // Invalid: 0x48656C6C6F (hex - not valid SQL++ string)
        Assert.Equal("'SGVsbG8='", literal);
        Assert.DoesNotContain("0x", literal);
        Assert.StartsWith("'", literal);
        Assert.EndsWith("'", literal);
    }

    [Fact]
    public void ByteArrayLiteral_RoundTripsCorrectly()
    {
        // Arrange
        var mapping = _typeMappingSource.FindMapping(typeof(byte[]));
        var originalBytes = new byte[] { 0x00, 0xFF, 0x7F, 0x80 };

        // Act
        var literal = mapping!.GenerateSqlLiteral(originalBytes);

        // Assert - Verify the Base64 can be decoded back
        var base64 = literal.Trim('\'');
        var decodedBytes = Convert.FromBase64String(base64);
        Assert.Equal(originalBytes, decodedBytes);
    }

    #endregion

    #region FindMapping(IProperty) -- Per-Property DateTimeFormat Override

    private class DateTimeFormatOverrideEntity
    {
        public int Id { get; set; }
        public DateTime Ship { get; set; }
    }

    [Fact]
    public void FindMappingByProperty_WithDateTimeFormatAnnotation_UsesPropertyFormat_NotContextDefault()
    {
        var modelBuilder = new ModelBuilder();
        modelBuilder.Entity<DateTimeFormatOverrideEntity>()
            .Property(e => e.Ship)
            .HasAnnotation(CouchbaseTypeMappingSource.DateTimeFormatAnnotation, "yyyy-MM-dd");
        var model = modelBuilder.FinalizeModel();
        var property = model.FindEntityType(typeof(DateTimeFormatOverrideEntity))!.FindProperty(nameof(DateTimeFormatOverrideEntity.Ship))!;

        var mapping = _typeMappingSource.FindMapping(property);

        var dateTimeMapping = Assert.IsType<CouchbaseDateTimeTypeMapping>(mapping);
        Assert.Equal("2006-01-02", dateTimeMapping.GoDateTimeFormat);

        var literal = dateTimeMapping.GenerateSqlLiteral(new DateTime(2026, 3, 14));
        Assert.Equal("'2026-03-14'", literal);
    }

    // The no-annotation fallback path (falling through to base.FindMapping(property), then the
    // CLR-type-keyed dictionary) isn't unit-tested here in isolation -- it requires satisfying
    // EF Core's own internal FindMapping(IProperty) dependency chain, which this file's minimal
    // mocked TypeMappingSourceDependencies/RelationalTypeMappingSourceDependencies don't fully
    // support. That fallback is already proven correct end-to-end, against a real DI-built
    // CouchbaseTypeMappingSource, by CouchbaseDateTimePerPropertyFormatSqlGenerationTests's
    // `Published` property (no override) asserting on the context-default Go layout.

    #endregion
}
