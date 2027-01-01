using System.Collections.Concurrent;
using System.Text;
using Exceptionless.Core.Extensions;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// How platform-aware stacking uses the legacy User Namespaces and Common Methods settings. User Namespaces keeps
/// applying, after the built-in rules: frames in those namespaces are the app's code, and frames in any other namespace
/// are library code. Common Methods becomes a stacking rule when a project upgrades. Legacy stacking, and the carry-over
/// of a stack's status after an upgrade, still read both settings.
/// </summary>
public static class LegacyStackingSettings
{
    /// <summary>The id the rule that marks frames in the User Namespaces as the app's code reports when it matches.</summary>
    public const string AppNamespacesRuleId = "setting:user-namespaces";

    /// <summary>The id the rule that marks frames in any other namespace as library code reports when it matches.</summary>
    public const string OtherNamespacesRuleId = "setting:other-namespaces";

    /// <summary>
    /// How much of the User Namespaces setting is used, up to the last whole namespace. Every frame is compared with every one.
    /// </summary>
    public const int MaximumNamespacesLength = 10_000;

    private const int MaximumCachedNamespaces = 1_000;
    private static readonly ConcurrentDictionary<string, ProjectStackingRules> _namespaceRules = new(StringComparer.Ordinal);

    /// <summary>
    /// The rule the Common Methods setting becomes when a project upgrades, or null when it isn't set. Frames whose name
    /// contains one of the methods are library code.
    /// </summary>
    public static string? ToRules(string? commonMethods)
    {
        string[] methods = commonMethods?.SplitAndTrim([',']).Where(m => m.Length > 0).Distinct().ToArray() ?? [];
        if (methods.Length == 0)
            return null;

        var sb = new StringBuilder();
        sb.AppendLine("# From the Common Methods setting: frames whose name contains one of these are library code.");
        sb.Append("function:").AppendJoin(',', methods.Select(m => Quote($"*{m}*"))).Append(" -> library");
        return sb.ToString();
    }

    /// <summary>The project's rules after an upgrade to platform-aware stacking: the converted Common Methods, then its own rules.</summary>
    public static string? GetRulesAfterUpgrade(string? commonMethods, string? rules)
    {
        string? converted = ToRules(commonMethods);
        if (converted is null)
            return rules;

        return String.IsNullOrWhiteSpace(rules) ? converted : $"{converted}\n\n{rules.Trim()}";
    }

    /// <summary>
    /// The rules the User Namespaces setting applies after the built-in rules, so built-in rules (such as EF Core's
    /// SaveChanges) keep improving for frames in the app's namespaces. As in legacy stacking, a frame matches when its
    /// namespace starts with one of them: <c>Contoso</c> covers <c>Contoso.Web</c> and <c>ContosoShared</c>, and
    /// <c>Contoso.</c> only the first. Empty when the setting isn't set.
    /// </summary>
    public static ProjectStackingRules GetNamespaceRules(string? userNamespaces)
    {
        if (String.IsNullOrWhiteSpace(userNamespaces))
            return ProjectStackingRules.Empty;

        if (userNamespaces.Length > MaximumNamespacesLength)
        {
            int end = userNamespaces.LastIndexOf(',', MaximumNamespacesLength);
            if (end <= 0)
                return ProjectStackingRules.Empty;

            userNamespaces = userNamespaces[..end];
        }

        if (_namespaceRules.TryGetValue(userNamespaces, out var cached))
            return cached;

        if (_namespaceRules.Count >= MaximumCachedNamespaces)
        {
            foreach (string key in _namespaceRules.Keys)
            {
                _namespaceRules.TryRemove(key, out _);
                break;
            }
        }

        return _namespaceRules.GetOrAdd(userNamespaces, static setting =>
        {
            string[] namespaces = setting.SplitAndTrim([',']).Select(ToPattern).Where(n => n.Length is > 0 and <= StackingRuleParser.MaximumValueLength).Distinct().ToArray();
            if (namespaces.Length == 0)
                return ProjectStackingRules.Empty;

            string text = $"namespace:{String.Join(',', namespaces.Select(Quote))} -> app\nnamespace:* -> library";
            var rules = StackingRuleParser.Parse(text, static (line, _, _) => line == 1 ? AppNamespacesRuleId : OtherNamespacesRuleId, []);
            return rules.Count == 2 ? ProjectStackingRules.Create(rules.Select(r => r.Rule).ToList()) : ProjectStackingRules.Empty;
        });
    }

    private static string ToPattern(string value)
    {
        string trimmed = value.TrimEnd('.', '\\', '/');
        return trimmed.Length == 0 || trimmed.Length < value.Length || trimmed.EndsWith('*') ? trimmed : trimmed + "*";
    }

    private static string Quote(string value)
        => value.Any(c => Char.IsWhiteSpace(c) || c is ',' or '"') || value.Contains("->", StringComparison.Ordinal) ? $"\"{value.Replace("\"", "\\\"")}\"" : value;
}
