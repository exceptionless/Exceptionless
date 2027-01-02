namespace Exceptionless.Core.Stacking;

/// <summary>
/// Shortens a source file path to the part that stays the same across machines and deployments.
/// </summary>
public static class SourcePaths
{
    /// <summary>
    /// The last <paramref name="segments"/> path segments, with forward slashes, without a URL scheme, drive letter,
    /// query string, or purely numeric (release) directories: <c>/srv/releases/12/shop/users.py</c> becomes
    /// <c>shop/users.py</c>.
    /// </summary>
    public static string? LastSegments(string? fileName, int segments = 2)
    {
        if (String.IsNullOrWhiteSpace(fileName))
            return null;

        string path = fileName.Trim().Replace('\\', '/');
        int queryIndex = path.IndexOfAny(['?', '#']);
        if (queryIndex > 0)
            path = path[..queryIndex];

        int schemeIndex = path.IndexOf("://", StringComparison.Ordinal);
        if (schemeIndex > 0 && schemeIndex < 32)
            path = path[(schemeIndex + 3)..];
        else if (path.Length > 2 && path[1] == ':' && Char.IsLetter(path[0]))
            path = path[2..];

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(segments);
        for (int index = parts.Length - 1; index >= 0 && kept.Count < segments; index--)
        {
            string part = parts[index];
            if (part is "." or ".." || index < parts.Length - 1 && part.All(Char.IsAsciiDigit))
                continue;

            kept.Insert(0, part);
        }

        return kept.Count == 0 ? null : String.Join('/', kept);
    }
}
