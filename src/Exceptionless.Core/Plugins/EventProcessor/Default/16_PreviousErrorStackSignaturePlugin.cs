using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// For a project that can have stacks from before platform-aware stacking, computes the signature hash an <c>@error</c> had
/// then. It was computed after source maps were applied, so this runs after them too.
/// </summary>
[Priority(16)]
public sealed class PreviousErrorStackSignaturePlugin : EventProcessorPluginBase
{
    private readonly StackSignatureCalculator _calculator;
    private readonly TimeProvider _timeProvider;

    public PreviousErrorStackSignaturePlugin(StackSignatureCalculator calculator, TimeProvider timeProvider, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _calculator = calculator;
        _timeProvider = timeProvider;
        ContinueOnError = true;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        // A @simple_error was hashed as it arrived, by PreviousStackSignaturePlugin.
        if (!context.Project.CanHaveLegacyStacks() || context.StackSignatureData.Count > 0 || context.PreviousSignatureHashes.Count > 0 || !context.Event.IsError())
            return Task.CompletedTask;

        context.PreviousSignatureHashes = _calculator.GetLegacyErrorSignatureHashes(context.Event, context.Organization, context.Project, _timeProvider.GetUtcNow().UtcDateTime);
        return Task.CompletedTask;
    }
}
