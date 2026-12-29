using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class EventPostBatcherTests : TestWithLoggingBase
{
    private readonly List<ICollection<EventContext>> _runs = [];
    private readonly TaskCompletionSource _firstRunsCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly EventPostBatcher _batcher;
    private Exception? _exception;

    public EventPostBatcherTests(ITestOutputHelper output) : base(output)
    {
        _batcher = new EventPostBatcher(async contexts =>
        {
            int runNumber;
            lock (_runs)
            {
                _runs.Add(contexts);
                runNumber = _runs.Count;
            }

            if (runNumber <= EventPostBatcher.MaxRunsPerProject)
                await _firstRunsCompleted.Task.WaitAsync(TestCancellationToken);
            else if (_exception is not null)
                throw _exception;
        });
    }

    [Theory]
    [InlineData(1, false, true)]
    [InlineData(EventPostBatcher.MaxEventsPerPost, false, true)]
    [InlineData(EventPostBatcher.MaxEventsPerPost + 1, false, false)]
    [InlineData(1, true, false)]
    [InlineData(0, false, false)]
    public void CanShareRun_PostSizeAndRetry_OnlyAllowsSmallNewPosts(int eventCount, bool isRetry, bool expected)
    {
        // Arrange
        var contexts = CreatePost(eventCount, isRetry: isRetry);

        // Act
        bool canShareRun = EventPostBatcher.CanShareRun(contexts);

        // Assert
        Assert.Equal(expected, canShareRun);
    }

    [Fact]
    public async Task RunAsync_ProjectIsBusy_WaitingPostsShareNextRun()
    {
        // Arrange
        var busy = StartFirstRuns();
        var waitingPosts = new[] { CreatePost(1), CreatePost(2), CreatePost(3) };
        var otherProject = CreatePost(1, "other-project");

        // Act
        var waiting = waitingPosts.Append(otherProject).Select(_batcher.RunAsync).ToList();
        int startedRuns = _runs.Count;
        _firstRunsCompleted.SetResult();
        await Task.WhenAll([.. busy, .. waiting]);

        // Assert
        Assert.Equal(EventPostBatcher.MaxRunsPerProject + 1, startedRuns);
        Assert.Same(otherProject, _runs[EventPostBatcher.MaxRunsPerProject]);
        Assert.Equal(waitingPosts.SelectMany(p => p), Assert.Single(_runs.Skip(startedRuns)));
    }

    [Fact]
    public async Task RunAsync_ManyWaitingPosts_LimitsRunSizeAndRunsEveryPostOnce()
    {
        // Arrange
        var busy = StartFirstRuns();
        var waitingPosts = Enumerable.Range(0, 25).Select(_ => CreatePost(EventPostBatcher.MaxEventsPerPost)).ToList();

        // Act
        var waiting = waitingPosts.Select(_batcher.RunAsync).ToList();
        _firstRunsCompleted.SetResult();
        await Task.WhenAll([.. busy, .. waiting]);

        // Assert
        var sharedRuns = _runs.Skip(EventPostBatcher.MaxRunsPerProject).ToList();
        Assert.All(sharedRuns, run => Assert.InRange(run.Count, 1, EventPostBatcher.MaxEventsPerRun));
        Assert.Equal(waitingPosts.SelectMany(p => p).ToHashSet(), sharedRuns.SelectMany(run => run).ToHashSet());
        Assert.Equal(waitingPosts.Sum(p => p.Count), sharedRuns.Sum(run => run.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_SettingsChangeWhilePostsWait_PostsWithDifferentSettingsRunSeparately(bool isOrganizationChange)
    {
        // Arrange
        var busy = StartFirstRuns();
        var changedUtc = new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc);
        var oldPosts = new[] { CreatePost(1), CreatePost(1) };
        var newPosts = new[] { CreatePost(1), CreatePost(1) };
        foreach (var context in newPosts.SelectMany(p => p))
        {
            if (isOrganizationChange)
                context.Organization.UpdatedUtc = changedUtc;
            else
                context.Project.UpdatedUtc = changedUtc;
        }

        // Act
        var waiting = oldPosts.Concat(newPosts).Select(_batcher.RunAsync).ToList();
        _firstRunsCompleted.SetResult();
        await Task.WhenAll([.. busy, .. waiting]);

        // Assert
        var sharedRuns = _runs.Skip(EventPostBatcher.MaxRunsPerProject).ToList();
        Assert.Equal(2, sharedRuns.Count);
        Assert.Contains(sharedRuns, run => run.SequenceEqual(oldPosts.SelectMany(p => p)));
        Assert.Contains(sharedRuns, run => run.SequenceEqual(newPosts.SelectMany(p => p)));
    }

    [Theory]
    [InlineData(1, typeof(ArgumentException))]
    [InlineData(2, typeof(InvalidOperationException))] // The job drops posts for an ArgumentException, but only one of them caused it.
    public async Task RunAsync_RunFails_EveryPostGetsException(int waitingPostCount, Type expectedException)
    {
        // Arrange
        _exception = new ArgumentException("One event is not valid");
        var busy = StartFirstRuns();

        // Act
        var waiting = Enumerable.Range(0, waitingPostCount).Select(_ => _batcher.RunAsync(CreatePost(1))).ToList();
        _firstRunsCompleted.SetResult();
        await Task.WhenAll(busy);
        var exceptions = await Task.WhenAll(waiting.Select(run => Record.ExceptionAsync(() => run).AsTask()));

        // Assert
        Assert.All(exceptions, exception => Assert.IsType(expectedException, exception));
    }

    private List<Task> StartFirstRuns() => Enumerable.Range(0, EventPostBatcher.MaxRunsPerProject).Select(_ => _batcher.RunAsync(CreatePost(1))).ToList();

    private static List<EventContext> CreatePost(int eventCount, string projectId = "project", bool isRetry = false)
    {
        var post = new EventPost(false) { IsRetry = isRetry };
        var organization = new Organization { Id = "organization" };
        var project = new Project { Id = projectId };
        return Enumerable.Range(0, eventCount).Select(_ => new EventContext(new PersistentEvent(), organization, project, post)).ToList();
    }
}
