using Elastic.Clients.Elasticsearch;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Foundatio.Repositories.Exceptions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Jobs;

// Real Elasticsearch cannot be made to time out on demand, so these responses are built by hand.
public sealed class CleanupOrphanedDataResponseTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public void EnsureCompleteSearch_TimedOut_RejectsTheResponse()
    {
        // Arrange
        var response = new SearchResponse<PersistentEvent> { TimedOut = true, Shards = new ShardStatistics { Failed = 0, Successful = 1, Total = 1 } };

        // Act
        var exception = Record.Exception(() => CleanupOrphanedDataJob.EnsureCompleteSearch(response, "listing stack IDs"));

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Contains("timed out", exception.Message);
    }

    [Fact]
    public void EnsureCompleteDelete_TimedOut_RejectsTheResponse()
    {
        // Arrange
        var response = new DeleteByQueryResponse { TimedOut = true };

        // Act
        var exception = Record.Exception(() => CleanupOrphanedDataJob.EnsureCompleteDelete(response, "deleting events without a stack"));

        // Assert
        Assert.IsType<DocumentException>(exception);
        Assert.Contains("timed out", exception.Message);
    }
}
