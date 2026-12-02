using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Ruby;

/// <summary>
/// Ruby: parses <c>Exception#backtrace</c> lines (<c>/app/models/order.rb:42:in 'Order#place'</c>, including the older
/// backtick quoting) and stacks by method and source file, with block and rescue labels folded into their method.
/// </summary>
public sealed partial class RubyPlatform : StackingPlatform
{
    public const string PlatformName = "ruby";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["rb", "rails", "ruby-on-rails"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-ruby"];

    public override IReadOnlyList<StackingRule> Rules { get; } =
    [
        new FrameRule
        {
            Kind = FrameKind.Library,
            Paths = ["/gems/", "/lib/ruby/", "/rubygems/", "/bundle/ruby/", "/vendor/bundle/"],
            FilePrefixes = ["<internal:", "<main>"]
        },
        new WrapperErrorRule { Types = ["ActionView::Template::Error"] }
    ];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            if (line.Contains(":in ", StringComparison.Ordinal) && SafeMatch(FrameRegex(), line).Success)
                count++;
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName?.EndsWith(".rb", StringComparison.OrdinalIgnoreCase) == true);

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            var match = SafeMatch(FrameRegex(), line);
            if (!match.Success)
                continue;

            var frame = new StackFrame { FileName = match.Groups["file"].Value };
            if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber))
                frame.LineNumber = lineNumber;

            if (match.Groups["label"].Success)
            {
                string label = match.Groups["label"].Value;
                int separator = label.LastIndexOfAny(['#', '.']);
                if (separator > 0 && !label.Contains(' '))
                {
                    frame.DeclaringType = label[..separator];
                    frame.Name = label[(separator + 1)..];
                }
                else
                {
                    frame.Name = label;
                }
            }

            result.Frames.Add(frame);
        }

        // Methods written in C (Hash#fetch, Integer#/) are reported at their caller's file and line; the caller is the frame to stack by.
        for (int index = 0; index < result.Frames.Count - 1; index++)
        {
            var frame = result.Frames[index];
            var caller = result.Frames[index + 1];
            if (frame.LineNumber is not null && frame.LineNumber == caller.LineNumber && String.Equals(frame.FileName, caller.FileName, StringComparison.Ordinal))
            {
                frame.Data ??= [];
                frame.Data[SkipFrameDataKey] = true;
            }
        }

        return result;
    }

    public override FrameDescription Describe(Method method, int version)
    {
        if (String.IsNullOrEmpty(method.Name))
            return new FrameDescription(null, (method as StackFrame)?.FileName);

        string qualifiedName = method.DeclaringType is null ? method.Name : String.Concat(method.DeclaringType, "#", method.Name);
        return new FrameDescription(qualifiedName, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
    {
        string? path = SourcePaths.LastSegments(description.FileName);
        if (description.QualifiedName is null)
            return new FrameKey(path ?? String.Empty, false);

        string label = BlockLabelRegex().Replace(description.QualifiedName, String.Empty);
        bool isReliable = !label.StartsWith('<');
        return new FrameKey(path is null ? label : String.Concat(path, ":", label), isReliable);
    }

    // "/app/app/models/order.rb:42:in 'Order#place'" (Ruby 3.4) or "app/models/order.rb:42:in `place'"
    [GeneratedRegex(@"^\s*(?:from\s+)?(?<file>(?:[A-Za-z]:)?[^\s:][^:]*?):(?<line>\d+)(?::in\s+[`'](?<label>[^`']+)')?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    // "block (2 levels) in ", "rescue in ", "ensure in "
    [GeneratedRegex(@"^(?:(?:block(?: \(\d+ levels\))?|rescue|ensure) in )+", RegexOptions.CultureInvariant)]
    private static partial Regex BlockLabelRegex();
}
