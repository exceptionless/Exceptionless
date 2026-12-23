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
    public void EnsureUsage_BonusEnded_DoesNotCarryBonusForward()
    {
        // Arrange
        var organization = new ViewOrganization
        {
            MaxEventsPerMonth = 15_000,
            BonusEventsPerMonth = 60_000,
            BonusExpiration = GetMonthUtc(4),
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

    private static DateTime GetMonthUtc(int month) => new(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);

    private static IEnumerable<int> GetLimitsSinceJanuary(ViewOrganization organization) =>
        organization.Usage.Where(usage => usage.Date >= GetMonthUtc(1)).OrderBy(usage => usage.Date).Select(usage => usage.Limit);
}
