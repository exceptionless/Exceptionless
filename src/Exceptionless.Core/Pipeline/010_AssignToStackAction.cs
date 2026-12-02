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
                    {
                        ctx.StackSignatureData.AddItemIfNotEmpty("Type", ctx.Event.Type);
                        ctx.StackSignatureData.AddItemIfNotEmpty("Source", ctx.Event.Source);
                    }

                    signatureHash = ctx.StackSignatureData.Values.ToSHA1();
                    ctx.SignatureHash = signatureHash;
                }

                if (stacksBySignatureHash.TryGetValue(signatureHash, out var value))
                {
                    ctx.Stack = value.Stack;
                }
                else
                {
                    ctx.Stack = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, signatureHash);
                }

                // After a stacking upgrade, keep using the stack the previous signature found, under the new signature.
                if (ctx.Stack is null && !String.IsNullOrEmpty(ctx.PreviousSignatureHash) && ctx.PreviousSignatureHash != signatureHash)
                    ctx.Stack = await MoveStackToNewSignatureAsync(ctx, signatureHash, ctx.PreviousSignatureHash);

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

    public override Task ProcessAsync(EventContext ctx)
    {
        return Task.CompletedTask;
    }

    private async Task<Stack?> MoveStackToNewSignatureAsync(EventContext ctx, string signatureHash, string previousSignatureHash)
    {
        Stack? stack = null;
        bool success = await _lockProvider.TryUsingAsync($"move-stack:{ctx.Event.ProjectId}:{previousSignatureHash}", async () =>
        {
            // Another event may have moved it already.
            stack = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, signatureHash);
            if (stack is not null)
                return;

            var previous = await _stackRepository.GetStackBySignatureHashAsync(ctx.Event.ProjectId, previousSignatureHash);
            if (previous is null)
                return;

            _logger.LogInformation("Moving stack {StackId} to signature {SignatureHash} from {PreviousSignatureHash}", previous.Id, signatureHash, previousSignatureHash);
            await _stackRepository.ChangeSignatureAsync(previous, signatureHash, new SettingsDictionary(ctx.StackSignatureData));
            stack = previous;
        }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));

        if (!success)
            _logger.LogWarning("Unable to acquire the lock to move stack signature {PreviousSignatureHash} to {SignatureHash}", previousSignatureHash, signatureHash);

        return stack;
    }

    private sealed class StackInfo
    {
        public required bool IsNew { get; init; }
        public required bool ShouldSave { get; set; }
        public required Stack Stack { get; init; }
    }
}
