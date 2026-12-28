using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

[Priority(7)]
public sealed class SubmissionClientPlugin : EventProcessorPluginBase
{
    public SubmissionClientPlugin(AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory) { }

    public override Task EventBatchProcessingAsync(ICollection<EventContext> contexts)
    {
        contexts.ForEach(c => c.Event.Data?.Remove(Event.KnownDataKeys.SubmissionClient));

        // The events can come from several posts.
        foreach (var clientContexts in contexts.GroupBy(c => (IpAddress: c.IncludePrivateInformation ? c.EventPostInfo?.IpAddress : null, c.EventPostInfo?.UserAgent)))
        {
            var submissionClient = CreateSubmissionClient(clientContexts.Key.IpAddress, clientContexts.Key.UserAgent);
            if (submissionClient is not null)
                clientContexts.ForEach(c => c.Event.SetSubmissionClient(submissionClient));
        }

        return Task.CompletedTask;
    }

    private static SubmissionClient? CreateSubmissionClient(string? ipAddress, string? userAgent)
    {
        bool hasIpAddress = !String.IsNullOrEmpty(ipAddress);
        bool hasUserAgent = !String.IsNullOrEmpty(userAgent);
        if (!hasIpAddress && !hasUserAgent)
            return null;

        var submissionClient = new SubmissionClient();
        if (hasIpAddress)
            submissionClient.IpAddress = !ipAddress.IsLocalHost() ? ipAddress!.Trim() : "127.0.0.1";

        if (hasUserAgent)
        {
            string[] parts = userAgent!.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && Version.TryParse(parts[1], out var version))
            {
                submissionClient.UserAgent = parts[0].Trim().ToLowerInvariant();
                submissionClient.Version = version.ToString();
            }
            else
            {
                submissionClient.UserAgent = userAgent.Trim().ToLowerInvariant();
            }
        }

        return submissionClient;
    }
}
