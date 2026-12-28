using Exceptionless.Core.Models;
using Exceptionless.Core.Models.BackgroundTasks;
using Exceptionless.Core.Repositories;

namespace Exceptionless.Core.Services.BulkOperations;

/// <summary>
/// Marks future occurrences of stacks as critical or not, exactly like <c>POST</c> and <c>DELETE /stacks/{ids}/mark-critical</c>.
/// </summary>
public class MarkStacksCriticalBulkOperationHandler(IStackRepository stackRepository, StackActionService stackActions) : StackBulkOperationHandler(stackRepository, stackActions)
{
    public const string CriticalParameter = "critical";

    public override string Type => "stacks.mark-critical";

    public override Task<BulkOperationCheckResult> ValidateAsync(BulkOperationRequest request)
    {
        var unknown = RejectUnknownParameters(request, CriticalParameter);
        if (!unknown.IsOk)
            return Task.FromResult(unknown);

        if (!request.Parameters.TryGetValue(CriticalParameter, out string? value) || !TryParse(value, out _))
            return Task.FromResult(BulkOperationCheckResult.Invalid($"parameters.{CriticalParameter}", "Critical must be true or false."));

        return Task.FromResult(Ok);
    }

    public override string Describe(BackgroundTask task)
    {
        TryParse(task.Bulk!.Parameters.GetValueOrDefault(CriticalParameter), out bool critical);
        return $"Mark {Subject(task)} as {(critical ? "critical" : "not critical")}";
    }

    protected override Task ApplyAsync(BackgroundTask task, IReadOnlyCollection<Stack> stacks)
    {
        TryParse(task.Bulk!.Parameters.GetValueOrDefault(CriticalParameter), out bool critical);
        return StackActions.SetCriticalAsync(stacks, critical);
    }

    private static bool TryParse(string? value, out bool critical)
    {
        critical = value is "true";
        return value is "true" or "false";
    }
}
