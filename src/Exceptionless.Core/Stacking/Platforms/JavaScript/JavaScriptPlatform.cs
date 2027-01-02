using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.JavaScript;

/// <summary>
/// JavaScript and TypeScript in browsers (Chrome, Edge, Firefox, Safari), Node.js, Deno, Bun, Electron and React Native
/// (Hermes and JavaScriptCore). Parses <c>error.stack</c>, and stacks by function plus a script path with origins,
/// query strings, content hashes and build directories removed, so a stack survives deploys.
/// </summary>
public sealed partial class JavaScriptPlatform : StackingPlatform
{
    private static readonly SearchValues<char> _hashCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    // Node.js core modules, which Node.js before 16 printed as bare file names ("events.js", "_http_server.js").
    private static readonly FrozenSet<string> _coreModules = FrozenSet.ToFrozenSet(
    [
        "assert", "async_hooks", "bootstrap_node", "buffer", "child_process", "cluster", "console", "constants", "crypto",
        "dgram", "diagnostics_channel", "dns", "domain", "events", "fs", "http", "http2", "https", "inspector", "loader",
        "module", "net", "os", "path", "perf_hooks", "process", "punycode", "querystring", "readline", "repl", "stream",
        "string_decoder", "timers", "tls", "trace_events", "tty", "url", "util", "v8", "vm", "worker_threads", "zlib"
    ], StringComparer.Ordinal);

    // Languages apps are commonly translated into, whose codes name the directories of localized builds (Angular's
    // dist/fr/, dist/en-US/). Not every ISO 639-1 code: "to", "my" and "id" are more often directories of the app's own.
    private static readonly FrozenSet<string> _languages = FrozenSet.ToFrozenSet(
    [
        "ar", "bg", "bn", "ca", "cs", "da", "de", "el", "en", "es", "et", "fa", "fi", "fr", "he", "hi", "hr", "hu", "it",
        "ja", "ko", "lt", "lv", "nb", "nl", "nn", "no", "pl", "pt", "ro", "ru", "sk", "sl", "sr", "sv", "th", "tr", "uk",
        "ur", "vi", "zh"
    ], StringComparer.Ordinal);

    public const string PlatformName = "javascript";

    /// <summary>The path of a frame in a web page itself: an inline script or an event handler attribute.</summary>
    public const string PagePath = "(page)";

    /// <summary>
    /// The frame data key holding the project's directory, read from where the trace's node_modules is, so the app's
    /// own files read the same on every machine (C:\Users\dev\shop\server.js and /usr/src/app/server.js).
    /// </summary>
    public const string ProjectRootDataKey = "@project_root";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["js", "typescript", "ts", "node", "nodejs", "node.js", "browser", "deno", "bun", "electron", "react-native", "reactnative", "hermes"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-js", "exceptionless-node", "exceptionless-react-native", "exceptionless-browser"];

    public override int CountFrameLines(IReadOnlyList<string> lines, int version)
    {
        int count = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            // A V8 frame with a function is unmistakable; other forms ("fn@location", "at location") are counted only
            // when the location is a script's, not a Go module's "dig@v1.14.1/param.go:480" or a Rust "at src/main.rs:4:5".
            var text = line.AsSpan().Trim();
            if (TrySplitFrame(text, out var function, out var location) && IsFrameLocation(location)
                && (!function.IsEmpty && (text.StartsWith("at ", StringComparison.Ordinal) || text.StartsWith("at\t", StringComparison.Ordinal)) || LooksLikeScriptLocation(location)))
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

        // A trace never mixes formats. In a V8 trace, the "Type: message" line comes first and can look like a Firefox
        // frame ("Error: connect failed redis://app@cache:6379").
        bool isV8 = false;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            var trimmed = line.AsSpan().TrimStart();
            if (trimmed.StartsWith("at ", StringComparison.Ordinal) || trimmed.StartsWith("at\t", StringComparison.Ordinal))
            {
                isV8 = true;
                break;
            }
        }

        var frames = result.Frames;
        bool isFirstLine = true;
        bool isZoneRejection = false;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (frames.Count >= MaximumFrames)
                break;

            if (TryMatchFrame(line, allowAtSignFrames: !isV8, out var frame))
            {
                frames.Add(frame);
                isZoneRejection = false;
                continue;
            }

            // zone.js (Angular) wraps an unhandled rejection in an Error whose message is the rejected error's trace:
            // "Error: Uncaught (in promise): TypeError: x\nTypeError: x\n    at ...". Its frames are the rejected error's.
            if (isFirstLine)
                isZoneRejection = isV8 && line.StartsWith("Error: Uncaught (in promise): ", StringComparison.Ordinal);
            else if (isZoneRejection && frames.Count == 0 && SafeMatch(ErrorHeaderRegex(), line) is { Success: true } header)
            {
                var inner = new ParsedError { Type = header.Groups["type"].Value, Message = header.Groups["message"].Value };
                result.InnerErrors.Add(inner);
                frames = inner.Frames;
                isZoneRejection = false;
            }

            isFirstLine = false;
        }

