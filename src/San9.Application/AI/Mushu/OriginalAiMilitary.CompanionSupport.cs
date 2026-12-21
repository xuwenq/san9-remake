using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    private const long PrepositionPercent = 100;

    private long ArrivalCapacity(SettlementState place) =>
        Math.Max(0, (long)place.SoldierCapacity - place.Soldiers - place.Wounded -
            World.Units.Where(u => u.OwnerId == Owner && Active(u) && u.EffectiveOrder is
                { Kind: MilitaryOrderKind.Return or MilitaryOrderKind.Transport, SettlementId: int id } && id == place.Id)
                .Sum(u => (long)u.Soldiers + u.Wounded));

    private bool CompanionTransportRoute(Route route, int destination)
    {
        if (route.Obstacle || route.HostileBuilding) return false;
        var nearby = World.Settlements.Where(p => p.Id != destination && !p.IsDormant && !p.IsDestroyed &&
                p.Facility?.BuilderUnitId is null && rules.TryPlace(p, out _) &&
                (Opponent(p.OwnerId) || rules.TryPlace(p, out var place) && place.FacilityTypeId is int type &&
                    Policy.RouteObstacleFacilityIds.Contains(type)))
            .Select(p => (Area: rules.SettlementArea(p), Range: rules.Place(p).FacilityTypeId is int type &&
                Policy.RouteObstacleFacilityIds.Contains(type) ? 1 : 3)).ToArray();
        return !route.Cells.Any(cell => nearby.Any(p => p.Area.IntersectsExpanded(
            new(MapCoordinates.Center(cell), new(1, 1)), p.Range * MapCoordinates.UnitsPerCell)));
    }

    private readonly record struct TransportBalance(long Surplus, bool Frontier, bool FacesVacantCity);

    private Dictionary<int, TransportBalance> CompanionTransportBudgets(SettlementState[] receivers)
    {
        var allPlaces = World.Settlements.Where(p => !p.IsDestroyed && !p.IsDormant && p.CanHostPersons &&
            p.Facility?.BuilderUnitId is null && rules.TryPlace(p, out _)).ToDictionary(p => p.Id);
        var projected = receivers.ToDictionary(p => p.Id, p => (long)p.Soldiers + p.Wounded / 2);
        var risks = prepositionRisks ??= ForecastFrontier(PrepositionHorizon);
        foreach (var unit in World.Units.Where(u => u.OwnerId == Owner && FieldUnit(u) && u.EffectiveOrder is not null))
        {
            if (unit.EffectiveOrder is { Kind: MilitaryOrderKind.Transport, SettlementId: int destination })
            {
                if (projected.ContainsKey(destination)) projected[destination] += (long)unit.Soldiers + unit.Wounded;
                continue;
            }
            if (unit.EffectiveOrder is { Kind: MilitaryOrderKind.Construct, Construction: { } construction } &&
                Policy.OrdinaryFacilityIds.Contains(construction.FacilityTypeId)) continue;
            int? place = rules.RegionAt(unit.Position);
            if (place is int id && projected.ContainsKey(id)) projected[id] += ((long)unit.Soldiers + unit.Wounded) / 2;
        }

        var balances = new Dictionary<int, TransportBalance>(receivers.Length);
        foreach (var place in receivers)
        {
            var neighbors = Geography.Neighbors(place.Id).Where(p => p.OwnerId != Owner && allPlaces.ContainsKey(p.Id))
                .Select(p => allPlaces[p.Id]).ToArray();
            bool vacancy = neighbors.Any(p => p.Kind == SettlementKind.City && p.OwnerId is null);
            bool frontier = neighbors.Length != 0;
            long reserve = place.Kind == SettlementKind.City ? 10000 : 1;
            long enemyReserve = 0;
            foreach (var enemy in neighbors.Where(p => Opponent(p.OwnerId) && p.Soldiers >= 5000))
            {
                long distance = MapCoordinates.Distance(rules.Place(place).Position, rules.Place(enemy).Position);
                enemyReserve += enemy.Soldiers * Math.Max(0L, 90 - Math.Max(20, distance)) / 60;
            }
            if (enemyReserve > 0)
                reserve = (place.Kind == SettlementKind.City || Fortified(place) ? 10000 : 5000) + enemyReserve;
            else if (vacancy)
                reserve = 20000;
            reserve = Math.Min(reserve, 15L * place.SoldierCapacity / 16);
            // R1.42：前沿前置。按 20 天威胁预测（已在路上的敌军 × 2/3、邻国出兵潜力 / 2，并已扣掉路上援军）
            // 算这块前沿该驻多少兵；眼下还没开打也先把兵送过去，而不是等挨打再救。
            if (risks.TryGetValue(place.Id, out var risk) && risk.Required > 0)
                reserve = Math.Max(reserve, Math.Min(risk.Required * PrepositionPercent / 100,
                    3L * place.SoldierCapacity / 4));
            // R1.55：港口封顶放在最后一道，前置屯兵也压不过它。港口不是兵营：
            // 守备钉在 6000 + 邻敌威胁/4、最多 2 万、不超过属城一半，超出部分当盈余运走。
            if (IsHarbor(place))
                reserve = Math.Min(reserve, HarborGarrisonCeiling(place, enemyReserve));
            long balance = projected[place.Id] - reserve;
            if (balance > 0) balance = Math.Max(0, place.Soldiers - reserve);
            balances.Add(place.Id, new(balance, frontier, vacancy));
        }
        return balances;
    }

    /// <summary>
    /// R1.55：港口驻军上限。守备底数 + 邻敌威胁的四分之一，封顶 2 万，且不超过属城兵力的一半。
    /// </summary>
    private long HarborGarrisonCeiling(SettlementState port, long enemyReserve)
    {
        long ceiling = Math.Min(20000, 6000 + Math.Max(0, enemyReserve) / 4);
        var home = World.Settlements.FirstOrDefault(s => s.Id == City(port.Id) && s.Kind == SettlementKind.City);
        if (home is not null) ceiling = Math.Min(ceiling, Math.Max(6000L, home.Soldiers / 2));
        return Math.Max(4000, ceiling);
    }

    internal static long CompanionTransportAmount(long surplus, long deficit) =>
        surplus <= 10000 ? surplus : Math.Min(surplus, Math.Max(10000, deficit));

    private void CompanionTransport(SettlementState[] receivers, IReadOnlyDictionary<int, TransportBalance> balances,
        IReadOnlyDictionary<int, long> capacity, bool crossCorps)
    {
        if (rules.TransportFormations is not { } transport) return;
        var targets = receivers.Where(p => (crossCorps || Direct(p)) && balances[p.Id].Surplus < -5000 && capacity[p.Id] > 0)
            .OrderBy(p => balances[p.Id].Surplus).ToList();
        if (targets.Count == 0) return;
        var sources = WorkSources.Where(s => balances.TryGetValue(s.Id, out var balance) && balance.Surplus > 5888 &&
                s.ConfusionDaysRemaining == 0 && People(s.Id).Length > 0 && Pressure(s.Id).Sum(u => (long)u.Soldiers) < 8 * 1024)
            .OrderByDescending(s => balances[s.Id].Surplus + (!balances[s.Id].Frontier ? 1000000 :
                balances[s.Id].FacesVacantCity ? 0 : 500000))
            .ToArray();
        foreach (var source in sources)
        {
            if (!More || targets.Count == 0) break;
            var sourceBalance = balances[source.Id];
            var officer = People(source.Id).OrderBy(p =>
                Ability(p).War + Ability(p).Intelligence + Ability(p).Politics + Ability(p).Leadership).FirstOrDefault();
            if (officer is null) continue;
            foreach (var target in targets.OrderBy(p => (balances[p.Id].Surplus <= -6024 ? 0 : 2) +
                         (Near(source.Id, p.Id) ? 0 : 1)).ToArray())
            {
                long deficit = -balances[target.Id].Surplus;
                if (sourceBalance.FacesVacantCity && deficit < 6024) continue;
                long troops = CompanionTransportAmount(sourceBalance.Surplus, deficit);
                uint amount = (uint)Math.Min(Math.Min(capacity[target.Id], troops), Capacity(officer));
                if (amount == 0 || !TryCompanionTransfer(source, officer, target, amount, transport)) continue;
                targets.Remove(target);
                break;
            }
        }
    }

    private bool TryCompanionTransfer(SettlementState source, OfficerState person, SettlementState target, uint amount,
        FixedUnitFormations transport)
    {
        if (!More || amount == 0 || RouteFrom(source, transport.LandFormationId, transport.NavalFormationId,
            new(MilitaryOrderKind.Transport, null, target.Id), soldiers: amount) is not { } route ||
            !CompanionTransportRoute(route, target.Id)) return false;
        var command = Command((id, owner, sequence) => new TransportUnitCommand(id, owner, sequence,
            source.Id, [person.Id], amount, target.Id));
        return Legal(command) && Send(command);
    }

    private bool TryContinueCompanionRelay(bool crossCorps)
    {
        if (!RelayPlans.TryGetValue(Owner, out var plan) || rules.TransportFormations is not { } transport) return false;
        var city = WorkSources.FirstOrDefault(p => p.Id == plan.CityId);
        var target = World.Settlements.FirstOrDefault(p => p.Id == plan.TargetId && p.OwnerId == Owner &&
            !p.IsDestroyed && !p.IsDormant && p.Facility?.BuilderUnitId is null && (crossCorps || Direct(p)));
        if (target is null || plan.Expires.DayNumber < World.Clock.DayNumber)
        {
            RelayPlans = RelayPlans.Remove(Owner);
            return false;
        }
        long shortfall = PressureNear(target.Id, 20) - ReliefDefense(target);
        if (shortfall <= 0 || ArrivalCapacity(target) <= 0)
        {
            RelayPlans = RelayPlans.Remove(Owner);
            return false;
        }
        if (city is null || RouteFrom(city, transport.LandFormationId, transport.NavalFormationId,
            new(MilitaryOrderKind.Transport, null, target.Id)) is not { } route || route.Days > 20 ||
            !CompanionTransportRoute(route, target.Id)) return false;
        var actor = CommandersAt(city.Id).Skip(1).OrderByDescending(Capacity).FirstOrDefault();
        if (actor is null) return false;
        long available = (long)city.Soldiers - Math.Max(10000L, PressureNear(city.Id, 20));
        long amount = Math.Min(Math.Min(Math.Min(shortfall + 5000, ArrivalCapacity(target)), available), Capacity(actor));
        if (amount <= 0 || !TryCompanionTransfer(city, actor, target, (uint)amount, transport)) return false;
        RelayPlans = RelayPlans.Remove(Owner);
        return true;
    }

    private bool TryStartCompanionRelay(bool crossCorps)
    {
        if (!More || RelayPlans.ContainsKey(Owner) || Force.IsBarbarian ||
            rules.TransportFormations is not { } transport) return false;
        var cities = World.Settlements.Where(p => p.OwnerId == Owner && p.Kind == SettlementKind.City && p.CanHostPersons &&
            !p.IsDestroyed && !p.IsDormant && (crossCorps || Direct(p))).ToArray();
        foreach (var target in World.Settlements.Where(p => p.OwnerId == Owner && (crossCorps || Direct(p)) &&
            !p.IsDestroyed && !p.IsDormant && p.CanHostPersons && p.Facility?.BuilderUnitId is null))
        {
            long expected = ReliefDefense(target);
            long shortfall = PressureNear(target.Id, 20) - expected;
            if (shortfall <= 0 || shortfall > Math.Max(expected, 20000) * 11 / 16 || ArrivalCapacity(target) <= 0) continue;
            var deadline = Pressure(target.Id).Where(u => Opponent(u.OwnerId))
                .Select(u => PressureDays(u, target.Id) + SiegeWindow(target, u)).OfType<long>().DefaultIfEmpty(0).Min();
            var plans = from relay in cities
                where relay.Id != target.Id && Near(relay.Id, target.Id) && ArrivalCapacity(relay) > 0 &&
                    PressureNear(relay.Id, 20) <= ReliefDefense(relay) &&
                    World.Officers.Any(p => p.OwnerId == Owner && p.SettlementId == relay.Id && p.IsServing)
                let leg = RouteFrom(relay, transport.LandFormationId, transport.NavalFormationId,
                    new(MilitaryOrderKind.Transport, null, target.Id))
                where leg is not null && CompanionTransportRoute(leg, target.Id)
                from source in WorkSources
                where source.Id != target.Id && source.Id != relay.Id
                let actor = CommandersAt(source.Id).Skip(1).OrderByDescending(Capacity).FirstOrDefault()
                where actor is not null
                let first = RouteFrom(source, transport.LandFormationId, transport.NavalFormationId,
                    new(MilitaryOrderKind.Transport, null, relay.Id))
                where first is not null && CompanionTransportRoute(first, relay.Id) &&
                    (long)((first.Days + 9) / 10 * 10) + leg.Days < deadline
                let reserve = Math.Max(10000, PressureNear(source.Id, 20))
                let amount = Math.Min(Math.Min(Math.Min(shortfall + 5000, ArrivalCapacity(relay)),
                    (long)source.Soldiers - reserve), Capacity(actor))
                where amount > 0
                orderby ((first.Days + 9) / 10 * 10) + leg.Days, amount descending
                select (Relay: relay, Source: source, Actor: actor, Amount: (uint)amount);
            foreach (var candidate in plans)
            {
                if (!More) break;
                if (!TryCompanionTransfer(candidate.Source, candidate.Actor, candidate.Relay, candidate.Amount, transport)) continue;
                RelayPlans = RelayPlans.SetItem(Owner, new(target.Id, candidate.Relay.Id, World.Clock.Advance().Advance()));
                return true;
            }
        }
        return false;
    }
}
