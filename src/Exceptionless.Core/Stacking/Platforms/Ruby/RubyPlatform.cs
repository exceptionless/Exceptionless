using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Rules;

namespace Exceptionless.Core.Stacking.Platforms.Ruby;

/// <summary>
/// Ruby: parses <c>Exception#backtrace</c> lines (<c>/app/models/order.rb:42:in 'Order#place'</c>, including the older
/// backtick quoting) and stacks by source file and method name, with block and rescue labels folded into their method.
/// The class Ruby 3.4 adds to the label is left out, so stacks don't change when Ruby is upgraded.
/// </summary>
public sealed partial class RubyPlatform : StackingPlatform
{
    public const string PlatformName = "ruby";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["rb", "rails", "ruby-on-rails"];
    public override IReadOnlyCollection<string> UserAgents => ["exceptionless-ruby"];

    /// <summary>
    /// An exception raised in a rescue block gets the rescued one as its cause, whether or not it is related, such as a
    /// missing error page while handling a RecordNotFound.
    /// </summary>
    public override bool ImplicitCauses => true;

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
        string? path = SourcePaths.LastSegments(GetEvalSite(description.FileName));
        if (description.QualifiedName is null)
            return new FrameKey(path ?? String.Empty, false);

        string label = BlockLabelRegex().Replace(description.QualifiedName, String.Empty);
        bool isReliable = !label.StartsWith('<');
        if (isReliable)
        {
            // Ruby 3.4 labels name the class ("Order#place", "Order.find"); older versions name only the method.
            int separator = label.LastIndexOfAny(['#', '.']);
            if (separator >= 0 && separator < label.Length - 1)
                label = label[(separator + 1)..];

            // Rails compiles each view into a method named for the template, its hash and the object id, which changes
            // with every process: "_app_views_orders_show_html_erb___2283749385610392731_21180".
            if (label.Contains("__", StringComparison.Ordinal))
                label = TemplateSuffixRegex().Replace(label, String.Empty);
        }

        return new FrameKey(path is null ? label : String.Concat(path, ":", label), isReliable);
    }

    /// <summary>The runtime's own Ruby code (<c>&lt;internal:kernel&gt;</c>) changes with Ruby upgrades.</summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => description.FileName?.StartsWith("<internal:", StringComparison.Ordinal) == true;

    /// <summary>
    /// Rewrites the NoMethodError and NameError wording of Ruby 3.3 and earlier into Ruby 3.4's, which quotes with
    /// <c>'</c> and names the receiver's class instead of inspecting it: <c>undefined method `call' for nil:NilClass</c>
    /// and <c>undefined method `jid=' for #&lt;TestJob:0x000&gt;</c> become <c>undefined method 'call' for nil</c> and
    /// <c>undefined method 'jid=' for an instance of TestJob</c>.
    /// </summary>
    public override string NormalizeMessage(string message, string? type, int version)
    {
        if (type is not ("NoMethodError" or "NameError"))
            return message;

        var match = SafeMatch(UndefinedMethodRegex(), message, 1000);
        if (!match.Success)
            return message;

        string receiver = NormalizeReceiver(match.Groups["receiver"].Value.TrimEnd());
        return $"{match.Groups["head"].Value} '{match.Groups["name"].Value}' {match.Groups["verb"].Value} {receiver}";
    }

    /// <summary>"nil:NilClass" becomes "nil", "#&lt;Order id: 1&gt;" and "3:Integer" "an instance of Order" and "an instance of Integer", "Order:Class" "class Order".</summary>
    private static string NormalizeReceiver(string receiver)
    {
        switch (receiver)
        {
            case "nil:NilClass":
                return "nil";
            case "true:TrueClass":
                return "true";
            case "false:FalseClass":
                return "false";
            case "main:Object":
                return "main";
        }

        if (receiver.StartsWith("#<", StringComparison.Ordinal))
        {
            var inspected = SafeMatch(InspectedObjectRegex(), receiver);
            return inspected.Success ? String.Concat("an instance of ", inspected.Groups["class"].Value) : receiver;
        }

        // Older Ruby versions print the receiver's inspect and its class: "Order:Class", "3:Integer".
        int separator = receiver.LastIndexOf(':');
        if (separator <= 0 || separator == receiver.Length - 1 || receiver[separator - 1] == ':' || !Char.IsAsciiLetterUpper(receiver[separator + 1]))
            return receiver;

        string className = receiver[(separator + 1)..];
        return className switch
        {
            "Class" => String.Concat("class ", receiver[..separator]),
            "Module" => String.Concat("module ", receiver[..separator]),
            _ => String.Concat("an instance of ", className)
        };
    }

    /// <summary>Code run by <c>eval</c> is reported as <c>(eval at /app/lib/report.rb:12)</c>: the file that called it.</summary>
    private static string? GetEvalSite(string? fileName)
    {
        if (fileName is null || !fileName.StartsWith("(eval at ", StringComparison.Ordinal))
            return fileName;

        int end = fileName.LastIndexOf(':');
        return end > 9 ? fileName[9..end] : fileName;
    }

    // "/app/app/models/order.rb:42:in 'Order#place'" (Ruby 3.4) or "app/models/order.rb:42:in `place'", and the files
    // Ruby names "<internal:kernel>" and "(eval at /app/lib/report.rb:12)"
    [GeneratedRegex(@"^\s*(?:from\s+)?(?<file><internal:[^>]+>|\(eval at [^)]+\)|(?:[A-Za-z]:)?[^\s:][^:]*?):(?<line>\d+)(?::in\s+[`'](?<label>[^`']+)'(?::\s.*)?)?\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex FrameRegex();

    // "block (2 levels) in ", "rescue in ", "ensure in "
    [GeneratedRegex(@"^(?:(?:block(?: \(\d+ levels\))?|rescue|ensure) in )+", RegexOptions.CultureInvariant)]
    private static partial Regex BlockLabelRegex();

    // "__2283749385610392731_21180", or "___2283749385610392731_21180" for a negative hash
    [GeneratedRegex(@"_{2,3}\d+_\d+$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex TemplateSuffixRegex();

    // "undefined method `call' for nil:NilClass", "undefined local variable or method 'x' for main",
    // "private method `y' called for #<Order id: 1>"
    [GeneratedRegex(@"^(?<head>undefined (?:local variable or )?method|private method|protected method) [`'](?<name>[^`'\r\n]+)' (?<verb>for|called for) (?<receiver>[^\r\n]+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex UndefinedMethodRegex();

    // "#<TestJob:0x0000>" or "#<Order id: 1, total: 5>"
    [GeneratedRegex(@"^#<(?<class>[A-Z]\w*(?:::[A-Z]\w*)*)[\s:>]", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex InspectedObjectRegex();
}
