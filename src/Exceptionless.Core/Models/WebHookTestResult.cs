namespace Exceptionless.Core.Models;

public record WebHookTestResult
{
    /// <summary>
    /// The HTTP status code the endpoint responded with, or null if it could not be reached or did not respond in time.
    /// </summary>
    public int? StatusCode { get; init; }
}
