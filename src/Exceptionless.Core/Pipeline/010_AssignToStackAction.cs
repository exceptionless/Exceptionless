using System.Collections.Frozen;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Jobs.WorkItemHandlers;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Extensions;
using Foundatio.Repositories.Models;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

[Priority(10)]
public class AssignToStackAction : EventPipelineActionBase
{
    /// <summary>
    /// How many stacks by message one log source can start. After that, new kinds of message share one stack for the
    /// source, so logging text that always differs can't start a stack for every event.
    /// </summary>
    internal const int MaximumLogMessageStacks = 100;

    /// <summary>A source can start stacks by message again when it hasn't started one for this long.</summary>
    private static readonly TimeSpan _logMessageStacksExpiration = TimeSpan.FromDays(30);

    /// <summary>
    /// How many stacks a log source has started when its messages are compared, to find the parts that vary. Often enough to
    /// learn before the source reaches its limit, and seldom enough to cost nothing.
    /// </summary>
    private static readonly FrozenSet<long> _learnLogMessagesAt = new[] { 10L, 20, 40, 80, MaximumLogMessageStacks }.ToFrozenSet();

    /// <summary>How many of an old stack's latest errors say whether it's still one problem.</summary>
    private const int RestackSampleSize = 10;

    /// <summary>After this many signatures, a stack's errors differ too much to keep adding to it.</summary>
    internal const int MaximumSignatureAliases = 100;
    private static readonly TimeSpan _comparedStacksExpiration = TimeSpan.FromDays(1);

    /// <summary>Kinds of log messages and 404s their old stack held aren't reported as new this long after it stopped getting them.</summary>
    private static readonly TimeSpan _splitStackQuietPeriod = TimeSpan.FromDays(1);

    private static readonly string StackTypeName = nameof(Stack);
    private readonly IStackRepository _stackRepository;
    private readonly IEventRepository _eventRepository;
    private readonly StackSignatureCalculator _signatureCalculator;
    private readonly IQueue<WorkItemData> _workItemQueue;
    private readonly FormattingPluginManager _formattingPluginManager;
    private readonly IMessagePublisher _publisher;
    private readonly ILockProvider _lockProvider;
    private readonly ICacheClient _cache;

    public AssignToStackAction(IStackRepository stackRepository, IEventRepository eventRepository, StackSignatureCalculator signatureCalculator, IQueue<WorkItemData> workItemQueue, FormattingPluginManager formattingPluginManager, IMessagePublisher publisher, AppOptions options, ILockProvider lockProvider, ICacheClient cache, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _stackRepository = stackRepository ?? throw new ArgumentNullException(nameof(stackRepository));
        _eventRepository = eventRepository;
        _signatureCalculator = signatureCalculator;
        _workItemQueue = workItemQueue;
        _formattingPluginManager = formattingPluginManager ?? throw new ArgumentNullException(nameof(formattingPluginManager));
        _publisher = publisher;
        _lockProvider = lockProvider;
        _cache = cache;
    }

    protected override bool IsCritical => true;

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        var stacksBySignatureHash = new Dictionary<string, StackInfo>();
        var stacksById = new Dictionary<string, StackInfo>();
        var previousStacks = new Dictionary<string, Stack?>(StringComparer.Ordinal);
        var hashesWithoutStack = await GetLogHashesWithoutStackAsync(contexts);

