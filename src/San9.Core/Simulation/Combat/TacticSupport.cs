using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record TacticHealingEvent(GameClock Clock, BattleSource Source, int TargetUnitId, uint RecoveredSoldiers,
    ImmutableArray<int> HealedOfficers, bool ConditionCleared) : DomainEvent
{
    public int? TacticId { get; init; }
    public int? ActorId { get; init; }
    public TacticOccurrence? Occurrence { get; init; }
}

internal static class TacticSupport
{
    internal static void AdvanceDay(WorldMutation world, SimulationRules rules, List<DomainEvent> events)
    {
        if (rules.Military is not { } military) return;
        foreach (int id in world.Units.Keys.Order().ToArray())
        {
            if (world.Simulation.TerminalReason is not null) return;
            if (!world.Units.TryGetValue(id, out var source) ||
                military.TacticFormation(source) is not { Tactics: { } profile } formation) continue;
            var members = world.ServingUnitMembers(id).Where(p => p.OwnerId == source.OwnerId)
                .OrderBy(p => military.Rank(source, p.Id)).ThenBy(p => p.Id).ToArray();
            var candidates = members.Where(p => p.Injury == 0 && p.TacticCooldown == 0 && p.EquippedTacticId is int tacticId &&
                military.Tactics[tacticId] is var tactic && tactic.Effect is TacticEffect.Inspire or TacticEffect.Heal &&
                tactic.CompatibleFormations.Contains(formation.Id) && MilitaryTactics.HasTactic(world, source.OwnerId, [p.Id], tacticId, rules.Treasures))
                .Select(p => new { Officer = p, Tactic = military.Tactics[p.EquippedTacticId!.Value] })
                .Select(p => new { p.Officer, p.Tactic, Targets = Targets(world, new(source.Id, false), p.Tactic, rules) })
                .Where(p => p.Targets.Length > 0).ToArray();
            if (candidates.Length == 0) continue;
            bool cheatSeize = OfficerPersonalizationRules.AnyFlag(world.Companion, members.Select(p => p.Id), OfficerTraitFlags.AlwaysSeizeOpportunity);
            if (!cheatSeize && !TacticCombat.Roll(world, "military-tactic-support-opportunity",
                Math.Min(100, (profile.AutomaticOpportunityChance ?? profile.OpportunityChance) +
                    (source.Condition == UnitCondition.HighSpirits ? 5 : 0)))) continue;
            foreach (var candidate in candidates)
            {
                if (!TacticCombat.Roll(world, "military-tactic-support-member", TacticCombat.AllocationChance(world,
                    military.Rank(source, candidate.Officer.Id), members.Length, false, candidate.Officer, candidate.Tactic))) continue;
                Resolve(world, new(id, false), candidate.Officer, candidate.Tactic, candidate.Targets, members, rules, events);
                break;
            }
        }
    }

