using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Validation;
using Foundatio.Caching;
using Foundatio.Repositories.Exceptions;
using Foundatio.Repositories.Utility;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

[Priority(70)]
public sealed class SessionPlugin : EventProcessorPluginBase
{
    private const int MaxStartEventSaveFailures = 3;
    private static readonly TimeSpan _sessionTimeout = TimeSpan.FromMinutes(15);
    private readonly ScopedCacheClient _cache;
    private readonly IEventRepository _eventRepository;
    private readonly UpdateStatsAction _updateStats;
    private readonly AssignToStackAction _assignToStack;
    private readonly LocationPlugin _locationPlugin;
    private readonly ITextSerializer _serializer;

    public SessionPlugin(ICacheClient cacheClient, IEventRepository eventRepository, AssignToStackAction assignToStack, UpdateStatsAction updateStats, LocationPlugin locationPlugin, ITextSerializer serializer, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _cache = new ScopedCacheClient(cacheClient, "session");
        _eventRepository = eventRepository;
        _assignToStack = assignToStack;
        _updateStats = updateStats;
        _locationPlugin = locationPlugin;
        _serializer = serializer;
    }

    public override Task EventBatchProcessingAsync(ICollection<EventContext> contexts)
    {
        var autoSessionEvents = contexts.Where(c => !String.IsNullOrWhiteSpace(c.Event.GetUserIdentity(_serializer, _logger)?.Identity) && String.IsNullOrEmpty(c.Event.GetSessionId())).ToList();
        var manualSessionsEvents = contexts.Where(c => !String.IsNullOrEmpty(c.Event.GetSessionId())).ToList();

        return Task.WhenAll(
            ProcessAutoSessionsAsync(autoSessionEvents),
            ProcessManualSessionsAsync(manualSessionsEvents)
        );
    }

    private async Task ProcessManualSessionsAsync(ICollection<EventContext> contexts)
    {
        var sessions = contexts
            .OrderBy(c => c.Event.Date)
            .GroupBy(c => (ProjectId: c.Project.Id, SessionId: c.Event.GetSessionId()!))
            .ToList();
        if (sessions.Count is 0)
            return;

        foreach (var session in sessions)
        {
            var firstSessionEvent = session.First();
            var lastSessionEvent = session.Last();

            // cancel duplicate start events (1 per session id)
            session.Where(ev => ev.Event.IsSessionStart()).Skip(1).ForEach(ev =>
            {
                _logger.LogInformation("Discarding duplicate session start events");
                ev.IsCancelled = true;
            });
            var sessionStartEvent = session.FirstOrDefault(ev => ev.Event.IsSessionStart());

            // sync the session start event with the first session event.
            if (sessionStartEvent is not null)
                sessionStartEvent.Event.Date = firstSessionEvent.Event.Date;

            // cancel duplicate end events (1 per session id)
            session.Where(ev => ev.Event.IsSessionEnd()).Skip(1).ForEach(ev =>
            {
                _logger.LogInformation("Discarding duplicate session end events");
                ev.IsCancelled = true;
            });
            var sessionEndEvent = session.FirstOrDefault(ev => ev.Event.IsSessionEnd());

            // sync the session end event with the last session event.
            if (sessionEndEvent is not null)
                sessionEndEvent.Event.Date = lastSessionEvent.Event.Date;

            // discard the heartbeat events.
            session.Where(ev => ev.Event.IsSessionHeartbeat()).ForEach(ctx =>
            {
                ctx.IsDiscarded = true;
                ctx.IsCancelled = true;
            });
        }

        // try to update the existing sessions
        var sessionStartEventIds = await UpdateSessionStartEventsAsync(sessions
            .Select(s => new SessionActivity(s.Key.ProjectId, s.Key.SessionId, s.Last().Event.Date.UtcDateTime, s.Any(c => c.Event.IsSessionEnd())))
            .ToList());

        var newSessions = new List<NewSession>();
        foreach (var session in sessions)
        {
            var firstSessionEvent = session.First();
            var lastSessionEvent = session.Last();
            var sessionStartEvent = session.FirstOrDefault(ev => ev.Event.IsSessionStart());
            var sessionEndEvent = session.FirstOrDefault(ev => ev.Event.IsSessionEnd());
            string? sessionStartEventId = sessionStartEventIds.GetValueOrDefault(session.Key);

            // do we already have a session start for this session id?
            if (!String.IsNullOrEmpty(sessionStartEventId) && sessionStartEvent is not null)
            {
                _logger.LogInformation("Discarding duplicate session start event for session: {SessionStartEventId}", sessionStartEventId);
                sessionStartEvent.IsCancelled = true;
            }
            else if (String.IsNullOrEmpty(sessionStartEventId) && sessionStartEvent is not null)
            {
                // no existing session, session start is in the batch
                sessionStartEvent.Event.UpdateSessionStart(lastSessionEvent.Event.Date.UtcDateTime, sessionEndEvent is not null);
                sessionStartEvent.SetProperty("SetSessionStartEventId", true);
            }
            else if (String.IsNullOrEmpty(sessionStartEventId))
            {
                // no session start event found and none in the batch

                // if session end, without any session events, cancel
                if (session.Count(s => !s.IsCancelled) == 1 && firstSessionEvent.Event.IsSessionEnd())
                {
                    _logger.LogInformation("Discarding session end event with no session events");
                    firstSessionEvent.IsCancelled = true;
                    continue;
                }

                newSessions.Add(new NewSession(firstSessionEvent, lastSessionEvent.Event.Date.UtcDateTime, sessionEndEvent is not null));
            }
        }

        await CreateSessionStartEventsAsync(newSessions);
    }

