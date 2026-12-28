using System.Text.Json.Serialization;

namespace Exceptionless.Web.Models;

internal sealed record CspReportEnvelope([property: JsonPropertyName("csp-report")] CspReport? Report);

internal sealed record CspReport
{
    [JsonPropertyName("document-uri")]
    public string? DocumentUri { get; init; }

    [JsonPropertyName("blocked-uri")]
    public string? BlockedUri { get; init; }

    [JsonPropertyName("effective-directive")]
    public string? EffectiveDirective { get; init; }

    [JsonPropertyName("violated-directive")]
    public string? ViolatedDirective { get; init; }

    [JsonPropertyName("disposition")]
    public string? Disposition { get; init; }

    [JsonPropertyName("source-file")]
    public string? SourceFile { get; init; }

    [JsonPropertyName("line-number")]
    public uint? LineNumber { get; init; }

    [JsonPropertyName("column-number")]
    public uint? ColumnNumber { get; init; }

    [JsonPropertyName("status-code")]
    public ushort? StatusCode { get; init; }
}
