using Exceptionless.Core;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.EventProcessor;
using Exceptionless.Core.Plugins.EventProcessor.Default;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.Generic;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class StackingPluginTests : TestWithServices
{
    private readonly AppOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ITextSerializer _serializer;

    public StackingPluginTests(ITestOutputHelper output) : base(output)
    {
        _options = GetService<AppOptions>();
        _loggerFactory = GetService<ILoggerFactory>();
        _serializer = GetService<ITextSerializer>();
    }

    [Fact]
    public async Task EventProcessingAsync_PlatformThatThrows_KeepsTheSimpleErrorAndStacksItTheLegacyWay()
    {
        // Arrange
        var engine = new StackingEngine(_serializer, [new ThrowingPlatform(), new GenericPlatform()], []);
        var parsingPlugin = new ErrorParsingPlugin(engine, _serializer, _options, _loggerFactory);
        var stackingPlugin = new StackingPlugin(engine, _serializer, _options, _loggerFactory);
        var simple = CreateContext(new DataDictionary { [Event.KnownDataKeys.SimpleError] = new SimpleError { Type = "Error", Message = "Failed", StackTrace = "at run" } });
        var full = CreateContext(new DataDictionary { [Event.KnownDataKeys.Error] = new Error { Type = "Error", Message = "Failed", Platform = ThrowingPlatform.PlatformName, RawStackTrace = "at run" } });

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => parsingPlugin.EventProcessingAsync(simple));
        await stackingPlugin.EventProcessingAsync(simple);
        await stackingPlugin.EventProcessingAsync(full);

        // Assert
        Assert.NotNull(simple.Event.GetSimpleError(_serializer, _logger));
        Assert.Equal("at run".ToSHA1(), simple.StackSignatureData["StackTrace"]);
        Assert.Equal("at run".ToSHA1(), full.StackSignatureData["StackTrace"]);
        Assert.Null(full.SignatureHash);
    }

    private static EventContext CreateContext(DataDictionary data)
    {
        const string organizationId = "507f1f77bcf86cd799439012";
        return new EventContext(
            new PersistentEvent { Type = Event.KnownTypes.Error, Data = data },
            new Organization { Id = organizationId },
            new Project { Id = "507f1f77bcf86cd799439011", OrganizationId = organizationId, StackingVersion = StackingVersions.Platform });
    }

    private sealed class ThrowingPlatform : StackingPlatform
    {
        public const string PlatformName = "throwing";

        public override string Name => PlatformName;
        public override int CountFrameLines(IReadOnlyList<string> lines, int version) => 10;
        public override int ScoreFrames(IReadOnlyList<StackFrame> frames, int version) => 0;
        public override ParsedStackTrace Parse(string rawStackTrace, int version) => throw new InvalidOperationException("Parse");
        public override string? NormalizeErrorType(string? type, int version) => throw new InvalidOperationException("Type");
        public override FrameDescription Describe(Method method, int version) => default;
        public override FrameKey GetKey(Method method, in FrameDescription description, int version) => default;
    }
}
