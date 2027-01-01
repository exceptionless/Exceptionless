using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Computes the error signature hash an event would get with any stacking version, without changing the event. Used to
/// preview a version or rules, and to find the stack an error went to before the project upgraded.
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
    /// <param name="matchedRules">When set, collects the ids of the stacking rules that matched.</param>
    public string? GetErrorSignatureHash(PersistentEvent ev, int version, StackingSettings settings, ICollection<string>? matchedRules = null)
    {
        var simpleError = ev.GetSimpleError(_serializer, _logger);
        var error = Copy(ev.GetError(_serializer, _logger));
        string? userAgent = ev.GetSubmissionClient(_serializer, _logger)?.UserAgent;

        if (version < StackingVersions.Platform)
        {
            // Like ingestion with this version: raw traces on an @error are parsed, @simple_error is used as it is.
            if (error is not null)
                _engine.ParseRawStackTraces(error, _engine.DetectPlatform(error, version, userAgent), version);

            var signature = error is not null
                ? LegacyStackSignature.GetErrorSignature(error, _serializer, settings.UserNamespaces, settings.CommonMethods, flagSignatureTarget: false)
                : simpleError is not null ? LegacyStackSignature.GetSimpleErrorSignature(simpleError) : null;

            if (signature is not null && error is not null)
                LegacyStackSignature.ApplyAngularUnhandledRejection(signature, error, ev.GetSubmissionMethod(), ev.Message ?? error.Message);

            if (signature is null || signature.Count == 0 || signature.ContainsKey("NoStackingInformation"))
                return null;

            return LegacyStackSignature.ComputeHash(signature);
        }

        if (error is null && simpleError is not null)
            error = simpleError.ToError();

        if (error is null)
            return null;

        var platform = _engine.DetectPlatform(error, version, userAgent);
        _engine.ParseRawStackTraces(error, platform, version);
        var options = settings.ToOptions(version, platform.Name, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false) with { MatchedRules = matchedRules };
        return _engine.GetSignature(error, options)?.Hash;
    }

    /// <summary>The distinct hashes the event's error had with each stacking version before the project's, newest first.</summary>
    public IReadOnlyList<string> GetPreviousErrorSignatureHashes(PersistentEvent ev, Organization? organization, Project project)
    {
        var settings = GetSettings(organization, project);
        var hashes = new List<string>();
        for (int version = project.GetStackingVersion() - 1; version >= StackingVersions.Legacy; version--)
        {
            string? hash = GetErrorSignatureHash(ev, version, settings);
            if (hash is not null && !hashes.Contains(hash))
                hashes.Add(hash);
        }

        return hashes;
    }

    /// <summary>The platform the event's error stacks with, or null when nothing in the event says.</summary>
    public string? GetPlatform(PersistentEvent ev)
    {
        var error = ev.GetError(_serializer, _logger) ?? ev.GetSimpleError(_serializer, _logger)?.ToError();
        string? userAgent = ev.GetSubmissionClient(_serializer, _logger)?.UserAgent;
        var platform = _engine.DetectPlatform(error ?? new Error(), StackingVersions.Latest, userAgent);
        return error is null && ReferenceEquals(platform, _engine.FallbackPlatform) ? null : platform.Name;
    }

    /// <summary>A copy to parse, so the event's own error isn't changed when it holds an <see cref="Error"/> instance.</summary>
    private Error? Copy(Error? error)
        => error is null ? null : _serializer.Deserialize<Error>(_serializer.SerializeToString(error));

    /// <summary>
    /// The settings ingestion uses: organization data, overridden by project data, as <c>EventPipeline</c> loads them.
    /// </summary>
    public static StackingSettings GetSettings(Organization? organization, Project project)
    {
        return new StackingSettings(GetString(UserNamespacesKey), GetString(CommonMethodsKey), project.StackingRules, project.DisabledStackingRules);

        string? GetString(string key)
        {
            if (project.Data is not null && project.Data.TryGetValue(key, out object? value))
                return value?.ToString();

            return organization?.Data is not null && organization.Data.TryGetValue(key, out value) ? value?.ToString() : null;
        }
    }
}

/// <summary>
/// A project's stacking settings: user namespaces (applied after the built-in rules by platform-aware stacking) and
/// common methods (legacy stacking only) as comma-separated lists, its own stacking rules, and the built-in rules it
/// turned off.
/// </summary>
public sealed record StackingSettings(string? UserNamespaces, string? CommonMethods, string? Rules = null, IReadOnlyCollection<string>? DisabledRules = null)
{
    /// <summary>Rules being tested, used instead of <see cref="Rules"/>.</summary>
    public ProjectStackingRules? DraftRules { get; init; }

    public StackingOptions ToOptions(int version, string? platform, string? submissionMethod, string? eventMessage, bool flagSignatureTarget) => new()
    {
        Version = version,
        Platform = platform,
        SubmissionMethod = submissionMethod,
        EventMessage = eventMessage,
        ProjectRules = DraftRules ?? ProjectStackingRules.Get(Rules),
        NamespaceRules = LegacyStackingSettings.GetNamespaceRules(UserNamespaces),
        DisabledRules = DisabledRules ?? [],
        FlagSignatureTarget = flagSignatureTarget
    };
}
