using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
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
    public const string ConvertedSimpleErrorPropertyName = "ConvertedSimpleError";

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

        var error = context.Event.GetError(_serializer, _logger);
        if (error is null)
        {
            if (context.Project.GetStackingVersion() < StackingVersions.Platform)
                return Task.CompletedTask;

            var simpleError = context.Event.GetSimpleError(_serializer, _logger);
            if (simpleError is null)
                return Task.CompletedTask;

            error = ToError(simpleError);
            context.Event.Data.Remove(Event.KnownDataKeys.SimpleError);
            context.SetProperty(ConvertedSimpleErrorPropertyName, simpleError);
        }

        string? userAgent = context.Event.GetSubmissionClient(_serializer, _logger)?.UserAgent;
        var platform = _engine.DetectPlatform(error, userAgent);
        _engine.ParseRawStackTraces(error, platform);

        if (error.Platform is null && !ReferenceEquals(platform, _engine.FallbackPlatform))
            error.Platform = platform.Name;

        context.SetProperty(PlatformPropertyName, platform.Name);
        context.Event.SetError(error);
        return Task.CompletedTask;
    }

    internal static Error ToError(SimpleError simpleError)
    {
        var error = new Error();
        CopyTo(simpleError, error);
        return error;
    }

    private static void CopyTo(SimpleError source, InnerError target)
    {
        target.Type = source.Type;
        target.Message = source.Message;
        target.RawStackTrace = source.StackTrace;
        target.Data = source.Data;
        target.StackTrace = [];

        if (source.Inner is not null)
        {
            target.Inner = new InnerError();
            CopyTo(source.Inner, target.Inner);
        }
    }
}
