using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;
using Exceptionless.DateTimeExtensions;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Computes the signature hash an event's error gets, or had with legacy stacking, without changing the event. Used to test
/// rules, and to find the stack an error went to before its signature changed.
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

    /// <summary>The event data a signature is computed from.</summary>
    public static IReadOnlyList<string> DataKeys { get; } =
    [
        Event.KnownDataKeys.Error, Event.KnownDataKeys.SimpleError, Event.KnownDataKeys.SubmissionMethod, Event.KnownDataKeys.SubmissionClient,
        Event.KnownDataKeys.ManualStackingInfo
    ];

    /// <summary>
    /// The hash, or null when the event doesn't stack by its error (it has none, nothing to stack by, or manual stacking).
    /// </summary>
    /// <param name="ev">The event. Not modified.</param>
    /// <param name="settings">The project's stacking settings.</param>
    /// <param name="matchedRules">When set, collects the ids of the stacking rules that matched.</param>
    public string? GetErrorSignatureHash(PersistentEvent ev, StackingSettings settings, ICollection<string>? matchedRules = null)
    {
        if (ev.Data?.ContainsKey(Event.KnownDataKeys.ManualStackingInfo) == true)
            return null;

        var error = Copy(ev.GetError(_serializer, _logger)) ?? ev.GetSimpleError(_serializer, _logger)?.ToError();
        if (error is null)
            return null;

        var platform = _engine.DetectPlatform(error, StackingVersions.Latest, ev.GetSubmissionClient(_serializer, _logger)?.UserAgent);
        _engine.ParseRawStackTraces(error, platform, StackingVersions.Latest);
        var options = settings.ToOptions(platform.Name, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false) with { MatchedRules = matchedRules };
        return _engine.GetSignature(error, options)?.Hash;
    }

    /// <summary>The distinct hashes the event's error had with legacy stacking, with the current settings and the ones before.</summary>
    public IReadOnlyList<string> GetLegacyErrorSignatureHashes(PersistentEvent ev, Organization? organization, Project project, DateTime utcNow)
    {
        var simpleError = ev.GetSimpleError(_serializer, _logger);
        var error = Copy(ev.GetError(_serializer, _logger));

        // Like ingestion did: raw traces on an @error are parsed, a @simple_error is used as it is.
        if (error is not null)
            _engine.ParseRawStackTraces(error, _engine.DetectPlatform(error, StackingVersions.Legacy, ev.GetSubmissionClient(_serializer, _logger)?.UserAgent), StackingVersions.Legacy);

        var hashes = new List<string>(1);
        foreach (var settings in GetPreviousSettings(organization, project, utcNow).Prepend(GetSettings(organization, project)).DistinctBy(s => (s.UserNamespaces, s.CommonMethods)))
        {
            var signature = error is not null
                ? LegacyStackSignature.GetErrorSignature(error, _serializer, settings.UserNamespaces, settings.CommonMethods, flagSignatureTarget: false)
                : simpleError is not null ? LegacyStackSignature.GetSimpleErrorSignature(simpleError) : null;

            if (signature is not null && error is not null)
                LegacyStackSignature.ApplyAngularUnhandledRejection(signature, error, ev.GetSubmissionMethod(), ev.Message ?? error.Message);

            if (signature is null || signature.Count == 0 || signature.ContainsKey("NoStackingInformation"))
                continue;

            string hash = LegacyStackSignature.ComputeHash(signature);
            if (!hashes.Contains(hash))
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
    /// The settings the project used before its recent changes, newest first. Old stacks that didn't get an error since the
    /// change are only found with them.
    /// </summary>
    public static IEnumerable<StackingSettings> GetPreviousSettings(Organization? organization, Project project, DateTime utcNow)
    {
        if (project.PreviousStackingSettings is not { Count: > 0 } previousSettings)
            return [];

        var current = GetSettings(organization, project);
        return previousSettings
            .Where(p => p.ChangedUtc.Add(PreviousStackingSettings.Lifetime).IsAfter(utcNow))
            .Select(p => new StackingSettings(p.UserNamespaces ?? GetOrganizationSetting(organization, UserNamespacesKey), p.CommonMethods ?? GetOrganizationSetting(organization, CommonMethodsKey), p.Rules, p.DisabledRules))
            .Where(p => !p.IsSame(current));
    }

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

            return GetOrganizationSetting(organization, key);
        }
    }

    private static string? GetOrganizationSetting(Organization? organization, string key)
        => organization?.Data is not null && organization.Data.TryGetValue(key, out object? value) ? value?.ToString() : null;
}

/// <summary>
/// A project's stacking settings: the user namespaces and common methods older projects have, as comma-separated lists, its
/// own stacking rules, and the built-in rules it turned off.
/// </summary>
public sealed record StackingSettings(string? UserNamespaces, string? CommonMethods, string? Rules = null, IReadOnlyCollection<string>? DisabledRules = null)
{
    /// <summary>Rules being tested, used instead of <see cref="Rules"/>.</summary>
    public ProjectStackingRules? DraftRules { get; init; }

    public bool IsSame(StackingSettings other)
        => String.Equals(UserNamespaces, other.UserNamespaces, StringComparison.Ordinal) && String.Equals(CommonMethods, other.CommonMethods, StringComparison.Ordinal)
            && String.Equals(Rules, other.Rules, StringComparison.Ordinal) && (DisabledRules ?? []).SequenceEqual(other.DisabledRules ?? [], StringComparer.Ordinal);

    public StackingOptions ToOptions(string? platform, string? submissionMethod, string? eventMessage, bool flagSignatureTarget) => new()
    {
        Platform = platform,
        SubmissionMethod = submissionMethod,
        EventMessage = eventMessage,
        ProjectRules = DraftRules ?? ProjectStackingRules.Get(Rules),
        SettingRules = LegacyStackingSettings.GetRules(UserNamespaces, CommonMethods),
        DisabledRules = DisabledRules ?? [],
        FlagSignatureTarget = flagSignatureTarget
    };
}
