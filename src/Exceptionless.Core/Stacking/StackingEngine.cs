using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Stacking.Platforms.Generic;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Serializer;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Groups errors into stacks the way a developer would: by the error type and the place in the app's own code where
/// it happened, with each platform's and framework's noise (library frames, compiler-generated names, bundle hashes,
/// wrapper exceptions) removed.
/// </summary>
/// <remarks>
/// Platforms and framework rule sets are discovered from this assembly. Adding one means adding a class in its own
/// folder; nothing else changes. Framework rules are filtered by stacking version. Parsers and name normalizers are
/// shared by every version, so a change to them must not change a released version's signatures: the golden signature
/// tests fail when one does.
/// </remarks>
public sealed class StackingEngine
{
    private readonly ITextSerializer _serializer;
    private readonly FrozenDictionary<string, StackingPlatform> _platformsByName;
    private readonly FrozenDictionary<string, StackingPlatform> _platformsByUserAgent;
    private readonly IReadOnlyList<StackingPlatform> _platforms;
    private readonly IReadOnlyList<StackingRuleSet> _ruleSets;
    private readonly ConcurrentDictionary<(string Platform, int Version), CompiledRules> _compiledRules = new();

    public StackingEngine(ITextSerializer serializer) : this(serializer, DiscoverPlatforms(), DiscoverRuleSets()) { }

