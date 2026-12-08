using System.Text.Json;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Serialization;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Foundatio.Xunit;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Exceptionless.Tests.Stacking;

/// <summary>
/// Runs every fixture under <c>Stacking/Fixtures</c>. A fixture is a real-world error with the frames it should parse to,
/// the signature it should stack by, and a group: fixtures in the same group are the same problem (from another build,
/// deploy, browser or client) and must stack together; fixtures in different groups must not. Adding a fixture file
/// adds a test.
/// </summary>
public sealed class StackingFixtureTests : TestWithLoggingBase
{
    private static readonly string FixtureDirectory = Path.Combine("..", "..", "..", "Stacking", "Fixtures");
    private static readonly ITextSerializer Serializer = new SystemTextJsonSerializer(new JsonSerializerOptions().ConfigureExceptionlessDefaults());
    private readonly StackingEngine _engine = new(Serializer);

    public StackingFixtureTests(ITestOutputHelper output) : base(output) { }

    public static TheoryData<string> Fixtures
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (string file in Directory.GetFiles(FixtureDirectory, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                data.Add(Path.GetRelativePath(FixtureDirectory, file).Replace('\\', '/'));

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void GetSignature_Fixture_ParsesAndStacksAsExpected(string fixtureName)
    {
        // Arrange
        var fixture = LoadFixture(fixtureName);
        _logger.LogInformation("{Description}", fixture.Description);

        // Act
        var (result, platform) = Run(fixture);

        // Assert
        if (fixture.Expected.Platform is not null)
            Assert.Equal(fixture.Expected.Platform, platform);

        Assert.NotNull(result);
        _logger.LogInformation("Signature: {Signature}", String.Join(", ", result.SignatureData.Select(d => $"{d.Key}={d.Value}")));

        if (fixture.Expected.Signature is not null)
            Assert.Equal(fixture.Expected.Signature.OrderBy(d => d.Key, StringComparer.Ordinal), result.SignatureData.ToDictionary().OrderBy(d => d.Key, StringComparer.Ordinal));

        if (fixture.Expected.Frames is not null)
        {
            var frames = fixture.Error.StackTrace;
            Assert.NotNull(frames);
            Assert.True(frames.Count >= fixture.Expected.Frames.Count, $"Expected at least {fixture.Expected.Frames.Count} frames but parsed {frames.Count}.");
            for (int index = 0; index < fixture.Expected.Frames.Count; index++)
                AssertFrame(fixture.Expected.Frames[index], frames[index], index);
        }

        if (fixture.Expected.InnerTypes is not null)
        {
            var innerTypes = new List<string?>();
            for (var inner = fixture.Error.Inner; inner is not null; inner = inner.Inner)
                innerTypes.Add(inner.Type);

            Assert.Equal(fixture.Expected.InnerTypes, innerTypes);
        }

        if (fixture.Expected.InnerErrorCount is { } innerErrorCount)
            Assert.Equal(innerErrorCount, fixture.Error.InnerErrors?.Count ?? 0);
    }

    [Fact]
    public void GetSignature_AllFixtures_StackTheSameProblemTogetherAndDifferentProblemsApart()
    {
        // Arrange
        var fixtures = Fixtures.Select(row => (string)row.Data).Select(name => (Name: name, Fixture: LoadFixture(name))).ToList();

        // Act
        var hashes = fixtures.Select(f => (f.Name, Group: Path.GetDirectoryName(f.Name) + "/" + f.Fixture.Expected.Group, Hash: Run(f.Fixture).Result?.Hash)).ToList();

        // Assert
        foreach (var group in hashes.GroupBy(h => h.Group))
        {
            var distinct = group.Select(g => g.Hash).Distinct().ToList();
            Assert.True(distinct.Count == 1, $"Fixtures in group {group.Key} stacked apart: {String.Join(", ", group.Select(g => $"{g.Name}={g.Hash}"))}");
        }

        foreach (var collision in hashes.GroupBy(h => h.Hash).Where(g => g.Select(h => h.Group).Distinct().Count() > 1))
            Assert.Fail($"Different problems stacked together: {String.Join(", ", collision.Select(c => c.Name))}");
    }

    public static TheoryData<int> PlatformVersions => new(StackingVersions.All.Where(v => v >= StackingVersions.Platform));

    /// <summary>
    /// Pins each fixture's hash for every platform-aware version, so no change alters signatures unnoticed. A parser or
    /// engine change that alters signatures belongs in a new stacking version, or a server update re-stacks every project
    /// on it. A built-in rule change ships within the version and may alter the signatures of the errors it's about:
    /// review the diff and set UPDATE_SNAPSHOTS=true. Also set it to add fixtures or a new version's file.
    /// </summary>
    [Theory]
    [MemberData(nameof(PlatformVersions))]
    public void GetSignature_AllFixtures_MatchTheReleasedSignatures(int version)
    {
        // Arrange
        string snapshotPath = Path.Combine(FixtureDirectory, "..", "Data", $"signatures-v{version}.txt");
        var fixtures = Fixtures.Select(row => (string)row.Data).ToList();

        // Act
        string actual = String.Join('\n', fixtures.Select(name => $"{name} {Run(LoadFixture(name), version).Result?.Hash ?? "none"}")) + '\n';

        // Assert
        if (String.Equals(Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS"), "true", StringComparison.OrdinalIgnoreCase))
            File.WriteAllText(snapshotPath, actual);

        var expected = File.ReadAllLines(snapshotPath).Where(line => line.Length > 0).Select(line => line.Split(' ')).ToDictionary(parts => parts[0], parts => parts[1]);
        foreach (string line in actual.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split(' ');
            if (!expected.TryGetValue(parts[0], out string? expectedHash))
                Assert.Fail($"{parts[0]} has no released signature for version {version}. Run with UPDATE_SNAPSHOTS=true to add it.");

            Assert.True(expectedHash == parts[1], $"{parts[0]} signature for version {version} changed from {expectedHash} to {parts[1]}. A parser or engine change must not change a released version's signatures. A built-in rule change may: if this one is intended, run the tests with UPDATE_SNAPSHOTS=true.");
        }
    }

    [Fact]
    public void GetSignature_SameFixtureTwice_IsDeterministic()
    {
        // Arrange
        var first = LoadFixture("dotnet/efcore-unique-violation-1.json");
        var second = LoadFixture("dotnet/efcore-unique-violation-1.json");

        // Act
        string? firstHash = Run(first).Result?.Hash;
        string? secondHash = Run(second).Result?.Hash;

        // Assert
        Assert.NotNull(firstHash);
        Assert.Equal(firstHash, secondHash);
    }

    private (StackingResult? Result, string Platform) Run(StackingFixture fixture, int version = StackingVersions.Latest)
    {
        var error = fixture.Error;
        if (fixture.Platform is not null)
            error.Platform ??= fixture.Platform;

        var platform = _engine.DetectPlatform(error, version);
        _engine.ParseRawStackTraces(error, platform, version);
        var result = _engine.GetSignature(error, new StackingOptions
        {
            Version = version,
            Platform = platform.Name,
            SubmissionMethod = fixture.SubmissionMethod,
            EventMessage = fixture.Message
        });

        return (result, platform.Name);
    }

    private static void AssertFrame(ExpectedFrame expected, StackFrame actual, int index)
    {
        string label = $"frame {index}";
        if (expected.DeclaringNamespace is not null)
            Assert.True(expected.DeclaringNamespace == actual.DeclaringNamespace, $"{label} namespace: expected {expected.DeclaringNamespace}, got {actual.DeclaringNamespace}");
        if (expected.DeclaringType is not null)
            Assert.True(expected.DeclaringType == actual.DeclaringType, $"{label} type: expected {expected.DeclaringType}, got {actual.DeclaringType}");
        if (expected.Name is not null)
            Assert.True(expected.Name == actual.Name, $"{label} name: expected {expected.Name}, got {actual.Name}");
        if (expected.FileName is not null)
            Assert.True(expected.FileName == actual.FileName, $"{label} file: expected {expected.FileName}, got {actual.FileName}");
        if (expected.LineNumber is not null)
            Assert.True(expected.LineNumber == actual.LineNumber, $"{label} line: expected {expected.LineNumber}, got {actual.LineNumber}");
        if (expected.Column is not null)
            Assert.True(expected.Column == actual.Column, $"{label} column: expected {expected.Column}, got {actual.Column}");

        if (expected.Parameters is not null)
        {
            Assert.NotNull(actual.Parameters);
            Assert.Equal(expected.Parameters.Select(p => (p.Type, p.Name)), actual.Parameters.Select(p => (p.Type, p.Name)));
        }
    }

    private static StackingFixture LoadFixture(string name)
    {
        string json = File.ReadAllText(Path.Combine(FixtureDirectory, name));
        return Serializer.Deserialize<StackingFixture>(json) ?? throw new InvalidOperationException($"Unable to read fixture {name}.");
    }

    public sealed class StackingFixture
    {
        public string Description { get; set; } = String.Empty;
        public string? Platform { get; set; }
        public string? SubmissionMethod { get; set; }
        public string? Message { get; set; }
        public Error Error { get; set; } = new();
        public ExpectedResult Expected { get; set; } = new();
    }

    public sealed class ExpectedResult
    {
        public string? Platform { get; set; }
        public string Group { get; set; } = String.Empty;
        public Dictionary<string, string>? Signature { get; set; }
        public List<ExpectedFrame>? Frames { get; set; }
        public List<string?>? InnerTypes { get; set; }
        public int? InnerErrorCount { get; set; }
    }

    public sealed class ExpectedFrame
    {
        public string? DeclaringNamespace { get; set; }
        public string? DeclaringType { get; set; }
        public string? Name { get; set; }
        public string? FileName { get; set; }
        public int? LineNumber { get; set; }
        public int? Column { get; set; }
        public List<Parameter>? Parameters { get; set; }
    }
}
