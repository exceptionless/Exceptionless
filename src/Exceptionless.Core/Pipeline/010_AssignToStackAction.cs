using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Messaging;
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
    private static readonly TimeSpan _continuedStackExpiration = TimeSpan.FromHours(1);

    private static readonly string StackTypeName = nameof(Stack);
    private readonly IStackRepository _stackRepository;
    private readonly FormattingPluginManager _formattingPluginManager;
    private readonly IMessagePublisher _publisher;
    private readonly ILockProvider _lockProvider;
    private readonly ICacheClient _cache;
    private readonly StackSignatureCalculator _signatureCalculator;

    public AssignToStackAction(IStackRepository stackRepository, FormattingPluginManager formattingPluginManager, IMessagePublisher publisher, AppOptions options, ILockProvider lockProvider, ICacheClient cache, StackSignatureCalculator signatureCalculator, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _stackRepository = stackRepository ?? throw new ArgumentNullException(nameof(stackRepository));
        _formattingPluginManager = formattingPluginManager ?? throw new ArgumentNullException(nameof(formattingPluginManager));
        _publisher = publisher;
        _lockProvider = lockProvider;
        _cache = cache;
        _signatureCalculator = signatureCalculator;
    }

    protected override bool IsCritical => true;

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        var stacksBySignatureHash = new Dictionary<string, StackInfo>();
        var stacksById = new Dictionary<string, StackInfo>();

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

                ctx.Stack = await GetStackAsync(signatureHash);

                if (ctx is { Stack: null, IsLogMessageSignature: true } && await _cache.GetAsync(GetLogMessageStacksKey(ctx.Project, ctx.Event.Source), 0L) >= MaximumLogMessageStacks)
                {
                    ctx.IsLogMessageSignature = false;
                    ctx.IsLogMessageLimitReached = true;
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
                    bool success = await _lockProvider.TryUsingAsync($"new-stack:{ctx.Event.ProjectId}:{signatureHash}", async () =>
                    {
                        // double check in case another process just created the stack
                        var newStack = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, signatureHash);
                        if (newStack is not null)
                        {
                            ctx.Stack = newStack;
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

                        ctx.PreviousStack = await GetPreviousStackAsync(ctx);
                        if (ctx.PreviousStack is not null)
                            CarryOver(ctx.PreviousStack, stack);

                        ctx.Stack = stack;
                        await _stackRepository.AddAsync(stack, o => o.Cache());

                        if (ctx.IsLogMessageSignature)
                            await _cache.IncrementAsync(GetLogMessageStacksKey(ctx.Project, ctx.Event.Source), 1L, _logMessageStacksExpiration);
                    }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));

                    if (!success)
                    {
                        ctx.SetError($"Unable to create new stack: project={ctx.Event.ProjectId} signature={signatureHash}");
                        continue;
                    }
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
            stacksBySignatureHash[ctx.SignatureHash!] = stackInfo;

            if (!ctx.IsNew)
                await ReopenMergedStackAsync(ctx, ctx.Stack);

            if (ctx.Stack!.Status == StackStatus.Discarded)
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

        // Set stack ids after they have been saved and created
        contexts.ForEach(ctx =>
        {
            ctx.Event.StackId = ctx.Stack!.Id;
        });
    }

    /// <summary>
    /// The stack the event went to before the project's stacking rules changed, or with an earlier stacking version, if
    /// there is one. After a version change, a log message or 404 continues its old source or path stack only to stay
    /// ignored, snoozed or discarded: the old stack held many kinds of message, so a new kind is still news.
    /// </summary>
    private async Task<Stack?> GetPreviousStackAsync(EventContext ctx)
    {
        var replacedHashes = GetReplacedSignatureHashes(ctx);
        var (stack, _) = await FindPreviousStackAsync(ctx, [.. replacedHashes, .. ctx.PreviousSignatureHashes]);
        if (stack is null || ctx.Event.IsError() || replacedHashes.Contains(stack.SignatureHash))
            return stack;

        return stack.Status is StackStatus.Ignored or StackStatus.Discarded or StackStatus.Snoozed ? stack : null;
    }

    /// <summary>
    /// The signatures the event had before the project's stacking rules changed. Only computed for an event that starts a
    /// stack or could reopen one, since most events don't need them.
    /// </summary>
    private IReadOnlyList<string> GetReplacedSignatureHashes(EventContext ctx)
    {
        // The stack for a source that logs too many kinds of message doesn't continue the stack of one kind.
        if (ctx.IsLogMessageLimitReached)
            return [];

        try
        {
            return _signatureCalculator.GetReplacedSignatureHashes(ctx.Event, ctx.Organization, ctx.Project, ctx.SignatureHash!);
        }
        catch (Exception ex)
        {
            // Losing the old stack's status is better than losing the event.
            _logger.LogError(ex, "Unable to compute the previous stack signatures: project={ProjectId}: {Message}", ctx.Project.Id, ex.Message);
            return [];
        }
    }

    /// <summary>
    /// The stack that holds what people decided about the event, and whether that differs from a status a newer stack took
    /// over from another error. A newer stack can combine errors, so its status only counts for this one when someone chose
    /// it there. Otherwise the search goes on to the stacks from before.
    /// </summary>
    /// <param name="ctx">The event.</param>
    /// <param name="signatureHashes">The signatures the event had before, newest first.</param>
    /// <param name="stack">The stack the event is in now, if there is one.</param>
    private async Task<(Stack? Stack, bool HasOtherStatus)> FindPreviousStackAsync(EventContext ctx, IReadOnlyList<string> signatureHashes, Stack? stack = null)
    {
        foreach (string hash in signatureHashes)
        {
            if (stack is not null && (stack.PreviousStackId is null || IsActive(stack.Status)))
                break;

            if (await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, hash) is not { } previous)
                continue;

            if (stack is not null && previous.Status != stack.Status && !String.Equals(previous.Id, stack.PreviousStackId, StringComparison.Ordinal))
                return (previous, true);

            stack = previous;
        }

        return (stack, false);
    }

    /// <summary>
    /// A new version or rule can put errors of several old stacks in one. That stack took over the status of whichever old one
    /// recurred first, so when an error arrives from another that people decided differently about, it reopens: ignoring
    /// one problem must not hide the other.
    /// </summary>
    private async Task ReopenMergedStackAsync(EventContext ctx, Stack stack)
    {
        if (stack.PreviousStackId is null || IsActive(stack.Status))
            return;

        IReadOnlyList<string> hashes = [.. GetReplacedSignatureHashes(ctx), .. ctx.PreviousSignatureHashes];
        if (hashes.Count == 0)
            return;

        // Ignored and discarded stacks can get many events, so an old signature is only looked up once in a while.
        string cacheKey = GetContinuedStackCacheKey(stack.Id, hashes.Count == 1 ? hashes[0] : hashes.ToSHA1());
        if (await _cache.ExistsAsync(cacheKey))
            return;

        var (previous, hasOtherStatus) = await FindPreviousStackAsync(ctx, hashes, stack);
        if (!hasOtherStatus)
        {
            await _cache.SetAsync(cacheKey, true, _continuedStackExpiration);
            return;
        }

        if (!await _stackRepository.ReopenAsync(stack))
        {
            // Another worker reopened it, or someone changed its status, since this copy was read. The rest of the batch
            // shares this instance, so update it instead of replacing it.
            if (await _stackRepository.GetByIdAsync(stack.Id, o => o.Cache(false)) is { } current)
                CopyStatus(current, stack);

            return;
        }

        _logger.LogInformation("Reopened stack {StackId}: it combines stacks {PreviousStackId} and {OtherStackId}, which had different statuses", stack.Id, stack.PreviousStackId, previous?.Id);
        stack.MarkOpen();
    }

    private static void CopyStatus(Stack source, Stack target)
    {
        target.Status = source.Status;
        target.SnoozeUntilUtc = source.SnoozeUntilUtc;
        target.FixedInVersion = source.FixedInVersion;
        target.DateFixed = source.DateFixed;
        target.IsNewNotificationPending = source.IsNewNotificationPending;
        target.IsRegressionNotificationPending = source.IsRegressionNotificationPending;
        target.PreviousStackId = source.PreviousStackId;
    }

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

    private static string GetContinuedStackCacheKey(string stackId, string previousSignatureHash) => String.Concat("Stack:", stackId, ":continued:", previousSignatureHash);

    internal static string GetLogMessageStacksKeyPrefix(string projectId) => String.Concat("Project:", projectId, ":log-message-stacks:");

    /// <summary>
    /// A stack that continues one from before a stacking version or rule change keeps what people decided about that one: its status,
    /// fix, snooze, criticality, references and description.
    /// </summary>
    private static void CarryOver(Stack previous, Stack stack)
    {
        stack.Status = previous.Status;
        stack.PreviousStackId = IsActive(previous.Status) ? null : previous.Id;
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

    private sealed class StackInfo
    {
        public required bool IsNew { get; init; }
        public required bool ShouldSave { get; set; }
        public required Stack Stack { get; init; }
    }
}