        SetProjectRoot(frames);
        return result;
    }

    /// <summary>
    /// Records the directory holding the trace's node_modules on the frames in it, which is the project's root
    /// whatever machine, container or release directory it was deployed to.
    /// </summary>
    private static void SetProjectRoot(List<StackFrame> frames)
    {
        string? root = null;
        foreach (var frame in frames)
        {
            string? file = frame.FileName;
            if (file is null || file.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                continue;

            int nodeModules = file.IndexOf("node_modules", StringComparison.Ordinal);
            if (nodeModules > 0 && file[nodeModules - 1] is '/' or '\\' && !file.AsSpan(0, nodeModules).Contains(".yarn", StringComparison.Ordinal))
            {
                root = file[..nodeModules];
                break;
            }
        }

        if (root is null)
            return;

        // ES modules print file URLs and CommonJS modules plain paths, often in the same trace.
        root = root[GetFileSchemeLength(root)..];

        // A monorepo package with its own node_modules (apps/api/node_modules) keeps its package directory.
        int end = root.Length - 1;
        int packageStart = end > 0 ? root.LastIndexOfAny(['/', '\\'], end - 1) : -1;
        int parentStart = packageStart > 0 ? root.LastIndexOfAny(['/', '\\'], packageStart - 1) : -1;
        if (parentStart >= 0 && IsMonorepoDirectory(root[(parentStart + 1)..packageStart]))
            root = root[..(parentStart + 1)];

        foreach (var frame in frames)
        {
            if (frame.FileName is not { } file)
                continue;

            int rootEnd = GetFileSchemeLength(file) + root.Length;
            if (file.Length > rootEnd && StartsWithPath(file.AsSpan(rootEnd - root.Length), root) && !file.AsSpan(rootEnd).Contains("node_modules", StringComparison.Ordinal))
                frame.Data![ProjectRootDataKey] = file[..rootEnd];
        }
    }

    /// <summary>The length of "file://" in front of a path, or of "file:///" in front of a Windows one ("file:///C:/app").</summary>
    private static int GetFileSchemeLength(string file)
    {
        if (!file.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return 0;

        return file.Length > 9 && file[7] == '/' && file[9] == ':' ? 8 : 7;
    }

    /// <summary>True when a path starts with a directory, whichever slashes each uses ("C:\\api/app/index.js").</summary>
    private static bool StartsWithPath(ReadOnlySpan<char> path, string directory)
    {
        if (path.Length < directory.Length)
            return false;

        for (int index = 0; index < directory.Length; index++)
        {
            char a = path[index];
            char b = directory[index];
            if (a != b && !(a is '/' or '\\' && b is '/' or '\\'))
                return false;
        }

        return true;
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
        string? projectRoot = method.Data is { Count: > 0 } data && data.TryGetValue(ProjectRootDataKey, out object? value) ? value as string : null;
        bool isSourceMapped = method.Data?.ContainsKey(StackFrame.KnownDataKeys.SourceMap) == true;
        string? path = NormalizePath(description.FileName, projectRoot, isSourceMapped);
        bool isMinified = !isSourceMapped && method is StackFrame frame && IsMinified(frame);

        // esbuild renames a second "loader" in one bundle "loader2": every route's loader is one name, told apart by
        // the message.
        if (function is not null && RenamedExportRegex().IsMatch(function))
        {
            function = function.TrimEnd(['0', '1', '2', '3', '4', '5', '6', '7', '8', '9']);
            return new FrameKey(path is null ? function : String.Concat(path, ":", function), false);
        }

        bool isReliable = function is not null && !IsUnreliableName(function, isMinified);
        string key = isReliable
            ? path is null ? function! : String.Concat(path, ":", function)
            : path ?? function ?? String.Empty;

        return new FrameKey(key, isReliable);
    }

    public override string? NormalizeErrorType(string? type, int version)
    {
        string? normalized = base.NormalizeErrorType(type, version);

        // Firefox throws InternalError where other browsers throw RangeError ("too much recursion").
        return normalized is "InternalError" ? "RangeError" : normalized;
    }

    /// <summary>
    /// One wording for the errors each browser words its own way: Safari's "undefined is not an object (evaluating
    /// 'a.b')", Firefox's "can't access property", old V8's "Cannot read property 'b' of undefined" and Internet
    /// Explorer's "Unable to get property" all read as today's V8 message; "a.b is not a function" keeps only the
    /// function, whose receiver is a minified variable; "Can't find variable: x" reads "x is not defined".
    /// </summary>
    public override string NormalizeMessage(string message, string? type, int version)
    {
        int newLine = message.IndexOf('\n');
        string line = (newLine < 0 ? message : message[..newLine]).TrimEnd('\r');
        if (line.Length is 0 or > MaximumLineLength)
            return message;

        string? normalized = NormalizeMessageLine(line, type);
        if (normalized is null)
            return message;

        return newLine < 0 ? normalized : String.Concat(normalized, message.AsSpan(newLine));
    }

    private static string? NormalizeMessageLine(string line, string? type)
    {
        if (line.Contains(" is not an object (evaluating '", StringComparison.Ordinal))
        {
            var safari = SafeMatch(SafariNotAnObjectRegex(), line);
            if (safari.Success)
            {
                string expression = safari.Groups["expression"].Value;
                int assignment = expression.IndexOf(" = ", StringComparison.Ordinal);
                bool isSet = assignment > 0;
                if (isSet)
                    expression = expression[..assignment];

                return GetMemberName(expression) is { } property
                    ? FormatPropertyAccess(isSet, safari.Groups["value"].Value, property)
                    : null;
            }
        }

        if (line.StartsWith("can't access property ", StringComparison.Ordinal))
        {
            var firefox = SafeMatch(FirefoxPropertyAccessRegex(), line);
            return firefox.Success ? FormatPropertyAccess(false, firefox.Groups["value"].Value, firefox.Groups["property"].Value) : null;
        }

        if (line.StartsWith("Cannot read property '", StringComparison.Ordinal) || line.StartsWith("Cannot set property '", StringComparison.Ordinal))
        {
            var oldV8 = SafeMatch(OldV8PropertyAccessRegex(), line);
            return oldV8.Success ? FormatPropertyAccess(oldV8.Groups["operation"].Value is "set", oldV8.Groups["value"].Value, oldV8.Groups["property"].Value) : null;
        }

        if (line.StartsWith("Unable to ", StringComparison.Ordinal))
        {
            var ie = SafeMatch(InternetExplorerPropertyAccessRegex(), line);
            return ie.Success ? FormatPropertyAccess(ie.Groups["operation"].Value is "set", "undefined", ie.Groups["property"].Value) : null;
        }

        if (line.Contains(" is not a function", StringComparison.Ordinal))
        {
            var notAFunction = SafeMatch(NotAFunctionRegex(), line);
            if (!notAFunction.Success)
                return null;

            string callee = notAFunction.Groups["callee"].Value;
            if (callee.StartsWith('\'') && notAFunction.Groups["evaluated"].Success)
                callee = notAFunction.Groups["evaluated"].Value;

            return GetCalleeName(callee) is { } name ? String.Concat(name, " is not a function") : null;
        }

        if (line.Length > 44 && line.StartsWith("Object doesn't support property or method '", StringComparison.Ordinal) && line.EndsWith('\''))
            return String.Concat(line.AsSpan(43, line.Length - 44), " is not a function");

        if (line.StartsWith("Can't find variable: ", StringComparison.Ordinal))
            return String.Concat(line.AsSpan(21), " is not defined");

        if (type is "ReferenceError" && line.StartsWith('\''))
        {
            var ie = SafeMatch(InternetExplorerUndefinedRegex(), line);
            return ie.Success ? String.Concat(ie.Groups["name"].Value, " is not defined") : null;
        }

        if (line is "too much recursion" or "Maximum call stack size exceeded.")
            return "Maximum call stack size exceeded";

        // Firefox names the minified variable that was undefined: "c is undefined", "l is undefined".
        if (line.Length <= 15 && type is "TypeError")
        {
            var variable = SafeMatch(MangledVariableRegex(), line);
            return variable.Success ? String.Concat("<var> is ", variable.Groups["value"].Value) : null;
        }

        // zone.js names the rejected value's type, which a minifier renamed: "Uncaught (in promise): Se: {...}".
        if (line.StartsWith("Uncaught (in promise): ", StringComparison.Ordinal))
        {
            var zone = SafeMatch(ZoneMangledTypeRegex(), line);
            return zone.Success ? String.Concat("Uncaught (in promise): ", line.AsSpan(zone.Length)) : null;
        }

        return null;
    }

    private static string FormatPropertyAccess(bool isSet, string value, string property)
        => isSet
            ? String.Concat("Cannot set properties of ", value, " (setting '", property, "')")
            : String.Concat("Cannot read properties of ", value, " (reading '", property, "')");

    /// <summary>The last member of "a.b.c", or null when it isn't a plain property access.</summary>
    private static string? GetMemberName(string expression)
    {
        int dot = expression.LastIndexOf('.');
        if (dot < 0 || dot == expression.Length - 1)
            return null;

        var member = expression.AsSpan(dot + 1);
        foreach (char c in member)
        {
            if (!Char.IsLetterOrDigit(c) && c is not ('_' or '$'))
                return null;
        }

        return member.ToString();
    }

    /// <summary>
    /// The function in "e.map", "(0 , _api.fetchUser)" or "this.props.onChange"; "&lt;var&gt;" for a minified
    /// variable ("t is not a function").
    /// </summary>
    private static string? GetCalleeName(string callee)
    {
        callee = callee.Trim();
        if (callee.Length > 2 && callee[0] == '(' && callee[^1] == ')')
        {
            callee = callee[1..^1];
            int comma = callee.LastIndexOf(',');
            if (comma >= 0)
                callee = callee[(comma + 1)..].Trim();
        }

        string? name = callee.Contains('.') ? GetMemberName(callee) : callee;
        if (name is null || name.Length == 0)
            return null;

        foreach (char c in name)
        {
            if (!Char.IsLetterOrDigit(c) && c is not ('_' or '$'))
                return null;
        }

        return name.Length <= 2 && name is not ("$" or "_") ? "<var>" : name;
    }

    /// <summary>
    /// A frame in the runtime itself: Node.js core modules ("node:fs", "internal/", "events.js" in Node.js before 16),
    /// Deno's built-in modules, Electron's bootstrap, Yarn Plug'n'Play's loader, and built-in functions that have no
    /// script (<c>Array.map</c>, <c>JSON.parse</c>).
    /// </summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
    {
        string? file = description.FileName;
        return String.IsNullOrEmpty(file) || file is "native" or "[native code]" || IsRuntimePath(file);
    }

    private static bool IsRuntimePath(string file)
    {
        return file.StartsWith("node:", StringComparison.Ordinal) || file.StartsWith("internal/", StringComparison.Ordinal)
            || file.StartsWith("ext:", StringComparison.Ordinal) || file.StartsWith("deno:", StringComparison.Ordinal)
            || file.StartsWith("$deno$/", StringComparison.Ordinal) || file.StartsWith("electron/js2c/", StringComparison.Ordinal)
            || file.EndsWith(".pnp.cjs", StringComparison.Ordinal) || file.EndsWith(".pnp.loader.mjs", StringComparison.Ordinal)
            || GetCoreModule(file) is not null;
    }

    /// <summary>The core module a bare file name from Node.js before 16 names ("events.js", "_http_server.js").</summary>
    private static string? GetCoreModule(string file)
    {
        if (!file.EndsWith(".js", StringComparison.Ordinal) || file.Contains('/') || file.Contains('\\'))
            return null;

        string module = file[..^3];
        return _coreModules.Contains(module) || module.StartsWith("_http_", StringComparison.Ordinal)
            || module.StartsWith("_stream_", StringComparison.Ordinal) || module.StartsWith("_tls_", StringComparison.Ordinal)
            ? module
            : null;
    }

    /// <summary>
    /// A component in React's component stack: "at Button (https://app/Button.tsx:10:5)" (React 18+), "in Button (at
    /// Button.js:10)", or Firefox and Safari's "CartSummary@https://app/assets/index.js:1:2". Host elements like "div"
    /// are lowercase and skipped.
    /// </summary>
    public override string? GetComponentName(string line)
    {
        var match = SafeMatch(ComponentRegex(), line, MaximumLineLength);
        return match.Success ? match.Groups["component"].Value : null;
    }

    public override StackFrame? GetComponentFrame(string line)
    {
        var text = line.AsSpan().Trim();
        if (text.StartsWith("in ", StringComparison.Ordinal))
        {
            // React 16: "in Button (at Button.js:10)"
            int paren = text.IndexOf(" (at ", StringComparison.Ordinal);
            return paren > 0 && text[^1] == ')' ? CreateFrame(text[3..paren].ToString(), text[(paren + 5)..^1].ToString()) : null;
        }

        return TrySplitFrame(text, out var function, out var location) && !location.IsEmpty
            ? CreateFrame(function.IsEmpty ? null : function.ToString(), location.ToString())
            : null;
    }

    /// <summary>
    /// The part of a script location that stays the same across deploys and machines: no origin, query string, content
    /// hash, numeric chunk id, version or locale directory, deploy directory (<c>/usr/src/app</c>, <c>app.asar</c>,
    /// <c>releases/20240311094512</c>), and at most the last three path segments (or the package path under
    /// node_modules). A web page's own URL is <see cref="PagePath"/>.
    /// </summary>
    public static string? NormalizePath(string? fileName, string? projectRoot = null, bool isSourceMapped = false)
    {
        if (String.IsNullOrWhiteSpace(fileName))
            return null;

        string path = fileName.Trim();

        // Below the project's root, a path is already the same on every machine.
        bool isInProject = projectRoot is not null && path.Length > projectRoot.Length && StartsWithPath(path, projectRoot);
        if (isInProject)
            path = path[projectRoot!.Length..];

        if (path.StartsWith("address at ", StringComparison.Ordinal))
            path = path[11..];

        // Workers and scripts created at runtime get a new random URL each time.
        if (path.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            return "blob";
        if (path.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return "data";

        int queryIndex = path.IndexOfAny(['?', '#']);
        if (queryIndex >= 0)
            path = path[..queryIndex];

        path = path.Replace('\\', '/');

        // Core modules read the same in every Node.js version: "fs.js" (before 16) and "node:fs".
        if (GetCoreModule(path) is { } coreModule)
            return String.Concat("node:", coreModule);
        if (path.StartsWith("internal/", StringComparison.Ordinal))
            return String.Concat("node:", path.EndsWith(".js", StringComparison.Ordinal) ? path.AsSpan(0, path.Length - 3) : path);
        if (path.StartsWith("node:", StringComparison.Ordinal))
            return path;

        bool isWebUrl = false;
        int schemeIndex = path.IndexOf("://", StringComparison.Ordinal);
        if (schemeIndex > 0 && schemeIndex < 32)
        {
            isWebUrl = path.StartsWith("http", StringComparison.OrdinalIgnoreCase);
            int pathStart = path.IndexOf('/', schemeIndex + 3);
            path = pathStart < 0 ? String.Empty : path[pathStart..];
        }
        else if (path.Length > 2 && path[1] == ':' && Char.IsLetter(path[0]))
        {
            path = path[2..];
        }

        int nodeModules = path.LastIndexOf("node_modules/", StringComparison.Ordinal);
        if (nodeModules > 0 && path[nodeModules - 1] != '/')
            nodeModules = -1;

        string[] segments = nodeModules >= 0
            ? path[nodeModules..].Split('/', StringSplitOptions.RemoveEmptyEntries)
            : path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (nodeModules < 0)
        {
            // An inline script or event handler attribute runs at the page's own URL, whose path (product slugs, ids)
            // says nothing about the code.
            if (IsPage(segments, isWebUrl))
                return PagePath;

            // Start below the directory an app is deployed to, so /app, /usr/src/app and ~/shop agree.
            if (!isWebUrl && !isInProject)
            {
                int deployRoot = FindDeployRoot(segments);
                if (deployRoot > 0)
                    segments = segments[deployRoot..];
            }
        }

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
                // Only bundlers put hashes in file names. In a source file's name, what looks like one is a word.
                kept.Add(isSourceMapped || SourceFileRegex().IsMatch(segment) ? segment : NormalizeFileSegment(segment));
                continue;
            }

            if (IsHashLike(segment) || VersionSegmentRegex().IsMatch(segment) || IsDriveSegment(segment) || nodeModules < 0 && IsLocaleSegment(segment))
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
    /// The index of the directory a project's source starts at: the last src, lib, dist, build or out directory (with
    /// the monorepo package above it, as in apps/api/src), a monorepo package, or else the first well-known output
    /// directory. -1 when there is none.
    /// </summary>
    private static int FindProjectRoot(string[] segments)
    {
        for (int index = segments.Length - 2; index >= 0; index--)
        {
            if (segments[index] is "src" or "lib" or "dist" or "build" or "out" or "source")
                return index >= 2 && IsMonorepoDirectory(segments[index - 2]) ? index - 2 : index;
        }

        for (int index = 0; index < segments.Length - 2; index++)
        {
            if (IsMonorepoDirectory(segments[index]))
                return index;
        }

        for (int index = 0; index < segments.Length - 1; index++)
        {
            if (segments[index] is "_next" or ".next" or ".nuxt" or "_nuxt" or ".svelte-kit" or "_app" or "assets" or "static" or "public" or "js" or "scripts" or "bundles")
                return index;
        }

        return -1;
    }

    private static bool IsMonorepoDirectory(string segment) => segment is "apps" or "packages" or "libs" or "services";

    /// <summary>
    /// How many leading segments of a server path are where the app was deployed, not part of it: a container's work
    /// directory, a home directory, a serverless function's root, an Electron archive or a release directory.
    /// </summary>
    private static int FindDeployRoot(string[] segments)
    {
        int last = segments.Length - 1;
        for (int index = last - 1; index >= 0; index--)
        {
            if (segments[index] is "app.asar" or "app.asar.unpacked")
                return index + 1;

            // Capistrano and Deployer: /var/www/shop/releases/20240311094512/
            if (segments[index] is "releases" && index + 2 <= last && IsReleaseId(segments[index + 1]))
                return index + 2;
        }

        int start = segments.Length > 0 && IsDriveSegment(segments[0]) ? 1 : 0;
        int prefix = MatchPrefix(segments, start, "usr", "src", "app") ?? MatchPrefix(segments, start, "home", "site", "wwwroot")
            ?? MatchPrefix(segments, start, "var", "app", "current") ?? MatchPrefix(segments, start, "home", "node", "app")
            ?? MatchPrefix(segments, start, "usr", "app") ?? MatchPrefix(segments, start, "var", "task") ?? MatchPrefix(segments, start, "opt", "app")
            ?? MatchPrefix(segments, start, "srv", "app") ?? MatchPrefix(segments, start, "app") ?? MatchPrefix(segments, start, "workspace")
            ?? MatchPrefix(segments, start, "root") ?? MatchPrefix(segments, start, "home", null) ?? MatchPrefix(segments, start, "Users", null)
            ?? MatchPrefix(segments, start, "users", null) ?? 0;

        // Keep at least the file.
        return prefix > last ? 0 : prefix;
    }

    /// <summary>The segment count after a leading prefix; a null part matches any one segment (a user name).</summary>
    private static int? MatchPrefix(string[] segments, int start, params ReadOnlySpan<string?> prefix)
    {
        if (segments.Length - start <= prefix.Length)
            return null;

        for (int index = 0; index < prefix.Length; index++)
        {
            if (prefix[index] is { } part && !String.Equals(segments[start + index], part, StringComparison.Ordinal))
                return null;
        }

        return start + prefix.Length;
    }

    private static bool IsReleaseId(string segment)
    {
        int digits = 0;
        foreach (char c in segment)
        {
            if (Char.IsAsciiDigit(c))
                digits++;
            else if (c is not ('-' or '_' or '.'))
                return false;
        }

        return digits >= 6;
    }

    private static bool IsDriveSegment(string segment) => segment.Length == 2 && segment[1] == ':' && Char.IsAsciiLetter(segment[0]);

    /// <summary>A locale directory of a localized build: "fr", "de", "en-US", "pt_BR", "zh-Hant".</summary>
    private static bool IsLocaleSegment(string segment)
    {
        if (segment.Length is not (2 or 5 or 7) || !_languages.Contains(segment[..2]))
            return false;

        if (segment.Length == 2)
            return true;

        if (segment[2] is not ('-' or '_'))
            return false;

        var region = segment.AsSpan(3);
        return region.Length == 2 ? Char.IsAsciiLetter(region[0]) && Char.IsAsciiLetter(region[1]) : Char.IsAsciiLetterUpper(region[0]) && !region[1..].ContainsAnyExceptInRange('a', 'z');
    }

    /// <summary>
    /// True for a web page rather than a script: a URL with no extension ("/products/blue-widget", "/") or a page's
    /// (".html", ".php"). A page under src/ is a component's template in a dev server (Angular's dashboard.component.html).
    /// </summary>
    private static bool IsPage(string[] segments, bool isWebUrl)
    {
        if (segments.Length == 0)
            return isWebUrl;

        // Script loaders named "js" by path alone: googletagmanager.com/gtag/js, maps.googleapis.com/maps/api/js.
        string last = segments[^1];
        int dot = last.LastIndexOf('.');
        if (dot < 0)
            return isWebUrl && last is not "js";

        var extension = last.AsSpan(dot + 1);
        return extension is "html" or "htm" or "xhtml" or "php" or "asp" or "aspx" or "cshtml" or "jsp" && !segments.AsSpan(0, segments.Length - 1).Contains("src");
    }

    private static string NormalizeFileSegment(string segment)
    {
        // Turbopack flattens a module's path into its chunk name and ends it with a hash: "src_app_cart_page_tsx_7f3a2b._.js".
        int turbopack = segment.IndexOf("._.", StringComparison.Ordinal);
        if (turbopack > 0)
        {
            int hash = segment.LastIndexOf('_', turbopack - 1);
            return hash > 0 && segment.AsSpan(hash + 1, turbopack - hash - 1).ContainsAnyInRange('0', '9')
                ? String.Concat(segment.AsSpan(0, hash), segment.AsSpan(turbopack))
                : segment;
        }

        segment = RemoveTrailingHash(segment);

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
        if (!IsHashOnlyStem(stem))
        {
            foreach (string token in TokenRegex().Split(stem))
            {
                if (token.Length == 0 || IsHashLike(token))
                    continue;

                if (parts.Length > 0)
                    parts.Append('-');
                parts.Append(token);
            }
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
    /// A chunk named by its hash alone (Nuxt's "BE1PCx1-.js", "Dk_3xQ9a.js"): eight base64url characters with an
    /// uppercase letter and a digit, "-" or "_", or the case changes of random text.
    /// </summary>
    private static bool IsHashOnlyStem(string stem)
    {
        if (stem.Length != 8 || stem.AsSpan().ContainsAnyExcept(_hashCharacters) || !stem.AsSpan().ContainsAnyInRange('A', 'Z'))
            return false;

        if (stem.AsSpan().ContainsAnyInRange('0', '9') || stem.AsSpan().ContainsAny('-', '_'))
            return true;

        int transitions = 0;
        for (int index = 1; index < stem.Length; index++)
        {
            if (Char.IsAsciiLetterUpper(stem[index]) != Char.IsAsciiLetterUpper(stem[index - 1]))
                transitions++;
        }

        return transitions >= 4;
    }

    /// <summary>
    /// Vite, Rollup and esbuild name chunks <c>[name]-[hash]</c> with an 8-character hash that can contain <c>-</c> and
    /// <c>_</c> and need not look random (<c>barn-BUEK-hVN.js</c>, <c>chunk-FOHPRMQF.js</c>), so the last 8 characters
    /// after a separator are removed by position. Words (<c>user-settings.js</c>, <c>use-cart-api.js</c>,
    /// <c>Order-PriceTag.js</c>) are kept.
    /// </summary>
    private static string RemoveTrailingHash(string segment)
    {
        int extension = segment.LastIndexOf('.');
        if (extension < 0)
            extension = segment.Length;

        const int hashLength = 8;
        int hashStart = extension - hashLength;
        if (hashStart < 2 || segment[hashStart - 1] is not ('-' or '.'))
            return segment;

        var hash = segment.AsSpan(hashStart, hashLength);
        if (hash.ContainsAnyExcept(_hashCharacters) || !hash.ContainsAnyInRange('A', 'Z') && !hash.ContainsAnyInRange('0', '9') || WordsRegex().IsMatch(hash))
            return segment;

        return String.Concat(segment.AsSpan(0, hashStart - 1), segment.AsSpan(extension));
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

        // esbuild and webpack name a module's top-level function after its path: "src/utils.ts", "Module../src/a.js".
        if (normalized.Contains('/') && JavaScriptExtensionRegex().IsMatch(normalized))
        {
            int start = normalized.IndexOf("./", StringComparison.Ordinal);
            return start >= 0 ? normalized[(start + 2)..] : normalized;
        }

        // Firefox: "async*outer", "promise callback*outer" (but not a WebAssembly "parse(State*, bool)")
        int star = normalized.LastIndexOf('*');
        int paren = normalized.IndexOf('(');
        if (star >= 0 && (paren < 0 || star < paren))
            normalized = normalized[(star + 1)..];

        // Firefox names a function by where it's defined: "outer/inner", "4603/Z/t.ChartEngine.prototype.createDataSet",
        // and an anonymous one "outer/<" or "outer</<". Other browsers name only the function itself.
        if (normalized.Contains('/'))
        {
            normalized = normalized.TrimEnd('<');
            if (normalized.EndsWith('/'))
                return null;

            normalized = normalized[(normalized.LastIndexOf('/') + 1)..];
        }

        normalized = normalized.TrimEnd('<');

        // Hermes: "?anon_0_handlePress" and "?anon_0_"
        var hermes = SafeMatch(HermesAnonymousRegex(), normalized);
        if (hermes.Success)
            normalized = hermes.Groups["name"].Value;

        // regenerator (Babel's async functions): "loadFontAsync$" is the body of loadFontAsync, and "_callee2$" the
        // body of an anonymous function numbered by its place in the file.
        if (normalized.Length > 1 && normalized[^1] == '$')
        {
            normalized = normalized[..^1];
            if (CalleeRegex().IsMatch(normalized))
                return null;
        }

        return normalized is "" or "<anonymous>" or "anonymous" or "?" or "Anonymous function" or "global code" or "Global code" or "module code" or "eval code" or "eval" or "<unknown>"
            ? null
            : normalized;
    }

    private static string? GetFunctionKey(string? name)
    {
        string? function = NormalizeFunctionName(name);
        if (function is null || function.Contains('/'))
            return function;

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

        // Flutter web release builds (dart2js) minify main.dart.js without putting it on long lines.
        if (file.Contains(".min.", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".dart.js", StringComparison.OrdinalIgnoreCase))
            return true;

        // Minified bundles put whole modules on very long lines; few hand-written lines reach this column.
        return frame.Column is > 250;
    }

    /// <summary>
    /// A name that can't tell code apart: one a minifier chose ("e", "Xn", and in a minified script "Bte"), Babel's
    /// "value" for every class method, or webpack's numeric module id.
    /// </summary>
    private static bool IsUnreliableName(string function, bool isMinified)
    {
        if (function.Length <= 2 || isMinified && function.Length <= 3)
            return true;

        return function is "value" || function[0] == '<' || !function.AsSpan().ContainsAnyExceptInRange('0', '9');
    }

    private static bool TryMatchFrame(string line, bool allowAtSignFrames, out StackFrame frame)
    {
        frame = null!;
        var text = line.AsSpan().Trim();
        if (!allowAtSignFrames && !text.StartsWith("at", StringComparison.Ordinal))
            return false;

        if (!TrySplitFrame(text, out var function, out var location))
            return false;

        frame = CreateFrame(function.IsEmpty ? null : function.ToString(), location.ToString())!;
        return frame is not null;
    }

    /// <summary>
    /// Splits a V8 frame ("at fn (location)", "at location"), a Cloudflare Workers frame ("at location in fn") or a
    /// Firefox/Safari frame ("fn@location") without regular expressions, so hostile input costs linear time.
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

            // workerd: "at worker.js:4918:17 in SemVer"
            int inIndex = rest.IndexOf(" in ", StringComparison.Ordinal);
            if (inIndex > 0 && !rest[..inIndex].ContainsAny(' ', '\t') && TryParsePosition(rest[..inIndex], out _, out _, out _))
            {
                location = rest[..inIndex];
                function = rest[(inIndex + 4)..].Trim();
                return true;
            }

            // An anonymous async function: "at async https://app/main.js:1:2".
            location = rest.StartsWith("async ", StringComparison.Ordinal) ? rest[6..].TrimStart() : rest;
            return true;
        }

        int at = FindLocationSeparator(line);
        if (at < 0)
        {
            // Safari before 9 printed an anonymous function as its location alone: "http://app/main.js:47:22".
            location = line;
            return !line.ContainsAny(' ', '\t') && LooksLikeScriptLocation(line) && TryParseLocation(line, out _, out _, out _, out _);
        }

        function = line[..at].TrimEnd();
        location = line[(at + 1)..].Trim();

        // "Type: message" is an error's header line, never a function name.
        if (location.IsEmpty || function.Contains(": ", StringComparison.Ordinal))
            return false;

        // Only Firefox's eval locations have spaces: "https://app/main.js line 26 > eval:1:30".
        if (location.ContainsAny(' ', '\t') && !location.Contains(" > ", StringComparison.Ordinal))
            return false;

        return location is "[native code]" || IsFrameLocation(location);
    }

    /// <summary>The "@" between a Firefox/Safari frame's function and location, skipping any inside brackets or quotes (<c>obj["@who"]@</c>).</summary>
    private static int FindLocationSeparator(ReadOnlySpan<char> line)
    {
        int depth = 0;
        char quote = '\0';
        for (int index = 0; index < line.Length; index++)
        {
            char c = line[index];
            if (quote != '\0')
            {
                if (c == quote)
                    quote = '\0';
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && depth > 0)
            {
                depth--;
            }
            else if (c == '@' && depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    private static bool IsFrameLocation(ReadOnlySpan<char> location)
        => location is "native" or "<anonymous>" or "[native code]" || TryParseLocation(location, out _, out _, out _, out _);

    /// <summary>
    /// True when a location is a script's ("https://app/main.js:1:2", "moz-extension://id/bg.js:3:4", "main.jsbundle:1:2"),
    /// not another language's file:line:column (a Rust backtrace's "at file:///src/main.rs:4:5").
    /// </summary>
    private static bool LooksLikeScriptLocation(ReadOnlySpan<char> location)
    {
        if (location is "native" or "[native code]" || location.StartsWith("<anonymous>", StringComparison.Ordinal)
            || location.StartsWith("http", StringComparison.OrdinalIgnoreCase) || location.StartsWith("webpack", StringComparison.OrdinalIgnoreCase)
            || location.StartsWith("node:", StringComparison.Ordinal) || location.StartsWith("blob:", StringComparison.Ordinal)
            || location.StartsWith("eval at ", StringComparison.Ordinal))
            return true;

        // Browser extensions and app shells: moz-extension://, chrome-extension://, app://, capacitor://
        int scheme = location.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0 && !location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!TryParseLocation(location, out var file, out _, out _, out _))
            return false;

        int query = file.IndexOf('?');
        if (query >= 0)
            file = file[..query];

        return JavaScriptExtensionRegex().IsMatch(file) || file.EndsWith(".jsbundle", StringComparison.OrdinalIgnoreCase)
            || file.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".wasm", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads a location: "file:line:column", "file:line", a WebAssembly function ("index.wasm:wasm-function[12]:0x1a2b"),
    /// or code run by eval (V8's "eval at fn (file:1:2), &lt;anonymous&gt;:3:4", Firefox's "file line 2 &gt; eval:3:4",
    /// Internet Explorer's "eval code:3:4"), which reports the script that called eval.
    /// </summary>
    private static bool TryParseLocation(ReadOnlySpan<char> location, out ReadOnlySpan<char> file, out int line, out int? column, out bool isEval)
    {
        isEval = false;
        if (location.StartsWith("eval at ", StringComparison.Ordinal))
        {
            // Nested evals ("eval at foo (eval at speak (file:21:17))") name the outermost caller last.
            isEval = true;
            int open = location.LastIndexOf('(');
            int close = open < 0 ? -1 : location[(open + 1)..].IndexOf(')');
            if (close > 0)
                location = location.Slice(open + 1, close);
        }
        else if (location.Contains(" > ", StringComparison.Ordinal))
        {
            isEval = true;
            int lineIndex = location.IndexOf(" line ", StringComparison.Ordinal);
            int end = location.IndexOf(" > ", StringComparison.Ordinal);
            column = null;
            if (lineIndex > 0 && end > lineIndex + 6 && Int32.TryParse(location[(lineIndex + 6)..end], System.Globalization.NumberStyles.None, null, out line))
            {
                file = location[..lineIndex];
                return true;
            }

            file = default;
            line = 0;
            return false;
        }

        int wasm = location.IndexOf(":wasm-function[", StringComparison.Ordinal);
        if (wasm > 0)
        {
            var index = location[(wasm + 15)..];
            int close = index.IndexOf(']');
            file = location[..wasm];
            column = null;
            return Int32.TryParse(index[..Math.Max(close, 0)], System.Globalization.NumberStyles.None, null, out line);
        }

        if (!TryParsePosition(location, out file, out line, out column))
            return false;

        if (file is "eval code")
        {
            isEval = true;
            file = default;
        }

        return true;
    }

    /// <summary>Splits "file:line:column" or "file:line" from the end.</summary>
    private static bool TryParsePosition(ReadOnlySpan<char> location, out ReadOnlySpan<char> file, out int line, out int? column)
    {
        file = default;
        line = 0;
        column = null;

        int last = location.LastIndexOf(':');
        if (last < 0 || !Int32.TryParse(location[(last + 1)..], System.Globalization.NumberStyles.None, null, out int lastNumber))
            return false;

        var beforeLast = location[..last];
        int previous = beforeLast.LastIndexOf(':');
        if (previous >= 0 && Int32.TryParse(beforeLast[(previous + 1)..], System.Globalization.NumberStyles.None, null, out int lineNumber))
        {
            file = beforeLast[..previous];
            line = lineNumber;
            column = lastNumber;
            return true;
        }

        if (last == 0)
            return false;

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

            // A WebAssembly function: "index.wasm.readToken(ParseState*, bool)" is readToken in index.wasm.
            int wasm = bare.IndexOf(".wasm.", StringComparison.Ordinal);
            if (wasm > 0)
                bare = bare[(wasm + 6)..];

            // "Foo.bar" has the receiver Foo; "Object.<anonymous>" has the receiver Object.
            int dot = bare.LastIndexOf('.');
            if (wasm < 0 && dot > 0 && dot < bare.Length - 1 && !bare.Contains(' ') && !bare.Contains('/'))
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
        if (loc.StartsWith("address at ", StringComparison.Ordinal))
            loc = loc[11..];

        if (loc is "native" or "<anonymous>" or "[native code]" or "unknown location" || loc.StartsWith("index ", StringComparison.Ordinal))
        {
            frame.FileName = loc is "native" or "[native code]" ? "native" : null;
            return frame;
        }

        if (!TryParseLocation(loc, out var file, out int lineNumber, out int? column, out bool isEval))
            return null;

        // Code run by eval or new Function is the script that called it, which is where to look.
        if (isEval)
            frame.Data![SkipFrameDataKey] = true;

        frame.FileName = file.IsEmpty ? null : file.ToString();
        frame.LineNumber = lineNumber;
        frame.Column = column;
        return frame;
    }

    // A file a developer wrote, which a bundler never serves under this extension.
    [GeneratedRegex(@"\.(?:tsx?|jsx|mts|cts|vue|svelte)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SourceFileRegex();

    // Words in camel or Pascal case: "PriceTag", "Settings".
    [GeneratedRegex(@"^(?:[A-Z]?[a-z]{3,})+$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex WordsRegex();

    [GeneratedRegex(@"^(?<type>[A-Za-z_$][\w$.]*)(?:: (?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ErrorHeaderRegex();

    [GeneratedRegex(@"^(?<value>undefined|null) is not an object \(evaluating '(?<expression>.+)'\)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex SafariNotAnObjectRegex();

    [GeneratedRegex(@"^can't access property ""?(?<property>[^"",]+)""?, .+ is (?<value>undefined|null)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FirefoxPropertyAccessRegex();

    [GeneratedRegex(@"^Cannot (?<operation>read|set) property '(?<property>[^']*)' of (?<value>undefined|null)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex OldV8PropertyAccessRegex();

    [GeneratedRegex(@"^Unable to (?<operation>get|set) property '(?<property>[^']*)' of undefined or null reference$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex InternetExplorerPropertyAccessRegex();

    // V8 and Firefox "e.map is not a function", Safari's "e.map is not a function. (In 'e.map(f)', 'e.map' is undefined)"
    // and older Safari's "'undefined' is not a function (evaluating 'e.map(f)')".
    [GeneratedRegex(@"^(?<callee>(?:\(intermediate value\))?[^ ]+(?: , [^ ]+)?) is not a function(?:\. \(In '.*', '.*' is .*\)| \(evaluating '(?<evaluated>[^(']+)\(.*'\))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex NotAFunctionRegex();

    [GeneratedRegex(@"^'(?<name>[\w$.]+)' is (?:undefined|not defined)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex InternetExplorerUndefinedRegex();

    [GeneratedRegex(@"^[A-Za-z][\w$]? is (?<value>undefined|null)$", RegexOptions.CultureInvariant)]
    private static partial Regex MangledVariableRegex();

    [GeneratedRegex(@"^Uncaught \(in promise\): [A-Za-z_$][\w$]{0,2}: ", RegexOptions.CultureInvariant)]
    private static partial Regex ZoneMangledTypeRegex();

    [GeneratedRegex(@"^(?:loader|action|meta|links|headers|handle|clientLoader|clientAction|ErrorBoundary|HydrateFallback|shouldRevalidate)\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex RenamedExportRegex();

    [GeneratedRegex(@"^_callee\d*$", RegexOptions.CultureInvariant)]
    private static partial Regex CalleeRegex();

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

    [GeneratedRegex(@"^\s*(?:(?:at|in)\s+(?<component>[A-Z][\w$]*)(?:\s|$)|(?<component>[A-Z][\w$]*)@)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ComponentRegex();
}
