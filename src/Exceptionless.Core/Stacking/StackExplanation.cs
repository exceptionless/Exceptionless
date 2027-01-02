using Exceptionless.Core.Extensions;
using Exceptionless.Core.Models;

namespace Exceptionless.Core.Stacking;

/// <summary>Says in plain words which events go to a stack.</summary>
public static class StackExplanation
{
    public static string Describe(Stack stack)
    {
        var signature = stack.SignatureInfo;
        string? type = Get("ExceptionType");
        string? method = Get("Method");
        string? message = Get("Message");
        string? source = Get("Source");

        // A rule on its own decides the group; with more, it splits the usual one.
        if (Get("Rule") is { } rule && signature.Count <= (signature.ContainsKey("Type") ? 2 : 1))
            return $"Everything the project's stacking rule “{rule}” matches.";

        string text;
        if (signature.ContainsKey("TraceShape") || signature.ContainsKey("StackTrace"))
            text = $"{GetName(type)} with the same stack trace";
        else if (type is not null || method is not null)
            text = method is null ? GetName(type) : $"{GetName(type)} in {method}";
        else if (Get("Type") is Event.KnownTypes.Log)
            text = source is null ? "Log messages" : $"Log messages from {source}";
        else if (Get("Type") is Event.KnownTypes.NotFound)
            return source is null ? "Requests for pages that don't exist." : $"Requests for {source}, which doesn't exist.";
        else if (signature.ContainsKey("Type"))
            return source is null ? $"Events of type {Get("Type")}." : $"Events of type {Get("Type")} from {source}.";
        else if (message is null)
            return "Your app decides which events belong here.";
        else
            text = "Errors";

        if (Get("Level") is { } level)
            text += $" at level {level}";

        if (message is not null)
            text += $", with the message “{message}”";

        if (Get("Component") is { } component)
            text += $", in the {component} component";

        var codes = signature.Where(s => s.Key is not ("ExceptionType" or "AggregateType" or "Method" or "Message" or "Source" or "Type" or "Level" or "Component" or "TraceShape" or "StackTrace" or "Rule" or Stack.KnownSignatureInfoKeys.TitleBeforeMerge or Stack.KnownSignatureInfoKeys.MessageBeforeMerge) && !String.IsNullOrEmpty(s.Value))
            .Select(s => $"{s.Key} {s.Value}").ToList();
        if (codes.Count > 0)
            text += $", with {String.Join(" and ", codes)}";

        if (Get("Rule") is { } splitRule)
            text += $", that the project's stacking rule “{splitRule}” matches";

        return text + ".";

        string? Get(string key) => signature.TryGetValue(key, out string? value) && !String.IsNullOrWhiteSpace(value) ? value : null;

        static string GetName(string? errorType) => errorType is null ? "Errors" : $"{errorType.TypeName()} errors";
    }
}
