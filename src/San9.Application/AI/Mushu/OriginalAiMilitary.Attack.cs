using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    private long Defense(SettlementState target) => target.Soldiers + World.Units.Where(u => FieldUnit(u) &&
        !u.HasEnteredDailyCycle && u.ServicePlaceId == target.Id).Sum(u => (long)u.Soldiers);

    internal long AttackDefense(SettlementState target)
    {
        long defense = Defense(target);
        if (target.OwnerId is not int defender || !rules.TryPlace(target, out var destination)) return defense;

        const int defenseWindow = 20;
        var adjacent = Geography.Neighbors(target.Id).Select(p => p.Id).ToHashSet();
        foreach (var support in NearbyDefendingGarrisons(target).Where(s => s.Soldiers > 5000))
        {
            long distance = MapCoordinates.Distance(rules.Place(support).Position, destination.Position);
            if (useApprovedCompanionRules)
            {
                if (!adjacent.Contains(support.Id) || distance > 75) continue;
                long covered = GarrisonPressure(support, defenseWindow - 1, strongestOnly: true);
                // R1.55：按可动率折算援军。港/关驻军若凑不出 2 名可编队武将，这些兵根本出不来，不能按满额算守军。
                long weight = Math.Max(0, (long)support.Soldiers - covered) * (80 - distance) / 60 *
                    MobilityPercent(support) / 100;
                attackForecasts.Add(new(Owner, target.Id, support.Id, "reinforcement", support.Soldiers, covered, weight, null, false));
                defense += weight;
                continue;
            }
            var relief = ForecastGarrisonDeparture(support);
            var approach = relief is { } ready
                ? RouteTo(ready.Unit, new(MilitaryOrderKind.Return, null, target.Id))
                : null;
            long pinned = GarrisonPressure(support, defenseWindow - 1);
            var arrival = approach is { HostileBuilding: false }
                ? relief!.Value.Arrival(approach.Days, defenseWindow - 1) : ((long Capacity, int Days)?)null;
            long counted = arrival is { } timely
                ? UnpinnedGarrison(support, timely.Capacity, pinned)
                : 0;
            attackForecasts.Add(new(Owner, target.Id, support.Id, "reinforcement",
                support.Soldiers, pinned, counted, arrival?.Days, false));
            defense += counted;
        }

        var available = World.Units.Where(u => u.OwnerId == defender && Active(u) && u.Soldiers > 0 &&
            !u.ActiveEngagement && !u.PassiveEngagement && u.ContactTarget is null && u.EngagementTargetId is null &&
            (u.HasEnteredDailyCycle || u.ServicePlaceId != target.Id)).ToArray();
        var orderedRelief = useApprovedCompanionRules ? available.Where(u => u.HasEnteredDailyCycle &&
            u.Condition is not (UnitCondition.Confused or UnitCondition.Disguised) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport or MilitaryOrderKind.Move, SettlementId: int id } order &&
            id == target.Id && IsTimelyAssaultRelief(u, order, destination.Position)).ToDictionary(u => u.Id) : [];
        if (useApprovedCompanionRules)
            defense = defense - target.Soldiers + CompanionDefendedStrength(target,
                target.Soldiers + orderedRelief.Values.Sum(u => (long)u.Soldiers), defender);
        defense += available
            .Where(u => !orderedRelief.ContainsKey(u.Id))
            .Where(u =>
            {
                var order = u.EffectiveOrder;
                if (!useApprovedCompanionRules && order is { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: var id } &&
                    id == target.Id)
                    return RouteTo(u, order, u.Id) is { HostileBuilding: false } route &&
                        (long)route.Days + u.DepartureDaysRemaining < defenseWindow;
                return order?.Kind is not (MilitaryOrderKind.Transport or MilitaryOrderKind.Construct) &&
                    (rules.Map.IsWater(u.Position) || IsAmbushFormation(u.FormationId!.Value)) &&
                    MapCoordinates.Distance(u.Position, destination.Position) < 100 &&
                    (order?.UnitId is not int opponent || !World.Units.Any(other =>
                        other.Id == opponent && MapCoordinates.Distance(u.Position, other.Position) < 50)) &&
                    RouteTo(u, new(MilitaryOrderKind.Return, null, target.Id), u.Id) is { Days: < defenseWindow };
            })
            .Sum(u => (long)u.Soldiers);
        return defense;
    }

    private bool IsTimelyAssaultRelief(UnitState unit, MilitaryOrder order, WorldPosition destination) =>
        MapCoordinates.Distance(unit.Position, destination) <= 30 ||
        RouteTo(unit, order, unit.Id) is { } route && (long)route.Days + unit.DepartureDaysRemaining <= 9;

    /// <summary>
    /// R1.55：援军可动率。城池按 100%；港/关等设施只有在至少 2 名可编队武将时才真正出得了兵
    /// （出击编队要求同据点≥2 将），1 将折半，0 将不计。
    /// </summary>
    private int MobilityPercent(SettlementState place)
    {
        if (place.Kind == SettlementKind.City) return 100;
        int people = People(place.Id).Length;
        return people >= 2 ? 100 : people == 1 ? 50 : 0;
    }

    /// <summary>
    /// R1.55：桥头堡目标口径。军事邻城表只收陆上通道，隔水的白马—官渡永远不在里面；
    /// 这里补一条窄口子：己方前沿港/关与敌方港/关地域直接接壤（城市连接表）、且相距 ≤20 细坐标，
    /// 该敌港/关也算本城的合法目标。城—城与远程设施一律不放开。
    /// </summary>
    private bool BridgeheadFacility(int city, SettlementState target)
    {
        if (target.Kind != SettlementKind.Facility) return false;
        int shore = City(target.Id);
        if (shore == city || !content.CityConnections.Any(c => c.FromCityId == city && c.ToCityId == shore)) return false;
        foreach (var own in WorkSources)
            if (own.Kind == SettlementKind.Facility && City(own.Id) == city &&
                MapCoordinates.Distance(rules.Place(own).Position, rules.Place(target).Position) <= 20)
                return true;
        return false;
    }

    private IEnumerable<SettlementState> NearbyDefendingGarrisons(SettlementState target)
    {
        if (target.OwnerId is not int defender || !rules.TryPlace(target, out var destination)) yield break;
        var neighbors = Geography.Neighbors(target.Id).Select(n => n.Id).ToHashSet();
        foreach (var support in World.Settlements.Where(s => s.Id != target.Id && s.OwnerId == defender &&
                     !s.IsDormant && !s.IsDestroyed && s.CanHostPersons))
        {
            if (!rules.TryPlace(support, out var place)) continue;
            long distance = MapCoordinates.Distance(place.Position, destination.Position);
            if (distance <= 150 && (support.Kind == SettlementKind.City || distance <= 75 && neighbors.Contains(support.Id)))
                yield return support;
        }
    }

    private bool IsAmbushFormation(int formation) => Policy.Formations.Any(pair => pair.Value == formation &&
        pair.Key is OriginalAiFormationRole.Infantry or OriginalAiFormationRole.Envelopment or OriginalAiFormationRole.Mobile or
            OriginalAiFormationRole.Cavalry or OriginalAiFormationRole.MixedRanged or OriginalAiFormationRole.Elephant);
    private long Demand(SettlementState target) => target.OwnerId is not null
        ? (long)target.Soldiers * (1000 - Math.Max(0, 200 - target.Durability)) / 1000
        : Related(target.Id).Where(s => s.OwnerId != Owner).Select(s => (long)s.Soldiers).DefaultIfEmpty(0).Sum() /
            Math.Max(1, Related(target.Id).Count(s => s.OwnerId != Owner)) * 40 / 100;
    private IEnumerable<SettlementState> Related(int place) => World.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && Near(place, s.Id));

    private SettlementState[] AttackSources(SettlementState target)
    {
        var places = WorkSources.ToDictionary(s => s.Id);
        int city = City(target.Id);
        var neighbors = CityNeighbors.Neighbors(city);
        var candidates = WorkSources.Where(s => City(s.Id) == city)
            .Concat(neighbors.Select(id => places.GetValueOrDefault(id)).OfType<SettlementState>())
            .Concat(Geography.Neighbors(target.Id).Where(p => neighbors.Contains(p.CityId))
                .Select(p => places.GetValueOrDefault(p.Id)).OfType<SettlementState>());
        if (UnlimitedSortie || AggressiveAttacks)
            candidates = candidates.Concat(neighbors.SelectMany(id => CityNeighbors.Neighbors(id)).Distinct()
                .Select(id => places.GetValueOrDefault(id)).OfType<SettlementState>());
        return candidates.DistinctBy(s => s.Id).Where(s => s.Soldiers > 0 && s.Morale >= AttackMoraleFloor && !HasNearbyDefenseCommitment(s) && WithinCompanionAttackRange(s, target) &&
            HasClearAttackRoute(s, target, advanceThroughVacantOutposts: !Force.IsBarbarian)).ToArray();
    }

    private bool HasClearAttackRoute(SettlementState source, SettlementState target, bool advanceThroughVacantOutposts = false) =>
        Commanders(People(source.Id)).FirstOrDefault() is { } commander && Basic([commander]) is { } pair &&
        RouteFrom(source, pair.Land, pair.Naval, new(MilitaryOrderKind.AttackSettlement, null, target.Id), Policies()) is
            { HostileBuilding: false } route &&
        (!advanceThroughVacantOutposts || FirstVacantOutpost(route, target.Id) is null);

    private long AttackUsableStrength(SettlementState[] sources, SettlementState target, MushuAiGroup group)
    {
        Dictionary<int, long>? enemyReserves = null;
        if (group == MushuAiGroup.Favored && sources.Any(Fortified) && !Frenzy)
        {
            var opponents = World.Forces.Where(f => OriginalAiStrategy.IsOpponent(World, Owner, f.Id))
                .Select(f => f.Id).ToHashSet();
            // Share one scan across sources, but rebuild for each plan's current world and excluded target.
            enemyReserves = World.Settlements.Where(s => s.Id != target.Id &&
                !s.IsDormant && !s.IsDestroyed && s.Durability > 0 && s.Facility?.BuilderUnitId is null &&
                s.OwnerId is int owner && opponents.Contains(owner) &&
                (!rules.TryPlace(s, out var place) || place.FacilityTypeId is not int type || !Policy.RouteObstacleFacilityIds.Contains(type)))
                .GroupBy(s => City(s.Id)).ToDictionary(g => g.Key, g => g.Max(s => (long)s.Soldiers) / 2);
        }
        return sources.Sum(source =>
        {
            // Estimate against the same garrison and pressure reserve as allocation.
            // A weak source may still contribute its defensive shortfall.
            long reserve = OffensiveReserve(source, target);
            if (enemyReserves is not null && Fortified(source))
                reserve = Math.Max(reserve, CityNeighbors.NearbyCities(City(source.Id))
                    .Max(city => enemyReserves.GetValueOrDefault(city)));
            long available = source.Soldiers - reserve;
            return useApprovedCompanionRules && !Force.IsBarbarian
                ? CompanionPersonnelStrength(available, People(source.Id).Length - (Fortified(source) ? 1 : 0))
                : available;
        });
    }

    private bool Strength(SettlementState target, SettlementState[] sources, MushuAiGroup group, long defense)
    {
        if (!sources.Any(s => World.Units.Any(u => Departed(u) && ProjectedOrder(u)?.Kind == MilitaryOrderKind.AttackSettlement && ProjectedOrder(u)?.SettlementId == s.Id)) &&
            World.Units.Any(u => Departed(u) && u.Soldiers >= 10000 && ProjectedOrder(u)?.Kind == MilitaryOrderKind.AttackSettlement &&
                ProjectedOrder(u)?.SettlementId == target.Id && (u.OwnerId == Owner || World.Simulation.Alliance is { } common &&
                    common.MemberForceIds.Contains(Owner) && common.MemberForceIds.Contains(u.OwnerId) ||
                    World.Simulation.AttackRequests.Any(r => r.RequestedForceId == u.OwnerId && r.TargetSettlementId == target.Id && r.RequesterForceId == Owner))))
            return true;
        long soldiers = sources.Sum(s => (long)s.Soldiers), usable = AttackUsableStrength(sources, target, group);
        if (World.Simulation.Alliance is { } alliance && alliance.MemberForceIds.Contains(Owner) && alliance.TargetForceId == target.OwnerId)
            return usable > defense * 75 / 100;
        if (useApprovedCompanionRules && !Force.IsBarbarian)
        {
            long threshold = defense * CompanionAttackRatio(group) / 100;
            // R1.50：决战门槛。混战 II / III 档不再用 0.66 : 1 的“够胆就打”，
            // 而是先攒到能一口吃下的优势（III 1.0 : 1，II 1.15 : 1）再动手；
            // 被打残的软目标不受此限，避免为了等比例错过补刀窗口。
            if (FrenzyLevel >= 2 && !CampaignSoftTarget(target, defense))
                threshold = Math.Max(threshold, defense * CampaignOpeningRatio / 100);
            return usable > threshold;
        }
        if (Force.LeaderId is int ruler && Policy.AggressiveRulerIds.Contains(ruler)) return usable > defense;
        if (group == MushuAiGroup.Favored) return usable > defense * 150 / 100;
        return usable > defense * 125 / 100 || group == MushuAiGroup.ReducedActivity && soldiers >= 70000 &&
            random.Percent((World.Officers.FirstOrDefault(p => p.Id == Force.LeaderId)?.Ambition ?? 0) + 5);
    }

    // Allocation is simulated before member selection. Ordinary attack intentionally retains duplicate source entries.
    private sealed record Allocation(int SourceId, uint Soldiers);
    // R1.5：本波攻击统一使用的每队武将数（攻城 3 人优先，资源不足时 2 人）。
    private int currentRosterSize = 2;
    private Allocation[] Allocate(SettlementState target, SettlementState[] candidates, bool request, long defense)
    {
        var remaining = candidates.ToDictionary(s => s.Id, s => (long)s.Soldiers);
        var counts = candidates.ToDictionary(s => s.Id, _ => 0);
        var reservesBySource = candidates.ToDictionary(s => s.Id, s =>
        {
            long reserve = OffensiveReserve(s, target);
            if (!useApprovedCompanionRules || request || Force.IsBarbarian) return reserve;
            return Math.Max(reserve, s.Soldiers - CompanionPersonnelStrength(s.Soldiers - reserve,
                People(s.Id).Length - (Fortified(s) ? 1 : 0)));
        });
        var output = new List<Allocation>();
        var teamCounts = new Dictionary<int, int>();
        long need = !useRemakeOccupation && !request && VacantObjective(target)
            ? defense : Math.Max(defense, 2 * Demand(target));
        // R1.5：队数先看“目标需要多少”，再看“资源能出多少”。有将、有兵不再自动全出，
        // 避免 12,600 守军被 100,000 兵、10 队围攻。建筑目标仍先给强制破墙位留 1 队编制。
        int breakerReserve = BreakerReserve(target);
        int desiredTeams = request ? 2 : DemandCombatTeams(defense);
        // R1.8：父子/近亲且相性接近的武将优先同队。这里只给“关系队”多留一个编制，
        // 实际仍由 AssaultRoster 决定是否把这对人编成 2 人队。
        int bondReserve = !request && target.Kind is SettlementKind.City or SettlementKind.Facility &&
            HasBondPair(candidates, target) ? 1 : 0;
        int threePersonTeams = Math.Max(0, OfficerTeamLimit(candidates, target, 3) - breakerReserve + bondReserve);
        int twoPersonTeams = Math.Max(0, OfficerTeamLimit(candidates, target, 2) - breakerReserve + bondReserve);
        int fourPersonTeams = FrenzyLevel >= 2 ? Math.Max(0, OfficerTeamLimit(candidates, target, 4) - breakerReserve + bondReserve) : 0;
        // 攻城优先 3 人同系队；3 人队数量不足时，不为了凑目标队数退回全 2 人队，
        // 而是接受更少的队、保住单队质量（用户 R1.6 口径：不要硬铺 2 人队）。
        bool building = target.Kind is SettlementKind.City or SettlementKind.Facility;
        int rosterSize = building
            ? (fourPersonTeams > 0 ? 4 : threePersonTeams > 0 ? 3 : 2)
            : (threePersonTeams >= desiredTeams ? 3 : 2);
        int availableTeams = rosterSize == 4 ? fourPersonTeams : rosterSize == 3 ? threePersonTeams : twoPersonTeams;
        currentRosterSize = request ? 2 : rosterSize;
        int maximumTeams = request
            ? Math.Min(limit - attempts, 2)
            : UnlimitedSortie
                ? Math.Max(1, Math.Min(limit - attempts, availableTeams))
                : Math.Max(1, Math.Min(limit - attempts, Math.Min(desiredTeams, availableTeams)));
        while (remaining.Count > 0 && output.Count < maximumTeams)
        {
            // 先让还没出队的来源各出一队，再回头加编；避免把一支 2 万人的城
            // 连出两队、旁边 1.2 万人的邻城一兵不动。
            int id = remaining.OrderBy(p => counts[p.Key]).ThenByDescending(p => p.Value).First().Key;
            var source = candidates.Single(s => s.Id == id);
            var people = CommandersAt(id);
            int index = counts[id];
            if (index >= people.Length - 1) { remaining.Remove(id); continue; }
            long available = remaining[id] - reservesBySource[id];
            if (!teamCounts.TryGetValue(id, out int teams))
            {
                teams = Math.Max(1, Math.Min(Math.Min(people.Length / 2, maximumTeams - output.Count),
                    (int)(available / 8000)));
                teamCounts.Add(id, teams);
            }
            long amount = Math.Min(available / Math.Max(1, teams - index), Math.Min(FrenzyLevel >= 3 ? 24_000L : FrenzyLevel >= 2 ? 20_000L : 10_000L, Capacity(people[index])));
            if (amount < MinimumAttack(source)) { remaining.Remove(id); continue; }
            output.Add(new(id, (uint)amount)); need -= amount; remaining[id] -= amount; counts[id]++;
            if (request) remaining.Remove(id);
            // R1.4：普通攻击不再“凑够 defense 就停”。队数由武将/兵力决定，
            // 否则 20 将、26 万兵也会被一个较小的目标需求卡回 5 队。
        }
        return output.ToArray();
    }

    /// <summary>
    /// R1.5：按目标守军估算需要的战斗队数。每队按约 6,000 有效攻城战力估算，
    /// 再留 1 队轮换/替补；不是固定 5、8、10 队，守军越大需求队数才越高。
    /// 破墙队单独占 1 队，不在这里计算。
    /// </summary>
    private static int DemandCombatTeams(long defense)
    {
        long teams = Math.Max(0, defense + 5999) / 6000 + 1;
        return (int)Math.Min(int.MaxValue, Math.Max(2, teams));
    }

    /// <summary>
    /// R1.5：按“每队 3 人 / 2 人”分别计算资源允许的队数。
    /// 只统计至少能凑满一队的来源，不设固定上限。
    /// </summary>
    private int OfficerTeamLimit(SettlementState[] candidates, SettlementState target, int officersPerTeam)
    {
        int total = 0;
        foreach (var source in candidates)
        {
            int people = CommandersAt(source.Id).Length;
            if (people < officersPerTeam) continue;
            long available = source.Soldiers - OffensiveReserve(source, target);
            if (available < 8000) continue;
            total += Math.Min(people / officersPerTeam, (int)(available / 8000));
        }
        return total;
    }

    private const int OccupationMorale = 70;
    private const int LightOccupation = 5000;
    private const int ContestedOccupation = 10000;

    private static bool Unoccupied(SettlementState s) => s is
        { OwnerId: null, Soldiers: 0, IsDormant: false, IsDestroyed: false, Durability: > 0 };

    private bool VacantObjective(SettlementState s) => Unoccupied(s) && s.CanHostPersons &&
        s.Facility?.BuilderUnitId is null && rules.TryPlace(s, out var place) && place.Combat is not null &&
        (place.FacilityTypeId is not int type || !rules.Facilities[type].IsWork);

    private SettlementState? FirstVacantOutpost(Route route, int destination)
    {
        var outposts = World.Settlements.Where(s => s.Id != destination && s.Kind == SettlementKind.Facility &&
            VacantObjective(s) && (Fortified(s) || IsHarbor(s))).ToDictionary(s => s.Id);
        foreach (var cell in route.Cells)
        {
            if (rules.RegionAt(MapCoordinates.Center(cell)) is int region && outposts.TryGetValue(region, out var outpost))
                return outpost;
        }
        return null;
    }

    private HashSet<int> AssignedSieges() => World.Units.Where(u => u.OwnerId == Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
        .Select(u => u.EffectiveOrder!.SettlementId!.Value).ToHashSet();

    private (int Source, SettlementState Target, int Days, bool DefensivePass)[] VacantPlans(
        int march, UnitPolicies policies, IEnumerable<SettlementState> sources, SettlementState[] candidates)
    {
        var plans = new List<(int Source, SettlementState Target, int Days, bool DefensivePass)>();
        foreach (var source in sources)
        foreach (var target in candidates.Where(s => Near(source.Id, s.Id)))
        {
            if (source.Soldiers <= OffensiveReserve(source, target) ||
                OccupationLeader(source.Id) is not { } leader || Basic([leader], march: true) is not { } pair || pair.Land != march) continue;
            var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
            if (RouteFrom(source, march, pair.Naval, order, policies) is
                { Obstacle: false, HostileBuilding: false, Days: <= 30 } route &&
                CanPassVacantOutposts(route, target))
            {
                bool defensivePass = target.Kind == SettlementKind.Facility && Fortified(target) &&
                    (City(target.Id) == source.Id || Geography.Neighbors(target.Id).Any(p =>
                        p.OwnerId == Owner && p.Id == p.CityId));
                plans.Add((source.Id, target, route.Days, defensivePass));
            }
        }
        return plans.ToArray();
    }

    private IEnumerable<SettlementState> VacantSources(int morale) => WorkSources.Where(s =>
        s.Soldiers > 0 && s.Morale >= morale && People(s.Id).Length >= 2 && !HasNearbyDefenseCommitment(s));

    private bool OccupyVacantObjectives()
    {
        if (Corps.Treasury.Money < 500 || !Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march)) return false;
        var assigned = AssignedSieges();
        var candidates = World.Settlements.Where(s => VacantObjective(s) && !assigned.Contains(s.Id)).ToArray();
        if (candidates.Length == 0) return false;
        var policies = Policies() with { AttackAfterAction = false };
        var plans = VacantPlans(march, policies, VacantSources(OccupationMorale), candidates);
        int before = submitted;
        var ranked = plans.OrderByDescending(p => p.Target.Kind == SettlementKind.City)
            .ThenByDescending(p => p.DefensivePass)
            .ThenByDescending(p => OccupationValue(p.Target, p.Days))
            .ThenBy(p => p.Days).ThenBy(p => p.Target.Id).ThenBy(p => p.Source).ToArray();
        foreach (var plan in ranked)
        {
            if (!More) break;
            if (assigned.Contains(plan.Target.Id) || ConstructionConflict(plan.Target.Id) ||
                WorkSources.FirstOrDefault(s => s.Id == plan.Source) is not { } source ||
                ActiveCityClaims(source.Id) >= 2)
                continue;
            var otherCities = ranked.Where(p => p.Source == plan.Source && p.Target.Kind == SettlementKind.City &&
                    p.Target.Id != plan.Target.Id && !assigned.Contains(p.Target.Id) && !ConstructionConflict(p.Target.Id))
                .Select(p => p.Target);
            var deployments = plan.Target.Kind == SettlementKind.City
                ? PrepareCityClaims(source, plan.Target, otherCities, march, policies)
                : PrepareOccupation(source, plan.Target, march, policies);
            foreach (var prepared in deployments)
            {
                long sequence = World.Simulation.NextSequence;
                if (!More || !Send(prepared.Command with { Sequence = sequence,
                    CommandId = SimulationIdentity.Command(sequence, Owner) }, prepared)) break;
                assigned.Add(prepared.Command.Order.SettlementId!.Value);
            }
        }
        return submitted > before;
    }

    private static long OccupationValue(SettlementState target, int days) =>
        (100L * target.DraftPopulation + 5L * target.Population + 100L * (target.Commerce + target.Cultivation)) / (days + 10);

    private int ActiveCityClaims(int source) => World.Units.Where(u => u.OwnerId == Owner && Active(u) &&
            u.ServicePlaceId == source && !u.Policies.AttackAfterAction &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
        .Select(u => u.EffectiveOrder!.SettlementId!.Value).Distinct()
        .Count(id => World.Settlements.Any(s => s.Id == id && s.Kind == SettlementKind.City && VacantObjective(s)));

    private PreparedDeployment[] PrepareCityClaims(SettlementState source, SettlementState first,
        IEnumerable<SettlementState> alternatives, int march, UnitPolicies policies)
    {
        var minimum = PrepareOccupation(source, first, march, policies, potentialLimit: 0);
        if (minimum.Length == 0 || !CanSupplyCityClaims(source, minimum.Select(p => p.Command))) return [];
        int active = ActiveCityClaims(source.Id);
        if (active > 0) return minimum;
        if (minimum.Length < limit - attempts)
        {
            foreach (var next in alternatives)
            {
                var joint = PrepareOccupation(source, next, march, policies, potentialLimit: 0, prior: minimum);
                if (joint.Length != 0 && CanSupplyCityClaims(source, joint.Select(p => p.Command))) return joint;
            }
        }
        var reinforced = PrepareOccupation(source, first, march, policies);
        return reinforced.Length > 0 && CanSupplyCityClaims(source, reinforced.Select(p => p.Command)) ? reinforced : minimum;
    }

    private bool CanSupplyCityClaims(SettlementState source, IEnumerable<DeployUnitCommand> commands)
    {
        long extraDaily = 0;
        int latest = 0;
        uint garrison = source.Soldiers;
        var changes = new List<FoodSupplyChange>();
        foreach (var command in commands)
        {
            if (RouteFrom(source, command.FormationId, command.NavalFormationId, command.Order, command.Policies, command.Soldiers)
                is not { } route) return false;
            latest = Math.Max(latest, route.Days);
            long additionalRations = FoodSupplyForecast.DeploymentExpenditure(garrison, command.Soldiers, 1,
                source.Wounded, source.ConsumesFood);
            extraDaily += additionalRations;
            changes.Add(new(route.Days + 10, -additionalRations));
            garrison -= command.Soldiers;
        }
        var food = FoodSupplyForecast.Capture(World, Owner, corpsId, engine.Companion);
        changes.Add(new(FoodSupplyForecast.DaysUntilHarvest(food), 0, food.Harvest));
        return FoodSupplyForecast.RequiredFood(food.DailyConsumption + extraDaily, latest + 10, changes) <= food.Balance;
    }

    private PreparedDeployment[] PrepareOccupation(SettlementState source, SettlementState target, int march, UnitPolicies policies,
        long potentialLimit = long.MaxValue, PreparedDeployment[]? prior = null)
    {
        prior ??= [];
        long alreadyAllocated = prior.Sum(p => (long)p.Command.Soldiers);
        long reserve = prior.Select(p => World.Settlements.Single(s => s.Id == p.Command.Order.SettlementId))
            .Select(s => OffensiveReserve(source, s)).Append(OffensiveReserve(source, target)).Max();
        long surplus = Math.Min(source.Soldiers - alreadyAllocated - reserve, target.SoldierCapacity);
        if (surplus < LightOccupation) return [];

        var reservedOfficers = prior.SelectMany(p => p.Command.OfficerIds).ToHashSet();
        var groups = OccupationCandidates(source, target);
        var eligible = new List<OfficerState>();
        foreach (var group in groups)
        {
            var candidates = group.Where(p => !reservedOfficers.Contains(p.Id)).OrderBy(Capacity)
                .ThenBy(p => Math.Max(Ability(p).War, Ability(p).Intelligence)).ToArray();
            eligible.AddRange(candidates);
            var single = PrepareOccupationGroup(source, target, march, policies, surplus, potentialLimit, candidates, null, prior);
            if (single.Length != 0) return single;
            if (eligible.Count < 2 || limit - attempts - prior.Length < 2) continue;
            foreach (var leader in eligible)
            {
                var combined = PrepareOccupationGroup(source, target, march, policies, surplus, potentialLimit,
                    eligible.Where(p => p.Id != leader.Id).Prepend(leader), leader, prior);
                if (combined.Length != 0) return combined;
            }
        }
        return [];
    }

    private IGrouping<int, OfficerState>[] OccupationCandidates(SettlementState source, SettlementState target)
    {
        var tasks = World.Simulation.Tasks.ToLookup(t => t.OfficerId);
        var nextXun = World.Clock.Advance();
        var roster = World.Officers.Where(p => p.IsServing && !p.IsDormant && p.OwnerId == Owner &&
            p.SettlementId == source.Id && p.UnitId is null && tasks[p.Id].All(t => t.Due.DayNumber <= nextXun.DayNumber &&
                t.Journey is { DestinationPlaceId: var home } journey && home == source.Id &&
                (journey.ReturnLeg is not null || t.Kind == "personnel-search" && journey.Route.Origin == journey.Route.Destination)))
            .ToDictionary(p => p.Id, p =>
            {
                var tactics = Tactics(p);
                return (Ranged: tactics.Any(t => t is { Effect: TacticEffect.Martial, Category: 3 }),
                    Strategy: Ability(p).Intelligence > Ability(p).War && tactics.Any(t =>
                        t.Effect is TacticEffect.TrapSelection or TacticEffect.Confusion or TacticEffect.Defection or
                            TacticEffect.Illusion or TacticEffect.Sorcery or TacticEffect.CounterConfusion or TacticEffect.CounterTrap));
            });
        bool siege = World.Settlements.Any(s => s.Id != target.Id && s.OwnerId.HasValue && Target(s) &&
            Fortified(s) && Near(source.Id, s.Id) && source.Soldiers > OffensiveReserve(source, s));
        bool defense = PressureNear(source.Id, DefenseHorizon) > 0;
        int ranged = roster.Values.Count(p => p.Ranged);
        int strategists = roster.Values.Count(p => p.Strategy);
        // Recomputed after each order, so the next occupation sees which specialists are still available.
        return CommandersAt(source.Id).Skip(1).Where(p => p.Status != OfficerStatus.Ruler)
            .GroupBy(p => (roster[p.Id].Ranged ? (siege && ranged < 3 ? 2 : 1) : 0) +
                          (roster[p.Id].Strategy ? (defense && strategists < 3 ? 2 : 1) : 0))
            .OrderBy(g => g.Key).ToArray();
    }

    private PreparedDeployment[] PrepareOccupationGroup(SettlementState source, SettlementState target, int march, UnitPolicies policies,
        long surplus, long potentialLimit, IEnumerable<OfficerState> leaders, OfficerState? firstOfGroup, PreparedDeployment[] prior)
    {
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        var batch = Queries.PrepareDeployments(context);
        var deployments = new List<PreparedDeployment>();
        foreach (var existing in prior)
        {
            if (batch.TryPrepare(existing.Command, out var prepared) != CommandRejection.None) return [];
            deployments.Add(prepared!);
        }
        long committed = 0;
        int firstArrival = 0, deadline = 30;
        long required = LightOccupation;
        foreach (var leader in leaders)
        {
            if (deployments.Count >= limit - attempts) break;
            bool first = deployments.Count == prior.Length;
            if (firstOfGroup is not null && first && leader.Id != firstOfGroup.Id) break;
            if (Basic([leader], march: true) is not { } pair || pair.Land != march) continue;
            long capacity = Math.Min(Capacity(leader), rules.Formations[march].SoldierCapacity);
            if (pair.Naval is int naval) capacity = Math.Min(capacity, rules.Formations[naval].SoldierCapacity);

            long needed = first ? LightOccupation : required - committed;
            int arrival = 0, threatenedBy = deadline;
            uint troops = 0;
            bool reachable = false;
            while (needed + committed <= surplus && (firstOfGroup is not null || needed <= capacity))
            {
                troops = (uint)Math.Min(needed, capacity);
                if (troops == 0 || RouteFrom(source, march, pair.Naval, order, policies, troops) is not
                    { Obstacle: false, HostileBuilding: false, Days: <= 30 } route ||
                    !CanPassVacantOutposts(route, target)) break;
                arrival = route.Days;
                if (!first)
                {
                    reachable = arrival >= firstArrival && arrival < deadline;
                    break;
                }
                var risk = ForecastOccupation(target, order, arrival);
                if (risk.RivalFirst) break;
                threatenedBy = risk.Deadline;
                long forecast = Math.Max(risk.Contested ? ContestedOccupation : LightOccupation,
                    Math.Max(risk.Required, Math.Min(risk.Potential, Math.Min(surplus, potentialLimit))));
                if (forecast <= needed)
                {
                    reachable = true;
                    break;
                }
                needed = forecast;
            }
            if (!reachable || !SafeAttackCorridor(source, target.Id, march, pair.Naval, troops, policies, 0)) continue;

            var command = (DeployUnitCommand)Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence,
                source.Id, [leader.Id], troops, march, order)
            {
                NavalFormationId = pair.Naval, Policies = policies, ConfirmAttack = true,
                Tactics = ImmutableDictionary<int, int?>.Empty.Add(leader.Id, OccupationTactic(leader))
            });
            if (batch.TryPrepare(command, out var prepared) != CommandRejection.None) continue;
            if (first)
            {
                firstArrival = arrival;
                required = needed;
                deadline = threatenedBy;
            }
            deployments.Add(prepared!);
            committed += troops;
            if (committed >= required) return deployments.ToArray();
        }
        return [];
    }

    /// <summary>
    /// R1.56：轻装抢占旁路。
    /// 只针对两类目标：无主据点，以及守军 ≤ 3000 的薄弱据点。这类目标根本不需要战役级兵力，
    /// 原来的五道闸门（守备预留、武将带兵上限、射程、前线守备承诺、决战门槛）会把它们全部筛掉，
    /// 结果就是开局抢空城的窗口被让给原版 AI。这里开一条窄口子：1 名武将带 5000 兵即可出发，
    /// 跳过守备预留、武将带兵上限、射程三项；粮草、路线、守备压力、1.5:1 的基本优势仍然校验。
    /// </summary>
    private bool LightOccupationSweep()
    {
        const int lightTroops = 5000;
        const int minimumGarrisonLeft = 2000;
        if (!useApprovedCompanionRules || Force.IsBarbarian || FrenzyLevel < 2) return false;
        if (!Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int march)) return false;
        Refresh();
        var food = FoodSupplyForecast.Capture(World, Owner, corpsId, engine.Companion);
        if (food.Balance < food.DailyConsumption * (FoodSupplyForecast.DaysUntilHarvest(food) + 40)) return false;
        // R1.56 修正：夺城打弱的仗只在扩张期开放。势力已经有十多座城以后，5000 兵去抢一个
        // 3000 守军的关卡是在浪费将才，还会让战场上多出一堆反复易手的碎点 —— 那个阶段交给战役流程。
        bool expansion = Places.Count(p => p.Kind == SettlementKind.City) <= 10;
        var assigned = AssignedSieges();
        var candidates = World.Settlements.Where(s => Target(s) && s.Durability > 0 && s.CanHostPersons &&
                s.Facility?.BuilderUnitId is null && !s.IsDormant && !s.IsDestroyed && !assigned.Contains(s.Id) &&
                (Unoccupied(s) || expansion && s.OwnerId.HasValue && s.Soldiers > 0 && s.Soldiers <= LightOccupationCeiling))
            .ToArray();
        if (candidates.Length == 0) return false;
        var policies = Policies() with { AttackAfterAction = false };
        long want;
        int sent = 0;
        // 轻装抢占不是任务主餐：最多吃掉 3 次尝试额度，其余留给常规战役流程，
        // 否则一批被拒的轻装命令会把这一旬的出击预算耗光（v1 实测后期战斗数掉两成）。
        int budget = attempts;
        var ranked = candidates.OrderByDescending(s => s.Kind == SettlementKind.City)
            .ThenBy(s => s.Soldiers).ThenBy(s => s.Id).ToArray();
        foreach (var target in ranked)
        {
            if (sent >= 2 || !More) break;
            if (assigned.Contains(target.Id) || ConstructionConflict(target.Id)) continue;
            var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
            var defense = Defense(target);
            want = Unoccupied(target) ? lightTroops : Math.Max(lightTroops, defense * 150 / 100);
            foreach (var source in LightOccupationSources(target, order, march, policies, want))
            {
                if (!More) break;
                long spare = (long)source.Soldiers - minimumGarrisonLeft;
                if (spare < lightTroops) continue;
                foreach (var leader in CommandersAt(source.Id).Where(p => p.Status != OfficerStatus.Ruler).Skip(1))
                {
                    if (Basic([leader], march: true) is not { } pair || pair.Land != march) continue;
                    long capacity = Math.Min(Capacity(leader), rules.Formations[march].SoldierCapacity);
                    if (pair.Naval is int naval) capacity = Math.Min(capacity, rules.Formations[naval].SoldierCapacity);
                    long troops = Math.Min(want, Math.Min(capacity, spare));
                    // 敌方据点仍要 1.5:1 的基本优势；空城只看能不能把人送过去。
                    if (troops < lightTroops || troops * 100 < defense * 150) continue;
                    if (!Unoccupied(target) && AttackDefense(target) > troops * 100 / 150) continue;
                    if (RouteFrom(source, march, pair.Naval, order, policies, (uint)troops) is not
                        { Obstacle: false, HostileBuilding: false, Days: <= 30 } route) continue;
                    if (!CanPassVacantOutposts(route, target)) continue;
                    if (!SafeAttackCorridor(source, target.Id, march, pair.Naval, (uint)troops, policies, 0)) continue;
                    var command = (DeployUnitCommand)Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence,
                        source.Id, [leader.Id], (uint)troops, march, order)
                    {
                        NavalFormationId = pair.Naval, Policies = policies, ConfirmAttack = true,
                        Tactics = ImmutableDictionary<int, int?>.Empty.Add(leader.Id, OccupationTactic(leader))
                    });
                    if (!Send(command)) continue;
                    assigned.Add(target.Id);
                    sent++;
                    break;
                }
                if (assigned.Contains(target.Id)) break;
            }
        }
        if (attempts > budget + 3) attempts = budget + 3;
        return sent > 0;
    }

    private const int LightOccupationCeiling = 3000;

    private IEnumerable<SettlementState> LightOccupationSources(
        SettlementState target, MilitaryOrder order, int march, UnitPolicies policies, long want)
    {
        foreach (var source in WorkSources.Where(s => s.Soldiers > 0 && s.Morale >= OccupationMorale &&
                     People(s.Id).Length >= 2 && !HasNearbyDefenseCommitment(s) &&
                     PressureNear(s.Id, DefenseHorizon) <= 0))
        {
            if (City(source.Id) != City(target.Id) && !Near(source.Id, target.Id)) continue;
            if (source.Soldiers <= want) continue;
            if (!HasClearAttackRoute(source, target, advanceThroughVacantOutposts: !Force.IsBarbarian)) continue;
            yield return source;
        }
    }

    private bool CanPassVacantOutposts(Route route, SettlementState target) =>
        target.Kind == SettlementKind.City || FirstVacantOutpost(route, target.Id) is null;

    private readonly record struct OccupationRisk(long Required, long Potential, int Deadline, bool RivalFirst, bool Contested);

    private OccupationRisk ForecastOccupation(
        SettlementState target, MilitaryOrder order, int arrival, bool includePotential = true)
    {
        const int reinforcementWindow = 10;
        int horizon = arrival + reinforcementWindow;
        int deadline = horizon;
        long marching = 0, mobilePotential = 0, garrisonPotential = 0;
        bool rivalFirst = false;
        bool possibleEarlyRival = false;
        var attackers = World.Units.Where(u => u.OwnerId != Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int destination } &&
            destination == target.Id).ToDictionary(u => u.Id);
        var nearby = World.Units.Where(u => includePotential && !attackers.ContainsKey(u.Id) && Active(u) && Opponent(u.OwnerId) &&
            !u.ActiveEngagement && !u.PassiveEngagement && u.ContactTarget is null && u.EngagementTargetId is null &&
            u.Condition is (UnitCondition.Normal or UnitCondition.HighSpirits) &&
            (u.EffectiveOrder is null or { Kind: MilitaryOrderKind.Move }) &&
            MapCoordinates.Distance(u.Position, rules.Place(target).Position) < 100);
        foreach (var rival in attackers.Values.Concat(nearby))
        {
            if (RouteTo(rival, order, rival.Id) is not { Obstacle: false, HostileBuilding: false } route) continue;
            int eta = route.Days + rival.DepartureDaysRemaining;
            if (eta > horizon) continue;
            if (attackers.ContainsKey(rival.Id))
            {
                marching += rival.Soldiers;
                deadline = Math.Min(deadline, eta);
                rivalFirst |= eta <= arrival;
            }
            else if (eta <= arrival) possibleEarlyRival = true;
            else mobilePotential += rival.Soldiers;
        }
        var busy = World.Simulation.Tasks.Select(t => t.OfficerId).ToHashSet();
        foreach (var enemy in Related(target.Id).Where(s => includePotential && Opponent(s.OwnerId)))
        {
            var force = World.Forces.Single(f => f.Id == enemy.OwnerId);
            if (force.IsBarbarian && !CanBarbarianThreaten(enemy, target, force.Id)) continue;
            long usable = PotentialSortie(enemy, force, busy);
            if (usable < (force.IsBarbarian ? MinimumAttack(enemy) : LightOccupation) ||
                ThreatDeparture(enemy, force.Id) is not { } departure ||
                RouteTo(departure, order) is not { Obstacle: false, HostileBuilding: false } route || route.Days > horizon) continue;
            if (route.Days <= arrival) possibleEarlyRival = true;
            else garrisonPotential = Math.Max(garrisonPotential, RivalOccupationCommitment(enemy, departure, target, route.Days, usable));
        }
        long relief = World.Units.Where(u => Active(u) && u.OwnerId == Owner && u.EffectiveOrder is
            { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int destination } &&
            destination == target.Id && RouteTo(u, u.EffectiveOrder, u.Id) is { } route &&
            route.Days + u.DepartureDaysRemaining < deadline).Sum(u => (long)u.Soldiers);
        // Only a rival ordered to this objective closes the window. An uncommitted rival that
        // might arrive first raises the contested minimum, even if friendly relief is expected.
        long potential = Math.Max(0, Math.Max(garrisonPotential, mobilePotential > 0 ? marching + mobilePotential : 0) - relief);
        if (possibleEarlyRival) potential = Math.Max(potential, ContestedOccupation);
        return new(Math.Max(0, marching - relief), potential, deadline, rivalFirst,
            marching > 0 || garrisonPotential > 0 || mobilePotential > 0 || possibleEarlyRival);
    }

    private long RivalOccupationCommitment(SettlementState source, UnitState departure, SettlementState target, int arrival, long available)
    {
        if (target.Kind != SettlementKind.City || available < 2 * ContestedOccupation) return available;
        long value = OccupationValue(target, arrival);
        bool anotherCity = World.Settlements.Any(s => s.Id != target.Id && s.Kind == SettlementKind.City &&
            VacantObjective(s) && Near(source.Id, s.Id) &&
            !World.Units.Any(u => u.OwnerId == source.OwnerId && Active(u) && u.EffectiveOrder is
                { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } && id == s.Id) &&
            RouteTo(departure, new(MilitaryOrderKind.AttackSettlement, null, s.Id)) is
                { Days: <= 30, Obstacle: false, HostileBuilding: false } alternative &&
            OccupationValue(s, alternative.Days) * 2 >= value);
        return anotherCity ? available / 2 : available;
    }

    private bool CanBarbarianThreaten(SettlementState source, SettlementState target, int force) =>
        (target.Kind == SettlementKind.City || target.Soldiers >= 50000) && BarbarianReadyToAttack(source, force);

    private bool BarbarianReadyToAttack(SettlementState source, int force) => source.Morale >= 90 &&
        OriginalAiStrategy.IsOpponent(World, force, Owner) && Queries.CanStartSettlementWork(source.Id);

    private OfficerState? OccupationLeader(int home) => People(home).Length < 2 ? null
        : CommandersAt(home).Skip(1).FirstOrDefault(p => p.Status != OfficerStatus.Ruler);

    /// <summary>R1.47s2：III 档的目标性价比——城池分值高于设施，守军越厚分越低。</summary>
    private static double AssaultScore(SettlementState target, long defense) =>
        (target.Kind == SettlementKind.City ? 3.0 : 1.5) / (1.0 + defense);

    private void Attack(MushuAiState state, MushuAiCorpsState strategy, bool request)    {
        if (!request && FrenzyLevel < 1 && Corps.Treasury.Money < 500) { return; }
        int accepted = 0;
        var group = state.Forces.FirstOrDefault(f => f.ForceId == Owner)?.Group ?? MushuAiGroup.Unassigned;
        if (useApprovedCompanionRules && !request && !Force.IsBarbarian && !CompanionAttackBudget(group)) { return; }
        if (useRemakeOccupation && !request && !Force.IsBarbarian && OccupyVacantObjectives()) { return; }
        // R1.56：先做一轮轻装抢占（空城 / 守军 ≤3000），吃掉开局最便宜的那批目标，
        // 再走常规战役流程——两件事同一旬都要做，所以这里不 return。
        if (!request) LightOccupationSweep();
        var obligation = World.Simulation.AttackRequests.FirstOrDefault(r => r.RequestedForceId == Owner && r.RemainingXun > 0);
        if (request && (obligation is null || !World.Forces.Any(f => f.Id == obligation.RequesterForceId && !f.IsEliminated))) return;
        var cities = WorkSources.Where(s => s.Soldiers > 0 && s.Morale >= (request ? 70 : AttackMoraleFloor) && People(s.Id).Length > 0)
            .GroupBy(s => City(s.Id)).OrderByDescending(g => g.Sum(s => (long)s.Soldiers)).Select(g => g.Key).ToArray();
        if (request) cities = cities.Take(1).ToArray();
        foreach (int city in cities)
        {
            if (!More) break;
            // R1.55：除军事邻城，己方前沿港/关隔水相望的敌方港/关也进候选（白马—官渡这类渡口）。
            var all = World.Settlements.Where(s => Target(s) && (!useRemakeOccupation || !VacantObjective(s)) &&
                (Near(city, s.Id) || BridgeheadFacility(city, s))).ToArray();
            IEnumerable<SettlementState> targets;
            if (request) targets = World.Settlements.Where(s => Target(s) && s.Id == obligation!.TargetSettlementId);
            else if (Force.IsBarbarian && Frenzy)
                targets = all.Where(s => s.OwnerId is not null)
                    .OrderBy(s => s.Kind == SettlementKind.City ? 0 : 1)
                    .ThenBy(s => Defense(s)).ThenBy(s => s.Id);
            else if (Force.IsBarbarian)
                targets = all.Where(s => s.OwnerId is not null && (s.Kind == SettlementKind.City
                    ? random.Percent((int)Math.Pow(Math.Max(0, 89 - (World.Relations.FirstOrDefault(r =>
                        r.FirstId == Math.Min(Owner, s.OwnerId!.Value) && r.SecondId == Math.Max(Owner, s.OwnerId.Value))?.Value ?? 50)), 2) / 100)
                    : s.Soldiers >= 50000 && random.Percent(40))).OrderByDescending(s => s.Soldiers);
            else
            {
                var origin = WorkSources.Where(s => City(s.Id) == city && s.Morale >= AttackMoraleFloor && People(s.Id).Length > 0)
                    .OrderByDescending(s => s.Soldiers).FirstOrDefault();
                if (origin is null || AttackFormation(origin.Id) is not { } pair) continue;
                var nearby = all.Select(s => (Place: s, Route: RouteFrom(origin, pair.Land, pair.Naval,
                        new(MilitaryOrderKind.AttackSettlement, null, s.Id), Policies())))
                    .Where(c => c.Route is not null).ToArray();
                // W04 only promotes a target in the ordinary attack work.
                var nearestVacant = useRemakeOccupation ? null : nearby
                    .Where(c => c.Place.Kind == SettlementKind.City && VacantObjective(c.Place))
                    .OrderBy(c => c.Route!.Days).Select(c => c.Place).FirstOrDefault();
                int? preferred = Frenzy && strategy.TargetSettlementId is int planned && nearby.Any(c => c.Place.Id == planned)
                    ? planned
                    : nearestVacant is not null && random.Next(2) == 0 ? nearestVacant.Id : null;
                // R1.50：正在进行中的战役优先收口——上一旬已经往里投了兵、但还没到决战需求的目标，
                // 先把它打完再开新方向，避免每旬换一个城、每个城都留一摊半成品。
                HashSet<int>? ongoing = null;
                if (FrenzyLevel >= 2)
                    ongoing = nearby.Where(c =>
                        {
                            long sent = CampaignCommitted(c.Place);
                            return sent > 0 && sent < CampaignRequirement(c.Place, Defense(c.Place));
                        })
                        .Select(c => c.Place.Id).ToHashSet();
                targets = nearby.OrderByDescending(c => c.Place.Id == preferred)
                    .ThenByDescending(c => ongoing is not null && ongoing.Contains(c.Place.Id))
                    .ThenByDescending(c => GroupAttack && IsPlayerForce(c.Place.OwnerId))
                    .ThenByDescending(c => preferred is null && CompanionGroupAttack(c.Place))
                    .ThenBy(c => c.Place.OwnerId is null && c.Place.Kind != SettlementKind.City &&
                        c.Place.Id != strategy.TargetSettlementId)
                    // R1.47s2：III 档按“目标价值 / 守军”排序，先挑软而贵的城，
                    // 而不是只看谁最近——把有限的出击次数用在最划算的方向上。
                    .ThenByDescending(c => FrenzyLevel >= 2 ? AssaultScore(c.Place, Defense(c.Place)) : 0.0)
                    .ThenBy(c => c.Route!.Days).ThenBy(c => c.Route!.CellCount)
                    .ThenByDescending(c => c.Place.Id == strategy.TargetSettlementId)
                    .ThenBy(c => Defense(c.Place)).Select(c => c.Place);
            }
            var evaluated = new HashSet<int>();
            var pending = new LinkedList<SettlementState>(targets.DistinctBy(s => s.Id));
            while (More && pending.First is { } next)
            {
                var originalTarget = next.Value;
                pending.RemoveFirst();
                if (evaluated.Contains(originalTarget.Id)) continue;
                var target = World.Settlements.FirstOrDefault(s => s.Id == originalTarget.Id && Target(s));
                if (target is null) continue;
                var sources = WorkSources.Where(s => (request ? Near(s.Id, target.Id) : City(s.Id) == city) && s.Soldiers >= (request ? 10000 : 1) &&
                    s.Morale >= (request ? 70 : AttackMoraleFloor) && People(s.Id).Length >= (request ? 2 : 1)).OrderByDescending(s => s.Soldiers).ToArray();
                // City requests may reinforce an existing attack; other buildings reject an existing friendly assignment.
                if (request && sources.Length > 0 && target.Kind != SettlementKind.City && World.Units.Any(u =>
                    FieldUnit(u) && u.OwnerId == Owner && u.EffectiveOrder?.SettlementId == target.Id)) return;
                ImmutableArray<int> routeRegions = [];
                SettlementState? routeSource = null;
                if (request)
                    sources = sources.Where(s => HasClearAttackRoute(s, target)).ToArray();
                else if (sources.Length > 0)
                {
                    routeSource = sources[0];
                    target = AttackTargetAlongRoute(routeSource, target, out routeRegions);
                    if (target is null) continue;
                    if (!evaluated.Add(target.Id)) continue;
                    sources = AttackSources(target);
                }
                if (sources.Length == 0 || !useRemakeOccupation && !request && !Force.IsBarbarian &&
                    VacantObjective(target) && AssignedSieges().Contains(target.Id)) continue;
                long defense = request || Force.IsBarbarian ? Defense(target) : AttackDefense(target);
                if (!request && !Strength(target, sources, group, defense)) { continue; }
                // R1.50：这个方向上已经压了足够的兵，本旬不再往同一处加兵——加了也是浪费行军队列。
                long campaignCommitted = !request && FrenzyLevel >= 2 ? CampaignCommitted(target) : 0;
                long campaignNeed = !request && FrenzyLevel >= 2 ? CampaignRequirement(target, defense) : 0;
                if (!request && FrenzyLevel >= 2 && campaignCommitted >= campaignNeed * 12 / 10) continue;
                if (routeSource is not null && AlternateConstructionRegion(routeSource, routeRegions, target) is { } outpostPlan)
                {
                    Construct(city, group, outpostPlan.Region, outpostPlan.Outpost);
                    break;
                }
                var allocations = Allocate(target, sources, request, defense);
                if (allocations.Length == 0) { continue; }
                var blockedBy = new List<int>();
                void PrioritizeNearbyTargets()
                {
                    foreach (int id in blockedBy.Distinct().Reverse())
                    {
                        if (evaluated.Contains(id) || World.Settlements.FirstOrDefault(s => s.Id == id && Target(s)) is not { } blocker)
                            continue;
                        pending.Remove(blocker);
                        pending.AddFirst(blocker);
                    }
                }
                if (!request && target.OwnerId.HasValue && !Force.IsBarbarian)
                {
                    var batch = Queries.PrepareDeployments(context);
                    var plans = new List<PreparedDeployment>();
                    long supporting = World.Units.Where(u => Active(u) && u.OwnerId == Owner &&
                        u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: var dest } && dest == target.Id)
                        .Sum(u => (long)u.Soldiers);
                    var planned = allocations.Take(limit - attempts).ToArray();
                    var remainingTeams = planned.GroupBy(a => a.SourceId).ToDictionary(g => g.Key, g => g.Count());
                    // R1.24：先给器械位留人。器械将（会井阑/冲车/发石、不是远程主力）如果在
                    // 主力队挑人时被吃掉，器械队就永远凑不出来——之前 6 万场关平被编进鱼鳞队、
                    // 冲车并因此消失，就是这个问题。
                    siegeHandIds = SiegeHandIds(sources, batch, target, BreakerReserve(target));
                    staffIds = StaffHandIds(sources, batch, target, planned.Sum(a => (long)a.Soldiers));
                    foreach (var allocation in planned)
                    {
                        var source = sources.First(s => s.Id == allocation.SourceId);
                        var people = AssaultRoster(source, batch, remainingTeams[source.Id]--, target, currentRosterSize);
                        if (people.Length == 0) { continue; }
                        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
                        var command = Deployment(source, people, allocation.Soldiers, order, target, null, false);
                        if (command is not null && ScreenAssaultRoute(batch, command, source, target, useApprovedCompanionRules,
                                advanceThroughVacantOutposts: true, blockedBy.Add) is { } screened &&
                            batch.TryPrepare(screened, out var prepared) == CommandRejection.None)
                            plans.Add(prepared!);
                    }
                    if (plans.Count > 0 && NeedsSiegeBreaker(target) && !HasSiegeBreaker(plans, target))
                    {
                        // R1.24：高耐久目标给两个器械位——冲车破墙、发石压守军。
                        // 先按目标偏好补第一支，再补另一种；武将或兵力不够时自然只成一支。
                        bool firstRam = BreakerPrefersRam(target);
                        int slots = BreakerReserve(target);
                        foreach (bool preferRam in new[] { firstRam, !firstRam })
                        {
                            if (CountSiegeBreakers(plans) >= slots) break;
                            if (!AddSiegeBreaker(plans, sources, target, batch, blockedBy.Add, preferRam)) break;
                        }
                    }
                    AddStaffTeams(plans, sources, target, batch, blockedBy.Add);
                    siegeHandIds.Clear();
                    staffIds.Clear();
                    long committed = supporting + plans.Sum(p => (long)p.Command.Soldiers);
                    // 出兵下限按“守军的四分之一”计，而不是必须凑满全部守军：
                    // Strength() 已判断打得动，这里只拦“计划塌缩成象征性一队”的情况。
                    // R1.47s：III 档改为“少而重”——投入不足守军一半就不打，不再用 1/6 的象征性兵力磨墙。
                    long required = FrenzyLevel switch { 1 => defense / 3, 3 => defense * 3 / 4, 2 => defense / 2, _ => Frenzy ? defense / 3 : defense / 4 };
                    // R1.15：Strength() 已按可用兵力判断过是否打得动；这里只要还有可执行计划就出兵。
                    // 不再因为“实际登船/出征兵力受单队容量限制而少于守军”整批取消，
                    // 那是旧版会正常出兵、新版反而一兵不出的回归。
                                if (plans.Count == 0 || committed < required)
                    {
                        PrioritizeNearbyTargets();
                        continue;
                    }
                    // R1.50：添油闸门。目标上已经有部队在打，但这一波补不上剩余缺口的一半，
                    // 就不派——零散小队上去只会被守军逐个击破，士气白掉、武将白送。
                    if (FrenzyLevel >= 2 && campaignCommitted > 0 && campaignNeed > campaignCommitted &&
                        committed < (campaignNeed - campaignCommitted) * 6 / 10)
                    {
                        PrioritizeNearbyTargets();
                        continue;
                    }
                    var assault = CoordinateAssault(IncludeFieldEscort(plans, target), target);
                    foreach (var plan in assault)
                    {
                        long sequence = World.Simulation.NextSequence;
                        if (!More || !Send(plan.Command with { Sequence = sequence, CommandId = SimulationIdentity.Command(sequence, Owner) }, plan)) break;
                    }
                    // R1.47s：III 档每旬只推进有限个主攻方向，把兵力压在少数目标上。
                    accepted++;
                    if (accepted >= FrenzyTargetBudget) return;
                    if (!UnlimitedSortie) break;
                    continue;
                }
                long assigned = 0;
                foreach (var allocation in allocations)
                {
                    if (!More || request && assigned > 2 * Demand(target)) break;
                    if (request && !World.Simulation.AttackRequests.Contains(obligation!)) break;
                    var source = WorkSources.FirstOrDefault(s => s.Id == allocation.SourceId);
                    target = World.Settlements.FirstOrDefault(s => s.Id == target.Id && Target(s));
                    if (target is null) break;
                    if (source is null) continue;
                    var people = AttackPeople(source.Id, request);
                    if (people.Length == 0) { continue; }
                    uint soldiers = (uint)Math.Max(0, Math.Min(allocation.Soldiers,
                        Math.Min(source.Soldiers - OffensiveReserve(source, target), Capacity(people[0]))));
                    if (soldiers < MinimumAttack(source)) { continue; }
                    var command = Deployment(source, people, soldiers, new(MilitaryOrderKind.AttackSettlement, null, target.Id), target, null, false);
                    if (command is not null)
                    {
                        int before = blockedBy.Count;
                        command = ScreenAssaultRoute(Queries.PrepareDeployments(context), command, source, target,
                            avoidFire: useApprovedCompanionRules && !request, advanceThroughVacantOutposts: false, blockedBy.Add);
                        if (command is null && blockedBy.Count > before) continue;
                    }
                    if (Send(command)) assigned += command!.Soldiers;
                }
                if (assigned == 0 && blockedBy.Count > 0)
                {
                    PrioritizeNearbyTargets();
                    continue;
                }
                break;
            }
        }
        // R1.51：主力打完自己的战役后，剩下的出击额度交给袭扰队，把接触面铺开。
        if (!request && !Force.IsBarbarian) RaidPass();
    }

    private IReadOnlyList<PreparedDeployment> IncludeFieldEscort(List<PreparedDeployment> plans, SettlementState target)
    {
        // R1.5：≥3 队出击时留少量队伍改走野战护卫阵，掩护接近的攻城队；
        // 队伍不足 3 支时全部保持核心攻坚阵形。
        int march = Policy.Formations.GetValueOrDefault(OriginalAiFormationRole.March, -1);
        // R1.16：井阑/冲车/发石这类攻城阵不改做野战护卫，攻城火力不因护卫被稀释；
        // 但整批都是井阑队时仍允许抽队掩护，避免无人掩护接近。
        int siegeTower = Policy.Formations.GetValueOrDefault(OriginalAiFormationRole.SiegeTower, -1);
        var assignable = plans.Select(p => p.Command).Where(c => c.FormationId != march &&
            !IsSiegeBreakerFormation(c.FormationId)).ToArray();
        var eligible = assignable.Where(c => c.FormationId != siegeTower).ToArray();
        if (eligible.Length == 0) eligible = assignable;
        var queued = World.Units.Where(u => Direct(u) && Active(u) && !u.HasEnteredDailyCycle &&
            u.FormationId != march && u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } &&
            id == target.Id).ToArray();
        int count = eligible.Length + queued.Length;
        if (count < 3) return plans;
        int escorts = eligible.Count(c => !c.Policies.AttackApproachingEnemies) +
            queued.Count(u => !u.Policies.AttackApproachingEnemies) - count * 2 / 3;
        if (escorts <= 0) return plans;

        var people = World.Officers.ToDictionary(p => p.Id);
        var sources = World.Settlements.ToDictionary(s => s.Id);
        var screens = eligible.Where(c => !c.Policies.AttackApproachingEnemies)
            .Select(c => ScoreFieldEscort(c, c.OfficerIds.Select(id => people[id]).ToArray()))
            .Where(candidate => candidate.HasValue).Select(candidate => candidate!.Value).OrderByDescending(c => c.Gain);
        var substitutions = new Dictionary<int, DeployUnitCommand>();
        foreach (var (command, _) in screens)
        {
            if (substitutions.Count >= escorts) break;
            var source = sources[command.SettlementId];
            if (ScreenAssaultRoute(Queries.PrepareDeployments(context), command, source, target, useApprovedCompanionRules,
                    advanceThroughVacantOutposts: true) is { } screened)
                substitutions.Add(command.OfficerIds[0], screened);
        }
        if (substitutions.Count == 0) return plans;
        var batch = Queries.PrepareDeployments(context);
        var updated = new List<PreparedDeployment>();
        foreach (var plan in plans)
        {
            var command = substitutions.GetValueOrDefault(plan.Command.OfficerIds[0], plan.Command);
            // 个别队伍替换护卫阵后路线可能被拦，保留原计划即可，不要整批放弃护卫。
            if (ScreenAssaultRoute(batch, command, sources[command.SettlementId], target, useApprovedCompanionRules,
                    advanceThroughVacantOutposts: true) is not { } screened ||
                batch.TryPrepare(screened, out var prepared) != CommandRejection.None)
            {
                updated.Add(plan);
                continue;
            }
            updated.Add(prepared!);
        }
        return updated;
    }

    private (DeployUnitCommand Command, long Gain)? ScoreFieldEscort(DeployUnitCommand attack, OfficerState[] roster)
    {
        var current = rules.Formations[attack.FormationId];
        var martial = roster.Where(p => attack.Tactics.GetValueOrDefault(p.Id) is int tactic &&
            rules.Tactics[tactic] is { Effect: TacticEffect.Martial, Category: >= 0 and <= 3 }).ToArray();
        var available = martial.Select(p => Tactics(p).Where(t => p.LearnedTactics.Contains(t.Id) ||
            Force.ProvidedTactics.Contains(t.Id)).ToArray()).ToArray();
        long siegeScore = martial.Sum(p =>
        {
            var tactic = rules.Tactics[attack.Tactics[p.Id]!.Value];
            // The old formation score used an integer multiply by a fixed-point coefficient.
            long coefficient = (current.Tactics?.FavoredCategories.Contains(tactic.Category!.Value) == true ? 10L : 5L) * 0x0CCCCCCC;
            return ((tactic.Power * coefficient) >> 32) * 2;
        });
        // R1.16：远程队（弩/弓骑）做野战护卫时不改兵科，只把策略改成“迎击接近的敌军”。
        // 锥行对骑兵和弓骑都有加成，弓骑队可以继续用锥行；但把弩/弓骑改成骑兵突击就错了。
        int? own = attack.Tactics.Values.OfType<int>()
            .Select(id => rules.Tactics.TryGetValue(id, out var rule) ? rule : null)
            .Where(t => t is { Effect: TacticEffect.Martial, Category: >= 0 and <= 3 })
            .GroupBy(t => t!.Category!.Value).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => (int?)g.Key).FirstOrDefault();
        bool keepCategory = own is 2 or 3;
        var formations = AvailableFormations(roster, false, Corps.Treasury.Money);
        (DeployUnitCommand Command, long Gain)? best = null;
        foreach (var role in new[] { OriginalAiFormationRole.Infantry, OriginalAiFormationRole.Mobile, OriginalAiFormationRole.MixedRanged })
        {
            if (!Policy.Formations.TryGetValue(role, out int id) ||
                formations.FirstOrDefault(f => f.Id == id) is not { } formation ||
                attack.Soldiers > formation.SoldierCapacity || roster.Length > formation.OfficerCapacity ||
                !rules.ValidFormationPair(id, attack.NavalFormationId)) continue;
            // R1.17：护卫阵不改变兵科归属。弓骑只有在本身已经是锥行时才继续用 Mobile，
            // 否则（相性散开、正在箕形放箭）不许被护卫评分拉进骑兵阵。
            int mobile = Policy.Formations.GetValueOrDefault(OriginalAiFormationRole.Mobile, -1);
            bool alreadyMobile = attack.FormationId == mobile;
            bool Matches(int category) => role switch
            {
                OriginalAiFormationRole.Infantry => category == 0,
                OriginalAiFormationRole.Mobile => category == 1 || category == 2 && alreadyMobile,
                _ => category is 2 or 3
            };

            if (keepCategory && !Matches(own!.Value)) continue;
            var tactics = attack.Tactics.ToBuilder();
            var positions = attack.Positions.ToBuilder();
            long score = 0;
            for (int i = 0; i < martial.Length; i++)
            {
                var bestTactic = available[i].Where(t => t is { Effect: TacticEffect.Martial, Category: >= 0 and <= 3 } &&
                        (!keepCategory || t.Category == own) &&
                        rules.SupportsTactic(t, formation, engine.Companion))
                    .OrderByDescending(t => EscortTacticPower(t, Matches)).ThenByDescending(t => t.Id).FirstOrDefault();
                if (bestTactic is not null) score += EscortTacticPower(bestTactic, Matches);
                tactics[martial[i].Id] = bestTactic?.Id;
            }
            foreach (var person in roster)
            {
                if (tactics.GetValueOrDefault(person.Id) is int tactic &&
                    !rules.SupportsTactic(rules.Tactics[tactic], formation, engine.Companion)) tactics[person.Id] = null;
                if (positions.TryGetValue(person.Id, out var position) && !formation.Positions.IsEmpty)
                {
                    int slot = current.Positions.IndexOf(position);
                    if (slot < 0 || slot >= formation.Positions.Length) break;
                    positions[person.Id] = formation.Positions[slot];
                }
            }
            if (!formation.Positions.IsEmpty && positions.Values.Any(p => !formation.Positions.Contains(p))) continue;
            if (best is { } previous && previous.Gain >= score - siegeScore) continue;
            best = (attack with
            {
                FormationId = id, Positions = positions.ToImmutable(), Tactics = tactics.ToImmutable(),
                Policies = attack.Policies with { AttackApproachingEnemies = true }
            }, score - siegeScore);
        }
        return best;
    }

    private bool ConstructionConflict(int region) => World.Units.Any(u => Direct(u) && Active(u) && u.EffectiveOrder is
        { Kind: MilitaryOrderKind.Construct, Construction: { } construction } && construction.RegionId == region);

    private SettlementState? AttackTargetAlongRoute(SettlementState source, SettlementState target, out ImmutableArray<int> regions)
    {
        regions = [];
        if (ConstructionConflict(target.Id)) return null;
        if (AttackFormation(source.Id) is not { } pair || !rules.TryPlace(source, out var origin)) return null;
        var travel = rules.Travel(pair.Land, pair.Naval);
        paths++;
        var path = terrainRoutes.FindRouteIntoRange(travel.Map, origin.Position, rules.SettlementArea(target), travel.Shape, travel.Mode);
        if (!path.Reachable) return null;
        var encountered = ImmutableArray.CreateBuilder<int>();
        var visited = new HashSet<int>();
        foreach (var step in path.Steps)
        {
            if (rules.RegionAt(step) is int region && visited.Add(region)) encountered.Add(region);
            var building = BuildingAlongRoute(step, s => s.Id != source.Id && !s.IsDestroyed && !s.IsDormant &&
                rules.TryPlace(s, out var place) && !(place.FacilityTypeId is int type && Policy.RouteObstacleFacilityIds.Contains(type)));
            if (building is null) continue;
            if (ConstructionConflict(building.Id)) return null;
            if (building.OwnerId is int owner && OriginalAiStrategy.IsOpponent(World, Owner, owner))
            {
                regions = encountered.ToImmutable();
                return building;
            }
        }
        regions = encountered.ToImmutable();
        return target;
    }

    // 远程出征要先立跳板：按“从出发城到目标的到达天数”判定长线，而不是只看跨了几个区域。
    // 长线局在建点后就近用城中继，第二次出兵从要塞出发，路程减半，省下的是路上的旬。
    private (int Region, bool Outpost)? AlternateConstructionRegion(SettlementState source, ImmutableArray<int> regions,
        SettlementState target)
    {
        if (regions.Length <= 2 || source.Kind != SettlementKind.City) return null;
        var intermediate = regions[1..^1];
        int candidate = intermediate[^1];
        if (!content.UnbuiltPlaces.Any(p => p.Id == candidate) ||
            World.Settlements.Any(s => s.Id == candidate && !s.IsDestroyed)) return null;
        if (target.IsDestroyed || target.IsDormant || target.Soldiers == 0) return null;
        var approach = AttackFormation(source.Id) is { } pair
            ? RouteFrom(source, pair.Land, pair.Naval, new(MilitaryOrderKind.AttackSettlement, null, target.Id))
            : null;
        int days = approach?.Days ?? 0;
        // R1.47e：士气只在本方城市影响圈（半径 8 细格）之外流失，每两天 1 点。
        // 判断“值不值得立跳板”不能只看总天数，要看有多少天走在圈外——那才是真被浪费的士气。
        double outDays = 0;
        if (approach is { } route && route.CellCount > 0)
        {
            int outside = route.Cells.Count(cell =>
                !rules.HasCityInfluence(Owner, MapCoordinates.Center(cell), World.Settlements));
            outDays = (double)route.Days * outside / route.CellCount;
        }
        int threshold = FrenzyLevel >= 2 ? 18 : 30;
        bool outpost = days >= threshold || days >= 10 && outDays >= 5;
        if (!outpost)
        {
            // 近线中继保持 R1.46 的原始判据：比的是路线末端区域对应的城，
            // 守军不得超过出发城一半，且按中继段数抽 25% 概率——避免在自家门口乱立小寨。
            var near = World.Settlements.FirstOrDefault(s => s.Id == regions[^1] && !s.IsDestroyed && !s.IsDormant);
            if (near is null || near.Soldiers <= source.Soldiers / 2 ||
                World.Units.Any(u => Direct(u) && Active(u) && ProjectedOrder(u)?.SettlementId == near.Id) ||
                World.Units.Any(u => Active(u) && rules.RegionAt(u.Position) == candidate) ||
                intermediate.Any(id => World.Settlements.Any(s => s.Id == id && s.OwnerId == Owner && !s.IsDestroyed))) return null;
            return random.Percent(25 * intermediate.Length) ? (candidate, false) : null;
        }
        // 远程跳板的意义就是打远方的硬目标：不再要求目标守军只有出发城一半，也不再抽概率。
        if (target.Soldiers > source.Soldiers ||
            World.Units.Any(u => Direct(u) && Active(u) && ProjectedOrder(u)?.SettlementId == target.Id) ||
            World.Units.Any(u => Active(u) && rules.RegionAt(u.Position) == candidate) ||
            intermediate.Any(id => World.Settlements.Any(s => s.Id == id && s.OwnerId == Owner && !s.IsDestroyed))) return null;
        return (candidate, true);
    }

    private int AttackIntelligenceClass(OfficerState person)
    {
        // The 2026 companion treats high effective intelligence independently of the base aptitude gap.
        int intelligence = Ability(person).Intelligence;
        int classification = intelligence > 80 ? 4 : 0;
        if ((long)person.BaseAbilities.Intelligence - person.BaseAbilities.War < 8) return classification;
        if (intelligence >= 70) classification |= 1;
        if (TacticAvailability.ForOfficer(person, Force, World.Treasures, Treasures).Keys
            .Any(id => rules.Tactics.TryGetValue(id, out var tactic) && tactic.Effect == TacticEffect.CounterConfusion))
            classification |= 2;
        return classification;
    }

    private bool IsSiegeBreakerFormation(int formationId) => Policy.Formations.Any(p => p.Value == formationId &&
        p.Key is OriginalAiFormationRole.Catapult or OriginalAiFormationRole.Ram or OriginalAiFormationRole.Elephant);

    private bool HasSiegeBreakerFormation() => Policy.Formations.Keys.Any(role =>
        role is OriginalAiFormationRole.Catapult or OriginalAiFormationRole.Ram or OriginalAiFormationRole.Elephant);

    private bool HasBreakerFormation(OriginalAiFormationRole role) => Policy.Formations.ContainsKey(role);

    /// <summary>
    /// R1.24：器械编制名额。高耐久目标（城防 ≥150）且冲车、发石两种阵形都可用时给 2 个，
    /// 其余情况 1 个；一个器械阵形都没有时 0。
    /// </summary>
    private const int BreakerDoubleSlotDurability = 150;

    /// <summary>R1.24：器械主将的智力/统率下限。器械破墙与智力无关，但队被混乱、伪报就整体停摆。</summary>
    private const int BreakerIntelligenceFloor = 60;
    private const int BreakerLeadershipFloor = 60;

    private int BreakerReserve(SettlementState target)
    {
        if (!NeedsSiegeBreaker(target) || !HasSiegeBreakerFormation()) return 0;
        return target.Durability >= BreakerDoubleSlotDurability &&
            HasBreakerFormation(OriginalAiFormationRole.Ram) &&
            HasBreakerFormation(OriginalAiFormationRole.Catapult) ? 2 : 1;
    }

    /// <summary>
    /// R1.24：器械分工。破墙看“对墙系数”和工程熟练，冲车 40 是发石 20 的两倍，
    /// 所以高耐久目标（城防 ≥150）冲车优先；耐久不高的场合让发石上，
    /// 因为它能远程打守军（对守军 20 vs 冲车 10）、不必贴身。
    /// </summary>
    private bool BreakerPrefersRam(SettlementState target) => target.Durability >= BreakerDoubleSlotDurability;

    private int CountSiegeBreakers(IEnumerable<PreparedDeployment> plans) =>
        plans.Count(p => IsSiegeBreakerFormation(p.Command.FormationId));

    private bool NeedsSiegeBreaker(SettlementState target) =>
        !target.IsDormant && target.Durability >= 100 && (target.Kind == SettlementKind.City ||
            target.Kind == SettlementKind.Facility && Fortified(target));

    private bool HasSiegeBreaker(IEnumerable<PreparedDeployment> plans, SettlementState target) =>
        plans.Any(p => IsSiegeBreakerFormation(p.Command.FormationId)) ||
        World.Units.Any(u => Active(u) && u.OwnerId == Owner && u.FormationId is int formation &&
            IsSiegeBreakerFormation(formation) &&
            ProjectedOrder(u) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int id } && id == target.Id);

    /// <summary>
    /// R1.4：给建筑目标补一个“不占战斗队名额”的强制破墙位。优先发石，其次冲车；
    /// 只有该来源还有 12,000 以上可用兵、且武将未被本波其他队预留时才加。
    /// </summary>
    /// <summary>
    /// R1.7：冲车/发石默认由一名合格主将带队，不再为了凑两人而塞副将。
    /// 15/16/17 是阵形编组技术，不是可装备兵法，因此不能写进 Tactics；
    /// 只有“17/16 携带者统率偏低，而另一名高统率副将能实际接管主将”时才补第二人。
    /// </summary>
    /// <summary>
    /// R1.25：攻城军师队（计略队）。命中只看智力差
    /// 100 + 6*(EA(我智)-EA(守智)-5)/5，与兵力无关，所以这队只带 8,000 兵、单人成队：
    /// 混乱让守军停摆约 8 天、攻心每次抽走 3,000 兵、怒骂每次掉 11 士气
    /// （城池士气归零直接破城）、妖术/幻术对 12 万守军单次可打掉近 1.8 万。
    /// 触发条件：守军 ≥2 万；守军 ≥9 万时给两个名额。陷阱侦察/设伏是野战的，不装。
    /// </summary>
    private static readonly TacticEffect[] StaffTactics =
        [TacticEffect.Confusion, TacticEffect.Defection, TacticEffect.Taunt, TacticEffect.Illusion, TacticEffect.Sorcery];

    private const int StaffIntelligenceFloor = 85;
    private const uint StaffSoldiers = 8000;
    // R1.26：随队军师副将的智力门槛。计略命中与兵力无关，所以这类副将不占兵力，只占队伍槽位。
    // R1.28：随队计略副将门槛 80→75，让钟繇(77)、荀勗(78)、陈矫(78) 这类高智文官也能进城防队挂混乱/攻心。
    private const int StaffDeputyIntelligenceFloor = 75;

    private TacticRule? StaffTactic(OfficerState person) => Tactics(person)
        .Where(t => StaffTactics.Contains(t.Effect))
        .OrderByDescending(t => t.Power).ThenBy(t => t.Id).FirstOrDefault();

    private int StaffSlots(SettlementState target) =>
        target.Soldiers < 20000 || target.Durability < 100 ? 0 : target.Soldiers >= 90000 ? 2 : 1;

    private HashSet<int> StaffHandIds(SettlementState[] sources, DeploymentPlan batch, SettlementState target,
        long committed)
    {
        var picked = new HashSet<int>();
        int slots = StaffSlots(target);
        if (slots <= 0) return picked;
        // R1.26：只有余兵真的养得起一支军师队（8,000）外加器械位（10,000）时，才预先扣人。
        // 否则郭嘉这种人会被"预留"住、军师队又因为没兵出不来，等于白关在城里——
        // 不如放他去当某支物理队的随队军师，白拿一张混乱。
        long spare = sources.Sum(s => (long)s.Soldiers - OffensiveReserve(s, target)) - committed;
        if (spare < StaffSoldiers + 10000) return picked;
        foreach (var source in sources.OrderByDescending(s => s.Soldiers))
        {
            // 君主与军师不编进军师队：一个不能轻易上阵，一个是势力的计略中枢。
            var pool = Commanders(People(source.Id).Where(p => !batch.IsOfficerReserved(p.Id) &&
                    // R1.26：军师本人可以出阵当军师队主将；君主仍然不编进攻城队。
                    !picked.Contains(p.Id) && p.Id != Force.LeaderId &&
                    Ability(p).Intelligence >= StaffIntelligenceFloor && StaffTactic(p) is not null))
                .OrderByDescending(p => Ability(p).Intelligence).ThenBy(p => p.Id);
            foreach (var person in pool)
            {
                if (picked.Count >= slots) break;
                picked.Add(person.Id);
            }
        }
        return picked;
    }

    private bool AddStaffTeams(List<PreparedDeployment> plans, SettlementState[] sources, SettlementState target,
        DeploymentPlan batch, Action<int> onBlocked)
    {
        int slots = StaffSlots(target);
        int added = 0;
        while (added < slots)
        {
            bool placed = false;
            foreach (var source in sources.OrderByDescending(s => s.Soldiers))
            {
                long committed = plans.Where(p => p.Command.SettlementId == source.Id)
                    .Sum(p => (long)p.Command.Soldiers);
                long available = source.Soldiers - OffensiveReserve(source, target) - committed;
                if (available < StaffSoldiers) continue;
                var person = Commanders(People(source.Id).Where(p => !batch.IsOfficerReserved(p.Id) &&
                        Ability(p).Intelligence >= StaffIntelligenceFloor && StaffTactic(p) is not null &&
                        !staffDeputyIds.Contains(p.Id) &&
                        !plans.Any(q => q.Command.OfficerIds.Contains(p.Id))))
                    .OrderByDescending(p => Ability(p).Intelligence).ThenBy(p => p.Id).FirstOrDefault();
                if (person is null) continue;
                if (StaffTactic(person) is not { } tactic) continue;
                forcedTactics[person.Id] = tactic.Id;
                var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
                var command = Deployment(source, [person], StaffSoldiers, order, target, null, false,
                    forceDefense: true, forceStaff: true);
                if (command is null) continue;
                var screened = ScreenAssaultRoute(batch, command, source, target, useApprovedCompanionRules,
                    advanceThroughVacantOutposts: true, onBlocked);
                if (screened is null) continue;
                if (batch.TryPrepare(screened, out var prepared) != CommandRejection.None) continue;
                plans.Add(prepared!);
                added++; placed = true;
                break;
            }
            if (!placed) break;
        }
        return added > 0;
    }

    private OfficerState[][] BreakerRosters(SettlementState source, DeploymentPlan batch, bool preferRam)
    {
        var free = Commanders(People(source.Id).Where(p => !batch.IsOfficerReserved(p.Id))).ToArray();
        int SiegeTactic(OfficerState person) =>
            TacticAvailability.ForOfficer(person, Force, World.Treasures, Treasures).Keys
                .Where(id => id is 15 or 16 or 17).DefaultIfEmpty(0).Max();
        // R1.24：会弓弩/弓骑、熟练度够得上远程主将或连锁位的人，尽量留给远程队。
        // 器械只看阵形系数和工程熟练，远程熟练在这里一分不值，把人抽走反而两头都弱。
        bool RangedAsset(OfficerState person) =>
            CanLeadAssaultRanged(person, 3) || CanLeadAssaultRanged(person, 2) ||
            CanChainMountedBow(person) || CanLeadMountedBowGrowth(person);
        var pool = free.Where(p => SiegeTactic(p) > 0).ToArray();
        if (pool.Length == 0) return [];
        // R1.24：器械主将智力要高（被混乱/伪报就全队停摆），统率不能太低（至少不是零战力）。
        var qualified = pool.Where(p => !RangedAsset(p) &&
                Ability(p).Intelligence >= BreakerIntelligenceFloor &&
                Ability(p).Leadership >= BreakerLeadershipFloor).ToArray();
        if (qualified.Length == 0) qualified = pool.Where(p => !RangedAsset(p)).ToArray();
        if (qualified.Length == 0) qualified = pool;
        int Want(OfficerState person) => SiegeTactic(person) == (preferRam ? 16 : 17) ? 1 : 0;
        var capable = qualified
            .OrderByDescending(Want)
            .ThenByDescending(p => Ability(p).Intelligence)
            .ThenByDescending(p => Ability(p).Leadership)
            .ThenByDescending(Capacity)
            .ThenBy(p => p.Id).ToArray();
        var rosters = new List<OfficerState[]>();
        foreach (var leader in capable)
        {
            // 单将已经能同时满足“编组资格 + 主将质量”时，不再加副将。
            // 例外：主将统率偏低，另找一名明显更高统率的人实际接管主将，
            // 由原主将保留 17/16 提供阵形资格；此人同样不能是远程队的主力。
            // R1.24：器械队一律单将。统率对破墙只有几个百分点（1 万兵 统 80→100 约 +5%），
            // 而会冲车/发石的人往往同时是会打仗的人——把他当器械副将拖走，等于拿一个战斗队
            // 换 5% 的破墙速度。R1.7 的“低统率主将+高统率副将接管”因此取消。
            rosters.Add([leader]);
        }
        return rosters.ToArray();
    }

    private bool AddSiegeBreaker(List<PreparedDeployment> plans, SettlementState[] sources, SettlementState target,
        DeploymentPlan batch, Action<int> onBlocked, bool preferRam)
    {
        if (Environment.GetEnvironmentVariable("SAN9_DEBUG") is not null)
            Console.WriteLine($"DBG add-breaker enter plans={plans.Count} limit={limit} attempts={attempts} ram={preferRam}");
        if (plans.Count == 0 || limit - attempts <= plans.Count) return false;
        foreach (var source in sources.OrderByDescending(s => s.Soldiers))
        {
            long committed = plans.Where(p => p.Command.SettlementId == source.Id)
                .Sum(p => (long)p.Command.Soldiers);
            long available = source.Soldiers - OffensiveReserve(source, target) - committed;
            if (available < 8000) continue;
            // R1.24：候选按“智力 → 统率”排好后逐个试，第一人凑不出可用阵形
            // （只会 17 却被要求冲车、兵力不足单队最低值等）就换下一个，不整支放弃。
            var rosters = BreakerRosters(source, batch, preferRam);
            if (Environment.GetEnvironmentVariable("SAN9_DEBUG") is not null)
                Console.WriteLine($"DBG breaker-rosters source={source.Id} n={rosters.Length} ram={preferRam}");
            foreach (var people in rosters)
            {
                uint soldiers = (uint)Math.Min(available, Math.Min(15000L, Capacity(people[0])));
                uint breakerMinimum = (uint)Math.Min(12000u, Capacity(people[0]));
                if (soldiers < breakerMinimum) continue;
                var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
                var command = Deployment(source, people, soldiers, order, target, null, false,
                    forceBreaker: true, breakerPrefersRam: preferRam);
                if (Environment.GetEnvironmentVariable("SAN9_DEBUG") is not null)
                    Console.WriteLine($"DBG breaker-command people=[{string.Join(",", people.Select(p => p.Id))}] command={(command is null ? "null" : $"f={command.FormationId}")}");
                if (command is null) continue;
                var screened = ScreenAssaultRoute(batch, command, source, target, useApprovedCompanionRules,
                    advanceThroughVacantOutposts: true, onBlocked);
                if (screened is null) continue;
                if (batch.TryPrepare(screened, out var prepared) != CommandRejection.None) continue;
                plans.Add(prepared!);
                return true;
            }
        }
        return false;
    }

    private OfficerState[] BestRosterPair(IEnumerable<OfficerState> source, int? preferredCategory)
    {
        var pool = source.ToArray();
        foreach (var leader in pool.OrderByDescending(p => Ability(p).Leadership).ThenBy(p => p.Id))
        {
            int? category = preferredCategory is int wanted && CanLeadCategory(leader, wanted)
                ? wanted : BestMartialCategory(leader);
            if (category is not int chosen || !CanLeadCategory(leader, chosen)) continue;
            var specialist = pool.Where(p => p.Id != leader.Id && CanShareBonus(p, chosen))
                .OrderByDescending(p => PartnerScore(p, leader, chosen)).ThenByDescending(p => Ability(p).War)
                .ThenBy(p => p.Id).FirstOrDefault();
            var eligible = specialist ?? pool.Where(p => p.Id != leader.Id && CanLeadCategory(p, chosen))
                .OrderByDescending(p => PartnerScore(p, leader, chosen)).ThenByDescending(p => Ability(p).War)
                .ThenBy(p => p.Id).FirstOrDefault();
            if (eligible is null) continue;
            selectedCategories[leader.Id] = chosen;
            return [leader, eligible];
        }
        return [];
    }

    private OfficerState[] AssaultRoster(SettlementState source, DeploymentPlan batch, int teams, SettlementState target,
        int rosterSize = 2)
    {
        // R1.24：器械位预留的人不参加主力队挑选（预留只在需要器械位时生效）。
        var officers = Commanders(People(source.Id).Where(p => !batch.IsOfficerReserved(p.Id) &&
            !siegeHandIds.Contains(p.Id) && !staffIds.Contains(p.Id)));
        if (officers.Length == 0) return [];
        if (officers.Length == 1)
        {
            if (BestMartialCategory(officers[0]) is int onlyCategory)
                selectedCategories[officers[0].Id] = onlyCategory;
            return [officers[0]];
        }
        // R1.0：优先保证每队至少两人，队数不足时宁愿少出一队，不做单人主力队。
        int ceiling = Math.Max(1, officers.Length / Math.Max(1, teams));
        if (ceiling < 2) return [];
        var threat = AssessIntel(target);
        // R1.5：攻城默认 3 人同系队，优先单队质量；只有武将池不足以凑出目标队数，
        // 或冲车/发石破墙队时，才用 2 人。普通野战仍保持 2 人队铺战线。
        int slots = rosterSize >= 4 && FrenzyLevel >= 2 &&
            target.Kind is SettlementKind.City or SettlementKind.Facility && officers.Length >= 4 ? 4
            : rosterSize >= 3 && target.Kind is SettlementKind.City or SettlementKind.Facility && officers.Length >= 3 ? 3 : 2;
        slots = Math.Min(slots, ceiling);
        if (slots < 2) return [];

        // R1.4：攻城目标所有队都先试远程兵科；只有远程池耗尽/不合格时才退回近战。
        bool preferRanged = target.Kind is SettlementKind.City or SettlementKind.Facility;
        // R1.8：父子/近亲且相性接近的两名武将优先组成关系队。
        // 典型例子：46x/48x 这一对父子，放在同一锥行队里可把连锁从“相性差 16”的
        // 37% 提升到父子关系 + 同相性的约 95%。第三人不硬塞，避免破坏这条连锁。
        if (preferRanged && FindBondPair(officers, target) is { } bond)
        {
            selectedCategories[bond.Leader.Id] = bond.Category;
            selectedCategories[bond.Partner.Id] = bond.Category;
            bondedOfficers.Add(bond.Leader.Id);
            bondedOfficers.Add(bond.Partner.Id);
            return [bond.Leader, bond.Partner];
        }
        var commander = AssaultCommander(officers, target, preferRanged, teams);
        if (commander is null)
        {
            // R1.24：近战护卫配额已经用满，不再为了凑队数硬塞一支步兵出去。
            if (MeleeEscortFull(target)) return [];
            // R1.25：兜底也不能拿远程主将当近战队主将。
            commander = officers.FirstOrDefault(p => !preferRanged || !RangedLeader(p));
            if (commander is null) return [];
            if (BestMartialCategory(commander) is int fallbackCategory)
                selectedCategories[commander.Id] = fallbackCategory;
        }
        int? commanderCategory = RosterCategory([commander]);
        // R1.3：先给本队选主将，再把本批其余主将席位留出来；优先留不同兵科的人，
        // 避免同系搭档被下一队的主将席位抢走，也避免一队吃掉所有高官职将。
        var reservedCommanders = new[] { commander }.Concat(officers.Where(p => p.Id != commander.Id)
            .OrderByDescending(p => BestMartialCategory(p) != commanderCategory)
            .ThenByDescending(p => Ability(p).Leadership).ThenBy(p => p.Id)
            .Take(Math.Max(0, teams - 1))).ToArray();
        var deputies = officers.Where(p => !reservedCommanders.Any(r => r.Id == p.Id)).ToList();
        if (commander.Status == OfficerStatus.Ruler && deputies.FirstOrDefault() is { } alternate &&
            (long)Ability(alternate).Leadership > Ability(commander).Leadership + 10L)
        {
            commander = alternate;
            deputies.Remove(alternate);
            if (BestMartialCategory(commander) is int alternateCategory)
                selectedCategories[commander.Id] = alternateCategory;
        }

        // R1.0：同系配对优先于单纯亲密度；有智力威胁时才占一个军师槽。
        int? category = RosterCategory([commander]);
        // R1.6：3 人队必须由 3 名真正达到该系 90% 熟练的人组成；只有 1 名合格搭档时
        // 只编 2 人队，不用 75% 双系或 100 熟练的凑数将把槽位填满。
        if (category is int chosenCategory && preferRanged)
        {
            int qualifiedPartners = officers.Count(p => p.Id != commander.Id &&
                (IsRangedAssaultCategory(chosenCategory) ? CanJoinAssaultRanged(p, chosenCategory) : CanShareBonus(p, chosenCategory)));
            slots = Math.Min(slots, 1 + Math.Min(slots - 1, qualifiedPartners));
        }
        // R1.23：弓骑池够开第二队时，主力队主动让出一个副将位。3 人满编的连锁收益固然高，
        // 但如果池子里还有 3 个会弓骑的人（其中至少 1 个够 150 熟练能带队），把他们留在
        // 后面组成第二支锥行队，比塞进主力队当第三号位更划算——他们需要上阵才会成长。
        if (category == 2 && slots >= 3 && teams >= 2)
        {
            var chain = officers.Where(p => p.Id != commander.Id && CanChainMountedBow(p)).ToArray();
            bool canLeadNext = chain.Any(p => CanLeadAssaultRanged(p, 2) || CanLeadMountedBowGrowth(p));
            // 只在弓骑池“刚好够两队”时拆分（如刘备 4 人：赵云+赵广 / 赵统+关索）；
            // 池子较深时仍保持 3 人满编，靠队数配额容纳更多弓骑队，不去抢弩队的编制。
            if (chain.Length is >= 3 and <= 4 && canLeadNext) slots = 2;
        }

        // R1.22：弓骑保留制。弓骑是"越打越强"的兵科——熟练度只靠装备弓骑兵法、随队每日交战成长
        // （已掌握系 ×3）。若放任骑队/井阑把会弓骑的人当副将吃掉，这些人一辈子练的是突击/连射，
        // 弓骑熟练永远停在 100，下一场更不会被选进弓骑队，形成死循环。所以只要本批还有弓骑主将、
        // 手上又够 3 个能连锁的人，非弓骑队就不得抽走他们，留给后面的锥行弓骑队。
        // R1.25：近战队的副将也不收远程主将——宁可这队少一人或不出。
        if (preferRanged && category is int meleeCategory && meleeCategory <= 1)
            deputies = deputies.Where(p => !RangedLeader(p)).ToList();
        bool holdMountedBow = category != 2 && teams >= 2 &&
            officers.Any(p => p.Id != commander.Id && CanLeadAssaultRanged(p, 2)) &&
            officers.Count(p => p.Id != commander.Id && CanChainMountedBow(p)) >= 3;
        if (holdMountedBow) deputies = deputies.Where(p => !CanChainMountedBow(p)).ToList();
        // R1.25：近战队不抽远程主力当副将（双修除外），把弩将/弓骑将留给他们自己的队。
        if (preferRanged && category <= 1) deputies = deputies.Where(SiegeMeleeAllowed).ToList();
        var ranked = deputies.OrderByDescending(p => PartnerScore(p, commander, category))
            .ThenByDescending(p => Ability(p).War).ThenBy(p => p.Id).ToArray();
        var roster = new List<OfficerState> { commander };
        // R1.6：攻城远程队不再插入军师槽；第三个槽优先留给真正的同系远程输出。
        OfficerState? strategist = !preferRanged && threat.NeedsAnchor && slots >= 3
            ? ranked.Where(p => IsStrategistFor(p, threat))
                .OrderByDescending(p => StrategistScore(p, commander, threat))
                .ThenByDescending(p => Ability(p).Intelligence).ThenBy(p => p.Id).FirstOrDefault()
            : null;
        if (strategist is not null && roster.Count < slots)
        {
            roster.Add(strategist);
            strategistOfficers.Add(strategist.Id);
            if (CounterTactic(strategist, threat) is int counter) forcedTactics[strategist.Id] = counter;
        }
        if (roster.Count < slots)
        {
            // R1.4：副将先找真正的单系专精；没有专精时，才接受“达到 75% 的同系”双系武将。
            // 这样 468 这类双系将不会被 326 的步兵队优先吃掉，能留给自己的主将位。
            // R1.16：攻城远程队按远程熟练度绝对值配副将，不再要求“达到最高系 90%”，
            // 否则 弓骑 600 / 骑兵 900 的武将永远凑不出远程队。
            bool Same(OfficerState p) => category is int wanted &&
                (IsRangedAssaultCategory(wanted) ? CanJoinAssaultRanged(p, wanted) : CanShareBonus(p, wanted));
            var specialists = ranked.Where(p => (strategist is null || p.Id != strategist.Id) &&
                (category is not int || Same(p))).ToArray();
            var eligible = ranked.Where(p => (strategist is null || p.Id != strategist.Id) &&
                (category is not int wanted || CanLeadCategory(p, wanted))).ToArray();
            // R1.6：攻城远程队只接受 90% 同系副将；没有就保持 2 人，不用双系凑数。
            var same = preferRanged ? specialists : specialists.Length > 0 ? specialists : eligible;
            if (category is not int)
                same = ranked.Where(p => strategist is null || p.Id != strategist.Id).ToArray();
            roster.AddRange(same.Take(slots - roster.Count));
        }
        if (commander is null) return [];
        if (roster.Count < 2 || Harmonize(roster.ToArray()).Length < 2)
        {
            // R1.4：主将凑不出同系搭档时，不要硬塞一个会被 Harmonize 剔掉的异系副将。
            // 改从“主将 + 尚未被其他队预留的武将”里重新找一对真正同系的 2 人队。
            int commanderId = commander!.Id;
            var available = officers.Where(p => p.Id == commanderId ||
                !reservedCommanders.Any(r => r.Id == p.Id)).ToArray();
            var pair = BestRosterPair(available, category);
            if (pair.Length >= 2) return pair;
            return [];
        }
        var result = Harmonize(roster.ToArray());
        // R1.26：物理队（鱼鳞/箕形/井阑，以及非军师带队的锥行）在空余槽位挂一名"随队军师"。
        // 计略命中只看智力差、与兵力无关，所以一名智 80+ 的随队军师等于白送这队一张
        // 混乱/攻心/辱骂的牌，不需要额外兵力，也不动守备储备。
        // 军师本人不进锥行前锋：被俘会直接把势力的 AdviserId 清空（BattleAftermath）。
        if (preferRanged && result.Length is >= 2 and < 4 && category is int armedCategory)
        {
            // 锥行是冲锋阵，军师本人与低武智将都不进，被击溃就等于把计略中枢押上去。
            // 鱼鳞/箕形/井阑算"站得住的阵"，其余（锥行/鹤翼这类冲锋阵）不放军师本人：
            // 阵形最终由 Deployment 按兵科偏好决定，所以这里不能只看编队兵科。
            var deputy = StaffDeputy(officers.Where(p => !batch.IsOfficerReserved(p.Id)), result,
                charging: armedCategory is not (0 or 5 or 8));
            if (deputy is not null)
            {
                staffDeputyIds.Add(deputy.Id);
                return [.. result, deputy];
            }
        }
        return result;
    }

    private OfficerState[] AttackPeople(int home, bool request, bool construction = false)
    {
        var ordered = Commanders(People(home));
        if (ordered.Length < 2) return [];
        var selected = new List<OfficerState> { ordered[0] };
        // 请求支援同样按 R1.0 的“至少两人一队”出征；否则只有 2 名武将的城
        // 会因为编不出 1 人队而一兵不发（旧版能派 1 将 + 1 副将）。
        int slots = request ? Math.Min(2, ordered.Length) : Math.Min(5, 1 + (ordered.Length - 1) / 2);
        var candidates = ordered.Skip(1).ToList();
        if (slots >= 2)
            selected.Add(candidates.OrderByDescending(p => Ability(p).War).First());
        if (!request && slots >= 3)
        {
            var remaining = candidates.Except(selected);
            if (construction)
                selected.Add(remaining.OrderByDescending(p => Ability(p).Intelligence).First());
            else if (!selected.Any(p => AttackIntelligenceClass(p) >= 2))
            {
                var specialist = remaining.Select(p => (Person: p, Classification: AttackIntelligenceClass(p)))
                    .Where(candidate => candidate.Classification != 0)
                    .OrderByDescending(candidate => candidate.Classification >= 2)
                    .ThenByDescending(candidate => Ability(candidate.Person).Intelligence)
                    .Select(candidate => candidate.Person).FirstOrDefault();
                if (specialist is not null) selected.Add(specialist);
            }
        }
        foreach (var p in candidates.Except(selected.ToArray()).OrderBy(p => PersonnelRulebook.AffinityDistance(p, ordered[0])))
        {
            if (selected.Count >= slots) break;
            if (random.Percent(request ? Ability(p).War + Ability(p).Leadership : Math.Max(0, 100 - PersonnelRulebook.AffinityDistance(p, ordered[0])))) selected.Add(p);
        }
        return selected.ToArray();
    }

    private void Construct(int city, MushuAiGroup group, int targetRegion, bool outpost = false)
    {
        if (!More || rules.ConstructionFormations is not { } fixedPair) return;
        var source = WorkSources.Where(s => City(s.Id) == city && s.Morale >= AttackMoraleFloor && People(s.Id).Length >= 2)
            .OrderByDescending(s => s.Soldiers).FirstOrDefault();
        if (source is null) return;
        var people = AttackPeople(source.Id, false, construction: true);
        if (people.Length == 0) return;
        uint soldiers = (uint)Math.Max(0, Math.Min(source.Soldiers - Reserve(source), Capacity(people[0])));
        if (soldiers < MinimumAttack(source)) return;
        var region = content.UnbuiltPlaces.FirstOrDefault(p => p.Id == targetRegion &&
            !World.Settlements.Any(s => s.Id == p.Id && !s.IsDestroyed));
        if (region is null) return;
        // Preserve authored order when site scores tie; dictionary order is not a tie-breaker.
        var site = content.Military!.ConstructionSites.Where(s => s.RegionId == region.Id)
            .Select(s => (Site: s, Route: RouteFrom(source, fixedPair.LandFormationId, fixedPair.NavalFormationId,
                new(MilitaryOrderKind.Move, s.Position, null))))
            .Where(p => p.Route is not null)
            .OrderBy(p => p.Route!.CellCount + MapCoordinates.Distance(region.Position, p.Site.Position) / MapCoordinates.UnitsPerCell)
            .Select(p => p.Site).FirstOrDefault();
        if (site is null) return;
        var facilities = site.FacilityIds.Select(id => rules.Facilities[id]).Where(f => f.Buildable &&
            f.ConstructionCost <= Corps.Treasury.Money && (f.RequiredTacticId is not int required ||
                TacticAvailability.HasForMembers(required, people, Force, World.Treasures, Treasures))).ToArray();
        FacilityRule[] shape = [];
        if (group == MushuAiGroup.ReducedActivity && random.Percent(33))
        {
            if (site.PreferenceDirections.HasFlag(ConstructionDirection.Horizontal))
                shape = facilities.Where(f => f.Footprint.Width > f.Footprint.Height || f.Footprint == new Footprint(3, 3)).ToArray();
            else if (site.PreferenceDirections.HasFlag(ConstructionDirection.Vertical))
                shape = facilities.Where(f => f.Footprint.Height > f.Footprint.Width || f.Footprint == new Footprint(3, 3)).ToArray();
        }
        if (shape.Length == 0) shape = facilities.Where(f => Policy.OrdinaryFacilityIds.Contains(f.Id)).ToArray();
        // 远程跳板必须能驻人（城塞/营），否则建完就没法当出兵起点。
        if (outpost)
        {
            var hostable = shape.Where(f => f.CanHostPersons).ToArray();
            if (hostable.Length > 0) shape = hostable;
        }
        var top = (Corps.Treasury.Money <= 5000 ? shape.OrderBy(f => f.ConstructionCost) : shape.OrderByDescending(f => f.ConstructionCost)).Take(3).ToArray();
        if (top.Length == 0) return;
        var facility = top[random.Next(top.Length)];
        var command = Command((id, owner, sequence) => new ConstructFacilityCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), Math.Min(soldiers, rules.Formations[fixedPair.LandFormationId].SoldierCapacity),
            region.Id, facility.Id, site.Position) { Policies = Policies() });
        Send(Legal(command) ? command : null);
    }
}
