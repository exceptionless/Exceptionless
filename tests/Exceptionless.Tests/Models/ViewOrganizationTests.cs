using Exceptionless.Core.Models;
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

    private static DateTime GetMonthUtc(int month) => new(2026, month, 1, 0, 0, 0, DateTimeKind.Utc);
}
