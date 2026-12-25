using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// One-time force shock when its current ruler is captured or killed. Other ruler-succession,
/// force-elimination and alliance rules stay unchanged. Effects are deterministic and only touch
/// settlements and field units owned by the affected force.
/// </summary>
internal static class RulerShock
{
    private const int InstructionTacticId = 22;

    internal static void Apply(WorldMutation world, int forceId, bool killed, bool previouslyCaptured, List<DomainEvent> events)
    {
        if (!world.Forces.TryGetValue(forceId, out var force) || force.IsEliminated || !ForceLifecycle.HasCity(world, forceId)) return;

        // A captured ruler executed later already applied the capture shock; apply only the
        // difference to the stronger kill shock so the two events do not stack.
        int publicOrderLoss = killed ? previouslyCaptured ? 5 : 10 : 5;
        int moraleLoss = killed ? previouslyCaptured ? 5 : 15 : 10;
        int desertPercent = killed ? previouslyCaptured ? 5 : 10 : 5;

        foreach (var settlement in world.Settlements.Values.Where(s => s.OwnerId == forceId).OrderBy(s => s.Id).ToArray())
        {
            int publicOrder = Math.Max(0, settlement.PublicOrder - publicOrderLoss);
            int morale = Math.Max(0, settlement.Morale - moraleLoss);
            uint deserters = (uint)((long)settlement.Soldiers * desertPercent / 100);
            uint soldiers = settlement.Soldiers - deserters;
            if (publicOrder == settlement.PublicOrder && morale == settlement.Morale && soldiers == settlement.Soldiers) continue;
            world.Replace(settlement with { PublicOrder = publicOrder, Morale = morale, Soldiers = soldiers });
        }

        foreach (var unit in world.Units.Values.Where(u => u.OwnerId == forceId).OrderBy(u => u.Id).ToArray())
        {
            int morale = Math.Max(0, unit.Morale - moraleLoss);
            uint deserters = (uint)((long)unit.Soldiers * desertPercent / 100);
            uint soldiers = unit.Soldiers - deserters;
            var next = unit with { Morale = morale, Soldiers = soldiers };
            if (Confused(unit, forceId, world, killed, out int days))
                next = ApplyConfusion(world, next, unit, days, forceId, events);
            if (next != unit) world.Replace(next);
        }
    }

    private static bool Confused(UnitState unit, int forceId, WorldMutation world, bool killed, out int days)
    {
        days = 0;
        if (world.ServingUnitMembers(unit.Id).Any(p => p.OwnerId == forceId && p.LearnedTactics.Contains(InstructionTacticId)))
            return false;
        int leadership = 0;
        if (unit.CommanderId is int commanderId && world.Officers.TryGetValue(commanderId, out var commander) &&
            commander.IsServing && commander.OwnerId == forceId && commander.UnitId == unit.Id)
            leadership = world.Abilities(commander).Leadership;
        if (leadership >= 95) return false;
        days = killed ? leadership >= 85 ? 3 : 6 : leadership >= 85 ? 2 : 4;
        return true;
    }

    private static UnitState ApplyConfusion(WorldMutation world, UnitState next, UnitState previous, int days,
        int forceId, List<DomainEvent> events)
    {
        // Do not cancel an existing rout/disguise; those states already force their own behavior.
        if (previous.Condition is UnitCondition.Routed or UnitCondition.Disguised) return next;
        UnitState result = previous.Condition == UnitCondition.Confused
            ? next with { ConditionDaysRemaining = Math.Max(previous.ConditionDaysRemaining, days) }
            : next with
            {
                Condition = UnitCondition.Confused,
                ConditionDaysRemaining = days,
                HighSpiritsMoralePenaltyPending = false
            };
        if (result.Condition != previous.Condition || result.ConditionDaysRemaining != previous.ConditionDaysRemaining)
            events.Add(new BattleConditionChangedEvent(world.Clock, previous.Id, false, result.Condition,
                result.ConditionDaysRemaining)
            {
                SourceForceId = forceId,
                Target = BattleObjectContext.Capture(world, new(previous.Id, false)),
                PreviousCondition = previous.Condition
            });
        return result;
    }
}
