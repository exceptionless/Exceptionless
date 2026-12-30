using Exceptionless.Core;
using Exceptionless.Core.Pipeline;
using Foundatio.Xunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class PipelineBaseTests : TestWithLoggingBase
{
    private readonly AppOptions _options = new() { DisabledPipelineActions = [] };

    public PipelineBaseTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public async Task RunAsync_SingleContext_RunsActionsInPriorityOrder()
    {
        // Arrange
        var first = new FirstAction(_options, Log) { Process = c => c.Steps.Add("first") };
        var second = new SecondAction(_options, Log) { Process = c => c.Steps.Add("second") };
        using var services = CreateServices(first, second);
        var pipeline = new TestPipeline(services, _options, Log);
        var context = new TestContext("Acme");

        // Act
        var result = await pipeline.RunAsync(context);

        // Assert
        Assert.Same(context, result);
        Assert.True(context.IsProcessed);
        Assert.Equal(["running", "first", "second", "completed"], context.Steps);
    }

    [Fact]
    public async Task RunAsync_ContextsFailedAndCancelled_NextActionSkipsThem()
    {
        // Arrange
        var first = new FirstAction(_options, Log) { Process = FailOrCancel };
        var second = new SecondAction(_options, Log) { Process = c => c.Steps.Add("second") };
        using var services = CreateServices(first, second);
        var pipeline = new TestPipeline(services, _options, Log);
        TestContext[] contexts = [new("processed"), new("cancelled"), new("failed")];

        // Act
        await pipeline.RunAsync(contexts);

        // Assert
        Assert.Equal([true, false, false], contexts.Select(c => c.Steps.Contains("second")));
        Assert.Equal([true, false, false], contexts.Select(c => c.IsProcessed));
        Assert.All(contexts, c => Assert.Contains("completed", c.Steps));
    }

    [Fact]
    public async Task RunAsync_NoContextsRemaining_StopsBeforeNextAction()
    {
        // Arrange
        var first = new FirstAction(_options, Log) { Process = FailOrCancel };
        var second = new SecondAction(_options, Log);
        using var services = CreateServices(first, second);
        var pipeline = new TestPipeline(services, _options, Log);

        // Act
        await pipeline.RunAsync([new TestContext("cancelled"), new TestContext("failed")]);

        // Assert
        Assert.Equal(1, first.BatchCount);
        Assert.Equal(0, second.BatchCount);
    }

    [Fact]
    public async Task RunAsync_BatchThrows_ThrowsWithoutCompleting()
    {
        // Arrange
        var first = new FirstAction(_options, Log) { ProcessBatch = () => throw new InvalidOperationException("Simulated failure") };
        var second = new SecondAction(_options, Log);
        using var services = CreateServices(first, second);
        var pipeline = new TestPipeline(services, _options, Log);
        var context = new TestContext("Acme");

        // Act
        var exception = await Record.ExceptionAsync(async () => await pipeline.RunAsync(context));

        // Assert
        Assert.Equal("Simulated failure", exception?.Message);
        Assert.False(context.IsProcessed);
        Assert.Equal(["running"], context.Steps);
        Assert.Equal(0, second.BatchCount);
    }

    [Theory]
    [InlineData(ErrorHandling.Default, true)]
    [InlineData(ErrorHandling.Continue, false)]
    [InlineData(ErrorHandling.Throw, true)]
    public async Task RunAsync_ActionThrowsForOneContext_AppliesErrorHandling(ErrorHandling errorHandling, bool hasError)
    {
        // Arrange
        var first = new FirstAction(_options, Log)
        {
            ErrorHandling = errorHandling,
            Process = c =>
            {
                if (c.Name is "failed")
                    throw new InvalidOperationException("Simulated failure");
            }
        };
        using var services = CreateServices(first, new SecondAction(_options, Log));
        var pipeline = new TestPipeline(services, _options, Log);
        TestContext[] contexts = [new("failed"), new("processed")];

        // Act
        await pipeline.RunAsync(contexts);

        // Assert
        Assert.Equal([hasError, false], contexts.Select(c => c.HasError));
        Assert.Equal([!hasError, true], contexts.Select(c => c.IsProcessed));
        Assert.Equal(hasError ? "Simulated failure" : null, contexts[0].ErrorMessage);
    }

    [Fact]
    public async Task RunAsync_ActionDoesNotImplementProcess_SetsError()
    {
        // Arrange
        var first = new FirstAction(_options, Log) { Process = null };
        using var services = CreateServices(first, new SecondAction(_options, Log));
        var pipeline = new TestPipeline(services, _options, Log);
        var context = new TestContext("Acme");

        // Act
        await pipeline.RunAsync(context);

        // Assert
        Assert.IsType<NotImplementedException>(context.Exception);
        Assert.False(context.IsProcessed);
    }

    [Fact]
    public async Task RunAsync_ActionDisabled_SkipsAction()
    {
        // Arrange
        var options = new AppOptions { DisabledPipelineActions = [nameof(FirstAction).ToLowerInvariant()] };
        var first = new FirstAction(options, Log);
        var second = new SecondAction(options, Log);
        using var services = CreateServices(first, second);
        var pipeline = new TestPipeline(services, options, Log);

        // Act
        await pipeline.RunAsync(new TestContext("Acme"));

        // Assert
        Assert.False(first.Enabled);
        Assert.Equal(0, first.BatchCount);
        Assert.Equal(1, second.BatchCount);
    }

    [Fact]
    public async Task RunAsync_ContextsFailedAndCancelled_PassesOnlyThoseToFailedStep()
    {
        // Arrange
        var first = new FirstAction(_options, Log) { Process = FailOrCancel };
        using var services = CreateServices(first, new SecondAction(_options, Log));
        var pipeline = new TestPipeline(services, _options, Log);

        // Act
        await pipeline.RunAsync([new TestContext("processed"), new TestContext("cancelled"), new TestContext("failed")]);

        // Assert
        Assert.Equal(["cancelled", "failed"], first.FailedContexts.Select(c => c.Name));
    }

    [Fact]
    public async Task RunAsync_ActionAndFailedStepThrow_ThrowsOriginalError()
    {
        // Arrange
        var first = new FirstAction(_options, Log)
        {
            ProcessBatch = () => throw new InvalidOperationException("Original error"),
            ProcessFailed = () => throw new InvalidOperationException("Error in failed step")
        };
        var second = new SecondAction(_options, Log);
        using var services = CreateServices(first, second);
        var pipeline = new TestPipeline(services, _options, Log);

        // Act
        var exception = await Record.ExceptionAsync(async () => await pipeline.RunAsync(new TestContext("Acme")));

        // Assert
        Assert.Equal("Original error", exception?.Message);
        Assert.Single(first.FailedContexts);
        Assert.Single(second.FailedContexts);
    }

    [Fact]
    public void Constructor_ActionCannotBeCreated_Throws()
    {
        // Arrange
        using var services = new ServiceCollection().BuildServiceProvider();

        // Act
        var exception = Record.Exception(() => new TestPipeline(services, _options, Log));

        // Assert
        Assert.IsType<InvalidOperationException>(exception);
    }

    private static ServiceProvider CreateServices(FirstAction first, SecondAction second)
    {
        return new ServiceCollection().AddSingleton(first).AddSingleton(second).BuildServiceProvider();
    }

    private static void FailOrCancel(TestContext context)
    {
        context.IsCancelled = context.Name is "cancelled";
        if (context.Name is "failed")
            context.SetError("Simulated failure");
    }

    public enum ErrorHandling { Default, Continue, Throw }

    private sealed class TestContext(string name) : PipelineContextBase
    {
        public string Name { get; } = name;
        public List<string> Steps { get; } = [];
    }

    private abstract class TestActionBase(AppOptions options, ILoggerFactory loggerFactory) : PipelineActionBase<TestContext>(options, loggerFactory)
    {
        public Action<TestContext>? Process { get; init; } = _ => { };
        public Action? ProcessBatch { get; init; }
        public Action? ProcessFailed { get; init; }
        public List<TestContext> FailedContexts { get; } = [];
        public ErrorHandling ErrorHandling { get; init; }
        public int BatchCount { get; private set; }

        public override Task ProcessBatchAsync(ICollection<TestContext> contexts)
        {
            BatchCount++;
            ContinueOnError = ErrorHandling is ErrorHandling.Continue;
            ProcessBatch?.Invoke();
            return base.ProcessBatchAsync(contexts);
        }

        public override Task ProcessAsync(TestContext context)
        {
            if (Process is null)
                return base.ProcessAsync(context);

            Process(context);
            return Task.CompletedTask;
        }

        public override Task ProcessFailedBatchAsync(IReadOnlyCollection<TestContext> failedContexts)
        {
            FailedContexts.AddRange(failedContexts);
            ProcessFailed?.Invoke();
            return base.ProcessFailedBatchAsync(failedContexts);
        }

        public override bool HandleError(Exception exception, TestContext context)
        {
            if (ErrorHandling is ErrorHandling.Throw)
                throw new InvalidOperationException("Error handler failed");

            return base.HandleError(exception, context);
        }
    }

    // Declared out of order, so the test fails when the pipeline ignores the priority.
    [Priority(20)]
    private sealed class SecondAction(AppOptions options, ILoggerFactory loggerFactory) : TestActionBase(options, loggerFactory);

    [Priority(10)]
    private sealed class FirstAction(AppOptions options, ILoggerFactory loggerFactory) : TestActionBase(options, loggerFactory);

    private sealed class TestPipeline(IServiceProvider services, AppOptions options, ILoggerFactory loggerFactory)
        : PipelineBase<TestContext, TestActionBase>(services, options, loggerFactory)
    {
        protected override void PipelineRunning(ICollection<TestContext> contexts)
        {
            foreach (var context in contexts)
                context.Steps.Add("running");

            base.PipelineRunning(contexts);
        }

        protected override void PipelineCompleted(ICollection<TestContext> contexts)
        {
            foreach (var context in contexts)
                context.Steps.Add("completed");

            base.PipelineCompleted(contexts);
        }
    }
}
