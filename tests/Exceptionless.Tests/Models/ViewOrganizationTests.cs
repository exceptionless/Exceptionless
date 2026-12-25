using Exceptionless.Core.Models;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Models;

public sealed class ViewOrganizationTests : TestWithLoggingBase
{
    private readonly ProxyTimeProvider _timeProvider = new();

    public ViewOrganizationTests(ITestOutputHelper output) : base(output)
    {
        _timeProvider.SetUtcNow(new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc));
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

    [Fact]
    public void EnsureUsage_RecordWithoutLimit_UsesNearestRecordedLimit()
    {
        // Arrange
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = 75_000,
            Usage =
            [
                new UsageInfo { Date = GetMonthUtc(2), Limit = 3_000 },
                new UsageInfo { Date = GetMonthUtc(3), Total = 7 },
                new UsageInfo { Date = GetMonthUtc(6), Limit = 75_000 }
            ]
        };

        // Act
        organization.EnsureUsage(_timeProvider);

        // Assert
        Assert.Equal([3_000, 3_000, 3_000, 3_000, 3_000, 75_000], GetLimitsSinceJanuary(organization));
        Assert.Equal(7, organization.Usage.Single(usage => usage.Date == GetMonthUtc(3)).Total);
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
        organization.Usage.Where(usage => usage.Date >= GetMonthUtc(1)).OrderBy(usage => usage.Date).Select(usage => usage.Limit);
}
