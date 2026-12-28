using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Jobs;

public sealed class EventUserDescriptionsJobTests : IntegrationTestsBase
{
    private readonly IEventRepository _eventRepository;
    private readonly EventUserDescriptionsJob _job;
    private readonly IQueue<EventUserDescription> _queue;
    private readonly ITextSerializer _serializer;

    public EventUserDescriptionsJobTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _eventRepository = GetService<IEventRepository>();
        _job = GetService<EventUserDescriptionsJob>();
        _queue = GetService<IQueue<EventUserDescription>>();
        _serializer = GetService<ITextSerializer>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        await _queue.DeleteQueueAsync();
    }

    [Fact]
    public async Task RunAsync_WithSearchFields_KeepsEventSearchable()
    {
        // Arrange
        const string referenceId = "described-event";
        const string parentId = "parent-event";
        const string sessionId = "session-event";
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(referenceId).Reference("parent", parentId).Reference("session", sessionId)
            .RequestInfo(new RequestInfo
            {
                ClientIpAddress = "10.0.0.208",
                Data = new DataDictionary { [RequestInfo.KnownDataKeys.OS] = "Android" }
            })
            .Mutate(e =>
            {
                e.Data!["plan"] = "enterprise";
                e.Data[Event.KnownDataKeys.Error] = new Error { Type = "System.TimeoutException", Message = "Timed out" };
            }));
        await _queue.EnqueueAsync(new EventUserDescription
        {
            Data = new DataDictionary { ["ticket"] = "T-100" },
            Description = "It broke",
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            ReferenceId = referenceId
        });

        // Act
        var result = await _job.RunAsync(TestCancellationToken);
        await RefreshDataAsync();

        // Assert
        Assert.True(result.IsSuccess);
        var events = await _eventRepository.FindAsync(q => q.FilterExpression($"ref.parent:{parentId} ref.session:{sessionId} data.plan:enterprise error.type:TimeoutException ip:10.0.0.208 os:Android"));
        var ev = Assert.Single(events.Documents);
        Assert.Equal("It broke", ev.GetUserDescription(_serializer, _logger)?.Description);
        Assert.Equal("T-100", ev.Data?["ticket"]?.ToString());
    }
}
