using System.Text.Json;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.WebHook;
using Foundatio.Repositories.Utility;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Services;

/// <summary>
/// Sends a sample payload to a web hook. It bypasses the delivery queue, so a failed test never counts towards disabling the web hook.
/// </summary>
public class WebHookTestService(
    WebHookDataPluginManager webHookDataPluginManager,
    IHttpClientFactory httpClientFactory,
    JsonSerializerOptions jsonOptions,
    TimeProvider timeProvider,
    ILogger<WebHookTestService> logger)
{
    private readonly JsonSerializerOptions _versionOneJsonOptions = VersionOnePlugin.CreateJsonSerializerOptions(jsonOptions);

    /// <returns>The result, or null if the web hook's URL and event types never produce a payload.</returns>
    public async Task<WebHookTestResult?> SendAsync(WebHook webHook, Organization organization, Project project, CancellationToken cancellationToken = default)
    {
        object? data = await CreateSampleDataAsync(webHook, organization, project);
        if (data is null)
            return null;

        using var timeoutCancellationTokenSource = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var postCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCancellationTokenSource.Token);

        try
        {
            using var request = WebHookDelivery.CreateRequest(webHook.Url, data, jsonOptions, _versionOneJsonOptions);
            using var client = httpClientFactory.CreateClient(WebHookDelivery.HttpClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, postCancellationTokenSource.Token);
            return new WebHookTestResult { StatusCode = (int)response.StatusCode };
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation(ex, "Unable to send test to web hook {WebHookId} at {Destination}: {Message}", webHook.Id, WebHookDelivery.GetLoggingDestination(webHook.Url), ex.Message);
            return new WebHookTestResult();
        }
    }

    private Task<object?> CreateSampleDataAsync(WebHook webHook, Organization organization, Project project)
    {
        const string message = "Test message from Exceptionless";
        var utcNow = timeProvider.GetUtcNow();
        var stack = new Stack
        {
            Id = ObjectId.GenerateNewId().ToString(),
            OrganizationId = organization.Id,
            ProjectId = project.Id,
            Type = Event.KnownTypes.Error,
            Title = message,
            TotalOccurrences = 1,
            FirstOccurrence = utcNow.UtcDateTime,
            LastOccurrence = utcNow.UtcDateTime
        };

        if (webHook.EventTypes.All(type => String.Equals(type, WebHook.KnownEventTypes.StackPromoted, StringComparison.Ordinal)))
            return webHookDataPluginManager.CreateFromStackAsync(new WebHookDataContext(webHook, organization, project, stack, null, isNew: true));

        var ev = new PersistentEvent
        {
            Id = ObjectId.GenerateNewId().ToString(),
            OrganizationId = organization.Id,
            ProjectId = project.Id,
            StackId = stack.Id,
            Type = Event.KnownTypes.Error,
            Message = message,
            Date = utcNow
        };
        // Version 1 and Slack payloads are only created for events with an error.
        ev.SetError(new Error { Message = message, Type = "TestException" });

        return webHookDataPluginManager.CreateFromEventAsync(new WebHookDataContext(webHook, organization, project, stack, ev, isNew: true));
    }
}
