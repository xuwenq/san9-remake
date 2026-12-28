using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>One military work owns its candidates and forecasts. Only public commands change the world.</summary>
internal sealed partial class OriginalAiMilitary(SimulationEngine engine, ScenarioInitialState content,
    MilitaryRulebook rules, ScenarioRules scenarioRules,
    OriginalAiGeographyContext geographyContext, OriginalAiTerrainRoutes terrainRoutes,
    int corpsId, CommandContext context, OriginalAiRandom random, Func<GameCommand, PreparedDeployment?, bool> submit,
    bool demandCapped = false, bool influenceWeighted = false, bool citiesOnly = false)
{
    // Diagnostic switch (never on in a normal run): SAN9_AI_TRACE=<forceId> writes this force's attack
    // decisions to stderr so a headless A/B can be read back as a decision log instead of guessed from events.
    private static readonly string? TraceForce = System.Environment.GetEnvironmentVariable("SAN9_AI_TRACE");
    private readonly bool citiesOnly = citiesOnly;
    private void Trace(string message)
    {
        if (TraceForce is not null && TraceForce == Owner.ToString(System.Globalization.CultureInfo.InvariantCulture))
            System.Console.Error.WriteLine("[ai] " + message);
    }
    private WorldSnapshot World => engine.Snapshot;
    private bool Advanced => World.Simulation.NewGame.Difficulty == GameDifficulty.Advanced;
    private CorpsState Corps { get { Refresh(); return currentCorps ??= World.Corps.Single(c => c.Id == corpsId); } }
    private int Owner => Corps.OwnerId;
    private ForceState Force { get { Refresh(); return currentForce ??= World.Forces.Single(f => f.Id == Owner); } }
    private OriginalAiMilitaryDefinition Policy => content.OriginalAi.Military;
    private GovernanceRulebook Governance => scenarioRules.Governance;
    private TreasureRulebook Treasures => scenarioRules.Treasures;
    private MilitaryCityNetwork CityNeighbors => scenarioRules.MilitaryCities;
    private EnhancedCampaignPolicy Campaign => demandCapped && influenceWeighted && !Force.IsBarbarian
        ? EnhancedCampaignPolicy.Current : EnhancedCampaignPolicy.Disabled;
    private WorldSnapshot? projected;
    private ImmutableDictionary<int, OfficerAbilities>? abilities;
    private CorpsState? currentCorps;
    private ForceState? currentForce;
    private SettlementState[]? places;
    private SettlementState[]? workSources;
    private Dictionary<int, OfficerState[]>? people;
    private readonly Dictionary<int, OfficerState[]> commandersByPlace = [];
    private readonly Dictionary<int, long> reserves = [];
    private readonly Dictionary<int, (int Land, int? Naval)?> attackFormations = [];
    private Dictionary<int, long>? assignedTroops;
    private MilitaryRouteQueryContext? navigation;
    private SettlementState[]? obstacles;
    private Dictionary<int, SettlementState>? regionBuildings;
    private OriginalAiGeography Geography => geographyContext.Get(World);
    private MilitaryRouteQueryContext Navigation { get { Refresh(); return navigation ??= new(World, rules); } }
    private ImmutableDictionary<int, OfficerAbilities> Abilities { get { Refresh(); return abilities ??= engine.GetAbilities(World); } }
    private readonly Dictionary<(UnitState Unit, MilitaryOrder Order, int? MovingUnit), Route?> routes = [];
    private readonly Dictionary<(int Source, int Land, int? Naval, UnitPolicies Policies), UnitState?> departures = [];
    private readonly Dictionary<int, MilitaryOrder?> orders = [];
    private void Refresh()
    {
        if (ReferenceEquals(projected, World)) return;
        var world = World;
        // Source assessments are local to this work and the exact published world.
        // Successful commands invalidate them; failed candidates share the same inputs.
        workSources = null;
        commandersByPlace.Clear();
        reserves.Clear();
        attackFormations.Clear();
        bool placesChanged = projected is null || projected.Settlements != world.Settlements;
        bool corpsChanged = projected is null || projected.Corps != world.Corps;
        bool ownerChanged = projected is null || corpsChanged &&
            projected.Corps.Single(c => c.Id == corpsId).OwnerId != world.Corps.Single(c => c.Id == corpsId).OwnerId;
        bool officersChanged = projected is null || projected.Officers != world.Officers;
        bool unitsChanged = projected is null || projected.Units != world.Units;
        bool diplomacyChanged = projected is null || projected.Forces != world.Forces || projected.Relations != world.Relations ||
            projected.Simulation.Alliance != world.Simulation.Alliance || projected.Simulation.AttackRequests != world.Simulation.AttackRequests;
        if (officersChanged || projected!.Treasures != world.Treasures) abilities = null;
        if (placesChanged)
        {
            regionBuildings = null;
            obstacles = null;
        }
        if (corpsChanged) currentCorps = null;
        if (diplomacyChanged || corpsChanged) currentForce = null;
        if (placesChanged || corpsChanged) places = null;
        if (officersChanged || corpsChanged || projected!.Simulation.Tasks != world.Simulation.Tasks) people = null;
        if (unitsChanged || corpsChanged) assignedTroops = null;
        // Strategic routes read targets, occupancy and diplomacy, not treasury or acted flags.
        if (placesChanged || unitsChanged || diplomacyChanged || ownerChanged)
        {
            navigation = null;
            routes.Clear();
            departures.Clear();
            orders.Clear();
        }
        projected = world;
    }
    private int attempts, submitted, rejected, empty, paths;
    private bool incomplete;
    private int limit;
    private bool More => attempts < limit && World.Simulation.Boundary == SimulationBoundary.Stable;
    private bool Direct(SettlementState s) => s.OwnerId == Owner && (s.CorpsId == corpsId || s.CorpsId is null && Corps.IsRoot);
    private bool Direct(UnitState u) => u.OwnerId == Owner && (u.CorpsId == corpsId || u.CorpsId is null && Corps.IsRoot);
    private static bool FieldUnit(UnitState u) => !u.IsEmbedded && !u.IsPersonnel && u.FormationId is not null;
    private static bool Active(UnitState u) => FieldUnit(u) &&
        u.Condition is not (UnitCondition.Routed or UnitCondition.Disguised or UnitCondition.NoFormation);
    private static bool Departed(UnitState u) => Active(u) && u.HasEnteredDailyCycle;
    private bool DeploymentCandidate(UnitState u) => Active(u) && (Advanced || u.HasEnteredDailyCycle);
    private SettlementState[] Places
    {
        get
        {
            Refresh();
            return places ??= World.Settlements.Where(s => Direct(s) && !s.IsDormant && !s.IsDestroyed &&
                s.Durability > 0 && s.CanHostPersons && s.Facility?.BuilderUnitId is null).ToArray();
        }
    }
    // Ordinary automatic work uses queried normal status; defensive deployment has its own raw-state gate.
    private SettlementState[] WorkSources
    {
        get { Refresh(); return workSources ??= Places.Where(s => engine.CanStartSettlementWork(s.Id)).ToArray(); }
    }

    private OfficerState[] People(int home)
    {
        Refresh();
        if (people is null)
        {
            var busy = World.Simulation.Tasks.Select(t => t.OfficerId).ToHashSet();
            people = World.Officers.Where(p => !p.IsDormant && p.IsServing && p.OwnerId == Owner &&
                p.SettlementId is not null && p.UnitId is null && !p.Acted && !busy.Contains(p.Id))
                .GroupBy(p => p.SettlementId!.Value).ToDictionary(g => g.Key, g => g.ToArray());
        }
        return people.GetValueOrDefault(home, []);
    }
    private long Assigned(int target)
    {
        Refresh();
        assignedTroops ??= World.Units.Where(u => u.OwnerId == Owner && u.EffectiveOrder?.UnitId is not null)
            .GroupBy(u => u.EffectiveOrder!.UnitId!.Value).ToDictionary(g => g.Key, g => g.Sum(u => (long)u.Soldiers));
        return assignedTroops.GetValueOrDefault(target);
    }
    private OfficerAbilities Ability(OfficerState p) => Abilities[p.Id];
    private OfficerState[] Commanders(IEnumerable<OfficerState> people) => Governance.OrderCommanders(people, Abilities).ToArray();
    private OfficerState[] CommandersAt(int home)
    {
        Refresh();
        if (!commandersByPlace.TryGetValue(home, out var ordered))
            commandersByPlace[home] = ordered = Commanders(People(home));
        return ordered;
    }
    private (int Land, int? Naval)? AttackFormation(int home)
    {
        Refresh();
        if (!attackFormations.TryGetValue(home, out var pair))
            attackFormations[home] = pair = CommandersAt(home).FirstOrDefault() is { } commander ? Basic([commander]) : null;
        return pair;
    }
    private uint Capacity(OfficerState p) => CommanderCapacity.Read(Force, p, Governance);
    private int City(int place) => content.RegionCityIds.GetValueOrDefault(place, place);
    private bool Near(int first, int second) => City(first) == City(second) || CityNeighbors.AreNeighbors(City(first), City(second));
    private bool GroupAttack => engine.Companion.ComputerGroupAttack;
    private bool AggressiveAttacks => engine.Companion.ComputerAggressiveAttacks;
    private bool UnlimitedSortie => engine.Companion.ComputerUnlimitedSortie;
    private bool RelayRelief => engine.Companion.ComputerRelayRelief;
    private bool PlayerFocus => engine.Companion.ComputerFrontierFocusPlayer;
    private bool IsPlayerForce(int? owner) => owner is int id && OriginalAiStrategy.IsPlayerForce(World, id);
    private bool Opponent(int? owner) => owner is int id && (World.Forces.FirstOrDefault(f => f.Id == id)?.IsBarbarian == true
        ? id != Owner : OriginalAiStrategy.IsOpponent(World, Owner, id, engine.Companion));
    private bool Target(SettlementState s) => !s.IsDormant && !s.IsDestroyed && s.OwnerId != Owner &&
        (s.OwnerId is null || OriginalAiStrategy.IsOpponent(World, Owner, s.OwnerId.Value, engine.Companion));
    private bool Fortified(SettlementState s) => s.Kind == SettlementKind.City ||
        rules.TryPlace(s, out var p) && p.FacilityTypeId is int type && Policy.FortifiedFacilityIds.Contains(type);
    private bool BordersPlayer(SettlementState s) => PlayerFocus && World.Settlements.Any(p => p.Id != s.Id &&
        !p.IsDormant && !p.IsDestroyed && IsPlayerForce(p.OwnerId) && Near(s.Id, p.Id));
    private long BuildingReserve(SettlementState s)
    {
        Refresh();
        if (!Geography.Frontier(s.Id, Owner)) return 0;
        long amount = s.Kind == SettlementKind.City ? Policy.FrontierCityReserve : rules.TryPlace(s, out var place) &&
            place.FacilityTypeId is int type ? Policy.FrontierFacilityReserves.GetValueOrDefault(type) : 0;
        if (BordersPlayer(s)) amount = amount * 3 / 2;
        return (Math.Min(150000, amount) + 2499) / 2500 * 2500;
    }
    private long Reserve(SettlementState s)
    {
        Refresh();
        if (!reserves.TryGetValue(s.Id, out long reserve))
        {
            long pressure = Pressure(s.Id).Sum(u => PlayerFocus && IsPlayerForce(u.OwnerId)
                ? (long)u.Soldiers * 3 / 2 : (long)u.Soldiers);
            reserve = Math.Max(Fortified(s) ? 10000L : 0, pressure * 2 / 3);
            if (BordersPlayer(s)) reserve = reserve * 3 / 2;
            // Enhanced strategic balance: the ruler's city is the force's survival anchor.
            // Seeds 1 and 3 lost 42 (or the whole force) after the capital was drained for
            // early attacks. Keep a 30k floor there; original AI is untouched.
            if (citiesOnly && World.Officers.FirstOrDefault(p => p.Id == Force.LeaderId)?.SettlementId == s.Id)
                reserve = Math.Max(reserve, 30000);
            reserves[s.Id] = reserve;
        }
        return reserve;
    }
    private GameCommand Command(Func<Guid, int, long, GameCommand> create)
    {
        long sequence = World.Simulation.NextSequence;
        return create(SimulationIdentity.Command(sequence, Owner), Owner, sequence);
    }
    private bool Send(GameCommand? command, PreparedDeployment? preparation = null)
    {
        attempts++;
        if (command is DeployUnitCommand deploy && preparation is null &&
            engine.PrepareDeployments(context).TryPrepare(deploy, out preparation) != CommandRejection.None)
            command = null;
        if (command is null) { empty++; return false; }
        if (!submit(command, preparation)) { rejected++; return false; }
        submitted++;
        return true;
    }
    private bool Legal(GameCommand command) => engine.GetPreparationEligibility(context, command) == CommandRejection.None;
    internal static bool Handles(OriginalAiWork work) => work is OriginalAiWork.Attack or OriginalAiWork.FulfillRequest or
        OriginalAiWork.Deploy or OriginalAiWork.Retreat or OriginalAiWork.Transport;

    internal OriginalAiWorkReport Run(OriginalAiWork work, int maximumAttempts, OriginalAiState state, OriginalAiCorpsState strategy)
    {
        using var diagnostics = new PathSearchDiagnostics();
        attempts = submitted = rejected = empty = paths = 0; incomplete = false; limit = maximumAttempts;
        switch (work)
        {
            case OriginalAiWork.Attack: Attack(state, strategy, false); break;
            case OriginalAiWork.FulfillRequest: Attack(state, strategy, true); break;
            case OriginalAiWork.Retreat: Retreat(); break;
            case OriginalAiWork.Deploy: Deploy(); break;
            case OriginalAiWork.Transport: Transport(); break;
        }
        return new(corpsId, work, incomplete ? OriginalAiWorkEnd.AnalysisIncomplete : attempts >= limit ?
            OriginalAiWorkEnd.AttemptsExhausted : OriginalAiWorkEnd.NoCandidates, attempts, submitted)
            { Rejected = rejected, EmptyPlans = empty, PathQueries = paths, PathSearches = diagnostics.Queries,
                PathExpanded = diagnostics.Expanded, PathEndpointExpanded = diagnostics.EndpointExpanded };
    }

    private (int Land, int? Naval)? Basic(OfficerState[] people, bool march = false, long? money = null)
    {
        long budget = money ?? Corps.Treasury.Money;
        var land = AvailableFormations(people, false, budget);
        var choice = march && Policy.Formations.TryGetValue(OriginalAiFormationRole.March, out int preferred)
            ? land.FirstOrDefault(f => f.Id == preferred) : null;
        choice ??= land.FirstOrDefault();
        if (choice is null) return null;
        var naval = AvailableFormations(people, true, budget - choice.DeploymentCost)
            .FirstOrDefault(f => f.Id == rules.BasicNavalFormationId && rules.ValidFormationPair(choice.Id, f.Id));
        return (choice.Id, naval?.Id);
    }
    private FormationRule[] AvailableFormations(OfficerState[] people, bool naval, long money) => rules.Formations.Values
        .Where(f => f.TravelMode == (naval ? TravelMode.Water : TravelMode.Land) && f.Id != rules.UnformedFormationId &&
            rules.CanSelectFormation(Force, f.Id) && f.DeploymentCost <= money && f.OfficerCapacity >= people.Length &&
            (f.RequiredTacticId is not int required || TacticAvailability.HasForMembers(required, people, Force, World.Treasures, Treasures)))
        .OrderBy(f => f.Id).ToArray();
    private UnitPolicies Policies(bool fallback = false) => fallback ? new(false, false, false, true) :
        Force.IsBarbarian ? new(true, true, true, false) : new(false, false, true, true);
    internal static uint MinimumAttack(SettlementState source) => source.Kind == SettlementKind.City ? 10000u : 5000u;
}
