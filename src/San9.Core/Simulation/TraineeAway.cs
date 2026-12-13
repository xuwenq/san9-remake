using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>A paused trainee came back; <paramref name="Reason"/> is 9 leave, 11 home or 12 travel, 0 otherwise.</summary>
public sealed record TraineeReturnedEvent(GameClock Clock, int ForceId, int OfficerId, int Reason) : DomainEvent;

/// <summary>The return rolls failed and the permanent-loss gate passed; the record is gone, nobody graduates.</summary>
public sealed record TraineeLostEvent(GameClock Clock, int ForceId, int OfficerId, int Reason) : DomainEvent;

/// <summary>
/// Away, return and permanent loss (RE-0149 §暂离、返回与永久失踪). A paused record keeps its countdown; every pass
/// tries <c>P(5×C)</c> and, only if that fails, <c>P(2×righteousness+10)</c> — a first success never consumes the
/// second roll. Whoever is still paused then faces <c>P(100 div (C+3))</c> to be lost for good.
/// </summary>
internal static class TraineeAway
{
    /// <summary>Return reasons the UI knows how to phrase; anything else falls back to the generic return line.</summary>
    private static readonly ImmutableArray<int> ReturnReasons = [9, 11, 12];

    /// <summary>
    /// Clears the pause for every record that makes its return rolls. Returns the officer ids that came back, so the
    /// caller can skip the event tier for them this xun ("返回当次不再出新事件").
    /// </summary>
    internal static ImmutableHashSet<int> Return(WorldMutation world, List<DomainEvent> events)
    {
        var returned = ImmutableHashSet.CreateBuilder<int>();
        foreach (var record in Paused(world))
        {
            string stream = TraineeActivation.StreamName(record.ForceId);
            var random = new TraineeRandom(world.RandomStreamState(stream));
            // Short-circuit is the rule, not an optimisation: the second roll is not drawn when the first passes.
            bool back = random.P(Percent(5 * record.Countdown)) ||
                        random.P(Percent(2 * record.Righteousness + 10));
            world.SetRandomStreamState(stream, random.State);
            if (!back) continue;

            var current = world.Simulation.Trainees.First(t => t.OfficerId == record.OfficerId);
            world.ReplaceTrainee(current with { Flags = current.Flags & ~TraineeFlags.Away });
            events.Add(new TraineeReturnedEvent(world.Clock, record.ForceId, record.OfficerId, ReasonOf(record)));
            returned.Add(record.OfficerId);
        }
        return returned.ToImmutable();
    }

    /// <summary>
    /// Permanent loss for everyone still paused after the return attempt. The record is removed outright: the
    /// original resets its slot and the person never becomes an officer.
    /// </summary>
    internal static ImmutableHashSet<int> Lose(WorldMutation world, List<DomainEvent> events)
    {
        var lost = ImmutableHashSet.CreateBuilder<int>();
        foreach (var record in Paused(world))
        {
            string stream = TraineeActivation.StreamName(record.ForceId);
            var random = new TraineeRandom(world.RandomStreamState(stream));
            bool gone = random.P(Percent(100 / (record.Countdown + 3)));
            world.SetRandomStreamState(stream, random.State);
            if (!gone) continue;

            world.RemoveTrainee(record.OfficerId);
            events.Add(new TraineeLostEvent(world.Clock, record.ForceId, record.OfficerId, ReasonOf(record)));
            lost.Add(record.OfficerId);
        }
        return lost.ToImmutable();
    }

    /// <summary>The pause reason as recorded in the event history; 0 when the latest entry is not a pause event.</summary>
    internal static int ReasonOf(TraineeRecord record)
    {
        int latest = TraineeEvents.LatestHistory(record);
        return ReturnReasons.Contains(latest) ? latest : 0;
    }

    private static ImmutableArray<TraineeRecord> Paused(WorldMutation world) =>
        [.. world.Simulation.Trainees
            .Where(t => t.Stage == TraineeStage.Training && (t.Flags & TraineeFlags.Away) != 0)
            .OrderBy(t => t.ForceId)];

    private static int Percent(int value) => Math.Clamp(value, 0, 100);
}
