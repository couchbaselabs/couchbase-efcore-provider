// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Couchbase.EntityFrameworkCore.Internal;
using Couchbase.EntityFrameworkCore.Diagnostics.Internal;
using System.Collections;
using System.Data.Common;
using System.Text.Json;
using Couchbase.Query;
using Couchbase.EntityFrameworkCore.Infrastructure;
using Couchbase.EntityFrameworkCore.Metadata;
using Couchbase.EntityFrameworkCore.Storage.Internal;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Utils;
using Couchbase.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.Internal;
using Microsoft.EntityFrameworkCore.Storage;

namespace Couchbase.EntityFrameworkCore.Query.Internal;

public static class CouchbaseQueryEnumerable
{
    public static CouchbaseQueryEnumerable<T> Create<T>(
        RelationalQueryContext relationalQueryContext,
        RelationalCommandResolver relationalCommandResolver,
        IReadOnlyList<ReaderColumn?>? readerColumns,
        string[]? projectionAliases,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shaper,
        Type contextType,
        bool standAloneStateManager,
        bool isTracking,
        bool detailedErrorsEnabled,
        bool threadSafetyChecksEnabled,
        IBucketProvider bucketProvider,
        ICouchbaseDbContextOptionsBuilder couchbaseDbContextOptionsBuilder,
        string? consistentWithParameterName,
        QueryScanConsistency? scanConsistency)
        => new(
            relationalQueryContext,
            relationalCommandResolver,
            readerColumns,
            projectionAliases,
            shaper,
            contextType,
            standAloneStateManager,
            isTracking,
            detailedErrorsEnabled,
            threadSafetyChecksEnabled,
            bucketProvider,
            couchbaseDbContextOptionsBuilder,
            consistentWithParameterName,
            scanConsistency);
}

public class CouchbaseQueryEnumerable<T> : IEnumerable<T>, IAsyncEnumerable<T>, IRelationalQueryingEnumerable
{
    private readonly bool _threadSafetyChecksEnabled;
    private readonly bool _detailedErrorsEnabled;
    private readonly bool _standAloneStateManager;
    // True only for QueryTrackingBehavior.TrackAll — the only mode where CouchbaseCollectionSnapshot.Record
    // produces a snapshot that the interceptor can ever consume via ChangeTracker.Entries().
    private readonly bool _isTracking;
    private readonly IDiagnosticsLogger<DbLoggerCategory.Query> _queryLogger;
    private readonly Type _contextType;
    private readonly Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> _shaper;
    private readonly IReadOnlyList<ReaderColumn?>? _readerColumns;
    // Ordered SELECT projection aliases from SelectExpression.Projection — always available and
    // used as the authoritative column-name list for building the reader's ordinal→JSON index map.
    private readonly string[]? _projectionAliases;
    private readonly RelationalCommandResolver _relationalCommandResolver;
    private readonly RelationalQueryContext _relationalQueryContext;
    private readonly ICouchbaseDbContextOptionsBuilder _couchbaseDbContextOptionsBuilder;
    private readonly IBucketProvider _bucketProvider;
    private readonly DbContext _dbContext;
    // The generated query-parameter name holding a .ConsistentWith(...) MutationState, if this
    // compiled query used it -- see CouchbaseQueryHintAnnotationNames.ConsistentWith's doc comment.
    // Null for every query that doesn't call .ConsistentWith().
    private readonly string? _consistentWithParameterName;
    // The per-query scan consistency a .WithScanConsistency(...) call set, or null to use the
    // context-wide setting. A .ConsistentWith(...) MutationState, if any, still takes precedence.
    private readonly QueryScanConsistency? _scanConsistency;

