using System.Text;
using Exceptionless.Core.Extensions;

namespace Exceptionless.Core.Stacking.Rules;

public enum FrameKind
{
    App,
    Library
}

public enum StackingRuleAction
{
    /// <summary>Matching frames are the app's own code, so the stack can be grouped by them.</summary>
    App,

    /// <summary>Matching frames are library code, used only when an error has no frame in the app's own code.</summary>
    Library,

    /// <summary>Errors of these types only wrap the real error; the stack takes its type from the error inside.</summary>
    Unwrap,

    /// <summary>
    /// Errors of these types are too general to name the problem (a refused connection, a transport error); the stack
    /// takes its type, and its location when no frame is the app's own, from the error that wraps them.
    /// </summary>
    UseWrapper,

    /// <summary>Errors of these types say nothing beyond their message, so they also stack by it.</summary>
    IncludeMessage,

    /// <summary>Adds a code that tells errors of one type apart to the signature.</summary>
    Code,

    /// <summary>Replaces the message the signature uses.</summary>
    Message,

    /// <summary>Stacks an error with no frame in the app's own code by the UI component it happened in.</summary>
    Component,

    /// <summary>Puts every matching error in one stack per key.</summary>
    Group,

    /// <summary>Adds a key to the usual signature, so matching errors get stacks of their own.</summary>
    Split,

    /// <summary>Replaces the variable words in messages, so messages that differ only by them stack together.</summary>
    Parameterize
}

/// <summary>
/// One stacking rule: <c>matchers -> action</c>. A rule applies when every matcher on its line matches; a matcher
/// with comma-separated values matches when any value does.
/// </summary>
public sealed class StackingRule
{
    /// <summary>
    /// <c>platform/set:name</c> for a built-in rule, from the <c># id name</c> line above it, which stays the same when
    /// the rule changes; or <c>custom:line</c> for a project's own rule.
    /// </summary>
    public required string Id
    {
        get;
        init
        {
            field = value;
            IsProjectRule = value.StartsWith(ProjectStackingRules.IdPrefix, StringComparison.Ordinal);
        }
    }

    /// <summary>True for a project's own rule, false for a built-in one or one that stands for a setting.</summary>
    public bool IsProjectRule { get; private init; }

    /// <summary>
    /// For a built-in rule, a hash of its text, which changes whenever the rule does. A project saves
    /// <c>id@revision</c> when it turns the rule off or overrides it, so it can be told the rule changed since.
    /// </summary>
    public string? Revision { get; init; }

    /// <summary>The rule as written, with its whitespace normalized.</summary>
    public required string Text { get; init; }

    /// <summary>The comment lines right above the rule.</summary>
    public string? Comment { get; init; }

    /// <summary>
    /// The built-in rule this rule replaces, as <c>id</c> or <c>id@revision</c>, from an <c># overrides</c> line right
    /// above it. The built-in rule stops applying, and the project is told when it changes.
    /// </summary>
    public string? Overrides { get; init; }

    public required StackingRuleAction Action { get; init; }

    /// <summary>The code's signature key, the message template, the group key or the parameterize pattern.</summary>
    public string? Argument { get; init; }

    public GlobSet? Function { get; init; }
    public NamespaceMatcher? Namespace { get; init; }
    public GlobSet? Path { get; init; }
    public GlobSet? File { get; init; }
    public GlobSet? Type { get; init; }
    public IReadOnlyList<MessageGlob> Message { get; init; } = [];
    public IReadOnlyList<string> Properties { get; init; } = [];
    public GlobSet? Value { get; init; }
    public IReadOnlyList<string> Submissions { get; init; } = [];
    public string? Data { get; init; }
    public MessagePattern? ParameterizePattern { get; init; }

    public bool IsFrameRule => Action is StackingRuleAction.App or StackingRuleAction.Library;

    public FrameKind FrameKind => Action == StackingRuleAction.App ? FrameKind.App : FrameKind.Library;

    internal bool MatchesFrame(in FrameMatch frame)
    {
        StackingRuleWork.Start(this);
        if (Function is not null && !Function.IsMatch(frame.QualifiedName) && (frame.NormalizedName is null || !Function.IsMatch(frame.NormalizedName)))
            return false;

        if (Namespace is not null && !Namespace.IsMatch(frame.Namespace, frame.NamespaceSeparator))
            return false;

        if (Path is not null && !Path.IsMatch(frame.Path))
            return false;

        return File is null || File.IsMatch(frame.File);
    }

