using System.Collections.Concurrent;
using System.Diagnostics;
using Exceptionless.Core.Extensions;
using Exceptionless.Tests.Extensions;
using FluentRest;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace Exceptionless.Tests.Api;

public sealed class RequestTraceTests : IntegrationTestsBase
{
    private readonly RequestTraceProcessor _traces;

    public RequestTraceTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory)
    {
        _traces = GetService<RequestTraceProcessor>();
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.AddSingleton<RequestTraceProcessor>();
        services.ConfigureOpenTelemetryTracerProvider((sp, builder) => builder.AddProcessor(sp.GetRequiredService<RequestTraceProcessor>()));
    }

    [Fact]
    public async Task Request_PathWithToken_RedactsTokenInTrace()
    {
        // Arrange
        string token = StringExtensions.GetNewToken();
        var traceId = ActivityTraceId.CreateRandom();
        var trace = _traces.WaitForTrace(traceId);

        // Act
        await SendRequestAsync(r => r
            .Post()
            .Header("traceparent", $"00-{traceId}-{ActivitySpanId.CreateRandom()}-01")
            .AppendPaths("auth", "cancel-reset-password", token)
            .StatusCodeShouldBeOk()
        );
        // The response arrives before the trace ends.
        var tags = await trace.WaitAsync(TimeSpan.FromSeconds(10), TestCancellationToken);

        // Assert
        Assert.Contains(tags, tag => String.Equals(tag.Key, "url.path", StringComparison.Ordinal) && Equals(tag.Value, "/api/v2/auth/cancel-reset-password/[REDACTED]"));
        Assert.DoesNotContain(tags, tag => tag.Value?.ToString()?.Contains(token, StringComparison.Ordinal) is true);
    }

    private sealed class RequestTraceProcessor : BaseProcessor<Activity>
    {
        private readonly ConcurrentDictionary<ActivityTraceId, TaskCompletionSource<KeyValuePair<string, object?>[]>> _traces = new();

        public Task<KeyValuePair<string, object?>[]> WaitForTrace(ActivityTraceId traceId)
        {
            return _traces.GetOrAdd(traceId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }

        public override void OnEnd(Activity activity)
        {
            // Queries made by the request share its trace.
            if (activity.Kind == ActivityKind.Server && _traces.TryGetValue(activity.TraceId, out var trace))
                trace.TrySetResult(activity.TagObjects.ToArray());
        }
    }
}
