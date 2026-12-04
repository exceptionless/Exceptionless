using Exceptionless.Core.Configuration;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Utility;
using Foundatio.Caching;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs;

[Job(Description = "Queues event notification emails.", InitialDelay = "5s")]
public class EventNotificationsJob : QueueJobBase<EventNotification>
{
    private readonly SlackService _slackService;
    private readonly IMailer _mailer;
    private readonly IProjectRepository _projectRepository;
    private readonly AppOptions _appOptions;
    private readonly EmailOptions _emailOptions;
    private readonly IUserRepository _userRepository;
    private readonly IEventRepository _eventRepository;
    private readonly ICacheClient _cache;
    private readonly UserAgentParser _parser;
    private readonly ITextSerializer _serializer;
    private readonly ProjectNotificationThrottleService _projectNotificationThrottle;

    public EventNotificationsJob(IQueue<EventNotification> queue,
        SlackService slackService,
        IMailer mailer,
        IProjectRepository projectRepository,
        AppOptions appOptions,
        EmailOptions emailOptions,
        IUserRepository userRepository,
        IEventRepository eventRepository,
        ICacheClient cacheClient,
        ProjectNotificationThrottleService projectNotificationThrottle,
        UserAgentParser parser,
        ITextSerializer serializer,
        TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider,
        ILoggerFactory loggerFactory) : base(queue, timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _slackService = slackService;
        _mailer = mailer;
        _projectRepository = projectRepository;
        _appOptions = appOptions;
        _emailOptions = emailOptions;
        _userRepository = userRepository;
        _eventRepository = eventRepository;
        _cache = cacheClient;
        _projectNotificationThrottle = projectNotificationThrottle;
        _parser = parser;
        _serializer = serializer;
    }

    protected override async Task<JobResult> ProcessQueueEntryAsync(QueueEntryContext<EventNotification> context)
    {
        var wi = context.QueueEntry.Value;

        var ev = await _eventRepository.GetByIdAsync(wi.EventId);
        if (ev is null)
            return JobResult.SuccessWithMessage($"Could not load event: {wi.EventId}");

        bool shouldLog = ev.ProjectId != _appOptions.InternalProjectId;
        int sent = 0;
        if (shouldLog)
            _logger.LogTrace("Process notification: project={ProjectId} event={Id} stack={Stack}", ev.ProjectId, ev.Id, ev.StackId);

        var project = await _projectRepository.GetByIdAsync(ev.ProjectId, o => o.Cache());
        if (project is null)
            return JobResult.SuccessWithMessage($"Could not load project: {ev.ProjectId}.");

        using (_logger.BeginScope(new ExceptionlessState().Organization(project.OrganizationId).Project(project.Id)))
        {
            if (shouldLog)
                _logger.LogTrace("Loaded project: name={ProjectName}", project.Name);

            // The pipeline only queues notifying environments, but the project settings may have changed while this was queued.
            if (!project.ShouldNotifyForEnvironment(ev.Environment))
            {
                if (shouldLog)
                    _logger.LogInformation("Skipping notification because the environment does not send notifications: environment={Environment}", ev.Environment);

                return JobResult.Success;
            }

            // after the first 2 occurrences, don't send a notification for the same stack more then once every 15 minutes
            var lastTimeSentUtc = await _cache.GetAsync<DateTime>(String.Concat("notify:stack-throttle:", ev.StackId), DateTime.MinValue);
            if (wi is { TotalOccurrences: > 2, IsRegression: false, IsNew: false } && lastTimeSentUtc != DateTime.MinValue && lastTimeSentUtc > _timeProvider.GetUtcNow().UtcDateTime.AddMinutes(-15))
            {
                if (shouldLog)
                    _logger.LogInformation("Skipping message because of stack throttling: last sent={LastSentUtc} occurrences={TotalOccurrences}", lastTimeSentUtc, wi.TotalOccurrences);

                return JobResult.Success;
            }

            if (context.CancellationToken.IsCancellationRequested)
                return JobResult.Cancelled;

            // don't send more than 10 notifications for a given project every 30 minutes
            long notificationCount = await _projectNotificationThrottle.IncrementAsync(ev.ProjectId, context.CancellationToken);
            if (notificationCount > ProjectNotificationThrottleService.NotificationLimit && !wi.IsRegression)
            {
                if (shouldLog)
                    _logger.LogInformation("Skipping message because of project throttling: count={NotificationCount}", notificationCount);

                return JobResult.Success;
            }

            foreach (var kv in project.NotificationSettings)
            {
                var settings = kv.Value;
                if (shouldLog)
                    _logger.LogTrace("Processing notification: {Key}", kv.Key);

                bool isCritical = ev.IsCritical();
                bool shouldReportNewError = settings.ReportNewErrors && wi.IsNew && ev.IsError();
                bool shouldReportCriticalError = settings.ReportCriticalErrors && isCritical && ev.IsError();
                bool shouldReportRegression = settings.ReportEventRegressions && wi.IsRegression;
                bool shouldReportNewEvent = settings.ReportNewEvents && wi.IsNew;
                bool shouldReportCriticalEvent = settings.ReportCriticalEvents && isCritical;
                bool shouldReport = shouldReportNewError || shouldReportCriticalError || shouldReportRegression || shouldReportNewEvent || shouldReportCriticalEvent;

                if (shouldLog)
                {
                    _logger.LogTrace("Settings: new error={ReportNewErrors} critical error={ReportCriticalErrors} regression={ReportEventRegressions} new={ReportNewEvents} critical={ReportCriticalEvents}", settings.ReportNewErrors, settings.ReportCriticalErrors, settings.ReportEventRegressions, settings.ReportNewEvents, settings.ReportCriticalEvents);
                    _logger.LogTrace("Should process: new error={ShouldReportNewError} critical error={ShouldReportCriticalError} regression={ShouldReportRegression} new={ShouldReportNewEvent} critical={ShouldReportCriticalEvent}", shouldReportNewError, shouldReportCriticalError, shouldReportRegression, shouldReportNewEvent, shouldReportCriticalEvent);
                }

                var request = ev.GetRequestInfo(_serializer, _logger);
                // check for known bots if the user has elected to not report them
                if (shouldReport && !String.IsNullOrEmpty(request?.UserAgent))
                {
                    var botPatterns = project.Configuration.Settings.GetStringCollection(SettingsDictionary.KnownKeys.UserAgentBotPatterns).ToList();

                    var info = await _parser.ParseAsync(request.UserAgent);
                    if (info is not null && info.Device.IsSpider || request.UserAgent.AnyWildcardMatches(botPatterns))
                    {
                        shouldReport = false;
                        if (shouldLog)
                            _logger.LogInformation("Skipping because event is from a bot {UserAgent}", request.UserAgent);
                    }
                }

                if (!shouldReport)
                    continue;

                bool processed = kv.Key switch
                {
                    Project.NotificationIntegrations.Slack => await _slackService
                        .SendEventNoticeAsync(ev, project, wi.IsNew, wi.IsRegression)
                    ,
                    _ => await SendEmailNotificationAsync(kv.Key, project, ev, wi, shouldLog)
                };

                if (shouldLog)
                    _logger.LogTrace("Finished processing notification: {Key}", kv.Key);

                if (processed)
                    sent++;
            }

            // if we sent any notifications, mark the last time a notification for this stack was sent.
            if (sent > 0)
            {
                await _cache.SetAsync(String.Concat("notify:stack-throttle:", ev.StackId), _timeProvider.GetUtcNow().UtcDateTime, _timeProvider.GetUtcNow().UtcDateTime.AddMinutes(15));
                if (shouldLog)
                    _logger.LogInformation("Notifications sent: event={Id} stack={Stack} count={SentCount}", ev.Id, ev.StackId, sent);
            }
        }

        return JobResult.Success;
    }

