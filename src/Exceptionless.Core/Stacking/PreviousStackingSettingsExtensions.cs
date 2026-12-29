using Exceptionless.Core.Models;

namespace Exceptionless.Core.Stacking;

/// <summary>Keeps the stacking settings a project replaced recently, so a change to them doesn't lose the status of its stacks.</summary>
public static class PreviousStackingSettingsExtensions
{
    /// <summary>How long replaced settings are used to find an error's previous stack.</summary>
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);

    /// <summary>The most replaced settings a project keeps. Each one is another signature to compute for an error that starts a stack.</summary>
    public const int MaximumCount = 5;

    /// <summary>
    /// Settings that were in use for less than this aren't kept: the settings page saves while someone types, and those
    /// drafts would push out the settings the project's stacks were made with.
    /// </summary>
    public static readonly TimeSpan MinimumUse = TimeSpan.FromMinutes(1);

    /// <summary>The project's stacking settings, to pass to <see cref="KeepPreviousStackingSettings"/> after a change.</summary>
    public static PreviousStackingSettings GetStackingSettings(this Project project, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(project);

        object? userNamespaces = null;
        project.Data?.TryGetValue(StackSignatureCalculator.UserNamespacesKey, out userNamespaces);
        return new PreviousStackingSettings
        {
            Rules = project.StackingRules,
            DisabledRules = project.DisabledStackingRules?.ToArray(),
            UserNamespaces = userNamespaces?.ToString(),
            ReplacedUtc = utcNow
        };
    }

    /// <summary>
    /// Keeps the settings the project had before a change. Returns false when they didn't change or don't matter: rules
    /// only apply to platform-aware stacking, and a version change has its own way to find an error's previous stack.
    /// </summary>
    public static bool KeepPreviousStackingSettings(this Project project, PreviousStackingSettings previous)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(previous);

        if (project.GetStackingVersion() < StackingVersions.Platform || HasSameSettings(previous, project.GetStackingSettings(previous.ReplacedUtc)))
            return false;

        var kept = project.GetPreviousStackingSettings(previous.ReplacedUtc).ToList();
        if (kept.Count > 0 && previous.ReplacedUtc - kept[0].ReplacedUtc < MinimumUse)
            return false;

        kept.RemoveAll(settings => HasSameSettings(settings, previous));
        kept.Insert(0, previous);
        project.PreviousStackingSettings = kept.Take(MaximumCount).ToList();
        return true;
    }

    /// <summary>The settings the project replaced recently enough to matter, newest first.</summary>
    public static IEnumerable<PreviousStackingSettings> GetPreviousStackingSettings(this Project project, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(project);

        return project.PreviousStackingSettings?.Where(settings => utcNow - settings.ReplacedUtc < RetentionPeriod).OrderByDescending(settings => settings.ReplacedUtc) ?? Enumerable.Empty<PreviousStackingSettings>();
    }

    private static bool HasSameSettings(PreviousStackingSettings first, PreviousStackingSettings second)
        => String.Equals(first.Rules, second.Rules, StringComparison.Ordinal)
            && String.Equals(first.UserNamespaces, second.UserNamespaces, StringComparison.Ordinal)
            && (first.DisabledRules ?? []).SequenceEqual(second.DisabledRules ?? [], StringComparer.Ordinal);
}
