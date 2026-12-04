using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.Go;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class GoPlatformTests : TestWithLoggingBase
{
    private readonly GoPlatform _platform = new();

    public GoPlatformTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("\t/usr/local/go/src/runtime/panic.go:992 +0x50 fp=0xc0001a99e0 sp=0xc0001a99b0 pc=0x43df90", "/usr/local/go/src/runtime/panic.go", 992)]
    [InlineData("\tC:/Program Files/Go/src/net/http/server.go:2109 +0x2f", "C:/Program Files/Go/src/net/http/server.go", 2109)]
    [InlineData("        /home/runner/work/temporal/temporal/fx.go:733 +0x7ae", "/home/runner/work/temporal/temporal/fx.go", 733)]
    [InlineData("\t/app/orders/service.go:42", "/app/orders/service.go", 42)]
    public void Parse_LocationLines_ReadFileAndLine(string location, string expectedFile, int expectedLine)
    {
        // Arrange
        string trace = $"goroutine 1 [running]:\nmain.main()\n{location}\n";

        // Act
        var frame = Assert.Single(_platform.Parse(trace, StackingVersions.Latest).Frames);

        // Assert
        Assert.Equal("main", frame.DeclaringNamespace);
        Assert.Equal("main", frame.Name);
        Assert.Equal(expectedFile, frame.FileName);
        Assert.Equal(expectedLine, frame.LineNumber);
    }

    [Fact]
    public void CountFrameLines_SpaceIndentedLocations_AreCounted()
    {
        // Arrange
        const string trace = "panic: boom\n\ngoroutine 1 [running]:\nmain.run()\n        /src/main.go:10 +0x1d\nmain.main()\n        /src/main.go:4 +0x17\nexit status 2";

        // Act
        int count = _platform.CountFrameLines(trace, StackingVersions.Latest);

        // Assert
        Assert.Equal(2, count);
    }

    [Fact]
    public void Parse_GinRecoveryOutput_ReadsFunctionsAndPackagesFromPaths()
    {
        // Arrange
        const string trace = """
            /usr/local/go/src/runtime/panic.go:260 (0x44c51c)
            	panicmem: panic(memoryError)
            /root/go/pkg/mod/github.com/gin-gonic/gin@v1.9.1/context.go:955 (0x7a0e22)
            	(*Context).HTML: instance := c.engine.HTMLRender.Instance(name, obj)
            /src/main.go:11 (0x7a19fb)
            /usr/local/go/src/net/http/server.go:2936 (0x6309f5)
            	serverHandler.ServeHTTP: handler.ServeHTTP(rw, req)
            """;

        // Act
        int count = _platform.CountFrameLines(trace, StackingVersions.Latest);
        var frames = _platform.Parse(trace, StackingVersions.Latest).Frames;

        // Assert
        Assert.Equal(4, count);
        Assert.Equal(4, frames.Count);
        Assert.Equal("panicmem", frames[0].Name);
        Assert.Equal("runtime", _platform.GetNamespace(frames[0]));
        Assert.Equal("(*Context).HTML", frames[1].Name);
        Assert.Null(frames[2].Name);
        Assert.Equal("/src/main.go", frames[2].FileName);
        Assert.Null(_platform.GetNamespace(frames[2]));
        Assert.Equal("serverHandler.ServeHTTP", frames[3].Name);
        Assert.Equal("net/http", _platform.GetNamespace(frames[3]));
        Assert.True(_platform.IsRuntimeFrame(frames[0], _platform.Describe(frames[0], StackingVersions.Latest), StackingVersions.Latest));
        Assert.False(_platform.IsRuntimeFrame(frames[3], _platform.Describe(frames[3], StackingVersions.Latest), StackingVersions.Latest));
    }
}
