using System.Diagnostics;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking.Rules;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Shows what changing a project's stacking rules would do, by stacking its most recent errors with the draft and the saved
/// rules and comparing the results.
/// </summary>
public sealed class StackingPreviewService
{
    public const int SampleSize = 1000;

    /// <summary>How many recent errors <see cref="GetRecentPlatformsAsync"/> looks at.</summary>
    public const int PlatformSampleSize = 200;
    private const int MaximumExamples = 5;

    /// <summary>What says an event's platform: ingestion saves it on the error, and clients send their name.</summary>
    private static readonly string[] _platformDataKeys = [$"{Event.KnownDataKeys.Error}.platform", Event.KnownDataKeys.SubmissionClient];

    /// <summary>A preview restacks events for this long and reports on the ones it got to.</summary>
    private static readonly TimeSpan _maximumDuration = TimeSpan.FromSeconds(10);

    private readonly IEventRepository _eventRepository;
    private readonly IStackRepository _stackRepository;
    private readonly StackSignatureCalculator _calculator;
    private readonly ILogger _logger;

    public StackingPreviewService(IEventRepository eventRepository, IStackRepository stackRepository, StackSignatureCalculator calculator, ILogger<StackingPreviewService> logger)
    {
        _eventRepository = eventRepository;
        _stackRepository = stackRepository;
        _calculator = calculator;
        _logger = logger;
    }

    /// <summary>The platforms of the project's recent errors, most common first, so settings can show their rules first.</summary>
    public async Task<IReadOnlyList<string>> GetRecentPlatformsAsync(Project project)
    {
        var platforms = new List<string>(PlatformSampleSize);
        await foreach (var events in _eventRepository.GetRecentErrorsAsync(project.Id, PlatformSampleSize, _platformDataKeys))
            platforms.AddRange(events.Select(GetPlatform).OfType<string>());

        return platforms
            .CountBy(platform => platform, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key)
            .ToList();
    }

    /// <summary>
    /// Stacks recent errors with draft rules, compares that with how the saved rules stack them, and reports how often each
    /// rule matched.
    /// </summary>
    public async Task<StackingPreview> TestRulesAsync(Project project, Organization? organization, string? rules, IReadOnlyCollection<string> disabledRules)
    {
        // Comparing with the stacks the errors are in would blame this change for an earlier one.
        var saved = StackSignatureCalculator.GetSettings(organization, project);
        var draft = saved with { DraftRules = ProjectStackingRules.CreateDraft(rules), DisabledRules = disabledRules };
        var hits = new Dictionary<string, int>(StringComparer.Ordinal);
        var matched = new HashSet<string>(StringComparer.Ordinal);

        // Which stack each event is in and would be in, by signature. Events that don't stack by their error, such as
        // manually stacked ones, keep their stack.
        var stackedEvents = new List<(string CurrentStack, string NewStack)>(SampleSize);
        var stackIds = new Dictionary<string, string>(StringComparer.Ordinal);
        long started = Stopwatch.GetTimestamp();
        await foreach (var events in _eventRepository.GetRecentErrorsAsync(project.Id, SampleSize, StackSignatureCalculator.DataKeys))
        {
            foreach (var ev in events)
            {
                if (IsOutOfTime())
                    break;

                if (String.IsNullOrEmpty(ev.StackId))
                    continue;

                matched.Clear();
                string savedStack = $"stack:{ev.StackId}";
                string currentStack, newStack;
                try
                {
                    newStack = _calculator.GetErrorSignatureHash(ev, draft, matched) ?? savedStack;
                    currentStack = _calculator.GetErrorSignatureHash(ev, saved) ?? savedStack;
                }
                catch (Exception ex)
                {
                    // One event the engine can't read doesn't take the preview down.
                    LogUnreadable(ev, ex);
                    continue;
                }

                stackedEvents.Add((currentStack, newStack));

                // Events are newest first, so a current stack is shown as the one its latest event is in.
                stackIds.TryAdd(currentStack, ev.StackId);
                foreach (string id in matched)
                    hits[id] = hits.GetValueOrDefault(id) + 1;
            }

            if (IsOutOfTime())
                break;
        }

        var merges = stackedEvents.GroupBy(e => e.NewStack)
            .Select(g => g.Select(e => e.CurrentStack).Distinct().ToList())
            .Where(stacks => stacks.Count > 1)
            .ToList();

        var splits = stackedEvents.GroupBy(e => e.CurrentStack)
            .Select(g => (CurrentStack: g.Key, NewStacks: g.Select(e => e.NewStack).Distinct().Count()))
            .Where(s => s.NewStacks > 1)
            .ToList();

        var mergeExamples = merges.Take(MaximumExamples).Select(m => m.Select(stack => stackIds[stack]).Distinct().ToList()).ToList();
        var splitExamples = splits.Take(MaximumExamples).Select(s => (StackId: stackIds[s.CurrentStack], s.NewStacks)).DistinctBy(s => s.StackId).ToList();
        var exampleStackIds = mergeExamples.SelectMany(m => m).Concat(splitExamples.Select(s => s.StackId)).Distinct().ToArray();
        var titles = exampleStackIds.Length > 0
            ? (await _stackRepository.GetByIdsAsync(exampleStackIds)).ToDictionary(s => s.Id, s => s.Title)
            : [];

        return new StackingPreview
        {
            EventsSampled = stackedEvents.Count,
            StacksBefore = stackIds.Count,
            StacksAfter = stackedEvents.Select(e => e.NewStack).Distinct().Count(),
            MergedStacks = merges.SelectMany(m => m).Distinct().Count(),
            SplitStacks = splits.Count,
            Merges = mergeExamples.Select(m => m.Select(id => new StackingPreviewStack(id, titles.GetValueOrDefault(id))).ToList()).ToList(),
            Splits = splitExamples.Select(s => new StackingPreviewSplit(new StackingPreviewStack(s.StackId, titles.GetValueOrDefault(s.StackId)), s.NewStacks)).ToList(),
            RuleHits = hits.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => new StackingRuleHits(h.Key, h.Value)).ToList()
        };

