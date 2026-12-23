using System.Text;
using System.Text.Json;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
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
    [InlineData(false)]
    [InlineData(true)]
    public void ParseEvents_WithMixedNullEntries_PreservesEventOrder(bool useUtf8)
    {
        // Arrange
        const string json = """[null,{"message":"first"},null,{"message":"second"},null,{"message":"third"},null]""";

        // Act
        var events = useUtf8
            ? _parser.ParseEvents(Encoding.UTF8.GetBytes(json).AsSpan(), 2, "exceptionless/2.0.0.0")
            : _parser.ParseEvents(json, 2, "exceptionless/2.0.0.0");

        // Assert
        Assert.Equal(["first", "second", "third"], events.Select(e => e.Message));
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
    public void CanDeserializeEvents(string eventsFilePath)
    {
        string json = File.ReadAllText(eventsFilePath);

        var ev = _serializer.Deserialize<PersistentEvent>(json);
        Assert.NotNull(ev);
    }

    [Fact]
    public void ParseEvents_Utf8SpanWithKnownDataObjects_BindsTypedModelsDirectly()
    {
        // Arrange
        /* language=json */
        const string json = """
        {
            "type": "error",
            "message": "Boom",
            "data": {
                "@error": {
                    "Message": "Boom",
                    "Type": "System.InvalidOperationException",
                    "StackTrace": [
                        {
                            "DeclaringNamespace": "MyApp",
                            "DeclaringType": "Worker",
                            "Name": "Execute",
                            "LineNumber": 42
                        }
                    ]
                },
                "@request": {
                    "HttpMethod": "POST",
                    "ClientIpAddress": "203.0.113.10",
                    "IsSecure": true,
                    "Path": "/api/orders"
                },
                "@environment": {
                    "MachineName": "SRV-01",
                    "ProcessorCount": 8,
                    "OSName": "Linux",
                    "OSVersion": "6.8"
                }
            },
            "@user": {
                "identity": "user@example.com",
                "name": "Ada"
            },
            "@location": {
                "country": "US",
                "locality": "Austin"
            }
        }
        """;
        byte[] utf8 = Encoding.UTF8.GetBytes(json);

        // Act
        var events = _parser.ParseEvents(utf8.AsSpan(), 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.NotNull(ev.Data);

        var error = Assert.IsType<Error>(ev.Data[Event.KnownDataKeys.Error]);
        Assert.Equal("Boom", error.Message);
        Assert.Equal("System.InvalidOperationException", error.Type);
        Assert.NotNull(error.StackTrace);
        var frame = Assert.Single(error.StackTrace);
        Assert.Equal("MyApp", frame.DeclaringNamespace);
        Assert.Equal("Worker", frame.DeclaringType);
        Assert.Equal("Execute", frame.Name);
        Assert.Equal(42, frame.LineNumber);

        var request = Assert.IsType<RequestInfo>(ev.Data[Event.KnownDataKeys.RequestInfo]);
        Assert.Equal("POST", request.HttpMethod);
        Assert.Equal("203.0.113.10", request.ClientIpAddress);
        Assert.True(request.IsSecure);
        Assert.Equal("/api/orders", request.Path);

        var environment = Assert.IsType<EnvironmentInfo>(ev.Data[Event.KnownDataKeys.EnvironmentInfo]);
        Assert.Equal("SRV-01", environment.MachineName);
        Assert.Equal(8, environment.ProcessorCount);
        Assert.Equal("Linux", environment.OSName);
        Assert.Equal("6.8", environment.OSVersion);

        var user = Assert.IsType<UserInfo>(ev.Data[Event.KnownDataKeys.UserInfo]);
        Assert.Equal("user@example.com", user.Identity);
        Assert.Equal("Ada", user.Name);

        var location = Assert.IsType<Location>(ev.Data[Event.KnownDataKeys.Location]);
        Assert.Equal("US", location.Country);
        Assert.Equal("Austin", location.Locality);
    }

    [Theory]
    [InlineData("""{"type":"log","message":"bom object"}""", 1)]
    [InlineData("""[{"type":"log","message":"first"},{"type":"log","message":"second"}]""", 2)]
    public void ParseEvents_Utf8SpanWithBom_ParsesEvents(string json, int expectedCount)
    {
        // Arrange
        byte[] payload = Encoding.UTF8.GetBytes(json);
        byte[] withBom = new byte[3 + payload.Length];
        withBom[0] = 0xEF;
        withBom[1] = 0xBB;
        withBom[2] = 0xBF;
        payload.CopyTo(withBom, 3);

        // Act
        var events = _parser.ParseEvents(withBom.AsSpan(), 2, "exceptionless/2.0.0.0");

        // Assert
        Assert.Equal(expectedCount, events.Count);
    }

    [Theory]
    [InlineData("""{"data":{"@error":{"message":"DataError","type":"System.ArgumentException"}},"@error":{"message":"RootError","type":"System.InvalidOperationException"}}""")]
    [InlineData("""{"@error":{"message":"RootError","type":"System.InvalidOperationException"},"data":{"@error":{"message":"DataError","type":"System.ArgumentException"}}}""")]
    public void ParseEvents_RootAndDataCollision_PreservesBothTypedValues(string json)
    {
        // Arrange
        byte[] utf8 = Encoding.UTF8.GetBytes(json);

        // Act
        var events = _parser.ParseEvents(utf8.AsSpan(), 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.NotNull(ev.Data);
        var primary = Assert.IsType<Error>(ev.Data[Event.KnownDataKeys.Error]);
        var secondary = Assert.IsType<Error>(ev.Data["_@error"]);
        Assert.Equal("DataError", primary.Message);
        Assert.Equal("RootError", secondary.Message);
    }

    [Fact]
    public void ParseEvents_MalformedAndInvalidKnownDataObjects_FallsBackSafely()
    {
        // Arrange
        /* language=json */
        const string json = """{"type":"error","data":{"@request":{"port":"not-an-int","path":"/fallback"},"@user":42}}""";
        byte[] utf8 = Encoding.UTF8.GetBytes(json);

        // Act
        var events = _parser.ParseEvents(utf8.AsSpan(), 2, "exceptionless/2.0.0.0");

        // Assert
        var ev = Assert.Single(events);
        Assert.NotNull(ev.Data);
        var fallbackRequest = Assert.IsType<Dictionary<string, object?>>(ev.Data[Event.KnownDataKeys.RequestInfo]);
        Assert.Equal("/fallback", fallbackRequest["path"]);
        Assert.False(ev.Data.ContainsKey(Event.KnownDataKeys.UserInfo));
        Assert.Equal(42, ev.Data["_@user"]);
    }

    [Fact]
    public void ParseEvents_Utf8PlainTextFallback_DecodesAndParsesLines()
    {
        // Arrange
        byte[] utf8 = Encoding.UTF8.GetBytes("line one\r\nline two");

        // Act
        var events = _parser.ParseEvents(utf8.AsSpan(), 2, "exceptionless/2.0.0.0");

        // Assert
        Assert.Equal(2, events.Count);
        Assert.Equal("line one", events[0].Message);
        Assert.Equal("line two", events[1].Message);
    }

    [Fact]
    public void ParseEvents_PascalCaseUserInfo_PreservesOriginalKeyCasingAndSupportsTypedLookup()
    {
        // Arrange
        /* language=json */
        const string json = """
        {
            "Type": "log",
            "Message": "Response format test",
            "@user": {
                "Identity": "pascal-user@example.com",
                "Name": "Pascal User",
                "Data": {
                    "PlanName": "premium"
                }
            }
        }
        """;
        byte[] utf8 = Encoding.UTF8.GetBytes(json);

        // Act
        var events = _parser.ParseEvents(utf8.AsSpan(), 2, "exceptionless/2.0.0.0");
        var ev = events[0];
        var userInfo = ev.GetUserIdentity(_serializer, _logger);
        string serialized = JsonSerializer.Serialize(ev, _jsonOptions);
        using var doc = JsonDocument.Parse(serialized);

        // Assert
        Assert.Single(events);
        Assert.NotNull(userInfo);
        Assert.Equal("pascal-user@example.com", userInfo.Identity);
        Assert.Equal("Pascal User", userInfo.Name);
        Assert.NotNull(userInfo.Data);
        Assert.Equal("premium", userInfo.Data["PlanName"]);

        var userProp = doc.RootElement.GetProperty("data").GetProperty("@user");
        Assert.True(userProp.TryGetProperty("Identity", out var identityProp));
        Assert.Equal("pascal-user@example.com", identityProp.GetString());
        Assert.True(userProp.TryGetProperty("Name", out var nameProp));
        Assert.Equal("Pascal User", nameProp.GetString());
        Assert.True(userProp.TryGetProperty("Data", out var dataProp));
        Assert.Equal("premium", dataProp.GetProperty("PlanName").GetString());
        Assert.False(userProp.TryGetProperty("identity", out _));
        Assert.False(userProp.TryGetProperty("name", out _));
        Assert.False(userProp.TryGetProperty("data", out _));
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
