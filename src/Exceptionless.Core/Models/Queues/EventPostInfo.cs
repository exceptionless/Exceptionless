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

    /// <summary>
    /// True once sampling has chosen which events of this post to store, so that a retry does not choose again.
    /// </summary>
    public bool SkipSampling { get; set; }

    public string FilePath { get; set; } = null!;
}
