using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;
using Exceptionless.Web.Models;
using Foundatio.Xunit;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Exceptionless.Tests.Models;

public sealed class ViewOrganizationTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 6, 15, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void EnsureUsage_RecordedMonths_KeepsRecordsAndAddsMissingMonths()
    {
        // Arrange
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = 15_000,
            Usage = [new UsageInfo { Date = GetMonthUtc(4), Limit = 15_000, Total = 10 }]
        };

        // Act
        organization.EnsureUsage(_timeProvider);
        organization.TrimUsage(_timeProvider);

        // Assert
        Assert.Equal(Enumerable.Range(0, 12).Select(month => GetMonthUtc(6).AddMonths(month - 11)), organization.Usage.Select(usage => usage.Date));
        Assert.All(organization.Usage, usage => Assert.Equal(15_000, usage.Limit));
        Assert.Equal(10, organization.Usage.Sum(usage => usage.Total));
    }

    [Theory]
    [InlineData(15_000, 16, 20_000)]
    [InlineData(15_000, 15, 15_000)]
    [InlineData(15_000, null, 15_000)]
    [InlineData(0, 16, -1)]
    [InlineData(-1, 16, -1)]
    public void GetCurrentUsage_NothingRecorded_UsesCurrentLimit(int maxEventsPerMonth, int? expirationDay, int expectedLimit)
    {
        // Arrange
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = maxEventsPerMonth,
            BonusEventsPerMonth = 5_000,
            BonusExpiration = expirationDay.HasValue ? new DateTime(2026, 6, expirationDay.Value, 0, 0, 0, DateTimeKind.Utc) : null
        };

        // Act
        var usage = organization.GetCurrentUsage(_timeProvider);

        // Assert
        Assert.Equal((GetMonthUtc(6), expectedLimit), (usage.Date, usage.Limit));
        Assert.Same(usage, Assert.Single(organization.Usage));
    }

    [Fact]
    public void TrimUsage_OldUsage_RemovesItAndSortsTheRest()
    {
        // Arrange
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var organization = new ViewOrganization
        {
            Usage =
            [
                new UsageInfo { Date = GetMonthUtc(6) },
                new UsageInfo { Date = GetMonthUtc(6).AddYears(-1) },
                new UsageInfo { Date = GetMonthUtc(7).AddYears(-1) }
            ],
            UsageHours =
            [
                new UsageHourInfo { Date = utcNow },
                new UsageHourInfo { Date = utcNow.AddDays(-8) },
                new UsageHourInfo { Date = utcNow.AddDays(-29), Blocked = 1 },
                new UsageHourInfo { Date = utcNow.AddDays(-31), Blocked = 1 }
            ]
        };

        // Act
        organization.TrimUsage(_timeProvider);

        // Assert
        Assert.Equal([GetMonthUtc(7).AddYears(-1), GetMonthUtc(6)], organization.Usage.Select(usage => usage.Date));
        Assert.Equal([utcNow.AddDays(-29), utcNow], organization.UsageHours.Select(usage => usage.Date));
    }

    [Fact]
    public void EnsureUsage_MonthsWithoutRecords_UseNearestRecordedLimit()
    {
        // Arrange
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = 75_000,
            Usage =
            [
                new UsageInfo { Date = GetMonthUtc(2), Limit = 3_000 },
                new UsageInfo { Date = GetMonthUtc(4), Limit = 15_000 },
                new UsageInfo { Date = GetMonthUtc(6), Limit = 75_000 }
            ]
        };

        // Act
        organization.EnsureUsage(_timeProvider);

        // Assert
        Assert.Equal(12, organization.Usage.Count);
        Assert.Equal([3_000, 3_000, 3_000, 15_000, 15_000, 75_000], GetLimitsSinceJanuary(organization));
    }

    [Theory]
    [InlineData(75_000)]
    [InlineData(-1)]
    public void EnsureUsage_NoRecords_UsesCurrentLimit(int limit)
    {
        // Arrange
        var organization = new ViewOrganization { MaxEventsPerMonth = limit };

        // Act
        organization.EnsureUsage(_timeProvider);

        // Assert
        Assert.Equal(12, organization.Usage.Count);
        Assert.All(organization.Usage, usage => Assert.Equal(limit, usage.Limit));
    }

    [Fact]
    public void EnsureUsage_BonusEnded_DoesNotCarryBonusForward()
    {
        // Arrange: the admin dialog ends a bonus at the administrator's local midnight, a few hours into the UTC month.
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 60_000,
            BonusExpiration = GetMonthUtc(4).AddHours(5),
            Usage =
            [
                new UsageInfo { Date = GetMonthUtc(1), Limit = 15_000 },
                new UsageInfo { Date = GetMonthUtc(2), Limit = 75_000 }
            ]
        };

        // Act
        organization.EnsureUsage(_timeProvider);

        // Assert
        Assert.Equal([15_000, 75_000, 75_000, 15_000, 15_000, 15_000], GetLimitsSinceJanuary(organization));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void EnsureUsage_LimitRecordedAfterBonusEnded_IsNotReduced(int recordedMonth)
    {
        // Arrange: the old plan's limit happens to equal the new plan's limit plus a bonus that ended before it was recorded.
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 60_000,
            BonusExpiration = GetMonthUtc(1),
            Usage =
            [
                new UsageInfo { Date = GetMonthUtc(recordedMonth), Limit = 75_000 },
                new UsageInfo { Date = GetMonthUtc(5), Limit = 15_000 }
            ]
        };

        // Act
        organization.EnsureUsage(_timeProvider);

        // Assert
        Assert.Equal([75_000, 75_000, 75_000, 75_000, 15_000, 15_000], GetLimitsSinceJanuary(organization));
    }

    private static DateTime GetMonthUtc(int month) => new(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);

    private static IEnumerable<int> GetLimitsSinceJanuary(ViewOrganization organization) =>
        organization.Usage.Where(usage => usage.Date.IsAfterOrEqual(GetMonthUtc(1))).OrderBy(usage => usage.Date).Select(usage => usage.Limit);
}
