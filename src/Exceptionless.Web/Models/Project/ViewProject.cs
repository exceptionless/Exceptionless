using Exceptionless.Core.Attributes;
using Exceptionless.Core.Extensions;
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

    public static void EnsureUsage(this ViewProject project, int limit, DateTime organizationCreatedUtc, TimeProvider timeProvider)
    {
        var endDateUtc = timeProvider.GetUtcNow().UtcDateTime.StartOfMonth();
        var startDateUtc = endDateUtc.SubtractYears(1);
        var organizationCreatedMonthUtc = organizationCreatedUtc.ToUniversalTime().StartOfMonth();
        var projectCreatedMonthUtc = project.CreatedUtc.ToUniversalTime().StartOfMonth();
        var createdMonthUtc = projectCreatedMonthUtc > organizationCreatedMonthUtc ? projectCreatedMonthUtc : organizationCreatedMonthUtc;
        startDateUtc = createdMonthUtc > startDateUtc ? createdMonthUtc : startDateUtc;

        project.Usage = project.Usage.MaterializeMonthlyUsage(startDateUtc, endDateUtc.AddMonths(-1), limit);
    }

    public static UsageInfo GetCurrentUsage(this ViewProject project, int limit, TimeProvider timeProvider)
    {
        return project.GetUsage(timeProvider.GetUtcNow().UtcDateTime, limit);
    }

    public static UsageInfo GetUsage(this ViewProject project, DateTime date, int limit)
    {
        return project.Usage.GetOrAddMonthlyUsage(date, limit);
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
