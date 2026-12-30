using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

[Priority(6)]
public class TruncateFieldsAction : EventPipelineActionBase
{
    /// <summary>
    /// Replaces every reference id that is not valid, so events that share it are not duplicates of each other.
    /// </summary>
    internal const string InvalidReferenceId = "invalid-reference-id";

    public TruncateFieldsAction(AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory) { }

    protected override bool IsCritical => true;

    public override Task ProcessAsync(EventContext ctx)
    {
        ctx.Event.Tags?.RemoveExcessTags();

        if (ctx.Event.Message is not null && ctx.Event.Message.Length > 2000)
            ctx.Event.Message = ctx.Event.Message.Truncate(2000);
        else if (String.IsNullOrEmpty(ctx.Event.Message))
            ctx.Event.Message = null;

        if (ctx.Event.Source is not null && ctx.Event.Source.Length > 2000)
            ctx.Event.Source = ctx.Event.Source.Truncate(2000);
        else if (String.IsNullOrEmpty(ctx.Event.Source))
            ctx.Event.Source = null;

        if (!ctx.Event.HasValidReferenceId())
        {
            ctx.Event.Data ??= new DataDictionary();
            ctx.Event.Data["InvalidReferenceId"] = ctx.Event.ReferenceId;
            ctx.Event.ReferenceId = InvalidReferenceId;
        }

        return Task.CompletedTask;
    }
}
