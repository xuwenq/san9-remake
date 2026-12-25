using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public enum OfficerDeathCause { NoRetreat, ForceEliminated, Natural, Execution, Duel, HistoricalEvent, Sniping, Melee }

public sealed record OfficerDiedEvent(GameClock Clock, int OfficerId, OfficerDeathCause Cause,
    OfficerStatus PreviousStatus, int? PreviousForceId, int? PreviousSettlementId, int? PreviousRegionId,
    int? PreviousUnitId) : DomainEvent;
public sealed record TreasureDroppedEvent(GameClock Clock, int TreasureId, int PreviousHolderId) : DomainEvent;

/// <summary>Personnel removal within an enclosing death, battle or force transaction.
/// The caller must settle succession, remaining unit occupants and force assets before committing.</summary>
internal static class OfficerDeath
{
    internal static void Resolve(WorldMutation world, int officerId, OfficerDeathCause cause, SimulationRules rules, List<DomainEvent> events,
        bool afterDailyCommands, int? successorId = null)
    {
        var previous = world.Officers[officerId];
        int? recipientForce = previous.Status == OfficerStatus.Captive
            ? previous.UnitId is int detention ? world.Units[detention].OwnerId
                : previous.SettlementId is int prison ? world.Settlements[prison].OwnerId : null
            : previous.OwnerId;
        bool ruler = previous.OwnerId is int owner && world.Forces[owner].LeaderId == officerId;
        if (!Remove(world, officerId, cause, rules.Personnel, events, afterDailyCommands, out int? treasureDropRegionId)) return;
        if (previous.UnitId is int unit && world.Units.ContainsKey(unit) &&
            !world.Officers.Values.Any(p => p.UnitId == unit && p.IsServing))
            BattleAftermath.TerminateUnit(world, unit, null, rules, events);
        if (ruler && previous.OwnerId is int force &&
            ForceLifecycle.HasCity(world, force) &&
            (successorId is int chosen ? world.Officers[chosen] : RulerSuccession.Automatic(world, force, previous)) is { } successor)
            RulerSuccession.Commit(world, force, previous.Id, successor.Id, events);
        if (previous.OwnerId is int affected) GovernanceLifecycle.Reconcile(world, new HashSet<int> { affected }, rules, events, afterDailyCommands);
        int? recipient = recipientForce is int recipientOwner && !world.Forces[recipientOwner].IsEliminated
            ? world.Forces[recipientOwner].LeaderId : null;
        SettleTreasures(world, officerId, recipient, treasureDropRegionId, events);
        world.MaintainLeadership(events);
        ResolutionPipeline.CheckConquest(world, events);
    }

    internal static bool Remove(WorldMutation world, int officerId, OfficerDeathCause cause,
        PersonnelRulebook places, List<DomainEvent> events, bool afterDailyCommands, out int? treasureDropRegionId)
    {
        var previous = world.Officers[officerId];
        // Preserve the service place before task, unit and force cleanup removes its references.
        treasureDropRegionId = PersonnelLocations.ServicePlace(world, previous) ?? previous.RegionId;
        if (previous.Status == OfficerStatus.Dead) return false;
        bool ruler = previous.OwnerId is int rulerOwner && world.Forces.TryGetValue(rulerOwner, out var rulerForce) &&
            rulerForce.LeaderId == officerId;
        events.Add(new OfficerDiedEvent(world.Clock, officerId, cause, previous.Status, previous.OwnerId,
            previous.SettlementId, previous.RegionId, previous.UnitId));
        PersonnelTransitions.CancelMissions(world, officerId, "person-died", events, places, afterDailyCommands);
        foreach (var force in world.Forces.Values.Where(f => f.AdviserId == officerId).ToArray())
            world.Replace(force with { AdviserId = null });
        // 配偶记录供守寡与累计婚礼费用使用。移除指向死者的其他关系，保留与第三人的全部关系。
        foreach (var other in world.AllOfficers.Values.Where(p => p.Id != officerId &&
            OfficerRelations.HasRelation(p.Relations, officerId)).ToArray())
        {
            world.Replace(other with
            {
                Relations = other.Relations!.Value.Where(r => r.OtherId != officerId ||
                    r.Kind == OfficerRelationKind.Spouse).ToImmutableArray()
            });
        }
        world.Replace(OfficerRelations.UnlinkAll(world.Officers[officerId]) with
        {
            Status = OfficerStatus.Dead, StatusStartYear = world.Clock.Year,
            OwnerId = null, SettlementId = null, RegionId = null, UnitId = null,
            OfficeId = null, IsCommander = false, Acted = true,
            EquippedTacticId = null, TacticCooldown = 0, RewardedThisXun = false,
            HasRecruitmentPoliticsBonus = false
        });
        if (previous.OwnerId is int owner && world.Forces[owner].LeaderId == officerId)
            AllianceDiplomacy.RulerDied(world, owner, events);
        if (ruler && previous.OwnerId is int shockForce && cause is not (OfficerDeathCause.ForceEliminated or OfficerDeathCause.Natural) &&
            world.Forces.TryGetValue(shockForce, out var shocked) && !shocked.IsEliminated)
            RulerShock.Apply(world, shockForce, killed: true, previouslyCaptured: previous.Status == OfficerStatus.Captive, events);
        return true;
    }

    // Called after the enclosing transaction has resolved the final recipient, if any.
    internal static void SettleTreasures(WorldMutation world, int officerId, int? recipientId,
        int? treasureDropRegionId, List<DomainEvent> events)
    {
        if (world.Officers[officerId].Status != OfficerStatus.Dead)
            throw new InvalidOperationException("Only a deceased person's belongings can be settled here.");
        OfficerState? recipient = recipientId is int id ? world.Officers[id] : null;
        if (recipient is not null && (recipient.Status == OfficerStatus.Dead || recipient.OwnerId is null))
            throw new InvalidOperationException("Invalid death treasure recipient.");
        foreach (var treasure in world.Treasures.Values.Where(t => t.HolderId == officerId).OrderBy(t => t.Id).ToArray())
        {
            if (recipient is not null)
                PersonnelTreasures.Transfer(world, treasure, recipient.Id, recipient.OwnerId!.Value, "person-died", events);
            else
                PersonnelTreasures.Drop(world, treasure, treasureDropRegionId, events);
        }
    }
}
