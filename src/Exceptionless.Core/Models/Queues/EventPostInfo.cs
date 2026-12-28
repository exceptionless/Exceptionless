using System.Text.Json.Serialization;

namespace Exceptionless.Core.Queues.Models;

public record EventPostInfo
{
    public string OrganizationId { get; init; } = null!;
    public string ProjectId { get; init; } = null!;
    public string? CharSet { get; init; }
    public string? MediaType { get; init; }
    public int ApiVersion { get; init; }
    public string? UserAgent { get; init; }
    public string? ContentEncoding { get; init; }
    public string? IpAddress { get; init; }
    public string? ClientKeyHash { get; init; }
}

public record EventPost : EventPostInfo
{
    public EventPost(bool shouldArchive)
    {
        ShouldArchive = shouldArchive;
    }

    public bool ShouldArchive { get; init; }
    public string FilePath { get; set; } = null!;

    /// <summary>
    /// The queue delivered this post before, but it was not completed.
    /// </summary>
    [JsonIgnore]
    public bool IsRetry { get; set; }
}
