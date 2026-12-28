using System.Collections.Frozen;

namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// A wildcard pattern that must match the whole value: <c>*</c> matches any run of characters and <c>?</c> matches
/// one. In path globs, <c>*</c> and <c>?</c> stay within one path segment and <c>**</c> crosses segments.
/// </summary>
/// <remarks>
/// Literal, prefix, suffix and contains patterns compare strings directly. Other patterns are matched by simulating
/// every position in the pattern at once, so matching takes time in proportion to the value's length times the
/// pattern's and never backtracks.
/// </remarks>
public sealed class Glob
{
    /// <summary>Values are matched up to this length.</summary>
    public const int MaximumValueLength = StackingPlatform.MaximumLineLength;

    private readonly Token[] _tokens;
    private Token[]? _reversed;
    private readonly bool _ignoreCase;
    private readonly Shape _shape;
    private readonly string _literal = String.Empty;

    public Glob(string pattern, bool pathSeparators = false, bool ignoreCase = false)
    {
        Pattern = pattern;
        _ignoreCase = ignoreCase;

        var tokens = new List<Token>(pattern.Length);
        for (int index = 0; index < pattern.Length; index++)
        {
            char c = pattern[index];
            if (c == '*')
            {
                bool doubleStar = index + 1 < pattern.Length && pattern[index + 1] == '*';
                if (doubleStar)
                    index++;

                var kind = doubleStar || !pathSeparators ? TokenKind.Star : TokenKind.SegmentStar;

                // Consecutive stars match the same values as the widest of them.
                if (tokens.Count > 0 && tokens[^1].Kind is TokenKind.Star or TokenKind.SegmentStar)
                {
                    if (kind == TokenKind.Star)
                        tokens[^1] = new Token(TokenKind.Star, default);

                    continue;
                }

                tokens.Add(new Token(kind, default));
            }
            else if (c == '?')
            {
                tokens.Add(new Token(pathSeparators ? TokenKind.SegmentChar : TokenKind.AnyChar, default));
            }
            else
            {
                tokens.Add(new Token(TokenKind.Literal, ignoreCase ? Char.ToUpperInvariant(c) : c));
            }
        }

        _tokens = tokens.ToArray();
        _shape = GetShape(_tokens, out int start, out int end);
        if (_shape is not Shape.Pattern and not Shape.Any)
            _literal = new string(_tokens[start..end].Select(t => t.Value).ToArray());
    }

    public string Pattern { get; }

    /// <summary>True when the pattern has no wildcards.</summary>
    public bool IsLiteral => _shape == Shape.Exact;

    public bool IsMatch(ReadOnlySpan<char> value)
    {
        if (value.Length > MaximumValueLength)
            value = value[..MaximumValueLength];

        // Comparing strings directly takes far less than one step for each character.
        if (_shape != Shape.Pattern)
            StackingRuleWork.Add(8 + value.Length / 16);

        var comparison = _ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return _shape switch
        {
            Shape.Any => true,
            Shape.Exact => value.Equals(_literal, comparison),
            Shape.Prefix => value.StartsWith(_literal, comparison),
            Shape.Suffix => value.EndsWith(_literal, comparison),
            Shape.Contains => value.Contains(_literal, comparison),
            _ => Run(_tokens, value, _ignoreCase, reverse: false, accepts: default)
        };
    }

