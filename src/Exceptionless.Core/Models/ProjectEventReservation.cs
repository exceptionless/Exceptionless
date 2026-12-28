namespace Exceptionless.Core.Models;

/// <summary>
/// The events of one post that fit under its project's monthly cap.
/// </summary>
/// <param name="EventCount">The number of events to process, counted from the start of the post.</param>
public readonly record struct ProjectEventReservation(int EventCount)
{
    /// <summary>The number of slots held in the project's count. Zero when the project has no cap.</summary>
    internal int ReservedCount { get; init; }
    internal string CountKey { get; init; } = String.Empty;
    internal string PostKey { get; init; } = String.Empty;
}
