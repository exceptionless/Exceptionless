using Exceptionless.Core.Stacking;
using Exceptionless.DateTimeExtensions;

namespace Exceptionless.Core.Models;

/// <summary>Stacking settings a project used until they were changed.</summary>
public record PreviousStackingSettings
{
    /// <summary>How long errors that didn't happen since a change still find their stack with the settings from before it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(90);

    /// <summary>Every event computes a signature with each of them.</summary>
    public const int MaximumCount = 3;

    /// <summary>Settings used for less than this aren't kept, so trying out rules doesn't push out the ones the stacks come from.</summary>
    private static readonly TimeSpan _minimumUse = TimeSpan.FromHours(1);

    public string? Rules { get; init; }
    public List<string>? DisabledRules { get; init; }
    public string? UserNamespaces { get; init; }
    public string? CommonMethods { get; init; }
    public DateTime ChangedUtc { get; init; }

    /// <summary>The project's list after a change from the settings, newest first.</summary>
    public static List<PreviousStackingSettings> Add(IReadOnlyCollection<PreviousStackingSettings>? previous, StackingSettings settings, DateTime utcNow)
    {
        var recent = (previous ?? []).Where(p => p.ChangedUtc.Add(Lifetime).IsAfter(utcNow)).ToList();
        if (recent.Count > 0 && recent[0].ChangedUtc.Add(_minimumUse).IsAfter(utcNow))
            return recent;

        recent.Insert(0, new PreviousStackingSettings
        {
            Rules = settings.Rules,
            DisabledRules = settings.DisabledRules?.ToList(),
            UserNamespaces = settings.UserNamespaces,
            CommonMethods = settings.CommonMethods,
            ChangedUtc = utcNow
        });

        return recent.Take(MaximumCount).ToList();
    }
}
