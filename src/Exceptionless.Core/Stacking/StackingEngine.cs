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
/// Platforms are discovered from this assembly; adding one means adding a class in its own folder. Rules live in
/// <c>.rules</c> files under <c>Stacking/Rules/BuiltIn</c>, where a project admin sees, turns off and overrides them.
/// Parsers and name normalizers are shared by every stacking version, so a change to them must not change a released
/// version's signatures: the golden signature tests fail when one does. Built-in rules are data that ships continuously
/// within a version: a rule change may change the signatures of the errors it's about, which the golden signatures
/// show for review.
/// </remarks>
public sealed class StackingEngine
{
    /// <summary>The most errors of a chain that count: the outermost ones and the root cause.</summary>
    private const int MaximumCauses = 20;

    /// <summary>How deep errors read from a raw trace nest. Events are stored as JSON, which can't nest without limit.</summary>
    private const int MaximumNestedErrors = 5;

    private readonly ITextSerializer _serializer;
    private readonly FrozenDictionary<string, StackingPlatform> _platformsByName;
    private readonly FrozenDictionary<string, StackingPlatform> _platformsByUserAgent;
    private readonly IReadOnlyList<StackingPlatform> _platforms;
    private readonly IReadOnlyList<StackingRuleSet> _ruleSets;
    private readonly FrozenDictionary<string, StackingRuleSet[]> _ruleSetsByPlatform;
    private readonly FrozenSet<string> _ruleIds;
    private readonly IReadOnlyDictionary<string, string?> _renamedRules;
    private readonly CompiledStackingRulesCache _compiledRules = new();

    public StackingEngine(ITextSerializer serializer) : this(serializer, DiscoverPlatforms(), BuiltInStackingRules.All, BuiltInStackingRules.Renamed)
    {
        if (BuiltInStackingRules.Previous.Count > 0)
            Previous = new StackingEngine(serializer, _platforms, BuiltInStackingRules.Previous, _renamedRules);
    }

