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
    private const int MaximumCompiledPerRules = 32;

    private static readonly ConcurrentDictionary<string, Lazy<ProjectStackingRules>> _cache = new(StringComparer.Ordinal);

    public static readonly ProjectStackingRules Empty = new([]);

    private readonly ConcurrentDictionary<(string Platform, string Disabled), CompiledStackingRules> _compiled = new();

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

        var parsed = StackingRuleParser.Parse(text, static (line, _) => GetId(line), problems);
        if (parsed.Count > MaximumRules)
        {
            problems.Add($"Line {parsed[MaximumRules].Line}: a project can have at most {MaximumRules} stacking rules.");
            parsed.RemoveRange(MaximumRules, parsed.Count - MaximumRules);
        }

        return parsed.Count == 0 ? Empty : new ProjectStackingRules(parsed.Select(p => p.Rule).ToList());
    }

    /// <summary>The id of the custom rule on a line.</summary>
    public static string GetId(int line) => IdPrefix + line;

    /// <summary>These rules followed by the platform's enabled built-in rules, compiled once per platform and turned-off set.</summary>
    internal CompiledStackingRules GetCompiled(string platform, string disabledKey, Func<CompiledStackingRules> create)
    {
        if (_compiled.TryGetValue((platform, disabledKey), out var compiled))
            return compiled;

        if (_compiled.Count >= MaximumCompiledPerRules)
            _compiled.Clear();

        return _compiled.GetOrAdd((platform, disabledKey), _ => create());
    }
}
