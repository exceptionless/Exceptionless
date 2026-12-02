using System.Text;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventParser;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Services;
using Exceptionless.Core.Validation;
using Foundatio.Jobs;
using Foundatio.Queues;
using Foundatio.Repositories;
using Foundatio.Repositories.Exceptions;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Jobs;

[Job(Description = "Processes queued events.", InitialDelay = "2s")]
public class EventPostsJob : QueueJobBase<EventPost>
{
    private readonly long _maximumEventPostFileSize;
    private readonly long _maximumUncompressedEventPostSize;

    private readonly EventPostService _eventPostService;
    private readonly EventParserPluginManager _eventParserPluginManager;
    private readonly EventPipeline _eventPipeline;
    private readonly UsageService _usageService;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly ITextSerializer _serializer;
    private readonly AppOptions _appOptions;

    public EventPostsJob(IQueue<EventPost> queue, EventPostService eventPostService, EventParserPluginManager eventParserPluginManager, EventPipeline eventPipeline, UsageService usageService, IOrganizationRepository organizationRepository, IProjectRepository projectRepository, ITextSerializer serializer, AppOptions appOptions, TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider, ILoggerFactory loggerFactory) : base(queue, timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _eventPostService = eventPostService;
        _eventParserPluginManager = eventParserPluginManager;
        _eventPipeline = eventPipeline;
        _usageService = usageService;
        _organizationRepository = organizationRepository;
        _projectRepository = projectRepository;
        _serializer = serializer;

        _appOptions = appOptions;
        _maximumEventPostFileSize = _appOptions.MaximumEventPostSize + 1024;
        _maximumUncompressedEventPostSize = _appOptions.MaximumEventPostSize * 10;

        AutoComplete = false;
    }

    protected override async Task<JobResult> ProcessQueueEntryAsync(QueueEntryContext<EventPost> context)
    {
        var entry = context.QueueEntry;
        var ep = entry.Value;

        using var _ = _logger.BeginScope(new ExceptionlessState().Organization(ep.OrganizationId).Project(ep.ProjectId));

        string payloadPath = Path.ChangeExtension(ep.FilePath, ".payload");
        var payloadTask = AppDiagnostics.PostsMarkFileActiveTime.TimeAsync(() => _eventPostService.GetEventPostPayloadAsync(payloadPath));
        var projectTask = _projectRepository.GetByIdAsync(ep.ProjectId, o => o.Cache());
        var organizationTask = _organizationRepository.GetByIdAsync(ep.OrganizationId, o => o.Cache());

        byte[]? payload = await payloadTask;
        if (payload is null)
        {
            await Task.WhenAll(AbandonEntryAsync(entry), projectTask, organizationTask);
            return JobResult.FailedWithMessage($"Unable to retrieve payload '{payloadPath}'.");
        }

        AppDiagnostics.PostsMessageSize.Record(payload.LongLength);
        if (payload.LongLength > _maximumEventPostFileSize)
        {
            await Task.WhenAll(AppDiagnostics.PostsCompleteTime.TimeAsync(() => entry.CompleteAsync()), projectTask, organizationTask);
            return JobResult.FailedWithMessage($"Unable to process payload '{payloadPath}' ({payload.LongLength} bytes): Maximum event post size limit ({_appOptions.MaximumEventPostSize} bytes) reached.");
        }

        AppDiagnostics.PostsCompressedSize.Record(payload.Length);

        bool isDebugLogLevelEnabled = _logger.IsEnabled(LogLevel.Debug);
        bool isInternalProject = ep.ProjectId == _appOptions.InternalProjectId;
        if (!isInternalProject && _logger.IsEnabled(LogLevel.Information))
        {
            using (_logger.BeginScope(new ExceptionlessState().Tag("processing").Tag("compressed").Tag(ep.ContentEncoding).Value(payload.Length)))
                _logger.LogInformation("Processing post: id={QueueEntryId} path={FilePath} project={ProjectId} ip={IpAddress} v={ApiVersion} agent={UserAgent}", entry.Id, payloadPath, ep.ProjectId, ep.IpAddress, ep.ApiVersion, ep.UserAgent);
        }

        var project = await projectTask;
        if (project is null)
        {
            if (!isInternalProject)
                _logger.LogError("Unable to process EventPost {FilePath}: Unable to load project: {ProjectId}", payloadPath, ep.ProjectId);

            await Task.WhenAll(CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime), organizationTask);
            return JobResult.Success;
        }