        foreach (var ctx in contexts)
        {
            if (String.IsNullOrEmpty(ctx.Event.StackId))
            {
                // Platform stacking computes its own hash; everything else hashes the signature values.
                string signatureHash;
                if (!String.IsNullOrEmpty(ctx.SignatureHash))
                {
                    signatureHash = ctx.SignatureHash;
                }
                else
                {
                    // only add default signature info if no other signature info has been added
                    if (ctx.StackSignatureData.Count == 0)
                        AddSourceSignature(ctx);

                    signatureHash = ctx.StackSignatureData.Values.ToSHA1();
                    ctx.SignatureHash = signatureHash;
                }

                ctx.Stack = hashesWithoutStack.Contains(signatureHash) ? null : await GetStackAsync(signatureHash);

                if (ctx is { Stack: null, IsLogMessageSignature: true } && await _cache.GetAsync(GetLogMessageStacksKey(ctx.Project, ctx.Event.Source), 0L) >= MaximumLogMessageStacks)
                {
                    ctx.IsLogMessageSignature = false;
                    ctx.StackTitle = null;
                    ctx.StackSignatureData.Clear();
                    AddSourceSignature(ctx);
                    signatureHash = ctx.StackSignatureData.Values.ToSHA1();
                    ctx.SignatureHash = signatureHash;
                    ctx.Stack = await GetStackAsync(signatureHash);
                }

                async Task<Stack?> GetStackAsync(string hash)
                    => stacksBySignatureHash.TryGetValue(hash, out var value) ? value.Stack : await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, hash);

                // create new stack in distributed lock
                if (ctx.Stack is null)
                {
                    bool success = await _lockProvider.TryUsingAsync(GetNewStackLockKey(ctx.Event.ProjectId, signatureHash), async () =>
                    {
                        // double check in case another process just created the stack
                        var newStack = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, signatureHash);
                        if (newStack is not null)
                        {
                            ctx.Stack = newStack;
                            return;
                        }

                        var previous = await FindPreviousStackAsync(ctx);
                        if (previous is not null && ctx.Event.IsError() && await TryContinueStackAsync(ctx, previous.Value.Stack, previous.Value.SignatureHash, signatureHash))
                        {
                            ctx.Stack = previous.Value.Stack;
                            return;
                        }

                        _logger.LogTrace("Creating new event stack");
                        ctx.IsNew = true;

                        string title = ctx.StackTitle ?? _formattingPluginManager.GetStackTitle(ctx.Event);
                        var stack = new Stack
                        {
                            OrganizationId = ctx.Event.OrganizationId,
                            ProjectId = ctx.Event.ProjectId,
                            SignatureInfo = new SettingsDictionary(ctx.StackSignatureData),
                            SignatureHash = signatureHash,
                            DuplicateSignature = ctx.Event.ProjectId + ":" + signatureHash,
                            Title = title.Truncate(1000),
                            Tags = ctx.Event.Tags ?? new TagSet(),
                            Type = ctx.Event.Type ?? Event.KnownTypes.Log,
                            TotalOccurrences = 1,
                            FirstOccurrence = ctx.Event.Date.UtcDateTime,
                            LastOccurrence = ctx.Event.Date.UtcDateTime,
                            // A stack that starts in an environment that does not notify is reported as new when it first reaches one that does.
                            IsNewNotificationPending = !ctx.Project.ShouldNotifyForEnvironment(ctx.Event.Environment)
                        };

                        if (ctx.Event.Type == Event.KnownTypes.Session)
                            stack.Status = StackStatus.Ignored;

                        if (previous is not null)
                            CarryOver(ctx, previous.Value.Stack, stack);

                        ctx.Stack = stack;
                        await _stackRepository.AddAsync(stack, o => o.Cache());

                        if (ctx.IsLogMessageSignature)
                        {
                            long count = await _cache.IncrementAsync(GetLogMessageStacksKey(ctx.Project, ctx.Event.Source), 1L, _logMessageStacksExpiration);

                            // Many sources can get here at once, and learning looks at all of them.
                            if (_learnLogMessagesAt.Contains(count) && await _cache.AddAsync(LearnLogMessagesWorkItemHandler.GetQueuedCacheKey(ctx.Event.ProjectId), true, LearnLogMessagesWorkItemHandler.QueuedExpiration))
                                await _workItemQueue.EnqueueAsync(new LearnLogMessagesWorkItem { OrganizationId = ctx.Event.OrganizationId, ProjectId = ctx.Event.ProjectId });
                        }
                    }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));