    public CouchbaseQueryEnumerable(
        RelationalQueryContext relationalQueryContext,
        RelationalCommandResolver relationalCommandResolver,
        IReadOnlyList<ReaderColumn?>? readerColumns,
        string[]? projectionAliases,
        Func<QueryContext, DbDataReader, ResultContext, SingleQueryResultCoordinator, T> shaper,
        Type contextType,
        bool standAloneStateManager,
        bool isTracking,
        bool detailedErrorsEnabled,
        bool threadSafetyChecksEnabled,
        IBucketProvider bucketProvider,
        ICouchbaseDbContextOptionsBuilder couchbaseDbContextOptionsBuilder,
        string? consistentWithParameterName,
        QueryScanConsistency? scanConsistency = null)
    {
        _consistentWithParameterName = consistentWithParameterName;
        _scanConsistency = scanConsistency;
        _relationalQueryContext = relationalQueryContext;
        _relationalCommandResolver = relationalCommandResolver;
        _readerColumns = readerColumns;
        _projectionAliases = projectionAliases;
        _shaper = shaper;
        _contextType = contextType;
        _queryLogger = relationalQueryContext.QueryLogger;
        _standAloneStateManager = standAloneStateManager;
        _isTracking = isTracking;
        _detailedErrorsEnabled = detailedErrorsEnabled;
        _threadSafetyChecksEnabled = threadSafetyChecksEnabled;
        _couchbaseDbContextOptionsBuilder = couchbaseDbContextOptionsBuilder;
        _bucketProvider = bucketProvider;
        _dbContext = relationalQueryContext.Context;
    }

    /// <summary>Returns an enumerator that iterates through the collection.</summary>
    /// <returns>An enumerator that can be used to iterate through the collection.</returns>
    public IEnumerator<T> GetEnumerator()
    {
        _relationalQueryContext.QueryLogger.SyncNotSupported();
        return new BlockingAsyncEnumerator<T>(GetAsyncEnumerator());
    }

