using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal static class EnhancedMobilization
{
    internal static ImmutableArray<OriginalAiWork> Prioritize(ImmutableArray<OriginalAiWork> batch, bool recruitAtHome)
    {
        int first = Array.FindIndex(batch.ToArray(), work => work <= OriginalAiWork.Train);
        if (first < 0) return batch;
        OriginalAiWork[] priority = [OriginalAiWork.Recruit, OriginalAiWork.Train, OriginalAiWork.Commerce, OriginalAiWork.Cultivation, OriginalAiWork.Patrol];
        var ordered = priority.Where(work => batch.Contains(work) || work == OriginalAiWork.Recruit && recruitAtHome);
        return [.. batch.Take(first), .. ordered, .. batch.Skip(first).Where(work => !priority.Contains(work))];
    }

    internal static OriginalDomesticResult Develop(DomesticActivity activity, int limit,
        Func<OriginalDomesticInputs> capture, Func<DevelopmentCommand, bool> submit, WorldSnapshot? world = null,
        CompanionSettings? companion = null)
    {
        var initial = capture();
        int trust = world?.Forces.FirstOrDefault(f => f.Id == initial.ForceId)?.Trust ?? 0;
        bool lastXun = world is not null && world.Clock.Advance() is { Boundary.Quarter: true } next &&
            next.DayNumber - world.Simulation.Started.DayNumber >= 30;
        var outlook = activity == DomesticActivity.Patrol && lastXun ? new PopulationOutlook(world!) : null;
        long purchase = activity == DomesticActivity.Recruit && world is not null && companion is not null
            ? PurchaseOutlook(initial, world, companion) : 0;
        var steps = ImmutableArray.CreateBuilder<OriginalDomesticStep>();
        // Rank attainable results. Raw draft population can be high in a city with one exhausted officer.
        var scheduled = initial.Sites.Select(site => Plan(initial, site.Settlement))
            .Where(entry => entry.Command is not null).OrderByDescending(entry => entry.Value)
            .ThenBy(entry => entry.Command!.SettlementId);
        foreach (var entry in scheduled)
        {
            if (steps.Count >= limit) return new(OriginalDomesticEnd.AttemptsExhausted, steps.ToImmutable());
            var command = entry.Command!;
            var input = capture();
            if (!ReferenceEquals(input, initial))
            {
                // Every accepted order can change the shared treasury and food forecast.
                var current = input.Sites.FirstOrDefault(s => s.Settlement.Id == command.SettlementId);
                if (current is null || Plan(input, current.Settlement).Command is not { } refreshed) continue;
                command = refreshed;
            }
            steps.Add(new(command.SettlementId, submit(command) ? OriginalDomesticAttempt.Submitted : OriginalDomesticAttempt.Rejected));
        }
        return new(OriginalDomesticEnd.NoCandidates, steps.ToImmutable());

        (DevelopmentCommand? Command, long Value) Plan(OriginalDomesticInputs input, DomesticSettlementObservation city)
        {
            if (city.OfficerIds.IsEmpty || city.UnavailableActivities.Contains(activity)) return default;
            var available = city.OfficerIds;
            long freeCash = Math.Max(0L, input.Money - input.SalaryDemand);
            if (activity == DomesticActivity.Recruit)
            {
                if (!input.RecruitmentAllowed || freeCash == 0) return default;
                // Empty cities and cities at full morale can train again after taking on fresh recruits.
                bool willNeedTraining = city.Soldiers == 0 || city.Morale < 90 ||
                    (long)city.Soldiers * (city.Morale - 90) <
                    Math.Min(city.DraftPopulation, freeCash * 10) * (90 - EconomyMath.RecruitMorale(trust));
                if (willNeedTraining && (city.Soldiers == 0 || city.Morale == 100 ||
                    !city.UnavailableActivities.Contains(DomesticActivity.Train)))
                {
                    if (available.Length == 1 && city.Soldiers >= 10000 && city.Morale < 90) return default;
                    if (available.Length > 1)
                    {
                        int trainer = available.OrderByDescending(id => input.Abilities[id].War)
                            .ThenBy(id => input.Abilities[id].Leadership).ThenBy(id => id).First();
                        if (available.Any(id => id != trainer && input.Abilities[id].Leadership > 0))
                            available = available.Remove(trainer);
                    }
                }
            }
            if (activity == DomesticActivity.Train)
            {
                if (city.Soldiers == 0 || city.Morale >= 100) return default;
                // Before the quarterly update, keep a patrol officer when the garrison is already ready.
                if (lastXun && city.Morale >= 90 && freeCash >= 50 && city.PublicOrder < 1000 &&
                    !city.UnavailableActivities.Contains(DomesticActivity.Patrol))
                    available = available.Remove(available.OrderByDescending(id => input.Abilities[id].Intelligence)
                        .ThenBy(id => input.Abilities[id].War).ThenBy(id => id).First());
            }
            int crewLimit = activity == DomesticActivity.Patrol ? (int)Math.Min(5, freeCash / 50) : 5;
            var crew = available.OrderByDescending(id => DomesticDevelopment.ParticipantAbility(activity, input.Abilities[id]))
                .ThenBy(id => id).Take(crewLimit).ToImmutableArray();
            // Additional participants may lower recruitment, or add nothing at a morale or public order cap.
            var participants = new List<OfficerAbilities>(crew.Length);
            int best = 0, count = 0;
            foreach (int id in crew)
            {
                participants.Add(input.Abilities[id]);
                int gain = activity switch
                {
                    DomesticActivity.Recruit => DomesticDevelopment.RecruitCount(city.DraftPopulation, city.Soldiers,
                        city.SoldierCapacity, (uint)freeCash, participants),
                    DomesticActivity.Train => DomesticDevelopment.TrainingIncrement(city.Soldiers, city.Morale, trust, participants),
                    _ => DomesticDevelopment.CalculateBaseEffect(activity, city.PublicOrder, 1000,
                        (int)Math.Min(freeCash, int.MaxValue), participants)
                };
                if (gain <= best) continue;
                if (activity == DomesticActivity.Recruit && city.ConsumesFood)
                {
                    var forecast = UntilHarvest(input, world);
                    gain = (int)FoodSupplyForecast.SustainableRecruitment(city.Soldiers, city.Wounded, (uint)gain,
                        forecast.Days, input.Food - forecast.Demand + purchase);
                }
                if (gain <= best) continue;
                best = gain;
                count = participants.Count;
            }
            if (best == 0) return default;
            var command = new DevelopmentCommand(input.ForceId, city.Id, crew.Slice(0, count), activity);
            if (activity == DomesticActivity.Recruit)
                return (command with { RecruitAmount = (uint)best }, city.Soldiers < best ? best * 2L : best);
            if (activity == DomesticActivity.Train) return (command, (long)best * city.Soldiers);
            long draft = outlook is null ? 0 : outlook.DraftGrowth(city.Id, city.PublicOrder + best) -
                outlook.DraftGrowth(city.Id, city.PublicOrder);
            return (command, draft * 1001 + 1000 - city.PublicOrder);
        }
    }

    // Only the recruitment forecast may anticipate purchases. Trades still run
    // against real stock and cash. Count at most one quarter of rations, and
    // require six months of actual coverage after every order.
    private static long PurchaseOutlook(OriginalDomesticInputs input, WorldSnapshot world, CompanionSettings companion)
    {
        if (input.RationDays <= 180 || input.RationDemand <= 0 || input.Sites.IsEmpty ||
            world.Simulation.FoodExchangeRate <= 0) return 0;
        var cities = input.Sites.Where(s => s.IsCity).Select(s => s.Settlement.Id).ToHashSet();
        var account = world.Settlements.Where(s => s.OwnerId == input.ForceId && cities.Contains(s.Id)).ToArray();
        if (!account.Any(s => s.MerchantPresent)) return 0;
        var force = world.Forces.Single(f => f.Id == input.ForceId);
        var rates = EconomicIncomeRates.ForForce(world.Simulation, force, companion);
        long wages = input.SalaryDemand / OriginalAiProjection.SalaryPeriods(world.Clock) * 9;
        long net = account.Sum(rates.Revenue) - wages;
        if (net <= 0) return 0;
        // Reserve half the next net revenue for ordinary expenses and market risk.
        long days = Math.Min(90, input.RationDays - 180);
        return (long)Int128.Min(input.RationDemand / input.RationDays * days,
            (Int128)net * world.Simulation.FoodExchangeRate / 2);
    }

    private static (int Days, long Demand) UntilHarvest(OriginalDomesticInputs input, WorldSnapshot? world)
    {
        // A scenario beginning less than a month before harvest skips the first income event.
        if (world is not null && input.RationDays is > 0 and < 30)
        {
            int days = FoodSupplyForecast.DaysUntilHarvest(new(world.Clock, world.Simulation.Started, 0, 0, 0, null));
            if (days > input.RationDays) return (days, input.RationDemand / input.RationDays * days);
        }
        return (input.RationDays, input.RationDemand);
    }

    internal static ImmutableArray<int> Traders(OriginalDomesticSite site, OriginalDomesticInputs input)
    {
        var people = site.Settlement.OfficerIds;
        if (site.HasFrontierInCity && people.Length == 1 && input.Food >= input.RationDemand) return [];
        if (site.HasFrontierInCity && people.Length > 1)
        {
            int commander = people.OrderByDescending(id => input.Abilities[id].Leadership)
                .ThenByDescending(id => input.Abilities[id].War).ThenBy(id => id).First();
            people = people.Remove(commander);
        }
        var city = site.Settlement;
        if (input.Food >= input.RationDemand && people.Length > 1 && city.Soldiers > 0 && city.Morale < 90 &&
            !city.UnavailableActivities.Contains(DomesticActivity.Train))
        {
            int trainer = city.OfficerIds.OrderByDescending(id => input.Abilities[id].War).ThenBy(id => id).First();
            people = people.Remove(trainer);
        }
        return people.OrderByDescending(id => input.Abilities[id].Politics)
            .ThenBy(id => input.Abilities[id].Leadership).ThenBy(id => id).Take(site.HasFrontierInCity ? 2 : 5).ToImmutableArray();
    }

    internal static long CashTarget(OriginalDomesticInputs input)
    {
        // Keep salaries plus the next round of recruitment and development in cash.
        long mobilization = input.Sites.Where(s => s.IsCity).Sum(s =>
            250L + (input.RecruitmentAllowed ? Math.Min(1000L, s.Settlement.DraftPopulation / 10L) : 0L));
        return input.SalaryDemand + mobilization;
    }

    private static long RewardFunds(OriginalDomesticInputs input, WorldSnapshot? world)
    {
        if (world is null || input.Sites.IsEmpty ||
            !world.Corps.Any(c => c.Id == input.Sites[0].Settlement.AccountId && c.OwnerId == input.ForceId && c.IsRoot))
            return 0;
        // Rewards are paid from the root account, including officers posted to a child corps.
        int? ruler = world.Forces.FirstOrDefault(f => f.Id == input.ForceId)?.LeaderId;
        var posts = world.Settlements.Where(s => s.OwnerId == input.ForceId && !s.IsDestroyed && !s.IsDormant)
            .Select(s => s.Id).ToHashSet();
        return world.Officers.Where(p => p.OwnerId == input.ForceId && p.IsServing && !p.IsDormant &&
            p.Status != OfficerStatus.Ruler && p.Id != ruler && !p.RewardedThisXun && p.Loyalty < 100 &&
            p.SettlementId is int place && posts.Contains(place) && p.UnitId is null).Take(20).Count() * 100L;
    }

    internal static OriginalFoodTradePlan? Trade(OriginalDomesticInputs input, int rate, uint buyLimit, uint sellLimit,
        WorldSnapshot? world = null)
    {
        long cashTarget = CashTarget(input);
        long rewards = RewardFunds(input, world);
        if (rewards > 0) cashTarget = Math.Max(2000L, cashTarget) + rewards;
        var forecast = UntilHarvest(input, world);
        long foodTarget = forecast.Demand + 10000L;
        long spareFood = input.Food - foodTarget;
        long spareCash = input.Money - cashTarget;
        if (spareFood > 0 && spareCash < 0)
        {
            long quantity = Math.Min(sellLimit, Math.Min(spareFood, -spareCash * rate)) / rate * rate;
            if (quantity > 0) return new(FoodTradeDirection.Sell, (uint)quantity);
        }
        if (spareFood < 0 && input.Money > input.SalaryDemand)
        {
            // Use the working budget only if the account cannot feed the current garrison.
            long spend = input.Food < forecast.Demand ? input.Money - input.SalaryDemand : spareCash;
            long quantity = Math.Min(buyLimit, Math.Min(-spareFood, spend * rate));
            if (quantity > 0) return new(FoodTradeDirection.Buy, (uint)quantity);
        }
        return null;
    }
}
