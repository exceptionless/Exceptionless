using Exceptionless.Core.Attributes;
using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;
using Foundatio.Repositories.Models;

namespace Exceptionless.Web.Models;

public class ViewProject : IIdentity, IData, IHaveCreatedDate
{
    [ObjectId]
    public string Id { get; set; } = null!;
    public DateTime CreatedUtc { get; set; }

    [ObjectId]
    public string OrganizationId { get; set; } = null!;
    public string OrganizationName { get; set; } = null!;
    public string Name { get; set; } = null!;
    public bool DeleteBotDataEnabled { get; set; }

    /// <summary>
    /// The most events this project can save each month, or null when only the organization's limit applies.
    /// </summary>
    public int? MaxEventsPerMonth { get; set; }

    /// <summary>
    /// Whether only a sample of this project's events is stored while it sends so many that the organization would be throttled.
    /// </summary>
    public bool EventSamplingEnabled { get; set; }

    /// <summary>
    /// The environments that the project lists, in the casing they were entered. Change them with the project environment endpoints.
    /// </summary>
    public List<ProjectEnvironment> Environments { get; set; } = [];
    public bool DiscardUnlistedEnvironments { get; set; }
    public bool DiscardEventsWithoutEnvironment { get; set; }
    public bool NotifyOtherEnvironments { get; set; } = true;
    public Core.Models.DataDictionary? Data { get; set; }
    public List<string> PromotedTabs { get; set; } = null!;
    public bool? IsConfigured { get; set; }
    public long StackCount { get; set; }
    public long EventCount { get; set; }
    public bool HasPremiumFeatures { get; set; }
    public bool HasSlackIntegration { get; set; }
    public ICollection<UsageHourInfo> UsageHours { get; set; } = new SortedSet<UsageHourInfo>(Comparer<UsageHourInfo>.Create((a, b) => a.Date.CompareTo(b.Date)));
    public ICollection<UsageInfo> Usage { get; set; } = new SortedSet<UsageInfo>(Comparer<UsageInfo>.Create((a, b) => a.Date.CompareTo(b.Date)));
}

public static class ViewProjectExtensions
{
    public static UsageHourInfo GetHourlyUsage(this ViewProject project, DateTime date)
    {
        var overage = project.UsageHours.FirstOrDefault(o => o.Date == date.ToUniversalTime().StartOfHour());
        if (overage is not null)
            return overage;

        overage = new UsageHourInfo
        {
            Date = date.ToUniversalTime().StartOfHour()
        };
        project.UsageHours.Add(overage);

        return overage;
    }

    public static UsageHourInfo GetCurrentHourlyUsage(this ViewProject project, TimeProvider timeProvider)
    {
        return project.GetHourlyUsage(timeProvider.GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// Adds the months without a project record. Each one gets the limit that the organization had that month.
    /// </summary>
    public static void EnsureUsage(this ViewProject project, ViewOrganization organization, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(organization);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var startDate = timeProvider.GetUtcNow().UtcDateTime.SubtractYears(1).StartOfMonth();

        while (startDate < timeProvider.GetUtcNow().UtcDateTime.StartOfMonth())
        {
            project.GetUsage(startDate, organization.GetUsage(startDate, timeProvider).Limit);
            startDate = startDate.AddMonths(1).StartOfMonth();
        }
    }

    public static UsageInfo GetCurrentUsage(this ViewProject project, int limit, TimeProvider timeProvider)
    {
        return project.GetUsage(timeProvider.GetUtcNow().UtcDateTime, limit);
    }

    public static UsageInfo GetUsage(this ViewProject project, DateTime date, int limit)
    {
        var usage = project.Usage.FirstOrDefault(o => o.Date == date.ToUniversalTime().StartOfMonth());
        if (usage is not null)
            return usage;

        usage = new UsageInfo
        {
            Date = date.ToUniversalTime().StartOfMonth(),
            Limit = limit
        };
        project.Usage.Add(usage);

        return usage;
    }

    public static void TrimUsage(this ViewProject project, TimeProvider timeProvider)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        // keep 1 year of usage
        project.Usage = project.Usage.Except(project.Usage
            .Where(u => utcNow.Subtract(u.Date) > TimeSpan.FromDays(366)))
            .ToList();

        // keep 30 days of hourly usage that have blocked events, otherwise keep it for 7 days
        project.UsageHours = project.UsageHours.Except(project.UsageHours
            .Where(u => utcNow.Subtract(u.Date) > TimeSpan.FromDays(u.Blocked > 0 ? 30 : 7)))
            .ToList();
    }
}
