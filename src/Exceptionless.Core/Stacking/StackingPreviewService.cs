using Exceptionless.Core.Models;
using Exceptionless.Core.Repositories;
using Foundatio.Repositories;

namespace Exceptionless.Core.Stacking;

/// <summary>
/// Shows what changing a project's stacking version would do, by restacking its most recent errors with the new
/// version and comparing the result with the stacks they are in now.
/// </summary>
public sealed class StackingPreviewService
{
    public const int SampleSize = 1000;
    private const int MaximumExamples = 5;

    private readonly IEventRepository _eventRepository;
    private readonly IStackRepository _stackRepository;
    private readonly StackSignatureCalculator _calculator;

    public StackingPreviewService(IEventRepository eventRepository, IStackRepository stackRepository, StackSignatureCalculator calculator)
    {
        _eventRepository = eventRepository;
        _stackRepository = stackRepository;
        _calculator = calculator;
    }

    public async Task<StackingPreview> PreviewAsync(Project project, Organization? organization, int version)
    {
        var events = await _eventRepository.GetRecentErrorsAsync(project.Id, SampleSize);
        var settings = StackSignatureCalculator.GetSettings(organization, project);

        // Events whose stack doesn't come from the error signature (manual stacking) keep their stack.
        var newStackByEvent = new List<(string StackId, string NewStack)>(events.Count);
        foreach (var ev in events)
        {
            if (String.IsNullOrEmpty(ev.StackId))
                continue;

            bool isManuallyStacked = ev.Data?.ContainsKey(Event.KnownDataKeys.ManualStackingInfo) == true;
            string? hash = isManuallyStacked ? null : _calculator.GetErrorSignatureHash(ev, version, settings);
            newStackByEvent.Add((ev.StackId, hash ?? $"stack:{ev.StackId}"));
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
            MergedStacks = merges.Sum(m => m.Count),
            SplitStacks = splits.Count,
            Merges = merges.Take(MaximumExamples).Select(m => m.Select(id => new StackingPreviewStack(id, titles.GetValueOrDefault(id))).ToList()).ToList(),
            Splits = splits.Take(MaximumExamples).Select(s => new StackingPreviewSplit(new StackingPreviewStack(s.StackId, titles.GetValueOrDefault(s.StackId)), s.NewStacks)).ToList()
        };
    }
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
}

public sealed record StackingPreviewStack(string Id, string? Title);

public sealed record StackingPreviewSplit(StackingPreviewStack Stack, int NewStackCount);
