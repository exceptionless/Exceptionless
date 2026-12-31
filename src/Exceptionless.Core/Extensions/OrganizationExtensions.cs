using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;
using Foundatio.Caching;

namespace Exceptionless.Core.Extensions;

public static class OrganizationExtensions
{
    public static Invite? GetInvite(this Organization organization, string token)
    {
        if (String.IsNullOrEmpty(token))
            return null;

        return organization.Invites.FirstOrDefault(i => String.Equals(i.Token, token, StringComparison.OrdinalIgnoreCase));
    }

    public static DateTime GetRetentionUtcCutoff(this Organization organization, Project project, int maximumRetentionDays, TimeProvider timeProvider)
    {
        return organization.GetRetentionUtcCutoff(maximumRetentionDays, project.CreatedUtc.SafeSubtract(TimeSpan.FromDays(3)), timeProvider);
    }

    public static DateTime GetRetentionUtcCutoff(this Organization organization, Stack stack, int maximumRetentionDays, TimeProvider timeProvider)
    {
        return organization.GetRetentionUtcCutoff(maximumRetentionDays, stack.FirstOccurrence, timeProvider);
    }

    public static DateTime GetRetentionUtcCutoff(this Organization organization, int maximumRetentionDays, TimeProvider timeProvider)
    {
        return organization.GetRetentionUtcCutoff(maximumRetentionDays, null, timeProvider);
    }

    public static DateTime GetRetentionUtcCutoff(this Organization organization, int maximumRetentionDays, DateTime? oldestPossibleEventAge, TimeProvider timeProvider)
    {
        // NOTE: We allow you to submit events 3 days before your creation date.
        var oldestPossibleOrganizationEventAge = organization.CreatedUtc.Date.SafeSubtract(TimeSpan.FromDays(3));
        if (!oldestPossibleEventAge.HasValue || oldestPossibleEventAge.Value.IsBefore(oldestPossibleOrganizationEventAge))
            oldestPossibleEventAge = oldestPossibleOrganizationEventAge;

        int retentionDays = organization.RetentionDays > 0 ? organization.RetentionDays : maximumRetentionDays;
        var retentionDate = retentionDays <= 0 ? oldestPossibleEventAge.Value : timeProvider.GetUtcNow().UtcDateTime.Date.AddDays(-retentionDays);
        return retentionDate.IsAfter(oldestPossibleEventAge.Value) ? retentionDate : oldestPossibleEventAge.Value;
    }

    public static DateTime GetRetentionUtcCutoff(this IReadOnlyCollection<Organization> organizations, int maximumRetentionDays, TimeProvider timeProvider)
    {
        return organizations.Count > 0 ? organizations.Min(o => o.GetRetentionUtcCutoff(maximumRetentionDays, timeProvider)) : DateTime.MinValue;
    }

    public static void RemoveSuspension(this Organization organization)
    {
        organization.IsSuspended = false;
        organization.SuspensionDate = null;
        organization.SuspensionCode = null;
        organization.SuspensionNotes = null;
        organization.SuspendedByUserId = null;
    }

    public static async Task<bool> IsOverRequestLimitAsync(string organizationId, ICacheClient cacheClient, int apiThrottleLimit, TimeProvider timeProvider)
    {
        if (apiThrottleLimit == Int32.MaxValue)
            return false;

        string cacheKey = String.Concat("api", ":", organizationId, ":", timeProvider.GetUtcNow().UtcDateTime.Floor(TimeSpan.FromMinutes(15)).Ticks);
        var limit = await cacheClient.GetAsync<long>(cacheKey);
        return limit.HasValue && limit.Value >= apiThrottleLimit;
    }

    public static int GetMaxEventsPerMonthWithBonus(this Organization organization, TimeProvider timeProvider)
    {
        if (organization.MaxEventsPerMonth <= 0)
            return -1;

        int bonusEvents = organization.BonusExpiration.HasValue && organization.BonusExpiration > timeProvider.GetUtcNow().UtcDateTime ? organization.BonusEventsPerMonth : 0;
        return organization.MaxEventsPerMonth + bonusEvents;
    }

    public static bool IsOverMonthlyLimit(this Organization organization, TimeProvider timeProvider)
    {
        if (organization.MaxEventsPerMonth < 0)
            return false;

        return organization.GetCurrentUsage(timeProvider).Total >= organization.GetMaxEventsPerMonthWithBonus(timeProvider);
    }

    public static bool HasHourlyUsage(this Organization organization, DateTime date)
    {
        return organization.UsageHours.Any(o => o.Date == date.ToUniversalTime().StartOfHour());
    }

    public static UsageHourInfo GetHourlyUsage(this Organization organization, DateTime date)
    {
        var overage = organization.UsageHours.FirstOrDefault(o => o.Date == date.ToUniversalTime().StartOfHour());
        if (overage is not null)
            return overage;

        overage = new UsageHourInfo
        {
            Date = date.ToUniversalTime().StartOfHour()
        };
        organization.UsageHours.Add(overage);

        return overage;
    }

    public static UsageHourInfo GetCurrentHourlyUsage(this Organization organization, TimeProvider timeProvider)
    {
        return organization.GetHourlyUsage(timeProvider.GetUtcNow().UtcDateTime);
    }

    public static void TrimUsage(this Organization organization, TimeProvider timeProvider)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // keep 1 year of usage
        organization.AssistantUsage = organization.AssistantUsage.Except(organization.AssistantUsage
            .Where(u => utcNow.Subtract(u.Date) > TimeSpan.FromDays(366)))
            .ToList();

