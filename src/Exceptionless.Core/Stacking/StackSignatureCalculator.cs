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
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    public StackSignatureCalculator(StackingEngine engine, ITextSerializer serializer, TimeProvider timeProvider, ILogger<StackSignatureCalculator> logger)
    {
        _engine = engine;
        _serializer = serializer;
        _timeProvider = timeProvider;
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
        => GetErrorSignatureHash(_engine, ev, version, settings, matchedRules);

    private string? GetErrorSignatureHash(StackingEngine engine, PersistentEvent ev, int version, StackingSettings settings, ICollection<string>? matchedRules)
    {
        var simpleError = ev.GetSimpleError(_serializer, _logger);
        var error = Copy(ev.GetError(_serializer, _logger));
        string? userAgent = ev.GetSubmissionClient(_serializer, _logger)?.UserAgent;

        if (version < StackingVersions.Platform)
        {
            // Like ingestion with this version: raw traces on an @error are parsed, @simple_error is used as it is.
            if (error is not null)
                engine.ParseRawStackTraces(error, engine.DetectPlatform(error, version, userAgent), version);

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

        var platform = engine.DetectPlatform(error, version, userAgent);
        engine.ParseRawStackTraces(error, platform, version);
        var options = settings.ToOptions(version, platform.Name, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false) with { MatchedRules = matchedRules };
        return engine.GetSignature(error, options)?.Hash;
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

    /// <summary>
    /// The distinct hashes an error or log message had with the same stacking version, before the project's stacking settings
    /// or the built-in rules last changed, newest first. Leaves out <paramref name="currentHash"/>, so it's empty when the
    /// changes didn't affect the event. Reads the event as it's stored, so it can run after the event plugins.
    /// </summary>
    public IReadOnlyList<string> GetReplacedSignatureHashes(PersistentEvent ev, Organization? organization, Project project, string currentHash)
    {
        ArgumentNullException.ThrowIfNull(ev);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrEmpty(currentHash);

        int version = project.GetStackingVersion();
        if (version < StackingVersions.Platform || !(ev.IsError() || ev.IsLog()) || ev.Data?.ContainsKey(Event.KnownDataKeys.ManualStackingInfo) == true)
            return [];

        var current = GetSettings(organization, project);
        var previous = project.GetPreviousStackingSettings(_timeProvider.GetUtcNow().UtcDateTime)
            .Select(p => current with
            {
                Rules = p.Rules,
                DisabledRules = p.DisabledRules,
                UserNamespaces = p.UserNamespaces ?? GetString(organization?.Data, UserNamespacesKey)
            })
            .ToList();
        if (previous.Count == 0 && _engine.Previous is null)
            return [];

        var hashes = new List<string>();
        if (_engine.Previous is not null)
            AddHash(_engine.Previous, current);

        foreach (var settings in previous)
        {
            AddHash(_engine, settings);
            if (_engine.Previous is not null)
                AddHash(_engine.Previous, settings);
        }

        return hashes;

        void AddHash(StackingEngine engine, StackingSettings settings)
        {
            string? hash = ev.IsLog() ? GetLogSignatureHash(engine, ev, version, settings) : GetErrorSignatureHash(engine, ev, version, settings, matchedRules: null);
            if (hash is not null && !String.Equals(hash, currentHash, StringComparison.Ordinal) && !hashes.Contains(hash))
                hashes.Add(hash);
        }
    }

    private static string GetLogSignatureHash(StackingEngine engine, PersistentEvent ev, int version, StackingSettings settings)
    {
        // Like ingestion, which doesn't use User Namespaces for logs and hashes the values alone when there is only a type and source.
        var options = (settings with { UserNamespaces = null }).ToOptions(version, null, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false);
        var data = engine.GetLogSignature(ev.Source, ev.GetLevel(), ev.Message, options);
        return data.Any(d => d.Key is not ("Type" or "Source")) ? StackingResult.ComputeHash(data) : data.Select(d => d.Value).ToSHA1();
    }

    /// <summary>The platform the event's error stacks with, or null when it has no error.</summary>
    public string? GetPlatform(PersistentEvent ev)
    {
        var error = ev.GetError(_serializer, _logger) ?? ev.GetSimpleError(_serializer, _logger)?.ToError();
        if (error is null)
            return null;

        string? userAgent = ev.GetSubmissionClient(_serializer, _logger)?.UserAgent;
        return _engine.DetectPlatform(error, StackingVersions.Latest, userAgent).Name;
    }

    /// <summary>A copy to parse, so the event's own error isn't changed when it holds an <see cref="Error"/> instance.</summary>
    private Error? Copy(Error? error)
        => error is null ? null : _serializer.Deserialize<Error>(_serializer.SerializeToString(error));

    /// <summary>
    /// The settings ingestion uses: organization data, overridden by project data, as <c>EventPipeline</c> loads them.
    /// </summary>
    public static StackingSettings GetSettings(Organization? organization, Project project)
    {
        return new StackingSettings(GetSetting(UserNamespacesKey), GetSetting(CommonMethodsKey), project.StackingRules, project.DisabledStackingRules);

        string? GetSetting(string key) => project.Data?.ContainsKey(key) == true ? GetString(project.Data, key) : GetString(organization?.Data, key);
    }

    private static string? GetString(DataDictionary? data, string key)
        => data is not null && data.TryGetValue(key, out object? value) ? value?.ToString() : null;
}

/// <summary>
/// A project's stacking settings: user namespaces (applied after the built-in rules by platform-aware stacking) and
/// common methods (legacy stacking only) as comma-separated lists, its own stacking rules, and the built-in rules it
/// turned off.
/// </summary>
public sealed record StackingSettings(string? UserNamespaces, string? CommonMethods, string? Rules = null, IReadOnlyCollection<string>? DisabledRules = null)
{
    public StackingOptions ToOptions(int version, string? platform, string? submissionMethod, string? eventMessage, bool flagSignatureTarget) => new()
    {
        Version = version,
        Platform = platform,
        SubmissionMethod = submissionMethod,
        EventMessage = eventMessage,
        ProjectRules = ProjectStackingRules.Get(Rules),
        NamespaceRules = LegacyStackingSettings.GetNamespaceRules(UserNamespaces),
        DisabledRules = DisabledRules ?? [],
        FlagSignatureTarget = flagSignatureTarget
    };
}
