using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// Detects the error's platform and parses raw stack traces into frames, before source maps are applied and the
/// stack signature is computed. On projects using platform stacking, a <c>@simple_error</c> becomes an <c>@error</c>.
/// </summary>
[Priority(12)]
public sealed class ErrorParsingPlugin : EventProcessorPluginBase
{
    public const string PlatformPropertyName = "StackingPlatform";

    private readonly StackingEngine _engine;
    private readonly ITextSerializer _serializer;

    public ErrorParsingPlugin(StackingEngine engine, ITextSerializer serializer, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _engine = engine;
        _serializer = serializer;
        ContinueOnError = true;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        if (context.Event.Data is null)
            return Task.CompletedTask;

        int version = context.Project.GetStackingVersion();
        var error = context.Event.GetError(_serializer, _logger);
        bool modified = false;
        if (error is null)
        {
            if (version < StackingVersions.Platform)
                return Task.CompletedTask;

            var simpleError = context.Event.GetSimpleError(_serializer, _logger);
            if (simpleError is null)
                return Task.CompletedTask;

            error = simpleError.ToError();
            modified = true;
        }

        string? userAgent = context.Event.GetSubmissionClient(_serializer, _logger)?.UserAgent;
        var platform = _engine.DetectPlatform(error, version, userAgent);
        modified |= _engine.ParseRawStackTraces(error, platform, version);

        // Saved also when the trace turned out to be another platform's than the client named, so a preview reads the
        // parsed frames the same way.
        if (!ReferenceEquals(platform, _engine.FallbackPlatform) && !ReferenceEquals(platform, _engine.GetPlatform(error.Platform)))
        {
            error.Platform = platform.Name;
            modified = true;
        }

        context.SetProperty(PlatformPropertyName, platform.Name);

        // GetError deserializes a copy, so changes only persist when written back. The @simple_error goes last: when
        // parsing fails, the event keeps it.
        if (modified)
        {
            context.Event.SetError(error);
            context.Event.Data.Remove(Event.KnownDataKeys.SimpleError);
        }

        return Task.CompletedTask;
    }
}
