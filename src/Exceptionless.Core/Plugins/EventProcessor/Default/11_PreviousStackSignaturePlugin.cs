using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// For a project that upgraded its stacking version, computes the signature hashes the error had with each earlier
/// version. When the error starts a new stack, <see cref="AssignToStackAction"/> uses them to find the stack it used to
/// go to and carries its status over. A <c>@simple_error</c> is hashed here, before it becomes an <c>@error</c>;
/// <see cref="PreviousErrorStackSignaturePlugin"/> does the same for an <c>@error</c>.
/// </summary>
[Priority(11)]
public sealed class PreviousStackSignaturePlugin : EventProcessorPluginBase
{
    private readonly StackSignatureCalculator _calculator;

    public PreviousStackSignaturePlugin(StackSignatureCalculator calculator, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _calculator = calculator;
        ContinueOnError = true;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        // A rule change starts a new count of a log source's stacks, so messages from a source that reached the limit leave its stack.
        bool isLogAfterRuleChange = context.Event.IsLog() && context.Project.PreviousStackingSettings is { Count: > 0 };
        if ((context.Project.StackingVersionChangedUtc is null && !isLogAfterRuleChange) || context.StackSignatureData.Count > 0)
            return Task.CompletedTask;

        // Logs and 404s stacked by type and source before platform-aware stacking.
        if (context.Event.IsLog() || context.Event.IsNotFound())
        {
            if (context.Project.GetStackingVersion() >= StackingVersions.Platform)
            {
                var values = new List<string>(2);
                if (!String.IsNullOrEmpty(context.Event.Type))
                    values.Add(context.Event.Type);
                if (!String.IsNullOrEmpty(context.Event.Source))
                    values.Add(context.Event.Source);

                context.PreviousSignatureHashes = [values.ToSHA1()];
            }

            return Task.CompletedTask;
        }

        if (context.Event.IsError() && context.Event.Data?.ContainsKey(Event.KnownDataKeys.Error) != true)
            context.PreviousSignatureHashes = _calculator.GetPreviousErrorSignatureHashes(context.Event, context.Organization, context.Project);

        return Task.CompletedTask;
    }
}
