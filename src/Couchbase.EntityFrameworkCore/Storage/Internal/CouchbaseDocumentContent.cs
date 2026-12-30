using Couchbase.Core.IO.Transcoders;

namespace Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// How the provider writes an entity's document: it serializes the document itself, with the same
/// System.Text.Json serializer it reads with, and sends the bytes unchanged.
/// </summary>
/// <remarks>
/// The document is built from the model (field names, value converters, complex and owned values as
/// nested JSON), so the cluster's serializer must not change it. A serializer such as the SDK's
/// <c>DefaultSerializer</c> (Newtonsoft.Json) would camelCase every field name and cannot write the
/// nested JSON values at all. <see cref="RawJsonTranscoder"/> passes the bytes through with the JSON
/// flag (SDK RFC 55), on every KV and transactional write, whatever serializer the cluster has.
/// </remarks>
internal static class CouchbaseDocumentContent
{
    public static readonly ITypeTranscoder Transcoder = new RawJsonTranscoder();

    /// <summary>The document as UTF-8 JSON.</summary>
    public static byte[] Encode(object document)
    {
        using var stream = new MemoryStream();
        CouchbaseResultRowSerializer.Instance.Serialize(stream, document);
        return stream.ToArray();
    }
}


