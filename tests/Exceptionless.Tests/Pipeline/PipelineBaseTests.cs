using Exceptionless.Core;
using Exceptionless.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Exceptionless.Tests.Pipeline;

public sealed class PipelineBaseTests : TestWithServices
{
    private readonly AppOptions _options;

    public PipelineBaseTests(ITestOutputHelper output) : base(output)
    {
        _options = GetService<AppOptions>();
    }

    [Fact]
    public async Task RunAsync_ContextsFailedAndCancelled_PassesOnlyThoseToFailedStep()
    {
        // Arrange
        var action = new TestAction(_options, Log)
        {
            Process = context =>
            {
                context.IsCancelled = context.Name is "cancelled";
                if (context.Name is "failed")
                    context.SetError("Simulated failure");
            }
        };
        using var services = new ServiceCollection().AddSingleton(action).BuildServiceProvider();
        var pipeline = new TestPipeline(services, _options, Log);

        // Act
        await pipeline.RunAsync([new TestContext("processed"), new TestContext("cancelled"), new TestContext("failed")]);

        // Assert
        Assert.Equal(["cancelled", "failed"], action.UnprocessedContexts.Select(c => c.Name));
    }

    [Fact]
    public async Task RunAsync_ActionAndFailedStepThrow_ThrowsOriginalError()
    {
        // Arrange
        var action = new TestAction(_options, Log)
        {
            Process = _ => throw new InvalidOperationException("Original error"),
            ProcessFailed = () => throw new InvalidOperationException("Error in failed step")
        };
        using var services = new ServiceCollection().AddSingleton(action).BuildServiceProvider();
        var pipeline = new TestPipeline(services, _options, Log);

        // Act
        var exception = await Record.ExceptionAsync(async () => await pipeline.RunAsync(new TestContext("failed")));

        // Assert
        Assert.Equal("Original error", exception?.Message);
        Assert.Single(action.UnprocessedContexts);
    }

    private sealed class TestContext(string name) : PipelineContextBase
    {
        public string Name { get; } = name;
    }

    private sealed class TestAction(AppOptions options, ILoggerFactory loggerFactory) : PipelineActionBase<TestContext>(options, loggerFactory)
    {
        public required Action<TestContext> Process { get; init; }
        public Action? ProcessFailed { get; init; }
        public List<TestContext> UnprocessedContexts { get; } = [];

        public override Task ProcessBatchAsync(ICollection<TestContext> contexts)
        {
            foreach (var context in contexts)
                Process(context);

            return Task.CompletedTask;
        }

        public override Task ProcessFailedBatchAsync(IReadOnlyCollection<TestContext> unprocessedContexts)
        {
            UnprocessedContexts.AddRange(unprocessedContexts);
            ProcessFailed?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class TestPipeline(IServiceProvider services, AppOptions options, ILoggerFactory loggerFactory)
        : PipelineBase<TestContext, TestAction>(services, options, loggerFactory)
    {
        protected override IList<Type> GetActionTypes() => [typeof(TestAction)];
    }
}
