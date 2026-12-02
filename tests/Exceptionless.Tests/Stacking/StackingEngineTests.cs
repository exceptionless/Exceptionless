using System.Text;
using System.Text.Json;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Plugins.Formatting;
using Exceptionless.Core.Serialization;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.DotNet;
using Exceptionless.Core.Stacking.Platforms.Generic;
using Exceptionless.Core.Stacking.Platforms.JavaScript;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class StackingEngineTests : TestWithLoggingBase
{
    private static readonly ITextSerializer Serializer = new SystemTextJsonSerializer(new JsonSerializerOptions().ConfigureExceptionlessDefaults());
    private readonly StackingEngine _engine = new(Serializer);

    public StackingEngineTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("Acme.Orders.OrderService.<PlaceOrderAsync>d__5.MoveNext", "Acme.Orders.OrderService.PlaceOrderAsync")]
    [InlineData("Acme.Orders.OrderService.<GetItems>d__3.System.Collections.IEnumerator.MoveNext", "Acme.Orders.OrderService.GetItems")]
    [InlineData("Acme.Billing.InvoiceCalculator.<>c__DisplayClass3_0.<GetTotals>b__0", "Acme.Billing.InvoiceCalculator.GetTotals.lambda")]
    [InlineData("Acme.Billing.InvoiceCalculator.<>c.<GetTotals>b__3_1", "Acme.Billing.InvoiceCalculator.GetTotals.lambda")]
    [InlineData("Acme.Jobs.Worker.<>c.<<RunAsync>b__4_0>d.MoveNext", "Acme.Jobs.Worker.RunAsync.lambda")]
    [InlineData("Acme.Import.Importer.<ProcessAsync>g__Validate|4_0", "Acme.Import.Importer.ProcessAsync.Validate")]
    [InlineData("Program.<<Main>$>g__Run|0_0", "Program.Main.Run")]
    [InlineData("Program.<Main>$", "Program.Main")]
    [InlineData("Acme.Core.Repository`1.Save", "Acme.Core.Repository.Save")]
    [InlineData("Acme.Reports.Module.render@42-3", "Acme.Reports.Module.render")]
    [InlineData("lambda_method123", "lambda_method")]
    [InlineData("Acme.Orders.OrderService.Save", "Acme.Orders.OrderService.Save")]
    public void NormalizeMethodName_CompilerGeneratedNames_FoldIntoTheDeclaringMethod(string qualifiedName, string expected)
    {
        // Act
        string normalized = DotNetPlatform.NormalizeMethodName(qualifiedName);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("https://shop.example.com/assets/index-BdSh3kQ9.js", "assets/index.js")]
    [InlineData("https://cdn.example.com/static/js/main.8c1d2e3f.chunk.js", "static/js/main.chunk.js")]
    [InlineData("https://shop.example.com/_next/static/chunks/pages/_app-0a1b2c3d4e5f6a7b.js", "_next/static/chunks/pages/_app.js")]
    [InlineData("https://shop.example.com/_next/static/chunks/537.8a2b3c4d5e6f7a8b.js", "_next/static/chunks/chunk.js")]
    [InlineData("http://localhost:5173/node_modules/.vite/deps/chunk-5QXAHNJV.js?v=7a1d2b3c", "node_modules/.vite/deps/chunk.js")]
    [InlineData("webpack://shop/./src/components/PriceTag.tsx", "src/components/PriceTag.tsx")]
    [InlineData("webpack-internal:///./src/pages/index.tsx", "src/pages/index.tsx")]
    [InlineData("/usr/src/app/src/routes/users.js", "src/routes/users.js")]
    [InlineData("C:\\Users\\dev\\shop\\src\\routes\\users.js", "src/routes/users.js")]
    [InlineData("/home/node/app/node_modules/express/lib/router/layer.js", "node_modules/express/lib/router/layer.js")]
    [InlineData("https://cdn.example.com/v2.14.1/widget.min.js", "widget.min.js")]
    [InlineData("file:///Users/dev/project/dist/app.js", "dist/app.js")]
    [InlineData("app:///main.jsbundle", "main.jsbundle")]
    [InlineData("native", "native")]
    public void NormalizePath_DeployedScripts_KeepOnlyTheStableParts(string fileName, string expected)
    {
        // Act
        string? normalized = JavaScriptPlatform.NormalizePath(fileName);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("BdSh3kQ9", true)]
    [InlineData("8c1d2e3f", true)]
    [InlineData("5QXAHNJV", true)]
    [InlineData("0a1b2c3d4e5f6a7b", true)]
    [InlineData("PriceTag", false)]
    [InlineData("CartPage", false)]
    [InlineData("ShoppingCartItem", false)]
    [InlineData("XMLHttpRequest", false)]
    [InlineData("polyfills", false)]
    [InlineData("es2015", false)]
    [InlineData("SETTINGS", false)]
    public void IsHashLike_FileNameTokens_TellHashesFromWords(string token, bool expected)
    {
        // Act
        bool isHash = JavaScriptPlatform.IsHashLike(token);

        // Assert
        Assert.Equal(expected, isHash);
    }

    [Theory]
    [InlineData("Order 12345 was not found.", "Order <n> was not found.")]
    [InlineData("User 3f2504e0-4f89-11d3-9a0c-0305e82c3301 is locked", "User <guid> is locked")]
    [InlineData("GET https://api.example.com/v1/orders/42?expand=items failed", "GET <url> failed")]
    [InlineData("Could not reach 10.0.4.12:6379", "Could not reach <ip>")]
    [InlineData("Message from bob@example.com bounced", "Message from <email> bounced")]
    [InlineData("Lock held since 2024-01-15T10:31:00Z", "Lock held since <date>")]
    [InlineData("Document 65a1f2c3d4e5f6a7b8c9d0e1 not found", "Document <hex> not found")]
    [InlineData("NG0100: Expression changed", "NG0100: Expression changed")]
    [InlineData("First line\nSecond line with 123", "First line")]
    [InlineData("   ", null)]
    public void Parameterize_Messages_ReplaceTheVariableParts(string message, string? expected)
    {
        // Act
        string? parameterized = MessageParameterizer.Parameterize(message, StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, parameterized);
    }

    [Theory]
    [InlineData("Acme.Orders.OrderService.PlaceOrderAsync", "PlaceOrderAsync")]
    [InlineData("Acme.Orders.OrderService.CancelOrder(Int32 orderId)", "CancelOrder")]
    [InlineData("src/cart/checkout.ts:submitOrder", "submitOrder")]
    [InlineData("src/cart/checkout.ts:Cart.submit", "Cart.submit")]
    [InlineData("assets/index.js", "index.js")]
    [InlineData("src/app.ts:1:1", "app.ts")]
    [InlineData("submitOrder()", "submitOrder")]
    [InlineData("webpack://app/src/cart/checkout.ts", "checkout.ts")]
    [InlineData("webpack://app/src/cart/checkout.ts:submitOrder", "submitOrder")]
    [InlineData("https://cdn.example.com/assets/app.js", "app.js")]
    [InlineData("https://cdn.example.com:8443/assets/app.js:12:5", "app.js")]
    public void GetMethodDisplayName_SignatureMethods_ShowTheShortName(string method, string expected)
    {
        // Act
        string name = ErrorFormattingPlugin.GetMethodDisplayName(method);

        // Assert
        Assert.Equal(expected, name);
    }

    [Fact]
    public void DiscoverRuleSets_AllRuleSets_AreScopedToAKnownPlatformAndMatchSomething()
    {
        // Arrange
        var platformNames = _engine.Platforms.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        // Act
        var ruleSets = _engine.RuleSets;

        // Assert
        Assert.Contains(ruleSets, r => r.Platform == DotNetPlatform.PlatformName);
        Assert.Contains(ruleSets, r => r.Platform == JavaScriptPlatform.PlatformName);
        Assert.Equal(ruleSets.Count, ruleSets.Select(r => (r.Platform, r.Name)).Distinct().Count());
        foreach (var ruleSet in ruleSets)
        {
            Assert.True(platformNames.Contains(ruleSet.Platform), $"Rule set {ruleSet.Name} names unknown platform {ruleSet.Platform}.");
            Assert.NotEmpty(ruleSet.Rules);
            foreach (var rule in ruleSet.Rules)
            {
                Assert.True(StackingVersions.IsValid(rule.Versions.Since), $"Rule set {ruleSet.Name} has a rule for unknown version {rule.Versions.Since}.");
                switch (rule)
                {
                    case FrameRule frameRule:
                        Assert.True(frameRule.Prefixes.Length + frameRule.Suffixes.Length + frameRule.Paths.Length + frameRule.FilePrefixes.Length + frameRule.FileNamePrefixes.Length > 0, $"Rule set {ruleSet.Name} has a frame rule that matches nothing.");
                        // A substring of a method name also matches app code ("SaveChangesCommand"); frameworks anchor theirs.
                        Assert.True(frameRule.Contains.Length == 0, $"Rule set {ruleSet.Name} matches frames by substring; use prefixes or suffixes.");
                        Assert.True(frameRule.Kind == FrameKind.Library, $"Rule set {ruleSet.Name} marks frames as app code; only projects decide what is app code.");
                        break;
                    case ErrorCodeRule codeRule:
                        Assert.True(codeRule.Properties.Length > 0 || codeRule.MessagePattern is not null, $"Rule set {ruleSet.Name} has a code rule with no source.");
                        // An unscoped code rule would add a code to every platform error with that property or message shape.
                        Assert.True(codeRule.Types.Length > 0 || codeRule.MessagePattern is not null || codeRule.ValuePattern is not null, $"Rule set {ruleSet.Name} has a code rule scoped by neither type nor pattern.");
                        break;
                    case WrapperErrorRule wrapperRule:
                        Assert.NotEmpty(wrapperRule.Types);
                        break;
                    case GenericErrorTypeRule genericRule:
                        Assert.NotEmpty(genericRule.Types);
                        break;
                }
            }
        }
    }

    [Fact]
    public void DiscoverPlatforms_AllPlatforms_HaveUniqueNamesAndAliases()
    {
        // Act
        var names = _engine.Platforms.SelectMany(p => p.Aliases.Prepend(p.Name)).ToList();

        // Assert
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Same(_engine.FallbackPlatform, _engine.GetPlatform(GenericPlatform.PlatformName));
    }

    [Fact]
    public void GetSignature_UserNamespaces_DecideWhichFramesAreAppCode()
    {
        // Arrange
        var error = new Error
        {
            Type = "System.InvalidOperationException",
            RawStackTrace = "   at Acme.Shared.Guard.NotNull(Object value) in /src/Acme.Shared/Guard.cs:line 10\n   at Acme.Orders.OrderService.Save(Order order) in /src/Acme.Orders/OrderService.cs:line 20"
        };
        _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);

        // Act
        var withoutSetting = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName });
        var withSetting = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, UserNamespaces = ["Acme.Orders"] });

        // Assert
        Assert.Equal("Acme.Shared.Guard.NotNull", withoutSetting?.SignatureData.Single(d => d.Key == "Method").Value);
        Assert.Equal("Acme.Orders.OrderService.Save", withSetting?.SignatureData.Single(d => d.Key == "Method").Value);
        Assert.True(error.StackTrace![1].IsSignatureTarget);
        Assert.Null(error.StackTrace[0].IsSignatureTarget);
    }

    [Fact]
    public void GetSignature_RulesForALaterVersion_DoNotChangeReleasedVersions()
    {
        // Arrange
        var engine = new StackingEngine(Serializer, StackingEngine.DiscoverPlatforms(), StackingEngine.DiscoverRuleSets().Append(new FutureRules()));
        var error = new Error { Type = "System.Exception", RawStackTrace = "   at Acme.Future.Thing.Run() in /src/Thing.cs:line 1\n   at Acme.App.Program.Main() in /src/Program.cs:line 2" };
        engine.ParseRawStackTraces(error, engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);

        // Act
        var current = engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, Version = StackingVersions.Platform });
        var future = engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, Version = StackingVersions.Platform + 1 });

        // Assert
        Assert.Equal("Acme.Future.Thing.Run", current?.SignatureData.Single(d => d.Key == "Method").Value);
        Assert.Equal("Acme.App.Program.Main", future?.SignatureData.Single(d => d.Key == "Method").Value);
    }

    [Fact]
    public void ParseRawStackTraces_ErrorWithFrames_KeepsTheClientFrames()
    {
        // Arrange
        var frame = new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Thing", Name = "Run" };
        var error = new Error { Type = "System.Exception", RawStackTrace = "   at Other.Place.Method()", StackTrace = [frame] };

        // Act
        bool modified = _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);

        // Assert
        Assert.False(modified);
        Assert.Same(frame, Assert.Single(error.StackTrace));
    }

    [Fact]
    public void ParseRawStackTraces_HugeOrHostileInput_IsBoundedAndFast()
    {
        // Arrange
        var lines = new StringBuilder();
        for (int index = 0; index < 5_000; index++)
            lines.Append("    at fn").Append(index).Append(" (https://app.example.com/assets/index.js:1:").Append(index).Append(")\n");
        var manyFrames = new Error { Type = "Error", RawStackTrace = lines.ToString() };
        var oneLongLine = new Error { Type = "Error", RawStackTrace = "    at " + new string('(', 200_000) + " (" + new string('a', 200_000) };
        var javaScript = _engine.GetPlatform(JavaScriptPlatform.PlatformName)!;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        _engine.ParseRawStackTraces(manyFrames, javaScript, StackingVersions.Latest);
        _engine.ParseRawStackTraces(oneLongLine, javaScript, StackingVersions.Latest);
        _engine.ParseRawStackTraces(new Error { Type = "Error", RawStackTrace = oneLongLine.RawStackTrace }, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);
        stopwatch.Stop();

        // Assert
        Assert.Equal(StackingPlatform.MaximumFrames, manyFrames.StackTrace!.Count);
        Assert.Empty(oneLongLine.StackTrace!);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Parsing took {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData("go", "panic(", "a)", " !")]
    [InlineData("go", "", "a(", " !")]
    [InlineData("javascript", "    at a", " (b", "")]
    [InlineData("javascript", "    at ", "a (", "\u0001")]
    [InlineData("dotnet", "   at A.B(x) in ", "a:", " zz")]
    [InlineData("dotnet", "   at A.B(x) ", "a ", "!")]
    [InlineData("python", "  File \"", "a\" ", "\", line 1")]
    [InlineData("php", "#0 ", "a(", "")]
    [InlineData("ruby", "", "a:1:in ", "")]
    [InlineData("java", "\tat ", "a$", "(A.java:1)")]
    [InlineData("java", "\tat a.b(", "/0x", ")")]
    public void ParseRawStackTraces_LinesBuiltToForceBacktracking_StayFast(string platformName, string prefix, string repeated, string suffix)
    {
        // Arrange: 64 KB of 4 KB lines, a shape that made backtracking frame patterns time out on every line.
        string line = prefix + String.Concat(Enumerable.Repeat(repeated, (StackingPlatform.MaximumLineLength - prefix.Length - suffix.Length) / repeated.Length)) + suffix;
        string raw = String.Join("\n", Enumerable.Repeat(line, StackingPlatform.MaximumRawLength / (line.Length + 1)));
        var error = new Error { Type = "Error", Platform = platformName, RawStackTrace = raw, InnerErrors = [new InnerError { Type = "Error", RawStackTrace = raw }, new InnerError { Type = "Error", RawStackTrace = raw }] };
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        var platform = _engine.DetectPlatform(error, StackingVersions.Latest);
        _engine.ParseRawStackTraces(error, platform, StackingVersions.Latest);
        _engine.GetSignature(error, new StackingOptions { Platform = platform.Name });
        stopwatch.Stop();

        // Assert
        Assert.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"{platformName} took {stopwatch.Elapsed} for {raw.Length * 3:N0} characters.");
    }

    [Fact]
    public void GetSignature_ErrorWithNothingToStackBy_ReturnsNull()
    {
        // Arrange
        var error = new Error();

        // Act
        var result = _engine.GetSignature(error, new StackingOptions());

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void DetectPlatform_UserAgentOrHint_WinsOverTheTraceFormat()
    {
        // Arrange
        var hinted = new Error { Platform = "node", RawStackTrace = "   at Acme.Thing.Run() in /src/Thing.cs:line 1" };
        var fromUserAgent = new Error { RawStackTrace = "   at Acme.Thing.Run() in /src/Thing.cs:line 1" };
        var fromTrace = new Error { RawStackTrace = "TypeError: x\n    at run (https://app.example.com/app.js:1:2)" };

        // Act
        var hintedPlatform = _engine.DetectPlatform(hinted, StackingVersions.Latest);
        var userAgentPlatform = _engine.DetectPlatform(fromUserAgent, StackingVersions.Latest, "exceptionless-js");
        var tracePlatform = _engine.DetectPlatform(fromTrace, StackingVersions.Latest);

        // Assert
        Assert.Equal(JavaScriptPlatform.PlatformName, hintedPlatform.Name);
        Assert.Equal(JavaScriptPlatform.PlatformName, userAgentPlatform.Name);
        Assert.Equal(JavaScriptPlatform.PlatformName, tracePlatform.Name);
    }

    [Fact]
    public void ParseProjectRules_InvalidLines_ReportsEachOneAndKeepsTheValidRules()
    {
        // Arrange
        string text = """
            # comment
            path:**/legacy/** -app
            function:Acme.* maybe
            color:red -app
            type:System.TimeoutException ->
            parameterize: (unclosed
            type:*TimeoutException message:"*upstream*" -> upstream-timeout
            """;

        // Act
        var rules = ProjectStackingRules.Parse(text, out var errors);

        // Assert
        Assert.Equal(4, errors.Count);
        Assert.StartsWith("Line 3:", errors[0]);
        Assert.StartsWith("Line 4:", errors[1]);
        Assert.StartsWith("Line 5:", errors[2]);
        Assert.StartsWith("Line 6:", errors[3]);
        Assert.Single(rules.FrameRules);
        Assert.Single(rules.GroupingRules);
    }

    [Fact]
    public void GetSignature_ProjectRules_ChangeFramesGroupingAndMessages()
    {
        // Arrange
        var dotnet = _engine.GetPlatform(DotNetPlatform.PlatformName)!;
        Error CreateError(string message) => new()
        {
            Type = "System.TimeoutException",
            Message = message,
            RawStackTrace = "   at Acme.Shared.Retry.Execute(Action action) in /src/Retry.cs:line 10\n   at Acme.Orders.OrderService.Save(Order order) in /src/OrderService.cs:line 20"
        };
        StackingOptions Options(string rules) => new() { Platform = DotNetPlatform.PlatformName, ProjectRules = ProjectStackingRules.Parse(rules, out _) };
        var withFrameRule = CreateError("x");
        var grouped = CreateError("Calling the upstream inventory service timed out");
        var extended = CreateError("Calling the upstream inventory service timed out");
        var first = new Error { Type = "Acme.QuotaException", Message = "Quota exceeded for tenant acme-west" };
        var second = new Error { Type = "Acme.QuotaException", Message = "Quota exceeded for tenant contoso" };
        foreach (var error in new[] { withFrameRule, grouped, extended })
            _engine.ParseRawStackTraces(error, dotnet, StackingVersions.Latest);

        // Act
        var frameResult = _engine.GetSignature(withFrameRule, Options("namespace:Acme.Shared -app"));
        var groupedResult = _engine.GetSignature(grouped, Options("type:*TimeoutException message:\"*upstream*\" -> upstream-timeout"));
        var extendedResult = _engine.GetSignature(extended, Options("type:*TimeoutException -> {{ default }} timeouts"));
        var firstResult = _engine.GetSignature(first, Options("parameterize: tenant [a-z0-9-]+"));
        var secondResult = _engine.GetSignature(second, Options("parameterize: tenant [a-z0-9-]+"));

        // Assert
        Assert.Equal("Acme.Orders.OrderService.Save", frameResult!.SignatureData.Single(d => d.Key == "Method").Value);
        Assert.Equal([new KeyValuePair<string, string>("Rule", "upstream-timeout")], groupedResult!.SignatureData);
        Assert.Equal("timeouts", extendedResult!.SignatureData.Single(d => d.Key == "Rule").Value);
        Assert.Equal("Acme.Shared.Retry.Execute", extendedResult.SignatureData.Single(d => d.Key == "Method").Value);
        Assert.Equal(firstResult!.Hash, secondResult!.Hash);
        Assert.Equal("Quota exceeded for <param>", firstResult.SignatureData.Single(d => d.Key == "Message").Value);
    }

    private sealed class FutureRules : StackingRuleSet
    {
        public override string Platform => DotNetPlatform.PlatformName;
        public override string Name => "future";

        public override IReadOnlyList<StackingRule> Rules { get; } =
        [
            new FrameRule { Kind = FrameKind.Library, Prefixes = ["Acme.Future."], Versions = new VersionRange(StackingVersions.Platform + 1) }
        ];
    }
}