    internal StackingEngine(ITextSerializer serializer, IEnumerable<StackingPlatform> platforms, IEnumerable<StackingRuleSet> ruleSets, IReadOnlyDictionary<string, string?>? renamedRules = null)
    {
        _serializer = serializer;
        _renamedRules = renamedRules ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        _platforms = platforms.ToList();
        _ruleSets = ruleSets.ToList();
        _ruleSetsByPlatform = _ruleSets.GroupBy(r => r.Platform, StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        _ruleIds = _ruleSets.Select(r => r.Id).Concat(_ruleSets.SelectMany(r => r.Rules).Select(r => r.Id)).ToFrozenSet(StringComparer.Ordinal);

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

    /// <summary>Computes signatures with the built-in rules of the last release. Null when none changed since.</summary>
    public StackingEngine? Previous { get; init; }

    public IReadOnlyList<StackingPlatform> Platforms => _platforms;

    /// <summary>Every built-in rule set, by platform; each platform's base set comes after its framework sets.</summary>
    public IReadOnlyList<StackingRuleSet> RuleSets => _ruleSets;

    /// <summary>
    /// True for a reference (<c>id</c> or <c>id@revision</c>) to a built-in rule set or rule, by its current id or one
    /// it had before it was renamed or removed. A project keeps the references it saved, so they stay valid.
    /// </summary>
    public bool IsKnownBuiltInRuleId(string? reference)
    {
        if (String.IsNullOrWhiteSpace(reference))
            return false;

        var (id, revision) = StackingRuleParser.SplitReference(reference);
        if (revision is not null && !StackingRuleParser.IsValidRevision(revision))
            return false;

        return _ruleIds.Contains(id) || _renamedRules.ContainsKey(id);
    }

    /// <summary>Built-in rule ids that changed, mapped to the current id, or to null for a rule that was removed.</summary>
    public IReadOnlyDictionary<string, string?> RenamedRules => _renamedRules;

    /// <summary>
    /// The current id of the built-in rule set or rule a reference (<c>id</c> or <c>id@revision</c>) names, following
    /// renames; null when it was removed or is unknown.
    /// </summary>
    public string? ResolveBuiltInRuleId(string reference)
    {
        string id = StackingRuleParser.SplitReference(reference).Id;
        if (_ruleIds.Contains(id))
            return id;

        return _renamedRules.TryGetValue(id, out string? current) ? current : null;
    }

    public StackingPlatform FallbackPlatform => _platformsByName[GenericPlatform.PlatformName];

    public StackingPlatform? GetPlatform(string? name)
        => name is not null && _platformsByName.TryGetValue(name.Trim(), out var platform) ? platform : null;

    /// <summary>
    /// Picks the platform for an error: the platform the client named, then the client's user agent, then the frames
    /// it sent, then the format of its raw stack trace.
    /// </summary>
    public StackingPlatform DetectPlatform(Error error, int version, string? userAgent = null)
    {
        if (!String.IsNullOrWhiteSpace(error.Platform))
        {
            // A hint wins unless its parser can't read the trace and another one clearly can, such as a dart2js trace
            // from Flutter web. A platform the server doesn't parse (such as elixir) only takes a clear format match:
            // a guess would read another language's frames with the wrong rules.
            var hinted = GetPlatform(error.Platform);
            if (hinted is not null && HasParsedFrames(error))
                return hinted;

            var inputs = GetDetectionInputs(error);
            if (hinted is not null && Score(hinted, inputs, version) > 0)
                return hinted;

            var (detected, score) = Detect(inputs, version);
            return detected is not null && score >= MinimumDetectionScore ? detected : hinted ?? FallbackPlatform;
        }

        if (userAgent is not null && _platformsByUserAgent.TryGetValue(userAgent, out var byUserAgent))
            return byUserAgent;

        return Detect(GetDetectionInputs(error), version).Platform ?? FallbackPlatform;
    }

    /// <summary>How many frame lines another platform must read before it overrides the platform a client named.</summary>
    private const int MinimumDetectionScore = 3;

    private static bool HasParsedFrames(Error error) => error.EnumerateErrors().Any(e => e.StackTrace is { Count: > 0 });

    /// <summary>What each error in the chain shows a platform: the frames it sent, or its raw trace's first lines.</summary>
    private readonly record struct DetectionInput(IReadOnlyList<StackFrame>? Frames, IReadOnlyList<string>? Lines);

    /// <summary>Splits each raw trace once, so every platform scores the same lines.</summary>
    private static List<DetectionInput> GetDetectionInputs(Error error)
    {
        var inputs = new List<DetectionInput>();
        foreach (var current in error.EnumerateErrors())
        {
            if (current.StackTrace is { Count: > 0 } frames)
                inputs.Add(new DetectionInput(frames, null));
            else if (!String.IsNullOrEmpty(current.RawStackTrace))
                inputs.Add(new DetectionInput(null, StackingPlatform.GetDetectionLines(current.RawStackTrace)));
        }

        return inputs;
    }

    private static int Score(StackingPlatform platform, IReadOnlyList<DetectionInput> inputs, int version)
    {
        int score = 0;
        foreach (var input in inputs)
            score += input.Frames is not null ? platform.ScoreFrames(input.Frames, version) : platform.CountFrameLines(input.Lines!, version);

        return score;
    }

    private (StackingPlatform? Platform, int Score) Detect(IReadOnlyList<DetectionInput> inputs, int version)
    {
        StackingPlatform? best = null;
        int bestScore = 0;
        foreach (var platform in _platforms)
        {
            int score = Score(platform, inputs, version);
            if (score > bestScore)
            {
                best = platform;
                bestScore = score;
            }
        }

        return (best, bestScore);
    }

    /// <summary>
    /// Parses every raw stack trace in the error into frames, adding the inner and aggregate errors a raw trace shows when
    /// the client didn't send them separately. Errors that already have frames keep them.
    /// </summary>
    /// <returns>True when anything changed.</returns>
    public bool ParseRawStackTraces(InnerError error, StackingPlatform platform, int version)
    {
        bool modified = false;
        foreach (var current in error.EnumerateErrors().ToList())
        {
            if (current.StackTrace is { Count: > 0 } frames)
            {
                modified |= platform.PrepareFrames(frames, version);
                continue;
            }

            if (String.IsNullOrEmpty(current.RawStackTrace))
                continue;

            var parsed = platform.Parse(current.RawStackTrace, version);
            if (parsed.Frames.Count == 0 && parsed.InnerErrors.Count == 0 && parsed.AggregateErrors.Count == 0)
                continue;

            current.StackTrace ??= [];
            AddFrames(current.StackTrace, parsed.Frames);
            modified = true;

            if (current.Inner is null && parsed.InnerErrors.Count > 0)
                current.Inner = ToInnerChain(parsed.InnerErrors);

            if (current.InnerErrors is not { Count: > 0 } && parsed.AggregateErrors.Count > 0)
                current.InnerErrors = parsed.AggregateErrors.Select(e => ToInnerError(e, 0)).ToList();
        }

        return modified;
    }

    /// <summary>A chain of parsed errors, outermost first, as nested inner errors.</summary>
    private static InnerError? ToInnerChain(List<ParsedError> chain, int depth = 0)
    {
        // A nested error's own chain comes before the next error.
        var errors = new List<InnerError>(chain.Count);
        foreach (var parsed in chain)
        {
            for (InnerError? inner = ToInnerError(parsed, depth); inner is not null; inner = inner.Inner)
                errors.Add(inner);
        }

        errors = KeepOutermostAndRoot(errors);
        for (int index = 0; index < errors.Count; index++)
            errors[index].Inner = index + 1 < errors.Count ? errors[index + 1] : null;

        return errors.Count > 0 ? errors[0] : null;
    }

    private static InnerError ToInnerError(ParsedError parsed, int depth)
    {
        var error = new InnerError { Type = parsed.Type, Message = parsed.Message, StackTrace = [] };
        AddFrames(error.StackTrace, parsed.Frames);
        if (depth >= MaximumNestedErrors)
            return error;

        if (parsed.InnerErrors.Count > 0)
            error.Inner = ToInnerChain(parsed.InnerErrors, depth + 1);
        if (parsed.AggregateErrors.Count > 0)
            error.InnerErrors = parsed.AggregateErrors.Select(e => ToInnerError(e, depth + 1)).ToList();

        return error;
    }

    /// <summary>A chain's first errors and its last, the root cause, when it's longer than <see cref="MaximumCauses"/>.</summary>
    private static List<T> KeepOutermostAndRoot<T>(List<T> chain)
        => chain.Count <= MaximumCauses ? chain : [.. chain.Take(MaximumCauses - 1), chain[^1]];

    /// <summary>
    /// Computes the stack signature for an error. Returns null when the error carries nothing to stack by, so the event
    /// stacks by its type and source like other events.
    /// </summary>
    public StackingResult? GetSignature(Error error, StackingOptions options)
        => RunWithRuleLimit(o => ComputeSignature(error, o), options);

    /// <summary>
    /// Computes with the project's rules, or without them when they take too much work for this event (see
    /// <see cref="StackingRuleWork"/>). The built-in rules and User Namespaces always apply.
    /// </summary>
    private static T RunWithRuleLimit<T>(Func<StackingOptions, T> compute, StackingOptions options)
    {
        if (options.ProjectRules.IsEmpty)
            return compute(options);

        if (StackingRuleWork.TryRun(() => compute(options), options.MaximumRuleWork, out var result))
            return result!;

        options.MatchedRules?.Clear();
        options.ProjectRulesSkipped?.Invoke();
        return compute(options with { ProjectRules = ProjectStackingRules.Empty });
    }

    private StackingResult? ComputeSignature(Error error, StackingOptions options)
    {
        var platform = GetPlatform(options.Platform) ?? DetectPlatform(error, options.Version);
        var rules = GetRules(platform, options);
        var classifier = new FrameClassifier(platform, rules, options);

        if (options.FlagSignatureTarget)
            ClearSignatureTargets(error);

        var result = GetSignatureCore(error, platform, rules, classifier, options);
        if (result is null)
            return null;

        result = ApplyGroupingRules(error, platform, rules, result, options);

        if (options.FlagSignatureTarget && result.TargetMethod is not null)
            result.TargetMethod.IsSignatureTarget = true;

        return result;
    }

    /// <summary>
    /// The signature of a log message: its source, level and message pattern, so each kind of message a logger writes
    /// is its own stack. The project's parameterize rules, and its group and split rules on messages, apply.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, string>> GetLogSignature(string? source, string? level, string? message, StackingOptions options)
        => RunWithRuleLimit(o => ComputeLogSignature(source, level, message, o), options);

    private IReadOnlyList<KeyValuePair<string, string>> ComputeLogSignature(string? source, string? level, string? message, StackingOptions options)
    {
        var platform = FallbackPlatform;
        var rules = GetRules(platform, options);
        var data = new List<KeyValuePair<string, string>>(4) { new("Type", Event.KnownTypes.Log) };
        if (!String.IsNullOrWhiteSpace(source))
            data.Add(new("Source", source.Trim()));

        foreach (var rule in rules.GroupingRules)
        {
            if (rule.Type is not null || rule.MatchMessage(message) is null)
                continue;

            options.MatchedRules?.Add(rule.Id);
            if (rule.Action == StackingRuleAction.Group)
                return [data[0], new("Rule", rule.Argument!)];

            data.Add(new("Rule", rule.Argument!));
            break;
        }

        if (NormalizeLogLevel(level) is { } normalizedLevel)
            data.Add(new("Level", normalizedLevel));

        if (GetSignatureMessage(message, null, platform, rules, options) is { } pattern)
            data.Add(new("Message", pattern));

        return data;
    }

    /// <summary>One name for each log level however a logging library spells it.</summary>
    public static string? NormalizeLogLevel(string? level)
    {
        if (String.IsNullOrWhiteSpace(level))
            return null;

        string normalized = level.Trim().ToLowerInvariant();
        return normalized switch
        {
            "verbose" or "trace" or "finest" or "finer" => "trace",
            "debug" or "fine" or "config" => "debug",
            "information" or "info" or "notice" => "info",
            "warning" or "warn" => "warn",
            "error" or "err" or "severe" => "error",
            "critical" or "fatal" or "crit" or "alert" or "emergency" or "emerg" or "panic" => "fatal",
            _ => normalized.Length > 20 ? normalized[..20] : normalized
        };
    }

    /// <summary>
    /// The signature of a 404: the path with ids, hashes and tokens in its segments replaced, so a missing
    /// <c>/products/123</c> and <c>/products/456</c> are one stack.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> GetNotFoundSignature(string? source)
    {
        var data = new List<KeyValuePair<string, string>>(2) { new("Type", Event.KnownTypes.NotFound) };
        if (!String.IsNullOrWhiteSpace(source))
            data.Add(new("Source", MessageParameterizer.ParameterizePath(source.Trim())));

        return data;
    }

    /// <summary>
    /// Group and split rules: the first rule matching the error puts it in the rule's stack (group), or adds the rule's
    /// key to the usual signature (split).
    /// </summary>
    private static StackingResult ApplyGroupingRules(InnerError error, StackingPlatform platform, CompiledStackingRules rules, StackingResult result, StackingOptions options)
    {
        if (rules.GroupingRules.Length == 0)
            return result;

        int remainingChildren = ErrorExtensions.MaximumErrors;
        var tree = GetErrorTree(error, platform, options.Version, ref remainingChildren);
        foreach (var rule in rules.GroupingRules)
        {
            if (!MatchesGroupingRule(tree, rule))
                continue;

            options.MatchedRules?.Add(rule.Id);
            var data = rule.Action == StackingRuleAction.Split
                ? result.SignatureData.Append(new KeyValuePair<string, string>("Rule", rule.Argument!)).ToList()
                : [new KeyValuePair<string, string>("Rule", rule.Argument!)];

            return new StackingResult(data, result.Platform, result.TargetError, result.TargetMethod, result.TypeError) { HasAppFrame = result.HasAppFrame };
        }

        return result;
    }

    /// <summary>
    /// Whether the rule matches any error in the chain. When the chain ends in an aggregate with several children, a
    /// split rule also matches when any child does, but a group rule only when every child does, so an unrelated child
    /// isn't hidden in the rule's stack.
    /// </summary>
    private static bool MatchesGroupingRule(ErrorTree tree, StackingRule rule)
    {
        foreach (var (type, message) in tree.Chain)
        {
            if (rule.MatchesType(type) && rule.MatchMessage(message) is not null)
                return true;
        }

        if (tree.Children.Count == 0)
            return false;

        return rule.Action == StackingRuleAction.Split
            ? tree.Children.Any(c => MatchesGroupingRule(c, rule))
            : tree.Children.All(c => MatchesGroupingRule(c, rule));
    }

    private static ErrorTree GetErrorTree(InnerError error, StackingPlatform platform, int version, ref int remainingChildren)
    {
        var errors = GetChain(error);
        var chain = errors.Select(e => (NormalizeType(platform, e.Type, version), e.Message)).ToList();
        if (errors[^1].InnerErrors is not { Count: > 1 } innerErrors)
            return new ErrorTree(chain, []);

        var children = new List<ErrorTree>(Math.Min(innerErrors.Count, ErrorExtensions.MaximumErrors));
        foreach (var child in innerErrors)
        {
            if (remainingChildren-- <= 0)
                break;

            children.Add(GetErrorTree(child, platform, version, ref remainingChildren));
        }

        return new ErrorTree(chain, children);
    }

    private StackingResult? GetSignatureCore(InnerError root, StackingPlatform platform, CompiledStackingRules rules, FrameClassifier classifier, StackingOptions options)
    {
        var chain = GetChain(root);
        var last = chain[^1];
        if (last.InnerErrors is { Count: > 1 } children)
            return GetAggregateSignature(chain, children, platform, rules, classifier, options);

        int targetIndex = -1;
        Method? targetMethod = null;
        FrameDescription targetDescription = default;
        bool isAppFrame = false;
        if (FindAppFrame(chain, platform, classifier, options) is { } appFrame)
        {
            targetIndex = appFrame.Index;
            targetMethod = appFrame.Method;
            targetDescription = appFrame.Description;
            isAppFrame = true;
        }

        // No app code anywhere: fall back to where the innermost error with frames was thrown (the outermost on a
        // platform with implicit causes, as above), preferring a library
        // frame over the runtime's own (such as node:internal or a PHP internal function), which changes with upgrades
        // and is shared by unrelated errors, and over frames that can't be the cause (Go's recover handler). Errors too
        // general to name the problem (a refused connection) are passed over for the error around them, which says what
        // the app was doing.
        bool[]? usesWrapper = targetMethod is null ? GetUsesWrapper(chain, platform, rules, options) : null;
        for (int pass = 0; pass < 4 && targetMethod is null; pass++)
        {
            bool skipRuntime = pass % 2 == 0;
            bool skipWrapped = pass < 2;
            if (skipWrapped && usesWrapper is null)
                continue;

            for (int step = 0; step < chain.Count && targetMethod is null; step++)
            {
                int index = platform.ImplicitCauses ? step : chain.Count - 1 - step;
                var frames = chain[index].StackTrace;
                if (frames is null || skipWrapped && usesWrapper![index])
                    continue;

                foreach (var frame in frames.Take(StackingPlatform.MaximumFrames))
                {
                    var description = Describe(platform, frame, options.Version);
                    if (!description.IsUsable || skipRuntime && (platform.IsRuntimeFrame(frame, description, options.Version) || platform.IsSkippedFrame(frame, options.Version)))
                        continue;

                    targetIndex = index;
                    targetMethod = frame;
                    targetDescription = description;
                    break;
                }
            }
        }

        if (targetIndex < 0)
        {
            targetIndex = chain.Count - 1;

            // No frames at all: .NET Framework clients send the method that threw.
            if (chain[targetIndex].TargetMethod is { } method && Describe(platform, method, options.Version) is { IsUsable: true } description)
            {
                targetMethod = method;
                targetDescription = description;
                isAppFrame = classifier.Classify(method, description) == FrameKind.App;
            }
        }

        var targetKey = targetMethod is null ? default : platform.GetKey(targetMethod, targetDescription, options.Version);

        // Wrapper errors take their type (and message) from the error they wrap.
        int typeIndex = targetIndex;
        while (typeIndex < chain.Count - 1 && FindTypeRule(rules.UnwrapRules, chain[typeIndex], platform, options))
            typeIndex++;

        // An inner error parsed from text may have no type, or one the platform says isn't an error, and some types are
        // too general to name the problem; use the nearest error around it that does.
        while (typeIndex > 0 && (NormalizeType(platform, chain[typeIndex].Type, options.Version) is null || FindTypeRule(rules.UseWrapperRules, chain[typeIndex], platform, options)))
            typeIndex--;

        var typeError = chain[typeIndex];
        string? type = NormalizeType(platform, typeError.Type, options.Version);

        var data = new List<KeyValuePair<string, string>>(4);
        if (type is not null)
            data.Add(new("ExceptionType", type));

        if (targetMethod is not null)
            data.Add(new("Method", targetKey.Key));

        // Without app code the outer errors are what the app called, so their codes (an AWS error code around a
        // transport error) count too, as do those of the error the type came from.
        // On platforms with implicit causes, the inner errors may be unrelated, so theirs don't.
        int innermostIndex = platform.ImplicitCauses ? Math.Max(targetIndex, typeIndex) : chain.Count - 1;
        AddCodes(data, chain, innermostIndex, isAppFrame ? Math.Min(targetIndex, typeIndex) : 0, platform, rules, options);

        // An error with no type (a crash read from stderr) is only told apart by its message.
        bool useMessage = targetMethod is null || !isAppFrame || !targetKey.IsReliable || type is null || FindTypeRule(rules.IncludeMessageRules, typeError, platform, options);
        if (useMessage)
        {
            string? message = GetSignatureMessage(FirstNonEmpty(typeError.Message, chain[targetIndex].Message, options.EventMessage), type, platform, rules, options);
            if (message is not null)
                data.Add(new("Message", message));
        }

        // UI frameworks report the component an error happened in when its own frames are all framework code.
        if (!isAppFrame && rules.ComponentRules.Length > 0 && GetComponent(chain, platform, rules, classifier, options) is { } component)
            data.Add(new("Component", component));

        // A trace the platform couldn't parse: use its shape, without line numbers, addresses and paths.
        if (targetMethod is null && chain.FindLast(e => e.StackTrace is not { Count: > 0 } && !String.IsNullOrEmpty(e.RawStackTrace)) is { } unparsed
            && platform.GetTraceShape(unparsed.RawStackTrace!, unparsed.Type, unparsed.Message, options.Version) is { } shape)
            data.Add(new("TraceShape", shape));

        if (data.Count == 0)
            return null;

        return new StackingResult(data, platform.Name, chain[targetIndex], targetMethod, typeError) { HasAppFrame = isAppFrame };
    }

    private const int MaximumComponentLines = 100;

    /// <summary>The first component in the app's own code, or the first component when none is.</summary>
    private static string? GetComponent(IReadOnlyList<InnerError> chain, StackingPlatform platform, CompiledStackingRules rules, FrameClassifier classifier, StackingOptions options)
    {
        foreach (var rule in rules.ComponentRules)
        {
            foreach (var error in chain)
            {
                if (error.Data is null || !error.Data.TryGetValue(rule.Data!, out object? value) || value?.ToString() is not { Length: > 0 } componentStack)
                    continue;

                StackingRuleWork.Start(rule);
                StackingRuleWork.Add(componentStack.Length);
                string? first = null;
                foreach (string line in StackingPlatform.EnumerateLines(componentStack).Select(l => l.Trim()).Where(l => l.Length > 0).Take(MaximumComponentLines))
                {
                    if (platform.GetComponentName(line) is not { } component)
                        continue;

                    first ??= component;
                    if (platform.GetComponentFrame(line) is not { } frame)
                        break;

                    var description = Describe(platform, frame, options.Version);
                    if (description.IsUsable && classifier.Classify(frame, description) == FrameKind.App)
                    {
                        first = component;
                        break;
                    }
                }

                if (first is not null)
                {
                    options.MatchedRules?.Add(rule.Id);
                    return first;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Which errors a use-wrapper rule names, or null when none does. The outermost error has nothing around it, so it's
    /// never passed over.
    /// </summary>
    private static bool[]? GetUsesWrapper(IReadOnlyList<InnerError> chain, StackingPlatform platform, CompiledStackingRules rules, StackingOptions options)
    {
        if (rules.UseWrapperRules.Length == 0 || chain.Count < 2)
            return null;

        bool[]? usesWrapper = null;
        for (int index = 1; index < chain.Count; index++)
        {
            if (!FindTypeRule(rules.UseWrapperRules, chain[index], platform, options))
                continue;

            usesWrapper ??= new bool[chain.Count];
            usesWrapper[index] = true;
        }

        return usesWrapper;
    }

    /// <summary>The first rule matching the error's type (and message, when the rule has one), recording it as matched.</summary>
    private static bool FindTypeRule(StackingRule[] rules, InnerError error, StackingPlatform platform, StackingOptions options)
    {
        string? type = NormalizeType(platform, error.Type, options.Version);
        if (type is null)
            return false;

        foreach (var rule in rules)
        {
            if (rule.MatchesType(type) && rule.MatchMessage(error.Message) is not null)
            {
                options.MatchedRules?.Add(rule.Id);
                return true;
            }
        }

        return false;
    }

    private StackingResult? GetAggregateSignature(IReadOnlyList<InnerError> chain, IReadOnlyList<InnerError> children, StackingPlatform platform, CompiledStackingRules rules, FrameClassifier classifier, StackingOptions options)
    {
        // An aggregate stacks with the child whose signature sorts first, so the order the children arrive in doesn't matter.
        StackingResult? first = null;
        foreach (var child in children)
        {
            if (!classifier.TryTakeAggregateChild())
                break;

            var childResult = GetSignatureCore(child, platform, rules, classifier, options with { EventMessage = null });
            if (childResult is not null && (first is null || String.CompareOrdinal(childResult.Hash, first.Hash) < 0))
                first = childResult;
        }

        var aggregate = chain[^1];
        string? aggregateType = NormalizeType(platform, aggregate.Type, options.Version);
        var data = new List<KeyValuePair<string, string>>();
        if (aggregateType is not null)
            data.Add(new("AggregateType", aggregateType));

        // Tasks that failed inside a library: the app's own code is where it waited for them.
        var appFrame = first is { HasAppFrame: true } ? null : FindAppFrame(chain, platform, classifier, options);
        string? appLocation = appFrame is { } frame ? platform.GetKey(frame.Method, frame.Description, options.Version).Key : null;

        if (first is not null)
        {
            // A nested aggregate's child already has an AggregateType; the outermost one is kept.
            foreach (var item in first.SignatureData)
            {
                if (!data.Exists(d => String.Equals(d.Key, item.Key, StringComparison.Ordinal)))
                    data.Add(item.Key is "Method" && appLocation is not null ? new("Method", appLocation) : item);
            }
        }
        else if (GetSignatureMessage(aggregate.Message ?? options.EventMessage, aggregateType, platform, rules, options) is { } message)
            data.Add(new("Message", message));

        if (appLocation is not null && !data.Exists(d => d.Key is "Method"))
            data.Add(new("Method", appLocation));

        if (data.Count == 0)
            return null;

        return new StackingResult(data, platform.Name, appFrame?.Error ?? first?.TargetError ?? aggregate, appFrame?.Method ?? first?.TargetMethod, first?.TypeError ?? aggregate)
        {
            HasAppFrame = appFrame is not null || first is { HasAppFrame: true }
        };
    }

    /// <summary>
    /// The first frame in the app's own code, looking from the innermost error out. Inner errors come first because they
    /// are closest to the cause, except on platforms where any error raised while handling another gets it as its cause
    /// (Ruby): there the outer error is the problem and the inner one is often unrelated.
    /// </summary>
    private static AppFrame? FindAppFrame(IReadOnlyList<InnerError> chain, StackingPlatform platform, FrameClassifier classifier, StackingOptions options)
    {
        for (int step = 0; step < chain.Count; step++)
        {
            int index = platform.ImplicitCauses ? step : chain.Count - 1 - step;
            var frames = chain[index].StackTrace;
            if (frames is null)
                continue;

            foreach (var frame in frames.Take(StackingPlatform.MaximumFrames))
            {
                var description = Describe(platform, frame, options.Version);
                if (description.IsUsable && classifier.Classify(frame, description) == FrameKind.App)
                    return new AppFrame(index, chain[index], frame, description);
            }
        }

        return null;
    }

    private readonly record struct AppFrame(int Index, InnerError Error, Method Method, FrameDescription Description);

    /// <summary>
    /// Describes a frame for rules and keys. A frame with a name or file longer than any real one is left out: the
    /// platforms' name normalizers would spend time on it in proportion to its length squared.
    /// </summary>
    private static FrameDescription Describe(StackingPlatform platform, Method frame, int version)
        => IsOversized(frame.Name) || IsOversized(frame.DeclaringType) || IsOversized(frame.DeclaringNamespace) || IsOversized((frame as StackFrame)?.FileName)
            ? default
            : platform.Describe(frame, version);

    private static string? NormalizeType(StackingPlatform platform, string? type, int version)
        => platform.NormalizeErrorType(type is { Length: > StackingPlatform.MaximumLineLength } ? type[..StackingPlatform.MaximumLineLength] : type, version);

    private static bool IsOversized(string? value) => value is { Length: > StackingPlatform.MaximumLineLength };

    private static string? FirstNonEmpty(params ReadOnlySpan<string?> values)
    {
        foreach (string? value in values)
        {
            if (!String.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    private void AddCodes(List<KeyValuePair<string, string>> data, IReadOnlyList<InnerError> chain, int innermostIndex, int outermostIndex, StackingPlatform platform, CompiledStackingRules rules, StackingOptions options)
    {
        int count = data.Count;
        AddRuleCodes(data, chain, innermostIndex, outermostIndex, platform, rules, options);

        // Without a rule for it, the error's own code (an NSError code, a Node errno name) tells problems apart.
        if (data.Count == count && platform.UsesErrorCodeField)
        {
            for (int index = innermostIndex; index >= outermostIndex && index >= 0; index--)
            {
                if (chain[index].Code is { Length: > 0 and <= 100 } code && !String.IsNullOrWhiteSpace(code))
                {
                    data.Add(new("Code", code.Trim()));
                    break;
                }
            }
        }
    }

    private void AddRuleCodes(List<KeyValuePair<string, string>> data, IReadOnlyList<InnerError> chain, int innermostIndex, int outermostIndex, StackingPlatform platform, CompiledStackingRules rules, StackingOptions options)
    {
        if (rules.CodeRules.Length == 0)
            return;

        // The innermost error's code wins: it is closest to the cause.
        for (int index = innermostIndex; index >= outermostIndex && index >= 0; index--)
        {
            var error = chain[index];
            string? type = NormalizeType(platform, error.Type, options.Version);
            Dictionary<string, object?>? properties = null;
            bool propertiesLoaded = false;

            foreach (var rule in rules.CodeRules)
            {
                if (!rule.MatchesType(type) || data.Exists(d => String.Equals(d.Key, rule.Argument, StringComparison.Ordinal)))
                    continue;

                // A message matcher must match: it either captures the code or narrows which errors the rule reads it from.
                string? messageCode = null;
                if (rule.Message.Count > 0 && (messageCode = rule.MatchMessage(error.Message)) is null)
                    continue;

                string? code = null;
                if (rule.Properties.Count > 0)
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
                            if (TryGetProperty(properties, property, out object? value) && FormatCode(value) is { } formatted && (rule.Value is null || rule.Value.IsMatch(formatted)))
                            {
                                code = formatted;
                                break;
                            }
                        }
                    }
                }

                code ??= messageCode;

                if (String.IsNullOrEmpty(code))
                    continue;

                options.MatchedRules?.Add(rule.Id);
                data.Add(new(rule.Argument!, code));
            }
        }
    }

    private static string? GetSignatureMessage(string? message, string? type, StackingPlatform platform, CompiledStackingRules rules, StackingOptions options)
    {
        if (String.IsNullOrWhiteSpace(message))
            return null;

        // The same error worded differently by each runtime (Safari's "undefined is not an object") reads one way.
        message = platform.NormalizeMessage(message, type, options.Version);
        if (String.IsNullOrWhiteSpace(message))
            return null;

        foreach (var rule in rules.MessageRules)
        {
            if (!rule.MatchesSubmission(options.SubmissionMethod) || !rule.MatchesType(type) || rule.MatchMessage(message) is not { } code)
                continue;

            // The code is what the rule keeps, so it goes in after the variable parts are replaced.
            options.MatchedRules?.Add(rule.Id);
            return MessageParameterizer.Parameterize(rule.Argument, options.Version)?.Replace(MessageGlob.CodeToken, code, StringComparison.OrdinalIgnoreCase);
        }

        // Only the start of the first line reaches the signature, so patterns never run on more than that.
        message = MessageParameterizer.FirstLine(message);
        foreach (var rule in rules.ParameterizeRules)
        {
            if (!rule.MatchesType(type))
                continue;

            string replaced = rule.ParameterizePattern!.Replace(message);
            if (!String.Equals(replaced, message, StringComparison.Ordinal))
            {
                options.MatchedRules?.Add(rule.Id);

                // A placeholder can be longer than the text it replaces; without a limit, rules matching each other's
                // results would grow the message without end.
                message = MessageParameterizer.FirstLine(replaced);
            }
        }

        return MessageParameterizer.Parameterize(message, options.Version);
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

    /// <summary>What reading one property counts as, compared with matching one character.</summary>
    private const int WorkPerProperty = 32;

    /// <summary>A property by name, or by a dotted path into nested objects such as <c>response.status</c>.</summary>
    private static bool TryGetProperty(Dictionary<string, object?> properties, string name, out object? value)
    {
        StackingRuleWork.Add(WorkPerProperty);
        if (properties.TryGetValue(name, out value))
            return true;

        int dot = name.IndexOf('.');
        if (dot <= 0 || !properties.TryGetValue(name[..dot], out object? current))
            return false;

        foreach (string part in name[(dot + 1)..].Split('.'))
        {
            switch (current)
            {
                case JsonElement { ValueKind: JsonValueKind.Object } element:
                    current = null;
                    foreach (var property in element.EnumerateObject())
                    {
                        StackingRuleWork.Add(WorkPerProperty);
                        if (String.Equals(property.Name, part, StringComparison.OrdinalIgnoreCase))
                        {
                            current = property.Value;
                            break;
                        }
                    }

                    break;
                case IDictionary<string, object?> dictionary:
                    StackingRuleWork.Add((long)dictionary.Count * WorkPerProperty);
                    current = dictionary.FirstOrDefault(p => String.Equals(p.Key, part, StringComparison.OrdinalIgnoreCase)).Value;
                    break;
                default:
                    return false;
            }

            if (current is null)
                return false;
        }

        value = current;
        return true;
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

        StackingRuleWork.Add(text?.Length ?? 0);
        if (String.IsNullOrWhiteSpace(text) || text.Length > 100)
            return null;

        return text.Trim();
    }

    /// <summary>
    /// The project's rules followed by the platform's enabled built-in rules: those the project neither turned off nor
    /// overrides. Ids saved before a built-in rule changed still apply to it.
    /// </summary>
    private CompiledStackingRules GetRules(StackingPlatform platform, StackingOptions options)
    {
        var disabled = GetTurnedOffRules(options);
        string disabledKey = disabled.Count == 0 ? String.Empty : String.Join('\n', disabled.Order(StringComparer.Ordinal));
        return (options.ProjectRules.DraftCache ?? _compiledRules).GetOrAdd(options.ProjectRules, options.SettingRules, platform.Name, disabledKey,
            () => new CompiledStackingRules(options.ProjectRules.Rules, GetEnabledRules(platform.Name, disabled), options.SettingRules.Rules));
    }

    private IReadOnlyCollection<string> GetTurnedOffRules(StackingOptions options)
    {
        var overrides = options.ProjectRules.Overrides;
        if (options.DisabledRules.Count == 0 && overrides.Count == 0)
            return [];

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in options.DisabledRules.Concat(overrides))
        {
            if (ResolveBuiltInRuleId(id) is { } current)
                ids.Add(current);
        }

        return ids;
    }

    private IEnumerable<StackingRule> GetEnabledRules(string platform, IReadOnlyCollection<string> disabled)
    {
        if (!_ruleSetsByPlatform.TryGetValue(platform, out var sets))
            return [];

        return disabled.Count == 0
            ? sets.SelectMany(s => s.Rules)
            : sets.Where(s => !disabled.Contains(s.Id)).SelectMany(s => s.Rules).Where(r => !disabled.Contains(r.Id));
    }

    /// <summary>The error and its inner errors, outermost first. A single aggregate child counts as the inner error.</summary>
    internal static List<InnerError> GetChain(InnerError error)
    {
        var chain = new List<InnerError>(4);
        var visited = new HashSet<InnerError>(ReferenceEqualityComparer.Instance);
        InnerError? current = error;
        while (current is not null && chain.Count < ErrorExtensions.MaximumErrors && visited.Add(current))
        {
            chain.Add(current);

            // An aggregate's children are its causes, even when a client also sends the first one as inner.
            if (current.InnerErrors is { Count: > 1 })
                break;

            current = current.InnerErrors is { Count: 1 } single ? single[0] : current.Inner;
        }

        return KeepOutermostAndRoot(chain);
    }

    private static void AddFrames(StackFrameCollection target, List<StackFrame> frames)
    {
        foreach (var frame in frames)
            target.Add(frame);
    }

    private static void ClearSignatureTargets(InnerError error)
    {
        foreach (var current in error.EnumerateErrors())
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

    private static IEnumerable<T> Discover<T>()
        => typeof(StackingEngine).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsClass: true } && typeof(T).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (T)Activator.CreateInstance(t)!);

    /// <summary>
    /// The normalized type and message of each error in a chain, and the children of the aggregate it ends in when that
    /// has several.
    /// </summary>
    private sealed record ErrorTree(IReadOnlyList<(string? Type, string? Message)> Chain, IReadOnlyList<ErrorTree> Children);

    private sealed class FrameClassifier(StackingPlatform platform, CompiledStackingRules rules, StackingOptions options)
    {
        private int _aggregateChildren;

        /// <summary>
        /// Counts an aggregate's child toward the most one signature looks at, over every nested aggregate, so an error
        /// with thousands of them can't hold up the events behind it.
        /// </summary>
        public bool TryTakeAggregateChild() => _aggregateChildren++ < ErrorExtensions.MaximumErrors;

        public FrameKind Classify(Method frame, in FrameDescription description)
        {
            string? qualifiedName = description.QualifiedName;

            // Rules match the name as printed and as normalized, so "<SaveChangesAsync>d__4.MoveNext" matches SaveChangesAsync.
            string? normalizedName = qualifiedName is null ? null : platform.NormalizeQualifiedName(qualifiedName, options.Version);
            if (String.Equals(normalizedName, qualifiedName, StringComparison.Ordinal))
                normalizedName = null;

            var match = new FrameMatch(qualifiedName, normalizedName, platform.GetNamespace(frame), platform.NamespaceSeparator, description.FileName);
            var frameRules = rules.FrameRules;
            for (int index = 0; index < frameRules.Length; index++)
            {
                // Frames a platform knows can't be the cause, such as the recover handler above a Go panic, come after
                // the project's own rules and before the built-in ones.
                if (index == rules.CustomFrameRuleCount && platform.IsSkippedFrame(frame, options.Version))
                    return FrameKind.Library;

                var rule = frameRules[index];
                if (!rule.MatchesFrame(match))
                    continue;

                options.MatchedRules?.Add(rule.Id);
                return rule.FrameKind;
            }

            if (frameRules.Length == rules.CustomFrameRuleCount && platform.IsSkippedFrame(frame, options.Version))
                return FrameKind.Library;

            // Frames no rule matches are the app's own code.
            return FrameKind.App;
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

    /// <summary>The project's own stacking rules.</summary>
    public ProjectStackingRules ProjectRules { get; init; } = ProjectStackingRules.Empty;

    /// <summary>The rules from the project's User Namespaces and Common Methods settings, which come after the built-in rules.</summary>
    public ProjectStackingRules SettingRules { get; init; } = ProjectStackingRules.Empty;

    /// <summary>Built-in rule sets and rules the project turned off, as <c>id</c> or <c>id@revision</c>.</summary>
    public IReadOnlyCollection<string> DisabledRules { get; init; } = [];

    /// <summary>When set, collects the id of every rule that matched while computing the signature.</summary>
    public ICollection<string>? MatchedRules { get; init; }

    /// <summary>Called when the project's rules took too much work for the event, so its signature doesn't use them.</summary>
    public Action? ProjectRulesSkipped { get; init; }

    internal long MaximumRuleWork { get; init; } = StackingRuleWork.MaximumPerEvent;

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

    /// <summary>True when the signature's location is in the app's own code.</summary>
    internal bool HasAppFrame { get; init; }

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
