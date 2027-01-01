using System.Collections.Concurrent;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// A project's own stacking rules, one per line. They come before the built-in rules, so they can override any of
/// them, and affect new events only.
/// </summary>
/// <example>
/// <code>
/// # Frames: mark code as the app's own or as library code.
/// path:**/legacy-vendor/** -> library
/// namespace:Acme.Plugins -> app
///
/// # Grouping: put matching errors in one stack, or give them stacks of their own.
/// type:System.TimeoutException message:"*upstream*" -> group upstream-timeout
/// type:*HttpRequestException -> split http
///
/// # Messages: words that vary between occurrences of one problem.
/// -> parameterize "tenant *"
/// </code>
/// </example>
public sealed class ProjectStackingRules
{
    public const int MaximumLength = 10_000;
    public const int MaximumRules = 200;
    public const string IdPrefix = "custom:";
    private const int MaximumCachedRules = 1_000;

    private static readonly ConcurrentDictionary<string, Lazy<ProjectStackingRules>> _cache = new(StringComparer.Ordinal);

    public static readonly ProjectStackingRules Empty = new([]);

    private ProjectStackingRules(IReadOnlyList<StackingRule> rules)
    {
        Rules = rules;
        Overrides = rules.Where(r => r.Overrides is not null).Select(r => r.Overrides!).Distinct(StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyList<StackingRule> Rules { get; }

    /// <summary>The ids of the built-in rules these rules override, as written.</summary>
    public IReadOnlyList<string> Overrides { get; }

    public bool IsEmpty => Rules.Count == 0;

    /// <summary>
    /// Where a draft's compiled rules go. They're only used by one test, so they don't push out rules that events use.
    /// </summary>
    internal CompiledStackingRulesCache? DraftCache { get; private init; }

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

    /// <summary>Parses rules someone is trying out, which aren't kept after the test.</summary>
    public static ProjectStackingRules CreateDraft(string? text) => new(Parse(text, out _).Rules) { DraftCache = new CompiledStackingRulesCache() };

    /// <summary>Parses rules and reports each invalid line.</summary>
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

        var parsed = StackingRuleParser.Parse(text, static (line, _, _) => GetId(line), problems);
        foreach (var duplicate in parsed.Where(p => p.Rule.Overrides is not null).GroupBy(p => StackingRuleParser.SplitReference(p.Rule.Overrides!).Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
            problems.Add($"Line {duplicate.Last().Line}: '{duplicate.Key}' is already overridden on line {duplicate.First().Line}. Put both changes in one rule.");
        if (parsed.Count > MaximumRules)
        {
            problems.Add($"Line {parsed[MaximumRules].Line}: a project can have at most {MaximumRules} stacking rules.");
            parsed.RemoveRange(MaximumRules, parsed.Count - MaximumRules);
        }

        return parsed.Count == 0 ? Empty : new ProjectStackingRules(parsed.Select(p => p.Rule).ToList());
    }

    /// <summary>Rules that are already parsed, such as the ones a setting stands for.</summary>
    internal static ProjectStackingRules Create(IReadOnlyList<StackingRule> rules) => rules.Count == 0 ? Empty : new ProjectStackingRules(rules);

    /// <summary>The id of the custom rule on a line.</summary>
    public static string GetId(int line) => IdPrefix + line;
}