    /// <summary>Types match by their full name or by their name without its namespace.</summary>
    public bool MatchesType(string? type)
    {
        StackingRuleWork.Start(this);
        if (Type is null)
            return true;

        if (Type.IsMatch(type))
            return true;

        string? shortName = GetShortTypeName(type);
        return shortName is not null && Type.IsMatch(shortName);
    }

    public bool MatchesSubmission(string? submissionMethod)
        => Submissions.Count == 0 || submissionMethod is not null && Submissions.Contains(submissionMethod, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Matches the message against the rule's message matcher. Returns the captured code (empty without one), or null
    /// when the message doesn't match. A rule without a message matcher matches with an empty code.
    /// </summary>
    public string? MatchMessage(string? message)
    {
        StackingRuleWork.Start(this);
        if (Message.Count == 0)
            return String.Empty;

        foreach (var pattern in Message)
        {
            if (pattern.Match(message, pattern.HasCode ? Value : null) is { } code)
                return code;
        }

        return null;
    }

    private static readonly System.Buffers.SearchValues<char> _typeSeparators = System.Buffers.SearchValues.Create(".\\:/");

    private static string? GetShortTypeName(string? type)
    {
        if (String.IsNullOrEmpty(type))
            return null;

        int separator = type.AsSpan().LastIndexOfAny(_typeSeparators);
        return separator < 0 || separator == type.Length - 1 ? null : type[(separator + 1)..];
    }
}

/// <summary>What frame rules match against.</summary>
internal readonly ref struct FrameMatch
{
    public FrameMatch(string? qualifiedName, string? normalizedName, string? @namespace, char namespaceSeparator, string? fileName)
    {
        QualifiedName = qualifiedName;
        NormalizedName = normalizedName;
        Namespace = @namespace;
        NamespaceSeparator = namespaceSeparator;
        Path = fileName?.Replace('\\', '/');
        File = GetFileName(Path);
    }

    public string? QualifiedName { get; }
    public string? NormalizedName { get; }
    public string? Namespace { get; }
    public char NamespaceSeparator { get; }

    /// <summary>The file, with backslashes as forward slashes.</summary>
    public string? Path { get; }

    /// <summary>The last segment of the path, without a query string.</summary>
    public string? File { get; }

    private static string? GetFileName(string? path)
    {
        if (String.IsNullOrEmpty(path))
            return null;

        var name = path.AsSpan();
        int query = name.IndexOfAny('?', '#');
        if (query >= 0)
            name = name[..query];

        int slash = name.LastIndexOf('/');
        return slash >= 0 ? name[(slash + 1)..].ToString() : name.ToString();
    }
}

/// <summary>
/// Parses stacking rules, one per line: <c>matchers -> action</c>. Lines starting with <c>#</c> are comments.
/// </summary>
public static class StackingRuleParser
{
    public const int MaximumValueLength = 256;
    public const int MaximumKeyLength = 100;

    private static readonly Dictionary<string, StackingRuleAction> _actions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["app"] = StackingRuleAction.App,
        ["library"] = StackingRuleAction.Library,
        ["unwrap"] = StackingRuleAction.Unwrap,
        ["use-wrapper"] = StackingRuleAction.UseWrapper,
        ["include-message"] = StackingRuleAction.IncludeMessage,
        ["code"] = StackingRuleAction.Code,
        ["message"] = StackingRuleAction.Message,
        ["component"] = StackingRuleAction.Component,
        ["group"] = StackingRuleAction.Group,
        ["split"] = StackingRuleAction.Split,
        ["parameterize"] = StackingRuleAction.Parameterize
    };

    /// <summary>Signature keys the engine sets itself, which a code rule can't use.</summary>
    private static readonly HashSet<string> _reservedKeys = new(["ExceptionType", "AggregateType", "Method", "Message", "Component", "TraceShape", "Rule", StackingResult.TitleKey], StringComparer.OrdinalIgnoreCase);

    private static readonly string[] _frameFields = ["function", "namespace", "path", "file"];
    private static readonly string[] _errorFields = ["type", "message"];
    private static readonly string[] _fields = ["function", "namespace", "path", "file", "type", "message", "property", "value", "submission", "data"];

