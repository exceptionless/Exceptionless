using System.Collections.Concurrent;
using Exceptionless.Core.Extensions;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// Applies the User Namespaces and Common Methods settings, which older projects have, as stacking rules after the built-in
/// ones: frames whose name contains a common method are library code, frames in the user namespaces are the app's code, and
/// frames in any other namespace are library code.
/// </summary>
public static class LegacyStackingSettings
{
    /// <summary>The id the rule that marks the Common Methods as library code reports when it matches.</summary>
    public const string CommonMethodsRuleId = "setting:common-methods";

    /// <summary>The id the rule that marks frames in the User Namespaces as the app's code reports when it matches.</summary>
    public const string AppNamespacesRuleId = "setting:user-namespaces";

    /// <summary>The id the rule that marks frames in any other namespace as library code reports when it matches.</summary>
    public const string OtherNamespacesRuleId = "setting:other-namespaces";

    /// <summary>
    /// How much of each setting is used, up to its last whole value. Every frame is compared with every one.
    /// </summary>
    public const int MaximumLength = 10_000;

    private const int MaximumCachedRules = 1_000;
    private static readonly ConcurrentDictionary<(string? UserNamespaces, string? CommonMethods), ProjectStackingRules> _rules = new();

    /// <summary>
    /// The rules the settings apply after the built-in rules, so built-in rules (such as EF Core's SaveChanges) keep improving
    /// for frames in the app's namespaces. As in legacy stacking, a frame matches when its namespace starts with one of the
    /// user namespaces: <c>Contoso</c> covers <c>Contoso.Web</c> and <c>ContosoShared</c>, and <c>Contoso.</c> only the
    /// first. Empty when neither is set.
    /// </summary>
    public static ProjectStackingRules GetRules(string? userNamespaces, string? commonMethods)
    {
        var key = (Limit(userNamespaces), Limit(commonMethods));
        if (key is (null, null))
            return ProjectStackingRules.Empty;

        if (_rules.TryGetValue(key, out var cached))
            return cached;

        if (_rules.Count >= MaximumCachedRules)
        {
            foreach (var oldKey in _rules.Keys)
            {
                _rules.TryRemove(oldKey, out _);
                break;
            }
        }

        return _rules.GetOrAdd(key, static settings =>
        {
            var lines = new List<string>(3);
            var ids = new List<string>(3);
            string[] methods = GetPatterns(settings.CommonMethods, static method => $"*{method}*");
            if (methods.Length > 0)
            {
                lines.Add($"function:{String.Join(',', methods)} -> library");
                ids.Add(CommonMethodsRuleId);
            }

            string[] namespaces = GetPatterns(settings.UserNamespaces, ToPattern);
            if (namespaces.Length > 0)
            {
                lines.Add($"namespace:{String.Join(',', namespaces)} -> app");
                ids.Add(AppNamespacesRuleId);
                lines.Add("namespace:* -> library");
                ids.Add(OtherNamespacesRuleId);
            }

            if (lines.Count == 0)
                return ProjectStackingRules.Empty;

            var rules = StackingRuleParser.Parse(String.Join('\n', lines), (line, _, _) => ids[line - 1], []);
            return rules.Count == lines.Count ? ProjectStackingRules.Create(rules.Select(r => r.Rule).ToList()) : ProjectStackingRules.Empty;
        });
    }

    private static string? Limit(string? setting)
    {
        if (String.IsNullOrWhiteSpace(setting))
            return null;

        if (setting.Length <= MaximumLength)
            return setting;

        int end = setting.LastIndexOf(',', MaximumLength);
        return end > 0 ? setting[..end] : null;
    }

    private static string[] GetPatterns(string? setting, Func<string, string> toPattern)
        => setting?.SplitAndTrim([',']).Where(v => v.Length > 0).Select(toPattern).Where(p => p.Length is > 0 and <= StackingRuleParser.MaximumValueLength).Distinct().Select(Quote).ToArray() ?? [];

    private static string ToPattern(string value)
    {
        string trimmed = value.TrimEnd('.', '\\', '/');
        return trimmed.Length == 0 || trimmed.Length < value.Length || trimmed.EndsWith('*') ? trimmed : trimmed + "*";
    }

    private static string Quote(string value)
        => value.Any(c => Char.IsWhiteSpace(c) || c is ',' or '"') || value.Contains("->", StringComparison.Ordinal) ? $"\"{value.Replace("\"", "\\\"")}\"" : value;
}
