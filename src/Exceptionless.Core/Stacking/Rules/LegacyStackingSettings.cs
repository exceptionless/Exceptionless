using System.Text;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Stacking.Platforms.DotNet;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// Turns the legacy User Namespaces and Common Methods settings into stacking rules, which platform-aware stacking
/// uses instead. The settings themselves are kept: legacy stacking, and the carry-over of a stack's status after an
/// upgrade, still read them.
/// </summary>
public static class LegacyStackingSettings
{
    /// <summary>
    /// Rules that stack like the settings did, or null when neither is set. Common methods come first, as they did;
    /// while Common Methods was empty, the built-in common methods (such as EF Core's SaveChanges) applied, so they are
    /// copied ahead of the namespace rules that would otherwise claim them.
    /// </summary>
    public static string? ToRules(string? userNamespaces, string? commonMethods, IEnumerable<StackingRuleSet> builtInRuleSets)
    {
        string[] namespaces = userNamespaces?.SplitAndTrim([',']).Select(n => n.TrimEnd('.', '\\', '/')).Where(n => n.Length > 0).Distinct().ToArray() ?? [];
        string[] methods = commonMethods?.SplitAndTrim([',']).Where(m => m.Length > 0).Distinct().ToArray() ?? [];
        if (namespaces.Length == 0 && methods.Length == 0)
            return null;

        var sb = new StringBuilder();
        if (methods.Length > 0)
        {
            sb.AppendLine("# From the Common Methods setting: frames whose name contains one of these are library code.");
            sb.Append("function:").AppendJoin(',', methods.Select(m => Quote($"*{m}*"))).AppendLine(" -> library");
        }
        else if (namespaces.Length > 0)
        {
            // The settings only ever applied to .NET, so only .NET's built-in common methods are copied.
            var builtInCommonMethods = builtInRuleSets.Where(s => String.Equals(s.Platform, DotNetPlatform.PlatformName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => s.Rules).Where(IsCommonMethodRule).Select(r => r.Text).Distinct().ToList();
            if (builtInCommonMethods.Count > 0)
            {
                sb.AppendLine("# Built-in rules for methods every caller goes through, kept ahead of the namespace rules below.");
                foreach (string rule in builtInCommonMethods)
                    sb.AppendLine(rule);
            }
        }

        if (namespaces.Length > 0)
        {
            if (sb.Length > 0)
                sb.AppendLine();

            sb.AppendLine("# From the User Namespaces setting: frames in these namespaces are your code, and frames in any other namespace are library code.");
            sb.Append("namespace:").AppendJoin(',', namespaces.Select(Quote)).AppendLine(" -> app");
            sb.AppendLine("namespace:* -> library");
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>The project's rules after an upgrade to platform-aware stacking: the converted settings, then its own rules.</summary>
    public static string? GetRulesAfterUpgrade(string? userNamespaces, string? commonMethods, string? rules, IEnumerable<StackingRuleSet> builtInRuleSets)
    {
        string? converted = ToRules(userNamespaces, commonMethods, builtInRuleSets);
        if (converted is null)
            return rules;

        return String.IsNullOrWhiteSpace(rules) ? converted : $"{converted}\n\n{rules.Trim()}";
    }

    /// <summary>A library rule on method names alone, matching the method wherever it's declared.</summary>
    private static bool IsCommonMethodRule(StackingRule rule)
        => rule is { Action: StackingRuleAction.Library, Function: not null, Namespace: null, Path: null, File: null }
            && rule.Function.Values.All(v => v.StartsWith('*'));

    private static string Quote(string value)
        => value.Any(c => Char.IsWhiteSpace(c) || c is ',' or '"') ? $"\"{value.Replace("\"", "\\\"")}\"" : value;
}
