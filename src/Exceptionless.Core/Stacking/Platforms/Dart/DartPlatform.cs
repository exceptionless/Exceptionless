using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.Dart;

/// <summary>
/// Dart and Flutter: parses the VM's <c>StackTrace.toString()</c> ("#0  Class.method (package:app/file.dart:12:5)") and
/// the terse format of <c>package:stack_trace</c> and the dev compiler ("package:app/file.dart 12:5  Class.method"),
/// and stacks by the file and the method with closures folded into the method that declares them. Release builds for
/// the web (dart2js) print JavaScript traces and stack on the JavaScript platform.
/// </summary>
public sealed partial class DartPlatform : StackingPlatform
{
    public const string PlatformName = "dart";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["flutter", "dartlang"];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            if (TryMatch(line, out _))
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".dart", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (!TryMatch(line, out var match))
                continue;

            var frame = new StackFrame { FileName = match.Groups["file"].Value };
            if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber))
                frame.LineNumber = lineNumber;
            if (match.Groups["column"].Success && Int32.TryParse(match.Groups["column"].ValueSpan, out int column))
                frame.Column = column;

            SetFunction(frame, match.Groups["function"].Value);
            result.Frames.Add(frame);
        }

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
        => new(String.IsNullOrEmpty(method.Name) ? null : JoinQualifiedName(method), (method as StackFrame)?.FileName);

    /// <summary>
    /// The file within its package and the method: <c>pages/counter_page.dart:_CounterPageState._onTick</c>. A file:///
    /// path keeps only its last two parts, so the same app built on another machine stacks together.
    /// </summary>
    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        string? file = SourcePaths.LastSegments(StripScheme(description.FileName));
        if (description.QualifiedName is null)
            return new FrameKey(file ?? String.Empty, false);

        return new FrameKey(file is null ? description.QualifiedName : String.Concat(file, ":", description.QualifiedName), true);
    }

    /// <summary>The Dart SDK's own libraries, which change with SDK upgrades.</summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => description.FileName is { } file && (file.StartsWith("dart:", StringComparison.Ordinal) || file.StartsWith("dart-sdk/", StringComparison.Ordinal) || file.StartsWith("org-dartlang-sdk:", StringComparison.Ordinal));

    /// <summary>
    /// SDK error types are private implementations of public ones on the VM (<c>_TypeError</c>, <c>_Exception</c>) and
    /// public on the web, so the leading underscore is dropped for the SDK's names.
    /// </summary>
    public override string? NormalizeErrorType(string? type, int version)
    {
        if (String.IsNullOrWhiteSpace(type))
            return null;

        string value = type.Trim();
        return value is "_TypeError" or "_CastError" or "_Exception" or "_RangeError" or "_AssertionError" or "_StateError" or "_FormatException" or "_CompileTimeError"
            ? value[1..]
            : value;
    }

    private static bool TryMatch(string line, out Match match)
    {
        var trimmed = line.AsSpan().TrimStart();
        match = trimmed.StartsWith('#') ? SafeMatch(VmFrameRegex(), line) : SafeMatch(TerseFrameRegex(), line);
        return match.Success;
    }

    private static string? StripScheme(string? file)
    {
        if (file is null)
            return null;

        // package:app/pages/x.dart and packages/app/pages/x.dart (dev compiler) name the same file.
        if (file.StartsWith("package:", StringComparison.Ordinal))
            return file[8..];

        return file.StartsWith("packages/", StringComparison.Ordinal) ? file[9..] : file;
    }

    /// <summary>
    /// <c>State.setState.&lt;anonymous closure&gt;</c> becomes <c>State.setState</c>; a class's members follow its name.
    /// </summary>
    private static void SetFunction(StackFrame frame, string function)
    {
        string name = ClosureRegex().Replace(function.Trim(), String.Empty);

        // A closure at the top level of a file has nothing left but its file.
        if (name.Length == 0 || name is "<anonymous closure>" or "<fn>")
            return;

        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1)
        {
            frame.DeclaringType = name[..dot];
            frame.Name = name[(dot + 1)..];
        }
        else
        {
            frame.Name = name;
        }
    }

    // "#0      State.setState (package:flutter/src/widgets/framework.dart:1167:9)", "#3      main (file:///app/bin/main.dart:5)"
    [GeneratedRegex(@"^\s*#\d+\s+(?<function>.+?) \((?<file>(?:package:|dart:|file://|org-dartlang-|https?://|packages/|lib/)[^()\s]*?)(?::(?<line>\d+)(?::(?<column>\d+))?)?\)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex VmFrameRegex();

    // "package:myapp/api/api_client.dart 57:7  ApiClient.getOrder", "packages/myapp/api/api_client.dart 57:7  getOrder",
    // "dart:async  _rootRun"
    [GeneratedRegex(@"^\s*(?<file>(?:package:|dart:|packages/|dart-sdk/|org-dartlang-|file://)\S+?)(?:\s+(?<line>\d+)(?::(?<column>\d+))?)?\s{2,}(?<function>\S.*?)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex TerseFrameRegex();

    // ".<anonymous closure>" and the terse format's ".<fn>", any number deep, and "new " before a constructor.
    [GeneratedRegex(@"(?:\.<anonymous closure>|\.<fn>)+|^new ", RegexOptions.CultureInvariant)]
    private static partial Regex ClosureRegex();
}
