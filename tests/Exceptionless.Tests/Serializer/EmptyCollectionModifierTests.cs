using System.Text.Json.Serialization;
using Foundatio.Serializer;
using Xunit;

namespace Exceptionless.Tests.Serializer;

public sealed class EmptyCollectionModifierTests(ITestOutputHelper output) : TestWithServices(output)
{
    [Theory]
    [InlineData(null, "{}")]
    [InlineData(new string[0], "{}")]
    [InlineData(new[] { "Acme" }, """{"names":["Acme"],"value":["Acme"]}""")]
    public void SerializeToString_PropertyWithIgnoreCondition_SkipsNullAndEmptyCollections(string[]? names, string expectedJson)
    {
        // Arrange
        var serializer = GetService<ITextSerializer>();
        var model = new IgnoreConditionModel { Names = names, Value = names };

        // Act
        string json = serializer.SerializeToString(model);

        // Assert
        Assert.Equal(expectedJson, json);
    }

    private sealed record IgnoreConditionModel
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public string[]? Names { get; init; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public object? Value { get; init; }
    }
}
