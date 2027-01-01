using Couchbase.Core.IO.Serializers;

namespace Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// The provider's own serializer: it reads query result rows with it and writes documents with it
/// (see <see cref="CouchbaseDocumentContent"/>).
/// </summary>
/// <remarks>
/// Result rows are read as <see cref="System.Text.Json.JsonElement"/>, which only System.Text.Json
/// can build. The cluster's serializer is the application's choice (the provider keeps a custom one
/// it is given), and a serializer such as one built on Newtonsoft.Json deserializes a
/// <c>JsonElement</c> into an empty value, so every column read back as null. Passing this
/// serializer on the provider's own queries makes reading independent of the cluster serializer.
/// It is not used for a <c>FromSql</c> query into a type that is not an entity type, whose results
/// are deserialized directly into that type with the configured serializer.
/// </remarks>
internal static class CouchbaseResultRowSerializer
{
    public static readonly ITypeSerializer Instance = SystemTextJsonSerializer.Create();
}
