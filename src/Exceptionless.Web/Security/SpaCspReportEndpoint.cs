using System.Text.Json;
using System.Text.Json.Serialization;
using Foundatio.Serializer;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace Exceptionless.Web.Security;

internal static class SpaCspReportEndpoint
{
    public const string Path = "/csp-reports";
    private const int MaxTaggedDirectiveLength = 96; // Tags allow 100 characters, including the "csp-" prefix.

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost(Path, ReceiveAsync)
            .AllowAnonymous()
            .WithMetadata(new HttpMethodMetadata([HttpMethods.Post], acceptCorsPreflight: true))
            .ExcludeFromDescription();
    }

    [DisableCors]
    [RequestSizeLimit(16 * 1024)]
    private static async Task<IResult> ReceiveAsync(HttpRequest request, ITextSerializer serializer, ILoggerFactory loggerFactory)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType) ||
            !String.Equals(contentType.MediaType.Value, "application/csp-report", StringComparison.OrdinalIgnoreCase))
            return TypedResults.NoContent();

        try
        {
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body, request.HttpContext.RequestAborted);
            body.Position = 0;
            var envelope = serializer.Deserialize<ReportEnvelope>(body);
            if (envelope?.Report is { Count: > 0 } report)
                LogReport(loggerFactory.CreateLogger(nameof(SpaCspReportEndpoint)), request.HttpContext, report);
        }
        catch (BadHttpRequestException ex)
        {
            // Preserve Kestrel's rejection status without reporting it as an application error.
            return TypedResults.StatusCode(ex.StatusCode);
        }
        catch (JsonException)
        {
            return TypedResults.NoContent();
        }

        return TypedResults.NoContent();
    }

    private static void LogReport(ILogger logger, HttpContext httpContext, Dictionary<string, JsonElement> report)
    {
        string? Text(string name) =>
            report.TryGetValue(name, out var field) && field.ValueKind == JsonValueKind.String ? field.Deserialize<string>() : null;
        int? Number(string name) =>
            report.TryGetValue(name, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out int value) ? value : null;

        string? directive = GetName(Text("effective-directive"))
            ?? GetName(Text("violated-directive")?.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
        string? disposition = GetName(Text("disposition"));
        string? blocked = Text("blocked-uri");
        string? blockedSource = Uri.TryCreate(blocked, UriKind.Absolute, out var uri) ? GetOrigin(uri) ?? uri.Scheme : GetName(blocked);
        Uri.TryCreate(Text("document-uri"), UriKind.Absolute, out var document);
        Uri.TryCreate(Text("source-file"), UriKind.Absolute, out var sourceFile);

        using var scope = logger.BeginScope(new ExceptionlessState().SetHttpContext(httpContext).Tag("csp")
            .Tag(directive is { Length: <= MaxTaggedDirectiveLength } ? $"csp-{directive}" : null)
            .Property("DocumentOrigin", GetOrigin(document))
            .Property("SourceFileOrigin", GetOrigin(sourceFile))
            .Property("LineNumber", Number("line-number"))
            .Property("ColumnNumber", Number("column-number"))
            .Property("DocumentStatusCode", Number("status-code"))
            .Property("ReportFields", String.Join(", ", report.Keys.Select(GetName).OfType<string>())));
        logger.LogWarning("CSP {EffectiveDirective:l} ({Disposition:l}): {BlockedSource:l}", directive, disposition, blockedSource);
    }

    private static string? GetName(string? value) =>
        value is { Length: > 0 } && value.All(c => Char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+') ? value : null;

    private static string? GetOrigin(Uri? uri) =>
        uri?.Scheme is "http" or "https" or "ws" or "wss"
            ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;

    private sealed record ReportEnvelope([property: JsonPropertyName("csp-report")] Dictionary<string, JsonElement>? Report);
}
