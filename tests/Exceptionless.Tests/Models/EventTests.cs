using Exceptionless.Core.Models;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Models;

public sealed class EventTests(ITestOutputHelper output) : TestWithLoggingBase(output)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetHashCode_EqualEvents_ReturnsSameHashCode(bool hasCollections)
    {
        // Arrange
        var data = new DataDictionary { ["key"] = "value" };
        PersistentEvent CreateEvent(string id) => new()
        {
            Id = id,
            Type = Event.KnownTypes.Log,
            Source = "source",
            Message = "message",
            Geo = "1,2",
            Value = 3,
            Environment = "production",
            Tags = hasCollections ? ["a", "b"] : null,
            Data = hasCollections ? data : null
        };
        var ev = CreateEvent("1");
        var equalEvent = CreateEvent("2");

        // Act
        int hashCode = ev.GetHashCode();
        int equalHashCode = equalEvent.GetHashCode();

        // Assert
        Assert.Equal(ev, equalEvent);
        Assert.Equal(hashCode, equalHashCode);
    }
}
