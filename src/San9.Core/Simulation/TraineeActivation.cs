using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>A waiting candidate passed the activation roll and entered the nine-xun training phase.</summary>
public sealed record TraineeActivatedEvent(GameClock Clock, int ForceId, int OfficerId) : DomainEvent;

/// <summary>
/// Activation at the force-action entry. The original build requires ten elapsed days, an upper-ten-day date, a
/// living ruler, at least one non-captive officer, and an untouched waiting record; a failed roll keeps the record
/// for the next xun. One roll per force per day is recorded as a consumed event key, so save/load cannot reroll it.
/// </summary>
internal static class TraineeActivation
{
    internal static string StreamName(int forceId) => $"trainee/{forceId}";

    internal static bool DateGate(GameClock clock, GameClock started) =>
        clock.Day <= 10 && clock.DayNumber - started.DayNumber >= 10;

    /// <summary>q = max(100 - 20*G - P, 3). G counts formal graduates still serving this force, not all history.</summary>
    internal static int Chance(int generated, int persons) => Math.Max(100 - 20 * generated - persons, 3);

    internal static void TryActivate(WorldMutation world, List<DomainEvent> events)
    {
        var clock = world.Clock;
        if (!DateGate(clock, world.Simulation.Started) &&
            !(world.Companion.TraineeEveryXun && clock.IsXunBoundary && clock.DayNumber - world.Simulation.Started.DayNumber >= 10)) return;
        // Build one read-only view and use it for every gate, so the snapshot-tested helpers are the ones the
        // real entry point calls — no second copy of the eligibility rules can drift out of sync.
        var snapshot = new WorldSnapshot(clock, world.Simulation)
        {
            Forces = world.AllForces.Values.ToImmutableArray(),
            Officers = world.Officers.Values.ToImmutableArray()
        };
        foreach (var record in world.Simulation.Trainees
            .Where(t => t.Stage == TraineeStage.WaitingForActivation).OrderBy(t => t.ForceId).ToArray())
        {
            if (!TraineeMentors.IsUnselected(record.MentorId) || record.TriggerCode == 0 || record.TriggerOfficerId is null ||
                !HasRuler(snapshot, record.ForceId) || !HasAvailablePerson(snapshot, record.ForceId)) continue;
            string key = $"trainee-activation/{record.ForceId}/{clock.DayNumber}";
            if (world.Simulation.ConsumedEventKeys.Any(k => k.Value == key)) continue;
            world.SetSimulation(world.Simulation with
            {
                ConsumedEventKeys = world.Simulation.ConsumedEventKeys
                    .Append(new PersistentEventKey(key)).OrderBy(k => k.Value, StringComparer.Ordinal).ToImmutableArray()
            });
            string name = StreamName(record.ForceId);
            var random = new TraineeRandom(world.RandomStreamState(name));
            int chance = Chance(PromotedCount(world, record.ForceId), Persons(world, record.ForceId));
            // 先掷骰再判定，保证开启"必定激活"时随机流仍照常推进（确定性/存档重放不受影响）。
            int roll = random.R(100);
            bool activated = world.Companion.TraineeAlwaysActivate || roll < chance;
            world.SetRandomStreamState(name, random.State);
            if (!activated) continue;
            Activate(world, events, snapshot, record);
        }
    }

    internal static void Activate(WorldMutation world, List<DomainEvent> events, WorldSnapshot snapshot, TraineeRecord record)
    {
        world.ReplaceTrainee(record with
        {
            Stage = TraineeStage.Training,
            TrainingDuration = world.Simulation.Periods.Trainee,
            Countdown = world.Simulation.Periods.Trainee,
            Evaluation = record.Policy == 2 ? 2 : 1,
            DiscovererId = RefreshDiscoverer(snapshot, record)
        });
        events.Add(new TraineeActivatedEvent(world.Clock, record.ForceId, record.OfficerId));
    }

    /// <summary>Ruler gate over a snapshot; the same helper is used by the live entry point and by gate tests.</summary>
    internal static bool HasRuler(WorldSnapshot world, int forceId)
    {
        var force = world.Forces.FirstOrDefault(f => f.Id == forceId);
        if (force?.LeaderId is not int leader) return false;
        var ruler = world.Officers.FirstOrDefault(p => p.Id == leader);
        return ruler is { IsServing: true } && ruler.OwnerId == forceId;
    }

    internal static bool HasAvailablePerson(WorldSnapshot world, int forceId) =>
        world.Officers.Any(p => p.OwnerId == forceId && p.IsServing);

    private static int Persons(WorldMutation world, int forceId) =>
        world.Officers.Values.Count(p => p.OwnerId == forceId);

    /// <summary>
    /// G of <c>q = max(100 − 20*G − P, 3)</c>: how many graduates still serve the force. A graduate who died, was
    /// captured for good or changed sides stops discounting it, which is what "still serving" means in the original.
    /// </summary>
    internal static int PromotedCount(WorldMutation world, int forceId) =>
        world.Simulation.PromotedOfficers.Count(id =>
            world.AllOfficers.TryGetValue(id, out var officer) && officer.IsServing && officer.OwnerId == forceId);

    /// <summary>The original refreshes the referrer before opening the mentor choice; a dangling one falls back to
    /// the first serving non-ruler, then to the ruler — the same rule the xun audit uses.</summary>
    private static int? RefreshDiscoverer(WorldSnapshot world, TraineeRecord record)
    {
        int? previous = record.DiscovererId;
        if (previous is int id && world.Officers.FirstOrDefault(p => p.Id == id) is { IsServing: true } officer &&
            officer.OwnerId == record.ForceId) return id;
        return TraineeReferences.FallbackReferrer(world, record.ForceId);
    }
}
