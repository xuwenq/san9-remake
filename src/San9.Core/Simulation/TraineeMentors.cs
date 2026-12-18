using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>A mentor was unusable and the player's choice was replaced by the fallback search.</summary>
public sealed record TraineeMentorReassignedEvent(GameClock Clock, int ForceId, int OfficerId, int MentorId) : DomainEvent;

/// <summary>Where the candidate is attached while training; follows the mentor, never a mentor who changed forces.</summary>
public sealed record TraineeHost(int? UnitId, int? SettlementId);

/// <summary>
/// Mentor selection and reference repair. The original permits the ruler in the initial and repaired choice, but
/// events 6/8 exclude both the ruler and the previous mentor. A captured, dead or reassigned mentor is cleared and
/// reselected without touching the countdown; the evaluation is always re-derived from the policy.
/// </summary>
internal static class TraineeMentors
{
    /// <summary>The original stores no reference as 0xFFFF; our nullable field also accepts this explicit sentinel.</summary>
    internal const int UnselectedMentorId = -1;

    internal static bool IsUnselected(int? mentorId) => mentorId is null or UnselectedMentorId;

    internal static int EvaluationFor(int policy) => TraineeEvaluation.Initial(policy);

    /// <summary>
    /// Serving, non-captive officers of the force. The ruler is allowed in the initial / repair path and excluded
    /// only by the two student-initiated change events.
    /// </summary>
    internal static ImmutableArray<int> Candidates(WorldSnapshot world, int forceId, bool excludeRuler, int? excludedMentor = null)
    {
        int? ruler = world.Forces.FirstOrDefault(f => f.Id == forceId)?.LeaderId;
        return world.Officers
            .Where(p => p.OwnerId == forceId && p.IsServing && (!excludeRuler || p.Id != ruler) && p.Id != excludedMentor)
            .Select(p => p.Id).Order().ToImmutableArray();
    }

    internal static void Assign(WorldMutation world, int officerId, int mentorId, int policy)
    {
        if (policy is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(policy));
        var record = TrainingStudent.Find(world, officerId) ?? throw new InvalidOperationException("Unknown training student.");
        if (!world.AllOfficers.TryGetValue(mentorId, out var mentor) || !mentor.IsServing ||
            mentor.OwnerId != record.ForceId)
            throw new ArgumentException("The mentor must be a serving officer of the candidate's force.");
        TrainingStudent.Store(world, record with { MentorId = mentorId, Policy = policy, Evaluation = EvaluationFor(policy) });
    }

    /// <summary>
    /// Called at the xun entry after away-return. Only a resolvable-but-broken mentor is repaired, and a paused
    /// record is left alone: RE-0149 repairs only unpaused records, so a captive mentor does not pop a reselection
    /// while the student is away. Returns the officer ids whose mentor was reselected, which blocks their events
    /// for this xun.
    /// </summary>
    internal static ImmutableHashSet<int> Repair(WorldMutation world, List<DomainEvent> events)
    {
        var snapshot = new WorldSnapshot(world.Clock, world.Simulation)
        {
            Forces = world.AllForces.Values.ToImmutableArray(),
            Officers = world.Officers.Values.ToImmutableArray()
        };
        var reselected = ImmutableHashSet.CreateBuilder<int>();
        foreach (var record in world.Simulation.Trainees.ToArray())
        {
            if ((record.Flags & TraineeFlags.Away) != 0) continue;
            if (record.Stage != TraineeStage.Training || record.MentorId is not int mentor) continue;
            if (world.AllOfficers.TryGetValue(mentor, out var officer) && officer.IsServing && officer.OwnerId == record.ForceId) continue;
            var choices = Candidates(snapshot, record.ForceId, excludeRuler: false, excludedMentor: mentor);
            int replacement = choices.FirstOrDefault(UnselectedMentorId);
            world.ReplaceTrainee(record with
            {
                MentorId = replacement, Evaluation = EvaluationFor(record.Policy), PendingMenu = []
            });
            reselected.Add(record.OfficerId);
            if (replacement != UnselectedMentorId)
                events.Add(new TraineeMentorReassignedEvent(world.Clock, record.ForceId, record.OfficerId, replacement));
        }
        return reselected.ToImmutable();
    }

    /// <summary>
    /// Host follows a valid mentor's current unit (or settlement). If the mentor is gone, use the ruler's place.
    /// A mentor who moved to another force is not valid for this candidate, so his new force is never followed.
    /// </summary>
    internal static TraineeHost Host(WorldSnapshot world, TraineeRecord record)
    {
        int? rulerId = world.Forces.FirstOrDefault(f => f.Id == record.ForceId)?.LeaderId;
        if (record.MentorId is int mentor)
        {
            var chosen = world.Officers.FirstOrDefault(p => p.Id == mentor);
            if (chosen is { IsServing: true } && chosen.OwnerId == record.ForceId)
                return new(chosen.UnitId, chosen.SettlementId);
        }
        var ruler = world.Officers.FirstOrDefault(p => p.Id == rulerId && p.IsServing && p.OwnerId == record.ForceId);
        return ruler is null ? new(null, null) : new(ruler.UnitId, ruler.SettlementId);
    }
}
