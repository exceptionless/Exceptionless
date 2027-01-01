using System.Text.Json;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Serialization;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Foundatio.Xunit;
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

    public static TheoryData<int> PlatformVersions => new(Enumerable.Range(StackingVersions.Platform, StackingVersions.Latest - StackingVersions.Platform + 1));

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
        var current = actual.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')).ToDictionary(parts => parts[0], parts => parts[1]);
        var added = current.Keys.Where(name => !expected.ContainsKey(name)).ToList();
        var changed = current.Where(c => expected.TryGetValue(c.Key, out string? hash) && !String.Equals(hash, c.Value, StringComparison.Ordinal)).Select(c => c.Key).ToList();
        if (added.Count == 0 && changed.Count == 0)
            return;

        // Every difference at once, with what it means for stacks: fixtures that stacked together now stack apart
        // (a split), or fixtures that stacked apart now stack together (a merge).
        var report = new List<string>();
        if (changed.Count > 0)
        {
            report.Add($"{changed.Count} fixture signature(s) changed for version {version}. A parser or engine change must not change a released version's signatures. A built-in rule change may: if these are intended, run the tests with UPDATE_SNAPSHOTS=true.");
            report.AddRange(changed.Select(name => $"  {name}: {expected[name]} -> {current[name]}"));
        }

        var shared = expected.Keys.Where(current.ContainsKey).ToList();
        foreach (var split in shared.GroupBy(name => expected[name]).Where(g => g.Select(name => current[name]).Distinct().Count() > 1))
            report.Add($"  Split: {String.Join(", ", split)} stacked together and now stack apart.");
        foreach (var merge in shared.GroupBy(name => current[name]).Where(g => g.Select(name => expected[name]).Distinct().Count() > 1))
            report.Add($"  Merge: {String.Join(", ", merge)} stacked apart and now stack together.");

        if (added.Count > 0)
            report.Add($"{added.Count} fixture(s) have no released signature for version {version}: {String.Join(", ", added)}. Run with UPDATE_SNAPSHOTS=true to add them.");

        Assert.Fail(String.Join(Environment.NewLine, report));
    }

    /// <summary>
    /// Fails when a built-in rule no fixture matches is added, or a fixture stops matching a rule: every rule should have
    /// a fixture that shows what it's for, so a change to it shows up in the signatures above. The list of rules without
    /// one only shrinks; when a new fixture covers one, run with UPDATE_SNAPSHOTS=true to take it off the list.
    /// </summary>
    [Fact]
    public void GetSignature_AllFixtures_MatchEveryBuiltInRuleThatHadAFixture()
    {
        // Arrange
        string snapshotPath = Path.Combine(FixtureDirectory, "..", "Data", "built-in-rules-without-fixtures.txt");
        var matched = new HashSet<string>(StringComparer.Ordinal);

        // Act
        foreach (string name in Fixtures.Select(row => (string)row.Data))
            Run(LoadFixture(name), matchedRules: matched);

        var builtIn = _engine.RuleSets.SelectMany(s => s.Rules).Select(r => r.Id).ToList();
        var unmatched = builtIn.Where(id => !matched.Contains(id)).Order(StringComparer.Ordinal).ToList();

        // Assert
        if (String.Equals(Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS"), "true", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllLines(snapshotPath, ["# Built-in stacking rules no fixture matches yet. This list should only shrink; regenerate with UPDATE_SNAPSHOTS=true.", .. unmatched]);
            return;
        }

        var allowed = File.ReadAllLines(snapshotPath).Where(line => line.Length > 0 && !line.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        var uncovered = unmatched.Where(id => !allowed.Contains(id)).ToList();
        var nowCovered = allowed.Where(id => builtIn.Contains(id) && !unmatched.Contains(id)).Order(StringComparer.Ordinal).ToList();
        var problems = new List<string>();
        if (uncovered.Count > 0)
            problems.Add($"No fixture matches these built-in rules: {String.Join(", ", uncovered)}. Add a fixture under Stacking/Fixtures for each, with the error the rule is for.");
        if (nowCovered.Count > 0)
            problems.Add($"Fixtures now match {String.Join(", ", nowCovered)}. Run the tests with UPDATE_SNAPSHOTS=true to take them off {Path.GetFileName(snapshotPath)}.");

        Assert.True(problems.Count == 0, String.Join(Environment.NewLine, problems));
        _logger.LogInformation("Fixtures match {Matched} of {Total} built-in rules", builtIn.Count - unmatched.Count, builtIn.Count);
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

    private (StackingResult? Result, string Platform) Run(StackingFixture fixture, int version = StackingVersions.Latest, ICollection<string>? matchedRules = null)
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
            EventMessage = fixture.Message,
            MatchedRules = matchedRules
        });

        return (result, platform.Name);
    }

    private static void AssertFrame(ExpectedFrame expected, StackFrame actual, int index)
    {
        string label = $"frame {index}";
        if (expected.DeclaringNamespace is not null)
            Assert.True(String.Equals(expected.DeclaringNamespace, actual.DeclaringNamespace, StringComparison.Ordinal), $"{label} namespace: expected {expected.DeclaringNamespace}, got {actual.DeclaringNamespace}");
        if (expected.DeclaringType is not null)
            Assert.True(String.Equals(expected.DeclaringType, actual.DeclaringType, StringComparison.Ordinal), $"{label} type: expected {expected.DeclaringType}, got {actual.DeclaringType}");
        if (expected.Name is not null)
            Assert.True(String.Equals(expected.Name, actual.Name, StringComparison.Ordinal), $"{label} name: expected {expected.Name}, got {actual.Name}");
        if (expected.FileName is not null)
            Assert.True(String.Equals(expected.FileName, actual.FileName, StringComparison.Ordinal), $"{label} file: expected {expected.FileName}, got {actual.FileName}");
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
