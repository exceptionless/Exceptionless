using Exceptionless.Core.Mail;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs.WorkItemHandlers;

public class RateNotificationWorkItemHandler : WorkItemHandlerBase
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly IUserRepository _userRepository;
    private readonly RateNotificationService _rateNotificationService;
    private readonly IMailer _mailer;
    private readonly ILockProvider _lockProvider;

    public RateNotificationWorkItemHandler(IOrganizationRepository organizationRepository, IProjectRepository projectRepository, IUserRepository userRepository, RateNotificationService rateNotificationService, IMailer mailer, ILockProvider lockProvider, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _organizationRepository = organizationRepository;
        _projectRepository = projectRepository;
        _userRepository = userRepository;
        _rateNotificationService = rateNotificationService;
        _mailer = mailer;
        _lockProvider = lockProvider;
    }

    public override Task<ILock?> GetWorkItemLockAsync(object workItem, CancellationToken cancellationToken = default)
    {
        var wi = (RateNotificationWorkItem)workItem;

        // The lease must expire before the queue redelivers the item of a crashed worker (one hour), or its retries
        // run out while the lock is still held.
        return _lockProvider.TryAcquireAsync($"Project:{wi.ProjectId}:rate-notification:{wi.UserId}:{wi.RuleKey}", TimeSpan.FromMinutes(5), TimeSpan.Zero);
    }

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<RateNotificationWorkItem>()!;

        // Skip the cache because the rule, the plan or the user's access may have changed while the item was queued.
        var project = await _projectRepository.GetByIdAsync(wi.ProjectId);
        var rule = project?.NotificationSettings.GetValueOrDefault(wi.UserId)?.RateNotifications?.FirstOrDefault(r => String.Equals(r.GetKey(), wi.RuleKey, StringComparison.Ordinal));
        if (project is null || rule is null)
        {
            Log.LogInformation("Skipping rate notification for project {ProjectId} because the rule or project was removed", wi.ProjectId);
            return;
        }

        if (await _rateNotificationService.IsCoolingDownAsync(project.Id, wi.UserId, rule, wi.ReachedUtc))
        {
            Log.LogInformation("Skipping rate notification for project {ProjectId} because user {UserId} was already notified", wi.ProjectId, wi.UserId);
            return;
        }

        var organization = await _organizationRepository.GetByIdAsync(project.OrganizationId);
        if (organization is not { HasPremiumFeatures: true })
        {
            Log.LogInformation("Skipping rate notification for project {ProjectId} because the plan does not include notifications", wi.ProjectId);
            return;
        }

        var user = await _userRepository.GetByIdAsync(wi.UserId);
        if (user is not { IsEmailAddressVerified: true, EmailNotificationsEnabled: true } || !user.OrganizationIds.Contains(project.OrganizationId))
        {
            Log.LogInformation("Skipping rate notification for project {ProjectId} because user {UserId} cannot receive it", wi.ProjectId, wi.UserId);

            // Start the cooldown anyway, or the rule stays due and is queued again every few minutes.
            await _rateNotificationService.MarkSentAsync(project.Id, wi.UserId, rule);
            return;
        }

        await _mailer.SendRateNotificationAsync(user, project, rule, wi.EventCount, wi.ReachedUtc);
        await _rateNotificationService.MarkSentAsync(project.Id, user.Id, rule);
        Log.LogInformation("Sent rate notification for project {ProjectId} to user {UserId}: {EventCount} events reached {Threshold}", project.Id, user.Id, wi.EventCount, rule.Threshold);
    }
}
