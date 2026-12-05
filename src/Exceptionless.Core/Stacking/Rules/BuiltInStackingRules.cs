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

public static class BuiltInStackingRules
{
    private const string ResourcePrefix = "stacking-rules/";

    private static readonly Lazy<IReadOnlyList<StackingRuleSet>> _all = new(Load);

    /// <summary>Every built-in rule set: each platform's framework sets by name, then its base set.</summary>
    public static IReadOnlyList<StackingRuleSet> All => _all.Value;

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

        var parsed = StackingRuleParser.Parse(text, (_, normalized) => $"{id}:{StackingRuleParser.Hash(normalized)}", errors);
        foreach (var duplicate in parsed.GroupBy(p => p.Rule.Id).Where(g => g.Count() > 1))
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

    private static IReadOnlyList<StackingRuleSet> Load()
    {
        var assembly = typeof(BuiltInStackingRules).Assembly;
        var sets = new List<StackingRuleSet>();
        foreach (string resource in assembly.GetManifestResourceNames())
        {
            string path = resource.Replace('\\', '/');
            if (!path.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !path.EndsWith(".rules", StringComparison.Ordinal))
                continue;

            string[] parts = path[ResourcePrefix.Length..^".rules".Length].Split('/');
            if (parts.Length != 2)
                continue;

            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var errors = new List<string>();
            var set = Parse(parts[0], parts[1], reader.ReadToEnd().Replace("\r\n", "\n"), errors);
            if (errors.Count > 0)
                throw new InvalidOperationException($"The built-in stacking rules in {path} are not valid: {String.Join(" ", errors)}");

            sets.Add(set);
        }

        return sets
            .OrderBy(s => s.Platform, StringComparer.Ordinal)
            .ThenBy(s => s.Name == StackingRuleSet.BaseName ? 1 : 0)
            .ThenBy(s => s.Name, StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>
/// The rules that apply to one platform's errors, in order: the project's own rules, then the enabled built-in rules.
/// The first matching rule wins, except that every code rule adds its own key.
/// </summary>
internal sealed class CompiledStackingRules
{
    public CompiledStackingRules(IReadOnlyList<StackingRule> custom, IEnumerable<StackingRule> builtIn)
    {
        var all = custom.Concat(builtIn).ToList();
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
