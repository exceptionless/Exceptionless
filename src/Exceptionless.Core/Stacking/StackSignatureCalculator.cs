using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Computes the error signature hash an event would get with any stacking version, without changing the event. Used to
/// find a stack by its previous signature after a version change, and to preview what an upgrade would do.
/// </summary>
public sealed class StackSignatureCalculator
{
    public const string UserNamespacesKey = "UserNamespaces";
    public const string CommonMethodsKey = "CommonMethods";

    private readonly StackingEngine _engine;
    private readonly ITextSerializer _serializer;
    private readonly ILogger _logger;

    public StackSignatureCalculator(StackingEngine engine, ITextSerializer serializer, ILogger<StackSignatureCalculator> logger)
    {
        _engine = engine;
        _serializer = serializer;
        _logger = logger;
    }

    /// <summary>
    /// The hash, or null when the event doesn't stack by its error (it has none, or nothing to stack by).
    /// </summary>
    /// <param name="ev">The event. Not modified.</param>
    /// <param name="version">The stacking version.</param>
    /// <param name="settings">The project's stacking settings.</param>
    /// <param name="originalSimpleError">The <c>@simple_error</c> the event arrived with, when it was converted to <c>@error</c>.</param>
    public string? GetErrorSignatureHash(PersistentEvent ev, int version, StackingSettings settings, SimpleError? originalSimpleError = null)
    {
        var simpleError = originalSimpleError ?? ev.GetSimpleError(_serializer, _logger);
        var error = originalSimpleError is null ? ev.GetError(_serializer, _logger) : null;

        if (version < StackingVersions.Platform)
        {
            var signature = error is not null
                ? LegacyStackSignature.GetErrorSignature(error, _serializer, settings.UserNamespaces, settings.CommonMethods, flagSignatureTarget: false)
                : simpleError is not null ? LegacyStackSignature.GetSimpleErrorSignature(simpleError) : null;

            if (signature is null || signature.Count == 0 || signature.ContainsKey("NoStackingInformation"))
                return null;

            return LegacyStackSignature.ComputeHash(signature);
        }

        error ??= ev.GetError(_serializer, _logger);
        if (error is null && simpleError is not null)
            error = ErrorParsingPlugin.ToError(simpleError);

        if (error is null)
            return null;

        var platform = _engine.DetectPlatform(error, ev.GetSubmissionClient(_serializer, _logger)?.UserAgent);
        _engine.ParseRawStackTraces(error, platform);
        return _engine.GetSignature(error, settings.ToOptions(version, platform.Name, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false))?.Hash;
    }

    public static StackingSettings GetSettings(Project project)
    {
        return new StackingSettings(GetString(project.Data, UserNamespacesKey), GetString(project.Data, CommonMethodsKey), project.StackingRules);

        static string? GetString(DataDictionary? data, string key) => data is not null && data.TryGetValue(key, out object? value) ? value?.ToString() : null;
    }
}

/// <summary>A project's stacking settings: user namespaces and common methods as comma-separated lists, and its stacking rules.</summary>
public sealed record StackingSettings(string? UserNamespaces, string? CommonMethods, string? Rules = null)
{
    public StackingOptions ToOptions(int version, string? platform, string? submissionMethod, string? eventMessage, bool flagSignatureTarget) => new()
    {
        Version = version,
        Platform = platform,
        SubmissionMethod = submissionMethod,
        EventMessage = eventMessage,
        UserNamespaces = UserNamespaces?.SplitAndTrim([',']) ?? [],
        CommonMethods = CommonMethods?.SplitAndTrim([',']) ?? [],
        ProjectRules = ProjectStackingRules.Get(Rules),
        FlagSignatureTarget = flagSignatureTarget
    };
}
