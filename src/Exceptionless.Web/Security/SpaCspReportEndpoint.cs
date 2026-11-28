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
            if (envelope?.Report is { } report)
            {
                // Inspect only the wire names so an unfamiliar or null-valued field still identifies a report.
                using var document = JsonDocument.Parse(body.GetBuffer().AsMemory(0, (int)body.Length));
                var fields = document.RootElement.EnumerateObject()
                    .Last(property => String.Equals(property.Name, "csp-report", StringComparison.OrdinalIgnoreCase)).Value;
                if (fields.GetPropertyCount() > 0)
                {
                    var names = fields.EnumerateObject().Select(field => GetName(field.Name)).OfType<string>();
                    LogReport(loggerFactory.CreateLogger(nameof(SpaCspReportEndpoint)), request.HttpContext, report, String.Join(", ", names));
                }
            }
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

    private static void LogReport(ILogger logger, HttpContext httpContext, CspReport report, string fieldNames)
    {
        string? directive = GetName(report.EffectiveDirective)
            ?? GetName(report.ViolatedDirective?.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
        string? disposition = GetName(report.Disposition);
        string? blocked = report.BlockedUri;
        string? blockedSource = Uri.TryCreate(blocked, UriKind.Absolute, out var uri) ? GetOrigin(uri) ?? uri.Scheme : GetName(blocked);
        Uri.TryCreate(report.DocumentUri, UriKind.Absolute, out var document);
        Uri.TryCreate(report.SourceFile, UriKind.Absolute, out var sourceFile);

        using var scope = logger.BeginScope(new ExceptionlessState().SetHttpContext(httpContext).Tag("csp")
            .Tag(directive is { Length: <= MaxTaggedDirectiveLength } ? $"csp-{directive}" : null)
            .Property("DocumentOrigin", GetOrigin(document))
            .Property("SourceFileOrigin", GetOrigin(sourceFile))
            .Property("LineNumber", report.LineNumber)
            .Property("ColumnNumber", report.ColumnNumber)
            .Property("DocumentStatusCode", report.StatusCode)
            .Property("ReportFields", fieldNames));
        logger.LogWarning("CSP {EffectiveDirective:l} ({Disposition:l}): {BlockedSource:l}", directive, disposition, blockedSource);
    }

    private static string? GetName(string? value) =>
        value is { Length: > 0 } && value.All(c => Char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+') ? value : null;

    private static string? GetOrigin(Uri? uri) =>
        uri?.Scheme is "http" or "https" or "ws" or "wss"
            ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;

    private sealed record ReportEnvelope([property: JsonPropertyName("csp-report")] CspReport? Report);

    private sealed record CspReport(
        [property: JsonPropertyName("effective-directive"), JsonConverter(typeof(OptionalScalarConverter<string>))] string? EffectiveDirective,
        [property: JsonPropertyName("violated-directive"), JsonConverter(typeof(OptionalScalarConverter<string>))] string? ViolatedDirective,
        [property: JsonPropertyName("disposition"), JsonConverter(typeof(OptionalScalarConverter<string>))] string? Disposition,
        [property: JsonPropertyName("blocked-uri"), JsonConverter(typeof(OptionalScalarConverter<string>))] string? BlockedUri,
        [property: JsonPropertyName("document-uri"), JsonConverter(typeof(OptionalScalarConverter<string>))] string? DocumentUri,
        [property: JsonPropertyName("source-file"), JsonConverter(typeof(OptionalScalarConverter<string>))] string? SourceFile,
        [property: JsonPropertyName("line-number"), JsonConverter(typeof(OptionalScalarConverter<int?>))] int? LineNumber,
        [property: JsonPropertyName("column-number"), JsonConverter(typeof(OptionalScalarConverter<int?>))] int? ColumnNumber,
        [property: JsonPropertyName("status-code"), JsonConverter(typeof(OptionalScalarConverter<int?>))] int? StatusCode);

    // An unfamiliar shape for one optional field must not discard the rest of the report.
    private sealed class OptionalScalarConverter<T> : JsonConverter<T>
    {
        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (typeof(T) == typeof(string) && reader.TokenType == JsonTokenType.String ||
                typeof(T) == typeof(int?) && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out _))
                return JsonSerializer.Deserialize<T>(ref reader, options);

            reader.Skip();
            return default;
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, options);
    }
}
