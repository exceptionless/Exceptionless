namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// A named group of built-in rules for one framework or library family on one platform, from a <c>.rules</c> file
/// under <c>Stacking/Rules/BuiltIn/&lt;platform&gt;</c>. The file starts with comment lines: its title, then its
/// description. A project can turn off a whole set or any rule in it.
/// </summary>
public sealed record StackingRuleSet
{
    /// <summary>The name a platform's own rules use. They come after its framework rule sets.</summary>
    public const string BaseName = "base";

    /// <summary><c>platform/name</c>, such as <c>dotnet/efcore</c>.</summary>
    public required string Id { get; init; }

    public required string Platform { get; init; }

    /// <summary>The file name, such as <c>efcore</c>.</summary>
    public required string Name { get; init; }

    /// <summary>A display name, such as <c>Entity Framework Core</c>.</summary>
    public required string Title { get; init; }

    public string? Description { get; init; }

    public required IReadOnlyList<StackingRule> Rules { get; init; }
}

/// <summary>
/// The built-in rules, which ship with Exceptionless and improve over time. Projects reference them only by id (to turn
/// one off or override it), so every project picks up a change to a rule it hasn't touched.
/// </summary>
/// <remarks>
/// A rule's id is <c>platform/set:name</c>, from the <c># id name</c> line above it, and stays the same when the rule's
/// text changes; its revision (a hash of the text) changes instead. A project saves <c>id@revision</c>, so it keeps its
/// choice and can be told the rule changed. When a rule moves, is renamed or is removed, <c>renamed.txt</c> maps its old
/// id to the new one (or to <c>removed</c>). A test fails when an id disappears without an entry.
/// <para>
/// A change to a released rule can move errors to new stacks. To let those take over the status of the old ones, copy the
/// released version of each changed file to the same path under <c>Stacking/Rules/BuiltInPrevious</c>, and remove the copies
/// from the release before. For a new rule set, add a file with only its title. The copies have no expiry, because
/// self-hosted servers can update long after a release.
/// </para>
/// </remarks>
public static class BuiltInStackingRules
{
    private const string ResourcePrefix = "stacking-rules/";
    private const string PreviousResourcePrefix = "stacking-rules-previous/";
    private const string RenamedResource = ResourcePrefix + "renamed.txt";

    /// <summary>The target in <c>renamed.txt</c> for a rule that no longer exists.</summary>
    public const string Removed = "removed";

    private static readonly Lazy<IReadOnlyList<StackingRuleSet>> _all = new(() => Sort(Load(ResourcePrefix)));
    private static readonly Lazy<IReadOnlyList<StackingRuleSet>> _previous = new(() => ApplyPrevious(All, Load(PreviousResourcePrefix)));
    private static readonly Lazy<IReadOnlyDictionary<string, string?>> _renamed = new(LoadRenamed);

    /// <summary>Every built-in rule set: each platform's framework sets by name, then its base set.</summary>
    public static IReadOnlyList<StackingRuleSet> All => _all.Value;

    /// <summary>Every built-in rule set as it was before its last released change. Empty when no rule set changed.</summary>
    public static IReadOnlyList<StackingRuleSet> Previous => _previous.Value;

    /// <summary>
    /// Ids of built-in rules and rule sets that changed, mapped to their current id, or to null for one that was removed.
    /// Chains are followed, so every entry maps straight to a current id.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> Renamed => _renamed.Value;

    /// <summary>
    /// Parses <c>renamed.txt</c>: one <c>old-id -&gt; new-id</c> (or <c>-&gt; removed</c>) per line, with <c>#</c> comments.
    /// Chains (a -&gt; b, b -&gt; c) resolve to the last id.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> ParseRenamed(string text, List<string> errors)
    {
        var direct = new Dictionary<string, string?>(StringComparer.Ordinal);
        int lineNumber = 0;
        foreach (string rawLine in text.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            string[] parts = line.Split("->", 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0 || parts[0].Contains(' ') || parts[1].Contains(' '))
            {
                errors.Add($"Line {lineNumber}: write each change as old-id -> new-id, or old-id -> {Removed}.");
                continue;
            }

            if (!direct.TryAdd(parts[0], String.Equals(parts[1], Removed, StringComparison.Ordinal) ? null : parts[1]))
                errors.Add($"Line {lineNumber}: {parts[0]} is already renamed.");
        }

        var resolved = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (string id in direct.Keys)
        {
            string? current = id;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (current is not null && direct.TryGetValue(current, out string? next))
            {
                if (!seen.Add(current))
                {
                    errors.Add($"{id} is renamed in a loop.");
                    break;
                }

                current = next;
            }

            resolved[id] = current;
        }

        return resolved;
    }

    /// <summary>Parses one rule set file. Built-in rules must parse; tests check every file.</summary>
    public static StackingRuleSet Parse(string platform, string name, string text, List<string> errors)
    {
        string id = $"{platform}/{name}";
        var header = new List<string>();

        // The header ends at the first line that isn't a comment, which must be blank so the header isn't read as the
        // first rule's comment.
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('#'))
            {
                if (line.Length > 0)
                    errors.Add($"Line {header.Count + 1}: put a blank line between the title and description comments and the first rule.");
                break;
            }

