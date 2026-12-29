using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    private const int DefenseHorizon = 20;
    // R1.42b：前置屯兵用更长的预测窗口（3 旬），只影响“提前往哪送兵”，不影响留守与救援判断。
    private const int PrepositionHorizon = 30;
    private sealed class FrontierRisk
    {
        public long Incoming { get; set; }
        public long Potential { get; set; }
        public bool ScreensCity { get; set; }
        public long ReadyRelief { get; set; }
        public long Required => Math.Max(0, Math.Max(Incoming * 2 / 3, Potential / 2) - ReadyRelief);
    }

    private Dictionary<int, FrontierRisk>? frontierRisks;
    private Dictionary<int, FrontierRisk>? prepositionRisks;

    internal long OffensiveReserve(SettlementState source, SettlementState target)
    {
        if (context.ControllerId != CorpsControl.ControllerId(corpsId) ||
            !World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Automatic))
            return Reserve(source);

        Refresh();
        var risks = frontierRisks ??= ForecastFrontier(DefenseHorizon);
        var risk = risks[source.Id];
        long floor = Fortified(source) ? 10000 : 0;
        if (Frenzy)
        {
            // R1.11 混战档：只按真正已经开过来的敌军留兵，不再把邻国“可能出兵”的潜在兵力
            // 全额压在城市里；留守上限为城内部队的 25%，避免 20 万兵城市只敢出 1 万。
            long cap = Math.Max(floor, source.Soldiers * FrenzyReservePercent / 100);
            long incoming = Math.Max(0, risk.Incoming * 2 / 3 - risk.ReadyRelief);
            if (source.Kind != SettlementKind.City) return Math.Min(cap, Math.Max(1, incoming));
            return Math.Min(cap, Math.Max(floor, incoming));
        }
        if (useApprovedCompanionRules && source.Kind == SettlementKind.Facility && !Fortified(source))
            return Math.Max(NearCompanionCity(source) ? 4096 : 1, risk.Required);
        if (IsHarbor(source))
        {
            bool anchorsFront = risk.ScreensCity || (risk.Incoming > 0 || risk.Potential > 0) &&
                Geography.Neighbors(source.Id).Any(p => p.OwnerId == Owner && p.Id == p.CityId);
            floor = Math.Max(floor, anchorsFront || HoldsReturnCorridor(source, target) ? 6000 : 1);
        }
        long required = Math.Max(floor, risk.Required);
        if (source.Kind != SettlementKind.City) return required;

        // Keep a nearby reserve for gaps at gates that this city can actually reach.
        foreach (var gate in Places.Where(s => s.Kind == SettlementKind.Facility && Fortified(s) &&
            risks[s.Id].Required > s.Soldiers))
        {
            var city = Places.Where(s => s.Kind == SettlementKind.City && Near(s.Id, gate.Id) &&
                    AttackFormation(s.Id) is not null)
                .Select(s => (Place: s, Route: RouteFrom(s, AttackFormation(s.Id)!.Value.Land,
                    AttackFormation(s.Id)!.Value.Naval, new(MilitaryOrderKind.Return, null, gate.Id))))
                .Where(c => c.Route is { Days: <= DefenseHorizon, HostileBuilding: false, Obstacle: false })
                .OrderBy(c => c.Route!.Days).ThenBy(c => c.Place.Id).FirstOrDefault();
            if (city.Place?.Id == source.Id) required += risks[gate.Id].Required - gate.Soldiers;
        }
        return required;
    }

    private bool IsHarbor(SettlementState place) => rules.TryPlace(place, out var mapPlace) &&
        mapPlace.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;

    private bool HoldsReturnCorridor(SettlementState port, SettlementState target)
    {
        if (!Geography.Neighbors(port.Id).Any(p => p.Id == target.Id)) return false;
        var friendly = World.Settlements.Where(s => s.OwnerId == Owner && !s.IsDormant && !s.IsDestroyed &&
            s.CanHostPersons && s.Durability > 0 && s.Facility?.BuilderUnitId is null).ToDictionary(s => s.Id);
        bool ReachesCity(int start, int excluded)
        {
            var visited = new HashSet<int> { start, excluded };
            var queue = new Queue<int>();
            queue.Enqueue(start);
            while (queue.TryDequeue(out int id))
                foreach (var next in Geography.Neighbors(id))
                    if (friendly.TryGetValue(next.Id, out var settlement) && visited.Add(next.Id))
                    {
                        if (settlement.Kind == SettlementKind.City) return true;
                        queue.Enqueue(next.Id);
                    }
            return false;
        }
        return ReachesCity(port.Id, target.Id) && !ReachesCity(target.Id, port.Id);
    }

    private Dictionary<int, FrontierRisk> ForecastFrontier(int horizon)
    {
        var risks = World.Settlements.Where(s => s.OwnerId == Owner).ToDictionary(s => s.Id, _ => new FrontierRisk());
        foreach (var unit in World.Units.Where(u => Active(u) && Opponent(u.OwnerId)))
        foreach (int id in ThreatenedBuildings(unit))
        {
            if (!risks.TryGetValue(id, out var risk)) continue;
            if (ThreatTravelDays(unit, id, requireClearRoute: true) is int days &&
                (long)days + unit.DepartureDaysRemaining <= horizon)
            {
                risk.Incoming += PlayerWeight(unit.Soldiers, unit.OwnerId);
                risk.ScreensCity |= id != unit.EffectiveOrder?.SettlementId &&
                    World.Settlements.Any(s => s.Id == unit.EffectiveOrder?.SettlementId && s.Kind == SettlementKind.City);
            }
        }
        foreach (var unit in World.Units.Where(u => Active(u) && u.OwnerId == Owner))
            if (unit.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int destination } &&
                risks.TryGetValue(destination, out var safe) && RouteTo(unit, unit.EffectiveOrder, unit.Id) is { } route &&
                (long)route.Days + unit.DepartureDaysRemaining <= horizon)
                safe.ReadyRelief += unit.Soldiers;

        var defended = World.Settlements.Where(s => risks.ContainsKey(s.Id) && !s.IsDestroyed && !s.IsDormant &&
            s.Durability > 0 && s.CanHostPersons && (Fortified(s) || IsHarbor(s))).ToArray();
        var busy = World.Simulation.Tasks.Select(t => t.OfficerId).ToHashSet();
        foreach (var enemy in World.Settlements.Where(s => s.OwnerId.HasValue && !s.IsDestroyed && !s.IsDormant &&
            s.Durability > 0 && s.CanHostPersons && Opponent(s.OwnerId) && s.Soldiers > (Fortified(s) ? 10000u : 0u)))
        {
            var force = World.Forces.Single(f => f.Id == enemy.OwnerId);
            long available = PotentialSortie(enemy, force, busy, retainPortGarrison: false);
            if (available < MinimumAttack(enemy) || ThreatDeparture(enemy, force.Id) is not { } departure) continue;

            var travel = rules.Travel(departure);
            int threatened = -1, earliest = horizon + 1;
            foreach (var target in defended.Where(s => Near(enemy.Id, s.Id) || Geography.Neighbors(enemy.Id).Any(n => n.Id == s.Id)))
            {
                if (force.IsBarbarian && !CanBarbarianThreaten(enemy, target, force.Id)) continue;
                paths++;
                var path = terrainRoutes.FindRouteIntoRange(travel.Map, departure.Position, rules.SettlementArea(target),
                    travel.Shape, travel.Mode);
                if (!path.Reachable) continue;
                var first = path.Steps.Select(step => BuildingAlongRoute(step, s => s.Id != enemy.Id && !s.IsDormant &&
                    !s.IsDestroyed && s.Durability > 0 && s.OwnerId is int owner &&
                    OriginalAiStrategy.IsOpponent(World, force.Id, owner))).OfType<SettlementState>().FirstOrDefault() ?? target;
                var approach = RouteTo(departure, new(MilitaryOrderKind.AttackSettlement, null, first.Id));
                if (!risks.TryGetValue(first.Id, out var screen) || approach is not { Obstacle: false, HostileBuilding: false } ||
                    approach.Days > horizon) continue;
                screen.ScreensCity |= first.Id != target.Id && target.Kind == SettlementKind.City;
                if (approach.Days < earliest || approach.Days == earliest && first.Id < threatened)
                {
                    earliest = approach.Days;
                    threatened = first.Id;
                }
            }
            if (threatened >= 0) risks[threatened].Potential = Math.Max(risks[threatened].Potential, PlayerWeight(available, enemy.OwnerId));
        }
        return risks;
    }

    private long PotentialSortie(SettlementState place, ForceState force, HashSet<int> busy, bool retainPortGarrison = true)
    {
        long available = place.Soldiers - (Fortified(place) ? 10000L : retainPortGarrison && IsHarbor(place) ? 6000L : 0L);
        return Math.Min(available, World.Officers.Where(p => p.SettlementId == place.Id && p.UnitId is null &&
            p.OwnerId == force.Id && p.IsServing && !p.IsDormant && !p.Acted && !busy.Contains(p.Id))
            .Sum(p => (long)CommanderCapacity.Read(force, p, Governance)));
    }

    private UnitState? ThreatDeparture(SettlementState enemy, int owner)
    {
        if (!Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int land)) return null;
        int? naval = rules.BasicNavalFormationId;
        if (!rules.ValidFormationPair(land, naval)) naval = null;
        var policies = new UnitPolicies();
        return Navigation.DeploymentPosition(enemy, land, naval, owner, policies) is { } start
            ? new UnitState(0, owner, start, 1) { FormationId = land, NavalFormationId = naval, Policies = policies } : null;
    }
}
