using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking;
using Exceptionless.Core.Stacking.Platforms.JavaScript;
using Foundatio.Xunit;
using Xunit;

namespace Exceptionless.Tests.Stacking;

public sealed class JavaScriptPlatformTests : TestWithLoggingBase
{
    private static readonly int Version = StackingVersions.Latest;
    private readonly JavaScriptPlatform _platform = new();

    public JavaScriptPlatformTests(ITestOutputHelper output) : base(output) { }

    [Theory]
    [InlineData("TypeError", "undefined is not an object (evaluating 'e.groups.includes')", "Cannot read properties of undefined (reading 'includes')")]
    [InlineData("TypeError", "null is not an object (evaluating 'e.project_id')", "Cannot read properties of null (reading 'project_id')")]
    [InlineData("TypeError", "undefined is not an object (evaluating 'window.ethereum.selectedAddress = undefined')", "Cannot set properties of undefined (setting 'selectedAddress')")]
    [InlineData("TypeError", "can't access property \"lines\", this.order is undefined", "Cannot read properties of undefined (reading 'lines')")]
    [InlineData("TypeError", "can't access property 0, a is null", "Cannot read properties of null (reading '0')")]
    [InlineData("TypeError", "Cannot read property 'user' of undefined", "Cannot read properties of undefined (reading 'user')")]
    [InlineData("TypeError", "Cannot set property 'x' of null", "Cannot set properties of null (setting 'x')")]
    [InlineData("TypeError", "Unable to get property 'undef' of undefined or null reference", "Cannot read properties of undefined (reading 'undef')")]
    [InlineData("TypeError", "s.map is not a function", "map is not a function")]
    [InlineData("TypeError", "s.map is not a function. (In 's.map(e=>e.id)', 's.map' is undefined)", "map is not a function")]
    [InlineData("TypeError", "'undefined' is not a function (evaluating 'e.map(f)')", "map is not a function")]
    [InlineData("TypeError", "(0 , _api.fetchUser) is not a function", "fetchUser is not a function")]
    [InlineData("TypeError", "t is not a function", "<var> is not a function")]
    [InlineData("TypeError", "$ is not a function", "$ is not a function")]
    [InlineData("TypeError", "Object doesn't support property or method 'includes'", "includes is not a function")]
    [InlineData("TypeError", "Object doesn't support property or method '", "Object doesn't support property or method '")]
    [InlineData("ReferenceError", "Can't find variable: MediaStreamTrackProcessor", "MediaStreamTrackProcessor is not defined")]
    [InlineData("ReferenceError", "'Promise' is undefined", "Promise is not defined")]
    [InlineData("InternalError", "too much recursion", "Maximum call stack size exceeded")]
    [InlineData("RangeError", "Maximum call stack size exceeded.", "Maximum call stack size exceeded")]
    [InlineData("TypeError", "c is undefined", "<var> is undefined")]
    [InlineData("Error", "Uncaught (in promise): Se: {\"status\":0}", "Uncaught (in promise): {\"status\":0}")]
    [InlineData("TypeError", "Cannot read properties of undefined (reading 'id')", "Cannot read properties of undefined (reading 'id')")]
    [InlineData("TypeError", "this.order is undefined", "this.order is undefined")]
    [InlineData("TypeError", "Object(...) is not a function", "Object(...) is not a function")]
    public void NormalizeMessage_EachBrowsersWording_ReadsAsOne(string type, string message, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string normalized = _platform.NormalizeMessage(message, type, Version);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void NormalizeErrorType_FirefoxInternalError_IsRangeError()
    {
        // Arrange
        const string firefoxType = "InternalError";

        // Act
        string? type = _platform.NormalizeErrorType(firefoxType, Version);

        // Assert
        Assert.Equal("RangeError", type);
    }

    [Theory]
    [InlineData("https://shop.example.com/products/blue-widget?ref=home", JavaScriptPlatform.PagePath)]
    [InlineData("https://shop.example.com/", JavaScriptPlatform.PagePath)]
    [InlineData("https://shop.example.com/checkout.php", JavaScriptPlatform.PagePath)]
    [InlineData("https://www.googletagmanager.com/gtag/js?id=G-ABC123", "gtag/js")]
    [InlineData("http://localhost:4200/src/app/dashboard/dashboard.component.html", "src/app/dashboard/dashboard.component.html")]
    [InlineData("blob:https://maps.example.com/5f0c7a4e-3b1d-4c2a-9e8f-1a2b3c4d5e6f", "blob")]
    [InlineData("https://app.example.com/fr/main-ABCD1234.js", "main.js")]
    [InlineData("https://app.example.com/en-US/main-ABCD1234.js", "main.js")]
    [InlineData("http://path/to/file.js", "to/file.js")]
    [InlineData("https://shop.example.com/_nuxt/BE1PCx1-.js", "_nuxt/chunk.js")]
    [InlineData("https://shop.example.com/_nuxt/Settings.js", "_nuxt/Settings.js")]
    [InlineData("http://localhost:3000/_next/static/chunks/src_app_cart_page_tsx_7f3a2b._.js", "_next/static/chunks/src_app_cart_page_tsx._.js")]
    [InlineData(".next/server/chunks/src_instrumentation-node_ts_0q-7xk2a._.js", ".next/server/chunks/src_instrumentation-node_ts._.js")]
    [InlineData("path.js", "node:path")]
    [InlineData("_http_outgoing.js", "node:_http_outgoing")]
    [InlineData("internal/modules/esm/resolve.js", "node:internal/modules/esm/resolve")]
    [InlineData("node:internal/modules/esm/resolve", "node:internal/modules/esm/resolve")]
    [InlineData("/usr/src/app/server.js", "server.js")]
    [InlineData("/root/server.js", "server.js")]
    [InlineData("/var/task/index.js", "index.js")]
    [InlineData("/var/www/shop/releases/20240311094512/routes/cart.js", "routes/cart.js")]
    [InlineData("C:\\Users\\dev\\AppData\\Local\\Programs\\acme\\resources\\app.asar\\main.js", "main.js")]
    [InlineData("/repo/apps/api/src/main.ts", "apps/api/src/main.ts")]
    [InlineData("/ghostfolio/apps/api/main.js", "apps/api/main.js")]
    [InlineData("node_modules/express/lib/response.js", "node_modules/express/lib/response.js")]
    [InlineData("/app/src/hooks/use-cart-api.js", "src/hooks/use-cart-api.js")]
    [InlineData("/app/src/form-Password.js", "src/form-Password.js")]
    [InlineData("/app/src/Step1Tab.tsx", "src/Step1Tab.tsx")]
    [InlineData("https://shop.example.com/assets/barn-BUEK-hVN.js", "assets/barn.js")]
    public void NormalizePath_PagesDeploysAndRuntimes_KeepOnlyTheStableParts(string fileName, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string? normalized = JavaScriptPlatform.NormalizePath(fileName);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void NormalizePath_SourceMappedFile_KeepsItsWholeName()
    {
        // Arrange
        const string SourceFile = "webpack:///src/checkout/Step1Tab.js";

        // Act
        string? normalized = JavaScriptPlatform.NormalizePath(SourceFile, isSourceMapped: true);

        // Assert
        Assert.Equal("src/checkout/Step1Tab.js", normalized);
    }

    [Theory]
    [InlineData("C:\\Users\\dev\\shop\\server.js", "C:\\Users\\dev\\shop\\", "server.js")]
    [InlineData("C:\\api/app/auth/index.js", "C:\\api\\", "app/auth/index.js")]
    [InlineData("/Users/dev/code/litter/functions/handlers/users.js", "/Users/dev/code/litter/functions/", "handlers/users.js")]
    public void NormalizePath_InTheProjectRoot_IsRelativeToIt(string fileName, string projectRoot, string expected)
    {
        // Arrange is provided by the theory data.

        // Act
        string? normalized = JavaScriptPlatform.NormalizePath(fileName, projectRoot);

        // Assert
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void Parse_TraceWithNodeModules_RecordsTheProjectRootOnAppFrames()
    {
        // Arrange
        const string raw = "TypeError: x\n"
            + "    at C:\\Users\\dev\\shop\\server.js:74:22\n"
            + "    at Layer.handle (C:\\Users\\dev\\shop\\node_modules\\express\\lib\\router\\layer.js:95:5)";

        // Act
        var frames = _platform.Parse(raw, Version).Frames;

        // Assert
        Assert.Equal("C:\\Users\\dev\\shop\\", frames[0].Data?[JavaScriptPlatform.ProjectRootDataKey]);
        Assert.False(frames[1].Data?.ContainsKey(JavaScriptPlatform.ProjectRootDataKey));
    }

    [Fact]
    public void Parse_ModuleAndCommonJsFrames_ShareTheProjectRoot()
    {
        // Arrange
        const string raw = "TypeError: x\n"
            + "    at place (file:///srv/shop/src/orders.mjs:74:22)\n"
            + "    at Layer.handle (/srv/shop/node_modules/express/lib/router/layer.js:95:5)";

        // Act
        var frames = _platform.Parse(raw, Version).Frames;

        // Assert
        Assert.Equal("file:///srv/shop/", frames[0].Data?[JavaScriptPlatform.ProjectRootDataKey]);
    }

    [Fact]
    public void Parse_FirefoxEvalWithoutALine_DoesNotThrow()
    {
        // Arrange
        const string line = "f@x line > eval:1:2";

        // Act
        var parsed = _platform.Parse(line, Version);

        // Assert
        Assert.Empty(parsed.Frames);
    }

    [Fact]
    public void Parse_ZoneRejectionWithTheRejectedErrorsTrace_ParsesItAsTheInnerError()
    {
        // Arrange
        const string raw = "Error: Uncaught (in promise): TypeError: Cannot read property 'routeConfig' of undefined\n"
            + "TypeError: Cannot read property 'routeConfig' of undefined\n"
            + "    at Qd.shouldReuseRoute (https://app.example.com/main.1414f458336b0098f411.js:1:2)\n"
            + "    at e (https://app.example.com/polyfills.12f318da3477f20d33b8.js:1:3)";

        // Act
        var parsed = _platform.Parse(raw, Version);

        // Assert
        Assert.Empty(parsed.Frames);
        var inner = Assert.Single(parsed.InnerErrors);
        Assert.Equal("TypeError", inner.Type);
        Assert.Equal("Cannot read property 'routeConfig' of undefined", inner.Message);
        Assert.Equal(2, inner.Frames.Count);
        Assert.Equal("shouldReuseRoute", inner.Frames[0].Name);
    }

    [Theory]
    [InlineData("baz@http://localhost:8080/file.js line 26 > eval line 2 > eval:1:30", "baz", "http://localhost:8080/file.js", 26, true)]
    [InlineData("    at baz (eval at foo (eval at speak (http://localhost:8080/file.js:21:17)), <anonymous>:1:30)", "baz", "http://localhost:8080/file.js", 21, true)]
    [InlineData("  at baz (eval code:1:18)", "baz", null, 1, true)]
    [InlineData("obj[\"@who\"]@https://example.com/misc/@stuff/foo.js:4:2", "obj[\"@who\"]", "https://example.com/misc/@stuff/foo.js", 4, false)]
    [InlineData("    at worker.js:4918:17 in SemVer", "SemVer", "worker.js", 4918, false)]
    [InlineData("    at index.wasm.readToken(ParseState*, bool) (https://games.example.com/index.wasm:wasm-function[6412]:0x593bb2)", "readToken(ParseState*, bool)", "https://games.example.com/index.wasm", 6412, false)]
    [InlineData("http://path/to/file.js:47:22", null, "http://path/to/file.js", 47, false)]
    [InlineData("    at async https://app.example.com/main.js:1:2", null, "https://app.example.com/main.js", 1, false)]
    public void Parse_FrameFormats_ReadTheFunctionAndLocation(string line, string? name, string? fileName, int lineNumber, bool isSkipped)
    {
        // Arrange is provided by the theory data.

        // Act
        var frame = Assert.Single(_platform.Parse(line, Version).Frames);

        // Assert
        Assert.Equal(name, frame.Name);
        Assert.Equal(fileName, frame.FileName);
        Assert.Equal(lineNumber, frame.LineNumber);
        Assert.Equal(isSkipped, _platform.IsSkippedFrame(frame, Version));
    }

    [Theory]
    [InlineData("4603/Z/t.ChartEngine.prototype.createDataSet", "https://example.com/js/chartiq.js", 1, 300, "js/chartiq.js:createDataSet", true)]
    [InlineData("getVMConfigOption/<", "https://example.com/js/main.js", 388, 16404, "js/main.js", false)]
    [InlineData("_callee2$", "/app/auth/index.js", 45, 12, "auth/index.js", false)]
    [InlineData("loadFontAsync$", "/app/fonts.js", 12, 5, "fonts.js:loadFontAsync", true)]
    [InlineData("loader6", "/app/build/index.js", 120, 5, "build/index.js:loader", false)]
    [InlineData("Bte", "https://example.com/assets/nodes.js", 53, 1200, "assets/nodes.js", false)]
    [InlineData("run", "https://example.com/assets/nodes.js", 53, 20, "assets/nodes.js:run", true)]
    [InlineData("value", "https://example.com/static/js/commons.js", 1, 90210, "static/js/commons.js", false)]
    [InlineData("createOrder", "/ghostfolio/apps/api/main.js", 1, 540324, "apps/api/main.js:createOrder", true)]
    [InlineData("29655", "https://example.com/static/js/main.js", 2, 31000, "static/js/main.js", false)]
    [InlineData("src/utils.ts", "/app/node_modules/drizzle-kit/bin.cjs", 6775, 21, "node_modules/drizzle-kit/bin.cjs:src/utils.ts", true)]
    public void GetKey_GeneratedAndMinifiedNames_AreReliableOnlyWhenStable(string name, string fileName, int lineNumber, int column, string expectedKey, bool expectedReliable)
    {
        // Arrange
        var frame = new StackFrame { Name = name, FileName = fileName, LineNumber = lineNumber, Column = column };

        // Act
        var key = _platform.GetKey(frame, _platform.Describe(frame, Version), Version);

        // Assert
        Assert.Equal(expectedKey, key.Key);
        Assert.Equal(expectedReliable, key.IsReliable);
    }

    [Theory]
    [InlineData("node:internal/fs/promises", true)]
    [InlineData("internal/validators.js", true)]
    [InlineData("events.js", true)]
    [InlineData("ext:deno_ffi/00_ffi.js", true)]
    [InlineData("/Users/dev/theproject/.pnp.cjs", true)]
    [InlineData(null, true)]
    [InlineData("/app/src/events.js", false)]
    [InlineData("/app/node_modules/express/lib/router/layer.js", false)]
    public void IsRuntimeFrame_NodeDenoAndBuiltIns_AreTheRuntime(string? fileName, bool expected)
    {
        // Arrange
        var frame = new StackFrame { Name = "fn", FileName = fileName };

        // Act
        bool isRuntime = _platform.IsRuntimeFrame(frame, _platform.Describe(frame, Version), Version);

        // Assert
        Assert.Equal(expected, isRuntime);
    }

    [Theory]
    [InlineData("    at Routes (http://localhost:5173/src/routes/index.jsx?t=1712483351401:26:7)", "Routes", "http://localhost:5173/src/routes/index.jsx?t=1712483351401")]
    [InlineData("CartSummary@https://shop.example.com/assets/index-BdSh3kQ9.js:1:2", "CartSummary", "https://shop.example.com/assets/index-BdSh3kQ9.js")]
    [InlineData("    in Button (at Button.js:10)", "Button", "Button.js")]
    [InlineData("    at App", null, null)]
    public void GetComponentFrame_ComponentStackLine_ReadsWhereTheComponentIs(string line, string? name, string? fileName)
    {
        // Arrange is provided by the theory data.

        // Act
        var frame = _platform.GetComponentFrame(line);

        // Assert
        Assert.Equal(name, frame?.Name);
        Assert.Equal(fileName, frame?.FileName);
    }

    [Theory]
    [InlineData("   1: app::load_config\n             at ./src/main.rs:4:37\n   2: app::main\n             at file:///home/dev/app/src/main.rs:8:5")]
    [InlineData("go.uber.org/dig.paramList.Build()\n        /home/runner/go/pkg/mod/go.uber.org/dig@v1.14.1/param.go:480\n        /home/runner/go/pkg/mod/go.uber.org/dig@v1.14.1/param.go:407 +0x155")]
    public void CountFrameLines_OtherLanguagesLocations_AreNotJavaScript(string raw)
    {
        // Arrange is provided by the theory data.

        // Act
        int count = _platform.CountFrameLines(raw, Version);

        // Assert
        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData("    at https://app.example.com/assets/index-BdSh3kQ9.js:1:2")]
    [InlineData("submitOrder@https://app.example.com/assets/index.js:1:2")]
    [InlineData("updateState/<@moz-extension://d449f032-1646-45f6-919c-47f9ee2cd0a8/background.js:197:25")]
    [InlineData("    at /@fs/home/dev/node_modules/pkg/dist/index.js?v=1f494df2:5:23")]
    [InlineData("    at Object.<anonymous> (/app/src/index.ts:5:3)")]
    public void CountFrameLines_ScriptFrames_AreJavaScript(string line)
    {
        // Arrange is provided by the theory data.

        // Act
        int count = _platform.CountFrameLines(line, Version);

        // Assert
        Assert.Equal(1, count);
    }
}
