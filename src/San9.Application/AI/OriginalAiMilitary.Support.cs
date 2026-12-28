using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private Route? UnitTo(UnitState unit, int home) => RouteTo(unit, new(MilitaryOrderKind.Return, null, home), unit.Id);
    private UnitState[] Pressure(int home, bool includeNew = false) => World.Units.Where(u => Active(u) &&
        (includeNew || u.HasEnteredDailyCycle) && ProjectedOrder(u) is
        { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } && target == home).ToArray();
    private long PressureNear(int home, int days) => Pressure(home).Where(u => UnitTo(u, home) is { } r && r.Days < days).Sum(u => (long)u.Soldiers);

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
                building.OwnerId is int owner && OriginalAiStrategy.IsOpponent(World, unit.OwnerId, owner, engine.Companion))) is not null);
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
            var q = World.Units.Where(u => Departed(u) && u.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } && target == home.Id).ToArray();
            var pressure = p.Concat(q).Select(u => u.Id).ToHashSet();
            MilitaryEngagementSnapshot? engagements = null;
            bool ThirdCandidate(UnitState unit) => unit.ServicePlaceId == home.Id &&
                unit.Order?.UnitId is int target && World.Units.Any(u => u.Id == target && !u.IsEmbedded) &&
                !(engagements ??= MilitaryEngagementQuery.Capture(World, rules)).Units.Contains(unit.Id);
            // Route time only matters after at least one group's non-spatial predicates pass.
            var candidates = available.Where(u => pressure.Count > 0 && RetreatBuildingTarget(u)?.Id != home.Id || ThirdCandidate(u))
                .Select(u => (Unit: u, Route: UnitTo(u, home.Id))).Where(c => c.Route is not null).ToArray();
            long threshold = 6000 + Math.Min(20000, 4000L * p.Count(u => UnitTo(u, home.Id) is { Days: < 5 } && ClearRetreatPressureRoute(home, u)));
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
    private bool Recall(UnitState unit, int home) => Send(Command((id, owner, sequence) =>
        new OrderUnitCommand(id, owner, sequence, unit.Id, new(MilitaryOrderKind.Return, null, home)) { Policies = Policies() }));

    private void Deploy()
    {
        bool crossCorpsRelief = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsRelief;
        var failedSources = new HashSet<int>();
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
            var group0 = Places.Where(s => s.ConfusionDaysRemaining == 0 && Pressure(s.Id, Advanced).Any(u => Opponent(u.OwnerId))).Select(s => s.Id).ToHashSet();
            for (int group = 0; group < 2 && !chosen; group++)
            {
                foreach (var source in Places.Where(s => !failedSources.Contains(s.Id) && s.ConfusionDaysRemaining == 0 && s.Soldiers >= 20000 && People(s.Id).Length >= 2 &&
                    (group == 0 ? group0.Contains(s.Id) : !group0.Contains(s.Id))))
                {
                    var people = Commanders(ProtectRuler ? People(source.Id).Where(p => p.Id != Force.LeaderId) : People(source.Id));
                    var basic = Basic([people[0]]);
                    if (basic is null) continue;
                    var targets = World.Units.Where(u => DeploymentCandidate(u) && Opponent(u.OwnerId) &&
                        (group == 0 ? ProjectedOrder(u) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int home } && home == source.Id
                            : u.EffectiveOrder?.Kind == MilitaryOrderKind.Construct) &&
                        rules.RegionAt(u.Position) is int region && Near(source.Id, region))
                        .Select(u => (Unit: u, Route: group == 0 ? UnitTo(u, source.Id) :
                            RouteFrom(source, u.FormationId!.Value, u.NavalFormationId,
                                new(MilitaryOrderKind.AttackUnit, null, null) { UnitId = u.Id })))
                        .Where(c => c.Route is not null && c.Route.Days + c.Unit.DepartureDaysRemaining < 20 &&
                            (group != 0 || RouteFrom(source, c.Unit.FormationId!.Value, c.Unit.NavalFormationId,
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
                        ? preferred.OrderByDescending(c => Score(c.Unit) - c.Route!.Days - c.Unit.DepartureDaysRemaining)
                            .Concat(targets.Where(c => Assigned(c.Unit.Id) != 0)
                                .OrderBy(c => MapCoordinates.Distance(rules.Place(source).Position, c.Unit.Position))).ToArray()
                        : targets.OrderBy(c => MapCoordinates.Distance(rules.Place(source).Position, c.Unit.Position)).ToArray()
                        : targets.OrderBy(c => c.Route!.Days + c.Unit.DepartureDaysRemaining).ToArray();
                    if (group == 1 && ranked.Length > 0)
                    {
                        int minimum = ranked[0].Route!.Days + ranked[0].Unit.DepartureDaysRemaining;
                        ranked = ranked.Where(c => c.Route!.Days + c.Unit.DepartureDaysRemaining == minimum && c.Unit.Soldiers > Assigned(c.Unit.Id)).ToArray();
                    }
                    if (ranked.Length == 0) continue;
                    int count = Math.Min(5, people.Length / 2);
                    var members = new[] { people[0] }.Concat(people.Skip(1).OrderBy(p => PersonnelRulebook.AffinityDistance(p, people[0])).Take(count - 1)).ToArray();
                    long related = Pressure(source.Id).Count(u => UnitTo(u, source.Id) is { Days: < 8 });
                    uint soldiers = (uint)Math.Max(0, Math.Min(source.Soldiers - (8000 + Math.Min(20000, 4000 * related)), Math.Min(25000, Capacity(people[0]))));
                    foreach (var candidate in ranked)
                    {
                        int wait = group0.Count > 0 ? Math.Max(0, candidate.Route!.Days + candidate.Unit.DepartureDaysRemaining - 10) : candidate.Unit.DepartureDaysRemaining;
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
            foreach (var target in World.Settlements.Where(s => s.OwnerId == Owner && (crossCorpsRelief || Direct(s)) &&
                !s.IsDormant && !s.IsDestroyed && s.ConfusionDaysRemaining == 0 &&
                s.Durability > 0 && s.CanHostPersons && s.Facility?.BuilderUnitId is null)
                .Where(s => Fortified(s) || rules.TryPlace(s, out var p) && p.FacilityTypeId is int type && rules.Facilities[type].IsHarbor &&
                Policy.HarborReliefTacticId is int tactic && Force.ProvidedTactics.Contains(tactic))
                .Select(s => (Place: s, Pressure: PressureNear(s.Id, 20) - ReliefDefense(s)))
                .Where(c => c.Pressure > 0).OrderByDescending(c => c.Pressure + (c.Place.Kind == SettlementKind.City ? 500000 : 0)))
            {
                var candidates = Places.Where(s => s.Id != target.Place.Id && (RelayRelief || Near(s.Id, target.Place.Id)) &&
                    s.Soldiers > 1000 && People(s.Id).Length > 0)
                    .Select(s => (Place: s, Basic: Basic([Commanders(People(s.Id))[0]], true))).Where(c => c.Basic is not null)
                    .Select(c => (c.Place, Route: RouteFrom(c.Place, c.Basic!.Value.Land, c.Basic.Value.Naval,
                        new(MilitaryOrderKind.Return, null, target.Place.Id))))
                    .Where(c => c.Route is { Obstacle: false, HostileBuilding: false } &&
                        (Near(c.Place.Id, target.Place.Id) || c.Route!.Days <= 30))
                    .OrderBy(c => c.Route!.CellCount).ToArray();
                foreach (var candidate in candidates)
                {
                    long incoming = Pressure(candidate.Place.Id).Sum(u => (long)u.Soldiers);
                    long reserve = Fortified(candidate.Place) ? (RelayRelief ? 5000 : 10000) : 0;
                    long usable = candidate.Place.Soldiers - Math.Max(reserve, incoming);
                    if (usable <= 0) continue;
                    var person = Commanders(People(candidate.Place.Id))
                        .FirstOrDefault(p => !ProtectRuler || p.Id != Force.LeaderId);
                    if (person is null) continue;
                    uint cap = Fortified(candidate.Place) ? Math.Min(RelayRelief ? 20000u : 10000u, Capacity(person)) : Capacity(person);
                    uint amount = (uint)Math.Min(usable, cap);
                    if (!TryPlan(Deployment(candidate.Place, [person], amount,
                        new(MilitaryOrderKind.Return, null, target.Place.Id), target.Place, null, true, true))) continue;
                    chosen = true; break;
                }
                if (chosen) break;
            }
            if (!chosen) break;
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

    private long ReliefDefense(SettlementState place) => place.Soldiers +
        World.Units.Where(u => FieldUnit(u) &&
            u.EffectiveOrder is not null && u.ServicePlaceId == place.Id).Sum(u => (long)u.Soldiers) +
        World.Units.Where(u => FieldUnit(u) && u.OwnerId == Owner && u.EffectiveOrder is
            { Kind: MilitaryOrderKind.Return, SettlementId: int target } && target == place.Id).Sum(u => (long)u.Soldiers);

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
    private sealed record SupplySource(long Surplus, int Escorts, bool Front);

    private Dictionary<int, SupplySource> FrontierSupply(SettlementState[] receivers, Dictionary<int, long> incoming,
        Dictionary<int, long> remaining, Dictionary<int, long> urgent, bool gathering)
    {
        // An empty post cannot launch a sortie. Count marching enemies even if their home is now empty.
        var staffed = World.Officers.Where(p => p.IsServing && !p.IsDormant && p.UnitId is null &&
                p.SettlementId.HasValue)
            .ToLookup(p => p.SettlementId!.Value);
        var hostilePosts = World.Settlements.Where(s => !s.IsDestroyed && !s.IsDormant && s.Soldiers > 0 &&
            Opponent(s.OwnerId) && staffed[s.Id].Any(p => p.OwnerId == s.OwnerId)).ToArray();
        var marching = World.Units.Where(u => Active(u) && Opponent(u.OwnerId) &&
                u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
            .ToLookup(u => u.EffectiveOrder!.SettlementId!.Value);
        int playerWeight = PlayerFocus ? 150 : 100;
        long Weight(long amount, int? owner) => owner is int id && IsPlayerForce(id) ? amount * playerWeight / 100 : amount;
        var rearSurplus = new Dictionary<int, SupplySource>();
        foreach (var place in receivers)
        {
            // Military connections may be one-way. An enemy approach also makes the city unsafe.
            long localArmy = hostilePosts.Where(s => Near(place.Id, s.Id) || Near(s.Id, place.Id))
                .Select(s => Weight(s.Soldiers, s.OwnerId)).DefaultIfEmpty().Max();
            long attack = marching[place.Id].Sum(u => Weight(u.Soldiers, u.OwnerId));
            bool rally = place.Id == CampaignPlan?.RallyId;
            long reserve = CampaignPlan?.Reserve(place.Id) ?? 5000L;
            long committed = place.Soldiers + incoming.GetValueOrDefault(place.Id);
            bool front = localArmy > 0;
            if (attack == 0 && !rally && (!front || gathering))
            {
                // A quiet flank may help the main effort without immediately requesting the same troops back.
                remaining[place.Id] = front ? Math.Clamp(reserve - committed, 0, remaining[place.Id]) : 0;
                // Only a city with timely relief may send its last soldiers. Always leave a caretaker.
                long surplus = place.Soldiers - (place.Kind == SettlementKind.City && !front ? reserve : Math.Max(5000L, reserve));
                int keep = CampaignPlan?.ReliefBases.Contains(place.Id) == true ? 2 : 1;
                int escorts = (CampaignPlan is null ? staffed[place.Id].Count(p => p.OwnerId == Owner)
                    : People(place.Id).Length) - keep;
                if (escorts > 0 && surplus > 0 && (CampaignPlan is not null || surplus >= 5000))
                    rearSurplus[place.Id] = new(surplus, CampaignPlan is null ? 1 : escorts, front);
                continue;
            }
            long goal = Math.Max(attack, Math.Clamp(localArmy, 20000L, 80000L));
            if (CampaignPlan is { } plan)
            {
                goal = Math.Max(Math.Max(attack, reserve), rally ? plan.RallyGoal : goal);
                if (attack > 0) urgent[place.Id] = Math.Max(attack, reserve) - committed;
            }
            remaining[place.Id] = Math.Clamp(goal - committed, 0, remaining[place.Id]);
        }
        return rearSurplus;
    }

    private void Transport()
    {
        bool crossCorpsTransport = OriginalAiActionPermissions.CorpsOptions(World, engine.Companion, Owner).CrossCorpsTransport;
        var receivers = World.Settlements.Where(s => s.OwnerId == Owner && !s.IsDormant && !s.IsDestroyed &&
            s.Durability > 0 && s.CanHostPersons && s.Facility?.BuilderUnitId is null).ToArray();
        var incoming = World.Units.Where(u => u.OwnerId == Owner && FieldUnit(u) && u.EffectiveOrder is
                { Kind: MilitaryOrderKind.Transport or MilitaryOrderKind.Return, SettlementId: not null })
            .GroupBy(u => u.EffectiveOrder!.SettlementId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(u => (long)u.Soldiers + u.Wounded));
        var remaining = receivers.ToDictionary(s => s.Id,
            s => Math.Max(0, (long)s.SoldierCapacity - s.Soldiers - s.Wounded - incoming.GetValueOrDefault(s.Id)));
        Dictionary<int, long> urgent = [];
        Dictionary<int, SupplySource>? rearSurplus = null;
        int Priority(int id) => urgent.GetValueOrDefault(id) > 0 ? 0 :
            rearSurplus is not null && id == CampaignPlan?.RallyId ? 1 : 2;
        int[] sources;
        List<int> targets;
        if (Campaign.Supply)
        {
            bool gathering = CampaignPlan is { RallyId: int rallyId } campaign && receivers.Any(s =>
                s.Id == rallyId && (crossCorpsTransport || Direct(s)) && remaining[rallyId] > 0 &&
                s.Soldiers + incoming.GetValueOrDefault(rallyId) < campaign.RallyGoal);
            rearSurplus = FrontierSupply(receivers, incoming, remaining, urgent, gathering);
            sources = WorkSources.Where(s => rearSurplus.ContainsKey(s.Id) && s.Morale >= 70)
                .OrderByDescending(s => rearSurplus[s.Id].Surplus).Select(s => s.Id).ToArray();
            targets = receivers.Where(s => (crossCorpsTransport || Direct(s)) && remaining[s.Id] > 0)
                .OrderByDescending(s => remaining[s.Id]).Select(s => s.Id).ToList();
        }
        else
        {
            bool Front(SettlementState s) => Related(s.Id).Any(p => p.OwnerId != Owner && p.OwnerId is int id &&
                !World.Forces.Single(f => f.Id == id).IsBarbarian);
            var geography = Geography;
            var budgets = receivers.ToDictionary(s => s.Id, TransportBudget);
            sources = WorkSources.Where(s => budgets[s.Id] > 0 && (!Front(s) || !geography.Priority(s.Id, Owner)) && s.Morale >= 70 &&
                People(s.Id).Length > 0 && (s.Kind != SettlementKind.City || budgets[s.Id] >= 10000))
                .OrderByDescending(s => budgets[s.Id]).Select(s => s.Id).ToArray();
            targets = receivers.Where(s => (crossCorpsTransport || Direct(s)) &&
                remaining[s.Id] > 0 && budgets[s.Id] > 0 && Front(s) && geography.Priority(s.Id, Owner) &&
                (s.Kind == SettlementKind.City || World.Officers.Any(p => p.SettlementId == s.Id && p.IsServing)))
                .OrderBy(s => budgets[s.Id]).Select(s => s.Id).ToList();
        }
        var dispatch = new Queue<int>(sources);
        while (dispatch.TryDequeue(out int home))
        {
            if (!More || targets.Count == 0) break;
            var source = WorkSources.FirstOrDefault(s => s.Id == home);
            if (source is null) continue;
            var person = People(home).Where(p => rearSurplus is null || p.Id != Force.LeaderId)
                .OrderBy(p => (long)Ability(p).War + Ability(p).Intelligence + Ability(p).Politics + Ability(p).Leadership)
                .FirstOrDefault();
            if (person is null) continue;
            uint available = rearSurplus is not null && CampaignPlan is not null
                ? source.Soldiers : Math.Min(10000u, source.Soldiers);
            if (rearSurplus is null) available = Math.Min(available, Capacity(person));
            else
            {
                if (rules.TransportFormations is not { } formations) continue;
                available = (uint)Math.Min(available, rearSurplus[home].Surplus);
                available = Math.Min(available, CommanderCapacity.Read(Force, person, Governance));
                available = Math.Min(available, rules.Formations[formations.LandFormationId].SoldierCapacity);
                if (formations.NavalFormationId is int naval)
                    available = Math.Min(available, rules.Formations[naval].SoldierCapacity);
            }
            foreach (int destination in targets.OrderBy(Priority).ThenBy(id => Near(home, id) ? 0 : 1).ToArray())
            {
                if (rearSurplus is not null && rearSurplus[home].Front && Priority(destination) == 2) continue;
                uint soldiers = (uint)Math.Min(remaining[destination], available);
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
                bool sent = Send(command);
                if (rearSurplus is null)
                    targets.Remove(destination);
                else
                {
                    if (sent)
                    {
                        remaining[destination] -= soldiers;
                        if (urgent.ContainsKey(destination)) urgent[destination] -= soldiers;
                        var sourceBudget = rearSurplus[home];
                        if (sourceBudget.Escorts > 1 && sourceBudget.Surplus > soldiers)
                        {
                            rearSurplus[home] = new(sourceBudget.Surplus - soldiers, sourceBudget.Escorts - 1, sourceBudget.Front);
                            // Give every other rear city a turn before seeking another escort here.
                            dispatch.Enqueue(home);
                        }
                    }
                    if (remaining[destination] == 0) targets.Remove(destination);
                    if (TraceForce is not null)
                        Trace($"supply home={home} target={destination} soldiers={soldiers} sent={sent} remaining={remaining[destination]}");
                }
                break;
            }
        }
    }
}
