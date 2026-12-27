using Exceptionless.Core.Mail;
using Exceptionless.Core.Models.WorkItems;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Foundatio.Jobs;
using Foundatio.Lock;
using Foundatio.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs.WorkItemHandlers;

public class OrganizationBudgetAlertWorkItemHandler : WorkItemHandlerBase
{
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IUserRepository _userRepository;
    private readonly IMailer _mailer;
    private readonly BudgetAlertService _budgetAlertService;
    private readonly ILockProvider _lockProvider;

    public OrganizationBudgetAlertWorkItemHandler(IOrganizationRepository organizationRepository, IUserRepository userRepository, IMailer mailer, BudgetAlertService budgetAlertService, ILockProvider lockProvider, ILoggerFactory loggerFactory) : base(loggerFactory)
    {
        _organizationRepository = organizationRepository;
        _userRepository = userRepository;
        _mailer = mailer;
        _budgetAlertService = budgetAlertService;
        _lockProvider = lockProvider;
    }

    public override Task<ILock?> GetWorkItemLockAsync(object workItem, CancellationToken cancellationToken = default)
    {
        var wi = (OrganizationBudgetAlertWorkItem)workItem;

        // The lease must expire before the queue redelivers the item of a crashed worker (one hour), or its retries
        // run out while the lock is still held.
        return _lockProvider.TryAcquireAsync($"Organization:{wi.OrganizationId}:budget-alert", TimeSpan.FromMinutes(15), TimeSpan.Zero);
    }

    public override async Task HandleItemAsync(WorkItemContext context)
    {
        var wi = context.GetData<OrganizationBudgetAlertWorkItem>()!;

        // Skip the cache because a stale copy could hide usage that already reached the threshold.
        var organization = await _organizationRepository.GetByIdAsync(wi.OrganizationId);
        if (organization is null)
            return;

        // The usage, plan, settings or month may have changed while the item was queued.
        var alert = await _budgetAlertService.GetDueAlertAsync(organization);
        if (alert is null)
        {
            Log.LogInformation("Skipping budget alert for organization {OrganizationId} because none is due", wi.OrganizationId);
            return;
        }

        var results = await _userRepository.GetByOrganizationIdAsync(organization.Id, o => o.SearchAfterPaging().PageLimit(100));
        do
        {
            foreach (var user in results.Documents.Where(u => u.IsEmailAddressVerified && u.EmailNotificationsEnabled))
            {
                context.CancellationToken.ThrowIfCancellationRequested();

                // A retry after a partial failure must not email the same people again.
                if (await _budgetAlertService.IsSentToUserAsync(organization.Id, alert, user.Id))
                    continue;

                await _mailer.SendOrganizationBudgetAlertAsync(user, organization, alert);
                await _budgetAlertService.MarkSentToUserAsync(organization.Id, alert, user.Id);
            }

            await context.RenewLockAsync();
        } while (await results.NextPageAsync());

        await _budgetAlertService.MarkSentAsync(organization.Id, alert);
        Log.LogInformation("Sent {Threshold}% budget alert for organization {OrganizationId}", alert.Threshold, wi.OrganizationId);
    }
}
