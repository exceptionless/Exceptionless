using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Php;

/// <summary>
/// PHP: parses <c>Throwable::getTraceAsString()</c> output (<c>#0 /app/src/File.php(42): Class-&gt;method()</c>) and
/// stacks by class and method, with closures folded away.
/// </summary>
public sealed partial class PhpPlatform : StackingPlatform
{
    public const string PlatformName = "php";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["laravel", "symfony"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-php"];
    public override bool SupportsNamespaces => true;

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Prefixes = ["Illuminate\\", "Symfony\\", "Laravel\\", "Laminas\\", "Doctrine\\", "GuzzleHttp\\", "Monolog\\", "Composer\\", "PHPUnit\\"],
            Paths = ["/vendor/", "\\vendor\\", "[internal function]"],
            // Composer's directory is lowercase; app namespaces like App\\Models\\Vendor are not.
            PathComparison = StringComparison.Ordinal
        },
        new ErrorCodeRule { Key = "SqlState", Types = ["PDOException", "Doctrine\\DBAL\\Exception\\DriverException", "Illuminate\\Database\\QueryException"], Properties = ["code", "errorInfo"], ValuePattern = SqlStateRegex() },
        new WrapperErrorRule { Types = ["Illuminate\\View\\ViewException", "Twig\\Error\\RuntimeError"] }
    ];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            if (line.StartsWith('#') && SafeMatch(FrameRegex(), line).Success)
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".php", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (!line.StartsWith('#'))
                continue;

            var match = SafeMatch(FrameRegex(), line);
            if (!match.Success || match.Groups["function"].Value == "{main}")
                continue;

            var frame = new StackFrame { FileName = "[internal function]" };
            if (match.Groups["file"].Success)
            {
                frame.FileName = match.Groups["file"].Value.Trim();
                if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber))
                    frame.LineNumber = lineNumber;
            }

            string function = match.Groups["function"].Value;
            int separator = function.IndexOf("->", StringComparison.Ordinal);
            int length = 2;
            if (separator < 0)
                separator = function.IndexOf("::", StringComparison.Ordinal);
            if (separator > 0)
            {
                string type = function[..separator];
                int namespaceEnd = type.LastIndexOf('\\');
                frame.DeclaringNamespace = namespaceEnd > 0 ? type[..namespaceEnd] : null;
                frame.DeclaringType = namespaceEnd > 0 ? type[(namespaceEnd + 1)..] : type;
                frame.Name = function[(separator + length)..];
            }
            else
            {
                frame.Name = function;
            }

            result.Frames.Add(frame);
        }

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
    {
        if (String.IsNullOrEmpty(method.Name))
            return new FrameDescription(null, (method as StackFrame)?.FileName);

        string qualifiedName = method.DeclaringType is null
            ? method.Name
            : String.Concat(method.DeclaringNamespace is null ? null : method.DeclaringNamespace + "\\", method.DeclaringType, "::", method.Name);

        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        if (description.QualifiedName is null)
            return new FrameKey(SourcePaths.LastSegments(description.FileName) ?? String.Empty, false);

        string function = ClosureRegex().Replace(description.QualifiedName, "closure");

        // A function outside a class is identified by its file too.
        return method.DeclaringType is null && SourcePaths.LastSegments(description.FileName) is { } path
            ? new FrameKey(String.Concat(path, ":", function), true)
            : new FrameKey(function, true);
    }

    // "#0 /var/www/app/src/Service/OrderService.php(42): App\Service\OrderService->place(Object(App\Entity\Order))"
    // "#1 [internal function]: App\Http\Controller->__invoke()"
    [GeneratedRegex(@"^#\d+\s+(?:(?<file>[^(\[]+?)\((?<line>\d+)\)|\[internal function\]):\s+(?<function>[^\s(]+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    [GeneratedRegex(@"\{closure[^}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex ClosureRegex();

    [GeneratedRegex(@"^[0-9A-Z]{5}$", RegexOptions.CultureInvariant)]
    private static partial Regex SqlStateRegex();
}
