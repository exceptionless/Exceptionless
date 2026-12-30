using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Repositories;
using Foundatio.Caching;
using Foundatio.Repositories.Utility;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

[Priority(70)]
public sealed class SessionPlugin : EventProcessorPluginBase
{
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
        var sessionIdGroups = contexts
            .OrderBy(c => c.Event.Date)
            .GroupBy(c => c.Event.GetSessionId());

        foreach (var session in sessionIdGroups)
        {
            if (String.IsNullOrEmpty(session.Key))
                continue;

            string projectId = session.First().Project.Id;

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

            // try to update an existing session
            string? sessionStartEventId = await UpdateSessionStartEventAsync(projectId, session.Key, lastSessionEvent.Event.Date.UtcDateTime, sessionEndEvent is not null);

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

                // create a new session start event
                await CreateSessionStartEventAsync(firstSessionEvent, lastSessionEvent.Event.Date.UtcDateTime, sessionEndEvent is not null);
            }
        }
    }

    private async Task ProcessAutoSessionsAsync(ICollection<EventContext> contexts)
    {
        var identityGroups = contexts
            .OrderBy(c => c.Event.Date)
            .GroupBy(c => (c.Event.ProjectId, Environment: c.Event.Environment?.ToLowerInvariant(), Identity: c.Event.GetUserIdentity(_serializer, _logger)?.Identity));

        foreach (var identityGroup in identityGroups)
        {
            if (String.IsNullOrEmpty(identityGroup.Key.Identity))
                continue;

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

                string? sessionId = await GetIdentitySessionIdAsync(projectId, identityGroup.Key.Identity, identityGroup.Key.Environment);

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
                        await CreateSessionStartEventAsync(firstSessionEvent, lastSessionEvent.Event.Date.UtcDateTime, lastSessionEvent.Event.IsSessionEnd());
                    }

                    if (!lastSessionEvent.Event.IsSessionEnd())
                        await SetIdentitySessionIdAsync(projectId, identityGroup.Key.Identity, sessionId, identityGroup.Key.Environment);
                }
                else
                {
                    // we already have a session start, cancel this one
                    if (sessionStartEvent is not null)
                    {
                        _logger.LogInformation("Discarding duplicate session start event");
                        sessionStartEvent.IsCancelled = true;
                    }

                    await UpdateSessionStartEventAsync(projectId, sessionId, lastSessionEvent.Event.Date.UtcDateTime, lastSessionEvent.Event.IsSessionEnd());
                }
            }
        }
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

    private async Task<string?> GetSessionStartEventIdAsync(string projectId, string sessionId)
    {
        string cacheKey = GetSessionStartEventIdCacheKey(projectId, sessionId);
        string? eventId = await _cache.GetAsync<string?>(cacheKey, null);
        if (!String.IsNullOrEmpty(eventId))
            await _cache.SetExpirationAsync(cacheKey, TimeSpan.FromDays(1));

        return eventId;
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

    private async Task<string?> GetIdentitySessionIdAsync(string projectId, string identity, string? environment)
    {
        string cacheKey = GetIdentitySessionIdCacheKey(projectId, identity, environment);
        string? sessionId = await _cache.GetAsync<string?>(cacheKey, null);
        if (!String.IsNullOrEmpty(sessionId))
        {
            await Task.WhenAll(
                _cache.SetExpirationAsync(cacheKey, _sessionTimeout),
                _cache.SetExpirationAsync(GetSessionStartEventIdCacheKey(projectId, sessionId), TimeSpan.FromDays(1))
            );
        }

        return sessionId;
    }

    private Task<bool> SetIdentitySessionIdAsync(string projectId, string identity, string sessionId, string? environment)
    {
        return _cache.SetAsync<string>(GetIdentitySessionIdCacheKey(projectId, identity, environment), sessionId, _sessionTimeout);
    }

    private async Task<PersistentEvent> CreateSessionStartEventAsync(EventContext startContext, DateTime? lastActivityUtc, bool? isSessionEnd)
    {
        var startEvent = startContext.Event.ToSessionStartEvent(_serializer, _logger, lastActivityUtc, isSessionEnd, startContext.Organization.HasPremiumFeatures, startContext.IncludePrivateInformation);
        var startEventContexts = new List<EventContext> {
                new(startEvent, startContext.Organization, startContext.Project)
            };

        if (_assignToStack.Enabled)
            await _assignToStack.ProcessBatchAsync(startEventContexts);

        // The action stores the error on the context. Without a stack, the next steps would fail with an error that hides it.
        var stackContext = startEventContexts.Single();
        if (stackContext.HasError)
            throw new InvalidOperationException($"Unable to assign a stack to the session start event: {stackContext.ErrorMessage}", stackContext.Exception);

        if (_updateStats.Enabled)
            await _updateStats.ProcessBatchAsync(startEventContexts);
        await _eventRepository.AddAsync(startEvent);
        if (_locationPlugin.Enabled)
            await _locationPlugin.EventBatchProcessedAsync(startEventContexts);

        await SetSessionStartEventIdAsync(startContext.Project.Id, startContext.Event.GetSessionId()!, startEvent.Id);
        return startEvent;
    }

    private async Task<string?> UpdateSessionStartEventAsync(string projectId, string sessionId, DateTime lastActivityUtc, bool isSessionEnd = false, bool hasError = false)
    {
        string? sessionStartEventId = await GetSessionStartEventIdAsync(projectId, sessionId);
        if (!String.IsNullOrEmpty(sessionStartEventId))
        {
            bool isValidSessionStartEvent = await _eventRepository.UpdateSessionStartLastActivityAsync(sessionStartEventId, lastActivityUtc, isSessionEnd, hasError);
            if (!isValidSessionStartEvent || isSessionEnd)
                await _cache.RemoveAsync(GetSessionStartEventIdCacheKey(projectId, sessionId));
        }

        return sessionStartEventId;
    }
}
