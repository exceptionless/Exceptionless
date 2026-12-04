using System.Buffers;
using System.Text;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java;

/// <summary>
/// The JVM: Java, Kotlin, Scala, Groovy and Clojure, on servers and on Android. Parses <c>Throwable.printStackTrace()</c>
/// output, including <c>Caused by:</c> chains and the packaging data Logback and Log4j 2 add, and stacks by the qualified
/// method with compiler-generated names (lambdas, anonymous classes, Kotlin coroutines, Scala and Clojure closures) and
/// runtime-generated proxies (Spring CGLIB, Hibernate, JDK dynamic proxies) folded back to the class and method the
/// developer wrote.
/// </summary>
public sealed class JavaPlatform : StackingPlatform
{
    public const string PlatformName = "java";

    private static readonly SearchValues<char> LambdaAddressChars = SearchValues.Create("0123456789abcdefABCDEFx");

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["jvm", "kotlin", "scala", "groovy", "android", "clojure", "spring", "springboot"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-java", "exceptionless-kotlin", "exceptionless-android"];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 20)
                break;

            if (TrySplitFrame(line, out _))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => IsJvmSourceFile(f.FileName));

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        // The outermost error's frames come first; each "Caused by:" section is the error it wrapped. "Suppressed:"
        // sections are other errors (such as a failed close in try-with-resources) and are left out.
        var result = new ParsedStackTrace();
        ParsedError? current = null;
        int suppressedIndent = -1;
        int frameCount = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            var span = line.AsSpan();
            int indent = span.Length - span.TrimStart().Length;
            var text = span.Trim();
            if (text.IsEmpty)
                continue;

            if (suppressedIndent >= 0)
            {
                // A suppressed error's own frames are indented deeper, and its cause prints "Caused by:" at the
                // suppressed line's indent.
                if (indent > suppressedIndent || indent == suppressedIndent && suppressedIndent > 0 && text.StartsWith("Caused by:", StringComparison.Ordinal))
                    continue;

                suppressedIndent = -1;
            }

            if (text.StartsWith("Suppressed:", StringComparison.Ordinal))
            {
                suppressedIndent = indent;
                continue;
            }

            if (text.StartsWith("Caused by:", StringComparison.Ordinal))
            {
                current = ParseHeader(text["Caused by:".Length..].Trim());
                result.InnerErrors.Add(current);
                // The frame limit is per error: the root cause comes last and matters most.
                frameCount = 0;
                continue;
            }

            if (!TrySplitFrame(line, out var parts))
                continue;

            if (frameCount++ >= MaximumFrames)
                continue;

