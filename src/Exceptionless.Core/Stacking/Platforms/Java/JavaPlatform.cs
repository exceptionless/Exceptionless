using System.Text;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Java;

/// <summary>
/// The JVM: Java, Kotlin, Scala and Groovy, on servers and on Android. Parses <c>Throwable.printStackTrace()</c> output,
/// including <c>Caused by:</c> chains, and stacks by the qualified method with compiler-generated names (lambdas,
/// anonymous classes, Kotlin coroutines, Scala closures) and runtime-generated proxies (Spring CGLIB, Hibernate,
/// JDK dynamic proxies) folded back to the class and method the developer wrote.
/// </summary>
public sealed class JavaPlatform : StackingPlatform
{
    public const string PlatformName = "java";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["jvm", "kotlin", "scala", "groovy", "android", "clojure", "spring", "springboot"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-java", "exceptionless-kotlin", "exceptionless-android"];
    public override bool SupportsNamespaces => true;

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Prefixes = ["java.", "javax.", "jdk.", "sun.", "com.sun.", "kotlin.", "kotlinx.", "scala.", "groovy.", "org.codehaus.groovy.", "clojure.", "android.", "androidx.", "com.android.", "dalvik.", "libcore.", "org.jetbrains."]
        },
        // Reflection, futures and class initialization wrap the error that happened; the stack uses its type.
        new WrapperErrorRule
        {
            Types =
            [
                "java.lang.reflect.InvocationTargetException", "java.lang.reflect.UndeclaredThrowableException",
                "java.util.concurrent.ExecutionException", "java.util.concurrent.CompletionException",
                "java.lang.ExceptionInInitializerError"
            ]
        },
        // JDBC exceptions and HTTP errors carry codes that classify them, when a client sends the properties.
        new ErrorCodeRule { Key = "SqlState", Properties = ["SQLState", "sqlState"] },
        new ErrorCodeRule { Key = "ErrorCode", Properties = ["errorCode", "vendorCode"] },
        new ErrorCodeRule { Key = "HttpStatus", Properties = ["statusCode", "httpStatus", "rawStatusCode"] }
    ];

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
                if (indent > suppressedIndent)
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

    public override FrameKind GetDefaultFrameKind(Method method, in FrameDescription description, int version)
        => IsGenerated(method.DeclaringType, description.FileName) ? FrameKind.Library : FrameKind.App;

    public override string NormalizeQualifiedName(string qualifiedName, int version) => NormalizeName(qualifiedName);

    public override string? NormalizeErrorType(string? type, int version)
    {
        if (String.IsNullOrWhiteSpace(type))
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
        foreach (string segment in simpleName.Split('$'))
        {
            // "$$" starts a generated suffix: $$Lambda, $$SpringCGLIB$$0, $$EnhancerBySpringCGLIB$$a1b2.
            if (segment.Length == 0)
            {
                if (segments.Count > 0)
                    break;

                continue;
            }

            if (IsGeneratedClassSuffix(segment))
                break;

            // Anonymous classes and Kotlin lambda classes are numbered in declaration order.
            if (Char.IsAsciiDigit(segment[0]))
                continue;

            segments.Add(segment);
        }

        var sb = new StringBuilder(qualifiedName.Length);
        sb.Append(package);
        bool lambdaClass = segments.Count > 1 && Char.IsLower(segments[^1][0]);
        sb.AppendJoin('.', segments);

        // Kotlin and Groovy closures: the class names the enclosing function; the method is the closure's entry point.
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

    private static bool IsGeneratedClassSuffix(string segment)
        => segment.StartsWith("EnhancerBy", StringComparison.Ordinal) || segment.StartsWith("FastClassBy", StringComparison.Ordinal)
            || segment.StartsWith("SpringCGLIB", StringComparison.Ordinal) || segment.StartsWith("HibernateProxy", StringComparison.Ordinal)
            || segment.StartsWith("ByteBuddy", StringComparison.Ordinal) || segment.StartsWith("MockitoMock", StringComparison.Ordinal);

    /// <summary>Classes the runtime or a framework generates: proxies, lambda glue and CGLIB subclasses.</summary>
    private static bool IsGenerated(string? declaringType, string? fileName)
    {
        if (String.Equals(fileName, "<generated>", StringComparison.Ordinal))
            return true;

        if (declaringType is null)
            return false;

        return declaringType.StartsWith("$Proxy", StringComparison.Ordinal) || declaringType.Contains("$$", StringComparison.Ordinal)
            || declaringType.Contains("$HibernateProxy$", StringComparison.Ordinal) || declaringType.Contains("$ByteBuddy$", StringComparison.Ordinal)
            || declaringType.Contains("$MockitoMock$", StringComparison.Ordinal);
    }

    private static bool IsObfuscated(Method method, string? fileName)
    {
        if (fileName is not null && !fileName.Equals("SourceFile", StringComparison.Ordinal) && !fileName.Equals("Unknown Source", StringComparison.Ordinal))
            return false;

        string? type = method.DeclaringType;
        return type is not null && type.Length <= 2 && method.Name is { Length: <= 2 };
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

    /// <summary>"java.sql.SQLException: Deadlock found" or "Exception in thread "main" java.lang.IllegalStateException".</summary>
    private static ParsedError ParseHeader(ReadOnlySpan<char> header)
    {
        const string ThreadPrefix = "Exception in thread \"";
        if (header.StartsWith(ThreadPrefix, StringComparison.Ordinal))
        {
            int close = header[ThreadPrefix.Length..].IndexOf('"');
            if (close >= 0)
                header = header[(ThreadPrefix.Length + close + 1)..].TrimStart();
        }

        int colon = header.IndexOf(':');
        var type = (colon >= 0 ? header[..colon] : header).Trim();
        var message = colon >= 0 ? header[(colon + 1)..].Trim() : default;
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
        var text = line.Trim();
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

        // A hidden class (JDK 15+ lambdas) carries its address: Importer$$Lambda/0x0000000800c4b440.apply
        int hidden = name.IndexOf("/0x", StringComparison.Ordinal);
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

        // Synthetic accessors and lambda glue sit between two frames of real code and are never the cause.
        if (frame.Name.StartsWith("access$", StringComparison.Ordinal) || frame.DeclaringType.Contains("$$Lambda", StringComparison.Ordinal))
        {
            frame.Data ??= [];
            frame.Data[SkipFrameDataKey] = true;
        }

        return frame;
    }
}
