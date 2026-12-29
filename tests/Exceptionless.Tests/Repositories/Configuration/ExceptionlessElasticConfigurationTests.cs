using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Configuration;
using Foundatio.Repositories.Elasticsearch.Extensions;
using Foundatio.Repositories.Utility;
using Xunit;

namespace Exceptionless.Tests.Repositories.Configuration;

public sealed class ExceptionlessElasticConfigurationTests : IntegrationTestsBase
{
    private readonly ExceptionlessElasticConfiguration _configuration;

    public ExceptionlessElasticConfigurationTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _configuration = GetService<ExceptionlessElasticConfiguration>();
    }

    [Fact]
    public async Task Client_ManyLargeRequestsAtOnce_KeepsBodiesForLogs()
    {
        // Arrange
        // Each body is larger than one pooled buffer, and the second round reuses the buffers of the first.
        var idsByRequest = Enumerable.Range(0, 16).Select(_ => Enumerable.Range(0, 6000).Select(_ => ObjectId.GenerateNewId().ToString()).ToArray()).ToList();

        // Act
        var responses = new List<MultiGetResponse<Organization>>();
        foreach (var round in idsByRequest.Chunk(8))
            responses.AddRange(await Task.WhenAll(round.Select(GetOrganizationsAsync)));

        // Assert
        Assert.All(idsByRequest.Zip(responses), pair =>
        {
            using var requestBody = JsonDocument.Parse(pair.Second.ApiCallDetails.RequestBodyInBytes!);
            using var responseBody = JsonDocument.Parse(pair.Second.ApiCallDetails.ResponseBodyInBytes!);
            Assert.Equal(pair.First, requestBody.RootElement.GetProperty("ids").EnumerateArray().Select(id => id.GetString()));
            Assert.Equal(pair.First, responseBody.RootElement.GetProperty("docs").EnumerateArray().Select(doc => doc.GetProperty("_id").GetString()));
        });
    }

    private async Task<MultiGetResponse<Organization>> GetOrganizationsAsync(string[] ids)
    {
        var request = new MultiGetRequest(_configuration.Organizations.VersionedName) { Ids = new Ids(ids) };
        var response = await _configuration.Client.MultiGetAsync<Organization>(request, TestCancellationToken);
        _logger.LogRequest(response);
        return response;
    }
}