    internal StackingEngine(ITextSerializer serializer, IEnumerable<StackingPlatform> platforms, IEnumerable<StackingRuleSet> ruleSets)
    {
        _serializer = serializer;
        _platforms = platforms.ToList();
        _ruleSets = ruleSets.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();

        var byName = new Dictionary<string, StackingPlatform>(StringComparer.OrdinalIgnoreCase);
        var byUserAgent = new Dictionary<string, StackingPlatform>(StringComparer.OrdinalIgnoreCase);
        foreach (var platform in _platforms)
        {
            byName[platform.Name] = platform;
            foreach (string alias in platform.Aliases)
                byName.TryAdd(alias, platform);
            foreach (string userAgent in platform.UserAgents)
                byUserAgent.TryAdd(userAgent, platform);
        }

        if (!byName.ContainsKey(GenericPlatform.PlatformName))
            throw new ArgumentException("The generic platform is required.", nameof(platforms));

        _platformsByName = byName.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _platformsByUserAgent = byUserAgent.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<StackingPlatform> Platforms => _platforms;

    public IReadOnlyList<StackingRuleSet> RuleSets => _ruleSets;

    public StackingPlatform FallbackPlatform => _platformsByName[GenericPlatform.PlatformName];

    public StackingPlatform? GetPlatform(string? name)
        => name is not null && _platformsByName.TryGetValue(name.Trim(), out var platform) ? platform : null;

    /// <summary>
    /// Picks the platform for an error: the platform the client named, then the client's user agent, then the frames
    /// it sent, then the format of its raw stack trace.
    /// </summary>
    public StackingPlatform DetectPlatform(Error error, int version, string? userAgent = null)
    {
        // A platform the server doesn't parse yet (such as java) stacks by its trace's shape: guessing from the format
        // would read another language's frames with the wrong rules.
        if (!String.IsNullOrWhiteSpace(error.Platform))
            return GetPlatform(error.Platform) ?? FallbackPlatform;

        if (userAgent is not null && _platformsByUserAgent.TryGetValue(userAgent, out var byUserAgent))
            return byUserAgent;

        StackingPlatform? best = null;
        int bestScore = 0;
        foreach (var platform in _platforms)
        {
            int score = 0;
            foreach (var current in EnumerateErrors(error))
            {
                if (current.StackTrace is { Count: > 0 } frames)
                    score += platform.ScoreFrames(frames, version);
                else if (!String.IsNullOrEmpty(current.RawStackTrace))
                    score += platform.CountFrameLines(current.RawStackTrace, version);
            }

            if (score > bestScore)
            {
                best = platform;
                bestScore = score;
            }
        }

        return best ?? FallbackPlatform;
    }

    /// <summary>
    /// Parses every raw stack trace in the error into frames, adding the inner and aggregate errors a raw trace shows when
    /// the client didn't send them separately. Errors that already have frames keep them.
    /// </summary>
    /// <returns>True when anything changed.</returns>
    public bool ParseRawStackTraces(InnerError error, StackingPlatform platform, int version)
    {
        bool modified = false;
        foreach (var current in EnumerateErrors(error).ToList())
        {
            if (String.IsNullOrEmpty(current.RawStackTrace) || current.StackTrace is { Count: > 0 })
                continue;

            var parsed = platform.Parse(current.RawStackTrace, version);
            if (parsed.Frames.Count == 0 && parsed.InnerErrors.Count == 0 && parsed.AggregateErrors.Count == 0)
                continue;

            current.StackTrace ??= [];
            AddFrames(current.StackTrace, parsed.Frames);
            modified = true;

            if (current.Inner is null && parsed.InnerErrors.Count > 0)
            {
                InnerError parent = current;
                foreach (var parsedInner in parsed.InnerErrors)
                {
                    var inner = new InnerError { Type = parsedInner.Type, Message = parsedInner.Message, StackTrace = [] };
                    AddFrames(inner.StackTrace, parsedInner.Frames);
                    parent.Inner = inner;
                    parent = inner;
                }
            }

            if (current.InnerErrors is not { Count: > 0 } && parsed.AggregateErrors.Count > 0)
            {
                current.InnerErrors = parsed.AggregateErrors.Select(a =>
                {
                    var child = new InnerError { Type = a.Type, Message = a.Message, StackTrace = [] };
                    AddFrames(child.StackTrace, a.Frames);
                    return child;
                }).ToList();
            }
        }

        return modified;
    }

    /// <summary>
    /// Computes the stack signature for an error. Returns null when the error carries nothing to stack by, so the event
    /// stacks by its type and source like other events.
    /// </summary>
    public StackingResult? GetSignature(Error error, StackingOptions options)
    {
        var platform = GetPlatform(options.Platform) ?? DetectPlatform(error, options.Version);
        var rules = GetRules(platform, options.Version);
        var classifier = new FrameClassifier(platform, rules, options);

        if (options.FlagSignatureTarget)
            ClearSignatureTargets(error);

        var result = GetSignatureCore(error, platform, rules, classifier, options);
        if (result is null)
            return null;

        result = ApplyGroupingRules(error, platform, result, options);

        if (options.FlagSignatureTarget && result.TargetMethod is not null)
            result.TargetMethod.IsSignatureTarget = true;

        return result;
    }

    /// <summary>
    /// The project's grouping rules: the first rule matching any error in the chain (innermost first) puts the error in
    /// the rule's stack, or adds the rule's key to the usual signature.
    /// </summary>
    private static StackingResult ApplyGroupingRules(InnerError error, StackingPlatform platform, StackingResult result, StackingOptions options)
    {
        if (options.ProjectRules.GroupingRules.Count == 0)
            return result;

        var chain = GetChain(error);
        foreach (var rule in options.ProjectRules.GroupingRules)
        {
            for (int index = chain.Count - 1; index >= 0; index--)
            {
                var current = chain[index];
                if (!rule.Matches(platform.NormalizeErrorType(current.Type, options.Version), current.Message))
                    continue;

                var data = rule.ExtendsDefault
                    ? result.SignatureData.Append(new KeyValuePair<string, string>("Rule", rule.Key)).ToList()
                    : [new KeyValuePair<string, string>("Rule", rule.Key)];

                return new StackingResult(data, result.Platform, result.TargetError, result.TargetMethod, result.TypeError);
            }
        }

        return result;
    }

    private StackingResult? GetSignatureCore(InnerError root, StackingPlatform platform, CompiledRules rules, FrameClassifier classifier, StackingOptions options)
    {
        var chain = GetChain(root);
        var last = chain[^1];
        if (last.InnerErrors is { Count: > 1 } children)
            return GetAggregateSignature(chain, children, platform, rules, classifier, options);

        // Walk from the innermost error out and take the first frame in the app's own code. Inner errors come first
        // because they are closest to the cause.
        int targetIndex = -1;
        Method? targetMethod = null;
        FrameDescription targetDescription = default;
        bool isAppFrame = false;
        for (int index = chain.Count - 1; index >= 0 && targetMethod is null; index--)
        {
            var frames = chain[index].StackTrace;
            if (frames is null)
                continue;

            foreach (var frame in frames)
            {
                var description = platform.Describe(frame, options.Version);
                if (!description.IsUsable || classifier.Classify(frame, description) != FrameKind.App)
                    continue;

                targetIndex = index;
                targetMethod = frame;
                targetDescription = description;
                isAppFrame = true;
                break;
            }
        }

        // No app code anywhere: fall back to where the innermost error with frames was thrown.
        for (int index = chain.Count - 1; index >= 0 && targetMethod is null; index--)
        {
            var frames = chain[index].StackTrace;
            if (frames is null)
                continue;

            foreach (var frame in frames)
            {
                var description = platform.Describe(frame, options.Version);
                if (!description.IsUsable)
                    continue;

                targetIndex = index;
                targetMethod = frame;
                targetDescription = description;
                break;
            }
        }

        if (targetIndex < 0)
        {
            targetIndex = chain.Count - 1;

            // No frames at all: .NET Framework clients send the method that threw.
            if (chain[targetIndex].TargetMethod is { } method && platform.Describe(method, options.Version) is { IsUsable: true } description)
            {
                targetMethod = method;
                targetDescription = description;
                isAppFrame = classifier.Classify(method, description) == FrameKind.App;
            }
        }

        var targetKey = targetMethod is null ? default : platform.GetKey(targetMethod, targetDescription, options.Version);

        // Wrapper errors take their type (and message) from the error they wrap.
        int typeIndex = targetIndex;
        while (typeIndex < chain.Count - 1 && rules.IsWrapper(platform.NormalizeErrorType(chain[typeIndex].Type, options.Version)))
            typeIndex++;

        // An inner error parsed from text may have no type; use the nearest typed error around it.
        while (typeIndex > 0 && String.IsNullOrWhiteSpace(chain[typeIndex].Type))
            typeIndex--;

        var typeError = chain[typeIndex];
        string? type = platform.NormalizeErrorType(typeError.Type, options.Version);

        var data = new List<KeyValuePair<string, string>>(4);
        if (type is not null)
            data.Add(new("ExceptionType", type));

        if (targetMethod is not null)
            data.Add(new("Method", targetKey.Key));

        AddCodes(data, chain, targetIndex, rules);

        bool useMessage = targetMethod is null || !isAppFrame || !targetKey.IsReliable || rules.IsGeneric(type);
        if (useMessage)
        {
            string? message = GetSignatureMessage(typeError.Message ?? chain[targetIndex].Message ?? options.EventMessage, rules, options);
            if (message is not null)
                data.Add(new("Message", message));
        }

        // UI frameworks report the component an error happened in when its own frames are all framework code.
        if (!isAppFrame && rules.ComponentStackRules.Length > 0 && GetComponent(chain, rules) is { } component)
            data.Add(new("Component", component));

        // A trace no platform could parse: use its shape, without line numbers and addresses.
        if (targetMethod is null && platform is GenericPlatform)
        {
            string? shape = GetRawStackTraceShape(chain[targetIndex].RawStackTrace, options.Version);
            if (shape is not null)
                data.Add(new("TraceShape", shape));
        }

        if (data.Count == 0)
            return null;

        return new StackingResult(data, platform.Name, chain[targetIndex], targetMethod, typeError);
    }

    private static string? GetComponent(List<InnerError> chain, CompiledRules rules)
    {
        foreach (var rule in rules.ComponentStackRules)
        {
            foreach (var error in chain)
            {
                if (error.Data is null || !error.Data.TryGetValue(rule.DataKey, out object? value) || value?.ToString() is not { Length: > 0 } componentStack)
                    continue;

                foreach (string line in componentStack.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    var match = SafeMatch(rule.LinePattern, line);
                    if (match.Success)
                        return match.Groups["component"].Value;
                }
            }
        }

        return null;
    }

    private StackingResult? GetAggregateSignature(List<InnerError> chain, List<InnerError> children, StackingPlatform platform, CompiledRules rules, FrameClassifier classifier, StackingOptions options)
    {
        // An aggregate stacks with the child whose signature sorts first, so the order the children arrive in doesn't matter.
        StackingResult? first = null;
        foreach (var child in children)
        {
            var childResult = GetSignatureCore(child, platform, rules, classifier, options with { EventMessage = null });
            if (childResult is not null && (first is null || String.CompareOrdinal(childResult.Hash, first.Hash) < 0))
                first = childResult;
        }

        var aggregate = chain[^1];
        string? aggregateType = platform.NormalizeErrorType(aggregate.Type, options.Version);
        var data = new List<KeyValuePair<string, string>>();
        if (aggregateType is not null)
            data.Add(new("AggregateType", aggregateType));

        if (first is not null)
        {
            // A nested aggregate's child already has an AggregateType; the outermost one is kept.
            foreach (var item in first.SignatureData)
            {
                if (!data.Exists(d => String.Equals(d.Key, item.Key, StringComparison.Ordinal)))
                    data.Add(item);
            }
        }
        else if (GetSignatureMessage(aggregate.Message ?? options.EventMessage, rules, options) is { } message)
            data.Add(new("Message", message));

        return data.Count == 0 ? null : new StackingResult(data, platform.Name, first?.TargetError ?? aggregate, first?.TargetMethod, first?.TypeError ?? aggregate);
    }

    private void AddCodes(List<KeyValuePair<string, string>> data, List<InnerError> chain, int outermostIndex, CompiledRules rules)
    {
        if (rules.CodeRules.Length == 0)
            return;

        // The innermost error's code wins: it is closest to the cause.
        for (int index = chain.Count - 1; index >= outermostIndex && index >= 0; index--)
        {
            var error = chain[index];
            string? type = error.Type?.Trim();
            Dictionary<string, object?>? properties = null;
            bool propertiesLoaded = false;

            foreach (var rule in rules.CodeRules)
            {
                if (!rule.AppliesTo(type) || data.Exists(d => String.Equals(d.Key, rule.Key, StringComparison.Ordinal)))
                    continue;

                string? code = null;
                if (rule.Properties.Length > 0)
                {
                    if (!propertiesLoaded)
                    {
                        properties = GetExtraProperties(error);
                        propertiesLoaded = true;
                    }

                    if (properties is not null)
                    {
                        foreach (string property in rule.Properties)
                        {
                            if (properties.TryGetValue(property, out object? value) && FormatCode(value) is { } formatted)
                            {
                                code = formatted;
                                break;
                            }
                        }
                    }
                }

                if (code is null && rule.MessagePattern is not null && error.Message is not null)
                {
                    var match = SafeMatch(rule.MessagePattern, error.Message);
                    if (match.Success)
                        code = match.Groups["code"].Value;
                }

                if (String.IsNullOrEmpty(code) || rule.ValuePattern is not null && !SafeMatch(rule.ValuePattern, code).Success)
                    continue;

                data.Add(new(rule.Key, code));
            }
        }
    }

    private static string? GetSignatureMessage(string? message, CompiledRules rules, StackingOptions options)
    {
        if (String.IsNullOrWhiteSpace(message))
            return null;

        // Only the start of the first line reaches the signature, so project patterns never run on more than that.
        message = MessageParameterizer.FirstLine(message);
        foreach (var pattern in options.ProjectRules.MessagePatterns)
        {
            try
            {
                message = pattern.Replace(message, "<param>");
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                // Leave the message as it is.
            }
        }

        foreach (var rule in rules.MessageRules)
        {
            if (rule.SubmissionMethods.Length > 0 && (options.SubmissionMethod is null || Array.IndexOf(rule.SubmissionMethods, options.SubmissionMethod) < 0))
                continue;

            var match = SafeMatch(rule.Pattern, message);
            if (match.Success)
                return MessageParameterizer.Parameterize(match.Result(rule.Replacement), options.Version);
        }

        return MessageParameterizer.Parameterize(message, options.Version);
    }

    private static System.Text.RegularExpressions.Match SafeMatch(System.Text.RegularExpressions.Regex regex, string input)
        => StackingPlatform.SafeMatch(regex, input, maximumLength: 2048);

    private static string? GetRawStackTraceShape(string? rawStackTrace, int version)
    {
        if (String.IsNullOrWhiteSpace(rawStackTrace))
            return null;

        var sb = new StringBuilder();
        int lines = 0;
        foreach (string line in rawStackTrace.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (++lines > 10)
                break;
            sb.Append(MessageParameterizer.Parameterize(line, version)).Append('\n');
        }

        return sb.Length == 0 ? null : sb.ToString().ToSHA1();
    }

    private Dictionary<string, object?>? GetExtraProperties(InnerError error)
    {
        if (error.Data is null || !error.Data.ContainsKey(Error.KnownDataKeys.ExtraProperties))
            return null;

        try
        {
            var properties = error.Data.GetValue<Dictionary<string, object?>>(Error.KnownDataKeys.ExtraProperties, _serializer);
            return properties is null ? null : new Dictionary<string, object?>(properties, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or FormatException)
        {
            return null;
        }
    }

    private static string? FormatCode(object? value)
    {
        string? text = value switch
        {
            null => null,
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } element => element.GetRawText(),
            JsonElement => null,
            bool b => b ? "true" : "false",
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            System.Collections.IEnumerable => null,
            _ => value.ToString()
        };

        if (String.IsNullOrWhiteSpace(text) || text.Length > 100)
            return null;

        return text.Trim();
    }

    private CompiledRules GetRules(StackingPlatform platform, int version)
        => _compiledRules.GetOrAdd((platform.Name, version), key => new CompiledRules(platform, _ruleSets.Where(r => String.Equals(r.Platform, key.Platform, StringComparison.OrdinalIgnoreCase)), key.Version));

    /// <summary>The error and its inner errors, outermost first. A single aggregate child counts as the inner error.</summary>
    internal static List<InnerError> GetChain(InnerError error)
    {
        var chain = new List<InnerError>(4);
        var visited = new HashSet<InnerError>(ReferenceEqualityComparer.Instance);
        InnerError? current = error;
        while (current is not null && chain.Count < 20 && visited.Add(current))
        {
            chain.Add(current);

            // An aggregate's children are its causes, even when a client also sends the first one as inner.
            if (current.InnerErrors is { Count: > 1 })
                break;

            current = current.InnerErrors is { Count: 1 } single ? single[0] : current.Inner;
        }

        return chain;
    }

    internal static IEnumerable<InnerError> EnumerateErrors(InnerError error)
    {
        var stack = new Stack<InnerError>();
        var visited = new HashSet<InnerError>(ReferenceEqualityComparer.Instance);
        stack.Push(error);
        int count = 0;
        while (stack.Count > 0 && count++ < 100)
        {
            var current = stack.Pop();
            if (!visited.Add(current))
                continue;

            yield return current;

            if (current.InnerErrors is { Count: > 0 } children)
            {
                for (int index = children.Count - 1; index >= 0; index--)
                    stack.Push(children[index]);
            }

            if (current.Inner is not null)
                stack.Push(current.Inner);
        }
    }

    private static void AddFrames(StackFrameCollection target, List<StackFrame> frames)
    {
        foreach (var frame in frames)
            target.Add(frame);
    }

    private static void ClearSignatureTargets(InnerError error)
    {
        foreach (var current in EnumerateErrors(error))
        {
            if (current.StackTrace is not null)
            {
                foreach (var frame in current.StackTrace)
                    frame.IsSignatureTarget = null;
            }

            if (current.TargetMethod is not null)
                current.TargetMethod.IsSignatureTarget = null;
        }
    }

    public static IReadOnlyList<StackingPlatform> DiscoverPlatforms()
        => Discover<StackingPlatform>().OrderBy(p => p is GenericPlatform ? 1 : 0).ThenBy(p => p.Name, StringComparer.Ordinal).ToList();

    public static IReadOnlyList<StackingRuleSet> DiscoverRuleSets() => Discover<StackingRuleSet>().ToList();

    private static IEnumerable<T> Discover<T>()
        => typeof(StackingEngine).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(T).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (T)Activator.CreateInstance(t)!);

