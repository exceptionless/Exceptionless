using Exceptionless.Core.Models;
using McSherry.SemanticVersioning;

namespace Exceptionless.Core.Extensions;

public static class StackExtensions
{
    public static void MarkFixed(this Stack stack, SemanticVersion? version, TimeProvider timeProvider)
    {
        stack.SetStatus(StackStatus.Fixed);
        stack.DateFixed = timeProvider.GetUtcNow().UtcDateTime;
        stack.FixedInVersion = version?.ToString();
        stack.SnoozeUntilUtc = null;
    }

    public static void MarkOpen(this Stack stack)
    {
        stack.SetStatus(StackStatus.Open);
        stack.DateFixed = null;
        stack.FixedInVersion = null;
        stack.SnoozeUntilUtc = null;
    }

    /// <summary>
    /// Changes the status. A status change settles any notification that was waiting for a notifying environment, and replaces a status
    /// taken over from another stack, so every place that
    /// changes a stack's status must use this instead of assigning <see cref="Stack.Status"/>.
    /// </summary>
    public static void SetStatus(this Stack stack, StackStatus status)
    {
        stack.Status = status;
        stack.IsNewNotificationPending = false;
        stack.IsRegressionNotificationPending = false;
        stack.PreviousStackId = null;
    }

    /// <summary>Whether events with the signature go to the stack.</summary>
    public static bool HasSignature(this Stack stack, string signatureHash)
        => String.Equals(stack.SignatureHash, signatureHash, StringComparison.Ordinal) || stack.SignatureAliases?.Contains(signatureHash) == true;

    /// <summary>Every signature whose events go to the stack.</summary>
    public static IEnumerable<string> GetSignatures(this Stack stack) => (stack.SignatureAliases ?? []).Prepend(stack.SignatureHash);

    /// <summary>Whether the stacks were found to be different problems, by a person or because one was split from the other.</summary>
    public static bool IsNotDuplicateOf(this Stack stack, Stack other)
        => stack.NotDuplicateStackIds?.Contains(other.Id) == true || other.NotDuplicateStackIds?.Contains(stack.Id) == true;

    public static Stack ApplyOffset(this Stack stack, TimeSpan offset)
    {
        if (stack.DateFixed.HasValue)
            stack.DateFixed = stack.DateFixed.Value.Add(offset);

        if (stack.FirstOccurrence != DateTime.MinValue)
            stack.FirstOccurrence = stack.FirstOccurrence.Add(offset);

        if (stack.LastOccurrence != DateTime.MinValue)
            stack.LastOccurrence = stack.LastOccurrence.Add(offset);

        return stack;
    }

    public static string? GetTypeName(this Stack stack)
    {
        if (stack.SignatureInfo.TryGetValue("ExceptionType", out string? type) && !String.IsNullOrEmpty(type))
            return type.TypeName();

        return type;
    }

    public static bool IsFixed(this Stack stack)
    {
        return stack.Status == StackStatus.Fixed;
    }

    public static bool Is404(this Stack stack)
    {
        return stack.SignatureInfo.ContainsKey("HttpMethod") && stack.SignatureInfo.ContainsKey("Path");
    }
}
