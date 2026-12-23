using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.Rust;

/// <summary>
/// Rust: parses panic output and <c>std::backtrace</c> / <c>RUST_BACKTRACE</c> backtraces (a numbered symbol line,
/// optionally followed by an indented "at file:line:col" line) and stacks by the symbol's path with its build hash,
/// closures and generic arguments removed. A panic without a backtrace stacks by the file it panicked in.
/// </summary>
public sealed partial class RustPlatform : StackingPlatform
{
    public const string PlatformName = "rust";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["rs", "rustlang"];

    /// <summary>Paths are separated by <c>::</c>, so <c>namespace:tokio</c> matches <c>tokio::runtime::task</c>.</summary>
    public override char NamespaceSeparator => ':';

    public override int CountFrameLines(IReadOnlyList<string> lines, int version)
    {
        // Symbol lines and the location lines under them both count, so a backtrace outscores parsers that read only its
        // "at file:line:col" lines (JavaScript).
        int count = 0;
        bool afterSymbol = false;
        for (int i = 0; i < Math.Min(lines.Count, 40); i++)
        {
            string line = lines[i];
            if (IsSymbolLine(line, out _))
            {
                count++;
                afterSymbol = true;
            }
            else if (afterSymbol && SafeIsMatch(LocationRegex(), line))
            {
                count++;
            }
            else
            {
                afterSymbol = false;
                if (SafeIsMatch(PanicRegex(), line))
                    count++;
            }
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".rs", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        StackFrame? panicLocation = null;
        StackFrame? pending = null;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (IsSymbolLine(line, out string? symbol))
            {
                pending = CreateFrame(symbol!);
                result.Frames.Add(pending);
                continue;
            }

            var location = SafeMatch(LocationRegex(), line);
            if (location.Success)
            {
                // Inlined functions share an address and each get their own location line.
                if (pending is not null && pending.FileName is null)
                    SetLocation(pending, location);

                continue;
            }

            pending = null;
            if (panicLocation is null && SafeMatch(PanicRegex(), line) is { Success: true } panic)
            {
                panicLocation = new StackFrame();
                SetLocation(panicLocation, panic);
            }
        }

        // Without a backtrace, where the panic happened is the only location there is.
        if (result.Frames.Count == 0 && panicLocation is not null)
            result.Frames.Add(panicLocation);

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
        => new(String.IsNullOrEmpty(method.Name) ? null : JoinPath(method), (method as StackFrame)?.FileName);

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
        => description.QualifiedName is null
            ? new FrameKey(SourcePaths.LastSegments(description.FileName) ?? String.Empty, false)
            : new FrameKey(description.QualifiedName, true);

    /// <summary>The standard library and the panic machinery, which every panic passes through.</summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
    {
        string? path = description.FileName;
        if (path is not null && (path.Contains("/rustc/", StringComparison.Ordinal) || path.Contains("/rustlib/", StringComparison.Ordinal)))
            return true;

        string? ns = frame.DeclaringNamespace;
        if (ns is null)
            return frame.Name is { } name && IsRuntimeSymbol(name);

        return IsCrate(ns, "std") || IsCrate(ns, "core") || IsCrate(ns, "alloc");
    }

    private static bool IsCrate(string path, string crate)
        => path.StartsWith(crate, StringComparison.Ordinal) && (path.Length == crate.Length || path.AsSpan(crate.Length).StartsWith("::", StringComparison.Ordinal));

    private static string JoinPath(Method method)
        => String.IsNullOrEmpty(method.DeclaringNamespace) ? method.Name! : String.Concat(method.DeclaringNamespace, "::", method.Name);

    private static bool IsSymbolLine(string line, out string? symbol)
    {
        symbol = null;
        var match = SafeMatch(SymbolRegex(), line);
        if (!match.Success)
            return false;

        string value = match.Groups["symbol"].Value;

        // "3: score(NA) at model.R#12" (R) is numbered too; a Rust symbol is a path or a runtime function.
        // anyhow numbers causes the same way ("1: failed to load app::config"), but a symbol has no spaces outside < >.
        if (!value.Contains("::", StringComparison.Ordinal) && !IsRuntimeSymbol(value) || IndexOfTopLevel(value, " ") >= 0)
            return false;

        symbol = value;
        return true;
    }

    private static bool IsRuntimeSymbol(string symbol)
        => symbol.StartsWith("rust_", StringComparison.Ordinal) || symbol.StartsWith("__rust", StringComparison.Ordinal) || symbol is "<unknown>" or "main" or "start_thread" or "clone" or "clone3" or "_start" or "__libc_start_main" or "__libc_start_call_main" or "BaseThreadInitThunk" or "RtlUserThreadStart";

    private static void SetLocation(StackFrame frame, Match match)
    {
        frame.FileName = match.Groups["file"].Value;
        if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber))
            frame.LineNumber = lineNumber;
        if (match.Groups["column"].Success && Int32.TryParse(match.Groups["column"].ValueSpan, out int column))
            frame.Column = column;
    }

    private static StackFrame CreateFrame(string symbol)
    {
        string path = NormalizeSymbol(symbol);
        int separator = LastSeparator(path);
        return separator < 0
            ? new StackFrame { Name = path }
            : new StackFrame { DeclaringNamespace = path[..separator], Name = path[(separator + 2)..] };
    }

    /// <summary>
    /// <c>&lt;tokio::fs::file::File as tokio::io::AsyncWrite&gt;::poll_write::hf4e8f8d18a0ce1bd</c> becomes
    /// <c>tokio::fs::file::File::poll_write</c>; <c>rddlr::update_db::{{closure}}::{{closure}}::h...</c> becomes
    /// <c>rddlr::update_db</c>; <c>core::option::Option&lt;T&gt;::unwrap</c> becomes <c>core::option::Option::unwrap</c>.
    /// </summary>
    public static string NormalizeSymbol(string symbol)
    {
        string value = HashRegex().Replace(symbol.Trim(), String.Empty);
        var sb = new StringBuilder(value.Length);
        int index = 0;
        while (index < value.Length)
        {
            char c = value[index];
            if (c == '<')
            {
                int close = FindClosingAngle(value, index);
                if (close < 0)
                {
                    sb.Append(value, index, value.Length - index);
                    break;
                }

                // A qualified path "<Type as Trait>" names the implementing type; "<impl Trait for Type>" is a module-level
                // impl block, dropped; anything else after a name is a generic argument list, dropped.
                var inner = value.AsSpan(index + 1, close - index - 1);
                if (sb.Length == 0 || sb[^1] == ':')
                {
                    if (!inner.StartsWith("impl ", StringComparison.Ordinal))
                    {
                        int asIndex = IndexOfTopLevel(inner, " as ");
                        var type = (asIndex < 0 ? inner : inner[..asIndex]).Trim();
                        if (type.StartsWith("&mut ", StringComparison.Ordinal))
                            type = type[5..];
                        else if (type.StartsWith('&'))
                            type = type[1..];

                        sb.Append(NormalizeSymbol(type.ToString()));
                    }
                    else if (sb.Length >= 2 && sb[^1] == ':')
                    {
                        sb.Length -= 2;
                    }
                }

                index = close + 1;
                continue;
            }

            sb.Append(c);
            index++;
        }

        // Closures, async blocks and vtable shims belong to the function they're written in. Windows debug symbols name
        // them, and impl blocks, "closure$0" and "impl$3".
        string result = ClosureRegex().Replace(sb.ToString(), String.Empty);
        return result.Replace("::::", "::", StringComparison.Ordinal).Trim(':');
    }

    private static int FindClosingAngle(string value, int open)
    {
        int depth = 0;
        for (int index = open; index < value.Length; index++)
        {
            if (value[index] == '<')
                depth++;
            else if (value[index] == '>' && (index == 0 || value[index - 1] != '-') && --depth == 0)
                return index;
        }

        return -1;
    }

    private static int IndexOfTopLevel(ReadOnlySpan<char> value, string token)
    {
        int depth = 0;
        for (int index = 0; index <= value.Length - token.Length; index++)
        {
            char c = value[index];
            if (c == '<')
                depth++;
            else if (c == '>' && (index == 0 || value[index - 1] != '-'))
                depth--;
            else if (depth == 0 && value[index..].StartsWith(token, StringComparison.Ordinal))
                return index;
        }

        return -1;
    }

    private static int LastSeparator(string path)
    {
        int depth = 0;
        for (int index = path.Length - 1; index > 0; index--)
        {
            char c = path[index];
            if (c == '>')
                depth++;
            else if (c == '<')
                depth--;
            else if (depth == 0 && c == ':' && path[index - 1] == ':')
                return index - 1;
        }

        return -1;
    }

    // "  21:     0x56055c08caca - rddlr::write_to_file::{{closure}}::h6c52804999bcbc84" or "   6: panic::main"
    [GeneratedRegex(@"^\s*\d+:\s+(?:0x[0-9a-fA-F]+ - )?(?<symbol>\S.*?)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex SymbolRegex();

    // "             at /home/app/src/lib.rs:68:48" or "at ./src/main.rs:4:6"
    [GeneratedRegex(@"^\s+at\s+(?<file>\S.*?):(?<line>\d+)(?::(?<column>\d+))?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex LocationRegex();

    // "thread 'main' panicked at src/main.rs:4:6:" (1.73+), "thread 'main' panicked at 'msg', src/main.rs:4:5" (older),
    // with an optional thread id (1.88+) or without the thread part (a panic hook printing PanicHookInfo). An older
    // multi-line message ends on a later line: "right: `Some(..)`', src/util/linked_list.rs:130:9".
    [GeneratedRegex(@"(?:panicked at (?:'.*', )?|', )(?<file>(?:[A-Za-z]:)?[^\s:']+\.rs):(?<line>\d+)(?::(?<column>\d+))?:?\]?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex PanicRegex();

    [GeneratedRegex(@"::h[0-9a-f]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex HashRegex();

    [GeneratedRegex(@"(?:::)?\{\{(?:closure|vtable\.shim|constant|constructor)\}\}|::\{(?:closure|async_block|async_fn_body|shim:[^}]*)#\d+\}|::(?:closure(?:_env)?|async_block(?:_env)?|async_fn(?:_env)?|impl)\$\d+", RegexOptions.CultureInvariant)]
    private static partial Regex ClosureRegex();
}