    internal sealed class CompiledRules
    {
        private readonly FrozenSet<string> _wrapperTypes;
        private readonly FrozenSet<string> _genericTypes;

        public CompiledRules(StackingPlatform platform, IEnumerable<StackingRuleSet> ruleSets, int version)
        {
            // Framework rules come first so they can claim frames before the platform's broad defaults do.
            var all = ruleSets.SelectMany(r => r.Rules).Concat(platform.Rules).Where(r => r.Versions.Includes(version)).ToList();
            var frameRules = all.OfType<FrameRule>().ToList();
            CommonMethodRules = frameRules.Where(r => r.IsCommonMethodRule).ToArray();
            FrameRules = frameRules.Where(r => !r.IsCommonMethodRule).ToArray();
            CodeRules = all.OfType<ErrorCodeRule>().ToArray();
            MessageRules = all.OfType<MessageRule>().ToArray();
            ComponentStackRules = all.OfType<ComponentStackRule>().ToArray();
            _wrapperTypes = all.OfType<WrapperErrorRule>().SelectMany(r => r.Types).ToFrozenSet(StringComparer.Ordinal);
            _genericTypes = all.OfType<GenericErrorTypeRule>().SelectMany(r => r.Types).ToFrozenSet(StringComparer.Ordinal);
        }

