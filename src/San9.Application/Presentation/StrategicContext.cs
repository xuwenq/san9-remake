using System.Collections.Immutable;
using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

public sealed record StrategicContextPrompt(string Role, int ActorId, int RulerId, int ForceId,
    int? PlaceId = null, int? CityId = null, int? OtherOfficerId = null, int? TreasureId = null,
    int? EnemyForceId = null, int? OtherPlaceId = null);
public enum StrategicClueKind { Person, Treasure }
public sealed record StrategicClue(StrategicClueKind Kind, GameClock Clock, int? OfficerId, int? TreasureId, int PlaceId, bool RegionOnly);
public sealed record CapturedOfficerReport(int OfficerId, int CaptorId);
public sealed record DefectedOfficerReport(int OfficerId, int RecipientId);
public sealed record DepartedOfficerReport(int OfficerId);
public sealed record StrategicContextState(GameClock? Clock, ImmutableArray<int> ReportedEnemyUnits,
    ImmutableArray<StrategicContextPrompt> Prompts, ImmutableArray<StrategicClue> Clues)
{
    public static StrategicContextState Empty => new(null, [], [], []);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<CapturedOfficerReport>? Captures { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<DefectedOfficerReport>? Defections { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<DepartedOfficerReport>? Departures { get; init; }
}

/// <summary>Once-per-strategy-entry publication owned by the session, including authorized hidden-location clues.</summary>
public static class StrategicContext
{
    // Publication history is not an executable world reference. Keep resolvable historical
    // identities (including treasures no longer placed in the world) and omit unusable entries.
    internal static ImmutableDictionary<int, StrategicContextState> RestorePublications(StrategySnapshot view,
        ImmutableDictionary<int, StrategicContextState>? saved)
    {
        if (saved is null || saved.IsEmpty) return ImmutableDictionary<int, StrategicContextState>.Empty;
        var world = view.World;
        var players = world.Simulation.Controls.Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).ToHashSet();
        var people = world.Officers.Select(p => p.Id).ToHashSet();
        var forces = world.Forces.Select(f => f.Id).ToHashSet();
        var places = world.Settlements.Select(s => s.Id).ToHashSet();
        var visiblePlaces = view.Settlements.Select(s => s.Id).ToHashSet();
        var treasures = view.Information.Treasures.Select(t => t.Id).ToHashSet();
        bool KnownPlace(int id) => places.Contains(id) || view.RegionNameKeys.ContainsKey(id);
        bool DisplayPlace(int? id) => id is null || visiblePlaces.Contains(id.Value) || view.RegionNameKeys.ContainsKey(id.Value);
        bool InCampaign(GameClock clock) => clock.Year > 0 && clock.DayNumber >= world.Simulation.Started.DayNumber &&
            clock.DayNumber <= world.Clock.DayNumber;
        static ImmutableArray<T> Retain<T>(ImmutableArray<T> values, Func<T, bool> valid) =>
            values.IsDefault ? [] : values.All(valid) ? values : values.Where(valid).ToImmutableArray();

        var result = ImmutableDictionary.CreateBuilder<int, StrategicContextState>();
        foreach (var (forceId, state) in saved)
        {
            if (!players.Contains(forceId) || state is null) continue;
            var captures = state.Captures is { } pending
                ? Retain(pending, report => report is not null && people.Contains(report.OfficerId) &&
                    report.CaptorId != forceId && forces.Contains(report.CaptorId))
                : [];
            ImmutableArray<CapturedOfficerReport>? pendingReports = captures.IsEmpty ? null : captures;
            var defections = state.Defections is { } departed
                ? Retain(departed, report => report is not null && people.Contains(report.OfficerId) &&
                    report.RecipientId != forceId && forces.Contains(report.RecipientId))
                : [];
            ImmutableArray<DefectedOfficerReport>? pendingDefections = defections.IsEmpty ? null : defections;
            var departures = state.Departures is { } leaving
                ? Retain(leaving, report => report is not null && people.Contains(report.OfficerId))
                : [];
            ImmutableArray<DepartedOfficerReport>? pendingDepartures = departures.IsEmpty ? null : departures;
            if (state.Clock is not { } clock || !clock.IsXunBoundary || !InCampaign(clock))
            {
                result[forceId] = StrategicContextState.Empty with { Captures = pendingReports, Defections = pendingDefections,
                    Departures = pendingDepartures };
                continue;
            }
            var reported = Retain(state.ReportedEnemyUnits, id => id >= 0);
            if (reported.Distinct().Count() != reported.Length) reported = reported.Distinct().ToImmutableArray();
            var prompts = Retain(state.Prompts, p => p is not null && p.ForceId == forceId &&
                ProgressPresentationDefinition.ContextRoles.Contains(p.Role) &&
                people.Contains(p.ActorId) && people.Contains(p.RulerId) &&
                (p.Role is not ("enemy-city" or "enemy-place" or "reinforce-from" or "reinforce-to") ||
                    p.EnemyForceId is int enemy && enemy != forceId) &&
                DisplayPlace(p.PlaceId) && DisplayPlace(p.OtherPlaceId) &&
                (p.CityId is not int city || visiblePlaces.Contains(city)) &&
                (p.EnemyForceId is not int target || forces.Contains(target)) &&
                (p.OtherOfficerId is not int other || people.Contains(other)) &&
                (p.TreasureId is not int treasure || treasures.Contains(treasure)));
            var clues = Retain(state.Clues, c => c is not null && Enum.IsDefined(c.Kind) &&
                (c.Kind != StrategicClueKind.Person || c.TreasureId is null) &&
                (c.Kind != StrategicClueKind.Treasure || c.OfficerId is null) &&
                InCampaign(c.Clock) && KnownPlace(c.PlaceId) &&
                (!c.RegionOnly || c.OfficerId is null && c.TreasureId is null) &&
                (c.OfficerId is not int person || people.Contains(person)) &&
                (c.TreasureId is not int item || treasures.Contains(item)));
            result[forceId] = state with { ReportedEnemyUnits = reported, Prompts = prompts, Clues = clues,
                Captures = pendingReports, Defections = pendingDefections, Departures = pendingDepartures };
        }
        return result.ToImmutable();
    }

    // Keep reports until the affected player has had a strategy turn in which to see them.
    internal static ImmutableDictionary<int, StrategicContextState> TrackOfficerReports(
        ImmutableDictionary<int, StrategicContextState> states, WorldSnapshot before, WorldSnapshot after,
        IReadOnlyList<DomainEvent> events)
    {
        Dictionary<int, int?>? affiliations = null;
        foreach (var fact in events)
        {
            switch (fact)
            {
                case ControlEndedEvent ended when states.TryGetValue(ended.ForceId, out var outgoing):
                    states = states.SetItem(ended.ForceId, outgoing with { Captures = null, Defections = null, Departures = null });
                    break;
                case PersonAffiliationChangedEvent change:
                    (affiliations ??= [])[change.OfficerId] = change.ForceId;
                    if (change is { IsDefection: true, PreviousForceId: int former, ForceId: int recipient } &&
                        former != recipient && after.Simulation.Controls.Any(seat => seat.Kind == ControllerKind.Player && seat.ForceId == former))
                    {
                        var oldState = states.GetValueOrDefault(former, StrategicContextState.Empty);
                        var defections = oldState.Defections ?? [];
                        var departure = new DefectedOfficerReport(change.OfficerId, recipient);
                        if (!defections.Contains(departure))
                            states = states.SetItem(former, oldState with { Defections = defections.Add(departure) });
                    }
                    // 下野：脱籍、但不是倒戈/流放/释放。被俘和挖角各有自己的事件，不会走到这里。
                    else if (change is { IsDefection: false, PreviousForceId: int quit, ForceId: null } &&
                        after.Simulation.Controls.Any(seat => seat.Kind == ControllerKind.Player && seat.ForceId == quit) &&
                        !events.OfType<OfficerExiledEvent>().Any(exile => exile.OfficerId == change.OfficerId) &&
                        !events.OfType<PrisonerReleasedEvent>().Any(release => release.OfficerId == change.OfficerId))
                    {
                        var quitting = states.GetValueOrDefault(quit, StrategicContextState.Empty);
                        var departures = quitting.Departures ?? [];
                        var departed = new DepartedOfficerReport(change.OfficerId);
                        if (!departures.Contains(departed))
                            states = states.SetItem(quit, quitting with { Departures = departures.Add(departed) });
                    }
                    break;
                case OfficerCapturedEvent capture:
                    int? owner = affiliations?.TryGetValue(capture.OfficerId, out int? changedOwner) == true
                        ? changedOwner
                        : (before.Officers.FirstOrDefault(person => person.Id == capture.OfficerId) ??
                            after.Officers.FirstOrDefault(person => person.Id == capture.OfficerId))?.OwnerId;
                    if (owner is not int forceId || forceId == capture.CaptorId ||
                        !after.Simulation.Controls.Any(seat => seat.Kind == ControllerKind.Player && seat.ForceId == forceId))
                        break;
                    var state = states.GetValueOrDefault(forceId, StrategicContextState.Empty);
                    var pending = state.Captures ?? [];
                    var report = new CapturedOfficerReport(capture.OfficerId, capture.CaptorId);
                    if (!pending.Contains(report)) states = states.SetItem(forceId, state with { Captures = pending.Add(report) });
                    break;
            }
        }
        return states;
    }

    internal static IEnumerable<CommandMessage> CaptureReports(StrategicContextState state, StrategySnapshot view, TextCatalog texts)
    {
        if (state.Captures is not { IsDefaultOrEmpty: false } captures || view.PlayerForceId is not int forceId)
            yield break;
        var (speaker, opening) = ReportSpeaker(view, forceId, allowRuler: true);
        foreach (var report in captures)
        {
            var person = view.Officers.FirstOrDefault(item => item.Id == report.OfficerId);
            var captor = view.Forces.FirstOrDefault(item => item.Id == report.CaptorId);
            if (person is null) continue;
            string enemy = captor is null ? "敌军" : texts.Resolve(captor.NameKey);
            yield return new(new($"own-officer-captured.{report.OfficerId}.{report.CaptorId}", view.World.Clock,
                MessageMarkup.Escape($"{opening}我军武将{texts.Resolve(person.NameKey)}已被{enemy}俘获。")), speaker, null);
        }
    }

    internal static IEnumerable<CommandMessage> DefectionReports(StrategicContextState state, StrategySnapshot view, TextCatalog texts)
    {
        if (state.Defections is not { IsDefaultOrEmpty: false } defections || view.PlayerForceId is not int forceId)
            yield break;
        var (speaker, opening) = ReportSpeaker(view, forceId);
        var people = view.Officers.ToDictionary(person => person.Id);
        var forces = view.Forces.ToDictionary(force => force.Id);
        foreach (var group in defections.GroupBy(report => report.RecipientId))
        {
            if (!forces.TryGetValue(group.Key, out var recipient)) continue;
            var names = group.Where(report => people.ContainsKey(report.OfficerId))
                .Select(report => texts.Resolve(people[report.OfficerId].NameKey));
            string officers = string.Join("、", names);
            if (officers.Length == 0) continue;
            yield return new(new($"own-officer-defected.{group.Key}", view.World.Clock,
                MessageMarkup.Escape($"{opening}{officers}倒戈向{texts.Resolve(recipient.NameKey)}了！实在可恨！")), speaker, null);
        }
    }

    internal static IEnumerable<CommandMessage> DepartureReports(StrategicContextState state, StrategySnapshot view, TextCatalog texts)
    {
        if (state.Departures is not { IsDefaultOrEmpty: false } departures || view.PlayerForceId is not int forceId)
            yield break;
        var (speaker, opening) = ReportSpeaker(view, forceId);
        var people = view.Officers.ToDictionary(person => person.Id);
        var names = departures.Where(report => people.ContainsKey(report.OfficerId))
            .Select(report => texts.Resolve(people[report.OfficerId].NameKey)).ToArray();
        string officers = string.Join("、", names);
        if (officers.Length == 0) yield break;
        string identity = string.Join("-", departures.Select(report => report.OfficerId).Order());
        yield return new(new($"own-officer-departed.{identity}", view.World.Clock,
            MessageMarkup.Escape($"{opening}{officers}下野离去了。")), speaker, null);
    }

    private static (int? Speaker, string Opening) ReportSpeaker(StrategySnapshot view, int forceId, bool allowRuler = false)
    {
        var force = view.World.Forces.Single(item => item.Id == forceId);
        int? speaker = view.World.Officers.Where(person => person.OwnerId == forceId && person.IsServing && !person.IsDormant &&
                (allowRuler || person.Id != force.LeaderId))
            .OrderBy(person => person.Id != force.AdviserId).ThenBy(person => person.Id == force.LeaderId)
            .ThenBy(person => person.Id).Select(person => (int?)person.Id).FirstOrDefault();
        return (speaker, speaker is int officer && officer != force.LeaderId ? "主公，" : "军报传来，");
    }    public static StrategicContextState Prepare(StrategySnapshot view, StrategicContextState previous,
        Func<int, int>? choose = null)
    {
        if (view.PlayerForceId is null) return StrategicContextState.Empty;
        var world = view.World;
        if (!world.Clock.IsXunBoundary || world.Simulation.Boundary != SimulationBoundary.Stable ||
            world.Clock.DayNumber <= world.Simulation.Started.DayNumber || previous.Clock == world.Clock) return previous;
        var force = world.Forces.Single(f => f.Id == view.PlayerForceId);
        var available = world.Officers.Where(p => !p.IsDormant && p.IsServing && p.OwnerId == force.Id).ToArray();
        var actor = available.FirstOrDefault(p => p.Id == force.AdviserId);
        var ruler = available.FirstOrDefault(p => p.Id == force.LeaderId);
        var reported = previous.ReportedEnemyUnits.Where(id => world.Units.Any(u => u.Id == id)).ToHashSet();
        List<StrategicContextPrompt> prompts = [];
        var clues = previous.Clues;
        if (actor is null || ruler is null) return Finish();
        var random = new StableRandom(StableRandom.DeriveSeed(world.Simulation.InitialSeed,
            FormattableString.Invariant($"strategic-context:{world.Clock.DayNumber}:{force.Id}")));
        int Pick(int length) => choose?.Invoke(length) ?? (int)(random.NextUInt64() % (ulong)length);
        bool Chance(int chance) => Pick(100) < Math.Clamp(chance, 0, 100);
        void Add(string role, int? place = null, int? city = null, int? other = null, int? treasure = null,
            int? enemy = null, int? otherPlace = null, int? speaker = null) => prompts.Add(new(role, speaker ?? actor.Id,
                ruler.Id, force.Id, place, city, other, treasure, enemy, otherPlace));
        int City(int place) => view.Settlements.Any(s => s.Id == place && s.Kind == SettlementKind.City) ? place : view.RegionCityIds[place];
        var owned = view.Settlements.Where(s => s.OwnerId == force.Id && !s.IsDestroyed && !s.IsUnderConstruction).ToArray();
        var threats = world.Units.Where(u => u.OwnerId != force.Id && !u.IsEmbedded && !u.IsPersonnel && u.FormationId is not null &&
            u.EffectiveOrderClass == UnitOrderClass.Military && !reported.Contains(u.Id) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int target } && owned.Any(s => s.Id == target))
            .OrderByDescending(u => u.Soldiers).ThenBy(u => u.Id).ToArray();
        foreach (var enemyGroup in threats.GroupBy(u => (u.EffectiveOrder!.SettlementId,u.OwnerId)))
        {
            var enemy = enemyGroup.First();
            var place = owned.Single(s => s.Id == enemy.EffectiveOrder!.SettlementId);
            foreach (var unit in enemyGroup) reported.Add(unit.Id);
            Add(place.Kind == SettlementKind.City ? "enemy-city" : "enemy-place", place.Id, City(place.Id), enemy: enemy.OwnerId);
            var local = available.Where(p => p.Id != actor.Id && p.SettlementId == place.Id).ToArray();
            string? reaction = null;
            OfficerState[] candidates = [];
            void Select(string role, Func<OfficerState, bool> predicate)
            { var pool = local.Where(predicate).ToArray(); if (pool.Length > 0) { reaction = role; candidates = pool; } }
            if (place.Soldiers <= 1000 && place.Soldiers <= enemy.Soldiers)
                Select("defense-desperate", p => p.Personality == 3);
            var military = view.MilitaryRules;
            var formation = military?.Formation(enemy);
            bool strong = place.Soldiers >= 3000 && 3L * place.Soldiers >= enemy.Soldiers;
            if (reaction is null && strong && place.Kind == SettlementKind.City && formation?.TravelMode == TravelMode.Water)
                Select("defense-rockfall", p => p.Personality <= 1 && p.TacticProficiencies[4] > 300 &&
                    p.LearnedTactics.Any(id => military!.Tactics[id].FacilityAttack?.UsesRockfallPower == true));
            if (reaction is null && strong && formation?.Attack?.DamagesWalls == true)
                Select("defense-siege", p => p.Personality <= 1);
            if (reaction is null && 3L * place.Soldiers <= enemy.Soldiers && enemy.Soldiers >= 5000)
            {
                bool defended = place.Kind == SettlementKind.City || world.Settlements.Single(s => s.Id == place.Id).CanHostPersons;
                if (!defended || place.Durability > place.MaxDurability / 5)
                    Select(defended ? "defense-city" : "defense-place", p => p.Personality >= 2);
            }
            if (reaction is null && strong) Select("defense-counterattack", p => p.Personality <= 1);
            if (reaction is not null) Add(reaction, place.Id, City(place.Id), speaker: candidates[Pick(candidates.Length)].Id);
        }
        if (prompts.Count > 0) return Finish();
        int intelligence = view.Officers.Single(p => p.Id == actor.Id).Abilities.Intelligence;
        if (!Chance(10 + Math.Max(0,intelligence - 70) + Math.Max(0,intelligence - 90))) return Finish();
        if (world.Clock.Boundary.Quarter)
        {
            var borders = view.TerritoryConnections();
            SettlementView[] Neighbors(SettlementView source) => owned.Where(s => s.Id != source.Id && world.Settlements.Single(p => p.Id == s.Id).CanHostPersons &&
                borders.Any(b => b.FromRegionId == source.Id && b.ToRegionId == s.Id || b.ToRegionId == source.Id && b.FromRegionId == s.Id)).ToArray();
            // Compare hostile garrisons with adjacent player-owned places, without requiring an active attack.
            var enemies = view.Settlements.Where(s => s.OwnerId is int owner &&
                MilitaryDiplomacy.AutomaticEnemy(world,force.Id,owner) && !s.IsDestroyed && !s.IsUnderConstruction &&
                world.Settlements.Single(p => p.Id == s.Id).CanHostPersons && Neighbors(s).Length > 0)
                .OrderByDescending(s => s.Soldiers).ThenBy(s => s.Id).ToArray();
            var largest = enemies.FirstOrDefault();
            if (largest is { Soldiers: >= 20000 } && Neighbors(largest).OrderBy(s => s.Soldiers).FirstOrDefault() is { } weak &&
                3L * weak.Soldiers <= largest.Soldiers)
            { Add("reinforce-from", largest.Id, City(largest.Id), enemy: largest.OwnerId, otherPlace: weak.Id); return Finish(); }
            var undefended = enemies.FirstOrDefault(s => !world.Units.Any(u => u.OwnerId == force.Id && u.ServicePlaceId == s.Id));
            if (undefended is not null && Neighbors(undefended).OrderByDescending(s => s.Soldiers).FirstOrDefault() is { } strongNeighbor &&
                strongNeighbor.Soldiers >= 3L * undefended.Soldiers)
            { Add("reinforce-to", undefended.Id, City(undefended.Id), enemy: undefended.OwnerId, otherPlace: strongNeighbor.Id); return Finish(); }
            var outlook = view.PlayerEconomicOutlook;
            if (outlook?.Food.Sufficient == false) { Add("food-shortage"); return Finish(); }
            if (outlook?.Money.Sufficient == false) { Add("money-shortage"); return Finish(); }
        }
        var settlements = world.Settlements.ToDictionary(s => s.Id);
        bool EligiblePlace(int id) => view.Rules.Personnel.CanSearch(settlements, force.Id, id);
        int accuracy = Math.Min(100,60 + Math.Max(0,intelligence - 70) + Math.Max(0,intelligence - 90));
        bool Accurate(int place) => new StableRandom(StableRandom.DeriveSeed(world.Simulation.InitialSeed,
            FormattableString.Invariant($"strategic-clue-accuracy:{place}"))).NextUInt64() % 100 < (ulong)accuracy;
        bool Hint(string subject, int location, int? officer = null, int? treasure = null)
        {
            if (!Accurate(location) || !Chance(50)) return false;
            bool city = view.Settlements.Any(s => s.Id == location && s.Kind == SettlementKind.City);
            string role = subject + (intelligence >= 100 ? city ? "-city" : "-place" :
                intelligence >= 90 ? city ? "-city-anonymous" : "-place-anonymous" : "-region");
            Add(role, location, City(location), other: officer, treasure: treasure);
            var clue = new StrategicClue(subject == "person" ? StrategicClueKind.Person : StrategicClueKind.Treasure,world.Clock,intelligence >= 100 ? officer : null,
                intelligence >= 100 ? treasure : null,intelligence < 90 ? City(location) : location,intelligence < 90);
            if (!clues.Any(c => c.Kind == clue.Kind && c.OfficerId == clue.OfficerId && c.TreasureId == clue.TreasureId && c.PlaceId == clue.PlaceId && c.RegionOnly == clue.RegionOnly))
                clues = clues.Add(clue);
            return true;
        }
        var hidden = world.Officers.Where(p => !p.IsDormant && p.Status == OfficerStatus.Undiscovered &&
            (p.SettlementId ?? p.RegionId) is int place && EligiblePlace(place)).OrderBy(p => p.Id).ToArray();
        if (hidden.Length > 0)
        { var person = hidden[Pick(hidden.Length)]; if (Hint("person",(person.SettlementId ?? person.RegionId)!.Value,officer: person.Id)) return Finish(); }
        var buried = world.Treasures.Where(t => t.RegionId is int place && EligiblePlace(place)).OrderBy(t => t.Id).ToArray();
        if (buried.Length > 0)
        { var item = buried[Pick(buried.Length)]; if (Hint("treasure",item.RegionId!.Value,treasure: item.Id)) return Finish(); }
        if (world.Clock.Boundary.Quarter && NaturalMortality.Enabled(world.Simulation, view.Companion))
        {
            var aging = available.Where(p => p.BirthYear > 0 && NaturalMortality.Chance(world.Clock.Year,p) > 0).OrderBy(p => p.Id).ToArray();
            if (aging.Length > 0 && Chance(50))
            { var person = aging[Pick(aging.Length)]; Add(person.Id == ruler.Id ? "ruler-health" : person.Id == actor.Id ? "adviser-health" : "officer-health", other: person.Id); }
        }
        return Finish();

        StrategicContextState Finish() => new(world.Clock, reported.Order().ToImmutableArray(), prompts.ToImmutableArray(), clues)
            { Captures = previous.Captures, Defections = previous.Defections, Departures = previous.Departures };
    }

    public static IReadOnlyList<CommandMessage> Produce(StrategicContextState state, StrategySnapshot view, WorldMessageContext context,
        TextCatalog texts, ProgressPresentationDefinition content)
    {
        if (state.Clock is not { } clock) return [];
        return state.Prompts.Where(prompt => !view.Companion.InfiniteLifespan ||
            prompt.Role is not ("ruler-health" or "adviser-health" or "officer-health")).Select((prompt,index) =>
        {
            Dictionary<string,MessageBinding> values = new()
            {
                ["actor"] = ProgressMessageProducer.Person(prompt.ActorId), ["ruler"] = ProgressMessageProducer.Person(prompt.RulerId),
                ["force"] = ProgressMessageProducer.Force(prompt.ForceId)
            };
            void Add(string role,int? id,MessageEntityKind kind) { if (id is int value) values[role] = MessageBinding.Reference(kind,value); }
            Add("other",prompt.OtherOfficerId,MessageEntityKind.Person); Add("treasure",prompt.TreasureId,MessageEntityKind.Treasure);
            MessageEntityKind PlaceKind(int? id) => view.Settlements.Any(s => s.Id == id) ? MessageEntityKind.Settlement : MessageEntityKind.Region;
            Add("place",prompt.PlaceId,PlaceKind(prompt.PlaceId)); Add("city",prompt.CityId,MessageEntityKind.Settlement);
            Add("other-place",prompt.OtherPlaceId,PlaceKind(prompt.OtherPlaceId)); Add("enemy-force",prompt.EnemyForceId,MessageEntityKind.Force);
            // Constructed and fixed settlements use the settlement contract; unbuilt locations remain regions.
            var definition = content.Context[prompt.Role];
            var random = new StableRandom(StableRandom.DeriveSeed((ulong)clock.DayNumber,$"context-text:{prompt.ForceId}:{index}"));
            // Strategy-entry advice is dialogue; disclosed clues are retained in the session, not the execution log.
            return ProgressMessageProducer.Produce(definition,context.AtOccurrence(clock),texts,values,n => (int)(random.NextUInt64() % (ulong)n));
        }).ToArray();
    }
}
