using System.Collections.Frozen;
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

    public override int CountFrameLines(string rawStackTrace, int version)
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

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
    {
        int score = 0;
        foreach (var frame in frames)
        {
            if (!String.IsNullOrEmpty(frame.DeclaringNamespace) || frame.Parameters?.Count > 0 || frame.FileName?.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true)
                score++;
        }

        return score;
    }

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        var sections = new List<List<StackFrame>> { new() };
        var innerHeaders = new List<ParsedError>();
        ParsedError? aggregateChild = null;
        bool hasFirstAggregateChild = false;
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
                // A child that was never thrown has no frames, so its header line already ends with "<---".
                string message = aggregateMatch.Groups["message"].Value.TrimEnd();
                bool closed = message.EndsWith("<---", StringComparison.Ordinal);
                if (closed)
                    message = message[..^4].TrimEnd();

                var child = new ParsedError { Type = aggregateMatch.Groups["type"].Value, Message = NullIfEmpty(message) };
                result.AggregateErrors.Add(child);
                hasFirstAggregateChild |= aggregateMatch.Groups["index"].ValueSpan is "0";
                aggregateChild = closed ? null : child;
                continue;
            }

            if (!seenFrame && TryAddInnerHeaders(line, innerHeaders))
                continue;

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

        // AggregateException.ToString() on .NET prints child #0 as the inner exception and the others as
        // "(Inner Exception #n)" sections; .NET Framework prints every child, #0 included, after the inner exception.
        if (result.AggregateErrors.Count > 0 && result.InnerErrors.Count > 0)
        {
            if (!hasFirstAggregateChild)
                result.AggregateErrors.Insert(0, result.InnerErrors[0]);

            result.InnerErrors.Clear();
        }

        return result;
    }

    /// <summary>
    /// Inner exception headers: " ---&gt; Type: message" on its own line (.NET), or appended to the outer header's line
    /// (.NET Framework: "Outer: message ---&gt; Inner: message").
    /// </summary>
    private static bool TryAddInnerHeaders(string line, List<ParsedError> headers)
    {
        if (!line.Contains("--->", StringComparison.Ordinal))
            return false;

        bool added = false;
        string[] segments = line.Split("--->");
        for (int index = 1; index < segments.Length; index++)
        {
            var header = SafeMatch(HeaderRegex(), segments[index].Trim());
            if (!header.Success)
                continue;

            headers.Add(new ParsedError { Type = header.Groups["type"].Value, Message = NullIfEmpty(header.Groups["message"].Value) });
            added = true;
        }

        return added;
    }

    public override FrameDescription Describe(Method method, int version)
    {
        // A .NET frame without a method name has nothing to stack by.
        string? qualifiedName = GetQualifiedName(method);
        return new FrameDescription(qualifiedName, qualifiedName is null ? null : (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
        => new(NormalizeMethodName(description.QualifiedName!), true);

    public override string NormalizeQualifiedName(string qualifiedName, int version) => NormalizeMethodName(qualifiedName);

    public override string? NormalizeErrorType(string? type, int version)
    {
        if (String.IsNullOrWhiteSpace(type))
            return null;

        string normalized = type.Trim();

        // Assembly-qualified names and closed generic arguments: Foo`1[[System.String, ...]], Assembly
        int index = normalized.IndexOfAny(['[', '<', ',']);
        if (index > 0)
            normalized = normalized[..index];

        normalized = GenericArityRegex().Replace(normalized, String.Empty).Replace('+', '.');

        // The .NET client sends exceptions in the System namespace without it ("InvalidOperationException"), while
        // Exception.ToString() prints the full name. Use the full name, so both stack together and type rules match.
        return _systemExceptionNames.Contains(normalized) ? String.Concat("System.", normalized) : normalized;
    }

    private static readonly FrozenSet<string> _systemExceptionNames = typeof(Exception).Assembly.GetExportedTypes()
        .Where(t => t.Namespace == "System" && typeof(Exception).IsAssignableFrom(t))
        .Select(t => t.Name)
        .ToFrozenSet(StringComparer.Ordinal);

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
        if (!TrySplitFrame(line, out var parts))
            return false;

        frame = new StackFrame();
        SetMethod(frame, parts.Method.ToString(), parts.Generic, parts.Parameters);

        if (!parts.File.IsEmpty && parts.File[0] != '<')
        {
            frame.FileName = parts.File.ToString();
            if (parts.Line > 0)
                frame.LineNumber = parts.Line;
        }

        return true;
    }

    private ref struct FrameParts
    {
        public ReadOnlySpan<char> Method;
        public ReadOnlySpan<char> Generic;
        public ReadOnlySpan<char> Parameters;
        public ReadOnlySpan<char> File;
        public int Line;
        public bool StartsWithAt;
    }

    /// <summary>
    /// Splits a frame line without regular expressions, so hostile input costs linear time. Handles
    /// "   at Namespace.Type.Method[T](String name) in C:\src\File.cs:line 42" in any language, the Native AOT form
    /// "   at Namespace.Type.Method() + 0x2a", and Mono's "  at Namespace.Type.Method (String name) [0x00012] in /src/File.cs:42".
    /// </summary>
    private static bool TrySplitFrame(ReadOnlySpan<char> line, out FrameParts parts)
    {
        parts = default;
        var text = line.Trim();
        if (text.EndsWith("<---", StringComparison.Ordinal))
            text = text[..^4].TrimEnd();

        int space = text.IndexOfAny(' ', '\t');
        if (space <= 0 || !Char.IsLetter(text[0]))
            return false;

        parts.StartsWithAt = text[..space] is "at";
        var rest = text[(space + 1)..];
        int methodEnd = rest.IndexOfAny('(', '[', ' ');
        if (methodEnd <= 0 || rest[..methodEnd].Contains('\t'))
            return false;

        parts.Method = rest[..methodEnd];
        int position = methodEnd;
        if (rest[position] == '[')
        {
            int close = rest[position..].IndexOf(']');
            if (close < 0)
                return false;

            parts.Generic = rest[(position + 1)..(position + close)];
            position += close + 1;
        }

        bool isMono = position < rest.Length && rest[position] == ' ';
        if (isMono)
            position++;

        if (position >= rest.Length || rest[position] != '(')
            return false;

        int closeParen = rest[position..].IndexOf(')');
        if (closeParen < 0)
            return false;

        parts.Parameters = rest[(position + 1)..(position + closeParen)];
        var tail = rest[(position + closeParen + 1)..].Trim();
        return isMono ? parts.StartsWithAt && TrySplitMonoLocation(tail, ref parts) : TrySplitLocation(tail, ref parts);
    }

    /// <summary>" in C:\src\File.cs:line 42" (localized), optionally followed by a Native AOT " + 0x2a".</summary>
    private static bool TrySplitLocation(ReadOnlySpan<char> tail, ref FrameParts parts)
    {
        int offset = tail.LastIndexOf("+ 0x", StringComparison.Ordinal);
        if (offset >= 0 && IsHex(tail[(offset + 4)..]))
            tail = tail[..offset].TrimEnd();

        if (tail.IsEmpty)
            return true;

        int wordEnd = tail.IndexOf(' ');
        if (wordEnd <= 0)
            return false;

        var location = tail[(wordEnd + 1)..];
        int numberStart = location.LastIndexOf(' ');
        if (numberStart <= 0 || !Int32.TryParse(location[(numberStart + 1)..].TrimEnd('.'), System.Globalization.NumberStyles.None, null, out int lineNumber))
            return false;

        var fileAndWord = location[..numberStart];
        int colon = fileAndWord.LastIndexOf(':');
        if (colon <= 0 || colon == fileAndWord.Length - 1 || fileAndWord[(colon + 1)..].ContainsAny(' ', '\t'))
            return false;

        parts.File = fileAndWord[..colon].Trim();
        parts.Line = lineNumber;
        return !parts.File.IsEmpty;
    }

    /// <summary>" [0x00012] in /src/File.cs:42" or " &lt;0x00012 + 0x0001a&gt; in &lt;filename unknown&gt;:0".</summary>
    private static bool TrySplitMonoLocation(ReadOnlySpan<char> tail, ref FrameParts parts)
    {
        int close;
        if (tail.StartsWith("[0x", StringComparison.Ordinal))
            close = tail.IndexOf(']');
        else if (tail.StartsWith("<0x", StringComparison.Ordinal))
            close = tail.IndexOf('>');
        else
            return false;

        if (close < 0)
            return false;

        var after = tail[(close + 1)..].Trim();
        if (after.IsEmpty)
            return true;

        if (!after.StartsWith("in ", StringComparison.Ordinal))
            return false;

        var location = after[3..].Trim();
        int colon = location.LastIndexOf(':');
        if (colon <= 0 || !Int32.TryParse(location[(colon + 1)..], System.Globalization.NumberStyles.None, null, out int lineNumber))
            return false;

        parts.File = location[..colon];
        parts.Line = lineNumber;
        return true;
    }

    private static bool IsHex(ReadOnlySpan<char> value) => !value.IsEmpty && !value.ContainsAnyExcept("0123456789abcdefABCDEF");

    private static void SetMethod(StackFrame frame, string fullName, ReadOnlySpan<char> genericArguments, ReadOnlySpan<char> parameters)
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

        if (!genericArguments.IsEmpty)
        {
            frame.GenericArguments ??= [];
            foreach (string argument in genericArguments.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                frame.GenericArguments.Add(argument);
        }

        if (!parameters.IsEmpty)
        {
            frame.Parameters ??= [];
            foreach (string parameter in parameters.ToString().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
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
        => TrySplitFrame(line, out var parts) && !IsJvmFrame(parts) && (!parts.File.IsEmpty || parts.StartsWithAt && parts.Method.Contains('.'));

    /// <summary>Java, Kotlin and Scala frames look like .NET frames: "at com.acme.Orders.place(Orders.java:42)".</summary>
    private static bool IsJvmFrame(in FrameParts parts)
        => parts.Parameters.EndsWith("Native Method", StringComparison.Ordinal) || parts.Parameters.EndsWith("Unknown Source", StringComparison.Ordinal)
            || parts.Parameters.Contains(".java:", StringComparison.Ordinal) || parts.Parameters.Contains(".kt:", StringComparison.Ordinal)
            || parts.Parameters.Contains(".scala:", StringComparison.Ordinal) || parts.Parameters.Contains(".groovy:", StringComparison.Ordinal)
            || parts.Method.StartsWith("java.base/", StringComparison.Ordinal);

    /// <summary>
    /// "--- End of inner exception stack trace ---" in any language .NET translates it to: the marker says "inner"
    /// ("intern" in German, French, Spanish, Italian and Portuguese). Other markers, such as "--- End of stack trace from
    /// previous location ---", don't.
    /// </summary>
    private static bool IsInnerExceptionEndMarker(string line)
    {
        var span = line.AsSpan().Trim();
        if (!span.StartsWith("---", StringComparison.Ordinal) || !span.EndsWith("---", StringComparison.Ordinal))
            return false;

        return span.Contains("inner", StringComparison.OrdinalIgnoreCase) || span.Contains("intern", StringComparison.OrdinalIgnoreCase)
            || span.Contains("внутрен", StringComparison.OrdinalIgnoreCase) || span.Contains("内部", StringComparison.Ordinal)
            || span.Contains("내부", StringComparison.Ordinal) || span.Contains("wewnętrz", StringComparison.OrdinalIgnoreCase);
    }

    private static string? NullIfEmpty(string value) => String.IsNullOrWhiteSpace(value) ? null : value;

    // "System.FormatException: The input string was not in a correct format."
    [GeneratedRegex(@"^(?<type>[^\s:(]+)(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^\s*--->\s\(Inner Exception #(?<index>\d+)\)\s(?<type>[^\s:]+)(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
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
