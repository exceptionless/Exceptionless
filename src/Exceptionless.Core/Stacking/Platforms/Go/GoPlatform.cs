using System.Text.RegularExpressions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.Go;

/// <summary>
/// Go: parses panics and <c>runtime/debug.Stack()</c> output (a function line followed by an indented file:line line),
/// and gin's Recovery output (a file:line (pc) line followed by an indented function line), and stacks by the fully
/// qualified function, with pointer receivers, closures and generic arguments folded away.
/// </summary>
public sealed partial class GoPlatform : StackingPlatform
{
    public const string PlatformName = "go";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["golang"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-go"];

    public override int CountFrameLines(IReadOnlyList<string> lines, int version)
    {
        int count = 0;
        for (int i = 0; i < Math.Min(lines.Count, 40); i++)
        {
            string line = lines[i];
            if (IsIndented(line) ? SafeIsMatch(LocationRegex(), line) : IsGinLocation(line))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".go", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        string? pendingFunction = null;
        StackFrame? ginFrame = null;
        int panicIndex = -1;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (IsIndented(line))
            {
                // gin prints the function after its location, without its package: "\t(*Context).Next: c.handlers[c.index](c)".
                // The line is missing when the source file isn't on the server.
                if (ginFrame is not null)
                {
                    var ginFunction = SafeMatch(GinFunctionRegex(), line);
                    if (ginFunction.Success)
                        ginFrame.Name = ginFunction.Groups["function"].Value;

                    ginFrame = null;
                    continue;
                }

                var location = SafeMatch(LocationRegex(), line);
                if (location.Success && pendingFunction is not null)
                {
                    var frame = new StackFrame { FileName = location.Groups["file"].Value };
                    if (Int32.TryParse(location.Groups["line"].ValueSpan, out int lineNumber))
                        frame.LineNumber = lineNumber;

                    SetFunction(frame, pendingFunction);
                    result.Frames.Add(frame);
                    if (pendingFunction is "panic" or "runtime.gopanic")
                        panicIndex = result.Frames.Count - 1;
                }

                pendingFunction = null;
                continue;
            }

            // "created by" marks the goroutine's creator, not part of the panic's call stack.
            if (line.StartsWith("created by ", StringComparison.Ordinal))
                break;

            ginFrame = line.Contains(".go:", StringComparison.Ordinal) ? AddGinFrame(result, line) : null;
            if (ginFrame is not null)
            {
                pendingFunction = null;
                continue;
            }

            var function = SafeMatch(FunctionRegex(), line);
            pendingFunction = function.Success ? function.Groups["function"].Value : null;
        }

        // debug.Stack() called from a recover handler lists the handler first, then panic, then the code that panicked.
        // The handler and panic itself are never the cause.
        for (int index = 0; index <= panicIndex; index++)
        {
            result.Frames[index].Data ??= [];
            result.Frames[index].Data![SkipFrameDataKey] = true;
        }

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
    {
        string? qualifiedName = String.IsNullOrEmpty(method.Name) ? null : JoinQualifiedName(method);
        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    /// <summary>gin's frames have no package in their name, so namespace rules match the package their file is in.</summary>
    public override string? GetNamespace(Method method)
    {
        if (!String.IsNullOrEmpty(method.DeclaringNamespace))
            return method.DeclaringNamespace;

        return method.Data is not null && method.Data.TryGetValue(PackageDataKey, out object? package) ? package as string : null;
    }

    /// <summary>
    /// The runtime's own frames (runtime.throw, runtime.mapassign) are shared by every fatal error, so a library frame
    /// above them says more when the app has none.
    /// </summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => GetNamespace(frame) is { } package && (String.Equals(package, "runtime", StringComparison.Ordinal) || package.StartsWith("runtime/", StringComparison.Ordinal));

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
        => description.QualifiedName is null
            ? new FrameKey(SourcePaths.LastSegments(description.FileName) ?? String.Empty, false)
            : new FrameKey(NormalizeFunction(description.QualifiedName), true);

    /// <summary>Packages are paths, such as <c>net/http</c> or <c>github.com/acme/shop/orders</c>.</summary>
    public override char NamespaceSeparator => '/';

    /// <summary>The data key for the package of a gin frame, read from its path.</summary>
    private const string PackageDataKey = "@stacking_package";

    public override string NormalizeQualifiedName(string qualifiedName, int version) => NormalizeFunction(qualifiedName);

    public override string? NormalizeErrorType(string? type, int version) => String.IsNullOrWhiteSpace(type) ? null : type.Trim().TrimStart('*');

    /// <summary>
    /// <c>github.com/acme/shop/orders.(*Service).Place.func2.1</c> becomes <c>github.com/acme/shop/orders.Service.Place.func</c>.
    /// </summary>
    public static string NormalizeFunction(string function)
    {
        string normalized = PointerReceiverRegex().Replace(function, "${type}");
        normalized = GenericArgumentsRegex().Replace(normalized, String.Empty);
        return ClosureRegex().Replace(normalized, ".func");
    }

    private static bool IsIndented(string line) => line.StartsWith('\t') || line.StartsWith("    ", StringComparison.Ordinal);

    // Function lines never name a .go file, so only a few lines pay for the match.
    private static bool IsGinLocation(string line) => line.Contains(".go:", StringComparison.Ordinal) && SafeIsMatch(GinLocationRegex(), line);

    private static StackFrame? AddGinFrame(ParsedStackTrace result, string line)
    {
        var location = SafeMatch(GinLocationRegex(), line);
        if (!location.Success)
            return null;

        var frame = new StackFrame { FileName = location.Groups["file"].Value };
        if (Int32.TryParse(location.Groups["line"].ValueSpan, out int lineNumber))
            frame.LineNumber = lineNumber;

        if (GetPackageFromPath(frame.FileName) is { } package)
            frame.Data = new DataDictionary { [PackageDataKey] = package };

        result.Frames.Add(frame);
        return frame;
    }

    /// <summary>
    /// The package a file is in when its path says so: the directories after the last <c>/src/</c>, which is the
    /// standard library under GOROOT (<c>/usr/local/go/src/net/http/server.go</c>) and the import path under GOPATH.
    /// Installed modules are matched by their path instead.
    /// </summary>
    private static string? GetPackageFromPath(string file)
    {
        string path = file.Replace('\\', '/');
        int slash = path.LastIndexOf('/');
        int src = slash > 0 ? path.LastIndexOf("/src/", slash, StringComparison.Ordinal) : -1;
        return src < 0 || src + 5 >= slash ? null : path[(src + 5)..slash];
    }

    private static void SetFunction(StackFrame frame, string function)
    {
        // The package path ends at the last slash; the function and receiver follow the first dot after it.
        int slash = function.LastIndexOf('/');
        int dot = function.IndexOf('.', slash + 1);
        if (dot <= 0)
        {
            // The builtin panic is printed without its package.
            frame.DeclaringNamespace = String.Equals(function, "panic", StringComparison.Ordinal) ? "runtime" : null;
            frame.Name = function;
            return;
        }

        frame.DeclaringNamespace = function[..dot];
        frame.Name = function[(dot + 1)..];
    }

    // "github.com/acme/shop/orders.(*Service).Place(0xc000012345, {0x1234, 0x5})", "main.main()", or a package whose last
    // part has a dot, "gopkg.in/yaml%2ev3.Unmarshal(...)"
    [GeneratedRegex(@"^(?:panic\(.*?\)\s*)?(?<function>[\w./*()\[\]~%-]+?)(?:\((?:[^()]*)\))?(?:\s+\.\.\.)?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FunctionRegex();

    // "\t/app/orders/service.go:42 +0x1d", "\tC:/Program Files/Go/src/runtime/panic.go:890 +0x262", and in fatal errors
    // "\t/usr/local/go/src/runtime/panic.go:992 +0x50 fp=0xc0001a99e0 sp=0xc0001a99b0 pc=0x43df90"
    [GeneratedRegex(@"^\s+(?<file>\S.*?\.go):(?<line>\d+)(?:\s+\+0x[0-9a-fA-F]+)?(?:\s+fp=0x[0-9a-fA-F]+\s+sp=0x[0-9a-fA-F]+\s+pc=0x[0-9a-fA-F]+)?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex LocationRegex();

    // gin's Recovery: "/app/handlers/orders.go:42 (0x74fd81)"
    [GeneratedRegex(@"^(?<file>\S.*?\.go):(?<line>\d+) \(0x[0-9a-fA-F]+\)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex GinLocationRegex();

    // gin's Recovery: "\t(*Context).Next: c.handlers[c.index](c)" or "\tmain.func1: if err := c.Bind(&p); err != nil {"
    [GeneratedRegex(@"^\s+(?<function>[\w.*()\[\]~-]+): ", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex GinFunctionRegex();

    [GeneratedRegex(@"\(\*?(?<type>\w+)(?:\[[^\]]*\])?\)", RegexOptions.CultureInvariant)]
    private static partial Regex PointerReceiverRegex();

    [GeneratedRegex(@"\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex GenericArgumentsRegex();

    [GeneratedRegex(@"\.func\d+(?:\.\d+)*", RegexOptions.CultureInvariant)]
    private static partial Regex ClosureRegex();
}
