using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// For a project that upgraded its stacking version, computes the signature hashes an <c>@error</c> had with each
/// earlier version. Earlier versions stacked after source maps were applied, so this runs after them too.
/// </summary>
[Priority(16)]
public sealed class PreviousErrorStackSignaturePlugin : EventProcessorPluginBase
{
    private readonly StackSignatureCalculator _calculator;

    public PreviousErrorStackSignaturePlugin(StackSignatureCalculator calculator, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _calculator = calculator;
        ContinueOnError = true;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        // A @simple_error was hashed as it arrived, by PreviousStackSignaturePlugin.
        if (context.Project.StackingVersionChangedUtc is null || context.StackSignatureData.Count > 0 || context.PreviousSignatureHashes.Count > 0 || !context.Event.IsError())
            return Task.CompletedTask;

        context.PreviousSignatureHashes = _calculator.GetPreviousErrorSignatureHashes(context.Event, context.Organization, context.Project);
        return Task.CompletedTask;
    }
}
