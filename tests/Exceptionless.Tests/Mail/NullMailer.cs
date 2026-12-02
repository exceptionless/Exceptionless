using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;

namespace Exceptionless.Tests.Mail;

public class NullMailer : IMailer
{
    public List<RateNotificationCall> RateNotifications { get; } = [];

    public Task<bool> SendContactRequestAsync(string name, string emailAddress, string? company, string? subject, string message, string? clientIpAddress, string? userAgent, string? referrer)
    {
        return Task.FromResult(true);
    }

    public Task<bool> SendEventNoticeAsync(User user, PersistentEvent ev, Project project, bool isNew, bool isRegression, int totalOccurrences)
    {
        return Task.FromResult(true);
    }

    public Task SendOrganizationAddedAsync(User sender, Organization organization, User user)
    {
        return Task.CompletedTask;
    }

    public Task SendOrganizationInviteAsync(User sender, Organization organization, Invite invite)
    {
        return Task.CompletedTask;
    }

    public Task SendOrganizationNoticeAsync(User user, Organization organization, bool isOverMonthlyLimit, bool isOverHourlyLimit)
    {
        return Task.CompletedTask;
    }

    public Task SendOrganizationPaymentFailedAsync(User owner, Organization organization)
    {
        return Task.CompletedTask;
    }

    public Task SendOrganizationTrialEndingAsync(User user, Organization organization)
    {
        return Task.CompletedTask;
    }

    public Task SendProjectDailySummaryAsync(User user, Project project, IEnumerable<Stack>? mostFrequent, IEnumerable<Stack>? newest, DateTime startDate, bool hasSubmittedEvents, double count, double uniqueCount, double newCount, double fixedCount, int blockedCount, int tooBigCount, bool isFreePlan)
    {
        return Task.CompletedTask;
    }

    public Task SendUserEmailVerifyAsync(User user, bool isNewAccount = false)
    {
        return Task.CompletedTask;
    }

    public Task SendUserPasswordResetAsync(User user)
    {
        return Task.CompletedTask;
    }

    public Task SendRateNotificationAsync(User user, Project project, RateNotificationRule rule, long observedCount, DateTime windowStart, DateTime windowEnd, Stack? stack = null)
    {
        RateNotifications.Add(new RateNotificationCall(user.Id, project.Id, rule.Id, observedCount, windowStart, windowEnd, stack?.Id));
        return Task.CompletedTask;
    }
}

public record RateNotificationCall(string UserId, string ProjectId, string RuleId, long ObservedCount, DateTime WindowStart, DateTime WindowEnd, string? StackId);