        organization.Usage = organization.Usage.Except(organization.Usage
            .Where(u => utcNow.Subtract(u.Date) > TimeSpan.FromDays(366)))
            .ToList();

        // keep 30 days of hourly usage that have blocked events, otherwise keep it for 7 days
        organization.UsageHours = organization.UsageHours.Except(organization.UsageHours
            .Where(u => utcNow.Subtract(u.Date) > TimeSpan.FromDays(u.Blocked > 0 ? 30 : 7)))
            .ToList();
    }

    public static AssistantUsageInfo GetAssistantUsage(this Organization organization, DateTime date)
    {
        var startOfMonth = date.ToUniversalTime().StartOfMonth();
        var usage = organization.AssistantUsage.FirstOrDefault(o => o.Date.Year == startOfMonth.Year && o.Date.Month == startOfMonth.Month);
        if (usage is not null)
            return usage;

        usage = new AssistantUsageInfo { Date = startOfMonth };
        organization.AssistantUsage.Add(usage);
        return usage;
    }

    public static UsageInfo GetCurrentUsage(this Organization organization, TimeProvider timeProvider)
    {
        return organization.GetUsage(timeProvider.GetUtcNow().UtcDateTime, timeProvider);
    }

    public static UsageInfo GetUsage(this Organization organization, DateTime date, TimeProvider timeProvider)
    {
        var startOfMonth = date.ToUniversalTime().StartOfMonth();
        var usage = organization.Usage.FirstOrDefault(o => o.Date.Year == startOfMonth.Year && o.Date.Month == startOfMonth.Month);
        if (usage is not null)
            return usage;

        usage = new UsageInfo
        {
            Date = startOfMonth,
            Limit = organization.GetMaxEventsPerMonthWithBonus(timeProvider)
        };
        organization.Usage.Add(usage);

        return usage;
    }

    /// <summary>
    /// Months without events have no usage record. Every plan or bonus change records its own month, so since the newest
    /// record only the end of a bonus can have changed the limit. Call this before the plan or bonus changes.
    /// </summary>
    public static void RecordMonthsWithoutUsage(this Organization organization, TimeProvider timeProvider)
    {
        // A new organization has no limit yet.
        if (organization.MaxEventsPerMonth is 0)
            return;

        organization.RemoveEndedBonusFromNewestUsage(timeProvider);

        var currentMonthUtc = timeProvider.GetUtcNow().UtcDateTime.StartOfMonth();
        var monthUtc = organization.Usage.Count > 0 ? organization.Usage.Max(u => u.Date).StartOfMonth().AddMonths(1) : currentMonthUtc.AddMonths(-1);
        for (; monthUtc.IsBefore(currentMonthUtc); monthUtc = monthUtc.AddMonths(1))
        {
            bool hasBonus = organization.MaxEventsPerMonth > 0 && organization.BonusExpiration is { } bonusExpirationUtc && bonusExpirationUtc.IsAfterOrEqual(monthUtc.AddMonths(1));
            int bonusEvents = hasBonus ? organization.BonusEventsPerMonth : 0;
            organization.Usage.Add(new UsageInfo { Date = monthUtc, Limit = organization.MaxEventsPerMonth + bonusEvents });
        }

        organization.RecordFirstMonthWithoutBonus(currentMonthUtc);
    }

    /// <summary>
    /// A bonus can end after its month's limit was last recorded. Only the newest record is updated, because every plan or
    /// bonus change records its own month, so older records can belong to a previous plan.
    /// </summary>
    private static void RemoveEndedBonusFromNewestUsage(this Organization organization, TimeProvider timeProvider)
    {
        var newestUsage = organization.Usage.MaxBy(u => u.Date);
        if (newestUsage is null || organization.BonusExpiration is not { } bonusExpirationUtc || bonusExpirationUtc.IsAfter(timeProvider.GetUtcNow().UtcDateTime))
            return;

        var monthUtc = newestUsage.Date.StartOfMonth();
        bool hasBonusEndedDuringMonth = bonusExpirationUtc.IsAfter(monthUtc) && bonusExpirationUtc.IsBefore(monthUtc.AddMonths(1));
        if (hasBonusEndedDuringMonth && newestUsage.Limit == organization.MaxEventsPerMonth + organization.BonusEventsPerMonth)
            newestUsage.Limit = organization.MaxEventsPerMonth;
    }

    /// <summary>
    /// A month without a record is shown with the limit of the record before it. When that limit includes a bonus that has
    /// ended, record the first month without the bonus, because a plan or bonus change hides that it ended.
    /// </summary>
    private static void RecordFirstMonthWithoutBonus(this Organization organization, DateTime currentMonthUtc)
    {
        if (organization.BonusExpiration is not { } bonusExpirationUtc)
            return;

        // The month in which the bonus ended can have a record from before it ended.
        var monthUtc = bonusExpirationUtc.StartOfMonth();
        if (organization.Usage.Any(u => u.Date.StartOfMonth().Equals(monthUtc)))
            monthUtc = monthUtc.AddMonths(1);

        if (!monthUtc.IsBefore(currentMonthUtc) || organization.Usage.Any(u => u.Date.StartOfMonth().Equals(monthUtc)))
            return;

        var previousUsage = organization.Usage.Where(u => u.Date.IsBefore(monthUtc)).MaxBy(u => u.Date);
        if (previousUsage is null || !bonusExpirationUtc.IsAfter(previousUsage.Date))
            return;

        if (previousUsage.Limit == organization.MaxEventsPerMonth + organization.BonusEventsPerMonth)
            organization.Usage.Add(new UsageInfo { Date = monthUtc, Limit = organization.MaxEventsPerMonth });
    }
}
