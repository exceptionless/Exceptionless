using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Exceptionless.Core.Extensions;
using Exceptionless.Core.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Pipeline;

/// <summary>
/// The base class for a pipeline service.
/// </summary>
/// <typeparam name="TContext">The type used as the context for the pipeline.</typeparam>
/// <typeparam name="TAction">The base type of the pipeline action to run in this pipeline.</typeparam>
/// <remarks>
/// The pipeline works by executing actions (classes) that have a common base class in a series.
/// To setup a pipeline, you have to have a context class that will hold all the common data for the pipeline.
/// You also have to have a common base class that inherits <see cref="IPipelineContext"/> for all your actions.
/// The pipeline looks for all types that inherit that action base class to run.
/// </remarks>
public abstract class PipelineBase<TContext, TAction> where TAction : class, IPipelineAction<TContext> where TContext : IPipelineContext
{
    protected static readonly ConcurrentDictionary<Type, IList<Type>> _actionTypeCache = new();
    private readonly IServiceProvider _serviceProvider;
    private readonly AppOptions _options;
    private readonly ActionEntry[] _actions;
    protected readonly string _metricPrefix;
    protected readonly ILogger _logger;

    public PipelineBase(IServiceProvider serviceProvider, AppOptions options, ILoggerFactory loggerFactory)
    {
        _serviceProvider = serviceProvider;
        _options = options;

        var type = GetType();
        _metricPrefix = String.Concat(type.Name.ToLowerInvariant(), ".");
        _logger = loggerFactory.CreateLogger(type);

        _actions = LoadDefaultActions();
    }

    /// <summary>
    /// Runs all the actions of the pipeline with the specified context.
    /// </summary>
    /// <param name="context">The context to run the actions with.</param>
    public virtual async Task<TContext> RunAsync(TContext context)
    {
        await RunAsync([context]);
        return context;
    }

    /// <summary>
    /// Runs all the specified actions with the specified context.
    /// </summary>
    /// <param name="contexts">The context to run the actions with.</param>
    public virtual async Task<ICollection<TContext>> RunAsync(ICollection<TContext> contexts)
    {
        PipelineRunning(contexts);

        for (int i = 0; i < _actions.Length; i++)
        {
            var contextsToProcess = GetActiveContexts(contexts);
            if (contextsToProcess is null)
                break;

            var entry = _actions[i];
            long startTimestamp = Stopwatch.GetTimestamp();
            try
            {
                await entry.Action.ProcessBatchAsync(contextsToProcess);
            }
            finally
            {
                entry.Timer.RecordElapsed(startTimestamp);
            }

            if (!HasActiveContext(contextsToProcess))
                break;
        }

        foreach (var ctx in contexts)
            ctx.IsProcessed = !ctx.IsCancelled && !ctx.HasError;

        PipelineCompleted(contexts);

        return contexts;
    }

    private static ICollection<TContext>? GetActiveContexts(ICollection<TContext> contexts)
    {
        int totalCount = contexts.Count;
        if (totalCount == 0)
            return null;

        int activeCount = 0;
        foreach (var ctx in contexts)
        {
            if (!ctx.IsCancelled && !ctx.HasError)
                activeCount++;
        }

        if (activeCount == 0)
            return null;

        if (activeCount == totalCount)
            return contexts;

        var active = new List<TContext>(activeCount);
        foreach (var ctx in contexts)
        {
            if (!ctx.IsCancelled && !ctx.HasError)
                active.Add(ctx);
        }

        return active;
    }

    private static bool HasActiveContext(ICollection<TContext> contexts)
    {
        foreach (var ctx in contexts)
        {
            if (!ctx.IsCancelled && !ctx.HasError)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Called before any pipeline modules are run.
    /// </summary>
    /// <param name="contexts">The context the modules will run with.</param>
    protected virtual void PipelineRunning(ICollection<TContext> contexts) { }

    /// <summary>
    /// Called after all pipeline modules have run.
    /// </summary>
    /// <param name="contexts">The context the modules ran with.</param>
    protected virtual void PipelineCompleted(ICollection<TContext> contexts) { }

    /// <summary>
    /// Gets the types that are subclasses of <typeparamref name="TAction"/>.
    /// </summary>
    /// <returns>An enumerable list of action types in priority order to run for the pipeline.</returns>
    protected virtual IList<Type> GetActionTypes()
    {
        return _actionTypeCache.GetOrAdd(typeof(TAction), t => TypeHelper.GetDerivedTypes<TAction>().SortByPriority());
    }

    private ActionEntry[] LoadDefaultActions()
    {
        var actionTypes = GetActionTypes();
        var actions = new List<ActionEntry>(actionTypes.Count);
        foreach (var type in actionTypes)
        {
            if (_options.DisabledPipelineActions.Contains(type.Name, StringComparer.InvariantCultureIgnoreCase))
            {
                _logger.LogWarning("Pipeline Action {Name} is currently disabled and won't be executed", type.Name);
                continue;
            }

            try
            {
                var action = (IPipelineAction<TContext>)_serviceProvider.GetRequiredService(type);
                var timer = AppDiagnostics.GetOrCreateTimer(String.Concat(_metricPrefix, action.Name.ToLowerInvariant()));
                actions.Add(new ActionEntry(action, timer));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to instantiate Pipeline Action of type {TypeFullName}: {Message}", type.FullName, ex.Message);
                throw;
            }
        }

        return actions.ToArray();
    }

    private readonly record struct ActionEntry(IPipelineAction<TContext> Action, Histogram<double> Timer);
}
