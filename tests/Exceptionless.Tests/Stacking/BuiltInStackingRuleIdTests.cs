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
    /// Fails when a built-in rule's id disappears (it was renamed, moved or removed) without an entry in
    /// <c>renamed.txt</c>: projects that turned it off or override it would silently get it back. Changing a rule's
    /// text keeps its id.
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
            problems.Add($"Built-in rule {id} was renamed, moved or removed. Add '{id} -> <new id>' (or '{id} -> {BuiltInStackingRules.Removed}') to Stacking/Rules/BuiltIn/renamed.txt.");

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
    [InlineData("# overrides dotnet/efcore:library-save-changes@1a2b3c4d", "dotnet/efcore:library-save-changes@1a2b3c4d")]
    [InlineData("# overrides dotnet/efcore:1a2b3c4d", "dotnet/efcore:1a2b3c4d")]
    [InlineData("#overrides   dotnet/efcore:1a2b3c4d  ", "dotnet/efcore:1a2b3c4d")]
    [InlineData("# Overrides dotnet/efcore", "dotnet/efcore")]
    [InlineData("# overrides the retry rules for our client", null)]
    [InlineData("# overrides", null)]
    [InlineData("# overridesdotnet/efcore", null)]
    [InlineData("# Keep EF Core frames out of the signature", null)]
    public void TryParseOverrides_CommentLine_ReadsOnlyTheDirective(string line, string? expectedId)
    {
        // Arrange is provided by the theory data.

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
        const string Text = "# Our EF Core rule\n# overrides dotnet/efcore:unwrap@1a2b3c4d\nnamespace:Microsoft.EntityFrameworkCore -> library\nnamespace:Acme -> app\n\nnamespace:Polly -> library";

        // Act
        var rules = ProjectStackingRules.Parse(Text, out var errors);

        // Assert
        Assert.Empty(errors);
        Assert.Equal(3, rules.Rules.Count);
        Assert.Equal("dotnet/efcore:unwrap@1a2b3c4d", rules.Rules[0].Overrides);
        Assert.Equal("Our EF Core rule", rules.Rules[0].Comment);
        Assert.Null(rules.Rules[1].Overrides);
        Assert.Null(rules.Rules[2].Overrides);
        Assert.Equal(["dotnet/efcore:unwrap@1a2b3c4d"], rules.Overrides);
    }

    [Theory]
    [InlineData("# overrides dotnet/polly:retry\n\nnamespace:Polly -> library", "Line 1: put '# overrides dotnet/polly:retry' right above the rule")]
    [InlineData("namespace:Polly -> library\n# overrides dotnet/polly:retry", "Line 2: put '# overrides dotnet/polly:retry' right above the rule")]
    [InlineData("# overrides dotnet/polly:retry\n# overrides dotnet/polly:wait\nnamespace:Polly -> library", "Line 2: a rule can override only one built-in rule")]
    [InlineData("# overrides dotnet/polly:retry@1a2b3c4d\nnamespace:Polly -> library\n# overrides dotnet/polly:retry\nnamespace:Acme.Polly -> library", "Line 4: 'dotnet/polly:retry' is already overridden on line 2")]
    public void ParseProjectRules_MisplacedOverrides_ReportsTheLine(string text, string expectedError)
    {
        // Arrange is provided by the theory data.

        // Act
        ProjectStackingRules.Parse(text, out var errors);

        // Assert
        Assert.Contains(errors, e => e.StartsWith(expectedError, StringComparison.Ordinal));
    }

    [Fact]
    public void ParseBuiltIn_ChangedText_KeepsTheIdAndChangesTheRevision()
    {
        // Arrange
        var errors = new List<string>();

        // Act
        var before = BuiltInStackingRules.Parse("dotnet", "acme", "# Acme\n\n# Acme's retry wrapper.\n# id unwrap-retry\ntype:Acme.RetryException -> unwrap", errors);
        var after = BuiltInStackingRules.Parse("dotnet", "acme", "# Acme\n\n# Acme's retry wrappers.\n# id unwrap-retry\ntype:Acme.RetryException,Acme.RetriesException -> unwrap", errors);

        // Assert
        Assert.Empty(errors);
        var rule = Assert.Single(before.Rules);
        Assert.Equal("dotnet/acme:unwrap-retry", rule.Id);
        Assert.Equal("Acme's retry wrapper.", rule.Comment);
        Assert.Equal(StackingRuleParser.Hash(rule.Text), rule.Revision);
        Assert.Equal(rule.Id, after.Rules.Single().Id);
        Assert.NotEqual(rule.Revision, after.Rules.Single().Revision);
    }

    [Theory]
    [InlineData("type:Acme.RetryException -> unwrap", "Line 3: add an '# id name' line above the rule")]
    [InlineData("# id unwrap-retry\n\ntype:Acme.RetryException -> unwrap", "Line 3: put '# id unwrap-retry' right above its rule")]
    [InlineData("# id Unwrap_Retry\ntype:Acme.RetryException -> unwrap", "Line 3: 'Unwrap_Retry' isn't a valid rule id")]
    [InlineData("# id unwrap-retry\ntype:Acme.RetryException -> unwrap\n# id unwrap-retry\ntype:Acme.WaitException -> unwrap", "Line 6: the rule's id is already used on line 4")]
    [InlineData("# id unwrap-retry\ntype:Acme.RetryException -> unwrap\n# id unwrap-retry-2\ntype:Acme.RetryException -> unwrap", "Line 6: the rule repeats line 4")]
    public void ParseBuiltIn_MissingOrBadId_ReportsTheLine(string rules, string expectedError)
    {
        // Arrange
        var errors = new List<string>();

        // Act
        BuiltInStackingRules.Parse("dotnet", "acme", $"# Acme\n\n{rules}", errors);

        // Assert
        Assert.Contains(errors, e => e.StartsWith(expectedError, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("stacking-rules/dotnet/efcore.rules", "dotnet", "efcore")]
    [InlineData("stacking-rules/javascript/react-native.rules", "javascript", "react-native")]
    public void ParseResourcePath_RuleSetFile_ReadsPlatformAndName(string path, string platform, string name)
    {
        // Arrange is provided by the theory data.

        // Act
        var parsed = BuiltInStackingRules.ParseResourcePath(path);

        // Assert
        Assert.Equal((platform, name), parsed);
    }

    [Theory]
    [InlineData("stacking-rules/efcore.rules")]
    [InlineData("stacking-rules/dotnet/data/efcore.rules")]
    [InlineData("stacking-rules/DotNet/efcore.rules")]
    [InlineData("stacking-rules/dotnet/ef core.rules")]
    public void ParseResourcePath_MisplacedFile_Throws(string path)
    {
        // Arrange is provided by the theory data.

        // Act
        var ex = Record.Exception(() => BuiltInStackingRules.ParseResourcePath(path));

        // Assert
        Assert.IsType<InvalidOperationException>(ex);
        Assert.Contains(path, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInRules_EveryRule_HasANameAndRevision()
    {
        // Arrange
        var ruleSets = BuiltInStackingRules.All;

        // Act
        var rules = ruleSets.SelectMany(s => s.Rules.Select(r => (Set: s, Rule: r))).ToList();

        // Assert
        Assert.NotEmpty(rules);
        Assert.All(rules, r =>
        {
            Assert.StartsWith(r.Set.Id + ":", r.Rule.Id, StringComparison.Ordinal);
            Assert.True(StackingRuleParser.IsValidName(r.Rule.Id[(r.Set.Id.Length + 1)..]), r.Rule.Id);
            Assert.Equal(StackingRuleParser.Hash(r.Rule.Text), r.Rule.Revision);
        });
    }

    [Fact]
    public void GetSignature_ReferenceWithAnOldRevision_StillTurnsTheRuleOffOrOverridesIt()
    {
        // Arrange
        string reference = GetEfCoreUnwrapRule().Id + "@00000000";
        var overrides = ProjectStackingRules.Parse($"# overrides {reference}\ntype:Acme.NotARealException -> unwrap", out _);

        // Act
        var turnedOff = _engine.GetSignature(CreateEfCoreError(), new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [reference] });
        var overridden = _engine.GetSignature(CreateEfCoreError(), new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = overrides });

        // Assert
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", turnedOff!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", overridden!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.True(_engine.IsKnownBuiltInRuleId(reference));
        Assert.Equal(GetEfCoreUnwrapRule().Id, _engine.ResolveBuiltInRuleId(reference));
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
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", result!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
    }

    [Fact]
    public void GetSignature_IdSavedBeforeTheRuleChanged_StillTurnsItOffOrOverridesIt()
    {
        // Arrange
        string unwrapRule = GetEfCoreUnwrapRule().Id;
        const string OldId = "dotnet/efcore:old-unwrap-name";
        var engine = new StackingEngine(Serializer, StackingEngine.DiscoverPlatforms(), BuiltInStackingRules.All, new Dictionary<string, string?> { [OldId] = unwrapRule });
        var overrides = ProjectStackingRules.Parse($"# overrides {OldId}\ntype:Acme.NotARealException -> unwrap", out _);

        // Act
        var enabled = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName });
        var turnedOff = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [OldId] });
        var overridden = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = overrides });

        // Assert
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", enabled!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", turnedOff!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", overridden!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.True(engine.IsKnownBuiltInRuleId(OldId));
        Assert.NotEqual(OldId, engine.ResolveBuiltInRuleId(OldId));
        Assert.Equal(unwrapRule, engine.ResolveBuiltInRuleId(OldId));
    }

    [Fact]
    public void GetSignature_IdOfARemovedRule_IsIgnored()
    {
        // Arrange
        const string RemovedId = "dotnet/efcore:removed-rule";
        var engine = new StackingEngine(Serializer, StackingEngine.DiscoverPlatforms(), BuiltInStackingRules.All, new Dictionary<string, string?> { [RemovedId] = null });

        // Act
        var result = engine.GetSignature(CreateEfCoreError(engine), new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [RemovedId] });

        // Assert
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", result!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.True(engine.IsKnownBuiltInRuleId(RemovedId));
        Assert.Null(engine.ResolveBuiltInRuleId(RemovedId));
    }

    private static StackingRule GetEfCoreUnwrapRule()
        => BuiltInStackingRules.All.Single(r => String.Equals(r.Id, "dotnet/efcore", StringComparison.Ordinal)).Rules.Single(r => r.Action == StackingRuleAction.Unwrap && r.Text.Contains("DbUpdateException", StringComparison.Ordinal));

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
