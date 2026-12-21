using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

public enum OriginalAiWorkEnd { Permission, Calendar, NoCandidates, PreparationFailed, ReserveReached, AttemptsExhausted, ProbabilityFailed, AnalysisIncomplete }
public sealed record OriginalAiAttackForecast(int ForceId, int TargetId, int GarrisonId, string Kind,
    long GarrisonSoldiers, long PinnedSoldiers, long CountedSoldiers, int? EstimatedDays, bool Blocked,
    int? AttackerCrossingDay = null);
public sealed record OriginalAiWorkReport(int CorpsId, OriginalAiWork Work, OriginalAiWorkEnd End, int Attempts, int Submitted)
{
    public long InputRevision { get; init; }
    public long ElapsedTimestampTicks { get; init; }
    public long AllocatedBytes { get; init; }
    public int EmptyPlans { get; init; }
    public int Rejected { get; init; }
    public int PathQueries { get; init; }
    public long PathSearches { get; init; }
    public long PathExpanded { get; init; }
    public long PathEndpointExpanded { get; init; }
    public ImmutableArray<OriginalAiAttackForecast> AttackForecasts { get; init; } = [];
}
internal sealed record OriginalFoodTradePlan(FoodTradeDirection Direction, uint FoodAmount);

internal static class OriginalAiEconomy
{
    internal static OriginalFoodTradePlan? TradeAmount(OriginalDomesticInputs input, int rate, uint buyLimit, uint sellLimit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rate, 1);
        long money = input.Money, food = input.Food, cashReserve = input.SalaryDemand + 2000,
            foodReserve = 3 * input.RationDemand / 2 + 10000;
        long quantity;
        if (food < foodReserve && money > cashReserve)
        {
            quantity = Math.Min(rate * (money - cashReserve), buyLimit) / 500 * 500;
            if (quantity >= 3000 && (money - quantity / rate > cashReserve || food + quantity < foodReserve))
                return new(FoodTradeDirection.Buy, (uint)quantity);
        }
        else if (money < cashReserve && food > foodReserve)
        {
            quantity = Math.Min(food - foodReserve, sellLimit) / 500 * 500;
            if (quantity >= 3000 && (money + quantity / rate < cashReserve || food - quantity > foodReserve))
                return new(FoodTradeDirection.Sell, (uint)quantity);
        }
        if (food == 0 && money >= 100)
        {
            quantity = (long)((Int128)money * input.RationDemand / Math.Max(1, input.SalaryDemand + input.RationDemand / rate));
            quantity = Math.Min(quantity, buyLimit);
            if (quantity > 0) return new(FoodTradeDirection.Buy, (uint)quantity);
        }
        if (money == 0 && food >= 100)
        {
            quantity = (long)((Int128)input.SalaryDemand * food / Math.Max(1, input.SalaryDemand + input.RationDemand / rate));
            quantity = Math.Min(quantity, sellLimit);
            if (quantity > 0) return new(FoodTradeDirection.Sell, (uint)quantity);
        }
        return null;
    }

    internal static OriginalAiWorkReport Trade(int corpsId, int attempts, Func<OriginalDomesticInputs> capture,
        Func<WorldSnapshot> snapshot, Func<int, ImmutableArray<int>, FoodTradeDirection, FoodTradeQuote> quote,
        Func<int, ImmutableArray<int>, OriginalFoodTradePlan, bool> submit)
    {
        var initial = capture();
        var world = snapshot();
        var cities = world.Settlements.ToDictionary(s => s.Id);
        var sources = initial.Sites.Where(s => s.IsCity && cities[s.Settlement.Id].MerchantPresent && !cities[s.Settlement.Id].FoodTradeUsed &&
                !s.Settlement.OfficerIds.IsEmpty).OrderBy(s => s.HasExpandedFrontier).Select(s => s.Settlement.Id).ToArray();
        int used = 0, submitted = 0, empty = 0, rejected = 0;
        OriginalAiWorkReport Report(OriginalAiWorkEnd end) => new(corpsId, OriginalAiWork.Trade, end, used, submitted) { EmptyPlans = empty, Rejected = rejected };
        foreach (int id in sources)
        {
            if (used == attempts) return Report(OriginalAiWorkEnd.AttemptsExhausted);
            used++; // No trade and public refusal both consume this city and this attempt.
            var current = capture();
            var site = current.Sites.FirstOrDefault(s => s.Settlement.Id == id);
            if (site is null) { empty++; continue; }
            var people = site.Settlement.OfficerIds.Where(p => current.Abilities[p].Politics >= 35)
                .OrderByDescending(p => OriginalDomesticWork.Adjusted(current.Abilities[p], DomesticActivity.Commerce)).Take(5).ToImmutableArray();
            if (people.IsEmpty) { empty++; continue; }
            var buy = quote(id, people, FoodTradeDirection.Buy);
            var sell = quote(id, people, FoodTradeDirection.Sell);
            var plan = TradeAmount(current, snapshot().Simulation.FoodExchangeRate,
                buy.Available ? buy.MaximumFoodAmount : 0, sell.Available ? sell.MaximumFoodAmount : 0);
            if (plan is null) empty++;
            else if (submit(id, people, plan)) submitted++;
            else rejected++;
        }
        return Report(OriginalAiWorkEnd.NoCandidates);
    }

    internal static OriginalAiWorkReport Residual(int corpsId, bool barbarian, int attempts,
        Func<OriginalDomesticInputs> capture, Func<WorldSnapshot> snapshot,
        Func<DevelopmentCommand, bool> train, Func<int, int, bool> search,
        Func<int, DomesticSettlementObservation?> observe, MilitaryRulebook? military = null)
    {
        var sources = capture().Sites.Where(s => !s.Settlement.OfficerIds.IsEmpty).Select(s => s.Settlement.Id).ToArray();
        int used = 0, submitted = 0, empty = 0, rejected = 0;
        OriginalAiWorkReport Report(OriginalAiWorkEnd end) => new(corpsId, OriginalAiWork.Residual, end, used, submitted) { EmptyPlans = empty, Rejected = rejected };
        foreach (int source in sources)
        {
            if (used >= attempts) return Report(OriginalAiWorkEnd.AttemptsExhausted);
            var current = capture();
            var site = current.Sites.FirstOrDefault(s => s.Settlement.Id == source);
            if (site is null || site.Settlement.OfficerIds.IsEmpty)
                continue;
            var city = site.Settlement;
            bool canTrain = !city.UnavailableActivities.Contains(DomesticActivity.Train) && city.Soldiers > 0 && city.Morale < 100;
            var people = city.OfficerIds.OrderByDescending(id => current.Abilities[id].War).ToArray();
            int present = snapshot().Officers.Count(o => !o.IsDormant && o.OwnerId == current.ForceId && o.IsServing && o.UnitId is null && o.SettlementId == source);
            if (people.Length == present && !canTrain)
                people = people.OrderByDescending(id => OriginalDomesticWork.Adjusted(current.Abilities[id], DomesticActivity.Recruit)).Skip(1).ToArray();
            if (people.Length == 0)
                continue;
            // R1.37：不限制每旬出门人数（探索的随机事件不能砍），改成优先级排序——
            // 纯文官先出门；军队骨干（统/武≥85）与器械核心垫底，只有全城没人可派时才轮到他们。
            var taken = new System.Collections.Generic.HashSet<int>();
            while (true)
            {
                var rest = people.Where(id => !taken.Contains(id)).ToArray();
                if (rest.Length == 0) break;
                if (used >= attempts) return Report(OriginalAiWorkEnd.AttemptsExhausted);
                used++;
                var refreshed = observe(source);
                if (refreshed is not null && !refreshed.UnavailableActivities.Contains(DomesticActivity.Train) &&
                    refreshed.Soldiers > 0 && refreshed.Morale < 100)
                {
                    var crew = rest.Take(5).ToImmutableArray();
                    foreach (int id in crew) taken.Add(id);
                    if (train(new(current.ForceId, source, crew, DomesticActivity.Train))) submitted++;
                    else rejected++;
                }
                else if (barbarian) { empty++; break; }
                else
                {
                    var states = snapshot().Officers.ToDictionary(o => o.Id);
                    int pick = rest
                        .OrderBy(id => ScoutRank(states.TryGetValue(id, out var state) ? state : null, current.Abilities[id], military))
                        .ThenBy(id => id).First();
                    taken.Add(pick);
                    if (search(pick, source)) submitted++;
                    else rejected++;
                }
            }
        }
        return Report(OriginalAiWorkEnd.NoCandidates);
    }

    // 探索派工优先级：数值越小越先出门。政治高者搜得动，先派；
    // 军队骨干与器械核心统一押到 1000 以后，只在没有别的候选时才出门。
    internal static long ScoutRank(OfficerState? officer, OfficerAbilities ability, MilitaryRulebook? military)
    {
        bool asset = OriginalAiOfficerRoles.CombatAsset(ability) ||
            (officer is not null && OriginalAiOfficerRoles.SiegeCore(officer, ability, military));
        return asset ? 1000L - ability.Politics : -ability.Politics;
    }
}
