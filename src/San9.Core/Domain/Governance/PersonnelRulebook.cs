using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Simulation;

namespace San9.Core.Domain;

public sealed record PersonPlace(int Id, [property: JsonRequired] WorldPosition Position);
public sealed record CityTacticCourse([property: JsonRequired] int CityId, [property: JsonRequired] int TacticId);
public sealed record CityConnection(int FromCityId, int ToCityId);

public enum PersonnelJourneyKind { Recruit, Move, Search }

/// <summary>Static places for personnel journeys; ownership is always read from the world.</summary>
public sealed class PersonnelRulebook
{
    public static PersonnelRulebook Empty { get; } = new([]);
    public PersonnelRulebook(IEnumerable<PersonPlace> places, IReadOnlyDictionary<int, int>? regionCities = null,
        IEnumerable<CityConnection>? cityConnections = null, IReadOnlyDictionary<int, int>? cityProvinces = null, IEnumerable<CityTacticCourse>? tacticCourses = null,
        IEnumerable<SearchEventDefinition>? searchEvents = null)
    {
        Places = places.ToImmutableDictionary(p => p.Id);
        SearchEvents = (searchEvents ?? []).ToImmutableDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var entry in SearchEvents.Values)
        {
            if (entry is MysticBookOfferSearchEventDefinition offer)
            {
                _ = offer.Candidate(null);
                if (offer.Consumption != EventConsumption.None || !Places.ContainsKey(offer.PlaceId) || offer.MysticOfficerId < 0 ||
                    offer.TreasureId < 0 || offer.LeadershipChanceDivisor <= 0)
                    throw new ArgumentException("Invalid mystic book offer definition.");
            }
            else if (entry is MysticBookReturnSearchEventDefinition bookReturn)
            {
                _ = bookReturn.Candidate(null);
                if (bookReturn.Consumption != EventConsumption.None || !Places.ContainsKey(bookReturn.PlaceId) || bookReturn.MysticOfficerId < 0 ||
                    bookReturn.TreasureId < 0 || bookReturn.LeadershipChanceDivisor <= 0 || !ValidIds(bookReturn.RewardTacticIds) || bookReturn.RewardTacticIds.IsEmpty)
                    throw new ArgumentException("Invalid mystic book return definition.");
            }
            else if (entry is ScholarInsultSearchEventDefinition insult)
            {
                _ = insult.Candidate(null);
                if (insult.Consumption != EventConsumption.None || insult.ScholarOfficerId < 0 || insult.IntelligenceChanceDivisor <= 0 ||
                    insult.MaximumBaseTrustExclusive is < 1 or > 1001 || insult.MaximumInjuryExclusive is < 1 or > 15 ||
                    insult.IntelligenceReward < 0 || insult.BaseTrustReward < 0 ||
                    insult.RetaliationInjury is < 0 or > 14 || insult.BaseTrustPenalty < 0)
                    throw new ArgumentException("Invalid scholar insult definition.");
            }
            else if (entry is LongevitySearchEventDefinition longevity)
            {
                _ = longevity.Candidate(null);
                if (longevity.Consumption != EventConsumption.None || !Places.ContainsKey(longevity.PlaceId) || longevity.DivinerOfficerId < 0 ||
                    longevity.IntelligenceChanceDivisor <= 0 || longevity.Cost == 0 || longevity.MinimumLifespanTier < 0 ||
                    string.IsNullOrWhiteSpace(longevity.RequiredHistoryKey.Value)) throw new ArgumentException("Invalid longevity definition.");
            }
            else if (entry is DivinerVisitSearchEventDefinition diviner)
            {
                _ = diviner.Candidate(null);
                if (diviner.Consumption != EventConsumption.None || !Places.ContainsKey(diviner.PlaceId) || diviner.DivinerOfficerId < 0 ||
                    diviner.PoliticsChanceDivisor <= 0 || diviner.MinimumTrustExclusive is < 0 or > 1000 ||
                    string.IsNullOrWhiteSpace(diviner.HistoryKey.Value)) throw new ArgumentException("Invalid diviner visit definition.");
            }
            else if (entry is PhysicianVisitSearchEventDefinition physician)
            {
                _ = physician.Candidate(null);
                if (physician.Consumption != EventConsumption.None || physician.PoliticsChanceDivisor <= 0 ||
                    physician.MinimumBaseTrustExclusive is < 0 or > 1000 || physician.Sites.IsDefaultOrEmpty ||
                    physician.Sites.Any(s => s is null || !Places.ContainsKey(s.PlaceId) || s.PhysicianOfficerId < 0 || s.TreasureId < 0) ||
                    physician.Sites.Select(s => s.PlaceId).Distinct().Count() != physician.Sites.Length)
                    throw new ArgumentException("Invalid physician visit definition.");
            }
            else if (entry is SageVisitSearchEventDefinition sage)
            {
                _ = sage.Candidate(null);
                if (sage.Consumption != EventConsumption.None || !Places.ContainsKey(sage.PlaceId) || sage.SageOfficerId < 0 ||
                    !ValidIds(sage.RecommendedOfficerIds) || sage.RecommendedOfficerIds.IsEmpty || sage.PoliticsChanceDivisor <= 0 ||
                    sage.MinimumBaseTrustExclusive is < 0 or > 1000 || sage.MaximumRecipientLoyaltyInclusive is < 0 or > 255 ||
                    sage.LoyaltyReward <= 0) throw new ArgumentException("Invalid sage visit definition.");
            }
            else if (entry is WomenVisitSearchEventDefinition visit)
            {
                _ = visit.Candidate(null);
                if (visit.Consumption != EventConsumption.None || visit.PoliticsChanceDivisor <= 0 ||
                    visit.MinimumBaseTrustExclusive is < 0 or > 1000 || visit.MaximumTrustExclusive is < 1 or > 1001 ||
                    visit.Sites.IsDefaultOrEmpty || visit.Sites.Any(s => s is null || !Places.ContainsKey(s.PlaceId) ||
                        s.VisitorOfficerId < 0 || !ValidIds(s.RewardTacticIds) || s.RewardTacticIds.IsEmpty || !ValidIds(s.RequiredLeaderIds) ||
                        s.RequiredWorldKey is PersistentEventKey worldKey && string.IsNullOrWhiteSpace(worldKey.Value) ||
                        s.EarliestScenarioStart is GameClock start && start.Year < 1 ||
                        s.AlternativeForceHistoryKey is PersistentEventKey history &&
                            (string.IsNullOrWhiteSpace(history.Value) || s.EarliestScenarioStart is null)) ||
                    visit.Sites.Select(s => s.PlaceId).Distinct().Count() != visit.Sites.Length)
                    throw new ArgumentException("Invalid women visit event definition.");
            }
            else if (entry is HealingSearchEventDefinition healing)
            {
                _ = healing.Candidate(healing.ConsumptionKey);
                if (healing.HealerOfficerId < 0 || healing.WarChanceDivisor <= 0 ||
                    !ValidIds(healing.ExcludedSearchingOfficerIds)) throw new ArgumentException("Invalid healing event definition.");
            }
            else if (entry is ForceActivationSearchEventDefinition activation)
            {
                _ = activation.Candidate(activation.ConsumptionKey);
                if (!Places.ContainsKey(activation.PlaceId) || !Places.ContainsKey(activation.CityId) || activation.ForceId < 0 ||
                    !ValidIds(activation.AttachedSettlementIds) || activation.AttachedSettlementIds.Any(id => id == activation.CityId || !Places.ContainsKey(id)) ||
                    !ValidIds(activation.OfficerIds) || activation.OfficerIds.IsEmpty || activation.MinimumTrust is < 0 or > 1000 ||
                    activation.MinimumProvinces < 0 || activation.CitySoldiers == 0 || activation.BaseTrustReward < 0 ||
                    activation.Consumption != EventConsumption.OnSuccess)
                    throw new ArgumentException("Invalid force activation definition.");
            }
            else if (entry is TreasureMonumentSearchEventDefinition monument)
            {
                _ = monument.Candidate(monument.ConsumptionKey);
                if (!Places.ContainsKey(monument.PlaceId) || monument.TreasureId < 0 || monument.MinimumRankId < 0 ||
                    monument.Cost == 0 || monument.BaseTrustReward < 0 || monument.Consumption != EventConsumption.OnSuccess)
                    throw new ArgumentException("Invalid treasure monument definition.");
            }
            else if (entry is ImperialCeremonySearchEventDefinition ceremony)
            {
                _ = ceremony.Candidate(ceremony.ConsumptionKey);
                if (!Places.ContainsKey(ceremony.PlaceId) || ceremony.RequiredRankId < 0 || ceremony.AbilityReward < 0 ||
                    ceremony.BaseTrustReward < 0 || ceremony.LoyaltyReward < 0)
                    throw new ArgumentException("Invalid imperial ceremony definition.");
            }
            else if (entry is ScholarReturnSearchEventDefinition scholar)
            {
                _ = scholar.Candidate(scholar.ConsumptionKey);
                if (scholar.ScholarOfficerId < 0 || !Places.ContainsKey(scholar.PlaceId) || scholar.EarliestDate.Year < 1 || scholar.LatestDate.Year < 1 ||
                    scholar.EarliestDate.DayNumber > scholar.LatestDate.DayNumber ||
                    scholar.PoliticsChanceDivisor <= 0 || scholar.MinimumTrustExclusive is < 0 or > 1000 ||
                    scholar.MaximumBaseTrustExclusive is < 1 or > 1001 || scholar.IntelligenceReward < 0 ||
                    scholar.FallbackPoliticsReward < 0 || scholar.BaseTrustReward < 0 || !ValidIds(scholar.RewardTacticIds) ||
                    string.IsNullOrWhiteSpace(scholar.SuccessHistoryKey.Value))
                    throw new ArgumentException("Invalid scholar return event definition.");
            }
            else if (entry is CommunitySearchEventDefinition community)
            {
                community.Validate(Places.Keys.ToHashSet());
                if (community is CommemorationSearchEventDefinition memorial)
                    foreach (var site in memorial.Sites) _ = community.Candidate(site.ConsumptionKey);
                else _ = community.Candidate(null);
            }
            else if (entry is ConflictSearchEventDefinition conflict)
            {
                _ = conflict.Candidate(null);
                conflict.Validate(Places.Keys.ToHashSet());
            }
            else if (entry is MerchantInvestmentDefinition merchant)
            {
                _ = merchant.Candidate(null);
                if (merchant.Consumption != EventConsumption.None || merchant.Categories.IsDefaultOrEmpty ||
                    merchant.Categories.Any(c => c is null || string.IsNullOrWhiteSpace(c.Id) || c.PlaceIds.IsDefaultOrEmpty || !ValidIds(c.PlaceIds) ||
                        c.PlaceIds.Any(id => !Places.ContainsKey(id)) || c.RewardResource is not (ResourceKind.Money or ResourceKind.Food) || string.IsNullOrWhiteSpace(c.BanHistoryKey.Value)) ||
                    merchant.Categories.Select(c => c.Id).Distinct().Count() != merchant.Categories.Length ||
                    merchant.Categories.Select(c => c.BanHistoryKey).Distinct().Count() != merchant.Categories.Length ||
                    merchant.Categories.SelectMany(c => c.PlaceIds).Distinct().Count() != merchant.Categories.Sum(c => c.PlaceIds.Length) ||
                    merchant.PoliticsChanceDivisor <= 0 || merchant.MinimumBaseTrustExclusive is < 0 or >= 1000 || merchant.MinimumInvestment == 0 ||
                    merchant.InvestmentBalanceDivisor == 0 || merchant.MinimumSuccessChance is < 0 or > 100 ||
                    merchant.ReturnNumerator < 0 || merchant.ReturnDenominator <= 0 || merchant.PoliticsReturnMultiplier < 0 || merchant.ExecutionTrustPenalty < 0)
                    throw new ArgumentException("Invalid merchant investment definition.");
            }
            else if (entry is TigerSearchEventDefinition tiger)
            {
                _ = tiger.Candidate(null);
                if (tiger.Consumption != EventConsumption.None || !ValidIds(tiger.ProvinceIds) || tiger.ProvinceIds.IsEmpty ||
                    tiger.ProvinceIds.Any(id => cityProvinces is null || !cityProvinces.Values.Contains(id)) ||
                    tiger.WarChanceDivisor <= 0 || tiger.MaximumBaseTrustExclusive is < 1 or > 1001 ||
                    tiger.MaximumInjuryExclusive is < 1 or > 15 || tiger.MinimumBattleChance is < 0 or > 100 ||
                    tiger.WarReward < 0 || tiger.BaseTrustReward < 0 || tiger.BaseTrustPenalty < 0 || tiger.DefeatInjury is < 0 or > 14)
                    throw new ArgumentException($"Invalid tiger event definition: provinces=[{string.Join(',', tiger.ProvinceIds)}] " +
                        $"cityProvinces=[{string.Join(',', (cityProvinces?.Values ?? []).Distinct().Order())}].");
            }
            else if (entry is BeastSearchEventDefinition beast)
            {
                if (beast.Sites.IsDefaultOrEmpty || beast.Sites.Any(s => s is null || !Places.ContainsKey(s.PlaceId) || !ValidIds(s.RewardTacticIds)) ||
                    beast.Sites.Select(s => s.PlaceId).Distinct().Count() != beast.Sites.Length ||
                    !ValidIds(beast.BattleTacticIds) || beast.WarChanceDivisor <= 0 || beast.WarReward < 0 ||
                    beast.BaseTrustReward < 0 || beast.DefeatInjury is < 0 or > 14)
                    throw new ArgumentException("Invalid beast event definition.");
                foreach (var site in beast.Sites) _ = beast.Candidate(site.ConsumptionKey);
            }
            else
                throw new ArgumentException("Invalid search event definition.");
        }
        TacticCourses = (tacticCourses ?? []).ToImmutableDictionary(c => c.CityId, c => c.TacticId);
        if (TacticCourses.Any(c => !Places.ContainsKey(c.Key) || c.Value < 0)) throw new ArgumentException("Invalid tactic course.");
        RegionCities = (regionCities ?? ImmutableDictionary<int, int>.Empty).ToImmutableDictionary();
        CityConnections = (cityConnections ?? []).ToImmutableArray();
        CityProvinces = (cityProvinces ?? ImmutableDictionary<int, int>.Empty).ToImmutableDictionary();
        if (Places.Values.Any(p => p.Id < 0 || p.Position.X < 0 || p.Position.Y < 0)) throw new ArgumentException("Invalid personnel place.");
        if (CityProvinces.Any(p => !Places.ContainsKey(p.Key) || p.Value < 0) ||
            RegionCities.Any(p => p.Key < 0 || !Places.ContainsKey(p.Value)) ||
            CityConnections.Any(c => c.FromCityId == c.ToCityId || !RegionCities.Values.Contains(c.FromCityId) || !RegionCities.Values.Contains(c.ToCityId)) ||
            CityConnections.Distinct().Count() != CityConnections.Length)
            throw new ArgumentException("Invalid personnel geography.");
    }

    public ImmutableDictionary<int, int> TacticCourses { get; }
    public ImmutableDictionary<string, SearchEventDefinition> SearchEvents { get; }
    public ImmutableDictionary<int, PersonPlace> Places { get; }
    public ImmutableDictionary<int, int> RegionCities { get; }
    public ImmutableArray<CityConnection> CityConnections { get; }
    public ImmutableDictionary<int, int> CityProvinces { get; }

    private static bool ValidIds(ImmutableArray<int> values) => !values.IsDefault &&
        values.All(id => id >= 0) && values.Distinct().Count() == values.Length;

    /// <summary>Search territory follows the place owner, or its associated city when the place is unoccupied.</summary>
    public bool CanSearch(IReadOnlyDictionary<int, SettlementState> settlements, int forceId, int destinationId)
    {
        if (!Places.ContainsKey(destinationId) || settlements.TryGetValue(destinationId, out var target) && target.IsDormant) return false;
        if (target?.OwnerId is int owner) return owner == forceId;
        return !RegionCities.TryGetValue(destinationId, out int cityId) ||
            settlements.TryGetValue(cityId, out var city) && !city.IsDormant && (city.OwnerId is null || city.OwnerId == forceId);
    }

    public int JourneyDays(int source, int destination, PersonnelJourneyKind kind)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        var from = Places[source];
        var to = Places[destination];
        int days = JourneyDays(from.Position, to.Position);
        return kind == PersonnelJourneyKind.Search ? Math.Max(10, checked((days + 9) / 10 * 10)) : days;
    }

    public static int JourneyDays(WorldPosition source, WorldPosition destination) =>
        checked((int)((MapCoordinates.Distance(source, destination) + 29) / 30));

    /// <summary>Calendar offset of resolution: the first daily stage consumes one countdown day before testing arrival.</summary>
    public int ResolutionDayOffset(int source, int destination, PersonnelJourneyKind kind) =>
        Math.Max(0, JourneyDays(source, destination, kind) - 1);

    public static int AffinityDistance(OfficerState first, OfficerState second)
    {
        int distance = Math.Abs(first.Affinity - second.Affinity);
        return Math.Min(50, Math.Min(distance, 150 - distance));
    }
}
