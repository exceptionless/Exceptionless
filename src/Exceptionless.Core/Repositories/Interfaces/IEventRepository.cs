using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories.Queries;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;

namespace Exceptionless.Core.Repositories;

public interface IEventRepository : IRepositoryOwnedByOrganizationAndProject<PersistentEvent>
{
    Task<FindResults<PersistentEvent>> GetByReferenceIdAsync(string projectId, string referenceId);

    /// <summary>
    /// The project's most recent errors, newest first, one page at a time, because an event can be large. The events only
    /// have the given data and what stacking them needs: their id, stack, type, message and date.
    /// </summary>
    /// <param name="projectId">The project.</param>
    /// <param name="limit">The most errors to read.</param>
    /// <param name="dataKeys">The event data to read, as keys or paths such as <c>@error.platform</c>.</param>
    IAsyncEnumerable<IReadOnlyCollection<PersistentEvent>> GetRecentErrorsAsync(string projectId, int limit, IReadOnlyCollection<string> dataKeys);

    /// <summary>The stack's most recent errors, newest first, with only the given data. Empty when its last ones are long gone.</summary>
    Task<IReadOnlyCollection<PersistentEvent>> GetRecentErrorsByStackAsync(Stack stack, int limit, IReadOnlyCollection<string> dataKeys);

    /// <summary>When the first and last of the stack's events happened, without the ones that have any of the signatures.</summary>
    Task<(DateTime? FirstOccurrenceUtc, DateTime? LastOccurrenceUtc)> GetOccurrenceDatesAsync(Stack stack, IReadOnlyCollection<string> excludedSignatures);

    /// <summary>How many events a separated stack gets back that were only counted on the other stack.</summary>
    Task<long> CountSinceMergeAsync(Stack separated, string targetStackId, DateTime mergedUtc);

    /// <summary>Moves every event of stacks that were merged to the stack they were merged into.</summary>
    /// <returns>How many events moved.</returns>
    Task<long> MoveToStackAsync(IReadOnlyCollection<Stack> merged, string targetStackId);

    /// <summary>Moves the events that have a separated stack's signatures back to it.</summary>
    /// <returns>How many events moved.</returns>
    Task<long> MoveFromStackAsync(Stack separated, string targetStackId);
    Task<PreviousAndNextEventIdResult> GetPreviousAndNextEventIdsAsync(PersistentEvent ev, AppFilter? systemFilter = null, DateTime? utcStart = null, DateTime? utcEnd = null);
    Task<FindResults<PersistentEvent>> GetOpenSessionsAsync(DateTime createdBeforeUtc, CommandOptionsDescriptor<PersistentEvent>? options = null);
    Task<bool> UpdateSessionStartLastActivityAsync(string id, DateTime lastActivityUtc, bool isSessionEnd = false, bool hasError = false, bool sendNotifications = true);
    Task<long> RemoveAllByOrganizationAndClientIpAsync(string organizationId, string? clientIpAddress, DateTime? startUtc, DateTime? endUtc, CommandOptionsDescriptor<PersistentEvent>? options = null);
    Task<long> RemoveAllByProjectAndClientIpAsync(string organizationId, string projectId, string clientIpAddress, DateTime? startUtc, DateTime? endUtc, CommandOptionsDescriptor<PersistentEvent>? options = null);
    Task<long> RemoveAllByStackIdsAsync(string[] stackIds);

    /// <summary>
    /// Pages the distinct stack ids of the events that match the query in ascending id order. The position is the last id of the
    /// previous page, so paging stays correct while events or stacks change between pages.
    /// </summary>
    Task<IdPage> GetStackIdPageAsync(IRepositoryQuery query, string? afterStackId, int size);

    /// <summary>
    /// Pages the ids of the events that match the query in the order of the query's sort. The cursor is the sort position of the last
    /// event of the previous page. Throws when the search answered only partly (failed shards or a timeout).
    /// </summary>
    Task<IdPage> GetEventIdPageAsync(IRepositoryQuery query, string? cursor, int size);

    /// <summary>Approximately how many distinct stacks the events matching the query belong to.</summary>
    Task<long> CountStacksAsync(IRepositoryQuery query);
}

/// <summary>A page of ids. <see cref="NextCursor"/> is null when there are no more pages.</summary>
public record IdPage(IReadOnlyList<string> Ids, string? NextCursor);

public static class EventRepositoryExtensions
{
    public static async Task<PreviousAndNextEventIdResult?> GetPreviousAndNextEventIdsAsync(this IEventRepository repository, string id, AppFilter? systemFilter = null, DateTime? utcStart = null, DateTime? utcEnd = null)
    {
        var ev = await repository.GetByIdAsync(id, o => o.Cache());
        if (ev is null)
            return null;

        return await repository.GetPreviousAndNextEventIdsAsync(ev, systemFilter, utcStart, utcEnd);
    }
}
