using System.Text;
using System.Text.Json;
using Exceptionless.Core.Extensions;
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
    [InlineData("Acme.Core.Repository`1.<>c__5`1.<Find>b__5_0", "Acme.Core.Repository.Find.lambda")]
    [InlineData("Acme.Import.Importer.<<Save>g__Inner|5_0>d.MoveNext", "Acme.Import.Importer.Save.Inner")]
    [InlineData("Acme.Orders.OrderService.VB$StateMachine_2_SaveAsync.MoveNext", "Acme.Orders.OrderService.SaveAsync")]
    [InlineData("Acme.Orders.OrderService._Closure$__5-0._Lambda$__1", "Acme.Orders.OrderService.lambda")]
    [InlineData("Acme.Orders.OrderService.Save", "Acme.Orders.OrderService.Save")]
    public void NormalizeMethodName_CompilerGeneratedNames_FoldIntoTheDeclaringMethod(string qualifiedName, string expected)
    {
        // Arrange is provided by the theory data.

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
    [InlineData("https://shop.example.com/assets/barn-BUEK-hVN.js", "assets/barn.js")]
    [InlineData("https://shop.example.com/assets/basePickBy.DVYnz4q-.js", "assets/basePickBy.js")]
    [InlineData("https://shop.example.com/assets/chunk-FOHPRMQF.js", "assets/chunk.js")]
    [InlineData("https://shop.example.com/assets/user-settings.js", "assets/user-settings.js")]
    public void NormalizePath_DeployedScripts_KeepOnlyTheStableParts(string fileName, string expected)
    {
        // Arrange is provided by the theory data.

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
        // Arrange is provided by the theory data.

        // Act
        bool isHash = JavaScriptPlatform.IsHashLike(token);

        // Assert
        Assert.Equal(expected, isHash);
    }

    [Theory]
    [InlineData("Order 12345 was not found.", "Order <n> was not found.")]
    [InlineData("User 3f2504e0-4f89-11d3-9a0c-0305e82c3301 is locked", "User <guid> is locked")]
    [InlineData("GET https://api.example.com/v1/orders/42?expand=items failed", "GET <url> failed")]
    [InlineData("Could not reach 10.0.4.12:6379", "Could not reach <ip>:6379")]
    [InlineData("Could not reach 10.0.9.30:5432", "Could not reach <ip>:5432")]
    [InlineData("Could not reach [fe80::1]:5432", "Could not reach <ip>:5432")]
    [InlineData("connect ECONNREFUSED localhost:5432", "connect ECONNREFUSED localhost:5432")]
    [InlineData("http: panic serving 10.0.0.5:2041: EOF", "http: panic serving <ip>: EOF")]
    [InlineData("read tcp 10.0.0.5:2041->10.0.0.1:5432: i/o timeout", "read tcp <ip>-><ip>:5432: i/o timeout")]
    [InlineData("Lost localhost:51234 at 10.0.0.5:32768", "Lost localhost:<n> at <ip>")]
    [InlineData("Message from bob@example.com bounced", "Message from <email> bounced")]
    [InlineData("Lock held since 2024-01-15T10:31:00Z", "Lock held since <date>")]
    [InlineData("Document 65a1f2c3d4e5f6a7b8c9d0e1 not found", "Document <hex> not found")]
    [InlineData("NG0100: Expression changed", "NG0100: Expression changed")]
    [InlineData("First line\nSecond line with 123", "First line")]
    [InlineData("   ", null)]
    [InlineData("Request took 1532ms and returned 12.3MB after 2.5s", "Request took <n>ms and returned <n>MB after <n>s")]
    [InlineData("Job job_12345 failed", "Job job_<n> failed")]
    [InlineData("Expires Tue, 02 Jan 2024 03:04:05 GMT", "Expires <date>")]
    [InlineData("Run at 1/2/2024 3:04:05 PM failed", "Run at <date> failed")]
    [InlineData("connect ECONNREFUSED ::1:27017", "connect ECONNREFUSED <ip>:27017")]
    [InlineData("Connection refused: localhost/0:0:0:0:0:0:0:1:8080", "Connection refused: localhost/<ip>:8080")]
    [InlineData("Listen on fe80::1ff:fe23:4567:890a failed", "Listen on <ip> failed")]
    [InlineData("listen EADDRINUSE: address already in use :::19000", "listen EADDRINUSE: address already in use :::<n>")]
    [InlineData("SQLSTATE[23000]: Integrity constraint violation: 1062 Duplicate entry", "SQLSTATE[23000]: Integrity constraint violation: <n> Duplicate entry")]
    [InlineData("Undefined constant ActiveRecord::Base", "Undefined constant ActiveRecord::Base")]
    [InlineData("Could not find file '/tmp/tmpk3j2/upload.csv'", "Could not find file '<path>/upload.csv'")]
    [InlineData(@"Access to the path 'C:\Users\jane\AppData\Local\Temp\a.txt' is denied.", "Access to the path '<path>/a.txt' is denied.")]
    [InlineData("Unable to add window -- token android.os.BinderProxy@ba9eb53 is not valid", "Unable to add window -- token android.os.BinderProxy@<hex> is not valid")]
    [InlineData("setState() called after dispose(): _HomeState#5a477(lifecycle state: defunct)", "setState() called after dispose(): _HomeState#<hex>(lifecycle state: defunct)")]
    [InlineData("No such customer: 'cus_N3x8Kd02Lm9QaZ'", "No such customer: '<id>'")]
    [InlineData("Event 01ARZ3NDEKTSV4RRFFQ69G5FAV was rejected", "Event <id> was rejected")]
    [InlineData("Request failed with status code 404", "Request failed with status code 404")]
    [InlineData("Process exited with code 137", "Process exited with code 137")]
    [InlineData("Terminated by signal 11", "Terminated by signal 11")]
    [InlineData("SQL Error Number: 2627", "SQL Error Number: 2627")]
    [InlineData("Invalid verification code 123456", "Invalid verification code <n>")]
    [InlineData("Ids in (1, 2, 3, 4) were not found", "Ids in (<n>) were not found")]
    [InlineData("Requires version 1.2.3 or later", "Requires version <n> or later")]
    [InlineData("Expected 1st argument to be an atom", "Expected 1st argument to be an atom")]
    [InlineData("panicked at src/main.rs:12:5:\ncalled `Option::unwrap()` on a `None` value", "panicked at src/main.rs:<n>:<n>: called `Option::unwrap()` on a `None` value")]
    [InlineData("[\n  {\n    \"code\": \"invalid_type\",\n    \"path\": [\"email\"]\n  }\n]", "[ { \"code\": \"invalid_type\", \"path\": [\"email\"] } ]")]
    [InlineData("Record {0f8fad5b-d9cb-469f-a165-70867728950e} not found", "Record <guid> not found")]
    [InlineData("Exception from HRESULT: 0x800A03EC", "Exception from HRESULT: 0x800A03EC")]
    [InlineData("Bad pointer 0x7ffd5e8c", "Bad pointer <hex>")]
    [InlineData("Call failed with error code 0x80070005", "Call failed with error code 0x80070005")]
    [InlineData("Build failed at commit 3f9a2c1", "Build failed at commit <hex>")]
    [InlineData("Pod api-7d9f8c6b5-x2kqz was OOMKilled", "Pod api-<hex>-<id> was OOMKilled")]
    [InlineData(@"Access to the path 'C:\Users\app\AppData\Local\Temp\tmp4F2A.tmp' is denied.", "Access to the path '<path>/tmp<hex>.tmp' is denied.")]
    [InlineData("Requires version 2.1.0-beta.2 or later", "Requires version <n> or later")]
    [InlineData("Started at 10:31:00,123", "Started at <date>")]
    [InlineData("Lookup (abc,1234) failed", "Lookup (abc,<n>) failed")]
    [InlineData("Waited 3.51sec", "Waited <n>sec")]
    [InlineData("Residual was 1.2345E-05", "Residual was <n>")]
    [InlineData("Job job_12345_failed", "Job job_<n>_failed")]
    public void Parameterize_Messages_ReplaceTheVariableParts(string message, string? expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string? parameterized = MessageParameterizer.Parameterize(message, StackingVersions.Latest);

        // Assert
        Assert.Equal(expected, parameterized);
    }

    [Theory]
    [InlineData("GET /products/1234", "GET /products/<n>")]
    [InlineData("/users/3f2504e0-4f89-11d3-9a0c-0305e82c3301/avatar", "/users/<guid>/avatar")]
    [InlineData("/orders/65a1f2c3d4e5f6a7b8c9d0e1", "/orders/<hex>")]
    [InlineData("/reset/eyJhbGciOiJIUzI1NiJ9xYz12Abc", "/reset/<id>")]
    [InlineData("/assets/index-BdSh3kQ9.js", "/assets/index-<hash>.js")]
    [InlineData("/invoices/invoice-000123.pdf", "/invoices/invoice-<n>.pdf")]
    [InlineData("/blog/how-to-stack-errors-in-2024", "/blog/how-to-stack-errors-in-2024")]
    [InlineData("/wp-login.php", "/wp-login.php")]
    [InlineData("/.env", "/.env")]
    [InlineData("/u/bob@example.com", "/u/<email>")]
    public void ParameterizePath_NotFoundPaths_ReplaceIdsButKeepRoutes(string path, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string parameterized = MessageParameterizer.ParameterizePath(path);

        // Assert
        Assert.Equal(expected, parameterized);
    }

    [Theory]
    [InlineData("Information", "info")]
    [InlineData("WARNING", "warn")]
    [InlineData("Critical", "fatal")]
    [InlineData("Verbose", "trace")]
    [InlineData(" error ", "error")]
    [InlineData(null, null)]
    public void NormalizeLogLevel_Levels_UseOneSpelling(string? level, string? expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string? normalized = StackingEngine.NormalizeLogLevel(level);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("Acme.Orders.OrderService.PlaceOrderAsync", "PlaceOrderAsync")]
    [InlineData("Acme.Orders.OrderService.CancelOrder(Int32 orderId)", "CancelOrder")]
    [InlineData("src/cart/checkout.ts:submitOrder", "submitOrder")]
    [InlineData("src/cart/checkout.ts:Cart.submit", "Cart.submit")]
    [InlineData("assets/index.js", "index.js")]
    [InlineData("src/app.ts:1:1", "app.ts")]
    [InlineData("submitOrder()", "submitOrder")]
    [InlineData("Acme.Orders.OrderService.GetTotals.lambda", "GetTotals.lambda")]
    [InlineData("com.acme.orders.OrderService.lambda", "OrderService.lambda")]
    [InlineData("lambda", "lambda")]
    [InlineData("webpack://app/src/cart/checkout.ts", "checkout.ts")]
    [InlineData("webpack://app/src/cart/checkout.ts:submitOrder", "submitOrder")]
    [InlineData("https://cdn.example.com/assets/app.js", "app.js")]
    [InlineData("https://cdn.example.com:8443/assets/app.js:12:5", "app.js")]
    [InlineData("OrderService.fetch(id:)", "fetch")]
    [InlineData("-[OrderService submit:with:]", "submit:with:")]
    [InlineData("main.handler.func", "handler.func")]
    [InlineData("Program.Main.lambda(Microsoft.AspNetCore.Http.HttpContext, System.String)", "Main.lambda")]
    public void GetMethodDisplayName_SignatureMethods_ShowTheShortName(string method, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string name = ErrorFormattingPlugin.GetMethodDisplayName(method);

        // Assert
        Assert.Equal(expected, name);
    }

    [Fact]
    public void BuiltInRules_AllRuleSets_ParseAndAreScopedToAKnownPlatform()
    {
        // Arrange
        var platformNames = _engine.Platforms.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        // Act
        var ruleSets = BuiltInStackingRules.All;

        // Assert
        Assert.Contains(ruleSets, r => String.Equals(r.Id, "dotnet/base", StringComparison.Ordinal));
        Assert.Contains(ruleSets, r => String.Equals(r.Id, "javascript/react", StringComparison.Ordinal));
        Assert.Equal(ruleSets.Count, ruleSets.Select(r => r.Id).Distinct().Count());
        Assert.Equal(ruleSets.Sum(r => r.Rules.Count), ruleSets.SelectMany(r => r.Rules).Select(r => r.Id).Distinct().Count());
        foreach (var ruleSet in ruleSets)
        {
            Assert.True(platformNames.Contains(ruleSet.Platform), $"Rule set {ruleSet.Id} names unknown platform {ruleSet.Platform}.");
            Assert.NotEmpty(ruleSet.Rules);
            Assert.False(String.Equals(ruleSet.Title, ruleSet.Name, StringComparison.Ordinal), $"Rule set {ruleSet.Id} has no title comment.");
            Assert.False(String.IsNullOrWhiteSpace(ruleSet.Description), $"Rule set {ruleSet.Id} has no description comment.");
            if (String.Equals(ruleSet.Name, StackingRuleSet.BaseName, StringComparison.Ordinal))
                continue;

            foreach (var rule in ruleSet.Rules)
            {
                // Frameworks only mark their own code as library code; what is app code is the platform's and the project's call.
                Assert.True(rule.Action != StackingRuleAction.App, $"Rule set {ruleSet.Id} marks frames as app code: {rule.Text}");
                // A substring of a method name also matches app code ("SaveChangesCommand"); frameworks anchor theirs.
                Assert.True(rule.Function is null || rule.Function.Values.All(v => !(v.StartsWith('*') && v.EndsWith('*'))), $"Rule set {ruleSet.Id} matches function names by substring: {rule.Text}");
                // An unscoped code rule would add a code to every error with that property.
                Assert.True(rule.Action != StackingRuleAction.Code || rule.Type is not null || rule.Message.Count > 0 || rule.Value is not null, $"Rule set {ruleSet.Id} has a code rule scoped by neither type, message nor value: {rule.Text}");
            }
        }
    }

    [Theory]
    [InlineData("# Title\npath:**/x/** -> library", "blank line")]
    [InlineData("# Title\n# Description\n\npath:**/x/** -> library\npath:**/x/**  -> library", "repeats line 4")]
    [InlineData("# Title\n# Description\n\npath:**/x/** -> libary", "isn't an action")]
    public void BuiltInRules_InvalidFile_ReportsTheProblem(string text, string expectedError)
    {
        // Arrange
        var errors = new List<string>();

        // Act
        BuiltInStackingRules.Parse("dotnet", "test", text, errors);

        // Assert
        Assert.Contains(errors, e => e.Contains(expectedError, StringComparison.Ordinal));
    }

    [Fact]
    public void BuiltInRules_Revisions_StayTheSameUntilTheTextChanges()
    {
        // Arrange
        const string Text = "# Title\n# Description\n\n# Why\n# id library-x\npath:**/x/**   -> library";

        // Act
        var first = BuiltInStackingRules.Parse("dotnet", "test", Text, []);
        var reformatted = BuiltInStackingRules.Parse("dotnet", "test", Text.Replace("   ", " "), []);
        var changed = BuiltInStackingRules.Parse("dotnet", "test", Text.Replace("/x/", "/y/"), []);

        // Assert
        var rule = Assert.Single(first.Rules);
        Assert.Equal("dotnet/test:library-x", rule.Id);
        Assert.Equal("path:**/x/** -> library", rule.Text);
        Assert.Equal("Why", rule.Comment);
        Assert.Equal("Title", first.Title);
        Assert.Equal("Description", first.Description);
        Assert.Equal(rule.Revision, Assert.Single(reformatted.Rules).Revision);
        Assert.Equal(rule.Id, Assert.Single(changed.Rules).Id);
        Assert.NotEqual(rule.Revision, changed.Rules[0].Revision);
    }

    [Fact]
    public void DiscoverPlatforms_AllPlatforms_HaveUniqueNamesAndAliases()
    {
        // Arrange
        var platforms = _engine.Platforms;

        // Act
        var names = platforms.SelectMany(p => p.Aliases.Prepend(p.Name)).ToList();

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
        var withSetting = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, NamespaceRules = LegacyStackingSettings.GetNamespaceRules("Acme.Orders") });

        // Assert
        Assert.Equal("Acme.Shared.Guard.NotNull", withoutSetting?.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal("Acme.Orders.OrderService.Save", withSetting?.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.True(error.StackTrace![1].IsSignatureTarget);
        Assert.Null(error.StackTrace[0].IsSignatureTarget);
    }

    [Fact]
    public void GetSignature_DisabledBuiltInRules_NoLongerApply()
    {
        // Arrange
        var efCore = BuiltInStackingRules.All.Single(r => String.Equals(r.Id, "dotnet/efcore", StringComparison.Ordinal));
        string unwrapRule = efCore.Rules.Single(r => r.Action == StackingRuleAction.Unwrap && r.Text.Contains("DbUpdateException", StringComparison.Ordinal)).Id;
        Error CreateError() => new()
        {
            Type = "Microsoft.EntityFrameworkCore.DbUpdateException",
            Message = "An error occurred while saving the entity changes.",
            RawStackTrace = "   at Acme.Orders.OrderService.Save() in /src/OrderService.cs:line 20",
            Inner = new InnerError { Type = "Microsoft.Data.SqlClient.SqlException", Message = "Violation of UNIQUE KEY constraint" }
        };
        var dotnet = _engine.GetPlatform(DotNetPlatform.PlatformName)!;
        var errors = Enumerable.Range(0, 3).Select(_ => CreateError()).ToList();
        foreach (var error in errors)
            _engine.ParseRawStackTraces(error, dotnet, StackingVersions.Latest);
        var matched = new List<string>();

        // Act
        var enabled = _engine.GetSignature(errors[0], new StackingOptions { Platform = DotNetPlatform.PlatformName, MatchedRules = matched });
        var setDisabled = _engine.GetSignature(errors[1], new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [efCore.Id] });
        var ruleDisabled = _engine.GetSignature(errors[2], new StackingOptions { Platform = DotNetPlatform.PlatformName, DisabledRules = [unwrapRule] });

        // Assert
        Assert.Equal("Microsoft.Data.SqlClient.SqlException", enabled!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Contains(unwrapRule, matched);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", setDisabled!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("Microsoft.EntityFrameworkCore.DbUpdateException", ruleDisabled!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal(efCore.Id, _engine.ResolveBuiltInRuleId(efCore.Id));
        Assert.Equal(unwrapRule, _engine.ResolveBuiltInRuleId(unwrapRule));
        Assert.False(_engine.IsKnownBuiltInRuleId("dotnet/efcore:00000000"));
    }

    [Fact]
    public void GetSignature_UseWrapperRuleWithoutAppCode_StacksByTheWrappingError()
    {
        // Arrange
        Error CreateError() => new()
        {
            Type = "Acme.Inventory.InventoryUnavailableException",
            Message = "Inventory service refused the connection",
            RawStackTrace = "   at System.Net.Http.HttpClient.SendAsync(HttpRequestMessage request)",
            Inner = new InnerError
            {
                Type = "System.Net.Sockets.SocketException",
                Message = "Connection refused",
                RawStackTrace = "   at System.Net.Sockets.Socket.Connect(EndPoint remoteEP)"
            }
        };
        var dotnet = _engine.GetPlatform(DotNetPlatform.PlatformName)!;
        var withoutRule = CreateError();
        var withRule = CreateError();
        _engine.ParseRawStackTraces(withoutRule, dotnet, StackingVersions.Latest);
        _engine.ParseRawStackTraces(withRule, dotnet, StackingVersions.Latest);
        var rules = ProjectStackingRules.Parse("type:System.Net.Sockets.SocketException -> use-wrapper", out _);
        var matched = new List<string>();

        // Act
        var before = _engine.GetSignature(withoutRule, new StackingOptions { Platform = DotNetPlatform.PlatformName });
        var after = _engine.GetSignature(withRule, new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = rules, MatchedRules = matched });

        // Assert
        Assert.Equal("System.Net.Sockets.SocketException", before!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("System.Net.Sockets.Socket.Connect", before.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal("Acme.Inventory.InventoryUnavailableException", after!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("System.Net.Http.HttpClient.SendAsync", after.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal("Inventory service refused the connection", after.SignatureData.Single(d => String.Equals(d.Key, "Message", StringComparison.Ordinal)).Value);
        Assert.Contains("custom:1", matched);
    }

    [Fact]
    public void GetSignature_UseWrapperRuleWithAppCode_TakesTheWrappersTypeAndKeepsTheAppFrame()
    {
        // Arrange
        var error = new Error
        {
            Type = "Acme.Inventory.InventoryUnavailableException",
            Message = "Inventory service refused the connection",
            Inner = new InnerError
            {
                Type = "System.Net.Sockets.SocketException",
                Message = "Connection refused",
                RawStackTrace = "   at System.Net.Sockets.Socket.Connect(EndPoint remoteEP)\n   at Acme.Inventory.StockClient.Reserve(String sku) in /src/StockClient.cs:line 40"
            }
        };
        _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);
        var rules = ProjectStackingRules.Parse("type:System.Net.Sockets.SocketException -> use-wrapper", out _);

        // Act
        var result = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = rules });

        // Assert
        Assert.Equal("Acme.Inventory.InventoryUnavailableException", result!.SignatureData.Single(d => String.Equals(d.Key, "ExceptionType", StringComparison.Ordinal)).Value);
        Assert.Equal("Acme.Inventory.StockClient.Reserve", result.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
    }

    [Fact]
    public void GetSignature_CustomRule_ComesBeforeTheBuiltInRules()
    {
        // Arrange
        var error = new Error
        {
            Type = "System.InvalidOperationException",
            RawStackTrace = "   at Newtonsoft.Json.JsonConvert.DeserializeObject(String value)\n   at Acme.Orders.OrderService.Save() in /src/OrderService.cs:line 20"
        };
        _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);
        var matched = new List<string>();

        // Act
        var result = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = ProjectStackingRules.Parse("# ours\nnamespace:Newtonsoft.Json -> app", out _), MatchedRules = matched });

        // Assert
        Assert.Equal("Newtonsoft.Json.JsonConvert.DeserializeObject", result!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal(["custom:2"], matched);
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
    public void ParseRawStackTraces_AggregateInsideACauseChain_KeepsEachChildUnderTheAggregate()
    {
        // Arrange
        var error = new Error
        {
            Type = "Acme.Sync.SyncFailedException",
            Message = "Sync failed",
            RawStackTrace = """
                Acme.Sync.SyncFailedException: Sync failed
                 ---> System.AggregateException: One or more errors occurred. (The operation has timed out.) (Connection refused)
                 ---> System.TimeoutException: The operation has timed out.
                 ---> System.Net.Sockets.SocketException (110): Connection timed out
                   at Acme.Sync.Http.Send() in /src/Acme.Sync/Http.cs:line 8
                   --- End of inner exception stack trace ---
                   at Acme.Sync.InventorySync.PullAsync() in /src/Acme.Sync/InventorySync.cs:line 20
                   --- End of inner exception stack trace ---
                   at Acme.Sync.SyncRunner.RunAll() in /src/Acme.Sync/SyncRunner.cs:line 31
                 ---> (Inner Exception #1) System.Net.Http.HttpRequestException: Connection refused
                   at Acme.Sync.PriceSync.PullAsync() in /src/Acme.Sync/PriceSync.cs:line 44<---

                   --- End of inner exception stack trace ---
                   at Acme.Sync.SyncRunner.Run() in /src/Acme.Sync/SyncRunner.cs:line 12
                """
        };

        // Act
        _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);

        // Assert
        Assert.Equal("Run", Assert.Single(error.StackTrace!).Name);
        var aggregate = Assert.IsType<InnerError>(error.Inner);
        Assert.Equal("System.AggregateException", aggregate.Type);
        Assert.Equal("RunAll", Assert.Single(aggregate.StackTrace!).Name);
        Assert.Null(aggregate.Inner);
        Assert.NotNull(aggregate.InnerErrors);
        Assert.Equal(["System.TimeoutException", "System.Net.Http.HttpRequestException"], aggregate.InnerErrors.Select(e => e.Type));
        var timeout = aggregate.InnerErrors[0];
        Assert.Equal("PullAsync", Assert.Single(timeout.StackTrace!).Name);
        Assert.Equal("System.Net.Sockets.SocketException", timeout.Inner?.Type);
        Assert.Equal("Send", Assert.Single(timeout.Inner!.StackTrace!).Name);
        Assert.Equal("PullAsync", Assert.Single(aggregate.InnerErrors[1].StackTrace!).Name);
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

    [Theory]
    [InlineData("dotnet", "   at Acme.Orders.OrderService.Save() in /src/OrderService.cs:line 42")]
    [InlineData("javascript", "    at submitOrder (https://app.example.com/assets/app.js:1:2)")]
    [InlineData("java", "\tat com.acme.orders.OrderService.save(OrderService.java:42)")]
    public void DetectPlatform_MessageWithManyLines_StillFindsTheFrames(string platformName, string frame)
    {
        // Arrange
        string message = String.Join('\n', Enumerable.Range(0, 25).Select(line => $"- field {line} is required"));
        var error = new Error { RawStackTrace = $"Error: The order is not valid\n{message}\n{frame}" };

        // Act
        var platform = _engine.DetectPlatform(error, StackingVersions.Latest);

        // Assert
        Assert.Equal(platformName, platform.Name);
    }

    [Fact]
    public void DetectPlatform_JavaTraceWithoutLineNumbers_IsJava()
    {
        // Arrange
        var error = new Error { RawStackTrace = "java.lang.IllegalStateException: Closed\n\tat com.acme.orders.OrderService.save(OrderService.java)\n\tat com.acme.orders.OrderController.post(OrderController.java)" };

        // Act
        var platform = _engine.DetectPlatform(error, StackingVersions.Latest);

        // Assert
        Assert.Equal("java", platform.Name);
    }

    [Fact]
    public void ParseProjectRules_InvalidLines_ReportsEachOneAndKeepsTheValidRules()
    {
        // Arrange
        string text = """
            # comment
            path:**/legacy/** -> library
            function:Acme.* -> maybe
            color:red -> library
            type:System.TimeoutException ->
            -> parameterize "(unclosed"
            type:*TimeoutException message:"*upstream*" -> group upstream-timeout
            """;

        // Act
        var rules = ProjectStackingRules.Parse(text, out var errors);

        // Assert
        Assert.Equal(4, errors.Count);
        Assert.StartsWith("Line 3:", errors[0]);
        Assert.StartsWith("Line 4:", errors[1]);
        Assert.StartsWith("Line 5:", errors[2]);
        Assert.StartsWith("Line 6:", errors[3]);
        Assert.Equal(["custom:2", "custom:7"], rules.Rules.Select(r => r.Id));
        Assert.Equal([StackingRuleAction.Library, StackingRuleAction.Group], rules.Rules.Select(r => r.Action));
    }

    [Theory]
    [InlineData("namespace:Acme +app", "-> app")]
    [InlineData("path:**/vendor/** -app", "-> library")]
    [InlineData("parameterize: tenant *", "-> parameterize")]
    [InlineData("type:Acme.Error -> library", "can't use type:")]
    [InlineData("function:Acme.* -> group acme", "can't use function:")]
    [InlineData("message:\"Error {code}*\" -> group errors", "{code} only works")]
    [InlineData("type:Acme.Error value:E* -> code Code", "value: filters a code")]
    [InlineData("type:Acme.Error -> code Code", "reads a code")]
    [InlineData("message:Failed* -> message \"Failed {code}\"", "message: needs {code}")]
    [InlineData("type:Acme.Error -> group", "add a stack key")]
    [InlineData("type:Acme.Error -> group two words", "one word")]
    [InlineData("type:A type:B -> unwrap", "more than once")]
    [InlineData("-> unwrap", "add the error types")]
    [InlineData("-> use-wrapper", "add the error types")]
    [InlineData("type:Acme.Error path:**/vendor/** -> use-wrapper", "can't use path:")]
    [InlineData("-> library", "add a frame matcher")]
    [InlineData("type:Acme.Error -> unwrap now", "takes nothing after it")]
    [InlineData("type:Acme.Error, -> unwrap", "'type:' has an empty value")]
    [InlineData("message: -> group unknown", "'message:' has an empty value")]
    [InlineData("data:a,b -> component", "one data key")]
    [InlineData("-> parameterize \"* *\"", "*")]
    public void ParseProjectRules_InvalidRule_ExplainsTheFix(string line, string expectedError)
    {
        // Arrange is provided by the theory data.

        // Act
        var rules = ProjectStackingRules.Parse(line, out var errors);

        // Assert
        Assert.True(rules.IsEmpty);
        Assert.Contains(expectedError, Assert.Single(errors));
    }

    [Theory]
    [InlineData("path:\"**/My Documents/**\",**/legacy/** -> library", "/home/me/My Documents/app.js", true)]
    [InlineData("path:\"**/My Documents/**\",**/legacy/** -> library", "/srv/legacy/app.js", true)]
    [InlineData("path:\"**/My Documents/**\",**/legacy/** -> library", "/srv/app/app.js", false)]
    [InlineData("path:src/*.js -> library", "src/cart/checkout.js", false)]
    [InlineData("path:src/**/*.js -> library", "src/cart/checkout.js", true)]
    [InlineData("path:**/legacy/** -> library", "C:\\app\\legacy\\old.js", true)]
    [InlineData("file:vendor-*.js -> library", "https://app.example.com/assets/vendor-3f9a.js?v=2", true)]
    [InlineData("file:vendor-*.js -> library", "https://app.example.com/vendor-assets/app.js", false)]
    [InlineData("path:\"\" -> library", null, true)]
    [InlineData("path:** -> library", null, false)]
    public void ProjectRule_Paths_MatchTheFile(string line, string? fileName, bool expected)
    {
        // Arrange
        var rule = Assert.Single(ProjectStackingRules.Parse(line, out _).Rules);
        var frame = new FrameMatch(null, null, null, '.', fileName);

        // Act
        bool matched = rule.MatchesFrame(frame);

        // Assert
        Assert.Equal(expected, matched);
    }

    [Theory]
    [InlineData("Acme.Orders", "Acme.Orders", '.', true)]
    [InlineData("Acme.Orders", "Acme.Orders.Api", '.', true)]
    [InlineData("Acme.Orders", "Acme.OrdersLegacy", '.', false)]
    [InlineData("Acme", "Acme.Orders.Api", '.', true)]
    [InlineData("*", "Acme.Orders", '.', true)]
    [InlineData("*", null, '.', false)]
    [InlineData("Acme.*.Api", "Acme.Orders.Api.Controllers", '.', true)]
    [InlineData("*.Api", "Acme.Orders.Api.Controllers", '.', true)]
    [InlineData("*.Api", "Acme.Orders.ApiClient", '.', false)]
    [InlineData("go", "go/ast", '/', true)]
    [InlineData("go", "go.uber.org/zap", '/', false)]
    [InlineData("fmt", "fmt", '/', true)]
    [InlineData("Illuminate", "Illuminate\\Database", '\\', true)]
    public void NamespaceMatcher_Namespaces_MatchAtASeparator(string pattern, string? @namespace, char separator, bool expected)
    {
        // Arrange
        var matcher = new NamespaceMatcher([pattern]);

        // Act
        bool matched = matcher.IsMatch(@namespace, separator);

        // Assert
        Assert.Equal(expected, matched);
    }

    [Fact]
    public void NamespaceMatcher_LongNamespaceWithManyParts_StaysFast()
    {
        // Arrange
        var matcher = new NamespaceMatcher(["*.a*b.c", "zzz"]);
        string @namespace = String.Join('.', Enumerable.Repeat("a", 2_000));
        matcher.IsMatch("warm.up", '.');
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        for (int index = 0; index < 100; index++)
            matcher.IsMatch(@namespace, '.');
        stopwatch.Stop();

        // Assert: reading the namespace again at each of its 2,000 parts takes many seconds.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Matching took {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData("*Minified React error #{code}*", null, "Uncaught Error: Minified React error #418; visit https://react.dev/errors/418", "418")]
    [InlineData("*StatusCode=\"{code}\"*", null, "Status(StatusCode=\"Unavailable\", Detail=\"failed to connect\")", "Unavailable")]
    [InlineData("[{code}]*errors.angularjs.org*", null, "[$injector:modulerr] Failed to instantiate module app\nhttp://errors.angularjs.org/1.8.2/$injector/modulerr", "$injector:modulerr")]
    [InlineData("[{code}]*errors.angularjs.org*", null, "[vite:css] Failed to compile", null)]
    [InlineData("*{code}:*", "NG0*", "NullInjectorError: NG0201: No provider for HttpClient!", "NG0201")]
    [InlineData("*{code}:*", "NG0*", "NullInjectorError: No provider for HttpClient!", null)]
    [InlineData("{code}*", "NEXT_*", "NEXT_REDIRECT;replace;/login;307;", "NEXT_REDIRECT")]
    [InlineData("{code} *", "4??", "404 Not Found: no such order", "404")]
    [InlineData("{code} *", "4??", "500 Internal Server Error", null)]
    [InlineData("*error #{code}*", null, "XMinified React ERROR #42", "42")]
    public void MessageGlob_Codes_AreCapturedAsWholeWords(string pattern, string? filter, string message, string? expected)
    {
        // Arrange
        var glob = new MessageGlob(pattern);
        var codeFilter = filter is null ? null : new GlobSet([filter]);

        // Act
        string? code = glob.Match(message, codeFilter);

        // Assert
        Assert.Equal(expected, code);
    }

    [Fact]
    public void MessageGlob_HostilePatternAndMessage_StaysFast()
    {
        // Arrange
        var glob = new MessageGlob(String.Concat(Enumerable.Repeat("*a", 100)) + "{code}" + String.Concat(Enumerable.Repeat("*a", 100)) + "b");
        string message = String.Join(' ', Enumerable.Repeat("aaaa", 1000));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        string? code = glob.Match(message, null);
        stopwatch.Stop();

        // Assert
        Assert.Null(code);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Matching took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void MessageGlob_LongWordThatCanStartAnywhere_StaysFast()
    {
        // Arrange
        var globs = Enumerable.Range(0, 200).Select(_ => new MessageGlob("*a{code}%")).ToList();
        string message = new('a', Glob.MaximumValueLength);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        bool matched = globs.Any(g => g.Match(message, null) is not null);
        stopwatch.Stop();

        // Assert
        Assert.False(matched);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Matching took {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData("Acme.Orders.*", false, "Acme.Orders.OrderService.Save", true)]
    [InlineData("Acme.Orders.*", false, "Acme.Billing.Invoice", false)]
    [InlineData("*Timeout?xception", false, "System.TimeoutException", true)]
    [InlineData("*upstream*", true, "Calling the UPSTREAM service", true)]
    [InlineData("*upstream*", false, "Calling the UPSTREAM service", false)]
    [InlineData("*upstream*", true, "first line\nupstream on the second", true)]
    [InlineData("src/*.ts", false, "src/cart/checkout.ts", false)]
    [InlineData("src/**/*.ts", false, "src/cart/checkout.ts", true)]
    [InlineData("**/legacy/**", false, "/app/src/legacy/old.js", true)]
    [InlineData("a*b*c", false, "aXbYc", true)]
    [InlineData("a*b*c", false, "aXbY", false)]
    public void Glob_Values_MatchTheWholeValue(string pattern, bool ignoreCase, string value, bool expected)
    {
        // Arrange
        var glob = new Glob(pattern, pathSeparators: pattern.Contains('/'), ignoreCase);

        // Act
        bool matched = glob.IsMatch(value);

        // Assert
        Assert.Equal(expected, matched);
    }

    [Fact]
    public void Glob_HostilePatternAndValue_StaysFast()
    {
        // Arrange: a pattern that makes backtracking matchers retry every split of the value.
        var glob = new Glob(String.Concat(Enumerable.Repeat("*a", 100)) + "b", pathSeparators: false, ignoreCase: false);
        string value = new('a', StackingPlatform.MaximumLineLength);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        bool matched = glob.IsMatch(value);
        stopwatch.Stop();

        // Assert
        Assert.False(matched);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Matching took {stopwatch.Elapsed}.");
    }

    [Theory]
    [InlineData("message:\"*upstream -> group timeouts", "closing quote")]
    [InlineData("type:\"A -> B\" -> group wrapped", null)]
    [InlineData("type:\"Say \\\"hi\\\"\" -> group greetings", null)]
    public void ParseProjectRules_Quotes_AreParsedAsOneValue(string line, string? expectedError)
    {
        // Arrange is provided by the theory data.

        // Act
        var rules = ProjectStackingRules.Parse(line, out var errors);

        // Assert
        if (expectedError is null)
        {
            Assert.Empty(errors);
            var rule = Assert.Single(rules.Rules);
            Assert.True(rule.MatchesType("A -> B") || rule.MatchesType("Say \"hi\""));
        }
        else
        {
            Assert.Contains(expectedError, Assert.Single(errors));
        }
    }

    [Fact]
    public void ParseProjectRules_TooManyRules_KeepsTheFirstOnes()
    {
        // Arrange
        string text = String.Join('\n', Enumerable.Range(0, ProjectStackingRules.MaximumRules + 5).Select(i => $"namespace:Acme{i} -> library"));

        // Act
        var rules = ProjectStackingRules.Parse(text, out var errors);

        // Assert
        Assert.Equal(ProjectStackingRules.MaximumRules, rules.Rules.Count);
        Assert.StartsWith($"Line {ProjectStackingRules.MaximumRules + 1}:", Assert.Single(errors));
    }

    [Fact]
    public void ToRules_CommonMethods_BecomesALibraryRule()
    {
        // Arrange
        const string commonMethods = "Assert, Guard.Against";

        // Act
        string? methods = LegacyStackingSettings.ToRules(commonMethods);
        string? none = LegacyStackingSettings.ToRules(" , ");

        // Assert
        Assert.Null(none);
        Assert.StartsWith("# From the Common Methods setting", methods);
        Assert.EndsWith("function:*Assert*,*Guard.Against* -> library", methods);
        ProjectStackingRules.Parse(methods, out var errors);
        Assert.Empty(errors);
    }

    [Fact]
    public void GetNamespaceRules_UserNamespaces_MarkThemAsAppCodeAndOtherNamespacesAsLibraryCode()
    {
        // Arrange
        const string userNamespaces = "Acme., Contoso";

        // Act
        var rules = LegacyStackingSettings.GetNamespaceRules(userNamespaces);

        // Assert
        Assert.Same(rules, LegacyStackingSettings.GetNamespaceRules(userNamespaces));
        Assert.Same(ProjectStackingRules.Empty, LegacyStackingSettings.GetNamespaceRules(" "));
        Assert.Equal(["namespace:Acme,Contoso* -> app", "namespace:* -> library"], rules.Rules.Select(r => r.Text));
        Assert.Equal([LegacyStackingSettings.AppNamespacesRuleId, LegacyStackingSettings.OtherNamespacesRuleId], rules.Rules.Select(r => r.Id));
    }

    [Fact]
    public void GetNamespaceRules_VeryLongSetting_UsesTheFirstNamespaces()
    {
        // Arrange
        string setting = "Acme," + String.Join(',', Enumerable.Range(0, 5_000).Select(i => $"Contoso{i}"));

        // Act
        var rules = LegacyStackingSettings.GetNamespaceRules(setting);

        // Assert
        var namespaces = rules.Rules[0].Namespace!;
        Assert.True(namespaces.IsMatch("Acme.Orders", '.'));
        Assert.InRange(namespaces.Values.Count, 2, LegacyStackingSettings.MaximumNamespacesLength / 5);
    }

    [Theory]
    [InlineData("Contoso", "ContosoShared.Data", true)]
    [InlineData("Contoso", "Contoso.Data", true)]
    [InlineData("Contoso.", "Contoso.Data", true)]
    [InlineData("Contoso.", "ContosoShared.Data", false)]
    [InlineData("Contoso", "Acme.Contoso", false)]
    public void GetNamespaceRules_UserNamespaces_MatchTheStartOfANamespace(string setting, string @namespace, bool expected)
    {
        // Arrange is provided by the theory data.

        // Act
        var rules = LegacyStackingSettings.GetNamespaceRules(setting);

        // Assert
        Assert.Equal(expected, rules.Rules[0].Namespace!.IsMatch(@namespace, '.'));
    }

    [Fact]
    public void GetSignature_ProjectRulesThatTakeTooMuchWork_AreSkippedForThatEvent()
    {
        // Arrange
        var error = new Error
        {
            Type = "System.InvalidOperationException",
            RawStackTrace = "   at Acme.Shared.Guard.NotNull(Object value) in /src/Acme.Shared/Guard.cs:line 10\n   at Acme.Orders.OrderService.Save(Order order) in /src/Acme.Orders/OrderService.cs:line 20"
        };
        _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);
        int skipped = 0;
        var matched = new List<string>();
        var options = new StackingOptions
        {
            Platform = DotNetPlatform.PlatformName,
            ProjectRules = ProjectStackingRules.Get("function:*?Guard?* -> library"),
            ProjectRulesSkipped = () => skipped++,
            MatchedRules = matched
        };

        // Act
        var within = _engine.GetSignature(error, options);
        int skippedWithin = skipped;
        matched.Clear();
        var over = _engine.GetSignature(error, options with { MaximumRuleWork = 100 });

        // Assert
        Assert.Equal(0, skippedWithin);
        Assert.Equal("Acme.Orders.OrderService.Save", within!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal(1, skipped);
        Assert.Equal("Acme.Shared.Guard.NotNull", over!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.DoesNotContain(matched, id => id.StartsWith(ProjectStackingRules.IdPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void GetSignature_ProjectRulesThatCaptureManyLongCodes_ReachTheWorkLimit()
    {
        // Arrange
        string message = new('a', Glob.MaximumValueLength);
        var error = new Error { Type = "System.InvalidOperationException", Message = message };
        int skipped = 0;
        var options = new StackingOptions
        {
            Platform = DotNetPlatform.PlatformName,
            ProjectRules = ProjectStackingRules.Get("message:" + String.Join(',', Enumerable.Repeat("*a{code}", 100)) + " value:none -> code Acme"),
            ProjectRulesSkipped = () => skipped++
        };

        // Act
        var result = _engine.GetSignature(error, options);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(1, skipped);
    }

    /// <summary>Each of these rules reads something large in the event, which counts toward the limit like matching text does.</summary>
    [Theory]
    [InlineData("data:@component_stack -> component")]
    [InlineData("property:details.missing -> code Detail")]
    [InlineData("property:text -> code Text")]
    public void GetSignature_ProjectRulesThatReadLargeEventData_ReachTheWorkLimit(string rule)
    {
        // Arrange
        var details = Enumerable.Range(0, 20_000).ToDictionary(index => $"key{index}", object? (_) => "value");
        var error = new Error
        {
            Type = "Error",
            Message = "Failed",
            Data = new Exceptionless.Core.Models.DataDictionary
            {
                ["@component_stack"] = String.Concat(Enumerable.Repeat("no component here\n", 20_000)),
                [Error.KnownDataKeys.ExtraProperties] = new Dictionary<string, object?> { ["details"] = details, ["text"] = new string('a', 400_000) }
            }
        };
        int skipped = 0;
        var options = new StackingOptions
        {
            Platform = JavaScriptPlatform.PlatformName,
            ProjectRules = ProjectStackingRules.Get(String.Join('\n', Enumerable.Repeat(rule, ProjectStackingRules.MaximumRules))),
            ProjectRulesSkipped = () => skipped++,
            MaximumRuleWork = StackingRuleWork.MaximumPerEvent / 2
        };

        // Act
        var result = _engine.GetSignature(error, options);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(1, skipped);
    }

    [Fact]
    public void CreateDraft_SameText_IsNotSharedWithTheRulesEventsUse()
    {
        // Arrange
        const string Rules = "type:Acme.DraftError -> group draft";
        var saved = ProjectStackingRules.Get(Rules);

        // Act
        var draft = ProjectStackingRules.CreateDraft(Rules);

        // Assert
        Assert.NotSame(saved, draft);
        Assert.NotNull(draft.DraftCache);
        Assert.Null(saved.DraftCache);
        Assert.Equal(saved.Rules.Select(r => r.Id), draft.Rules.Select(r => r.Id));
    }

    [Fact]
    public void GetSignature_UserNamespaces_ApplyAfterTheBuiltInRules()
    {
        // Arrange
        var error = new Error
        {
            Type = "System.InvalidOperationException",
            RawStackTrace = "   at Acme.Data.AppDbContext.SaveChanges() in /src/Acme.Data/AppDbContext.cs:line 10\n   at Acme.Orders.OrderService.Save(Order order) in /src/Acme.Orders/OrderService.cs:line 20"
        };
        _engine.ParseRawStackTraces(error, _engine.GetPlatform(DotNetPlatform.PlatformName)!, StackingVersions.Latest);
        var matched = new List<string>();

        // Act
        var result = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, NamespaceRules = LegacyStackingSettings.GetNamespaceRules("Acme"), MatchedRules = matched });

        // Assert
        Assert.Equal("Acme.Orders.OrderService.Save", result!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Contains("dotnet/efcore:library-save-changes", matched);
        Assert.Contains(LegacyStackingSettings.AppNamespacesRuleId, matched);
    }

    [Theory]
    [InlineData("tenant *", "Quota exceeded for tenant acme-west", "Quota exceeded for tenant <param>")]
    [InlineData("TENANT *", "Quota exceeded for tenant acme-west today", "Quota exceeded for tenant <param> today")]
    [InlineData("order-*-failed", "Step order-1234-failed and order-99-failed", "Step order-<param>-failed and order-<param>-failed")]
    [InlineData("* not found", "File /tmp/a.txt not found", "File <param> not found")]
    [InlineData("\"user * locked\"", "user bob locked", "user <param> locked")]
    [InlineData("tenant *", "No tenants were found", "No tenants were found")]
    [InlineData("id *", "Invoice paid late, id 7", "Invoice paid late, id <param>")]
    public void MessagePattern_Messages_ReplaceTheWildcardWords(string pattern, string message, string expected)
    {
        // Arrange
        Assert.Null(MessagePattern.TryParse(pattern, out var parsed));

        // Act
        string result = parsed!.Replace(message);

        // Assert
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("tenant [a-z]+")]
    [InlineData("* *")]
    [InlineData("")]
    public void MessagePattern_WithoutAWildcardOrText_IsRejected(string pattern)
    {
        // Arrange is provided by the theory data.

        // Act
        string? error = MessagePattern.TryParse(pattern, out var parsed);

        // Assert
        Assert.NotNull(error);
        Assert.Null(parsed);
    }

    [Fact]
    public void MessagePattern_HostilePatternAndMessage_StaysFast()
    {
        // Arrange
        Assert.Null(MessagePattern.TryParse(String.Concat(Enumerable.Repeat("a*", 120)) + "b", out var parsed));
        string message = String.Join(' ', Enumerable.Repeat(new string('a', 30), 33));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        for (int index = 0; index < ProjectStackingRules.MaximumRules; index++)
            parsed!.Replace(message);
        stopwatch.Stop();

        // Assert
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Matching took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void GetSignature_ParameterizeRulesThatMatchEachOthersResults_KeepTheMessageShort()
    {
        // Arrange
        string rules = String.Join('\n', Enumerable.Repeat("-> parameterize \"<*a*a*>\"", ProjectStackingRules.MaximumRules));
        var options = new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = ProjectStackingRules.Parse(rules, out var errors) };
        var error = new Error { Type = "Acme.QuotaException", Message = "<param> x <banana>" };
        long before = GC.GetAllocatedBytesForCurrentThread();

        // Act
        var result = _engine.GetSignature(error, options);

        // Assert
        Assert.Empty(errors);
        Assert.True(result!.SignatureData.Single(d => String.Equals(d.Key, "Message", StringComparison.Ordinal)).Value.Length <= MessageParameterizer.MaximumLength);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 20 * 1024 * 1024);
    }

    [Theory]
    [InlineData("type:Acme.* property:Status -> code Message")]
    [InlineData("type:Acme.* property:Status -> code exceptiontype")]
    public void ParseProjectRules_CodeRuleWithAKeyTheEngineUses_IsRejected(string rule)
    {
        // Arrange is provided by the theory data.

        // Act
        ProjectStackingRules.Parse(rule, out var errors);

        // Assert
        Assert.Contains("already part of the signature", Assert.Single(errors));
    }

    [Fact]
    public void GetSignature_EmptyMessageMatcher_MatchesAnErrorWithoutAMessage()
    {
        // Arrange
        var options = new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = ProjectStackingRules.Parse("message:\"\" -> group no-message", out _) };

        // Act
        var without = _engine.GetSignature(new Error { Type = "Acme.QuotaException" }, options);
        var with = _engine.GetSignature(new Error { Type = "Acme.QuotaException", Message = "Quota exceeded" }, options);

        // Assert
        Assert.Equal([new KeyValuePair<string, string>("Rule", "no-message")], without!.SignatureData);
        Assert.DoesNotContain(with!.SignatureData, d => String.Equals(d.Key, "Rule", StringComparison.Ordinal));
    }

    [Fact]
    public void ParseRawStackTraces_MoreCausesThanJsonCanNest_KeepsTheRootCause()
    {
        // Arrange
        string causes = String.Concat(Enumerable.Range(1, 80).Select(i => $"\nCaused by: com.acme.Cause{i}: level {i}\n\tat com.acme.orders.Level{i}.run(Level{i}.java:{i})"));
        var error = new Error { Type = "com.acme.OuterException", Message = "outer", RawStackTrace = "com.acme.OuterException: outer\n\tat com.acme.orders.Outer.run(Outer.java:1)" + causes };
        var java = _engine.GetPlatform("java")!;

        // Act
        _engine.ParseRawStackTraces(error, java, StackingVersions.Latest);
        var result = _engine.GetSignature(error, new StackingOptions { Platform = java.Name });
        string json = Serializer.SerializeToString(new { data = new Dictionary<string, object> { ["@error"] = error } });

        // Assert
        Assert.Equal("com.acme.orders.Level80.run", result!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Contains("com.acme.Cause80", json);
    }

    [Theory]
    [InlineData("type:System.TimeoutException -> group timeouts", "System.TimeoutException", "System.TimeoutException", "group")]
    [InlineData("type:System.TimeoutException -> group timeouts", "System.TimeoutException", "System.InvalidOperationException", "none")]
    [InlineData("type:System.TimeoutException -> group timeouts", "System.InvalidOperationException", "System.InvalidOperationException", "none")]
    [InlineData("type:System.AggregateException -> group aggregates", "System.TimeoutException", "System.InvalidOperationException", "group")]
    [InlineData("type:System.TimeoutException -> split timeouts", "System.TimeoutException", "System.InvalidOperationException", "split")]
    [InlineData("type:System.TimeoutException -> split timeouts", "System.InvalidOperationException", "System.InvalidOperationException", "none")]
    public void GetSignature_GroupingRuleOnAggregateChildren_GroupsWhenAllMatchAndSplitsWhenAnyDoes(string rule, string firstType, string secondType, string expected)
    {
        // Arrange
        var error = CreateAggregate(
            new InnerError { Type = firstType, Message = "First", StackTrace = [new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Orders", Name = "Save" }] },
            CreateAggregate(
                new InnerError { Type = firstType, Message = "Second", StackTrace = [new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Orders", Name = "Load" }] },
                new InnerError { Type = secondType, Message = "Third", StackTrace = [new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Orders", Name = "Delete" }] }));
        var options = new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = ProjectStackingRules.Parse(rule, out _) };
        var withoutRules = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName });

        // Act
        var result = _engine.GetSignature(error, options);

        // Assert
        Assert.NotNull(withoutRules);
        Assert.NotNull(result);
        string key = rule.Split(' ')[^1];
        KeyValuePair<string, string>[] expectedData = expected switch
        {
            "group" => [new("Rule", key)],
            "split" => [.. withoutRules.SignatureData, new("Rule", key)],
            _ => [.. withoutRules.SignatureData]
        };
        Assert.Equal(expectedData, result.SignatureData);

        static Error CreateAggregate(params InnerError[] children) => new()
        {
            Type = "System.AggregateException",
            Message = "One or more errors occurred.",
            InnerErrors = [.. children]
        };
    }

    [Fact]
    public void GetStackingTarget_AggregateChild_IsTheErrorTheSignatureUsed()
    {
        // Arrange
        var withFrames = new Error
        {
            Type = "System.AggregateException",
            Message = "One or more errors occurred.",
            StackTrace = [new StackFrame { DeclaringNamespace = "System.Threading.Tasks", DeclaringType = "Task", Name = "WaitAll" }],
            InnerErrors =
            [
                new InnerError { Type = "System.InvalidOperationException", Message = "First", StackTrace = [new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Orders", Name = "Save" }] },
                new InnerError { Type = "System.InvalidOperationException", Message = "First", StackTrace = [new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Orders", Name = "Save" }] }
            ]
        };
        var withoutFrames = new Error
        {
            Type = "System.AggregateException",
            Message = "One or more errors occurred.",
            InnerErrors = [new InnerError { Type = "System.TimeoutException", Message = "Timed out" }, new InnerError { Type = "System.TimeoutException", Message = "Timed out" }]
        };
        withoutFrames.SetTargetInfo(new Exceptionless.Core.Models.SettingsDictionary { ["ExceptionType"] = "System.TimeoutException", ["Message"] = "Timed out" });
        _engine.GetSignature(withFrames, new StackingOptions { Platform = DotNetPlatform.PlatformName });

        // Act
        var framed = withFrames.GetStackingTarget(Serializer);
        var frameless = withoutFrames.GetStackingTarget(Serializer);

        // Assert
        Assert.Equal("System.InvalidOperationException", framed.Error.Type);
        Assert.Equal("Save", framed.Method?.Name);
        Assert.Equal("System.TimeoutException", frameless.Error.Type);
        Assert.Null(frameless.Method);
    }

    [Theory]
    [InlineData("dotnet/efcore", true)]
    [InlineData("dotnet/efcore@1a2b3c4d", true)]
    [InlineData("dotnet/efcore@not-a-revision", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    public void IsKnownBuiltInRuleId_References_NeedAKnownIdAndAValidRevision(string? reference, bool expected)
    {
        // Arrange is provided by the theory data.

        // Act
        bool isKnown = _engine.IsKnownBuiltInRuleId(reference);

        // Assert
        Assert.Equal(expected, isKnown);
    }

    [Fact]
    public void ParseProjectRules_PatternLongerThanTheLimit_IsRejected()
    {
        // Arrange
        string rule = "namespace:" + new string('a', 300) + "* -> library";

        // Act
        ProjectStackingRules.Parse(rule, out var errors);

        // Assert
        Assert.StartsWith("Line 1:", Assert.Single(errors));
    }

    [Fact]
    public void GetSignature_GroupingRuleOnAMultiLineMessage_MatchesTheWholeMessage()
    {
        // Arrange
        var error = new Error { Type = "Microsoft.Data.SqlClient.SqlException", Message = "Violation of UNIQUE KEY constraint 'UX_Orders'.\r\nThe statement has been terminated." };
        var options = new StackingOptions { Platform = DotNetPlatform.PlatformName, ProjectRules = ProjectStackingRules.Parse("message:\"Violation of UNIQUE KEY*\" -> group unique-violation", out _) };

        // Act
        var result = _engine.GetSignature(error, options);

        // Assert
        Assert.Equal([new KeyValuePair<string, string>("Rule", "unique-violation")], result!.SignatureData);
    }

    [Fact]
    public void GetSignature_UserNamespacesAndAFrameWithoutANamespace_SkipsThatFrame()
    {
        // Arrange
        var error = new Error
        {
            Type = "System.NullReferenceException",
            Message = "Object reference not set to an instance of an object.",
            RawStackTrace = "   at lambda_method12(Closure, Object, Object[])\n   at Acme.Orders.OrderService.Save(Order order) in /src/OrderService.cs:line 20"
        };
        var dotnet = _engine.GetPlatform(DotNetPlatform.PlatformName)!;
        _engine.ParseRawStackTraces(error, dotnet, StackingVersions.Latest);

        // Act
        var result = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName, NamespaceRules = LegacyStackingSettings.GetNamespaceRules("Acme") });

        // Assert
        Assert.Equal("Acme.Orders.OrderService.Save", result!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
    }

    [Fact]
    public void GetSignature_FrameWithAHugeName_IsSkipped()
    {
        // Arrange
        var error = new Error
        {
            Type = "System.InvalidOperationException",
            Message = "x",
            StackTrace =
            [
                new StackFrame { DeclaringNamespace = "Acme", DeclaringType = "Generated", Name = new string('M', 10_000) },
                new StackFrame { DeclaringNamespace = "Acme.Orders", DeclaringType = "OrderService", Name = "Save" }
            ]
        };

        // Act
        var result = _engine.GetSignature(error, new StackingOptions { Platform = DotNetPlatform.PlatformName });

        // Assert
        Assert.Equal("Acme.Orders.OrderService.Save", result!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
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
        var frameResult = _engine.GetSignature(withFrameRule, Options("namespace:Acme.Shared -> library"));
        var groupedResult = _engine.GetSignature(grouped, Options("type:*TimeoutException message:\"*upstream*\" -> group upstream-timeout"));
        var extendedResult = _engine.GetSignature(extended, Options("type:TimeoutException -> split timeouts"));
        var firstResult = _engine.GetSignature(first, Options("-> parameterize \"tenant *\""));
        var secondResult = _engine.GetSignature(second, Options("type:Acme.* -> parameterize \"tenant *\""));

        // Assert
        Assert.Equal("Acme.Orders.OrderService.Save", frameResult!.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal([new KeyValuePair<string, string>("Rule", "upstream-timeout")], groupedResult!.SignatureData);
        Assert.Equal("timeouts", extendedResult!.SignatureData.Single(d => String.Equals(d.Key, "Rule", StringComparison.Ordinal)).Value);
        Assert.Equal("Acme.Shared.Retry.Execute", extendedResult.SignatureData.Single(d => String.Equals(d.Key, "Method", StringComparison.Ordinal)).Value);
        Assert.Equal(firstResult!.Hash, secondResult!.Hash);
        Assert.Equal("Quota exceeded for tenant <param>", firstResult.SignatureData.Single(d => String.Equals(d.Key, "Message", StringComparison.Ordinal)).Value);
    }
}
