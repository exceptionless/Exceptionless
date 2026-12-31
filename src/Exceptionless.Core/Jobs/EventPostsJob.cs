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
    private readonly ProjectEventLimitService _projectEventLimitService;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IProjectRepository _projectRepository;
    private readonly ITextSerializer _serializer;
    private readonly AppOptions _appOptions;

    public EventPostsJob(IQueue<EventPost> queue, EventPostService eventPostService, EventParserPluginManager eventParserPluginManager, EventPipeline eventPipeline, UsageService usageService, ProjectEventLimitService projectEventLimitService, IOrganizationRepository organizationRepository, IProjectRepository projectRepository, ITextSerializer serializer, AppOptions appOptions, TimeProvider timeProvider,
        IResiliencePolicyProvider resiliencePolicyProvider, ILoggerFactory loggerFactory) : base(queue, timeProvider, resiliencePolicyProvider, loggerFactory)
    {
        _eventPostService = eventPostService;
        _eventParserPluginManager = eventParserPluginManager;
        _eventPipeline = eventPipeline;
        _usageService = usageService;
        _projectEventLimitService = projectEventLimitService;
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
        byte[]? uncompressedData = payload;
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
                    uncompressedData = payload.Decompress(ep.ContentEncoding, maxEventPostSize);
                });
            }
            catch (Exception ex)
            {
                AppDiagnostics.PostsDecompressionErrors.Add(1);
                await Task.WhenAll(CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime), organizationTask);
                return JobResult.FailedWithMessage($"Unable to decompress EventPost data '{payloadPath}' ({payload.Length} bytes compressed): {ex.Message}");
            }
        }

        if (uncompressedData is not null)
            AppDiagnostics.PostsUncompressedSize.Record(uncompressedData.LongLength);

        if (uncompressedData is null || uncompressedData.Length > maxEventPostSize)
        {
            var org = await organizationTask;
            if (org is not null)
                await _usageService.IncrementTooBigAsync(org.Id, project.Id);
            else
                _logger.LogWarning("Organization {OrganizationId} not found, skipping too-big usage increment for event post {EventPostId}", ep.OrganizationId, entry.Id);
            await CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime);
            return JobResult.FailedWithMessage($"Unable to process decompressed EventPost data '{payloadPath}' ({payload.Length} bytes compressed): Maximum uncompressed event post size limit ({maxEventPostSize} bytes) reached.");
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

        // Don't process all the events if it will put the account or project over its limits.
        int eventsToProcess = await _usageService.GetEventsLeftAsync(organization.Id);
        if (eventsToProcess > 0)
            eventsToProcess = await _projectEventLimitService.ReserveAsync(project, entry.Id, Math.Min(eventsToProcess, events.Count));

        if (eventsToProcess < 1)
        {
            if (!isInternalProject)
                _logger.LogDebug("Unable to process EventPost {FilePath}: Over plan or project limits", payloadPath);

            await _usageService.IncrementBlockedAsync(organization.Id, project.Id, events.Count);

            await CompleteEntryAsync(entry, ep, _timeProvider.GetUtcNow().UtcDateTime);
            return JobResult.Success;
        }

        // Keep track of the original event payload size, we can save some processing for retries in the case it was a massive batch.
        bool isSingleEvent = events.Count is 1;

        // A post belongs to one project, and all its events should come from the same environment.
        // The quota is applied before filtering by environment. With one slot left, [dev, prod] is trimmed to [dev].
        // If the project discards dev, neither event is saved and the slot goes unused.
        if (eventsToProcess < events.Count)
        {
            int discarded = events.Count - eventsToProcess;
            events = events.Take(eventsToProcess).ToList();

            await _usageService.IncrementBlockedAsync(organization.Id, project.Id, discarded);
        }

        // A redelivered post does not say whether its events were already chosen, so store them.
        ep.SkipSampling |= entry.Attempts > 1;

        var contexts = events.Select(ev => new EventContext(ev, organization, project, ep)).ToList();
        var eventsToRetry = new List<PersistentEvent>();
        try
        {
            // The pipeline records each result on its context, so the results are still available when it throws.
            await _eventPipeline.RunAsync(contexts);
            if (!isInternalProject && isDebugLogLevelEnabled)
            {
                using (_logger.BeginScope(new ExceptionlessState().Value(contexts.Count)))
                    _logger.LogDebug("Ran {@Value} events through the pipeline: id={QueueEntryId} success={SuccessCount} error={ErrorCount}", contexts.Count, entry.Id, contexts.Count(r => r.IsProcessed), contexts.Count(r => r.HasError));
            }

            await TryRecordUsageAsync(organization, project, contexts, entry.Id, isInternalProject);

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

                // Retrying a saved event would save it twice.
                if (!ctx.IsSaved)
                    eventsToRetry.Add(ctx.Event);
            }
        }
        catch (Exception ex)
        {
            if (!isInternalProject)
                _logger.LogError(ex, "Error processing EventPost {QueueEntryId} {FilePath}: {Message}", entry.Id, payloadPath, ex.Message);

            // Cancelled events are not retried, so discarded events must be counted here. Retrying a duplicate could save it instead of the original.
            await TryRecordUsageAsync(organization, project, contexts, entry.Id, isInternalProject);

            if (ex is ArgumentException || ex is DocumentNotFoundException)
            {
                await CompleteEntryAsync(entry, ep, createdUtc);
                return JobResult.Success;
            }

            eventsToRetry.AddRange(contexts.Where(c => !c.IsSaved && !c.IsCancelled).Select(c => c.Event));
        }

        // The queue retries a post with a single event. Other events are put back into the queue so each one is retried separately.
        if (!isSingleEvent && eventsToRetry.Count > 0)
            await AppDiagnostics.PostsRetryTime.TimeAsync(() => RetryEventsAsync(eventsToRetry, ep, entry, project, isInternalProject));

        if (isSingleEvent && eventsToRetry.Count > 0)
            await AbandonEntryAsync(entry);
        else
            await CompleteEntryAsync(entry, ep, createdUtc);

        return JobResult.Success;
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
                var encoding = uncompressedData.DetectEncoding(ep.CharSet);
                AppDiagnostics.PostsParsingTime.Time(() =>
                {
                    events = _eventParserPluginManager.ParseEvents(uncompressedData, encoding, ep.ApiVersion, ep.UserAgent);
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

    private async Task TryRecordUsageAsync(Organization organization, Project project, ICollection<EventContext> contexts, string queueEntryId, bool isInternalProject)
    {
        try
        {
            // A saved event is not retried when a later step fails, so it must be counted here.
            int processedEvents = contexts.Count(c => c.IsProcessed || c.IsSaved);
            await TryCompleteReservationAsync(project, queueEntryId, processedEvents, isInternalProject);

            // increment the plan usage counters (note: OverageHandler already incremented usage by 1)
            await _usageService.IncrementTotalAsync(organization.Id, project.Id, processedEvents);

            int blockedEvents = contexts.Count(c => c.IsBlocked);
            await _usageService.IncrementBlockedAsync(organization.Id, project.Id, blockedEvents);

            int discardedEvents = contexts.Count(c => c.IsDiscarded);
            await _usageService.IncrementDiscardedAsync(organization.Id, project.Id, discardedEvents);
        }
        catch (Exception ex)
        {
            // The events are already saved, so retrying the post would save and count them twice.
            if (!isInternalProject)
                _logger.LogError(ex, "Error recording usage for EventPost {QueueEntryId}: {Message}", queueEntryId, ex.Message);
        }
    }

    private async Task TryCompleteReservationAsync(Project project, string queueEntryId, int savedEventCount, bool isInternalProject)
    {
        try
        {
            await _projectEventLimitService.CompleteAsync(project, queueEntryId, savedEventCount);
        }
        catch (Exception ex)
        {
            // The reservation expires by itself. Usage must still be recorded and failed events must still be retried.
            if (!isInternalProject)
                _logger.LogError(ex, "Error completing the event reservation of EventPost {QueueEntryId}: {Message}", queueEntryId, ex.Message);
        }
    }

    private async Task RetryEventsAsync(List<PersistentEvent> eventsToRetry, EventPost ep, IQueueEntry<EventPost> queueEntry, Project project, bool isInternalProject)
    {
        AppDiagnostics.EventsRetryCount.Add(eventsToRetry.Count);
        foreach (var ev in eventsToRetry)
        {
            try
            {
                // This is the parsed event serialized again as uncompressed UTF-8, not the raw payload, so the original charset no longer applies.
                using var stream = new MemoryStream(ev.GetBytes(_serializer));

                // Put this single event back into the queue so we can retry it separately.
                await _eventPostService.EnqueueAsync(new EventPost(false)
                {
                    ApiVersion = ep.ApiVersion,
                    CharSet = Encoding.UTF8.WebName,
                    ClientKeyHash = ep.ClientKeyHash,
                    ContentEncoding = null,
                    IpAddress = ep.IpAddress,
                    MediaType = ep.MediaType,
                    OrganizationId = ep.OrganizationId ?? project.OrganizationId,
                    ProjectId = ep.ProjectId ?? project.Id,
                    // The stack of a first occurrence exists by now, so a retry would not see that the event is new.
                    SkipSampling = ep.SkipSampling || ev.IsFirstOccurrence,
                    UserAgent = ep.UserAgent
                }, stream);
            }
            catch (Exception ex)
            {
                if (!isInternalProject && _logger.IsEnabled(LogLevel.Critical))
                {
                    using (_logger.BeginScope(new ExceptionlessState().Property("Event", new { ev.Date, ev.StackId, ev.Type, ev.Source, ev.Message, ev.Value, ev.Geo, ev.ReferenceId, ev.Tags })))
                        _logger.LogCritical(ex, "Error while requeuing event post {QueueEntryId} {FilePath}: {Message}", queueEntry.Id, queueEntry.Value.FilePath, ex.Message);
                }

                AppDiagnostics.EventsRetryErrors.Add(1);
            }
        }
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
