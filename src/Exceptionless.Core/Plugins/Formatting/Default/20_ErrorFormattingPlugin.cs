using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;
using Exceptionless.Core.Models.Data;
using Exceptionless.Core.Pipeline;
using Exceptionless.Core.Stacking;
using Foundatio.Serializer;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Plugins.Formatting;

[Priority(20)]
public sealed class ErrorFormattingPlugin : FormattingPluginBase
{
    public ErrorFormattingPlugin(ITextSerializer serializer, AppOptions options, ILoggerFactory loggerFactory) : base(serializer, options, loggerFactory) { }

    private bool ShouldHandle(PersistentEvent ev)
    {
        return ev.IsError() && ev.HasError();
    }

    public override string? GetStackTitle(PersistentEvent ev)
    {
        if (!ShouldHandle(ev))
            return null;

        var error = ev.GetError(_serializer, _logger);
        if (error?.Data?.ContainsKey(Error.KnownDataKeys.TargetInfo) == true
            && error.Data.GetValue<SettingsDictionary>(Error.KnownDataKeys.TargetInfo, _serializer)?.GetString(StackingResult.TitleKey, null) is { Length: > 0 } title)
            return title;

        return error?.Message;
    }

    public override SummaryData? GetStackSummaryData(Stack stack)
    {
        if (stack.SignatureInfo is null || !stack.SignatureInfo.ContainsKey("ExceptionType"))
            return null;

        var data = new Dictionary<string, object?>();
        if (stack.SignatureInfo.TryGetValue("ExceptionType", out string? value) && !String.IsNullOrEmpty(value))
        {
            data.Add("Type", value.TypeName());
            data.Add("TypeFullName", value);
        }

        if (stack.SignatureInfo.TryGetValue("Method", out value) && !String.IsNullOrEmpty(value))
        {
            data.Add("Method", GetMethodDisplayName(value));
            data.Add("MethodFullName", value);
        }

        if (stack.SignatureInfo.TryGetValue("Message", out value) && !String.IsNullOrEmpty(value))
            data.Add("Message", value);

        if (stack.SignatureInfo.TryGetValue("Path", out value) && !String.IsNullOrEmpty(value))
            data.Add("Path", value);

        return new SummaryData { Id = stack.Id, TemplateKey = "stack-error-summary", Data = data };
    }

    /// <summary>
    /// The short name of a signature's method: <c>PlaceOrderAsync</c> for .NET's <c>Acme.Orders.OrderService.PlaceOrderAsync</c>,
    /// and <c>submitOrder</c> for JavaScript's <c>src/cart/checkout.ts:submitOrder</c> (or the file name when there is no function).
    /// </summary>
    internal static string GetMethodDisplayName(string method)
    {
        // Objective-C: "-[OrderService submit:with:]".
        if (method.Length > 3 && method[0] is '-' or '+' && method[1] == '[' && method[^1] == ']')
            return method[(method.IndexOf(' ') is var space and > 0 ? space + 1 : 2)..^1];

        method = RemoveParameters(method);
        if (method.Contains('/') || method.Contains(':'))
        {
            // Legacy source-mapped locations end with ":line:column".
            string location = method;
            int colon = location.LastIndexOf(':');
            while (colon > 0 && colon < location.Length - 1 && location.AsSpan(colon + 1).IndexOfAnyExceptInRange('0', '9') < 0)
            {
                location = location[..colon];
                colon = location.LastIndexOf(':');
            }

            // A colon before the last slash is a scheme ("webpack://", "https://"), not the function separator.
            int slash = location.LastIndexOf('/');
            if (colon > slash && colon < location.Length - 1)
                return location[(colon + 1)..];

            return slash >= 0 && slash < location.Length - 1 ? location[(slash + 1)..] : location;
        }

        // A lambda is named after the method it's in: "GetTotals.lambda", or "handler.func" for Go.
        int end = method.Length;
        int start = method.LastIndexOf('.') + 1;
        while (start > 1 && method.AsSpan(start, end - start) is "lambda" or "func")
        {
            end = start - 1;
            start = method.LastIndexOf('.', end - 1) + 1;
        }

        return method[start..];
    }

    /// <summary>The method without the parameter list it ends with, which may hold types with dots or Swift's argument labels.</summary>
    private static string RemoveParameters(string method)
    {
        if (!method.EndsWith(')'))
            return method;

        int depth = 0;
        for (int index = method.Length - 1; index > 0; index--)
        {
            if (method[index] == ')')
                depth++;
            else if (method[index] == '(' && --depth == 0)
                return method[..index];
        }

        return method;
    }

