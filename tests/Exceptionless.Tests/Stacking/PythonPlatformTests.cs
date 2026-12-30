using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.Python;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class PythonPlatformTests : TestWithLoggingBase
{
    private readonly PythonPlatform _platform = new();

    public PythonPlatformTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Parse_NestedExceptionGroups_ReadsEachSubExceptionAsAnAggregateChild()
    {
        // Arrange
        const string raw = """
              + Exception Group Traceback (most recent call last):
              |   File "/app/jobs.py", line 20, in run
              | ExceptionGroup: outer (2 sub-exceptions)
              +-+---------------- 1 ----------------
                | Exception Group Traceback (most recent call last):
                |   File "/app/jobs.py", line 11, in inner
                | ExceptionGroup: inner (2 sub-exceptions)
                +-+---------------- 1 ----------------
                  | Traceback (most recent call last):
                  |   File "/app/jobs.py", line 2, in a
                  | ValueError: 1
                  +---------------- 2 ----------------
                  | Traceback (most recent call last):
                  |   File "/app/jobs.py", line 2, in a
                  | ValueError: 1
                  |
                  | The above exception was the direct cause of the following exception:
                  |
                  | Traceback (most recent call last):
                  |   File "/app/jobs.py", line 5, in b
                  | KeyError: 'k'
                  +------------------------------------
                +---------------- 2 ----------------
                | Traceback (most recent call last):
                |   File "/app/jobs.py", line 16, in outer
                | TypeError: 2
                +------------------------------------
            """;

        // Act
        var parsed = _platform.Parse(raw, StackingVersions.Latest);

        // Assert
        Assert.Equal("run", Assert.Single(parsed.Frames).Name);
        Assert.Equal(2, parsed.AggregateErrors.Count);

        var inner = parsed.AggregateErrors[0];
        Assert.Equal("ExceptionGroup", inner.Type);
        Assert.Equal("inner", Assert.Single(inner.Frames).Name);
        Assert.Equal(["ValueError", "KeyError"], inner.AggregateErrors.Select(e => e.Type));
        Assert.Equal("ValueError", Assert.Single(inner.AggregateErrors[1].InnerErrors).Type);

        Assert.Equal("TypeError", parsed.AggregateErrors[1].Type);
        Assert.Equal("outer", Assert.Single(parsed.AggregateErrors[1].Frames).Name);
    }

    [Fact]
    public void CountFrameLines_FramesInsideAnExceptionGroupBox_CountsThem()
    {
        // Arrange
        const string raw = """
              + Exception Group Traceback (most recent call last):
              |   File "/app/jobs.py", line 12, in refresh_all
              | ExceptionGroup: unhandled errors in a TaskGroup (1 sub-exception)
              +-+---------------- 1 ----------------
                | Traceback (most recent call last):
                |   File "/app/jobs.py", line 7, in fetch_one
                | ValueError: unknown symbol 'BAD'
                +------------------------------------
            """;

        // Act
        int count = _platform.CountFrameLines(raw, StackingVersions.Latest);

        // Assert
        Assert.Equal(2, count);
    }

    [Fact]
    public void Parse_TimeoutCausedByCancellation_DropsTheCancelledError()
    {
        // Arrange
        const string raw = """
            Traceback (most recent call last):
              File "/app/jobs/prices.py", line 18, in fetch_prices
                await asyncio.sleep(10)
            asyncio.exceptions.CancelledError

            The above exception was the direct cause of the following exception:

            Traceback (most recent call last):
              File "/app/jobs/prices.py", line 22, in refresh_with_timeout
                async with asyncio.timeout(0.01):
              File "/usr/lib/python3.14/asyncio/timeouts.py", line 114, in __aexit__
                raise TimeoutError from exc_val
            TimeoutError
            """;

        // Act
        var parsed = _platform.Parse(raw, StackingVersions.Latest);

        // Assert
        Assert.Empty(parsed.InnerErrors);
        Assert.Equal(["__aexit__", "refresh_with_timeout"], parsed.Frames.Select(f => f.Name));
    }

    [Fact]
    public void Parse_ColoredTraceback_IgnoresTheColors()
    {
        // Arrange
        const string raw = "Traceback (most recent call last):\n  File \u001b[35m\"/app/reports/totals.py\"\u001b[0m, line \u001b[35m5\u001b[0m, in \u001b[35mbuild_totals\u001b[0m\n\u001b[1;35mKeyError\u001b[0m: \u001b[35m'amount'\u001b[0m";

        // Act
        var parsed = _platform.Parse(raw, StackingVersions.Latest);

        // Assert
        var frame = Assert.Single(parsed.Frames);
        Assert.Equal("build_totals", frame.Name);
        Assert.Equal("/app/reports/totals.py", frame.FileName);
        Assert.Equal(5, frame.LineNumber);
    }

    [Fact]
    public void Parse_TraceLongerThanTheLimit_KeepsTheEndAndTheInnermostFrames()
    {
        // Arrange
        var lines = new List<string> { "Traceback (most recent call last):" };
        for (int index = 0; index < 2000; index++)
        {
            lines.Add($"  File \"/app/reports/totals.py\", line {(index % 2 == 0 ? 26 : 30)}, in {(index % 2 == 0 ? "ping" : "pong")}");
            lines.Add(index % 2 == 0 ? "    return pong(n + 1)" : "    return ping(n + 1)");
        }

        lines.Add("RecursionError: maximum recursion depth exceeded");
        lines.Add("");
        lines.Add("The above exception was the direct cause of the following exception:");
        lines.Add("");
        lines.Add("Traceback (most recent call last):");
        lines.Add("  File \"/app/reports/totals.py\", line 41, in export");
        lines.Add("    raise ExportError(\"export failed\") from e");
        lines.Add("reports.totals.ExportError: export failed");

        // Act
        var parsed = _platform.Parse(String.Join('\n', lines), StackingVersions.Latest);

        // Assert
        Assert.Equal("export", Assert.Single(parsed.Frames).Name);
        var cause = Assert.Single(parsed.InnerErrors);
        Assert.Equal("RecursionError", cause.Type);
        Assert.Equal(StackingPlatform.MaximumFrames, cause.Frames.Count);
        Assert.Equal("pong", cause.Frames[0].Name);
    }

    [Theory]
    [InlineData("builtins.KeyError", "KeyError")]
    [InlineData("asyncio.exceptions.TimeoutError", "TimeoutError")]
    [InlineData("concurrent.futures._base.TimeoutError", "TimeoutError")]
    [InlineData("socket.timeout", "TimeoutError")]
    [InlineData("requests.exceptions.Timeout", "requests.exceptions.Timeout")]
    public void NormalizeErrorType_RuntimeAliases_UseOneName(string type, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string? normalized = _platform.NormalizeErrorType(type, StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("/app/main.py", "main.py:handler")]
    [InlineData("/workspace/main.py", "main.py:handler")]
    [InlineData("/var/task/main.py", "main.py:handler")]
    [InlineData("/usr/src/app/main.py", "main.py:handler")]
    [InlineData("/home/site/wwwroot/main.py", "main.py:handler")]
    [InlineData("/home/dev/main.py", "main.py:handler")]
    [InlineData(@"C:\app\main.py", "main.py:handler")]
    [InlineData("/app/orders/main.py", "orders/main.py:handler")]
    [InlineData("/srv/acme/app/main.py", "app/main.py:handler")]
    [InlineData("/home/dev/acme/main.py", "acme/main.py:handler")]
    [InlineData("/tmp/ipykernel_27400/2248173011.py", "ipykernel/2248173011.py:handler")]
    [InlineData("<ipython-input-6-729c3e87d98c>", "<ipython-input-729c3e87d98c>:handler")]
    public void GetKey_DeploymentFoldersAndNotebookCells_AreLeftOut(string fileName, string expected)
    {
        // Arrange
        var frame = new StackFrame { Name = "handler", FileName = fileName };

        // Act
        var key = _platform.GetKey(frame, _platform.Describe(frame, StackingVersions.Latest), StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, key.Key);
    }
}
