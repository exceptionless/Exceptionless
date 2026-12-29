using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models.Data;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Extensions;

public sealed class ErrorExtensionsTests : TestWithLoggingBase
{
    public ErrorExtensionsTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void GetStackingTarget_FlaggedFrame_ReturnsTheFrameAndItsError()
    {
        // Arrange
        var flagged = new StackFrame { Name = "Load", IsSignatureTarget = true };
        var error = new Error
        {
            Type = "Outer",
            StackTrace = [new StackFrame { Name = "PlaceOrder" }],
            Inner = new InnerError { Type = "Inner", StackTrace = [new StackFrame { Name = "Execute" }, flagged] }
        };

        // Act
        var target = error.GetStackingTarget();

        // Assert
        Assert.Equal("Inner", target.Error.Type);
        Assert.Same(flagged, target.Method);
    }

    [Fact]
    public void GetStackingTarget_NothingFlagged_ReturnsTheFirstFrameOfTheInnermostError()
    {
        // Arrange
        var error = new Error
        {
            Type = "Outer",
            StackTrace = [new StackFrame { Name = "PlaceOrder" }],
            Inner = new InnerError { Type = "Inner", StackTrace = [new StackFrame { Name = "Execute" }, new StackFrame { Name = "Load" }] }
        };

        // Act
        var target = error.GetStackingTarget();

        // Assert
        Assert.Equal("Inner", target.Error.Type);
        Assert.Equal("Execute", target.Method?.Name);
    }

    [Fact]
    public void GetStackingTarget_InnermostErrorWithoutFrames_ReturnsTheFirstFrameOfTheOutermostError()
    {
        // Arrange
        var error = new Error
        {
            Type = "Outer",
            StackTrace = [new StackFrame { Name = "PlaceOrder" }],
            Inner = new InnerError { Type = "Inner" }
        };

        // Act
        var target = error.GetStackingTarget();

        // Assert
        Assert.Equal("Outer", target.Error.Type);
        Assert.Equal("PlaceOrder", target.Method?.Name);
    }

    [Fact]
    public void GetStackingTarget_ErrorsWithoutFrames_ReturnsTheInnermostErrorWithoutAMethod()
    {
        // Arrange
        var error = new Error { Type = "Outer", Inner = new InnerError { Type = "Inner" } };

        // Act
        var target = error.GetStackingTarget();

        // Assert
        Assert.Equal("Inner", target.Error.Type);
        Assert.Null(target.Method);
    }
}
