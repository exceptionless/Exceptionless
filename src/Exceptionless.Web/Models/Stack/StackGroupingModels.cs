using System.ComponentModel.DataAnnotations;
using Exceptionless.Core.Models;
using Exceptionless.Core.Services;

namespace Exceptionless.Web.Models;

/// <summary>Which events go to a stack, and the stacks it has to do with.</summary>
public record StackGrouping
{
    /// <summary>Says in plain words which events go to the stack.</summary>
    public string Explanation { get; init; } = null!;

    /// <summary>The stacks that were merged into this one, newest first. Their events go to this stack until they're separated.</summary>
    public IReadOnlyList<MergedStack> MergedStacks { get; init; } = [];

    /// <summary>Stacks that look like the same problem, most certain first.</summary>
    public IReadOnlyList<SimilarStack> Duplicates { get; init; } = [];

    /// <summary>Stacks that someone said are different from this one, or separated from it. They aren't suggested or merged automatically.</summary>
    public IReadOnlyList<RelatedStack> NotDuplicates { get; init; } = [];

    /// <summary>The stack this one was split from, because it held more than one problem.</summary>
    public RelatedStack? PreviousStack { get; init; }
}

public record RelatedStack
{
    public string Id { get; init; } = null!;

    /// <summary>What the stack is, such as <c>error</c> or <c>log</c>. Stacks can only be merged with others of their type.</summary>
    public string Type { get; init; } = null!;
    public string Title { get; init; } = null!;
    public StackStatus Status { get; init; }
    public long TotalOccurrences { get; init; }
    public DateTime FirstOccurrence { get; init; }
    public DateTime LastOccurrence { get; init; }
}

public record MergedStack : RelatedStack
{
    public DateTime? MergedUtc { get; init; }
}

public record SimilarStack : RelatedStack
{
    /// <summary>Why it looks like the same problem, in plain words.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];
}

/// <summary>Stacks that look like one problem.</summary>
public record DuplicateStackGroup
{
    public string ProjectId { get; init; } = null!;
    public string? ProjectName { get; init; }

    /// <summary>The stack with the most events, which is the best one to keep.</summary>
    public RelatedStack Stack { get; init; } = null!;

    /// <summary>The others, most certain first.</summary>
    public IReadOnlyList<SimilarStack> Duplicates { get; init; } = [];
}

public record MergeStacksRequest
{
    /// <summary>The stacks to merge into this one. Their events move to it, and so do future ones.</summary>
    [Required]
    [MinLength(1)]
    [MaxLength(StackMergeService.MaximumSources)]
    public IReadOnlyList<string> StackIds { get; init; } = [];

    /// <summary>
    /// The message the stacks have in common, with <c>*</c> where it varies, such as <c>User * signed in</c>. When set, future
    /// messages like it go to this stack too. This adds a stacking rule to the project.
    /// </summary>
    [MaxLength(500)]
    public string? MessagePattern { get; init; }
}

public record SeparateStackRequest
{
    /// <summary>The merged stack to bring back. It gets its events back, and isn't suggested as a duplicate anymore.</summary>
    [Required]
    public string StackId { get; init; } = null!;
}

public record NotDuplicateStacksRequest
{
    /// <summary>The stacks that aren't the same problem as this one. They aren't suggested or merged automatically anymore.</summary>
    [Required]
    [MinLength(1)]
    [MaxLength(StackMergeService.MaximumSources)]
    public IReadOnlyList<string> StackIds { get; init; } = [];
}