    /// <summary>
    /// Whether the pattern matches the value or any of its parents: the parts of it that end at a separator. Reads the
    /// value once, however many parts it has.
    /// </summary>
    public bool IsMatchOrParent(ReadOnlySpan<char> value, char separator)
    {
        if (IsMatch(value))
            return true;

        // These match the whole value whenever they match the start of it.
        if (_shape is Shape.Any or Shape.Prefix or Shape.Contains)
            return false;

        if (value.Length > MaximumValueLength)
            value = value[..MaximumValueLength];

        Span<bool> accepts = value.Length < 1024 ? stackalloc bool[value.Length + 1] : new bool[value.Length + 1];
        MatchPrefixes(value, accepts);
        for (int index = 0; index < value.Length; index++)
        {
            if (accepts[index] && value[index] == separator)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Sets <c>accepts[i]</c> when the pattern matches <c>value[..i]</c>. <paramref name="accepts"/> is one longer than the value.
    /// </summary>
    public void MatchPrefixes(ReadOnlySpan<char> value, Span<bool> accepts) => Run(_tokens, value, _ignoreCase, reverse: false, accepts);

    /// <summary>
    /// Sets <c>accepts[i]</c> when the pattern matches <c>value[i..]</c>. <paramref name="accepts"/> is one longer than the value.
    /// </summary>
    public void MatchSuffixes(ReadOnlySpan<char> value, Span<bool> accepts)
    {
        _reversed ??= _tokens.Reverse().ToArray();
        Run(_reversed, value, _ignoreCase, reverse: true, accepts);
    }

    /// <summary>The literal character the pattern starts with, if it starts with one.</summary>
    public char? FirstLiteral => _tokens.Length > 0 && _tokens[0].Kind == TokenKind.Literal ? _tokens[0].Value : null;

    private static bool Run(ReadOnlySpan<Token> tokens, ReadOnlySpan<char> value, bool ignoreCase, bool reverse, Span<bool> accepts)
    {
        int count = tokens.Length;
        int length = value.Length;
        Span<bool> current = count < 512 ? stackalloc bool[count + 1] : new bool[count + 1];
        Span<bool> next = count < 512 ? stackalloc bool[count + 1] : new bool[count + 1];
        current[0] = true;
        AddEmptyMatches(tokens, current);

        bool record = !accepts.IsEmpty;
        if (record)
        {
            accepts.Clear();
            accepts[reverse ? length : 0] = current[count];
        }

        for (int step = 0; step < length; step++)
        {
            char raw = value[reverse ? length - 1 - step : step];
            char c = ignoreCase ? Char.ToUpperInvariant(raw) : raw;
            next.Clear();
            bool any = false;
            for (int state = 0; state < count; state++)
            {
                if (!current[state])
                    continue;

                var token = tokens[state];
                switch (token.Kind)
                {
                    case TokenKind.Literal when token.Value == c:
                    case TokenKind.AnyChar:
                    case TokenKind.SegmentChar when c is not '/':
                        next[state + 1] = any = true;
                        break;
                    case TokenKind.Star:
                    case TokenKind.SegmentStar when c is not '/':
                        next[state] = any = true;
                        break;
                }
            }

            if (!any)
            {
                StackingRuleWork.Add((step + 1L) * count);
                return false;
            }

            AddEmptyMatches(tokens, next);
            var swap = current;
            current = next;
            next = swap;

            if (record)
                accepts[reverse ? length - 1 - step : step + 1] = current[count];
        }

        StackingRuleWork.Add((long)length * count);
        return current[count];
    }

    private static void AddEmptyMatches(ReadOnlySpan<Token> tokens, Span<bool> states)
    {
        for (int state = 0; state < tokens.Length; state++)
        {
            if (states[state] && tokens[state].Kind is TokenKind.Star or TokenKind.SegmentStar)
                states[state + 1] = true;
        }
    }

    private static Shape GetShape(Token[] tokens, out int start, out int end)
    {
        start = 0;
        end = tokens.Length;
        if (tokens.Length == 1 && tokens[0].Kind == TokenKind.Star)
            return Shape.Any;

        bool leadingStar = tokens.Length > 0 && tokens[0].Kind == TokenKind.Star;
        bool trailingStar = tokens.Length > 1 && tokens[^1].Kind == TokenKind.Star;
        if (leadingStar)
            start = 1;
        if (trailingStar)
            end = tokens.Length - 1;

        for (int index = start; index < end; index++)
        {
            if (tokens[index].Kind != TokenKind.Literal)
                return Shape.Pattern;
        }

        return (leadingStar, trailingStar) switch
        {
            (false, false) => Shape.Exact,
            (false, true) => Shape.Prefix,
            (true, false) => Shape.Suffix,
            _ => Shape.Contains
        };
    }

    private enum Shape
    {
        Pattern,
        Any,
        Exact,
        Prefix,
        Suffix,
        Contains
    }

    private enum TokenKind
    {
        Literal,
        AnyChar,
        SegmentChar,
        Star,
        SegmentStar
    }

    private readonly record struct Token(TokenKind Kind, char Value);
}

/// <summary>
/// Comma-separated alternatives; a value matches when any of them does. A missing or empty value only matches an empty
/// alternative (<c>""</c>), so <c>*</c> never matches a frame without a file or name.
/// </summary>
public sealed class GlobSet
{
    private readonly FrozenSet<string> _exact;
    private readonly Glob[] _patterns;

    public GlobSet(IReadOnlyList<string> values, bool pathSeparators = false, bool ignoreCase = false)
    {
        Values = values;
        MatchesMissing = values.Any(v => v.Length == 0);
        var globs = values.Where(v => v.Length > 0).Select(v => new Glob(v, pathSeparators, ignoreCase)).ToList();
        _exact = globs.Where(g => g.IsLiteral).Select(g => g.Pattern).ToFrozenSet(ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        _patterns = globs.Where(g => !g.IsLiteral).ToArray();
    }

    public IReadOnlyList<string> Values { get; }

    /// <summary>True when an empty alternative matches a missing value.</summary>
    public bool MatchesMissing { get; }

    public bool IsMatch(string? value)
    {
        if (String.IsNullOrEmpty(value))
            return MatchesMissing;

        if (_exact.Count > 0 && _exact.Contains(value))
            return true;

        foreach (var pattern in _patterns)
        {
            if (pattern.IsMatch(value))
                return true;
        }

        return false;
    }
}

/// <summary>
/// Matches a frame's namespace (package, module) and everything under it: <c>Acme.Orders</c> matches
/// <c>Acme.Orders</c> and <c>Acme.Orders.Api</c>, but not <c>Acme.OrdersLegacy</c>. Wildcards match a namespace or any
/// of its parents, so <c>*</c> matches every frame that has a namespace.
/// </summary>
public sealed class NamespaceMatcher
{
    private readonly FrozenSet<string> _exact;
    private readonly int _longestExact;
    private readonly Glob[] _patterns;

    public NamespaceMatcher(IReadOnlyList<string> values)
    {
        Values = values;
        MatchesMissing = values.Any(v => v.Length == 0);
        var globs = values.Where(v => v.Length > 0).Select(v => new Glob(v)).ToList();
        _exact = globs.Where(g => g.IsLiteral).Select(g => g.Pattern).ToFrozenSet(StringComparer.Ordinal);
        _longestExact = _exact.Count > 0 ? _exact.Max(e => e.Length) : 0;
        _patterns = globs.Where(g => !g.IsLiteral).ToArray();
    }

    public IReadOnlyList<string> Values { get; }

    public bool MatchesMissing { get; }

    public bool IsMatch(string? @namespace, char separator)
    {
        if (String.IsNullOrEmpty(@namespace))
            return MatchesMissing;

        var span = @namespace.AsSpan();
        foreach (var pattern in _patterns)
        {
            if (pattern.IsMatchOrParent(span, separator))
                return true;
        }

        if (_exact.Count == 0)
            return false;

        var lookup = _exact.GetAlternateLookup<ReadOnlySpan<char>>();
        int end = 0;
        while (end <= span.Length)
        {
            int next = span[end..].IndexOf(separator);
            end = next < 0 ? span.Length : end + next;
            if (end > _longestExact)
                return false;

            if (lookup.Contains(span[..end]))
                return true;

            end++;
        }

        return false;
    }
}

/// <summary>
/// A message glob that ignores case and may capture a code with <c>{code}</c>, such as
/// <c>*Minified React error #{code}*</c>. A code is a whole word of letters, digits and <c>_ $ . : -</c> that ends at
/// the character after <c>{code}</c> in the pattern.
/// </summary>
public sealed class MessageGlob
{
    public const string CodeToken = "{code}";

    private readonly Glob? _whole;
    private readonly Glob? _before;
    private readonly Glob? _after;
    private readonly char? _stop;
    private readonly bool _needsBoundary;

    public MessageGlob(string pattern)
    {
        Pattern = pattern;
        int code = pattern.IndexOf(CodeToken, StringComparison.OrdinalIgnoreCase);
        if (code < 0)
        {
            _whole = new Glob(pattern, ignoreCase: true);
            return;
        }

        _before = new Glob(pattern[..code], ignoreCase: true);
        _after = new Glob(pattern[(code + CodeToken.Length)..], ignoreCase: true);
        _stop = _after.FirstLiteral;

        // After literal text ("ORA-{code}", "status:{code}") the code starts right there; after a wildcard, or at the
        // start, it must start a word so "*#{code}" doesn't capture the end of another word.
        _needsBoundary = code == 0 || pattern[code - 1] is '*' or '?';
    }

    public string Pattern { get; }

    public bool HasCode => _whole is null;

    /// <summary>
    /// Matches the message and returns the first code that passes the filter. Without <c>{code}</c>, returns an empty code on a match.
    /// </summary>
    public string? Match(string? message, GlobSet? codeFilter)
    {
        // Like the other matchers, only "" matches a missing message.
        if (message is null)
            return Pattern.Length == 0 ? String.Empty : null;

        var value = message.AsSpan();
        if (value.Length > Glob.MaximumValueLength)
            value = value[..Glob.MaximumValueLength];

        if (_whole is not null)
            return _whole.IsMatch(value) ? String.Empty : null;

        int length = value.Length;
        bool[]? rented = null;
        Span<bool> before = length < 1024 ? stackalloc bool[length + 1] : (rented = new bool[(length + 1) * 2]).AsSpan(0, length + 1);
        Span<bool> after = length < 1024 ? stackalloc bool[length + 1] : rented.AsSpan(length + 1, length + 1);
        _before!.MatchPrefixes(value, before);
        _after!.MatchSuffixes(value, after);

        int wordEnd = 0;
        for (int start = 0; start < length; start++)
        {
            if (!before[start] || _needsBoundary && start > 0 && IsCodeChar(value[start - 1]) || !IsCodeChar(value[start]) || IsStop(value[start]))
                continue;

            // Every start in the same word ends at the same place, so a long word is only read once.
            if (wordEnd <= start)
            {
                wordEnd = start;
                while (wordEnd < length && IsCodeChar(value[wordEnd]) && !IsStop(value[wordEnd]))
                    wordEnd++;

                StackingRuleWork.Add(wordEnd - start);
            }

            // A code doesn't end with punctuation: "503." at the end of a sentence is 503.
            int end = wordEnd;
            while (end - start > 1 && value[end - 1] is '.' or ':' or '-' && after[end - 1])
                end--;

            StackingRuleWork.Add(wordEnd - end + 1);
            if (!after[end])
                continue;

            StackingRuleWork.Add(end - start);
            string code = value[start..end].ToString();
            if (codeFilter is null || codeFilter.IsMatch(code))
                return code;
        }

        return null;
    }

    private bool IsStop(char c) => _stop is { } stop && Char.ToUpperInvariant(c) == stop;

    // Codes are words such as 23505, ENOENT, NG0100, ORA-00001 or jid=; quotes, brackets and spaces end them.
    private static bool IsCodeChar(char c) => Char.IsAsciiLetterOrDigit(c) || c is '_' or '$' or '.' or ':' or '-' or '?' or '!' or '=';
}
