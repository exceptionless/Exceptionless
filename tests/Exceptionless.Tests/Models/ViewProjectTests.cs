using Exceptionless.Core.Models;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Models;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Models;

public sealed class ViewProjectTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    private readonly ProxyTimeProvider _timeProvider = new();

    [Theory]
    [InlineData(1)]
    [InlineData(15)]
    public void EnsureUsage_MonthsWithoutRecords_MatchesOrganizationMonthsInOrder(int dayOfMonth)
    {
        // Arrange
        _timeProvider.SetUtcNow(new DateTime(2026, 6, dayOfMonth, 0, 0, 0, DateTimeKind.Utc));
        var organization = new ViewOrganization { MaxEventsPerMonth = 15_000 };
        var project = new ViewProject
        {
            Usage = [new UsageInfo { Date = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), Limit = 15_000 }]
        };

        // Act
        organization.EnsureUsage(_timeProvider);
        organization.TrimUsage(_timeProvider);
        project.EnsureUsage(15_000, _timeProvider);
        project.TrimUsage(_timeProvider);
        project.GetCurrentUsage(15_000, _timeProvider);

        // Assert: the project chart draws its months in this order, with the organization's limit for each one.
        Assert.Equal(organization.Usage.Select(usage => usage.Date), project.Usage.Select(usage => usage.Date));
    }
}
