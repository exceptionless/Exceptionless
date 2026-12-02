using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Python;

/// <summary>
/// Python: parses <c>traceback</c> output (most recent call last), including the explicit cause chain
/// (<c>raise ... from</c>) that <c>traceback.format_exception</c> prints, and stacks by function and source file.
/// </summary>
public sealed partial class PythonPlatform : StackingPlatform
{
    public const string PlatformName = "python";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["py", "python3", "cpython", "django", "flask", "fastapi"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-python"];

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/site-packages/", "/dist-packages/", "\\site-packages\\", "/lib/python", "\\lib\\python", "<frozen ", "/.venv/", "/venv/", "/pypoetry/virtualenvs/"],
            FilePrefixes = ["<string>", "<stdin>"]
        },
        // OSError and subclasses, psycopg and other DB-API drivers, and HTTP client errors.
        new ErrorCodeRule { Key = "Errno", Properties = ["errno"] },
        new ErrorCodeRule { Key = "SqlState", Properties = ["pgcode", "sqlstate"] },
        new ErrorCodeRule { Key = "HttpStatus", Properties = ["status_code", "status"] }
    ];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            if (line.AsSpan().TrimStart().StartsWith("File \"", StringComparison.Ordinal) && SafeMatch(FrameRegex(), line).Success)
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".py", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        // Each section is one exception's traceback; with chained exceptions the cause comes first and the exception
        // itself last. Frames are printed oldest first.
        var sections = new List<ParsedError> { new() };
        int frameCount = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            switch (GetChainSeparator(line))
            {
                case ChainSeparator.Cause:
                    sections.Add(new ParsedError());
                    continue;
                case ChainSeparator.Context:
                    // An exception raised while handling another one (__context__) is a new problem, not a consequence
                    // of the one being handled: only explicit causes (raise ... from) stay in the chain.
                    sections.Clear();
                    sections.Add(new ParsedError());
                    continue;
            }

            var match = line.AsSpan().TrimStart().StartsWith("File \"", StringComparison.Ordinal) ? SafeMatch(FrameRegex(), line) : Match.Empty;
            if (match.Success)
            {
                if (frameCount++ >= MaximumFrames)
                    continue;

                var frame = new StackFrame { FileName = match.Groups["file"].Value };
                if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber))
                    frame.LineNumber = lineNumber;
                if (match.Groups["function"].Success)
                    frame.Name = match.Groups["function"].Value.Trim();

                sections[^1].Frames.Add(frame);
                continue;
            }

            // The unindented "Type: message" line after a section's frames.
            var header = SafeMatch(ExceptionLineRegex(), line);
            if (header.Success && sections[^1].Frames.Count > 0 && sections[^1].Type is null)
            {
                sections[^1].Type = header.Groups["type"].Value;
                sections[^1].Message = header.Groups["message"].Success ? header.Groups["message"].Value : null;
            }
        }

        var result = new ParsedStackTrace();
        foreach (var section in sections)
            section.Frames.Reverse();

        result.Frames.AddRange(sections[^1].Frames);
        for (int index = sections.Count - 2; index >= 0; index--)
            result.InnerErrors.Add(sections[index]);

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
    {
        string? name = String.IsNullOrWhiteSpace(method.Name) ? null : method.Name;
        return new FrameDescription(name, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        string? path = SourcePaths.LastSegments(description.FileName);
        string? function = description.QualifiedName switch
        {
            null => null,
            "<module>" => "module",
            "<lambda>" => "lambda",
            { } name when name.StartsWith('<') => name.Trim('<', '>'),
            { } name => name
        };

        if (function is null)
            return new FrameKey(path ?? String.Empty, false);

        return new FrameKey(path is null ? function : String.Concat(path, ":", function), true);
    }

    private enum ChainSeparator { None, Cause, Context }

    private static ChainSeparator GetChainSeparator(string line)
    {
        var span = line.AsSpan().Trim();
        if (span.StartsWith("The above exception was the direct cause", StringComparison.Ordinal))
            return ChainSeparator.Cause;

        return span.StartsWith("During handling of the above exception", StringComparison.Ordinal) ? ChainSeparator.Context : ChainSeparator.None;
    }

    // '  File "/app/users.py", line 40, in load_user'
    [GeneratedRegex(@"^\s*File ""(?<file>[^""]+)"", line (?<line>\d+)(?:, in (?<function>.+))?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    // "KeyError: 'user_id'" or "requests.exceptions.HTTPError: 500 Server Error"
    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w.]*)(?::\s?(?<message>.*))?$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ExceptionLineRegex();
}
