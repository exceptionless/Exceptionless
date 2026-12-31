using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;
using Foundatio.AsyncEx;
using Foundatio.Caching;
using Foundatio.Serializer;

namespace Exceptionless.Core.Services;

/// <summary>
/// Keeps projects within <see cref="Project.MaxEventsPerMonth"/> and <see cref="Project.MaxEventsPercent"/> while several workers save events at the same time.
/// </summary>
/// <remarks>
/// Usage counters only change after events are saved, so workers that check them at the same time can exceed the limit
/// together. A worker therefore reserves events before it saves them. The month's accepted events and open reservations
/// are one cache value that is only replaced when it has not changed, so every worker sees every other reservation.
/// The value is rebuilt from usage when it is missing. Projects without a limit never touch the cache.
/// Events count in the month they are saved in, so a new month starts with the reservations that are still open.
/// </remarks>
public class ProjectEventLimitService(UsageService usageService, ICacheClient cacheClient, ITextSerializer serializer, TimeProvider timeProvider)
{
    // Longer than the event post queue holds a post for one worker, so a reservation only expires after its worker died.
    private static readonly TimeSpan _reservationLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _stateLifetime = TimeSpan.FromHours(8);

    // Redis replaces a value atomically. The in-memory cache does not: two threads could both succeed and lose an update.
    private readonly AsyncLock _saveLock = new();

    /// <summary>
    /// Reserves up to <paramref name="eventCount"/> events and returns how many the project can still accept.
    /// Reserving again for the same post, such as after a redelivery, replaces its earlier reservation.
    /// </summary>
    public async Task<int> ReserveAsync(Project project, string postId, int eventCount)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrEmpty(postId);
        ArgumentOutOfRangeException.ThrowIfNegative(eventCount);

        if (!project.HasEventLimit())
            return eventCount;

        int limit = project.MaxEventsPerMonth ?? -1;
        if (project.MaxEventsPercent is not null)
            limit = UsageService.GetProjectEventLimit(project.MaxEventsPerMonth, project.MaxEventsPercent, await usageService.GetMaxEventsPerMonthAsync(project.OrganizationId));

        // A percentage of an unlimited plan is unlimited.
        if (limit < 0)
            return eventCount;

        int reserved = 0;
        await UpdateStateAsync(project, postId, state =>
        {
            // Posts that started before the limit was added are only in the saved usage. This worker's clock can still be in the previous month.
            state.Accepted = Math.Max(state.Accepted, project.GetUsage(state.MonthUtc).Total);

            int eventsLeft = limit - state.Accepted - state.Reservations.Sum(r => r.EventCount);
            reserved = Math.Clamp(eventsLeft, 0, eventCount);
            if (reserved > 0)
                state.Reservations.Add(new Reservation(postId, reserved, timeProvider.GetUtcNow().UtcDateTime.Add(_reservationLifetime)));
        });

        return reserved;
    }

    /// <summary>
    /// Replaces the post's reservation with the number of events that were saved. The rest can be used by other posts.
    /// Call this before the usage counters are incremented because a missing state is rebuilt from them.
    /// </summary>
    public Task CompleteAsync(Project project, string postId, int savedEventCount)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrEmpty(postId);
        ArgumentOutOfRangeException.ThrowIfNegative(savedEventCount);

        if (!project.HasEventLimit())
            return Task.CompletedTask;

        return UpdateStateAsync(project, postId, state => state.Accepted += savedEventCount);
    }

    /// <summary>
    /// Forgets the project's state. Call this when a limit is added, because events are not tracked without one.
    /// </summary>
    public Task ResetAsync(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);

        return cacheClient.RemoveAsync(GetStateKey(project));
    }

    private async Task UpdateStateAsync(Project project, string postId, Action<LimitState> update)
    {
        string key = GetStateKey(project);
        while (true)
        {
            var current = await cacheClient.GetAsync<string>(key);
            var state = current.HasValue ? serializer.Deserialize<LimitState>(current.Value) : null;

            // A worker whose clock is behind keeps using a month that another worker already started.
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var monthUtc = utcNow.StartOfMonth();
            if (state is null || state.MonthUtc.IsBefore(monthUtc))
                state = await CreateStateAsync(project, monthUtc, state?.Reservations ?? []);

            state.Reservations.RemoveAll(r => String.Equals(r.PostId, postId, StringComparison.Ordinal) || r.ExpiresUtc.IsBeforeOrEqual(utcNow));
            update(state);

            // Losing a race means that another worker changed the state, so apply the update to the new state.
            string updated = serializer.SerializeToString(state)!;
            using (await _saveLock.LockAsync())
            {
                bool isSaved = current.HasValue
                    ? String.Equals(updated, current.Value, StringComparison.Ordinal) || await cacheClient.ReplaceIfEqualAsync(key, updated, current.Value, _stateLifetime)
                    : await cacheClient.AddAsync(key, updated, _stateLifetime);
                if (isSaved)
                    return;
            }
        }
    }

    private async Task<LimitState> CreateStateAsync(Project project, DateTime monthUtc, List<Reservation> reservations)
    {
        var usage = await usageService.GetUsageAsync(project.OrganizationId, project.Id);
        return new LimitState { MonthUtc = monthUtc, Accepted = usage.CurrentUsage.Total, Reservations = reservations };
    }

    private static string GetStateKey(Project project)
    {
        return $"usage:project-limit:{project.Id}";
    }

    private sealed record LimitState
    {
        public DateTime MonthUtc { get; init; }
        public int Accepted { get; set; }
        public List<Reservation> Reservations { get; init; } = [];
    }

    private sealed record Reservation(string PostId, int EventCount, DateTime ExpiresUtc);
}