    /// <summary>Returns an enumerator that iterates through a collection.</summary>
    /// <returns>An <see cref="T:System.Collections.IEnumerator" /> object that can be used to iterate through the collection.</returns>
    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    /// <summary>Returns an enumerator that iterates asynchronously through the collection.</summary>
    /// <param name="cancellationToken">A <see cref="T:System.Threading.CancellationToken" /> that may be used to cancel the asynchronous iteration.</param>
    /// <returns>An enumerator that can be used to iterate asynchronously through the collection.</returns>
    public async IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = new CancellationToken())
    {
        using var dbCommand = CreateDbCommand();
        // Use CommandText directly — RelationalQueryStringFactory.Create() would prepend
        // per-parameter comment blocks (for debugging) before the SQL, but those comment
        // blocks are not part of the actual query and should not be sent to the server.
        // Using CommandText keeps the executed SQL identical to what ToQueryString() returns.
        var queryString = dbCommand.CommandText;
        var logger = (CouchbaseRelationalDiagnosticsCommandLogger)_relationalQueryContext.CommandLogger;
#if DEBUG
        logger.LogStatement(dbCommand, TimeSpan.Zero);
#endif
        var queryOptions = GetParameters(dbCommand);
        queryOptions.CancellationToken(cancellationToken);

        var bucket = await _bucketProvider.GetBucketAsync(_couchbaseDbContextOptionsBuilder.Bucket).ConfigureAwait(false);
        var cluster = bucket.Cluster;

        // Prefer projection aliases (always available from SelectExpression) over readerColumns names.
        // readerColumns can be null in EF Core 10 for certain query shapes.
        var columnNames = _projectionAliases ?? _readerColumns?.Select(rc => rc?.Name).ToArray();
        var queryResult = await cluster.QueryAsync<JsonElement>(queryString, queryOptions).ConfigureAwait(false);
        await using var reader = new CouchbaseDbDataReader<JsonElement>(queryResult, columnNames);

        _relationalQueryContext.InitializeStateManager(_standAloneStateManager);

        var coordinator = new SingleQueryResultCoordinator();


        // coordinator.HasNext carries a buffered row signal set by the shaper (collection navigation
        // case: shaper detects a new root key and buffers the current row for the next iteration).
        // Using "??" mirrors EF Core's SingleQueryingEnumerable pattern exactly.
        var hasNext = coordinator.HasNext ?? await reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        while (hasNext)
        {
            // Signal to shaper: a row is available and entity materialisation should begin.
            // For simple (non-navigation) queries the shaper leaves ResultReady = true.
            // For collection-navigation queries the shaper sets ResultReady = false while
            // accumulating related rows, and restores it to true when the root entity is complete.
            coordinator.ResultReady = true;
            coordinator.HasNext = null;

            var result = _shaper(_relationalQueryContext, reader, coordinator.ResultContext, coordinator);

            if (coordinator.ResultReady)
            {
                coordinator.ResultContext.Values = null;
                yield return result;
                hasNext = coordinator.HasNext ?? await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (coordinator.HasNext == true)
            {
                // Shaper buffered a row (detected new root key mid-stream); loop without reading.
                hasNext = true;
            }
            else
            {
                // Shaper needs more rows to complete the current entity (collection accumulation).
                hasNext = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (!hasNext)
                {
                    // EOF: signal the shaper to finalise the last pending root entity.
                    coordinator.HasNext = false;
                    coordinator.ResultReady = true;
                    var last = _shaper(_relationalQueryContext, reader, coordinator.ResultContext, coordinator);
                    coordinator.ResultContext.Values = null;
                    yield return last;
                    // hasNext is false so the outer while exits naturally.
                }
            }
        }
    }

    /// <summary>
    ///     <para>
    ///         Returns the SQL++ that would be sent to Couchbase for this query.
    ///     </para>
    ///     <para>
    ///         This method compiles the LINQ expression to SQL++ without opening a database
    ///         connection, so it can be used in unit tests and diagnostic tooling without
    ///         a live Couchbase server.
    ///     </para>
    ///     <para>
    ///         Warning: the returned string may not be suitable for direct execution;
    ///         it is intended only for debugging and logging.
    ///     </para>
    /// </summary>
    /// <returns>The SQL++ query string.</returns>
    public string ToQueryString()
    {
        // Resolve the compiled IRelationalCommand (SQL text + parameter descriptors) without
        // opening a database connection.  Reading CommandText is pure in-memory work —
        // no I/O occurs.  This matches EF Core's documented contract for ToQueryString().
        var relationalCommand = _relationalCommandResolver(_relationalQueryContext.Parameters);
        return relationalCommand.CommandText;
    }

    /// <summary>
    ///     This is an internal API that supports the Entity Framework Core infrastructure and not subject to
    ///     the same compatibility standards as public APIs. It may be changed or removed without notice in
    ///     any release. You should only use it directly in your code with extreme caution and knowing that
    ///     doing so can result in application failures when updating to a new Entity Framework Core release.
    /// </summary>
    public virtual DbCommand CreateDbCommand()
        => _relationalCommandResolver(_relationalQueryContext.Parameters)
            .CreateDbCommand(
                new RelationalCommandParameterObject(
                    _relationalQueryContext.Connection,
                    _relationalQueryContext.Parameters,
                    null,
                    _relationalQueryContext.Context,
                    null, CommandSource.LinqQuery),
                Guid.Empty,
                (DbCommandMethod)(-1));

    internal QueryOptions GetParameters(DbCommand command)
    {
        var queryOptions = new QueryOptions();

        // Rows are read as JsonElement; don't depend on the cluster's serializer for that.
        queryOptions.Serializer = CouchbaseResultRowSerializer.Instance;

        // A per-query WithScanConsistency overrides the context-wide default. A ConsistentWith
        // MutationState (applied below) is stricter and still wins for the query.
        queryOptions.ScanConsistency(CouchbaseQueryExecutionOptions.EffectiveScanConsistency(
            _scanConsistency, _couchbaseDbContextOptionsBuilder.ScanConsistency));
        foreach (CouchbaseParameter parameter in command.Parameters)
        {
            queryOptions.Parameter(parameter.ParameterName, parameter.Value!);
        }

        // .ConsistentWith(...)'s value is looked up fresh here, from THIS execution's
        // QueryContext.Parameters, rather than baked in at compile time -- see
        // CouchbaseQueryHintAnnotationNames.ConsistentWith's doc comment for why. Overrides the
        // ScanConsistency call above to AtPlus internally (the SDK's own QueryOptions.ConsistentWith
        // behavior) only when a non-null MutationState was actually supplied. ConsistentCountMarker
        // makes the same decision when it picks how a COUNT is sent; keep the two in step.
        if (_consistentWithParameterName != null
            && _relationalQueryContext.Parameters.TryGetValue(_consistentWithParameterName, out var consistentWithValue)
            && consistentWithValue is MutationState mutationState)
        {
            queryOptions.ConsistentWith(mutationState);
        }

        return queryOptions;
    }
}