    private async Task<bool> SendEmailNotificationAsync(string userId, Project project, PersistentEvent ev, EventNotification wi, bool shouldLog)
    {
        var user = await _userRepository.GetByIdAsync(userId, o => o.Cache());
        if (String.IsNullOrEmpty(user?.EmailAddress))
        {
            if (shouldLog)
                _logger.LogError("Could not load user {UserId} or blank email address {EmailAddress}", userId, user?.EmailAddress ?? "");

            return false;
        }

        if (!user.IsEmailAddressVerified)
        {
            if (shouldLog)
                _logger.LogInformation("User {UserId} with email address {EmailAddress} has not been verified", user.Id, user.EmailAddress);

            return false;
        }

        if (!user.EmailNotificationsEnabled)
        {
            if (shouldLog)
                _logger.LogInformation("User {UserId} with email address {EmailAddress} has email notifications disabled", user.Id, user.EmailAddress);

            return false;
        }

        if (!user.OrganizationIds.Contains(project.OrganizationId))
        {
            if (shouldLog)
                _logger.LogError("Unauthorized user: project={ProjectId} user={UserId} organization={Organization} event={Id}", project.Id, userId, project.OrganizationId, ev.Id);

            return false;
        }

        if (shouldLog)
            _logger.LogTrace("Loaded user: email={EmailAddress}", user.EmailAddress);

        // don't send notifications in non-production mode to email addresses that are not on the outbound email list.
        if (_appOptions.AppMode != AppMode.Production && !_emailOptions.AllowedOutboundAddresses.Contains(v => user.EmailAddress.Contains(v, StringComparison.InvariantCultureIgnoreCase)))
        {
            if (shouldLog)
                _logger.LogInformation("Skipping because email is not on the outbound list and not in production mode");

            return false;
        }

        if (shouldLog)
            _logger.LogTrace("Sending email to {EmailAddress}...", user.EmailAddress);

        return await _mailer.SendEventNoticeAsync(user, ev, project, wi.IsNew, wi.IsRegression, wi.TotalOccurrences);
    }
}
