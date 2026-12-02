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

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 20)
                break;

            if (TrySplitFrame(line.AsSpan().Trim(), out _, out var location) && IsFrameLocation(location))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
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

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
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

    public override FrameDescription Describe(Method method, int version)
    {
        bool isSourceMapped = method.Data?.ContainsKey(StackFrame.KnownDataKeys.SourceMap) == true;
        string? function = NormalizeFunctionName(method.Name);

        // A source map replaces the name but not the receiver, which is still the minified one.
        string? receiver = isSourceMapped || function is null ? null : NormalizeReceiver(method.DeclaringType);
        string? qualifiedName = receiver is not null ? String.Concat(receiver, ".", function) : function;
        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        // The key leaves out the receiver: only V8 prints it ("at CheckoutForm.submitOrder" vs Firefox and Safari's
        // "submitOrder@"), and older clients sent it as part of the name ("Object.submitOrder").
        string? function = GetFunctionKey(method.Name);
        string? path = NormalizePath(description.FileName);
        bool isSourceMapped = method.Data?.ContainsKey(StackFrame.KnownDataKeys.SourceMap) == true;
        bool isMinified = !isSourceMapped && method is StackFrame frame && IsMinified(frame);
        bool isReliable = function is not null && !isMinified && !IsMangledName(function);

        string key = isReliable
            ? path is null ? function! : String.Concat(path, ":", function)
            : path ?? function ?? description.FileName ?? String.Empty;

        return new FrameKey(key, isReliable);
    }

    public override FrameKind GetDefaultFrameKind(Method method, in FrameDescription description, int version)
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

    private static string? GetFunctionKey(string? name)
    {
        string? function = NormalizeFunctionName(name);
        if (function is null)
            return null;

        int dot = function.LastIndexOf('.');
        return dot >= 0 && dot < function.Length - 1 ? function[(dot + 1)..] : function;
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
        if (!TrySplitFrame(line.AsSpan().Trim(), out var function, out var location))
            return false;

        frame = CreateFrame(function.IsEmpty ? null : function.ToString(), location.ToString())!;
        return frame is not null;
    }

    /// <summary>
    /// Splits a V8 frame ("at fn (location)", "at location") or a Firefox/Safari frame ("fn@location") without regular
    /// expressions, so hostile input costs linear time.
    /// </summary>
    private static bool TrySplitFrame(ReadOnlySpan<char> line, out ReadOnlySpan<char> function, out ReadOnlySpan<char> location)
    {
        function = default;
        location = default;
        if (line.Length < 3)
            return false;

        if (line.StartsWith("at ", StringComparison.Ordinal) || line.StartsWith("at\t", StringComparison.Ordinal))
        {
            var rest = line[3..].Trim();
            if (rest.IsEmpty)
                return false;

            // The function ends at the first " (" when the line ends with ")"; the location is everything inside.
            int paren = rest.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0 && rest[^1] == ')')
            {
                function = rest[..paren].TrimEnd();
                location = rest[(paren + 2)..^1].Trim();
                return !function.IsEmpty;
            }

            location = rest;
            return true;
        }

        int at = line.IndexOf('@');
        if (at < 0)
            return false;

        function = line[..at].TrimEnd();
        location = line[(at + 1)..].Trim();
        if (location.IsEmpty || location.ContainsAny(' ', '\t'))
            return false;

        return location is "[native code]" || TryParsePosition(location, out _, out _, out _);
    }

    private static bool IsFrameLocation(ReadOnlySpan<char> location)
        => location is "native" or "<anonymous>" or "[native code]" || TryParsePosition(location, out _, out _, out _);

    /// <summary>Splits "file:line:column" or "file:line" from the end.</summary>
    private static bool TryParsePosition(ReadOnlySpan<char> location, out ReadOnlySpan<char> file, out int line, out int? column)
    {
        file = default;
        line = 0;
        column = null;

        int last = location.LastIndexOf(':');
        if (last <= 0 || !Int32.TryParse(location[(last + 1)..], System.Globalization.NumberStyles.None, null, out int lastNumber))
            return false;

        var beforeLast = location[..last];
        int previous = beforeLast.LastIndexOf(':');
        if (previous > 0 && Int32.TryParse(beforeLast[(previous + 1)..], System.Globalization.NumberStyles.None, null, out int lineNumber))
        {
            file = beforeLast[..previous];
            line = lineNumber;
            column = lastNumber;
            return true;
        }

        file = beforeLast;
        line = lastNumber;
        return true;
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
        if (loc.StartsWith("eval at ", StringComparison.Ordinal))
        {
            var evalOrigin = SafeMatch(EvalOriginRegex(), loc);
            if (evalOrigin.Success)
                loc = evalOrigin.Groups["location"].Value;
        }

        if (loc.StartsWith("address at ", StringComparison.Ordinal))
            loc = loc[11..];

        if (loc is "native" or "<anonymous>" or "[native code]" or "unknown location" || loc.StartsWith("index ", StringComparison.Ordinal))
        {
            frame.FileName = loc is "native" or "[native code]" ? "native" : null;
            return frame;
        }

        if (!TryParsePosition(loc, out var file, out int lineNumber, out int? column))
            return null;

        frame.FileName = file.ToString();
        frame.LineNumber = lineNumber;
        frame.Column = column;
        return frame;
    }

    // "eval at render (https://app/main.js:1:2), <anonymous>:1:1"
    [GeneratedRegex(@"^eval at [^(]*\((?<location>[^()]*)\)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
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