    internal static void Resolve(WorldMutation world, BattleSource source, OfficerState actor, TacticRule tactic,
        int[] targets, OfficerState[] members, SimulationRules rules, List<DomainEvent> events,
        BattleSource? opponent = null, CombatExchangeDamage? damage = null)
    {
        var military = rules.Military!;
        world.Replace(world.Officers[actor.Id] with { TacticCooldown = CompanionBattleRules.Cooldown(world, source, tactic, actor.Id) });
        bool inspireGarrison = tactic.Effect == TacticEffect.Inspire && source.IsSettlement;
        var activation = TacticOccurrence.Capture(world, source,
            new(inspireGarrison ? MilitaryOrderKind.AttackSettlement : MilitaryOrderKind.AttackUnit,
                null, inspireGarrison ? source.Id : null) { UnitId = inspireGarrison ? null : targets[0] }, tactic, military);
        events.Add(new TacticActivatedEvent(world.Clock, source.Id, source.IsSettlement, targets[0],
            inspireGarrison, tactic.Id, [new(actor.Id, tactic.Id)], false, 10)
        {
            Occurrence = activation,
            Opponent = opponent is { } combatOpponent ? BattleObjectContext.Capture(world, combatOpponent) : null
        });
        if (opponent is { } enemy)
            MilitaryCombat.CommitOrdinary(world, source, enemy, damage, military, events);
        int proficiency = actor.TacticProficiencies[tactic.Category!.Value];
        int intelligence = world.Abilities(actor).Intelligence;
        double powerMultiplier = OfficerPersonalizationRules.PowerMultiplier(world.Companion, actor.Id);
        foreach (int targetId in targets)
        {
            if (tactic.Effect == TacticEffect.Inspire)
            {
                int previous = source.Morale(world);
                int gain = powerMultiplier == 1 ? TacticMath.InspireMorale(proficiency, intelligence, tactic.Power) :
                    Math.Max(1, (int)Math.Round(TacticMath.InspireMorale(proficiency, intelligence, tactic.Power) * powerMultiplier, MidpointRounding.AwayFromZero));
                int morale = Math.Min(100, previous + gain);
                source.Reward(world, 0, morale - previous);
                events.Add(new TacticMoraleChangedEvent(world.Clock, source.Id, source.IsSettlement, previous, morale, tactic.Id, activation));
            }
            else
            {
                var target = world.Units[targetId];
                var occurrence = TacticOccurrence.Capture(world, source,
                    new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = targetId }, tactic, military);
                uint capacity = UnitSoldierCapacity.Remaining(target.Soldiers, UnitSoldierCapacity.Read(world, target, rules.Governance, military));
                uint baseRecovered = TacticMath.HealSoldiers(proficiency, intelligence, tactic.Power, target.Wounded, capacity);
                uint recovered = powerMultiplier == 1 ? baseRecovered :
                    Math.Min(Math.Min(target.Wounded, capacity), (uint)Math.Round(baseRecovered * powerMultiplier, MidpointRounding.AwayFromZero));
                bool highSpirits = target.Condition == UnitCondition.HighSpirits;
                bool clear = !highSpirits && (target.Condition != UnitCondition.Normal || target.ConditionDaysRemaining > 0);
                world.Replace(target with
                {
                    Soldiers = target.Soldiers + recovered,
                    Wounded = target.Wounded - recovered,
                    Condition = highSpirits ? target.Condition : UnitCondition.Normal,
                    ConditionDaysRemaining = highSpirits ? target.ConditionDaysRemaining : 0,
                    HighSpiritsMoralePenaltyPending = false
                });
                var healed = world.ServingUnitMembers(targetId).Where(p => p.Injury > 0).OrderBy(p => p.Id).ToArray();
                foreach (var officer in healed) world.Replace(officer with { Injury = 0 });
                ResourceAccounts.Report(world, new(ResourceOwnerKind.Unit, targetId), ResourceKind.Soldiers, "tactic-healing", source.Id, recovered, recovered, events);
                ResourceAccounts.Report(world, new(ResourceOwnerKind.Unit, targetId), ResourceKind.Wounded, "tactic-healing", source.Id, -(long)recovered, -(long)recovered, events);
                if (clear) events.Add(new BattleConditionChangedEvent(world.Clock, targetId, false, UnitCondition.Normal, 0));
                events.Add(new TacticHealingEvent(world.Clock, source, targetId, recovered, healed.Select(p => p.Id).ToImmutableArray(), clear)
                { TacticId = tactic.Id, ActorId = actor.Id, Occurrence = occurrence });
            }
        }
        TacticCombat.Grow(world, members, [actor.Id], tactic, events);
    }

    internal static int[] Targets(WorldMutation world, BattleSource source, TacticRule tactic, SimulationRules rules)
    {
        var military = rules.Military!;
        if (tactic.Effect == TacticEffect.Inspire) return source.Morale(world) < 80 ? [source.Id] : [];
        var area = source.Area(world, military);
        return world.Units.Values.Where(u => u.OwnerId == source.Owner(world) && u.FormationId is int formation &&
            MilitaryCombat.Area(u, military).DistanceTo(area) <= tactic.EffectRadius &&
            (u.Wounded > 0 && u.Soldiers < UnitSoldierCapacity.Read(world, u, rules.Governance, military) || u.Condition is UnitCondition.Confused or UnitCondition.Routed ||
                world.ServingUnitMembers(u.Id).Any(p => p.Injury > 0)))
            .OrderBy(u => u.Id).Select(u => u.Id).ToArray();
    }
}