            var frame = CreateFrame(parts);
            if (current is null)
                result.Frames.Add(frame);
            else
                current.Frames.Add(frame);
        }

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
        => new(GetRawQualifiedName(method), (method as StackFrame)?.FileName);

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        string? qualifiedName = description.QualifiedName;
        if (qualifiedName is null)
            return new FrameKey(description.FileName ?? String.Empty, false);

        // R8 and ProGuard rename classes and methods ("a.b.c.a"), and the names change with every build: the type and
        // message tell problems apart instead.
        if (IsObfuscated(method, description.FileName))
            return new FrameKey("<obfuscated>", false);

        return new FrameKey(NormalizeName(qualifiedName), true);
    }

    /// <summary>Synthetic accessors and lambda glue sit between two frames of real code and are never the cause.</summary>
    public override bool IsSkippedFrame(Method frame, int version)
        => base.IsSkippedFrame(frame, version) || frame.Name?.StartsWith("access$", StringComparison.Ordinal) == true
            || frame.DeclaringType?.Contains("$$Lambda", StringComparison.Ordinal) == true;

    /// <summary>The JDK's own classes, which change with JDK upgrades: a library frame tells more when there's no app frame.</summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => frame.DeclaringNamespace is { } ns && (IsPackage(ns, "java") || IsPackage(ns, "jdk") || IsPackage(ns, "sun"));

    private static bool IsPackage(string ns, string root)
        => ns.StartsWith(root, StringComparison.Ordinal) && (ns.Length == root.Length || ns[root.Length] == '.');

    public override string NormalizeQualifiedName(string qualifiedName, int version) => NormalizeName(qualifiedName);

    public override string? NormalizeErrorType(string? type, int version)
    {
        if (String.IsNullOrWhiteSpace(type))
            return null;

        // Android's record of where a foreground service was started isn't an error; the error that wraps it is.
        if (type.Trim() == "android.app.StackTrace")
            return null;

        // Nested classes print with '$' (HttpClientErrorException$NotFound); Scala objects end with it.
        return type.Trim().TrimEnd('$').Replace('$', '.');
    }

    /// <summary>
    /// Folds compiler- and runtime-generated names into the class and method the developer wrote, so a stack survives
    /// recompiling and redeploying:
    /// <c>OrderService$$SpringCGLIB$$0.place</c> and <c>OrderService$$EnhancerBySpringCGLIB$$a1b2.place</c> become
    /// <c>OrderService.place</c>; <c>Importer.lambda$processAll$3</c> becomes <c>Importer.processAll.lambda</c>;
    /// Kotlin's <c>OrderService$process$1.invokeSuspend</c> becomes <c>OrderService.process.lambda</c>; Scala's
    /// <c>Orders$.$anonfun$place$1</c> becomes <c>Orders.place.lambda</c>.
    /// </summary>
    public static string NormalizeName(string qualifiedName)
    {
        int methodDot = qualifiedName.LastIndexOf('.');
        if (methodDot <= 0 || methodDot == qualifiedName.Length - 1)
            return qualifiedName;

        string className = qualifiedName[..methodDot];
        string method = qualifiedName[(methodDot + 1)..];
        if (className.IndexOf('$') < 0 && method.IndexOf('$') < 0)
            return qualifiedName;

        int packageDot = className.LastIndexOf('.');
        string package = packageDot > 0 ? className[..(packageDot + 1)] : String.Empty;
        string simpleName = packageDot > 0 ? className[(packageDot + 1)..] : className;

        // JDK dynamic proxies: jdk.proxy2.$Proxy123.place
        if (simpleName.StartsWith("$Proxy", StringComparison.Ordinal))
            simpleName = "$Proxy";

        var segments = new List<string>();
        bool closureClass = false;
        bool anonymous = false;
        string[] parts = simpleName.Split('$');
        for (int index = 0; index < parts.Length; index++)
        {
            string segment = parts[index];

            // "$$" starts a generated suffix: $$Lambda, $$SpringCGLIB$$0, $$EnhancerBySpringCGLIB$$a1b2.
            if (segment.Length == 0)
            {
                if (segments.Count == 0)
                    continue;

                // Scala 2.10 and 2.11 closures are classes named for the enclosing method: Harvest$$anonfun$receive$1
                if (index + 1 < parts.Length && parts[index + 1].Equals("anonfun", StringComparison.Ordinal))
                {
                    if (index + 2 < parts.Length && parts[index + 2] is { Length: > 0 } enclosingMethod && !Char.IsAsciiDigit(enclosingMethod[0]))
                        segments.Add(enclosingMethod);

                    closureClass = true;
                }

                break;
            }

            if (IsGeneratedClassSuffix(segment))
                break;

            // Anonymous classes and Kotlin lambda classes are numbered in declaration order.
            if (Char.IsAsciiDigit(segment[0]))
            {
                anonymous = true;
                continue;
            }

            // Clojure numbers anonymous functions and REPL forms: make_sandwich$fn__1187, user$eval2411
            if (segments.Count > 0 && TryGetClojureGeneratedName(segment, out bool isFunction))
            {
                if (isFunction)
                    closureClass = true;
                else
                    segments.Add("eval");

                continue;
            }

            // Groovy closures are numbered too: _run_closure3 is the third closure in run().
            if (TryGetGroovyClosureMethod(segment, out string? enclosing))
            {
                if (enclosing.Length > 0)
                    segments.Add(enclosing);

                closureClass = true;
                continue;
            }

            segments.Add(segment);
        }

        var sb = new StringBuilder(qualifiedName.Length);
        sb.Append(package);
        sb.AppendJoin('.', segments);

        // Clojure compiles each function to a class named for it (stacktraces.core$make_sandwich), called through invoke.
        if (segments.Count > 1 && Char.IsAsciiLetterLower(segments[0][0]) && IsClojureEntryPoint(method))
            return closureClass ? sb.Append(".lambda").ToString() : sb.ToString();

        // Kotlin and Groovy closures: the class names the enclosing function; the method is the closure's entry point.
        // A Kotlin coroutine lambda in a constructor or property initializer is only numbered: CategoryListViewModel$1
        bool lambdaClass = closureClass || segments.Count > 1 && Char.IsLower(segments[^1][0])
            || anonymous && method.Equals("invokeSuspend", StringComparison.Ordinal);
        if (lambdaClass)
            return sb.Append(".lambda").ToString();

        sb.Append('.').Append(NormalizeMethodName(method));
        return sb.ToString();
    }

    private static string NormalizeMethodName(string method)
    {
        if (method.IndexOf('$') < 0)
            return method;

        // Java lambdas: lambda$processAll$3, lambda$new$0, lambda$static$1
        if (method.StartsWith("lambda$", StringComparison.Ordinal))
        {
            int end = method.IndexOf('$', 7);
            string enclosing = end > 7 ? method[7..end] : method[7..];
            return String.Concat(enclosing, ".lambda");
        }

        // Scala closures: $anonfun$place$1, $anonfun$place$adapted$1
        if (method.StartsWith("$anonfun$", StringComparison.Ordinal))
        {
            int end = method.IndexOf('$', 9);
            string enclosing = end > 9 ? method[9..end] : method[9..];
            return String.Concat(enclosing, ".lambda");
        }

        // Kotlin: place$default, place$suspendImpl, place$lambda$0, place$lambda-1
        int dollar = method.IndexOf('$');
        if (dollar <= 0)
            return method;

        string name = method[..dollar];
        return method.AsSpan(dollar).Contains("lambda", StringComparison.Ordinal) ? String.Concat(name, ".lambda") : name;
    }

    /// <summary>Clojure's numbered names: "fn__1187" (an anonymous function), "eval2411" (a REPL form).</summary>
    private static bool TryGetClojureGeneratedName(string segment, out bool isFunction)
    {
        isFunction = false;
        int separator = segment.LastIndexOf("__", StringComparison.Ordinal);
        if (separator > 0 && separator + 2 < segment.Length && !segment.AsSpan(separator + 2).ContainsAnyExceptInRange('0', '9'))
        {
            isFunction = true;
            return true;
        }

        return segment.Length > 4 && segment.StartsWith("eval", StringComparison.Ordinal) && !segment.AsSpan(4).ContainsAnyExceptInRange('0', '9');
    }

    private static bool IsClojureEntryPoint(string method)
        => method is "invoke" or "doInvoke" or "invokeStatic" or "invokePrim" or "applyTo";

    /// <summary>"_run_closure3" names the method "run"; a nested "_closure2" names none.</summary>
    private static bool TryGetGroovyClosureMethod(string segment, out string enclosing)
    {
        enclosing = String.Empty;
        int closure = segment.LastIndexOf("_closure", StringComparison.Ordinal);
        if (segment[0] != '_' || closure < 0 || closure + 8 == segment.Length || segment.AsSpan(closure + 8).ContainsAnyExceptInRange('0', '9'))
            return false;

        enclosing = closure > 1 ? segment[1..closure] : String.Empty;
        return true;
    }

    private static bool IsGeneratedClassSuffix(string segment)
        => segment.StartsWith("EnhancerBy", StringComparison.Ordinal) || segment.StartsWith("FastClassBy", StringComparison.Ordinal)
            || segment.StartsWith("SpringCGLIB", StringComparison.Ordinal) || segment.StartsWith("HibernateProxy", StringComparison.Ordinal)
            || segment.StartsWith("ByteBuddy", StringComparison.Ordinal) || segment.StartsWith("MockitoMock", StringComparison.Ordinal);

    private static bool IsObfuscated(Method method, string? fileName)
    {
        if (fileName is not null && !fileName.Equals("SourceFile", StringComparison.Ordinal) && !fileName.Equals("Unknown Source", StringComparison.Ordinal))
            return false;

        if (method.Name is not { Length: <= 2 } name)
            return false;

        // R8 also renames the methods of classes it keeps by name, such as an activity the manifest names: SignUpActivity.q
        if (fileName is not null && !name.AsSpan().ContainsAnyExceptInRange('a', 'z'))
            return true;

        return method.DeclaringType is { Length: <= 2 };
    }

    private static bool IsJvmSourceFile(string? fileName)
        => fileName is not null && (fileName.EndsWith(".java", StringComparison.Ordinal) || fileName.EndsWith(".kt", StringComparison.Ordinal)
            || fileName.EndsWith(".scala", StringComparison.Ordinal) || fileName.EndsWith(".groovy", StringComparison.Ordinal)
            || fileName.EndsWith(".clj", StringComparison.Ordinal));

    private static string? GetRawQualifiedName(Method method)
    {
        if (String.IsNullOrEmpty(method.Name))
            return null;

        var sb = new StringBuilder();
        if (!String.IsNullOrEmpty(method.DeclaringNamespace))
            sb.Append(method.DeclaringNamespace).Append('.');
        if (!String.IsNullOrEmpty(method.DeclaringType))
            sb.Append(method.DeclaringType).Append('.');

        return sb.Append(method.Name).ToString();
    }

    /// <summary>"java.sql.SQLException: Deadlock found", the text after "Caused by:".</summary>
    private static ParsedError ParseHeader(ReadOnlySpan<char> header)
    {
        int colon = header.IndexOf(':');
        var type = (colon >= 0 ? header[..colon] : header).Trim();
        var message = colon >= 0 ? header[(colon + 1)..].Trim() : default;

        // Android attaches where a foreground service was started as a cause that isn't an error: its frames find the
        // app's code, and without a type the error that wraps it names the problem.
        if (type.SequenceEqual("android.app.StackTrace"))
            type = default;

        return new ParsedError
        {
            Type = type.IsEmpty || type.ContainsAny(' ', '\t') ? null : type.ToString(),
            Message = message.IsEmpty ? null : message.ToString()
        };
    }

    private ref struct FrameParts
    {
        public ReadOnlySpan<char> Package;
        public ReadOnlySpan<char> Type;
        public ReadOnlySpan<char> Method;
        public ReadOnlySpan<char> File;
        public int Line;
    }

    /// <summary>
    /// Splits "at [loader/][module@version/]package.Class.method(File.java:42)" without regular expressions, so hostile
    /// input costs linear time. The location may also be "Native Method", "Unknown Source", "SourceFile:12" or "&lt;generated&gt;".
    /// </summary>
    private static bool TrySplitFrame(ReadOnlySpan<char> line, out FrameParts parts)
    {
        parts = default;
        var text = TrimPackagingData(line.Trim());
        if (!text.StartsWith("at ", StringComparison.Ordinal) || !text.EndsWith(")", StringComparison.Ordinal))
            return false;

        text = text[3..].TrimStart();
        int open = text.IndexOf('(');
        if (open <= 0)
            return false;

        var name = text[..open];
        var location = text[(open + 1)..^1];
        if (name.ContainsAny(' ', '\t') || location.Contains('(') || location.Contains(')'))
            return false;

        if (!TrySplitLocation(location, ref parts))
            return false;

        // Lambda classes carry an address that changes with every start: Importer$$Lambda/0x0000000800c4b440.apply
        // (JDK 15+ hidden classes), Totals$$Lambda$3/455659002.apply (JDK 8).
        int hidden = IndexOfLambdaAddress(name);
        if (hidden > 0)
        {
            int next = name[hidden..].IndexOf('.');
            if (next < 0)
                return false;

            name = String.Concat(name[..hidden], name[(hidden + next)..]).AsSpan();
        }

        // Class loader and module prefixes: app//com.acme.Foo.bar, java.base/java.lang.Thread.run
        int slash = name.LastIndexOf('/');
        if (slash >= 0)
            name = name[(slash + 1)..];

        int methodDot = name.LastIndexOf('.');
        if (methodDot <= 0 || methodDot == name.Length - 1)
            return false;

        parts.Method = name[(methodDot + 1)..];
        var className = name[..methodDot];
        int packageDot = className.LastIndexOf('.');
        parts.Package = packageDot > 0 ? className[..packageDot] : default;
        parts.Type = packageDot > 0 ? className[(packageDot + 1)..] : className;
        return !parts.Type.IsEmpty && IsIdentifierLike(parts.Method) && IsIdentifierLike(parts.Type);
    }

    /// <summary>
    /// Logback and Log4j 2 print where each frame's class came from after it: "(Foo.java:42) ~[spring-orm-6.1.2.jar:6.1.2]",
    /// "[classes/:na]", "~[?:?]".
    /// </summary>
    private static ReadOnlySpan<char> TrimPackagingData(ReadOnlySpan<char> text)
    {
        if (!text.EndsWith("]", StringComparison.Ordinal))
            return text;

        int open = text.LastIndexOf('[');
        if (open <= 0)
            return text;

        var head = text[..open];
        if (head.EndsWith("~", StringComparison.Ordinal))
            head = head[..^1];

        head = head.TrimEnd();
        return head.EndsWith(")", StringComparison.Ordinal) ? head : text;
    }

    /// <summary>The slash before a lambda class's address ("/0x0000000800c4b440." or "/455659002."), or -1.</summary>
    private static int IndexOfLambdaAddress(ReadOnlySpan<char> name)
    {
        // Module and class loader prefixes end in a slash too, but a package never starts with a digit.
        int offset = 0;
        while (offset < name.Length)
        {
            int slash = name[offset..].IndexOf('/');
            if (slash < 0)
                return -1;

            slash += offset;
            var address = name[(slash + 1)..];
            int end = address.IndexOf('.');
            if (end > 0 && Char.IsAsciiDigit(address[0]) && !address[..end].ContainsAnyExcept(LambdaAddressChars))
                return slash;

            offset = slash + 1;
        }

        return -1;
    }

    private static bool TrySplitLocation(ReadOnlySpan<char> location, ref FrameParts parts)
    {
        if (location.SequenceEqual("Native Method") || location.SequenceEqual("Unknown Source") || location.SequenceEqual("<generated>"))
        {
            if (location.SequenceEqual("<generated>"))
                parts.File = location;

            return true;
        }

        int colon = location.LastIndexOf(':');
        var file = colon > 0 ? location[..colon] : location;
        if (file.IsEmpty || file.ContainsAny(' ', '\t') && !file.SequenceEqual("Unknown Source"))
            return false;

        if (colon > 0)
        {
            if (!Int32.TryParse(location[(colon + 1)..], System.Globalization.NumberStyles.None, null, out int lineNumber))
                return false;

            parts.Line = lineNumber;
        }

        // A file name has an extension, or is the "SourceFile" R8 writes.
        if (!file.SequenceEqual("Unknown Source") && !file.SequenceEqual("SourceFile") && file.IndexOf('.') <= 0)
            return false;

        parts.File = file;
        return true;
    }

    private static bool IsIdentifierLike(ReadOnlySpan<char> value)
    {
        foreach (char c in value)
        {
            if (!(Char.IsLetterOrDigit(c) || c is '_' or '$' or '<' or '>' or '-' or '.'))
                return false;
        }

        return true;
    }

    private static StackFrame CreateFrame(in FrameParts parts)
    {
        var frame = new StackFrame
        {
            DeclaringNamespace = parts.Package.IsEmpty ? null : parts.Package.ToString(),
            DeclaringType = parts.Type.ToString(),
            Name = parts.Method.ToString()
        };

        if (!parts.File.IsEmpty)
            frame.FileName = parts.File.ToString();
        if (parts.Line > 0)
            frame.LineNumber = parts.Line;

        return frame;
    }
}
