using Elastic.Clients.Elasticsearch;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Foundatio.Repositories.Exceptions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Jobs;

public sealed class CleanupOrphanedDataResponseTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public void EnsureCompleteSearch_PartialCandidates_RejectsTheSearch()
    {
        // Arrange
        var response = new SearchResponse<PersistentEvent>
        {
            Shards = new ShardStatistics { Failed = 1, Successful = 1, Total = 2 }
        };

        // Act
        var result = Record.Exception(() => CleanupOrphanedDataJob.EnsureCompleteSearch(response, "listing candidate stack IDs"));

        // Assert
        Assert.IsType<DocumentException>(result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnsureCompleteDelete_IncompleteResponse_RejectsTheOperation(bool timedOut)
    {
        // Arrange
        var response = new DeleteByQueryResponse
        {
            TimedOut = timedOut,
            Failures = timedOut ? [] : [new BulkIndexByScrollFailure(new ErrorCause("search_phase_execution_exception"), "event", "events", 500)]
        };

        // Act
        var result = Record.Exception(() => CleanupOrphanedDataJob.EnsureCompleteDelete(response, "deleting events without a stack"));

        // Assert
        Assert.IsType<DocumentException>(result);
    }
}
