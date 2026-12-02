using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// A project's own stacking rules, one per line. They are applied on top of the project's stacking version and affect
/// new events only.
/// </summary>
/// <example>
/// <code>
/// # Frames: mark code as the app's own (+app) or as library code (-app). All matchers on a line must match.
/// path:**/legacy-vendor/** -app
/// function:Acme.Shared.Guard.* -app
/// namespace:Acme.Plugins +app
///
/// # Grouping: errors that match go to one stack per key. {{ default }} keeps the usual signature and adds the key.
/// type:System.TimeoutException message:"*upstream*" -> upstream-timeout
/// type:*HttpRequestException -> {{ default }} http
///
/// # Messages: extra variable parts to remove before a message is used in a signature.
/// parameterize: order-[a-z0-9]+
/// </code>
/// </example>
public sealed partial class ProjectStackingRules
{
    public const int MaximumLength = 10_000;
    public const int MaximumRules = 200;
    private const int MaximumCachedRules = 1_000;

    private static readonly ConcurrentDictionary<string, Lazy<ProjectStackingRules>> _cache = new(StringComparer.Ordinal);

    public static readonly ProjectStackingRules Empty = new([], [], []);

    private ProjectStackingRules(IReadOnlyList<ProjectFrameRule> frameRules, IReadOnlyList<ProjectGroupingRule> groupingRules, IReadOnlyList<Regex> messagePatterns)
    {
        FrameRules = frameRules;
        GroupingRules = groupingRules;
        MessagePatterns = messagePatterns;
    }

    public IReadOnlyList<ProjectFrameRule> FrameRules { get; }
    public IReadOnlyList<ProjectGroupingRule> GroupingRules { get; }
    public IReadOnlyList<Regex> MessagePatterns { get; }

    public bool IsEmpty => FrameRules.Count == 0 && GroupingRules.Count == 0 && MessagePatterns.Count == 0;

    /// <summary>
    /// Parses rules, ignoring invalid lines. Parsed rules are cached by their text, since every event in a project
    /// uses the same rules.
    /// </summary>
    public static ProjectStackingRules Get(string? text)
    {
        if (String.IsNullOrWhiteSpace(text))
            return Empty;

        if (_cache.TryGetValue(text, out var cached))
            return cached.Value;

        // Evict one entry at a time, so a full cache doesn't make every project parse its rules again at once.
        if (_cache.Count >= MaximumCachedRules)
        {
            foreach (string key in _cache.Keys)
            {
                _cache.TryRemove(key, out _);
                break;
            }
        }

        // Lazy, so events arriving together for a project parse its rules once.
        return _cache.GetOrAdd(text, static t => new Lazy<ProjectStackingRules>(() => Parse(t, out _))).Value;
    }

    /// <summary>
    /// Parses rules and reports each invalid line.
    /// </summary>
    public static ProjectStackingRules Parse(string? text, out IReadOnlyList<string> errors)
    {
        var problems = new List<string>();
        errors = problems;
        if (String.IsNullOrWhiteSpace(text))
            return Empty;

        if (text.Length > MaximumLength)
        {
            problems.Add($"Stacking rules can be at most {MaximumLength:N0} characters.");
            return Empty;
        }

        var frameRules = new List<ProjectFrameRule>();
        var groupingRules = new List<ProjectGroupingRule>();
        var messagePatterns = new List<Regex>();
        int lineNumber = 0;
        int ruleCount = 0;
        foreach (string rawLine in text.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            if (++ruleCount > MaximumRules)
            {
                problems.Add($"Line {lineNumber}: a project can have at most {MaximumRules} stacking rules.");
                break;
            }

            string? error = line.StartsWith("parameterize:", StringComparison.OrdinalIgnoreCase)
                ? ParseMessagePattern(line["parameterize:".Length..].Trim(), messagePatterns)
                : line.Contains("->", StringComparison.Ordinal)
                    ? ParseGroupingRule(line, groupingRules)
                    : ParseFrameRule(line, frameRules);

            if (error is not null)
                problems.Add($"Line {lineNumber}: {error}");
        }

        return frameRules.Count == 0 && groupingRules.Count == 0 && messagePatterns.Count == 0
            ? Empty
            : new ProjectStackingRules(frameRules, groupingRules, messagePatterns);
    }

