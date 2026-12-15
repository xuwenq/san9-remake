using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record TacticParticipant(int OfficerId, int TacticId);

public sealed record TacticActivatedEvent(GameClock Clock, int SourceId, bool SourceIsSettlement, int TargetId,
    bool TargetIsSettlement, int TacticId, ImmutableArray<TacticParticipant> Participants, bool Doubled, int Effect) : DomainEvent
{
    public TacticOccurrence? Occurrence { get; init; }
    /// <summary>The opposing combat object when support activates during an exchange.</summary>
    public BattleObjectContext? Opponent { get; init; }
    public bool IsChain { get; init; }
}
public sealed record TacticProficiencyGrownEvent(GameClock Clock, int OfficerId, int Category, int Previous, int Current) : DomainEvent;
public enum TacticLearningOrigin { Grant, Practice }
public sealed record TacticLearnedEvent(GameClock Clock, int OfficerId, int TacticId) : DomainEvent
{
    [System.Text.Json.Serialization.JsonRequired] public TacticLearningOrigin Origin { get; init; }
    [System.Text.Json.Serialization.JsonRequired] public PersonOccurrence Occurrence { get; init; } = null!;
}

internal enum TacticOpportunity { Unavailable, Missed, Ready, Resolved }

internal static class TacticCombat
{
    private sealed record Participant(OfficerState Officer, TacticRule Tactic);

    internal static bool TryUnit(WorldMutation world, int sourceId, MilitaryOrder target, SimulationRules rules,
        List<DomainEvent> events, bool counter = false, CombatExchangeDamage? damage = null)
    {
        var opportunity = PrepareOpportunity(world, sourceId, target, rules, events, counter, damage);
        return opportunity == TacticOpportunity.Resolved || opportunity == TacticOpportunity.Ready &&
            ResolveOpportunity(world, sourceId, target, rules, events, damage);
    }

    // Resolve the automatic phase first; only an unspent opportunity reaches personal equipment and duels.
    internal static TacticOpportunity PrepareOpportunity(WorldMutation world, int sourceId, MilitaryOrder target, SimulationRules rules,
        List<DomainEvent> events, bool counter, CombatExchangeDamage? damage = null)
    {
        var military = rules.Military!;
        if (!world.Units.TryGetValue(sourceId, out var unit) || unit.Soldiers == 0 || unit.Morale == 0 ||
            military.TacticFormation(unit) is not { Tactics: { } profile } formation ||
            !MilitaryCombat.ValidTarget(world, unit.OwnerId, target, formation, military) ||
            !MilitaryCombat.Area(unit, military).IntersectsExpanded(MilitaryCombat.TargetArea(world, target, military), MilitaryCombat.UnitRange(world, unit, target, military))) return TacticOpportunity.Unavailable;
        if (!world.ServingUnitMembers(sourceId).Any(p => p.OwnerId == unit.OwnerId &&
            p.Injury == 0 && p.TacticCooldown == 0)) return TacticOpportunity.Unavailable;
        if (counter && (unit.Condition is not (UnitCondition.Normal or UnitCondition.HighSpirits) ||
            !Roll(world, "military-tactic-counter", military.DefensiveTacticChance +
                (world.Companion.MoraleAffectsTacticCounters ? unit.Morale - 80 : 0)))) return TacticOpportunity.Unavailable;
        if (profile.AutomaticOpportunityChance is int automaticChance &&
            Roll(world, "military-tactic-automatic-opportunity", automaticChance))
        {
            var automatic = TryAutomatic(world, unit, formation, target, rules, events, damage);
            if (automatic is TacticOpportunity.Resolved or TacticOpportunity.Missed) return automatic;
        }
        int cityBonus = formation.TravelMode == TravelMode.Land && military.HasCityInfluence(unit.OwnerId, unit.Position, world.Settlements.Values)
            ? military.CityInfluence!.LandTacticBonus : 0;
        bool cheatSeize = OfficerPersonalizationRules.AnyFlag(world.Companion,
            world.ServingUnitMembers(unit.Id).Where(p => p.OwnerId == unit.OwnerId).Select(p => p.Id),
            OfficerTraitFlags.AlwaysSeizeOpportunity);
        return cheatSeize || Roll(world, "military-tactic-opportunity", Math.Min(100, profile.OpportunityChance + cityBonus +
            (unit.Condition == UnitCondition.HighSpirits ? 5 : 0))) ? TacticOpportunity.Ready : TacticOpportunity.Missed;
    }

