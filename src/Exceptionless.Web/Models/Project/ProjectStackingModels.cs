namespace Exceptionless.Web.Models;

public record ProjectStackingSettings
{
    /// <summary>
    /// The project's own stacking rules, one per line. They apply before the built-in rules.
    /// </summary>
    public string? Rules { get; init; }

    /// <summary>
    /// The built-in rule sets and rules the project turned off, by id.
    /// </summary>
    public IReadOnlyList<string> DisabledRules { get; init; } = [];

    /// <summary>
    /// The built-in rules that apply after the project's own, by platform and framework. They
    /// improve over time, and the project picks up every change to a rule it hasn't turned off.
    /// </summary>
    public IReadOnlyList<StackingRuleSetInfo> RuleSets { get; init; } = [];

    /// <summary>
    /// The platforms of the project's recent errors, most common first. Empty when it has none.
    /// </summary>
    public IReadOnlyList<string> Platforms { get; init; } = [];

    /// <summary>
    /// If true, Exie compares the project's error stacks about once a day and suggests duplicates that the rules miss.
    /// </summary>
    public bool AssistantDuplicatesEnabled { get; init; }
}

public record StackingRuleSetInfo
{
    /// <summary>The rule set's id, such as <c>dotnet/efcore</c>. Add it to the disabled rules to turn off every rule in the set.</summary>
    public string Id { get; init; } = null!;

    /// <summary>The platform the rules apply to, such as <c>dotnet</c>.</summary>
    public string Platform { get; init; } = null!;

    /// <summary>The set's name. A platform's own rules are named <c>base</c>.</summary>
    public string Name { get; init; } = null!;

    public string Title { get; init; } = null!;
    public string? Description { get; init; }
    public IReadOnlyList<StackingRuleInfo> Rules { get; init; } = [];
}

public record StackingRuleInfo
{
    /// <summary>
    /// The rule's id, such as <c>dotnet/efcore:library-save-changes</c>. It stays the same when the rule changes.
    /// </summary>
    public string Id { get; init; } = null!;

    /// <summary>The rule, in the same syntax as the project's own rules.</summary>
    public string Text { get; init; } = null!;

    /// <summary>Why the rule exists.</summary>
    public string? Comment { get; init; }
}

public record TestStackingRules
{
    /// <summary>The draft rules to test, one per line.</summary>
    public string? Rules { get; init; }

    /// <summary>The draft built-in rule sets and rules to turn off, by id.</summary>
    public IReadOnlyList<string>? DisabledRules { get; init; }
}

public record UpdateProjectStackingSettings
{
    /// <summary>
    /// The project's stacking rules, one per line. Omit to keep the current rules; send an empty string to remove them.
    /// </summary>
    public string? Rules { get; init; }

    /// <summary>
    /// The built-in rule sets and rules to turn off, by id. Omit to keep the current
    /// list; send an empty list to turn every built-in rule on.
    /// </summary>
    public IReadOnlyList<string>? DisabledRules { get; init; }

    /// <summary>
    /// Turns Exie's duplicate suggestions on or off. Omit to keep the current setting. Turning them on needs a plan with Exie.
    /// </summary>
    public bool? AssistantDuplicatesEnabled { get; init; }
}