    private static string? ParseMessagePattern(string pattern, List<Regex> patterns)
    {
        if (pattern.Length == 0)
            return "parameterize needs a regular expression.";

        try
        {
            // Non-backtracking regexes run in linear time, so a project's pattern can't stall event processing.
            patterns.Add(new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100)));
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return $"'{pattern}' is not a supported regular expression: {ex.Message}";
        }
    }

    private static string? ParseFrameRule(string line, List<ProjectFrameRule> rules)
    {
        var tokens = Tokenize(line);
        if (tokens.Count < 2)
            return "a frame rule needs at least one matcher and +app or -app.";

        string action = tokens[^1];
        FrameKind kind;
        if (String.Equals(action, "+app", StringComparison.OrdinalIgnoreCase))
            kind = FrameKind.App;
        else if (String.Equals(action, "-app", StringComparison.OrdinalIgnoreCase))
            kind = FrameKind.Library;
        else
            return $"'{action}' should be +app or -app.";

        var matchers = new List<(string Field, Regex Pattern)>();
        foreach (string token in tokens.Take(tokens.Count - 1))
        {
            var (field, value, error) = SplitMatcher(token);
            if (error is not null)
                return error;

            switch (field)
            {
                case "path":
                    matchers.Add(("path", GlobToRegex(value, pathSeparators: true, ignoreCase: true)));
                    break;
                case "function":
                    matchers.Add(("function", GlobToRegex(value, pathSeparators: false, ignoreCase: false)));
                    break;
                case "namespace":
                case "module":
                case "package":
                    matchers.Add(("function", GlobToRegex(value.EndsWith('*') ? value : value.TrimEnd('.') + ".*", pathSeparators: false, ignoreCase: false)));
                    break;
                default:
                    return $"'{field}' isn't a frame matcher. Use path, function, or namespace.";
            }
        }

        rules.Add(new ProjectFrameRule(kind, matchers));
        return null;
    }

    private static string? ParseGroupingRule(string line, List<ProjectGroupingRule> rules)
    {
        int arrow = line.IndexOf("->", StringComparison.Ordinal);
        var tokens = Tokenize(line[..arrow]);
        string target = line[(arrow + 2)..].Trim();
        if (tokens.Count == 0)
            return "a grouping rule needs at least one matcher before ->.";

        bool extendsDefault = target.Contains("{{ default }}", StringComparison.OrdinalIgnoreCase) || target.Contains("{{default}}", StringComparison.OrdinalIgnoreCase);
        string key = DefaultTokenRegex().Replace(target, String.Empty).Trim();
        if (key.Length == 0)
            return "a grouping rule needs a stack key after ->.";

        Regex? type = null;
        Regex? message = null;
        foreach (string token in tokens)
        {
            var (field, value, error) = SplitMatcher(token);
            if (error is not null)
                return error;

            switch (field)
            {
                case "type":
                    type = GlobToRegex(value, pathSeparators: false, ignoreCase: false);
                    break;
                case "message":
                    message = GlobToRegex(value, pathSeparators: false, ignoreCase: true);
                    break;
                default:
                    return $"'{field}' isn't a grouping matcher. Use type or message.";
            }
        }

        rules.Add(new ProjectGroupingRule(type, message, key, extendsDefault));
        return null;
    }

    private static (string Field, string Value, string? Error) SplitMatcher(string token)
    {
        int colon = token.IndexOf(':');
        if (colon <= 0 || colon == token.Length - 1)
            return (String.Empty, String.Empty, $"'{token}' should look like field:value.");

        string value = token[(colon + 1)..];
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            value = value[1..^1];

        return (token[..colon].ToLowerInvariant(), value, null);
    }

    /// <summary>Splits on spaces, keeping "quoted values" together.</summary>
    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"')
                quoted = !quoted;

            if (Char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    /// <summary>
    /// <c>**</c> matches anything; <c>*</c> matches anything except a path separator in path globs, and anything in name
    /// globs; <c>?</c> matches one character. The whole value must match.
    /// </summary>
    internal static Regex GlobToRegex(string glob, bool pathSeparators, bool ignoreCase)
    {
        var sb = new StringBuilder("^");
        for (int index = 0; index < glob.Length; index++)
        {
            char c = glob[index];
            if (c == '*')
            {
                bool doubleStar = index + 1 < glob.Length && glob[index + 1] == '*';
                if (doubleStar)
                    index++;

                sb.Append(doubleStar || !pathSeparators ? ".*" : "[^/\\\\]*");
            }
            else if (c == '?')
            {
                sb.Append('.');
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
            }
        }

        sb.Append('$');
        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        return new Regex(sb.ToString(), options, TimeSpan.FromMilliseconds(100));
    }

    internal static bool IsMatch(Regex regex, string? value)
    {
        if (value is null)
            return false;

        try
        {
            return regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"\{\{\s*default\s*\}\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DefaultTokenRegex();
}

/// <summary>A project rule that marks matching frames as app or library code.</summary>
public sealed class ProjectFrameRule(FrameKind kind, IReadOnlyList<(string Field, Regex Pattern)> matchers)
{
    public FrameKind Kind { get; } = kind;

    public bool Matches(string? qualifiedName, string? fileName)
    {
        foreach (var (field, pattern) in matchers)
        {
            string? value = field == "path" ? fileName?.Replace('\\', '/') : qualifiedName;
            if (!ProjectStackingRules.IsMatch(pattern, value))
                return false;
        }

        return true;
    }
}

/// <summary>A project rule that groups matching errors under a key.</summary>
public sealed class ProjectGroupingRule(Regex? type, Regex? message, string key, bool extendsDefault)
{
    public string Key { get; } = key;

    /// <summary>True to add the key to the usual signature; false to group every match into one stack.</summary>
    public bool ExtendsDefault { get; } = extendsDefault;

    public bool Matches(string? errorType, string? errorMessage)
        => (type is null || ProjectStackingRules.IsMatch(type, errorType)) && (message is null || ProjectStackingRules.IsMatch(message, errorMessage));
}
