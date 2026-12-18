using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>The trainee passed the halfway point of the nine-xun course.</summary>
public sealed record TraineeMidtermReportedEvent(GameClock Clock, int ForceId, int OfficerId) : DomainEvent;

/// <summary>
/// Mid-term report. The report belongs to a teaching xun and is published once per student.
/// The extension event (5) suppresses the report.
/// </summary>
internal static class TraineeMidterm
{
    internal const int ReportCountdown = 5;
    /// <summary>The extension event shares its id with the marker that suppresses this report.</summary>
    internal const int ExtensionEventId = 5;

    internal static bool ShouldReport(TraineeRecord record) =>
        record.Stage == TraineeStage.Training && record.Countdown == (record.TrainingDuration + 1) / 2 && record.Countdown < record.TrainingDuration &&
        (record.Flags & TraineeFlags.Away) == 0 && !record.History.Contains(ExtensionEventId);

    internal static void Report(WorldMutation world, List<DomainEvent> events)
    {
        if (!world.Clock.IsXunBoundary) return;
        foreach (var record in world.Simulation.Trainees.OrderBy(t => t.ForceId))
            ReportStudent(world, events, record);
    }

    internal static void ReportStudent(WorldMutation world, List<DomainEvent> events, TraineeRecord record)
    {
        if (!ShouldReport(record)) return;
        string key = $"trainee-midterm/student/{record.OfficerId}";
        if (world.Simulation.ConsumedEventKeys.Any(k => k.Value == key)) return;
        world.SetSimulation(world.Simulation with
        {
            ConsumedEventKeys = world.Simulation.ConsumedEventKeys
                .Append(new PersistentEventKey(key)).OrderBy(k => k.Value, StringComparer.Ordinal)
                .ToImmutableArray()
        });
        if (TrainingStudent.Child(world, record.OfficerId) is { } child)
            events.Add(new ChildMidtermEvent(world.Clock, child.ForceId, child.Id));
        else
            events.Add(new TraineeMidtermReportedEvent(world.Clock, record.ForceId, record.OfficerId));
    }
}
