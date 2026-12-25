using System.Text;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Foundatio.Repositories.Exceptions;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Jobs;

public sealed class CleanupOrphanedDataResponseTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public async Task EnsureCompleteSearch_SuccessStatusButTimedOut_Throws()
    {
        // Arrange
        var client = CreateClient("""{"took":1,"timed_out":true,"_shards":{"total":1,"successful":1,"skipped":0,"failed":0},"hits":{"hits":[]}}""");
        var response = await client.SearchAsync<PersistentEvent>(s => s.Indices("events"), TestCancellationToken);

        // Act
        var exception = Record.Exception(() => CleanupOrphanedDataJob.EnsureCompleteSearch(response, "listing Stack IDs"));

        // Assert
        Assert.True(response.IsValidResponse);
        Assert.IsType<DocumentException>(exception);
    }

    [Theory]
    [InlineData("""{"took":1,"timed_out":true,"total":2,"deleted":1,"version_conflicts":0,"failures":[]}""")]
    [InlineData("""{"took":1,"timed_out":false,"total":2,"deleted":1,"version_conflicts":0,"failures":[{"index":"events","id":"1","cause":{"type":"es_rejected_execution_exception","reason":"rejected"},"status":429}]}""")]
    public async Task EnsureCompleteDelete_SuccessStatusButIncomplete_Throws(string body)
    {
        // Arrange
        var client = CreateClient(body);
        var response = await client.DeleteByQueryAsync<PersistentEvent>("events", d => d.Query(q => q.MatchAll()), TestCancellationToken);

        // Act
        var exception = Record.Exception(() => CleanupOrphanedDataJob.EnsureCompleteDelete(response, "deleting events by Stack ID"));

        // Assert
        Assert.True(response.IsValidResponse);
        Assert.IsType<DocumentException>(exception);
    }

    private static ElasticsearchClient CreateClient(string body)
    {
        var headers = new Dictionary<string, IEnumerable<string>> { ["x-elastic-product"] = ["Elasticsearch"] };
        var requestInvoker = new InMemoryRequestInvoker(Encoding.UTF8.GetBytes(body), headers: headers);
        return new ElasticsearchClient(new ElasticsearchClientSettings(new SingleNodePool(new Uri("http://localhost:9200")), requestInvoker));
    }
}
