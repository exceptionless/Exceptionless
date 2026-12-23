using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.Apple;

/// <summary>
/// Swift and Objective-C on Apple platforms: parses crash report and <c>callStackSymbols</c> frames ("1  MyApp  0x104a1c2d4
/// ViewController.viewDidLoad() + 1236 (ViewController.swift:42)") and stacks by the symbol, with closures, thunks and
/// <c>@objc</c> bridges folded into the method they belong to. A frame's binary image (MyApp, UIKitCore) is its
/// namespace, so system frameworks are recognized by name. Kotlin/Native prints the same format after "at ".
/// </summary>
public sealed partial class ApplePlatform : StackingPlatform
{
    public const string PlatformName = "apple";

    public override string Name => PlatformName;

    public override IReadOnlyCollection<string> Aliases =>
        ["swift", "objc", "objective-c", "objectivec", "ios", "ipados", "macos", "osx", "tvos", "watchos", "visionos", "cocoa", "kotlin-native", "kotlin/native", "konan"];

    public override int CountFrameLines(IReadOnlyList<string> lines, int version)
    {
        int count = 0;
        for (int i = 0; i < Math.Min(lines.Count, 40); i++)
        {
            string line = lines[i];
            if (SafeIsMatch(FrameRegex(), line))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".swift", StringComparison.OrdinalIgnoreCase) == true || f.FileName?.EndsWith(".m", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        // A full crash report lists every thread; the exception's backtrace, or else the crashed thread, is the error's.
        string? section = rawStackTrace.Contains("Last Exception Backtrace", StringComparison.Ordinal) ? "Last Exception Backtrace"
            : rawStackTrace.Contains(" Crashed:", StringComparison.Ordinal) ? " Crashed:" : null;

        var result = new ParsedStackTrace();
        bool inSection = section is null;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (section is not null && IsSectionHeader(line))
            {
                if (result.Frames.Count > 0)
                    break;

                inSection = line.Contains(section, StringComparison.Ordinal);
                continue;
            }

            if (!inSection)
                continue;

            var match = SafeMatch(FrameRegex(), line);
            if (!match.Success)
                continue;

            var frame = new StackFrame { DeclaringNamespace = match.Groups["module"].Value.Trim() };
            if (match.Groups["file"].Success && match.Groups["file"].ValueSpan[0] != '<')
            {
                frame.FileName = match.Groups["file"].Value;
                if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber) && lineNumber > 0)
                    frame.LineNumber = lineNumber;
            }

            // An unsymbolicated frame ("0x104a14000 + 33492", or "MyApp + 28868" from a stripped binary) names only its binary.
            string symbol = match.Groups["symbol"].Value;
            if (!symbol.StartsWith("0x", StringComparison.Ordinal) && !String.Equals(symbol, frame.DeclaringNamespace, StringComparison.Ordinal))
                frame.Name = NormalizeSymbol(symbol);

            result.Frames.Add(frame);
        }

        return result;
    }

    /// <summary>The symbol rules match; the binary is the namespace.</summary>
    public override FrameDescription Describe(Method method, int version)
        => new(String.IsNullOrEmpty(method.Name) ? null : method.Name, (method as StackFrame)?.FileName);

    /// <summary>The symbol, or for an unsymbolicated frame its binary, which can't tell code apart.</summary>
    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
        => description.QualifiedName is null
            ? new FrameKey(method.DeclaringNamespace ?? String.Empty, false)
            : new FrameKey(description.QualifiedName, true);

    /// <summary>Frames that only throw or report the error, in every crash: the Objective-C and Swift runtimes.</summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => frame.DeclaringNamespace is "CoreFoundation" or "libobjc.A.dylib" or "libswiftCore.dylib" or "libsystem_kernel.dylib" or "libsystem_c.dylib" or "libsystem_pthread.dylib" or "libc++abi.dylib" or "libdyld.dylib" or "dyld";

    /// <summary>
    /// Swift prints a runtime failure as "File.swift:42: Fatal error: reason" since Swift 5.3 and "Fatal error: reason:
    /// file File.swift, line 42" before; Xcode prefixes "Thread 1: ". All become the newer form.
    /// </summary>
    public override string NormalizeMessage(string message, string? type, int version)
    {
        var match = SafeMatch(OldFatalErrorRegex(), message, MessageParameterizer.MaximumLength * 4);
        if (match.Success)
            return $"{match.Groups["file"].Value}:{match.Groups["line"].Value}: {match.Groups["kind"].Value}: {match.Groups["reason"].Value}";

        var thread = SafeMatch(ThreadPrefixRegex(), message, 32);
        return thread.Success ? message[thread.Length..] : message;
    }

    private static bool IsSectionHeader(string line)
        => line.StartsWith("Thread ", StringComparison.Ordinal) && (line.EndsWith(':') || SafeIsMatch(ThreadHeaderRegex(), line)) || line.StartsWith("Last Exception Backtrace", StringComparison.Ordinal) || line.StartsWith("Binary Images", StringComparison.Ordinal);

    /// <summary>
    /// <c>closure #1 in ViewController.load()</c> and <c>@objc ViewController.viewDidLoad()</c> become the method;
    /// Kotlin/Native's <c>kfun:com.acme.Repo#load(){}kotlin.String</c> becomes <c>com.acme.Repo#load</c>.
    /// </summary>
    public static string NormalizeSymbol(string symbol)
    {
        string value = SymbolPrefixRegex().Replace(symbol.Trim(), String.Empty);
        int conformance = value.IndexOf(" in conformance ", StringComparison.Ordinal);
        if (conformance > 0)
            value = value[..conformance];

        if (value.StartsWith("kfun:", StringComparison.Ordinal))
        {
            value = value[5..];
            int parameters = value.IndexOf('(');
            if (parameters > 0)
                value = value[..parameters];
        }

        return value;
    }

    // "1   MyApp   0x0000000104a1c2d4 ViewController.viewDidLoad() + 1236 (ViewController.swift:42)",
    // "3   MyApp   0x0000000100f2c9a0 0x100f20000 + 51616", "    at 4   app.kexe   0x10a0f8b6e   kfun:com.acme.Repo#load(){} + 318"
    [GeneratedRegex(@"^\s*(?:at\s+)?\d+\s+(?<module>\S.*?)\s+0x[0-9a-fA-F]+\s+(?<symbol>\S.*?)(?:\s+\+\s+\d+)?(?:\s+\(in [^()]+\))?(?:\s+\((?<file>[^()]+?):(?<line>\d+)\))?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    // Wrappers the compiler generates around a method, any number deep.
    [GeneratedRegex(@"^(?:(?:@objc |@nonobjc |merged |specialized |partial apply for |(?:implicit )?closure #\d+ (?:\([^)]*\) )?in |protocol witness for |static |dispatch thunk of |outlined copy of |key path getter for |one-time initialization function for |lazy protocol witness table accessor for type )+)", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolPrefixRegex();

    [GeneratedRegex(@"^(?<kind>Fatal error|Precondition failed|Assertion failed): (?<reason>.*): file (?<file>\S+), line (?<line>\d+)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex OldFatalErrorRegex();

    // macOS adds the queue: "Thread 0 Crashed:: Dispatch queue: com.apple.main-thread".
    [GeneratedRegex(@"^Thread \d+(?: Crashed)?:", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex ThreadHeaderRegex();

    [GeneratedRegex(@"^Thread \d+: ", RegexOptions.CultureInvariant)]
    private static partial Regex ThreadPrefixRegex();
}
