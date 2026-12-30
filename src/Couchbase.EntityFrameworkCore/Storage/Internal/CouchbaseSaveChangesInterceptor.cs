using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Couchbase.EntityFrameworkCore.Extensions;
using Couchbase.EntityFrameworkCore.Query.Internal;
using Couchbase.EntityFrameworkCore.ValueGeneration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.ValueGeneration;

namespace Couchbase.EntityFrameworkCore.Storage.Internal;

/// <summary>
/// Interceptor that records, per <c>SaveChanges</c> call, the entity states that were saved while a
/// Couchbase transaction is active.
/// </summary>
/// <remarks>
/// Within the transaction each save leaves its entities in the state EF Core gives them (accepted),
/// so a later <c>SaveChanges</c> only sends new changes instead of re-queuing earlier work. The
/// recorded batches are used to put entities back to their pending state when that work is not
/// persisted — a failed commit, a rollback, a transaction disposed without committing, or a
/// rollback to a savepoint — so the change tracker never claims something was saved that wasn't.
///
/// This interceptor uses a ConditionalWeakTable to store per-DbContext state, making it safe to share
/// a single interceptor instance across multiple DbContext instances (as happens with cached DbContextOptions).
/// </remarks>
public class CouchbaseSaveChangesInterceptor : SaveChangesInterceptor
{
    // Per-DbContext state, keyed by the DbContext instance.
    // ConditionalWeakTable automatically removes entries when the DbContext is garbage collected.
    private static readonly ConditionalWeakTable<DbContext, ContextTrackingState> _contextStates = new();

    /// <summary>
    /// Signals that a transaction has started and saves should be recorded for the given context.
    /// </summary>
    internal static void BeginTracking(DbContext context)
    {
        var state = _contextStates.GetOrCreateValue(context);
        state.IsTransactionActive = true;
        state.Batches.Clear();
        state.PendingBatch = null;
    }

    /// <summary>
    /// Signals that a transaction has ended and tracking should stop for the given context.
    /// </summary>
    internal static void EndTracking(DbContext context)
    {
        if (_contextStates.TryGetValue(context, out var state))
        {
            state.IsTransactionActive = false;
            state.Batches.Clear();
            state.PendingBatch = null;
        }
    }

    /// <summary>
    /// The number of saves recorded so far in the active transaction. A savepoint remembers this so
    /// rolling back to it can restore exactly the saves made after it.
    /// </summary>
    internal static int BatchCount(DbContext context)
        => _contextStates.TryGetValue(context, out var state) ? state.Batches.Count : 0;

    /// <summary>
    /// The transaction committed: the entities were already accepted as each save completed, so
    /// there is nothing to restore — just stop remembering them.
    /// </summary>
    internal static void AcceptTrackedChanges(DbContext context)
    {
        if (_contextStates.TryGetValue(context, out var state))
        {
            state.Batches.Clear();
        }
    }

    /// <summary>
    /// Puts the entities of every save from <paramref name="firstBatchToRestore"/> onwards back to
    /// the state they had before that save (Added/Modified/Deleted — "pending"), newest save first
    /// so an entity saved more than once ends up in the state it had before its earliest restored
    /// save. Used when that work was not persisted, leaving the tracker as it would be after a
    /// failed <c>SaveChanges</c>.
    /// </summary>
    internal static void RestoreTrackedChanges(DbContext context, int firstBatchToRestore = 0)
    {
        if (!_contextStates.TryGetValue(context, out var state))
        {
            return;
        }

        for (var i = state.Batches.Count - 1; i >= firstBatchToRestore; i--)
        {
            RestoreEntityStates(context, state.Batches[i]);
            state.Batches.RemoveAt(i);
        }
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {

        if (eventData.Context != null)
        {
            if (IsTransactionActive(eventData.Context))
            {
                CaptureEntityStates(eventData.Context);
            }
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        if (eventData.Context != null)
        {
            if (IsTransactionActive(eventData.Context))
            {
                CaptureEntityStates(eventData.Context);
            }
        }

        return base.SavingChanges(eventData, result);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context != null)
        {
            if (IsTransactionActive(eventData.Context))
            {
                CompleteBatch(eventData.Context);
            }
        }

        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override int SavedChanges(
        SaveChangesCompletedEventData eventData,
        int result)
    {
        if (eventData.Context != null)
        {
            if (IsTransactionActive(eventData.Context))
            {
                CompleteBatch(eventData.Context);
            }
        }

        return base.SavedChanges(eventData, result);
    }

    private static bool IsTransactionActive(DbContext context)
    {
        return _contextStates.TryGetValue(context, out var state) && state.IsTransactionActive;
    }

    // Records what is about to be saved as a pending batch. It only becomes a recorded batch once
    // the save completes (CompleteBatch); a save that throws never reaches SavedChanges, and EF
    // leaves those entities pending itself.
    private static void CaptureEntityStates(DbContext context)
    {
        var state = _contextStates.GetOrCreateValue(context);
        var batch = new List<TrackedEntityState>();

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            {
                batch.Add(new TrackedEntityState
                {
                    Entity = entry.Entity,
                    OriginalState = entry.State,
                    OriginalValues = entry.State == EntityState.Modified
                        ? CaptureOriginalValues(entry)
                        : null
                });
            }
        }

        state.PendingBatch = batch;
    }

    private static void CompleteBatch(DbContext context)
    {
        if (_contextStates.TryGetValue(context, out var state) && state.PendingBatch is { } batch)
        {
            state.PendingBatch = null;
            if (batch.Count > 0)
            {
                state.Batches.Add(batch);
            }
        }
    }

    private static void RestoreEntityStates(DbContext context, List<TrackedEntityState> batch)
    {
        foreach (var tracked in batch)
        {
            var entry = context.Entry(tracked.Entity);

            switch (tracked.OriginalState)
            {
                case EntityState.Added:
                    entry.State = EntityState.Added;
                    break;

                case EntityState.Modified:
                    entry.State = EntityState.Modified;
                    if (tracked.OriginalValues != null)
                    {
                        foreach (var (propertyName, value) in tracked.OriginalValues)
                        {
                            entry.OriginalValues[propertyName] = value;
                        }
                    }
                    break;

                case EntityState.Deleted:
                    if (entry.State == EntityState.Detached)
                    {
                        context.Attach(tracked.Entity);
                    }
                    entry.State = EntityState.Deleted;
                    break;
            }
        }
    }

    private static Dictionary<string, object?> CaptureOriginalValues(EntityEntry entry)
    {
        var values = new Dictionary<string, object?>();
        foreach (var property in entry.OriginalValues.Properties)
        {
            values[property.Name] = entry.OriginalValues[property];
        }
        return values;
    }

    /// <summary>
    /// Per-DbContext tracking state.
    /// </summary>
    private class ContextTrackingState
    {
        public bool IsTransactionActive { get; set; }

        // One entry per completed SaveChanges in the active transaction, oldest first.
        public List<List<TrackedEntityState>> Batches { get; } = new();

        // The SaveChanges currently in flight; becomes a Batch when it completes.
        public List<TrackedEntityState>? PendingBatch { get; set; }
    }

    internal class TrackedEntityState
    {
        public required object Entity { get; init; }
        public required EntityState OriginalState { get; init; }
        public Dictionary<string, object?>? OriginalValues { get; init; }
    }
}
