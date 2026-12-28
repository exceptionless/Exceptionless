using System.Text;
using System.Text.Json;
using Exceptionless.Core.Models;
using Exceptionless.Core.Plugins.EventParser;
using Exceptionless.Tests.Utility;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Plugins;

public sealed class EventParserTests : TestWithServices
{
    private readonly EventParserPluginManager _parser;
    private readonly ITextSerializer _serializer;
    private readonly JsonSerializerOptions _jsonOptions;

    public EventParserTests(ITestOutputHelper output) : base(output)
    {
        _parser = GetService<EventParserPluginManager>();
        _serializer = GetService<ITextSerializer>();
        _jsonOptions = GetService<JsonSerializerOptions>();
    }

    public static IEnumerable<object?[]> EventData => new[] {
        [" \t", 0, null, Event.KnownTypes.Log], ["simple string", 1, new [] { "simple string" }, Event.KnownTypes.Log],
        [" \r\nsimple string", 1, new [] { "simple string" }, Event.KnownTypes.Log], ["{simple string", 1, new [] { "{simple string" }, Event.KnownTypes.Log
        ],
        ["{simple string,simple string}", 1, new [] { "{simple string,simple string}" }, Event.KnownTypes.Log],
        ["{ \"name\": \"value\" }", 1, new string?[] { null }, Event.KnownTypes.Log],
        ["{ \"message\": \"simple string\" }", 1, new [] { "simple string" }, Event.KnownTypes.Log],
        ["{ \"message\": \"simple string\", \"data\": { \"" + Event.KnownDataKeys.Error + "\": {} } }", 1, new [] { "simple string" }, Event.KnownTypes.Error
        ],
        ["[null]", 1, new [] { "[null]" }, Event.KnownTypes.Log],
        ["[null, { \"message\": \"simple string\" }]", 1, new [] { "simple string" }, Event.KnownTypes.Log],
        ["[simple string", 1, new [] { "[simple string" }, Event.KnownTypes.Log], ["[simple string,simple string]", 1, new [] { "[simple string,simple string]" }, Event.KnownTypes.Log
        ],
            new object?[] { "simple string\r\nsimple string", 2, new [] { "simple string", "simple string" }, Event.KnownTypes.Log }
        };

    [Theory]
    [MemberData(nameof(EventData))]
    public void ParseEvents(string input, int expectedEvents, string?[]? expectedMessage, string expectedType)
    {
        var events = _parser.ParseEvents(Encoding.UTF8.GetBytes(input), Encoding.UTF8, 2, "exceptionless/2.0.0.0");
        Assert.Equal(expectedEvents, events.Count);
        for (int index = 0; index < events.Count; index++)
        {
            var ev = events[index];
            Assert.Equal(expectedMessage?[index], ev.Message);
            Assert.Equal(expectedType, ev.Type);
            Assert.NotEqual(DateTimeOffset.MinValue, ev.Date);
        }
    }

    [Theory]
    [MemberData(nameof(Events))]
    public void VerifyEventParserSerialization(string eventsFilePath)
    {
        string json = File.ReadAllText(eventsFilePath);

        var events = _parser.ParseEvents(Encoding.UTF8.GetBytes(json), Encoding.UTF8, 2, "exceptionless/2.0.0.0");
        Assert.Single(events);
        var ev = events.Single();

        // Verify structural equivalence: parse → serialize should produce
        // content equivalent to the original file (ignoring nulls and empty collections
        // that STJ's WhenWritingNull and EmptyCollectionModifier skip).
        string expectedContent = File.ReadAllText(eventsFilePath);
        string actualContent = JsonSerializer.Serialize(ev, _jsonOptions);
        JsonAssert.AssertJsonEquivalent(expectedContent, actualContent);
    }

    [Theory]
    [InlineData("iso-8859-1", "utf-8", "caf\u00E9", "caf\uFFFD")]
    [InlineData("iso-8859-1", "iso-8859-1", "caf\u00E9", "caf\u00E9")]
    [InlineData("utf-8", "iso-8859-1", "caf\u00E9", "caf\u00C3\u00A9")]
    [InlineData("utf-16", "utf-16", "coffee", "coffee")]
    public void ParseEvents_JsonWithNonUtf8Bytes_DecodesUsingCharSet(string inputCharSet, string charSet, string message, string expectedMessage)
    {
        // Arrange
        byte[] input = Encoding.GetEncoding(inputCharSet).GetBytes($$$"""{"message":"{{{message}}}","data":{"kept":true}}""");

        // Act
        var events = _parser.ParseEvents(input, Encoding.GetEncoding(charSet), 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.Equal(expectedMessage, ev.Message);
        Assert.Equal(true, ev.Data?["kept"]);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-16BE")]
    [InlineData("utf-32")]
    public void ParseEvents_JsonWithByteOrderMark_ReturnsEvent(string charSet)
    {
        // Arrange
        /* language=json */
        const string json = """{"message":"café"}""";
        var encoding = Encoding.GetEncoding(charSet);
        byte[] input = [.. encoding.GetPreamble(), .. encoding.GetBytes(json)];

        // Act
        var events = _parser.ParseEvents(input, encoding, 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.Equal("café", ev.Message);
    }

    [Theory]
    [InlineData("utf-16", "utf-8", "{\"message\":\"coffee\"}")]
    [InlineData("utf-8", "utf-16", "{\"message\":\"coffee\"}")]
    [InlineData("iso-8859-1", "utf-8", "caf\u00E9 failed")]
    public void ParseEvents_UnreadableAsJson_KeepsDecodedTextAsLogMessage(string inputCharSet, string charSet, string body)
    {
        // Arrange
        byte[] input = Encoding.GetEncoding(inputCharSet).GetBytes(body);
        var encoding = Encoding.GetEncoding(charSet);

        // Act
        var events = _parser.ParseEvents(input, encoding, 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.Equal("log", ev.Type);
        Assert.Equal(encoding.GetString(input), ev.Message);
    }

    [Theory]
    [MemberData(nameof(Events))]
    public void CanDeserializeEvents(string eventsFilePath)
    {
        string json = File.ReadAllText(eventsFilePath);

        var ev = _serializer.Deserialize<PersistentEvent>(json);
        Assert.NotNull(ev);
    }

    public static TheoryData<string> Events
    {
        get
        {
            var result = new List<string>();
            foreach (string file in Directory.GetFiles(Path.Combine("..", "..", "..", "Search", "Data"), "event*.json", SearchOption.AllDirectories))
                if (!file.EndsWith("summary.json"))
                    result.Add(Path.GetFullPath(file));

            return new TheoryData<string>(result);
        }
    }
}
