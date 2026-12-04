using System.Text.RegularExpressions;
using Exceptionless.Core.Models.Data;

namespace Exceptionless.Core.Stacking.Platforms.Elixir;

/// <summary>
/// Elixir and Erlang: parses <c>Exception.format_stacktrace</c> ("(my_app 0.1.0) lib/my_app/orders.ex:12:
/// MyApp.Orders.place/2"), Erlang stacktrace terms ("{my_mod,load,1,[{file,"src/my_mod.erl"},{line,42}]}") and OTP crash
/// reports ("in function  my_mod:load/1 (src/my_mod.erl, line 42)"), and stacks by module and function without arity,
/// argument values or anonymous function numbers. The OTP application a frame belongs to is its namespace.
/// </summary>
public sealed partial class ElixirPlatform : StackingPlatform
{
    public const string PlatformName = "elixir";

    public override string Name => PlatformName;
    public override IReadOnlyCollection<string> Aliases => ["erlang", "beam", "otp", "phoenix", "ex", "erl"];

    public override int CountFrameLines(string rawStackTrace, int version)
    {
        int count = 0;
        int lines = 0;
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (++lines > 40)
                break;

            if (SafeMatch(ElixirFrameRegex(), line) is { Success: true } elixir && (elixir.Groups["file"].Success || elixir.Groups["app"].Success)
                || SafeMatch(CrashReportFrameRegex(), line).Success)
            {
                count++;
            }
            else if (line.Contains("{file,\"", StringComparison.Ordinal))
            {
                count += SafeMatches(ErlangTermFrameRegex(), line).Count();
            }
        }

