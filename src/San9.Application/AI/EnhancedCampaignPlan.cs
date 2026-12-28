using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

// Rebuild forecasts from the current map. Only the short-lived objective survives a turn.
internal sealed record EnhancedCampaignPlan(int? TargetId, int? RallyId, long RallyGoal,
    IReadOnlyDictionary<int, long> Reserves, IReadOnlySet<int> Waiting)
{
    internal bool CanConcentrate { get; private init; }
    internal IReadOnlySet<int> ReliefBases { get; init; } = new HashSet<int>();
    private IReadOnlyDictionary<int, long>? AssaultReserves { get; init; }
    internal long Reserve(int place) => Reserves.GetValueOrDefault(place);
    private IReadOnlyDictionary<(int Home, int City), long>? FlankGuards { get; init; }
    internal long AttackReserveFor(int place, int target) => target == TargetId && AssaultReserves is not null
        ? AssaultReserves.GetValueOrDefault(place, Reserve(place))
        : FlankGuards?.GetValueOrDefault((place, target), Reserve(place)) ?? Reserve(place);
    // Occupation of an empty site needs no siege budget. A defended fort
    // keeps firing as long as its garrison and walls hold.
    internal static long FortResistance(SettlementState target) =>
        target.Kind != SettlementKind.City && target.Soldiers > 0 ? 5L * target.Durability : 0L;

    internal bool ShouldWait(int target) => Waiting.Contains(target);

    internal OriginalAiState Remember(OriginalAiState state, WorldSnapshot world, int corpsId)
    {
        var memory = state.Enhanced ?? EnhancedAiMemory.Empty;
        var live = world.Corps.Select(c => c.Id).ToHashSet();
        var records = memory.Corps.RemoveRange(memory.Corps.Keys.Where(id => !live.Contains(id)));
        int today = (int)Math.Min(int.MaxValue - 30L, world.Clock.DayNumber);
        var last = records.GetValueOrDefault(corpsId);
        if (TargetId is int target && world.Settlements.FirstOrDefault(s => s.Id == target &&
            !s.IsDormant && !s.IsDestroyed)?.OwnerId is int rival)
        {
            if (last?.TargetSettlementId != target || last.TargetForceId != rival || last.UntilDay <= today)
                records = records.SetItem(corpsId, new(target, rival, today, today + 30, OriginalAiMode.TargetSettlement));
        }
        else records = records.Remove(corpsId);
        return state with { Enhanced = memory with { Corps = records, UpdatedDay = today } };
    }

    internal static EnhancedCampaignPlan Build(WorldSnapshot world, CorpsState corps, OriginalAiGeography geography,
        MilitaryRulebook? military, EnhancedAiCorpsMemory? previous, MilitaryCityNetwork network,
        CompanionSettings? companion = null)
    {
        int owner = corps.OwnerId;
        var places = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && s.Facility?.BuilderUnitId is null)
            .OrderBy(s => s.Id).ToArray();
        var homes = places.Where(s => s.OwnerId == owner && s.CanHostPersons && s.Durability > 0 &&
            (s.CorpsId == corps.Id || s.CorpsId is null && corps.IsRoot)).ToArray();
        var city = geography.Places.ToDictionary(p => p.Id, p => p.CityId);
        int City(SettlementState s) => city.GetValueOrDefault(s.Id, s.Id);
        bool Near(SettlementState a, SettlementState b) => City(a) == City(b) || network.AreNeighbors(City(a), City(b));
        long Distance(SettlementState a, SettlementState b) =>
            military is not null && military.TryPlace(a, out var start) && military.TryPlace(b, out var end)
                ? MapCoordinates.Distance(start.Position, end.Position) / MapCoordinates.UnitsPerCell
                : City(a) == City(b) ? 10 : Near(a, b) ? 40 : 80;
        var rivals = world.Forces.Where(f => OriginalAiStrategy.IsOpponent(world, owner, f.Id, companion)).Select(f => f.Id).ToHashSet();
        int playerWeight = companion?.ComputerFrontierFocusPlayer == true ? 150 : 100;
        long Weight(long amount, int? forceId) => forceId is int id && OriginalAiStrategy.IsPlayerForce(world, id)
            ? amount * playerWeight / 100 : amount;
        var hostile = places.Where(p => p.OwnerId is int id && rivals.Contains(id)).ToArray();
        var travelling = world.Simulation.Tasks.Where(t => t.Journey is not null && t.ForceId == owner)
            .Select(t => t.OfficerId).ToHashSet();
        var stationed = world.Officers.Where(o => o.IsServing && !o.IsDormant && o.UnitId is null &&
            o.SettlementId.HasValue && o.OwnerId.HasValue && !travelling.Contains(o.Id)).ToLookup(o => (o.OwnerId, o.SettlementId!.Value));
        IEnumerable<OfficerState> Staff(SettlementState s) => stationed[(s.OwnerId, s.Id)];
        long Mobile(SettlementState s) => Math.Min(s.Soldiers, Math.Max(0, Staff(s).Count() - 1) * 15000L);
        var field = world.Units.Where(u => !u.IsEmbedded && !u.IsPersonnel && u.FormationId.HasValue && u.Soldiers > 0).ToArray();
        var attacks = field.Where(u => u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
            .ToLookup(u => u.EffectiveOrder!.SettlementId!.Value);
        var strength = places.Where(p => p.OwnerId.HasValue).GroupBy(s => s.OwnerId!.Value).ToDictionary(g => g.Key,
            g => g.Sum(s => (long)s.Soldiers) + field.Where(u => u.OwnerId == g.Key).Sum(u => (long)u.Soldiers));
        int? leader = rivals.Where(id => strength.GetValueOrDefault(id) > 2L * strength.GetValueOrDefault(owner))
            .OrderByDescending(id => strength[id]).ThenBy(id => id).Cast<int?>().FirstOrDefault();
        var cities = places.Where(s => s.Kind == SettlementKind.City).ToArray();
        var threats = homes.ToDictionary(h => h.Id, h => hostile.Where(s => Near(s, h) && Mobile(s) > 0).ToArray());
        var incoming = homes.ToDictionary(h => h.Id, h => attacks[h.Id].Where(u => u.OwnerId != owner).Sum(u => Weight(u.Soldiers, u.OwnerId)));

        // A relief base cannot also draw down to zero. Reserve a real garrison there
        // before permitting another city to donate its last troops.
        var covering = new HashSet<int>();
        var covered = new HashSet<int>();
        foreach (var rear in homes.Where(h => h.Kind == SettlementKind.City && incoming[h.Id] == 0 &&
            !hostile.Any(s => Near(s, h))).OrderBy(h => Mobile(h)).ThenBy(h => h.Id))
        {
            if (covering.Contains(rear.Id)) continue;
            long enemy = hostile.Where(s => Mobile(s) > 0).Select(s => Distance(s, rear)).DefaultIfEmpty(long.MaxValue).Min();
            var help = homes.Where(h => h.Id != rear.Id && !covered.Contains(h.Id) && Near(h, rear) &&
                    Mobile(h) >= 10000 && incoming[h.Id] == 0 && Distance(h, rear) < enemy)
                .OrderByDescending(h => covering.Contains(h.Id)).ThenBy(h => Distance(h, rear))
                .ThenByDescending(Mobile).ThenBy(h => h.Id).FirstOrDefault();
            if (help is null) continue;
            covering.Add(help.Id);
            covered.Add(rear.Id);
        }

        long Guard(SettlementState home, SettlementState? contested)
        {
            long immediate = incoming[home.Id];
            if (covered.Contains(home.Id) && contested is null) return 0;
            long floor = covering.Contains(home.Id) ? 10000 : 5000;
            long Threat(SettlementState rival)
            {
                long mobile = Weight(Mobile(rival), rival.OwnerId);
                if (contested is null) return mobile;
                // Uncommitted garrisons need time to sortie. A close staffed gate can
                // punish a raid immediately, a distant army cannot all arrive at once.
                if (Distance(rival, home) * 10 > Distance(home, contested) * 11)
                    return Math.Min(15000, mobile / 4);
                if (rival.Kind != SettlementKind.City || mobile >= 2L * Math.Max(contested.Soldiers, 10000))
                    return mobile + Math.Min(5000, mobile / 4);
                return Math.Min(15000, mobile / 3);
            }
            long counter = threats[home.Id].Where(s => s.Id != contested?.Id).Select(Threat).DefaultIfEmpty().Max();
            return Math.Max(floor, Math.Max(immediate, counter) + Math.Min(immediate, counter) / 2);
        }

        var reserve = homes.ToDictionary(h => h.Id, h => Guard(h, null));
        var waiting = new HashSet<int>();
        var candidates = places.Where(s => (s.OwnerId is null && s.Kind == SettlementKind.City ||
            s.OwnerId is int id && rivals.Contains(id)) && homes.Any(h => Near(h, s))).ToArray();
        bool alreadyExposed = leader.HasValue && homes.Any(h => hostile.Any(s => s.OwnerId == leader && Near(s, h)));
        double best = double.NegativeInfinity;
        SettlementState? choice = null, rally = null;
        long goal = 0;
        foreach (var target in candidates)
        {
            var origins = homes.Where(h => Near(h, target)).ToArray();
            var origin = origins.OrderByDescending(h => (h.Soldiers + 10000.0) / (30 + Distance(h, target)))
                .ThenByDescending(h => Staff(h).Any()).ThenBy(h => h.Id).First();
            long Available(SettlementState h) => Math.Min(Mobile(h), Math.Max(0L, (long)h.Soldiers - Guard(h, target)));
            long committed = attacks[target.Id].Where(u => u.OwnerId == owner).Sum(u => (long)u.Soldiers);
            long own = origins.Sum(Available) + committed;
            long others = attacks[target.Id].Where(u => u.OwnerId != owner && u.OwnerId != target.OwnerId)
                .Sum(u => (long)u.Soldiers);
            var away = field.Where(u => u.OwnerId == target.OwnerId && u.ServicePlaceId == target.Id).ToArray();
            long diverted = away.Where(u => u.HasEnteredDailyCycle && u.EffectiveOrder is
                { Kind: MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement } &&
                !homes.Any(h => h.Id == u.EffectiveOrder.SettlementId)).Sum(u => (long)u.Soldiers);
            long returns = away.Where(u => !u.HasEnteredDailyCycle || u.EffectiveOrder?.Kind == MilitaryOrderKind.Return)
                .Sum(u => (long)u.Soldiers);
            long defenders = target.Soldiers + returns;
            // Rivals may turn back. Never subtract their projected damage from the force required to win.
            long sufficient = defenders * 105 / 100;
            bool contested = others > 0 && diverted == 0 && committed == 0;
            bool overextended = own < sufficient && (returns > 0 || origins.Sum(h => (long)h.Soldiers) >= sufficient);
            bool wait = overextended || contested && own < defenders * 2 && others >= defenders / 3;
            if (wait) waiting.Add(target.Id);

            bool isCity = target.Kind == SettlementKind.City;
            bool lastCity = isCity && target.OwnerId.HasValue && cities.Count(s => s.OwnerId == target.OwnerId) == 1;
            var roster = Staff(target).ToArray();
            int talent = roster.Count(o => Math.Max(o.BaseAbilities.Intelligence,
                Math.Max(o.BaseAbilities.War, o.BaseAbilities.Leadership)) >= 80);
            int command = roster.Select(o => o.BaseAbilities.Leadership).DefaultIfEmpty().Max();
            long relief = hostile.Where(s => s.Id != target.Id && s.OwnerId == target.OwnerId && Near(s, target))
                .Sum(s => Mobile(s) / 3);
            var beyond = cities.Where(c => c.Id != target.Id && c.OwnerId != owner && Near(target, c) &&
                (c.OwnerId is null || rivals.Contains(c.OwnerId.Value)) && !homes.Any(h => Near(h, c))).ToArray();
            int followUps = beyond.Count(c => c.Soldiers <= Math.Max(15000, own / 2));
            bool buffer = leader.HasValue && !alreadyExposed && target.OwnerId != leader &&
                beyond.Any(c => c.OwnerId == leader && Mobile(c) > 0);
            double prize = isCity ? 1.0 + Math.Min(0.35, target.DraftPopulation / 80000.0) : 0.36;
            if (lastCity) prize += 0.20 + 0.05 * Math.Min(10, talent) + 0.01 * Math.Min(30, roster.Length);
            prize += Math.Min(3, followUps) * 0.18;
            if (buffer) prize *= 0.45;
            if (leader.HasValue && target.OwnerId == leader && own >= sufficient) prize *= 1.25;
            if (diverted >= 10000 && own >= sufficient) prize *= 1.35;
            if (committed > 0 && committed < defenders * 3 / 2) prize *= 1.5;
            if (previous?.TargetSettlementId == target.Id && previous.TargetForceId == target.OwnerId &&
                previous.UntilDay > world.Clock.DayNumber) prize *= 1.15;
            // An unmanned outpost is useful when it opens a route, not merely because it is cheap.
            if (!isCity && !roster.Any() && followUps == 0 && target.Soldiers > 0) prize *= 0.4;
            double resistance = defenders * (0.85 + Math.Clamp(command, 0, 100) / 300.0) + relief +
                FortResistance(target);
            double score = prize * (own + 10000.0) / (own + resistance + 15000.0) /
                (1 + Distance(origin, target) / 100.0);
            if (wait) score *= 0.5;
            if (score <= best) continue;
            best = score;
            choice = target;
            rally = origin;
            long demand = Math.Max(20000L, defenders * 130 / 100 + relief - committed);
            goal = Math.Min(origin.SoldierCapacity, Guard(origin, target) + demand);
        }
        var assault = homes.ToDictionary(h => h.Id, h => choice is not null && Near(h, choice)
            ? Guard(h, choice) : reserve[h.Id]);
        // A second city may be threatened from a different base. Keep the guard
        // against all other neighbours and incoming units; don't count the target twice.
        var flanks = new Dictionary<(int, int), long>();
        if (homes.Count(h => h.Kind == SettlementKind.City) > 1 && choice is not null && rally is not null)
        {
            foreach (var cityTarget in candidates.Where(c => c.Kind == SettlementKind.City && c.Id != choice.Id &&
                !waiting.Contains(c.Id)))
            {
                foreach (var h in homes.Where(h => h.Id != rally.Id && incoming[h.Id] == 0 && Near(h, cityTarget)))
                {
                    long guard = Guard(h, cityTarget);
                    if (Mobile(h) - guard >= Math.Max(20000L, cityTarget.Soldiers * 2L))
                        flanks[(h.Id, cityTarget.Id)] = guard;
                }
            }
        }
        return new(choice?.Id, rally?.Id, goal, reserve, waiting)
        {
            FlankGuards = flanks,
            AssaultReserves = assault, ReliefBases = covering,
            CanConcentrate = homes.Count(h => h.Kind == SettlementKind.City) > 1
        };
    }
}

internal sealed partial class OriginalAiMilitary
{
    private EnhancedCampaignPlan? CampaignPlan { get; set; }

    internal OriginalAiMilitary WithCampaignPlan(EnhancedCampaignPlan? plan)
    {
        CampaignPlan = plan;
        return this;
    }
}
