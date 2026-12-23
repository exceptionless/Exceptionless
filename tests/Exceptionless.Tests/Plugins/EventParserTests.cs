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
        ["[null, { \"message\": \"first\" }, null, { \"message\": \"second\" }, null]", 2, new [] { "first", "second" }, Event.KnownTypes.Log],
        ["[simple string", 1, new [] { "[simple string" }, Event.KnownTypes.Log], ["[simple string,simple string]", 1, new [] { "[simple string,simple string]" }, Event.KnownTypes.Log
        ],
            new object?[] { "simple string\r\nsimple string", 2, new [] { "simple string", "simple string" }, Event.KnownTypes.Log }
        };

    [Theory]
    [MemberData(nameof(EventData))]
    public void ParseEvents(string input, int expectedEvents, string?[]? expectedMessage, string expectedType)
    {
        var events = _parser.ParseEvents(input, 2, "exceptionless/2.0.0.0");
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

        var events = _parser.ParseEvents(json, 2, "exceptionless/2.0.0.0");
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
    [MemberData(nameof(Events))]
    public void ParseEvents_Utf16Input_ReturnsSameEventsAsUtf8(string eventsFilePath)
    {
        // Arrange
        string json = File.ReadAllText(eventsFilePath);
        var utf8Events = _parser.ParseEvents(Encoding.UTF8.GetBytes(json), Encoding.UTF8, 2, "exceptionless/2.0.0.0");
        string expectedContent = JsonSerializer.Serialize(utf8Events, _jsonOptions);

        // Act
        var events = _parser.ParseEvents(Encoding.Unicode.GetBytes(json), Encoding.Unicode, 2, "exceptionless/2.0.0.0");

        // Assert
        Assert.Single(events);
        Assert.Equal(expectedContent, JsonSerializer.Serialize(events, _jsonOptions));
    }

    [Theory]
    [InlineData("utf-8", "caf\uFFFD")]
    [InlineData("iso-8859-1", "caf\u00E9")]
    public void ParseEvents_JsonWithNonUtf8Bytes_DecodesUsingCharSet(string charSet, string expectedMessage)
    {
        // Arrange
        byte[] input = Encoding.Latin1.GetBytes("""{"message":"café","data":{"kept":true}}""");

        // Act
        var events = _parser.ParseEvents(input, Encoding.GetEncoding(charSet), 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.Equal(expectedMessage, ev.Message);
        Assert.Equal(true, ev.Data?["kept"]);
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
