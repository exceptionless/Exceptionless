namespace Exceptionless.Core.Stacking.Rules;

/// <summary>
/// Counts how much text a project's own rules are matched against while one signature is computed, so rules that are
/// slow on a large event can't hold up the events of other projects. It counts characters rather than time: the same
/// event always gets the same signature, however busy the server is.
/// </summary>
/// <remarks>Computing a signature is synchronous, so the count is kept per thread. Built-in rules aren't counted.</remarks>
internal static class StackingRuleWork
{
    /// <summary>
    /// The most work the project's rules may do for one event: characters times pattern positions. About a tenth of a
    /// second.
    /// </summary>
    public const long MaximumPerEvent = 100_000_000;

    [ThreadStatic] private static bool _isLimited;
    [ThreadStatic] private static bool _isProjectRule;
    [ThreadStatic] private static long _remaining;

    /// <summary>
    /// Runs <paramref name="compute"/> with the limit. Returns false, without a result, when the project's rules went over it.
    /// </summary>
    public static bool TryRun<T>(Func<T> compute, long maximum, out T? result)
    {
        _isLimited = true;
        _isProjectRule = false;
        _remaining = maximum;
        try
        {
            result = compute();
            return true;
        }
        catch (LimitExceededException)
        {
            result = default;
            return false;
        }
        finally
        {
            _isLimited = false;
        }
    }

    /// <summary>Says whose rule is about to be matched.</summary>
    public static void Start(StackingRule rule) => _isProjectRule = rule.IsProjectRule;

    public static void Add(long work)
    {
        if (_isLimited && _isProjectRule && (_remaining -= work) < 0)
            throw new LimitExceededException();
    }

    private sealed class LimitExceededException : Exception;
}
