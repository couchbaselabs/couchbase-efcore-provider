using System.Collections;
using Couchbase.EntityFrameworkCore.Diagnostics.Internal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Infrastructure;
using Couchbase.EntityFrameworkCore.Internal;
using Couchbase.EntityFrameworkCore.Metadata;
using Couchbase.EntityFrameworkCore.Utils;
using Couchbase.EntityFrameworkCore.ValueGeneration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using Database = Microsoft.EntityFrameworkCore.Storage.Database;

namespace Couchbase.EntityFrameworkCore.Storage.Internal;

public class CouchbaseDatabaseWrapper : Database
{
    private readonly ICouchbaseClientWrapper _couchbaseClient;
    private readonly IRelationalConnection _relationalConnection;
    private readonly JsonNamingPolicy? _fieldNamingPolicy;
    private readonly CouchbaseDocumentKeyFormat _documentKeyFormat;
    private readonly char _documentKeyDelimiter;
    private readonly CouchbaseMutationStateTracker _mutationStateTracker;
    private readonly string _bucket;
    private readonly string _scope;

    public CouchbaseDatabaseWrapper(
        DatabaseDependencies dependencies,
        ICouchbaseClientWrapper couchbaseClient,
        IRelationalConnection relationalConnection,
        ICouchbaseDbContextOptionsBuilder couchbaseDbContextOptionsBuilder,
        CouchbaseMutationStateTracker mutationStateTracker)
        : base(dependencies)
    {
        _couchbaseClient = couchbaseClient ?? throw new ArgumentNullException(nameof(couchbaseClient));
        _relationalConnection = relationalConnection ?? throw new ArgumentNullException(nameof(relationalConnection));
        _fieldNamingPolicy = couchbaseDbContextOptionsBuilder.FieldNamingPolicy;
        _documentKeyFormat = couchbaseDbContextOptionsBuilder.DocumentKeyFormat;
        _documentKeyDelimiter = couchbaseDbContextOptionsBuilder.DocumentKeyDelimiter;
        _bucket = couchbaseDbContextOptionsBuilder.Bucket;
        _scope = couchbaseDbContextOptionsBuilder.Scope;
        _mutationStateTracker = mutationStateTracker ?? throw new ArgumentNullException(nameof(mutationStateTracker));
    }

    private string GetDocumentKey(IEntityType entityType, IUpdateEntry updateEntry, object entity)
        => GetDocumentKey(_documentKeyFormat, _documentKeyDelimiter, entityType, updateEntry, entity);

    /// <summary>
    /// The document key for an entry, in <paramref name="format"/>. The values come from the update
    /// entry, which has store-generated values (such as sequence values) before EF Core copies them
    /// to the entity object.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key is empty, which Couchbase does not allow.</exception>
    internal static string GetDocumentKey(
        CouchbaseDocumentKeyFormat format,
        char delimiter,
        IEntityType entityType,
        IUpdateEntry updateEntry,
        object entity)
    {
        var documentKey = format == CouchbaseDocumentKeyFormat.V2
            ? CouchbaseDocumentKeyBuilder.BuildV2(entityType, updateEntry, delimiter)
            : entityType.GetLegacyPrimaryKey(entity, updateEntry);

        return documentKey.Length > 0
            ? documentKey
            : throw new InvalidOperationException(
                $"The document key for entity type '{entityType.DisplayName()}' is empty, and Couchbase does not " +
                "allow an empty document id. Give the key property a non-empty value.");
    }

    public override int SaveChanges(IList<IUpdateEntry> entries)
    {
        return SyncIo.Run(
            _relationalConnection.Context.GetService<IDiagnosticsLogger<DbLoggerCategory.Update>>().SyncNotSupported,
            static state => state.self.SaveChangesAsync(state.entries),
            (self: this, entries));
    }

