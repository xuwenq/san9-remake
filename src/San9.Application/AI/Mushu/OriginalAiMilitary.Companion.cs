using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    // Original China map destination limits, indexed by authored city ID.
    private static readonly int[] ChinaAttackDays =
    [
        51, 50, 41, 50, 36, 38, 38, 44, 51, 32, 29, 28, 35, 42, 35, 43, 50, 54, 56, 52,
        54, 47, 40, 50, 26, 34, 50, 30, 44, 46, 52, 53, 50, 50, 50, 36, 47, 46, 47, 39,
        53, 40, 41, 52, 40, 54, 38, 27, 33, 30
    ];

    private bool CompanionAttackBudget(MushuAiGroup group)
    {
        if (Frenzy) return true;
        int cities = Places.Count(p => p.Kind == SettlementKind.City);
        var salaries = content.Information.Offices.ToDictionary(o => o.Id, o => o.Salary);
        long money = OriginalAiProjection.SalaryDemand(World, Corps, salaries) + Math.Clamp(cities, 2, 10) * 2048L;
        if (Corps.Treasury.Money < money) return false;
        var homes = Places.Select(p => p.Id).ToHashSet();
        var units = World.Units.Where(Direct).Select(u => u.Id).ToHashSet();
        int officers = World.Officers.Count(p => p.OwnerId == Owner && p.IsServing && !p.IsDormant &&
            (p.SettlementId is int place && homes.Contains(place) || p.UnitId is int unit && units.Contains(unit)));
        if (officers * (group == MushuAiGroup.ReducedActivity ? 16L : 10L) / 32 < cities) return false;
        var food = FoodSupplyForecast.Capture(World, Owner, corpsId, engine.Companion);
        return food.Balance >= food.DailyConsumption * (FoodSupplyForecast.DaysUntilHarvest(food) + 60L);
    }

    internal static long CompanionPersonnelStrength(long available, int officers)
    {
        if (available < 5000 || officers <= 0) return 0;
        long cap = MushuTuning.SoldiersPerOfficerAttackCap;
        long required = Math.Max(1L, (available + cap / 2) / cap);
        if (officers < required) return officers * cap;
        return available + available * Math.Min(3 * required, officers - required) / (10 * required);
    }

    private long CompanionDefendedStrength(SettlementState target, long soldiers, int defender)
    {
        long required = (soldiers + 5000) / 10000;
        if (required == 0 || World.Forces.Any(f => f.Id == defender && f.IsBarbarian)) return soldiers;
        var units = World.Units.Where(u => u.OwnerId == defender && u.ServicePlaceId == target.Id &&
            u.EffectiveOrder?.Kind is not (MilitaryOrderKind.Construct or MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement) &&
            (u.EffectiveOrder?.Kind != MilitaryOrderKind.Move || u.EffectiveOrder.SettlementId == target.Id)).Select(u => u.Id).ToHashSet();
        int officers = World.Officers.Count(p => p.OwnerId == defender && p.IsServing && !p.IsDormant &&
            (p.SettlementId == target.Id || p.UnitId is int unit && units.Contains(unit)));
        if (officers <= required) return soldiers * Math.Max(7 * required, 10L * officers) / (10 * required);
        return CompanionPersonnelStrength(soldiers, officers);
    }

    private int CompanionAttackRatio(MushuAiGroup group)
    {
        if (Frenzy) return FrenzyAttackRatio;
        var leader = World.Officers.FirstOrDefault(p => p.Id == (Corps.LeaderId ?? Force.LeaderId));
        return (group == MushuAiGroup.Favored ? 140 : 115) + 10 * (leader?.Personality ?? 0);
    }

    private bool WithinCompanionAttackRange(SettlementState source, SettlementState target, WorldPosition? waypoint = null)
    {
        if (!useApprovedCompanionRules || Force.IsBarbarian) return true;
        long minimum = FrenzyLevel switch { 1 => Fortified(source) ? 20000L : 10000L, _ => Fortified(source) ? 12000L : 8000L };
        if (source.Soldiers < minimum) return false;
        bool light = target.Soldiers <= 3000;
        int city = City(target.Id);
        int maximum = light ? 30 : content.ContentSetId == "san9pk-tc101" && city >= 0 && city < ChinaAttackDays.Length ? ChinaAttackDays[city] + 2 : 52;
        var commander = CommandersAt(source.Id).FirstOrDefault();
        if (commander is null || Basic([commander], march: light) is not { } pair) return false;
        return RouteFrom(source, pair.Land, pair.Naval, new(MilitaryOrderKind.AttackSettlement, null, target.Id), Policies(), waypoint: waypoint)
            is { HostileBuilding: false, Obstacle: false } route && route.Days <= maximum;
    }

    private bool CompanionGroupAttack(SettlementState city)
    {
        if (!useApprovedCompanionRules || city.Kind != SettlementKind.City || city.OwnerId is not int defender ||
            !World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Player && c.ForceId == defender) ||
            !World.Simulation.Controls.Any(c => c.Kind == ControllerKind.Automatic && c.ForceId == Owner)) return false;
        var neighboring = Geography.Neighbors(city.Id).Where(p => p.OwnerId == defender && p.Id != p.CityId).Select(p => p.Id).ToHashSet();
        neighboring.Add(city.Id);
        return World.Units.Where(u => Departed(u) && u.OwnerId != Owner && u.OwnerId != defender &&
                u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } && neighboring.Contains(id))
            .GroupBy(u => u.EffectiveOrder!.SettlementId!.Value)
            .Any(g => g.Sum(u => (long)u.Soldiers) >= 9 * 1024);
    }

    internal static int CompanionDepartureReference(IReadOnlyList<int?> arrivals)
    {
        var timed = arrivals.OfType<int>().ToArray();
        if (arrivals.Count <= 1 || timed.Length == 0) return 0;
        int average = timed.Sum() / arrivals.Count;
        return average + timed.Sum(days => Math.Abs(days - average)) / arrivals.Count / 2;
    }

    private IReadOnlyList<PreparedDeployment> CoordinateAssault(IReadOnlyList<PreparedDeployment> plans, SettlementState target)
    {
        if (!useApprovedCompanionRules || plans.Count <= 1) return plans;
        var arrivals = plans.Select(plan => plan.Command is { Policies.AttackApproachingEnemies: false } command
            ? RouteFrom(Places.Single(s => s.Id == command.SettlementId), command.FormationId, command.NavalFormationId,
                command.Order, command.Policies, command.Soldiers, command.Waypoint)?.Days : null).ToArray();
        int reference = CompanionDepartureReference(arrivals);
        var batch = Queries.PrepareDeployments(context);
        var coordinated = new List<PreparedDeployment>(plans.Count);
        for (int i = 0; i < plans.Count; i++)
        {
            var command = plans[i].Command;
            if (arrivals[i] is int arrival)
                command = command with { DepartureDelayDays = Math.Clamp(reference - arrival, 0,
                    World.Simulation.Controls.Any(c => c.ForceId == Owner && c.Kind == ControllerKind.Automatic) ? 15 : 9) };
            if (ScreenAssaultRoute(batch, command, Places.Single(s => s.Id == command.SettlementId), target, avoidFire: true,
                    advanceThroughVacantOutposts: true) is not { } screened || screened.Waypoint != command.Waypoint ||
                batch.TryPrepare(screened, out var prepared) != CommandRejection.None) return plans;
            coordinated.Add(prepared!);
        }
        return coordinated;
    }

    private bool NearCompanionCity(SettlementState place) =>
        rules.TryPlace(place, out var origin) && Geography.Neighbors(place.Id).Any(p => p.Id == p.CityId &&
            World.Settlements.FirstOrDefault(s => s.Id == p.Id && !s.IsDestroyed && !s.IsDormant) is { } city &&
            rules.TryPlace(city, out var destination) && MapCoordinates.Distance(origin.Position, destination.Position) <= 80);
    private long CompanionCounterattackReserve(SettlementState source)
    {
        var attackers = Pressure(source.Id).Where(u => Opponent(u.OwnerId) && PressureDays(u, source.Id) is <= 20).ToArray();
        long losses = 0;
        int days = (int)(World.Clock.Advance().DayNumber - World.Clock.DayNumber);
        var area = rules.Place(source);
        if (area.Combat is null) return Math.Clamp(3000 + 5000L * attackers.Length, 6000, 30000);
        foreach (var unit in attackers)
        {
            int contact = (int)Math.Max(0, PressureDays(unit, source.Id) ?? days);
            if (unit.Condition is UnitCondition.Confused or UnitCondition.Disguised)
                contact += unit.ConditionDaysRemaining * (unit.Condition == UnitCondition.Disguised ? 2 : 1);
            int fightingDays = Math.Max(0, days - contact);
            if (fightingDays == 0 || rules.CombatFormation(unit) is not { } profile) continue;
            int attack = Math.Max(0, profile.AgainstGarrison - area.Combat.Defense);
            long normal = (long)unit.Soldiers * attack * fightingDays / 900;
            long tactics = EquippedFieldTactics(unit).Where(t => t.Effect is TacticEffect.Martial or TacticEffect.Confusion)
                .Sum(t => (long)t.Power * fightingDays);
            losses += normal + Math.Min(8000, tactics);
        }
        return Math.Clamp(3000 + losses, 6000, 30000);
    }

    private static int CounterattackTeamCount(long available, int officers)
    {
        if (available < 12000 || officers < 2) return 1;
        if (available < 16000) return 2;
        for (int size = 8000; size <= 20000; size += 2000)
            if (available / size <= officers) return Math.Max(1, (int)(available / size));
        return officers;
    }

}
