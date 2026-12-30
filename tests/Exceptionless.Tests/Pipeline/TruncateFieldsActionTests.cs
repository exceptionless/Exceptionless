using Exceptionless.Core;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Plugins.EventProcessor;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class TruncateFieldsActionTests : TestWithServices
{
    private readonly TruncateFieldsAction _action;

    public TruncateFieldsActionTests(ITestOutputHelper output) : base(output)
    {
        var options = GetService<AppOptions>();
        _action = new TruncateFieldsAction(options, Log);
    }

    public static TheoryData<string> ValidReferenceIds =>
    [
        new string('a', 8),
        new string('a', 100),
        "Order-12345",
        "référence"
    ];

    public static TheoryData<string> InvalidReferenceIds =>
    [
        "",
        " ",
        new string(' ', 8),
        new string('a', 7),
        new string('a', 101),
        " order-12345 ",
        "order_12345",
        "order 12345",
        "order.12345"
    ];

    [Theory]
    [InlineData(null)]
    [MemberData(nameof(ValidReferenceIds))]
    public async Task ProcessAsync_ValidReferenceId_KeepsReferenceId(string? referenceId)
    {
        // Arrange
        var context = CreateContext(referenceId);

        // Act
        await _action.ProcessAsync(context);

        // Assert
        Assert.Equal(referenceId, context.Event.ReferenceId);
        Assert.Null(context.Event.Data);
    }

    [Theory]
    [MemberData(nameof(InvalidReferenceIds))]
    public async Task ProcessAsync_InvalidReferenceId_ReplacesItAndKeepsOriginalInData(string referenceId)
    {
        // Arrange
        var context = CreateContext(referenceId);

        // Act
        await _action.ProcessAsync(context);

        // Assert
        Assert.Equal("invalid-reference-id", context.Event.ReferenceId);
        Assert.NotNull(context.Event.Data);
        Assert.Equal(referenceId, context.Event.Data["InvalidReferenceId"]);
    }

    private static EventContext CreateContext(string? referenceId)
    {
        return new EventContext(new PersistentEvent { ReferenceId = referenceId, Data = null }, new Organization(), new Project());
    }
}
