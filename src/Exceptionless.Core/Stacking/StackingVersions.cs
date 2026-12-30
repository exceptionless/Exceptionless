using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;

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
    /// After a version change, errors the project already knows about start new stacks. New stacks created during this
    /// period don't send new-error notifications.
    /// </summary>
    public static readonly TimeSpan NotificationHoldPeriod = TimeSpan.FromDays(1);

    public static readonly IReadOnlyList<int> All = [Legacy, Platform];

    /// <summary>Each version's display name and description, in version order. A new version adds its entry here.</summary>
    public static readonly IReadOnlyList<StackingVersionDescription> Descriptions =
    [
        new(Legacy, "Legacy", "Stacks errors by the first frame in a user namespace, and simple errors by their whole stack trace."),
        new(Platform, "Platform-aware", "Parses .NET, JavaScript, Java, Python, Go, PHP, Ruby, Rust, Dart, Swift and Elixir stack traces on the server and stacks errors by the app code they happened in, with framework rules, so stacks survive builds and deploys.")
    ];

    public static bool IsValid(int version) => version is >= Legacy and <= Latest;

    public static int GetStackingVersion(this Project project) => project.StackingVersion is { } version && IsValid(version) ? version : Legacy;

    /// <summary>
    /// Whether the stacking version changed recently enough that new stacks shouldn't send new-error notifications.
    /// </summary>
    public static bool IsInNotificationHold(this Project project, DateTime utcNow)
        => project.StackingVersionChangedUtc is { } changed && changed.Add(NotificationHoldPeriod).IsAfter(utcNow);
}

public sealed record StackingVersionDescription(int Version, string Name, string Description);