    private async Task ProcessAutoSessionsAsync(ICollection<EventContext> contexts)
    {
        var identityGroups = contexts
            .OrderBy(c => c.Event.Date)
            .GroupBy(c => (c.Event.ProjectId, Environment: c.Event.Environment?.ToLowerInvariant(), Identity: c.Event.GetUserIdentity(_serializer, _logger)?.Identity))
            .Where(g => !String.IsNullOrEmpty(g.Key.Identity))
            .Select(g => (Contexts: g, CacheKey: GetIdentitySessionIdCacheKey(g.First().Project.Id, g.Key.Identity!, g.Key.Environment)))
            .ToList();
        if (identityGroups.Count is 0)
            return;

        var identitySessionIds = await GetSessionValuesAsync(identityGroups.Select(g => g.CacheKey).ToList(), _sessionTimeout);
        var newIdentitySessionIds = new Dictionary<string, string>();
        var newSessions = new List<NewSession>();
        var existingSessions = new List<SessionActivity>();

        foreach (var (identityGroup, identityCacheKey) in identityGroups)
        {
            string projectId = identityGroup.First().Project.Id;

            // group events into sessions (split by session ends)
            foreach (var session in CreateSessionGroups(identityGroup))
            {
                bool isNewSession = false;
                var firstSessionEvent = session.First();
                var lastSessionEvent = session.Last();

                // cancel duplicate start events
                session.Where(ev => ev.Event.IsSessionStart()).Skip(1).ForEach(ev =>
                {
                    _logger.LogInformation("Discarding duplicate session start events");
                    ev.IsCancelled = true;
                });
                var sessionStartEvent = session.FirstOrDefault(ev => ev.Event.IsSessionStart());

                // sync the session start event with the first session event.
                if (sessionStartEvent is not null)
                    sessionStartEvent.Event.Date = firstSessionEvent.Event.Date;

                // discard the heartbeat events.
                session.Where(ev => ev.Event.IsSessionHeartbeat()).ForEach(ctx =>
                {
                    ctx.IsDiscarded = true;
                    ctx.IsCancelled = true;
                });

                string? sessionId = identitySessionIds.GetValueOrDefault(identityCacheKey);

                // if session end, without any session events, cancel
                if (String.IsNullOrEmpty(sessionId) && session.Count == 1 && firstSessionEvent.Event.IsSessionEnd())
                {
                    _logger.LogInformation("Discarding session end event with no session events");
                    firstSessionEvent.IsCancelled = true;
                    continue;
                }

                // no existing session, create a new one
                if (String.IsNullOrEmpty(sessionId))
                {
                    sessionId = ObjectId.GenerateNewId(firstSessionEvent.Event.Date.DateTime).ToString();
                    isNewSession = true;
                }

                session.ForEach(s => s.Event.SetSessionId(sessionId));

                if (isNewSession)
                {
                    if (sessionStartEvent is not null)
                    {
                        sessionStartEvent.Event.UpdateSessionStart(lastSessionEvent.Event.Date.UtcDateTime, lastSessionEvent.Event.IsSessionEnd());
                        sessionStartEvent.SetProperty("SetSessionStartEventId", true);
                    }
                    else
                    {
                        newSessions.Add(new NewSession(firstSessionEvent, lastSessionEvent.Event.Date.UtcDateTime, lastSessionEvent.Event.IsSessionEnd()));
                    }

                    if (!lastSessionEvent.Event.IsSessionEnd())
                        newIdentitySessionIds[identityCacheKey] = sessionId;
                }
                else
                {
                    // we already have a session start, cancel this one
                    if (sessionStartEvent is not null)
                    {
                        _logger.LogInformation("Discarding duplicate session start event");
                        sessionStartEvent.IsCancelled = true;
                    }

                    existingSessions.Add(new SessionActivity(projectId, sessionId, lastSessionEvent.Event.Date.UtcDateTime, lastSessionEvent.Event.IsSessionEnd()));
                }
            }
        }

        // The next event of a session that has no start event starts a new session.
        var failedSessionIds = await CreateSessionStartEventsAsync(newSessions);
        foreach (string cacheKey in newIdentitySessionIds.Where(kvp => failedSessionIds.Contains(kvp.Value)).Select(kvp => kvp.Key).ToList())
            newIdentitySessionIds.Remove(cacheKey);
        if (newIdentitySessionIds.Count > 0)
            await _cache.SetAllAsync(newIdentitySessionIds, _sessionTimeout);

        // An ended session has no start event to find any more, so only its first activity in the batch applies.
        await UpdateSessionStartEventsAsync(existingSessions.DistinctBy(s => (s.ProjectId, s.SessionId)).ToList());
    }

