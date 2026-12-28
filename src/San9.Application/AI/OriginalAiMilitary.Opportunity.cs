using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    // Assess each neighbouring city against forces that could fight on this front.
    // Distances below are a cheap ordering estimate. Deployment still verifies actual routes.
    private IEnumerable<SettlementState> OpportunityTargets(SettlementState[] candidates, int originCity,
        OriginalAiCorpsState strategy)
    {
        if (candidates.Length == 0) return [];
        var origins = WorkSources.Where(s => City(s.Id) == originCity && s.Morale >= AttackMoraleFloor && People(s.Id).Length >= 2)
            .OrderByDescending(s => s.Soldiers).ThenBy(s => s.Id).ToArray();
        if (origins.Length == 0) return [];
        var cities = candidates.Where(s => s.Kind == SettlementKind.City).ToArray();
        IEnumerable<SettlementState> facilities = citiesOnly ? [] :
            candidates.Where(s => s.Kind != SettlementKind.City &&
                (CampaignPlan?.CanConcentrate != true || s.Id == CampaignPlan.TargetId ||
                 s.Soldiers == 0 && City(s.Id) == originCity)).OrderBy(Defense).ThenBy(s => s.Id);
        IEnumerable<SettlementState> Prioritize(IEnumerable<SettlementState> ranked)
        {
            if (CampaignPlan is not { } plan) return ranked;
            return ranked.Where(s => !plan.ShouldWait(s.Id))
                .OrderByDescending(s => s.Id == plan.TargetId)
                .ThenByDescending(s => s.Kind != SettlementKind.City && s.Soldiers == 0 && s.OwnerId is not null);
        }
        if (cities.Length <= 1) return Prioritize(cities.Concat(facilities));
        var defenders = cities.Select(s => s.OwnerId).ToHashSet();
        var activeCities = World.Settlements.Where(s => s.Kind == SettlementKind.City && !s.IsDormant &&
            !s.IsDestroyed && defenders.Contains(s.OwnerId)).ToArray();
        var rosters = World.Officers.Where(o => !o.IsDormant && o.IsServing && o.OwnerId.HasValue && defenders.Contains(o.OwnerId) &&
            o.SettlementId.HasValue && o.UnitId is null).ToLookup(o => (o.OwnerId!.Value, o.SettlementId!.Value));
        var origin = origins[0];
        long local = 0;
        foreach (var source in origins)
        {
            var officers = CommandersAt(source.Id);
            long capacity = officers.Take(Campaign.Sortie ? Math.Max(0, officers.Length - 1) : Math.Min(5, officers.Length / 2)).Sum(o => (long)Capacity(o));
            local += Math.Min(capacity, Math.Max(0, source.Soldiers - Reserve(source)));
        }
        return Prioritize(cities.OrderByDescending(Score).ThenBy(s => s.Id).Concat(facilities));

        double Score(SettlementState city)
        {
            if (!rules.TryPlace(origin, out var start) || !rules.TryPlace(city, out var end)) return double.MinValue;
            long distance = MapCoordinates.Distance(start.Position, end.Position);
            double defense = Defense(city);
            double prize = 1;
            if (city.OwnerId is int defender)
            {
                var roster = rosters[(defender, city.Id)];
                int leader = roster.Select(p => Ability(p).Leadership).DefaultIfEmpty(0).Max();
                defense *= 0.85 + Math.Clamp(leader, 0, 100) / 300.0;
                // Nearby garrisons can counterattack only with commanders and spare troops.
                foreach (var rear in activeCities.Where(s => s.OwnerId == defender && s.Id != city.Id && Near(s.Id, city.Id)))
                {
                    int staff = rosters[(defender, rear.Id)].Count();
                    if (staff < 2 || !rules.TryPlace(rear, out var rearPlace)) continue;
                    long relief = Math.Min(Math.Max(0L, (long)rear.Soldiers - 10000), staff / 2 * 10000L);
                    long reliefDistance = MapCoordinates.Distance(rearPlace.Position, end.Position);
                    double availability = Math.Min(1, (distance + 1.0) / (reliefDistance + 1.0));
                    defense += 0.35 * availability * relief;
                }
                if (activeCities.Count(s => s.OwnerId == defender) == 1)
                {
                    int valuableOfficers = roster.Count(o => Math.Max(Ability(o).War, Ability(o).Leadership) >= 80 ||
                        Ability(o).Intelligence >= 80);
                    prize += 0.12 + 0.025 * Math.Min(8, valuableOfficers);
                }
            }
            // Strategic intent is a preference for discretionary targets. Treaties and explicit
            // corps orders are handled outside this ranking.
            if (city.Id == strategy.TargetSettlementId || city.OwnerId is int id && id == strategy.TargetForceId)
                prize += 0.15;
            double odds = (local + 5000.0) / (local + defense + 10000.0);
            double march = 1.0 + distance / (100.0 * MapCoordinates.UnitsPerCell);
            double score = prize * odds / march;
            if (TraceForce is not null)
                Trace(FormattableString.Invariant($"opportunity day={World.Clock.DayNumber} home={originCity} target={city.Id} available={local} defense={defense:F1} prize={prize:F3} march={march:F3} score={score:F4}"));
            return score;
        }
    }
}