        public FrameRule[] FrameRules { get; }
        public FrameRule[] CommonMethodRules { get; }
        public ErrorCodeRule[] CodeRules { get; }
        public MessageRule[] MessageRules { get; }
        public ComponentStackRule[] ComponentStackRules { get; }

        public bool IsWrapper(string? type) => type is not null && _wrapperTypes.Contains(type);

        public bool IsGeneric(string? type) => type is not null && _genericTypes.Contains(type);
    }

    private sealed class FrameClassifier(StackingPlatform platform, CompiledRules rules, StackingOptions options)
    {
        public FrameKind Classify(Method frame, in FrameDescription description)
        {
            string? qualifiedName = description.QualifiedName;

            // Rules match the name as printed and as normalized, so "<SaveChangesAsync>d__4.MoveNext" matches SaveChangesAsync.
            string? normalizedName = qualifiedName is null ? null : platform.NormalizeQualifiedName(qualifiedName, options.Version);
            if (String.Equals(normalizedName, qualifiedName, StringComparison.Ordinal))
                normalizedName = null;

            // The project's own rules and settings win over every built-in rule.
            foreach (var rule in options.ProjectRules.FrameRules)
            {
                if (rule.Matches(qualifiedName, description.FileName) || normalizedName is not null && rule.Matches(normalizedName, description.FileName))
                    return rule.Kind;
            }

            // Frames a platform knows can't be the cause, such as the recover handler above a Go panic.
            if (frame.Data?.ContainsKey(StackingPlatform.SkipFrameDataKey) == true)
                return FrameKind.Library;

            if (qualifiedName is not null && options.CommonMethods.Count > 0)
            {
                foreach (string method in options.CommonMethods)
                {
                    if (qualifiedName.Contains(method, StringComparison.Ordinal) || normalizedName?.Contains(method, StringComparison.Ordinal) == true)
                        return FrameKind.Library;
                }
            }
            else if (qualifiedName is not null)
            {
                // Built-in common methods apply only while the project's Common Methods setting is empty; the setting replaces them.
                foreach (var rule in rules.CommonMethodRules)
                {
                    if (rule.Matches(qualifiedName, null) || normalizedName is not null && rule.Matches(normalizedName, null))
                        return rule.Kind;
                }
            }

            if (platform.SupportsNamespaces && options.UserNamespaces.Count > 0)
            {
                if (String.IsNullOrEmpty(frame.DeclaringNamespace))
                    return FrameKind.App;

                foreach (string userNamespace in options.UserNamespaces)
                {
                    if (frame.DeclaringNamespace.StartsWith(userNamespace, StringComparison.Ordinal))
                        return FrameKind.App;
                }

                return FrameKind.Library;
            }

            foreach (var rule in rules.FrameRules)
            {
                if (rule.Matches(qualifiedName, description.FileName) || normalizedName is not null && rule.Matches(normalizedName, description.FileName))
                    return rule.Kind;
            }

            return platform.GetDefaultFrameKind(frame, description, options.Version);
        }
    }
}

