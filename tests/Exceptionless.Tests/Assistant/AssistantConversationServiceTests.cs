using System.Text.Json;
using Exceptionless.Web.Assistant;
using Foundatio.Caching;
using Foundatio.Lock;
using Foundatio.Messaging;
using Foundatio.Resilience;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Assistant;

public sealed class AssistantConversationServiceTests : TestWithServices
{
    private readonly ICacheClient _cache;
    private readonly ILockProvider _lockProvider;

    public AssistantConversationServiceTests(ITestOutputHelper output) : base(output)
    {
        _cache = GetService<ICacheClient>();
        _lockProvider = GetService<ILockProvider>();
    }

    [Fact]
    public async Task BeginTurnAsync_TurnWithoutToolResults_ConsumesConfirmationButPreservesHistory()
    {
        // Arrange
        var service = CreateService();
        var first = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);
        var pending = CreateConfirmation("first");
        await service.AppendToolResultsAsync("user", "organization", "conversation", first.TurnId!, [pending], TestCancellationToken);

        // Act
        var unanswered = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);
        var next = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);

        // Assert
        Assert.Equal(pending.ToolCallId, Assert.Single(unanswered.PendingConfirmations).ToolCallId);
        Assert.Empty(next.PendingConfirmations);
        Assert.Equal(pending.ToolCallId, Assert.Single(next.ToolResults).ToolCallId);
        Assert.False(await service.IsCurrentTurnAsync("user", "organization", "conversation", unanswered.TurnId!));
        Assert.True(await service.IsCurrentTurnAsync("user", "organization", "conversation", next.TurnId!));
    }

    [Fact]
    public async Task BeginTurnAsync_ConcurrentInstances_OnlyOneReceivesThePendingConfirmation()
    {
        // Arrange
        var firstService = CreateService();
        var secondService = CreateService(CreateSeparateLockProvider());
        var first = await firstService.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);
        await firstService.AppendToolResultsAsync("user", "organization", "conversation", first.TurnId!, [CreateConfirmation("first")], TestCancellationToken);

        // Act
        var turns = await Task.WhenAll(
            firstService.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken),
            secondService.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken));

        // Assert
        Assert.Single(turns, turn => turn.PendingConfirmations.Count > 0);
        Assert.NotEqual(turns[0].TurnId, turns[1].TurnId);
    }

    [Fact]
    public async Task AppendToolResultsAsync_OlderTurnFinishesLate_DoesNotReplaceTheCurrentQuestion()
    {
        // Arrange
        var service = CreateService();
        var earlier = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);
        var current = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);
        await service.AppendToolResultsAsync("user", "organization", "conversation", current.TurnId!, [CreateConfirmation("current")], TestCancellationToken);

        // Act
        await service.AppendToolResultsAsync("user", "organization", "conversation", earlier.TurnId!, [CreateConfirmation("earlier")], TestCancellationToken);
        var next = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);

        // Assert
        Assert.Equal("current", Assert.Single(next.PendingConfirmations).ToolCallId);
        Assert.Equal("current", Assert.Single(next.ToolResults).ToolCallId);
    }

    [Fact]
    public async Task BeginTurnAsync_LegacyToolHistory_DoesNotRestoreAnOldConfirmation()
    {
        // Arrange
        var service = CreateService();
        var scopedCache = new ScopedCacheClient(_cache, "AssistantConversation");
        await scopedCache.SetAsync("user:user:organization:organization:conversation:conversation", new AssistantConversationState([CreateConfirmation("legacy")]));

        // Act
        var turn = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);

        // Assert
        Assert.Empty(turn.PendingConfirmations);
        Assert.Equal("legacy", Assert.Single(turn.ToolResults).ToolCallId);
    }

    [Fact]
    public async Task AppendToolResultsAsync_SeveralActionsHeldBackInOneTurn_KeepsThemAllPending()
    {
        // Arrange
        var service = CreateService();
        var turn = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);

        // Act
        await service.AppendToolResultsAsync("user", "organization", "conversation", turn.TurnId!, [CreateConfirmation("first"), CreateConfirmation("second")], TestCancellationToken);
        await service.AppendToolResultsAsync("user", "organization", "conversation", turn.TurnId!, [CreateLookup("lookup")], TestCancellationToken);
        var next = await service.BeginTurnAsync("user", "organization", "conversation", TestCancellationToken);

        // Assert
        Assert.Equal(["first", "second"], next.PendingConfirmations.Select(pending => pending.ToolCallId));
    }

    [Fact]
    public void Serialize_EmptyCollections_RoundTripAsEmpty()
    {
        // Arrange
        // Redis stores state with these options, which omit empty collections.
        var serializer = GetService<ITextSerializer>();
        var state = new AssistantConversationState([]) { TurnId = "turn", PendingConfirmations = [CreateConfirmation("pending")] };

        // Act
        var restored = serializer.Deserialize<AssistantConversationState>(serializer.SerializeToString(state));

        // Assert
        Assert.NotNull(restored);
        Assert.Equal("turn", restored.TurnId);
        Assert.Empty(restored.ToolResults);
        Assert.Empty(Assert.Single(restored.PendingConfirmations, pending => pending.ToolCallId == "pending").ProjectIds);
    }

    private static AssistantConversationToolResult CreateConfirmation(string id) => new(
        id,
        "delete_saved_view",
        JsonSerializer.Serialize(new { savedViewId = id }),
        AssistantConfirmation.CreateRequiredResult("delete_saved_view", JsonSerializerOptions.Web),
        null,
        DateTimeOffset.UtcNow,
        []);

    private static AssistantConversationToolResult CreateLookup(string id) => new(
        id,
        "list_saved_views",
        "{}",
        """{"ok":true,"data":{"items":[]}}""",
        null,
        DateTimeOffset.UtcNow,
        []);

    private AssistantConversationService CreateService(ILockProvider? lockProvider = null)
        => new(_cache, lockProvider ?? _lockProvider, Log.CreateLogger<AssistantConversationService>());

    /// <summary>
    /// Creates a lock provider that shares only the cache and message bus with the one from the container, like a second application instance.
    /// </summary>
    private CacheLockProvider CreateSeparateLockProvider()
    {
        var messageBus = GetService<IMessageBus>();
        var resiliencePolicyProvider = GetService<IResiliencePolicyProvider>();
        return new CacheLockProvider(_cache, messageBus, TimeProvider, resiliencePolicyProvider, Log);
    }
}
