using Exceptionless.Core.Extensions;
using Exceptionless.Core.Messaging.Models;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Repositories;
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
        if (contexts.Count == 0)
            return;

        var stacksBySignatureHash = new Dictionary<string, StackInfo>();
        var stacksById = new Dictionary<string, StackInfo>();

        HashSet<(string ProjectId, string SignatureHash)>? signatureLookups = null;
        HashSet<string>? explicitStackIdLookups = null;

        foreach (var ctx in contexts)
        {
            if (String.IsNullOrEmpty(ctx.Event.StackId))
            {
                // only add default signature info if no other signature info has been added
                if (ctx.StackSignatureData.Count == 0)
                {
                    ctx.StackSignatureData.AddItemIfNotEmpty("Type", ctx.Event.Type);
                    ctx.StackSignatureData.AddItemIfNotEmpty("Source", ctx.Event.Source);
                }

                string signatureHash = ctx.StackSignatureData.Values.ToSHA1();
                ctx.SignatureHash = signatureHash;

                signatureLookups ??= new HashSet<(string ProjectId, string SignatureHash)>();
                signatureLookups.Add((ctx.Event.ProjectId, signatureHash));
            }
            else
            {
                explicitStackIdLookups ??= new HashSet<string>(StringComparer.Ordinal);
                explicitStackIdLookups.Add(ctx.Event.StackId);
            }
        }

        Dictionary<(string ProjectId, string SignatureHash), Stack?>? prefetchedBySignature = null;
        Dictionary<string, Stack?>? prefetchedById = null;
        int totalDistinctLookups = (signatureLookups?.Count ?? 0) + (explicitStackIdLookups?.Count ?? 0);
        if (totalDistinctLookups > 1)
        {
            var lookupTasks = new List<Task>(totalDistinctLookups);
            List<((string ProjectId, string SignatureHash) Key, Task<Stack?> Task)>? signatureTasks = null;
            List<(string StackId, Task<Stack?> Task)>? idTasks = null;

            if (signatureLookups is { Count: > 0 })
            {
                signatureTasks = new List<((string ProjectId, string SignatureHash), Task<Stack?>)>(signatureLookups.Count);
                foreach (var key in signatureLookups)
                {
                    var task = _stackRepository.GetStackBySignatureHashAsync(key.ProjectId, key.SignatureHash);
                    signatureTasks.Add((key, task));
                    lookupTasks.Add(task);
                }
            }

            if (explicitStackIdLookups is { Count: > 0 })
            {
                idTasks = new List<(string, Task<Stack?>)>(explicitStackIdLookups.Count);
                foreach (string stackId in explicitStackIdLookups)
                {
                    var task = _stackRepository.GetByIdAsync(stackId, o => o.Cache());
                    idTasks.Add((stackId, task));
                    lookupTasks.Add(task);
                }
            }

            await Task.WhenAll(lookupTasks);

            if (signatureTasks is not null)
            {
                prefetchedBySignature = new Dictionary<(string ProjectId, string SignatureHash), Stack?>(signatureTasks.Count);
                for (int i = 0; i < signatureTasks.Count; i++)
                    prefetchedBySignature[signatureTasks[i].Key] = await signatureTasks[i].Task;
            }

            if (idTasks is not null)
            {
                prefetchedById = new Dictionary<string, Stack?>(idTasks.Count, StringComparer.Ordinal);
                for (int i = 0; i < idTasks.Count; i++)
                    prefetchedById[idTasks[i].StackId] = await idTasks[i].Task;
            }
        }

        foreach (var ctx in contexts)
        {
            if (String.IsNullOrEmpty(ctx.Event.StackId))
            {
                string signatureHash = ctx.SignatureHash!;

                if (stacksBySignatureHash.TryGetValue(signatureHash, out var value))
                {
                    ctx.Stack = value.Stack;
                }
                else if (prefetchedBySignature is not null && prefetchedBySignature.TryGetValue((ctx.Event.ProjectId, signatureHash), out var prefetchedStack))
                {
                    ctx.Stack = prefetchedStack;
                }
                else
                {
                    ctx.Stack = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, signatureHash);
                }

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

                        if (ctx.Event.Type == Event.KnownTypes.Session)
                            stack.Status = StackStatus.Ignored;

                        ctx.Stack = stack;
                        await _stackRepository.AddAsync(stack, o => o.Cache());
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
                if (stacksById.TryGetValue(ctx.Event.StackId, out var existing))
                    ctx.Stack = existing.Stack;
                else if (prefetchedById is not null && prefetchedById.TryGetValue(ctx.Event.StackId, out var prefetchedStack))
                    ctx.Stack = prefetchedStack;
                else
                    ctx.Stack = await _stackRepository.GetByIdAsync(ctx.Event.StackId, o => o.Cache());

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
        foreach (var ctx in contexts)
        {
            if (!ctx.HasError && ctx.Stack is not null)
                ctx.Event.StackId = ctx.Stack.Id;
        }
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