                    if (!success)
                    {
                        ctx.SetError($"Unable to create new stack: project={ctx.Event.ProjectId} signature={signatureHash}");
                        continue;
                    }
                }
                else if (ctx.PreviousSignatureHashes.Count > 0 && ctx.Event.IsError())
                {
                    await ResolvePreviousStackAsync(ctx, ctx.Stack, previousStacks);
                }
            }
            else
            {
                ctx.Stack = stacksById.TryGetValue(ctx.Event.StackId, out var existing)
                    ? existing.Stack
                    : await _stackRepository.GetByIdAsync(ctx.Event.StackId, o => o.Cache());
                if (ctx.Stack is null || ctx.Stack.ProjectId != ctx.Event.ProjectId)
                {
                    ctx.SetError("Invalid StackId.");
                    continue;
                }

                ctx.SignatureHash = ctx.Stack.SignatureHash;
            }

            // New stacks have an ID after AddAsync; share one instance per ID for the rest of the batch.
            if (!stacksById.TryGetValue(ctx.Stack!.Id, out var stackInfo))
            {
                stackInfo = new StackInfo { IsNew = ctx.IsNew, ShouldSave = false, Stack = ctx.Stack };
                stacksById.Add(ctx.Stack.Id, stackInfo);
            }

            ctx.Stack = stackInfo.Stack;
            ctx.Event.StackId = ctx.Stack.Id;
            stacksBySignatureHash[ctx.SignatureHash!] = stackInfo;

            // Says which of the stack's signatures the event has, so its events can be moved when stacks are separated.
            if (!String.Equals(ctx.SignatureHash, ctx.Stack.SignatureHash, StringComparison.Ordinal))
                ctx.Event.SetStackSignature(ctx.SignatureHash!);

            if (ctx.Stack.Status == StackStatus.Discarded)
            {
                ctx.IsDiscarded = true;
                ctx.IsCancelled = true;
                continue;
            }

            if (ctx is { IsNew: false, Event.Tags.Count: > 0 })
            {
                ctx.Stack.Tags ??= new TagSet();
                var newTags = ctx.Event.Tags.Where(t => !ctx.Stack.Tags.Contains(t)).ToList();
                if (newTags.Count > 0 || ctx.Stack.Tags.Count > 50 || ctx.Stack.Tags.Any(t => t?.Length > 100))
                {
                    ctx.Stack.Tags.AddRange(newTags);
                    ctx.Stack.Tags.RemoveExcessTags();

                    stackInfo.ShouldSave = true;
                }
            }

            ctx.Event.IsFirstOccurrence = ctx.IsNew;
        }

        var addedStacks = stacksById.Values.Where(s => s.IsNew).Select(s => s.Stack).ToList();
        if (addedStacks.Count > 0)
        {
            await _publisher.PublishAsync(new EntityChanged
            {
                ChangeType = ChangeType.Added,
                Type = StackTypeName,
                Id = addedStacks.Count == 1 ? addedStacks.First().Id : null,
                Data = {
                    { ExtendedEntityChanged.KnownKeys.OrganizationId, contexts.First().Organization.Id },
                    { ExtendedEntityChanged.KnownKeys.ProjectId, contexts.First().Project.Id }
                }
            });
        }

        // Only the tags changed, so update just those. Saving the whole stack could overwrite a notification another batch just claimed.
        await Task.WhenAll(stacksById.Values.Where(s => s.ShouldSave).Select(s => _stackRepository.UpdateTagsAsync(s.Stack)));
    }

    /// <summary>
    /// The signature hashes of log messages that have no stack, for sources that can't start more stacks by message. Nearly
    /// every message such a source logs is new, so they're looked up together instead of one search for each event.
    /// </summary>
    private async Task<IReadOnlySet<string>> GetLogHashesWithoutStackAsync(ICollection<EventContext> contexts)
    {
        var hashesWithoutStack = new HashSet<string>(StringComparer.Ordinal);
        var sources = contexts
            .Where(c => c.IsLogMessageSignature && String.IsNullOrEmpty(c.Event.StackId) && !String.IsNullOrEmpty(c.SignatureHash))
            .GroupBy(c => (c.Project.Id, CacheKey: GetLogMessageStacksKey(c.Project, c.Event.Source)));

        foreach (var source in sources)
        {
            var hashes = source.Select(c => c.SignatureHash!).ToHashSet(StringComparer.Ordinal);
            if (hashes.Count < 2 || await _cache.GetAsync(source.Key.CacheKey, 0L) < MaximumLogMessageStacks)
                continue;

            hashesWithoutStack.UnionWith(hashes.Except(await _stackRepository.GetExistingSignatureHashesAsync(source.Key.Id, hashes)));
        }

        return hashesWithoutStack;
    }

    /// <summary>The stack the event went to before its signature changed, and the signature that found it.</summary>
    private async Task<(Stack Stack, string SignatureHash)?> FindPreviousStackAsync(EventContext ctx)
    {
        foreach (string hash in ctx.PreviousSignatureHashes)
        {
            if (await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, hash) is { } stack)
                return (stack, hash);
        }

        return null;
    }

    /// <summary>
    /// When stacking or the project's rules change, an error's stack keeps going under its new signature: same link, status
    /// and history. Only when the stack's recent errors now have different signatures, which means it held more than one
    /// problem, does the error start its own stack.
    /// </summary>
    private async Task<bool> TryContinueStackAsync(EventContext ctx, Stack stack, string previousSignatureHash, string signatureHash)
    {
        if (stack.SignatureAliases?.Count >= MaximumSignatureAliases)
            return false;

        // Someone merged these stacks, so they stay together. The merged one gets the signature too, for when it's separated.
        var mergedStacks = await _stackRepository.GetMergedStacksAsync(stack.ProjectId, [stack.Id]);
        if (mergedStacks.Count == 0 && !await HasSignatureAsync(ctx, stack, signatureHash))
            return false;

        if (!await _stackRepository.AddSignatureAliasAsync(stack, signatureHash))
            return false;

        if (mergedStacks.FirstOrDefault(s => s.HasSignature(previousSignatureHash)) is { } merged)
            await _stackRepository.AddSignatureAliasAsync(merged, signatureHash, stack.Id);

        return true;
    }

    /// <summary>
    /// Whether most of the stack's latest errors have the signature now. A stack without events, such as a discarded one, has
    /// nothing that says otherwise.
    /// </summary>
    private async Task<bool> HasSignatureAsync(EventContext ctx, Stack stack, string signatureHash)
    {
        var settings = StackSignatureCalculator.GetSettings(ctx.Organization, ctx.Project);
        var events = await _eventRepository.GetRecentErrorsByStackAsync(stack, RestackSampleSize, StackSignatureCalculator.DataKeys);
        int matches = events.Count(ev =>
        {
            try
            {
                return String.Equals(_signatureCalculator.GetErrorSignatureHash(ev, settings), signatureHash, StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to restack event {EventId}: {Message}", ev.Id, ex.Message);
                return false;
            }
        });

        return events.Count == 0 || matches * 2 > events.Count;
    }

    /// <summary>
    /// The signature found a stack, but before the change the event went to another one. When people decided differently
    /// about the two, such as ignoring one, the event stays in its old stack. Otherwise the old stack is merged into the new
    /// one, unless it also holds other problems.
    /// </summary>
    private async Task ResolvePreviousStackAsync(EventContext ctx, Stack stack, Dictionary<string, Stack?> previousStacks)
    {
        foreach (string hash in ctx.PreviousSignatureHashes)
        {
            if (stack.HasSignature(hash))
                continue;

            if (!previousStacks.TryGetValue(hash, out var previous))
            {
                previous = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, hash);
                previousStacks[hash] = previous;
            }

            if (previous is null || String.Equals(previous.Id, stack.Id, StringComparison.Ordinal) || stack.IsNotDuplicateOf(previous))
                continue;

            if (!HaveSameDecision(stack, previous))
            {
                ctx.Stack = previous;
                ctx.SignatureHash = hash;
                return;
            }

            if (!await _cache.AddAsync(GetComparedStacksCacheKey(stack, previous), true, _comparedStacksExpiration))
                continue;

            if (await HasSignatureAsync(ctx, previous, ctx.SignatureHash!))
                await _workItemQueue.EnqueueAsync(new MergeStacksWorkItem { OrganizationId = stack.OrganizationId, ProjectId = stack.ProjectId, TargetStackId = stack.Id, SourceStackId = previous.Id });
        }
    }

    /// <summary>Whether the stacks can be one without changing what anyone decided about either.</summary>
    internal static bool HaveSameDecision(Stack stack, Stack other)
        => IsActive(stack.Status) && IsActive(other.Status) || stack.Status == other.Status && stack.Status switch
        {
            StackStatus.Fixed => stack.DateFixed.Equals(other.DateFixed) && String.Equals(stack.FixedInVersion, other.FixedInVersion, StringComparison.OrdinalIgnoreCase),
            StackStatus.Snoozed => stack.SnoozeUntilUtc.Equals(other.SnoozeUntilUtc),
            _ => true
        };

    private static bool IsActive(StackStatus status) => status is StackStatus.Open or StackStatus.Regressed;

    private static void AddSourceSignature(EventContext ctx)
    {
        ctx.StackSignatureData.AddItemIfNotEmpty("Type", ctx.Event.Type);
        ctx.StackSignatureData.AddItemIfNotEmpty("Source", ctx.Event.Source);
    }

    /// <summary>
    /// Counts the stacks by message a log source started. Changing the project's rules starts a new count, so a rule added
    /// for a source that reached the limit works right away.
    /// </summary>
    internal static string GetLogMessageStacksKey(Project project, string? source)
    {
        string rules = String.IsNullOrWhiteSpace(project.StackingRules) && project.DisabledStackingRules is not { Count: > 0 }
            ? String.Empty
            : String.Concat(project.StackingRules, "\n\n", String.Join('\n', project.DisabledStackingRules ?? [])).ToSHA1();

        return String.Concat(GetLogMessageStacksKeyPrefix(project.Id), String.IsNullOrWhiteSpace(source) ? String.Empty : source.Trim().ToSHA1(), ":", rules);
    }

    private static string GetComparedStacksCacheKey(Stack stack, Stack previous) => String.Concat("Project:", stack.ProjectId, ":compared-stacks:", stack.Id, ":", previous.Id);

    internal static string GetLogMessageStacksKeyPrefix(string projectId) => String.Concat("Project:", projectId, ":log-message-stacks:");

    /// <summary>
    /// A stack that starts because an old one held more than one problem keeps what people decided about the old one: its
    /// status, fix, snooze, criticality, references and description. A log message or 404 only stays ignored, snoozed or
    /// discarded: its old stack held everything its source logged, so a new kind is still news.
    /// </summary>
    private void CarryOver(EventContext ctx, Stack previous, Stack stack)
    {
        if (!ctx.Event.IsError() && previous.Status is not (StackStatus.Ignored or StackStatus.Discarded or StackStatus.Snoozed))
        {
            // Every kind of message a source logs starts a stack at once. Only the kinds that show up later are news.
            if (previous.LastOccurrence.Add(_splitStackQuietPeriod).IsAfter(ctx.Event.Date.UtcDateTime))
            {
                ctx.PreviousStack = previous;
                stack.IsNewNotificationPending &= previous.IsNewNotificationPending;
            }

            return;
        }

        ctx.PreviousStack = previous;
        stack.Status = previous.Status;
        stack.PreviousStackId = previous.Id;
        stack.NotDuplicateStackIds = [previous.Id];
        stack.DateFixed = previous.DateFixed;
        stack.FixedInVersion = previous.FixedInVersion;
        stack.SnoozeUntilUtc = previous.SnoozeUntilUtc;
        stack.OccurrencesAreCritical = previous.OccurrencesAreCritical;
        stack.Description = previous.Description;
        foreach (string reference in previous.References)
        {
            if (!stack.References.Contains(reference))
                stack.References.Add(reference);
        }

        // People already know about the problem, so the new stack isn't reported as new, unless the old one was still
        // waiting for a notifying environment to report it.
        stack.IsNewNotificationPending &= previous.IsNewNotificationPending;
        stack.IsRegressionNotificationPending = previous.IsRegressionNotificationPending;
    }

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }

    internal static string GetNewStackLockKey(string projectId, string signatureHash)
    {
        return $"new-stack:{projectId}:{signatureHash}";
    }

    private sealed class StackInfo
    {
        public required bool IsNew { get; init; }
        public required bool ShouldSave { get; set; }
        public required Stack Stack { get; init; }
    }
}
