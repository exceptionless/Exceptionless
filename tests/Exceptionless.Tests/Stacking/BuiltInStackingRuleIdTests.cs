using System.Text.Json;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Serialization;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.DotNet;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

/// <summary>
/// Built-in rules change over time, and projects reference them by id to turn them off or override them. These tests
/// keep those references working when a rule changes.
/// </summary>
public sealed class BuiltInStackingRuleIdTests : TestWithLoggingBase
{
    private static readonly ITextSerializer Serializer = new SystemTextJsonSerializer(new JsonSerializerOptions().ConfigureExceptionlessDefaults());
    private static readonly string SnapshotPath = Path.Combine("..", "..", "..", "Stacking", "Data", "built-in-rule-ids.txt");
    private readonly StackingEngine _engine = new(Serializer);

    public BuiltInStackingRuleIdTests(ITestOutputHelper output) : base(output) { }

    /// <summary>
    /// Fails when a built-in rule's id disappears (its text changed, or it was removed) without an entry in
    /// <c>renamed.txt</c>: projects that turned it off or override it would silently get it back.
    /// </summary>
    [Fact]
    public void BuiltInRules_EveryReleasedId_IsCurrentOrRenamed()
    {
        // Arrange
        var current = BuiltInStackingRules.All.Select(s => s.Id).Concat(BuiltInStackingRules.All.SelectMany(s => s.Rules).Select(r => r.Id)).ToHashSet(StringComparer.Ordinal);
        var released = File.ReadAllLines(SnapshotPath).Where(line => line.Length > 0 && !line.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        var renamed = BuiltInStackingRules.Renamed;

        // Act
        var missing = released.Where(id => !current.Contains(id) && !renamed.ContainsKey(id)).Order(StringComparer.Ordinal).ToList();
        var added = current.Where(id => !released.Contains(id)).Order(StringComparer.Ordinal).ToList();

        // Assert
        var problems = new List<string>();
        foreach (string id in missing)
        {
            string set = id.Split(':')[0];
            var candidates = added.Where(a => a.StartsWith(set + ":", StringComparison.Ordinal)).ToList();
            string suggestion = candidates.Count == 1 ? $"{id} -> {candidates[0]}" : $"{id} -> <new id> (or -> {BuiltInStackingRules.Removed})";
            problems.Add($"Built-in rule {id} changed or was removed. Add this line to Stacking/Rules/BuiltIn/renamed.txt: {suggestion}");
        }

        foreach (var (id, target) in renamed)
        {
            if (current.Contains(id))
                problems.Add($"{id} is in renamed.txt but is still a current rule id.");
            if (target is not null && !current.Contains(target))
                problems.Add($"{id} is renamed to {target}, which isn't a current rule id.");
        }

        Assert.True(problems.Count == 0, String.Join(Environment.NewLine, problems));

        if (String.Equals(Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS"), "true", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllLines(SnapshotPath, ["# Every built-in stacking rule set and rule id that has shipped. Regenerate with UPDATE_SNAPSHOTS=true.", .. released.Concat(added).Order(StringComparer.Ordinal)]);
            return;
        }

        Assert.True(added.Count == 0, $"New built-in rule ids: {String.Join(", ", added)}. Run the tests with UPDATE_SNAPSHOTS=true to record them.");
    }

    [Fact]
    public void ParseRenamed_Chains_ResolveToTheCurrentId()
    {
        // Arrange
        const string Text = "# Comment\n\ndotnet/efcore:aaaa -> dotnet/efcore:bbbb\ndotnet/efcore:bbbb -> dotnet/efcore:cccc\ndotnet/polly:dddd -> removed\n";
        var errors = new List<string>();

        // Act
        var renamed = BuiltInStackingRules.ParseRenamed(Text, errors);

        // Assert
        Assert.Empty(errors);
        Assert.Equal("dotnet/efcore:cccc", renamed["dotnet/efcore:aaaa"]);
        Assert.Equal("dotnet/efcore:cccc", renamed["dotnet/efcore:bbbb"]);
        Assert.Null(renamed["dotnet/polly:dddd"]);
    }

    [Theory]
    [InlineData("dotnet/efcore:aaaa dotnet/efcore:bbbb", "write each change as")]
    [InlineData("dotnet/efcore:aaaa ->", "write each change as")]
    [InlineData("a -> b\na -> c", "already renamed")]
    [InlineData("a -> b\nb -> a", "in a loop")]
    public void ParseRenamed_InvalidLines_ReportTheProblem(string text, string expectedError)
    {
        // Arrange
        var errors = new List<string>();

        // Act
        BuiltInStackingRules.ParseRenamed(text, errors);

        // Assert
        Assert.Contains(errors, e => e.Contains(expectedError, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("# overrides dotnet/efcore:1a2b3c4d", "dotnet/efcore:1a2b3c4d")]
    [InlineData("#overrides   dotnet/efcore:1a2b3c4d  ", "dotnet/efcore:1a2b3c4d")]
    [InlineData("# Overrides dotnet/efcore", "dotnet/efcore")]
    [InlineData("# overrides the retry rules for our client", null)]
    [InlineData("# overrides", null)]
    [InlineData("# overridesdotnet/efcore", null)]
    [InlineData("# Keep EF Core frames out of the signature", null)]
    public void TryParseOverrides_CommentLine_ReadsOnlyTheDirective(string line, string? expectedId)
    {
        // Act
        bool parsed = StackingRuleParser.TryParseOverrides(line, out string? id);

        // Assert
        Assert.Equal(expectedId is not null, parsed);
        Assert.Equal(expectedId, id);
    }

    [Fact]
    public void ParseProjectRules_OverridesDirective_LinksOnlyTheNextRule()
    {
        // Arrange
        const string Text = "# Our EF Core rule\n# overrides dotnet/efcore:1a2b3c4d\nnamespace:Microsoft.EntityFrameworkCore -> library\nnamespace:Acme -> app\n\n# overrides dotnet/polly:5e6f\n\nnamespace:Polly -> library";

        // Act
        var rules = ProjectStackingRules.Parse(Text, out var errors);

        // Assert
        Assert.Empty(errors);
        Assert.Equal(3, rules.Rules.Count);
        Assert.Equal("dotnet/efcore:1a2b3c4d", rules.Rules[0].Overrides);
        Assert.Equal("Our EF Core rule", rules.Rules[0].Comment);
        Assert.Null(rules.Rules[1].Overrides);
        Assert.Null(rules.Rules[2].Overrides);
        Assert.Equal(["dotnet/efcore:1a2b3c4d"], rules.Overrides);
    }

    [Fact]
    public void GetSignature_OverriddenBuiltInRule_NoLongerApplies()
    {
        // Arrange
        string unwrapRule = GetEfCoreUnwrapRule().Id;
        var error = CreateEfCoreError();
        var rules = ProjectStackingRules.Parse($"# overrides {unwrapRule}\ntype:Acme.NotARealException -> unwrap", out _);

        // Act
        var result = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = rules });

        // Assert
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", result!.SignatureData.Single(d => d.Key == "ExceptionType").Value);
    }

    [Fact]
    public void GetSignature_IdSavedBeforeTheRuleChanged_StillTurnsItOffOrOverridesIt()
    {
        // Arrange
        string unwrapRule = GetEfCoreUnwrapRule().Id;
        const string OldId = "dotnet/efcore:0ldf0rm1";
        var engine = new StackingEngine(Serializer, StackingEngine.DiscoverPlatforms(), BuiltInStackingRules.All, new Dictionary<string, string?> { [OldId] = unwrapRule });
        var overrides = ProjectStackingRules.Parse($"# overrides {OldId}\ntype:Acme.NotARealException -> unwrap", out _);

        // Act
        var enabled = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName });
        var turnedOff = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [OldId] });
        var overridden = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = overrides });

        // Assert
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", enabled!.SignatureData.Single(d => d.Key == "ExceptionType").Value);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", turnedOff!.SignatureData.Single(d => d.Key == "ExceptionType").Value);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", overridden!.SignatureData.Single(d => d.Key == "ExceptionType").Value);
        Assert.True(engine.IsKnownBuiltInRuleId(OldId));
        Assert.False(engine.IsBuiltInRuleId(OldId));
        Assert.Equal(unwrapRule, engine.ResolveBuiltInRuleId(OldId));
    }

    [Fact]
    public void GetSignature_IdOfARemovedRule_IsIgnored()
    {
        // Arrange
        const string RemovedId = "dotnet/efcore:g0ne0000";
        var engine = new StackingEngine(Serializer, StackingEngine.DiscoverPlatforms(), BuiltInStackingRules.All, new Dictionary<string, string?> { [RemovedId] = null });

        // Act
        var result = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [RemovedId] });

        // Assert
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", result!.SignatureData.Single(d => d.Key == "ExceptionType").Value);
        Assert.True(engine.IsKnownBuiltInRuleId(RemovedId));
        Assert.Null(engine.ResolveBuiltInRuleId(RemovedId));
    }

    private static StackingRule GetEfCoreUnwrapRule()
        => BuiltInStackingRules.All.Single(r => r.Id == "dotnet/efcore").Rules.Single(r => r.Action == StackingRuleAction.Unwrap && r.Text.Contains("DbUpdateException", StringComparison.Ordinal));

    private Error CreateEfCoreError(StackingEngine? engine = null)
    {
        engine ??= _engine;
        var error = new Error
        {
            Type = "Microsoft.EntityFrameworkCore.DbUpdateException",
            Message = "An error occurred while saving the entity changes.",
            RawStackTrace = "   at Acme.Orders.OrderService.Save() in /src/OrderService.cs:line 20",
            Inner = new InnerError { Type = "Microsoft.Data.SqlClient.SqlException", Message = "Violation of UNIQUE KEY constraint" }
        };
        engine.ParseRawStackTraces(error, engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);
        return error;
    }
}
