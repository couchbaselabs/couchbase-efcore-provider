# Changelog

All notable changes to the EF Core Couchbase DB provider are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project aims to follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- **Owned types are stored as nested JSON** (breaking for 1.x data and models). An `OwnsOne` is a
  nested object instead of flat `Navigation_Property` fields, and every owned type is stored in its
  owner's document. A key cannot be configured on an owned collection (EF Core rejects the model), and
  `HasData` cannot seed owned types. `Update` of a detached owner with owned collection
  elements throws on `SaveChanges` (EF Core's check for owned collections stored as JSON): load the
  owner first, or use a complex collection. See [Nested data](docs/modeling.md#nested-data-complex-types-and-owned-types).
- **The provider writes documents itself, not with the cluster's serializer** (breaking). Documents
  are serialized from the model with System.Text.Json and written with `RawJsonTranscoder`, so a
  custom serializer (or the SDK's Newtonsoft-based `DefaultSerializer` on a shared cluster) no longer
  changes them. Before, such a serializer camelCased every field name and could not write complex or
  owned values. A `FromSql` query over an entity type is now read through the model too. Shape values
  with value converters and field names in the model; a `[JsonConverter]` attribute is not applied
  (logged as `CouchbaseEventId.JsonConverterAttributeIgnoredWarning`). See
  [Serializers](docs/configuration.md#serializers).
- **`[JsonPropertyName]` and `[JsonProperty("name")]` win over `FieldNamingPolicy`**, like `[Column]`.
- **A naming convention that renames only the root fields is rejected** when the model has complex
  or owned values (`CouchbaseEventId.NestedFieldNamesNotRenamedWarning`, which throws by default).
  EFCore.NamingConventions renames relational columns only, so with it the fields inside nested values
  kept their property names and were not found in the documents. Use `FieldNamingPolicy` instead
  (the error names the matching policy). See
  [Controlling Querying Casing](docs/configuration.md#controlling-querying-casing).
- **`FieldNamingPolicy` names every field in the document and defaults to `null`** (breaking). It
  applied only to `OwnsMany` collections, with camelCase as the default. Field names are now the EF
  Core names unless a policy is set; set `JsonNamingPolicy.CamelCase` for camelCase documents. See
  [Controlling Querying Casing](docs/configuration.md#controlling-querying-casing).
- **`V2` is the default document key format** (breaking for some 1.x data). For a single key of type
  `int`, `long`, `Guid` or `string`, the document key does not change. It changes for a composite key,
  and for a single key that is an enum, a date or time, a `decimal`, a floating-point number, or a
  value-converted value. There is no automatic migration. To keep the keys of such documents saved by
  1.x, call `UseDocumentKeyFormat(CouchbaseDocumentKeyFormat.Legacy)`. See
  [Document keys](docs/configuration.md#document-keys).
- **`EntityTypeExtensions.GetPrimaryKey(IEntityType, object)` is obsolete.** It returns the `Legacy`
  key, which is the document id only when the context uses `Legacy`.
  `GetPrimaryKey(IEntityType, IUpdateEntry)` (added in 2.0.0-beta.1) is no longer public (breaking).
- **An unfiltered `Count()`/`LongCount()` needs a primary index under `RequestPlus`.** When a query
  uses `RequestPlus` (the context default or `WithScanConsistency`) or a non-null `ConsistentWith`, the
  count now goes through the primary index so that it is exact (see Fixed). `EnsureCreatedAsync`
  creates the index, but an app with `AutoCreateIndexes = false` and no primary index on the
  collection gets an error from such a count; create one with `CREATE PRIMARY INDEX`.
- **Synchronous calls throw by default, the same in Debug and Release builds, and can be enabled.**
  `SaveChanges()`, synchronous query enumeration, `EnsureCreated()`, `BeginTransaction()` and the other
  synchronous APIs raise the new `CouchbaseEventId.SyncNotSupported` warning, which the provider
  configures as an error (`InvalidOperationException`). Previously they threw `NotSupportedException`
  in Release builds and blocked in Debug builds. To allow blocking calls, configure
  `ConfigureWarnings(w => w.Ignore(CouchbaseEventId.SyncNotSupported))`, or `w.Log(...)` to log each one.
  Synchronous enumeration of a `FromSql`/`FromSqlRaw` query now works when enabled, instead of throwing
  `NotImplementedException`. See [Limitations](docs/limitations.md#asynchronous-io-only).
- **Integer primary keys are generated from a Couchbase sequence by default.** A single-property
  integer key that EF Core generates on add now uses a sequence named `<EntityName>Sequence`, shared by
  the whole inheritance hierarchy. Previously no value was generated, so every new entity was written
  with key `0`. `EnsureCreatedAsync` creates the sequences; a save that needs a missing one throws with
  the `CREATE SEQUENCE` statement to run. A new sequence starts at 1: if a collection already holds
  integer-keyed documents, create the sequence with a higher start value. Configure
  `ValueGeneratedNever()` to keep setting keys yourself. See [Sequences](docs/sequences.md).
- **Sequence values are assigned at save time.** `Add` gives a sequence key a temporary value and does
  no I/O, so it works synchronously; `SaveChangesAsync` fetches all the values it needs from each
  sequence in one query. Previously `Add` fetched each value, one query per entity, and a synchronous
  `Add` blocked on the query.
- **TPC hierarchies with integer keys are supported.** The keys come from the root type's sequence, so
  they are unique across the hierarchy's collections.
- **Table splitting and TPT are rejected when the model is built.** Table splitting maps two entity
  types that are not owned and not in one inheritance hierarchy to the same collection. The provider
  used to accept such a model. It then wrote one document per entity type with the same document key,
  so an insert failed with `DocumentExistsException` and an update overwrote the fields of the other
  type. TPT (`UseTptMappingStrategy()`, or a derived type in a different collection
  than its base type) was also accepted. Its queries join the base collection, which the provider never
  wrote to, so they returned nothing. Now the model fails to build with an `InvalidOperationException`
  that names the entity types and the collections. For table splitting, map each entity type to its
  own collection, or make the dependent an owned type. For TPT, use TPH: map the derived types to the
  base type's collection. See [Limitations](docs/limitations.md#table-splitting) and
  [Inheritance](docs/limitations.md#inheritance).

### Removed

- **`SerializerOptions`** (breaking). Values inside complex and owned types are read by EF Core's
  own JSON support, so nothing uses it.
- **`ExceptionHelper.SyncroIONotSupportedException`** (breaking). The provider no longer uses it:
  synchronous calls raise `CouchbaseEventId.SyncNotSupported` instead.
- **`CouchbaseSequenceValueGenerator<T>`** (breaking, added in 2.0.0-beta.1). Sequence values are now
  fetched in one query per sequence when the context saves, so nothing uses the generator.

### Added

- **Complex types** (`ComplexProperty`, `ComplexCollection`), stored as nested JSON in the owner's
  document, and **LINQ over nested collections** of complex and owned types (`Any`, `All`, `Count`,
  `Where`, `Select`, `OrderBy`, `Skip`/`Take`, aggregates, indexing, `SelectMany`) at any depth. See
  [Nested data](docs/modeling.md#nested-data-complex-types-and-owned-types).
- **`V2` document key format** (`UseDocumentKeyFormat`, `CouchbaseDocumentKeyFormat`,
  `DocumentKeyFormat`/`DocumentKeyDelimiter`). `V2` orders key parts by `HasKey(...)` instead of the
  reverse CLR declaration order, formats them with the invariant culture, escapes the delimiter in
  composite keys so distinct keys cannot collide, and rejects `null` parts. It is the default; see
  Changed. See [Configuration](docs/configuration.md#document-keys).

### Fixed

- **`ConfigureToCouchbase` no longer maps an abstract TPC base type to a collection.** With a `DbSet`
  for the abstract base of a TPC hierarchy, `ConfigureToCouchbase` gave the base type a collection,
  and EF Core then rejected the model. Call `UseTpcMappingStrategy()` before `ConfigureToCouchbase`.
- **A derived entity is written once when an owned type declared on its base type changes.** With
  TPH, saving a derived entity together with a change to an owned type declared on the base type
  wrote its document twice, an insert and an upsert at the same time. An add then failed at random
  with `DocumentExistsException`. Deleting such an entity also sent an upsert next to the delete, so
  the document could survive the delete.
- **Saving an owned collection whose items have no key no longer throws after the write.** For an
  `OwnsMany` item type with no key of its own, EF Core keys each item by its owner's key plus a
  generated integer, which the provider never set. With two or more items, `SaveChangesAsync` wrote
  the document and then threw `InvalidOperationException` ("... is already being tracked"), and a
  retry failed with `DocumentExistsException`. Each new item now gets a number unique within its
  collection (the highest existing value plus one), also written to the document when the key
  property is a CLR property. If the key is a generated integer without the owner's key
  (`HasKey(x => x.Id)` on the owned type), the save now throws a clear error before anything is
  written.
  Also, changes to the owned collections of an entity added in the same context are now saved by a
  later `SaveChangesAsync`; before, they were silently not written.
- **`Count()` with no predicate is exact under `RequestPlus`.** The query service answers a bare
  `COUNT(*)` from the collection's document count, which ignores the scan consistency and can be
  stale just after documents are deleted and inserted. When a query uses `RequestPlus` (the context
  default or `WithScanConsistency`) or a non-null `ConsistentWith`, an unfiltered
  `Count()`/`LongCount()` now counts through the primary index instead. A `NotBounded` count is
  unchanged.
- **A Legacy document key with a key part that is not a public property now throws.** 1.x left such
  parts (shadow properties, mapped fields, non-public properties) out of the key, so the key was empty
  or missing a part. The save now throws `InvalidOperationException` that names the property. Use the
  `V2` format (the default). A many-to-many join entity still works with `Legacy`. An empty document key
  now throws `InvalidOperationException` in both formats, instead of failing on the server.
- **Shadow properties are now written to the document.** An entity's shadow properties, including the
  shadow foreign key EF Core creates for a relationship with no FK property, were left out of the stored
  document, so a reloaded entity lost them (and the relationship) or failed to materialize. They are now
  stored under their column names like any other property.
- **`decimal` values are no longer rounded to 15 significant digits when materialized.** The data
  reader converted every fractional JSON number to `double` before widening it to `decimal`; it now
  parses the number text directly, so `1234.567890123456m` round-trips. The query engine itself
  returns numbers as IEEE doubles, so values beyond ~17 significant digits are still rounded
  server-side; see [Limitations](docs/limitations.md#querying-and-consistency).
- **`byte[]` primary keys no longer collide on one document.** A `byte[]` key (or key part) was
  formatted as the text `System.Byte[]`, so every entity of the type shared a single document. It is
  now written as Base64 (an empty array as `~`). Documents previously saved at `System.Byte[]` are
  not addressed by the new key; see [Limitations](docs/limitations.md#value-generation-and-keys).

## [2.0.0-beta.3] - 2026-08-10

### Added

- **Per-query read-your-own-writes (`ConsistentWith`/`MutationState`).** `SaveChangesAsync` now
  automatically accumulates a `Couchbase.Query.MutationState` on the `DbContext` from every
  document it writes, retrievable via `context.Database.GetMutationState()`
  (`CouchbaseDatabaseFacadeExtensions`) and resettable via `context.Database.ClearMutationState()`.
  A new `IQueryable<TEntity>.ConsistentWith(MutationState)` extension
  (`CouchbaseQueryableExtensions`) scopes N1QL's `AT_PLUS` scan consistency to that specific set of
  prior writes for a single query — narrower and cheaper than a context-wide `RequestPlus` when
  the read-after-write need is "this write I just made," not "the whole collection." Supported
  across all three query execution paths: LINQ (`.ConsistentWith(...)` composed last —
  translated via a new shaper-wrapping `CouchbaseConsistentWithMarkerExpression`, since composing
  any further LINQ operator after it throws `InvalidOperationException` rather than being silently
  ignored), `FromSqlRaw`/`FromSql`, and raw ADO.NET (`((CouchbaseCommand)connection.CreateCommand()).ConsistentWith = mutationState`).
  See [Read-your-own-writes](docs/concurrency.md#read-your-own-writes-consistentwith).
- **`UseIndex`/`UseHash` query hints.** New `IQueryable<T>` extension methods
  (`Couchbase.EntityFrameworkCore.Extensions.CouchbaseQueryableExtensions`) exposing N1QL's
  per-keyspace-reference optimizer hints: `UseIndex(name, CouchbaseIndexType)` forces a specific
  secondary index (GSI or FTS) on the query's root keyspace instead of letting the planner choose,
  and `UseHash(CouchbaseHashHintType)` forces a hash-join strategy (picking the BUILD/PROBE side)
  for a specific join's inner sequence instead of the default nested-loop join. Implemented via a
  new `VisitMethodCall` override in `CouchbaseQueryableMethodTranslatingExpressionVisitor` that
  stashes the hint as a query-tree annotation on the relevant `TableExpression`, and a matching
  render step in `CouchbaseQuerySqlGenerator`. See [Query hints](docs/Queries.md#query-hints-use-index--use-hash).
- **`[CouchbaseMeta(CouchbaseMetaField.Flags)]`/`[CouchbaseMeta(CouchbaseMetaField.Type)]`.**
  Extends the existing `META()` mechanism (see [Optimistic concurrency and document
  metadata](docs/concurrency.md)) with two more read-only fields: `Flags` (a `uint` property
  sourced from `META(alias).flags`, the SDK's KV-layer datatype marker) and `Type` (a `string`
  property sourced from `META(alias).type`, e.g. `"json"`). No new SQL generation or read-path
  machinery was needed — the existing `Couchbase:MetaField` annotation/`VisitColumn` rendering is
  fully generic over the field name. **Known limitation found during this work:** projecting
  `META(alias).flags` together with `META(alias).expiration` in the same query makes the
  Couchbase Server query engine itself return `0` for `flags` — confirmed as a server-side bug
  (the wrong value is already present in the raw N1QL response, bypassing this provider's code
  entirely), not something fixable client-side. See [Optimistic concurrency and document
  metadata](docs/concurrency.md#reading-other-meta-fields) and [Limitations](docs/limitations.md).
- **`EF.Functions.IsMissing`/`IsNotMissing`/`IsValued`/`IsNotValued`.** Exposes N1QL's postfix
  `IS [NOT] MISSING`/`IS [NOT] VALUED` operators, letting a query distinguish a field that's
  genuinely *missing* (absent from the JSON entirely) from one that's present with an explicit
  JSON `null` — a distinction ordinary `== null`/`??` cannot make, since both already treat missing
  and JSON-null the same way. New generic `CouchbaseDbFunctionsExtensions` marker methods (mirroring
  EF Core's own `Greatest<T>`/`Least<T>` pattern) translated by a new
  `CouchbaseMissingValuedMethodTranslator`, rendered via a marker `SqlFunctionExpression` that
  `CouchbaseQuerySqlGenerator` rewrites to postfix syntax — there's no valid "function-call"
  rendering for these, since N1QL's IS MISSING family is a postfix operator on an operand, not a
  callable function. See [Supported functions](docs/Queries.md#supported-functions).
- **`HasIndex()` secondary-index auto-creation.** `EnsureCreatedAsync` (with `AutoCreateIndexes =
  true`) now creates a N1QL `CREATE INDEX` for every `HasIndex()` declared on the model, in
  addition to the existing primary-index creation, and waits for each to come online before
  returning — reusing the same retry-on-transient-failure and online-polling machinery already
  proven for primary indexes. Composite fields, `.HasFilter(...)` (spliced verbatim into the
  generated `WHERE` clause), and an explicit `.HasDatabaseName(...)` are all supported; N1QL
  requires a secondary index to be named (unlike the anonymous `CREATE PRIMARY INDEX`), confirmed
  via a live spike. `.IsUnique()` is a logged no-op warning (N1QL GSI has no unique-constraint
  concept), and an index referencing a property declared on an owned type is skipped with a
  warning (not resolvable to a single JSON field path on the root document in this pass) — both
  documented gaps rather than silent failures. Found along the way: a secondary index's
  `system:indexes` row omits the `is_primary` field entirely on this server rather than reporting
  `false`, so the online-wait query matches by name within the keyspace instead of also filtering
  on `is_primary = false` (which would otherwise never match, per N1QL's missing-value semantics).
  See [Secondary indexes (HasIndex())](docs/configuration.md#secondary-indexes-hasindex).
- **`Math.Sin`/`Cos`/`Tan`/`Asin`/`Acos`/`Atan`/`Atan2`.** Direct 1:1 N1QL equivalents
  (`SIN`/`COS`/`TAN`/`ASIN`/`ACOS`/`ATAN`/`ATAN2`) — no array-literal complexity like `Math.Min`/`Max`
  needed, since these all take/return plain scalars. See
  [Supported functions](docs/Queries.md#supported-functions).
- **`Math.Min(a, b)`/`Math.Max(a, b)` and `EF.Functions.Least`/`Greatest`.** N1QL has no variadic
  `GREATEST`/`LEAST` function — the equivalent is `ARRAY_MIN`/`ARRAY_MAX`, which take a single array
  argument. Added a new `CouchbaseArrayConstantExpression` (an inline N1QL array literal,
  `[e1, e2, ...]`) and a `CouchbaseSqlTranslatingExpressionVisitor` overriding EF Core's own
  `GenerateGreatest`/`GenerateLeast` hooks to build `ARRAY_MAX`/`ARRAY_MIN` over it. Found along the
  way: EF Core's core `RelationalSqlTranslatingExpressionVisitor` intercepts `Math.Max`/`Math.Min`
  directly and calls these two hooks (returning `null`/unsupported by default) — registering them in
  an `IMethodCallTranslator` (the originally-planned approach) is dead code that's never reached.
  This also means `EF.Functions.Least`/`Greatest` (accepting any number of arguments, not just two)
  and automatic flattening of a `Math.Max(Math.Max(a, b), c)`-style chain into a single N-ary
  `ARRAY_MAX([a, b, c])` come for free. See [Supported functions](docs/Queries.md#supported-functions).
- **`[UnixMillisDateTime]`/`HasUnixMillisDateTime` — Unix-millis `DateTime` storage mode.** Stores a
  `DateTime` property as Unix epoch milliseconds (a JSON `NUMBER`) instead of this provider's
  default ISO-8601 string, for data that already uses that convention. Attaches a
  `ValueConverter<DateTime, long>` via EF Core's own standard `HasConversion` mechanism — composed
  with the existing `typeof(long)` -> `LongTypeMapping("NUMBER")` entry with no new type-mapping
  class or `FindMapping(IProperty)` override needed (confirmed via `.ToQueryString()` spike:
  `instance.TypeMapping` on a converted property already resolves correctly through EF Core's own
  generic converter-composition machinery). `.Year`/`.Month`/etc./`.Date`/`Add*` translate to
  N1QL's `DATE_PART_MILLIS`/`DATE_TRUNC_MILLIS`/`DATE_ADD_MILLIS` instead of the `_STR` family.
  Confirmed structural limitation, not fixable via smarter type propagation: comparing a
  millis-mapped property directly against `DateTime.UtcNow`/`.Now`/`.Today` now throws a clear
  `NotSupportedException` at query-translation time (previously would have silently compared a
  `NUMBER` against a string) — capture the value into a local variable before the query instead.
  See [Unix-millis DateTime storage](docs/configuration.md#unix-millis-datetime-storage).
- **`.Any(predicate)`/`.All(predicate)`/`.Count(predicate)` over a *nested* `OwnsMany` navigation**
  (reached through another owned navigation, e.g. `c.ContactMethods.Any(m => m.Tags.Any(t =>
  t.Key == "priority"))`, at any depth) — confirmed to need no new production code: the existing
  owned-collection detection is written generically per-owned-type and alias-parameterized (not
  hardcoded to the top-level navigation), so it naturally recurses for the inner shape. An indexer
  access can also appear as the innermost predicate (e.g. `c.ContactMethods.Any(m => m.Tags[0].Key
  == "priority")`). A *direct chained* indexer through two levels with no `.Any()`/`.All()`/
  `.Count()` wrapping it (e.g. `customer.ContactMethods[0].Tags[0].Key`) is confirmed **not**
  fixable at this provider's layer — it fails inside EF Core's own core query-translation code
  before any Couchbase-specific code runs, the same class of limitation as `.Contains()` below;
  use `.Any(predicate)` with an inner indexer instead. See
  [Modeling — OwnsMany](docs/modeling.md#owned-types).
- **`.All(predicate)` and `.Count(predicate)` over a depth-1 `OwnsMany` navigation.**
  `.All(predicate)` needed no new production code — EF Core translates it as the same
  `NOT EXISTS(... WHERE NOT predicate)` shape `.Any(predicate)` already produces, so it flows
  through the existing owned-collection detection for free. `.Count(predicate)`/predicate-less
  `.Count()` translate to a correlated
  `(SELECT RAW COUNT(*) FROM parentAlias.field AS alias [WHERE predicate])[0]` subquery, mirroring
  `.Any(predicate)`'s detect/strip/render approach. Any other aggregate composed over an owned
  collection (e.g. `.Sum()`, `.Max()`) now throws a clear `NotSupportedException` instead of
  silently producing an empty-FROM-clause N1QL parse error. `.Contains()` directly on an
  `OwnsMany` navigation is confirmed **not** fixable at this provider's layer — it crashes inside
  EF Core's own core query-translation code (`RelationalSqlTranslatingExpressionVisitor.ParameterValueExtractor`)
  for any relational provider once the owned collection's key is composite, EF Core's default for
  an owned type; use `.Any(predicate)` instead. See [Modeling — OwnsMany](docs/modeling.md#owned-types).
- **Indexer/`.ElementAt()` over a depth-1 `OwnsMany` navigation** (e.g.
  `customer.ContactMethods[0].Type`). Previously fell back to EF Core's generic correlated-subquery
  + OFFSET/LIMIT translation, which — like `.Any(predicate)` before its own fix — hit the same
  empty-FROM-clause bug (the owned collection's `TableExpression` renders as nothing) and, when
  used as a projection, additionally returned `null` because EF Core never assigns this shape a
  projection alias and the fallback alias-inference didn't recognize it either. Now translates to
  N1QL's native `parentAlias.field[index].propertyName` array subscript, mirroring
  `.Any(predicate)`'s own detect/strip/render approach. Behaves like `.ElementAtOrDefault()`
  (out-of-range returns the default rather than throwing). `.Where(...).ElementAt(...)`
  compositions and indexing into a scalar collection nested inside an owned item are not yet
  supported. See [Modeling — OwnsMany](docs/modeling.md#owned-types).
- **Scalar primitive collections (`List<T>`/`T[]`, not `OwnsMany`).** A `List<T>`/`T[]` property
  of a scalar element type mapped directly on an entity is now stored as a native JSON array
  (previously silently double-encoded as a JSON string via EF Core's default primitive-collection
  converter, breaking any query against it) and supports indexer/`.ElementAt()` (N1QL's native
  array-subscript syntax; behaves like `.ElementAtOrDefault()` — out-of-range/negative returns the
  default value rather than throwing), `.Contains()`, `.Count`, and `.Any(predicate)` (a
  correlated subquery over the array field). `.OrderBy(...).ElementAt(...)`/
  `.Where(...).ElementAt(...)` compositions and reverse-`.Contains()` over a local in-memory
  collection are not supported. See [Modeling — Primitive collections](docs/modeling.md#primitive-collections).
- **`.Any(predicate)`/`.Any()` over a depth-1 `OwnsMany` navigation.** Previously silently
  produced invalid SQL++ (an `EXISTS` subquery with an empty `FROM` clause, since the owned
  collection is a JSON array embedded in the parent document, not a real keyspace to correlate
  against). Now translates to N1QL's `ANY x IN parentAlias.field SATISFIES ... END`. Nested owned
  collections (reached through another owned navigation), `.All(predicate)`, `.Count(predicate)`,
  and `.Contains()` over an owned collection are not yet supported. See
  [Modeling — OwnsMany](docs/modeling.md#owned-types).
- **N1QL `META()` support: document metadata fields and CAS-based optimistic concurrency.**
  `[CouchbaseMeta(CouchbaseMetaField)]`/`HasCouchbaseMeta(...)` sources a property's value from
  `META(alias).id`/`.cas`/`.expiration` instead of a document field. Combined with EF Core's own
  `.IsConcurrencyToken()`, a `ulong` CAS property becomes a real optimistic-concurrency token:
  `SaveChangesAsync` sends the CAS on update/delete and throws `DbUpdateConcurrencyException` on a
  mismatch, closing a real gap where concurrent writes to the same document previously overwrote
  each other silently with no error. `Id`/`Expiration` are read-only. See
  [Optimistic concurrency](docs/concurrency.md).

- **`AutoCreateIndexes` option.** When enabled, `EnsureCreatedAsync` creates a primary index on
  every collection it creates or already owns, and waits for each one to come online before
  returning — closing the gap where a query issued immediately after `EnsureCreatedAsync` could
  fail because Couchbase's query service refuses to query an unindexed collection. Defaults to
  `false`. Does not create secondary indexes.
- **Broader SQL++ function translation** for LINQ queries (CBEF-23): `string.StartsWith`/
  `EndsWith` (via `LIKE`, with wildcard escaping), `string.IsNullOrEmpty`, `PadLeft`/`PadRight`,
  and `string.Length`; `Math.Abs`/`Ceiling`/`Floor`/`Round`/`Truncate`/`Pow`/`Sqrt`/`Sign`/`Log`/
  `Log10`/`Exp`; `DateTime` member access (`Year`/`Month`/`Day`/`Hour`/`Minute`/`Second`/
  `Millisecond`/`DayOfWeek`/`DayOfYear`/`Date`/`Now`/`UtcNow`/`Today`) and arithmetic
  (`AddYears`/`AddMonths`/`AddDays`/`AddHours`/`AddMinutes`/`AddSeconds`); and `Guid.NewGuid()`.
  Previously most of these either threw `InvalidOperationException` at query-compile time or (for
  `DateTime`/`Guid` member access) had no translator at all. See
  [Querying — Supported functions](docs/Queries.md#supported-functions) for the full list and what
  remains unsupported (`Math.Min`/`Max`, trig functions).
- **`DateTimeFormat` option, with a per-property override.** Configures the .NET custom `DateTime`
  format string this provider assumes when generating or comparing against `DateTime` string
  values in SQL++ — used by the `.Date`/`.Now`/`.UtcNow`/`.Today` translators and for inline
  `DateTime` literals. Defaults to `"yyyy-MM-ddTHH:mm:ss.FFFK"` (this provider's own default
  serialization), but is configurable since N1QL has no native date type and data can legitimately
  be stored in a different convention. A single property can also override the context-wide
  default independently via the `[DateTimeFormat]` attribute or the `HasDateTimeFormat` fluent API
  (applies to `.Date` and inline literals for that property only — the static `.Now`/`.UtcNow`/
  `.Today` translators have no associated property and always use the context-wide default). The
  format string supports .NET's quoted-literal (`'...'`/`"..."`) and backslash-escape (`\x`) syntax
  for embedding literal text, e.g. `"yyyy-MM-dd'T'HH:mm:ss"`. See
  [Configuration — DateTime string format](docs/configuration.md#datetime-string-format).
- **Confirmed `string.Compare`/`.CompareTo` translate correctly**, via EF Core's own base
  `ComparisonTranslator` (inherited unmodified) and this provider's inherited `CASE WHEN`
  rendering — no new provider code was needed. See
  [Querying — Supported functions](docs/Queries.md#supported-functions).

### Fixed

- **Sequences always targeted the context's configured bucket, not the actual bucket of the
  entity using them.** `CreateSequencesAsync`/`DropSequencesAsync` and
  `CouchbaseValueGeneratorSelector`'s runtime `NEXT VALUE FOR` generator now resolve each
  sequence-owning property's entity's actual bucket (via a new shared `CouchbaseKeyspace.Resolve`
  helper, mirroring how collections/indexes already resolve per-entity), so an entity mapped to a
  different bucket via `ToCouchbaseCollection`/`[CouchbaseKeyspace]` gets its sequence created in
  and read from that same bucket instead of the configured one. The bug was self-consistent
  (creation and runtime generation agreed on the same wrong bucket, so it never crashed) — it just
  silently placed the sequence somewhere other than where the entity's data actually lives, which
  could surface as a permissions issue on the configured bucket, or simply mean the sequence
  couldn't be found where a user went looking for it. Sequences are now keyed by
  `(bucket, scope, name)` rather than just `(scope, name)`, so the same sequence name/scope in two
  different buckets is correctly treated as two distinct sequences, not a naming conflict. The
  sequence's *scope* is unaffected by this fix — it still defaults to the context's configured
  scope unless overridden via `UseSequence(scope, name)`/the attribute's `Scope` property. See
  [Sequences and generated values](docs/sequences.md#usesequence-fluent-api).

- **C#'s `??` (null-coalescing) generated N1QL's nonexistent `COALESCE` function**, reaching the
  server as invalid SQL++ and failing only at query-execution time, never at translation time. Now
  translates to `IFMISSINGORNULL`, which is also the semantically correct choice: a Couchbase
  document field can be genuinely missing from the JSON, not just `null`, and `IFMISSINGORNULL` is
  the only N1QL null-handling function that treats both the way `??` does.

- **`string.IndexOf` translated to N1QL's `CONTAINS`, which returns a boolean, not the integer
  position `IndexOf` must return.** Any LINQ query using `.IndexOf(...)` silently received a
  boolean masquerading as an `int`. Fixed to use `POSITION`, which matches `IndexOf`'s exact
  semantics (zero-based, `-1` if not found).

- **`CouchbaseDateTimeMemberTranslator` hardcoded a Go-layout format constant** for
  `.Date`/`.Now`/`.UtcNow`/`.Today`, assuming every `DateTime` was stored in this provider's own
  default format. Now driven by the configurable `DateTimeFormat` option instead.

- **`CouchbaseTypeMappingSource` used EF Core's stock `DateTimeTypeMapping`**, which generates a
  `TIMESTAMP 'yyyy-MM-dd HH:mm:ss.fffffff'` literal for inline `DateTime` constants — a syntax no
  N1QL date-string convention uses and likely invalid SQL++. New `CouchbaseDateTimeTypeMapping`
  generates a plain quoted string literal in the configured `DateTimeFormat` instead.

- **`CouchbaseOptionsExtensionInfo.ShouldUseSameServiceProvider`/`GetServiceProviderHashCode` did
  not account for `AutoCreateScopes`, `ScanConsistency`, `FieldNamingPolicy`, or `DateTimeFormat`**
  (in addition to the new `AutoCreateIndexes`). Two `DbContext`s that shared a connection string/
  bucket/scope/service key but differed in one of these settings were judged "equivalent" by EF
  Core and could share one internal service provider — including its singleton
  `ICouchbaseDbContextOptionsBuilder` — silently causing one context to run with the other's
  setting instead of its own. Caught via a reproducible test-suite flake while validating
  `AutoCreateIndexes` under concurrent load; fixed by including all of these in both methods, and
  `SerializerOptions` via reference equality.

### Changed

- **`CouchbaseDatabaseCreator`'s retry/online-wait deadlines and delays now run on an injectable
  `TimeProvider`** instead of raw `DateTime.UtcNow`/`Task.Delay`. Purely an internal testability
  improvement — behavior is unchanged (defaults to `TimeProvider.System` when nothing is injected,
  which nothing needs to register explicitly: an unregistered `TimeProvider` falls back to the
  constructor's optional-parameter default via the standard DI resolution rules). Lets the 60-second
  primary/secondary index online-wait deadlines and the 10-attempt DDL/bucket-retrieval retry delays
  be exercised deterministically in unit tests (via `Microsoft.Extensions.TimeProvider.Testing`'s
  `FakeTimeProvider`, advancing simulated time instead of waiting in real time) — closing a
  previously undocumented gap where the timeout-wrapping fixes from the `AutoCreateIndexes` work had
  no automated regression coverage at all.

## [2.0.0-beta.2] - 2026-07-15

### Added

- **Multiple buckets and clusters.** Use one `DbContext` per bucket; register multiple contexts
  via `AddCouchbase<TContext>`. When a Couchbase cluster is registered in application DI, contexts
  reuse that single shared `Cluster` (one cluster, many buckets — per Couchbase guidance) instead
  of each owning its own. For multiple physical clusters, register a keyed cluster per server
  (`AddKeyedCouchbase`) and select it per context with the new
  `CouchbaseDbContextOptionsBuilder.ServiceKey`. Falls back to the previous per-context
  cluster-ownership behavior when no application cluster is registered. See
  [Configuration](docs/configuration.md#multiple-buckets-and-clusters).
- **One `DbContext` spanning multiple buckets (same cluster).** A single context can now map
  different entities to different buckets on the same cluster. Give an entity an explicit keyspace
  with `ToCouchbaseCollection(bucket, scope, collection)` or the new three-argument
  `[CouchbaseKeyspace(bucket, scope, collection)]`; entities without an explicit bucket continue to
  use the context's configured bucket. Reads, `Find`, N1QL queries, `SaveChanges`, and
  `EnsureCreated` all resolve each entity's own bucket. Buckets must share one physical cluster
  (cross-cluster queries/transactions are not possible — use `ServiceKey` with a context per
  cluster). Multi-document transactions spanning two buckets on the same cluster are supported and
  covered by dedicated tests: a commit persists both buckets, and a rollback (or a failure partway
  through) leaves neither bucket changed. See
  [Configuration](docs/configuration.md#one-context-spanning-multiple-buckets).
- **`OwnsOne` can now read genuinely nested JSON objects**, not just the flat `owner_property`
  columns from EF Core's standard relational table-splitting. Real-world documents (including
  Couchbase's own `travel-sample` dataset) that store an owned reference as an actual nested JSON
  object — e.g. `{"geo": {"lat": ..., "lon": ...}}` rather than `{"geo_lat": ..., "geo_lon": ...}`
  — now populate correctly. This is additive: the existing flat-column round trip for documents
  the provider itself writes is unaffected.
- **`CancellationToken` support on the write path.** Tokens passed to `SaveChangesAsync` now flow
  through to the underlying Couchbase KV/query calls and are honored for real cancellation instead
  of being accepted but ignored.

### Changed

- **`SaveChangesAsync` write path parallelized.** Independent document writes within a single
  `SaveChangesAsync` call now execute concurrently (bounded concurrency) instead of one at a time,
  significantly reducing write latency for multi-entity change sets against a real cluster.
  Transactional writes remain sequential (ordered within the transaction), as required for
  correctness.

### Fixed

- **Whole numbers formatted as JSON decimals** (e.g. `"rating": 4.0`) in `int`/`long` properties no
  longer throw `FormatException` — real-world Couchbase documents (not just ones this provider
  wrote) can store an integral value with a decimal point, and both the built-in JSON conversion
  path and the provider's owned-type materializer now tolerate it.
- **`OwnsMany` items were always tracked as `Added` on load**, causing every `SaveChangesAsync` —
  even with no actual changes — to issue a spurious rewrite of the owner whenever it had an
  `OwnsMany` navigation. Collection-owned entries are no longer judged by their (meaningless, for
  this materialization path) `EntityState`; genuine changes are still reliably detected via the
  existing collection-snapshot comparison.

## [2.0.0-beta.1] - 2026-06-23

The 2.0 line is the first fully functional release of the provider. 1.0 was a
deliberately limited release; users are expected to move to 2.0. This is a prerelease —
APIs may still change before GA.

### Requirements

- **Targets .NET 10** (`net10.0`).

### Added

- **Eager loading** via `Include` / `ThenInclude` for foreign-key navigations, plus
  `AutoInclude` and `IgnoreAutoIncludes` support.
- **Owned types** — `OwnsOne` and `OwnsMany`, including nested owned types at arbitrary
  depth, embedded in the owner's document. Read and write paths both supported.
- **Filtered includes** — e.g. `Include(b => b.Posts.Where(...))`.
- **Many-to-many** — both the explicit join-entity pattern and transparent skip
  navigations (`HasMany().WithMany()`).
- **Inheritance (TPH)** — table-per-hierarchy with a discriminator: `OfType<TDerived>()`,
  `Include` on navigations declared on a derived type, owned types on a derived type, and
  `Find`/`FindAsync` resolution. Map derived types to the same collection as the base to
  opt in.
- **Value converters** on non-owned entities (`HasConversion`, including `ConvertsNulls`).
- **Query scan consistency** option — defaults to `NotBounded`; set `RequestPlus` via the
  options builder for read-after-write consistency on queries.
- **ADO.NET data reader** (`CouchbaseDbDataReader`) underpinning the query pipeline,
  including `FromSql` support.

### Changed

- Keyspace handling and resolution improvements.
- Dependency updates and build/packaging cleanup.

### Fixed

- `AVG` aggregate translation in the SQL++ generator.

### Documentation

- Filled in [`docs/limitations.md`](docs/limitations.md) with the current known
  limitations (Migrations, async-only I/O, scan consistency, owned-type requirement for
  nested data, TPH-only inheritance, supported value-generation types).

### Known limitations

See [`docs/limitations.md`](docs/limitations.md). Highlights: EF Core Migrations are not
supported (use `EnsureCreatedAsync`); synchronous query/save APIs are not supported;
TPT/TPC inheritance is not supported; nested data must be modeled as owned types.

[2.0.0-beta.3]: https://github.com/couchbaselabs/couchbase-efcore-provider/releases/tag/2.0.0-beta.3
[2.0.0-beta.2]: https://github.com/couchbaselabs/couchbase-efcore-provider/releases/tag/2.0.0-beta.2
[2.0.0-beta.1]: https://github.com/couchbaselabs/couchbase-efcore-provider/releases/tag/2.0.0-beta.1