        return count;
    }

    public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version)
        => frames.Count(f => f.FileName is { } file && (file.EndsWith(".ex", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".erl", StringComparison.OrdinalIgnoreCase)));

    public override ParsedStackTrace Parse(string rawStackTrace, int version)
    {
        var result = new ParsedStackTrace();
        foreach (string line in EnumerateLines(rawStackTrace))
        {
            if (result.Frames.Count >= MaximumFrames)
                break;

            if (line.Contains("{file,\"", StringComparison.Ordinal) || line.TrimStart().StartsWith("[{", StringComparison.Ordinal))
            {
                foreach (Match term in SafeMatches(ErlangTermFrameRegex(), line))
                {
                    var frame = new StackFrame();
                    SetErlangFunction(frame, Unquote(term.Groups["module"].Value), Unquote(term.Groups["function"].Value));
                    if (term.Groups["file"].Success)
                        frame.FileName = term.Groups["file"].Value;
                    if (term.Groups["line"].Success && Int32.TryParse(term.Groups["line"].ValueSpan, out int termLine))
                        frame.LineNumber = termLine;

                    result.Frames.Add(frame);
                }

                continue;
            }

            var report = SafeMatch(CrashReportFrameRegex(), line);
            if (report.Success)
            {
                var frame = new StackFrame { FileName = report.Groups["file"].Value };
                if (Int32.TryParse(report.Groups["line"].ValueSpan, out int reportLine))
                    frame.LineNumber = reportLine;

                string function = report.Groups["function"].Value;
                int colon = function.IndexOf(':');
                SetErlangFunction(frame, colon > 0 ? function[..colon] : null, colon > 0 ? function[(colon + 1)..] : function);
                result.Frames.Add(frame);
                continue;
            }

            var match = SafeMatch(ElixirFrameRegex(), line);
            if (!match.Success)
                continue;

            var elixirFrame = new StackFrame();
            if (match.Groups["app"].Success)
                elixirFrame.DeclaringNamespace = match.Groups["app"].Value;
            if (match.Groups["file"].Success)
            {
                elixirFrame.FileName = match.Groups["file"].Value;
                if (Int32.TryParse(match.Groups["line"].ValueSpan, out int lineNumber) && lineNumber > 0)
                    elixirFrame.LineNumber = lineNumber;
            }

            SetElixirFunction(elixirFrame, match.Groups["function"].Value);
            result.Frames.Add(elixirFrame);
        }

        return result;
    }

    /// <summary>The module and function, without the application, which is the namespace rules match.</summary>
    public override FrameDescription Describe(Method method, int version)
    {
        string? name = String.IsNullOrEmpty(method.Name) ? null
            : String.IsNullOrEmpty(method.DeclaringType) ? method.Name
            : String.Concat(method.DeclaringType, IsErlangModule(method.DeclaringType) ? ":" : ".", method.Name);

        return new FrameDescription(name, (method as StackFrame)?.FileName);
    }

    public override FrameKey GetKey(Method method, in FrameDescription description, int version)
        => description.QualifiedName is null
            ? new FrameKey(SourcePaths.LastSegments(description.FileName) ?? String.Empty, false)
            : new FrameKey(description.QualifiedName, true);

    /// <summary>Erlang/OTP's own modules, which every error passes through.</summary>
    public override bool IsRuntimeFrame(Method frame, in FrameDescription description, int version)
        => frame.DeclaringNamespace is "elixir" or "stdlib" or "kernel" or "erts" || frame.DeclaringType is ":erlang" or "erlang" or ":erl_eval" or "erl_eval";

    /// <summary>Elixir clients may send the module's full name, <c>Elixir.ArgumentError</c>.</summary>
    public override string? NormalizeErrorType(string? type, int version)
    {
        if (String.IsNullOrWhiteSpace(type))
            return null;

        string value = type.Trim();
        return value.StartsWith("Elixir.", StringComparison.Ordinal) ? value[7..] : value;
    }

    /// <summary>
    /// An exit from a call prints the call with its arguments and then the reason on the next line ("exited in:
    /// GenServer.call(MyApp.Cache, {:get, "user:42"}, 5000)\n    ** (EXIT) time out"). Only the first line would reach
    /// the signature, so a timeout and a dead process would stack together; the call without its arguments and the
    /// reason's kind ("time out", "no process") become the message.
    /// </summary>
    public override string NormalizeMessage(string message, string? type, int version)
    {
        var match = SafeMatch(ExitMessageRegex(), message, MessageParameterizer.MaximumLength * 4);
        return match.Success ? $"exited in: {match.Groups["call"].Value}: {match.Groups["reason"].Value.TrimEnd()}" : message;
    }

    private static bool IsErlangModule(string module) => module.Length > 0 && (Char.IsLower(module[0]) || module[0] == '\'');

    /// <summary>
    /// <c>MyApp.Billing.charge(%Invoice{...})</c>, <c>MyApp.Billing.charge/1</c> and <c>anonymous fn/1 in
    /// MyApp.Billing.charge/1</c> all become module <c>MyApp.Billing</c> and function <c>charge</c>.
    /// </summary>
    private static void SetElixirFunction(StackFrame frame, string function)
    {
        string value = function.Trim();
        int anonymous = value.IndexOf(" in ", StringComparison.Ordinal);
        if (value.StartsWith("anonymous fn", StringComparison.Ordinal) && anonymous > 0)
            value = value[(anonymous + 4)..];

        // Arguments (printed for the top frame of a FunctionClauseError) or the arity.
        int end = value.Length;
        bool quoted = false;
        for (int index = 0; index < value.Length; index++)
        {
            char c = value[index];
            if (c == '"')
                quoted = !quoted;
            else if (!quoted && (c == '(' || c == '/'))
            {
                end = index;
                break;
            }
        }

        value = value[..end];

        // The function follows the module's last dot outside quotes: Enum."-map/2-lists^map/1-1-" or :gen_server.call.
        int dot = -1;
        quoted = false;
        for (int index = 0; index < value.Length; index++)
        {
            char c = value[index];
            if (c == '"')
                quoted = !quoted;
            else if (!quoted && c == '.')
                dot = index;
        }

        if (dot > 0)
        {
            frame.DeclaringType = value[..dot];
            frame.Name = NormalizeFunctionName(value[(dot + 1)..]);
        }
        else
        {
            frame.Name = NormalizeFunctionName(value);
        }
    }

    private static void SetErlangFunction(StackFrame frame, string? module, string function)
    {
        frame.DeclaringType = module;
        int arity = function.IndexOf('/');
        frame.Name = NormalizeFunctionName(arity > 0 && !function.StartsWith('-') ? function[..arity] : function);
    }

    /// <summary>
    /// The compiler's names for anonymous functions and list comprehensions inside a function (<c>"-map/2-lists^map/1-1-"</c>,
    /// <c>-load/1-fun-0-</c>) and <c>defoverridable</c> copies (<c>"call (overridable 3)"</c>) become the function.
    /// </summary>
    private static string NormalizeFunctionName(string name)
    {
        string value = Unquote(name);
        if (value.StartsWith('-'))
        {
            int slash = value.IndexOf('/');
            if (slash > 1)
                value = value[1..slash];
        }

        int overridable = value.IndexOf(" (overridable", StringComparison.Ordinal);
        return overridable > 0 ? value[..overridable] : value;
    }

    private static string Unquote(string value)
        => value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\'') ? value[1..^1] : value;

    private static IEnumerable<Match> SafeMatches(Regex regex, string input)
    {
        MatchCollection matches;
        try
        {
            matches = regex.Matches(input);
            _ = matches.Count;
        }
        catch (RegexMatchTimeoutException)
        {
            return [];
        }

        return matches;
    }

    // "    (my_app 0.1.0) lib/my_app/orders.ex:112: MyApp.Orders.status_label/1", "    lib/my_app/foo.ex:12: MyApp.Foo.bar/2",
    // "    (stdlib 5.2) gen_server.erl:1123: :gen_server.try_dispatch/4", "    :erlang.atom_to_binary(\"pending\", :utf8)"
    [GeneratedRegex(@"^\s+(?:\((?<app>[a-z][\w]*)(?: [^()\s]+)?\)\s+)?(?:(?<file>[^\s:()]+\.(?:ex|exs|erl|hrl|eex|heex|leex|sface)|nofile):(?<line>\d+):\s+)?(?<function>(?:anonymous fn/\d+ in )?(?::[a-z][\w@]*|[A-Z][\w]*(?:\.[A-Z][\w]*)*|'[^']+')\.(?:""[^""]+""|[\w?!]+)(?:/\d+|\(.*\)))\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ElixirFrameRegex();

    // "{my_config,load,1,[{file,\"src/my_config.erl\"},{line,42}]}", several on one line.
    [GeneratedRegex(@"\{(?<module>[a-z][\w@.]*|'[^']+'),(?<function>[a-z][\w@]*|'[^']+'),(?:\d+|\[[^\]]*\]),\[(?:\{file,""(?<file>[^""]*)""\},?)?(?:\{line,(?<line>\d+)\})?[^\]]*\]\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ErlangTermFrameRegex();

    // "    in function  my_config:load/1 (src/my_config.erl, line 42)", "    in call from my_app_sup:init/1 (src/my_app_sup.erl, line 28)"
    [GeneratedRegex(@"^\s*in (?:function|call from)\s+(?<function>\S+)\s+\((?<file>[^,()]+), line (?<line>\d+)\)\s*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex CrashReportFrameRegex();

    [GeneratedRegex(@"^exited in: (?<call>[\w.:]+)\(.*\n\s*\*\* \(EXIT\) (?<reason>[^:\n]+)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 250)]
    private static partial Regex ExitMessageRegex();
}
