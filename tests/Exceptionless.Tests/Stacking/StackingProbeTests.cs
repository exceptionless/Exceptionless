using System.Text;
using System.Text.Json;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Serialization;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

/// <summary>
/// A tool for trying errors against the engine without writing assertions: set STACKING_PROBE_DIR to a folder of
/// fixture files (the <see cref="StackingFixtureTests"/> format, with <c>expected</c> optional) and run this test. It
/// writes <c>_probe.txt</c> to that folder: each error's platform, signature, target frame, parsed frames and the rules
/// that matched, and which groups stacked apart or together.
/// </summary>
public sealed class StackingProbeTests : TestWithLoggingBase
{
    private static readonly ITextSerializer Serializer = new SystemTextJsonSerializer(new JsonSerializerOptions().ConfigureExceptionlessDefaults());

    public StackingProbeTests(ITestOutputHelper output) : base(output) { }

    [Fact]
    public void Probe_Directory_WritesTheReport()
    {
        // Arrange
        string? directory = Environment.GetEnvironmentVariable("STACKING_PROBE_DIR");
        if (String.IsNullOrEmpty(directory))
            Assert.Skip("Set STACKING_PROBE_DIR to a folder of fixture files to probe them.");

        var engine = new StackingEngine(Serializer);
        string? rulesText = Environment.GetEnvironmentVariable("STACKING_PROBE_RULES") is { Length: > 0 } rulesPath ? File.ReadAllText(rulesPath) : null;
        var projectRules = ProjectStackingRules.Parse(rulesText, out var ruleErrors);

        // Act
        var report = new StringBuilder();
        foreach (string error in ruleErrors)
            report.AppendLine($"RULE ERROR: {error}");

        var results = new List<(string Name, string? Group, string? Hash)>();
        int mismatches = 0;
        foreach (string file in Directory.GetFiles(directory, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string name = Path.GetRelativePath(directory, file).Replace('\\', '/');
            report.AppendLine($"== {name}");
            StackingFixtureTests.StackingFixture? fixture;
            try
            {
                fixture = Serializer.Deserialize<StackingFixtureTests.StackingFixture>(File.ReadAllText(file));
            }
            catch (Exception ex)
            {
                report.AppendLine($"   UNREADABLE: {ex.Message}");
                continue;
            }

            if (fixture is null)
                continue;

            if (!String.IsNullOrEmpty(fixture.Description))
                report.AppendLine($"   {fixture.Description}");

            try
            {
                var error = fixture.Error;
                if (fixture.Platform is not null)
                    error.Platform ??= fixture.Platform;

                var platform = engine.DetectPlatform(error, StackingVersions.Latest);
                engine.ParseRawStackTraces(error, platform, StackingVersions.Latest);
                var matched = new List<string>();
                var result = engine.GetSignature(error, new StackingOptions
                {
                    Platform = platform.Name,
                    SubmissionMethod = fixture.SubmissionMethod,
                    EventMessage = fixture.Message,
                    ProjectRules = projectRules,
                    MatchedRules = matched
                });

                report.AppendLine($"   platform: {platform.Name}   group: {fixture.Expected.Group}   hash: {result?.Hash ?? "none"}");
                if (result is null)
                {
                    report.AppendLine("   NO SIGNATURE");
                    results.Add((name, fixture.Expected.Group, null));
                    continue;
                }

                report.AppendLine($"   signature: {String.Join(" | ", result.SignatureData.Select(d => $"{d.Key}={d.Value}"))}");
                if (!ReferenceEquals(result.TypeError, result.TargetError))
                    report.AppendLine($"   type from: {result.TypeError.Type}");

                if (matched.Count > 0)
                    report.AppendLine($"   rules: {String.Join(", ", matched.Distinct())}");

                int errorIndex = 0;
                foreach (var inner in GetErrors(error))
                {
                    string marker = ReferenceEquals(inner, result.TargetError) ? "*" : " ";
                    report.AppendLine($"  {marker}error {errorIndex++}: {inner.Type}: {Truncate(inner.Message, 160)}");
                    var frames = inner.StackTrace ?? [];
                    for (int index = 0; index < frames.Count && index < 40; index++)
                    {
                        var frame = frames[index];
                        string target = ReferenceEquals(frame, result.TargetMethod) ? ">>" : "  ";
                        string location = frame.FileName is null ? "" : $"  ({frame.FileName}{(frame.LineNumber > 0 ? ":" + frame.LineNumber : "")})";
                        report.AppendLine($"     {target} {index,2} {FullName(frame)}{location}");
                    }

                    if (frames.Count > 40)
                        report.AppendLine($"        ... {frames.Count - 40} more frames");
                }

                if (fixture.Expected.Signature is not null)
                {
                    var actual = result.SignatureData.ToDictionary();
                    var expected = fixture.Expected.Signature;
                    bool same = expected.Count == actual.Count && expected.All(e => actual.TryGetValue(e.Key, out string? v) && String.Equals(v, e.Value, StringComparison.Ordinal));
                    if (!same)
                    {
                        mismatches++;
                        report.AppendLine($"   MISMATCH expected: {String.Join(" | ", expected.Select(d => $"{d.Key}={d.Value}"))}");
                    }
                }

                results.Add((name, fixture.Expected.Group, result.Hash));
            }
            catch (Exception ex)
            {
                report.AppendLine($"   EXCEPTION: {ex}");
            }

            report.AppendLine();
        }

        report.AppendLine("== Groups");
        foreach (var group in results.Where(r => !String.IsNullOrEmpty(r.Group)).GroupBy(r => r.Group))
        {
            var hashes = group.Select(g => g.Hash).Distinct().ToList();
            if (hashes.Count > 1)
                report.AppendLine($"   SPLIT {group.Key}: {String.Join(", ", group.Select(g => $"{g.Name}={g.Hash?[..8]}"))}");
        }

        foreach (var collision in results.Where(r => r.Hash is not null).GroupBy(r => r.Hash).Where(g => g.Select(r => r.Group ?? r.Name).Distinct().Count() > 1))
            report.AppendLine($"   MERGED (different groups): {String.Join(", ", collision.Select(c => $"{c.Name} [{c.Group}]"))}");

        report.AppendLine($"== {results.Count} errors, {mismatches} signature mismatches");
        string reportPath = Path.Combine(directory, "_probe.txt");
        File.WriteAllText(reportPath, report.ToString());

        // Assert: the report is for reading; mismatches in it don't fail the run.
        Assert.True(File.Exists(reportPath));
    }

    private static IEnumerable<InnerError> GetErrors(InnerError root)
    {
        var queue = new Queue<InnerError>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var error = queue.Dequeue();
            yield return error;
            if (error.Inner is not null)
                queue.Enqueue(error.Inner);

            if (error.InnerErrors is { } children)
            {
                foreach (var child in children)
                    queue.Enqueue(child);
            }
        }
    }

    private static string FullName(StackFrame frame)
    {
        var parts = new[] { frame.DeclaringNamespace, frame.DeclaringType, frame.Name }.Where(p => !String.IsNullOrEmpty(p));
        return String.Join(".", parts);
    }

    private static string? Truncate(string? value, int length)
        => value is null || value.Length <= length ? value?.ReplaceLineEndings(" ") : value[..length].ReplaceLineEndings(" ") + "…";
}
