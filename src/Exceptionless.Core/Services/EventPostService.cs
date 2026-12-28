using Exceptionless.Core.Queues.Models;
using Foundatio.Queues;
using Foundatio.Storage;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Services;

public class EventPostService
{
    private readonly IQueue<EventPost> _queue;
    private readonly IFileStorage _storage;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    public EventPostService(IQueue<EventPost> queue, IFileStorage storage,
        TimeProvider timeProvider, ILoggerFactory loggerFactory)
    {
        _queue = queue;
        _storage = storage;
        _timeProvider = timeProvider;
        _logger = loggerFactory.CreateLogger<EventPostService>();
    }

    public async Task<string?> EnqueueAsync(EventPost data, Stream stream, CancellationToken cancellationToken = default)
    {
        var result = await SaveAndEnqueueAsync(data, stream, cancellationToken: cancellationToken);
        return result.QueueEntryId;
    }

    /// <param name="data">The event post to queue.</param>
    /// <param name="stream">The payload to save.</param>
    /// <param name="keepFilesWhenNotQueued">Keeps the saved files when the queue entry could not be created. Use this when no client can resend the events.</param>
    /// <param name="cancellationToken">Cancels saving the files.</param>
    public async Task<EventPostEnqueueResult> SaveAndEnqueueAsync(EventPost data, Stream stream, bool keepFilesWhenNotQueued = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (data.ShouldArchive)
        {
            data.FilePath = GetArchivePath(_timeProvider.GetUtcNow().UtcDateTime, data.ProjectId, $"{Guid.NewGuid():N}.json");
        }
        else
        {
            string fileId = Guid.NewGuid().ToString("N");
            data.FilePath = Path.Combine("q", fileId.Substring(0, 3), $"{fileId}.json");
        }

        var saveTask = data.ShouldArchive ? _storage.SaveObjectAsync(data.FilePath, (EventPostInfo)data, cancellationToken) : Task.FromResult(true);
        var savePayloadTask = _storage.SaveFileAsync(Path.ChangeExtension(data.FilePath, ".payload"), stream, cancellationToken);

        bool infoSaved;
        bool payloadSaved;
        try
        {
            await Task.WhenAll(saveTask, savePayloadTask);
            infoSaved = await saveTask;
            payloadSaved = await savePayloadTask;
        }
        catch (OperationCanceledException)
        {
            await DeleteSavedEventPostFilesAsync(data);
            throw;
        }
        catch (Exception ex)
        {
            using (BeginEventPostScope(data))
                _logger.LogError(ex, "Unable to save event post");

            await DeleteSavedEventPostFilesAsync(data);
            return EventPostEnqueueResult.Failed;
        }

        if (stream is IEventPostBodyReadState { RejectedStatusCode: { } statusCode } rejectedBody)
        {
            await DeleteSavedEventPostFilesAsync(data);
            return EventPostEnqueueResult.Rejected(statusCode, rejectedBody.RejectionReason);
        }

        if (!infoSaved || !payloadSaved)
        {
            using (BeginEventPostScope(data))
                _logger.LogError("Unable to save event post (info saved: {InfoSaved}, payload saved: {PayloadSaved})", infoSaved, payloadSaved);

            await DeleteSavedEventPostFilesAsync(data);
            return EventPostEnqueueResult.Failed;
        }

        string? queueEntryId = null;
        try
        {
            queueEntryId = await _queue.EnqueueAsync(data);
        }
        catch (Exception ex)
        {
            using (BeginEventPostScope(data))
                _logger.LogError(ex, "Unable to enqueue event post");
        }

        if (String.IsNullOrEmpty(queueEntryId))
        {
            // Without a queue entry nothing will process the saved files, so remove them and
            // report the failure instead of acknowledging events that will never be processed.
            if (!keepFilesWhenNotQueued)
                await DeleteSavedEventPostFilesAsync(data);

            return EventPostEnqueueResult.Failed;
        }

        return EventPostEnqueueResult.Queued(queueEntryId);
    }

    public async Task<byte[]?> GetEventPostPayloadAsync(string path)
    {
        if (String.IsNullOrEmpty(path))
            return null;

        byte[]? data;
        try
        {
            data = await _storage.GetFileContentsRawAsync(path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving event post payload: {Path}", path);
            return null;
        }

        return data;
    }

    public async Task<bool> CompleteEventPostAsync(string path, string projectId, DateTime created, bool shouldArchive = true)
    {
        if (String.IsNullOrEmpty(path))
            return false;

        // don't move files that are already in the archive
        if (path.StartsWith("archive"))
            return true;

        try
        {
            if (shouldArchive)
            {
                string archivePath = GetArchivePath(created, projectId, Path.GetFileName(path));
                var renameTask = _storage.RenameFileAsync(path, archivePath);
                var renamePayLoadTask = _storage.RenameFileAsync(Path.ChangeExtension(path, ".payload"), Path.ChangeExtension(archivePath, ".payload"));
                return await renameTask && await renamePayLoadTask;
            }

            return await _storage.DeleteFileAsync(Path.ChangeExtension(path, ".payload"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error archiving event post data {Path}", path);
            return false;
        }
    }

    private static string GetArchivePath(DateTime createdUtc, string projectId, string fileName)
    {
        return Path.Combine("archive", createdUtc.ToString("yy"), createdUtc.ToString("MM"), createdUtc.ToString("dd"), createdUtc.ToString("HH"), createdUtc.ToString("mm"), projectId, fileName);
    }

    private async Task DeleteSavedEventPostFilesAsync(EventPost data)
    {
        if (String.IsNullOrEmpty(data.FilePath))
            return;

        try
        {
            var tasks = new List<Task<bool>>
            {
                _storage.DeleteFileAsync(Path.ChangeExtension(data.FilePath, ".payload"))
            };

            if (data.ShouldArchive)
                tasks.Add(_storage.DeleteFileAsync(data.FilePath));

            await Task.WhenAll(tasks);
        }
        catch (Exception ex)
        {
            using (BeginEventPostScope(data))
                _logger.LogWarning(ex, "Unable to delete unqueued event post files");
        }
    }

    private IDisposable? BeginEventPostScope(EventPost data)
    {
        return _logger.BeginScope(new ExceptionlessState().Organization(data.OrganizationId).Property(nameof(EventPostInfo), data));
    }
}
