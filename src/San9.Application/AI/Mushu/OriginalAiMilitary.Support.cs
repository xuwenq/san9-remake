using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    private const int ReliefReachDays = 12;
    private const int ReliefCandidateLimit = 12;

    private Route? UnitTo(UnitState unit, int home) => RouteTo(unit, new(MilitaryOrderKind.Return, null, home), unit.Id);
    private UnitState[] Pressure(int home, bool includeNew = false) => World.Units.Where(u => Active(u) &&
        (includeNew || u.HasEnteredDailyCycle) && Threatens(u, home)).ToArray();
    private long PressureNear(int home, int days) => Pressure(home)
        .Where(u => PressureDays(u, home) < days).Sum(u => (long)u.Soldiers);
    private long? PressureDays(UnitState unit, int home) => ThreatTravelDays(unit, home) is int days
        ? (long)days + (WaypointThreats(unit) is null ? 0 : unit.DepartureDaysRemaining) : null;

    private bool ClearRetreatPressureRoute(SettlementState home, UnitState unit)
    {
        var travel = rules.Travel(unit);
        paths++;
        var route = travel.Map.FindRouteIntoRange(rules.Place(home).Position,
            new(unit.Position, rules.UnitFootprint(unit)), travel.Shape, travel.Mode, []);
        if (!route.Reachable) return false;
        return !route.Steps.Any(point => BuildingAlongRoute(point, building => !building.IsDestroyed && !building.IsDormant &&
            rules.TryPlace(building, out var place) &&
            (place.FacilityTypeId is int type && Policy.RouteObstacleFacilityIds.Contains(type) || building.Id != home.Id &&
                building.OwnerId is int owner && OriginalAiStrategy.IsOpponent(World, unit.OwnerId, owner))) is not null);
    }

    private SettlementState? RetreatBuildingTarget(UnitState unit)
    {
        SettlementState? Building(MilitaryOrder? order) => World.Settlements.FirstOrDefault(s =>
            s.Id == order?.SettlementId && !s.IsDestroyed && !s.IsDormant);
        return Building(ProjectedOrder(unit)) ?? Building(unit.Order);
    }

    private bool BarbarianRecall(UnitState unit)
    {
        if (unit.Order?.Kind is not (MilitaryOrderKind.Move or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement)) return false;
        var target = RetreatBuildingTarget(unit);
        if (target is not null)
            return target.Kind == SettlementKind.City && target.Soldiers < 10000 &&
                !World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Player && c.ForceId == target.OwnerId);
        return unit.Order?.UnitId is not int targetUnit || !World.Units.Any(u => u.Id == targetUnit && u.Soldiers > 0);
    }

    private void Retreat()
    {
        var processed = new HashSet<int>();
        if (!Force.IsBarbarian && World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Automatic))
        {
            DivertInterceptedReturns(processed);
            // R1.13 混战档：敌军一出城防御就把整支攻城队撤回，会让“主动混战”退化成来回跑。
            // 攻城队只按战场结果自然溃退，不再因为守军/来援数字变大而主动回家。
            if (useRemakeOccupation && !Frenzy) RecallOutmatchedOccupations(processed);
            var attacks = World.Units.Where(u => Active(u) && u.OwnerId == Owner &&
                u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
                .GroupBy(u => u.EffectiveOrder!.SettlementId!.Value);
            foreach (var group in attacks)
            {
                var target = World.Settlements.FirstOrDefault(s => s.Id == group.Key && Opponent(s.OwnerId));
                if (target is null) continue;
                if (Frenzy) continue;
                var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
                var attacking = group.ToArray();
                if (ObservedGarrison(target) <= 8000 && (target.CombatTargetUnitId.HasValue ||
                    attacking.Any(u => u.ActiveEngagement || u.PassiveEngagement))) continue;
                long strength = attacking.Sum(unit => EffectiveAssaultStrength(unit, attack));
                if (strength > AssaultRetreatDefense(target, attacking) * 44 / 64) continue;
                foreach (var unit in attacking.Where(u => Direct(u) && Departed(u)))
                {
                    if (!More) break;
                    var homes = Places.Where(s => (long)s.Soldiers + unit.Soldiers <= s.SoldierCapacity)
                        .Select(s => (Place: s, Route: UnitTo(unit, s.Id)))
                        .Where(c => c.Route is { HostileBuilding: false }).OrderBy(c => c.Route!.Days);
                    foreach (var home in homes)
                        if (More && Recall(unit, home.Place.Id)) { processed.Add(unit.Id); break; }
                }
            }
        }
        foreach (var home in Places.Where(Fortified))
        {
            if (!More) break;
            var available = World.Units.Where(u => Direct(u) && Departed(u) &&
                (context.ControllerId != CorpsControl.ControllerId(corpsId) || !World.Simulation.Controls.Any(c => c.ForceId == Corps.OwnerId && c.Kind == ControllerKind.Player) || !u.CommandedThisXun) &&
                u.Condition is (UnitCondition.Normal or UnitCondition.HighSpirits) && !processed.Contains(u.Id));
            if (Force.IsBarbarian)
            {
                foreach (var unit in available.Where(BarbarianRecall).Where(u => UnitTo(u, home.Id) is not null).ToArray())
                {
                    if (!More) break;
                    Recall(unit, home.Id); processed.Add(unit.Id);
                }
                continue;
            }
            var p = Pressure(home.Id);
            var q = World.Units.Where(u => Departed(u) && WaypointThreats(u) is null &&
                u.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } && target == home.Id).ToArray();
            var pressure = p.Concat(q).Select(u => u.Id).ToHashSet();
            MilitaryEngagementSnapshot? engagements = null;
            bool ThirdCandidate(UnitState unit) => unit.ServicePlaceId == home.Id &&
                unit.Order?.UnitId is int target && World.Units.Any(u => u.Id == target && !u.IsEmbedded) &&
                !(engagements ??= MilitaryEngagementQuery.Capture(World, rules)).Units.Contains(unit.Id);
            // Route time only matters after at least one group's non-spatial predicates pass.
            var candidates = available.Where(u => pressure.Count > 0 && RetreatBuildingTarget(u)?.Id != home.Id || ThirdCandidate(u))
                .Select(u => (Unit: u, Route: UnitTo(u, home.Id))).Where(c => c.Route is not null).ToArray();
            long threshold = 6000 + Math.Min(20000, 4000L * p.Count(u => PressureDays(u, home.Id) < 5 &&
                (WaypointThreats(u) is not null || ClearRetreatPressureRoute(home, u))));
            long middleBudget = home.Soldiers + (pressure.Count == 0 ? 0 : World.Units.Where(u => FieldUnit(u) && u.OwnerId == Owner &&
                u.Condition is (UnitCondition.Normal or UnitCondition.HighSpirits) && u.Order?.Kind == MilitaryOrderKind.Return &&
                RetreatBuildingTarget(u)?.Id == home.Id &&
                UnitTo(u, home.Id) is { Days: < 10 }).Sum(u => u.Soldiers + (long)u.Wounded / 2));
            long firstBudget = home.Soldiers, halfPressure = p.Sum(u => (long)u.Soldiers) / 2;
            var middle = candidates.Where(c => pressure.Count > 0 && RetreatBuildingTarget(c.Unit)?.Id != home.Id && c.Route!.Days < 10 &&
                home.Soldiers < threshold).OrderBy(c => c.Route!.Days).ToArray();
            var third = candidates.Where(c => ThirdCandidate(c.Unit) && c.Route!.Days >= 10).ToArray();
            var middleIds = middle.Select(c => c.Unit.Id).ToHashSet();
            var first = candidates.Where(c => pressure.Count > 0 && !middleIds.Contains(c.Unit.Id) && c.Unit.ServicePlaceId == home.Id &&
                RetreatBuildingTarget(c.Unit)?.Id != home.Id && !(ProjectedOrder(c.Unit)?.UnitId is int target && pressure.Contains(target)))
                .OrderBy(c => c.Route!.Days).ToArray();
            foreach (var c in middle)
            {
                if (!More || middleBudget >= threshold) break;
                if (!processed.Add(c.Unit.Id)) continue;
                long troops = c.Unit.Soldiers + (long)c.Unit.Wounded / 2;
                if (Recall(c.Unit, home.Id)) middleBudget += troops;
            }
            foreach (var c in third)
            {
                if (!More) break;
                if (processed.Add(c.Unit.Id)) Recall(c.Unit, home.Id);
            }
            foreach (var c in first)
            {
                if (!More || firstBudget >= halfPressure) break;
                if (!processed.Add(c.Unit.Id)) continue;
                if (Recall(c.Unit, home.Id)) firstBudget += c.Unit.Soldiers + (long)c.Unit.Wounded / 2;
            }
        }
    }

    private void RecallOutmatchedOccupations(HashSet<int> processed)
    {
        if (!Policy.Formations.TryGetValue(San9.Content.Scenarios.OriginalAiFormationRole.March, out int march)) return;
        var occupations = World.Units.Where(u => u.OwnerId == Owner && Active(u) &&
            u.FormationId == march && !u.Policies.AttackAfterAction &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
            .GroupBy(u => u.EffectiveOrder!.SettlementId!.Value);
        foreach (var group in occupations)
        {
            if (!More) break;
            var target = World.Settlements.FirstOrDefault(s => s.Id == group.Key && VacantObjective(s));
            if (target is null) continue;
            var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
            if (!World.Units.Any(u => u.OwnerId != Owner && Active(u) && u.EffectiveOrder == order)) continue;
            var arrivals = group.Select(u => (Unit: u, Route: RouteTo(u, order, u.Id)))
                .Where(c => c.Route is { HostileBuilding: false, Obstacle: false })
                .Select(c => (c.Unit, Days: c.Route!.Days + c.Unit.DepartureDaysRemaining)).ToArray();
            if (arrivals.Length == 0) continue;
            int firstArrival = arrivals.Min(c => c.Days);
            var risk = ForecastOccupation(target, order, firstArrival, includePotential: false);
            long arrivingBeforeRival = arrivals.Where(c => c.Days < risk.Deadline).Sum(c => (long)c.Unit.Soldiers);
            if (!risk.RivalFirst)
            {
                long shortfall = risk.Required - arrivingBeforeRival;
                if (shortfall <= 0 || TryReinforceCityClaim(target, order, shortfall, risk.Deadline, march)) continue;
            }
            else if (target.Kind == SettlementKind.City && firstArrival <= risk.Deadline + 2 &&
                arrivals.Where(c => c.Days <= risk.Deadline + 2)
                    .Sum(c => EffectiveAssaultStrength(c.Unit, order)) > risk.Required * 5 / 4)
                continue;
            foreach (var unit in group.Where(u => Direct(u) && Departed(u) && u.CanReceiveOrders))
            {
                if (!More) break;
                if (target.Kind == SettlementKind.City && TryRedirectCityClaim(unit, target))
                {
                    processed.Add(unit.Id);
                    continue;
                }
                var homes = Places.Where(s => (long)s.Soldiers + unit.Soldiers + unit.Wounded <= s.SoldierCapacity)
                    .Select(s => (Place: s, Route: UnitTo(unit, s.Id)))
                    .Where(c => c.Route is { HostileBuilding: false, Obstacle: false } &&
                        IncomingBefore(c.Place, c.Route.Days) <= (long)c.Place.Soldiers + unit.Soldiers)
                    .OrderBy(c => c.Route!.Days).ThenBy(c => c.Place.Id);
                foreach (var home in homes)
                {
                    if (!More) break;
                    if (Recall(unit, home.Place.Id)) { processed.Add(unit.Id); break; }
                }
            }
        }
    }

    private bool TryReinforceCityClaim(SettlementState target, MilitaryOrder order, long shortfall, int deadline, int march)
    {
        if (!More || target.Kind != SettlementKind.City) return false;
        long troops = Math.Max(LightOccupation, shortfall);
        var policies = Policies() with { AttackAfterAction = false };
        foreach (var source in WorkSources.Where(s => Near(s.Id, target.Id) && s.Morale >= OccupationMorale &&
                     s.Soldiers - OffensiveReserve(s, target) >= troops && !HasNearbyDefenseCommitment(s)))
        foreach (var leader in OccupationCandidates(source, target).SelectMany(g => g.OrderBy(Capacity)))
        {
            if (Capacity(leader) < troops || Basic([leader], march: true) is not { } pair || pair.Land != march ||
                RouteFrom(source, march, pair.Naval, order, policies, (uint)troops) is not
                    { Obstacle: false, HostileBuilding: false } route || route.Days >= deadline ||
                !SafeAttackCorridor(source, target.Id, march, pair.Naval, (uint)troops, policies, 0)) continue;
            var command = (DeployUnitCommand)Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence,
                source.Id, [leader.Id], (uint)troops, march, order)
            {
                NavalFormationId = pair.Naval, Policies = policies, ConfirmAttack = true,
                Tactics = ImmutableDictionary<int, int?>.Empty.Add(leader.Id, OccupationTactic(leader))
            });
            if (CanSupplyCityClaims(source, [command]) && Send(command)) return true;
            if (!More) return false;
        }
        return false;
    }

    private bool TryRedirectCityClaim(UnitState unit, SettlementState previous)
    {
        var claimed = World.Units.Where(u => u.OwnerId == Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
            .Select(u => u.EffectiveOrder!.SettlementId!.Value).ToHashSet();
        var candidates = World.Settlements.Where(s => s.Kind == SettlementKind.City && s.Id != previous.Id &&
                VacantObjective(s) && Near(previous.Id, s.Id) && !claimed.Contains(s.Id) && !ConstructionConflict(s.Id))
            .Select(s => (Target: s, Order: new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, s.Id)))
            .Select(c => (c.Target, c.Order, Route: RouteTo(unit, c.Order, unit.Id)))
            .Where(c => c.Route is { Days: <= 20, Obstacle: false, HostileRegion: false })
            .OrderByDescending(c => OccupationValue(c.Target, c.Route!.Days)).ThenBy(c => c.Target.Id);
        foreach (var candidate in candidates)
        {
            var risk = ForecastOccupation(candidate.Target, candidate.Order, candidate.Route!.Days);
            if (!More) break;
            if (risk.RivalFirst || unit.Soldiers < Math.Max(risk.Contested ? ContestedOccupation : LightOccupation,
                    Math.Max(risk.Required, risk.Potential))) continue;
            var command = Command((id, owner, sequence) => new OrderUnitCommand(id, owner, sequence, unit.Id, candidate.Order)
                { Policies = unit.Policies, ConfirmAttack = true });
            if (Send(command)) return true;
        }
        return false;
    }

    private void DivertInterceptedReturns(HashSet<int> processed)
    {
        var interceptions = World.Units.Where(u => Active(u) && Opponent(u.OwnerId) &&
            u.Order is { Kind: MilitaryOrderKind.AttackUnit, UnitId: not null })
            .ToLookup(u => u.Order!.UnitId!.Value);
        foreach (var unit in World.Units.Where(u => Direct(u) && Departed(u) && u.CanReceiveOrders &&
            u.Order is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: not null }).ToArray())
        {
            if (!More) break;
            var hunters = interceptions[unit.Id].ToArray();
            if (hunters.Sum(u => (long)u.Soldiers) <= unit.Soldiers) continue;
            int destination = unit.Order!.SettlementId!.Value;
            var current = RouteTo(unit, unit.Order, unit.Id);
            long currentThreat = current is null ? hunters.Sum(u => (long)u.Soldiers) : InterceptionStrength(current, hunters);
            if (currentThreat <= unit.Soldiers) continue;

            var alternatives = Places.Where(s => s.Id != destination && rules.TryPlace(s, out var place) &&
                    MapCoordinates.Distance(unit.Position, place.Position) <= 125 &&
                    (long)s.Soldiers + unit.Soldiers + unit.Wounded <= s.SoldierCapacity)
                .Select(s => (Place: s, Route: UnitTo(unit, s.Id)))
                .Where(c => c.Route is { Days: <= 20, HostileBuilding: false, Obstacle: false } &&
                    IncomingBefore(c.Place, c.Route.Days) <= c.Place.Soldiers)
                .Select(c => (c.Place, Route: c.Route!, Threat: InterceptionStrength(c.Route!, hunters)))
                .Where(c => c.Threat < currentThreat || c.Threat == currentThreat && current is not null && c.Route.Days + 2 <= current.Days)
                .OrderBy(c => c.Threat).ThenBy(c => c.Route.HostileRegion).ThenBy(c => c.Route.Days)
                .ThenByDescending(c => c.Place.Soldiers).ThenBy(c => c.Place.Id).ToArray();
            foreach (var alternative in alternatives)
            {
                if (!More) break;
                if (Recall(unit, alternative.Place.Id)) { processed.Add(unit.Id); break; }
            }
        }
    }

    private long IncomingBefore(SettlementState place, int arrivalDays) =>
        Pressure(place.Id, includeNew: true).Where(enemy => Opponent(enemy.OwnerId) &&
            (WaypointThreats(enemy) is null
                ? RouteTo(enemy, new(MilitaryOrderKind.AttackSettlement, null, place.Id), enemy.Id)?.Days
                : ThreatTravelDays(enemy, place.Id)) is int approach &&
            (long)approach + enemy.DepartureDaysRemaining <= arrivalDays + 2L).Sum(enemy => (long)enemy.Soldiers);

    private long InterceptionStrength(Route route, UnitState[] hunters)
    {
        if (route.Cells.IsEmpty || route.Days == 0) return 0;
        int horizon = Math.Min(20, route.Days);
        return hunters.Where(hunter => Enumerable.Range(1, (horizon + 1) / 2).Any(step =>
        {
            int day = Math.Min(horizon, step * 2);
            int index = (int)((route.Cells.Length - 1L) * day / route.Days);
            var point = MapCoordinates.Center(route.Cells[index]);
            return MapCoordinates.Distance(hunter.Position, point) <= 100 &&
                RouteTo(hunter, new(MilitaryOrderKind.Move, point, null), hunter.Id) is { } intercept &&
                (long)intercept.Days + hunter.DepartureDaysRemaining <= day + 2L;
        })).Sum(hunter => (long)hunter.Soldiers);
    }

    private long EffectiveAssaultStrength(UnitState unit, MilitaryOrder attack)
    {
        if (!Policy.Formations.TryGetValue(San9.Content.Scenarios.OriginalAiFormationRole.March, out int march) || unit.FormationId != march || rules.Map.IsWater(unit.Position))
            return unit.Soldiers;
        if (RouteTo(unit, attack, unit.Id) is { } route &&
            route.Cells.Skip(Math.Max(0, route.Cells.Length - 10))
                .Any(cell => rules.Map.IsWater(MapCoordinates.Center(cell))))
            return unit.Soldiers;
        return unit.Soldiers - unit.Soldiers / 2;
    }

    private long AssaultRetreatDefense(SettlementState target, UnitState[] attackers)
    {
        long garrison = ObservedGarrison(target);
        if (!rules.TryPlace(target, out var place) || target.OwnerId is not int defender) return garrison;
        var attacking = attackers.ToDictionary(u => u.Id);
        var knownUnits = assaultObservation is { } observation
            ? observation.Units.AsEnumerable() : World.Units.Where(u => u.HasEnteredDailyCycle && !u.CommandedThisXun);
        return garrison + knownUnits.Where(u => u.OwnerId == defender && Active(u))
            .Where(u =>
            {
                var order = u.EffectiveOrder;
                if (order is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport } &&
                    order.SettlementId == target.Id && !u.ActiveEngagement && !u.PassiveEngagement)
                    return IsTimelyAssaultRelief(u, order, place.Position);
                int? opponent = u.EngagementTargetId ?? order?.UnitId;
                return opponent is int id && attacking.TryGetValue(id, out var attacker) &&
                    (u.ActiveEngagement || u.PassiveEngagement ||
                        order?.Kind == MilitaryOrderKind.AttackUnit && MapCoordinates.Distance(u.Position, attacker.Position) <= 50);
            }).Sum(u => (long)u.Soldiers);
    }

    private long ObservedGarrison(SettlementState place) =>
        assaultObservation?.Garrisons.GetValueOrDefault(place.Id) is { } observed && observed.OwnerId == place.OwnerId
            ? observed.Soldiers : Defense(place);

    private bool Recall(UnitState unit, int home)
    {
        var order = new MilitaryOrder(MilitaryOrderKind.Return, null, home);
        int? formation = useApprovedCompanionRules && unit.FormationId is int land &&
            Policy.Formations.Any(p => p.Value == land && p.Key is San9.Content.Scenarios.OriginalAiFormationRole.SiegeTower or
                San9.Content.Scenarios.OriginalAiFormationRole.Ram or San9.Content.Scenarios.OriginalAiFormationRole.Catapult or
                San9.Content.Scenarios.OriginalAiFormationRole.Elephant) &&
            World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Automatic) &&
            Policy.Formations.TryGetValue(San9.Content.Scenarios.OriginalAiFormationRole.March, out int march) &&
            RouteTo(unit with { FormationId = march }, order, unit.Id) is { HostileBuilding: false, Obstacle: false } ? march : null;
        var command = new OrderUnitCommand(SimulationIdentity.Command(World.Simulation.NextSequence, Owner), Owner,
            World.Simulation.NextSequence, unit.Id, order) { Policies = Policies(), };
        return Send(command);
    }

    private void Deploy()
    {
        // R1.24：先调整在役攻城批次的护卫队目标（纯旬级，不新增推进），再决定新出兵。
        RetargetSiegeEscorts();
        bool crossCorpsRelief = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsRelief;
        var failedSources = new HashSet<int>();
        var relievedTargets = new HashSet<int>();
        var rejectedPlans = new List<DeployUnitCommand>();
        var failureWorld = World;
        bool TryPlan(DeployUnitCommand? command)
        {
            if (command is not null && rejectedPlans.Any(previous => SameDeployment(previous, command))) return false;
            if (!Send(command) && command is not null && ReferenceEquals(failureWorld, World))
                rejectedPlans.Add(command);
            return true;
        }
        while (More)
        {
            if (!ReferenceEquals(failureWorld, World))
            {
                failureWorld = World;
                rejectedPlans.Clear();
                failedSources.Clear();
            }
            bool chosen = false;
            // Relieve an outnumbered city before spending local officers on field interceptions.
            foreach (var city in World.Settlements.Where(s => s.OwnerId == Owner && s.Kind == SettlementKind.City &&
                !s.IsDestroyed && !s.IsDormant && (Direct(s) || crossCorpsRelief)).OrderBy(s => s.Soldiers))
            {
                long pressure = Pressure(city.Id, true).Where(u => Opponent(u.OwnerId) &&
                    (WaypointThreats(u) is null
                        ? RouteTo(u, new(MilitaryOrderKind.AttackSettlement, null, city.Id), u.Id) is { Days: <= 20 }
                        : PressureDays(u, city.Id) <= 20))
                    .Sum(u => (long)u.Soldiers);
                long shortfall = pressure - ReliefDefense(city);
                if (shortfall <= 0) continue;
                bool critical = (long)city.Durability * 4 <= city.MaxDurability ||
                    World.Settlements.Count(s => s.OwnerId == Owner && s.Kind == SettlementKind.City &&
                        !s.IsDestroyed && !s.IsDormant) == 1;
                var gates = Places.Where(s => s.Kind == SettlementKind.Facility && Fortified(s) && Near(s.Id, city.Id) &&
                    s.Soldiers > 1 && People(s.Id).Length > 0 && !Pressure(s.Id, true).Any(u => Opponent(u.OwnerId)))
                    .Select(s => (Gate: s, Leader: CommandersAt(s.Id)[0]))
                    .Select(c => (c.Gate, c.Leader, Pair: Basic([c.Leader], true))).Where(c => c.Pair.HasValue)
                    .Select(c => (c.Gate, c.Leader, Route: RouteFrom(c.Gate, c.Pair!.Value.Land, c.Pair.Value.Naval,
                        new(MilitaryOrderKind.Return, null, city.Id))))
                    .Where(c => c.Route is { HostileBuilding: false, Days: <= 10 }).OrderBy(c => c.Route!.Days);
                foreach (var gate in gates)
                {
                    long available = critical ? gate.Gate.Soldiers - 1 : Math.Min(shortfall, Math.Max(0, gate.Gate.Soldiers - 10000L));
                    uint troops = (uint)Math.Min(available, Math.Min(city.SoldierCapacity - city.Soldiers, Capacity(gate.Leader)));
                    if (troops == 0) continue;
                    var command = Deployment(gate.Gate, [gate.Leader], troops, new(MilitaryOrderKind.Return, null, city.Id), city, null, true, true);
                    if (command is null || !More) continue;
                    var before = World;
                    if (!TryPlan(command)) continue;
                    if (critical && command.Soldiers == gate.Gate.Soldiers - 1 &&
                        !ReferenceEquals(before, World) && World.Simulation.Boundary == SimulationBoundary.Stable)
                        EvacuateOfficers(gate.Gate.Id, city.Id);
                    chosen = true;
                    break;
                }
                if (chosen) break;
            }
            if (chosen) continue;
            if (useApprovedCompanionRules && TryContinueCompanionRelay(crossCorpsRelief)) continue;
            // R1.10：防御不是“派一队堵住”就完事。只要敌情超过一队的拦截量，就按群狼编 2–3 支独立队，
            // 分批投入同一战区；每队仍是 2–3 名同系武将、单队不超过 10,000，避免一队被打崩后没有第二道牙。
            var interceptions = NearbyFieldDefense(crossCorpsRelief, rejectedPlans);
            if (interceptions.Count > 0)
            {
                bool sentAny = false;
                foreach (var interception in interceptions)
                {
                    if (!More) break;
                    long sequence = World.Simulation.NextSequence;
                    var fresh = interception with
                    {
                        Sequence = sequence,
                        CommandId = SimulationIdentity.Command(sequence, Owner)
                    };
                    if (TryPlan(fresh)) sentAny = true;
                }
                if (sentAny) continue;
            }
            if (TryRelieveHarbor(crossCorpsRelief)) continue;
            var group0 = Places.Where(s => s.ConfusionDaysRemaining == 0 && Pressure(s.Id, Advanced).Any(u => Opponent(u.OwnerId))).Select(s => s.Id).ToHashSet();
            for (int group = 0; group < 2 && !chosen; group++)
            {
                foreach (var source in Places.Where(s => !failedSources.Contains(s.Id) && s.ConfusionDaysRemaining == 0 && s.Soldiers >= 20000 && People(s.Id).Length >= 2 &&
                    (group == 0 ? group0.Contains(s.Id) : !group0.Contains(s.Id))))
                {
                    var people = Commanders(People(source.Id));
                    bool fieldSortie = group == 0 && !Force.IsBarbarian;
                    if (!fieldSortie && Basic([people[0]]) is null) continue;
                    var targets = World.Units.Where(u => DeploymentCandidate(u) && Opponent(u.OwnerId) &&
                        (group == 0 ? Threatens(u, source.Id) && (WaypointThreats(u) is null || Assigned(u.Id) < u.Soldiers)
                            : u.EffectiveOrder?.Kind == MilitaryOrderKind.Construct) &&
                        (group == 0 && WaypointThreats(u) is not null || rules.RegionAt(u.Position) is int region && Near(source.Id, region)))
                        .Select(u => (Unit: u, Days: group == 0 ? ThreatTravelDays(u, source.Id) :
                            RouteFrom(source, u.FormationId!.Value, u.NavalFormationId,
                                new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = u.Id })?.Days))
                        .Where(c => (long?)c.Days + c.Unit.DepartureDaysRemaining < 20 &&
                            (group != 0 || fieldSortie || RouteFrom(source, c.Unit.FormationId!.Value, c.Unit.NavalFormationId,
                                new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = c.Unit.Id }) is
                                { Obstacle: false, HostileBuilding: false })).ToArray();
                    int Score(UnitState target) => Policy.Formations.FirstOrDefault(p => p.Value == target.FormationId).Key switch
                    {
                        San9.Content.Scenarios.OriginalAiFormationRole.Mobile => 80,
                        San9.Content.Scenarios.OriginalAiFormationRole.Crossbow => 160,
                        San9.Content.Scenarios.OriginalAiFormationRole.MixedRanged => 120,
                        San9.Content.Scenarios.OriginalAiFormationRole.SiegeTower => 280,
                        San9.Content.Scenarios.OriginalAiFormationRole.Ram => 200,
                        San9.Content.Scenarios.OriginalAiFormationRole.Catapult => 240,
                        _ => 40,
                    };
                    var preferred = targets.Where(c => Assigned(c.Unit.Id) == 0).ToArray();
                    var ranked = group == 0 ? preferred.Length > 0
                        ? preferred.OrderByDescending(c => Score(c.Unit) - c.Days!.Value - c.Unit.DepartureDaysRemaining)
                            .Concat(targets.Where(c => Assigned(c.Unit.Id) != 0)
                                .OrderBy(c => MapCoordinates.Distance(rules.Place(source).Position, c.Unit.Position))).ToArray()
                        : targets.OrderBy(c => MapCoordinates.Distance(rules.Place(source).Position, c.Unit.Position)).ToArray()
                        : targets.OrderBy(c => c.Days!.Value + c.Unit.DepartureDaysRemaining).ToArray();
                    if (group == 1 && ranked.Length > 0)
                    {
                        int minimum = ranked[0].Days!.Value + ranked[0].Unit.DepartureDaysRemaining;
                        ranked = ranked.Where(c => c.Days!.Value + c.Unit.DepartureDaysRemaining == minimum && c.Unit.Soldiers > Assigned(c.Unit.Id)).ToArray();
                    }
                    if (ranked.Length == 0) continue;
                    int count = useApprovedCompanionRules ? Math.Min(3, people.Length) : Math.Min(5, people.Length / 2);
                    var members = useApprovedCompanionRules
                        ? DefenseRoster(people, ranked[0].Unit, count)
                        : new[] { people[0] }.Concat(people.Skip(1).OrderBy(p => PersonnelRulebook.AffinityDistance(p, people[0])).Take(count - 1)).ToArray();
                    if (members.Length == 0) continue;
                    long related = Pressure(source.Id).Count(u => PressureDays(u, source.Id) < 8);
                    uint soldiers = (uint)Math.Max(0, Math.Min(source.Soldiers - (8000 + Math.Min(20000, 4000 * related)), Math.Min(25000, Capacity(people[0]))));
                    long sortieAvailable = source.Soldiers - (8000 + Math.Min(20000, 4000 * related));
                    if (useApprovedCompanionRules) sortieAvailable = source.Soldiers - CompanionCounterattackReserve(source);
                    foreach (var candidate in ranked)
                    {
                        int wait = group0.Count > 0 ? Math.Max(0, candidate.Days!.Value + candidate.Unit.DepartureDaysRemaining - 10) : candidate.Unit.DepartureDaysRemaining;
                        if (fieldSortie)
                        {
                            int deadline = candidate.Days!.Value + candidate.Unit.DepartureDaysRemaining + SiegeWindow(source, candidate.Unit);
                            long uncovered = Math.Max(0, candidate.Unit.Soldiers - Assigned(candidate.Unit.Id));
                            // R1.28：兵多→多队，兵少→队厚。可派兵力每 6,000 拆一队，
                            // 队数同时受“敌军需要几队打”和“武将池能撑几队”限制；拆不了队就
                            // 把兵集中到一队，并把队伍加厚到 4—5 人、挂 1—2 名计略副将。
                            long teamPool = sortieAvailable;
                            long teamEnemy = uncovered;
                            int teams = useApprovedCompanionRules ? DefenseSortieTeams(teamPool, uncovered, people.Length) : 1;
                            var sortieUsed = new HashSet<int>();
                            bool sent = false;
                            for (int team = 0; team < teams; team++)
                            {
                                var crew = people.Where(p => !sortieUsed.Contains(p.Id)).ToArray();
                                if (crew.Length < 2) break;
                                int left = teams - team;
                                long share = Math.Clamp(teamPool / left, 6_000, 10_000);
                                long want = teamEnemy <= 0 ? share : Math.Max(6_000, teamEnemy / left);
                                var (slots, deputies) = DefenseTeamShape(Math.Min(share, want));
                                var plan = FieldSortie(source, crew, candidate.Unit, share,
                                    useApprovedCompanionRules ? 6000 : 8000, want,
                                    wait, deadline, rejectedPlans, Math.Min(slots, crew.Length), deputies);
                                if (plan is null || !TryPlan(plan)) break;
                                foreach (int officer in plan.OfficerIds) sortieUsed.Add(officer);
                                teamPool = Math.Max(0, teamPool - plan.Soldiers);
                                teamEnemy = Math.Max(0, teamEnemy - plan.Soldiers);
                                sent = true;
                                if (teamPool < 6_000) break;
                            }
                            if (!sent) continue;
                            chosen = true;
                            break;
                        }
                        if (soldiers < 8000) failedSources.Add(source.Id);
                        if (!TryPlan(soldiers < 8000 ? null : Deployment(source, members, soldiers,
                            new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = candidate.Unit.Id }, null, candidate.Unit, true, delay: wait))) continue;
                        chosen = true;
                        break;
                    }
                    if (chosen) break;
                }
            }
            if (chosen) continue;
            // Group 2 has a different source order and a single-person plan, with no random selection.
            bool computer = World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Automatic);
            foreach (var target in World.Settlements.Where(s => s.OwnerId == Owner && (crossCorpsRelief || Direct(s)) &&
                !s.IsDormant && !s.IsDestroyed && s.ConfusionDaysRemaining == 0 &&
                s.Durability > 0 && s.CanHostPersons && s.Facility?.BuilderUnitId is null)
                .Where(s => Fortified(s) || rules.TryPlace(s, out var p) && p.FacilityTypeId is int type && rules.Facilities[type].IsHarbor &&
                Policy.HarborReliefTacticId is int tactic && Force.ProvidedTactics.Contains(tactic))
                .Select(s => (Place: s, Threat: PressureNear(s.Id, 20)))
                .Where(c => c.Threat > 0)
                .OrderByDescending(c => ReliefShortfall(c.Place, c.Threat) + (c.Place.Kind == SettlementKind.City ? 500000 : 0)))
            {
                if (relievedTargets.Contains(target.Place.Id)) continue;
                // 已经在路上的救援也算“兵力”，不能因为还没到就再发一批。
                long inbound = World.Units.Where(u => u.OwnerId == Owner && Active(u) &&
                    u.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport,
                        SettlementId: int destination } && destination == target.Place.Id)
                    .Sum(u => (long)u.Soldiers);
                // R1.39：守备需求 = 敌军兵力 × 1.5 − 现有防御（城兵 + 城内部队 + 9 格内邻援）− 已在路上的援军。
                // 旧口径是净差，补到与敌军压平即止，遇第二波必然再失守。
                long shortfall = ReliefShortfall(target.Place, target.Threat, inbound);
                if (shortfall <= 0) continue;
                // R1.41：救援来源不再限于“同城或相邻一城”。任何本势力据点、港口、关隘，只要路程够近
                // （先按路程天数剪枝，再交给 ReliefArrivesInTime 卡时效）都可以同时派兵。
                var reach = Places.Where(s => s.Id != target.Place.Id && s.Soldiers > 1000 && People(s.Id).Length > 0)
                    .Select(s => (Place: s, Days: (MapCoordinates.Distance(rules.Place(s).Position,
                        rules.Place(target.Place).Position) + 29) / 30))
                    .Where(x => x.Days <= ReliefReachDays).OrderBy(x => x.Days).Take(ReliefCandidateLimit)
                    .Select(x => x.Place);
                var candidates = reach
                    .Select(s => (Place: s, Basic: Basic([Commanders(People(s.Id))[0]], true))).Where(c => c.Basic is not null)
                    .Select(c => (c.Place, Route: RouteFrom(c.Place, c.Basic!.Value.Land, c.Basic.Value.Naval,
                        new(MilitaryOrderKind.Return, null, target.Place.Id))))
                    .Where(c => c.Route is { Obstacle: false, HostileBuilding: false }).OrderBy(c => c.Route!.CellCount).ToArray();
                foreach (var candidate in candidates)
                {
                    // R1.37 P1：赶不上就别发。路线天数超过 8 天、或城池已残破而援军 5 天内到不了，都算白跑。
                    if (!ReliefArrivesInTime(candidate.Route!, target.Place)) continue;
                    long incoming = Pressure(candidate.Place.Id).Sum(u => (long)u.Soldiers);
                    long floor = !computer ? Math.Max(incoming, Fortified(candidate.Place) ? 10000 : 0) :
                        candidate.Place.Kind == SettlementKind.City
                            ? Math.Max(incoming + 1, ReliefThreatFloor(candidate.Place))
                            : Math.Max(incoming, Geography.Priority(candidate.Place.Id, Owner) ? 4999 : 1);
                    long usable = candidate.Place.Soldiers - floor;
                    if (usable <= 0) continue;

                    if (!useApprovedCompanionRules)
                    {
                        var person = Commanders(People(candidate.Place.Id))[0];
                        uint cap = Fortified(candidate.Place) ? Math.Min(10000, Capacity(person)) : Capacity(person);
                        if (computer)
                        {
                            long vacancy = (long)target.Place.SoldierCapacity - target.Place.Soldiers - NearbyRelief(target.Place, 9);
                            usable = Math.Min(usable, Math.Min(vacancy, shortfall));
                            if (usable <= 0) continue;
                        }
                        uint amount = (uint)Math.Min(usable, cap);
                        if (!TryPlan(Deployment(candidate.Place, [person], amount,
                            new(MilitaryOrderKind.Return, null, target.Place.Id), target.Place, null, true, true))) continue;
                        chosen = true; break;
                    }

                    // R1.11：救援不再“一个武将一队”。同一目标当天最多发一支合并队，
                    // 一支队最多 3 人，且本城至少留 2 名可用的领兵武将守城。
                    // 本城自己还有防御压力时，先留够守军；不能为了救邻城把本城抽空。
                    floor = Math.Max(floor, CompanionCounterattackReserve(candidate.Place));
                    usable = candidate.Place.Soldiers - floor;
                    if (usable <= 0) continue;
                    // R1.38 D：先看本城自己的净压力。只有余兵被自家缺口吃光时才不抽，
                    // 不能用“本城压力 vs 目标缺口”这种跨量纲比较，否则会把明明有余力的城也挡回去。
                    long ownNet = PressureNear(candidate.Place.Id, DefenseHorizon) - ReliefDefense(candidate.Place);
                    if (ownNet >= usable) continue;
                    var officers = Commanders(People(candidate.Place.Id));
                    int keep = Math.Min(2, Math.Max(0, officers.Length - 1));
                    int canSend = officers.Length - keep;
                    if (canSend <= 0) continue;
                    // R1.38 C：选将按“带兵上限 + 统率”加权，避免只看官职。
                    var ordered = officers.OrderByDescending(p => (long)Capacity(p) + Ability(p).Leadership).ToArray();
                    // R1.38 A/B：人数按“要带的兵量”折算，而不是按缺口分档。
                    // 缺口 1 万只需 1 人（1 人上限就是 1 万），2 万才用 2 人 —— 与整队求和上限同一口径。
                    // 早期版本按缺口直接派 2—3 人，兵量并没增加，却多抽了守城武将，反而削弱来源城。
                    long wantedSoldiers = shortfall;
                    long capSum = 0; int wanted = 0;
                    // R1.39b 试验：单队放到 5 人/5 万（4-5 人队确实出现了，但兵量被来源城可抽量卡住，
                    // 送达、失守、城池数四项与 3 人版逐位相同，只多抽了守城武将，故回退）。
                    while (wanted < Math.Min(3, canSend) && capSum < wantedSoldiers)
                        capSum += Capacity(ordered[wanted++]);
                    if (wanted <= 0) continue;
                    var members = ordered.Take(wanted).ToArray();
                    long teamCap = Math.Min(30000L, members.Sum(p => (long)Capacity(p)));
                    long reliefVacancy = ArrivalCapacity(target.Place);
                    long need = Math.Min(wantedSoldiers, Math.Min(reliefVacancy, usable));
                    if (need <= 0) continue;
                    uint reliefAmount = (uint)Math.Min(need, teamCap);
                    if (reliefAmount == 0) continue;
                    if (!TryPlan(Deployment(candidate.Place, members, reliefAmount,
                        new(MilitaryOrderKind.Return, null, target.Place.Id), target.Place, null, true, true))) continue;
                    relievedTargets.Add(target.Place.Id);
                    chosen = true; break;
                }
                if (chosen) break;
            }
            if (chosen) continue;
            if (useApprovedCompanionRules && TryStartCompanionRelay(crossCorpsRelief)) continue;
            break;
        }
    }

    private bool TryRelieveHarbor(bool crossCorpsRelief)
    {
        if (Force.IsBarbarian || rules.TransportFormations is not { } transport ||
            !World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Automatic)) return false;
        foreach (var port in World.Settlements.Where(s => s.OwnerId == Owner && (Direct(s) || crossCorpsRelief) &&
            !s.IsDestroyed && !s.IsDormant && s.ConfusionDaysRemaining == 0 &&
            s.Durability > 0 && s.CanHostPersons && IsHarbor(s)))
        {
            var threats = Pressure(port.Id, includeNew: true).Where(u => Opponent(u.OwnerId))
                .Select(u => (Unit: u, Arrival: (long?)ThreatTravelDays(u, port.Id, requireClearRoute: true) + u.DepartureDaysRemaining))
                .Where(t => t.Arrival <= DefenseHorizon).ToArray();
            if (threats.Length == 0) continue;
            int deadline = threats.Min(t => (int)t.Arrival!.Value + SiegeWindow(port, t.Unit));
            long incoming = NearbyRelief(port, Math.Min(9, Math.Max(0, deadline - 1)));
            long shortfall = threats.Sum(t => (long)t.Unit.Soldiers) - port.Soldiers - incoming;
            long vacancy = useApprovedCompanionRules ? ArrivalCapacity(port) : (long)port.SoldierCapacity - port.Soldiers - incoming;
            if (shortfall <= 0 || vacancy <= 0) continue;

            var mission = new MilitaryOrder(MilitaryOrderKind.Transport, null, port.Id);
            var neighbors = Geography.Neighbors(port.Id).Select(p => p.Id).ToHashSet();
            foreach (var city in Places.Where(s => s.Kind == SettlementKind.City && s.Morale >= 70 &&
                (neighbors.Contains(s.Id) || City(port.Id) == s.Id) && People(s.Id).Length >= 2)
                .Select(s => (Place: s, Route: RouteFrom(s, transport.LandFormationId, transport.NavalFormationId, mission)))
                .Where(c => c.Route is { Obstacle: false, HostileBuilding: false } && c.Route.Days < deadline &&
                    (!useApprovedCompanionRules || CompanionTransportRoute(c.Route, port.Id)))
                .OrderBy(c => c.Route!.Days).ThenBy(c => c.Place.Id))
            {
                var source = city.Place;
                long threatened = PressureNear(source.Id, DefenseHorizon);
                long reserve = Math.Max(OffensiveReserve(source, port), Math.Max(threatened + 1, 10000 - NearbyRelief(source, 9)));
                var officer = CommandersAt(source.Id).Skip(1)
                    .OrderBy(p => Ability(p).Leadership + Ability(p).War).First();
                long troops = Math.Min(Math.Min(shortfall, vacancy), Math.Min(source.Soldiers - reserve, Capacity(officer)));
                if (troops <= 0) continue;
                if (Send(Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence,
                    source.Id, [officer.Id], (uint)troops, port.Id)))) return true;
            }
        }
        return false;
    }

    private long NearbyRelief(SettlementState place, int days) => World.Units.Where(u => u.OwnerId == Owner && Active(u) &&
        !u.ActiveEngagement && !u.PassiveEngagement && u.Condition is not (UnitCondition.Confused or UnitCondition.NoFormation) &&
        u.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport or MilitaryOrderKind.Move,
            SettlementId: int target } && target == place.Id &&
        (days >= 9 && MapCoordinates.Distance(u.Position, rules.Place(place).Position) <= 30 ||
            RouteTo(u, u.EffectiveOrder, u.Id) is { } route && route.Days + u.DepartureDaysRemaining <= days))
        .Sum(u => (long)u.Soldiers);

    // R1.37 P1：到达时效。路线超过 8 天，敌情早已变；城池耐久低于 150 时只接受 5 天内能到的援军。
    private bool ReliefArrivesInTime(Route route, SettlementState place)
    {
        if (route.Days > 8) return false;
        if (place.Durability >= 150) return true;
        return route.Days <= 5;
    }

    // R1.37 P1：留守分层。本城 20 天内无敌情时放宽到 5000（愿意出援），有威胁仍守 10000（原口径）。
    private long ReliefThreatFloor(SettlementState place)
    {
        long threatened = PressureNear(place.Id, DefenseHorizon);
        return threatened > 0
            ? Math.Max(threatened, 10000L - NearbyRelief(place, 9))
            : Math.Max(2000L, 5000L - NearbyRelief(place, 9));
    }

    private List<DeployUnitCommand> NearbyFieldDefense(bool crossCorpsRelief, List<DeployUnitCommand> rejected)
    {
        var plans = new List<DeployUnitCommand>();
        var cities = Places.Where(s => s.Kind == SettlementKind.City && s.ConfusionDaysRemaining == 0 &&
            s.Soldiers >= 20000 && People(s.Id).Length >= 2).ToArray();
        if (cities.Length == 0) return plans;

        var threats = World.Units.Where(u => DeploymentCandidate(u) && Opponent(u.OwnerId) &&
                u.EffectiveOrder?.Kind is (MilitaryOrderKind.AttackSettlement or MilitaryOrderKind.Move) &&
                u.Condition is UnitCondition.Normal or UnitCondition.HighSpirits)
            .Where(u => Assigned(u.Id) < u.Soldiers)
            .SelectMany(u => ThreatenedBuildings(u).Select(target => (Unit: u, Target: target)))
            .ToLookup(c => c.Target);
        var committed = new Dictionary<int, long>();
        var usedOfficers = new HashSet<int>();
        var covered = new Dictionary<int, long>();

        foreach (var target in World.Settlements.Where(s => s.OwnerId == Owner &&
            !s.IsDormant && !s.IsDestroyed && s.Durability > 0 && s.CanHostPersons && s.Facility?.BuilderUnitId is null &&
            (Direct(s) || crossCorpsRelief)).OrderByDescending(Fortified).ThenBy(s => s.Soldiers))
        {
            var attackers = threats[target.Id].Select(c => c.Unit).OrderByDescending(u => u.Soldiers).ToArray();
            if (attackers.Length == 0 || attackers.Sum(u => (long)u.Soldiers) <= ReliefDefense(target)) continue;
            var enemyWaves = attackers.ToDictionary(u => u.Id, u => WolfPackWave(Math.Max(0, u.Soldiers - Assigned(u.Id))));
            var usedBefore = new HashSet<int>(usedOfficers);
            var committedBefore = new Dictionary<int, long>(committed);
            var coveredBefore = new Dictionary<int, long>(covered);
            var neighbors = Geography.Neighbors(target.Id).Select(p => p.Id).ToHashSet();
            var sources = cities.Where(s => s.Id != target.Id && (neighbors.Contains(s.Id) || City(s.Id) == City(target.Id)))
                .Where(s => MapCoordinates.Distance(rules.Place(s).Position, rules.Place(target).Position) <= 75)
                .OrderBy(s => MapCoordinates.Distance(rules.Place(s).Position, rules.Place(target).Position))
                .ToArray();

            // 先保证每支敌军都有一支拦截队，再给大股敌军补第二、第三支；
            // 这样多路来袭时不会让第一支 2 万敌军把武将池和出兵额度一次吃光。
            for (int wave = 0; wave < 3 && plans.Count < 6; wave++)
            {
                foreach (var enemy in attackers)
                {
                    if (plans.Count >= 6 || !More) break;
                    if (ThreatTravelDays(enemy, target.Id, requireClearRoute: true) is not int approach) continue;
                    long arrival = (long)approach + enemy.DepartureDaysRemaining;
                    if (arrival > DefenseHorizon) continue;
                    int deadline = (int)Math.Min(DefenseHorizon + 1, arrival + SiegeWindow(target, enemy));
                    long assigned = Assigned(enemy.Id) + covered.GetValueOrDefault(enemy.Id);
                    long uncovered = enemy.Soldiers - assigned;
                    int waves = enemyWaves.GetValueOrDefault(enemy.Id, WolfPackWave(enemy.Soldiers));
                    if (uncovered <= 0 || wave >= waves) continue;

                    var order = new MilitaryOrder(MilitaryOrderKind.AttackUnit, null, null) { UnitId = enemy.Id };
                    int wavesLeft = waves - wave;
                    long desired = (uncovered + wavesLeft - 1) / wavesLeft;
                    long minimum = useApprovedCompanionRules ? 5000 : 8000;
                    long preferred = Math.Max(minimum, Math.Min(10_000, desired));
                    DeployUnitCommand? best = null;
                    int bestDays = deadline;
                    foreach (var source in sources)
                    {
                        // 野战拦截不是远征：只按“守城必须留下多少”留预备队，不能把同一支敌军
                        // 既算作远征风险、又在防御兵力里扣一遍，否则 4 万兵的城市也只敢出 8 千。
                        long reserve = CompanionCounterattackReserve(source);
                        long available = source.Soldiers - reserve - committed.GetValueOrDefault(source.Id);
                        if (available < minimum) continue;
                        var people = CommandersAt(source.Id).Where(p => !usedOfficers.Contains(p.Id)).ToArray();
                        if (people.Length < 2) continue;
                        // 群狼不是把武将一次吃光：多波时按住 3 人上限分人；只有一波就按“兵少队厚”放宽到 4—5 人。
                        var (shapeSlots, shapeDeputies) = DefenseTeamShape(Math.Min(available, preferred));
                        int teamSize = Math.Max(2, Math.Min(wavesLeft > 1 ? 3 : shapeSlots, people.Length / Math.Max(1, wavesLeft)));
                        var plan = FieldSortie(source, people, enemy, available, minimum, preferred,
                            0, deadline - 1, rejected, teamSize, teamSize >= 4 ? shapeDeputies : 1);
                        if (plan is null || plan.OfficerIds.Length < 2) continue;
                        plan = plan with { Policies = plan.Policies with { AttackAfterAction = false } };
                        if (rejected.Any(p => SameDeployment(p, plan)) ||
                            RouteFrom(source, plan.FormationId, plan.NavalFormationId, order, plan.Policies) is not
                                { Obstacle: false, HostileBuilding: false } route || route.Days >= bestDays) continue;
                        best = plan;
                        bestDays = route.Days;
                    }
                    if (best is null) continue;

                    plans.Add(best);
                    foreach (int officer in best.OfficerIds) usedOfficers.Add(officer);
                    committed[best.SettlementId] = committed.GetValueOrDefault(best.SettlementId) + best.Soldiers;
                    covered[enemy.Id] = covered.GetValueOrDefault(enemy.Id) + best.Soldiers;
                }
            }
            long enemyTotal = attackers.Sum(u => (long)u.Soldiers);
            long plannedTotal = plans.Sum(p => (long)p.Soldiers);
            // 添油战术是送人头：守方有城防加成，但总兵力不到敌军 65% 时宁可留城，
            // 等下一轮援军/武将到齐再按群狼投入；达到 65% 才一次性放出全部批次。
            if (plans.Count > 0 && plannedTotal * 100 >= enemyTotal * 65) return plans;
            plans.Clear();
            usedOfficers.Clear(); usedOfficers.UnionWith(usedBefore);
            committed.Clear(); foreach (var pair in committedBefore) committed[pair.Key] = pair.Value;
            covered.Clear(); foreach (var pair in coveredBefore) covered[pair.Key] = pair.Value;
        }
        return plans;
    }

    /// <summary>一股敌军需要几支拦截队：小股 1 支，万人以上 2 支，一万六以上 3 支。</summary>
    private static int WolfPackWave(long uncovered) => uncovered >= 16000 ? 3 : uncovered >= 8000 ? 2 : 1;

    /// <summary>R1.28 兵多→多队：可派兵力每 6,000 一队，但不超过“敌军需要几队”与“武将池能撑几队”，最多 3 队。</summary>
    private static int DefenseSortieTeams(long available, long uncovered, int officers)
    {
        if (available < 12_000 || officers < 4) return 1;
        int byTroops = (int)(available / 6_000);
        int byEnemy = uncovered <= 0 ? byTroops : Math.Max(1, (int)((uncovered + 5_999) / 6_000));
        int byOfficers = Math.Max(1, officers / 2);
        return Math.Clamp(Math.Min(byTroops, Math.Min(byEnemy, byOfficers)), 1, 3);
    }

    /// <summary>R1.28 兵少→队厚：单队兵力越少人越厚，多余槽位一律挂计略副将（不吃兵，只多一张计略）。</summary>
    private static (int Slots, int Deputies) DefenseTeamShape(long teamTroops) =>
        teamTroops >= 9_000 ? (3, 1) : teamTroops >= 6_000 ? (4, 2) : (5, 2);


    private DeployUnitCommand? FieldSortie(SettlementState source, OfficerState[] people, UnitState enemy,
        long available, long minimum, long preferred, int delay, int deadline, List<DeployUnitCommand> rejected,
        int maxMembers = 0, int deputies = 1)
    {
        if (available < minimum || deadline < delay) return null;
        int slots = maxMembers > 0 ? Math.Min(maxMembers, people.Length)
            : useApprovedCompanionRules ? Math.Min(3, people.Length) : Math.Min(5, people.Length / 2);
        long standard = useApprovedCompanionRules ? Math.Min(10_000, available) : 25000;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackUnit, null, null) { UnitId = enemy.Id };
        DeployUnitCommand? fallback = null;
        for (int i = 0; i < people.Length; i++)
        {
            var leader = people[i];
            // R1.9：防御/野战出击不再按“官职主将 + 纯军师优先”填 4 人混编队。
            // 改为和攻城一致的 3 人同系上限，先保证本队有同系连锁和第二个前排；
            // 没有合格同系搭档时不硬凑，宁可用 2 人队或不出击。
            // R1.28：兵少时由调用方把 slots 放大到 4—5、deputies 放到 2——队少但要厚，
            // 多出来的槽只挂计略副将（不吃兵，白拿混乱/攻心/辱骂）。
            var members = useApprovedCompanionRules
                ? DefenseRoster(people, enemy, slots, deputies)
                : new[] { leader }.Concat(people.Skip(i + 1)
                    .OrderByDescending(p => p.BaseAbilities.Intelligence - p.BaseAbilities.War >= 8)
                    .ThenBy(p => PersonnelRulebook.AffinityDistance(p, leader)).Take(slots - 1)).ToArray();
            if (members.Length == 0) continue;
            var actualLeader = members[0];
            long troops = Math.Min(available, Math.Min(standard, Math.Min(preferred, Capacity(actualLeader))));
            if (troops < minimum) continue;
            var plan = Deployment(source, members, (uint)troops, order, null, enemy, true, delay: delay,
                fieldInterception: (deadline, minimum));
            if (plan is null) continue;
            fallback ??= plan;
            if (plan.Soldiers < preferred) continue;
            fallback = plan;
            break;
        }
        return fallback is not null && !rejected.Any(p => SameDeployment(p, fallback)) ? fallback : null;
    }

    private bool HasNearbyDefenseCommitment(SettlementState source)
    {
        if (source.Kind != SettlementKind.City) return false;
        foreach (var defender in World.Units.Where(u => Active(u) && u.OwnerId == Owner &&
            u.ServicePlaceId == source.Id && !u.Policies.AttackAfterAction &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit }))
        {
            var enemy = World.Units.FirstOrDefault(u => u.Id == defender.EffectiveOrder!.UnitId);
            if (enemy is null || !Active(enemy) || !Opponent(enemy.OwnerId) ||
                ProjectedOrder(enemy) is not { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } ||
                id == source.Id) continue;
            if (World.Settlements.Any(s => s.Id == id && s.OwnerId == Owner && !s.IsDestroyed && !s.IsDormant))
                return true;
        }
        return false;
    }

    private int SiegeWindow(SettlementState target, UnitState enemy)
    {
        if (target.Soldiers == 0 || target.Morale == 0) return 1;
        if (rules.CombatFormation(enemy) is not { } attack || rules.Place(target).Combat is not { } defense) return 1;
        int leader = enemy.CommanderId is int id && Abilities.TryGetValue(id, out var a) ? a.Leadership : 0;
        int garrison = World.Officers.Where(p => p.SettlementId == target.Id && p.OwnerId == Owner && p.IsServing && !p.IsDormant)
            .Select(p => Ability(p).Leadership).DefaultIfEmpty(0).Max();
        uint loss = CombatMath.TroopDamage(new(enemy.Soldiers, enemy.Morale, leader, 1, 10),
            new(target.Soldiers, target.Morale, garrison, 1, target.ConfusionDaysRemaining > 0 ? 8 : 10),
            attack, defense, true, target.Durability);
        int walls = rules.Formation(enemy).Attack?.DamagesWalls == true
            ? CombatMath.DurabilityDamage(enemy.Soldiers, leader, attack.AgainstWalls, target.Durability) : 0;
        long soldierDays = loss == 0 ? 10 : (target.Soldiers + (long)loss - 1) / loss;
        long wallDays = walls == 0 ? 10 : (target.Durability + (long)walls - 1) / walls;
        return (int)Math.Min(10, Math.Min(soldierDays, wallDays));
    }

    private void EvacuateOfficers(int gate, int city)
    {
        GameCommand Move(ImmutableArray<int> ids) => Command((id, owner, sequence) =>
            new MoveOfficersCommand(id, owner, sequence, ids, city));
        var eligible = People(gate).Select(p => p.Id).Where(id => Legal(Move([id]))).ToImmutableArray();
        if (eligible.IsEmpty || submit(Move(eligible), null)) return;
        // A joint transfer can fail governance checks even when individual moves are legal.
        foreach (int id in eligible)
        {
            if (World.Simulation.Boundary != SimulationBoundary.Stable) break;
            var move = Move([id]);
            if (Legal(move)) submit(move, null);
        }
    }

    // Identity/sequence are envelopes; rejection reuse depends on the full plan and the exact world above.
    private static bool SameDeployment(DeployUnitCommand first, DeployUnitCommand second) =>
        first.SettlementId == second.SettlementId && first.Soldiers == second.Soldiers &&
        first.FormationId == second.FormationId && first.NavalFormationId == second.NavalFormationId &&
        first.Order == second.Order && first.DepartureDelayDays == second.DepartureDelayDays &&
        first.Waypoint == second.Waypoint && first.Policies == second.Policies && first.ConfirmAttack == second.ConfirmAttack &&
        first.OfficerIds.AsSpan().SequenceEqual(second.OfficerIds.AsSpan()) &&
        first.Tactics.Count == second.Tactics.Count && first.Tactics.All(p => second.Tactics.TryGetValue(p.Key, out var tactic) && tactic == p.Value) &&
        first.Positions.Count == second.Positions.Count && first.Positions.All(p => second.Positions.TryGetValue(p.Key, out var position) && position == p.Value);

    private long ReliefDefense(SettlementState place) => Defense(place) + NearbyRelief(place, 9);

    // R1.39：守城增援的安全系数。守方按 1.5 倍敌军兵力备兵，才够扛住第二波与破墙后的近战。
    private const double ReliefSafetyFactor = 1.5;

    private long ReliefShortfall(SettlementState place, long threat, long inbound = 0) =>
        // R1.39c：原来 ReliefDefense 里已经含 NearbyRelief（9 天内能回城的部队），
        // shortfall 又减了一次 inbound，同一支援军被扣两遍，缺口被系统性算小。
        // 改为“城内部队 + max(邻援, 路上援军)”，两支集合取大者只扣一次。
        Math.Max(0, (long)Math.Ceiling(threat * ReliefSafetyFactor) - Defense(place)
            - Math.Max(NearbyRelief(place, 9), inbound));

    private long TransportBudget(SettlementState place)
    {
        long amount = place.Soldiers + (long)place.Wounded / 2 - BuildingReserve(place);
        foreach (var u in World.Units.Where(u => u.OwnerId == Owner && FieldUnit(u) && u.EffectiveOrder is not null))
            if (u.EffectiveOrder is { Kind: MilitaryOrderKind.Construct, Construction: { } construction } &&
                Policy.OrdinaryFacilityIds.Contains(construction.FacilityTypeId)) continue;
            else if (u.EffectiveOrder is { Kind: MilitaryOrderKind.Transport, SettlementId: int destination })
            { if (destination == place.Id) amount += (long)u.Soldiers + u.Wounded; }
            else if (u.ServicePlaceId == place.Id) amount += ((long)u.Soldiers + u.Wounded) / 2;
        return amount;
    }
    private void Transport()
    {
        bool crossCorpsTransport = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsTransport;
        bool Front(SettlementState s) => Related(s.Id).Any(p => p.OwnerId != Owner && p.OwnerId is int id &&
            !World.Forces.Single(f => f.Id == id).IsBarbarian);
        var geography = Geography;
        var receivers = World.Settlements.Where(s => s.OwnerId == Owner && !s.IsDormant && !s.IsDestroyed &&
            s.Durability > 0 && s.CanHostPersons && s.Facility?.BuilderUnitId is null).ToArray();
        var incoming = World.Units.Where(u => u.OwnerId == Owner && FieldUnit(u) && u.EffectiveOrder is
                { Kind: MilitaryOrderKind.Transport or MilitaryOrderKind.Return, SettlementId: not null })
            .GroupBy(u => u.EffectiveOrder!.SettlementId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(u => (long)u.Soldiers + u.Wounded));
        var capacity = receivers.ToDictionary(s => s.Id,
            s => Math.Max(0, (long)s.SoldierCapacity - s.Soldiers - s.Wounded - incoming.GetValueOrDefault(s.Id)));
        if (useApprovedCompanionRules)
        {
            CompanionTransport(receivers, CompanionTransportBudgets(receivers), capacity, crossCorpsTransport);
            return;
        }
        var budgets = receivers.ToDictionary(s => s.Id, TransportBudget);
        var sources = WorkSources.Where(s => budgets[s.Id] > 0 && (!Front(s) || !geography.Priority(s.Id, Owner)) && s.Morale >= 70 &&
            People(s.Id).Length > 0 && (s.Kind != SettlementKind.City || budgets[s.Id] >= 10000))
            .OrderByDescending(s => budgets[s.Id]).Select(s => s.Id).ToArray();
        var targets = receivers.Where(s => (crossCorpsTransport || Direct(s)) &&
            capacity[s.Id] > 0 && budgets[s.Id] > 0 && Front(s) && geography.Priority(s.Id, Owner) &&
            (s.Kind == SettlementKind.City || World.Officers.Any(p => p.SettlementId == s.Id && p.IsServing)))
            .OrderBy(s => budgets[s.Id]).Select(s => s.Id).ToList();
        foreach (int home in sources)
        {
            if (!More || targets.Count == 0) break;
            var source = WorkSources.FirstOrDefault(s => s.Id == home);
            if (source is null) continue;
            var person = People(home).OrderBy(p => (long)Ability(p).War + Ability(p).Intelligence + Ability(p).Politics + Ability(p).Leadership).FirstOrDefault();
            if (person is null) continue;
            foreach (int destination in targets.OrderBy(id => Near(home, id) ? 0 : 1).ToArray())
            {
                uint soldiers = (uint)Math.Min(capacity[destination], Math.Min(10000, Math.Min(source.Soldiers, Capacity(person))));
                if (soldiers == 0) continue;
                bool fallback = source.Kind != SettlementKind.City && soldiers == source.Soldiers;
                var transit = fallback ? Basic([person], true) : rules.TransportFormations is { } transport
                    ? (transport.LandFormationId, transport.NavalFormationId) : ((int Land, int? Naval)?)null;
                if (transit is not { } pair || RouteFrom(source, pair.Land, pair.Naval,
                    new(fallback ? MilitaryOrderKind.Return : MilitaryOrderKind.Transport, null, destination),
                    fallback ? Policies(true) : new()) is not { Obstacle: false, HostileRegion: false }) continue;
                GameCommand? command;
                if (fallback) command = Deployment(source, [person], Math.Min(soldiers, Capacity(person)),
                    new(MilitaryOrderKind.Return, null, destination), World.Settlements.Single(s => s.Id == destination), null, false, true);
                else
                {
                    command = Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence, home, [person.Id], soldiers, destination));
                }
                targets.Remove(destination);
                Send(command); break;
            }
        }
    }
}
