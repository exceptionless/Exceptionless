using System.Collections.ObjectModel;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Validation;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Repositories;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Models;
using Foundatio.Repositories.Options;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Repositories;

public class StackRepository : RepositoryOwnedByOrganizationAndProject<Stack>, IStackRepository
{
    private readonly TimeProvider _timeProvider;
    private const string STACKING_VERSION = "v2";
    private static readonly TimeSpan _claimGuardExpiration = TimeSpan.FromDays(7);
    private readonly TimeSpan _newStackIdExpiration;

    public StackRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.Stacks, validator, options)
    {
        _timeProvider = configuration.TimeProvider;

        // FindOneAsync caches its result for DefaultCacheExpiration, also when it finds nothing. The id of a new stack must outlive that empty result.
        _newStackIdExpiration = DefaultCacheExpiration.Add(TimeSpan.FromMinutes(1));
        AddRequiredField(s => s.SignatureHash);
    }

    public Task<FindResults<Stack>> GetExpiredSnoozedStatuses(DateTime utcNow, CommandOptionsDescriptor<Stack>? options = null)
    {
        return FindAsync(q => q.DateRange(null, utcNow, (Stack s) => s.SnoozeUntilUtc), options);
    }

    public Task<FindResults<Stack>> GetStacksForCleanupAsync(string organizationId, DateTime cutoff)
    {
        return FindAsync(q => q
            .Organization(organizationId)
            .DateRange(null, cutoff, (Stack s) => s.LastOccurrence)
            .FieldEquals(f => f.Status, StackStatus.Open)
            .FieldEmpty(f => f.References)
            .Include(f => f.Id, f => f.OrganizationId, f => f.ProjectId, f => f.SignatureHash)
        , o => o.SearchAfterPaging().PageLimit(500));
    }

    public Task<FindResults<Stack>> GetSoftDeleted()
    {
        return FindAsync(
            q => q.Include(f => f.Id, f => f.OrganizationId, f => f.ProjectId, f => f.SignatureHash),
            o => o.SoftDeleteMode(SoftDeleteQueryMode.DeletedOnly).SearchAfterPaging().PageLimit(500)
        );
    }

    public async Task<bool> IncrementEventCounterAsync(string organizationId, string projectId, string stackId, DateTime minOccurrenceDateUtc, DateTime maxOccurrenceDateUtc, int count, bool sendNotifications = true)
    {
        // If total occurrences are zero (stack data was reset), then set first occurrence date
        // Only update the LastOccurrence if the new date is greater than the existing date.
        const string script = @"
Instant parseDate(def dt) {
  if (dt != null) {
    try {
      return Instant.parse(dt);
    } catch(DateTimeParseException e) {}
  }
  return Instant.MIN;
}

boolean resetFirst = ctx._source.total_occurrences == 0
  ? parseDate(ctx._source.first_occurrence) != parseDate(params.minOccurrenceDateUtc)
  : parseDate(ctx._source.first_occurrence).isAfter(parseDate(params.minOccurrenceDateUtc));
boolean extendLast = parseDate(ctx._source.last_occurrence).isBefore(parseDate(params.maxOccurrenceDateUtc));
if (params.count == 0 && !resetFirst && !extendLast) {
  ctx.op = 'noop';
  return;
}

if (resetFirst) {
  ctx._source.first_occurrence = params.minOccurrenceDateUtc;
}

if (extendLast) {
  ctx._source.last_occurrence = params.maxOccurrenceDateUtc;
}

ctx._source.total_occurrences += params.count;";

        var operation = new ScriptPatch(script.TrimScript())
        {
            Params = new Dictionary<string, object>(3)
            {
                { "minOccurrenceDateUtc", minOccurrenceDateUtc },
                { "maxOccurrenceDateUtc", maxOccurrenceDateUtc },
                { "count", count }
            }
        };

        try
        {
            bool modified = await PatchAsync(stackId, operation, o => o.Notifications(false));
            if (!modified)
                return false;
        }
        catch (DocumentNotFoundException)
        {
            return true;
        }

        if (sendNotifications)
            await PublishMessageAsync(CreateEntityChanged(ChangeType.Saved, organizationId, projectId, null, stackId));

        return true;
    }

    public async Task<bool> SetEventCounterAsync(string stackId, DateTime firstOccurrenceUtc, DateTime lastOccurrenceUtc, long totalOccurrences, bool sendNotifications = true)
    {
        const string script = @"
Instant parseDate(def dt) {
    if (dt != null) {
        try {
            return Instant.parse(dt);
        } catch(DateTimeParseException e) {}
    }
    return Instant.MIN;
}

boolean increaseCount = ctx._source.total_occurrences == null || ctx._source.total_occurrences < params.totalOccurrences;
boolean extendFirst = parseDate(ctx._source.first_occurrence).isAfter(parseDate(params.firstOccurrenceUtc));
boolean extendLast = parseDate(ctx._source.last_occurrence).isBefore(parseDate(params.lastOccurrenceUtc));

if (!increaseCount && !extendFirst && !extendLast) {
    ctx.op = 'noop';
} else {
    if (increaseCount) ctx._source.total_occurrences = params.totalOccurrences;
    if (extendFirst) ctx._source.first_occurrence = params.firstOccurrenceUtc;
    if (extendLast) ctx._source.last_occurrence = params.lastOccurrenceUtc;
}";

        var operation = new ScriptPatch(script.TrimScript())
        {
            Params = new Dictionary<string, object>(3)
            {
                { "firstOccurrenceUtc", firstOccurrenceUtc },
                { "lastOccurrenceUtc", lastOccurrenceUtc },
                { "totalOccurrences", totalOccurrences }
            }
        };

        try
        {
            return await PatchAsync(stackId, operation, o => o.Notifications(sendNotifications));
        }
        catch (DocumentNotFoundException)
        {
            return false;
        }
    }

    public async Task<bool> TryClaimNotificationAsync(Stack stack, PendingStackNotification kind)
    {
        // The update is applied by Elasticsearch to the current document, so only one caller can see the flag set.
        // Everyone else (and stacks that were never pending) becomes a no-op, which PatchAsync reports as not modified.
        string field = GetPendingField(kind);
        string script = $@"
if (ctx._source.{field} == true) {{
  ctx._source.{field} = false;
}} else {{
  ctx.op = 'noop';
}}";

        try
        {
            bool claimed = await PatchAsync(stack.Id, new ScriptPatch(script.TrimScript()), o => o.Notifications(false));
            if (!claimed)
                return false;

            await InvalidateStackCacheAsync(stack);

            // A whole-document save of a stale copy can put the flag back after it was claimed. Remembering the claim lets the next
            // claim clear the restored flag again without reporting the same notification twice.
            // Delivery is at most once: the flag is already cleared, so if this cache call throws the notification is lost, not repeated.
            return await Cache.AddAsync(GetClaimCacheKey(stack, kind), true, _claimGuardExpiration);
        }
        catch (DocumentNotFoundException)
        {
            return false;
        }
    }

    public Task<bool> TryReserveNotificationAsync(Stack stack, PendingStackNotification kind)
    {
        // Shares the claim key, so a pending flag restored by a concurrent batch can't send the same notification again.
        return Cache.AddAsync(GetClaimCacheKey(stack, kind), true, _claimGuardExpiration);
    }

    public async Task ReleaseNotificationAsync(Stack stack, PendingStackNotification kind)
    {
        // Remove the guard before restoring the flag. While the flag is still clear nobody can claim, so a concurrent claimant can't clear
        // the restored flag and then be refused by a guard this release is about to remove. If the patch fails the notification is lost,
        // which is no worse than before the release.
        await Cache.RemoveAsync(GetClaimCacheKey(stack, kind));

        string field = GetPendingField(kind);
        string script = $@"
if (ctx._source.{field} == true) {{
  ctx.op = 'noop';
}} else {{
  ctx._source.{field} = true;
}}";

        try
        {
            await PatchAsync(stack.Id, new ScriptPatch(script.TrimScript()), o => o.Notifications(false));
            await InvalidateStackCacheAsync(stack);
        }
        catch (DocumentNotFoundException)
        {
            // The stack was deleted, so there is nothing left to notify about.
        }
    }

    public async Task UpdateTagsAsync(Stack stack)
    {
        // Only the tags change, so patch them instead of saving the whole document. A stale copy must not overwrite fields that other
        // events changed while this batch was running, such as a claimed notification.
        try
        {
            await PatchAsync(stack.Id, new PartialPatch(new { tags = stack.Tags }), o => o.Notifications(false));
            await InvalidateStackCacheAsync(stack);
        }
        catch (DocumentNotFoundException)
        {
            _logger.LogWarning("Stack {StackId} not found when updating tags", stack.Id);
        }
    }

    public async Task<Stack?> GetStackBySignatureHashAsync(string projectId, string signatureHash)
    {
        string cacheKey = GetStackSignatureCacheKey(projectId, signatureHash);
        var hit = await FindOneAsync(q => q.Project(projectId).FieldEquals(s => s.SignatureHash, signatureHash), o => o.Cache(cacheKey));
        if (hit?.Document is not null)
            return hit.Document;

        // The lookup above loses a new stack when its cache entry is cleared by a change, or overwritten by another worker that searched before
        // the stack existed. A search cannot find the stack yet, but this separate entry survives both, and reading by id has no delay.
        string? newStackId = await Cache.GetAsync<string?>(GetNewStackIdCacheKey(projectId, signatureHash), null);
        if (String.IsNullOrEmpty(newStackId))
            return null;

        return await GetByIdAsync(newStackId, o => o.Cache());
    }

    public async Task<IReadOnlyDictionary<string, Stack>> GetStacksBySignatureHashAsync(string projectId, IReadOnlyCollection<string> signatureHashes)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectId);
        ArgumentNullException.ThrowIfNull(signatureHashes);

        if (signatureHashes.Count is 0)
            return ReadOnlyDictionary<string, Stack>.Empty;

        var stacks = new Dictionary<string, Stack>(StringComparer.Ordinal);
        IDictionary<string, CacheValue<ICollection<FindHit<Stack>>>> cachedHits;
        try
        {
            cachedHits = await Cache.GetAllAsync<ICollection<FindHit<Stack>>>(signatureHashes.Select(hash => GetStackSignatureCacheKey(projectId, hash)).Distinct(StringComparer.Ordinal));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting cached stacks by signature: {Message}", ex.Message);
            cachedHits = new Dictionary<string, CacheValue<ICollection<FindHit<Stack>>>>();
        }

        var uncachedHashes = new List<string>();
        foreach (string signatureHash in signatureHashes.Distinct(StringComparer.Ordinal))
        {
            // GetStackBySignatureHashAsync uses the same entries. It also stores an empty value when a search did not find a stack.
            if (!cachedHits.TryGetValue(GetStackSignatureCacheKey(projectId, signatureHash), out var cached) || !cached.HasValue || cached.IsNull)
                uncachedHashes.Add(signatureHash);
            else if (cached.Value.FirstOrDefault()?.Document is { } stack)
                stacks.Add(signatureHash, stack);
        }

        if (uncachedHashes.Count is 0)
            return stacks;

        // Several stacks can share a signature, so there can be more stacks than signatures.
        var foundHits = new Dictionary<string, FindHit<Stack>>(StringComparer.Ordinal);
        var results = await FindAsync(q => q.Project(projectId).FieldEquals(s => s.SignatureHash, uncachedHashes), o => o.SearchAfterPaging().PageLimit(uncachedHashes.Count));
        do
        {
            foreach (var hit in results.Hits.Where(hit => hit.Document is not null))
            {
                if (stacks.TryAdd(hit.Document!.SignatureHash, hit.Document))
                    foundHits.Add(GetStackSignatureCacheKey(hit.Document), hit);
            }
        } while (stacks.Count < signatureHashes.Count && await results.NextPageAsync());

        // The search already has the answer, so a failed cache write must not fail the lookup.
        try
        {
            var expiresIn = new CommandOptions<Stack>().GetExpiresIn();
            if (foundHits.Count > 0)
                await AddDocumentsToCacheWithKeyAsync(foundHits, expiresIn);

            // Another process can create and cache a stack after the search, so only remember that it is missing when nothing is cached.
            await Task.WhenAll(uncachedHashes.Where(hash => !stacks.ContainsKey(hash)).Select(hash =>
                Cache.AddAsync<ICollection<FindHit<Stack>>>(GetStackSignatureCacheKey(projectId, hash), [], expiresIn)));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error caching stacks by signature: {Message}", ex.Message);
        }

        return stacks;
    }

    public Task<FindResults<Stack>> GetIdsByQueryAsync(RepositoryQueryDescriptor<Stack> query, CommandOptionsDescriptor<Stack>? options = null)
    {
        return FindAsync(q => query.Configure().OnlyIds(), options);
    }

    public async Task MarkAsRegressedAsync(Stack stack, bool notificationPending = false)
    {
        // A script update changes only these fields on the current document, so a regression cannot restore or drop a claimed flag.
        // The claim guard key belongs to the regression cycle (see GetClaimCacheKey), so an earlier cycle's key never blocks this one.
        const string script = @"
if (ctx._source.status == 'regressed' && ctx._source.is_new_notification_pending == false &&
    ctx._source.is_regression_notification_pending == params.notificationPending) {
    ctx.op = 'noop';
    return;
}
ctx._source.status = 'regressed';
ctx._source.is_new_notification_pending = false;
ctx._source.is_regression_notification_pending = params.notificationPending;";

        try
        {
            await PatchAsync(stack.Id, new ScriptPatch(script.TrimScript())
            {
                Params = new Dictionary<string, object>(1) { { "notificationPending", notificationPending } }
            });

            await InvalidateStackCacheAsync(stack);
        }
        catch (DocumentNotFoundException)
        {
            _logger.LogWarning("Stack {StackId} not found when marking as regressed", stack.Id);
        }
    }

    public Task UpdateStateAsync(IReadOnlyCollection<Stack> stacks)
    {
        // Only the fields a status change owns are written. Whole-document saves of a copy that was read earlier would roll back counters
        // that ingestion incremented since, so patch the document that is current in the index.
        const string script = @"
if (ctx._source.status == params.status &&
    ctx._source.snooze_until_utc == params.snoozeUntilUtc &&
    ctx._source.fixed_in_version == params.fixedInVersion &&
    ctx._source.date_fixed == params.dateFixed &&
    ctx._source.is_new_notification_pending == params.isNewNotificationPending &&
    ctx._source.is_regression_notification_pending == params.isRegressionNotificationPending &&
    ctx._source.previous_stack_id == params.previousStackId) {
    ctx.op = 'noop';
    return;
}
ctx._source.status = params.status;
ctx._source.snooze_until_utc = params.snoozeUntilUtc;
ctx._source.fixed_in_version = params.fixedInVersion;
ctx._source.date_fixed = params.dateFixed;
ctx._source.is_new_notification_pending = params.isNewNotificationPending;
ctx._source.is_regression_notification_pending = params.isRegressionNotificationPending;
ctx._source.previous_stack_id = params.previousStackId;";

        return PatchStacksAsync(stacks,
            stack => (stack.Status, stack.SnoozeUntilUtc, stack.FixedInVersion, stack.DateFixed, stack.IsNewNotificationPending, stack.IsRegressionNotificationPending, stack.PreviousStackId),
            stack => new ScriptPatch(script.TrimScript())
            {
                Params = new Dictionary<string, object>(7)
                {
                    { "status", stack.Status.ToString().ToLowerInvariant() },
                    { "snoozeUntilUtc", stack.SnoozeUntilUtc!},
                    { "fixedInVersion", stack.FixedInVersion! },
                    { "dateFixed", stack.DateFixed! },
                    { "isNewNotificationPending", stack.IsNewNotificationPending },
                    { "isRegressionNotificationPending", stack.IsRegressionNotificationPending },
                    { "previousStackId", stack.PreviousStackId! }
                }
            });
    }

    public Task SoftDeleteAsync(IReadOnlyCollection<Stack> stacks)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        return PatchStacksAsync(stacks, _ => true, _ => new PartialPatch(new { is_deleted = true, updated_utc = utcNow }));
    }

    public Task UpdateCriticalAsync(IReadOnlyCollection<Stack> stacks)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        return PatchStacksAsync(stacks, stack => stack.OccurrencesAreCritical,
            stack => new PartialPatch(new { occurrences_are_critical = stack.OccurrencesAreCritical, updated_utc = utcNow }));
    }

    /// <summary>
    /// Applies a user's change to the stacks. Stacks that get the same change (the same <paramref name="changeKey"/>) share one bulk
    /// request with refresh=wait_for, which returns once the index's next scheduled refresh has made the writes searchable on every
    /// shard the request touched. It never forces a refresh. A list reloaded as soon as the change finishes no longer shows the old
    /// state, at the cost of up to one refresh interval of latency per distinct change. Then clients are told which organization and
    /// project changed, so open pages update.
    /// </summary>
    private async Task PatchStacksAsync<TKey>(IReadOnlyCollection<Stack> stacks, Func<Stack, TKey> changeKey, Func<Stack, IPatchOperation> createOperation)
    {
        if (stacks.Count is 0)
            return;

        foreach (var change in stacks.GroupBy(changeKey))
        {
            var changed = change.ToList();
            try
            {
                await PatchAsync(new Ids(changed.Select(s => s.Id)), createOperation(changed[0]), o => o.ImmediateConsistency(shouldWait: true).Notifications(false));
            }
            catch (DocumentNotFoundException)
            {
                _logger.LogWarning("Stack {StackId} not found when updating it", changed[0].Id);
            }
            catch (DocumentException ex) when (ex.InnerException is null && ex is not VersionConflictDocumentException)
            {
                // Items of a bulk request fail on their own, for example a stack deleted since it was read; the rest are applied.
                _logger.LogWarning(ex, "Some of {StackCount} stacks could not be updated", changed.Count);
            }

            foreach (var stack in changed)
                await InvalidateStackCacheAsync(stack);
        }

        await PublishStackChangesAsync(stacks);
    }

    /// <summary>
    /// The patches above can't publish change messages with the organization and project, and clients only receive scoped ones.
    /// One changed stack is named by id; for more, one message per project refreshes that project's stacks.
    /// </summary>
    private async Task PublishStackChangesAsync(IReadOnlyCollection<Stack> stacks)
    {
        if (stacks.Count is 1)
        {
            var stack = stacks.First();
            await PublishMessageAsync(CreateEntityChanged(ChangeType.Saved, stack.OrganizationId, stack.ProjectId, null, stack.Id));
            return;
        }

        foreach (var project in stacks.Select(s => (s.OrganizationId, s.ProjectId)).Distinct())
            await PublishMessageAsync(CreateEntityChanged(ChangeType.Saved, project.OrganizationId, project.ProjectId));
    }

    public Task<long> SoftDeleteByProjectIdAsync(string organizationId, string projectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentException.ThrowIfNullOrEmpty(projectId);

        return PatchAllAsync(
            q => q.Organization(organizationId).Project(projectId),
            new PartialPatch(new { is_deleted = true, updated_utc = _timeProvider.GetUtcNow().UtcDateTime })
        );
    }

    protected override Task AddDocumentsToCacheAsync(ICollection<FindHit<Stack>> findHits, ICommandOptions options, bool isDirtyRead)
    {
        var tasks = new List<Task>(3) { base.AddDocumentsToCacheAsync(findHits, options, isDirtyRead) };
        var cacheEntries = new Dictionary<string, FindHit<Stack>>(findHits.Count);
        var newStackIds = new Dictionary<string, string>(findHits.Count);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        // Reading a deleted stack by its id also gets here. Its signature must not find it again.
        foreach (var hit in findHits.Where(d => d.Document is { IsDeleted: false } && !String.IsNullOrEmpty(d.Document.SignatureHash)))
        {
            var stack = hit.Document!;
            cacheEntries[GetStackSignatureCacheKey(stack)] = hit;

            // A stack that was found by a search does not need this.
            if (!isDirtyRead && stack.CreatedUtc.IsAfter(utcNow.Subtract(_newStackIdExpiration)))
                newStackIds[GetNewStackIdCacheKey(stack.ProjectId, stack.SignatureHash)] = stack.Id;
        }

        if (cacheEntries.Count > 0)
            tasks.Add(AddDocumentsToCacheWithKeyAsync(cacheEntries, options.GetExpiresIn()));

        // InvalidateCacheAsync keeps these entries on purpose. A new stack that changes still cannot be found by a search, and removing
        // an old deleted stack must not clear the entry of the new stack with the same signature.
        if (newStackIds.Count > 0)
            tasks.Add(Cache.SetAllAsync(newStackIds, _newStackIdExpiration));

        return Task.WhenAll(tasks);
    }

    protected override async Task InvalidateCacheAsync(IReadOnlyCollection<ModifiedDocument<Stack>> documents, ChangeType? changeType = null)
    {
        var keysToRemove = documents.UnionOriginalAndModified().Select(GetStackSignatureCacheKey).Distinct();
        await Cache.RemoveAllAsync(keysToRemove);
        await base.InvalidateCacheAsync(documents, changeType);
    }

    private Task InvalidateStackCacheAsync(Stack stack) => InvalidateCacheAsync([new ModifiedDocument<Stack>(stack, stack)]);

    private static string GetPendingField(PendingStackNotification kind) => kind switch
    {
        PendingStackNotification.New => "is_new_notification_pending",
        PendingStackNotification.Regression => "is_regression_notification_pending",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    // A new notification is pending once per stack. A regression is pending once per fix (a stack regresses again only after it was fixed
    // again), so the fix date identifies the cycle and each cycle gets its own key.
    private static string GetClaimCacheKey(Stack stack, PendingStackNotification kind) => kind is PendingStackNotification.Regression
        ? String.Concat("notification-claim:", stack.Id, ":", GetPendingField(kind), ":", stack.DateFixed?.Ticks ?? 0)
        : String.Concat("notification-claim:", stack.Id, ":", GetPendingField(kind));

    private static string GetNewStackIdCacheKey(string projectId, string signatureHash) => String.Concat(GetStackSignatureCacheKey(projectId, signatureHash), ":new-stack-id");
    internal static string GetStackSignatureCacheKey(Stack stack) => GetStackSignatureCacheKey(stack.ProjectId, stack.SignatureHash);
    private static string GetStackSignatureCacheKey(string projectId, string signatureHash) => String.Concat(projectId, ":", signatureHash, ":", STACKING_VERSION);
}
