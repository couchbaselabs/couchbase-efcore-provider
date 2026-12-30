using System.Text;
using Couchbase.Core.IO.Serializers;
using Couchbase.EntityFrameworkCode.IntegrationTests.Fixtures;
using Couchbase.EntityFrameworkCore;
using Couchbase.EntityFrameworkCore.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Newtonsoft.Json;

namespace Couchbase.EntityFrameworkCode.IntegrationTests.Tests;

/// <summary>
/// A user may configure their own <see cref="ITypeSerializer"/>, for example one built on
/// Newtonsoft.Json that camelCases field names like the SDK's DefaultSerializer. The provider reads
/// and writes entity documents itself, from the model, so the serializer changes nothing about them:
/// field names stay the model's, and complex and owned values are written as nested JSON.
/// </summary>
[Collection(CouchbaseTestingCollection.Name)]
public class CustomSerializerTests(BloggingFixture fixture)
{
    [Fact]
    public async Task NewtonsoftBasedCustomSerializer_DoesNotChangeEntityDocuments()
    {
        var collectionName = "ser" + Guid.NewGuid().ToString("N");
        var serializer = new NewtonsoftTypeSerializer();

        var optionsBuilder = new DbContextOptionsBuilder<SerializerDbContext>();
        optionsBuilder.UseCouchbase(
            new global::Couchbase.ClusterOptions()
                .WithConnectionString(fixture.Host)
                .WithPasswordAuthentication(fixture.Username, fixture.Password)
                .WithSerializer(serializer),
            o =>
            {
                o.Bucket = fixture.BucketName;
                o.Scope = fixture.ScopeName;
                o.ScanConsistency = global::Couchbase.Query.QueryScanConsistency.RequestPlus;
                o.AutoCreateIndexes = true;

                // EF caches an internal service provider (and with it the provider's Couchbase
                // cluster) per set of options, and that cache key does not include the cluster's
                // serializer. Without this, a context here could reuse a provider built by another
                // test with the same connection/bucket/scope (and therefore a System.Text.Json
                // cluster), and the serializer assertion below would depend on test order. The
                // ServiceKey is part of the cache key and is ignored when no application container
                // is involved, so a unique one gives this test its own provider and cluster.
                o.ServiceKey = "custom-serializer-" + collectionName;
            });
        optionsBuilder.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

        try
        {
            await using (var writer = new SerializerDbContext(optionsBuilder.Options, collectionName))
            {
                await writer.Database.EnsureCreatedAsync();
                writer.Add(new SerializerEntity
                {
                    Id = 1, Name = "custom", Count = 42, Created = new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc),
                    Address = new SerializerAddress { City = "London" }
                });
                await writer.SaveChangesAsync();
            }

            // The provider wrote the document itself; the camelCasing serializer was not involved.
            Assert.Equal(0, serializer.SerializeCalls);

            await using var reader = new SerializerDbContext(optionsBuilder.Options, collectionName);
            var loaded = await PollingHelper.PollForResultAsync(
                () => reader.Set<SerializerEntity>().AsNoTracking().FirstOrDefaultAsync(e => e.Id == 1),
                result => result != null,
                TimeSpan.FromSeconds(10));

            Assert.NotNull(loaded);
            Assert.Equal("custom", loaded!.Name);
            Assert.Equal(42, loaded.Count);
            // Compare the instant: the exact value and Kind a DateTime comes back with is covered by
            // DateTimeKindRoundTripTests, not by this test about the serializer.
            Assert.Equal(new DateTime(2025, 1, 15, 10, 30, 0, DateTimeKind.Utc), loaded.Created.ToUniversalTime());
            Assert.Equal("London", loaded.Address?.City);

            // A FromSql query over the entity type is read through the model too, not deserialized by
            // the custom serializer.
            var keyspace = $"`{fixture.BucketName}`.`{fixture.ScopeName}`.`{collectionName}`";
            var fromSql = await reader.Set<SerializerEntity>()
                .FromSqlRaw($"SELECT s.* FROM {keyspace} AS s")
                .AsNoTracking()
                .ToListAsync();
            var single = Assert.Single(fromSql);
            Assert.Equal("custom", single.Name);
            Assert.Equal("London", single.Address?.City);
        }
        finally
        {
            await DropCollectionAsync(collectionName);
        }
    }

    private async Task DropCollectionAsync(string collectionName)
    {
        try
        {
            var clusterOptions = new global::Couchbase.ClusterOptions()
                .WithConnectionString(fixture.Host)
                .WithCredentials(fixture.Username, fixture.Password);
            using var cluster = await global::Couchbase.Cluster.ConnectAsync(clusterOptions);
            var bucket = await cluster.BucketAsync(fixture.BucketName);
            await bucket.Collections.DropCollectionAsync(fixture.ScopeName, collectionName);
        }
        catch (global::Couchbase.Management.Collections.CollectionNotFoundException)
        {
        }
    }

    public class SerializerEntity
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Count { get; set; }
        public DateTime Created { get; set; }
        public SerializerAddress? Address { get; set; }
    }

    public class SerializerAddress
    {
        public string City { get; set; } = string.Empty;
    }

    public class SerializerDbContext(DbContextOptions<SerializerDbContext> options, string collectionName)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<SerializerEntity>(b =>
            {
                b.ToCouchbaseCollection(this, collectionName);
                b.OwnsOne(e => e.Address);
            });
    }

    /// <summary>
    /// A minimal Newtonsoft.Json based serializer, deliberately not a DefaultSerializer (which the
    /// provider replaces on a cluster it creates), that camelCases names as DefaultSerializer does.
    /// </summary>
    private sealed class NewtonsoftTypeSerializer : ITypeSerializer
    {
        private readonly JsonSerializer _serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            DateParseHandling = DateParseHandling.None,
            ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver()
        });

        public T? Deserialize<T>(ReadOnlyMemory<byte> buffer)
        {
            using var reader = new JsonTextReader(new StreamReader(new MemoryStream(buffer.ToArray()), Encoding.UTF8));
            return _serializer.Deserialize<T>(reader);
        }

        public T? Deserialize<T>(Stream stream)
        {
            using var reader = new JsonTextReader(new StreamReader(stream, Encoding.UTF8, leaveOpen: true, bufferSize: 1024, detectEncodingFromByteOrderMarks: false));
            return _serializer.Deserialize<T>(reader);
        }

        public ValueTask<T?> DeserializeAsync<T>(Stream stream, CancellationToken cancellationToken = default)
            => new(Deserialize<T>(stream));

        public int SerializeCalls { get; private set; }

        public void Serialize(Stream stream, object? obj)
        {
            SerializeCalls++;
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true);
            _serializer.Serialize(writer, obj);
        }

        public ValueTask SerializeAsync(Stream stream, object? obj, CancellationToken cancellationToken = default)
        {
            Serialize(stream, obj);
            return default;
        }

        public void Serialize<T>(Stream stream, T obj) => Serialize(stream, (object?)obj);

        public ValueTask SerializeAsync<T>(Stream stream, T obj, CancellationToken cancellationToken = default)
            => SerializeAsync(stream, (object?)obj, cancellationToken);
    }
}