        bool IsOutOfTime() => Stopwatch.GetElapsedTime(started) > _maximumDuration;
    }

    private string? GetPlatform(PersistentEvent ev)
    {
        try
        {
            return _calculator.GetPlatform(ev);
        }
        catch (Exception ex)
        {
            LogUnreadable(ev, ex);
            return null;
        }
    }

    private void LogUnreadable(PersistentEvent ev, Exception ex)
        => _logger.LogError(ex, "Unable to restack event {EventId}, leaving it out: {Message}", ev.Id, ex.Message);
}

public sealed record StackingPreview
{
    /// <summary>How many recent errors were restacked.</summary>
    public int EventsSampled { get; init; }

    /// <summary>How many stacks the sampled errors are in with the saved rules.</summary>
    public int StacksBefore { get; init; }

    /// <summary>How many stacks the sampled errors would be in.</summary>
    public int StacksAfter { get; init; }

    /// <summary>How many current stacks would be combined with another stack.</summary>
    public int MergedStacks { get; init; }

    /// <summary>How many current stacks would be divided into more than one stack.</summary>
    public int SplitStacks { get; init; }

    /// <summary>Examples of current stacks that would be combined, one list per combined stack.</summary>
    public IReadOnlyList<IReadOnlyList<StackingPreviewStack>> Merges { get; init; } = [];

    /// <summary>Examples of current stacks that would be divided.</summary>
    public IReadOnlyList<StackingPreviewSplit> Splits { get; init; } = [];

    /// <summary>
    /// How many sampled errors each rule matched, by rule id (<c>custom:line</c> for the project's own rules). Rules that matched nothing are left out.
    /// </summary>
    public IReadOnlyList<StackingRuleHits> RuleHits { get; init; } = [];
}

/// <summary>How many sampled errors a stacking rule matched.</summary>
public sealed record StackingRuleHits(string Id, int Events);

public sealed record StackingPreviewStack(string Id, string? Title);

public sealed record StackingPreviewSplit(StackingPreviewStack Stack, int NewStackCount);
