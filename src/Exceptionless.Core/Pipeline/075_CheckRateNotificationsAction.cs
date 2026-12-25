using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Services;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

[Priority(75)]
public class CheckRateNotificationsAction : EventPipelineActionBase
{
    private readonly RateNotificationService _rateNotificationService;
    private readonly ITextSerializer _serializer;

    public CheckRateNotificationsAction(RateNotificationService rateNotificationService, ITextSerializer serializer, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _rateNotificationService = rateNotificationService;
        _serializer = serializer;
        ContinueOnError = true;
    }

    public override async Task ProcessBatchAsync(ICollection<EventContext> contexts)
    {
        var context = contexts.First();

        try
        {
            if (!context.Organization.HasPremiumFeatures || !context.Project.NotificationSettings.Values.Any(s => s.RateNotifications is { Count: > 0 }))
                return;

            var events = contexts.Where(ShouldCount).Select(c => c.Event).ToList();
            if (events.Count > 0)
                await _rateNotificationService.ProcessEventsAsync(context.Project, events);
        }
        catch (Exception ex)
        {
            // The events are already saved, so an error must not fail the batch. The next matching event checks the rules again.
            _logger.LogError(ex, "Unable to check rate notifications for project {ProjectId}: {Message}", context.Project.Id, ex.Message);
        }
    }

    /// <summary>
    /// Counts only the events that can send the other notifications.
    /// </summary>
    private bool ShouldCount(EventContext context)
    {
        return context.Stack is { AllowNotifications: true }
            && context.Project.ShouldNotifyForEnvironment(context.Event.Environment)
            && context.Event.GetRequestInfo(_serializer, _logger)?.Data?.GetValueOrDefault(RequestInfo.KnownDataKeys.IsBot) is not true;
    }
}
