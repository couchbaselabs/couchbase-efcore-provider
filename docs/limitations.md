# Limitations

The EF Core Couchbase DB provider maps EF Core onto Couchbase using SQL++ (N1QL)
and the Key/Value API. The large majority of EF Core concepts work as described in
[the EF Core documentation](https://learn.microsoft.com/en-us/ef/core/) and in the
other pages of this guide. This page lists the areas that are **not** supported, or
that behave differently from a relational provider, as of the `2.0.0-beta.3` release.

Several of these stem from Couchbase being a document database: features that are
specific to relational schemas (migrations, views, stored procedures, table schema)
have no Couchbase equivalent.

## Schema management and Migrations

* **EF Core Migrations are not supported.** The provider has no migration history
  store. Create your bucket/scope/collections from the model with
  `context.Database.EnsureCreatedAsync()` instead. Schema changes are managed outside
  of EF Core (or by re-running `EnsureCreatedAsync`).

* **Relational schema concepts do not apply:** table schema, view mapping, and stored
  procedures have no Couchbase counterpart. Attempting to map an entity DML operation
  to a stored procedure throws `NotSupportedException`.

* **`EnsureCreatedAsync` runs seeding configured with `UseAsyncSeeding`, but not in a
  transaction.** As in other EF Core providers, the delegate runs on every
  `EnsureCreatedAsync` call after the schema exists, with `created` set to `true` only when the
  bucket, or a scope or collection, was actually created by that call. Unlike EF Core's relational
  providers it is not wrapped in a transaction, because a Couchbase transaction buffers every write
  until commit and is subject to the transaction timeout, so seeding a large data set in one would
  fail. Make the delegate idempotent (check whether the data already exists). If you configure
  `UseSeeding`, configure `UseAsyncSeeding` too — `EnsureCreatedAsync` throws otherwise. The
  synchronous `EnsureCreated()` throws unless you opt in to synchronous I/O (see
  [Asynchronous I/O](#asynchronous-io-only)).

* **`EnsureCreatedAsync` does not create any index by default.** It always creates the bucket's
  scopes and collections (and any configured sequences — see [Sequences](sequences.md)). LINQ,
  `FromSqlRaw`/`FromSql`, and `ExecuteUpdate`/`ExecuteDelete` all run as SQL++ (N1QL) queries
  under the hood, and Couchbase's query service refuses to query a collection that has no primary
  or secondary index at all — set `AutoCreateIndexes = true` on the options builder to have
  `EnsureCreatedAsync` also create a primary index on every collection it creates or already owns,
  plus a secondary index for every `HasIndex()` declared on the model, waiting for each one to come
  online before returning (see
  [Secondary indexes (HasIndex())](configuration.md#secondary-indexes-hasindex)). This defaults to
  `false`, so by default you must still create at least a primary index yourself:

  ```sql
  CREATE PRIMARY INDEX IF NOT EXISTS ON `bucket`.`scope`.`collection`
  ```

  A primary index is enough to get started but scans the whole collection; for real workloads, use
  `HasIndex()` (or create secondary indexes manually) on the fields you filter/sort/join by
  instead. `HasIndex()` support has some gaps: **N1QL secondary indexes have no unique-constraint
  concept**, so `.IsUnique()` is a no-op (logged as a warning) rather than enforced, and **an index
  referencing a property declared on an owned type (`OwnsOne`/`OwnsMany`) is not auto-created** —
  it's skipped with a warning since it isn't resolvable to a single JSON field path on the root
  document in this pass; create it manually instead. See
  [Secondary indexes (HasIndex())](configuration.md#secondary-indexes-hasindex) for the full
  picture, including the required explicit index name.

See also [Modeling](modeling.md).

## Asynchronous I/O only

The Couchbase SDK is asynchronous, so a synchronous EF Core call (`SaveChanges()`, `.ToList()`,
`.First()`, `Find()`, `EnsureCreated()`, `BeginTransaction()` and so on) would have to block a
thread on the SDK. By default these calls throw `InvalidOperationException`: the provider raises
the `CouchbaseEventId.SyncNotSupported` warning, which it configures as an error. Use the async
variants: `ToListAsync`, `FirstAsync`, `SingleAsync`, `FindAsync`, `SaveChangesAsync`,
`EnsureCreatedAsync`, and so on.

An application that accepts blocking calls (a console tool, for example) can opt in:

```csharp
options.UseCouchbase(clusterOptions, couchbase => { /* ... */ })
    .ConfigureWarnings(w => w.Ignore(CouchbaseEventId.SyncNotSupported));
```

Use `w.Log(CouchbaseEventId.SyncNotSupported)` instead to allow the calls and log each one. This
works the same in Debug and Release builds. `Add` and `Attach` do no I/O, so they never need the
opt-in.

## Querying and consistency

* **Query scan consistency defaults to `NotBounded`.** Because secondary (GSI) indexes
  are updated asynchronously, a document that was just written may not immediately be
  visible to a subsequent SQL++ query. When you need read-after-write consistency for
  queries, set `RequestPlus` on the options builder:

  ```csharp
  optionsBuilder.UseCouchbase(clusterOptions, o =>
  {
      o.Bucket = "MyBucket";
      o.Scope = "MyScope";
      o.ScanConsistency = Couchbase.Query.QueryScanConsistency.RequestPlus;
  });
  ```

  Stronger consistency increases query latency, so it is opt-in rather than the default. To ask
  for it on only some queries, use `WithScanConsistency(QueryScanConsistency.RequestPlus)` on those
  queries — see [Per-query scan consistency](concurrency.md#per-query-scan-consistency-withscanconsistency).
  For read-after-write consistency scoped to a *specific* prior write rather than the whole
  collection, use `ConsistentWith`/`GetMutationState()` instead — see
  [Read-your-own-writes](concurrency.md#read-your-own-writes-consistentwith).
* **Nested data must be modeled as owned types.** Nested objects and collections are
  persisted and queried only when configured as EF Core owned types (`OwnsOne` /
  `OwnsMany`) or as related entities. Plain CLR objects nested on an entity that are
  not mapped this way are ignored by EF Core.
* **`.Any(predicate)`/`.All(predicate)`/`.Count(predicate)` over an `OwnsMany` navigation are
  supported at any nesting depth** — both a collection declared directly on the entity being
  queried and the *nested* case, reached through another owned navigation (e.g.
  `c.ContactMethods.Any(m => m.Tags.Any(t => t.Key == "priority"))`, or deeper). An indexer access
  can also appear as the innermost predicate (e.g. `c.ContactMethods.Any(m => m.Tags[0].Key ==
  "priority")`). See [Modeling — OwnsMany](modeling.md#ownsmany).
* **`.Contains()` directly on an `OwnsMany` navigation is not supported** — this is a crash inside
  EF Core's own core query-translation code, not a gap in this provider's SQL generation, and
  would reproduce for any relational provider once the owned collection's key is composite (the
  default for an owned type). Use `.Any(predicate)` comparing individual properties instead. See
  [Modeling — OwnsMany](modeling.md#ownsmany).
* **Indexer/`.ElementAt()` over a scalar primitive collection (`List<T>`/`T[]`, not `OwnsMany`)
  has no ordering guarantee beyond direct array position**, and always behaves like
  `.ElementAtOrDefault()` (an out-of-range or negative index returns the default value rather than
  throwing) — this Couchbase Server version has no N1QL syntax for a deterministic positional
  binding over an unnested array. `.OrderBy(...).ElementAt(...)`/`.Where(...).ElementAt(...)`
  compositions and reverse-`.Contains()` over a local in-memory collection are not supported for a
  primitive collection source. See [Modeling — Primitive collections](modeling.md#primitive-collections).
* **Indexer/`.ElementAt()` over a depth-1 `OwnsMany` navigation** (e.g.
  `customer.ContactMethods[0].Type`) has the same `.ElementAtOrDefault()`-like out-of-range
  behavior and the same `.Where(...).ElementAt(...)`-composition limitation as a primitive
  collection's indexer.
* **A direct chained indexer through two levels of `OwnsMany` is not supported** (e.g.
  `customer.ContactMethods[0].Tags[0].Key`) — this is a crash inside EF Core's own core
  query-translation code (`InvalidOperationException`, "could not be translated"), not a gap in
  this provider's SQL generation, the same class of limitation as `.Contains()` over an `OwnsMany`
  navigation above. Use `.Any(predicate)` with an inner indexer instead (e.g.
  `customer.ContactMethods.Any(m => m.Tags[0].Key == "priority")`), which is fully supported. See
  [Modeling — OwnsMany](modeling.md#ownsmany).
* **A `[UnixMillisDateTime]`-mapped property cannot be compared directly against
  `DateTime.UtcNow`/`.Now`/`.Today`** — these static members have no associated property, so they
  always translate to the string-based date-function family regardless of what they're compared
  against, and the comparison throws `NotSupportedException` at query-translation time rather than
  silently comparing a `NUMBER` against a string. Capture the value into a local variable before
  the query instead. `HasIndex()` on a `[UnixMillisDateTime]` property auto-creates a secondary
  index normally (it's just a `NUMBER` field like any other), but whether the index's field order
  matches your queries' access patterns is, as with any index, your own responsibility. See
  [Unix-millis DateTime storage](configuration.md#unix-millis-datetime-storage).

* **`decimal` values keep about 17 significant digits when read back through a query.** Couchbase
  stores a decimal exactly (the JSON document holds every digit), but the SQL++ query engine
  handles numbers as IEEE 754 doubles, so a projected value is rounded to double precision before it
  reaches the provider. The provider reads back every digit the engine returns (for example
  `1234.567890123456m` round-trips), but a value such as `1.0000000000000000000000000001m` comes back
  as `1`. A KV `GetAsync` of the document returns the exact value. Values with up to 15 significant
  digits are always safe; if you need more, store the value as text with a value converter
  (`HasConversion<string>()`).

See also [Querying](Queries.md) and [Configuration](configuration.md).

## Buckets and contexts

* **A `DbContext` can span multiple buckets only within one cluster.** Entities default to the
  context's configured bucket, but individual entities can be mapped to other buckets on the
  **same** cluster (via `ToCouchbaseCollection(bucket, scope, collection)` or the three-argument
  `[CouchbaseKeyspace]`). Buckets on **different** physical clusters cannot be mixed in one
  context — a single N1QL query or transaction cannot span clusters. Use one `DbContext` per
  cluster (with keyed `ServiceKey` registration) for that. Multiple contexts can also share a
  single `Cluster`. See [Configuration](configuration.md#multiple-buckets-and-clusters).

## Inheritance

* **Table-per-hierarchy (TPH) is supported.** Derived types share a single collection
  and are distinguished by a discriminator property. `OfType<TDerived>()`, `Include`
  on a navigation declared on a derived type, owned types on a derived type, and
  `Find`/`FindAsync` all work with TPH. Map the derived types to the same collection
  as the base type to opt into TPH.
* **Table-per-type (TPT) is not supported, and the provider rejects it when the model is built.**
  A TPT query joins the base type's collection to the derived type's collection. But the provider
  writes each entity as one document in the collection of its own type. So the base collection
  stays empty, and the queries return nothing. The error is an `InvalidOperationException` that
  names the hierarchy and the collection of each type. Use TPH instead: map the derived types to
  the collection of the base type, and do not call `UseTptMappingStrategy()`. A derived type that
  is mapped to a different collection than its base type is TPT, also without
  `UseTptMappingStrategy()`.
* **Table-per-concrete-type (TPC) works for basic use.** Each concrete type is stored in its own
  collection. An abstract base type has no collection. Add, query, `Find`, update and delete work
  through the base type's `DbSet` and through each concrete type's `DbSet`. A query on the base
  type reads all the collections of the hierarchy (`UNION ALL`). `OfType<T>()` works.
* **In a TPC hierarchy, keys must be unique across all the collections of the hierarchy.** The
  provider does not check this. If two concrete types have an entity with the same key, both
  documents are saved, and a no-tracking query on the base type returns both. Integer keys that the
  provider generates come from one sequence for the whole hierarchy, so they are unique. See [Sequences and generated values](sequences.md).

## Table splitting

* **Table splitting is not supported.** Table splitting maps two or more entity types to the same
  collection. The provider writes one document for each entity, and the document key comes only from
  the primary key. Two entity types with the same key would write to the same document.
* **The provider rejects such a model when the model is built.** The error is an
  `InvalidOperationException` that names the entity types and the collection. The check applies to
  entity types that are not owned, have a primary key, and are not in the same inheritance hierarchy.
  A one-to-one relationship between the primary keys does not change this. A bare collection name
  is the collection with that name in the context's bucket and scope. So `orders` and
  `bucket.scope.orders` are the same collection when the context uses that bucket and scope.
* **These mappings are not table splitting and are supported:** a TPH hierarchy in one collection,
  `OwnsOne` and `OwnsMany` owned types (they are stored in the owner's document), and the join entity
  of a many-to-many relationship in its own collection.
* **What to do instead:** map each entity type to its own collection. Or, if the dependent data
  belongs to the principal, make the dependent an owned type (`OwnsOne`). Then it is stored in the
  principal's document.

## Optimistic concurrency and document metadata

* **CAS-based optimistic concurrency is supported** via `[CouchbaseMeta(CouchbaseMetaField.Cas)]`
  combined with EF Core's own `.IsConcurrencyToken()` — see
  [Optimistic concurrency](concurrency.md). Without it, `SaveChangesAsync` performs an
  unconditional write (today's default, unchanged behavior).
* **`META().id`/`META().expiration`/`META().flags`/`META().type` are readable** via the same
  `[CouchbaseMeta]` mechanism, but read-only — the provider has no API for *setting* a document's
  TTL/expiration on write.
* **Known Couchbase Server limitation: don't combine `Flags` and `Expiration` in the same query.**
  Projecting `META(alias).flags` together with `META(alias).expiration` in one `SELECT` — e.g. by
  putting both `[CouchbaseMeta(CouchbaseMetaField.Flags)]` and
  `[CouchbaseMeta(CouchbaseMetaField.Expiration)]` on the same queried entity — makes the Couchbase
  Server query engine itself return `0` for `flags`, regardless of the document's real value. This
  was confirmed to be a server-side query-engine bug (not something this provider's SQL generation
  or materialization causes), by issuing the exact failing SQL directly via the SDK and observing
  the wrong value already present in the raw N1QL response. `Flags` reads back correctly alone or
  combined with `Cas`/`Id`/`Type` — only the combination with `Expiration` is affected.
* **`META().xattrs` (extended attributes) are not supported.**

## Value generation and keys
* **Sequence-based value generation supports a fixed set of numeric types:** `int`, `long`,
  `short`, `byte`, `uint`, `ulong`, `ushort`, and `decimal`. Other CLR types throw at
  model build / value-generation time. See [Sequences and generated values](sequences.md).
* **A `byte[]` primary key (or a `byte[]` part of a composite key) is written into the document
  key as Base64** (an empty array as `~`). Earlier builds formatted it as the text `System.Byte[]`
  for every value, so all entities of a type shared one document and silently overwrote each other.
  Documents saved that way sit at the old key and are not found by updates or deletes under the new
  format; re-save such entities (the old key can only have held one document per collection for a
  single-property key) or delete the stale `System.Byte[]` document.
* **The `Legacy` document key format supports only key parts that are public properties.** A shadow,
  field-mapped or non-public key part makes the save throw; use `V2` (the default). See
  [Document keys](configuration.md#document-keys).
* **Generated `Guid` primary keys are supported via `UseGuid()`/`UseGuidString()`** — see
  [Sequences and generated values](sequences.md#generated-guids) for details.

---

> [!NOTE]
> This list reflects the `2.0.0-beta.3` prerelease. As the provider evolves, items here
> may become supported; check the release notes and the other pages in this guide for
> the latest behavior.