            header.Add(line.TrimStart('#').Trim());
        }

        var parsed = StackingRuleParser.Parse(text, (_, _, name) => $"{id}:{name}", errors, isBuiltIn: true);
        foreach (var duplicate in parsed.GroupBy(p => p.Rule.Id).Where(g => g.Count() > 1))
            errors.Add($"Line {duplicate.Last().Line}: the rule's id is already used on line {duplicate.First().Line}.");
        foreach (var duplicate in parsed.GroupBy(p => p.Rule.Text).Where(g => g.Count() > 1))
            errors.Add($"Line {duplicate.Last().Line}: the rule repeats line {duplicate.First().Line}.");

        return new StackingRuleSet
        {
            Id = id,
            Platform = platform,
            Name = name,
            Title = header.Count > 0 ? header[0] : name,
            Description = header.Count > 1 ? String.Join(' ', header.Skip(1)) : null,
            Rules = parsed.Select(p => p.Rule).ToList()
        };
    }

    /// <summary>The current rule sets, with the ones that changed replaced by their previous version. Empty when none changed.</summary>
    internal static IReadOnlyList<StackingRuleSet> ApplyPrevious(IReadOnlyList<StackingRuleSet> current, IReadOnlyList<StackingRuleSet> previous)
    {
        if (previous.Count == 0)
            return [];

        var changedIds = previous.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        return Sort(current.Where(s => !changedIds.Contains(s.Id)).Concat(previous));
    }

    private static IReadOnlyList<StackingRuleSet> Sort(IEnumerable<StackingRuleSet> sets) => sets
        .OrderBy(s => s.Platform, StringComparer.Ordinal)
        .ThenBy(s => String.Equals(s.Name, StackingRuleSet.BaseName, StringComparison.Ordinal) ? 1 : 0)
        .ThenBy(s => s.Name, StringComparer.Ordinal)
        .ToList();

    private static IReadOnlyList<StackingRuleSet> Load(string prefix)
    {
        var assembly = typeof(BuiltInStackingRules).Assembly;
        var sets = new List<StackingRuleSet>();
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            string path = resource.Replace('\\', '/');
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(".rules", StringComparison.Ordinal))
                continue;

            var (platform, name) = ParseResourcePath(path, prefix);
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var errors = new List<string>();
            var set = Parse(platform, name, reader.ReadToEnd().Replace("\r\n", "\n"), errors);
            if (errors.Count > 0)
                throw new InvalidOperationException($"The built-in stacking rules in {path} are not valid: {String.Join(" ", errors)}");

            sets.Add(set);
        }

        return sets;
    }

    /// <summary>
    /// The platform and set name of a rule set file, <c>stacking-rules/platform/name.rules</c>. Throws for any other
    /// path, so a misplaced file fails at startup instead of its rules silently not applying.
    /// </summary>
    internal static (string Platform, string Name) ParseResourcePath(string path, string prefix = ResourcePrefix)
    {
        string[] parts = path[prefix.Length..^".rules".Length].Split('/');
        if (parts.Length != 2 || !parts.All(StackingRuleParser.IsValidName))
            throw new InvalidOperationException($"The built-in stacking rules in {path} must be at Stacking/Rules/BuiltIn/<platform>/<name>.rules, named with lowercase letters, digits and dashes.");

        return (parts[0], parts[1]);
    }

    private static IReadOnlyDictionary<string, string?> LoadRenamed()
    {
        using var stream = typeof(BuiltInStackingRules).Assembly.GetManifestResourceStream(RenamedResource);
        if (stream is null)
            return new Dictionary<string, string?>(StringComparer.Ordinal);

        using var reader = new StreamReader(stream);
        var errors = new List<string>();
        var renamed = ParseRenamed(reader.ReadToEnd().Replace("\r\n", "\n"), errors);
        if (errors.Count > 0)
            throw new InvalidOperationException($"The built-in stacking rule renames in renamed.txt are not valid: {String.Join(" ", errors)}");

        return renamed;
    }
}

/// <summary>
/// The rules that apply to one platform's errors, in order: the project's own rules, the enabled built-in rules, then
/// the rules from the project's User Namespaces setting. The first matching rule wins, except that every code rule adds
/// its own key.
/// </summary>
internal sealed class CompiledStackingRules
{
    public CompiledStackingRules(IReadOnlyList<StackingRule> custom, IEnumerable<StackingRule> builtIn, IReadOnlyList<StackingRule>? namespaces = null)
    {
        var all = custom.Concat(builtIn).Concat(namespaces ?? []).ToList();
        FrameRules = all.Where(r => r.IsFrameRule).ToArray();
        CustomFrameRuleCount = custom.Count(r => r.IsFrameRule);
        UnwrapRules = all.Where(r => r.Action == StackingRuleAction.Unwrap).ToArray();
        UseWrapperRules = all.Where(r => r.Action == StackingRuleAction.UseWrapper).ToArray();
        IncludeMessageRules = all.Where(r => r.Action == StackingRuleAction.IncludeMessage).ToArray();
        CodeRules = all.Where(r => r.Action == StackingRuleAction.Code).ToArray();
        MessageRules = all.Where(r => r.Action == StackingRuleAction.Message).ToArray();
        ComponentRules = all.Where(r => r.Action == StackingRuleAction.Component).ToArray();
        GroupingRules = all.Where(r => r.Action is StackingRuleAction.Group or StackingRuleAction.Split).ToArray();
        ParameterizeRules = all.Where(r => r.Action == StackingRuleAction.Parameterize).ToArray();
    }

    public StackingRule[] FrameRules { get; }

    /// <summary>How many of <see cref="FrameRules"/> are the project's own; frames a platform skips are checked after them.</summary>
    public int CustomFrameRuleCount { get; }

    public StackingRule[] UnwrapRules { get; }
    public StackingRule[] UseWrapperRules { get; }
    public StackingRule[] IncludeMessageRules { get; }
    public StackingRule[] CodeRules { get; }
    public StackingRule[] MessageRules { get; }
    public StackingRule[] ComponentRules { get; }
    public StackingRule[] GroupingRules { get; }
    public StackingRule[] ParameterizeRules { get; }
}
