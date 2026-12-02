using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.EventProcessor.Default;

/// <summary>
/// Computes the stack signature for errors with the project's stacking version. Events with manual stacking
/// information keep it; other events stack by type and source in <see cref="AssignToStackAction"/>.
/// </summary>
[Priority(20)]
public sealed class StackingPlugin : EventProcessorPluginBase
{
    private readonly StackingEngine _engine;
    private readonly StackSignatureCalculator _calculator;
    private readonly ITextSerializer _serializer;
    private readonly TimeProvider _timeProvider;

    public StackingPlugin(StackingEngine engine, StackSignatureCalculator calculator, ITextSerializer serializer, TimeProvider timeProvider, AppOptions options, ILoggerFactory loggerFactory) : base(options, loggerFactory)
    {
        _engine = engine;
        _calculator = calculator;
        _serializer = serializer;
        _timeProvider = timeProvider;
    }

    public override Task EventProcessingAsync(EventContext context)
    {
        if (!context.Event.IsError())
            return Task.CompletedTask;

        var settings = new StackingSettings(GetStringProperty(context, StackSignatureCalculator.UserNamespacesKey), GetStringProperty(context, StackSignatureCalculator.CommonMethodsKey), context.Project.StackingRules);
        bool stackedByError = context.Project.GetStackingVersion() >= StackingVersions.Platform
            ? ApplyPlatformStacking(context, settings)
            : ApplyLegacyStacking(context, settings);

        // After a version change, also compute the signature the previous version used, so the event can find (and
        // move) the stack it used to join.
        if (stackedByError && context.Project.GetStackingTransitionVersion(_timeProvider.GetUtcNow().UtcDateTime) is { } previousVersion)
        {
            var originalSimpleError = context.GetProperty(ErrorParsingPlugin.ConvertedSimpleErrorPropertyName) as SimpleError;
            context.PreviousSignatureHash = _calculator.GetErrorSignatureHash(context.Event, previousVersion, settings, originalSimpleError);
        }

        return Task.CompletedTask;
    }

    private bool ApplyPlatformStacking(EventContext context, StackingSettings settings)
    {
        var error = context.Event.GetError(_serializer, _logger);
        if (error is null)
            return false;

        if (String.IsNullOrWhiteSpace(context.Event.Message))
            context.Event.Message = error.Message;

        if (context.StackSignatureData.Count > 0)
            return false;

        var options = settings.ToOptions(context.Project.GetStackingVersion(), GetStringProperty(context, ErrorParsingPlugin.PlatformPropertyName),
            context.Event.GetSubmissionMethod(), context.Event.Message, flagSignatureTarget: true);
        var result = _engine.GetSignature(error, options);
        if (result is null)
            return false;

        foreach (var (key, value) in result.SignatureData)
            context.StackSignatureData[key] = value;

        context.SignatureHash = result.Hash;

        var targetInfo = result.ToSettingsDictionary();
        if (result.TargetMethod is not null && !targetInfo.ContainsKey("Message"))
            targetInfo.AddItemIfNotEmpty("Message", result.TypeError.Message ?? result.TargetError.Message);

        // A wrapper's message ("An error occurred while saving the entity changes") says nothing about the problem, so the
        // stack is titled with the message of the error the stack is grouped by.
        if (!ReferenceEquals(result.TypeError, error) && !String.IsNullOrWhiteSpace(result.TypeError.Message))
            targetInfo["Title"] = result.TypeError.Message;

        // Write the mutated error back so @target and the flagged frame persist: GetError deserializes a disconnected copy.
        error.SetTargetInfo(targetInfo);
        context.Event.SetError(error);
        return true;
    }

    private bool ApplyLegacyStacking(EventContext context, StackingSettings settings)
    {
        var error = context.Event.GetError(_serializer, _logger);
        if (error is not null)
        {
            if (String.IsNullOrWhiteSpace(context.Event.Message))
                context.Event.Message = error.Message;

            if (context.StackSignatureData.Count > 0)
                return false;

            var signature = LegacyStackSignature.GetErrorSignature(error, _serializer, settings.UserNamespaces, settings.CommonMethods, flagSignatureTarget: true);
            if (signature is null)
                return false;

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
            return !context.StackSignatureData.ContainsKey("NoStackingInformation");
        }

        var simpleError = context.Event.GetSimpleError(_serializer, _logger);
        if (simpleError is null)
            return false;

        if (String.IsNullOrWhiteSpace(context.Event.Message))
            context.Event.Message = simpleError.Message;

        if (context.StackSignatureData.Count > 0)
            return false;

        // The legacy algorithm hashes the whole raw stack trace.
        foreach (var (key, value) in LegacyStackSignature.GetSimpleErrorSignature(simpleError))
            context.StackSignatureData.Add(key, value);

        simpleError.SetTargetInfo(new SettingsDictionary(context.StackSignatureData));
        context.Event.SetSimpleError(simpleError);
        return context.StackSignatureData.Count > 0;
    }

    private static string? GetStringProperty(EventContext context, string name)
        => context.HasProperty(name) ? context.GetProperty(name)?.ToString() : null;
}
