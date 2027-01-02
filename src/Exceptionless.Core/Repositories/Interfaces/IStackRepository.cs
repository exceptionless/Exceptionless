using Exceptionless.Core.Models;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface IStackRepository : IRepositoryOwnedByOrganizationAndProject<Stack>
{
    /// <summary>The stack whose own signature or one of whose <see cref="Stack.SignatureAliases"/> is the hash.</summary>
    Task<Stack?> GetStackBySignatureHashAsync(string projectId, string signatureHash);

    /// <summary>Which of the signature hashes have a stack, in one search.</summary>
    Task<IReadOnlySet<string>> GetExistingSignatureHashesAsync(string projectId, IReadOnlyCollection<string> signatureHashes);
    Task<FindResults<Stack>> GetIdsByQueryAsync(RepositoryQueryDescriptor<Stack> query, CommandOptionsDescriptor<Stack>? options = null);
    Task<FindResults<Stack>> GetExpiredSnoozedStatuses(DateTime utcNow, CommandOptionsDescriptor<Stack>? options = null);
    /// <summary>
    /// Marks the stack as regressed. When <paramref name="notificationPending"/> is true the regression came from an environment that
    /// does not notify and is reported by the first notifying occurrence.
    /// </summary>
    Task MarkAsRegressedAsync(Stack stack, bool notificationPending = false);

    /// <summary>
    /// Adds a signature to the stack, so its future events go there too. Returns false when the stack no longer exists.
    /// </summary>
    /// <param name="stack">The stack.</param>
    /// <param name="signatureHash">The signature to add.</param>
    /// <param name="stackId">The stack the events go to, when the stack was merged into it.</param>
    Task<bool> AddSignatureAliasAsync(Stack stack, string signatureHash, string? stackId = null);

    /// <summary>Titles a log stack by the pattern its messages have in common, once it holds more than one message.</summary>
    Task SetMessagePatternAsync(Stack stack, string messagePattern);

    /// <summary>Gives a log stack back the title it had before <see cref="SetMessagePatternAsync"/>.</summary>
    Task RestoreMessageAsync(Stack stack);

    /// <summary>The stack, or the one it was merged into, so links to a merged stack still work.</summary>
    Task<Stack?> GetByIdOrMergeTargetAsync(string id, bool useCache = true);

    /// <summary>
    /// The organization's or project's stacks with the latest events, with only what it takes to compare and show them.
    /// </summary>
    Task<IReadOnlyCollection<Stack>> GetForComparisonAsync(string organizationId, string? projectId, IReadOnlyCollection<string> types, DateTime sinceUtc, int limit, DateTime? startedBeforeUtc = null, IReadOnlyCollection<StackStatus>? statuses = null);

    /// <summary>
    /// The project's log stacks someone decided something about: their status, that they're critical, or that they aren't
    /// duplicates of another stack.
    /// </summary>
    Task<IReadOnlyCollection<Stack>> GetDecidedLogStacksAsync(string projectId);

    /// <summary>The stacks that were merged into any of the stacks.</summary>
    Task<IReadOnlyCollection<Stack>> GetMergedStacksAsync(string projectId, IReadOnlyCollection<string> stackIds);

    /// <summary>The stacks that were merged into another one since a date.</summary>
    Task<FindResults<Stack>> GetMergedSinceAsync(DateTime mergedUtc);

    /// <summary>
    /// Merges the sources into the target: their future events go there, and it gets their counts, references and tags. The
    /// sources are kept, marked as deleted, so the merge can be undone. Moving their events is up to the caller.
    /// </summary>
    /// <param name="target">The stack to keep.</param>
    /// <param name="sources">The stacks to merge into it.</param>
    /// <param name="alreadyMerged">The stacks that were merged into a source before.</param>
    Task MergeAsync(Stack target, IReadOnlyCollection<Stack> sources, IReadOnlyCollection<Stack> alreadyMerged);

    /// <summary>Undoes the merge of a stack. Moving its events back is up to the caller.</summary>
    /// <param name="target">The stack it was merged into.</param>
    /// <param name="merged">The merged stack.</param>
    /// <param name="mergedBefore">The stacks that were merged into the merged stack before.</param>
    /// <param name="mergedThrough">
    /// The stacks it had been merged into when they were merged into the target. They stay merged, without its events.
    /// </param>
    /// <param name="firstOccurrenceUtc">When the first of the events that stay on the target happened, if there are any.</param>
    /// <param name="lastOccurrenceUtc">When the last of the events that stay on the target happened, if there are any.</param>
    Task SeparateAsync(Stack target, Stack merged, IReadOnlyCollection<Stack> mergedBefore, IReadOnlyCollection<Stack> mergedThrough, DateTime? firstOccurrenceUtc, DateTime? lastOccurrenceUtc);

    /// <summary>Removes the stacks that were merged into any of the stacks, when those are removed.</summary>
    Task<long> RemoveMergedStacksAsync(IReadOnlyCollection<string> stackIds);

    /// <summary>Remembers that other stacks aren't duplicates of this one.</summary>
    Task AddNotDuplicatesAsync(Stack stack, IReadOnlyCollection<string> stackIds);

    /// <summary>The stacks that aren't duplicates of this one because someone said so or separated them, most recent first.</summary>
    Task<IReadOnlyCollection<Stack>> GetNotDuplicatesAsync(Stack stack);

    /// <summary>Forgets that the other stacks aren't duplicates of this one, whichever of them remembers it.</summary>
    Task RemoveNotDuplicatesAsync(Stack stack, IReadOnlyCollection<Stack> others);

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
