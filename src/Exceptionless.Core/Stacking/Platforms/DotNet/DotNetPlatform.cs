using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;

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

    // The .NET client sends the HResult, which is the same for every error of most exception types.
    public override bool UsesErrorCodeField => false;

    public override int CountFrameLines(IReadOnlyList<string> lines, int version)
    {
        int count = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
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
            // Java, PHP and Go frames have namespaces too; their files tell them apart.
            if (!String.IsNullOrEmpty(frame.FileName) && !IsDotNetSourceFile(frame.FileName))
                continue;

            if (!String.IsNullOrEmpty(frame.DeclaringNamespace) || frame.Parameters?.Count > 0 || frame.FileName?.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true)
                score++;
        }

        return score;
    }

    /// <summary>True for a file in a .NET language, and for one without an extension.</summary>
    private static bool IsDotNetSourceFile(ReadOnlySpan<char> file)
    {
        var name = file[(file.LastIndexOfAny('/', '\\') + 1)..];
        int dot = name.LastIndexOf('.');
        if (dot < 0)
            return true;

        var extension = name[(dot + 1)..];
        return extension.Equals("cs", StringComparison.OrdinalIgnoreCase) || extension.Equals("vb", StringComparison.OrdinalIgnoreCase) || extension.Equals("fs", StringComparison.OrdinalIgnoreCase)
            || extension.Equals("razor", StringComparison.OrdinalIgnoreCase) || extension.Equals("cshtml", StringComparison.OrdinalIgnoreCase) || extension.Equals("xaml", StringComparison.OrdinalIgnoreCase);
    }

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        // The trace, then the aggregate child being read and the children it's nested in.
        var root = new ErrorSection(new ParsedError(), index: 0);
        var open = new Stack<ErrorSection>();
        open.Push(root);
        int frameCount = 0;

        foreach (string rawLine in EnumerateLines(rawStackTrace))
        {
            string line = rawLine;
            var section = open.Peek();

            var aggregateMatch = SafeMatch(AggregateHeaderRegex(), line);
            if (aggregateMatch.Success)
            {
                // A child that was never thrown has no frames, so its header line already ends with "<---".
                string message = aggregateMatch.Groups["message"].Value.TrimEnd();
                bool closed = message.EndsWith("<---", StringComparison.Ordinal);
                if (closed)
                    message = message[..^4].TrimEnd();

                var child = new ErrorSection(new ParsedError { Type = aggregateMatch.Groups["type"].Value }, ParseIndex(aggregateMatch.Groups["index"].ValueSpan));

                // .NET Framework prints the child's own inner errors on its header line.
                if (TryAddInnerHeaders(message, child.InnerHeaders))
                    message = message[..message.IndexOf("--->", StringComparison.Ordinal)].TrimEnd();

                child.Error.Message = NullIfEmpty(message);
                section.AddChild(child);
                if (closed)
                    child.Complete();
                else
                    open.Push(child);

                continue;
            }

            bool ends = open.Count > 1 && line.AsSpan().TrimEnd().EndsWith("<---", StringComparison.Ordinal);
            if (ends)
                line = line.TrimEnd()[..^4];

            if (!section.HasFrame && TryAddInnerHeaders(line, section.InnerHeaders))
            {
                // A header, not a frame.
            }
            else if (IsInnerExceptionEndMarker(line))
            {
                section.Frames.Add([]);
            }
            else if (frameCount < MaximumFrames && TryParseFrame(line, out var frame))
            {
                AddFrame(section.Frames[^1], frame);
                section.HasFrame = true;
                frameCount++;
            }

            if (ends)
                open.Pop().Complete();
        }

        while (open.TryPop(out var unfinished))
            unfinished.Complete();

        var result = new ParsedStackTrace();
        result.Frames.AddRange(root.Error.Frames);
        result.InnerErrors.AddRange(root.Error.InnerErrors);
        result.AggregateErrors.AddRange(root.Error.AggregateErrors);
        return result;
    }

    private static int ParseIndex(ReadOnlySpan<char> value) => Int32.TryParse(value, out int index) ? index : Int32.MaxValue;

    /// <summary>
    /// One error in <c>Exception.ToString()</c> output while it's being read: the whole trace, or one of an aggregate's
    /// children, which .NET prints the same way inside it.
    /// </summary>
    private sealed class ErrorSection(ParsedError error, int index)
    {
        private readonly List<ErrorSection> _children = [];
        private int _aggregateSection = -1;

        public ParsedError Error { get; } = error;
        private int Index { get; } = index;
        public List<ParsedError> InnerHeaders { get; } = [];

        /// <summary>The frames between the inner exception end markers.</summary>
        public List<List<StackFrame>> Frames { get; } = [[]];
        public bool HasFrame { get; set; }

        public void AddChild(ErrorSection child)
        {
            // The children follow the aggregate's own frames, so the section they're in tells which error is the aggregate.
            if (_aggregateSection < 0)
                _aggregateSection = Frames.Count - 1;

            _children.Add(child);
        }

        /// <summary>Puts the frames, inner errors and children on the error they belong to.</summary>
        public void Complete()
        {
            // Exception.ToString() prints the innermost exception's frames first, each followed by an end marker, and the
            // outer exception's own frames last. Level 0 is the outer exception; level n is the nth inner exception.
            int innerSections = Frames.Count - 1;
            var levels = new List<ParsedError>(innerSections + 1) { Error };
            Error.Frames.AddRange(Frames[^1]);
            for (int level = 1; level <= innerSections; level++)
            {
                var header = level - 1 < InnerHeaders.Count ? InnerHeaders[level - 1] : new ParsedError();
                header.Frames.AddRange(Frames[innerSections - level]);
                levels.Add(header);
            }

            if (_children.Count == 0)
            {
                Error.InnerErrors.AddRange(levels.Skip(1));
                return;
            }

            // AggregateException.ToString() on .NET prints child #0 as the aggregate's inner exception and the others as
            // "(Inner Exception #n)" sections after the aggregate's own frames; .NET Framework prints every child, #0
            // included, that way. The aggregate may itself be nested in another exception.
            int aggregateLevel = innerSections - _aggregateSection;
            var aggregate = levels[aggregateLevel];
            if (!_children.Exists(c => c.Index == 0) && aggregateLevel + 1 < levels.Count)
            {
                var first = levels[aggregateLevel + 1];
                first.InnerErrors.AddRange(levels.Skip(aggregateLevel + 2));
                aggregate.AggregateErrors.Add(first);
            }

            aggregate.AggregateErrors.AddRange(_children.Select(c => c.Error));
            Error.InnerErrors.AddRange(levels.Skip(1).Take(aggregateLevel));
        }
    }

    private static void AddFrame(List<StackFrame> frames, StackFrame frame)
    {
        if (frames.Count > 0 && IsRunLoopCaller(frames[^1], frame))
            MarkSkipped(frame);

        frames.Add(frame);
    }

    public override bool PrepareFrames(IList<StackFrame> frames, int version)
    {
        bool marked = false;
        for (int index = 1; index < frames.Count; index++)
        {
            if (!IsRunLoopCaller(frames[index - 1], frames[index]) || frames[index].Data?.ContainsKey(SkipFrameDataKey) == true)
                continue;

            MarkSkipped(frames[index]);
            marked = true;
        }

        return marked;
    }

    /// <summary>
    /// The method that starts a UI run loop (an iOS Main, a WinForms Program.Main) is below every error the loop's
    /// handlers throw, so it's never the cause, though it's the app's own code.
    /// </summary>
    private static bool IsRunLoopCaller(StackFrame previous, StackFrame frame) => IsRunLoop(previous) && !IsRunLoop(frame);

    private static void MarkSkipped(StackFrame frame)
    {
        frame.Data ??= [];
        frame.Data[SkipFrameDataKey] = true;
    }

    private static bool IsRunLoop(StackFrame frame) => (frame.DeclaringNamespace, frame.DeclaringType, frame.Name) is
        ("UIKit", "UIApplication", "Main") or ("AppKit", "NSApplication", "Main")
        or ("System.Windows.Forms", "Application", "Run") or ("System.Windows", "Application", "Run")
        or ("System.Windows.Threading", "Dispatcher", "Run") or ("Microsoft.UI.Xaml", "Application", "Start");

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
    {
        string key = NormalizeMethodName(description.QualifiedName!);
        bool isTopLevel = description.QualifiedName!.Contains("<<Main>$>b__", StringComparison.Ordinal);

        // The .NET client sends an async lambda's closure without the type around it, so the Get lambdas of two
        // controllers have one key; the message has to tell them apart.
        if (!isTopLevel && method.DeclaringType is { } type && (type.StartsWith("<>c", StringComparison.Ordinal) || type.StartsWith("_Closure$__", StringComparison.Ordinal)))
            return new FrameKey(key, false);

        // Every minimal API handler and top-level lambda folds to Program.Main.lambda; their parameters tell them apart.
        if (!isTopLevel)
            return new FrameKey(key, true);

        string withParameters = method.Parameters is { Count: > 0 } parameters ? AppendParameterTypes(key, parameters) : key;

        // An async handler's frame is its state machine, which has no parameters, and a handler may take none, so the
        // key alone can't tell handlers apart; the message has to.
        return new FrameKey(withParameters, !ReferenceEquals(withParameters, key));
    }

    private static string AppendParameterTypes(string key, ParameterCollection parameters)
    {
        var builder = new StringBuilder(key).Append('(');
        int count = 0;
        foreach (var parameter in parameters)
        {
            // Closures the compiler passes by reference (<>c__DisplayClass0_0&) aren't the developer's parameters.
            if (String.IsNullOrEmpty(parameter.Type) || parameter.Type.StartsWith('<'))
                continue;

            if (count++ > 0)
                builder.Append(", ");
            builder.Append(GenericArityRegex().Replace(parameter.Type, String.Empty));
        }

        return count == 0 ? key : builder.Append(')').ToString();
    }

    // Native AOT's exception dispatch, which is on top of a hardware exception's trace.
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => description.QualifiedName is { } name && (name.StartsWith("System.Runtime.EH.", StringComparison.Ordinal)
            || name.StartsWith("System.Runtime.ExceptionServices.InternalCalls.", StringComparison.Ordinal));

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
        .Where(t => String.Equals(t.Namespace, "System", StringComparison.Ordinal) && typeof(Exception).IsAssignableFrom(t))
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

        // The patterns below look for a compiler-generated name after a dot; without a namespace, the name starts with it.
        bool startsWithGeneratedName = qualifiedName[0] is '<' or '_';
        string name = GenericArityRegex().Replace(startsWithGeneratedName ? "." + qualifiedName : qualifiedName, String.Empty);
        name = TopLevelMainRegex().Replace(name, "Main");
        name = AsyncLambdaRegex().Replace(name, ".${method}.lambda");
        name = AsyncLocalFunctionRegex().Replace(name, "${method}.${local}");
        name = StateMachineRegex().Replace(name, ".${method}");
        name = LocalFunctionRegex().Replace(name, "${method}.${local}");
        name = LambdaRegex().Replace(name, ".${method}.lambda");
        name = DisplayClassRegex().Replace(name, String.Empty);
        name = AnonymousTypeRegex().Replace(name, "AnonymousType");
        name = DynamicMethodRegex().Replace(name, "lambda_method");
        name = FSharpClosureRegex().Replace(name, String.Empty);
        name = VisualBasicStateMachineRegex().Replace(name, ".${method}");
        name = VisualBasicClosureRegex().Replace(name, String.Empty);
        name = VisualBasicLambdaRegex().Replace(name, "lambda");
        return startsWithGeneratedName ? name[1..] : name;
    }

    /// <summary>The namespace, type and method joined with dots; .NET prints nested types with a +.</summary>
    internal static string? GetQualifiedName(Method method) => JoinQualifiedName(method, nestedTypeSeparator: '+');

    private static bool TryParseFrame(string line, out StackFrame frame)
    {
        frame = null!;
        if (!TrySplitFrame(line, out var parts))
            return false;

        frame = new StackFrame();
        string method = parts.Method.ToString();

        // Unity separates the type and method with a colon: "UnityEngine.Debug:Log".
        if (parts.IsUnity)
            method = method.Replace(':', '.');

        SetMethod(frame, method, parts.Generic, parts.Parameters);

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
        public bool IsUnity;
    }

    /// <summary>
    /// Splits a frame line without regular expressions, so hostile input costs linear time. Handles
    /// "   at Namespace.Type.Method[T](String name) in C:\src\File.cs:line 42" in any language, the Native AOT form
    /// "   at Namespace.Type.Method() + 0x2a", Mono's "  at Namespace.Type.Method (String name) [0x00012] in /src/File.cs:42",
    /// Unity's "Namespace.Type:Method (String name) (at Assets/File.cs:42)", and Ben.Demystifier's format.
    /// </summary>
    private static bool TrySplitFrame(ReadOnlySpan<char> line, out FrameParts parts)
    {
        var text = line.Trim();
        if (text.EndsWith("<---", StringComparison.Ordinal))
            text = text[..^4].TrimEnd();

        return TrySplitRuntimeFrame(text, out parts) || TrySplitDemystifiedFrame(text, out parts);
    }

    private static bool TrySplitRuntimeFrame(ReadOnlySpan<char> text, out FrameParts parts)
    {
        parts = default;
        int space = text.IndexOfAny(' ', '\t');
        if (space <= 0 || !Char.IsLetter(text[0]))
            return false;

        // Unity's log format starts with the method, not "at": "Type:Method (args)" or "Type:Method(args)".
        var first = text[..space];
        parts.IsUnity = text[(space + 1)..].StartsWith('(') || first.Contains('(');
        if (parts.IsUnity && !first.ContainsAny('.', ':'))
            return false;

        // "at" is one word in every language: "Grpc.Core.RpcException: Status(StatusCode=...)" is an error's header.
        if (!parts.IsUnity && first.ContainsAny('.', ':'))
            return false;

        parts.StartsWithAt = !parts.IsUnity && first is "at";
        var rest = parts.IsUnity ? text : text[(space + 1)..];
        int methodEnd = rest.IndexOfAny('(', '[', ' ');
        if (methodEnd <= 0 || rest[..methodEnd].Contains('\t'))
            return false;

        parts.Method = rest[..methodEnd];
        int position = methodEnd;
        while (rest[position] == '[')
        {
            int close = IndexOfClosingBracket(rest, position);
            if (close < 0)
                return false;

            // Mono names a generic type with its arguments ("Inventory`1[T].Get"); drop them so the name matches
            // other runtimes and keep reading the method name.
            if (close + 1 < rest.Length && rest[close + 1] == '.')
            {
                var after = rest[(close + 1)..];
                int end = after.IndexOfAny('(', '[', ' ');
                if (end <= 1)
                    return false;

                parts.Method = String.Concat(parts.Method, after[..end]).AsSpan();
                position = close + 1 + end;
                continue;
            }

            parts.Generic = rest[(position + 1)..close];
            position = close + 1;
            break;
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
        if (parts.IsUnity)
            return !IsErrorCode(parts.Parameters) && TrySplitUnityLocation(tail, ref parts);

        // .NET 9 prints an iterator or async method by its own name followed by the state machine's: "Type.Read(Stream s)+MoveNext()".
        if (tail.Length > 1 && tail[0] == '+' && Char.IsLetter(tail[1]))
        {
            int suffixEnd = tail.IndexOf("()", StringComparison.Ordinal);
            if (suffixEnd < 2)
                return false;

            tail = tail[(suffixEnd + 2)..].TrimStart();
        }

        return isMono ? parts.StartsWithAt && TrySplitMonoLocation(tail, ref parts) : TrySplitLocation(tail, ref parts);
    }

    /// <summary>The code .NET prints after an error's type, "SocketException (10061)" or "(0x80004005)", which isn't a parameter list.</summary>
    private static bool IsErrorCode(ReadOnlySpan<char> parameters)
        => parameters.StartsWith("0x", StringComparison.Ordinal) || !parameters.IsEmpty && !parameters.TrimStart('-').ContainsAnyExceptInRange('0', '9');

    /// <summary>
    /// Ben.Demystifier's "at async Task&lt;string&gt; Acme.Orders.SaveAsync(int id) in C:\src\Orders.cs:line 42": C# return
    /// types and keywords before the name, and lambdas, local functions and iterators as suffixes ("+(int x)=&gt;{}",
    /// "+Local()", "+MoveNext()"). The name is rebuilt in the compiler's form, so the frame stacks with the same frame
    /// from a plain Exception.ToString().
    /// </summary>
    private static bool TrySplitDemystifiedFrame(ReadOnlySpan<char> text, out FrameParts parts)
    {
        parts = default;
        if (!text.StartsWith("at ", StringComparison.Ordinal))
            return false;

        var rest = text[3..];
        int open = IndexOfParameterList(rest);
        if (open < 0)
            return false;

        // A return type or keyword always comes first, which also keeps out lines that aren't .NET frames.
        int nameStart = IndexOfNameStart(rest, open);
        if (nameStart <= 0)
            return false;

        int close = IndexOfClosingParenthesis(rest, open);
        if (close < 0)
            return false;

        var prefix = rest[..nameStart].TrimEnd();
        string name = GetDemystifiedName(rest[nameStart..open]);
        // Constructors are printed as the type: "new Program()", "static Program()", and "Program()" before a lambda's suffix.
        if (EndsWithWord(prefix, "static"))
            name = String.Concat(name, "..cctor");
        else if (EndsWithWord(prefix, "new") || !name.Contains('.'))
            name = String.Concat(name, "..ctor");

        parts.Parameters = rest[(open + 1)..close];
        var tail = rest[(close + 1)..];
        if (tail.StartsWith('+'))
        {
            var suffix = tail[1..];
            int suffixOpen = suffix.IndexOf('(');
            int suffixClose = suffixOpen < 0 ? -1 : IndexOfClosingParenthesis(suffix, suffixOpen);
            if (suffixClose < 0)
                return false;

            int methodDot = name.EndsWith("..ctor", StringComparison.Ordinal) ? name.Length - 6
                : name.EndsWith("..cctor", StringComparison.Ordinal) ? name.Length - 7
                : name.LastIndexOf('.');
            string type = name[..methodDot];
            string method = name[(methodDot + 1)..];
            tail = suffix[(suffixClose + 1)..];
            if (suffixOpen == 0 && tail.StartsWith("=>{}", StringComparison.Ordinal))
            {
                name = $"{type}.<{method}>b__0";
                parts.Parameters = suffix[1..suffixClose];
                tail = tail[4..];
            }
            else if (suffixOpen > 0 && !suffix[..suffixOpen].SequenceEqual("MoveNext"))
            {
                name = $"{type}.<{method}>g__{suffix[..suffixOpen]}|0";
                parts.Parameters = suffix[(suffixOpen + 1)..suffixClose];
            }
        }

        // Lambdas are numbered when a method has more than one: " [1]".
        tail = tail.Trim();
        if (tail.StartsWith('['))
        {
            int indexEnd = tail.IndexOf(']');
            if (indexEnd < 0)
                return false;

            tail = tail[(indexEnd + 1)..].TrimStart();
        }

        parts.Method = name.AsSpan();
        parts.StartsWithAt = true;
        return TrySplitLocation(tail, ref parts);
    }

    /// <summary>The "(" that starts the parameters: right after the name, outside any return type's tuple or generic arguments.</summary>
    private static int IndexOfParameterList(ReadOnlySpan<char> text)
    {
        int depth = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (c == '(' && depth == 0 && index > 0 && (Char.IsLetterOrDigit(text[index - 1]) || text[index - 1] is '_' or '>' or '$'))
                return index;

            if (c is '(' or '<')
                depth++;
            else if (c is ')' or '>')
                depth--;
        }

        return -1;
    }

    /// <summary>Where the name before the parameters starts; generic arguments in it can hold spaces ("Iterator&lt;TSource, TResult&gt;").</summary>
    private static int IndexOfNameStart(ReadOnlySpan<char> text, int open)
    {
        int depth = 0;
        for (int index = open - 1; index >= 0; index--)
        {
            char c = text[index];
            if (c == '>')
                depth++;
            else if (c == '<')
                depth--;
            else if (c == ' ' && depth == 0)
                return index + 1;
        }

        return 0;
    }

    private static int IndexOfClosingParenthesis(ReadOnlySpan<char> text, int open)
    {
        int depth = 0;
        for (int index = open; index < text.Length; index++)
        {
            if (text[index] == '(')
                depth++;
            else if (text[index] == ')' && --depth == 0)
                return index;
        }

        return -1;
    }

    private static bool EndsWithWord(ReadOnlySpan<char> text, ReadOnlySpan<char> word)
        => text.EndsWith(word, StringComparison.Ordinal) && (text.Length == word.Length || text[^(word.Length + 1)] == ' ');

    /// <summary>
    /// Drops generic arguments ("List&lt;T&gt;+Enumerator.MoveNextRare"), but not compiler-generated names that start
    /// with "&lt;", and spells C# keywords as the runtime does ("string.Join" is System.String.Join).
    /// </summary>
    private static string GetDemystifiedName(ReadOnlySpan<char> name)
    {
        var builder = new StringBuilder(name.Length + 8);
        int keywordEnd = name.IndexOfAny('.', '+');
        if (keywordEnd > 0 && GetKeywordTypeName(name[..keywordEnd]) is { } typeName)
        {
            builder.Append(typeName);
            name = name[keywordEnd..];
        }

        int depth = 0;
        for (int index = 0; index < name.Length; index++)
        {
            char c = name[index];
            if (c == '<' && (depth > 0 || index > 0 && (Char.IsLetterOrDigit(name[index - 1]) || name[index - 1] == '_')))
                depth++;
            else if (c == '>' && depth > 0)
                depth--;
            else if (depth == 0)
                builder.Append(c);
        }

        return builder.ToString();
    }

    private static string? GetKeywordTypeName(ReadOnlySpan<char> keyword) => keyword switch
    {
        "string" => "System.String",
        "object" => "System.Object",
        "bool" => "System.Boolean",
        "byte" => "System.Byte",
        "sbyte" => "System.SByte",
        "char" => "System.Char",
        "decimal" => "System.Decimal",
        "double" => "System.Double",
        "float" => "System.Single",
        "int" => "System.Int32",
        "uint" => "System.UInt32",
        "long" => "System.Int64",
        "ulong" => "System.UInt64",
        "short" => "System.Int16",
        "ushort" => "System.UInt16",
        "nint" => "System.IntPtr",
        "nuint" => "System.UIntPtr",
        _ => null
    };

    private static int IndexOfClosingBracket(ReadOnlySpan<char> text, int open)
    {
        int depth = 0;
        for (int index = open; index < text.Length; index++)
        {
            if (text[index] == '[')
                depth++;
            else if (text[index] == ']' && --depth == 0)
                return index;
        }

        return -1;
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

    /// <summary>Unity's "(at Assets/Scripts/Player.cs:42)", or "(at &lt;mvid&gt;:0)" in a build without symbols.</summary>
    private static bool TrySplitUnityLocation(ReadOnlySpan<char> tail, ref FrameParts parts)
    {
        if (tail.IsEmpty)
            return true;

        if (!tail.StartsWith("(at ", StringComparison.Ordinal) || tail[^1] != ')')
            return false;

        var location = tail[4..^1].Trim();
        int colon = location.LastIndexOf(':');
        if (colon <= 0 || !Int32.TryParse(location[(colon + 1)..], System.Globalization.NumberStyles.None, null, out int lineNumber))
            return false;

        parts.File = location[..colon];
        parts.Line = lineNumber;
        return true;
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

    /// <summary>
    /// Java, Kotlin and Scala frames look like .NET frames: "at com.acme.Orders.place(Orders.java:42)", or
    /// "at a.b.c(r8-map-id-1f2e:30)" from an obfuscated app.
    /// </summary>
    private static bool IsJvmFrame(in FrameParts parts)
        => parts.Parameters.EndsWith("Native Method", StringComparison.Ordinal) || parts.Parameters.EndsWith("Unknown Source", StringComparison.Ordinal)
            || IsFileAndLine(parts.Parameters) || IsJvmSourceFile(parts.Parameters) || parts.Method.StartsWith("java.base/", StringComparison.Ordinal);

    /// <summary>"Orders.java", from a JVM app built without line numbers.</summary>
    private static bool IsJvmSourceFile(ReadOnlySpan<char> parameters)
        => parameters.EndsWith(".java", StringComparison.Ordinal) || parameters.EndsWith(".kt", StringComparison.Ordinal)
            || parameters.EndsWith(".scala", StringComparison.Ordinal) || parameters.EndsWith(".groovy", StringComparison.Ordinal);

    /// <summary>"Orders.java:42". A .NET parameter list never ends with a colon and a number.</summary>
    private static bool IsFileAndLine(ReadOnlySpan<char> parameters)
    {
        int colon = parameters.LastIndexOf(':');
        return colon > 0 && colon < parameters.Length - 1 && !parameters[(colon + 1)..].ContainsAnyExceptInRange('0', '9');
    }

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
    [GeneratedRegex(@"^(?<type>[^\s:(]+)(?:\s\((?:0x[0-9A-Fa-f]+|-?\d+)\))?(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^\s*--->\s\(Inner Exception #(?<index>\d+)\)\s(?<type>[^\s:]+)(?:\s\((?:0x[0-9A-Fa-f]+|-?\d+)\))?(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex AggregateHeaderRegex();

    [GeneratedRegex(@"`\d+", RegexOptions.CultureInvariant)]
    private static partial Regex GenericArityRegex();

    [GeneratedRegex(@"<Main>\$", RegexOptions.CultureInvariant)]
    private static partial Regex TopLevelMainRegex();

    // Type.<>c.<<Method>b__3_0>d.MoveNext (an async lambda)
    [GeneratedRegex(@"(?:\.<>c(?:__DisplayClass[\d_]+|__\d+)?)?\.<<(?<method>[^<>]+)>b__[\d_]+>d(?:__\d+)?\.MoveNext\b", RegexOptions.CultureInvariant)]
    private static partial Regex AsyncLambdaRegex();

    // Type.<SaveAsync>d__12.MoveNext (async methods and iterators)
    [GeneratedRegex(@"\.<(?<method>[^<>]+)>d__\d+\.(?:MoveNext|System\.[\w.]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex StateMachineRegex();

    // Type.<Method>g__Local|4_0
    [GeneratedRegex(@"<(?<method>[^<>]+)>g__(?<local>[^|.]+)\|[\d_]+", RegexOptions.CultureInvariant)]
    private static partial Regex LocalFunctionRegex();

    // Type.<<Method>g__Local|4_0>d.MoveNext (an async local function)
    [GeneratedRegex(@"<<(?<method>[^<>]+)>g__(?<local>[^|.]+)\|[\d_]+>d(?:__\d+)?\.MoveNext\b", RegexOptions.CultureInvariant)]
    private static partial Regex AsyncLocalFunctionRegex();

    // Type.<>c__DisplayClass5_0.<Method>b__0, Type.<>c.<Method>b__3_0 and, in a generic method, Type.<>c__5`1.<Method>b__5_0
    [GeneratedRegex(@"(?:\.<>c(?:__DisplayClass[\d_]+|__\d+)?)?\.<(?<method>[^<>]+)>b__[\d_]+", RegexOptions.CultureInvariant)]
    private static partial Regex LambdaRegex();

    [GeneratedRegex(@"\.<>c(?:__DisplayClass[\d_]+|__\d+)?(?=\.)", RegexOptions.CultureInvariant)]
    private static partial Regex DisplayClassRegex();

    [GeneratedRegex(@"<>f__AnonymousType\d*", RegexOptions.CultureInvariant)]
    private static partial Regex AnonymousTypeRegex();

    [GeneratedRegex(@"\blambda_method\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DynamicMethodRegex();

    // F# closures: Module.f@12-3
    [GeneratedRegex(@"@\d+(?:-\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex FSharpClosureRegex();

    // Visual Basic: Type.VB$StateMachine_2_SaveAsync.MoveNext
    [GeneratedRegex(@"\.VB\$StateMachine_\d+_(?<method>\w+)\.MoveNext\b", RegexOptions.CultureInvariant)]
    private static partial Regex VisualBasicStateMachineRegex();

    // Visual Basic: Type._Closure$__5-0._Lambda$__1
    [GeneratedRegex(@"\._Closure\$__R?[\d-]*(?=\.)", RegexOptions.CultureInvariant)]
    private static partial Regex VisualBasicClosureRegex();

    [GeneratedRegex(@"_Lambda\$__[\d-]+", RegexOptions.CultureInvariant)]
    private static partial Regex VisualBasicLambdaRegex();
}
