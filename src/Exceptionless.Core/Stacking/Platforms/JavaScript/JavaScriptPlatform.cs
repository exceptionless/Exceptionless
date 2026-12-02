using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript;

/// <summary>
/// JavaScript and TypeScript in browsers (Chrome, Edge, Firefox, Safari), Node.js, Deno, Bun, Electron and React Native
/// (Hermes and JavaScriptCore). Parses <c>error.stack</c>, and stacks by function plus a script path with origins,
/// query strings, content hashes and build directories removed, so a stack survives deploys.
/// </summary>
public sealed partial class JavaScriptPlatform : StackingPlatform
{
    public const string PlatformName = "javascript";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["js", "typescript", "ts", "node", "nodejs", "node.js", "browser", "deno", "bun", "electron", "react-native", "reactnative", "hermes"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-js", "exceptionless-node", "exceptionless-react-native", "exceptionless-browser"];

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/node_modules/", "\\node_modules\\", "[native code]", "<anonymous>"],
            FilePrefixes = ["native", "node:", "internal/", "chrome-extension:", "moz-extension:", "safari-extension:", "safari-web-extension:", "webkit-masked-url:", "chrome:", "resource:", "about:", "blob:"]
        }
    ];

    public override int CountFrameLines(string rawStackTrace)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 20)
                break;

            try
            {
                if (DetectV8FrameRegex().IsMatch(line) || DetectGeckoFrameRegex().IsMatch(line))
                    count++;
            }
            catch (RegexMatchTimeoutException)
            {
                // Not a frame.
            }
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames)
    {
        int score = 0;
        foreach (var frame in frames)
        {
            string? file = frame.FileName;
            if (file is null)
                continue;

            if (file.StartsWith("http", StringComparison.OrdinalIgnoreCase) || file.StartsWith("webpack", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith("node:", StringComparison.Ordinal) || frame.Column is not null && String.IsNullOrEmpty(frame.DeclaringNamespace)
                || JavaScriptExtensionRegex().IsMatch(file))
                score++;
        }

        return score;
    }

    public override ParsedStackTrace Parse(string rawStackTrace)
    {
        var result = new ParsedStackTrace();
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (TryMatchFrame(line, out var frame))
                result.Frames.Add(frame);
        }

        return result;
    }

    public override FrameDescription Describe(Method method)
    {
        bool isSourceMapped = method.Data?.ContainsKey(StackFrame.KnownDataKeys.SourceMap) == true;
        string? function = NormalizeFunctionName(method.Name);

        // A source map replaces the name but not the receiver, which is still the minified one.
        string? receiver = isSourceMapped || function is null ? null : NormalizeReceiver(method.DeclaringType);
        string? qualifiedName = receiver is not null ? String.Concat(receiver, ".", function) : function;
        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description)
    {
        string? qualifiedName = description.QualifiedName;
        string? path = NormalizePath(description.FileName);
        bool isSourceMapped = method.Data?.ContainsKey(StackFrame.KnownDataKeys.SourceMap) == true;
        bool isMinified = !isSourceMapped && method is StackFrame frame && IsMinified(frame);
        bool isReliable = qualifiedName is not null && !isMinified && !IsMangledName(qualifiedName);

        string key = isReliable
            ? path is null ? qualifiedName! : String.Concat(path, ":", qualifiedName)
            : path ?? qualifiedName ?? description.FileName ?? String.Empty;

        return new FrameKey(key, isReliable);
    }

    public override FrameKind GetDefaultFrameKind(Method method, in FrameDescription description)
        => String.IsNullOrEmpty(description.FileName) ? FrameKind.Library : FrameKind.App;

    /// <summary>
    /// The part of a script location that stays the same across deploys: no origin, query string, content hash, numeric
    /// chunk id or version directory, and at most the last three path segments (or the package path under node_modules).
    /// </summary>
    public static string? NormalizePath(string? fileName)
    {
        if (String.IsNullOrWhiteSpace(fileName))
            return null;

        string path = fileName.Trim();
        if (path.StartsWith("address at ", StringComparison.Ordinal))
            path = path[11..];

        int queryIndex = path.IndexOfAny(['?', '#']);
        if (queryIndex >= 0)
            path = path[..queryIndex];

        path = path.Replace('\\', '/');

        int schemeIndex = path.IndexOf("://", StringComparison.Ordinal);
        if (schemeIndex > 0 && schemeIndex < 32)
        {
            int pathStart = path.IndexOf('/', schemeIndex + 3);
            path = pathStart < 0 ? String.Empty : path[pathStart..];
        }
        else if (path.Length > 2 && path[1] == ':' && Char.IsLetter(path[0]))
        {
            path = path[2..];
        }

        int nodeModules = path.LastIndexOf("node_modules/", StringComparison.Ordinal);
        string[] segments = nodeModules >= 0
            ? path[nodeModules..].Split('/', StringSplitOptions.RemoveEmptyEntries)
            : path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        // Start at the project's own root, so /app/src, /srv/releases/42/src and C:\Users\dev\shop\src agree.
        int root = nodeModules >= 0 ? 0 : FindProjectRoot(segments);
        if (root > 0)
            segments = segments[root..];

        var kept = new List<string>(segments.Length);
        for (int index = 0; index < segments.Length; index++)
        {
            string segment = segments[index];
            bool isFile = index == segments.Length - 1;
            if (segment is "." or "..")
                continue;

            if (isFile)
            {
                kept.Add(NormalizeFileSegment(segment));
                continue;
            }

            if (IsHashLike(segment) || VersionSegmentRegex().IsMatch(segment))
                continue;

            kept.Add(segment);
        }

        if (kept.Count == 0)
            return null;

        if (nodeModules < 0 && root < 0 && kept.Count > 3)
            kept.RemoveRange(0, kept.Count - 3);

        return String.Join('/', kept);
    }

    /// <summary>
    /// The index of the directory a project's source starts at: the last src, lib, dist, build or out directory, or else
    /// the first well-known output directory. -1 when there is none.
    /// </summary>
    private static int FindProjectRoot(string[] segments)
    {
        for (int index = segments.Length - 2; index >= 0; index--)
        {
            if (segments[index] is "src" or "lib" or "dist" or "build" or "out" or "source")
                return index;
        }

        for (int index = 0; index < segments.Length - 1; index++)
        {
            if (segments[index] is "_next" or ".next" or ".nuxt" or "_nuxt" or ".svelte-kit" or "_app" or "assets" or "static" or "public" or "js" or "scripts" or "bundles")
                return index;
        }

        return -1;
    }

    private static string NormalizeFileSegment(string segment)
    {
        int extensionIndex = segment.IndexOf('.', 1);
        string extension = String.Empty;
        string stem = segment;

        // Keep the full compound extension (".min.js", ".bundle.js") but treat hash-like parts as removable.
        if (extensionIndex > 0)
        {
            stem = segment[..extensionIndex];
            extension = segment[extensionIndex..];
        }

        var parts = new StringBuilder();
        foreach (string token in TokenRegex().Split(stem))
        {
            if (token.Length == 0 || IsHashLike(token))
                continue;

            if (parts.Length > 0)
                parts.Append('-');
            parts.Append(token);
        }

        var extensionParts = new StringBuilder();
        foreach (string token in extension.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (IsHashLike(token))
                continue;
            extensionParts.Append('.').Append(token);
        }

        string normalizedStem = parts.Length == 0 || NumericRegex().IsMatch(parts.ToString()) ? "chunk" : parts.ToString();
        return normalizedStem + extensionParts;
    }

    /// <summary>
    /// Content hashes from webpack, Vite, Rollup, esbuild, Parcel and Next.js: hex with letters and digits, or 8+
    /// characters that switch between lowercase, uppercase and digits at least three times (base64-style hashes).
    /// </summary>
    internal static bool IsHashLike(string token)
    {
        if (token.Length < 6)
            return false;

        bool hasDigit = false;
        bool hasLetter = false;
        bool hasLower = false;
        bool isHex = true;
        int transitions = 0;
        int previousClass = -1;
        foreach (char c in token)
        {
            int charClass;
            if (Char.IsAsciiDigit(c))
            {
                hasDigit = true;
                charClass = 0;
            }
            else if (Char.IsAsciiLetterLower(c))
            {
                hasLetter = true;
                hasLower = true;
                isHex &= c <= 'f';
                charClass = 1;
            }
            else if (Char.IsAsciiLetterUpper(c))
            {
                hasLetter = true;
                isHex &= c <= 'F';
                charClass = 2;
            }
            else if (c is '_')
            {
                isHex = false;
                charClass = 3;
            }
            else
            {
                return false;
            }

            if (previousClass >= 0 && charClass != previousClass)
                transitions++;
            previousClass = charClass;
        }

        if (isHex && hasDigit && hasLetter)
            return true;

        if (token.Length < 8)
            return false;

        // base32 hashes (esbuild): uppercase and digits.
        if (!hasLower && hasDigit && hasLetter)
            return true;

        // base64 hashes switch character classes far more often than words do: "BdSh3kQ9" vs "PriceTag".
        return transitions * 2 >= token.Length - 1;
    }

    private static string? NormalizeFunctionName(string? name)
    {
        if (String.IsNullOrWhiteSpace(name))
            return null;

        string normalized = name.Trim();
        if (normalized.StartsWith("async ", StringComparison.Ordinal))
            normalized = normalized[6..];
        if (normalized.StartsWith("new ", StringComparison.Ordinal))
            normalized = normalized[4..];

        int alias = normalized.IndexOf(" [as ", StringComparison.Ordinal);
        if (alias > 0)
            normalized = normalized[..alias];

        // Firefox: "outer/inner<", "outer/<", "async*outer", "promise callback*outer"
        int star = normalized.LastIndexOf('*');
        if (star >= 0)
            normalized = normalized[(star + 1)..];

        int slash = normalized.IndexOf('/');
        if (slash > 0)
            normalized = normalized[..slash];

        normalized = normalized.TrimEnd('<');

        // Hermes: "?anon_0_handlePress" and "?anon_0_"
        var hermes = SafeMatch(HermesAnonymousRegex(), normalized);
        if (hermes.Success)
            normalized = hermes.Groups["name"].Value;

        return normalized is "" or "<anonymous>" or "anonymous" or "?" or "Anonymous function" or "global code" or "module code" or "eval code" or "eval" or "<unknown>"
            ? null
            : normalized;
    }

    private static string? NormalizeReceiver(string? receiver)
    {
        if (String.IsNullOrWhiteSpace(receiver))
            return null;

        return receiver is "Object" or "Module" or "Function" or "global" or "globalThis" or "Window" or "window" or "self" or "Proxy" or "process" or "<anonymous>"
            ? null
            : receiver.Trim();
    }

    private static bool IsMinified(StackFrame frame)
    {
        string? file = frame.FileName;
        if (file is null)
            return false;

        if (file.Contains(".min.", StringComparison.OrdinalIgnoreCase))
            return true;

        // Minified bundles put everything on a few very long lines.
        return frame.LineNumber is <= 3 && frame.Column is > 250;
    }

    private static bool IsMangledName(string function)
    {
        // "e", "t", "Xn", "_e": names a minifier chose.
        int dot = function.LastIndexOf('.');
        var name = dot >= 0 ? function.AsSpan(dot + 1) : function.AsSpan();
        return name.Length <= 2;
    }

    private static bool TryMatchFrame(string line, out StackFrame frame)
    {
        frame = null!;
        var span = line.AsSpan().TrimStart();
        if (span.Length < 3)
            return false;

        if (span.StartsWith("at ", StringComparison.Ordinal))
        {
            var match = SafeMatch(V8FrameRegex(), line);
            if (!match.Success)
                return false;

            string? function = match.Groups["function"].Success ? match.Groups["function"].Value : null;
            string location = match.Groups["location"].Value;
            frame = CreateFrame(function, location)!;
            return frame is not null;
        }

        if (!span.Contains('@') && !span.EndsWith("[native code]", StringComparison.Ordinal))
            return false;

        var gecko = SafeMatch(GeckoFrameRegex(), line);
        if (!gecko.Success)
            return false;

        frame = CreateFrame(gecko.Groups["function"].Value, gecko.Groups["location"].Value)!;
        return frame is not null;
    }

    private static StackFrame? CreateFrame(string? function, string location)
    {
        var frame = new StackFrame();
        if (!String.IsNullOrWhiteSpace(function))
        {
            string name = function.Trim();
            int alias = name.IndexOf(" [as ", StringComparison.Ordinal);
            string withoutAlias = alias > 0 ? name[..alias] : name;
            string bare = withoutAlias.StartsWith("async ", StringComparison.Ordinal) ? withoutAlias[6..] : withoutAlias;
            bare = bare.StartsWith("new ", StringComparison.Ordinal) ? bare[4..] : bare;

            // "Foo.bar" has the receiver Foo; "Object.<anonymous>" has the receiver Object.
            int dot = bare.LastIndexOf('.');
            if (dot > 0 && dot < bare.Length - 1 && !bare.Contains(' ') && !bare.Contains('/'))
            {
                frame.DeclaringType = bare[..dot];
                frame.Name = bare[(dot + 1)..];
            }
            else
            {
                frame.Name = bare;
            }
        }

        string loc = location.Trim();

        // "eval at render (https://app/main.js:1:2), <anonymous>:1:1": report the script that called eval.
        var evalOrigin = SafeMatch(EvalOriginRegex(), loc);
        if (evalOrigin.Success)
            loc = evalOrigin.Groups["location"].Value;

        if (loc.StartsWith("address at ", StringComparison.Ordinal))
            loc = loc[11..];

        if (loc is "native" or "<anonymous>" or "[native code]" or "unknown location" || loc.StartsWith("index ", StringComparison.Ordinal))
        {
            frame.FileName = loc is "native" or "[native code]" ? "native" : null;
            return frame;
        }

        var position = SafeMatch(PositionRegex(), loc);
        if (!position.Success)
            return null;

        frame.FileName = position.Groups["file"].Value;
        if (Int32.TryParse(position.Groups["line"].ValueSpan, out int lineNumber))
            frame.LineNumber = lineNumber;
        if (position.Groups["column"].Success && Int32.TryParse(position.Groups["column"].ValueSpan, out int column))
            frame.Column = column;

        return frame;
    }

    // Detection: a V8 frame ending in a position or a native location, or a Firefox/Safari frame ending in a position.
    [GeneratedRegex(@"^\s*at\s.*(?::\d+(?::\d+)?\)?|\((?:native|<anonymous>)\))\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex DetectV8FrameRegex();

    [GeneratedRegex(@"^\s*[^@\s]*@\S+:\d+(?::\d+)?\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex DetectGeckoFrameRegex();

    // V8 (Chrome, Edge, Node.js, Deno, Bun) and Hermes: "    at fn (location)", "    at location", "    at async fn (location)"
    [GeneratedRegex(@"^\s*at\s+(?:(?<function>.+?)\s+\((?<location>.*)\)|(?<location>\S.*?))\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex V8FrameRegex();

    // Firefox and Safari: "fn@location", "@location", "fn/<@location", "global code@location", "fn@[native code]"
    [GeneratedRegex(@"^\s*(?<function>[^@\s][^@]*?|)@(?<location>(?:\S+?:\d+(?::\d+)?)|\[native code\])\s*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex GeckoFrameRegex();

    [GeneratedRegex(@"^(?<file>.+?):(?<line>\d+)(?::(?<column>\d+))?$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PositionRegex();

    [GeneratedRegex(@"^eval at [^(]*\((?<location>[^()]*)\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex EvalOriginRegex();

    [GeneratedRegex(@"^\?anon_\d+_(?<name>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex HermesAnonymousRegex();

    [GeneratedRegex(@"\.(?:[cm]?jsx?|tsx?|vue|svelte|astro|bundle)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex JavaScriptExtensionRegex();

    [GeneratedRegex(@"^v?\d+(?:\.\d+){1,3}(?:-[\w.]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionSegmentRegex();

    [GeneratedRegex(@"[.\-]", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"^[\d\-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericRegex();
}
