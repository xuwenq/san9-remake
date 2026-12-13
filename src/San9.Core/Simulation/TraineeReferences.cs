using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Why a promotion record was dropped without a person: 0 the force is gone, 1 it left player control.</summary>
public enum TraineeAbandonReason { ForceGone = 0, NotPlayerControlled = 1 }

/// <summary>
/// The candidate's force stopped being a valid promotion owner, so the record is reset (RE-0149 §引用修复与终止:
/// 培养势力失效或不再满足玩家势力检查时，可显示失踪消息并重置).
/// </summary>
public sealed record TraineeAbandonedEvent(GameClock Clock, int ForceId, int OfficerId, TraineeAbandonReason Reason)
    : DomainEvent;

/// <summary>
/// The reference audit that opens the active phase (RE-0149: 旬处理先遍历记录核对势力及导师／归属对象).
/// Two of the original's three checks live here: the force a record belongs to, and the introducer reference.
/// The mentor is <see cref="TraineeMentors.Repair"/>'s; the host object is not modelled because a candidate has no
/// location before graduation — the remake resolves it from the ruler at conversion time.
/// </summary>
internal static class TraineeReferences
{
    /// <summary>
    /// Drops every record whose force is eliminated or no longer player-controlled. Both are "the force that was
    /// training this person no longer exists as a promotion owner", which the original answers by resetting the
    /// record, so the entity never graduates instead of lingering forever.
    /// </summary>
    internal static void Synchronize(WorldMutation world, List<DomainEvent> events)
    {
        var players = world.Simulation.Controls
            .Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).ToHashSet();
        foreach (var record in world.Simulation.Trainees.OrderBy(t => t.ForceId).ToArray())
        {
            if (Reason(world, record.ForceId, players) is not { } reason) continue;
            world.RemoveTrainee(record.OfficerId);
            events.Add(new TraineeAbandonedEvent(world.Clock, record.ForceId, record.OfficerId, reason));
        }
    }

    /// <summary>
    /// The introducer stays while he still serves the training force. Otherwise the fallback search keeps the first
    /// valid, non-ruler, non-captive person of that force and falls back to the ruler — it is explicitly *not* a
    /// "pick the strongest officer" search, and it rewrites the trigger reference at the same time.
    /// </summary>
    internal static void RefreshReferrers(WorldMutation world)
    {
        var snapshot = Snapshot(world);
        foreach (var record in world.Simulation.Trainees.OrderBy(t => t.ForceId).ToArray())
        {
            if (record.DiscovererId is int id && world.AllOfficers.TryGetValue(id, out var person) &&
                person.IsServing && person.OwnerId == record.ForceId) continue;
            if (FallbackReferrer(snapshot, record.ForceId) is not int replacement) continue;
            if (record.DiscovererId == replacement && record.TriggerOfficerId == replacement) continue;
            world.ReplaceTrainee(record with { DiscovererId = replacement, TriggerOfficerId = replacement });
        }
    }

    /// <summary>
    /// The original's referrer fallback: first serving person of the force that is neither the ruler nor a captive,
    /// and the ruler only when nobody else qualifies. Shared with activation so the two paths cannot drift.
    /// </summary>
    internal static int? FallbackReferrer(WorldSnapshot world, int forceId)
    {
        int? ruler = world.Forces.FirstOrDefault(f => f.Id == forceId)?.LeaderId;
        var serving = world.Officers.Where(p => p.OwnerId == forceId && p.IsServing).OrderBy(p => p.Id).ToArray();
        if (serving.FirstOrDefault(p => p.Id != ruler) is { } first) return first.Id;
        return serving.FirstOrDefault(p => p.Id == ruler)?.Id;
    }

    private static TraineeAbandonReason? Reason(WorldMutation world, int forceId, IReadOnlySet<int> players)
    {
        if (!world.AllForces.TryGetValue(forceId, out var force) || force.IsEliminated)
            return TraineeAbandonReason.ForceGone;
        return players.Contains(forceId) ? null : TraineeAbandonReason.NotPlayerControlled;
    }

    private static WorldSnapshot Snapshot(WorldMutation world) =>
        new(world.Clock, world.Simulation)
        {
            Forces = world.AllForces.Values.ToImmutableArray(),
            Officers = world.Officers.Values.ToImmutableArray()
        };
}
