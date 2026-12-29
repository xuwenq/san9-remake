using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

public enum MushuAiGroup
{
    Unassigned,
    /// <summary>战略优待组。</summary>
    Favored,
    /// <summary>行动收敛组。</summary>
    ReducedActivity
}
public sealed record MushuAiForceState(int ForceId, long SchedulingKey, MushuAiGroup Group);
public sealed record MushuAiCorpsState(int CorpsId, OriginalAiMode Mode, int? TargetForceId, int? TargetSettlementId);
public sealed record OriginalAiRelayPlan(int TargetId, int CityId, GameClock Expires);
public sealed record OriginalAiObservedGarrison(int OwnerId, uint Soldiers, long ReadyCapacity, long NextXunCapacity);
public sealed record OriginalAiAssaultObservation(GameClock Clock,
    ImmutableDictionary<int, OriginalAiObservedGarrison> Garrisons, ImmutableArray<UnitState> Units);

public sealed record MushuAiState
{
    public const string CurrentVersion = "original-complete-v1";
    // Unstable boundaries cannot be saved. The immutable cursor is copied with the session transaction.
    [JsonIgnore] internal OriginalAiContinuation? Continuation { get; init; }
    [JsonRequired] public string Version { get; init; } = CurrentVersion;
    [JsonRequired] public OriginalAiDefinition Policy { get; init; } = OriginalAiDefinition.Default;
    [JsonRequired] public GameClock? PreparedClock { get; init; }
    [JsonRequired] public GameClock? RankedClock { get; init; }
    [JsonRequired] public ImmutableArray<MushuAiForceState> Forces { get; init; } = [];
    /// <summary>Full rank order, highest first. Position is the stable snapshot rank, not current prestige.</summary>
    [JsonRequired] public ImmutableArray<int> DiplomaticOrder { get; init; } = [];
    [JsonRequired] public ImmutableArray<MushuAiCorpsState> Corps { get; init; } = [];
    [JsonRequired] public long NextSchedulingKey { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public OriginalAiAssaultObservation? AssaultObservation { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public WorldSnapshot? TurnOpening { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<int, OriginalAiRelayPlan>? RelayPlans { get; init; }

    internal MushuAiState ObserveTurnOpening(WorldSnapshot world, GovernanceRulebook governance)
    {
        if (MushuTuning.LiveEnemyInformation) return this;
        if (TurnOpening?.Clock == world.Clock || !world.Clock.IsXunBoundary ||
            world.Simulation.Boundary != SimulationBoundary.Stable || world.Simulation.ActiveControl != 0) return this;
        if (AssaultObservation is { } legacy && legacy.Clock == world.Clock &&
            (world.Officers.Any(p => p.Acted || p.RewardedThisXun) ||
             world.Units.Any(u => u.CommandedThisXun) ||
             world.Settlements.Any(s => legacy.Garrisons.TryGetValue(s.Id, out var garrison) &&
                (garrison.OwnerId != s.OwnerId || garrison.Soldiers != s.Soldiers)))) return this;
        return this with { TurnOpening = world, AssaultObservation = CaptureAssaultDefense(world, governance) };
    }

    private static OriginalAiAssaultObservation CaptureAssaultDefense(WorldSnapshot world, GovernanceRulebook governance)
    {
        var forces = world.Forces.ToDictionary(f => f.Id);
        var tasks = world.Simulation.Tasks.ToLookup(t => t.OfficerId);
        var nextXun = world.Clock.Advance();
        var officers = world.Officers.Where(p => p.SettlementId.HasValue && p.IsServing && !p.IsDormant && p.UnitId is null &&
                tasks[p.Id].All(t => t.Due.DayNumber <= nextXun.DayNumber &&
                    t.Journey is { DestinationPlaceId: var home } journey && home == p.SettlementId &&
                    (journey.ReturnLeg is not null || t.Kind == "personnel-search" && journey.Route.Origin == journey.Route.Destination)))
            .ToLookup(p => p.SettlementId!.Value);
        var garrisons = world.Settlements.Where(s => s.OwnerId.HasValue && !s.IsDormant && !s.IsDestroyed && s.CanHostPersons)
            .ToImmutableDictionary(s => s.Id, s =>
            {
                var force = forces[s.OwnerId!.Value];
                var roster = officers[s.Id].Where(p => p.OwnerId == force.Id)
                    .Select(p => (Officer: p, Capacity: (long)CommanderCapacity.Read(force, p, governance))).ToArray();
                return new OriginalAiObservedGarrison(force.Id, s.Soldiers,
                    roster.Where(p => !p.Officer.Acted && !tasks[p.Officer.Id].Any()).Sum(p => p.Capacity),
                    roster.Sum(p => p.Capacity));
            });
        return new(world.Clock, garrisons,
            world.Units.Where(u => u.HasEnteredDailyCycle && !u.IsEmbedded && !u.IsPersonnel && u.FormationId is not null).ToImmutableArray());
    }

    internal static MushuAiState Create(ScenarioInitialState content)
    {
        long next = content.Forces.Select(f => f.AutomaticSchedulingKey ?? -1).DefaultIfEmpty(-1).Max() + 1;
        var forces = content.Forces.OrderBy(f => f.Id).Select(f => new MushuAiForceState(f.Id,
            f.AutomaticSchedulingKey ?? checked(next++), MushuAiGroup.Unassigned)).ToImmutableArray();
        return new() { Policy = MushuPolicy(content.OriginalAi), Forces = forces, NextSchedulingKey = next };
    }

    /// <summary>老兵AI（原木梳）固定采用 R1.56 的人事节奏（招揽/策反/离间 90/20 → 60/10）；仅在剧本保持默认值时覆盖，不改共享内容。</summary>
    private static OriginalAiDefinition MushuPolicy(OriginalAiDefinition source)
    {
        static OriginalAiWorkRule Faster(OriginalAiWorkRule rule) =>
            rule.OpeningWaitDays == 90 && rule.PeriodDays == 20
                ? rule with { OpeningWaitDays = 60, PeriodDays = 10 }
                : rule;
        return source with
        {
            WorkRules = source.WorkRules
                .SetItem(OriginalAiWork.RecruitLocal, Faster(source.WorkRules[OriginalAiWork.RecruitLocal]))
                .SetItem(OriginalAiWork.RecruitEnemy, Faster(source.WorkRules[OriginalAiWork.RecruitEnemy]))
                .SetItem(OriginalAiWork.Alienate, Faster(source.WorkRules[OriginalAiWork.Alienate]))
        };
    }

    internal MushuAiState Reconcile(WorldSnapshot world)
    {
        long next = NextSchedulingKey;
        var known = Forces.Select(f => f.ForceId).ToHashSet();
        var corps = world.Corps.ToDictionary(c => c.Id);
        var forces = world.Forces.Where(f => !f.IsDormant && !f.IsEliminated).Select(f => f.Id).ToHashSet();
        var places = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed).ToDictionary(s => s.Id);
        MushuAiCorpsState ReconcileCorps(MushuAiCorpsState state)
        {
            int owner = corps[state.CorpsId].OwnerId;
            bool invalidForce = state.TargetForceId is int target && (target == owner || !forces.Contains(target));
            bool invalidPlace = state.TargetSettlementId is int place &&
                (!places.TryGetValue(place, out var settlement) || settlement.OwnerId == owner);
            return invalidForce || invalidPlace ? new(state.CorpsId, OriginalAiMode.General, null, null) : state;
        }
        var relayPlans = RelayPlans?.Where(p => forces.Contains(p.Key) && p.Value.Expires.DayNumber >= world.Clock.DayNumber &&
            places.GetValueOrDefault(p.Value.TargetId)?.OwnerId == p.Key &&
            places.GetValueOrDefault(p.Value.CityId)?.OwnerId == p.Key).ToImmutableDictionary();
        return this with
        {
            Forces = Forces.AddRange(world.Forces.Where(f => !known.Contains(f.Id))
                .Select(f => new MushuAiForceState(f.Id, checked(next++), MushuAiGroup.Unassigned))),
            NextSchedulingKey = next,
            RelayPlans = relayPlans is { IsEmpty: false } ? relayPlans : null,
            Corps = Corps.Where(c => corps.ContainsKey(c.CorpsId)).Select(ReconcileCorps).ToImmutableArray(),
        };
    }

    internal MushuAiState Restore(WorldSnapshot world, ScenarioInitialState content)
    {
        // Legacy R1.14 saves can contain both a force and a city on a TargetSettlement corps.
        // Normalize the pair before validation so existing campaigns remain loadable.
        var corps = Corps.IsDefault ? Corps : Corps.Select(c => c.Mode switch
        {
            OriginalAiMode.TargetForce => c with { TargetSettlementId = null },
            OriginalAiMode.TargetSettlement => c with { TargetForceId = null },
            _ => c with { TargetForceId = null, TargetSettlementId = null }
        }).ToImmutableArray();
        if (Version != CurrentVersion || Policy is null || Forces.IsDefault || corps.IsDefault || DiplomaticOrder.IsDefault ||
            Forces.Select(f => f.ForceId).Distinct().Count() != Forces.Length || Forces.Select(f => f.SchedulingKey).Distinct().Count() != Forces.Length ||
            Forces.Any(f => !world.Forces.Any(w => w.Id == f.ForceId) || f.SchedulingKey < 0 || f.SchedulingKey >= NextSchedulingKey || !Enum.IsDefined(f.Group)) ||
            world.Forces.Any(f => !Forces.Any(w => w.ForceId == f.Id)) ||
            corps.Select(c => c.CorpsId).Distinct().Count() != corps.Length ||
            corps.Any(c => c.CorpsId < 0 || !Enum.IsDefined(c.Mode) ||
                (c.Mode == OriginalAiMode.TargetForce) != (c.TargetForceId is not null) ||
                (c.Mode == OriginalAiMode.TargetSettlement) != (c.TargetSettlementId is not null)) ||
            DiplomaticOrder.Distinct().Count() != DiplomaticOrder.Length || DiplomaticOrder.Any(id => !world.Forces.Any(f => f.Id == id)) ||
            PreparedClock is { } p && (!p.IsXunBoundary || p.DayNumber > world.Clock.DayNumber) ||
            RankedClock is { } r && (!r.IsXunBoundary || r.DayNumber > world.Clock.DayNumber) ||
            RankedClock is null && !DiplomaticOrder.IsEmpty ||
            RelayPlans?.Any(p => p.Value is null || p.Value.TargetId == p.Value.CityId ||
                !p.Value.Expires.IsXunBoundary || p.Value.Expires.DayNumber > world.Clock.Advance().Advance().DayNumber ||
                !world.Forces.Any(f => f.Id == p.Key) || !world.Settlements.Any(s => s.Id == p.Value.TargetId) ||
                !world.Settlements.Any(s => s.Id == p.Value.CityId && s.Kind == SettlementKind.City)) == true ||
            TurnOpening is { } opening && (!opening.Clock.IsXunBoundary || opening.Clock.DayNumber > world.Clock.DayNumber ||
                opening.Simulation is not { Boundary: SimulationBoundary.Stable, ActiveControl: 0 } ||
                opening.Revision < 0 || opening.Revision > world.Revision ||
                opening.Forces is null || opening.Settlements is null || opening.Officers is null || opening.Units is null ||
                opening.Corps is null || opening.Treasures is null || opening.Relations is null) ||
            AssaultObservation is { } observed && (!observed.Clock.IsXunBoundary || observed.Clock.DayNumber > world.Clock.DayNumber ||
                observed.Garrisons is null || observed.Garrisons.Values.Any(g => g is null ||
                    g.ReadyCapacity < 0 || g.NextXunCapacity < g.ReadyCapacity) ||
                observed.Units.IsDefault || observed.Units.Select(u => u.Id).Distinct().Count() != observed.Units.Length))
            throw new ArgumentException("Invalid original AI state.");
        if (TurnOpening is { } turnOpening)
            _ = WorldState.Restore(turnOpening, content.DefaultLoyalty);
        try
        {
            Policy.ValidateStructure();
            if (Policy.Military is null) throw new InvalidDataException("Missing saved military policy.");
            Policy.Military.ValidateStructure();
            var people = world.Officers.Select(o => o.Id).ToHashSet();
            var formations = content.Military?.Formations.ToDictionary(f => f.Id) ?? [];
            var facilities = content.Military?.Facilities.Select(f => f.Id).ToHashSet() ?? [];
            var terrains = content.Military?.Terrains.Select(t => t.Id).ToHashSet() ?? [];
            bool IsLand(int id) => formations.TryGetValue(id, out var formation) && formation.TravelMode == TravelMode.Land;
            bool IsWater(int id) => formations.TryGetValue(id, out var formation) && formation.TravelMode == TravelMode.Water;
            var military = Policy.Military;
            // Saved numeric strategy parameters remain authoritative; stale optional references
            // are removed without discarding force scheduling, rank order or valid strategies.
            var restoredPolicy = Policy with
            {
                PreferredStrategyRulerIds = Policy.PreferredStrategyRulerIds.Where(people.Contains).ToImmutableArray(),
                DiplomacyFacilityPriorities = Policy.DiplomacyFacilityPriorities.Where(p => facilities.Contains(p.Key)).ToImmutableDictionary(),
                Military = military with
                {
                    Formations = military.Formations.Where(p => IsLand(p.Value)).ToImmutableDictionary(),
                    NavalPriority = military.NavalPriority.Where(IsWater).ToImmutableArray(),
                    OrdinaryFacilityIds = military.OrdinaryFacilityIds.Where(facilities.Contains).ToImmutableArray(),
                    AggressiveRulerIds = military.AggressiveRulerIds.Where(people.Contains).ToImmutableArray(),
                    FortifiedFacilityIds = military.FortifiedFacilityIds.Where(facilities.Contains).ToImmutableArray(),
                    RouteObstacleFacilityIds = military.RouteObstacleFacilityIds.Where(facilities.Contains).ToImmutableArray(),
                    SlowTerrainIds = military.SlowTerrainIds.Where(terrains.Contains).ToImmutableArray(),
                    FrontierFacilityReserves = military.FrontierFacilityReserves.Where(p => facilities.Contains(p.Key)).ToImmutableDictionary(),
                    HarborReliefTacticId = military.HarborReliefTacticId is int tactic &&
                        content.Military?.Tactics.Any(t => t.Id == tactic) == true ? tactic : null
                }
            };
            return (this with { Policy = restoredPolicy, Corps = corps }).Reconcile(world);
        }
        catch (InvalidDataException error) { throw new ArgumentException("Invalid saved original AI policy.", error); }
    }
}

internal sealed record OriginalAiContinuation(ControlSeat Seat, ImmutableArray<int> Queue, ImmutableArray<int> Seen,
    int WorkIndex, bool Prepared, ulong RandomState, ImmutableDictionary<int, long> Quotas,
    OriginalPrisonerProgress? Prisoners);

internal sealed class OriginalAiRandom
{
    private readonly Func<int, int> _next;
    internal OriginalAiRandom(StableRandom stream) : this(maximum => (int)(stream.NextUInt64() % (ulong)maximum)) { }
    internal OriginalAiRandom(Func<int, int> next) => _next = next;
    internal int Next(int exclusiveMaximum)
    {
        if (exclusiveMaximum < 2) return 0;
        int value = _next(exclusiveMaximum);
        return value >= 0 && value < exclusiveMaximum ? value : throw new InvalidOperationException("Planning draw is outside its range.");
    }
    internal bool Percent(int chance) => Next(100) < chance;
}

internal static class OriginalAiWorkGate
{
    internal static bool Calendar(GameClock clock, GameClock started, long key, OriginalAiWorkRule rule, bool advanced) =>
        clock.DayNumber - started.DayNumber >= (advanced ? rule.OpeningWaitDays / 2 : rule.OpeningWaitDays) &&
        (rule.PeriodDays <= 10 || ((clock.DayNumber % rule.PeriodDays) + key % rule.PeriodDays) % rule.PeriodDays < 10);

    internal static int Attempts(OriginalAiWorkRule rule, bool advanced, MushuAiGroup group)
    {
        // R1.53：小势力不再扣尝试次数——人事是它们唯一的翻盘手段，和强势力同速。
        int coefficient = advanced ? 3 : 2;
        return (int)Math.Clamp((coefficient * (long)rule.MaximumAttempts + 1) / 3, 1, rule.MaximumAttempts);
    }
}
