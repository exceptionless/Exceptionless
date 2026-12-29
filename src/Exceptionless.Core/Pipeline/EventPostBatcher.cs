using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;

namespace Exceptionless.Core.Pipeline;

/// <summary>
/// Lets small event posts of the same project share a pipeline run. A post starts right away, unless its project already has several runs in
/// progress. Then it waits and shares the next run with the other posts that wait.
/// </summary>
internal sealed class EventPostBatcher(Func<ICollection<EventContext>, Task> runAsync)
{
    internal const int MaxEventsPerPost = 25;
    internal const int MaxEventsPerRun = 250;
    internal const int MaxRunsPerProject = 4;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, ProjectPosts> _projects = new(StringComparer.Ordinal);

    /// <summary>
    /// A post that failed before runs on its own, so it cannot fail other posts again.
    /// </summary>
    public static bool CanShareRun(ICollection<EventContext> contexts)
    {
        return contexts.Count is > 0 and <= MaxEventsPerPost && contexts.First().EventPostInfo is EventPost { IsRetry: false };
    }

    /// <summary>
    /// Runs the events of one post. Completes when its run is done.
    /// </summary>
    public Task RunAsync(ICollection<EventContext> contexts)
    {
        string projectId = contexts.First().Project.Id;
        var post = new WaitingPost(contexts);
        lock (_lock)
        {
            if (!_projects.TryGetValue(projectId, out var project))
                _projects.Add(projectId, project = new ProjectPosts());

            project.WaitingPosts.Enqueue(post);
            if (project.RunCount is MaxRunsPerProject)
                return post.Completion.Task;

            project.RunCount++;
        }

        _ = RunWaitingPostsAsync(projectId);
        return post.Completion.Task;
    }

    private async Task RunWaitingPostsAsync(string projectId)
    {
        while (TakeWaitingPosts(projectId) is { Count: > 0 } posts)
        {
            try
            {
                await runAsync(posts.Count is 1 ? posts[0].Contexts : posts.SelectMany(p => p.Contexts).ToList());
                posts.ForEach(p => p.Completion.SetResult());
            }
            catch (Exception ex)
            {
                // The job drops a post for some exceptions. That is only right when the post caused the exception itself.
                var error = posts.Count is 1 ? ex : new InvalidOperationException($"The run shared by {posts.Count} event posts failed: {ex.Message}", ex);
                posts.ForEach(p => p.Completion.SetException(error));
            }
        }
    }

    private List<WaitingPost> TakeWaitingPosts(string projectId)
    {
        var posts = new List<WaitingPost>();
        lock (_lock)
        {
            var project = _projects[projectId];
            int eventCount = 0;
            while (project.WaitingPosts.TryPeek(out var post) && eventCount + post.Contexts.Count <= MaxEventsPerRun
                // A run uses the organization and project of its first post, so posts that loaded different settings cannot share one.
                && (posts.Count is 0 || (post.Organization.UpdatedUtc == posts[0].Organization.UpdatedUtc && post.Project.UpdatedUtc == posts[0].Project.UpdatedUtc)))
            {
                posts.Add(project.WaitingPosts.Dequeue());
                eventCount += post.Contexts.Count;
            }

            if (posts.Count is 0 && --project.RunCount is 0)
                _projects.Remove(projectId);
        }

        return posts;
    }

    private sealed class ProjectPosts
    {
        public Queue<WaitingPost> WaitingPosts { get; } = new();
        public int RunCount { get; set; }
    }

    private sealed record WaitingPost(ICollection<EventContext> Contexts)
    {
        public Organization Organization { get; } = Contexts.First().Organization;
        public Project Project { get; } = Contexts.First().Project;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
