using System.Diagnostics;
using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Exceptionless.Core.Stacking.Rules;
using Foundatio.Repositories;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Shows what changing a project's stacking version or rules would do, by restacking its most recent errors and
/// comparing the result with the stacks they are in now.
/// </summary>
public sealed class StackingPreviewService
{
    public const int SampleSize = 1000;

    /// <summary>How many recent errors <see cref="GetRecentPlatformsAsync"/> looks at.</summary>
    public const int PlatformSampleSize = 200;
    private const int MaximumExamples = 5;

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

    /// <summary>Restacks recent errors with a stacking version and the project's rules (with its Common Methods converted on an upgrade).</summary>
    public Task<StackingPreview> PreviewAsync(Project project, Organization? organization, int version)
    {
        var settings = StackSignatureCalculator.GetSettings(organization, project);
        if (version >= StackingVersions.Platform && project.GetStackingVersion() < StackingVersions.Platform)
            settings = settings with { Rules = LegacyStackingSettings.GetRulesAfterUpgrade(settings.CommonMethods, settings.Rules) };

        return PreviewAsync(project, version, settings, collectRuleHits: false);
    }

    /// <summary>The platforms of the project's recent errors, most common first, so settings can show their rules first.</summary>
    public async Task<IReadOnlyList<string>> GetRecentPlatformsAsync(Project project)
    {
        var events = await _eventRepository.GetRecentErrorsAsync(project.Id, PlatformSampleSize);
        return events.Select(GetPlatform)
            .OfType<string>()
            .CountBy(platform => platform, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key)
            .ToList();
    }

    /// <summary>
    /// Restacks recent errors with draft rules and reports how often each rule matched. A project still on legacy
    /// stacking is tested with platform-aware stacking, which rules apply to.
    /// </summary>
    public Task<StackingPreview> TestRulesAsync(Project project, Organization? organization, string? rules, IReadOnlyCollection<string> disabledRules)
    {
        int version = Math.Max(project.GetStackingVersion(), StackingVersions.Platform);
        var settings = StackSignatureCalculator.GetSettings(organization, project) with { Rules = rules, DisabledRules = disabledRules };
        return PreviewAsync(project, version, settings, collectRuleHits: true);
    }

    private async Task<StackingPreview> PreviewAsync(Project project, int version, StackingSettings settings, bool collectRuleHits)
    {
        var events = await _eventRepository.GetRecentErrorsAsync(project.Id, SampleSize);
        var hits = new Dictionary<string, int>(StringComparer.Ordinal);
        var matched = collectRuleHits ? new HashSet<string>(StringComparer.Ordinal) : null;

        // Events whose stack doesn't come from the error signature (manual stacking) keep their stack.
        var newStackByEvent = new List<(string StackId, string NewStack)>(events.Count);
        long started = Stopwatch.GetTimestamp();
        foreach (var ev in events)
        {
            if (Stopwatch.GetElapsedTime(started) > _maximumDuration)
                break;

            if (String.IsNullOrEmpty(ev.StackId))
                continue;

            bool isManuallyStacked = ev.Data?.ContainsKey(Event.KnownDataKeys.ManualStackingInfo) == true;
            matched?.Clear();
            string? hash;
            try
            {
                hash = isManuallyStacked ? null : _calculator.GetErrorSignatureHash(ev, version, settings, matched);
            }
            catch (Exception ex)
            {
                // One event the engine can't read doesn't take the preview down.
                LogUnreadable(ev, ex);
                continue;
            }

            newStackByEvent.Add((ev.StackId, hash ?? $"stack:{ev.StackId}"));
            if (matched is not null)
            {
                foreach (string id in matched)
                    hits[id] = hits.GetValueOrDefault(id) + 1;
            }
        }

        var merges = newStackByEvent.GroupBy(e => e.NewStack)
            .Select(g => g.Select(e => e.StackId).Distinct().ToList())
            .Where(stackIds => stackIds.Count > 1)
            .ToList();

        var splits = newStackByEvent.GroupBy(e => e.StackId)
            .Select(g => (StackId: g.Key, NewStacks: g.Select(e => e.NewStack).Distinct().Count()))
            .Where(s => s.NewStacks > 1)
            .ToList();

        var exampleStackIds = merges.Take(MaximumExamples).SelectMany(m => m).Concat(splits.Take(MaximumExamples).Select(s => s.StackId)).Distinct().ToArray();
        var titles = exampleStackIds.Length > 0
            ? (await _stackRepository.GetByIdsAsync(exampleStackIds)).ToDictionary(s => s.Id, s => s.Title)
            : [];

        return new StackingPreview
        {
            Version = version,
            EventsSampled = newStackByEvent.Count,
            StacksBefore = newStackByEvent.Select(e => e.StackId).Distinct().Count(),
            StacksAfter = newStackByEvent.Select(e => e.NewStack).Distinct().Count(),
            MergedStacks = merges.SelectMany(m => m).Distinct().Count(),
            SplitStacks = splits.Count,
            Merges = merges.Take(MaximumExamples).Select(m => m.Select(id => new StackingPreviewStack(id, titles.GetValueOrDefault(id))).ToList()).ToList(),
            Splits = splits.Take(MaximumExamples).Select(s => new StackingPreviewSplit(new StackingPreviewStack(s.StackId, titles.GetValueOrDefault(s.StackId)), s.NewStacks)).ToList(),
            RuleHits = hits.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => new StackingRuleHits(h.Key, h.Value)).ToList()
        };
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
    /// <summary>The stacking version the preview restacked with.</summary>
    public int Version { get; init; }

    /// <summary>How many recent errors were restacked.</summary>
    public int EventsSampled { get; init; }

    /// <summary>How many stacks the sampled errors are in now.</summary>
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
    /// When testing rules: how many sampled errors each rule matched, by rule id (<c>custom:line</c> for the project's
    /// own rules). Rules that matched nothing are left out.
    /// </summary>
    public IReadOnlyList<StackingRuleHits> RuleHits { get; init; } = [];
}

/// <summary>How many sampled errors a stacking rule matched.</summary>
public sealed record StackingRuleHits(string Id, int Events);

public sealed record StackingPreviewStack(string Id, string? Title);

public sealed record StackingPreviewSplit(StackingPreviewStack Stack, int NewStackCount);
