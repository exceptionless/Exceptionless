using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Extensions;

public static class ErrorExtensions
{
    /// <summary>The most errors looked at in one event, over every inner and aggregate error.</summary>
    internal const int MaximumErrors = 100;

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

    /// <summary>The error, its inner errors and its aggregate errors, depth first.</summary>
    internal static IEnumerable<InnerError> EnumerateErrors(this InnerError error)
    {
        var stack = new Stack<InnerError>();
        var visited = new HashSet<InnerError>(ReferenceEqualityComparer.Instance);
        stack.Push(error);
        int count = 0;
        while (stack.Count > 0 && count++ < MaximumErrors)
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

    /// <summary>
    /// The error and frame the event is stacked by. An aggregate's child without frames has no frame to mark, so it's
    /// found by the target information saved with the error, which needs a <paramref name="serializer"/> to read.
    /// </summary>
    public static StackingTarget GetStackingTarget(this Error error, ITextSerializer? serializer = null)
    {
        ArgumentNullException.ThrowIfNull(error);

        bool isAggregate = false;
        foreach (var targetError in error.EnumerateErrors())
        {
            isAggregate |= targetError.InnerErrors is { Count: > 1 };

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
        }

        if (isAggregate && serializer is not null && error.Data?.ContainsKey(Error.KnownDataKeys.TargetInfo) == true
            && error.Data.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, serializer) is { } targetInfo && targetInfo.TryGetValue("Message", out string? message)
            && error.EnumerateErrors().FirstOrDefault(e => String.Equals(e.Message, message, StringComparison.Ordinal)) is { } child)
            return new StackingTarget
            {
                Error = child,
                Method = child.StackTrace?.FirstOrDefault()
            };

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
        return error?.GetStackingTarget(serializer);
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
