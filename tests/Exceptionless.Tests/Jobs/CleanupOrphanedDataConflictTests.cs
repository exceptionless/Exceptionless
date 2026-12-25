using Exceptionless.Core.Jobs;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Tests.Utility;
using Foundatio.Jobs;
using Foundatio.Repositories;
using Foundatio.Repositories.Utility;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using LogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace Exceptionless.Tests.Jobs;

// These tests need event indexes that nothing refreshes. Every other integration test refreshes all indexes of the shared
// Elasticsearch server when it starts, so none may run at the same time.
[CollectionDefinition(nameof(CleanupOrphanedDataConflictTests), DisableParallelization = true)]
[Collection(nameof(CleanupOrphanedDataConflictTests))]
public sealed class CleanupOrphanedDataConflictTests(ITestOutputHelper output, AppWebHostFactory factory) : IntegrationTestsBase(output, factory)
{
    [Fact]
    public async Task DeleteOrphanedEventsByStack_VersionConflict_DeletesTheRestAndRetriesLater()
    {
        // Arrange - An unrefreshed update leaves the delete query with a stale version of one event
        var eventRepository = GetService<IEventRepository>();
        var events = await AddOrphanedEventsAsync(3);
        var job = CreateLoggedJob();

        // Act
        await RunWithoutRefreshAsync(async () =>
        {
            await eventRepository.SaveAsync(events[0]);
            await job.DeleteOrphanedEventsByStackAsync(new JobContext(TestCancellationToken));
        });
        long remainingAfterConflict = await eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());
        await job.DeleteOrphanedEventsByStackAsync(new JobContext(TestCancellationToken));
        long remainingAfterRetry = await eventRepository.CountAsync(o => o.IncludeSoftDeletes().ImmediateConsistency());

        // Assert
        Assert.Equal(1, remainingAfterConflict);
        Assert.Single(Log.LogEntries, e => e.LogLevel is LogLevel.Warning && e.Message.Contains("version conflicts"));
        Assert.Equal(0, remainingAfterRetry);
    }

    [Fact]
    public async Task RunAsync_EventsMissingEveryParent_ReportsNoVersionConflicts()
    {
        // Arrange - Without a refresh after the delete, later phases still see the deleted events
        await AddOrphanedEventsAsync(3);
        var job = CreateLoggedJob();

        // Act
        JobResult? result = null;
        await RunWithoutRefreshAsync(async () => result = await job.RunAsync(TestCancellationToken));

        // Assert
        Assert.True(result?.IsSuccess, result?.Message);
        Assert.DoesNotContain(Log.LogEntries, e => e.Message.Contains("version conflicts"));
    }

    private CleanupOrphanedDataJob CreateLoggedJob() => ActivatorUtilities.CreateInstance<CleanupOrphanedDataJob>(GetService<IServiceProvider>(), Log);

    private async Task<PersistentEvent[]> AddOrphanedEventsAsync(int count)
    {
        var events = GetService<EventData>().GenerateEvents(count, TestConstants.OrganizationId, TestConstants.ProjectId, ObjectId.GenerateNewId().ToString()).ToArray();
        await GetService<IEventRepository>().AddAsync(events, o => o.ImmediateConsistency());

        return events;
    }

    private async Task RunWithoutRefreshAsync(Func<Task> action)
    {
        var configuration = GetService<ExceptionlessElasticConfiguration>();
        string indexes = $"{configuration.Events.VersionedName}-*";
        await configuration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.RefreshInterval(-1)), TestCancellationToken);

        try
        {
            await action();
        }
        finally
        {
            await configuration.Client.Indices.PutSettingsAsync<PersistentEvent>(indexes, s => s.Settings(i => i.RefreshInterval("1s")), TestCancellationToken);
        }
    }
}
