using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// Computes the stack signature for errors. Log messages stack by source, level and message pattern, and 404s by their path
/// with ids removed. Events with manual stacking information keep it; other events stack by type and source in
/// <see cref="AssignToStackAction"/>. Also computes the signatures the event had before the project's last changes to its
/// stacking settings and Exceptionless's last changes to the built-in rules.
/// </summary>
[Priority(20)]
public sealed class StackingPlugin : EventProcessorPluginBase
{
    private readonly StackingEngine _engine;
    private readonly ITextSerializer _serializer;
    private readonly TimeProvider _timeProvider;

    public StackingPlugin(StackingEngine engine, ITextSerializer serializer, TimeProvider timeProvider, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _engine = engine;
        _serializer = serializer;
        _timeProvider = timeProvider;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        if (!context.Event.IsError())
        {
            if (context.StackSignatureData.Count == 0)
                ApplyEventStacking(context);

            return Task.CompletedTask;
        }

        var settings = StackSignatureCalculator.GetSettings(context.Organization, context.Project);
        try
        {
            ApplyPlatformStacking(context, settings);
        }
        catch (Exception ex)
        {
            // An error the platform code can't handle still has to reach a stack.
            _logger.LogError(ex, "Unable to compute the platform stack signature, using the legacy one: project={ProjectId}: {Message}", context.Project.Id, ex.Message);
            ApplyLegacyStacking(context, settings);
        }

        return Task.CompletedTask;
    }

    private void ApplyPlatformStacking(EventContext context, StackingSettings settings)
    {
        var error = context.Event.GetError(_serializer, _logger);
        if (error is null)
        {
            // A @simple_error that couldn't be parsed is still one.
            ApplyLegacyStacking(context, settings);
            return;
        }

        if (String.IsNullOrWhiteSpace(context.Event.Message))
            context.Event.Message = error.Message;

        if (context.StackSignatureData.Count > 0)
            return;

        string? platform = GetStringProperty(context, ErrorParsingPlugin.PlatformPropertyName);
        string? submissionMethod = context.Event.GetSubmissionMethod();
        var result = _engine.GetSignature(error, settings.ToOptions(platform, submissionMethod, context.Event.Message, flagSignatureTarget: true) with { ProjectRulesSkipped = () => LogRulesSkipped(context) });
        if (result is null)
            return;

        AddPreviousSignatures(context, settings, result.Hash, (engine, previous) => engine.GetSignature(error, previous.ToOptions(platform, submissionMethod, context.Event.Message, flagSignatureTarget: false))?.Hash);

        foreach (var (key, value) in result.SignatureData)
            context.StackSignatureData[key] = value;

        context.SignatureHash = result.Hash;

        // The target describes the error as it happened; the signature's message has its variable parts replaced.
        var targetInfo = result.ToSettingsDictionary();
        targetInfo.Remove("Message");
        targetInfo.AddItemIfNotEmpty("Message", result.TypeError.Message ?? result.TargetError.Message);

        // A wrapper's message ("An error occurred while saving the entity changes") says nothing about the problem, so the
        // stack is titled with the message of the error the stack is grouped by.
        if (!ReferenceEquals(result.TypeError, error) && !String.IsNullOrWhiteSpace(result.TypeError.Message))
            targetInfo[StackingResult.TitleKey] = result.TypeError.Message;

        // Write the mutated error back so @target and the flagged frame persist: GetError deserializes a disconnected copy.
        error.SetTargetInfo(targetInfo);
        context.Event.SetError(error);
    }