    public override SummaryData? GetEventSummaryData(PersistentEvent ev)
    {
        if (!ShouldHandle(ev))
            return null;

        var stackingTarget = ev.GetStackingTarget(_serializer, _logger);
        if (stackingTarget?.Error is null)
            return null;

        var data = new Dictionary<string, object?> { { "Message", ev.Message } };
        AddUserIdentitySummaryData(data, ev.GetUserIdentity(_serializer, _logger));

        if (!String.IsNullOrEmpty(stackingTarget.Error.Type))
        {
            data.Add("Type", stackingTarget.Error.Type.TypeName());
            data.Add("TypeFullName", stackingTarget.Error.Type);
        }

        if (stackingTarget.Method is not null)
        {
            data.Add("Method", stackingTarget.Method.Name);
            data.Add("MethodFullName", stackingTarget.Method.GetFullName());
        }

        var requestInfo = ev.GetRequestInfo(_serializer, _logger);
        if (!String.IsNullOrEmpty(requestInfo?.Path))
            data.Add("Path", requestInfo.Path);

        return new SummaryData { Id = ev.Id, TemplateKey = "event-error-summary", Data = data };
    }

    public override MailMessageData? GetEventNotificationMailMessageData(PersistentEvent ev, Project project, bool isCritical, bool isNew, bool isRegression)
    {
        if (!ShouldHandle(ev))
            return null;

        var error = ev.GetError(_serializer, _logger);
        var stackingTarget = error?.GetStackingTarget(_serializer);
        if (stackingTarget?.Error is null)
            return null;

        string? errorTypeName = null;
        if (!String.IsNullOrEmpty(stackingTarget.Error.Type))
            errorTypeName = stackingTarget.Error.Type.TypeName().Truncate(60);

        string errorType = !String.IsNullOrEmpty(errorTypeName) ? errorTypeName : "Error";
        string notificationType = String.Concat(errorType, " occurrence");
        if (isNew)
            notificationType = String.Concat(!isCritical ? "New " : "new ", errorType);
        else if (isRegression)
            notificationType = String.Concat(errorType, " regression");

        if (isCritical)
            notificationType = String.Concat("Critical ", notificationType);

        notificationType = InEnvironment(notificationType, ev, project);
        string subject = String.Concat(notificationType, ": ", stackingTarget.Error.Message).Truncate(120);
        var data = new Dictionary<string, object?> { { "Message", stackingTarget.Error.Message?.Truncate(60) } };
        if (!String.IsNullOrEmpty(errorTypeName))
            data.Add("Type", errorTypeName);

        if (stackingTarget.Method?.Name is not null)
            data.Add("Method", stackingTarget.Method.Name.Truncate(60));

        var requestInfo = ev.GetRequestInfo(_serializer, _logger);
        if (requestInfo is not null)
            data.Add("Url", requestInfo.GetFullPath(true, true, true));

        return new MailMessageData { Subject = subject, Data = data };
    }

    public override SlackMessage? GetSlackEventNotification(PersistentEvent ev, Project project, bool isCritical, bool isNew, bool isRegression)
    {
        if (!ShouldHandle(ev))
            return null;

        var error = ev.GetError(_serializer, _logger);
        var stackingTarget = error?.GetStackingTarget(_serializer);
        if (stackingTarget?.Error is null)
            return null;

        string? errorTypeName = null;
        if (!String.IsNullOrEmpty(stackingTarget.Error.Type))
            errorTypeName = stackingTarget.Error.Type.TypeName().Truncate(60);

        string errorType = !String.IsNullOrEmpty(errorTypeName) ? errorTypeName : "error";
        string notificationType = String.Concat(errorType, " occurrence");
        if (isNew)
            notificationType = String.Concat("new ", errorType);
        else if (isRegression)
            notificationType = String.Concat(errorType, " regression");

        if (isCritical)
            notificationType = String.Concat("critical ", notificationType);

        var attachment = new SlackMessage.SlackAttachment(ev, _serializer, _logger)
        {
            Color = "#BB423F",
            Fields =
            [
                new() { Title = "Message", Value = stackingTarget.Error.Message?.Truncate(60) }
            ]
        };

        if (!String.IsNullOrEmpty(errorTypeName))
            attachment.Fields.Add(new SlackMessage.SlackAttachmentFields { Title = "Type", Value = errorTypeName });

        if (stackingTarget.Method?.Name is not null)
            attachment.Fields.Add(new SlackMessage.SlackAttachmentFields { Title = "Method", Value = stackingTarget.Method.Name.Truncate(60) });

        AddDefaultSlackFields(ev, attachment.Fields);
        notificationType = InEnvironment(notificationType, ev, project);
        string subject = $"[{EscapeSlack(project.Name)}] A {EscapeSlack(notificationType)}: *{GetSlackEventUrl(ev.Id, stackingTarget.Error.Message?.Truncate(120))}*";
        return new SlackMessage(subject)
        {
            Attachments = [attachment]
        };
    }
}