    public override Task EventProcessedAsync(EventContext context)
    {
        if (context.GetProperty("SetSessionStartEventId") is not null)
            return SetSessionStartEventIdAsync(context.Project.Id, context.Event.GetSessionId()!, context.Event.Id);

        return Task.CompletedTask;
    }

    private static List<List<EventContext>> CreateSessionGroups(IEnumerable<EventContext> identityGroup)
    {
        var sessions = new List<List<EventContext>>();
        var currentSession = new List<EventContext>();
        sessions.Add(currentSession);
        foreach (var context in identityGroup)
        {
            currentSession.Add(context);

            // start new session, after session end
            if (context.Event.IsSessionEnd())
            {
                currentSession = new List<EventContext>();
                sessions.Add(currentSession);
            }
        }

        // remove empty sessions
        sessions = sessions.Where(s => s.Count > 0).ToList();
        return sessions;
    }

    private static string GetSessionStartEventIdCacheKey(string projectId, string sessionId)
    {
        return String.Concat(projectId, ":start:", sessionId);
    }

    /// <summary>
    /// Gets the cached values that exist and extends their expiration.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> GetSessionValuesAsync(IReadOnlyCollection<string> cacheKeys, TimeSpan expiresIn)
    {
        var cachedValues = await _cache.GetAllAsync<string>(cacheKeys);
        var values = cachedValues.Where(kvp => kvp.Value.HasValue && !String.IsNullOrEmpty(kvp.Value.Value)).ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Value!, StringComparer.Ordinal);
        if (values.Count > 0)
            await _cache.SetAllExpirationAsync(values.Keys.ToDictionary(key => key, _ => (TimeSpan?)expiresIn));

