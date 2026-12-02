using Exceptionless.Core.Models;

namespace Exceptionless.Core.Mail;

public interface IMailer
{
    Task<bool> SendContactRequestAsync(string name, string emailAddress, string? company, string? subject, string message, string? clientIpAddress, string? userAgent, string? referrer);
    Task<bool> SendEventNoticeAsync(User user, PersistentEvent ev, Project project, bool isNew, bool isRegression, int totalOccurrences);
    Task SendOrganizationAddedAsync(User sender, Organization organization, User user);
    Task SendOrganizationInviteAsync(User sender, Organization organization, Invite invite);
    Task SendOrganizationNoticeAsync(User user, Organization organization, bool isOverMonthlyLimit, bool isOverHourlyLimit);
    Task SendOrganizationPaymentFailedAsync(User owner, Organization organization);
    Task SendOrganizationTrialEndingAsync(User user, Organization organization);
    Task SendProjectDailySummaryAsync(User user, Project project, IEnumerable<Stack>? mostFrequent, IEnumerable<Stack>? newest, DateTime startDate, bool hasSubmittedEvents, double count, double uniqueCount, double newCount, double fixedCount, int blockedCount, int tooBigCount, bool isFreePlan);
    Task SendOrganizationBudgetAlertAsync(User user, Organization organization, int threshold, int thresholdEventCount, int currentEventCount, int eventLimit);
    Task SendProjectThrottledNoticeAsync(User user, Organization organization, Project project, double sampleRate, int currentEventCount, int eventLimit);
    Task SendUserEmailVerifyAsync(User user, bool isNewAccount = false);
    Task SendUserPasswordResetAsync(User user);
}
