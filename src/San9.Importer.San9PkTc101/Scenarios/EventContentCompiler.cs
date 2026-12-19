using System.Collections.Immutable;
using San9.Core.Simulation;
using San9.Core.Domain;

namespace San9.Importer.San9PkTc101.Scenarios;

public static class EventContentCompiler
{
    public static GuanduDefinition? Guandu(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        return new(HistoricalPerson(people, retained, 60), HistoricalPerson(people, retained, 5),
            HistoricalPerson(people, retained, 177), 98, [69, 98], [69, 98, 9, 65, 80],
            90, 20, 30000, 90, 70, 50, 15, 15, new("guandu"));
    }
    public static ForceActivationSearchEventDefinition? Penglai(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds,
        IEnumerable<San9.Content.Scenarios.ForceInitialState> forces)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        var force = forces.SingleOrDefault(f => f.CountryTitleId == 4)
            ?? throw new InvalidDataException("Missing Wa force.");
        var participants = retained.Where(id => people[id].BiographyResourceCode is 675 or 676 or 677).Order().ToImmutableArray();
        if (force.LeaderId != HistoricalPerson(people, retained, 675) ||
            !participants.Any(id => people[id].BiographyResourceCode == 676) || !participants.Any(id => people[id].BiographyResourceCode == 677))
            throw new InvalidDataException("Missing Wa participants.");
        return new(86, force.Id, 45, [184], participants, 700, 2, 500000, 10, new("penglai"))
            { Id = "penglai", Priority = -3, Consumption = EventConsumption.OnSuccess };
    }

    public static San9.Content.Scenarios.ScenarioInitialState InitializePenglai(San9.Content.Scenarios.ScenarioInitialState initial)
    {
        var activation = initial.SearchEvents.OfType<ForceActivationSearchEventDefinition>().SingleOrDefault(d => d.Id == "penglai");
        if (activation is null) return initial;
        bool dormant = initial.PlayerForceId != activation.ForceId;
        return initial with
        {
            Forces = initial.Forces.Select(f => f.Id == activation.ForceId ? f with { IsDormant = dormant } : f).ToArray(),
            Settlements = initial.Settlements.Select(s => s.Id == activation.CityId || activation.AttachedSettlementIds.Contains(s.Id)
                ? s with { IsDormant = dormant } : s).ToArray(),
            Officers = initial.Officers.Select(o => activation.OfficerIds.Contains(o.State.Id)
                ? o with { State = o.State with { IsDormant = dormant } } : o).ToArray(),
            ConsumedEventKeys = initial.ConsumedEventKeys.Where(k => k != activation.ConsumptionKey)
                .Concat(dormant ? [] : new[] { activation.ConsumptionKey }).OrderBy(k => k.Value, StringComparer.Ordinal).ToImmutableArray()
        };
    }

    private static int HistoricalPerson(IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, int biography)
    {
        var retained = retainedOfficerIds.ToArray();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        var matches = retained.Where(id => people[id].BiographyResourceCode == biography).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Expected one historical person identity.");
    }

    public static ShanyangGongDefinition? ShanyangGong(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds) => scenarioMode is 2 or 9 ? null :
        new(HistoricalPerson(people, retainedOfficerIds, 565), 95, "刘", 700, 2, 20, 10, 11, 20, 40, PoliticalContentCompiler.CourtEndedKey);

    public static RedCliffsDefinition? RedCliffs(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        return new(HistoricalPerson(people, retained, 91), 29, [HistoricalPerson(people, retained, 36)],
            134, [143, 32, 134, 139, 142, 31, 149, 130], 20, 1, 30000, 90, 50, 15, 15, new("red-cliffs"));
    }

    public static ChainedPlotDefinition? ChainedPlot(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        int Person(int biography) => HistoricalPerson(people, retained, biography);
        return new(Person(68), Person(3), Person(171), new(192, 4, 1), 95, 1000,
            new[] { 171, 266 }.Select(Person).ToImmutableArray(),
            new[] { 69, 236, 392, 160, 417, 42, 292 }.Select(Person).ToImmutableArray(),
            96, 80, 2, new("chained-plot.started"), new("chained-plot.completed"));
    }

    public static ThreeVisitsDefinition? ThreeVisits(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        return new(HistoricalPerson(people, retained, 36), HistoricalPerson(people, retained, 45),
            HistoricalPerson(people, retained, 39), new[] { 2, 1 }.Select(b => HistoricalPerson(people, retained, b)).ToImmutableArray(),
            138, 95, 360, 150, 10, new("three-visits.started"), new("three-visits.first-visit"), new("three-visits.completed"));
    }

    public static HanzhongKingDefinition? HanzhongKing(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds) => scenarioMode is 2 or 9 ? null :
        new(HistoricalPerson(people, retainedOfficerIds, 36), 38, 1, 30, 600, 20, new("hanzhong-king"));

    public static FiveTigersDefinition? FiveTigers(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        return new(new[] { 2, 1, 9, 4, 23 }.Select(b => HistoricalPerson(people, retained, b)).ToImmutableArray(),
            30, 15, 200, [21, 28], new("five-tigers"));
    }

    public static ExpeditionMemorialDefinition? ExpeditionMemorial(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds) => scenarioMode is 2 or 9 ? null :
        new(HistoricalPerson(people, retainedOfficerIds, 45), 1, 12, 15, 10, 15, [11, 15], new("expedition-memorial"));

    public static SunMarriageDefinition? SunMarriage(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        int Person(int biography)
        {
            var matches = retained.Where(id => people[id].BiographyResourceCode == biography).ToArray();
            return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Expected one historical person identity.");
        }
        int family = people[Person(62)].BloodlineRootPersonId ?? throw new InvalidDataException("Missing Sun family identity.");
        // Both source date checks are current-date upper bounds; the earlier one dominates.
        return new(Person(36), Person(538), family, 3, new(209, 12, 30), 70, 20, 150, [13, 1], new("sun-marriage"));
    }

    public static QiaoMarriageDefinition? QiaoMarriage(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return null;
        var retained = retainedOfficerIds.ToArray();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        int Person(int biography)
        {
            var matches = retained.Where(id => people[id].BiographyResourceCode == biography).ToArray();
            return matches.Length == 1 ? matches[0] : throw new InvalidDataException("Expected one historical person identity.");
        }
        // The source new-game historical setting defaults to enabled; it is independent of scenario mode 1.
        return new(Person(63), Person(91), [Person(567), Person(568)], Person(60), 10, [21],
            new(199, 12, 30), new(209, 12, 30), 3, 7, 20, 25, new("qiao-marriage"));
    }

    public static ImmutableArray<PersistentEventKey> ForceEventHistory(San9ScenarioForceRecord force) =>
        new[] { (Marker: 1, Key: "guan-lu.visited"), (Marker: 2, Key: "scholar-punishment.yu-ji"),
            (Marker: 3, Key: "scholar-punishment.hua-tuo"), (Marker: 4, Key: "scholar-punishment.ni-heng"),
            (Marker: 5, Key: "scholar-punishment.zuo-ci"), (Marker: 6, Key: "cai-yan.returned") }
            .Concat(MerchantCategories().Select((c, i) => (Marker: i + 7, Key: c.BanHistoryKey.Value)))
            .Where(e => force.HasEventHistoryMarker(e.Marker)).Select(e => new PersistentEventKey(e.Key))
            .OrderBy(k => k.Value, StringComparer.Ordinal).ToImmutableArray();

    public static FoodMarketDefinition FoodMarket() => new([
        [10, 8, 9, 6, 7], [9, 8, 6, 5, 7], [8, 7, 5, 6, 7], [7, 6, 5, 6, 5],
        [6, 5, 6, 5, 6], [6, 5, 5, 5, 6], [15, 13, 11, 14, 12], [15, 10, 12, 11, 9],
        [14, 10, 12, 11, 9], [13, 10, 11, 12, 9], [12, 10, 11, 9, 8], [11, 8, 7, 10, 9]]);

    private static ImmutableArray<MerchantTradeCategory> MerchantCategories() => [
        new("salt", [53, 57, 61, 76, 79, 85, 97, 125, 126], ResourceKind.Money, new("merchant.salt.banned")),
        new("textiles", [9, 39, 59, 80, 167, 170, 175], ResourceKind.Money, new("merchant.textiles.banned")),
        new("distribution", [5, 10, 13, 15, 22, 27, 31, 37, 95], ResourceKind.Money, new("merchant.distribution.banned")),
        new("trade", [0, 16, 44, 115, 117, 118, 132, 181], ResourceKind.Money, new("merchant.trade.banned")),
        new("livestock", [20, 58, 70, 71, 72, 103, 114, 116], ResourceKind.Money, new("merchant.livestock.banned")),
        new("iron", [6, 32, 34, 109, 124, 127, 133, 157, 160], ResourceKind.Money, new("merchant.iron.banned")),
        new("farmland", [8, 11, 18, 21, 30, 38, 65, 67, 83], ResourceKind.Food, new("merchant.farmland.banned")),
        new("orchard", [176, 177, 178, 179, 180, 182, 183, 186], ResourceKind.Food, new("merchant.orchard.banned"))];

    public static ImmutableArray<SearchEventDefinition> MerchantInvestments(byte mode, IReadOnlySet<int> places)
    {
        if (mode is 2 or 9) return [];
        var categories = MerchantCategories();
        if (categories.SelectMany(c => c.PlaceIds).Any(id => !places.Contains(id))) throw new InvalidDataException("Missing merchant investment site.");
        return [new MerchantInvestmentDefinition(categories, 12, 50, 1000, 100, 5, 20, 3, 2, 4, 5)
            { Id = "merchant-investment", Priority = -33, Consumption = EventConsumption.None }];

    }

    private static readonly int[] MonumentPlaces = [110, 12, 98, 30, 150, 89, 73, 120, 182, 69, 75, 77];
    private static readonly int[] SacrificePlaces = [30, 113, 80, 110, 11, 77, 9, 5, 78, 76, 105, 16, 21, 82, 15, 85];

    public static ImmutableArray<SearchEventDefinition> CommunitySearches(byte mode, IReadOnlySet<int> places)
    {
        if (mode is 2 or 9) return [];
        ImmutableArray<int>[] monumentPools = [[29, 22, 21, 25, 23], [20, 15, 18, 13, 29], [1, 4, 8, 9, 10], [24, 3, 22, 16, 28]];
        CommunityAbility[] monumentAbilities = [CommunityAbility.Intelligence, CommunityAbility.Politics, CommunityAbility.War, CommunityAbility.Leadership];
        int[] treasures = [28, 29, 36, 32, 33, 34, 35, 37, 41, 42, 43, 52, 54, 55, 60, 61];
        int[] groups = [0, 0, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 2, 3, 3, 3];
        ImmutableArray<int>[] sacrificePools = [[8, 11, 10, 15, 14], [22, 4, 27, 24, 28], [13, 20, 17, 22, 29], [21, 23, 24, 16, 29]];
        CommunityAbility[] sacrificeAbilities = [CommunityAbility.War, CommunityAbility.Leadership, CommunityAbility.Politics, CommunityAbility.Intelligence];
        SearchEventDefinition[] definitions = [
            new CivicSearchEventDefinition(CivicSearchKind.DisasterRelief)
            { Id = "disaster-relief", Priority = -17, ChanceAbility = CommunityAbility.Politics, ChanceDivisor = 20,
                MaximumTrustExclusive = 250, MinimumMoneyExclusive = 3000, MinimumFoodExclusive = 3000,
                CostAbilityCeiling = 120, MoneyCostMultiplier = 4, FoodCostMultiplier = 6, TrustReward = 2, TrustPenalty = 2 },
            new CivicSearchEventDefinition(CivicSearchKind.Volunteers)
            { Id = "volunteers", Priority = -18, ChanceAbility = CommunityAbility.Leadership, ChanceDivisor = 6,
                MaximumTrustExclusive = 300, MaximumForceSoldiersExclusive = 20000, SoldierMultiplier = 20, Months = [1, 2, 3, 7, 8, 9] },
            new CivicSearchEventDefinition(CivicSearchKind.Bribe)
            { Id = "bribe", Priority = -20, ChanceAbility = CommunityAbility.Intelligence, ChanceDivisor = 15,
                MaximumTrustExclusive = 70, BaseMoneyReward = 50, MoneyAbilityMultiplier = 2, TrustReward = 2, TrustPenalty = 2 },
            new CivicSearchEventDefinition(CivicSearchKind.TravelPermit)
            { Id = "travel-permit", Priority = -21, ChanceAbility = CommunityAbility.Politics, ChanceDivisor = 15,
                MaximumTrustExclusive = 250, BaseMoneyReward = 10, MoneyAbilityMultiplier = 2, TrustReward = 2, TrustPenalty = 2 },
            new CivicSearchEventDefinition(CivicSearchKind.Festival)
            { Id = "festival", Priority = -22, ChanceAbility = CommunityAbility.Politics, ChanceDivisor = 34,
                MaximumTrustExclusive = 250, Months = [1, 2, 3, 7, 8, 9], TrustReward = 2, ExecutionTrustPenalty = 4 },
            new CommemorationSearchEventDefinition(MonumentPlaces.Select((place, i) => new CommemorationSite(place, null,
                monumentAbilities[i / 3], monumentPools[i / 3], new($"monument.{place}"))).Where(s => places.Contains(s.PlaceId)).ToImmutableArray(), 1500, 2, 2)
            { Id = "monument", Priority = -30, Consumption = EventConsumption.OnSuccess, ChanceAbility = CommunityAbility.Intelligence,
                ChanceDivisor = 4, MinimumMoneyExclusive = 4000, MinimumTrustExclusive = 80, MaximumTrustExclusive = 1000 },
            new CommemorationSearchEventDefinition(SacrificePlaces.Select((place, i) => new CommemorationSite(place, treasures[i],
                sacrificeAbilities[groups[i]], sacrificePools[groups[i]], new($"homecoming-sacrifice.{place}"))).Where(s => places.Contains(s.PlaceId)).ToImmutableArray(), 1000, 1, 2)
            { Id = "homecoming-sacrifice", Priority = -31, Consumption = EventConsumption.OnSuccess,
                MinimumMoneyExclusive = 3500, MaximumTrustExclusive = 1000 },
            new TrainingSiteSearchEventDefinition(new TrainingSearchSite[] { new(50, 4), new(54, 4), new(53, 2), new(55, 2), new(56, 2), new(57, 2) }
                .Where(s => places.Contains(s.PlaceId)).ToImmutableArray(), 500, 10000, 600, 4)
            { Id = "training-site", Priority = -32, ChanceAbility = CommunityAbility.Leadership, ChanceDivisor = 5, MinimumMoneyExclusive = 2500 }
        ];
        return definitions.Where(d => d is not CommemorationSearchEventDefinition { Sites.IsEmpty: true } &&
            d is not TrainingSiteSearchEventDefinition { Sites.IsEmpty: true }).ToImmutableArray();
    }

    public static ImmutableArray<SearchEventDefinition> Conflicts(byte mode, IReadOnlyList<San9ScenarioPersonRecord> people,
        IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> places)
    {
        if (mode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        int Person(int biography) => HistoricalPerson(people, retained, biography);
        if (new[] { 13, 23, 29, 40, 70, 90, 115, 122 }.Any(id => !places.Contains(id)))
            throw new InvalidDataException("Missing conflict event site.");
        return [
            new MoneyDemandSearchEventDefinition([Person(296), Person(500)], 100, 2, 100)
            { Id = "money-demand", Priority = -5, ChanceAbility = ConflictChanceAbility.Intelligence, ChanceDivisor = 20,
                MaximumBaseTrustExclusive = 300, MaximumInjuryExclusive = 5, MinimumMoneyExclusive = 3000 },
            new ScholarPunishmentSearchEventDefinition([
                new(23, Person(496), [23, 14, 26, 30], new("scholar-punishment.yu-ji")),
                new(29, Person(497), [21, 22, 29, 25], new("scholar-punishment.hua-tuo")),
                new(13, Person(296), [27, 24, 19, 22], new("scholar-punishment.ni-heng")),
                new(40, Person(500), [20, 23, 26, 30], new("scholar-punishment.zuo-ci"))], 1)
            { Id = "scholar-punishment", Priority = -12, ChanceAbility = ConflictChanceAbility.Politics, ChanceDivisor = 6,
                MinimumBaseTrustExclusive = 70, MaximumInjuryExclusive = 5, TrustReward = 3 },
            new EvildoerSearchEventDefinition(50)
            { Id = "evildoer", Priority = -19, ChanceAbility = ConflictChanceAbility.Politics, ChanceDivisor = 15,
                RequiresOwnedPlace = true, MaximumBaseTrustExclusive = 200, Months = [4, 5, 6, 10, 11, 12] },
            new LandSpiritSearchEventDefinition(50, 200)
            { Id = "land-spirit", Priority = -23, ChanceAbility = ConflictChanceAbility.Politics, ChanceDivisor = 8,
                RequiresOwnedPlace = true, MaximumBaseTrustExclusive = 260, MaximumInjuryExclusive = 5,
                RequiresMoneyCapacity = true, Months = [4, 5, 6, 10, 11, 12] },
            new BanditSuppressionSearchEventDefinition(50, 6, 120, 1)
            { Id = "bandit-suppression", Priority = -24, ChanceAbility = ConflictChanceAbility.Leadership, ChanceDivisor = 25,
                RequiresOwnedPlace = true, MaximumBaseTrustExclusive = 260, MaximumInjuryExclusive = 5, MinimumMoneyExclusive = 2000 },
            new TravelerRescueSearchEventDefinition(2, 50)
            { Id = "traveler-rescue", Priority = -25, ChanceAbility = ConflictChanceAbility.Leadership, ChanceDivisor = 34,
                RequiresOwnedPlace = true, MaximumInjuryExclusive = 5, RequiresMoneyCapacity = true, TrustReward = 0 },
            new BanditMediationSearchEventDefinition([new(70, Person(3)), new(115, Person(4)), new(90, Person(36)), new(122, Person(62))],
                [Person(3), Person(4), Person(36), Person(62)], 50, 60000, 15, 25, 1000)
            { Id = "bandit-mediation", Priority = -26, ChanceAbility = ConflictChanceAbility.War, ChanceDivisor = 4,
                RequiresOwnedPlace = true, MaximumBaseTrustExclusive = 260, MaximumInjuryExclusive = 5, RequiresMoneyCapacity = true }
        ];
    }

    public static ImmutableArray<SearchEventDefinition> Tigers(byte scenarioMode, IReadOnlySet<int> cityAreas)
    {
        if (scenarioMode is 2 or 9) return [];
        // 模组会改动地域，老虎事件只保留仍有城池的州。
        var kept = new[] { 0, 1, 2, 4, 9, 11, 12, 13 }.Where(cityAreas.Contains).ToImmutableArray();
        return [new TigerSearchEventDefinition(kept, 20, 260, 5, 20, 1, 1, 2, 7)
            { Id = "tiger", Priority = -27, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> MysticBooks(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        if (!configuredRegions.Contains(172)) throw new InvalidDataException("Missing mystic book site.");
        int mystic = HistoricalPerson(people, retained, 500);
        return [new MysticBookOfferSearchEventDefinition(172, mystic, 76, 3, 1500, 500, 100)
            { Id = "zuo-ci.book-offer", Priority = -13, Consumption = EventConsumption.None },
            new MysticBookReturnSearchEventDefinition(172, mystic, 76, 6, [26, 30, 29, 22])
            { Id = "zuo-ci.book-return", Priority = -14, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> ScholarInsults(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        return [new ScholarInsultSearchEventDefinition(HistoricalPerson(people, retained, 296), 30, 200, 5, 2, 2, 7, 2)
            { Id = "ni-heng.insult", Priority = -15, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> Longevity(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        if (!configuredRegions.Contains(34)) throw new InvalidDataException("Missing longevity site.");
        return [new LongevitySearchEventDefinition(34, HistoricalPerson(people, retained, 498), new("guan-lu.visited"),
            3, 2500, 500, 7, scenarioMode != 1) { Id = "longevity", Priority = -11, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> DivinerVisits(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        if (!configuredRegions.Contains(65)) throw new InvalidDataException("Missing diviner visit site.");
        return [new DivinerVisitSearchEventDefinition(65, HistoricalPerson(people, retained, 498), 3, 50, new("guan-lu.visited"))
            { Id = "guan-lu.visit", Priority = -6, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> WomenVisits(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        int Person(int biography) => HistoricalPerson(people, retained, biography);
        WomenVisitSite[] sites =
        [
            new(11, Person(566), [12, 11, 24, 22], [], null, null, null),
            new(15, Person(569), [23, 10, 24, 17], [], null, new(208, 1, 1), new("cai-yan.returned")),
            new(23, Person(567), [13, 27, 24, 21], [Person(63), Person(64)], new("qiao-marriage"), new(200, 1, 1), null),
            new(26, Person(568), [15, 19, 24, 28], [Person(63), Person(64)], new("qiao-marriage"), new(200, 1, 1), null)
        ];
        if (sites.Any(s => !configuredRegions.Contains(s.PlaceId))) throw new InvalidDataException("Missing women visit site.");
        return [new WomenVisitSearchEventDefinition(sites.ToImmutableArray(), 8, 50, 1000)
            { Id = "women-visit", Priority = -10, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> SageVisits(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        if (!configuredRegions.Contains(29)) throw new InvalidDataException("Missing sage visit site.");
        int[] biographies = [45, 114, 39, 298, 353, 250, 243];
        return [new SageVisitSearchEventDefinition(29, HistoricalPerson(people, retained, 501),
            biographies.Select(b => HistoricalPerson(people, retained, b)).ToImmutableArray(), 6, 75, 80, 3)
            { Id = "sima-hui.visit", Priority = -8, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> PhysicianVisits(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        if (!configuredRegions.Contains(124) || !configuredRegions.Contains(125)) throw new InvalidDataException("Missing physician visit site.");
        return [new PhysicianVisitSearchEventDefinition(
            [new(124, HistoricalPerson(people, retained, 496), 73), new(125, HistoricalPerson(people, retained, 497), 74)], 6, 75)
            { Id = "physician-visit", Priority = -9, Consumption = EventConsumption.None }];
    }

    public static ImmutableArray<SearchEventDefinition> SearchEvents(byte scenarioMode,
        IReadOnlyList<San9ScenarioPersonRecord> people, IEnumerable<int> retainedOfficerIds, IReadOnlySet<int> configuredRegions)
    {
        if (scenarioMode is 2 or 9) return [];
        var retained = retainedOfficerIds.ToHashSet();
        if (retained.Any(id => id < 0 || id >= people.Count)) throw new InvalidDataException("Invalid retained officer identity.");
        var healers = retained.Where(id => people[id].BiographyResourceCode == 497).ToArray();
        if (healers.Length != 1) throw new InvalidDataException("Expected one retained physician identity.");
        BeastSearchSite[] sites = [new(73, new("shenshou.xihe"), [11, 24, 22, 30, 26]),
            new(178, new("shenshou.wanwen"), [10, 23, 18, 26, 29]), new(128, new("shenshou.jianan"), [13, 24, 8, 29, 30])];
        if (!configuredRegions.Contains(5) || !configuredRegions.Contains(82) || !configuredRegions.Contains(96) || sites.Any(s => !configuredRegions.Contains(s.PlaceId))) throw new InvalidDataException("Missing special search site.");
        return [new TreasureMonumentSearchEventDefinition(5, 81, 2, 25000, 10000, 5, new("tongque-tower"))
            { Id = "tongque-tower", Priority = -29, Consumption = EventConsumption.OnSuccess },
            new ImperialCeremonySearchEventDefinition(82, 0, 5, 50, 10, new("fengshan"))
            { Id = "fengshan", Priority = -4, Consumption = EventConsumption.OnSuccess },
            new ScholarReturnSearchEventDefinition(HistoricalPerson(people, retained, 569), 96,
                new(195, 1, 1), new(207, 12, 30), 3, 300, 1000, 3000, 2, 2, 2,
                [10, 25, 22, 29], new("cai-yan"), new("cai-yan.returned"))
            { Id = "cai-yan", Priority = -16, Consumption = EventConsumption.OnPresentation },
            new HealingSearchEventDefinition(healers[0], retained.Where(id => people[id].BiographyResourceCode == 60).Order().ToImmutableArray(), 6)
            { Id = "hua-tuo.healing", Priority = -7, Consumption = EventConsumption.None },
            new BeastSearchEventDefinition(sites.ToImmutableArray(), [1, 28], 8, 2, 2, 7, scenarioMode != 1)
            { Id = "shenshou", Priority = -28, Consumption = EventConsumption.OnPresentation }];
    }

    // RE-SAN9PK-0130/0141: preserve supported historical events, beast encounters, and
    // Shanyanggong consumption also set by abdication. Source bits stay in this importer.
    public static ImmutableArray<PersistentEventKey> ConsumedKeys(IReadOnlyList<uint> flagWords, San9ScenarioDate startDate)
    {
        if (flagWords.Count != 4) throw new InvalidDataException("Expected four scenario flag words.");
        (int Bit, string Key)[] events = [(1, "chained-plot.started"), (2, "chained-plot.completed"), (3, "three-visits.started"), (4, "three-visits.first-visit"), (5, "three-visits.completed"), (7, "fengshan"), (8, "hanzhong-king"), (10, "expedition-memorial"), (11, "five-tigers"), (9, PoliticalContentCompiler.CourtEndedKey.Value), (12, "qiao-marriage"), (13, "sun-marriage"), (14, "guandu"), (15, "red-cliffs"), (16, "cai-yan"), (17, "shenshou.xihe"), (18, "shenshou.wanwen"), (19, "shenshou.jianan"), (20, "tongque-tower")];
        long start = new GameClock(startDate.Year, startDate.Month, startDate.Day).DayNumber;
        bool visitsCompleted = start >= new GameClock(207, 10, 1).DayNumber;
        var siteEvents = MonumentPlaces.Select((place, i) => (Bit: 21 + i, Key: $"monument.{place}"))
            .Concat(SacrificePlaces.Select((place, i) => (Bit: 33 + i, Key: $"homecoming-sacrifice.{place}")));
        return events.Concat(siteEvents).Where(e => (flagWords[e.Bit / 32] & (1u << (e.Bit % 32))) != 0 || visitsCompleted && e.Bit is >= 3 and <= 5 ||
            e.Bit == 1 && start >= new GameClock(192, 4, 1).DayNumber || e.Bit == 2 && start >= new GameClock(192, 5, 1).DayNumber ||
            e.Bit == 9 && start >= new GameClock(234, 9, 1).DayNumber ||
            e.Bit == 14 && start >= new GameClock(200, 11, 1).DayNumber ||
            e.Bit == 15 && start >= new GameClock(209, 1, 1).DayNumber)
            .Select(e => new PersistentEventKey(e.Key)).OrderBy(k => k.Value, StringComparer.Ordinal).ToImmutableArray();
    }
}
