using Exceptionless.Core.Extensions;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// For a project that upgraded its stacking version, computes the signature hashes the error had with each earlier
/// version, before the error is parsed. When the error starts a new stack, <see cref="AssignToStackAction"/> uses them
/// to find the stack it used to go to and carries its status over.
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
        if (context.Project.StackingVersionChangedUtc is null || context.StackSignatureData.Count > 0)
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

        if (!context.Event.IsError())
            return Task.CompletedTask;

        var settings = new StackingSettings(GetStringProperty(context, StackSignatureCalculator.UserNamespacesKey), GetStringProperty(context, StackSignatureCalculator.CommonMethodsKey), context.Project.StackingRules, context.Project.DisabledStackingRules);
        var hashes = new List<string>();
        for (int version = context.Project.GetStackingVersion() - 1; version >= StackingVersions.Legacy; version--)
        {
            string? hash = _calculator.GetErrorSignatureHash(context.Event, version, settings);
            if (hash is not null && !hashes.Contains(hash))
                hashes.Add(hash);
        }

        context.PreviousSignatureHashes = hashes;
        return Task.CompletedTask;
    }

    private static string? GetStringProperty(EventContext context, string name)
        => context.HasProperty(name) ? context.GetProperty(name)?.ToString() : null;
}
