using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal static class EnhancedCounsel
{
    internal static bool Enabled(WorldSnapshot world, ControlSeat? seat) =>
        seat is { Kind: ControllerKind.Automatic, AiKind: AiKind.Enhanced } &&
        EnhancedCampaignPolicy.Current.Counsel &&
        world.Forces.Any(f => f.Id == seat.ForceId && !f.IsBarbarian && !f.IsDormant && !f.IsEliminated);

    internal static bool JoinAlliance(WorldSnapshot world, ControlSeat seat, AllianceParticipationPrompt prompt,
        MilitaryCityNetwork cities)
    {
        var proposal = prompt.Proposal;
        int owner = seat.ForceId;
        if (!proposal.EligibleMemberForceIds.Contains(owner)) return false;
        if (!Enabled(world, seat)) return true;

        var places = world.Settlements.Where(s => s.Kind == SettlementKind.City &&
            !s.IsDestroyed && !s.IsDormant && s.Durability > 0).ToDictionary(s => s.Id);
        // A city under pressure from the coalition target takes precedence over optional expansion.
        var enemy = world.Units.Where(u => u.OwnerId == proposal.TargetForceId && !u.IsPersonnel &&
            !u.IsEmbedded && !u.HasForcedReturn).ToArray();
        foreach (var home in places.Values.Where(s => s.OwnerId == owner))
        {
            if (enemy.Any(u => u.Id == home.CombatTargetUnitId)) return true;
            if (!world.Simulation.OtherForceOrdersVisible) continue;
            long inbound = enemy.Where(u => u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order &&
                order.SettlementId == home.Id).Sum(u => (long)u.Soldiers);
            if (inbound > 0 && inbound * 2 >= home.Soldiers) return true;
        }

        // Distinguish recalls of our offensive orders from simply breaking contact in the field.
        if (prompt.PossibleRequestConflicts.Any(conflict => conflict.LiableForceId == owner) ||
            prompt.PossibleOrderConflicts.Any(conflict => conflict.OwnerId == owner && conflict.ChangesOrder &&
                world.Units.Any(u => u.Id == conflict.UnitId && u.OwnerId == owner && !u.HasForcedReturn &&
                    u.Order?.Kind == MilitaryOrderKind.AttackSettlement))) return false;

        // Only a potential fellow member can close this route. Count field troops as well as garrisons.
        var members = proposal.Choices.Where(choice => choice.Join != false).Select(choice => choice.ForceId).ToHashSet();
        foreach (var home in places.Values.Where(s => s.OwnerId == owner && s.CombatTargetUnitId is null && s.Morale >= 70))
        foreach (int id in cities.Neighbors(home.Id))
        {
            if (!places.TryGetValue(id, out var city) || city.OwnerId is not int other || other == owner ||
                !members.Contains(other) || !OriginalAiStrategy.IsOpponent(world, owner, other) ||
                places.Values.Any(s => s.OwnerId == other && s.Id != id)) continue;
            long defense = world.Settlements.Where(s => s.OwnerId == other && !s.IsDormant && !s.IsDestroyed)
                .Sum(s => (long)s.Soldiers) + world.Units.Where(u => u.OwnerId == other && !u.IsPersonnel && !u.IsEmbedded)
                .Sum(u => (long)u.Soldiers);
            // Keep a rear garrison and enough for a real attack even if the city looks empty.
            if (home.Soldiers >= 10000L + Math.Max(10000L, 2 * defense)) return false;
        }
        return true;
    }
}