    public override async Task<int> SaveChangesAsync(IList<IUpdateEntry> entries, CancellationToken cancellationToken = new())
    {
        // Before any document is built: a dependent's foreign key gets its principal's value.
        await GenerateSequenceValuesAsync(entries, cancellationToken).ConfigureAwait(false);

        var transaction = GetCurrentTransaction();

        var pendingWrites = PlanWrites(entries, cancellationToken);

        return await ExecutePendingWritesAsync(pendingWrites, transaction, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds, without sending, one write per added, modified or deleted entity and one upsert of
    /// each unchanged owner whose owned entity changed.
    /// </summary>
    internal IReadOnlyList<PendingWrite> PlanWrites(IList<IUpdateEntry> entries, CancellationToken cancellationToken = default)
    {
        // Owned entries whose owner must be written in the second pass.
        var deferredOwnedEntries = new List<IUpdateEntry>();
        // Writes are collected first (building the document is CPU-only) and dispatched together at
        // the end, so the non-transactional path can run independent writes concurrently instead of
        // one blocking round-trip per changed entity.
        var pendingWrites = new List<PendingWrite>();

        foreach (var updateEntry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var entityEntry = updateEntry.ToEntityEntry();
            var entity = entityEntry.Entity;
            var entityType = updateEntry.EntityType;

            if (entityType.IsOwned())
            {
                // Owned data is part of its aggregate root's document. An added, modified or deleted
                // owned entity rewrites its root: the main pass writes a root that changed itself, and
                // the second pass a root that did not.
                if (updateEntry.EntityState is not (EntityState.Unchanged or EntityState.Detached))
                    deferredOwnedEntries.Add(updateEntry);
                continue;
            }

            var primaryKey = GetDocumentKey(entityType, updateEntry, entity);
            var keyspace = entityType.GetCollectionName()
                ?? throw new InvalidOperationException(
                    $"Entity type '{entityType.ClrType.Name}' has no mapped table name. " +
                    "Ensure the entity is mapped to a Couchbase collection via ToCouchbaseCollection().");

            var casProperty = GetCasProperty(entityType);

            switch (updateEntry.EntityState)
            {
                case EntityState.Detached:
                case EntityState.Unchanged:
                    // Not written here; the owner pass writes an unchanged owner whose owned entity changed.
                    break;

                case EntityState.Deleted:
                    pendingWrites.Add(new PendingWrite(CouchbaseWriteKind.Delete, primaryKey, keyspace, null,
                        updateEntry, null, GetCasCheckValue(casProperty, updateEntry)));
                    break;

                case EntityState.Modified:
                    pendingWrites.Add(new PendingWrite(CouchbaseWriteKind.Upsert, primaryKey, keyspace,
                        HydrateObjectFromEntity(updateEntry),
                        updateEntry, casProperty, GetCasCheckValue(casProperty, updateEntry)));
                    break;

                case EntityState.Added:
                    pendingWrites.Add(new PendingWrite(CouchbaseWriteKind.Insert, primaryKey, keyspace,
                        HydrateObjectFromEntity(updateEntry),
                        updateEntry, casProperty, null));
                    break;

                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        // Second pass: for each owned entry with a state change, write its owner document. This
        // removes the need for callers to set ctx.Entry(owner).State = EntityState.Modified after
        // changing an owned navigation. The main pass writes every added, modified or deleted owner,
        // so only an unchanged owner is written here, once however many of its owned entries changed.
        var writtenOwners = new HashSet<InternalEntityEntry>(ReferenceEqualityComparer.Instance);
        foreach (var ownedEntry in deferredOwnedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ownerEntry = FindRootOwner((InternalEntityEntry)ownedEntry);
            if (ownerEntry is not { EntityState: EntityState.Unchanged } || !writtenOwners.Add(ownerEntry))
                continue;

            var ownerEntityType = ownerEntry.EntityType;
            var ownerPrimaryKey = GetDocumentKey(ownerEntityType, ownerEntry, ownerEntry.Entity);
            var ownerKeyspace = ownerEntityType.GetCollectionName()
                ?? throw new InvalidOperationException(
                    $"Owner entity type '{ownerEntityType.ClrType.Name}' has no mapped table name. " +
                    "Ensure the entity is mapped to a Couchbase collection via ToCouchbaseCollection().");

            var ownerDocument = HydrateObjectFromEntity(ownerEntry);
            var ownerCasProperty = GetCasProperty(ownerEntityType);
            pendingWrites.Add(new PendingWrite(CouchbaseWriteKind.Upsert, ownerPrimaryKey, ownerKeyspace, ownerDocument,
                ownerEntry, ownerCasProperty, GetCasCheckValue(ownerCasProperty, ownerEntry)));
        }

        return pendingWrites;
    }

    /// <summary>
    /// The non-owned entity that owns <paramref name="entry"/>, through any number of owned levels
    /// (e.g. ContactTag to ContactMethod to Customer), or null if an owner is not tracked.
    /// </summary>
    private static InternalEntityEntry? FindRootOwner(InternalEntityEntry entry)
    {
        var current = entry;
        while (current.EntityType.FindOwnership() is { } ownership)
        {
            var principal = current.StateManager.FindPrincipal(current, ownership);
            if (principal == null) return null;
            if (!principal.EntityType.IsOwned()) return principal;
            current = principal;
        }

        return null;
    }

    /// <summary>
    /// Gives every added entry whose key uses a Couchbase sequence its value from the sequence, as
    /// a store-generated value, like an identity column: EF Core's checks before the save see the
    /// temporary value, the dependents' foreign keys get the new value, and a failed save discards
    /// it. Fetches all the values each sequence needs in one query. A key the application set
    /// itself (not temporary and not the CLR default) is kept.
    /// </summary>
    private async Task GenerateSequenceValuesAsync(IList<IUpdateEntry> entries, CancellationToken cancellationToken)
    {
        // Grouped by location only: the options only feed the error message for a missing
        // sequence (its CREATE SEQUENCE statement), so they come from the group's first property.
        Dictionary<CouchbaseSequenceLocation, (CouchbaseSequenceOptions Options, List<(IUpdateEntry, IProperty)> Keys)>? groups = null;

        foreach (var entry in entries)
        {
            if (entry.EntityState != EntityState.Added)
            {
                continue;
            }

            foreach (var property in entry.EntityType.GetProperties())
            {
                if (property.FindAnnotation(CouchbaseValueGeneratorSelector.SequenceNameAnnotation) is null
                    || (!entry.HasTemporaryValue(property) && !IsClrDefault(entry.GetCurrentValue(property), property.ClrType)))
                {
                    continue;
                }

                var location = CouchbaseSequenceLocation.Find(property, _bucket, _scope)!.Value;
                groups ??= [];
                if (!groups.TryGetValue(location, out var group))
                {
                    var options = property.FindAnnotation(CouchbaseValueGeneratorSelector.SequenceOptionsAnnotation)?.Value
                        as CouchbaseSequenceOptions ?? CouchbaseSequenceOptions.Default;
                    groups[location] = group = (options, []);
                }

                group.Keys.Add((entry, property));
            }
        }

        if (groups is null)
        {
            return;
        }

        foreach (var (location, (options, keys)) in groups)
        {
            var values = await CouchbaseSequenceBatch
                .NextValuesAsync(_relationalConnection.Context, location, options, keys.Count, cancellationToken)
                .ConfigureAwait(false);

            for (var i = 0; i < keys.Count; i++)
            {
                var (entry, property) = keys[i];
                var clrType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                entry.SetStoreGeneratedValue(property, Convert.ChangeType(values[i], clrType));
            }
        }
    }

    private static bool IsClrDefault(object? value, Type clrType)
        => value is null || (clrType.IsValueType && value.Equals(Activator.CreateInstance(clrType)));

    // A [CouchbaseMeta(Cas)]-annotated property, refreshed with the resulting CAS after every
    // successful insert/update regardless of whether it's also a concurrency token (harmless and
    // keeps the property useful for inspection even without concurrency enforcement).
    private static IProperty? GetCasProperty(IEntityType entityType)
        => entityType.GetProperties().FirstOrDefault(p =>
            p.FindAnnotation(CouchbaseMetaAnnotationNames.MetaField)?.Value as string == nameof(CouchbaseMetaField.Cas));

    // Only pass a CAS as an input check (enforcing optimistic concurrency) when the property is
    // ALSO marked .IsConcurrencyToken() -- required together deliberately, so adding
    // [CouchbaseMeta(Cas)] alone never silently starts throwing DbUpdateConcurrencyException.
    //
    // Uses GetOriginalValue, not GetCurrentValue: EF Core's documented DbUpdateConcurrencyException
    // resolution pattern is `entry.OriginalValues.SetValues(databaseValues)` before retrying
    // SaveChanges -- that call updates OriginalValues only, never CurrentValues. Reading
    // GetCurrentValue here would keep sending the stale, already-rejected CAS on every retry (an
    // infinite failure loop) even though the app followed EF Core's own recommended pattern
    // exactly. OriginalValues is also the semantically correct source for a concurrency check
    // regardless: it represents "what this entry believes is currently in the database," which is
    // exactly the value Couchbase's compare-and-swap needs to test against.
    private static ulong? GetCasCheckValue(IProperty? casProperty, IUpdateEntry updateEntry)
        => casProperty is { IsConcurrencyToken: true }
            ? (ulong)updateEntry.GetOriginalValue(casProperty)!
            : null;

    internal enum CouchbaseWriteKind { Insert, Upsert, Delete }

    internal readonly record struct PendingWrite(
        CouchbaseWriteKind Kind, string Key, string Keyspace, object? Document,
        IUpdateEntry? UpdateEntry, IProperty? CasProperty, ulong? Cas);

    // Upper bound on concurrent KV writes for a single SaveChanges so a very large change set
    // doesn't flood the SDK's connection pool. KV ops are I/O-bound, so this is well above core count.
    private const int MaxWriteConcurrency = 32;

    /// <summary>
    /// Dispatches the collected writes. Transactional writes are enqueued sequentially (single,
    /// ordered transaction); non-transactional writes target independent documents and are run
    /// concurrently (bounded) — Couchbase KV throughput is round-trip-bound, so serial awaits would
    /// make SaveChanges latency scale with the number of changed entities.
    /// </summary>
    private async Task<int> ExecutePendingWritesAsync(
        IReadOnlyList<PendingWrite> pendingWrites,
        CouchbaseDbTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (pendingWrites.Count == 0)
        {
            return 0;
        }

        if (transaction != null)
        {
            var transactionalCount = 0;
            foreach (var write in pendingWrites)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (write.Kind)
                {
                    case CouchbaseWriteKind.Delete:
                        await _couchbaseClient.EnqueueTransactionalRemove(transaction, write.Key, write.Keyspace, cancellationToken).ConfigureAwait(false);
                        break;
                    case CouchbaseWriteKind.Upsert:
                        await _couchbaseClient.EnqueueTransactionalUpsert(transaction, write.Key, write.Keyspace, write.Document!, cancellationToken).ConfigureAwait(false);
                        break;
                    case CouchbaseWriteKind.Insert:
                        await _couchbaseClient.EnqueueTransactionalInsert(transaction, write.Key, write.Keyspace, write.Document!, cancellationToken).ConfigureAwait(false);
                        break;
                }
                transactionalCount++;
            }
            return transactionalCount;
        }

        // Non-atomic by design: like the original serial path, a non-transactional SaveChanges is
        // best-effort and may partially apply if a write fails. Because writes run concurrently, the
        // failure leaves a bounded, nondeterministic subset written (up to MaxWriteConcurrency
        // in-flight) rather than a deterministic prefix — Parallel.ForEachAsync stops scheduling new
        // writes on the first exception, but in-flight writes have already been sent. Use a Couchbase
        // transaction (the sequential branch above) when all-or-nothing semantics are required.
        // The external CancellationToken is honored both at the scheduling level (via ParallelOptions)
        // and per write (passed to each KV call). We pass the external token deliberately, not the
        // loop's combined token, so a sibling write's failure does not cancel in-flight writes — that
        // keeps the surfaced exception the original DbUpdateException rather than a cancellation.
        var successCount = 0;
        await Parallel.ForEachAsync(
            pendingWrites,
            new ParallelOptions { MaxDegreeOfParallelism = MaxWriteConcurrency, CancellationToken = cancellationToken },
            async (write, _) =>
            {
                try
                {
                    switch (write.Kind)
                    {
                        case CouchbaseWriteKind.Delete:
                            await _couchbaseClient.DeleteDocument(write.Key, write.Keyspace, write.Cas, cancellationToken).ConfigureAwait(false);
                            break;

                        case CouchbaseWriteKind.Upsert:
                        {
                            var result = await _couchbaseClient.UpdateDocument(write.Key, write.Keyspace, write.Document!, write.Cas, cancellationToken).ConfigureAwait(false);
                            RefreshCasProperty(write, result.Cas);
                            _mutationStateTracker.Add(result);
                            break;
                        }

                        case CouchbaseWriteKind.Insert:
                        {
                            var result = await _couchbaseClient.CreateDocument(write.Key, write.Keyspace, write.Document!, cancellationToken).ConfigureAwait(false);
                            RefreshCasProperty(write, result.Cas);
                            _mutationStateTracker.Add(result);
                            break;
                        }
                    }
                }
                catch (Couchbase.Core.Exceptions.CasMismatchException ex)
                {
                    // Translated to EF Core's own concurrency-conflict exception -- the same type
                    // applications already catch/retry against for any other provider, so CAS
                    // concurrency support needs no new app-facing exception-handling API.
                    throw new DbUpdateConcurrencyException(
                        $"The document '{write.Key}' in keyspace '{write.Keyspace}' was modified or " +
                        "deleted by another process since it was read (CAS mismatch).",
                        ex,
                        write.UpdateEntry != null ? [write.UpdateEntry] : []);
                }

                Interlocked.Increment(ref successCount);
            }).ConfigureAwait(false);
        return successCount;
    }

    // Writes the fresh, post-write CAS back onto the tracked entry so a subsequent SaveChanges
    // against the same entity has the correct up-to-date value to check against -- mirrors how
    // any other database-generated value (e.g. an identity column) is reflected back after a save.
    private static void RefreshCasProperty(PendingWrite write, ulong newCas)
    {
        if (write.CasProperty != null && write.UpdateEntry != null)
        {
            write.UpdateEntry.SetStoreGeneratedValue(write.CasProperty, newCas, setModified: false);
        }
    }

    private CouchbaseDbTransaction? GetCurrentTransaction()
    {
        if (_relationalConnection is CouchbaseRelationalConnection couchbaseRelationalConnection)
        {
            return couchbaseRelationalConnection.CouchbaseTransaction;
        }
        return null;
    }

    // A [CouchbaseMeta]/HasCouchbaseMeta-annotated property (e.g. Cas, sourced from META()) has no
    // document-body field at all -- it must never be written, regardless of whether it happens to
    // be a shadow property or a real CLR property (the documented usage is a real property, e.g.
    // `public ulong Cas { get; set; }`, so IsShadowProperty() alone would not catch it).
    /// <summary>
    /// Writes each complex property of the entity as a nested object under its container field (a
    /// complex collection as an array), the field the query path reads (<c>`d`.`Address`</c>) and
    /// filters on (<c>`d`.`Address`.`City`</c>).
    /// </summary>
    internal static void AddComplexProperties(
        Dictionary<string, object?> doc, IEntityType entityType, IUpdateEntry updateEntry)
    {
        foreach (var complexProperty in entityType.GetComplexProperties())
        {
            var container = CouchbaseJsonFieldNames.GetFieldName(complexProperty.ComplexType);
            doc[container] = SerializeComplexValue(complexProperty, updateEntry.GetCurrentValue(complexProperty));
        }
    }

    private static JsonNode? SerializeComplexValue(IComplexProperty complexProperty, object? value)
    {
        if (value == null)
        {
            return null;
        }

        if (complexProperty.IsCollection)
        {
            var items = new JsonArray();
            foreach (var item in (IEnumerable)value)
            {
                items.Add(item == null ? null : SerializeComplexObject(complexProperty.ComplexType, item));
            }

            return items;
        }

        return SerializeComplexObject(complexProperty.ComplexType, value);
    }

    /// <summary>
    /// One complex object as JSON. Each value is written by the property's EF Core JSON
    /// reader/writer, the same one the query path reads it back with, so value converters and
    /// formats round-trip; the field names are the model's JSON property names.
    /// </summary>
    private static JsonObject SerializeComplexObject(IComplexType complexType, object instance)
    {
        var obj = new JsonObject();
        foreach (var property in complexType.GetProperties())
        {
            if (property.IsShadowProperty())
            {
                continue;
            }

            var value = property.GetGetter().GetClrValue(instance);
            obj[property.GetJsonPropertyName() ?? property.Name] = SerializeScalar(property, value);
        }

        foreach (var nested in complexType.GetComplexProperties())
        {
            var value = nested.GetGetter().GetClrValue(instance);
            obj[nested.GetJsonPropertyName() ?? nested.Name] = SerializeComplexValue(nested, value);
        }

        return obj;
    }

    private static JsonNode? SerializeScalar(IProperty property, object? value)
    {
        if (value == null)
        {
            return null;
        }

        var readerWriter = property.GetJsonValueReaderWriter() ?? property.GetTypeMapping().JsonValueReaderWriter;
        if (readerWriter != null)
        {
            return JsonNode.Parse(readerWriter.ToJsonString(value));
        }

        return JsonSerializer.SerializeToNode(ApplyConverter(property, value));
    }

    private static bool IsMetaBacked(IProperty property)
        => property.FindAnnotation(CouchbaseMetaAnnotationNames.MetaField) != null;

    /// <summary>
    /// The document of an entity that is not owned: its properties by column name (shadow properties
    /// included: the TPH discriminator, scalar shadow properties and shadow foreign keys are all real
    /// data that the query path reads back), then its complex properties and owned navigations as
    /// nested JSON. Only META()-backed properties have no field in the document body.
    /// </summary>
    internal static object HydrateObjectFromEntity(IUpdateEntry updateEntry)
    {
        var entityType = updateEntry.EntityType;
        var doc = new Dictionary<string, object?>();
        foreach (var property in entityType.GetProperties())
        {
            if (IsMetaBacked(property)) continue;
            doc[property.GetColumnName()] = ApplyConverter(property, updateEntry.GetCurrentValue(property));
        }

        AddComplexProperties(doc, entityType, updateEntry);
        AddOwnedNavigations(doc, entityType, updateEntry);
        return doc;
    }

    /// <summary>
    /// Writes each owned navigation of a root entity as nested JSON, from the change tracker's
    /// entries, the way EF Core's update pipeline writes a JSON column: no CLR getter runs (so no lazy
    /// loader starts in the middle of a save), and an owned collection item gets its ordinal key from
    /// its position.
    /// </summary>
    internal static void AddOwnedNavigations(Dictionary<string, object?> doc, IEntityType entityType, IUpdateEntry updateEntry)
    {
        foreach (var navigation in entityType.GetNavigations())
        {
            if (!navigation.ForeignKey.IsOwnership || navigation.IsOnDependent)
            {
                continue;
            }

            var entry = (InternalEntityEntry)updateEntry;
            doc[CouchbaseJsonFieldNames.GetFieldName(navigation.TargetEntityType)]
                = SerializeOwnedValue(entry, navigation, entry.GetCurrentValue(navigation));
        }
    }

    private static JsonNode? SerializeOwnedValue(InternalEntityEntry parentEntry, INavigation navigation, object? value)
    {
        if (value == null)
        {
            return null;
        }

        if (!navigation.IsCollection)
        {
            return SerializeOwnedObject(parentEntry, navigation.TargetEntityType, value, ordinal: null);
        }

        var array = new JsonArray();
        var ordinal = 0;
        foreach (var item in (IEnumerable)value)
        {
            array.Add(SerializeOwnedObject(parentEntry, navigation.TargetEntityType, item, ordinal++));
        }

        return array;
    }

    private static JsonObject SerializeOwnedObject(InternalEntityEntry parentEntry, IEntityType entityType, object value, int? ordinal)
    {
        var entry = parentEntry.StateManager.TryGetEntry(value, entityType)
            ?? throw new InvalidOperationException(
                $"The owned '{entityType.DisplayName()}' of a '{parentEntry.EntityType.DisplayName()}' being saved is not tracked.");

        var obj = new JsonObject();
        foreach (var property in entityType.GetProperties())
        {
            if (property.IsKey())
            {
                // Keys of owned data are not stored: the owner's key is the document's, and a
                // collection item's ordinal key is its position, which it gets here.
                if (ordinal != null && property.IsOrdinalKeyProperty())
                {
                    entry.SetStoreGeneratedValue(property, ordinal.Value + 1, setModified: false);
                }

                continue;
            }

            obj[property.GetJsonPropertyName() ?? property.Name] = SerializeScalar(property, entry.GetCurrentValue(property));
        }

        foreach (var complexProperty in entityType.GetComplexProperties())
        {
            obj[complexProperty.GetJsonPropertyName() ?? complexProperty.Name]
                = SerializeComplexValue(complexProperty, entry.GetCurrentValue(complexProperty));
        }

        foreach (var navigation in entityType.GetNavigations())
        {
            if (navigation.IsOnDependent)
            {
                continue;
            }

            obj[navigation.TargetEntityType.GetJsonPropertyName() ?? navigation.Name]
                = SerializeOwnedValue(entry, navigation, entry.GetCurrentValue(navigation));
        }

        return obj;
    }

    /// <summary>
    /// Applies the EF Core value converter (<c>HasConversion</c>) for a property to produce
    /// the provider/storage representation before writing to Couchbase.  When no converter
    /// is configured the raw model-side value is returned unchanged.
    /// </summary>
    internal static object? ApplyConverter(IProperty property, object? rawValue)
    {
        var explicitConverter = property.GetValueConverter();
        if (explicitConverter is null && property.GetElementType() is not null)
        {
            // Scalar "primitive collection" properties (List<T>/T[], not OwnsMany) get an
            // automatic CollectionToJsonStringConverter from EF Core's type-mapping source
            // unless a provider declares native array storage support -- correct for a
            // relational text column, but Couchbase documents are already JSON, so applying it
            // here would double-encode the array as a quoted JSON string instead of a native
            // array field. Skip it and let the raw CLR collection flow through to the
            // document's own JSON serialization, which already writes it as a real array (see
            // CouchbaseArrayIndexExpression/TranslatePrimitiveCollection, which assume exactly
            // this on the read side).
            return rawValue;
        }

        var converter = explicitConverter ?? property.FindTypeMapping()?.Converter;
        // Always call the converter if one is present, even for null rawValue, because a
        // converter with ConvertsNulls=true may map null to a non-null provider value.
        return converter is not null && (rawValue is not null || converter.ConvertsNulls)
            ? converter.ConvertToProvider(rawValue)
            : rawValue;
    }

}


/* ************************************************************
 *
 *    @author Couchbase <info@couchbase.com>
 *    @copyright 2025 Couchbase, Inc.
 *
 *    Licensed under the Apache License, Version 2.0 (the "License");
 *    you may not use this file except in compliance with the License.
 *    You may obtain a copy of the License at
 *
 *        http://www.apache.org/licenses/LICENSE-2.0
 *
 *    Unless required by applicable law or agreed to in writing, software
 *    distributed under the License is distributed on an "AS IS" BASIS,
 *    WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 *    See the License for the specific language governing permissions and
 *    limitations under the License.
 *
 * ************************************************************/
