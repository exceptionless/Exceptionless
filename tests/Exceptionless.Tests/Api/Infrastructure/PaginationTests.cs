using Exceptionless.Web.Api.Infrastructure;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Api.Infrastructure;

public sealed class PaginationTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Theory]
    [InlineData(null, 100, false)]
    [InlineData(9, 100, false)]
    [InlineData(10, 100, false)]
    [InlineData(11, 100, true)]
    [InlineData(50, 20, false)]
    [InlineData(51, 20, true)]
    [InlineData(34, 30, true)]
    public void NextPageExceedsSkipLimit_AroundMaximumSkip_ExceedsOnlyWhenNextPageIsNotServed(int? page, int limit, bool expected)
    {
        // Act
        bool exceeds = Pagination.NextPageExceedsSkipLimit(page, limit);

        // Assert
        Assert.Equal(expected, exceeds);
    }
}
