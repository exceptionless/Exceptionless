using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Everything the server knows about one platform's errors: how to parse its stack traces and how to describe a frame
/// for the signature. Each platform lives in its own folder under <c>Stacking/Platforms</c> and is discovered
/// automatically. Its rules, and its frameworks' rules, are <c>.rules</c> files under <c>Stacking/Rules/BuiltIn</c>.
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

    /// <summary>The character between a namespace's parts, which <c>namespace:</c> rules match at.</summary>
    public virtual char NamespaceSeparator => '.';

    /// <summary>How many of a raw stack trace's first lines platforms look at to detect its format.</summary>
    public const int DetectionLineCount = 40;

    /// <summary>
    /// How many of the first lines of a raw stack trace are frames in this platform's format. The platform with the
    /// most matching lines parses the trace.
    /// </summary>
    public int CountFrameLines(string rawStackTrace, int version) => CountFrameLines(GetDetectionLines(rawStackTrace), version);

    /// <summary>
    /// How many of a raw stack trace's first lines, from <see cref="GetDetectionLines"/>, are frames in this platform's
    /// format. Every platform scores the same lines, so the trace is split once.
    /// </summary>
    public abstract int CountFrameLines(IReadOnlyList<string> lines, int version);

    /// <summary>The first <see cref="DetectionLineCount"/> lines of a raw stack trace.</summary>
    public static IReadOnlyList<string> GetDetectionLines(string rawStackTrace) => EnumerateLines(rawStackTrace).Take(DetectionLineCount).ToList();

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

    /// <summary>The frame's namespace, package or module, which <c>namespace:</c> rules match.</summary>
    public virtual string? GetNamespace(Method method) => String.IsNullOrEmpty(method.DeclaringNamespace) ? null : method.DeclaringNamespace;

    /// <summary>
    /// The component a line of a UI framework's component stack names, for <c>component</c> rules. Null when the line
    /// names none, or the platform has no component stacks.
    /// </summary>
    public virtual string? GetComponentName(string line) => null;

    /// <summary>
    /// Where a component stack line says the component is defined, so the first component in the app's own code can
    /// be picked. Null when the line has no location.
    /// </summary>
    public virtual StackFrame? GetComponentFrame(string line) => null;

    /// <summary>
    /// Rewrites a message the platform's runtimes word differently into one wording, such as Safari's
    /// "undefined is not an object (evaluating 'a.b')" into V8's. Runs before message rules and parameterization.
    /// </summary>
    public virtual string NormalizeMessage(string message, string? type, int version) => message;

    /// <summary>
    /// True for a frame in the runtime itself (node:internal, a PHP internal function), which the signature uses only
    /// when an error has no other frame: it changes with runtime upgrades and is shared by unrelated errors.
    /// </summary>
    public virtual bool IsRuntimeFrame(Method frame, in FrameDescription description, int version) => false;

    /// <summary>
    /// True when any error raised while another is being handled gets that error as its cause (Ruby). The signature
    /// then looks for app code in the outer error first, since the inner one is often unrelated.
    /// </summary>
    public virtual bool ImplicitCauses => false;

    /// <summary>
    /// True when the error's <c>code</c> field tells problems apart and is used when no code rule matched. False when
    /// clients fill it with something that doesn't, such as .NET's HResult.
    /// </summary>
    public virtual bool UsesErrorCodeField => true;

    /// <summary>
    /// A hash of the trace's shape for a trace the platform couldn't parse into frames, without the parts that change
    /// between builds and machines. Null when the trace has nothing but its header.
    /// </summary>
    public virtual string? GetTraceShape(string rawStackTrace, string? type, string? message, int version)
        => TraceShape.Compute(rawStackTrace, type, message, version);

    /// <summary>
    /// Marks frames a client sent already parsed that can't be the cause, with <see cref="SkipFrameDataKey"/>, the way
    /// <see cref="Parse"/> marks the frames it reads from a raw trace. Returns true when it marked any.
    /// </summary>
    public virtual bool PrepareFrames(IList<StackFrame> frames, int version) => false;

    /// <summary>
    /// True for a frame the compiler or runtime generated that can't be the cause, such as the recover handler above a Go
    /// panic. Checked before every rule except the project's own.
    /// </summary>
    public virtual bool IsSkippedFrame(Method frame, int version) => frame.Data?.ContainsKey(SkipFrameDataKey) == true;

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
    /// <summary>
    /// The method's namespace, declaring type and name joined with dots, or null without a name.
    /// </summary>
    /// <param name="method">The frame or method.</param>
    /// <param name="nestedTypeSeparator">A separator the runtime prints between nested types, replaced with a dot.</param>
    protected static string? JoinQualifiedName(Method method, char? nestedTypeSeparator = null)
    {
        if (String.IsNullOrEmpty(method.Name))
            return null;

        var sb = new StringBuilder();
        if (!String.IsNullOrEmpty(method.DeclaringNamespace))
            sb.Append(method.DeclaringNamespace).Append('.');

        if (!String.IsNullOrEmpty(method.DeclaringType))
            sb.Append(nestedTypeSeparator is { } separator ? method.DeclaringType.Replace(separator, '.') : method.DeclaringType).Append('.');

        sb.Append(method.Name);
        return sb.ToString();
    }

    /// <summary>Whether the regex matches, without allocating a <see cref="Match"/>. A timeout is no match.</summary>
    internal static bool SafeIsMatch(Regex regex, ReadOnlySpan<char> input)
    {
        try
        {
            return regex.IsMatch(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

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

    /// <summary>
    /// The lines of a trace, keeping the end of one longer than <see cref="MaximumRawLength"/>: Python prints the
    /// error last.
    /// </summary>
    protected static IEnumerable<string> EnumerateLastLines(string rawStackTrace)
    {
        if (rawStackTrace.Length <= MaximumRawLength)
            return EnumerateLines(rawStackTrace);

        int start = rawStackTrace.IndexOf('\n', rawStackTrace.Length - MaximumRawLength);
        return start < 0 ? [] : EnumerateLines(rawStackTrace[(start + 1)..]);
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

    /// <summary>Errors nested inside this one, outermost first.</summary>
    public List<ParsedError> InnerErrors { get; } = [];

    /// <summary>The errors this one wraps, when it's an aggregate.</summary>
    public List<ParsedError> AggregateErrors { get; } = [];
}
