using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed record MilitaryRouteEstimate(RouteReachability Status, int? Days, ImmutableArray<MapCell> Cells);

/// <summary>Sequential route queries over a fixed set of routing inputs.</summary>
public sealed class MilitaryRouteQueryContext
{
    private readonly WorldSnapshot? snapshot;
    private readonly MilitaryRulebook rules;
    private IWorldQuery? world;
    private IWorldQuery World => world ??= new WorldQuery(snapshot!);
    private readonly Dictionary<(int Owner, UnitPolicies Policies), IReadOnlyList<MapOccupancy>> deploymentOccupancy = [];
    private readonly Dictionary<ReachabilityQuery, RouteReachability> reachability = [];

    public MilitaryRouteQueryContext(WorldSnapshot snapshot, MilitaryRulebook rules)
    {
        this.snapshot = snapshot;
        this.rules = rules;
    }

    // A transaction can be queried between changes. The caller must discard this context before the next mutation.
    internal MilitaryRouteQueryContext(IWorldQuery world, MilitaryRulebook rules)
    {
        this.world = world;
        this.rules = rules;
    }

    // Speed changes route preference and ETA, but not connectivity. PlanningMap retains both
    // land/water footprints and passage rules while normalizing their relative speeds.
    private readonly record struct ReachabilityQuery(BattlefieldMap Map, WorldPosition Start, MapOccupancy Target,
        Footprint Shape, TravelMode Mode, int Owner, UnitPolicies Policies, int? MovingUnit,
        int? ConstructionRegion, NavigationArrival Arrival);

    public MilitaryRoutePlan Plan(UnitState unit, int? movingUnit, int maximumDays = 4096, int maximumExpanded = 100000) =>
        MilitaryRouteQuery.Plan(World, rules, unit, movingUnit, maximumDays, maximumExpanded);

    /// <summary>Trace the coarse route of a committed waypoint order and time each cell on that route.</summary>
    public ImmutableArray<(MapCell Cell, int Days)> TraceWaypoint(UnitState unit, int maximumCells)
    {
        if (unit.ActiveWaypoint is null || unit.EffectiveOrder is null || unit.FormationId is null) return [];
        var travel = rules.Travel(unit);
        if (travel.DailyBudget <= 0) return [];
        var route = MilitaryRouteQuery.Estimate(World, rules, unit, unit.Id, new(100000));
        if (route.Status != RouteReachability.Reachable) return [];
        var trace = ImmutableArray.CreateBuilder<(MapCell, int)>();
        var origin = unit.Cell;
        int start = route.Cells.Length > 1 && route.Cells[0] == origin ? 1 : 0;
        long cost = 0;
        for (int i = start; i < route.Cells.Length && i - start < maximumCells; i++)
        {
            var cell = route.Cells[i];
            var point = MapCoordinates.Center(cell);
            if ((i != 0 || cell != origin) && travel.Map.TerrainPassageCost(point, travel.Mode) is not null)
                cost += travel.Map.Reweight(travel.Map.PassageComponents(point, travel.Mode) * MapCoordinates.UnitsPerCell);
            trace.Add((cell, (int)Math.Min(int.MaxValue, (cost + travel.DailyBudget - 1) / travel.DailyBudget)));
        }
        return trace.ToImmutable();
    }

    /// <summary>One strategic search; frozen occupancy affects route selection, never adds to travel time.
    /// This estimate does not guarantee that daily movement will reach the destination on that day.</summary>
    public MilitaryRouteEstimate Estimate(UnitState unit, int? movingUnit, int maximumExpanded = 100000)
    {
        var travel = rules.Travel(unit);
        var route = FindRoute(unit, movingUnit, travel, maximumExpanded, connectivityOnly: false);
        int? days = route.Status == RouteReachability.Reachable
            ? (int)Math.Min(int.MaxValue, (route.Cost + travel.DailyBudget - 1) / travel.DailyBudget) : null;
        return new(route.Status, days, route.Cells);
    }

    /// <summary>Strategic connectivity only. Reuses completed estimates with identical passage conditions;
    /// neither this check nor an estimate guarantees footprint clearance during daily movement.</summary>
    public RouteReachability Reachability(UnitState unit, int? movingUnit, int maximumExpanded = 100000) =>
        FindRoute(unit, movingUnit, rules.Travel(unit), maximumExpanded, connectivityOnly: true).Status;

    private RouteCostEstimate FindRoute(UnitState unit, int? movingUnit, UnitTravel travel, int maximumExpanded,
        bool connectivityOnly)
    {
        if (travel.DailyBudget <= 0 || unit.EffectiveOrder is not { } order)
            return new(RouteReachability.Unreachable);
        var query = World;
        var target = order.IsAttack ? MilitaryCombat.TargetArea(query, order, rules) :
            order.Construction is { } construction ? rules.FacilityArea(construction.Position, construction.FacilityTypeId) :
            order.SettlementId is int home ? rules.SettlementArea(query.Settlements[home]) : new MapOccupancy(order.Position!.Value, new(1, 1));
        var arrival = MilitaryNavigation.Arrival(order);
        var key = new ReachabilityQuery(travel.Map.PlanningMap(), unit.Position, target, travel.Shape, travel.Mode,
            unit.OwnerId, unit.Policies, movingUnit, order.Construction?.RegionId, arrival);
        if (connectivityOnly && reachability.TryGetValue(key, out var cached)) return new(cached);
        var route = travel.Map.EstimateTravelCost(unit.Position, target, travel.Shape, travel.Mode,
            query.MovementOccupancy(rules, unit.OwnerId, unit.Policies, movingUnit, order.Construction?.RegionId, unit),
            new NavigationWorkBudget(maximumExpanded), arrival: arrival, includeCells: !connectivityOnly);
        if (route.Status != RouteReachability.Incomplete) reachability[key] = route.Status;
        return route;
    }

    public WorldPosition? DeploymentPosition(SettlementState source, int land, int? naval, int owner, UnitPolicies policies, uint soldiers = 1)
    {
        var travel = rules.Travel(land, naval, soldiers);
        if (travel.DailyBudget <= 0 || !rules.TryPlace(source, out var place)) return null;
        var key = (owner, policies);
        if (!deploymentOccupancy.TryGetValue(key, out var occupancy))
        {
            occupancy = MovementOccupancy.ForBuildings(World, rules, owner, policies);
            deploymentOccupancy.Add(key, occupancy);
        }
        return MilitaryRouteQuery.DeploymentPosition(travel, rules.BuildingArea(place), occupancy);
    }
}
