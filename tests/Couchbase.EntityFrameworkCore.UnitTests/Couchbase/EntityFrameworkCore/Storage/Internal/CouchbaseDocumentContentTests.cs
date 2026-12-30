using System.Text;
using System.Text.Json.Nodes;
using Couchbase.Core.IO.Operations;
using Couchbase.Core.IO.Transcoders;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Xunit;

namespace Couchbase.EntityFrameworkCore.UnitTests.Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// The provider writes each document as JSON it serialized itself, so the cluster's serializer (the
/// application's choice, such as the SDK's Newtonsoft-based DefaultSerializer) cannot rename its
/// fields or fail on its nested values.
/// </summary>
public class CouchbaseDocumentContentTests
{
    [Fact]
    public void Encode_KeepsTheModelsFieldNamesAndNestedValues()
    {
        var document = new Dictionary<string, object?>
        {
            ["Id"] = 1,
            ["FirstName"] = "Ada",
            ["Address"] = JsonNode.Parse("""{"Street":"1 Main St","Country":{"Code":"FR"}}"""),
            ["ContactMethods"] = JsonNode.Parse("""[{"Kind":"email"}]"""),
        };

        var json = Encoding.UTF8.GetString(CouchbaseDocumentContent.Encode(document));

        Assert.Equal(
            """{"Id":1,"FirstName":"Ada","Address":{"Street":"1 Main St","Country":{"Code":"FR"}},"ContactMethods":[{"Kind":"email"}]}""",
            json);
    }

    [Fact]
    public void Transcoder_SendsTheBytesUnchangedAsJson()
    {
        var bytes = CouchbaseDocumentContent.Encode(new Dictionary<string, object?> { ["Id"] = 1 });

        Assert.IsType<RawJsonTranscoder>(CouchbaseDocumentContent.Transcoder);
        Assert.Equal(DataFormat.Json, CouchbaseDocumentContent.Transcoder.GetFormat(bytes).DataFormat);
    }
}
