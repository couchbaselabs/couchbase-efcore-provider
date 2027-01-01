# Configuring the EF Core Couchbase DB Provider

The EF Core Couchbase DB provider ties directly into [.NET Core Dependency Injection (DI)](https://learn.microsoft.com/en-us/dotnet/core/extensions/dependency-injection) via the [Couchbase Dependency Injection Library](https://docs.couchbase.com/dotnet-sdk/current/howtos/managing-connections.html#connection-di).

## Configuring using IServiceCollection
For most applications dependencies are injected into the .NET Service Container during application startup, often in the class file that contains the `Main()` method:

```
builder.Services.AddDbContext<SchoolContext>(options=> options
    .UseCouchbase(new ClusterOptions()
    .WithCredentials("Administrator", "password")
    .WithConnectionString("couchbase://localhost"),
        couchbaseDbContextOptions =>
        {
            couchbaseDbContextOptions.Bucket = "universities";
            couchbaseDbContextOptions.Scope = "contoso";
        }));
```

In this example from the [Contoso University Sample application](https://github.com/couchbaselabs/couchbase-efcore-provider/tree/main/samples/ContosoUniversity), the EF Core Couchbase DB Provider is configured in the [Program.cs](https://github.com/couchbaselabs/couchbase-efcore-provider/blob/main/samples/ContosoUniversity/Program.cs) file. This accomplishes two things: 1) inject the dependency on the Couchbase SDK and 2) inject the dependency on the EF Core Couchbase Provider into the application for the `SchoolContext`, which is a `DbContext`.

## Configuring using DbContext.OnConfiguring
The EF Core Couchbase DB Provider can also be configured on a per DbContext level. To do this, override the DbContext.OnConfiguring method and add inject the Couchbase SDK and Provider:

```
protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        using var loggingFactory = LoggerFactory.Create(builder => builder.AddConsole());
        options.UseCouchbase(new ClusterOptions()
                .WithCredentials("Administrator", "password")
                .WithConnectionString("couchbase://localhost")
                .WithLogging(loggingFactory),
            couchbaseDbContextOptions =>
            {
                couchbaseDbContextOptions.Bucket = "Blogging";
                couchbaseDbContextOptions.Scope = "MyBlog";
            });
    }
```

You can see an example of this in the [CouchbaseGettingStarted](https://github.com/couchbaselabs/couchbase-efcore-provider/tree/main/samples/CouchbaseGettingStarted) example on [Model.cs](https://github.com/couchbaselabs/couchbase-efcore-provider/blob/main/samples/CouchbaseGettingStarted/Model.cs#L13) class.

## Couchbase SDK options
Configuring the SDK is largely the same for EF Core Couchbase DB Provider. The SDK's configuration is handled by the ClusterOptions.cs class. More details of the ClusterOptions class can be found in the [main SDK documentation](https://docs.couchbase.com/dotnet-sdk/current/ref/client-settings.html).

## EF Core Couchbase DB Provider options
The [CouchbaseDbContextOptionsBuilder](https://github.com/couchbaselabs/couchbase-efcore-provider/blob/main/src/Couchbase.EntityFrameworkCore/Infrastructure/CouchbaseDbContextOptionsBuilder.cs) handles configuration options specific to the provider, set in the `couchbaseDbContextOptions` callback passed to `UseCouchbase`/`AddCouchbase<TContext>`:

| Option | Default | Description |
|---|---|---|
| `Bucket` | *(required)* | The bucket this context targets by default. Individual entities can target a different bucket — see [One context spanning multiple buckets](#one-context-spanning-multiple-buckets). |
| `Scope` | *(required)* | The scope this context targets by default. |
| `ScanConsistency` | `NotBounded` | N1QL scan consistency for LINQ/`FromSql`/ADO.NET queries. Set `RequestPlus` for read-after-write consistency at the cost of higher query latency, or override it for a single query with `WithScanConsistency` (see [Per-query scan consistency](concurrency.md#per-query-scan-consistency-withscanconsistency)). See [Limitations](limitations.md) for the full explanation. |
| `AutoCreateScopes` | `false` | Whether `EnsureCreatedAsync` automatically creates non-default scopes referenced by entity mappings. When `false`, collections mapped to a non-default scope are skipped (with a warning) instead of created. |
| `AutoCreateIndexes` | `false` | Whether `EnsureCreatedAsync` automatically creates a primary index, and a secondary index for every `HasIndex()` declared on the model, on every collection it creates or already owns — waiting for each index to come online before returning. See [Secondary indexes (HasIndex())](#secondary-indexes-hasindex) below. |
| `FieldNamingPolicy` | `null` | The naming policy for every field name in a document: the entity's own fields, its complex and owned values, and the fields inside them. `null` uses the EF Core property names; set `JsonNamingPolicy.CamelCase` for camelCase documents. Use one policy instance for all contexts. See [Controlling Querying Casing](#controlling-querying-casing). |
| `DateTimeFormat` | `"yyyy-MM-ddTHH:mm:ss.FFFK"` | The .NET custom `DateTime` format string this provider assumes when generating or comparing against `DateTime` string values in SQL++ — used by the LINQ `DateTime` function translators (`.Date`, `.Now`, `.UtcNow`, `.Today`) and for inline `DateTime` literals. See [DateTime string format](#datetime-string-format) below. |
| `DocumentKeyFormat` | `V2` | How an entity's primary key becomes its Couchbase document key. Use `Legacy` to keep the keys of documents saved by 1.x — see [Document keys](#document-keys). Set with `UseDocumentKeyFormat(...)`. |
| `DocumentKeyDelimiter` | `_` | The character between the parts of a composite document key (`V2` only). Cannot be `\`, a control character or a surrogate character. |
| `ServiceKey` | `null` | Selects which application-registered, keyed Couchbase cluster this context uses — see [Multiple clusters](#multiple-clusters). |

### Document keys

Every entity is stored as one document, and its document key is built from the entity's primary key.
Reads never use it (queries match the key *columns*), but inserts, replaces, upserts and deletes
address a document by it, as do other applications that read your documents by key.

The default is `V2`. 1.x used the `Legacy` format, which has problems for composite keys:

- the parts follow the **reverse of the CLR declaration order** of the key properties, not the order in
  `HasKey(...)`, so moving a property in the class changes every document's key;
- the `_` delimiter is not escaped, so `("x_y", "z")` and `("y", "z_x")` both give `z_x_y` and silently
  overwrite each other;
- values are formatted with the **current culture**, so `1234.5` is `1234,5` under `de-DE`, and the same
  `DateTime` key gives different documents under different cultures.

`V2` fixes all three. To keep the keys of documents saved by 1.x, choose `Legacy`. With `Legacy`, every
key part must be a public property of the entity class:

```csharp
optionsBuilder.UseCouchbase(clusterOptions, o =>
{
    o.Bucket = "MyBucket";
    o.Scope = "MyScope";
    o.UseDocumentKeyFormat(CouchbaseDocumentKeyFormat.Legacy);
    // V2 (the default) with a different delimiter:
    // o.UseDocumentKeyFormat(CouchbaseDocumentKeyFormat.V2, '|');
});
```

| | `Legacy` | `V2` |
|---|---|---|
| Part order | reverse CLR declaration order | the order in `HasKey(...)` |
| Culture | current culture | invariant |
| Delimiter in a part | not escaped (collisions) | in a composite key, escaped with `\`, as is `\` itself; a single-part key is not escaped |
| `byte[]` part | Base64 (`~` for an empty array) | Base64 (`~` for an empty array); a custom value converter's output is used as is |
| `DateTime` / `DateTimeOffset` / `DateOnly` / `TimeOnly` part | current-culture text (`TimeOnly` loses its seconds) | round-trip (`O`) format; a `Local` `DateTime` is converted to UTC first so the key does not depend on the machine's time zone |
| `decimal` part | current-culture text, trailing zeros kept | canonical (`1234.50` and `1234.5` are the same key); a value with more than about 17 significant digits throws, because Couchbase returns it rounded and its key would change on reload |
| Enum part | its name | its underlying number |
| `null` part | an empty part | throws `InvalidOperationException` |
| A document key that is empty overall | throws `InvalidOperationException` | throws `InvalidOperationException` |
| Value-converted key (e.g. `HasUnixMillisDateTime()`) | the model value | the **stored** value, so the key is the same after the entity is reloaded; a value the converter does not round-trip exactly (for example a `decimal` stored through `HasConversion<double>()`) throws |
| Key parts that are not public properties (shadow properties, mapped fields, non-public properties) | the save throws `InvalidOperationException`; only a many-to-many join entity is allowed, and its parts follow the order in `HasKey(...)` | the key is built from their values, which are stored in the document like any other property |

For example, with `HasKey(e => new { e.Tenant, e.User })`, tenant `7` and user `1` is `7_1`, and tenant
`x_y` with user `z` is `x\_y_z`.

> [!NOTE]
> `V2` guards the key values it knows can change on reload (high-precision `decimal`, `ulong` above
> `long.MaxValue`, lossy value converters). It does not check the document id length: Couchbase rejects ids
> longer than 250 bytes, so a composite key whose parts add up to more than that fails on save with the
> server's error rather than being truncated. Keep key parts short.

> [!WARNING]
> **Upgrading from 1.x.** For a single key of type `int`, `long`, `Guid` or `string`, `V2` and `Legacy`
> give the same document key, so these collections need no change. The keys differ for a composite key,
> and for a single key that is an enum, a date or time, a `decimal`, a floating-point number, or a
> value-converted value. There is **no automatic migration**: if a collection has such documents, choose
> `Legacy`, or rewrite the documents under their new keys first. Otherwise a delete does not find the old
> document, and an update writes a second document under the new key while the old one stays.

### DateTime string format

N1QL has no native date type — a `DateTime` is stored as a plain JSON string, so nothing stops
different data from using a different string convention (a different precision, a date-only value,
or data written by another system entirely). The `DateTimeFormat` option tells the provider which
convention your data actually uses, so `.Date`/`.Now`/`.UtcNow`/`.Today` comparisons and generated
`DateTime` literals stay correct instead of assuming one hardcoded format.

`DateTimeFormat` is a .NET custom `DateTime` format string. The default,
`"yyyy-MM-ddTHH:mm:ss.FFFK"`, matches this provider's own default `DateTime` serialization
(millisecond precision, `Z` for UTC or a real offset otherwise — e.g. `2026-03-14T09:26:53.123Z`).
Only the following tokens are supported (the ISO-8601-relevant subset — internally converted to
the equivalent [Go reference-time](https://pkg.go.dev/time#pkg-constants) layout N1QL's date
functions expect):

| Token | Meaning |
|---|---|
| `yyyy` | 4-digit year |
| `MM` | 2-digit month |
| `dd` | 2-digit day |
| `HH` | 2-digit hour (24-hour) |
| `mm` | 2-digit minute |
| `ss` | 2-digit second |
| `f` (repeated 1–7 times) | Fixed-width fractional seconds |
| `F` (repeated 1–7 times) | Trimmed fractional seconds (dropped, along with the decimal point, when the value is exactly zero) |
| `K` | `Z` for UTC, or a real `+hh:mm`/`-hh:mm` offset |
| `T` | Literal `T` — not a reserved .NET specifier, so it needs no quoting (unlike other letters) |
| non-letter characters (`-`, `:`, `.`, space, etc.) | Passed through as literal separators |
| `'...'` / `"..."` | A quoted literal string, copied through verbatim (needed to use a letter — other than `T` — as a literal, e.g. `'Z'`) |
| `\x` | Escapes the next character `x` as a literal, usable inside or outside a quoted section |

Any other bare letter (`tt`, `ddd`, `zzz`, 12-hour `hh`, an un-quoted `Z`, etc.) throws an
`ArgumentException` at configuration time (when `DateTimeFormat` is set) naming the unsupported
token, rather than failing later with a confusing SQL++ error. Configure it alongside your other
provider options:

```csharp
couchbaseDbContextOptions.DateTimeFormat = "yyyy-MM-dd"; // date-only convention
```

This is unrelated to `FieldNamingPolicy` — `DateTimeFormat` controls how `DateTime` *values* are
compared/generated in SQL++, while `FieldNamingPolicy` controls JSON *field name* casing.

#### Per-property override

`DateTimeFormat` applies to every `DateTime` property in the context by default, but a single
property can use a different convention — via the `[DateTimeFormat]` attribute or the
`HasDateTimeFormat` fluent API — without affecting any other property:

```csharp
public class Order
{
    public int Id { get; set; }
    public DateTime Placed { get; set; }             // uses the context-wide DateTimeFormat

    [DateTimeFormat("yyyy-MM-dd")]
    public DateTime ShipDate { get; set; }            // date-only, independent of Placed
}
```

```csharp
// Equivalent fluent form, e.g. if you'd rather not put attributes on the entity:
modelBuilder.Entity<Order>()
    .Property(o => o.ShipDate)
    .HasDateTimeFormat("yyyy-MM-dd");
```

The override only applies to the `.Date` member translator and inline `DateTime` literals for
that specific property — the static `DateTime.Now`/`.UtcNow`/`.Today` translators have no
associated property to read an override from, so they always use the context-wide default even
in a query that also touches an overridden property.

### Unix-millis DateTime storage

Some Couchbase data stores dates as Unix epoch milliseconds (a JSON `NUMBER`) rather than a
string. Mark a property with `[UnixMillisDateTime]` (or the `HasUnixMillisDateTime` fluent API) to
store and query it that way instead of this provider's default ISO-8601 string:

```csharp
public class Event
{
    public int Id { get; set; }

    [UnixMillisDateTime]
    public DateTime OccurredAt { get; set; }
}
```

```csharp
// Equivalent fluent form:
modelBuilder.Entity<Event>()
    .Property(e => e.OccurredAt)
    .HasUnixMillisDateTime();
```

Under the hood this attaches a `ValueConverter<DateTime, long>` — EF Core's own standard
value-conversion mechanism — so normal read/write paths need no special handling. Query-side member
access (`.Year`, `.Date`, `Add*`) translates to N1QL's `_MILLIS` date-function family
(`DATE_PART_MILLIS`/`DATE_TRUNC_MILLIS`/`DATE_ADD_MILLIS`) instead of the `_STR` family used for the
default string representation — see [Supported functions](Queries.md#supported-functions).

**Comparing against `DateTime.UtcNow`/`.Now`/`.Today` directly is not supported.** These static
members have no associated property, so they always translate to the `_STR`-family functions
regardless of what they're compared against — each side of a comparison is translated
independently, with the static member's N1QL function chosen before any binary-expression-level
context exists to know it's being compared against a millis column. Comparing a
`[UnixMillisDateTime]` property directly against one of them throws `NotSupportedException` at
query-translation time rather than silently comparing a `NUMBER` against a `_STR` function's
string result. Capture the value into a local variable before the query instead:

```csharp
var now = DateTime.UtcNow;
var recent = await context.Events.Where(e => e.OccurredAt > now).ToListAsync();
```

A captured local becomes a query parameter, which correctly infers the millis conversion from the
property it's compared against — unlike the static members, which never see that context.

### Secondary indexes (HasIndex())

When `AutoCreateIndexes` is `true`, `EnsureCreatedAsync` also creates a N1QL secondary (GSI) index
for every `HasIndex()` declared on the model, in addition to the primary index:

```csharp
modelBuilder.Entity<Post>(b =>
{
    b.ToCouchbaseCollection("bucket", "scope", "post");
    b.HasIndex(p => p.Score).HasDatabaseName("ix_post_score");
    b.HasIndex(p => new { p.Category, p.Score }).HasDatabaseName("ix_post_category_score");
    b.HasIndex(p => p.Score).HasDatabaseName("ix_post_active_score").HasFilter("`Status` = 'active'");
});
```

This generates `CREATE INDEX <name> IF NOT EXISTS ON \`bucket\`.\`scope\`.\`collection\`(field[,
field...]) [WHERE <filter>]` for each index and waits for it to report online, the same way primary
index creation does. A few things to know:

* **An explicit index name is required.** Unlike `CREATE PRIMARY INDEX` (which is anonymous), N1QL
  requires every secondary index to have a name — always call `.HasDatabaseName(...)`.
* **`HasFilter(...)` takes a raw N1QL predicate string**, spliced verbatim into the generated
  `WHERE` clause (the same convention SqlServer/Sqlite treat it under) — it is not translated from
  a LINQ expression.
* **`.IsUnique()` is a no-op, logged as a warning.** N1QL secondary indexes have no concept of a
  unique constraint the way a relational index does — the index is still created (as a plain,
  non-unique index), just without the enforcement. Enforce uniqueness in application code if you
  need it.
* **Only indexes on the entity's own direct (non-owned) properties are auto-created.** An index
  referencing a property declared on an owned type (`OwnsOne`/`OwnsMany`) isn't resolvable to a
  single JSON field path on the root document in this pass — it is skipped with a warning; create
  it manually instead.
* Index field names are the model's field names (`GetColumnName()`), including any renaming by
  `FieldNamingPolicy`.

## Multiple buckets and clusters

By default a `DbContext` targets a single configured bucket (and scope), and every entity is
stored there. You can either use **one `DbContext` per bucket**, or map **individual entities to
different buckets on the same cluster** within a single context (see
[One context spanning multiple buckets](#one-context-spanning-multiple-buckets) below).

For the context-per-bucket approach, each context is registered independently and targets its own
bucket:

```csharp
builder.Services.AddCouchbase<OrdersContext>(clusterOptions,
    o => { o.Bucket = "orders"; o.Scope = "sales"; });

builder.Services.AddCouchbase<UsersContext>(clusterOptions,
    o => { o.Bucket = "users";  o.Scope = "identity"; });
```

### Sharing a single cluster (recommended)

Couchbase recommends a **single `Cluster` object per application**, cached and reused — one
cluster can open many buckets. To have your contexts share one cluster, register the Couchbase
SDK in your application's DI container (via the
[Couchbase DI library](https://docs.couchbase.com/dotnet-sdk/current/howtos/managing-connections.html#connection-di)),
and the provider will reuse it for every context bound to it:

```csharp
// One shared cluster for the whole application.
builder.Services.AddCouchbase(o =>
{
    o.ConnectionString = "couchbase://localhost";
    o.WithCredentials("Administrator", "password");
});

// Both contexts reuse the shared cluster, each targeting its own bucket.
builder.Services.AddCouchbase<OrdersContext>(clusterOptions, o => { o.Bucket = "orders"; o.Scope = "sales"; });
builder.Services.AddCouchbase<UsersContext>(clusterOptions,  o => { o.Bucket = "users";  o.Scope = "identity"; });
```

If no cluster is registered in application DI, each context creates and owns its own cluster
(the original behavior). Cluster sharing only applies when contexts are registered through
`AddCouchbase<TContext>` — the application must register the cluster in DI for it to be shared.

The provider reads and writes its documents itself, so the shared cluster's serializer does not
affect them. If your own code also uses the SDK on the same documents, see
[Sharing documents with your own SDK code](#sharing-documents-with-your-own-sdk-code): the SDK's
default serializer camelCases field names.

### Multiple clusters

When an application must talk to **more than one physical Couchbase Server cluster**, register a
**keyed** cluster per server and point each context at the right one with `ServiceKey`:

```csharp
builder.Services.AddKeyedCouchbase("east", o =>
{
    o.ConnectionString = "couchbase://east.example.com";
    o.WithCredentials("Administrator", "password");
});
builder.Services.AddKeyedCouchbase("west", o =>
{
    o.ConnectionString = "couchbase://west.example.com";
    o.WithCredentials("Administrator", "password");
});

builder.Services.AddCouchbase<EastContext>(eastClusterOptions,
    o => { o.ServiceKey = "east"; o.Bucket = "orders"; o.Scope = "sales"; });
builder.Services.AddCouchbase<WestContext>(westClusterOptions,
    o => { o.ServiceKey = "west"; o.Bucket = "orders"; o.Scope = "sales"; });
```

`ServiceKey` selects which keyed cluster a context binds to. If a `ServiceKey` is set but no
matching keyed cluster was registered, configuration fails with a clear error.

### One context spanning multiple buckets

A single `DbContext` can map different entities to different buckets, as long as those buckets
live on the **same cluster** (same connection string). Give an entity an explicit keyspace with
the three-argument `ToCouchbaseCollection(bucket, scope, collection)`:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    // Order is stored in the "orders" bucket, Customer in the "users" bucket.
    modelBuilder.Entity<Order>().ToCouchbaseCollection("orders", "sales", "order");
    modelBuilder.Entity<Customer>().ToCouchbaseCollection("users", "identity", "customer");

    // Entities without an explicit bucket fall back to the context's configured Bucket/Scope.
    modelBuilder.ConfigureToCouchbase(this);
}
```

Or with the attribute form:

```csharp
[CouchbaseKeyspace("users", "identity", "customer")] // bucket, scope, collection
public class Customer { /* ... */ }
```

Reads, `Find`, queries, and `SaveChanges` all resolve each entity's own bucket automatically, and
`EnsureCreated` creates the scopes/collections in each bucket (you must still create a query index
on each collection yourself — see [Limitations](limitations.md#schema-management-and-migrations)).
N1QL queries and multi-document transactions work across these buckets because they share one
cluster — see [Transactions](transactions.md) for the full cross-bucket commit/rollback guarantee
and example.

> [!NOTE]
> Buckets mapped within one context must be on the **same** physical cluster. To reach buckets on
> **different** clusters, use a separate context per cluster with `ServiceKey` (above) — a single
> query or transaction cannot span clusters. See [Limitations](limitations.md).

## Controlling Querying Casing
SQL++ is based on JSON, so it is case sensitive, both in queries and in their results: your
keyspaces (bucket, scope and collection names), the field names in the generated SQL++ and the
fields in your documents must use the same casing. If they don't, queries still return results,
but with the .NET default value for every property whose field wasn't found.

By default a document's field names are the EF Core property names (`FirstName`). For camelCase
documents (`firstName`), the usual JSON convention, set `FieldNamingPolicy`:

```csharp
optionsBuilder.UseCouchbase(_clusterOptions, couchbaseDbContextOptions =>
{
    couchbaseDbContextOptions.Bucket = "travel-sample";
    couchbaseDbContextOptions.Scope = "inventory";
    couchbaseDbContextOptions.FieldNamingPolicy = JsonNamingPolicy.CamelCase;
});
```

The policy applies to every field in the document: the entity's own fields, the fields that hold
its complex and owned values, and the fields inside those at any depth. Any `JsonNamingPolicy` can
be used, such as `JsonNamingPolicy.SnakeCaseLower`. A name set in the model is kept as written:
`HasColumnName`, `[Column]`, `[JsonPropertyName]` or Newtonsoft.Json's `[JsonProperty("name")]` on a
property, `ToJson("name")` for a complex or owned value, and `HasJsonPropertyName` for a property
inside one.

**Use one policy instance for all your contexts.** EF Core reuses its internal services and the
model only for contexts with the same options, and the provider compares the policy by instance, not
by what it does. A new policy object for each context (`new MyPolicy()` in the options lambda of
`AddCouchbase`, which runs for every context) makes every context a new configuration: EF Core
rebuilds its services and the model each time, and after 20 it throws
`ManyServiceProvidersCreatedWarning`. The built-in policies (`JsonNamingPolicy.CamelCase` and the
others) are single instances already. For your own policy, keep one in a static field:

```csharp
public sealed class LowerCaseNamingPolicy : JsonNamingPolicy
{
    public static LowerCaseNamingPolicy Instance { get; } = new();

    public override string ConvertName(string name) => name.ToLowerInvariant();
}

// ...
couchbaseDbContextOptions.FieldNamingPolicy = LowerCaseNamingPolicy.Instance;
```

Use `FieldNamingPolicy` rather than the
[EFCore.NamingConventions](https://github.com/efcore/EFCore.NamingConventions) package
(`UseSnakeCaseNamingConvention()` and the like). That package renames relational columns only: in a
document it renames the fields at the root but leaves the fields inside complex and owned values
under their property names, as it does for a `ToJson` column on a relational database. Since those
documents' nested fields would not be found, a model where a naming convention renamed the root
fields but not the nested ones fails with `CouchbaseEventId.NestedFieldNamesNotRenamedWarning`, and
the message names the `FieldNamingPolicy` to use (`JsonNamingPolicy.SnakeCaseLower` for
`UseSnakeCaseNamingConvention()`, for example). A model without complex or owned values is not
affected. If the documents really do keep the property names in nested values, log or ignore the
event:

```csharp
optionsBuilder.ConfigureWarnings(w => w.Log(CouchbaseEventId.NestedFieldNamesNotRenamedWarning));
```

When a document mixes casings, give the odd fields their names in the model, for example
`HasJsonPropertyName("Overall")` on a property of an owned type whose fields are otherwise camelCase.

If your own SDK code reads or writes the same documents, the field names must match the ones your
serializer uses — see [Sharing documents with your own SDK code](#sharing-documents-with-your-own-sdk-code).

## Serializers

The provider reads and writes entity documents **itself**, with its own System.Text.Json
serializer, whatever serializer the cluster is configured with. The model alone decides a
document's shape: field names (property names, `FieldNamingPolicy` and names set in the model),
value formats (EF Core's type mappings and your value converters), and complex and owned values as
nested JSON. This holds whether the provider creates the cluster or the application shares its own.

The cluster's serializer applies to everything else that uses the SDK:

- your own code's KV operations and queries, on a cluster your application shares;
- `FromSql`/`FromSqlRaw` queries into a type that is not an entity type, which are deserialized
  directly into that type. A `FromSql` query over an entity type is read through the model like any
  other query.

When the provider creates the cluster and you configure no serializer (or the SDK's
`DefaultSerializer`), it configures System.Text.Json; a serializer you supply with
`ClusterOptions.WithSerializer(...)` is kept. A shared cluster is used exactly as your application
registered it.

To shape how a value is stored, configure the model: a value converter (`HasConversion`) for the
value, and a field name as described in [Controlling Querying Casing](#controlling-querying-casing).
A serializer's `[JsonConverter]` attribute on a property is not applied, and model validation logs
`CouchbaseEventId.JsonConverterAttributeIgnoredWarning` for it.

### Sharing documents with your own SDK code

If your application also reads or writes these documents with the SDK directly (for example
`collection.GetAsync(id)` followed by `ContentAs<Customer>()`), both sides must agree on the
document's format:

- **Field names.** The SDK's `DefaultSerializer` (Newtonsoft.Json), which a cluster uses when no
  other serializer is configured, writes camelCase field names (`firstName`). Set
  `FieldNamingPolicy = JsonNamingPolicy.CamelCase` so the provider uses the same names. With another
  serializer, use the naming policy that matches it, or name fields explicitly with
  `[JsonPropertyName]`/`[JsonProperty("name")]`, which both your serializer and the provider read.
- **Values.** Dates and times are ISO 8601 strings by default on both sides. If your serializer is
  configured differently (a custom date format, enums as strings, custom converters), configure a
  matching value converter on the property, or the two sides will not read each other's values.
