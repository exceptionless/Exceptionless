using System.Text;
using System.Text.Json;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Plugins.EventParser;
using Exceptionless.Core.Plugins.EventUpgrader;
using Exceptionless.Tests.Utility;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class EventUpgraderTests : TestWithServices
{
    private readonly EventUpgraderPluginManager _upgrader;
    private readonly EventParserPluginManager _parser;
    private readonly JsonSerializerOptions _jsonOptions;

    public EventUpgraderTests(ITestOutputHelper output) : base(output)
    {
        _upgrader = GetService<EventUpgraderPluginManager>();
        _parser = GetService<EventParserPluginManager>();
        _jsonOptions = GetService<JsonSerializerOptions>();
    }

    [Theory]
    [MemberData(nameof(Errors))]
    public void ParseErrors(string errorFilePath)
    {
        string json = File.ReadAllText(errorFilePath);
        var ctx = new EventUpgraderContext(json);

        _upgrader.Upgrade(ctx);
        string expectedContent = File.ReadAllText(Path.ChangeExtension(errorFilePath, ".expected.json"));
        JsonAssert.AssertJsonEquivalent(expectedContent, ctx.Documents.First().ToFormattedString(_jsonOptions));

        var events = _parser.ParseEvents(Encoding.UTF8.GetBytes(ctx.Documents.ToFormattedString(_jsonOptions)), Encoding.UTF8, 2, "exceptionless/2.0.0.0");
        Assert.Single(events);
    }

    public static IEnumerable<object[]> Errors
    {
        get
        {
            var result = new List<object[]>();
            foreach (string file in Directory.GetFiles(Path.Combine("..", "..", "..", "ErrorData"), "*.json", SearchOption.AllDirectories).Where(f => !f.EndsWith(".expected.json")))
                result.Add([Path.GetFullPath(file)]);

            return result.ToArray();
        }
    }
}
