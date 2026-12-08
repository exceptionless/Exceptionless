namespace Exceptionless.Web.Models;

public record ProjectStackingSettings
{
    /// <summary>
    /// The stacking version the project groups events with.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// The newest stacking version.
    /// </summary>
    public int LatestVersion { get; set; }

    /// <summary>
    /// When the stacking version last changed, if it ever did.
    /// </summary>
    public DateTime? VersionChangedUtc { get; set; }

    /// <summary>
    /// Until when new stacks don't send new-error notifications, after a recent version change. Null otherwise.
    /// </summary>
    public DateTime? NotificationsHeldUntilUtc { get; set; }

    /// <summary>
    /// The project's own stacking rules, one per line. They apply to platform-aware stacking, before the built-in rules.
    /// </summary>
    public string? Rules { get; set; }

    /// <summary>
    /// The ids of the built-in rule sets and rules the project turned off, as saved. An id from before a rule changed
    /// is listed in <see cref="RenamedRules"/>.
    /// </summary>
    public List<string> DisabledRules { get; set; } = [];

    /// <summary>
    /// The built-in rules platform-aware stacking applies after the project's own, by platform and framework. They
    /// improve over time, and the project picks up every change to a rule it hasn't turned off or overridden.
    /// </summary>
    public List<StackingRuleSetInfo> RuleSets { get; set; } = [];

    /// <summary>
    /// Built-in rule ids that changed, mapped to the rule's current id, or to null for a rule that was removed. A turned
    /// off or overridden rule whose saved id is here changed since the project saved it.
    /// </summary>
    public Dictionary<string, string?> RenamedRules { get; set; } = [];

    /// <summary>
    /// The platforms of the project's recent errors, most common first. Empty when it has none.
    /// </summary>
    public List<string> Platforms { get; set; } = [];

    /// <summary>
    /// The rules an upgrade to platform-aware stacking adds to the project's rules, converted from its User Namespaces
    /// and Common Methods settings. Null when there is nothing to convert.
    /// </summary>
    public string? UpgradeRules { get; set; }

    /// <summary>
    /// All stacking versions. A project can only upgrade to a newer one.
    /// </summary>
    public List<StackingVersionInfo> Versions { get; set; } = [];
}

public record StackingVersionInfo
{
    public int Version { get; set; }
    public string Name { get; set; } = null!;
    public string Description { get; set; } = null!;
}

public record StackingRuleSetInfo
{
    /// <summary>The rule set's id, such as <c>dotnet/efcore</c>. Add it to the disabled rules to turn off every rule in the set.</summary>
    public string Id { get; set; } = null!;

    /// <summary>The platform the rules apply to, such as <c>dotnet</c>.</summary>
    public string Platform { get; set; } = null!;

    /// <summary>The set's name. A platform's own rules are named <c>base</c>.</summary>
    public string Name { get; set; } = null!;

    public string Title { get; set; } = null!;
    public string? Description { get; set; }
    public List<StackingRuleInfo> Rules { get; set; } = [];
}

public record StackingRuleInfo
{
    /// <summary>
    /// The rule's id. It changes when the rule's text does, and <see cref="ProjectStackingSettings.RenamedRules"/> maps
    /// the old id to the new one.
    /// </summary>
    public string Id { get; set; } = null!;

    /// <summary>The rule, in the same syntax as the project's own rules.</summary>
    public string Text { get; set; } = null!;

    /// <summary>Why the rule exists.</summary>
    public string? Comment { get; set; }
}

public record TestStackingRules
{
    /// <summary>The draft rules to test, one per line.</summary>
    public string? Rules { get; set; }

    /// <summary>The draft ids of built-in rule sets and rules to turn off.</summary>
    public List<string>? DisabledRules { get; set; }
}

public record UpdateProjectStackingSettings
{
    /// <summary>
    /// The stacking version to use. Omit to keep the current version; only an upgrade is allowed.
    /// </summary>
    public int? Version { get; set; }

    /// <summary>
    /// The project's stacking rules, one per line. Omit to keep the current rules; send an empty string to remove them.
    /// </summary>
    public string? Rules { get; set; }

    /// <summary>
    /// The ids of the built-in rule sets and rules to turn off. Omit to keep the current list; send an empty list to turn every built-in rule on.
    /// </summary>
    public List<string>? DisabledRules { get; set; }
}
