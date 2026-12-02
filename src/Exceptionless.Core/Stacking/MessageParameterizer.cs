using System.Text.RegularExpressions;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Replaces the parts of an error message that change between occurrences of the same problem (ids, numbers, URLs,
/// emails, addresses, dates) with placeholders, so "Order 1234 not found" and "Order 5678 not found" stack together.
/// Only the first line is used.
/// </summary>
public static partial class MessageParameterizer
{
    public const int MaximumLength = 256;

    /// <summary>The first line of a message, at most four times <see cref="MaximumLength"/> long.</summary>
    public static string FirstLine(string message)
    {
        var span = message.AsSpan().Trim();
        int newLine = span.IndexOfAny('\r', '\n');
        if (newLine > 0)
            span = span[..newLine].TrimEnd();

        if (span.Length > MaximumLength * 4)
            span = span[..(MaximumLength * 4)];

        return span.Length == message.Length ? message : span.ToString();
    }

    public static string? Parameterize(string? message, int version)
    {
        if (String.IsNullOrWhiteSpace(message))
            return null;

        var span = message.AsSpan().Trim();
        int newLine = span.IndexOfAny('\r', '\n');
        if (newLine > 0)
            span = span[..newLine].TrimEnd();

        // Long messages are usually payloads; the start is enough to tell problems apart.
        if (span.Length > MaximumLength * 4)
            span = span[..(MaximumLength * 4)];

        string original = span.ToString();
        string value = original;
        try
        {
            value = UrlRegex().Replace(value, "<url>");
            value = EmailRegex().Replace(value, "<email>");
            value = GuidRegex().Replace(value, "<guid>");
            value = DateTimeRegex().Replace(value, "<date>");
            value = IpAddressRegex().Replace(value, "<ip>");
            value = HexRegex().Replace(value, "<hex>");
            value = NumberRegex().Replace(value, "<n>");
            value = WhitespaceRegex().Replace(value, " ");
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: use the message as-is, so the result never depends on how far replacement got.
            value = original;
        }

        return value.Length > MaximumLength ? value[..MaximumLength] : value;
    }

    [GeneratedRegex(@"\b[a-zA-Z][a-zA-Z0-9+.\-]{1,20}://[^\s'""<>()\[\]{}]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"\b[\w.%+\-]+@[\w.\-]+\.[a-zA-Z]{2,}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+\-]\d{2}:?\d{2})?)?\b|\b\d{1,2}:\d{2}:\d{2}(?:\.\d+)?\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex DateTimeRegex();

    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}(?::\d{1,5})?\b|\[[0-9a-fA-F:]{3,}\](?::\d{1,5})?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex IpAddressRegex();

    // 0x1F3A, and hex runs of 8+ with at least one digit (hashes, ObjectIds, tokens).
    [GeneratedRegex(@"\b0x[0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*\d)(?=[0-9a-fA-F]*[a-fA-F])[0-9a-fA-F]{8,}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex HexRegex();

    [GeneratedRegex(@"(?<![\w<])[-+]?\d+(?:[.,]\d+)*(?![\w>])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
