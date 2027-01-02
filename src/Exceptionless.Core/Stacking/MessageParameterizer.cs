using System.Globalization;
using System.Text.RegularExpressions;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Replaces the parts of an error message that change between occurrences of the same problem (ids, numbers, URLs,
/// emails, addresses, dates, paths) with placeholders, so "Order 1234 not found" and "Order 5678 not found" stack
/// together. Numbers that name the problem, such as a status code, SQL state, exit code, signal or the port of a service,
/// are kept. Only the first line is used.
/// </summary>
public static partial class MessageParameterizer
{
    public const int MaximumLength = 256;

    /// <summary>Linux hands out ports from here up to outgoing connections, so they change every time.</summary>
    private const int FirstTemporaryPort = 32768;

    /// <summary>
    /// The first line of a message, at most four times <see cref="MaximumLength"/> long. A first line that only
    /// introduces the next one ("panicked at src/main.rs:12:5:") takes that line too, and a message that starts with
    /// nothing but brackets (a JSON array of validation errors) uses its start on one line.
    /// </summary>
    public static string FirstLine(string message)
    {
        var span = message.AsSpan().Trim();
        int newLine = span.IndexOfAny('\r', '\n');
        if (newLine > 0)
        {
            var first = span[..newLine].TrimEnd();
            var rest = span[newLine..].TrimStart();
            if (first.Length > 0 && first[^1] == ':' && rest.Length > 0)
            {
                int nextLine = rest.IndexOfAny('\r', '\n');
                var second = (nextLine < 0 ? rest : rest[..nextLine]).Trim();
                return Truncate(String.Concat(first, " ", second));
            }

            if (IsOnlyPunctuation(first))
            {
                var whole = span.Length > MaximumLength * 4 ? span[..(MaximumLength * 4)] : span;
                return WhitespaceRegex().Replace(whole.ToString(), " ");
            }

            span = first;
        }

        if (span.Length > MaximumLength * 4)
            span = span[..(MaximumLength * 4)];

        return span.Length == message.Length ? message : span.ToString();
    }

    private static string Truncate(string value) => value.Length > MaximumLength * 4 ? value[..(MaximumLength * 4)] : value;

    private static bool IsOnlyPunctuation(ReadOnlySpan<char> line)
    {
        foreach (char c in line)
        {
            if (Char.IsLetterOrDigit(c))
                return false;
        }

        return true;
    }

    public static string? Parameterize(string? message, int version)
    {
        if (String.IsNullOrWhiteSpace(message))
            return null;

        // Long messages are usually payloads; the start is enough to tell problems apart.
        string original = FirstLine(message);
        string value = original;
        try
        {
            value = UrlRegex().Replace(value, "<url>");
            value = EmailRegex().Replace(value, "<email>");
            value = GuidRegex().Replace(value, "<guid>");
            value = UlidRegex().Replace(value, "<id>");
            value = DateTimeRegex().Replace(value, "<date>");
            string addresses = value;
            value = IpAddressRegex().Replace(addresses, match => ReplaceAddress(addresses, match));
            value = PathRegex().Replace(value, "<path>/");
            value = TempFileRegex().Replace(value, "tmp<hex>.tmp");
            value = ShortHexRegex().Replace(value, "<hex>");
            value = CommitRegex().Replace(value, "<hex>");
            value = HexRegex().Replace(value, "<hex>");
            value = PodSuffixRegex().Replace(value, "<id>");
            value = PrefixedIdRegex().Replace(value, "<id>");
            string input = value;
            value = NumberRegex().Replace(input, match => IsCode(input, match.Index) || IsAddressPort(input, match) ? match.Value : "<n>");
            value = PreReleaseRegex().Replace(value, String.Empty);
            value = NumberListRegex().Replace(value, "<n>");
            value = WhitespaceRegex().Replace(value, " ");
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: use the message as-is, so the result never depends on how far replacement got.
            value = original;
        }

        return value.Length > MaximumLength ? value[..MaximumLength] : value;
    }

    /// <summary>
    /// A request path with the variable parts of its segments replaced: numbers, GUIDs, emails, hashes, long tokens,
    /// and content hashes in file names (<c>/assets/index-BdSh3kQ9.js</c>). An HTTP method in front is kept.
    /// </summary>
    public static string ParameterizePath(string path)
    {
        if (path.Length > MaximumLength * 4)
            path = path[..(MaximumLength * 4)];

        int space = path.IndexOf(' ');
        string method = space > 0 && path[..space].All(Char.IsAsciiLetterUpper) ? path[..(space + 1)] : String.Empty;
        string[] segments = path[method.Length..].Split('/');
        for (int index = 0; index < segments.Length; index++)
            segments[index] = ParameterizeSegment(segments[index]);

        return method + String.Join('/', segments);
    }

    private static string ParameterizeSegment(string segment)
    {
        if (segment.Length == 0)
            return segment;

        if (segment.All(Char.IsAsciiDigit))
            return "<n>";

        if (GuidRegex().IsMatch(segment) && GuidRegex().Match(segment).Length == segment.Length)
            return "<guid>";

        if (EmailRegex().Match(segment) is { Success: true } email && email.Length == segment.Length)
            return "<email>";

        if (TokenSegmentRegex().IsMatch(segment))
            return segment.All(Char.IsAsciiHexDigit) ? "<hex>" : "<id>";

        // Parts of a file name or slug: content hashes and long numbers (index-BdSh3kQ9.js, invoice-000123).
        var parts = SegmentPartRegex().Split(segment);
        bool changed = false;
        for (int index = 0; index < parts.Length; index += 2)
        {
            string part = parts[index];
            if (part.Length >= 5 && part.All(Char.IsAsciiDigit))
            {
                parts[index] = "<n>";
                changed = true;
            }
            else if (part.Length >= 6 && index > 0 && Platforms.JavaScript.JavaScriptPlatform.IsHashLike(part))
            {
                parts[index] = "<hash>";
                changed = true;
            }
        }

        return changed ? String.Concat(parts) : segment;
    }

    /// <summary>True for a number that names the problem, such as the 404 in "status code 404" or the 137 in "exit code 137".</summary>
    private static bool IsCode(string value, int index)
    {
        int start = Math.Max(0, index - 24);
        return CodeKeywordRegex().IsMatch(value.AsSpan(start, index - start));
    }

    private static string ReplaceAddress(string value, Match address)
    {
        // The client's own port is different for every connection, and a load balancer can pick a low one: Go's
        // "http: panic serving 10.0.0.5:2041" and "read tcp 10.0.0.5:2041->10.0.0.1:5432".
        bool isClient = value.AsSpan(0, address.Index).EndsWith("serving ", StringComparison.Ordinal)
            || value.AsSpan(address.Index + address.Length).StartsWith("->", StringComparison.Ordinal);

        var port = address.Groups["port"];
        return !isClient && IsServicePort(port.ValueSpan) ? String.Concat("<ip>:", port.Value) : "<ip>";
    }

    /// <summary>
    /// True for the port in "&lt;ip&gt;:5432" or "localhost:5432". It's all that tells a database that is down from a cache that
    /// is down. Other hosts keep their name in the message, so their port isn't needed.
    /// </summary>
    private static bool IsAddressPort(string value, Match number)
    {
        var before = value.AsSpan(0, number.Index);
        return (before.EndsWith("<ip>:", StringComparison.Ordinal) || before.EndsWith("localhost:", StringComparison.OrdinalIgnoreCase)) && IsServicePort(number.ValueSpan);
    }

    private static bool IsServicePort(ReadOnlySpan<char> port)
        => Int32.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is > 0 and < FirstTemporaryPort;

    [GeneratedRegex(@"\b[a-zA-Z][a-zA-Z0-9+.\-]{1,20}://[^\s'""<>()\[\]{}]+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"\b[\w.%+\-]+@[\w.\-]+\.[a-zA-Z]{2,}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"\{?\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b\}?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex GuidRegex();

    // ULIDs: 26 Crockford base32 characters with letters and digits.
    [GeneratedRegex(@"\b(?=[0-9A-HJKMNP-TV-Z]*\d)(?=[0-9A-HJKMNP-TV-Z]*[A-Z])[0-9A-HJKMNP-TV-Z]{26}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex UlidRegex();

    // ISO dates and times, RFC 1123 dates (HTTP headers, .NET "R"), en-US dates with times (.NET's default ToString()).
    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}(?::\d{2}(?:[.,]\d+)?)?(?:Z|[+\-]\d{2}:?\d{2})?)?\b" +
        @"|\b(?:Mon|Tue|Wed|Thu|Fri|Sat|Sun),\s\d{1,2}\s(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec)\s\d{4}\s\d{2}:\d{2}:\d{2}(?:\s(?:GMT|UTC|[+\-]\d{4}))?" +
        @"|\b\d{1,2}/\d{1,2}/\d{4}(?:\s\d{1,2}:\d{2}(?::\d{2})?(?:\s?[AP]M)?)?\b" +
        @"|\b\d{1,2}:\d{2}:\d{2}(?:[.,]\d+)?(?:\s?[AP]M\b)?", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex DateTimeRegex();

    // IPv4 (with a port), bracketed IPv6 (with a port), a full IPv6 address with a port as Java prints it
    // (/0:0:0:0:0:0:0:1:8080), and bare IPv6 such as ::1 or fe80::1:2. An IPv6 address needs a digit and two colons, so
    // SQLSTATE[23000] and Ruby's Foo::Bar aren't addresses.
    [GeneratedRegex(@"\b(?:\d{1,3}\.){3}\d{1,3}(?::(?<port>\d{1,5}))?\b" +
        @"|\[(?=[0-9a-fA-F]*:[0-9a-fA-F]*:)[0-9a-fA-F:]{2,}\](?::(?<port>\d{1,5}))?" +
        @"|(?<![\w:])(?=[0-9a-fA-F:]*\d)(?:[0-9a-fA-F]{1,4}:){7}[0-9a-fA-F]{1,4}:(?<port>\d{1,5})(?![\w:])" +
        @"|(?<![\w:])(?=[0-9a-fA-F:]*\d)(?:[0-9a-fA-F]{1,4}:){2,7}[0-9a-fA-F]{1,4}(?![\w:])" +
        @"|(?<![\w:])(?=[0-9a-fA-F:]*\d)(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,6})?::(?:[0-9a-fA-F]{1,4}(?::[0-9a-fA-F]{1,4}){0,6}(?::(?<port>\d{5}))?)?(?![\w:])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex IpAddressRegex();

    // The folders of an absolute path (temp folders, home folders, deploy folders); the file name is kept.
    [GeneratedRegex(@"(?<![\w.:/\\<>~-])(?:[A-Za-z]:\\|/)(?:[^\s/\\'""<>|:*?]+[/\\])+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PathRegex();

    // Identity hashes (Java's Object@1b6d3586, BinderProxy@ba9eb53), Android's ServiceRecord{ecbbdfb u0 and Flutter's
    // shortHash #5a477.
    [GeneratedRegex(@"(?<=[\w$\]>)]@)[0-9a-fA-F]{1,8}\b|(?<=\{)[0-9a-f]{6,8}(?=\su\d)|(?<=#)(?=[0-9a-f]*[a-f])[0-9a-f]{5}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex ShortHexRegex();

    // 0x1F3A (but not an HRESULT or an error code, which name the error), and hex runs of 8+ with at least one digit (hashes,
    // ObjectIds, tokens).
    [GeneratedRegex(@"(?<!(?i:hresult|\bcode|\berror)[:=]?\s{0,2})\b0x[0-9a-fA-F]+\b|\b(?=[0-9a-fA-F]*\d)(?=[0-9a-fA-F]*[a-fA-F])[0-9a-fA-F]{8,}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex HexRegex();

    // A short commit hash after "commit" or "revision" (abc1234), which changes with every deploy.
    [GeneratedRegex(@"(?<=\b(?i:commit|revision|rev|sha|ref)\s)(?=[0-9a-f]*\d)(?=[0-9a-f]*[a-f])[0-9a-f]{7}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex CommitRegex();

    // The random suffix of a Kubernetes pod name (api-7d9f8c6b5-x2kqz), once its template hash is replaced.
    [GeneratedRegex(@"(?<=<hex>-)[bcdfghjklmnpqrstvwxz2456789]{5}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PodSuffixRegex();

    // .NET temp file names (tmp4F2A.tmp) from Path.GetTempFileName.
    [GeneratedRegex(@"\btmp[0-9A-F]{1,5}\.tmp\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex TempFileRegex();

    // A pre-release suffix left on a replaced version (<n>-beta.2), so pre-releases stack with the release.
    [GeneratedRegex(@"(?<=<n>)-(?i:alpha|beta|rc|preview|pre|dev|snapshot|nightly)\b[\w.\-]*", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PreReleaseRegex();

    // Prefixed random ids such as cus_N3x8Kd02Lm9QaZ or pm_1OqW4f2eZvKYlo2C.
    [GeneratedRegex(@"\b[a-z]{2,8}_(?=[A-Za-z0-9]*\d)(?=[A-Za-z0-9]*[A-Za-z])[A-Za-z0-9]{10,}\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex PrefixedIdRegex();

    // Numbers, with an exponent (1.2E-05), glued to a unit (1532ms, 2.5s, 12MB), or next to an underscore
    // (job_12345_failed). A number is replaced whole or not at all, never just the part before a decimal point.
    [GeneratedRegex(@"(?<![A-Za-z0-9<.]|\d,)[-+]?(?>\d+(?:[.,]\d+)*(?:[eE][-+]?\d+)?)(?=(?:[kKMGT]i?B|[kKMG]b|bytes|ms|[µu]s|ns|secs?|mins?|hrs?|s|m|h|d|px|%)?(?![^\W_]|>))", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(?i)(?:\bstatus(?:\s+code)?|\bsqlstate|\bsignal|\bexit(?:ed)?(?:\s+with)?(?:\s+(?:code|status))?|\berrno|\bhresult|\berror(?:\s+(?:code|number))?|\bhttp(?:/[\d.]+)?)[\s:=#\[(]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex CodeKeywordRegex();

    [GeneratedRegex(@"<n>(?:\s*,\s*<n>)+", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex NumberListRegex();

    // A whole segment that is a hex hash or ObjectId, a random token (16+ letters with 3+ digits), or a base64url
    // token with both cases and digits (20+). Slugs (lowercase words and numbers joined by dashes) aren't tokens.
    [GeneratedRegex(@"^(?:(?=[0-9a-fA-F]*\d)(?=[0-9a-fA-F]*[a-fA-F])[0-9a-fA-F]{8,}|(?=(?:[A-Za-z]*\d){3})(?=[0-9]*[A-Za-z])[A-Za-z0-9]{16,}|(?=.*\d)(?=.*[a-z])(?=.*[A-Z])[A-Za-z0-9_\-=]{20,})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 250)]
    private static partial Regex TokenSegmentRegex();

    [GeneratedRegex(@"([\-_.])", RegexOptions.CultureInvariant)]
    private static partial Regex SegmentPartRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
