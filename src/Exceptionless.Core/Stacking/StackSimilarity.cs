using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.DateTimeExtensions;

namespace Exceptionless.Core.Stacking;

/// <summary>Why two stacks look like the same problem, in words people can check, and how sure that is from 0 to 1.</summary>
public sealed record StackMatch(double Score, IReadOnlyList<string> Reasons);

/// <summary>
/// Finds stacks that are probably one problem although their signatures differ: a method was renamed or moved, a library
/// wraps the error differently, or one failure reaches many places. Only compares what the stacks already hold, so it reads
/// no events.
/// </summary>
public sealed partial class StackSimilarity
{
    /// <summary>
    /// Bugs in code: their message names the kind of mistake, not the mistake ("Object reference not set to an instance of an
    /// object"), so the same message in two places is two problems.
    /// </summary>
    private static readonly FrozenSet<string> _codeErrorTypes = new[]
    {
        "NullReferenceException", "ArgumentNullException", "ArgumentException", "ArgumentOutOfRangeException", "IndexOutOfRangeException",
        "InvalidCastException", "KeyNotFoundException", "DivideByZeroException", "FormatException", "ObjectDisposedException", "TaskCanceledException",
        "OperationCanceledException", "TypeError", "ReferenceError", "RangeError", "SyntaxError", "AttributeError", "KeyError", "IndexError", "NameError",
        "ZeroDivisionError", "AssertionError", "NullPointerException", "ClassCastException", "ArrayIndexOutOfBoundsException", "IllegalArgumentException",
        "IllegalStateException", "NoSuchElementException", "ConcurrentModificationException", "NoMethodError", "ArgumentError"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Method names that say nothing about what they do.</summary>
    private static readonly FrozenSet<string> _commonMethodNames = new[]
    {
        "anonymous", "call", "create", "delete", "execute", "get", "handle", "index", "init", "invoke", "load", "main", "next", "post", "process", "put",
        "render", "run", "save", "send", "start", "update"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> _stopWords = new[]
    {
        "a", "an", "and", "at", "be", "by", "for", "from", "has", "in", "is", "it", "of", "on", "or", "s", "that", "the", "this", "to", "was", "were", "with"
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>What the signature is made of besides codes and rules. Two stacks with a different code were separated on purpose.</summary>
    private static readonly FrozenSet<string> _descriptiveKeys = new[]
    {
        "ExceptionType", "AggregateType", "Method", "Message", "Component", "TraceShape", "StackTrace", "Type", "Source", "Level",
        Stack.KnownSignatureInfoKeys.TitleBeforeMerge, Stack.KnownSignatureInfoKeys.MessageBeforeMerge
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>A message needs this many telling words before two of them are compared.</summary>
    private const int MinimumWords = 3;
    private const int MinimumLogWords = 4;
    private const double SimilarMessage = 0.7;
    private const double SimilarName = 0.5;
    private static readonly TimeSpan _handoverOverlap = TimeSpan.FromHours(1);
    private static readonly TimeSpan _handoverGap = TimeSpan.FromDays(3);
    private const int MinimumHandoverOccurrences = 3;

    private readonly string? _errorType;
    private readonly bool _isCodeError;
    private readonly string? _method;
    private readonly string? _class;
    private readonly string? _methodName;
    private readonly FrozenSet<string> _methodWords;
    private readonly FrozenSet<string> _words;

    public StackSimilarity(Stack stack)
    {
        Stack = stack;
        _errorType = GetValue("ExceptionType");
        _method = NormalizeMethod(GetValue("Method"));
        (_class, _methodName) = SplitMethod(_method);
        _methodWords = _methodName is null ? [] : NameWordRegex().Matches(_methodName).Select(m => m.Value.ToLowerInvariant()).Where(w => w is not "async").ToFrozenSet(StringComparer.Ordinal);
        string? message = GetValue("Message") ?? MessageParameterizer.Parameterize(stack.Title, StackingVersions.Latest);
        _words = message is null ? [] : WordRegex().Matches(PlaceholderRegex().Replace(message, " ")).Select(m => m.Value.ToLowerInvariant()).Where(w => !_stopWords.Contains(w)).ToFrozenSet(StringComparer.Ordinal);
        _isCodeError = _errorType is not null && (_codeErrorTypes.Contains(_errorType.TypeName()) || (message is not null && CodeErrorMessageRegex().IsMatch(message)));
    }

    public Stack Stack { get; }

    /// <summary>Null when the stacks don't look like the same problem.</summary>
    public StackMatch? Compare(StackSimilarity other)
    {
        if (!String.Equals(Stack.Type, other.Stack.Type, StringComparison.OrdinalIgnoreCase) || HasDifferentCode(other))
            return null;

        if (String.Equals(Stack.Type, Stack.KnownTypes.Error, StringComparison.OrdinalIgnoreCase))
            return CompareErrors(other);

        return String.Equals(Stack.Type, Stack.KnownTypes.Log, StringComparison.OrdinalIgnoreCase) ? CompareLogs(other) : null;
    }

    private StackMatch? CompareErrors(StackSimilarity other)
    {
        if (_errorType is null || other._errorType is null)
            return null;

        var reasons = new List<string>(4);
        bool isSameType = String.Equals(_errorType, other._errorType, StringComparison.Ordinal);
        bool isSameTypeName = isSameType || String.Equals(_errorType.TypeName(), other._errorType.TypeName(), StringComparison.Ordinal);
        if (isSameType)
            reasons.Add($"Same exception type: {_errorType.TypeName()}");
        else if (isSameTypeName)
            reasons.Add($"Same exception type from another namespace: {_errorType.TypeName()}");
        else
            reasons.Add($"Different exception types: {_errorType.TypeName()} and {other._errorType.TypeName()}");

        double messageSimilarity = GetMessageSimilarity(other);
        bool isSameMessage = messageSimilarity >= SimilarMessage;
        if (isSameMessage)
            reasons.Add(messageSimilarity < 1 ? "Nearly the same message" : String.Equals(Stack.Title, other.Stack.Title, StringComparison.Ordinal) ? "Same message" : "Same message, apart from its values");

        bool isSameMethod = _method is not null && String.Equals(_method, other._method, StringComparison.Ordinal);
        string? methodChange = isSameMethod ? null : GetMethodChange(other);
        if (isSameMethod)
            reasons.Add("Same method");
        else if (methodChange is not null)
            reasons.Add(methodChange);

        bool isHandover = IsHandover(Stack, other.Stack) || IsHandover(other.Stack, Stack);
        if (isHandover)
            reasons.Add("One started when the other stopped");

        // None of the code is the app's, so the signatures have the message too: one library method reports many problems.
        if (isSameMethod && GetValue("Message") is not null && other.GetValue("Message") is not null && !HasMessageOf(other) && !other.HasMessageOf(this))
            return null;

        bool saysWhatFailed = isSameMessage && !_isCodeError && !other._isCodeError;
        double? score = (isSameTypeName, isSameMethod, methodChange is not null) switch
        {
            (true, true, _) => 0.95,
            (true, _, true) when isSameMessage => isHandover ? 0.95 : 0.9,
            (true, _, true) when isHandover => 0.8,
            (true, _, _) when saysWhatFailed => isHandover ? 0.85 : 0.7,
            (false, true, _) when saysWhatFailed => 0.8,
            _ => null
        };

        return score is null ? null : new StackMatch(score.Value, reasons);
    }

    private StackMatch? CompareLogs(StackSimilarity other)
    {
        if (!String.Equals(GetValue("Source"), other.GetValue("Source"), StringComparison.Ordinal))
            return null;

        // An error is another problem than an info message with the same words.
        if (GetValue("Level") is { } level && other.GetValue("Level") is { } otherLevel && !String.Equals(level, otherLevel, StringComparison.Ordinal))
            return null;

        // A stack for a whole source isn't one kind of message.
        if (GetValue("Message") is null || other.GetValue("Message") is null)
            return null;

        // A logger's messages come from a few templates, so two of one template have the same words in the same places.
        string[] words = GetValue("Message")!.Split(' ');
        string[] others = other.GetValue("Message")!.Split(' ');
        if (words.Length != others.Length || words.Length < MinimumLogWords)
            return null;

        int different = words.Where((word, index) => !String.Equals(word, others[index], StringComparison.Ordinal)).Count();
        if (different > Math.Max(1, words.Length / 4))
            return null;

        return new StackMatch(0.9 - 0.2 * different / words.Length, ["Same log source", different == 0 ? "Same message" : different == 1 ? "Only one word is different" : $"Only {different} words are different"]);
    }

    private string? GetValue(string key) => Stack.SignatureInfo.TryGetValue(key, out string? value) && !String.IsNullOrEmpty(value) ? value : null;

    private bool HasDifferentCode(StackSimilarity other)
        => Stack.SignatureInfo.Any(s => !_descriptiveKeys.Contains(s.Key) && (!other.Stack.SignatureInfo.TryGetValue(s.Key, out string? value) || !String.Equals(value, s.Value, StringComparison.Ordinal)))
            || other.Stack.SignatureInfo.Any(s => !_descriptiveKeys.Contains(s.Key) && !Stack.SignatureInfo.ContainsKey(s.Key));

    /// <summary>The share of words the messages have in common, or 0 when one has too few to tell.</summary>
    private double GetMessageSimilarity(StackSimilarity other)
        => _words.Count < MinimumWords || other._words.Count < MinimumWords ? 0 : GetOverlap(_words, other._words);

    /// <summary>True when this message has nearly all the words of the other one, such as a logger's line around the error's.</summary>
    private bool HasMessageOf(StackSimilarity other)
        => other._words.Count >= MinimumWords && other._words.Count(_words.Contains) >= SimilarMessage * other._words.Count;

    private string? GetMethodChange(StackSimilarity other)
    {
        if (_methodName is null || other._methodName is null)
            return null;

        if (String.Equals(_methodName, other._methodName, StringComparison.Ordinal))
        {
            if (_commonMethodNames.Contains(_methodName))
                return null;

            string place = GetShortClass(_class);
            string otherPlace = GetShortClass(other._class);
            return String.Equals(place, otherPlace, StringComparison.Ordinal)
                ? $"Same method name: {_methodName}, in {_class} and {other._class}"
                : $"Same method name: {_methodName}, in {place} and {otherPlace}";
        }

        return String.Equals(_class, other._class, StringComparison.Ordinal) && GetOverlap(_methodWords, other._methodWords) >= SimilarName
            ? $"{_methodName} and {other._methodName} are in the same class"
            : null;
    }

    /// <summary>A rename or a new version ends one stack and starts another.</summary>
    private static bool IsHandover(Stack earlier, Stack later)
        => earlier.TotalOccurrences >= MinimumHandoverOccurrences
            && later.FirstOccurrence.IsAfter(earlier.LastOccurrence.Subtract(_handoverOverlap))
            && later.FirstOccurrence.IsBefore(earlier.LastOccurrence.Add(_handoverGap));

    private static double GetOverlap(FrozenSet<string> words, FrozenSet<string> others)
    {
        int shared = words.Count(others.Contains);
        int total = words.Count + others.Count - shared;
        return total == 0 ? 0 : (double)shared / total;
    }

    private static string GetShortClass(string? name)
        => String.IsNullOrEmpty(name) ? "another place" : name[((name.Contains('/') ? name.LastIndexOf('/') : name.LastIndexOfAny(['.', '\\'])) + 1)..];

    /// <summary>Without the parameters and generic arguments that stacks from before platform-aware stacking have.</summary>
    private static string? NormalizeMethod(string? method)
    {
        if (String.IsNullOrWhiteSpace(method))
            return null;

        method = ParametersRegex().Replace(method.Trim(), String.Empty);
        return method.Length == 0 ? null : method.Replace('+', '.');
    }

    private static (string? Class, string? Name) SplitMethod(string? method)
    {
        if (method is null)
            return (null, null);

        int separator = method.LastIndexOfAny(['.', ':', '#']);
        if (separator <= 0 || separator == method.Length - 1)
            return (null, method);

        // The code only had a file name to go by.
        return FileNameRegex().IsMatch(method)
            ? (method, null)
            : (method[..separator], method[(separator + 1)..]);
    }

    [GeneratedRegex(@"(\[[^\[\]]*\])?\([^()]*\)$")]
    private static partial Regex ParametersRegex();

    /// <summary>Go and Rust report every bug as a panic, so the message has to say it's one.</summary>
    [GeneratedRegex("runtime error: |index out of bounds: |on an? `(None|Err)` value")]
    private static partial Regex CodeErrorMessageRegex();

    [GeneratedRegex("<[a-z]+>")]
    private static partial Regex PlaceholderRegex();

    /// <summary>A script's path. Go writes its functions much like one: <c>acme/orders.Place</c>.</summary>
    [GeneratedRegex(@"/[^/:]+\.([cm]?[jt]sx?|vue|svelte|py|rb|php|dart|exs?|rs)$")]
    private static partial Regex FileNameRegex();

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+|\p{N}+")]
    private static partial Regex NameWordRegex();
}
