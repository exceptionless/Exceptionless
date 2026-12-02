using System.Text.RegularExpressions;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// The stacking versions a rule applies to. A released version never changes: to change behavior, add a rule with
/// <see cref="Since"/> set to the next version and set <see cref="Until"/> on the rule it replaces.
/// </summary>
public readonly record struct VersionRange(int Since, int? Until = null)
{
    public static readonly VersionRange Initial = new(StackingVersions.Platform);

    public bool Includes(int version) => version >= Since && (Until is null || version < Until.Value);
}

public abstract record StackingRule
{
    public VersionRange Versions { get; init; } = VersionRange.Initial;
}

public enum FrameKind
{
    App,
    Library
}

/// <summary>
/// Marks frames as the app's own code or as library code. Only app frames decide where an error happened; library
/// frames are used only when an error has no app frames at all.
/// </summary>
/// <remarks>
/// A frame matches when any matcher matches. <see cref="Prefixes"/> match the start of the frame's qualified name
/// (.NET: <c>Namespace.Type.Method</c>; JavaScript: the function name). <see cref="Paths"/> match anywhere in the file
/// name, <see cref="FilePrefixes"/> match its start and <see cref="FileNamePrefixes"/> match the start of its last
/// segment, all ignoring case unless <see cref="PathComparison"/> says otherwise.
/// <see cref="Contains"/> and <see cref="Suffixes"/> match the qualified name and are checked before the project's user
/// namespaces, like the project's common methods setting, which replaces these defaults when set: use them for methods
/// every caller goes through, such as a DbContext's <c>SaveChanges</c> override.
/// </remarks>
public sealed record FrameRule : StackingRule
{
    public required FrameKind Kind { get; init; }
    public string[] Prefixes { get; init; } = [];
    public string[] Paths { get; init; } = [];
    public string[] FilePrefixes { get; init; } = [];

    /// <summary>Matches the start of the file's last path segment, such as <c>vendor-</c> for <c>/assets/vendor-3f9a.js</c>.</summary>
    public string[] FileNamePrefixes { get; init; } = [];

    public StringComparison PathComparison { get; init; } = StringComparison.OrdinalIgnoreCase;
    public string[] Contains { get; init; } = [];

    /// <summary>
    /// Matches the end of the qualified name, such as <c>.SaveChangesAsync</c>. Like <see cref="Contains"/>, checked
    /// before the project's user namespaces and replaced by the project's Common Methods setting.
    /// </summary>
    public string[] Suffixes { get; init; } = [];

    public bool IsCommonMethodRule => Contains.Length > 0 || Suffixes.Length > 0;

    public bool Matches(string? qualifiedName, string? fileName)
    {
        if (qualifiedName is not null)
        {
            foreach (string value in Contains)
            {
                if (qualifiedName.Contains(value, StringComparison.Ordinal))
                    return true;
            }

            foreach (string value in Suffixes)
            {
                if (qualifiedName.EndsWith(value, StringComparison.Ordinal))
                    return true;
            }
        }

        if (qualifiedName is not null)
        {
            foreach (string prefix in Prefixes)
            {
                if (qualifiedName.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            }
        }

        if (fileName is not null)
        {
            foreach (string path in Paths)
            {
                if (fileName.Contains(path, PathComparison))
                    return true;
            }

            foreach (string prefix in FilePrefixes)
            {
                if (fileName.StartsWith(prefix, PathComparison))
                    return true;
            }

            if (FileNamePrefixes.Length > 0)
            {
                var name = fileName.AsSpan();
                int query = name.IndexOfAny('?', '#');
                if (query >= 0)
                    name = name[..query];

                int slash = name.LastIndexOfAny('/', '\\');
                if (slash >= 0)
                    name = name[(slash + 1)..];

                foreach (string prefix in FileNamePrefixes)
                {
                    if (name.StartsWith(prefix, PathComparison))
                        return true;
                }
            }
        }

        return false;
    }
}

/// <summary>
/// An error type that only wraps the real error, such as <c>TargetInvocationException</c> or EF Core's
/// <c>DbUpdateException</c>. The stack takes its type from the error inside it.
/// </summary>
public sealed record WrapperErrorRule : StackingRule
{
    public required string[] Types { get; init; }
}

/// <summary>
/// An error type that says nothing beyond its message, such as Go's <c>errors.New</c>. Errors of these types also stack
/// by their parameterized message, so different failures in one function don't share a stack.
/// </summary>
public sealed record GenericErrorTypeRule : StackingRule
{
    public required string[] Types { get; init; }
}

/// <summary>
/// A discrete code that tells errors of one type apart, such as a SQL error number, an HTTP status code or a Node.js
/// error code. Codes are read from the error's extra properties (<c>@ext</c>) or from its message.
/// </summary>
public sealed record ErrorCodeRule : StackingRule
{
    /// <summary>The signature key the code is stored under.</summary>
    public required string Key { get; init; }

    /// <summary>Error types the rule applies to. Empty applies to every type.</summary>
    public string[] Types { get; init; } = [];

    /// <summary>Extra property names to read the code from, ignoring case.</summary>
    public string[] Properties { get; init; } = [];

    /// <summary>A pattern with a <c>code</c> group to read the code from the message.</summary>
    public Regex? MessagePattern { get; init; }

    /// <summary>A pattern the code must match to be used.</summary>
    public Regex? ValuePattern { get; init; }

    public bool AppliesTo(string? type)
    {
        if (Types.Length == 0)
            return true;

        return type is not null && Array.IndexOf(Types, type) >= 0;
    }
}

/// <summary>
/// Rewrites the message the signature uses when an error has no usable app frame, for messages whose variable part
/// the built-in parameterization can't see (for example the payload of an unhandled promise rejection).
/// </summary>
public sealed record MessageRule : StackingRule
{
    public required Regex Pattern { get; init; }
    public required string Replacement { get; init; }

    /// <summary>Only apply when the event was submitted by one of these methods. Empty applies to every method.</summary>
    public string[] SubmissionMethods { get; init; } = [];
}

/// <summary>
/// When an error has no frame in the app's own code, read the component a UI framework reports the error in (such as
/// React's component stack) from the error's data, and stack by it.
/// </summary>
public sealed record ComponentStackRule : StackingRule
{
    /// <summary>The key in the error's data that holds the component stack.</summary>
    public required string DataKey { get; init; }

    /// <summary>A pattern with a <c>component</c> group, matched against each line until one matches.</summary>
    public required Regex LinePattern { get; init; }
}

/// <summary>
/// A named group of rules for one framework or library family on one platform. Each rule set lives in its own file and
/// is discovered automatically; a rule set's rules must only match that framework's own frames, types or messages.
/// </summary>
public abstract class StackingRuleSet
{
    /// <summary>The platform name, such as <c>dotnet</c> or <c>javascript</c>.</summary>
    public abstract string Platform { get; }

    /// <summary>A short name such as <c>react</c> or <c>efcore</c>.</summary>
    public abstract string Name { get; }

    public abstract IReadOnlyList<StackingRule> Rules { get; }
}
