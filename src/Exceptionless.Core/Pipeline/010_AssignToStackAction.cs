using System.Collections.Concurrent;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Validation;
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
    private const int MaxConcurrentStackCreations = 10;
    private static readonly TimeSpan StackLockExpiration = TimeSpan.FromSeconds(5);
    private static readonly string StackTypeName = nameof(Stack);
    private readonly IStackRepository _stackRepository;
    private readonly FormattingPluginManager _formattingPluginManager;
    private readonly IMessagePublisher _publisher;
    private readonly ILockProvider _lockProvider;

    public AssignToStackAction(IStackRepository stackRepository, FormattingPluginManager formattingPluginManager, IMessagePublisher publisher, AppOptions options, ILockProvider lockProvider, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _stackRepository = stackRepository ?? throw new ArgumentNullException(nameof(stackRepository));
        _formattingPluginManager = formattingPluginManager ?? throw new ArgumentNullException(nameof(formattingPluginManager));
        _publisher = publisher;
        _lockProvider = lockProvider;
    }

    protected override bool IsCritical => true;

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        var stacksBySignatureHash = new Dictionary<string, StackInfo>();
        var stacksById = new Dictionary<string, StackInfo>();

        await LoadStacksAsync(contexts);
        var creationErrors = new ConcurrentQueue<Exception>();
        await CreateMissingStacksAsync(contexts, creationErrors);

        var failedContexts = new Dictionary<string, EventContext>();
        foreach (var ctx in contexts)
        {
            if (String.IsNullOrEmpty(ctx.Event.StackId))
            {
                if (stacksBySignatureHash.TryGetValue(ctx.SignatureHash!, out var value))
                    ctx.Stack = value.Stack;
                else if (failedContexts.TryGetValue(ctx.SignatureHash!, out var failed))
                    ctx.SetError(failed.ErrorMessage!, failed.Exception); // Waiting for the same lock with every event could take longer than the queue holds this post for us.
                else if (ctx is { Stack: null, HasError: false })
                    await CreateStackAsync(ctx, creationErrors); // The first event with this signature was invalid, so try again.

                if (ctx.Stack is null)
                {
                    // An invalid event says nothing about the next event with the same signature.
                    if (ctx.Exception is not MiniValidatorException)
                        failedContexts.TryAdd(ctx.SignatureHash!, ctx);

                    continue;
                }
            }
            else
            {
                if (ctx.Stack is null || !String.Equals(ctx.Stack.ProjectId, ctx.Event.ProjectId, StringComparison.Ordinal))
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

        // Set stack ids after they have been saved and created. An event that could not be assigned has an error and no stack.
        foreach (var ctx in contexts.Where(c => c.Stack is not null))
            ctx.Event.StackId = ctx.Stack!.Id;
    }

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    /// Sets the signature and the existing stack of every event.
    /// </summary>
    private async Task LoadStacksAsync(ICollection<EventContext> contexts)
    {
        foreach (var ctx in contexts.Where(c => String.IsNullOrEmpty(c.Event.StackId)))
        {
            // only add default signature info if no other signature info has been added
            if (ctx.StackSignatureData.Count is 0)
            {
                ctx.StackSignatureData.AddItemIfNotEmpty("Type", ctx.Event.Type);
                ctx.StackSignatureData.AddItemIfNotEmpty("Source", ctx.Event.Source);
            }

            ctx.SignatureHash = ctx.StackSignatureData.Values.ToSHA1();
        }

        foreach (var projectContexts in contexts.Where(c => String.IsNullOrEmpty(c.Event.StackId)).GroupBy(c => c.Event.ProjectId))
        {
            var stacks = await _stackRepository.GetStacksBySignatureHashAsync(projectContexts.Key, projectContexts.Select(c => c.SignatureHash!).ToHashSet(StringComparer.Ordinal));
            foreach (var ctx in projectContexts)
                ctx.Stack = stacks.GetValueOrDefault(ctx.SignatureHash!);
        }

        string[] stackIds = contexts.Where(c => !String.IsNullOrEmpty(c.Event.StackId)).Select(c => c.Event.StackId).Distinct(StringComparer.Ordinal).ToArray();
        if (stackIds.Length is 0)
            return;

        var stacksById = (await _stackRepository.GetByIdsAsync(stackIds, o => o.Cache())).ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (var ctx in contexts.Where(c => !String.IsNullOrEmpty(c.Event.StackId)))
            ctx.Stack = stacksById.GetValueOrDefault(ctx.Event.StackId);
    }

    /// <summary>
    /// Creates a stack for the first event of every signature that has none. Each stack has its own lock, so waiting for one does not hold up
    /// or fail the others.
    /// </summary>
    private Task CreateMissingStacksAsync(ICollection<EventContext> contexts, ConcurrentQueue<Exception> creationErrors)
    {
        var signatureHashes = new HashSet<string>(StringComparer.Ordinal);
        var contextsWithoutStack = new List<EventContext>();
        foreach (var ctx in contexts)
        {
            // An event that names its stack also provides the stack for later events with the same signature.
            if (!String.IsNullOrEmpty(ctx.Event.StackId))
            {
                if (ctx.Stack is not null && String.Equals(ctx.Stack.ProjectId, ctx.Event.ProjectId, StringComparison.Ordinal))
                    signatureHashes.Add(ctx.Stack.SignatureHash);
            }
            else if (signatureHashes.Add(ctx.SignatureHash!) && ctx.Stack is null)
            {
                contextsWithoutStack.Add(ctx);
            }
        }

        return Parallel.ForEachAsync(contextsWithoutStack, new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentStackCreations }, async (ctx, _) => await CreateStackAsync(ctx, creationErrors));
    }

    private async Task CreateStackAsync(EventContext ctx, ConcurrentQueue<Exception> creationErrors)
    {
        // Waiting for every stack while Elasticsearch is failing could take longer than the queue holds this post for us.
        if (creationErrors.TryPeek(out var creationError))
        {
            ctx.SetError(creationError.Message, creationError);
            return;
        }

        try
        {
            await FindOrCreateStackAsync(ctx);
        }
        catch (Exception ex)
        {
            // Only this event is retried. Failing the batch would process events again whose stacks were just created.
            ctx.Stack = null;
            ctx.IsNew = false;
            ctx.SetError(ex.Message, ex);

            // An invalid event says nothing about the other stacks.
            if (ex is not MiniValidatorException)
                creationErrors.Enqueue(ex);
        }
    }

    private async Task FindOrCreateStackAsync(EventContext ctx)
    {
        string signatureHash = ctx.SignatureHash!;
        string lockName = $"new-stack:{ctx.Event.ProjectId}:{signatureHash}";

        // Create the new stack in a distributed lock. The lock provider can miss a release when several posts ask for the same lock at once,
        // and then sleeps for 3 seconds. Creating a stack takes a few milliseconds, so ask again after a short wait.
        bool success = await _lockProvider.TryUsingAsync(lockName, CreateStackIfMissingAsync, StackLockExpiration, TimeSpan.FromMilliseconds(250))
            || await _lockProvider.TryUsingAsync(lockName, CreateStackIfMissingAsync, StackLockExpiration, TimeSpan.FromSeconds(10));

        if (!success)
            ctx.SetError($"Unable to create new stack: project={ctx.Event.ProjectId} signature={signatureHash}");

        async Task CreateStackIfMissingAsync()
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

            string title = _formattingPluginManager.GetStackTitle(ctx.Event);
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

            if (String.Equals(ctx.Event.Type, Event.KnownTypes.Session, StringComparison.Ordinal))
                stack.Status = StackStatus.Ignored;

            ctx.Stack = stack;
            await _stackRepository.AddAsync(stack, o => o.Cache());
        }
    }

    private sealed class StackInfo
    {
        public required bool IsNew { get; init; }
        public required bool ShouldSave { get; set; }
        public required Stack Stack { get; init; }
    }
}
