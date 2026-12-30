namespace Exceptionless.Core.Models;

/// <summary>
/// The stacking settings a project used before someone changed them. An error that starts a new stack because of the change
/// takes over the status of the stack it went to with these settings.
/// </summary>
public record PreviousStackingSettings
{
    public string? Rules { get; init; }

    public IReadOnlyList<string>? DisabledRules { get; init; }

    /// <summary>The project's User Namespaces setting, or null when it used the organization's.</summary>
    public string? UserNamespaces { get; init; }

    /// <summary>When other settings replaced these.</summary>
    public DateTime ReplacedUtc { get; init; }
}
