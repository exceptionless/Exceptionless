using System.Text;
using Exceptionless.Core.Queues.Models;
using Exceptionless.Core.Services;
using Exceptionless.Tests.Utility;
using Exceptionless.Web.Utility;
using Foundatio.Queues;
using Foundatio.Storage;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Services;

public sealed class EventPostServiceTests : IntegrationTestsBase
{
    private readonly IQueue<EventPost> _eventQueue;
    private readonly EventPostService _eventPostService;
    private readonly IFileStorage _storage;

    public EventPostServiceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _eventQueue = GetService<IQueue<EventPost>>();
        _eventPostService = GetService<EventPostService>();
        _storage = GetService<IFileStorage>();
    }

    protected override async Task ResetDataAsync()
    {
        await base.ResetDataAsync();
        await _eventQueue.DeleteQueueAsync();
    }

    [Fact]
    public async Task SaveAndEnqueueAsync_WhenBodyExceedsLimit_DoesNotQueueAndDeletesSavedFiles()
    {
        byte[] payload = Encoding.UTF8.GetBytes("123456");
        await using var stream = new EventPostRequestBodyStream(new MemoryStream(payload), 5);

        var result = await _eventPostService.SaveAndEnqueueAsync(new EventPost(true)
        {
            ApiVersion = 2,
            MediaType = "application/json",
            OrganizationId = TestConstants.OrganizationId,
            ProjectId = TestConstants.ProjectId,
            UserAgent = "exceptionless-test"
        }, stream, TestCancellationToken);

        Assert.True(result.IsRejected);
        Assert.Equal(StatusCodes.Status413RequestEntityTooLarge, result.RejectedStatusCode);
        Assert.False(result.IsQueued);
        Assert.Equal(0, (await _eventQueue.GetQueueStatsAsync()).Enqueued);
        Assert.Empty(await _storage.GetFileListAsync(cancellationToken: TestCancellationToken));
    }

    [Fact]
    public async Task GetEventPostPayloadAsync_PayloadLargerThanCopyBuffer_ReturnsSavedBytes()
    {
        // Arrange
        byte[] payload = new byte[300_001];
        new Random(1).NextBytes(payload);
        using var stream = new MemoryStream(payload);
        await _storage.SaveFileAsync("large.payload", stream, TestCancellationToken);

        // Act
        byte[]? result = await _eventPostService.GetEventPostPayloadAsync("large.payload");

        // Assert
        Assert.Equal(payload, result);
    }

    [Fact]
    public async Task GetEventPostPayloadAsync_PathIsMissing_ReturnsNull()
    {
        // Arrange
        string path = String.Empty;

        // Act
        byte[]? result = await _eventPostService.GetEventPostPayloadAsync(path);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetEventPostPayloadAsync_StorageFails_ReturnsNull()
    {
        // Arrange
        var storage = new Mock<IFileStorage>();
        storage.Setup(s => s.GetFileStreamAsync("broken.payload", It.IsAny<StreamMode>(), It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("Not available"));
        var service = new EventPostService(_eventQueue, storage.Object, TimeProvider, Log);

        // Act
        byte[]? result = await service.GetEventPostPayloadAsync("broken.payload");

        // Assert
        Assert.Null(result);
        storage.VerifyAll();
    }

    [Fact]
    public async Task GetEventPostPayloadAsync_StorageDoesNotKnowSize_ReturnsSavedBytes()
    {
        // Arrange
        byte[] payload = Encoding.UTF8.GetBytes("123456");
        // This stream cannot seek, like a download.
        var stream = new EventPostRequestBodyStream(new MemoryStream(payload), payload.Length);
        var storage = new Mock<IFileStorage>();
        storage.Setup(s => s.GetFileStreamAsync("download.payload", StreamMode.Read, It.IsAny<CancellationToken>())).ReturnsAsync(stream);
        var service = new EventPostService(_eventQueue, storage.Object, TimeProvider, Log);

        // Act
        byte[]? result = await service.GetEventPostPayloadAsync("download.payload");

        // Assert
        Assert.False(stream.CanSeek);
        Assert.Equal(payload, result);
    }
}