public sealed record StackingOptions
{
    public int Version { get; init; } = StackingVersions.Latest;

    /// <summary>The platform name, when already detected.</summary>
    public string? Platform { get; init; }

    public string? SubmissionMethod { get; init; }

    /// <summary>The event message, used when the error has none.</summary>
    public string? EventMessage { get; init; }

    public IReadOnlyCollection<string> UserNamespaces { get; init; } = [];

    public IReadOnlyCollection<string> CommonMethods { get; init; } = [];

    /// <summary>The project's own stacking rules.</summary>
    public ProjectStackingRules ProjectRules { get; init; } = ProjectStackingRules.Empty;

    /// <summary>Mark the frame the signature used with <see cref="Method.IsSignatureTarget"/>.</summary>
    public bool FlagSignatureTarget { get; init; } = true;
}

public sealed class StackingResult
{
    /// <summary>The target info key for the stack title, when the title isn't the outer error's message.</summary>
    public const string TitleKey = "Title";

    public StackingResult(IReadOnlyList<KeyValuePair<string, string>> signatureData, string platform, InnerError targetError, Method? targetMethod, InnerError typeError)
    {
        SignatureData = signatureData;
        Platform = platform;
        TargetError = targetError;
        TargetMethod = targetMethod;
        TypeError = typeError;
        Hash = ComputeHash(signatureData);
    }

