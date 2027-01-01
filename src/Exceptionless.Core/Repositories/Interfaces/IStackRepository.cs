using Exceptionless.Core.Models;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface IStackRepository : IRepositoryOwnedByOrganizationAndProject<Stack>
{
    Task<Stack?> GetStackBySignatureHashAsync(string projectId, string signatureHash);

    /// <summary>
    /// Which of the signature hashes have a stack, in one search. A stack started in the last second may be missing.
    /// </summary>
    Task<IReadOnlySet<string>> GetExistingSignatureHashesAsync(string projectId, IReadOnlyCollection<string> signatureHashes);
    Task<FindResults<Stack>> GetIdsByQueryAsync(RepositoryQueryDescriptor<Stack> query, CommandOptionsDescriptor<Stack>? options = null);
    Task<FindResults<Stack>> GetExpiredSnoozedStatuses(DateTime utcNow, CommandOptionsDescriptor<Stack>? options = null);
    /// <summary>
    /// Marks the stack as regressed. When <paramref name="notificationPending"/> is true the regression came from an environment that
    /// does not notify and is reported by the first notifying occurrence.
    /// </summary>
    Task MarkAsRegressedAsync(Stack stack, bool notificationPending = false);

    /// <summary>
    /// Opens a stack that has the status of its <see cref="Stack.PreviousStackId"/>. Returns false when someone changed the
    /// status in the meantime.
    /// </summary>
    Task<bool> ReopenAsync(Stack stack);

    /// <summary>
    /// Atomically clears a pending notification. Returns true only for the single caller that should send it.
    /// </summary>
    Task<bool> TryClaimNotificationAsync(Stack stack, PendingStackNotification kind);

    /// <summary>
    /// Records that a notification is being sent right away instead of through a pending claim. Returns false if the notification
    /// was already sent for the stack's current cycle.
    /// </summary>
    Task<bool> TryReserveNotificationAsync(Stack stack, PendingStackNotification kind);

    /// <summary>
    /// Undoes a claim or reservation when the notification could not be queued, so the next occurrence sends it instead.
    /// </summary>
    Task ReleaseNotificationAsync(Stack stack, PendingStackNotification kind);

    /// <summary>
    /// Updates only the tags of the stack.
    /// </summary>
    Task UpdateTagsAsync(Stack stack);

    /// <summary>
    /// Writes the status, snooze, fix and pending notification state of the stacks without touching any other field, so counters that
    /// ingestion incremented since the stacks were read survive.
    /// </summary>
    Task UpdateStateAsync(IReadOnlyCollection<Stack> stacks);

    /// <summary>Soft deletes the stacks, changing only the deleted flag.</summary>
    Task SoftDeleteAsync(IReadOnlyCollection<Stack> stacks);

    /// <summary>Writes whether future occurrences of the stacks are critical, changing only that flag.</summary>
    Task UpdateCriticalAsync(IReadOnlyCollection<Stack> stacks);
    Task<bool> IncrementEventCounterAsync(string organizationId, string projectId, string stackId, DateTime minOccurrenceDateUtc, DateTime maxOccurrenceDateUtc, int count, bool sendNotifications = true);
    Task<bool> SetEventCounterAsync(string stackId, DateTime firstOccurrenceUtc, DateTime lastOccurrenceUtc, long totalOccurrences, bool sendNotifications = true);
    Task<FindResults<Stack>> GetStacksForCleanupAsync(string organizationId, DateTime cutoff);
    Task<FindResults<Stack>> GetSoftDeleted();
    Task<long> SoftDeleteByProjectIdAsync(string organizationId, string projectId);
}
