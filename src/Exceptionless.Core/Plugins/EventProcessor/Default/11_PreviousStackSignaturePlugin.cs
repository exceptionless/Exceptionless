using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// For a project that can have stacks from before platform-aware stacking, computes the signature hash the event had then, so
/// <see cref="AssignToStackAction"/> finds the stack it went to. A <c>@simple_error</c> is hashed here, before it becomes
/// an <c>@error</c>; <see cref="PreviousErrorStackSignaturePlugin"/> does the same for an <c>@error</c>.
/// </summary>
[Priority(11)]
public sealed class PreviousStackSignaturePlugin : EventProcessorPluginBase
{
    private readonly StackSignatureCalculator _calculator;
    private readonly TimeProvider _timeProvider;

    public PreviousStackSignaturePlugin(StackSignatureCalculator calculator, TimeProvider timeProvider, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _calculator = calculator;
        _timeProvider = timeProvider;
        ContinueOnError = true;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        if (!context.Project.CanHaveLegacyStacks() || context.StackSignatureData.Count > 0)
            return Task.CompletedTask;

        // Logs and 404s stacked by type and source.
        if (context.Event.IsLog() || context.Event.IsNotFound())
        {
            string?[] values = [context.Event.Type, context.Event.Source];
            context.PreviousSignatureHashes = [values.Where(v => !String.IsNullOrEmpty(v)).ToSHA1()];
            return Task.CompletedTask;
        }

        if (context.Event.IsError() && context.Event.Data?.ContainsKey(Event.KnownDataKeys.Error) != true)
            context.PreviousSignatureHashes = _calculator.GetLegacyErrorSignatureHashes(context.Event, context.Organization, context.Project, _timeProvider.GetUtcNow().UtcDateTime);

        return Task.CompletedTask;
    }
}