    /// <summary>The values the stack is grouped by, in order.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SignatureData { get; }

    public string Platform { get; }

    /// <summary>The error the signature's location came from.</summary>
    public InnerError TargetError { get; }

    /// <summary>The frame the signature's location came from, if any.</summary>
    public Method? TargetMethod { get; }

    /// <summary>
    /// The error the signature's type came from. It differs from <see cref="TargetError"/> when the target is a wrapper,
    /// such as EF Core's DbUpdateException around a SqlException.
    /// </summary>
    public InnerError TypeError { get; }

    public string Hash { get; }

    public SettingsDictionary ToSettingsDictionary()
    {
        var dictionary = new SettingsDictionary();
        foreach (var (key, value) in SignatureData)
            dictionary[key] = value;

        return dictionary;
    }

    /// <summary>
    /// Hashes keys and values with separators, so values can't run into each other and a platform signature can never
    /// equal a legacy one (which hashed the values alone).
    /// </summary>
    public static string ComputeHash(IEnumerable<KeyValuePair<string, string>> signatureData)
    {
        var sb = new StringBuilder("v2");
        foreach (var (key, value) in signatureData)
            sb.Append('\n').Append(key).Append('=').Append(value.Replace("\n", "\\n"));

        return sb.ToString().ToSHA1();
    }
}