    private void ApplyEventStacking(EventContext context)
    {
        var ev = context.Event;
        IReadOnlyList<KeyValuePair<string, string>> data;
        if (ev.IsLog())
        {
            var settings = StackSignatureCalculator.GetSettings(context.Organization, context.Project);
            data = _engine.GetLogSignature(ev.Source, ev.GetLevel(), ev.Message, GetOptions(settings) with { ProjectRulesSkipped = () => LogRulesSkipped(context) });
            AddPreviousSignatures(context, settings, StackingResult.ComputeHash(data), (engine, previous) => StackingResult.ComputeHash(engine.GetLogSignature(ev.Source, ev.GetLevel(), ev.Message, GetOptions(previous))));

            StackingOptions GetOptions(StackingSettings s) => s.ToOptions(null, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false);

            // The stack is one kind of message, so it's titled with the message rather than the source.
            if (data.Any(d => String.Equals(d.Key, "Message", StringComparison.Ordinal)) && !String.IsNullOrWhiteSpace(ev.Message))
            {
                context.StackTitle = MessageParameterizer.FirstLine(ev.Message);
                context.IsLogMessageSignature = true;
            }
        }
        else if (ev.IsNotFound())
        {
            data = StackingEngine.GetNotFoundSignature(ev.Source);
            string? path = data.FirstOrDefault(d => String.Equals(d.Key, "Source", StringComparison.Ordinal)).Value;
            if (path is not null && !String.Equals(path, ev.Source?.Trim(), StringComparison.Ordinal))
                context.StackTitle = path;
        }
        else
        {
            return;
        }

        foreach (var (key, value) in data)
            context.StackSignatureData[key] = value;

        // With only a type and source, the event keeps the hash and so the stack it always had.
        if (data.Any(d => d.Key is not ("Type" or "Source")))
            context.SignatureHash = StackingResult.ComputeHash(data);
    }

    /// <summary>The hashes an error or log message had before, newest first and ahead of its legacy one.</summary>
    private void AddPreviousSignatures(EventContext context, StackingSettings settings, string hash, Func<StackingEngine, StackingSettings, string?> getHash)
    {
        var hashes = new List<string>();
        if (_engine.Previous is { } previousEngine)
            Add(getHash(previousEngine, settings));

        foreach (var previous in StackSignatureCalculator.GetPreviousSettings(context.Organization, context.Project, _timeProvider.GetUtcNow().UtcDateTime))
            Add(getHash(_engine, previous));

        if (hashes.Count > 0)
            context.PreviousSignatureHashes = [.. hashes, .. context.PreviousSignatureHashes];

        void Add(string? previousHash)
        {
            if (previousHash is not null && !String.Equals(previousHash, hash, StringComparison.Ordinal) && !hashes.Contains(previousHash))
                hashes.Add(previousHash);
        }
    }

    /// <summary>For an error the server can't read: stacks it by its whole raw stack trace.</summary>
    private void ApplyLegacyStacking(EventContext context, StackingSettings settings)
    {
        var error = context.Event.GetError(_serializer, _logger);
        if (error is not null)
        {
            if (String.IsNullOrWhiteSpace(context.Event.Message))
                context.Event.Message = error.Message;

            if (context.StackSignatureData.Count > 0)
                return;

            var signature = LegacyStackSignature.GetErrorSignature(error, _serializer, settings.UserNamespaces, settings.CommonMethods, flagSignatureTarget: true);
            if (signature is null)
                return;

            var targetInfo = new SettingsDictionary(signature);
            var stackingTarget = error.GetStackingTarget();
            if (stackingTarget.Error.StackTrace?.Count > 0 && !targetInfo.ContainsKey("Message"))
                targetInfo.AddItemIfNotEmpty("Message", stackingTarget.Error.Message);

            foreach (string key in signature.Keys)
                context.StackSignatureData.Add(key, signature[key]);

            if (LegacyStackSignature.ApplyAngularUnhandledRejection(context.StackSignatureData, error, context.Event.GetSubmissionMethod(), context.Event.Message))
                targetInfo = new SettingsDictionary(context.StackSignatureData);

            error.SetTargetInfo(targetInfo);
            context.Event.SetError(error);
            return;
        }

        var simpleError = context.Event.GetSimpleError(_serializer, _logger);
        if (simpleError is null)
            return;

        if (String.IsNullOrWhiteSpace(context.Event.Message))
            context.Event.Message = simpleError.Message;

        if (context.StackSignatureData.Count > 0)
            return;

        // The legacy algorithm hashes the whole raw stack trace.
        foreach (var (key, value) in LegacyStackSignature.GetSimpleErrorSignature(simpleError))
            context.StackSignatureData.Add(key, value);

        simpleError.SetTargetInfo(new SettingsDictionary(context.StackSignatureData));
        context.Event.SetSimpleError(simpleError);
    }

    private void LogRulesSkipped(EventContext context)
        => _logger.LogWarning("Stacking rules took too long for an event, stacking it without them: project={ProjectId}", context.Project.Id);

    private static string? GetStringProperty(EventContext context, string name)
        => context.HasProperty(name) ? context.GetProperty(name)?.ToString() : null;
}