        long maxEventPostSize = _appOptions.MaximumEventPostSize;
        byte[] uncompressedData = payload;
        if (!String.IsNullOrEmpty(ep.ContentEncoding))
        {
            if (!isInternalProject && isDebugLogLevelEnabled)
            {
                using (_logger.BeginScope(new ExceptionlessState().Tag("decompressing").Tag(ep.ContentEncoding)))
                    _logger.LogDebug("Decompressing EventPost: {QueueEntryId} ({CompressedBytes} bytes)", entry.Id, payload.Length);
            }

            maxEventPostSize = _maximumUncompressedEventPostSize;
            try
            {
                AppDiagnostics.PostsDecompressionTime.Time(() =>
                {
                    uncompressedData = uncompressedData.Decompress(ep.ContentEncoding);
                });
            }
            catch (Exception ex)
            {
                AppDiagnostics.PostsDecompressionErrors.Add(1);
                await Task.WhenAll(CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime), organizationTask);
                return JobResult.FailedWithMessage($"Unable to decompress EventPost data '{payloadPath}' ({payload.Length} bytes compressed): {ex.Message}");
            }
        }

        AppDiagnostics.PostsUncompressedSize.Record(payload.LongLength);
        if (uncompressedData.Length > maxEventPostSize)
        {
            var org = await organizationTask;
            if (org is not null)
                await _usageService.IncrementTooBigAsync(org.Id, project.Id);
            else
                _logger.LogWarning("Organization {OrganizationId} not found, skipping too-big usage increment for event post {EventPostId}", ep.OrganizationId, entry.Id);
            await CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime);
            return JobResult.FailedWithMessage($"Unable to process decompressed EventPost data '{payloadPath}' ({payload.Length} bytes compressed, {uncompressedData.Length} bytes): Maximum uncompressed event post size limit ({maxEventPostSize} bytes) reached.");
        }

        if (!isInternalProject && isDebugLogLevelEnabled)
        {
            using (_logger.BeginScope(new ExceptionlessState().Tag("uncompressed").Value(uncompressedData.Length)))
                _logger.LogDebug("Processing uncompressed EventPost: {QueueEntryId}  ({UncompressedBytes} bytes)", entry.Id, uncompressedData.Length);
        }

        var createdUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var events = ParseEventPost(ep, createdUtc, uncompressedData, entry.Id, isInternalProject);
        if (events is null || events.Count == 0)
        {
            await Task.WhenAll(CompleteEntryAsync(entry, ep, createdUtc), organizationTask);
            return JobResult.Success;
        }

        if (context.CancellationToken.IsCancellationRequested)
        {
            await Task.WhenAll(AbandonEntryAsync(entry), organizationTask);
            return JobResult.Cancelled;
        }

        var organization = await organizationTask;
        if (organization is null)
        {
            if (!isInternalProject)
                _logger.LogError("Unable to process EventPost {FilePath}: Unable to load organization: {OrganizationId}", payloadPath, project.OrganizationId);

            await CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime);
            return JobResult.Success;
        }

        int submittedEventCount = events.Count;
        bool isSingleEvent = submittedEventCount == 1;
        var candidates = events
            .Select((persistentEvent, index) => new EventIngestCandidate(index,
                _appOptions.EnableSmartProjectThrottling ? GetStableEventHash(entry.Id, persistentEvent, index) : 0, ep.WasSelectedForSmartThrottle))
            .ToArray();
        var reservation = await _usageService.ReserveEventIngestAsync(
            organization,
            project,
            entry.Id,
            candidates,
            context.CancellationToken,
            isRedelivery: entry.Attempts > 1);
        if (reservation.IsCompleted)
        {
            await _usageService.CompleteEventIngestReservationAsync(reservation, organization, reservation.ProcessedCount);
            if (!await RetryReservedEventsAsync(reservation, events, ep, entry, project, isInternalProject))
            {
                await AbandonEntryAsync(entry);
                return JobResult.FailedWithMessage($"Unable to requeue failed events for EventPost '{entry.Id}'.");
            }

            await CompleteEntryAsync(entry, ep, createdUtc);
            return JobResult.Success;
        }

        int errorCount = 0;
        bool reservationCompleted = false;
        bool reservationCompletionStarted = false;
        var submittedEvents = events;
        var eventsToRetry = new List<PersistentEvent>();
        var retryIndexes = new List<int>();
        try
        {
            events = reservation.AcceptedIndexes.Select(index => events[index]).ToList();

            if (events.Count == 0)
            {
                if (!isInternalProject)
                    _logger.LogDebug("Unable to process EventPost {FilePath}: accepted 0/{SubmittedEventCount} events after usage budget evaluation", payloadPath, submittedEventCount);

                reservationCompletionStarted = true;
                await _usageService.CompleteEventIngestReservationAsync(reservation, organization, 0);
                reservationCompleted = true;
                await CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime);
                return JobResult.Success;
            }

            var pipelineContexts = events.Select(ev => new EventContext(ev, organization, project, ep)).ToArray();
            var indexesByContext = pipelineContexts.Select((pipelineContext, index) => (pipelineContext, index))
                .ToDictionary(pair => pair.pipelineContext, pair => reservation.AcceptedIndexes[pair.index]);
            var contexts = await _eventPipeline.RunAsync(pipelineContexts);
            if (!isInternalProject && isDebugLogLevelEnabled)
            {
                using (_logger.BeginScope(new ExceptionlessState().Value(contexts.Count)))
                    _logger.LogDebug("Ran {@Value} events through the pipeline: id={QueueEntryId} success={SuccessCount} error={ErrorCount}", contexts.Count, entry.Id, contexts.Count(r => r.IsProcessed), contexts.Count(r => r.HasError));
            }

            int processedEvents = contexts.Count(c => c.IsProcessed);
            foreach (var ctx in contexts)
            {
                if (ctx.IsCancelled)
                    continue;

                if (!ctx.HasError)
                    continue;

                if (!isInternalProject)
                    _logger.LogError(ctx.Exception, "Error processing EventPost {QueueEntryId} {FilePath}: {Message}", entry.Id, payloadPath, ctx.ErrorMessage);

                if (ctx.Exception is MiniValidatorException)
                    continue;

                errorCount++;
                if (!isSingleEvent)
                {
                    // Put this single event back into the queue so we can retry it separately.
                    eventsToRetry.Add(ctx.Event);
                    retryIndexes.Add(indexesByContext[ctx]);
                }
            }

            // A failed single event retries under the same queue entry. Leave its reservation
            // active so the finally block releases it before the queue entry is abandoned.
            if (!isSingleEvent || errorCount == 0 || processedEvents > 0)
            {
                reservationCompletionStarted = true;
                await _usageService.CompleteEventIngestReservationAsync(reservation, organization, processedEvents, retryIndexes,
                    contexts.Count(c => c.IsDiscarded));
                reservationCompleted = true;
            }
        }
        catch (Exception ex)
        {
            if (!isInternalProject)
                _logger.LogError(ex, "Error processing EventPost {QueueEntryId} {FilePath}: {Message}", entry.Id, payloadPath, ex.Message);

            if (reservationCompletionStarted)
            {
                // Completion is an idempotent transition keyed by this queue entry. Never fork new
                // queue IDs after it starts: retry the original so it can observe Active vs Completed.
                await AbandonEntryAsync(entry);
                return JobResult.FailedWithMessage($"Unable to finalize usage for EventPost '{entry.Id}': {ex.Message}");
            }

            if (ex is ArgumentException || ex is DocumentNotFoundException)
            {
                await CompleteEntryAsync(entry, ep, createdUtc);
                return JobResult.Success;
            }

            errorCount++;
            if (!isSingleEvent)
                eventsToRetry.AddRange(events);
        }
        finally
        {
            if (!reservationCompleted && !reservationCompletionStarted)
                await _usageService.ReleaseEventIngestReservationAsync(reservation);
        }

        if (reservation.IsTracked && reservationCompleted && retryIndexes.Count > 0)
        {
            if (!await RetryReservedEventsAsync(reservation, submittedEvents, ep, entry, project, isInternalProject))
            {
                await AbandonEntryAsync(entry);
                return JobResult.FailedWithMessage($"Unable to requeue failed events for EventPost '{entry.Id}'.");
            }
        }
        else if (eventsToRetry.Count > 0)
            await AppDiagnostics.PostsRetryTime.TimeAsync(() => RetryEventsAsync(eventsToRetry, ep, entry, project, isInternalProject, reservation.SmartThrottle.IsThrottled));

        if (isSingleEvent && errorCount > 0)
            await AbandonEntryAsync(entry);
        else
            await CompleteEntryAsync(entry, ep, createdUtc);

        return JobResult.Success;
    }

    private static ulong GetStableEventHash(string queueEntryId, PersistentEvent persistentEvent, int index)
    {
        string value = $"{queueEntryId}:{index}:{persistentEvent.ReferenceId}";
        const ulong offsetBasis = 14695981039346656037;
        const ulong prime = 1099511628211;
        ulong hash = offsetBasis;
        foreach (char character in value)
        {
            hash ^= character;
            hash *= prime;
        }

        return hash;
    }

    internal static bool IsSelectedForSmartThrottle(string queueEntryId, PersistentEvent persistentEvent, int index, double sampleRate = SmartThrottleResult.DefaultSampleRate)
    {
        int sampleThreshold = (int)(sampleRate * 10_000);
        return IsHashSelected(GetStableEventHash(queueEntryId, persistentEvent, index), sampleThreshold);
    }

    private static bool IsHashSelected(ulong hash, int sampleThreshold)
    {
        return hash % 10_000 < (ulong)sampleThreshold;
    }

    private List<PersistentEvent>? ParseEventPost(EventPostInfo ep, DateTime createdUtc, byte[] uncompressedData, string queueEntryId, bool isInternalProject)
    {
        using (_logger.BeginScope(new ExceptionlessState().Tag("parsing")))
        {
            if (!isInternalProject && _logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Parsing EventPost: {QueueEntryId}", queueEntryId);

            var events = new List<PersistentEvent>();
            try
            {
                var encoding = Encoding.UTF8;
                if (!String.IsNullOrEmpty(ep.CharSet))
                    encoding = Encoding.GetEncoding(ep.CharSet);

                AppDiagnostics.PostsParsingTime.Time(() =>
                {
                    string input = encoding.GetString(uncompressedData);
                    events = _eventParserPluginManager.ParseEvents(input, ep.ApiVersion, ep.UserAgent);
                    foreach (var ev in events)
                    {
                        ev.CreatedUtc = createdUtc;
                        ev.OrganizationId = ep.OrganizationId;
                        ev.ProjectId = ep.ProjectId;

                        // set the reference id to the event id if one was defined.
                        if (!String.IsNullOrEmpty(ev.Id) && String.IsNullOrEmpty(ev.ReferenceId))
                            ev.ReferenceId = ev.Id;

                        // the event id and stack id should never be set for posted events
                        ev.Id = ev.StackId = null!;
                    }
                });
                AppDiagnostics.PostsParsed.Add(1);
                AppDiagnostics.PostsEventCount.Record(events.Count);
            }
            catch (Exception ex)
            {
                AppDiagnostics.PostsParseErrors.Add(1);
                if (!isInternalProject)
                    _logger.LogError(ex, "An error occurred while processing the EventPost {QueueEntryId}: {Message}", queueEntryId, ex.Message);
            }

            if (!isInternalProject && _logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("Parsed {ParsedCount} events from EventPost: {QueueEntryId}", events?.Count ?? 0, queueEntryId);

            return events;
        }
    }

    private Task<bool> RetryReservedEventsAsync(EventIngestReservation reservation, IReadOnlyList<PersistentEvent> events, EventPostInfo ep,
        IQueueEntry<EventPost> queueEntry, Project project, bool isInternalProject)
    {
        return _usageService.RetryPendingEventIngestAsync(reservation,
            index => RetryEventsAsync([events[index]], ep, queueEntry, project, isInternalProject, reservation.SmartThrottle.IsThrottled));
    }

    private async Task<bool> RetryEventsAsync(List<PersistentEvent> eventsToRetry, EventPostInfo ep, IQueueEntry<EventPost> queueEntry, Project project, bool isInternalProject, bool wasSelectedForSmartThrottle)
    {
        bool succeeded = true;
        AppDiagnostics.EventsRetryCount.Add(eventsToRetry.Count);
        foreach (var ev in eventsToRetry)
        {
            try
            {
                using var stream = new MemoryStream(ev.GetBytes(_serializer));

                // Put this single event back into the queue so we can retry it separately.
                string? retryId = await _eventPostService.EnqueueAsync(new EventPost(false)
                {
                    WasSelectedForSmartThrottle = wasSelectedForSmartThrottle,
                    ApiVersion = ep.ApiVersion,
                    CharSet = ep.CharSet,
                    ClientKeyHash = ep.ClientKeyHash,
                    ContentEncoding = null,
                    IpAddress = ep.IpAddress,
                    MediaType = ep.MediaType,
                    OrganizationId = ep.OrganizationId ?? project.OrganizationId,
                    ProjectId = ep.ProjectId ?? project.Id,
                    UserAgent = ep.UserAgent
                }, stream);
                if (String.IsNullOrEmpty(retryId))
                    throw new InvalidOperationException("Unable to enqueue the failed event.");
            }
            catch (Exception ex)
            {
                if (!isInternalProject && _logger.IsEnabled(LogLevel.Critical))
                {
                    using (_logger.BeginScope(new ExceptionlessState().Property("Event", new { ev.Date, ev.StackId, ev.Type, ev.Source, ev.Message, ev.Value, ev.Geo, ev.ReferenceId, ev.Tags })))
                        _logger.LogCritical(ex, "Error while requeuing event post {QueueEntryId} {FilePath}: {Message}", queueEntry.Id, queueEntry.Value.FilePath, ex.Message);
                }

                AppDiagnostics.EventsRetryErrors.Add(1);
                succeeded = false;
            }
        }

        return succeeded;
    }

    private Task AbandonEntryAsync(IQueueEntry<EventPost> queueEntry)
    {
        return AppDiagnostics.PostsAbandonTime.TimeAsync(queueEntry.AbandonAsync);
    }

    private Task CompleteEntryAsync(IQueueEntry<EventPost> entry, EventPost eventPost, DateTime created)
    {
        return AppDiagnostics.PostsCompleteTime.TimeAsync(async () =>
        {
            await entry.CompleteAsync();
            await _eventPostService.CompleteEventPostAsync(eventPost.FilePath, eventPost.ProjectId, created, eventPost.ShouldArchive);
        });
    }

    protected override void LogProcessingQueueEntry(IQueueEntry<EventPost> entry)
    {
        _logger.LogDebug("Processing {QueueName} queue entry ({QueueEntryId})", _queueName, entry.Id);
    }

    protected override void LogAutoCompletedQueueEntry(IQueueEntry<EventPost> entry)
    {
        _logger.LogDebug("Auto completed {QueueName} queue entry ({QueueEntryId})", _queueName, entry.Id);
    }
}
