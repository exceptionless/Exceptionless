using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Extensions;

public sealed class PersistentEventExtensionsTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Fact]
    public void UpdateSessionStart_FractionalSeconds_PreservesTickPrecision()
    {
        // Arrange
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var session = new PersistentEvent { Type = Event.KnownTypes.Session, Date = start };
        var lastActivity = start.UtcDateTime.AddTicks(1_234_567_891);

        // Act
        bool updated = session.UpdateSessionStart(lastActivity);

        // Assert
        Assert.True(updated);
        Assert.Equal(123.4567891m, session.Value);
    }

    [Fact]
    public void CopyDataToIndex_PrimitiveAndStringValues_IndexesExpectedSuffixes()
    {
        // Arrange
        var timestamp = new DateTimeOffset(2026, 6, 15, 12, 30, 0, TimeSpan.Zero);
        var ev = new PersistentEvent
        {
            Type = Event.KnownTypes.Log,
            Data = new DataDictionary
            {
                ["flag"] = true,
                ["boolText"] = "True",
                ["count"] = 42,
                ["decimalText"] = "-12.5",
                ["sciText"] = "1e5",
                ["dateVal"] = timestamp,
                ["dateText"] = "2026-06-15T12:30:00+00:00",
                ["quotedText"] = "\"hello\"",
                ["plainText"] = "EventPostsJob",
                ["jsonText"] = "{\"ignored\":true}",
                ["@ref:session"] = "session-12345",
                ["@version"] = "1.0.0"
            }
        };

        // Act
        ev.CopyDataToIndex();

        // Assert
        Assert.NotNull(ev.Idx);
        Assert.Equal(true, ev.Idx["flag-b"]);
        Assert.Equal(true, ev.Idx["booltext-b"]);
        Assert.Equal(42, ev.Idx["count-n"]);
        Assert.Equal(-12.5m, ev.Idx["decimaltext-n"]);
        Assert.Equal(100000d, ev.Idx["scitext-n"]);
        Assert.Equal(timestamp, ev.Idx["dateval-d"]);
        Assert.Equal(timestamp, ev.Idx["datetext-d"]);
        Assert.Equal("hello", ev.Idx["quotedtext-s"]);
        Assert.Equal("EventPostsJob", ev.Idx["plaintext-s"]);
        Assert.Equal("session-12345", ev.Idx["session-r"]);
        Assert.False(ev.Idx.ContainsKey("jsontext-s"));
        Assert.False(ev.Idx.ContainsKey("@version-s"));
    }
}
