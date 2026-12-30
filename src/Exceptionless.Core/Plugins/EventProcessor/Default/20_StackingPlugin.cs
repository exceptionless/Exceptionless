using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// Computes the stack signature for errors with the project's stacking version. With platform-aware stacking, log
/// messages stack by source, level and message pattern, and 404s by their path with ids removed. Events with manual
/// stacking information keep it; other events stack by type and source in <see cref="AssignToStackAction"/>.
/// </summary>
[Priority(20)]
public sealed class StackingPlugin : EventProcessorPluginBase
{
    private readonly StackingEngine _engine;
    private readonly ITextSerializer _serializer;

    public StackingPlugin(StackingEngine engine, ITextSerializer serializer, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _engine = engine;
        _serializer = serializer;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        if (!context.Event.IsError())
        {
            if (context.StackSignatureData.Count == 0 && context.Project.GetStackingVersion() >= StackingVersions.Platform)
                ApplyEventStacking(context);

            return Task.CompletedTask;
        }

        var settings = StackSignatureCalculator.GetSettings(context.Organization, context.Project);
        if (context.Project.GetStackingVersion() < StackingVersions.Platform)
        {
            ApplyLegacyStacking(context, settings);
            return Task.CompletedTask;
        }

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

        var options = settings.ToOptions(context.Project.GetStackingVersion(), GetStringProperty(context, ErrorParsingPlugin.PlatformPropertyName),
            context.Event.GetSubmissionMethod(), context.Event.Message, flagSignatureTarget: true) with
        { ProjectRulesSkipped = () => LogRulesSkipped(context) };
        var result = _engine.GetSignature(error, options);
        if (result is null)
            return;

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
            var options = new StackingSettings(null, null, context.Project.StackingRules, context.Project.DisabledStackingRules)
                .ToOptions(context.Project.GetStackingVersion(), null, ev.GetSubmissionMethod(), ev.Message, flagSignatureTarget: false) with
            { ProjectRulesSkipped = () => LogRulesSkipped(context) };

            data = _engine.GetLogSignature(ev.Source, ev.GetLevel(), ev.Message, options);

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

        // With only a type and source, the event keeps the hash and so the stack it had before platform-aware stacking.
        if (data.Any(d => d.Key is not ("Type" or "Source")))
            context.SignatureHash = StackingResult.ComputeHash(data);
    }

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
