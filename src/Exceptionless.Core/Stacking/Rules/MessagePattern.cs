using System.Text;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// A <c>parameterize</c> pattern: text with <c>*</c> where a message has a variable part. <c>*</c> stands for one
/// word, and stops at whitespace or at the character the pattern continues with: <c>tenant *</c> turns
/// "Quota exceeded for tenant acme-west" into "Quota exceeded for tenant &lt;param&gt;", and <c>order-*-failed</c> turns
/// "order-1234-failed" into "order-&lt;param&gt;-failed". Text matches ignoring case, anywhere in the message.
/// Matching never backtracks, so it takes time in proportion to the message's length times the pattern's.
/// </summary>
public sealed class MessagePattern
{
    public const string Placeholder = "<param>";

    private readonly string?[] _tokens;

    private MessagePattern(string?[] tokens) => _tokens = tokens;

    /// <summary>Parses a pattern; null tokens are wildcards. Returns an error for a pattern that can't match usefully.</summary>
    public static string? TryParse(string pattern, out MessagePattern? result)
    {
        result = null;
        if (pattern.Length >= 2 && pattern[0] == '"' && pattern[^1] == '"')
            pattern = pattern[1..^1];

        if (pattern.Length == 0)
            return "parameterize needs a pattern with * where the variable part is, such as parameterize \"tenant *\".";

        if (pattern.Length > StackingRuleParser.MaximumValueLength)
            return $"a pattern can be at most {StackingRuleParser.MaximumValueLength} characters.";

        var tokens = new List<string?>();
        var literal = new StringBuilder();
        foreach (char c in pattern)
        {
            if (c != '*')
            {
                literal.Append(c);
                continue;
            }

            if (literal.Length > 0)
            {
                tokens.Add(literal.ToString());
                literal.Clear();
            }

            // "**" is the same as "*".
            if (tokens.Count == 0 || tokens[^1] is not null)
                tokens.Add(null);
        }

        if (literal.Length > 0)
            tokens.Add(literal.ToString());

        if (!tokens.Contains(null))
            return $"'{pattern}' has no *. Put * where the variable part is, such as parameterize \"tenant *\".";

        if (tokens.All(t => t is null || String.IsNullOrWhiteSpace(t)))
            return $"'{pattern}' needs some text around the *, or it would replace every word.";

        result = new MessagePattern([.. tokens]);
        return null;
    }

    /// <summary>Replaces each wildcard's text with <see cref="Placeholder"/> wherever the pattern matches.</summary>
    public string Replace(string message)
    {
        StackingRuleWork.Add(message.Length);
        StringBuilder? builder = null;
        var spans = new List<(int Start, int End)>(_tokens.Length);
        int copied = 0;
        int start = 0;
        while (start < message.Length)
        {
            // What an earlier rule put in isn't part of the message.
            if (message.AsSpan(start).StartsWith(Placeholder, StringComparison.Ordinal))
            {
                start += Placeholder.Length;
                continue;
            }

            int end = Match(message, start, spans);
            if (end < 0)
            {
                start++;
                continue;
            }

            builder ??= new StringBuilder(message.Length);
            builder.Append(message, copied, start - copied);
            int position = start;
            foreach (var (spanStart, spanEnd) in spans)
            {
                builder.Append(message, position, spanStart - position).Append(Placeholder);
                position = spanEnd;
            }

            builder.Append(message, position, end - position);
            copied = start = end;
        }

        if (builder is null)
            return message;

        builder.Append(message, copied, message.Length - copied);
        return builder.ToString();
    }

    /// <summary>The end of a match starting at <paramref name="start"/>, or -1.</summary>
    private int Match(string message, int start, List<(int Start, int End)> spans)
    {
        spans.Clear();

        // "id *" doesn't match the end of "paid 5".
        if (_tokens[0] is { } first && Char.IsLetterOrDigit(first[0]) && start > 0 && Char.IsLetterOrDigit(message[start - 1]))
            return -1;

        // A leading wildcard is a whole word, so it starts at the beginning of one.
        if (_tokens[0] is null && start > 0 && !Char.IsWhiteSpace(message[start - 1]))
            return -1;

        int position = start;
        for (int index = 0; index < _tokens.Length; index++)
        {
            string? token = _tokens[index];
            if (token is not null)
            {
                if (!message.AsSpan(position).StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    return -1;

                position += token.Length;
                continue;
            }

            string? next = index + 1 < _tokens.Length ? _tokens[index + 1] : null;
            int end = position;
            while (end < message.Length && !Char.IsWhiteSpace(message[end]) && (next is null || Char.ToLowerInvariant(message[end]) != Char.ToLowerInvariant(next[0])))
                end++;

            StackingRuleWork.Add(end - position);
            if (end == position)
                return -1;

            spans.Add((position, end));
            position = end;
        }

        return position;
    }
}
