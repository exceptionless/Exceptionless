using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Models;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Jobs;

public sealed class EventUserDescriptionsJobTests : IntegrationTestsBase
{
    private const string ReferenceId = "described-event";
    private readonly IEventRepository _eventRepository;
    private readonly EventUserDescriptionsJob _job;
    private readonly IQueue<EventUserDescription> _queue;
    private readonly IResiliencePolicyProvider _resiliencePolicyProvider;
    private readonly ITextSerializer _serializer;

    public EventUserDescriptionsJobTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _eventRepository = GetService<IEventRepository>();
        _job = GetService<EventUserDescriptionsJob>();
        _queue = GetService<IQueue<EventUserDescription>>();
        _resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();
        _serializer = GetService<ITextSerializer>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        await _queue.DeleteQueueAsync();
    }

    [Theory]
    [InlineData("T-100")]
    [InlineData(null)]
    public async Task RunAsync_WithDescription_SavesDescriptionAndNewData(string? ticket)
    {
        // Arrange
        var (_, createdEvents) = await CreateDataAsync(d => d.Event().TestProject().ReferenceId(ReferenceId).Mutate(e => e.Data!["plan"] = "enterprise"));
        await _queue.EnqueueAsync(new EventUserDescription
        {
            Data = ticket is null ? null : new DataDictionary { ["ticket"] = ticket },
            Description = "It broke",
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            ReferenceId = ReferenceId
        });

        // Act
        var result = await _job.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        var ev = await _eventRepository.GetByIdAsync(createdEvents.Single().Id);
        Assert.NotNull(ev?.Data);
        Assert.Equal("It broke", ev.GetUserDescription(_serializer, _logger)?.Description);
        Assert.Equal("enterprise", ev.Data.GetString("plan"));
        Assert.Equal(ticket, ev.Data.GetString("ticket"));
    }

    [Fact]
    public async Task RunAsync_WhenRepositoryFails_AbandonsQueueEntry()
    {
        // Arrange
        var exception = new InvalidOperationException("Repository unavailable");
        var eventRepository = new Mock<IEventRepository>(MockBehavior.Strict);
        eventRepository.Setup(r => r.GetByReferenceIdAsync(SampleDataService.TEST_PROJECT_ID, ReferenceId)).ThrowsAsync(exception);
        var job = new EventUserDescriptionsJob(_queue, eventRepository.Object, TimeProvider, _resiliencePolicyProvider, Log);
        await _queue.EnqueueAsync(new EventUserDescription
        {
            Description = "It broke",
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            ReferenceId = ReferenceId
        });

        // Act
        var result = await job.RunAsync(TestCancellationToken);

        // Assert
        Assert.False(result.IsSuccess);
        Assert.Same(exception, result.Error);
        var stats = await _queue.GetQueueStatsAsync();
        Assert.Equal(1, stats.Abandoned);
        Assert.Equal(0, stats.Completed);
    }

    [Fact]
    public async Task RunAsync_WithSearchFields_KeepsEventSearchable()
    {
        // Arrange
        const string parentId = "parent-event";
        const string sessionId = "session-event";
        await CreateDataAsync(d => d.Event().TestProject().ReferenceId(ReferenceId).Reference("parent", parentId).Reference("session", sessionId)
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
            ReferenceId = ReferenceId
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

        // The ingest pipeline derives a root level error field that must not end up in the custom data.
        Assert.False(ev.Data!.ContainsKey("error"));
    }

    [Fact]
    public async Task RunAsync_WithExistingDataKey_KeepsEventValueAndReplacesDescription()
    {
        // Arrange
        var (_, createdEvents) = await CreateDataAsync(d => d.Event().TestProject().ReferenceId(ReferenceId)
            .UserDescription("first@localhost.com", "First description")
            .Mutate(e => e.Data!["plan"] = "enterprise"));
        await _queue.EnqueueAsync(new EventUserDescription
        {
            Data = new DataDictionary { ["Plan"] = "free", ["ticket"] = "T-100" },
            Description = "Second description",
            EmailAddress = "second@localhost.com",
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            ReferenceId = ReferenceId
        });

        // Act
        var result = await _job.RunAsync(TestCancellationToken);

        // Assert
        Assert.True(result.IsSuccess, result.Message);
        var ev = await _eventRepository.GetByIdAsync(createdEvents.Single().Id);
        Assert.NotNull(ev?.Data);
        Assert.Equal("enterprise", ev.Data["plan"]?.ToString());
        Assert.Contains("plan", ev.Data.Keys, StringComparer.Ordinal);
        Assert.DoesNotContain("Plan", ev.Data.Keys, StringComparer.Ordinal);
        Assert.Equal("T-100", ev.Data["ticket"]?.ToString());
        var userDescription = ev.GetUserDescription(_serializer, _logger);
        Assert.Equal("Second description", userDescription?.Description);
        Assert.Equal("second@localhost.com", userDescription?.EmailAddress);
    }

    [Fact]
    public async Task RunAsync_WhenEventIsDeletedAfterLookup_AbandonsQueueEntry()
    {
        // Arrange
        var ev = new PersistentEvent { Id = "675a1f0000000000000000aa" };
        var eventRepository = new Mock<IEventRepository>(MockBehavior.Strict);
        eventRepository.Setup(r => r.GetByReferenceIdAsync(SampleDataService.TEST_PROJECT_ID, ReferenceId))
            .ReturnsAsync(new FindResults<PersistentEvent>([new FindHit<PersistentEvent>(ev.Id, ev, 0)], 1));
        eventRepository.Setup(r => r.GetByIdAsync(It.IsAny<Id>(), It.IsAny<CommandOptionsDescriptor<PersistentEvent>>())).ReturnsAsync((PersistentEvent?)null);
        var job = new EventUserDescriptionsJob(_queue, eventRepository.Object, TimeProvider, _resiliencePolicyProvider, Log);
        await _queue.EnqueueAsync(new EventUserDescription
        {
            Description = "It broke",
            ProjectId = SampleDataService.TEST_PROJECT_ID,
            ReferenceId = ReferenceId
        });

        // Act
        var result = await job.RunAsync(TestCancellationToken);

        // Assert
        Assert.IsType<DocumentNotFoundException>(result.Error);
        var stats = await _queue.GetQueueStatsAsync();
        Assert.Equal(1, stats.Abandoned);
        Assert.Equal(0, stats.Completed);
    }
}