    internal static bool ResolveOpportunity(WorldMutation world, int sourceId, MilitaryOrder target, SimulationRules rules,
        List<DomainEvent> events, CombatExchangeDamage? damage = null)
    {
        var military = rules.Military!;
        if (!world.Units.TryGetValue(sourceId, out var unit) || unit.Soldiers == 0 || unit.Morale == 0 ||
            military.TacticFormation(unit) is not { Tactics: { } profile } formation ||
            !MilitaryCombat.ValidTarget(world, unit.OwnerId, target, formation, military) ||
            !MilitaryCombat.Area(unit, military).IntersectsExpanded(MilitaryCombat.TargetArea(world, target, military), MilitaryCombat.UnitRange(world, unit, target, military))) return false;
        if (world.Simulation.TerminalReason is not null) return false;
        var members = IntelligenceTactics.Defenders(world, new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = unit.Id });
        var candidates = members.OrderBy(p => military.Rank(unit, p.Id)).ThenBy(p => p.Id)
            .Where(p => p.Injury == 0 && p.TacticCooldown == 0)
            .Select(p => new { Officer = p, Tactic = ChooseEquippedTactic(world, p, unit.OwnerId, formation, target, rules) })
            .Where(p => p.Tactic is not null).Select(p => new Participant(p.Officer, p.Tactic!)).ToArray();
        if (candidates.Length == 0) return false;
        Participant? primary = null;
        foreach (var candidate in candidates)
        {
            if (!Roll(world, "military-tactic-member", AllocationChance(world, military.Rank(unit, candidate.Officer.Id),
                members.Length, candidate.Tactic.Effect == TacticEffect.Martial && profile.FavoredCategories.Contains(candidate.Tactic.Category!.Value),
                candidate.Officer, candidate.Tactic))) continue;
            primary = candidate;
            break;
        }
        if (primary is null) return false;
        if (primary.Tactic.Effect != TacticEffect.Martial)
        {
            int effect = IntelligenceTactics.Effect(world, primary.Officer, primary.Tactic, target, rules);
            ActivateIntelligence(world, new(unit.Id, false), primary.Officer, primary.Tactic, target, effect, rules, events, damage);
            return true;
        }
        return ActivateMartial(world, unit, members, candidates, primary, target, rules, events, damage);
    }

    internal static void ActivateIntelligence(WorldMutation world, BattleSource source, OfficerState actor,
        TacticRule tactic, MilitaryOrder target, int effect, SimulationRules rules, List<DomainEvent> events,
        CombatExchangeDamage? damage)
    {
        var victim = new BattleSource(target.UnitId ?? target.SettlementId!.Value, target.UnitId is null);
        bool canStartChain = !source.IsSettlement && (tactic.Effect is TacticEffect.Trap or TacticEffect.Defection or TacticEffect.Illusion ||
            tactic.Effect == TacticEffect.Confusion && (target.UnitId is int unit
                ? world.Units[unit].Condition is not (UnitCondition.Confused or UnitCondition.Routed)
                : world.Settlements[target.SettlementId!.Value].ConfusionDaysRemaining == 0));
        world.Replace(world.Officers[actor.Id] with { TacticCooldown = CompanionBattleRules.Cooldown(world, source, tactic, actor.Id) });
        events.Add(new TacticActivatedEvent(world.Clock, source.Id, source.IsSettlement, victim.Id, victim.IsSettlement,
            tactic.Id, [new(actor.Id, tactic.Id)], false, effect)
        { Occurrence = TacticOccurrence.Capture(world, source, target, tactic, rules.Military!, rules.Treasures) });
        MilitaryCombat.CommitOrdinary(world, source, victim, damage, rules.Military!, events);
        IntelligenceTactics.Resolve(world, source, actor, tactic, target, effect, rules, events, deferPrimaryDefeat: true);
        bool chained = effect > 0 && canStartChain && TryMartialChain(world, source.Id, new(actor, tactic), target, rules, events);
        if (!chained) MilitaryCombat.CompleteLosses(world, source, victim, rules, events);
    }

    private static bool TryMartialChain(WorldMutation world, int sourceId, Participant original, MilitaryOrder target,
        SimulationRules rules, List<DomainEvent> events)
    {
        var military = rules.Military!;
        if (world.Simulation.TerminalReason is not null || !world.Units.TryGetValue(sourceId, out var unit) ||
            unit.Soldiers == 0 || unit.Morale == 0 || military.TacticFormation(unit) is not { Tactics: { } profile } formation ||
            !MilitaryCombat.ValidTarget(world, unit.OwnerId, target, formation, military)) return false;
        bool triggered = target.UnitId is int id
            ? world.Units[id].Soldiers > 0 && world.Units[id].Morale > 0 && world.Units[id].Condition ==
                (original.Tactic.Effect == TacticEffect.Defection ? UnitCondition.NoFormation : UnitCondition.Confused)
            : original.Tactic.Effect != TacticEffect.Defection && world.Settlements[target.SettlementId!.Value] is var place &&
                place.Soldiers > 0 && place.Morale > 0 && place.ConfusionDaysRemaining > 0;
        if (!triggered) return false;
        if (profile.AutomaticOpportunityChance is not null)
        {
            return TryAutomatic(world, unit, formation, target, rules, events, default, original.Officer.Id) == TacticOpportunity.Resolved;
        }
        var members = IntelligenceTactics.Defenders(world, new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = unit.Id });
        var candidates = members.Where(p => p.Id != original.Officer.Id && p.Injury == 0 && p.TacticCooldown == 0)
            .Select(p => new { Officer = p, Tactic = ChooseEquippedTactic(world, p, unit.OwnerId, formation, target, rules) })
            .Where(p => p.Tactic?.Effect == TacticEffect.Martial).Select(p => new Participant(p.Officer, p.Tactic!)).ToArray();
        if (candidates.Length == 0) return false;
        var primaries = world.Companion.AffinityAffectsMartialChains
            ? candidates.Where(p => PassesChainAffinity(world, original.Officer, p.Officer, military)).ToArray()
            : [candidates[(int)(world.NextRandom("military-tactic-chain-member") % (uint)candidates.Length)]];
        foreach (var primary in primaries)
        {
            if (!Roll(world, "military-tactic-chain-allocation", AllocationChance(world, military.Rank(unit, primary.Officer.Id), members.Length,
                profile.FavoredCategories.Contains(primary.Tactic.Category!.Value), primary.Officer, primary.Tactic))) continue;
            // Primary screening never limits the new martial tactic's ordinary link candidates.
            return ActivateMartial(world, unit, members, candidates, primary, target, rules, events, default, isChain: true);
        }
        return false;
    }

    private static bool PassesChainAffinity(WorldMutation world, OfficerState original, OfficerState candidate, MilitaryRulebook military) =>
        Roll(world, "military-tactic-chain-affinity", military.LinkRules.ChainChance(original, candidate,
            world.Simulation.NewGame.Mode == GameMode.Historical));

    private static TacticOpportunity TryAutomatic(WorldMutation world, UnitState unit, FormationRule formation, MilitaryOrder target,
        SimulationRules rules, List<DomainEvent> events, CombatExchangeDamage? damage, int? originalActorId = null)
    {
        var military = rules.Military!;
        var members = IntelligenceTactics.Defenders(world, new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = unit.Id });
        // Original naval follow-ups exclude the intelligence actor but do not gate their new primary on cooldown.
        var actors = members.Where(p => p.Injury == 0 && p.Id != originalActorId &&
            (originalActorId is not null || p.TacticCooldown == 0)).OrderBy(p => p.Id).ToArray();
        if (actors.Length == 0) return TacticOpportunity.Unavailable;
        string stream = originalActorId is null ? "military-tactic-member" : "military-tactic-chain-member";
        // Roll the whole chain pool before taking its first member; naval tactics have no personal allocation roll.
        var actor = originalActorId is int original && world.Companion.AffinityAffectsMartialChains
            ? actors.Where(p => PassesChainAffinity(world, world.Officers[original], p, military)).ToArray().FirstOrDefault()
            : actors[(int)(world.NextRandom(stream) % (uint)actors.Length)];
        if (actor is null) return TacticOpportunity.Unavailable;
        var preferred = world.Companion.EnableNavalTacticFallback && military.CompanionTactics?.NavalFallback is { } fallback &&
            fallback.FormationId == formation.Id
            ? SelectTactic(world, unit, formation, target, military, [military.Tactics[fallback.PreferredTacticId]]) : null;
        var tactic = preferred ?? SelectTactic(world, unit, formation, target, military,
            military.AutomaticTacticIds(formation, world.Companion).Select(id => military.Tactics[id]));
        if (tactic is null) return TacticOpportunity.Unavailable;
        var candidates = actors.Where(p => p.TacticCooldown == 0).Select(p => new Participant(p, tactic)).ToArray();
        return ActivateMartial(world, unit, members, candidates, new(actor, tactic), target, rules, events, damage,
            isChain: originalActorId is not null) ? TacticOpportunity.Resolved : TacticOpportunity.Missed;
    }

    private static bool ActivateMartial(WorldMutation world, UnitState unit, OfficerState[] members, Participant[] candidates,
        Participant primary, MilitaryOrder target, SimulationRules rules, List<DomainEvent> events, CombatExchangeDamage? damage, bool isChain = false)
    {
        var military = rules.Military!;
        if (!isChain && !CompanionBattleRules.PassesNavalTraining(world, unit, primary.Officer, rules)) return false;
        int linkMultiplier = CompanionBattleRules.LinkMultiplier(world, military.Formation(unit), military);
        List<Participant> participants = [primary];
        foreach (var other in candidates.OrderBy(p => p.Officer.Id).Where(p => p.Officer.Id != primary.Officer.Id && p.Tactic.Effect == TacticEffect.Martial && p.Tactic.Category == primary.Tactic.Category))
        {
            int linkChance = military.LinkRules.Chance(primary.Officer, other.Officer, linkMultiplier, world.Simulation.NewGame.Mode == GameMode.Historical);
            bool forcedLink = OfficerPersonalizationRules.HasFlag(world.Companion, primary.Officer.Id, OfficerTraitFlags.AlwaysLink) ||
                OfficerPersonalizationRules.HasFlag(world.Companion, other.Officer.Id, OfficerTraitFlags.AlwaysLink);
            if (forcedLink || Roll(world, "military-tactic-link", linkChance)) participants.Add(other);
        }
        int category = primary.Tactic.Category!.Value;
        int proficiency = primary.Officer.TacticProficiencies[category];
        int effect = MartialEffect(world, primary.Officer, primary.Tactic, target, military);
        bool doubled = OfficerPersonalizationRules.HasFlag(world.Companion, primary.Officer.Id, OfficerTraitFlags.ForceDouble) ||
            Roll(world, "military-tactic-double", 1 + proficiency / 100);
        foreach (var participant in participants)
        {
            int baseCooldown = participant.Officer.Id == primary.Officer.Id
                ? participant.Tactic.MinimumInterval : participant.Tactic.MinimumInterval / 3;
            int cooldown = OfficerPersonalizationRules.TacticInterval(world.Companion, participant.Officer.Id,
                participant.Tactic.Id, participant.Tactic.Category, baseCooldown);
            world.Replace(world.Officers[participant.Officer.Id] with { TacticCooldown = cooldown });
        }
        events.Add(new TacticActivatedEvent(world.Clock, unit.Id, false, target.UnitId ?? target.SettlementId!.Value,
            target.UnitId is null, primary.Tactic.Id, participants.Select(p => new TacticParticipant(p.Officer.Id, p.Tactic.Id)).ToImmutableArray(), doubled, effect)
        { Occurrence = TacticOccurrence.Capture(world, new(unit.Id, false), target, primary.Tactic, military, rules.Treasures), IsChain = isChain });
        var damageMembers = participants.Select(p => new MartialTacticMember(p.Tactic.Power,
            p.Officer.TacticProficiencies[category], world.Abilities(p.Officer).War, p.Officer.Id != primary.Officer.Id)).ToArray();
        var sniping = TacticSniping.Select(world, new(unit.Id, false), primary.Tactic, target,
            participants.Select(p => p.Officer.Id), effect, military);
        MilitaryCombat.CommitOrdinary(world, new(unit.Id, false),
            new(target.UnitId ?? target.SettlementId!.Value, target.UnitId is null), damage, military, events);
        double powerMultiplier = OfficerPersonalizationRules.PowerMultiplier(world.Companion, primary.Officer.Id);
        int? captured = ResolveMartial(world, new(unit.Id, false), primary.Officer.Id, primary.Tactic, target, damageMembers, doubled, effect, rules, events, powerMultiplier);
        var learning = primary.Tactic.Selectable ? primary.Tactic :
            military.Formation(unit).AutomaticTacticLearningId is int related ? military.Tactics[related] : null;
        if (captured is null && !TacticSniping.Apply(world, sniping,
            target.UnitId is int defeated && !world.Units.ContainsKey(defeated), rules, events))
        {
            SnipingSuccession.CaptureTactic(world, new(new(unit.Id, false), target, primary.Tactic.Id, learning?.Id,
                members.ToImmutableArray(), participants.Select(p => p.Officer.Id).ToImmutableArray()));
            return true;
        }
        if (target.UnitId is int survived ? world.Units.ContainsKey(survived) : captured is null)
        {
            if (learning is not null) BattleLearning.Learn(world, IntelligenceTactics.Defenders(world, target), learning, events);
        }
        Grow(world, members, participants.Select(p => p.Officer.Id).ToArray(), primary.Tactic, events, learning);
        if (captured is int settlementId)
        {
            BattleAftermath.ResolveSettlementDefeat(world, settlementId, new(unit.Id, false), rules, events);
            TacticSniping.Apply(world, sniping, true, rules, events);
        }
        return true;
    }

    internal static void ResumeAfterSniping(WorldMutation world, TacticAftermathContinuation pending,
        SimulationRules rules, List<DomainEvent> events)
    {
        var tactic = rules.Military!.Tactics[pending.TacticId];
        var learning = pending.LearningTacticId is int id ? rules.Military.Tactics[id] : null;
        bool survived = pending.Target.UnitId is int unit ? world.Units.ContainsKey(unit) :
            pending.Target.SettlementId is int place && !world.Settlements[place].IsDestroyed;
        if (survived && learning is not null)
            BattleLearning.Learn(world, IntelligenceTactics.Defenders(world, pending.Target), learning, events);
        Grow(world, pending.Members.ToArray(), pending.Participants, tactic, events, pending.Source.IsSettlement ? null : learning);
    }

    // Returns a defeated settlement for the caller to capture after tactic growth, before source absorption.
    internal static int? ResolveMartial(WorldMutation world, BattleSource source, int actorId, TacticRule tactic, MilitaryOrder target,
        MartialTacticMember[] members, bool doubled, int effect, SimulationRules rules, List<DomainEvent> events,
        double powerMultiplier = 1)
    {
        var military = rules.Military!;
        int? rescued = TacticRescue.Select(world, source, tactic, target, effect, military);
        if (rescued is int selected)
            events.Add(new TacticPrisonerRescuedEvent(world.Clock, source, actorId, tactic.Id, target.UnitId!.Value, selected));
        var victim = new BattleSource(target.UnitId ?? target.SettlementId!.Value, target.UnitId is null);
        bool abnormal = !victim.IsSettlement && world.Units[victim.Id].Condition is
            UnitCondition.NoFormation or UnitCondition.Confused or UnitCondition.Routed;
        bool alreadyDefeated = MilitaryCombat.IsDefeated(world, victim);
        uint soldiers = victim.Soldiers(world);
        bool siegeTower = !source.IsSettlement && military.CompanionCombat?.SiegeTowerFormationIds.Contains(military.Formation(world.Units[source.Id]).Id) == true;
        bool ranged = victim.IsSettlement && tactic.Category is 2 or 3 && !(tactic.Category == 3 && siegeTower);
        var context = new MartialTacticContext(source.Soldiers(world), world.Abilities(world.Officers[actorId]).Leadership,
            victim.IsSettlement ? world.Settlements[victim.Id].Durability : 0, ranged);
        var damage = TacticMath.MartialDamage(members, doubled, effect, abnormal, soldiers, world.Companion, context, powerMultiplier);
        int? owner = victim.IsSettlement ? world.Settlements[victim.Id].OwnerId : victim.Owner(world);
        uint calculated = MilitaryCombat.FinalDamage(world, source, owner, damage.Calculated, uint.MaxValue);
        MilitaryCombat.ApplyDamage(world, source, victim, damage.Calculated, military, events, tactic.Id, calculated);
        bool targetLost = MilitaryCombat.IsDefeated(world, victim);
        int? captured = MilitaryCombat.CompleteLosses(world, source, victim, rules, events,
            doubled && !alreadyDefeated ? UnitDefeatCause.DoubledMartialTactic : UnitDefeatCause.Other, deferTargetCapture: true);
        if (!targetLost && rescued is int prisonerId && world.Units.ContainsKey(victim.Id))
            TacticRescue.Release(world, victim.Id, prisonerId, rules, events);
        return captured;
    }

    internal static int MartialEffect(WorldMutation world, OfficerState actor, TacticRule tactic,
        MilitaryOrder target, MilitaryRulebook military)
    {
        int category = tactic.Category!.Value;
        if (target.UnitId is int id && world.Units[id].FormationId is int formation &&
            military.Formation(world.Units[id]).MartialTacticVulnerabilities.Contains(category)) return 15;
        var defenders = IntelligenceTactics.Defenders(world, target);
        // Defense beats offense: an officer marked as always resisting overrides an attacker marked as never resisted.
        if (OfficerPersonalizationRules.AnyFlag(world.Companion, defenders.Select(p => p.Id), OfficerTraitFlags.AlwaysResist)) return 1;
        if (OfficerPersonalizationRules.HasFlag(world.Companion, actor.Id, OfficerTraitFlags.NeverResisted)) return 10;
        int resistance = Math.Max(0, (defenders
            .Select(p => p.TacticProficiencies[category]).DefaultIfEmpty(0).Max() - actor.TacticProficiencies[category]) / 20);
        return Roll(world, "military-tactic-resistance", resistance) ? 1 : 10;
    }

    private static TacticRule? ChooseEquippedTactic(WorldMutation world, OfficerState officer, int owner, FormationRule formation,
        MilitaryOrder target, SimulationRules rules)
    {
        if (officer.EquippedTacticId is not int selected ||
            !MilitaryTactics.HasTactic(world, owner, [officer.Id], selected, rules.Treasures)) return null;
        return SelectTactic(world, world.Units[officer.UnitId!.Value], formation, target, rules.Military!,
            [rules.Military!.Tactics[selected]]);
    }

    private static TacticRule? SelectTactic(WorldMutation world, UnitState unit, FormationRule formation,
        MilitaryOrder target, MilitaryRulebook military, IEnumerable<TacticRule> tactics)
    {
        var available = tactics
            .Where(t => military.SupportsTactic(t, formation, world.Companion) && (target.UnitId is not null || t.AffectsFacilities));
        var position = target.UnitId is int unitId ? world.Units[unitId].Position : military.Place(world.Settlements[target.SettlementId!.Value]).Position;
        return available.Select(t => t.Effect == TacticEffect.TrapSelection ? military.TrapAt(position) : t)
            .OfType<TacticRule>().OrderByDescending(t => t.Power).ThenBy(t => t.Id).FirstOrDefault(t => (t.Effect == TacticEffect.Martial || IntelligenceTactics.IsOffensive(t.Effect)) &&
            military.SupportsTactic(t, formation, world.Companion) && (target.UnitId is not null || t.AffectsFacilities) &&
            t.Category is not null && (t.TargetTerrain == TacticTargetTerrain.Any ||
                target.UnitId is not null && military.Map.IsWater(position) == (t.TargetTerrain == TacticTargetTerrain.Water)) &&
            (military.TacticContactRange(t, formation, world.Companion) is not int range || target.UnitId is not null &&
                MilitaryCombat.Area(unit, military).IntersectsExpanded(MilitaryCombat.TargetArea(world, target, military), range)));
    }

    internal static bool Roll(WorldMutation world, string stream, int chance) =>
        chance > 0 && (chance >= 100 || world.NextRandom(stream) % 100 < (uint)chance);

    internal static int AllocationChance(WorldMutation world, BattleRank rank, int members, bool favored,
        OfficerState actor, TacticRule tactic)
    {
        var ability = world.Abilities(actor);
        return TacticMath.AllocationChance(rank, members, favored, world.Companion.AbilitiesAffectTacticAllocation
            ? tactic.Effect == TacticEffect.Martial ? ability.Leadership : ability.Intelligence : null, world.Companion.TacticAllocation);
    }

    internal static void Grow(WorldMutation world, OfficerState[] members, IReadOnlyList<int> participants, TacticRule tactic, List<DomainEvent> events, TacticRule? learning = null)
    {
        members = members.Where(p => world.Officers.TryGetValue(p.Id, out var current) && current.IsServing &&
            current.OwnerId == p.OwnerId && current.UnitId == p.UnitId && current.SettlementId == p.SettlementId).OrderBy(p => p.Id).ToArray();
        int? primary = participants.Count > 0 && members.Any(p => p.Id == participants[0]) ? participants[0] : null;
        participants = participants.Where(id => members.Any(p => p.Id == id)).Distinct().Order().ToArray();
        if (participants.Count == 0) return;
        int category = tactic.Category!.Value;
        var actor = world.Officers[participants[(int)(world.NextRandom("military-tactic-growth-member") % (uint)participants.Count)]];
        OfficerAbilityGrowth.TryIncrease(world, actor.Id,
            category is 7 or 8 ? OfficerAbility.Intelligence : OfficerAbility.War,
            "military-tactic-growth", events);
        int amount = world.Companion.RewardTacticParticipants && !world.Simulation.Controls.Any(c =>
            c.Kind == ControllerKind.Player && c.ForceId == members[0].OwnerId) ? 4 : 3;
        foreach (var original in members)
            OfficerTacticGrowth.Increase(world, original.Id, category, amount, events);
        if (world.Companion.RewardTacticParticipants)
        {
            foreach (int id in participants) OfficerTacticGrowth.Increase(world, id, category, 2, events);
            if (primary is int first) OfficerTacticGrowth.Increase(world, first, category, amount, events);
        }
        if (learning is not null || tactic.Selectable) BattleLearning.Learn(world, members, learning ?? tactic, events);
    }
}
