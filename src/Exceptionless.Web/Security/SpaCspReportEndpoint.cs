using System.Text.Json;
using Exceptionless.Web.Models;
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

        CspReportEnvelope? envelope;
        try
        {
            // Kestrel requires async body reads. ITextSerializer reads its input synchronously.
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body, request.HttpContext.RequestAborted);
            body.Position = 0;
            envelope = serializer.Deserialize<CspReportEnvelope>(body);
        }
        catch (JsonException)
        {
            return TypedResults.NoContent();
        }
        catch (BadHttpRequestException ex)
        {
            return TypedResults.StatusCode(ex.StatusCode);
        }

        if (envelope?.Report is { } report)
            LogReport(loggerFactory.CreateLogger(nameof(SpaCspReportEndpoint)), request.HttpContext, report);

        return TypedResults.NoContent();
    }

    private static void LogReport(ILogger logger, HttpContext httpContext, CspReport report)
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
            .Property("DocumentStatusCode", report.StatusCode));
        logger.LogWarning("CSP {EffectiveDirective:l} ({Disposition:l}): {BlockedSource:l}", directive, disposition, blockedSource);
    }

    private static string? GetName(string? value) =>
        value is { Length: > 0 } && value.All(c => Char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+') ? value : null;

    private static string? GetOrigin(Uri? uri) =>
        uri?.Scheme is "http" or "https" or "ws" or "wss"
            ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;
}