    /// <summary>A parsed line, with the line number it came from.</summary>
    public sealed record ParsedLine(int Line, StackingRule Rule);

    /// <summary>
    /// Parses every rule in the text. Each invalid line adds an error and is left out.
    /// </summary>
    /// <param name="text">The rules.</param>
    /// <param name="createId">
    /// Creates a rule's id from its line number, its normalized text and the name from the <c># id</c> line above it
    /// (only read for built-in rules, null otherwise).
    /// </param>
    /// <param name="errors">One message per invalid line, starting with <c>Line n:</c>.</param>
    /// <param name="isBuiltIn">
    /// Reads built-in rules: every rule needs an <c># id name</c> line above it and gets a revision.
    /// </param>
    public static List<ParsedLine> Parse(string? text, Func<int, string, string?, string> createId, List<string> errors, bool isBuiltIn = false)
    {
        var rules = new List<ParsedLine>();
        if (String.IsNullOrWhiteSpace(text))
            return rules;

        var comment = new StringBuilder();
        string? overrides = null;
        int overridesLine = 0;
        string? name = null;
        int nameLine = 0;
        int lineNumber = 0;

        void ReportUnused()
        {
            if (overrides is not null)
                errors.Add($"Line {overridesLine}: put '# {OverridesDirective} {overrides}' right above the rule that replaces it, with no blank line between them.");
            if (name is not null)
                errors.Add($"Line {nameLine}: put '# {IdDirective} {name}' right above its rule, with no blank line between them.");
        }

        foreach (string rawLine in text.Split('\n'))
        {
            lineNumber++;
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                ReportUnused();
                comment.Clear();
                overrides = null;
                name = null;
                continue;
            }

            if (line.StartsWith('#'))
            {
                if (TryParseOverrides(line, out string? overriddenId))
                {
                    if (overrides is not null)
                        errors.Add($"Line {lineNumber}: a rule can override only one built-in rule. Line {overridesLine} already names '{overrides}'.");
                    overrides = overriddenId;
                    overridesLine = lineNumber;
                    continue;
                }

                if (isBuiltIn && TryParseDirective(line, IdDirective, out string? declared))
                {
                    if (!IsValidName(declared!))
                        errors.Add($"Line {lineNumber}: '{declared}' isn't a valid rule id. Use lowercase letters, digits and dashes.");
                    else if (name is not null)
                        errors.Add($"Line {lineNumber}: the rule already has the id '{name}' from line {nameLine}.");
                    name = declared;
                    nameLine = lineNumber;
                    continue;
                }

                if (comment.Length > 0)
                    comment.Append(' ');
                comment.Append(line.TrimStart('#').Trim());
                continue;
            }

            string? error = TryParseLine(line, out var parsed);
            if (error is not null)
            {
                errors.Add($"Line {lineNumber}: {error}");
            }
            else
            {
                string normalized = parsed!.Text;
                if (isBuiltIn && name is null)
                    errors.Add($"Line {lineNumber}: add an '# {IdDirective} name' line above the rule. The name stays the same when the rule changes.");

                rules.Add(new ParsedLine(lineNumber, new StackingRule
                {
                    Id = createId(lineNumber, normalized, name),
                    Revision = isBuiltIn ? Hash(normalized) : null,
                    Text = normalized,
                    Comment = comment.Length > 0 ? comment.ToString() : null,
                    Overrides = overrides,
                    Action = parsed.Action,
                    Argument = parsed.Argument,
                    Function = parsed.Function,
                    Namespace = parsed.Namespace,
                    Path = parsed.Path,
                    File = parsed.File,
                    Type = parsed.Type,
                    Message = parsed.Message,
                    Properties = parsed.Properties,
                    Value = parsed.Value,
                    Submissions = parsed.Submissions,
                    Data = parsed.Data,
                    ParameterizePattern = parsed.ParameterizePattern
                }));
            }

            comment.Clear();
            overrides = null;
            name = null;
        }

