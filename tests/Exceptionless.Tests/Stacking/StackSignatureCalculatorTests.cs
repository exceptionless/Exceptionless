using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;
using Xunit;
using DataDictionary = Exceptionless.Core.Models.DataDictionary;

namespace Exceptionless.Tests.Stacking;

public sealed class StackSignatureCalculatorTests : TestWithServices
{
    private const string RuleSet = "acme";
    private readonly ITextSerializer _serializer;
    private readonly ILogger<StackSignatureCalculator> _calculatorLogger;

    public StackSignatureCalculatorTests(ITestOutputHelper output) : base(output)
    {
        _serializer = GetService<ITextSerializer>();
        _calculatorLogger = GetService<ILogger<StackSignatureCalculator>>();
    }

    [Fact]
    public void GetReplacedSignatureHashes_BuiltInRuleChanged_ReturnsTheHashWithThePreviousRule()
    {
        // Arrange
        var releasedCalculator = CreateCalculator(CreateRuleSet("type:Acme.OrderException -> split released"));
        var calculator = CreateCalculator(CreateRuleSet("type:Acme.OrderException -> split changed"), CreateRuleSet("type:Acme.OrderException -> split released"));
        var project = new Project { StackingVersion = StackingVersions.Platform };
        var settings = StackSignatureCalculator.GetSettings(null, project);
        string releasedHash = releasedCalculator.GetErrorSignatureHash(CreateEvent("Acme.OrderException"), StackingVersions.Platform, settings)!;
        string currentHash = calculator.GetErrorSignatureHash(CreateEvent("Acme.OrderException"), StackingVersions.Platform, settings)!;

        // Act
        var hashes = calculator.GetReplacedSignatureHashes(CreateEvent("Acme.OrderException"), null, project, currentHash);

        // Assert
        Assert.NotEqual(currentHash, releasedHash);
        Assert.Equal([releasedHash], hashes);
    }

    [Fact]
    public void GetReplacedSignatureHashes_BuiltInAndProjectRulesChanged_ReturnsEveryEarlierHash()
    {
        // Arrange
        var released = CreateRuleSet("type:Acme.OrderException -> split released");
        var releasedCalculator = CreateCalculator(released);
        var calculator = CreateCalculator(CreateRuleSet("type:Acme.OrderException -> split changed"), released);
        var project = new Project { StackingVersion = StackingVersions.Platform, StackingRules = "type:Acme.OrderException -> group previous" };
        var oldSettings = StackSignatureCalculator.GetSettings(null, project);
        var previous = project.GetStackingSettings(TimeProvider.GetUtcNow().UtcDateTime);
        project.StackingRules = null;
        project.KeepPreviousStackingSettings(previous);
        var settings = StackSignatureCalculator.GetSettings(null, project);
        string groupedHash = releasedCalculator.GetErrorSignatureHash(CreateEvent("Acme.OrderException"), StackingVersions.Platform, oldSettings)!;
        string releasedHash = releasedCalculator.GetErrorSignatureHash(CreateEvent("Acme.OrderException"), StackingVersions.Platform, settings)!;
        string currentHash = calculator.GetErrorSignatureHash(CreateEvent("Acme.OrderException"), StackingVersions.Platform, settings)!;

        // Act
        var hashes = calculator.GetReplacedSignatureHashes(CreateEvent("Acme.OrderException"), null, project, currentHash);

        // Assert
        Assert.Equal([releasedHash, groupedHash], hashes);
    }

    [Theory]
    [InlineData("Acme.OtherException", StackingVersions.Platform)]
    [InlineData("Acme.OrderException", StackingVersions.Legacy)]
    public void GetReplacedSignatureHashes_ChangeThatDoesNotAffectTheEvent_IsEmpty(string type, int version)
    {
        // Arrange
        var calculator = CreateCalculator(CreateRuleSet("type:Acme.OrderException -> split changed"), CreateRuleSet("type:Acme.OrderException -> split released"));
        var project = new Project { StackingVersion = version };
        string currentHash = calculator.GetErrorSignatureHash(CreateEvent(type), version, StackSignatureCalculator.GetSettings(null, project))!;

        // Act
        var hashes = calculator.GetReplacedSignatureHashes(CreateEvent(type), null, project, currentHash);

        // Assert
        Assert.Empty(hashes);
    }

    [Fact]
    public void GetReplacedSignatureHashes_ManuallyStackedEvent_IsEmpty()
    {
        // Arrange
        var calculator = CreateCalculator(CreateRuleSet("type:Acme.OrderException -> split changed"), CreateRuleSet("type:Acme.OrderException -> split released"));
        var project = new Project { StackingVersion = StackingVersions.Platform };
        var ev = CreateEvent("Acme.OrderException");
        ev.SetManualStackingInfo(new Dictionary<string, string> { ["Feature"] = "Checkout" });

        // Act
        var hashes = calculator.GetReplacedSignatureHashes(ev, null, project, "manual");

        // Assert
        Assert.Empty(hashes);
    }

    [Fact]
    public void ApplyPrevious_ChangedRuleSet_ReplacesOnlyThatOne()
    {
        // Arrange
        var changed = CreateRuleSet("type:Acme.OrderException -> split changed");
        var released = CreateRuleSet("type:Acme.OrderException -> split released");
        IReadOnlyList<StackingRuleSet> current = [.. BuiltInStackingRules.All, changed];

        // Act
        var previous = BuiltInStackingRules.ApplyPrevious(current, [released]);

        // Assert
        Assert.Equal(current.Count, previous.Count);
        Assert.Contains(released, previous);
        Assert.DoesNotContain(changed, previous);
        Assert.Equal(BuiltInStackingRules.All, previous.Where(s => !ReferenceEquals(s, released)));
    }

    private StackSignatureCalculator CreateCalculator(StackingRuleSet current, StackingRuleSet? previous = null)
    {
        var engine = new StackingEngine(_serializer, StackingEngine.DiscoverPlatforms(), [current], renamedRules: null, previous is null ? null : [previous]);
        return new StackSignatureCalculator(engine, _serializer, TimeProvider, _calculatorLogger);
    }

    private static StackingRuleSet CreateRuleSet(string rule)
    {
        var errors = new List<string>();
        var set = BuiltInStackingRules.Parse("dotnet", RuleSet, $"# Acme\n\n# id orders\n{rule}\n", errors);
        Assert.Empty(errors);
        return set;
    }

    private static PersistentEvent CreateEvent(string type) => new()
    {
        Type = Event.KnownTypes.Error,
        Data = new DataDictionary
        {
            [Event.KnownDataKeys.Error] = new Error
            {
                Type = type,
                Message = "The order failed",
                Platform = "dotnet",
                StackTrace = [new StackFrame { DeclaringNamespace = "Acme.Orders", DeclaringType = "OrderService", Name = "PlaceOrder" }]
            }
        }
    };
}
