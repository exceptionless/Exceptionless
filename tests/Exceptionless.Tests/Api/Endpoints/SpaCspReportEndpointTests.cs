using Exceptionless.Tests.Extensions;
using Exceptionless.Web.Security;
using FluentRest;
using Foundatio.Serializer;
using Foundatio.Xunit;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Exceptionless.Tests.Api.Endpoints;

public sealed class SpaCspReportEndpointTests : IntegrationTestsBase
{
    private const string ReportUrl = "https://localhost/csp-reports";
    private const string MediaType = "application/csp-report";

    public SpaCspReportEndpointTests(ITestOutputHelper output, AppWebHostFactory factory) : base(output, factory) { }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.AddSingleton(Log);
    }

    [Fact]
    public async Task PostAsync_BrowserReport_LogsOneSanitizedWarning()
    {
        // Arrange
        /* language=json */
        const string report = """
            {
              "csp-report": {
                "disposition": "enforce",
                "effective-directive": "script-src-elem",
                "blocked-uri": "https://localhost/_app/env.js?v=private-version",
                "document-uri": "https://localhost/reset-password/private-token",
                "source-file": "https://scripts.localhost/private-file?private-version",
                "line-number": 17,
                "column-number": 9,
                "status-code": 200,
                "script-sample": "private-script-sample",
                "referrer": "private-body-referrer",
                "private-field-name": { "detail": "private-new-field" }
              }
            }
            """;

        // Act
        var entries = await PostReportAsync(report);

        // Assert
        var warning = Assert.Single(entries);
        Assert.Equal(LogLevel.Warning, warning.LogLevel);
        var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(warning.State).ToDictionary();
        Assert.Equal("script-src-elem", fields["EffectiveDirective"]);
        Assert.Equal("enforce", fields["Disposition"]);
        Assert.Equal("https://localhost", fields["BlockedSource"]);
        Assert.Equal("https://localhost", warning.Properties["DocumentOrigin"]);
        Assert.Equal("https://scripts.localhost", warning.Properties["SourceFileOrigin"]);
        Assert.Equal(17u, warning.Properties["LineNumber"]);
        Assert.Equal(9u, warning.Properties["ColumnNumber"]);
        Assert.Equal((ushort)200, warning.Properties["DocumentStatusCode"]);
        Assert.Contains("csp", Assert.IsAssignableFrom<IEnumerable<string>>(warning.Properties["Tags"]));
        var scope = warning.Properties.Where(property => property.Value is not HttpContext);
        var serializer = GetService<ITextSerializer>();
        string diagnostics = serializer.SerializeToString(new { fields, scope });
        Assert.DoesNotContain("private-", diagnostics, StringComparison.Ordinal);
        Assert.DoesNotContain("/_app/env.js", diagnostics, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"script-src","blocked-uri":"https://localhost:443/outside/private-path"}}""", "script-src", null, "https://localhost")]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"connect-src","blocked-uri":"wss://private-user:private-password@api.localhost:8443/private-path#private-fragment"}}""", "connect-src", null, "wss://api.localhost:8443")]
    [InlineData(/* language=json */ """{"csp-report":{"violated-directive":"style-src 'nonce-private-value'","disposition":"report","blocked-uri":"inline"}}""", "style-src", "report", "inline")]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"future-fetch-src","disposition":"observe","blocked-uri":"web+future://private-host/private-path"}}""", "future-fetch-src", "observe", "web+future")]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"critical","blocked-uri":"data:text/plain,private-data"}}""", "critical", null, "data")]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"img-src","blocked-uri":"private-header.private-payload.private-signature"}}""", "img-src", null, null)]
    [InlineData(/* language=json */ """{"csp-report":{"future-diagnostic":{"detail":"private-value"}}}""", null, null, null)]
    [InlineData(/* language=json */ """{"csp-report":{}}""", null, null, null)]
    public async Task PostAsync_ReportedViolation_PreservesDirectiveAndSanitizesSource(string report, string? directive, string? disposition, string? source)
    {
        // Arrange is provided by InlineData.

        // Act
        var entries = await PostReportAsync(report);

        // Assert
        var warning = Assert.Single(entries);
        Assert.Equal(LogLevel.Warning, warning.LogLevel);
        var fields = Assert.IsAssignableFrom<IEnumerable<KeyValuePair<string, object?>>>(warning.State).ToDictionary();
        Assert.Equal(directive, fields["EffectiveDirective"]);
        Assert.Equal(disposition, fields["Disposition"]);
        Assert.Equal(source, fields["BlockedSource"]);
        Assert.DoesNotContain("critical", Assert.IsAssignableFrom<IEnumerable<string>>(warning.Properties["Tags"]));
    }

    [Theory]
    [InlineData("not JSON", MediaType)]
    [InlineData(/* language=json */ "{}", MediaType)]
    [InlineData(/* language=json */ """{"csp-report":null}""", MediaType)]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"style-src","line-number":{"new-format":true}}}""", MediaType)]
    [InlineData(/* language=json */ """{"csp-report":{"source-file":[],"blocked-uri":"inline"}}""", MediaType)]
    [InlineData(/* language=json */ """{"csp-report":{"effective-directive":"\uDEAD"}}""", MediaType)]
    [InlineData(/* language=json */ """{"csp-report":{"\uDEAD":"inline"}}""", MediaType)]
    [InlineData(/* language=json */ """{"csp-report":{"blocked-uri":"inline"}}""", "application/json")]
    public async Task PostAsync_InvalidReport_ReturnsNoContentWithoutLogging(string body, string mediaType)
    {
        // Arrange is provided by InlineData.

        // Act
        var entries = await PostReportAsync(body, mediaType);

        // Assert
        Assert.Empty(entries);
    }

    [Fact]
    public async Task OptionsAsync_CrossOriginPreflight_OmitsAllowOrigin()
    {
        // Arrange
        const string origin = "https://other.localhost";

        // Act
        using var response = await SendRequestAsync(r => r
            .Method(HttpMethod.Options)
            .BaseUri(ReportUrl)
            .Header("Origin", origin)
            .Header("Access-Control-Request-Method", "POST")
            .StatusCodeShouldBeNoContent());

        // Assert
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private async Task<LogEntry[]> PostReportAsync(string body, string mediaType = MediaType)
    {
        var log = GetService<TestLogger>();
        var previousEntries = log.LogEntries;

        using var response = await SendRequestAsync(r => r
            .Post()
            .BaseUri(ReportUrl)
            .Content(body, mediaType)
            .StatusCodeShouldBeNoContent());

        return log.LogEntries.Except(previousEntries)
            .Where(entry => entry.CategoryName == nameof(SpaCspReportEndpoint))
            .ToArray();
    }
}