        return values;
    }

    private Task<bool> SetSessionStartEventIdAsync(string projectId, string sessionId, string eventId)
    {
        return _cache.SetAsync<string>(GetSessionStartEventIdCacheKey(projectId, sessionId), eventId, TimeSpan.FromDays(1));
    }

    private static string GetIdentitySessionIdCacheKey(string projectId, string identity, string? environment)
    {
        if (environment is not null)
        {
            return String.Concat(projectId, ":environment:", environment.ToSHA1(), ":identity:", identity.ToSHA1());
        }

        return String.Concat(projectId, ":identity:", identity.ToSHA1());
    }

    /// <summary>
    /// Creates the start events of new sessions. Returns the ids of the sessions that have no start event because creating it failed.
    /// </summary>
    private async Task<IReadOnlySet<string>> CreateSessionStartEventsAsync(IReadOnlyCollection<NewSession> sessions)
    {
        var failedSessionIds = sessions.Select(s => s.FirstEvent.Event.GetSessionId()!).ToHashSet(StringComparer.Ordinal);
        var startEventContexts = new List<EventContext>(sessions.Count);
        foreach (var session in sessions)
        {
            try
            {
                var context = session.FirstEvent;
                var startEvent = context.Event.ToSessionStartEvent(_serializer, _logger, session.LastActivityUtc, session.HasEnded, context.Organization.HasPremiumFeatures, context.IncludePrivateInformation);
                startEventContexts.Add(new EventContext(startEvent, context.Organization, context.Project));
            }
            catch (Exception ex)
            {
                // Clients choose their own session ids, so one invalid id must not affect the other sessions.
                _logger.LogError(ex, "Unable to create session start event: {Message}", ex.Message);
            }
        }

        if (_assignToStack.Enabled && startEventContexts.Count > 0)
        {
            try
            {
                await _assignToStack.ProcessBatchAsync(startEventContexts);
            }
            catch (Exception ex)
            {
                // The sessions that already exist still have to be updated.
                _logger.LogError(ex, "Unable to assign session start events to stacks: {Message}", ex.Message);
                return failedSessionIds;
            }
        }

        foreach (var context in startEventContexts.Where(c => c.HasError))
            _logger.LogError(context.Exception, "Unable to assign session start event to a stack: {Message}", context.ErrorMessage);

        startEventContexts.RemoveAll(c => c.HasError);
        if (startEventContexts.Count is 0)
            return failedSessionIds;

        if (_updateStats.Enabled)
            await _updateStats.ProcessBatchAsync(startEventContexts);

        var savedEventIds = await AddSessionStartEventsAsync(startEventContexts.Select(c => c.Event).ToList());
        startEventContexts.RemoveAll(c => !savedEventIds.Contains(c.Event.Id));
        if (startEventContexts.Count is 0)
            return failedSessionIds;

        // Remember the start events before anything else can fail. A session without a known start event gets another one.
        await _cache.SetAllAsync(startEventContexts.ToDictionary(c => GetSessionStartEventIdCacheKey(c.Project.Id, c.Event.GetSessionId()!), c => c.Event.Id), TimeSpan.FromDays(1));
        failedSessionIds.ExceptWith(startEventContexts.Select(c => c.Event.GetSessionId()!));

        if (_locationPlugin.Enabled)
        {
            try
            {
                await _locationPlugin.EventBatchProcessedAsync(startEventContexts);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to queue locations of session start events: {Message}", ex.Message);
            }
        }

        return failedSessionIds;
    }

    private async Task<IReadOnlySet<string>> AddSessionStartEventsAsync(IReadOnlyCollection<PersistentEvent> startEvents)
    {
        try
        {
            await _eventRepository.AddAsync(startEvents);
            return startEvents.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to save session start events together, saving them one by one: {Message}", ex.Message);
        }

        int failures = 0;
        var savedEvents = await GetSavedEventsAsync(startEvents.Select(e => e.Id));
        var savedEventIds = savedEvents.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var startEvent in startEvents.Where(e => !savedEventIds.Contains(e.Id)).ToList())
        {
            try
            {
                await _eventRepository.AddAsync(startEvent);
            }
            catch (DuplicateDocumentException)
            {
                // The request for all events saved this one, but it could not be read.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to save session start event: {Message}", ex.Message);

                // Several failures mean that Elasticsearch is not working. Waiting for the rest could take longer than the queue holds this post for us. An invalid event says nothing about the others.
                if (ex is not MiniValidatorException && ++failures is MaxStartEventSaveFailures)
                    break;

                continue;
            }

            savedEventIds.Add(startEvent.Id);
        }

        return savedEventIds;
    }

    /// <summary>
    /// Reads the events again after a request for all of them failed, because it can have saved some of them.
    /// </summary>
    private async Task<IReadOnlyCollection<PersistentEvent>> GetSavedEventsAsync(IEnumerable<string> eventIds)
    {
        try
        {
            return await _eventRepository.GetByIdsAsync(eventIds.ToArray());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to read saved session start events: {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Records the last activity of the sessions that have a known start event, and returns the ids of those start events.
    /// </summary>
    private async Task<IReadOnlyDictionary<(string ProjectId, string SessionId), string>> UpdateSessionStartEventsAsync(IReadOnlyCollection<SessionActivity> sessions)
    {
        var sessionStartEventIds = new Dictionary<(string ProjectId, string SessionId), string>();
        if (sessions.Count is 0)
            return sessionStartEventIds;

        var cachedEventIds = await GetSessionValuesAsync(sessions.Select(s => GetSessionStartEventIdCacheKey(s.ProjectId, s.SessionId)).ToList(), TimeSpan.FromDays(1));
        var activities = new List<SessionStartActivity>();
        foreach (var session in sessions)
        {
            if (!cachedEventIds.TryGetValue(GetSessionStartEventIdCacheKey(session.ProjectId, session.SessionId), out string? eventId))
                continue;

            sessionStartEventIds.Add((session.ProjectId, session.SessionId), eventId);
            activities.Add(new SessionStartActivity(eventId, session.LastActivityUtc, session.HasEnded));
        }

        if (activities.Count is 0)
            return sessionStartEventIds;

        SessionStartUpdateResult result;
        try
        {
            result = await _eventRepository.UpdateSessionStartLastActivityAsync(activities);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to update every session start event: {Message}", ex.Message);

            // Only forget a session when its end was saved, because the next activity would undo that. Any other start event is still needed.
            var savedEvents = await GetSavedEventsAsync(activities.Select(a => a.EventId));
            var eventIds = activities.Select(a => a.EventId).ToHashSet(StringComparer.Ordinal);
            result = new SessionStartUpdateResult(eventIds, eventIds.Except(savedEvents.Where(e => e.HasSessionEndTime()).Select(e => e.Id), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal));
        }

        // Keep a start event that could not be read or saved, even for an ended session.
        var keysToRemove = sessions
            .Where(s => sessionStartEventIds.TryGetValue((s.ProjectId, s.SessionId), out string? eventId) && !result.UnreadableIds.Contains(eventId) && (s.HasEnded || !result.UpdatedIds.Contains(eventId)))
            .Select(s => GetSessionStartEventIdCacheKey(s.ProjectId, s.SessionId))
            .ToList();
        if (keysToRemove.Count > 0)
            await _cache.RemoveAllAsync(keysToRemove);

        return sessionStartEventIds;
    }

    private sealed record NewSession(EventContext FirstEvent, DateTime LastActivityUtc, bool HasEnded);

    private sealed record SessionActivity(string ProjectId, string SessionId, DateTime LastActivityUtc, bool HasEnded);
}
