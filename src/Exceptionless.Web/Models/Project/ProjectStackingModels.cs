namespace Exceptionless.Web.Models;

public record ProjectStackingSettings
{
    /// <summary>
    /// The stacking version the project groups events with.
    /// </summary>
    public int Version { get; init; }

    /// <summary>
    /// The newest stacking version.
    /// </summary>
    public int LatestVersion { get; init; }

    /// <summary>
    /// When the stacking version last changed, if it ever did.
    /// </summary>
    public DateTime? VersionChangedUtc { get; init; }

    /// <summary>
    /// Until when new stacks don't send new-error notifications, after a recent version change. Null otherwise.
    /// </summary>
    public DateTime? NotificationsHeldUntilUtc { get; init; }

    /// <summary>
    /// The project's own stacking rules, one per line. They apply to platform-aware stacking, before the built-in rules.
    /// </summary>
    public string? Rules { get; init; }

    /// <summary>
    /// The built-in rule sets and rules the project turned off, as saved: a set's id, or a rule's <c>id@revision</c>.
    /// The rule changed since when its revision differs, or its id is in <see cref="RenamedRules"/>.
    /// </summary>
    public IReadOnlyList<string> DisabledRules { get; init; } = [];

    /// <summary>
    /// The built-in rules platform-aware stacking applies after the project's own, by platform and framework. They
    /// improve over time, and the project picks up every change to a rule it hasn't turned off or overridden.
    /// </summary>
    public IReadOnlyList<StackingRuleSetInfo> RuleSets { get; init; } = [];

    /// <summary>
    /// Built-in rule ids that were renamed or moved, mapped to the rule's current id, or to null for a rule that was
    /// removed. A turned off or overridden rule whose saved id is here changed since the project saved it.
    /// </summary>
    public IReadOnlyDictionary<string, string?> RenamedRules { get; init; } = new Dictionary<string, string?>();

    /// <summary>
    /// The platforms of the project's recent errors, most common first. Empty when it has none.
    /// </summary>
    public IReadOnlyList<string> Platforms { get; init; } = [];

    /// <summary>
    /// The rule an upgrade to platform-aware stacking adds to the project's rules, converted from its Common Methods
    /// setting. Null when there is nothing to convert. User Namespaces keeps applying, after the built-in rules.
    /// </summary>
    public string? UpgradeRules { get; init; }

    /// <summary>
    /// All stacking versions. A project can only upgrade to a newer one.
    /// </summary>
    public IReadOnlyList<StackingVersionInfo> Versions { get; init; } = [];
}

public record StackingVersionInfo
{
    public int Version { get; init; }
    public string Name { get; init; } = null!;
    public string Description { get; init; } = null!;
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
    /// The rule's id, such as <c>dotnet/efcore:library-save-changes</c>. It stays the same when the rule changes; when
    /// the rule is renamed or moved, <see cref="ProjectStackingSettings.RenamedRules"/> maps the old id to the new one.
    /// </summary>
    public string Id { get; init; } = null!;

    /// <summary>
    /// A hash of the rule's text, which changes whenever the rule does. Save <c>id@revision</c> to turn the rule off or
    /// override it, so a later change can be pointed out.
    /// </summary>
    public string Revision { get; init; } = null!;

    /// <summary>The rule, in the same syntax as the project's own rules.</summary>
    public string Text { get; init; } = null!;

    /// <summary>Why the rule exists.</summary>
    public string? Comment { get; init; }
}

public record TestStackingRules
{
    /// <summary>The draft rules to test, one per line.</summary>
    public string? Rules { get; init; }

    /// <summary>The draft built-in rule sets and rules to turn off: set ids, and rule ids or <c>id@revision</c>.</summary>
    public IReadOnlyList<string>? DisabledRules { get; init; }
}

public record UpdateProjectStackingSettings
{
    /// <summary>
    /// The stacking version to use. Omit to keep the current version; only an upgrade is allowed.
    /// </summary>
    public int? Version { get; init; }

    /// <summary>
    /// The project's stacking rules, one per line. Omit to keep the current rules; send an empty string to remove them.
    /// </summary>
    public string? Rules { get; init; }

    /// <summary>
    /// The built-in rule sets and rules to turn off: set ids, and rule ids or <c>id@revision</c>. Omit to keep the current
    /// list; send an empty list to turn every built-in rule on.
    /// </summary>
    public IReadOnlyList<string>? DisabledRules { get; init; }
}
