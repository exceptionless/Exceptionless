using System.Text;
using System.Text.RegularExpressions;
using Exceptionless.Core.Extensions;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// The shape of a stack trace no parser could read: its first frame lines, without the parts that change between builds,
/// machines and runtime versions, hashed. Errors from the same place in a language the server doesn't parse share a shape.
/// </summary>
public static partial class TraceShape
{
    /// <summary>
    /// How many lines the shape uses. The first few lines after the runtime's own are where the error happened; deeper
    /// lines are the callers, which differ for the same bug reached from another place.
    /// </summary>
    private const int MaximumLines = 5;

    /// <summary>How many lines are read looking for <see cref="MaximumLines"/> usable ones.</summary>
    private const int MaximumScannedLines = 100;

    /// <summary>The shape's hash, or null when the trace is empty or only repeats the error's type and message.</summary>
    public static string? Compute(string rawStackTrace, string? type, string? message, int version)
    {
        if (String.IsNullOrWhiteSpace(rawStackTrace))
            return null;

        if (rawStackTrace.Length > StackingPlatform.MaximumRawLength)
            rawStackTrace = rawStackTrace[..StackingPlatform.MaximumRawLength];
        if (message is { Length: > StackingPlatform.MaximumRawLength })
            message = message[..StackingPlatform.MaximumRawLength];

        var lines = rawStackTrace.Split('\n', MaximumScannedLines + 1, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        int count = Math.Min(lines.Length, MaximumScannedLines);
        var sb = new StringBuilder();
        string? previous = null;
        int used = 0;
        for (int index = 0; index < count && used < MaximumLines; index++)
        {
            string line = lines[index];
            if (line.Length > StackingPlatform.MaximumLineLength || IsHeader(line, type, message) || IsMessageLine(line, message) || IsSourceEcho(line)
                || IsCaret(line) || index + 1 < count && IsCaret(lines[index + 1]) || IsRuntimeLine(line))
                continue;

            string normalized = Normalize(line, version);

            // Recursion repeats a frame a varying number of times.
            if (String.Equals(normalized, previous, StringComparison.Ordinal))
                continue;

            previous = normalized;
            sb.Append(normalized).Append('\n');
            used++;
        }

        return sb.Length == 0 ? null : sb.ToString().ToSHA1();
    }

    private static string Normalize(string line, int version)
    {
        string value = Safe(RustHashRegex(), line, String.Empty);

        // Argument values printed in a frame (gdb, Elixir, Perl) are data; nested lists go from the inside out.
        for (int pass = 0; pass < 3; pass++)
        {
            string replaced = Safe(ArgumentsRegex(), value, "()");
            if (ReferenceEquals(replaced, value) || String.Equals(replaced, value, StringComparison.Ordinal))
                break;

            value = replaced;
        }

        value = Safe(LuaScopeRegex(), value, "in '");
        value = MessageParameterizer.Parameterize(value, version) ?? String.Empty;

        // A package's version is part of its name in some runtimes' paths and ids (tokio-1.41.0, base-4.18.0.0).
        return Safe(VersionSuffixRegex(), value, String.Empty);
    }

    /// <summary>The "Type: message" line a trace starts with, which the signature already has.</summary>
    private static bool IsHeader(string line, string? type, string? message)
    {
        if (!String.IsNullOrWhiteSpace(message) && line.EndsWith(MessageParameterizer.FirstLine(message), StringComparison.Ordinal))
            return true;

        return !String.IsNullOrEmpty(type) && (String.Equals(line, type, StringComparison.Ordinal) || line.StartsWith(type + ":", StringComparison.Ordinal));
    }

    /// <summary>A later line of a multi-line message that the trace repeats, such as a panic's payload.</summary>
    private static bool IsMessageLine(string line, string? message)
        => message is not null && message.Length > line.Length && message.Contains('\n') && message.Contains(line, StringComparison.Ordinal);

    /// <summary>
    /// A source line a debugger prints with its line number ("42\t    if (buf[0] == '#')"), which changes with every edit.
    /// </summary>
    private static bool IsSourceEcho(string line)
    {
        int index = 0;
        while (index < line.Length && Char.IsAsciiDigit(line[index]))
            index++;

        return index > 0 && index < line.Length && line[index] == '\t';
    }

    /// <summary>A line of carets or tildes pointing into the source line above it (Zig, PowerShell, Rust).</summary>
    private static bool IsCaret(string line)
    {
        foreach (char c in line)
        {
            if (c is not ('^' or '~' or '+' or ' ' or '\t'))
                return false;
        }

        return line.Contains('^') || line.Contains('~');
    }

    /// <summary>A frame in the C runtime, the OS or a language's standard library, which changes with upgrades.</summary>
    private static bool IsRuntimeLine(string line)
    {
        foreach (string marker in RuntimeMarkers)
        {
            if (line.Contains(marker, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static readonly string[] RuntimeMarkers =
    [
        "/rustc/", "/rustlib/", "rust_begin_unwind", "__rust_", " std::", " core::", " alloc::",
        "libc.so", "libc-start", "__libc_start", "ld-linux", "libpthread", "start_thread", "compiler-rt/",
        "ntdll!", "KERNEL32!", "kernel32.dll", "ntdll.dll", "KERNELBASE", "__scrt_common_main",
        "libsystem_", "libdyld", "libobjc", "CoreFoundation", "libswiftCore", "UIKitCore",
        "/usr/lib/", "/usr/share/", "/usr/local/lib/", "/lib/x86_64-linux-gnu/", "/lib/aarch64-linux-gnu/", "/opt/homebrew/",
        "/lib/nim/", "lib/system/", "lib\\system\\", "/lib/zig/", "[C]: in ", "in base:", "in base-", "libraries/base/"
    ];

    private static string Safe(Regex regex, string input, string replacement)
    {
        try
        {
            return regex.Replace(input, replacement);
        }
        catch (RegexMatchTimeoutException)
        {
            return input;
        }
    }

    // A Rust symbol's hash, which changes with every build: "core::panicking::panic_fmt::h3d8fc78294164da7".
    [GeneratedRegex(@"::h[0-9a-f]{16}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex RustHashRegex();

    // An argument list with values, innermost first: "(buf=0x0, len=128)", "(\"pending\", :utf8)". A symbol in
    // parentheses, as backtrace_symbols and Android print it ("(myfunc+0x1a)"), has none of these characters and stays.
    [GeneratedRegex(@"\((?=[^()]*[=,""'%:])[^()]+\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex ArgumentsRegex();

    // Lua names the same function "function 'f'", "local 'f'", "upvalue 'f'" or "method 'f'" depending on version and scope.
    [GeneratedRegex(@"in (?:function|local|upvalue|method|field|global) '", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex LuaScopeRegex();

    [GeneratedRegex(@"(?<=\w)-<(?:n|ip)>", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex VersionSuffixRegex();
}
