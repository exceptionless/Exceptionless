using Exceptionless.Core.Models;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Stacking versions are immutable. A project pins one; new projects get <see cref="Latest"/> and existing projects
/// upgrade when someone chooses to, so a change to how events group never re-stacks a project by surprise.
/// </summary>
public static class StackingVersions
{
    /// <summary>
    /// The original algorithm: the first user-namespace frame of the error, or a hash of a simple error's whole stack trace.
    /// </summary>
    public const int Legacy = 1;

    /// <summary>
    /// Platform-aware stacking: the server parses raw stack traces and applies platform and framework rules.
    /// </summary>
    public const int Platform = 2;

    public const int Latest = Platform;

    /// <summary>
    /// After an upgrade, an event whose new signature has no stack joins the stack its previous signature finds, so
    /// stacks keep their status, history and links. The stack takes the new signature at that point.
    /// </summary>
    public static readonly TimeSpan TransitionPeriod = TimeSpan.FromDays(30);

    public static readonly IReadOnlyList<int> All = [Legacy, Platform];

    public static bool IsValid(int version) => version is >= Legacy and <= Latest;

    public static int GetStackingVersion(this Project project) => project.StackingVersion is { } version && IsValid(version) ? version : Legacy;

    /// <summary>
    /// The version the project upgraded from, while the transition period is still running.
    /// </summary>
    public static int? GetStackingTransitionVersion(this Project project, DateTime utcNow)
    {
        if (project.PreviousStackingVersion is not { } previous || !IsValid(previous) || previous == project.GetStackingVersion())
            return null;

        if (project.StackingVersionChangedUtc is not { } changed || utcNow - changed > TransitionPeriod)
            return null;

        return previous;
    }
}
