using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiActions
{
    private Pair? SelectFalseReportPair(List<Target> targets, List<OfficerState> actors, OriginalAiWorkRule rule)
    {
        Pair? best = null;
        long bestValue = 0;
        // Targets already prioritizes low enemy intelligence. Preserve that order on equal benefit.
        foreach (var target in targets)
        {
            var attacker = World.Units.FirstOrDefault(u => u.Id == target.Id);
            if (attacker is null) continue;
            long soldiers = attacker.Soldiers;
            long shortfall = 0;
            if (World.Simulation.OtherForceOrdersVisible)
            {
                uint? defense = attacker.EffectiveOrder switch
                {
                    { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int place } =>
                        World.Settlements.FirstOrDefault(s => s.Id == place && Direct(s))?.Soldiers,
                    { Kind: MilitaryOrderKind.AttackUnit, UnitId: int unit } =>
                        World.Units.FirstOrDefault(u => u.Id == unit && Direct(u))?.Soldiers,
                    _ => null
                };
                if (defense is null) continue;
                shortfall = Math.Max(0L, soldiers - defense.Value);
            }
            // SelectPair checks authority, advice and the public threshold. At equal thresholds prefer
            // the shorter journey, then save highly versatile officers for the remaining work.
            var candidates = actors.Where(p => SourceInRange(OriginalAiWork.FalseReport, p, target, rule))
                .OrderBy(p => PlacePosition(p.SettlementId!.Value) is { } origin
                    ? PersonnelRulebook.JourneyDays(origin, attacker.Position) : int.MaxValue)
                .ThenBy(Sum).ThenBy(p => p.Id).ToList();
            var pair = SelectPair(OriginalAiWork.FalseReport, target, candidates, rule, null);
            if (pair is not { Threshold: > 0 }) continue;
            long value = (soldiers + shortfall) * pair.Threshold;
            if (value <= bestValue) continue;
            best = pair;
            bestValue = value;
        }
        return best;
    }
}
