using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.Java;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class JavaPlatformTests : TestWithLoggingBase
{
    private static readonly int Version = StackingVersions.Latest;
    private readonly JavaPlatform _platform = new();

    public JavaPlatformTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("com.acme.OrderService$$SpringCGLIB$$0.place", "com.acme.OrderService.place")]
    [InlineData("com.acme.Importer.lambda$processAll$3", "com.acme.Importer.processAll.lambda")]
    [InlineData("harvest.PeriodicHarvest$$anonfun$receive$1.applyOrElse", "harvest.PeriodicHarvest.receive.lambda")]
    [InlineData("services.Config$$anonfun$configString$1$$anonfun$apply$2.apply", "services.Config.configString.lambda")]
    [InlineData("services.Config$$anonfun$1.apply", "services.Config.lambda")]
    [InlineData("com.acme.Orders$$anon$1.run", "com.acme.Orders.run")]
    [InlineData("stacktraces.core$make_sandwich.invoke", "stacktraces.core.make_sandwich")]
    [InlineData("stacktraces.core$make_sandwich$fn__1187.invoke", "stacktraces.core.make_sandwich.lambda")]
    [InlineData("user$eval2411$fn__2413.invoke", "user.eval.lambda")]
    [InlineData("com.acme.ui.CategoryListViewModel$1.invokeSuspend", "com.acme.ui.CategoryListViewModel.lambda")]
    [InlineData("com.acme.Worker$1.run", "com.acme.Worker.run")]
    [InlineData("com.acme.OrderService$process$1.invokeSuspend", "com.acme.OrderService.process.lambda")]
    public void NormalizeName_GeneratedNames_FoldIntoTheDeveloperName(string qualifiedName, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string normalized = JavaPlatform.NormalizeName(qualifiedName);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("\tat org.springframework.orm.jpa.JpaTransactionManager.doCommit(JpaTransactionManager.java:565) ~[spring-orm-6.1.2.jar:6.1.2]")]
    [InlineData("\tat com.acme.gallery.GalleryController.update(GalleryController.java:41) ~[classes/:na]")]
    [InlineData("        at com.acme.gallery.GalleryController.update(GalleryController.java:41) [classes/:?]")]
    [InlineData("\tat java.base/java.lang.Thread.run(Thread.java:1583) ~[?:?]")]
    public void CountFrameLines_LogbackAndLog4jPackagingData_ReadsTheFrame(string line)
    {
        // Arrange is provided by the theory data.

        // Act
        int count = _platform.CountFrameLines(line, Version);

        // Assert
        Assert.Equal(1, count);
    }

    [Fact]
    public void Parse_LogbackPackagingData_ParsesTheFrame()
    {
        // Arrange
        const string raw = "org.springframework.orm.ObjectOptimisticLockingFailureException: Row was updated\n"
            + "\tat com.acme.gallery.GalleryController.update(GalleryController.java:41) ~[classes/:na]\n"
            + "\t... 12 common frames omitted";

        // Act
        var parsed = _platform.Parse(raw, Version);

        // Assert
        var frame = Assert.Single(parsed.Frames);
        Assert.Equal("com.acme.gallery", frame.DeclaringNamespace);
        Assert.Equal("GalleryController", frame.DeclaringType);
        Assert.Equal("update", frame.Name);
        Assert.Equal("GalleryController.java", frame.FileName);
        Assert.Equal(41, frame.LineNumber);
    }

    [Theory]
    [InlineData("\tat com.acme.report.Totals$$Lambda$3/455659002.apply(Unknown Source)")]
    [InlineData("\tat com.acme.report.Totals$$Lambda/0x0000000800c4b440.apply(Unknown Source)")]
    [InlineData("\tat app//com.acme.report.Totals$$Lambda$14/0x0000000800c4b440.apply(Unknown Source)")]
    public void Parse_LambdaClassAddress_IsLeftOutOfTheType(string line)
    {
        // Arrange is provided by the theory data.

        // Act
        var parsed = _platform.Parse(line, Version);

        // Assert
        var frame = Assert.Single(parsed.Frames);
        Assert.Equal("com.acme.report", frame.DeclaringNamespace);
        Assert.StartsWith("Totals$$Lambda", frame.DeclaringType);
        Assert.Equal("apply", frame.Name);
        Assert.True(_platform.IsSkippedFrame(frame, Version));
    }

    [Fact]
    public void Parse_AndroidCallSiteCause_HasNoType()
    {
        // Arrange
        const string raw = "android.app.RemoteServiceException$ForegroundServiceDidNotStartInTimeException: Context.startForegroundService() did not then call Service.startForeground()\n"
            + "\tat android.app.ActivityThread.throwRemoteServiceException(ActivityThread.java:1977)\n"
            + "Caused by: android.app.StackTrace: Last startServiceCommon() call for this service was made here\n"
            + "\tat android.app.ContextImpl.startServiceCommon(ContextImpl.java:1915)\n"
            + "\tat com.acme.tracker.MainActivity.startTracking(MainActivity.kt:30)";

        // Act
        var parsed = _platform.Parse(raw, Version);

        // Assert
        var cause = Assert.Single(parsed.InnerErrors);
        Assert.Null(cause.Type);
        Assert.Equal(2, cause.Frames.Count);
    }

    [Theory]
    [InlineData("SignUpActivity", "q", "SourceFile", true)]
    [InlineData("a", "b", "Unknown Source", true)]
    [InlineData("a", "b", null, true)]
    [InlineData("SignUpActivity", "q", "SignUpActivity.java", false)]
    [InlineData("SignUpActivity", "go", null, false)]
    [InlineData("SignUpActivity", "onClick", "SourceFile", false)]
    public void GetKey_R8RenamedMethod_IsObfuscated(string type, string method, string? fileName, bool expected)
    {
        // Arrange
        var frame = new StackFrame { DeclaringNamespace = "com.acme.app", DeclaringType = type, Name = method, FileName = fileName };
        var description = _platform.Describe(frame, Version);

        // Act
        var key = _platform.GetKey(frame, description, Version);

        // Assert
        Assert.Equal(expected, String.Equals(key.Key, "<obfuscated>", StringComparison.Ordinal));
        Assert.Equal(!expected, key.IsReliable);
    }

    [Theory]
    [InlineData("sun.nio.ch", true)]
    [InlineData("java.net", true)]
    [InlineData("jdk.internal.reflect", true)]
    [InlineData("javax.net.ssl", false)]
    [InlineData("javafx.scene", false)]
    [InlineData("io.netty.channel", false)]
    public void IsRuntimeFrame_JdkPackages_AreRuntime(string ns, bool expected)
    {
        // Arrange
        var frame = new StackFrame { DeclaringNamespace = ns, DeclaringType = "Foo", Name = "bar" };

        // Act
        bool isRuntime = _platform.IsRuntimeFrame(frame, _platform.Describe(frame, Version), Version);

        // Assert
        Assert.Equal(expected, isRuntime);
    }
}
