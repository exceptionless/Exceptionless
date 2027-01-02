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
    internal const int MaximumMergedStacks = 500;
    private const int MaximumDecidedStacks = 5000;

    /// <summary>How many stacks that someone said are different from one stack are listed.</summary>
    private const int MaximumNotDuplicates = 50;
    private static readonly TimeSpan _claimGuardExpiration = TimeSpan.FromDays(7);
    private readonly TimeSpan _newStackIdExpiration;

    public StackRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.Stacks, validator, options)
    {
        _timeProvider = configuration.TimeProvider;

        // FindOneAsync caches its result for DefaultCacheExpiration, also when it finds nothing. The id of a new stack must outlive that empty result.
        _newStackIdExpiration = DefaultCacheExpiration.Add(TimeSpan.FromMinutes(1));
        // Every signature has a cache entry to remove when a stack changes or is deleted.
        AddRequiredField(s => s.SignatureHash);
        AddRequiredField(s => s.SignatureAliases!);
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
            // A merged stack is kept so the merge can be undone. It's removed with the stack it was merged into.
            q => q.FieldEmpty(f => f.MergedIntoStackId).Include(f => f.Id, f => f.OrganizationId, f => f.ProjectId, f => f.SignatureHash),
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

if (ctx._source.merged_into_stack_id != null) {
  ctx.op = 'noop';
  return;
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
            {
                // Occurrences are counted with a delay, so the stack can be merged by now.
                var stack = await GetByIdAsync(stackId, o => o.Cache(false).IncludeSoftDeletes());
                return stack?.MergedIntoStackId is { } targetStackId
                    && await IncrementEventCounterAsync(organizationId, projectId, targetStackId, minOccurrenceDateUtc, maxOccurrenceDateUtc, count, sendNotifications);
            }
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
        var hit = await FindOneAsync(q => q.Project(projectId).FieldOr(g => g.FieldEquals(s => s.SignatureHash, signatureHash).FieldEquals(s => s.SignatureAliases, signatureHash)), o => o.Cache(cacheKey));
        if (hit?.Document is not null)
            return hit.Document;

        // The lookup above loses a new stack when its cache entry is cleared by a change, or overwritten by another worker that searched before
        // the stack existed. A search cannot find the stack yet, but this separate entry survives both, and reading by id has no delay.
        string? newStackId = await Cache.GetAsync<string?>(GetNewStackIdCacheKey(projectId, signatureHash), null);
        if (String.IsNullOrEmpty(newStackId))
            return null;

        return await GetByIdAsync(newStackId, o => o.Cache());
    }

    public async Task<IReadOnlySet<string>> GetExistingSignatureHashesAsync(string projectId, IReadOnlyCollection<string> signatureHashes)
    {
        var results = await FindAsync(q => q
            .Project(projectId)
            .FieldOr(g => g.FieldEquals(s => s.SignatureHash, signatureHashes).FieldEquals(s => s.SignatureAliases, signatureHashes))
            .Include(s => s.Id, s => s.SignatureHash, s => s.SignatureAliases), o => o.PageLimit(signatureHashes.Count));

        var hashes = results.Documents.SelectMany(s => s.GetSignatures()).ToHashSet(StringComparer.Ordinal);

        // A search cannot find a new stack yet, but it can be read by id, as in GetStackBySignatureHashAsync.
        var newStackIds = await Cache.GetAllAsync<string>(signatureHashes.Where(h => !hashes.Contains(h)).Select(h => GetNewStackIdCacheKey(projectId, h)));
        string[] stackIds = newStackIds.Values.Where(v => v.HasValue).Select(v => v.Value).Distinct(StringComparer.Ordinal).ToArray();
        if (stackIds.Length > 0)
            hashes.UnionWith((await GetByIdsAsync(stackIds, o => o.Cache())).SelectMany(s => s.GetSignatures()));

        hashes.IntersectWith(signatureHashes);
        return hashes;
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

    public async Task<bool> AddSignatureAliasAsync(Stack stack, string signatureHash, string? stackId = null)
    {
        try
        {
            await PatchAsync(stack.Id, CreateAddAliasesPatch([signatureHash]), o => o.Notifications(false));
        }
        catch (DocumentNotFoundException)
        {
            return false;
        }

        stack.SignatureAliases = AddAliases(stack, [signatureHash]);
        await InvalidateStackCacheAsync(stack);

        // A search can't find the alias until the index refreshes. Like a new stack, it's found by id until then.
        await Cache.SetAsync(GetNewStackIdCacheKey(stack.ProjectId, signatureHash), stackId ?? stack.Id, _newStackIdExpiration);
        return true;
    }

    public Task SetMessagePatternAsync(Stack stack, string messagePattern)
    {
        // Another pattern can replace the first one. What comes back is what the stack had before both.
        stack.SignatureInfo.TryAdd(Stack.KnownSignatureInfoKeys.TitleBeforeMerge, stack.Title);
        if (stack.SignatureInfo.TryGetValue("Message", out string? message))
            stack.SignatureInfo.TryAdd(Stack.KnownSignatureInfoKeys.MessageBeforeMerge, message);

        stack.SignatureInfo["Message"] = messagePattern;
        return SetTitleAsync(stack, messagePattern);
    }

    public Task RestoreMessageAsync(Stack stack)
    {
        if (!stack.SignatureInfo.Remove(Stack.KnownSignatureInfoKeys.TitleBeforeMerge, out string? title))
            return Task.CompletedTask;

        if (stack.SignatureInfo.Remove(Stack.KnownSignatureInfoKeys.MessageBeforeMerge, out string? message))
            stack.SignatureInfo["Message"] = message;
        else
            stack.SignatureInfo.Remove("Message");

        return SetTitleAsync(stack, title);
    }

    private async Task SetTitleAsync(Stack stack, string title)
    {
        stack.Title = title;
        await PatchAsync(stack.Id, new ScriptPatch("ctx._source.title = params.title; ctx._source.signature_info = params.signatureInfo;")
        {
            Params = new Dictionary<string, object>(2) { { "title", title }, { "signatureInfo", new Dictionary<string, string>(stack.SignatureInfo) } }
        }, o => o.ImmediateConsistency(shouldWait: true));
        await InvalidateStackCacheAsync(stack);
    }

    public async Task<Stack?> GetByIdOrMergeTargetAsync(string id, bool useCache = true)
    {
        var stack = await GetByIdAsync(id, o => o.Cache(useCache));
        if (stack is not null)
            return stack;

        var merged = await GetByIdAsync(id, o => o.Cache(false).IncludeSoftDeletes());
        return merged?.MergedIntoStackId is null ? null : await GetByIdAsync(merged.MergedIntoStackId, o => o.Cache(useCache));
    }

    public async Task<IReadOnlyCollection<Stack>> GetForComparisonAsync(string organizationId, string? projectId, IReadOnlyCollection<string> types, DateTime sinceUtc, int limit, DateTime? startedBeforeUtc = null, IReadOnlyCollection<StackStatus>? statuses = null)
    {
        var query = new RepositoryQuery<Stack>()
            .Organization(organizationId)
            .FieldEquals(s => s.Type, types)
            .DateRange(sinceUtc, null, (Stack s) => s.LastOccurrence)
            .SortDescending(s => s.LastOccurrence)
            .Include(s => s.Id, s => s.OrganizationId, s => s.ProjectId, s => s.Type, s => s.Status, s => s.Title, s => s.SignatureInfo, s => s.OccurrencesAreCritical, s => s.NotDuplicateStackIds!)
            .Include(s => s.TotalOccurrences, s => s.FirstOccurrence, s => s.LastOccurrence);

        if (projectId is not null)
            query.Project(projectId);

        if (startedBeforeUtc is not null)
            query.DateRange(null, startedBeforeUtc, (Stack s) => s.FirstOccurrence);

        if (statuses is not null)
            query.FieldEquals(s => s.Status, statuses.Select(s => s.ToString().ToLowerInvariant()).ToList());

        var results = await FindAsync(_ => query, o => o.PageLimit(limit));
        return results.Documents;
    }

    public async Task<IReadOnlyCollection<Stack>> GetDecidedLogStacksAsync(string projectId)
    {
        var results = await FindAsync(q => q
            .Project(projectId)
            .FieldEquals(s => s.Type, Stack.KnownTypes.Log)
            .FieldOr(g => g
                .FieldNotEquals(s => s.Status, StackStatus.Open)
                .FieldEquals(s => s.OccurrencesAreCritical, true)
                .FieldHasValue(s => s.NotDuplicateStackIds))
            .SortDescending(s => s.LastOccurrence)
            .Include(s => s.Id, s => s.ProjectId, s => s.Title, s => s.SignatureInfo), o => o.PageLimit(MaximumDecidedStacks));
        return results.Documents;
    }

    public async Task<IReadOnlyCollection<Stack>> GetMergedStacksAsync(string projectId, IReadOnlyCollection<string> stackIds)
    {
        if (stackIds.Count == 0)
            return [];

        var results = await FindAsync(q => q.Project(projectId).FieldEquals(s => s.MergedIntoStackId, stackIds),
            o => o.SoftDeleteMode(SoftDeleteQueryMode.DeletedOnly).PageLimit(MaximumMergedStacks));
        return results.Documents;
    }

    public async Task<IReadOnlyCollection<Stack>> GetNotDuplicatesAsync(Stack stack)
    {
        // Either stack of a pair can hold the decision.
        var results = await FindAsync(q => q.Project(stack.ProjectId)
            .FieldOr(g => g
                .FieldEquals(s => s.NotDuplicateStackIds, stack.Id)
                .FieldEquals(s => s.Id, stack.NotDuplicateStackIds ?? []))
            .SortDescending(s => s.LastOccurrence), o => o.PageLimit(MaximumNotDuplicates));
        return results.Documents;
    }

    public Task<FindResults<Stack>> GetMergedSinceAsync(DateTime mergedUtc)
    {
        return FindAsync(q => q.DateRange(mergedUtc, null, (Stack s) => s.MergedUtc).SortAscending(s => s.Id),
            o => o.SoftDeleteMode(SoftDeleteQueryMode.DeletedOnly).SearchAfterPaging().PageLimit(500));
    }

    public async Task MergeAsync(Stack target, IReadOnlyCollection<Stack> sources, IReadOnlyCollection<Stack> alreadyMerged)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var aliases = sources.SelectMany(s => s.GetSignatures()).Distinct(StringComparer.Ordinal).ToList();

        // What people said is different from a source is different from the target too. Either stack can hold the decision.
        var sourceIds = sources.Select(s => s.Id).ToList();
        var deciding = await FindAsync(q => q.Project(target.ProjectId).FieldEquals(s => s.NotDuplicateStackIds, sourceIds).Include(s => s.Id), o => o.PageLimit(MaximumDecidedStacks));
        var notDuplicateIds = sources.SelectMany(s => s.NotDuplicateStackIds ?? []).Concat(deciding.Documents.Select(s => s.Id))
            .Except([target.Id, .. sourceIds], StringComparer.Ordinal).ToList();

        // The target takes the signatures first, so at no point does an event find neither stack.
        const string script = @"
if (ctx._source.signature_aliases == null) ctx._source.signature_aliases = [];
for (alias in params.aliases) {
  if (alias != ctx._source.signature_hash && !ctx._source.signature_aliases.contains(alias)) ctx._source.signature_aliases.add(alias);
}
if (ctx._source.references == null) ctx._source.references = [];
for (reference in params.references) {
  if (!ctx._source.references.contains(reference)) ctx._source.references.add(reference);
}
if (ctx._source.tags == null) ctx._source.tags = [];
for (tag in params.tags) {
  if (ctx._source.tags.size() < 50 && !ctx._source.tags.contains(tag)) ctx._source.tags.add(tag);
}
if (ctx._source.description == null) ctx._source.description = params.description;
if (params.critical) ctx._source.occurrences_are_critical = true;
if (params.notDuplicateIds.size() > 0) {
  if (ctx._source.not_duplicate_stack_ids == null) ctx._source.not_duplicate_stack_ids = [];
  for (id in params.notDuplicateIds) {
    if (!ctx._source.not_duplicate_stack_ids.contains(id)) ctx._source.not_duplicate_stack_ids.add(id);
  }
}
ctx._source.updated_utc = params.updatedUtc;";

        await PatchAsync(target.Id, new ScriptPatch(script.TrimScript())
        {
            Params = new Dictionary<string, object>(7)
            {
                { "aliases", aliases },
                { "notDuplicateIds", notDuplicateIds },
                { "references", sources.SelectMany(s => s.References ?? []).Distinct(StringComparer.Ordinal).ToList() },
                { "tags", sources.SelectMany(s => s.Tags ?? []).OfType<string>().Distinct(StringComparer.Ordinal).ToList() },
                { "description", sources.Select(s => s.Description).FirstOrDefault(d => !String.IsNullOrWhiteSpace(d))! },
                { "critical", sources.Any(s => s.OccurrencesAreCritical) },
                { "updatedUtc", utcNow }
            }
        }, o => o.ImmediateConsistency(shouldWait: true).Notifications(false));

        target.SignatureAliases = AddAliases(target, aliases);

        // Nothing is published until the events have moved. A list that is read before that has neither the merged stacks nor their events.
        // Stacks that were merged into a source now belong to the target.
        await PatchStacksAsync(sources, _ => true, _ => new PartialPatch(new { is_deleted = true, merged_into_stack_id = target.Id, merged_utc = utcNow, updated_utc = utcNow }), publish: false);
        await PatchStacksAsync(alreadyMerged, _ => true, _ => new PartialPatch(new { merged_into_stack_id = target.Id, updated_utc = utcNow }), publish: false);
        await InvalidateStackCacheAsync(target);
        foreach (string alias in aliases)
            await Cache.SetAsync(GetNewStackIdCacheKey(target.ProjectId, alias), target.Id, _newStackIdExpiration);

        // A merged stack isn't counted on anymore, so what it has now is all it will have. A source that couldn't be marked as merged
        // keeps its count. When this fails, the count is too low, which the stack statistics job can fix.
        var merged = (await GetByIdsAsync(new Ids(sources.Select(s => s.Id)), o => o.Cache(false).IncludeSoftDeletes()))
            .Where(s => String.Equals(s.MergedIntoStackId, target.Id, StringComparison.Ordinal)).ToList();
        if (merged.Count > 0)
            await IncrementEventCounterAsync(target.OrganizationId, target.ProjectId, target.Id, merged.Min(s => s.FirstOccurrence), merged.Max(s => s.LastOccurrence), merged.Sum(s => s.TotalOccurrences), sendNotifications: false);
        await InvalidateStackCacheAsync(target);
    }

    public async Task SeparateAsync(Stack target, Stack merged, IReadOnlyCollection<Stack> mergedBefore, IReadOnlyCollection<Stack> mergedThrough, DateTime? firstOccurrenceUtc, DateTime? lastOccurrenceUtc)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var aliases = merged.GetSignatures().ToList();

        const string script = @"
if (ctx._source.signature_aliases != null) ctx._source.signature_aliases.removeAll(params.aliases);
if (ctx._source.not_duplicate_stack_ids == null) ctx._source.not_duplicate_stack_ids = [];
if (!ctx._source.not_duplicate_stack_ids.contains(params.stackId)) ctx._source.not_duplicate_stack_ids.add(params.stackId);
ctx._source.total_occurrences = (int)Math.max(0, ctx._source.total_occurrences - params.totalOccurrences);
if (params.firstOccurrenceUtc != null) ctx._source.first_occurrence = params.firstOccurrenceUtc;
if (params.lastOccurrenceUtc != null) ctx._source.last_occurrence = params.lastOccurrenceUtc;
ctx._source.updated_utc = params.updatedUtc;";

        // The merged stack comes back first, so at no point does an event find neither stack. A partial patch leaves out nulls.
        await PatchStacksAsync([merged], _ => true, _ => new ScriptPatch("ctx._source.is_deleted = false; ctx._source.remove('merged_into_stack_id'); ctx._source.remove('merged_utc'); ctx._source.updated_utc = params.updatedUtc;")
        {
            Params = new Dictionary<string, object>(1) { { "updatedUtc", utcNow } }
        });
        await PatchStacksAsync(mergedBefore, _ => true, _ => new PartialPatch(new { merged_into_stack_id = merged.Id, updated_utc = utcNow }));

        // The target's first event can be gone, so its own first date stays. Its last date can come from any event since the merge.
        var targetPatch = CreatePatch(target.FirstOccurrence.IsAfterOrEqual(merged.FirstOccurrence) ? firstOccurrenceUtc : null, lastOccurrenceUtc);
        await PatchStacksAsync(mergedThrough, _ => true, _ => CreatePatch(null, null));
        await PatchAsync(target.Id, targetPatch, o => o.ImmediateConsistency(shouldWait: true).Notifications(false));

        await InvalidateStackCacheAsync(target);
        foreach (string alias in aliases)
            await Cache.SetAsync(GetNewStackIdCacheKey(merged.ProjectId, alias), merged.Id, _newStackIdExpiration);

        await PublishStackChangesAsync([target, merged]);

        ScriptPatch CreatePatch(DateTime? newFirstOccurrenceUtc, DateTime? newLastOccurrenceUtc) => new(script.TrimScript())
        {
            Params = new Dictionary<string, object>(6)
            {
                { "aliases", aliases },
                { "stackId", merged.Id },
                { "firstOccurrenceUtc", newFirstOccurrenceUtc! },
                { "lastOccurrenceUtc", newLastOccurrenceUtc! },
                { "totalOccurrences", merged.TotalOccurrences },
                { "updatedUtc", utcNow }
            }
        };
    }

    // Merged stacks are marked as deleted, so they have to be included to be removed with the others.
    public override Task<long> RemoveAllByOrganizationIdAsync(string organizationId)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);

        return RemoveAllAsync(q => q.Organization(organizationId), o => o.SoftDeleteMode(SoftDeleteQueryMode.All));
    }

    public override Task<long> RemoveAllByProjectIdAsync(string organizationId, string projectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(organizationId);
        ArgumentException.ThrowIfNullOrEmpty(projectId);

        return RemoveAllAsync(q => q.Organization(organizationId).Project(projectId), o => o.SoftDeleteMode(SoftDeleteQueryMode.All));
    }

    public Task<long> RemoveMergedStacksAsync(IReadOnlyCollection<string> stackIds)
        => RemoveAllAsync(q => q.FieldEquals(s => s.MergedIntoStackId, stackIds), o => o.SoftDeleteMode(SoftDeleteQueryMode.DeletedOnly).Notifications(false));

    public async Task AddNotDuplicatesAsync(Stack stack, IReadOnlyCollection<string> stackIds)
    {
        const string script = @"
if (ctx._source.not_duplicate_stack_ids == null) ctx._source.not_duplicate_stack_ids = [];
for (id in params.stackIds) {
  if (!ctx._source.not_duplicate_stack_ids.contains(id)) ctx._source.not_duplicate_stack_ids.add(id);
}";

        await PatchAsync(stack.Id, new ScriptPatch(script.TrimScript()) { Params = new Dictionary<string, object>(1) { { "stackIds", stackIds } } },
            o => o.ImmediateConsistency(shouldWait: true).Notifications(false));
        await InvalidateStackCacheAsync(stack);
    }

    public Task RemoveNotDuplicatesAsync(Stack stack, IReadOnlyCollection<Stack> others)
    {
        const string script = "if (ctx._source.not_duplicate_stack_ids != null) ctx._source.not_duplicate_stack_ids.removeAll(params.stackIds);";
        string[] stackIds = [stack.Id, .. others.Select(s => s.Id)];
        return PatchStacksAsync([stack, .. others], s => ReferenceEquals(s, stack),
            s => new ScriptPatch(script) { Params = new Dictionary<string, object>(1) { { "stackIds", ReferenceEquals(s, stack) ? stackIds[1..] : stackIds[..1] } } });
    }

    private static ICollection<string> AddAliases(Stack stack, IReadOnlyCollection<string> aliases)
        => (stack.SignatureAliases ?? []).Concat(aliases).Where(a => !String.Equals(a, stack.SignatureHash, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList();

    private static ScriptPatch CreateAddAliasesPatch(IReadOnlyCollection<string> aliases)
    {
        const string script = @"
if (ctx._source.signature_aliases == null) ctx._source.signature_aliases = [];
for (alias in params.aliases) {
  if (!ctx._source.signature_aliases.contains(alias)) ctx._source.signature_aliases.add(alias);
}";

        return new ScriptPatch(script.TrimScript()) { Params = new Dictionary<string, object>(1) { { "aliases", aliases } } };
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
    ctx._source.is_regression_notification_pending == params.isRegressionNotificationPending) {
    ctx.op = 'noop';
    return;
}
ctx._source.status = params.status;
ctx._source.snooze_until_utc = params.snoozeUntilUtc;
ctx._source.fixed_in_version = params.fixedInVersion;
ctx._source.date_fixed = params.dateFixed;
ctx._source.is_new_notification_pending = params.isNewNotificationPending;
ctx._source.is_regression_notification_pending = params.isRegressionNotificationPending;";

        return PatchStacksAsync(stacks,
            stack => (stack.Status, stack.SnoozeUntilUtc, stack.FixedInVersion, stack.DateFixed, stack.IsNewNotificationPending, stack.IsRegressionNotificationPending),
            stack => new ScriptPatch(script.TrimScript())
            {
                Params = new Dictionary<string, object>(6)
                {
                    { "status", stack.Status.ToString().ToLowerInvariant() },
                    { "snoozeUntilUtc", stack.SnoozeUntilUtc!},
                    { "fixedInVersion", stack.FixedInVersion! },
                    { "dateFixed", stack.DateFixed! },
                    { "isNewNotificationPending", stack.IsNewNotificationPending },
                    { "isRegressionNotificationPending", stack.IsRegressionNotificationPending }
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
    private async Task PatchStacksAsync<TKey>(IReadOnlyCollection<Stack> stacks, Func<Stack, TKey> changeKey, Func<Stack, IPatchOperation> createOperation, bool publish = true)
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
                _logger.LogWarning(ex, "Some of {StackCount} stacks could not be updated: {Message}", changed.Count, ex.Message);
            }

            foreach (var stack in changed)
                await InvalidateStackCacheAsync(stack);
        }

        if (publish)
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
        var keysToRemove = documents.UnionOriginalAndModified().SelectMany(s => s.GetSignatures().Select(hash => GetStackSignatureCacheKey(s.ProjectId, hash))).Distinct();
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
