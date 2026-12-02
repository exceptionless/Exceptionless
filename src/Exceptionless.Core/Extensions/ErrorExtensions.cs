using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Extensions;

public static class ErrorExtensions
{
    public static void SetTargetInfo(this Error error, SettingsDictionary targetInfo)
    {
        error.Data ??= new DataDictionary();
        error.Data[Error.KnownDataKeys.TargetInfo] = targetInfo;
    }

    public static void SetTargetInfo(this SimpleError error, SettingsDictionary targetInfo)
    {
        error.Data ??= new DataDictionary();
        error.Data[Error.KnownDataKeys.TargetInfo] = targetInfo;
    }

    public static StackingTarget GetStackingTarget(this Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        InnerError? targetError = error;
        while (targetError is not null)
        {
            var frame = targetError.StackTrace?.FirstOrDefault(st => st.IsSignatureTarget.GetValueOrDefault());
            if (frame is not null)
                return new StackingTarget
                {
                    Error = targetError,
                    Method = frame
                };

            if (targetError.TargetMethod is not null && targetError.TargetMethod.IsSignatureTarget.GetValueOrDefault())
                return new StackingTarget
                {
                    Error = targetError,
                    Method = targetError.TargetMethod
                };

            targetError = targetError.Inner;
        }

        // fallback to default
        var defaultError = error.GetInnermostError();
        var defaultMethod = defaultError.StackTrace?.FirstOrDefault();
        if (defaultMethod is null && error.StackTrace is { Count: > 0 })
        {
            defaultMethod = error.StackTrace?.FirstOrDefault();
            defaultError = error;
        }

        return new StackingTarget
        {
            Error = defaultError,
            Method = defaultMethod
        };
    }

    public static StackingTarget? GetStackingTarget(this Event ev, ITextSerializer serializer, ILogger logger)
    {
        var error = ev.GetError(serializer, logger);
        return error?.GetStackingTarget();
    }

    /// <summary>
    /// Converts a <c>@simple_error</c> into an <c>@error</c> whose raw stack traces the server can parse.
    /// </summary>
    public static Error ToError(this SimpleError simpleError)
    {
        var error = new Error();
        CopyTo(simpleError, error);
        return error;

        static void CopyTo(SimpleError source, InnerError target)
        {
            target.Type = source.Type;
            target.Message = source.Message;
            target.RawStackTrace = source.StackTrace;
            target.Data = source.Data;
            target.StackTrace = [];

            if (source.Inner is not null)
            {
                target.Inner = new InnerError();
                CopyTo(source.Inner, target.Inner);
            }
        }
    }

    public static InnerError GetInnermostError(this InnerError error)
    {
        ArgumentNullException.ThrowIfNull(error);

        var current = error;
        while (current.Inner is not null)
            current = current.Inner;

        return current;
    }
}

public record StackingTarget
{
    public required Method? Method { get; init; }
    public required InnerError Error { get; init; }
}
