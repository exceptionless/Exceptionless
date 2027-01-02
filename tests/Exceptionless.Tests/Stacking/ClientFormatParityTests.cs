using System.Text.Json;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Serialization;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

/// <summary>
/// Clients are moving from sending parsed frames to sending raw stack traces. On platform-aware stacking versions the
/// same exception must stack the same either way, so a project can update its client without its stacks splitting.
/// <c>Data/client-parity-dotnet.json</c> holds real exceptions as the Exceptionless .NET client 6.2 sends them, next to
/// their <c>Exception.ToString()</c> output.
/// </summary>
public sealed class ClientFormatParityTests : TestWithLoggingBase
{
    private static readonly ITextSerializer Serializer = new SystemTextJsonSerializer(new JsonSerializerOptions().ConfigureExceptionlessDefaults());
    private readonly StackingEngine _engine = new(Serializer);

    public ClientFormatParityTests(ITestOutputHelper output) : base(output) { }

    public static TheoryData<string> Cases
    {
        get
        {
            var data = new TheoryData<string>();
            using var document = JsonDocument.Parse(File.ReadAllText(GetDataPath()));
            foreach (var item in document.RootElement.EnumerateArray())
                data.Add(item.GetProperty("name").GetString()!);

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void GetSignature_StructuredAndRawFromTheSameException_StackTogether(string name)
    {
        // Arrange
        using var document = JsonDocument.Parse(File.ReadAllText(GetDataPath()));
        var item = document.RootElement.EnumerateArray().Single(i => String.Equals(i.GetProperty("name").GetString(), name, StringComparison.Ordinal));
        var structured = Serializer.Deserialize<Error>(item.GetProperty("structured").GetRawText())!;
        var raw = new Error
        {
            Type = item.GetProperty("type").GetString(),
            Message = item.GetProperty("message").GetString(),
            RawStackTrace = item.GetProperty("raw").GetString()
        };

        // Act
        var structuredResult = GetSignature(structured);
        var rawResult = GetSignature(raw);

        // Assert
        Assert.NotNull(structuredResult);
        Assert.NotNull(rawResult);
        Assert.Equal(structuredResult.SignatureData, rawResult.SignatureData);
    }

    private StackingResult? GetSignature(Error error)
    {
        var platform = _engine.DetectPlatform(error, StackingVersions.Latest);
        _engine.ParseRawStackTraces(error, platform, StackingVersions.Latest);
        return _engine.GetSignature(error, new StackingOptions { Platform = platform.Name });
    }

    private static string GetDataPath() => Path.Combine("..", "..", "..", "Stacking", "Data", "client-parity-dotnet.json");
}
