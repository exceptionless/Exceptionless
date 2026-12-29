using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Utility;
using Foundatio.Queues;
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
}
