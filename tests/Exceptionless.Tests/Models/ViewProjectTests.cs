using Exceptionless.Core.Models;
using Exceptionless.Web.Models;
using Foundatio.Xunit;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Exceptionless.Tests.Models;

public sealed class ViewProjectTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void EnsureUsage_RecordedMonths_KeepsRecordsAndAddsMissingMonths()
    {
        // Arrange
        var project = new ViewProject
        {
            Usage = [new UsageInfo { Date = GetMonthUtc(4), Limit = 3_000, Total = 10 }]
        };
        var organization = new ViewOrganization { MaxEventsPerMonth = 15_000 };

        // Act
        project.EnsureUsage(organization, _timeProvider);
        project.TrimUsage(_timeProvider);
        project.GetCurrentUsage(15_000, _timeProvider);

        // Assert
        var usages = project.Usage.OrderBy(usage => usage.Date).ToList();
        Assert.Equal(Enumerable.Range(0, 12).Select(month => GetMonthUtc(6).AddMonths(month - 11)), usages.Select(usage => usage.Date));
        Assert.All(usages, usage => Assert.Equal(usage.Date.Month is 4 ? (3_000, 10) : (15_000, 0), (usage.Limit, usage.Total)));
    }

    [Fact]
    public void TrimUsage_OldUsage_RemovesIt()
    {
        // Arrange
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var project = new ViewProject
        {
            Usage =
            [
                new UsageInfo { Date = GetMonthUtc(6).AddYears(-1) },
                new UsageInfo { Date = GetMonthUtc(7).AddYears(-1) },
                new UsageInfo { Date = GetMonthUtc(6) }
            ],
            UsageHours =
            [
                new UsageHourInfo { Date = utcNow.AddDays(-31), Blocked = 1 },
                new UsageHourInfo { Date = utcNow.AddDays(-29), Blocked = 1 },
                new UsageHourInfo { Date = utcNow.AddDays(-8) },
                new UsageHourInfo { Date = utcNow }
            ]
        };

        // Act
        project.TrimUsage(_timeProvider);

        // Assert
        Assert.Equal([GetMonthUtc(7).AddYears(-1), GetMonthUtc(6)], project.Usage.Select(usage => usage.Date));
        Assert.Equal([utcNow.AddDays(-29), utcNow], project.UsageHours.Select(usage => usage.Date));
    }

    private static DateTime GetMonthUtc(int month) => new(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);
}
