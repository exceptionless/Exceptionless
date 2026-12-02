using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.DotNet;

/// <summary>
/// .NET: C#, F# and VB on .NET, .NET Framework, Mono, Unity and Native AOT. Parses <c>Exception.StackTrace</c> and
/// <c>Exception.ToString()</c> output (including inner and aggregate exceptions), and stacks by the qualified method
/// with compiler-generated names (async state machines, lambdas, local functions) folded back to the method the
/// developer wrote.
/// </summary>
public sealed partial class DotNetPlatform : StackingPlatform
{
    public const string PlatformName = "dotnet";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["net", ".net", "csharp", "c#", "fsharp", "f#", "vb", "vbnet", "dotnetcore", "aspnet", "aspnetcore", "mono", "unity", "xamarin", "maui"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless", "exceptionless-net", "exceptionless-dotnet"];
    public override bool SupportsNamespaces => true;

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Prefixes = ["System.", "Microsoft.", "Windows.", "Mono.", "MS.Internal.", "Interop.", "Internal.Runtime.", "DynamicClass.", "lambda_method"]
        },
        new WrapperErrorRule
        {
            Types = ["System.Reflection.TargetInvocationException", "System.TypeInitializationException", "System.AggregateException"]
        },
        // Properties that classify an error rather than describe one occurrence of it.
        new ErrorCodeRule { Key = "Number", Properties = ["Number"] },
        new ErrorCodeRule { Key = "ErrorCode", Properties = ["ErrorCode"] },
        new ErrorCodeRule { Key = "SqlState", Properties = ["SqlState"] },
        new ErrorCodeRule { Key = "SocketErrorCode", Properties = ["SocketErrorCode"] },
        new ErrorCodeRule { Key = "StatusCode", Properties = ["StatusCode"] }
    ];

    public override int CountFrameLines(string rawStackTrace)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 20)
                break;

            if (IsDetectableFrame(line))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames)
    {
        int score = 0;
        foreach (var frame in frames)
        {
            if (!String.IsNullOrEmpty(frame.DeclaringNamespace) || frame.Parameters?.Count > 0 || frame.FileName?.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true)
                score++;
        }

        return score;
    }

    public override ParsedStackTrace Parse(string rawStackTrace)
    {
        var result = new ParsedStackTrace();
        var sections = new List<List<StackFrame>> { new() };
        var innerHeaders = new List<ParsedError>();
        ParsedError? aggregateChild = null;
        bool seenFrame = false;
        int frameCount = 0;

        foreach (string rawLine in EnumerateLines(rawStackTrace))
        {
            string line = rawLine;

            if (aggregateChild is not null)
            {
                bool ends = line.TrimEnd().EndsWith("<---", StringComparison.Ordinal);
                if (ends)
                    line = line.TrimEnd()[..^4];

                if (frameCount < MaximumFrames && TryParseFrame(line, out var childFrame))
                {
                    aggregateChild.Frames.Add(childFrame);
                    frameCount++;
                }

                if (ends)
                    aggregateChild = null;

                continue;
            }

            var aggregateMatch = SafeMatch(AggregateHeaderRegex(), line);
            if (aggregateMatch.Success)
            {
                aggregateChild = new ParsedError { Type = aggregateMatch.Groups["type"].Value, Message = NullIfEmpty(aggregateMatch.Groups["message"].Value) };
                result.AggregateErrors.Add(aggregateChild);
                continue;
            }

            if (!seenFrame)
            {
                var innerMatch = SafeMatch(InnerHeaderRegex(), line);
                if (innerMatch.Success)
                {
                    innerHeaders.Add(new ParsedError { Type = innerMatch.Groups["type"].Value, Message = NullIfEmpty(innerMatch.Groups["message"].Value) });
                    continue;
                }
            }

            if (IsInnerExceptionEndMarker(line))
            {
                sections.Add([]);
                continue;
            }

            if (frameCount < MaximumFrames && TryParseFrame(line, out var frame))
            {
                sections[^1].Add(frame);
                frameCount++;
                seenFrame = true;
            }
        }

        // Exception.ToString() prints the innermost exception's frames first, each followed by an end marker, and the
        // outer exception's own frames last.
        result.Frames.AddRange(sections[^1]);
        int innerSections = sections.Count - 1;
        for (int level = 1; level <= innerSections; level++)
        {
            var header = level - 1 < innerHeaders.Count ? innerHeaders[level - 1] : new ParsedError();
            header.Frames.AddRange(sections[innerSections - level]);
            result.InnerErrors.Add(header);
        }

        return result;
    }

    public override FrameDescription Describe(Method method)
    {
        // A .NET frame without a method name has nothing to stack by.
        string? qualifiedName = GetQualifiedName(method);
        return new FrameDescription(qualifiedName, qualifiedName is null ? null : (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description)
        => new(NormalizeMethodName(description.QualifiedName!), true);

    public override string? NormalizeErrorType(string? type)
    {
        if (String.IsNullOrWhiteSpace(type))
            return null;

        string normalized = type.Trim();

        // Assembly-qualified names and closed generic arguments: Foo`1[[System.String, ...]], Assembly
        int index = normalized.IndexOfAny(['[', '<', ',']);
        if (index > 0)
            normalized = normalized[..index];

        return GenericArityRegex().Replace(normalized, String.Empty).Replace('+', '.');
    }

    /// <summary>
    /// Folds compiler-generated names back into the method the developer wrote, so a stack survives recompiling:
    /// <c>Foo.&lt;SaveAsync&gt;d__12.MoveNext</c> becomes <c>Foo.SaveAsync</c>.
    /// </summary>
    public static string NormalizeMethodName(string qualifiedName)
    {
        if (qualifiedName.IndexOfAny(['<', '`', '@', '$', '_']) < 0)
            return qualifiedName;

        string name = GenericArityRegex().Replace(qualifiedName, String.Empty);
        name = TopLevelMainRegex().Replace(name, "Main");
        name = AsyncLambdaRegex().Replace(name, ".${method}.lambda");
        name = StateMachineRegex().Replace(name, ".${method}");
        name = LocalFunctionRegex().Replace(name, "${method}.${local}");
        name = LambdaRegex().Replace(name, ".${method}.lambda");
        name = DisplayClassRegex().Replace(name, String.Empty);
        name = AnonymousTypeRegex().Replace(name, "AnonymousType");
        name = DynamicMethodRegex().Replace(name, "lambda_method");
        name = FSharpClosureRegex().Replace(name, String.Empty);
        name = VisualBasicLambdaRegex().Replace(name, "lambda");
        return name;
    }

    internal static string? GetQualifiedName(Method method)
    {
        if (String.IsNullOrEmpty(method.Name))
            return null;

        var sb = new StringBuilder();
        if (!String.IsNullOrEmpty(method.DeclaringNamespace))
            sb.Append(method.DeclaringNamespace).Append('.');

        if (!String.IsNullOrEmpty(method.DeclaringType))
            sb.Append(method.DeclaringType.Replace('+', '.')).Append('.');

        sb.Append(method.Name);
        return sb.ToString();
    }

    private static bool TryParseFrame(string line, out StackFrame frame)
    {
        frame = null!;
        if (!IsFrameCandidate(line))
            return false;

        var match = SafeMatch(FrameRegex(), line);
        if (!match.Success)
        {
            match = SafeMatch(MonoFrameRegex(), line);
            if (!match.Success)
                return false;
        }

        frame = new StackFrame();
        SetMethod(frame, match.Groups["method"].Value, match.Groups["generic"].Value, match.Groups["params"]);

        var file = match.Groups["file"];
        if (file.Success && file.Length > 0 && file.Value[0] != '<')
        {
            frame.FileName = file.Value.Trim();
            if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber) && lineNumber > 0)
                frame.LineNumber = lineNumber;
        }

        return true;
    }

    private static void SetMethod(StackFrame frame, string fullName, string genericArguments, Group parameters)
    {
        var segments = SplitQualifiedName(fullName);
        frame.Name = segments[^1];

        if (segments.Count > 1)
        {
            // Compiler-generated types (<Method>d__5, <>c__DisplayClass1_0) are nested in the type the developer wrote.
            int typeStart = segments.Count - 2;
            while (typeStart > 0 && segments[typeStart].StartsWith('<'))
                typeStart--;

            frame.DeclaringType = String.Join('+', segments.Skip(typeStart).Take(segments.Count - 1 - typeStart));
            if (typeStart > 0)
                frame.DeclaringNamespace = String.Join('.', segments.Take(typeStart));
        }

        if (genericArguments.Length > 0)
        {
            frame.GenericArguments ??= [];
            foreach (string argument in genericArguments.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                frame.GenericArguments.Add(argument);
        }

        if (parameters.Success && parameters.Length > 0)
        {
            frame.Parameters ??= [];
            foreach (string parameter in parameters.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                int space = parameter.LastIndexOf(' ');
                frame.Parameters.Add(space > 0
                    ? new Parameter { Type = parameter[..space].Trim(), Name = parameter[(space + 1)..] }
                    : new Parameter { Type = parameter });
            }
        }
    }

    private static List<string> SplitQualifiedName(string fullName)
    {
        var segments = new List<string>();
        int depth = 0;
        int start = 0;
        for (int index = 0; index < fullName.Length; index++)
        {
            char c = fullName[index];
            if (c is '<' or '[')
                depth++;
            else if (c is '>' or ']')
                depth = Math.Max(0, depth - 1);
            else if (c == '.' && depth == 0 && index > start)
            {
                // ".ctor" and ".cctor" are method names that start with a dot.
                if (index + 1 < fullName.Length && fullName[index + 1] == '.')
                {
                    segments.Add(fullName[start..index]);
                    start = index + 1;
                    index++;
                    continue;
                }

                segments.Add(fullName[start..index]);
                start = index + 1;
            }
        }

        segments.Add(fullName[start..]);
        return segments;
    }

    /// <summary>
    /// Detection is stricter than parsing: a line counts when it starts with "at" or names a file and line, so source
    /// lines from other languages ("return handler(event)") don't look like frames.
    /// </summary>
    private static bool IsDetectableFrame(string line)
    {
        if (!IsFrameCandidate(line))
            return false;

        try
        {
            if (line.AsSpan().TrimStart().StartsWith("at ", StringComparison.Ordinal))
                return DetectFrameRegex().IsMatch(line) || MonoFrameRegex().IsMatch(line);

            return DetectFrameWithFileRegex().IsMatch(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool IsInnerExceptionEndMarker(string line)
    {
        var span = line.AsSpan().Trim();
        return span.StartsWith("---", StringComparison.Ordinal) && span.EndsWith("---", StringComparison.Ordinal)
            && span.Contains("inner exception", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFrameCandidate(string line)
    {
        var span = line.AsSpan().TrimStart();
        return span.Length > 4 && Char.IsLetter(span[0]) && span.Contains('(') && span.Contains(')');
    }

    private static string? NullIfEmpty(string value) => String.IsNullOrWhiteSpace(value) ? null : value;

    // "   at Namespace.Type.Method[T](String name, Int32 count) in C:\src\File.cs:line 42" in any language, plus the
    // Native AOT form "   at Namespace.Type.Method() + 0x2a".
    [GeneratedRegex(@"^\s*\S+\s(?<method>[^\s(\[]+)(?:\[(?<generic>[^\]]*)\])?\((?<params>[^)]*)\)(?:\s\S+\s(?<file>.+):\S+\s(?<line>\d+)\.?)?(?:\s\+\s0x[0-9a-fA-F]+)?\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    // Mono and Unity: "  at Namespace.Type.Method (System.String name) [0x00012] in /src/File.cs:42"
    [GeneratedRegex(@"^\s*at\s(?<method>[^\s(\[]+)(?:\[(?<generic>[^\]]*)\])?\s?\((?<params>[^)]*)\)\s*(?:\[0x[0-9a-fA-F]+\]|<0x[0-9a-fA-F]+(?:\s\+\s0x[0-9a-fA-F]+)?>)(?:\sin\s(?<file>.+):(?<line>\d+))?\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex MonoFrameRegex();

    // Detection: "at" followed by a qualified method, or any localized word followed by a method with a file and line.
    [GeneratedRegex(@"^\s*at\s[^\s(\[]*\.[^\s(\[]+(?:\[[^\]]*\])?\([^)]*\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex DetectFrameRegex();

    [GeneratedRegex(@"^\s*\S+\s[^\s(\[]+(?:\[[^\]]*\])?\([^)]*\)\s\S+\s.+:\S+\s\d+\.?\s*(?:<---)?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex DetectFrameWithFileRegex();

    [GeneratedRegex(@"^\s*--->\s(?<type>[^\s:(]+)(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex InnerHeaderRegex();

    [GeneratedRegex(@"^\s*--->\s\(Inner Exception #\d+\)\s(?<type>[^\s:]+)(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex AggregateHeaderRegex();

    [GeneratedRegex(@"`\d+", RegexOptions.CultureInvariant)]
    private static partial Regex GenericArityRegex();

    [GeneratedRegex(@"<Main>\$", RegexOptions.CultureInvariant)]
    private static partial Regex TopLevelMainRegex();

    // Type.<>c.<<Method>b__3_0>d.MoveNext (an async lambda)
    [GeneratedRegex(@"(?:\.<>c(?:__DisplayClass[\d_]+)?)?\.<<(?<method>[^<>]+)>b__[\d_]+>d(?:__\d+)?\.MoveNext\b", RegexOptions.CultureInvariant)]
    private static partial Regex AsyncLambdaRegex();

    // Type.<SaveAsync>d__12.MoveNext (async methods and iterators)
    [GeneratedRegex(@"\.<(?<method>[^<>]+)>d__\d+\.(?:MoveNext|System\.[\w.]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex StateMachineRegex();

    // Type.<Method>g__Local|4_0
    [GeneratedRegex(@"<(?<method>[^<>]+)>g__(?<local>[^|.]+)\|[\d_]+", RegexOptions.CultureInvariant)]
    private static partial Regex LocalFunctionRegex();

    // Type.<>c__DisplayClass5_0.<Method>b__0 and Type.<>c.<Method>b__3_0
    [GeneratedRegex(@"(?:\.<>c(?:__DisplayClass[\d_]+)?)?\.<(?<method>[^<>]+)>b__[\d_]+", RegexOptions.CultureInvariant)]
    private static partial Regex LambdaRegex();

    [GeneratedRegex(@"\.<>c(?:__DisplayClass[\d_]+)?(?=\.)", RegexOptions.CultureInvariant)]
    private static partial Regex DisplayClassRegex();

    [GeneratedRegex(@"<>f__AnonymousType\d*", RegexOptions.CultureInvariant)]
    private static partial Regex AnonymousTypeRegex();

    [GeneratedRegex(@"\blambda_method\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DynamicMethodRegex();

    // F# closures: Module.f@12-3
    [GeneratedRegex(@"@\d+(?:-\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex FSharpClosureRegex();

    [GeneratedRegex(@"_Lambda\$__[\d-]+", RegexOptions.CultureInvariant)]
    private static partial Regex VisualBasicLambdaRegex();
}