        ReportUnused();
        return rules;
    }

    /// <summary>The comment line that names the built-in rule below it.</summary>
    public const string IdDirective = "id";

    /// <summary>A built-in rule's name: lowercase letters and digits, separated by single dashes.</summary>
    public static bool IsValidName(string name)
        => name.Length is > 0 and <= 64 && name[0] != '-' && name[^1] != '-' && !name.Contains("--", StringComparison.Ordinal)
            && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// Splits a saved reference to a built-in rule, <c>id</c> or <c>id@revision</c>, into its parts.
    /// </summary>
    public static (string Id, string? Revision) SplitReference(string reference)
    {
        int at = reference.LastIndexOf('@');
        return at > 0 ? (reference[..at], reference[(at + 1)..]) : (reference, null);
    }

    /// <summary>True for a revision as <see cref="Hash"/> writes it.</summary>
    public static bool IsValidRevision(string revision) => revision.Length == 8 && revision.All(Char.IsAsciiHexDigit);

    /// <summary>The comment line that marks the next rule as overriding a built-in rule.</summary>
    public const string OverridesDirective = "overrides";

    /// <summary>
    /// Reads <c># overrides &lt;id&gt;</c> or <c># overrides &lt;id&gt;@&lt;revision&gt;</c>, which links the next rule to
    /// the built-in rule it replaces.
    /// </summary>
    public static bool TryParseOverrides(string line, out string? id) => TryParseDirective(line, OverridesDirective, out id);

    /// <summary>Reads a <c># directive value</c> comment line, where the value is one word.</summary>
    private static bool TryParseDirective(string line, string directive, out string? id)
    {
        id = null;
        var text = line.AsSpan().TrimStart('#').Trim();
        if (!text.StartsWith(directive, StringComparison.OrdinalIgnoreCase))
            return false;

        var rest = text[directive.Length..];
        if (rest.IsEmpty || !Char.IsWhiteSpace(rest[0]))
            return false;

        rest = rest.Trim();
        if (rest.IsEmpty || rest.ContainsAny(' ', '\t'))
            return false;

        id = rest.ToString();
        return true;
    }

    /// <summary>
    /// Parses one rule line. Returns an error message, or null with the parsed rule (whose id is empty).
    /// </summary>
    public static string? TryParseLine(string line, out StackingRule? rule)
    {
        rule = null;
        if (CountUnescapedQuotes(line) % 2 != 0)
            return "a quoted value is missing its closing quote.";

        int arrow = IndexOfArrow(line);
        if (arrow < 0)
            return GetMissingArrowError(line);

        var tokens = Tokenize(line[..arrow]);
        string actionText = line[(arrow + 2)..].Trim();
        if (actionText.Length == 0)
            return "add an action after ->, such as 'library' or 'group <key>'.";

        int space = actionText.IndexOfAny([' ', '\t']);
        string actionName = space < 0 ? actionText : actionText[..space];
        string? argument = space < 0 ? null : Unquote(actionText[(space + 1)..].Trim());
        if (!_actions.TryGetValue(actionName, out var action))
            return $"'{actionName}' isn't an action. Use app, library, unwrap, use-wrapper, include-message, code, message, component, group, split or parameterize.";

        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string token in tokens)
        {
            int colon = token.IndexOf(':');
            if (colon <= 0)
                return $"'{token}' should look like field:value.";

            string field = token[..colon].ToLowerInvariant();
            if (Array.IndexOf(_fields, field) < 0)
                return $"'{field}' isn't a matcher. Use {String.Join(", ", _fields)}.";

            if (values.ContainsKey(field))
                return $"'{field}' appears more than once. Separate values with commas instead.";

            if (!TrySplitAlternatives(token[(colon + 1)..], out var alternatives))
                return $"'{field}:' has an empty value. Remove the extra comma, or write \"\" to match a missing value.";

            foreach (string alternative in alternatives)
            {
                if (alternative.Length > MaximumValueLength)
                    return $"a value can be at most {MaximumValueLength} characters.";
            }

            values[field] = alternatives;
        }

        string? validation = Validate(action, argument, values);
        if (validation is not null)
            return validation;

        IReadOnlyList<MessageGlob> message = values.TryGetValue("message", out var messages) ? messages.Select(m => new MessageGlob(m)).ToList() : [];
        bool hasCode = message.Any(m => m.HasCode);
        if (hasCode && action is not (StackingRuleAction.Code or StackingRuleAction.Message))
            return "{code} only works with the code and message actions.";

        if (values.ContainsKey("value") && !hasCode && !values.ContainsKey("property"))
            return "value: filters a code, so it needs {code} in message: or a property: to read the code from.";

        if (action == StackingRuleAction.Code && !hasCode && !values.ContainsKey("property"))
            return "the code action reads a code from a property: or from {code} in message:.";

        if (argument is not null && argument.Contains(MessageGlob.CodeToken, StringComparison.OrdinalIgnoreCase) && !hasCode)
            return "the message uses {code}, so message: needs {code} too.";

        MessagePattern? parameterize = null;
        if (action == StackingRuleAction.Parameterize)
        {
            string? patternError = MessagePattern.TryParse(argument ?? String.Empty, out parameterize);
            if (patternError is not null)
                return patternError;
        }

        rule = new StackingRule
        {
            Id = String.Empty,
            Text = Normalize(line),
            Action = action,
            Argument = argument,
            Function = values.TryGetValue("function", out var functions) ? new GlobSet(functions) : null,
            Namespace = values.TryGetValue("namespace", out var namespaces) ? new NamespaceMatcher(namespaces) : null,
            Path = values.TryGetValue("path", out var paths) ? new GlobSet(paths, pathSeparators: true) : null,
            File = values.TryGetValue("file", out var files) ? new GlobSet(files) : null,
            Type = values.TryGetValue("type", out var types) ? new GlobSet(types) : null,
            Message = message,
            Properties = values.TryGetValue("property", out var properties) ? properties : [],
            Value = values.TryGetValue("value", out var codes) ? new GlobSet(codes) : null,
            Submissions = values.TryGetValue("submission", out var submissions) ? submissions : [],
            Data = values.TryGetValue("data", out var data) ? data[0] : null,
            ParameterizePattern = parameterize
        };

        return null;
    }

    private static string? Validate(StackingRuleAction action, string? argument, Dictionary<string, List<string>> values)
    {
        string name = action switch
        {
            StackingRuleAction.IncludeMessage => "include-message",
            StackingRuleAction.UseWrapper => "use-wrapper",
            _ => action.ToString().ToLowerInvariant()
        };

        string[] allowed = action switch
        {
            StackingRuleAction.App or StackingRuleAction.Library => _frameFields,
            StackingRuleAction.Unwrap or StackingRuleAction.UseWrapper or StackingRuleAction.IncludeMessage => ["type", "message"],
            StackingRuleAction.Code => ["type", "message", "property", "value"],
            StackingRuleAction.Message => ["type", "message", "value", "submission"],
            StackingRuleAction.Component => ["data"],
            StackingRuleAction.Group or StackingRuleAction.Split => _errorFields,
            StackingRuleAction.Parameterize => ["type"],
            _ => []
        };

        foreach (string field in values.Keys)
        {
            if (Array.IndexOf(allowed, field) < 0)
                return allowed.Length == 0
                    ? $"the {name} action takes no matchers."
                    : $"the {name} action can't use {field}:. Use {String.Join(", ", allowed.Select(f => f + ":"))}.";
        }

        bool needsArgument = action is StackingRuleAction.Code or StackingRuleAction.Message or StackingRuleAction.Group or StackingRuleAction.Split or StackingRuleAction.Parameterize;
        if (needsArgument && String.IsNullOrWhiteSpace(argument))
        {
            return action switch
            {
                StackingRuleAction.Code => "add the signature key after code, such as 'code StatusCode'.",
                StackingRuleAction.Message => "add the message after message, such as 'message \"Request failed\"'.",
                StackingRuleAction.Parameterize => "add a pattern after parameterize, such as 'parameterize \"tenant *\"'.",
                _ => $"add a stack key after {name}, such as '{name} timeouts'."
            };
        }

        if (!needsArgument && argument is not null)
            return $"the {name} action takes nothing after it.";

        if (action is StackingRuleAction.Code or StackingRuleAction.Group or StackingRuleAction.Split && argument is not null)
        {
            if (argument.Length > MaximumKeyLength || argument.Any(Char.IsWhiteSpace))
                return $"a key is one word of at most {MaximumKeyLength} characters.";
        }

        if (action is StackingRuleAction.Code && _reservedKeys.Contains(argument!))
            return $"'{argument}' is already part of the signature. Use another key, such as 'code StatusCode'.";

        if (argument is { Length: > MaximumValueLength })
            return $"a value can be at most {MaximumValueLength} characters.";

        return action switch
        {
            StackingRuleAction.App or StackingRuleAction.Library when values.Count == 0 => $"add a frame matcher before ->, such as 'path:**/legacy/** -> {name}'.",
            StackingRuleAction.Unwrap or StackingRuleAction.UseWrapper or StackingRuleAction.IncludeMessage when !values.ContainsKey("type") => $"add the error types before ->, such as 'type:Acme.WrapperException -> {name}'.",
            StackingRuleAction.Message when !values.ContainsKey("message") => "add the messages to replace before ->, such as 'message:\"Request failed*\" -> message \"Request failed\"'.",
            StackingRuleAction.Component when !values.TryGetValue("data", out var data) || data.Count != 1 || data[0].Length == 0 => "add the one data key that holds the component stack, such as 'data:@component_stack -> component'.",
            StackingRuleAction.Group or StackingRuleAction.Split when values.Count == 0 => $"add type: or message: before ->, such as 'type:*TimeoutException -> {name} timeouts'.",
            _ => null
        };
    }

    private static string GetMissingArrowError(string line)
    {
        if (line.EndsWith("+app", StringComparison.OrdinalIgnoreCase))
            return "write '-> app' instead of '+app'.";

        if (line.EndsWith("-app", StringComparison.OrdinalIgnoreCase))
            return "write '-> library' instead of '-app'.";

        if (line.StartsWith("parameterize:", StringComparison.OrdinalIgnoreCase))
            return "write '-> parameterize \"pattern\"' instead of 'parameterize: pattern'.";

        return "a rule needs '->' and an action, such as 'path:**/legacy/** -> library'.";
    }

    /// <summary>The line with runs of whitespace outside quotes collapsed to one space.</summary>
    public static string Normalize(string line)
    {
        var sb = new StringBuilder(line.Length);
        bool quoted = false;
        bool pendingSpace = false;
        for (int index = 0; index < line.Length; index++)
        {
            char c = line[index];
            if (c == '"' && !IsEscaped(line, index))
                quoted = !quoted;

            if (!quoted && Char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>A short, stable hash of a normalized rule: a built-in rule's revision.</summary>
    public static string Hash(string normalizedText) => normalizedText.ToSHA1()[..8];

    /// <summary>The first <c>-></c> outside a quoted value, or -1.</summary>
    private static int IndexOfArrow(string line)
    {
        bool quoted = false;
        for (int index = 0; index < line.Length - 1; index++)
        {
            if (line[index] == '"' && !IsEscaped(line, index))
                quoted = !quoted;
            else if (!quoted && line[index] == '-' && line[index + 1] == '>')
                return index;
        }

        return -1;
    }

    private static int CountUnescapedQuotes(string line)
    {
        int count = 0;
        for (int index = 0; index < line.Length; index++)
        {
            if (line[index] == '"' && !IsEscaped(line, index))
                count++;
        }

        return count;
    }

    private static bool IsEscaped(string text, int index) => index > 0 && text[index - 1] == '\\';

    /// <summary>Splits on whitespace outside quotes.</summary>
    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        for (int index = 0; index < text.Length; index++)
        {
            char c = text[index];
            if (c == '"' && !IsEscaped(text, index))
                quoted = !quoted;

            if (Char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());

        return tokens;
    }

    /// <summary>
    /// Splits a matcher's value on commas outside quotes, and unquotes each alternative. False when one is empty without
    /// quotes: it would match every missing value, which a comma left at the end doesn't mean.
    /// </summary>
    private static bool TrySplitAlternatives(string value, out List<string> alternatives)
    {
        alternatives = [];
        var current = new StringBuilder();
        bool quoted = false;
        for (int index = 0; index < value.Length; index++)
        {
            char c = value[index];
            if (c == '"' && !IsEscaped(value, index))
                quoted = !quoted;

            if (c == ',' && !quoted)
            {
                if (current.Length == 0)
                    return false;

                alternatives.Add(Unquote(current.ToString()));
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        if (current.Length == 0)
            return false;

        alternatives.Add(Unquote(current.ToString()));
        return true;
    }

    /// <summary>Removes surrounding quotes, and turns <c>\"</c> inside them into a quote.</summary>
    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1].Replace("\\\"", "\"");

        return value;
    }
}
