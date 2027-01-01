using Exceptionless.Core.Models;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Every project stacks with <see cref="Latest"/>. Earlier versions only still compute the signatures errors had before,
/// so an error finds the stack it went to and nobody has to upgrade: see <see cref="Pipeline.AssignToStackAction"/>.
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

    /// <summary>Whether the project can have stacks with legacy signatures. Projects created since don't.</summary>
    public static bool CanHaveLegacyStacks(this Project project) => project.StackingVersion is null or < Platform;
}
