using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Everything the server knows about one platform's errors: how to parse its stack traces, how to describe a frame for
/// the signature, and its default rules. Each platform lives in its own folder under <c>Stacking/Platforms</c> and is
/// discovered automatically, together with the <see cref="StackingRuleSet"/> classes for its frameworks.
/// </summary>
public abstract class StackingPlatform
{
    /// <summary>Stack traces longer than this are parsed up to this length.</summary>
    public const int MaximumRawLength = 64 * 1024;

    /// <summary>Frames beyond this many per error are not parsed.</summary>
    public const int MaximumFrames = 256;

    /// <summary>Longer lines can't be frames and are skipped.</summary>
    public const int MaximumLineLength = 4096;

    /// <summary>A short lowercase name such as <c>dotnet</c>. Clients send it as <c>@error.platform</c>.</summary>
    public abstract string Name { get; }

    /// <summary>Other values clients may send for <see cref="Name"/>, such as <c>csharp</c> or <c>node</c>.</summary>
    public virtual IReadOnlyCollection<string> Aliases => [];

    /// <summary>Client user agent names (without a version) that identify this platform.</summary>
    public virtual IReadOnlyCollection<string> UserAgents => [];

    /// <summary>The platform's default rules. Framework rules come from rule sets.</summary>
    public virtual IReadOnlyList<StackingRule> Rules => [];

    /// <summary>Whether frames have namespaces that the project's user namespace setting applies to.</summary>
    public virtual bool SupportsNamespaces => false;

    /// <summary>
    /// How many of the first lines of a raw stack trace are frames in this platform's format. The platform with the
    /// most matching lines parses the trace.
    /// </summary>
    public abstract int CountFrameLines(string rawStackTrace, int version);

    /// <summary>
    /// How strongly already-parsed frames look like this platform's, from 0 (not at all) up. Used for errors that
    /// arrive with frames but no platform.
    /// </summary>
    public abstract int ScoreFrames(IReadOnlyList<StackFrame> frames, int version);

    public abstract ParsedStackTrace Parse(string rawStackTrace, int version);

    /// <summary>Describes a frame (or an error's target method) for rule matching. Called for every frame, so keep it cheap.</summary>
    public abstract FrameDescription Describe(Method method, int version);

    /// <summary>
    /// The normalized location the signature uses for the frame it picked. Called once per error.
    /// </summary>
    public abstract FrameKey GetKey(Method method, in FrameDescription description, int version);

    public virtual string? NormalizeErrorType(string? type, int version) => String.IsNullOrWhiteSpace(type) ? null : type.Trim();

    /// <summary>
    /// The kind of a frame that no rule matched.
    /// </summary>
    public virtual FrameKind GetDefaultFrameKind(Method method, in FrameDescription description, int version) => FrameKind.App;

    /// <summary>
    /// The data key a platform sets on frames that can't be the cause of an error, such as the recover handler above a Go
    /// panic. Such frames are treated as library code.
    /// </summary>
    public const string SkipFrameDataKey = "@stacking_skip";

    /// <summary>
    /// The qualified name with compiler-generated parts folded away, so rules written against the name a developer sees
    /// also match. Defaults to the name unchanged.
    /// </summary>
    public virtual string NormalizeQualifiedName(string qualifiedName, int version) => qualifiedName;

    /// <summary>Matches a pattern, treating a timeout on pathological input as no match.</summary>
    internal static Match SafeMatch(Regex regex, string input, int maximumLength = Int32.MaxValue)
    {
        try
        {
            return regex.Match(input.Length > maximumLength ? input[..maximumLength] : input);
        }
        catch (RegexMatchTimeoutException)
        {
            return Match.Empty;
        }
    }

    protected static IEnumerable<string> EnumerateLines(string rawStackTrace)
    {
        int length = Math.Min(rawStackTrace.Length, MaximumRawLength);
        int start = 0;
        while (start < length)
        {
            int end = rawStackTrace.IndexOf('\n', start, length - start);
            if (end < 0)
                end = length;

            int lineEnd = end > start && rawStackTrace[end - 1] == '\r' ? end - 1 : end;
            if (lineEnd > start && lineEnd - start <= MaximumLineLength)
                yield return rawStackTrace.Substring(start, lineEnd - start);

            start = end + 1;
        }
    }
}

/// <summary>
/// What rules need to know about one frame.
/// </summary>
/// <param name="QualifiedName">The full name rules match against, such as <c>Namespace.Type.Method</c>.</param>
/// <param name="FileName">The file or script URL rules match against.</param>
public readonly record struct FrameDescription(string? QualifiedName, string? FileName)
{
    public bool IsUsable => QualifiedName is not null || !String.IsNullOrEmpty(FileName);
}

/// <summary>
/// The normalized location the signature uses.
/// </summary>
/// <param name="Key">The location, such as <c>Acme.Orders.OrderService.PlaceOrderAsync</c> or <c>src/cart/checkout.ts:submitOrder</c>.</param>
/// <param name="IsReliable">False when the key can't tell different code apart, such as a minified function name.</param>
public readonly record struct FrameKey(string Key, bool IsReliable);

public sealed class ParsedStackTrace
{
    public List<StackFrame> Frames { get; } = [];

    /// <summary>
    /// Errors the trace showed nested inside this one, outermost first. A .NET <c>Exception.ToString()</c> includes
    /// every inner exception's frames.
    /// </summary>
    public List<ParsedError> InnerErrors { get; } = [];

    /// <summary>The errors an aggregate's trace listed, in order.</summary>
    public List<ParsedError> AggregateErrors { get; } = [];
}

public sealed class ParsedError
{
    public string? Type { get; set; }
    public string? Message { get; set; }
    public List<StackFrame> Frames { get; } = [];
}
