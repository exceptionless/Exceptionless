using Exceptionless.Core.Mail;
using Exceptionless.Core.Models;

namespace Exceptionless.Tests.Mail;

public class CountingMailer : IMailer
{
    private int _organizationNoticeCount;
    private int _organizationBudgetAlertAttemptCount;

    public int OrganizationNoticeCount => _organizationNoticeCount;

    public List<OrganizationNoticeCall> OrganizationNoticeCalls { get; } = [];
    public List<OrganizationBudgetAlertCall> OrganizationBudgetAlertCalls { get; } = [];
    public List<ProjectThrottleCall> ProjectThrottleCalls { get; } = [];

    public List<OrganizationTrialEndingCall> OrganizationTrialEndingCalls { get; } = [];

    public List<UserEmailVerifyCall> UserEmailVerifyCalls { get; } = [];

    /// <summary>
    /// When true, <see cref="SendOrganizationNoticeAsync"/> throws instead of recording a call.
    /// Reset by <see cref="Reset"/>.
    /// </summary>
    public bool ShouldThrow { get; set; }
    public int? ThrowOnOrganizationBudgetAlertAttempt { get; set; }

    /// <summary>
    /// Runs after each recorded <see cref="SendOrganizationTrialEndingAsync"/> call. Reset by <see cref="Reset"/>.
    /// </summary>
    public Action? OnOrganizationTrialEnding { get; set; }

    public Task<bool> SendContactRequestAsync(string name, string emailAddress, string? company, string? subject, string message, string? clientIpAddress, string? userAgent, string? referrer)
    {
        return Task.FromResult(true);
    }

    public List<EventNoticeCall> EventNoticeCalls { get; } = [];

    public Task<bool> SendEventNoticeAsync(User user, PersistentEvent ev, Project project, bool isNew, bool isRegression, int totalOccurrences)
    {
        lock (EventNoticeCalls)
        {
            EventNoticeCalls.Add(new EventNoticeCall(user.Id, ev.Id, isNew, isRegression));
        }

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
        if (ShouldThrow)
            throw new InvalidOperationException("Simulated mailer failure.");

        Interlocked.Increment(ref _organizationNoticeCount);
        lock (OrganizationNoticeCalls)
        {
            OrganizationNoticeCalls.Add(new OrganizationNoticeCall(user.Id, organization.Id, isOverMonthlyLimit, isOverHourlyLimit));
        }
        return Task.CompletedTask;
    }

    public Task SendOrganizationPaymentFailedAsync(User owner, Organization organization)
    {
        return Task.CompletedTask;
    }

    public Task SendOrganizationBudgetAlertAsync(User user, Organization organization, int threshold, int thresholdEventCount, int currentEventCount, int eventLimit)
    {
        int attempt = Interlocked.Increment(ref _organizationBudgetAlertAttemptCount);
        if (ThrowOnOrganizationBudgetAlertAttempt == attempt)
            throw new InvalidOperationException("Simulated budget alert mailer failure.");

        lock (OrganizationBudgetAlertCalls)
        {
            OrganizationBudgetAlertCalls.Add(new OrganizationBudgetAlertCall(user.Id, organization.Id, threshold, thresholdEventCount, currentEventCount, eventLimit));
        }
        return Task.CompletedTask;
    }

    public Task SendProjectThrottledNoticeAsync(User user, Organization organization, Project project, double sampleRate, int currentEventCount, int eventLimit)
    {
        lock (ProjectThrottleCalls)
        {
            ProjectThrottleCalls.Add(new ProjectThrottleCall(user.Id, organization.Id, project.Id, sampleRate, currentEventCount, eventLimit));
        }
        return Task.CompletedTask;
    }

    public Task SendOrganizationTrialEndingAsync(User user, Organization organization)
    {
        lock (OrganizationTrialEndingCalls)
        {
            OrganizationTrialEndingCalls.Add(new OrganizationTrialEndingCall(user.Id, organization.Id));
        }

        OnOrganizationTrialEnding?.Invoke();
        return Task.CompletedTask;
    }

    public Task SendProjectDailySummaryAsync(User user, Project project, IEnumerable<Stack>? mostFrequent, IEnumerable<Stack>? newest, DateTime startDate, bool hasSubmittedEvents, double count, double uniqueCount, double newCount, double fixedCount, int blockedCount, int tooBigCount, bool isFreePlan)
    {
        return Task.CompletedTask;
    }

    public Task SendUserEmailVerifyAsync(User user, bool isNewAccount = false)
    {
        lock (UserEmailVerifyCalls)
        {
            UserEmailVerifyCalls.Add(new UserEmailVerifyCall(user.EmailAddress, isNewAccount));
        }

        return Task.CompletedTask;
    }

    public Task SendUserPasswordResetAsync(User user)
    {
        return Task.CompletedTask;
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _organizationNoticeCount, 0);
        Interlocked.Exchange(ref _organizationBudgetAlertAttemptCount, 0);
        lock (OrganizationNoticeCalls)
        {
            OrganizationNoticeCalls.Clear();
        }

        lock (OrganizationBudgetAlertCalls)
        {
            OrganizationBudgetAlertCalls.Clear();
        }
        lock (ProjectThrottleCalls)
        {
            ProjectThrottleCalls.Clear();
        }
        ThrowOnOrganizationBudgetAlertAttempt = null;

        lock (EventNoticeCalls)
        {
            EventNoticeCalls.Clear();
        }

        lock (OrganizationTrialEndingCalls)
        {
            OrganizationTrialEndingCalls.Clear();
        }

        lock (UserEmailVerifyCalls)
        {
            UserEmailVerifyCalls.Clear();
        }

        ShouldThrow = false;
        OnOrganizationTrialEnding = null;
    }
}

public record OrganizationNoticeCall(string UserId, string OrganizationId, bool IsOverMonthlyLimit, bool IsOverHourlyLimit);

public record OrganizationBudgetAlertCall(string UserId, string OrganizationId, int Threshold, int ThresholdEventCount, int CurrentEventCount, int EventLimit);
public record ProjectThrottleCall(string UserId, string OrganizationId, string ProjectId, double SampleRate, int CurrentEventCount, int EventLimit);

public record EventNoticeCall(string UserId, string EventId, bool IsNew, bool IsRegression);

public record OrganizationTrialEndingCall(string UserId, string OrganizationId);

public record UserEmailVerifyCall(string EmailAddress, bool IsNewAccount);
