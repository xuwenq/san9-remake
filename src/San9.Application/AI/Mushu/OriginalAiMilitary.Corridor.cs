using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    private long GarrisonPressure(SettlementState garrison, int horizon, bool strongestOnly = false)
    {
        if (garrison.OwnerId is not int defender) return 0;
        var attack = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, garrison.Id);
        var threats = World.Units.Where(u => Active(u) && u.EffectiveOrder is
                    { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination } &&
                destination == garrison.Id && OriginalAiStrategy.IsOpponent(World, defender, u.OwnerId) &&
                RouteTo(u, attack, u.Id) is { HostileBuilding: false } pressure &&
                (long)pressure.Days + u.DepartureDaysRemaining <= horizon).Select(u => (long)u.Soldiers);
        return strongestOnly ? threats.DefaultIfEmpty(0).Max() : threats.Sum();
    }

    private long UnpinnedGarrison(SettlementState garrison, long commandCapacity, long pinned) =>
        Math.Min(commandCapacity, Math.Max(0, (long)garrison.Soldiers - (Fortified(garrison) ? 10000 : 1) - pinned));

    private readonly record struct GarrisonDeparture(UnitState Unit, long ThisXun, long NextXun, int NextXunDelay)
    {
        public (long Capacity, int Days) Arrival(int travelDays, int deadline)
        {
            int deferred = travelDays + NextXunDelay;
            return deferred <= deadline && NextXun > ThisXun ? (NextXun, deferred) :
                ThisXun > 0 ? (travelDays <= deadline ? ThisXun : 0, travelDays) : (0, deferred);
        }
    }

    private GarrisonDeparture? ForecastGarrisonDeparture(SettlementState garrison)
    {
        if (garrison.IsDormant || garrison.IsDestroyed || garrison.ConfusionDaysRemaining > 0 ||
            garrison.OwnerId is not int owner || !garrison.CanHostPersons ||
            World.Forces.FirstOrDefault(f => f.Id == owner) is not { } force ||
            !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int land) ||
            !rules.CanSelectFormation(force, land))
            return null;
        var tasks = World.Simulation.Tasks.ToLookup(t => t.OfficerId);
        var nextXun = World.Clock.Advance();
        // A foreign force's internal processing slot is invisible to other planners.
        bool canOrderNow = planning is not null && owner != Owner ||
            !World.Simulation.Controls.Take(World.Simulation.ActiveControl).Any(c => c.ForceId == owner);
        long thisXun = 0, next = 0;
        foreach (var officer in World.Officers.Where(p => p.OwnerId == owner && p.SettlementId == garrison.Id &&
                     p.UnitId is null && p.IsServing && !p.IsDormant))
        {
            long capacity = Math.Min(CommanderCapacity.Read(force, officer, Governance), rules.Formations[land].SoldierCapacity);
            var reservations = tasks[officer.Id];
            if (canOrderNow && !officer.Acted && !reservations.Any()) thisXun += capacity;
            if (reservations.All(t => t.Due.DayNumber <= nextXun.DayNumber &&
                t.Journey is { DestinationPlaceId: var home } journey && home == garrison.Id &&
                (journey.ReturnLeg is not null || t.Kind == "personnel-search" && journey.Route.Origin == journey.Route.Destination)))
                next += capacity;
        }
        long deployable = (long)garrison.Soldiers - (Fortified(garrison) ? 10000 : 1);
        if (deployable <= 0 || next <= 0) return null;
        int? naval = rules.BasicNavalFormationId;
        if (!rules.ValidFormationPair(land, naval) || naval is int boat && !rules.CanSelectFormation(force, boat))
            naval = null;
        var policies = new UnitPolicies();
        var start = Navigation.DeploymentPosition(garrison, land, naval, owner, policies);
        return start is { } position ? new(new UnitState(0, owner, position, 1)
            { FormationId = land, NavalFormationId = naval, Policies = policies },
            Math.Min(thisXun, deployable), Math.Min(next, deployable),
            (int)(nextXun.DayNumber - World.Clock.DayNumber)) : null;
    }

    internal bool SafeAttackCorridor(SettlementState source, int target, int land, int? naval,
        uint soldiers, UnitPolicies policies, int departureDelay)
    {
        var start = Navigation.DeploymentPosition(source, land, naval, Owner, policies);
        if (start is not { } position) return false;
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target);
        var route = RouteTo(new UnitState(0, Owner, position, soldiers)
            { FormationId = land, NavalFormationId = naval, Policies = policies }, order);
        return route is { HostileBuilding: false } && SafeAttackCorridor(route, target, soldiers, departureDelay);
    }

    private bool SafeAttackCorridor(Route route, int target, uint soldiers, int departureDelay)
    {
        // Use the whole corridor, including cells outside a city's building footprint.
        // Keep the forecast bounded by testing the closest crossing point per city.
        foreach (var garrison in World.Settlements.Where(s => s.Id != target && s.Kind == SettlementKind.City &&
                     s.Soldiers > soldiers && Opponent(s.OwnerId)))
        {
            if (!rules.TryPlace(garrison, out var place) ||
                World.Forces.Any(f => f.Id == garrison.OwnerId && f.IsBarbarian) &&
                !BarbarianReadyToAttack(garrison, garrison.OwnerId!.Value)) continue;
            int crossingIndex = FindScreeningCrossing(route.Cells, place.Position);
            if (crossingIndex < 0) continue;
            if (ForecastGarrisonDeparture(garrison) is not { } defenders) continue;
            var crossing = MapCoordinates.Center(route.Cells[crossingIndex]);
            int crossingDay = departureDelay + (int)(((long)(crossingIndex + 1) * route.Days +
                route.CellCount - 1) / route.CellCount);
            var approach = RouteTo(defenders.Unit, new MilitaryOrder(MilitaryOrderKind.Move, crossing, null));
            (long Capacity, int Days)? arrival = approach is { HostileBuilding: false }
                ? defenders.Arrival(approach.Days, crossingDay) : null;
            int? interceptDay = arrival?.Days;
            long pinned = GarrisonPressure(garrison, crossingDay);
            long ready = UnpinnedGarrison(garrison, arrival?.Capacity ?? 0, pinned);
            bool blocked = BlocksInterception(soldiers, ready, interceptDay, crossingDay);
            attackForecasts.Add(new(Owner, target, garrison.Id, "interception", garrison.Soldiers,
                pinned, ready, interceptDay, blocked, crossingDay));
            if (blocked) return false;
        }
        return true;
    }

    private const int AssaultFireLossPercent = 20;

    private readonly record struct AssaultFireExposure(long FirstDay, long LastDay, uint LastDayLoss, long OrdinaryLoss, uint TacticLoss)
    {
        public long Loss => OrdinaryLoss + TacticLoss;
    }

    internal DeployUnitCommand? ScreenAssaultRoute(DeploymentPlan batch, DeployUnitCommand command, SettlementState source,
        SettlementState target, bool avoidFire, bool advanceThroughVacantOutposts, Action<int>? onBlocked = null)
    {
        if (batch.Preview(command, out var prepared) != CommandRejection.None) return null;
        var unit = new UnitState(checked((int)(World.Simulation.NextUnitId + batch.Count)), Owner, prepared!.Start, command.Soldiers)
        {
            FormationId = command.FormationId, NavalFormationId = prepared.NavalId, Policies = command.Policies,
            Order = command.Order, ServicePlaceId = source.Id, Morale = source.Morale
        };
        Route? Plan(WorldPosition? via) => RouteTo(unit, command.Order, waypoint: via) is { } route &&
            (!advanceThroughVacantOutposts || FirstVacantOutpost(route, target.Id) is null) ? route : null;

        var direct = Plan(command.Waypoint);
        if (direct is null) return null;
        var travel = rules.Travel(unit);
        // Declaring the attack lowers relations before daily movement, so the target
        // force's other positions can fire even when relations are still 40–59.
        int? attackedForce = rules.Place(target).FacilityTypeId is int type && rules.Facilities[type].IsWork
            ? null : target.OwnerId;
        var batteries = avoidFire ? World.Settlements.Where(s => s.Id != target.Id && s.OwnerId is int defender &&
                !s.IsDormant && !s.IsDestroyed && s.CanHostPersons && s.Durability > 0 && s.Soldiers > 0 && s.Morale > 0 &&
                s.Facility?.BuilderUnitId is null && rules.TryPlace(s, out var place) && place.Combat is not null &&
                rules.FacilityAttack(s).Attack is not null &&
                (defender == attackedForce || MilitaryDiplomacy.AutomaticEnemy(World, defender, Owner)))
            .Select(s => (Place: s, Area: rules.SettlementArea(s), Attack: rules.FacilityAttack(s)))
            .Select(b => (b.Place, b.Area, b.Attack, Range: rules.MaximumFacilityAttackRange(b.Attack))).ToArray() : [];
        WorldQuery? movementWorld = null;
        var dailyLoss = new Dictionary<(int Garrison, int Formation), uint>();
        int? commanderLeadership = null;
        var garrisonPeople = new Dictionary<int, OfficerState[]>();
        var tacticDamage = new Dictionary<(int Garrison, int Tactic, int Formation, int Officer), uint>();
        HashSet<int>? traveling = null;
        var attackers = World.Officers.Where(p => command.OfficerIds.Contains(p.Id)).ToArray();
        bool playerArmy = World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Player);
        int computerBonus = playerArmy ? World.Simulation.ComputerDamageBonusPercent : 0;
        var exposed = Exposure(direct, command.Waypoint);
        long acceptableLoss = (long)command.Soldiers * AssaultFireLossPercent / 100;
        if (!direct.HostileBuilding && exposed.Values.Sum(e => e.Loss) <= acceptableLoss)
            return SafeAttackCorridor(direct, target.Id, command.Soldiers, command.DepartureDelayDays) ? command : null;

        var candidates = batteries.Where(b => exposed.ContainsKey(b.Place.Id))
            .SelectMany(b => AssaultDetourPoints(b.Area, b.Range, travel.Shape))
            .Where(p => p.X >= 0 && p.Y >= 0 && p.X < travel.Map.FineWidth && p.Y < travel.Map.FineHeight &&
                travel.Map.PassageCost(p, travel.Shape, travel.Mode, []) is not null)
            .Distinct().Select(p => (Point: p, Route: Plan(p)))
            .Where(p => p.Route is { HostileBuilding: false }).OrderBy(p => p.Route!.Days).ThenBy(p => p.Route!.CellCount);
        foreach (var (via, route) in candidates)
        {
            if (useApprovedCompanionRules && !WithinCompanionAttackRange(source, target, via) ||
                Exposure(route!, via).Values.Sum(e => e.Loss) > acceptableLoss ||
                !SafeAttackCorridor(route!, target.Id, command.Soldiers, command.DepartureDelayDays)) continue;
            var detour = command with { Waypoint = via };
            if (batch.Preview(detour, out _) == CommandRejection.None) return detour;
        }

        foreach (int id in exposed.OrderBy(p => p.Value.FirstDay).ThenByDescending(p => p.Value.Loss).Select(p => p.Key))
            onBlocked?.Invoke(id);
        return null;

        OfficerState[] GarrisonPeople(SettlementState garrison)
        {
            if (!garrisonPeople.TryGetValue(garrison.Id, out var members))
            {
                traveling ??= World.Simulation.Tasks.Where(t => t.Journey is not null).Select(t => t.OfficerId).ToHashSet();
                members = World.Officers.Where(p => p.SettlementId == garrison.Id && p.UnitId is null &&
                    p.OwnerId == garrison.OwnerId && p.IsServing && !p.IsDormant && !traveling.Contains(p.Id)).ToArray();
                garrisonPeople.Add(garrison.Id, members);
            }
            return members;
        }

        uint FacilityTacticRisk(SettlementState garrison, FormationRule formation, WorldPosition position, long day)
        {
            if (rules.FacilityTacticProfile(garrison, engine.Companion) is not { OpportunityChance: > 0 } ||
                rules.FacilityTactic(garrison, engine.Companion) is not { } selected)
                return 0;
            var tactic = selected.Effect == TacticEffect.TrapSelection ? rules.TrapAt(position) : selected;
            if (tactic?.Category is not int category || tactic.Effect is not
                (TacticEffect.Trap or TacticEffect.Defection or TacticEffect.Illusion or TacticEffect.Sorcery or TacticEffect.Martial))
                return 0;
            bool water = rules.Map.IsWater(position);
            if (tactic.TargetTerrain == TacticTargetTerrain.Land && water || tactic.TargetTerrain == TacticTargetTerrain.Water && !water)
                return 0;
            var members = GarrisonPeople(garrison);
            if (!members.Any(p => p.IsCommander && p.Injury == 0)) return 0;
            var actor = members.Where(p => p.Injury == 0 && p.TacticCooldown <= day + 1)
                .OrderByDescending(p => (tactic.Effect == TacticEffect.Martial ? (long)Ability(p).War * 25 :
                    (long)Ability(p).Intelligence * 12) + p.TacticProficiencies[category]).ThenBy(p => p.Id).FirstOrDefault();
            if (actor is null) return 0;
            var key = (garrison.Id, tactic.Id, formation.Id, actor.Id);
            if (tacticDamage.TryGetValue(key, out uint cached)) return cached;
            int proficiency = actor.TacticProficiencies[category];
            int intelligence = Ability(actor).Intelligence;
            bool countered = tactic.Effect == TacticEffect.Trap && !formation.BypassesPassiveCounters &&
                command.Tactics.Values.Any(id => id is int equipped && rules.Tactics[equipped].Effect == TacticEffect.CounterTrap);
            uint damage = 0;
            if (!countered && (tactic.Effect == TacticEffect.Martial ||
                TacticMath.IntelligenceSuccessChance(intelligence, attackers.Select(p => Ability(p).Intelligence).DefaultIfEmpty(0).Max(),
                    engine.Companion.AdjustIntelligenceTacticSuccess) > 0))
            {
                damage = tactic.Effect switch
                {
                    TacticEffect.Trap => TacticMath.TrapDamage(proficiency, intelligence, tactic.Power, 10, unit.Soldiers),
                    TacticEffect.Defection => TacticMath.Defection(proficiency, intelligence, tactic.Power, 10, unit.Soldiers, false),
                    TacticEffect.Illusion or TacticEffect.Sorcery => TacticMath.IllusionDamage(proficiency, intelligence,
                        tactic.Power, 10, unit.Soldiers, tactic.Effect == TacticEffect.Sorcery),
                    _ => TacticMath.MartialDamage([new(tactic.Power, proficiency, Ability(actor).War, false)],
                        false, 10, false, unit.Soldiers, engine.Companion,
                        new(garrison.Soldiers, Ability(actor).Leadership, 0, false)).Applied,
                };
                if (computerBonus > 0 && tactic.Effect != TacticEffect.Defection &&
                    !World.Simulation.Controls.Any(c => c.ForceId == garrison.OwnerId && c.Kind == ControllerKind.Player))
                    damage = CombatMath.AdjustComputerDamage(damage, unit.Soldiers, computerBonus);
            }
            tacticDamage.Add(key, damage);
            return damage;
        }

        Dictionary<int, AssaultFireExposure> Exposure(Route route, WorldPosition? waypoint)
        {
            var near = batteries.Where(b => route.Cells.Prepend(unit.Cell).Any(c => b.Area.IntersectsExpanded(
                travel.AreaAt(MapCoordinates.Center(c)), b.Range + 3 * MapCoordinates.UnitsPerCell))).ToArray();
            var result = new Dictionary<int, AssaultFireExposure>();
            if (near.Length == 0) return result;

            void Record(WorldPosition point, long startDay, long endDay, bool tacticOpportunity = true)
            {
                var occupied = travel.AreaAt(point);
                var formation = rules.Formation(unit, point);
                if (formation.Combat is not { } defense) return;
                foreach (var battery in near)
                {
                    if (!battery.Area.IntersectsExpanded(occupied, battery.Range) ||
                        !battery.Area.IntersectsExpanded(occupied, rules.FacilityAttackRange(battery.Place, point, World.Settlements)))
                        continue;
                    long first = Math.Max(startDay, battery.Place.ConfusionDaysRemaining);
                    if (endDay < first) continue;
                    var key = (battery.Place.Id, formation.Id);
                    if (!dailyLoss.TryGetValue(key, out uint loss))
                    {
                        var garrison = battery.Place;
                        int leader = GarrisonPeople(garrison).Select(p => Ability(p).Leadership).DefaultIfEmpty(0).Max();
                        commanderLeadership ??= Governance.SelectCommander(attackers, Abilities) is { } commander ? Ability(commander).Leadership : 0;
                        loss = CombatMath.TroopDamage(new(garrison.Soldiers, garrison.Morale, leader, 1, 10),
                            new(unit.Soldiers, unit.Morale, commanderLeadership.Value, 1, 10),
                            rules.Place(garrison).Combat!, defense, false, 0, battery.Attack.UsesRockfallPower);
                        if (computerBonus > 0 &&
                            !World.Simulation.Controls.Any(c => c.ForceId == garrison.OwnerId && c.Kind == ControllerKind.Player))
                            loss = CombatMath.AdjustComputerDamage(loss, unit.Soldiers, computerBonus);
                        dailyLoss.Add(key, loss);
                    }

                    if (!result.TryGetValue(battery.Place.Id, out var prior))
                        prior = new(first, first - 1, 0, 0, 0);
                    // One ordinary exchange per garrison per day. If both formations appear that
                    // day, use the higher damage rather than charging for every step in range.
                    long added = first <= prior.LastDay && endDay >= prior.LastDay ? Math.Max(0L, (long)loss - prior.LastDayLoss) : 0;
                    added += Math.Max(0, endDay - Math.Max(first - 1, prior.LastDay)) * loss;
                    uint lastLoss = endDay > prior.LastDay ? loss : endDay == prior.LastDay ? Math.Max(loss, prior.LastDayLoss) : prior.LastDayLoss;
                    uint tacticLoss = tacticOpportunity ? FacilityTacticRisk(battery.Place, formation, point, endDay) : 0;
                    result[battery.Place.Id] = new(prior.FirstDay, Math.Max(endDay, prior.LastDay), lastLoss,
                        prior.OrdinaryLoss + added, Math.Max(prior.TacticLoss, tacticLoss));
                }
            }

            // Use the real movement planner through the final waypoint and attack approach.
            // The strategic path above keeps this more expensive forecast local to likely exposures.
            movementWorld ??= new WorldQuery(attackedForce is int defender ? World with
            {
                Relations = World.Relations.Select(r => r.Value >= 40 &&
                    r.FirstId == Math.Min(Owner, defender) && r.SecondId == Math.Max(Owner, defender)
                    ? r with { Value = 35 } : r).ToArray()
            } : World);
            var moving = unit with { Waypoint = waypoint };
            var date = World.Clock;
            var budget = new NavigationWorkBudget(100000);
            int delay = command.DepartureDelayDays;
            if (delay > 0) Record(unit.Position, 0, delay - 1);
            for (int d = 0; d < delay; d++) date = date.NextDay();
            long limit = (long)delay + Math.Clamp(2L * route.Days + 10, 10, 4096);
            for (long day = delay; day < limit; day++, date = date.NextDay())
            {
                var step = MilitaryNavigation.Advance(movementWorld, moving, moving.Id, rules,
                    MilitaryNavigation.Budget(moving, rules), budget, date);
                foreach (var point in step.Navigation.Steps) Record(point, day, day, tacticOpportunity: false);
                Record(step.Position, day, day);
                if (step.Arrived) return result;
                if (budget.Exhausted || step.Status is NavigationStatus.Planning or NavigationStatus.Unreachable) break;
                var endArea = travel.AreaAt(step.Position);
                bool closeToBattery = near.Any(b => day >= b.Place.ConfusionDaysRemaining &&
                    b.Area.IntersectsExpanded(endArea, MapCoordinates.UnitsPerCell) &&
                    b.Area.IntersectsExpanded(endArea, rules.FacilityAttackRange(b.Place, step.Position, World.Settlements)));
                moving = MilitaryNavigation.Apply(moving, step) with { PassiveEngagement = closeToBattery };
            }
            // Keep any observed exposure when a bounded daily trace can't finish. Check the rest
            // against the strategic path at the final movement speed.
            long spent = 0;
            var previous = unit.Position;
            foreach (var cell in route.Cells)
            {
                var point = MapCoordinates.Center(cell);
                int length = Math.Abs(point.X - previous.X) + Math.Abs(point.Y - previous.Y);
                long startDay = spent / travel.DailyBudget + delay;
                spent += travel.Map.Reweight(travel.Map.PassageComponents(point, travel.Mode) * length);
                long endDay = Math.Max(startDay, (spent - 1) / travel.DailyBudget + delay);
                Record(point, startDay, endDay);
                previous = point;
            }
            return result;
        }
    }

    private static IEnumerable<WorldPosition> AssaultDetourPoints(MapOccupancy area, int range, Footprint unit)
    {
        // A wide bend can keep both legs clear when a waypoint just past the firing
        // line makes the approach to that waypoint cut through the corner of the range.
        foreach (int cells in new[] { 1, 3, 5, 7, 9 })
        {
            long margin = (long)cells * MapCoordinates.UnitsPerCell;
            long x = range + unit.Width / 2L + margin, y = range + unit.Height / 2L + margin;
            foreach (long horizontal in new[] { area.Left - x, area.Position.X, area.Right + x })
                foreach (long vertical in new[] { area.Top - y, area.Position.Y, area.Bottom + y })
                    if (horizontal is >= 0 and < int.MaxValue - MapCoordinates.UnitsPerCell &&
                        vertical is >= 0 and < int.MaxValue - MapCoordinates.UnitsPerCell &&
                        (horizontal != area.Position.X || vertical != area.Position.Y))
                        yield return MapCoordinates.Center(MapCoordinates.Cell(new((int)horizontal, (int)vertical)));
        }
    }

    internal static int FindScreeningCrossing(IReadOnlyList<MapCell> cells, WorldPosition city)
    {
        long closest = 75;
        int crossing = -1;
        for (int i = 0; i < cells.Count; i++)
        {
            long distance = MapCoordinates.Distance(MapCoordinates.Center(cells[i]), city);
            if (distance > closest) continue;
            closest = distance;
            crossing = i;
        }
        return crossing;
    }

    internal static bool BlocksInterception(uint attackers, long defenders, int? interceptDay, int crossingDay) =>
        defenders > attackers && interceptDay is int arrival && arrival <= crossingDay;
}
