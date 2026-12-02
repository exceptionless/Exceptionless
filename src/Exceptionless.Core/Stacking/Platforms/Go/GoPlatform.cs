using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Go;

/// <summary>
/// Go: parses panics and <c>runtime/debug.Stack()</c> output (a function line followed by an indented file:line line)
/// and stacks by the fully qualified function, with pointer receivers, closures and generic arguments folded away.
/// </summary>
public sealed partial class GoPlatform : StackingPlatform
{
    public const string PlatformName = "go";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["golang"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-go"];
    public override bool SupportsNamespaces => true;

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Prefixes = ["runtime.", "runtime/", "testing."],
            Paths = ["/go/src/", "/pkg/mod/", "/vendor/", "@v", "/libexec/src/", "/golang/src/"]
        }
    ];

    public override int CountFrameLines(string rawStackTrace)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            if (line.StartsWith('\t') && SafeMatch(LocationRegex(), line).Success)
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames)
        => frames.Count(f => f.FileName?.EndsWith(".go", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace)
    {
        var result = new ParsedStackTrace();
        string? pendingFunction = null;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (line.StartsWith('\t') || line.StartsWith("    ", StringComparison.Ordinal))
            {
                var location = SafeMatch(LocationRegex(), line);
                if (location.Success && pendingFunction is not null)
                {
                    var frame = new StackFrame { FileName = location.Groups["file"].Value };
                    if (Int32.TryParse(location.Groups["line"].ValueSpan, out int lineNumber))
                        frame.LineNumber = lineNumber;

                    SetFunction(frame, pendingFunction);
                    result.Frames.Add(frame);
                }

                pendingFunction = null;
                continue;
            }

            // "created by" marks the goroutine's creator, not part of the panic's call stack.
            if (line.StartsWith("created by ", StringComparison.Ordinal))
                break;

            var function = SafeMatch(FunctionRegex(), line);
            pendingFunction = function.Success ? function.Groups["function"].Value : null;
        }

        return result;
    }

    public override FrameDescription Describe(Method method)
    {
        string? qualifiedName = String.IsNullOrEmpty(method.Name) ? null : DotNet.DotNetPlatform.GetQualifiedName(method);
        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description)
        => description.QualifiedName is null
            ? new FrameKey(SourcePaths.LastSegments(description.FileName) ?? String.Empty, false)
            : new FrameKey(NormalizeFunction(description.QualifiedName), true);

    private static readonly HashSet<string> StandardLibraryRoots =
    [
        "archive", "bufio", "bytes", "cmp", "compress", "container", "context", "crypto", "database", "debug", "embed",
        "encoding", "errors", "expvar", "flag", "fmt", "go", "hash", "html", "image", "index", "internal", "io", "iter", "log",
        "maps", "math", "mime", "net", "os", "path", "plugin", "reflect", "regexp", "runtime", "slices", "sort", "strconv",
        "strings", "structs", "sync", "syscall", "testing", "text", "time", "unicode", "unique", "unsafe", "vendor"
    ];

    /// <summary>
    /// Standard library packages (<c>net/http</c>, <c>encoding/json</c>) are library code; everything else, including
    /// <c>main</c> and module paths, is the app's own code unless a rule says otherwise.
    /// </summary>
    public override FrameKind GetDefaultFrameKind(Method method, in FrameDescription description)
    {
        string? package = method.DeclaringNamespace;
        if (String.IsNullOrEmpty(package))
            return FrameKind.App;

        int slash = package.IndexOf('/');
        string first = slash < 0 ? package : package[..slash];
        return StandardLibraryRoots.Contains(first) ? FrameKind.Library : FrameKind.App;
    }

    public override string? NormalizeErrorType(string? type) => String.IsNullOrWhiteSpace(type) ? null : type.Trim().TrimStart('*');

    /// <summary>
    /// <c>github.com/acme/shop/orders.(*Service).Place.func2.1</c> becomes <c>github.com/acme/shop/orders.Service.Place.func</c>.
    /// </summary>
    public static string NormalizeFunction(string function)
    {
        string normalized = PointerReceiverRegex().Replace(function, "${type}");
        normalized = GenericArgumentsRegex().Replace(normalized, String.Empty);
        return ClosureRegex().Replace(normalized, ".func");
    }

    private static void SetFunction(StackFrame frame, string function)
    {
        // The package path ends at the last slash; the function and receiver follow the first dot after it.
        int slash = function.LastIndexOf('/');
        int dot = function.IndexOf('.', slash + 1);
        if (dot <= 0)
        {
            frame.Name = function;
            return;
        }

        frame.DeclaringNamespace = function[..dot];
        frame.Name = function[(dot + 1)..];
    }

    // "github.com/acme/shop/orders.(*Service).Place(0xc000012345, {0x1234, 0x5})" or "main.main()"
    [GeneratedRegex(@"^(?:panic\(.*?\)\s*)?(?<function>[\w./*()\[\]~-]+?)(?:\((?:[^()]*)\))?(?:\s+\.\.\.)?\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex FunctionRegex();

    // "\t/app/orders/service.go:42 +0x1d"
    [GeneratedRegex(@"^\s+(?<file>\S+?\.go):(?<line>\d+)(?:\s+\+0x[0-9a-fA-F]+)?\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex LocationRegex();

    [GeneratedRegex(@"\(\*?(?<type>\w+)(?:\[[^\]]*\])?\)", RegexOptions.CultureInvariant)]
    private static partial Regex PointerReceiverRegex();

    [GeneratedRegex(@"\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex GenericArgumentsRegex();

    [GeneratedRegex(@"\.func\d+(?:\.\d+)*", RegexOptions.CultureInvariant)]
    private static partial Regex ClosureRegex();
}
