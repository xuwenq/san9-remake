using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed partial class SimulationEngine
{
    private readonly WorldState _world;
    private readonly SimulationRules _rules;
    private readonly ResolutionPipeline _pipeline;
    private WorldMutation? _preparationWorld;
    private long _preparationRevision = -1;
    public CompanionSettings Companion { get; private set; } = CompanionSettings.Default;
    public OfficerGrowthRules OfficerGrowth => _rules.OfficerGrowth.Resolve(Companion);

    public void ConfigureCompanion(CompanionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (_world.IsExecuting || !_world.Simulation.CanPersist)
            throw new InvalidOperationException("Companion configuration requires an idle persistence boundary.");
        Companion = settings;
        _preparationWorld = null;
        _preparationRevision = -1;
    }

    private ImmutableHashSet<int> _reservedOfficerIds = [];

    public void ConfigureReservedOfficerIds(IEnumerable<int> ids) => _reservedOfficerIds = ids.ToImmutableHashSet();

    public void ReserveOfficerId(int id) => _reservedOfficerIds = _reservedOfficerIds.Add(id);

    private WorldMutation BeginMutation()
    {
        var mutation = _world.BeginMutation(_rules.Abilities, _rules.Economy, Companion);
        mutation.ReservedOfficerIds = _reservedOfficerIds;
        return mutation;
    }

    /// <summary>Branches the current runtime for an isolated operation, sharing immutable records and compiled rules.</summary>
    public SimulationEngine Fork() => new(_world.Fork(), _rules, new(_rules), Companion)
        { _reservedOfficerIds = _reservedOfficerIds };

    // Read-only planning branch over a projected world snapshot; commands are still submitted to this engine.
    internal SimulationEngine ForPlanning(WorldSnapshot snapshot) => ReferenceEquals(snapshot, Snapshot) ? this :
        new(WorldState.Restore(snapshot, snapshot.DefaultLoyalty), _rules, new(_rules), Companion);

    /// <summary>Whether the settlement is in close military engagement.</summary>
    public bool IsSettlementEngaged(int settlementId)
    {
        var mutation = BeginMutation();
        return _rules.Military is { } military && mutation.Engagements(military).Engaged(new(settlementId, true));
    }

    /// <summary>Observes immutable phase boundaries on this calculation branch only.</summary>
    public IDisposable ObserveResolution(Action<ResolutionTransition> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        if (_pipeline.Observer is not null) throw new InvalidOperationException("Resolution is already observed.");
        _pipeline.Observer = observer;
        return new ResolutionObservation(_pipeline);
    }

    private sealed class ResolutionObservation(ResolutionPipeline pipeline) : IDisposable
    {
        private ResolutionPipeline? _pipeline = pipeline;
        public void Dispose()
        {
            if (_pipeline is not { } observed) return;
            _pipeline = null;
            observed.Observer = null;
        }
    }

    public void SetPkSettings(bool otherOrders, bool otherTactics, bool battleDeaths) =>
        SetPkSettings(otherOrders, otherTactics, battleDeaths, _world.Simulation.TraineePromotionEnabled,
            _world.Simulation.SwornBrotherhoodEnabled, _world.Simulation.MarriageEnabled,
            _world.Simulation.VirtualChildrenEnabled, _world.Simulation.AdultPreset);

    public void SetPkSettings(bool otherOrders, bool otherTactics, bool battleDeaths, bool traineePromotion,
        bool swornBrotherhood, bool marriage, bool virtualChildren, KinshipAdultPreset adultPreset,
        bool? enhancedPregnancyChance = null, int? maxConcurrentPregnancies = null, int? childrenPerSpouse = null,
        FamilyPeriods? periods = null)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("PK settings require a stable world.");
        if (periods is { Valid: false } || maxConcurrentPregnancies is < 1 or > 3 || childrenPerSpouse is < 1 or > 4 || !Enum.IsDefined(adultPreset))
            throw new ArgumentException("Invalid kinship settings.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            mutation.SetSimulation(mutation.Simulation with
            {
                OtherForceOrdersVisible = otherOrders,
                OtherForceTacticsVisible = otherTactics,
                BattleDeathsEnabled = battleDeaths,
                TraineePromotionEnabled = traineePromotion,
                SwornBrotherhoodEnabled = swornBrotherhood,
                MarriageEnabled = marriage,
                VirtualChildrenEnabled = virtualChildren,
                EnhancedPregnancyChance = enhancedPregnancyChance ?? mutation.Simulation.EnhancedPregnancyChance,
                MaxConcurrentPregnancies = maxConcurrentPregnancies ?? mutation.Simulation.MaxConcurrentPregnancies,
                ChildrenPerSpouse = childrenPerSpouse ?? mutation.Simulation.ChildrenPerSpouse,
                CustomPeriods = periods ?? (adultPreset == mutation.Simulation.AdultPreset ? mutation.Simulation.CustomPeriods : null),
                AdultPreset = adultPreset
            });
            _world.Commit(mutation);
        }
        finally { _world.ExitExecution(); }
    }

    private SimulationEngine(WorldState world, SimulationRules rules, ResolutionPipeline pipeline, CompanionSettings companion)
        => (_world, _rules, _pipeline, Companion) = (world, rules, pipeline, companion);

    public SimulationEngine(WorldState world) : this(world, new SimulationRules()) { }
    public SimulationEngine(WorldState world, EconomyRulebook economy) : this(world, new SimulationRules { Economy = economy }) { }
    public SimulationEngine(WorldState world, EconomyRulebook economy, PersonnelRulebook personnel)
        : this(world, new SimulationRules { Economy = economy, Personnel = personnel }) { }

    public SimulationEngine(WorldState world, EconomyRulebook economy, PersonnelRulebook personnel, TreasureRulebook treasures,
        GovernanceRulebook? governance = null, MilitaryRulebook? military = null, TerminalDefinition? terminal = null, PoliticalRulebook? politics = null)
        : this(world, new SimulationRules
            { Economy = economy, Personnel = personnel, Treasures = treasures, Governance = governance ?? new([]),
                Military = military, Terminal = terminal, Politics = politics ?? PoliticalRulebook.Empty }) { }

    private static void ValidateContent(WorldSnapshot snapshot, SimulationRules rules)
    {
        var governance = rules.Governance;
        foreach (var treasure in snapshot.Treasures)
            if (!rules.Treasures.Items.ContainsKey(treasure.Id)) throw new MissingTreasureDefinitionException(treasure.Id);
        if (rules.Treasures.Items.Values.Any(t => t.FavoredOwnerIds.Any(id => !snapshot.Officers.Any(o => o.Id == id))) ||
            snapshot.Officers.Any(p => p.OfficeId is int id && (governance is null || !governance.Offices.ContainsKey(id))))
            throw new ArgumentException("Unknown ability source definition.");
    }

    public SimulationEngine(WorldState world, SimulationRules rules)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(rules.OfficerGrowth);
        rules.OfficerGrowth.Validate();
        var snapshot = world.CreateSnapshot();
        ValidateContent(snapshot, rules);
        rules.Terminal?.Validate(snapshot.Settlements.Where(s => s.Kind == SettlementKind.City).Select(s => s.Id).ToHashSet());
        _world = world;
        _rules = rules;
        MilitaryMovement.Validate(snapshot, rules.Military);
        if (world.Simulation.Boundary == SimulationBoundary.New && rules.Military is { } military)
            MilitaryMovement.ValidateOpening(snapshot, military);
        rules.Economy.Validate();
        rules.Economy.ImperialCourt.Validate(snapshot.Officers.Select(p => p.Id).ToHashSet());
        _pipeline = new(rules);
        if (rules.Personnel.TacticCourses.Any(c => !snapshot.Settlements.Any(s => s.Id == c.Key && s.Kind == SettlementKind.City) ||
            rules.Military is null || !rules.Military.Tactics.TryGetValue(c.Value, out var tactic) || tactic.Category is not (>= 0 and <= 8)))
            throw new ArgumentException("Invalid tactic study course.");
        var initial = world.BeginMutation(rules.Abilities, rules.Economy);
        if (initial.AllSettlements.Values.Any(s => s.EnabledTacticIds.Any(id => rules.Military is null || !rules.Military.Tactics.ContainsKey(id))))
            throw new ArgumentException("Unknown settlement tactic reference.");
        initial.RebuildForceTrust();
        PoliticalEvents.ValidateRules(initial, rules);
        EmperorTransfer.ValidateRules(initial, rules);
        rules.ValidateEventDefinitions(initial);
        if (world.Simulation.Boundary == SimulationBoundary.New) rules.ValidateInitialEventState(initial);
        if (world.Simulation.Boundary == SimulationBoundary.New && initial.Corps.Values.Any(c => !CorpsDelegations.Valid(initial, c, rules.Military)))
            throw new ArgumentException("Invalid corps delegation target.");
        foreach (var task in world.Simulation.Tasks)
            if (rules.FindTask(task.Kind) is not TaskRule rule || !rule.SupportsResolutionStep(task.ResolutionStep) ||
                !rule.HasValidPayload(task))
                throw new ArgumentException($"Unsupported or invalid task '{task.Kind}'.");
        if (world.Simulation.PendingTacticStudy is { } study && TacticStudy.Candidates(initial, rules, study.CityId).IsEmpty)
            throw new ArgumentException("Invalid tactic study candidates.");
        if (world.Simulation.PendingDailyTask is { } pending)
        {
            var task = world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
            var mutation = world.BeginMutation(rules.Abilities, rules.Economy);
            if (pending.RemainingTaskIds.Any(id => rules.FindTask(world.Simulation.Tasks.Single(t => t.Id == id).Kind)!.Phase != pending.Phase) ||
                rules.FindTask(task.Kind)!.DecisionRecipient(mutation, task) != pending.RespondingForceId)
                throw new ArgumentException("Invalid task continuation phase or respondent.");
        }
        if (world.Simulation.Boundary == SimulationBoundary.New)
        {
            InitialSnapshot = snapshot;
            _world.EnterExecution();
            try
            {
                var mutation = initial;
                List<DomainEvent> events = [];
                OfficerAppearance.Initialize(mutation, events);
                _pipeline.Prepare(mutation, events);
                AttackRequests.Cleanup(mutation, events);
                CorpsDelegations.Cleanup(mutation, _rules.Military, events);
                mutation.MaintainDerivedState(events);
                world.Commit(mutation);
                InitialEvents = events.AsReadOnly();
            }
            finally { _world.ExitExecution(); }
        }
        else world.RestoreDerivedTrust(initial);
    }

    public IReadOnlyList<DomainEvent> InitialEvents { get; } = Array.Empty<DomainEvent>();
    public WorldSnapshot? InitialSnapshot { get; }
    public WorldSnapshot Snapshot => _world.CreateSnapshot();
    public SimulationBoundary Boundary => _world.Simulation.Boundary;
    public GameClock Clock => _world.Clock;
    public long Revision => _world.Revision;
    public long NextCommandSequence => _world.Simulation.NextSequence;
    public ControlSeat? ActiveControl => _world.Simulation.ActiveControl < _world.Simulation.Controls.Length
        ? _world.Simulation.Controls[_world.Simulation.ActiveControl] : null;
    public bool CanAdvanceDay
    {
        get
        {
            var state = _world.Simulation;
            var expected = state.DailyAdvanceStarted is null ? SimulationBoundary.Stable : SimulationBoundary.Advancing;
            return state.Boundary == expected && state.ActiveControl == state.Controls.Length;
        }
    }

    public SettlementState? GetSettlement(int id) => _world.GetSettlement(id);
    public OfficerState? GetOfficer(int id) => _world.GetOfficer(id);
    public CorpsState? GetCorps(int id) => _world.GetCorps(id);
    public TacticStudyPrompt? GetTacticStudyPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return TacticStudy.Prompt(BeginMutation(), _rules);
    }

    public DuelSuccessionPrompt? GetDuelSuccessionPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingDuel is { } pending
            ? new(pending.Aftermath.PendingRulerId!.Value, pending.RespondingForceId,
                DuelAftermath.Successors(BeginMutation(), pending.Aftermath.PendingRulerId.Value)) : null;
    }

    public SnipingSuccessionPrompt? GetSnipingSuccessionPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingSniping is { } pending
            ? new(pending.RulerId, pending.RespondingForceId,
                RulerSuccession.Candidates(BeginMutation(), pending.RulerId)) : null;
    }

    public CapturedRulerPrompt? GetCapturedRulerPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingCapturedRuler is { } pending
            ? CreateCapturedRulerPrompt(pending) : null;
    }

    private CapturedRulerPrompt CreateCapturedRulerPrompt(CapturedRulerDecision pending)
    {
        var world = BeginMutation();
        var ruler = world.Officers[pending.RulerId];
        return new(pending.RulerId, pending.CaptorId, ruler.OwnerId!.Value)
        {
            CaptorBaseTrust = world.Forces[pending.CaptorId].BaseTrust,
            RulerAbilities = world.Abilities(ruler),
            RelationValue = ForceRelations.Get(world, pending.CaptorId, ruler.OwnerId.Value).Value,
            IsAllianceTarget = world.Simulation.Alliance is { } alliance &&
                alliance.TargetForceId == ruler.OwnerId && alliance.MemberForceIds.Contains(pending.CaptorId)
        };
    }

    public ExecutionSuccessionPrompt? GetExecutionSuccessionPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingExecutionSuccession is { } pending
            ? new(pending.ExecutingForceId, pending.RulerId, pending.RespondingForceId,
                PrisonerExecution.Candidates(BeginMutation(), pending.RespondingForceId)) : null;
    }
    public CommandAdvice GetSurrenderAdvice(int forceId, int officerId, int targetForceId)
    {
        return SurrenderDiplomacy.Advice(PreparationWorld(), forceId, officerId, targetForceId, _rules);
    }

    // Preparation only reads this view. Reuse its active-record indexes until a world commit;
    // validation and execution always create their own writable candidate mutations.
    private WorldMutation PreparationWorld()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_preparationWorld is null || _preparationRevision != _world.Revision)
        {
            _preparationWorld = BeginMutation();
            _preparationRevision = _world.Revision;
        }
        return _preparationWorld;
    }
    public AttackRequestPrompt? GetAttackRequestPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } waiting) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == waiting.RemainingTaskIds[0]);
        return task.AttackRequest is { } mission ? new(task.Id, task.ResolutionStep, waiting.RespondingForceId,
            task.ForceId, mission.TargetForceId, mission.TargetSettlementId, mission.Offer) : null;
    }
    public CommandAdvice GetAttackRequestAdvice(int forceId, int officerId, int targetForceId, int targetSettlementId)
    {
        return AttackRequestDiplomacy.Advice(PreparationWorld(), forceId, officerId, targetForceId, targetSettlementId, _rules);
    }
    public PrisonerReturnPrompt? GetPrisonerReturnPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } waiting) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == waiting.RemainingTaskIds[0]);
        return task.PrisonerReturn is { } mission ? new(task.Id, task.ResolutionStep, waiting.RespondingForceId,
            task.ForceId, mission.TargetForceId, mission.PrisonerId, mission.Offer) : null;
    }
    public CommandAdvice GetPrisonerReturnAdvice(int forceId, int officerId, int targetForceId, int prisonerId)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return PrisonerReturnDiplomacy.Advice(PreparationWorld(), forceId, officerId, targetForceId, prisonerId, _rules);
    }
    public CommandAdvice GetGiftAdvice(int forceId, int officerId, int targetForceId, GiftOffer offer)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return GiftDiplomacy.Advice(PreparationWorld(), forceId, officerId, targetForceId, offer, _rules);
    }
    public WorldSnapshot CaptureStableState()
    {
        if (_world.IsExecuting || !_world.Simulation.CanPersist)
            throw new InvalidOperationException("Simulation is not at a save boundary.");
        return Snapshot;
    }

    public CommandSubmissionResult Validate(CommandContext context, GameCommand command) =>
        Evaluate(context, command, commit: false).Submission;

    /// <summary>Preparation facts from the actual submission path, evaluated on an isolated mutation.</summary>
    public CommandPreparationPreview Preview(CommandContext context, GameCommand command)
    {
        GameClock? arrival = null;
        long? journeyDays = null;
        int? governor = null;
        var result = Evaluate(context, command, commit: false, events =>
        {
            var task = events.OfType<TaskStartedEvent>().FirstOrDefault()?.Task;
            arrival = task?.Due;
            journeyDays = task is null ? null : PersonnelJourneyTiming.InitialDays(task);
            governor = events.OfType<CorpsCreatedEvent>().FirstOrDefault()?.LeaderId ??
                events.OfType<CorpsChangedEvent>().FirstOrDefault()?.LeaderId;
        });
        return new(result.Submission.Rejection, arrival, governor) { JourneyDays = journeyDays };
    }

    public AllianceFormationCandidates GetAllianceCandidates()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return AllianceEligibility.Find(BeginMutation(), _rules);
    }

    public CountryTitlePrompt? GetCountryTitlePrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingEvent is CountryTitleEventSession pending ? new(pending.ForceId, pending.ChangeKind, pending.CandidateIds) : null;
    }

    public EmperorTransferPrompt? GetEmperorTransferPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingEvent is EmperorTransferEventSession s ? new(s.ForceId, s.EmperorId, s.CityId) : null;
    }

    public OfficeRequestPrompt? GetOfficeRequestPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return _world.Simulation.PendingEvent is OfficeRequestEventSession session
            ? new(session.OfficerId, session.ForceId, session.SettlementId) : null;
    }

    public SearchRecruitmentPrompt? GetSearchRecruitmentPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.Kind == PersonnelMissions.SearchKind && task.SearchEncounter is PersonSearchEncounter encounter
            ? new(task.Id, task.ResolutionStep, task.ForceId, task.OfficerId, encounter.OfficerId, task.Journey!.DestinationPlaceId) : null;
    }

    public ShanyangGongPrompt? GetShanyangGongPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is ShanyangGongEncounter encounter && _rules.ShanyangGong is { } definition
            ? new(task.Id, task.ResolutionStep, task.ForceId, task.OfficerId, definition.EmperorId, definition.PlaceId,
                encounter.ChoosingCountryTitle, encounter.ChoosingCountryTitle
                    ? ShanyangGong.Candidates(BeginMutation(), _rules, task.ForceId) : []) : null;
    }

    public MysticBookOfferPrompt? GetMysticBookOfferPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is MysticBookOfferEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is MysticBookOfferSearchEventDefinition d
            ? new(task.Id, task.ResolutionStep, d.Id, task.ForceId, task.OfficerId, d.MysticOfficerId, d.PlaceId,
                d.TreasureId, d.AcceptCost, d.DeclineCost, SearchEventResources.Account(BeginMutation(), task)) : null;
    }

    public MysticBookReturnPrompt? GetMysticBookReturnPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is MysticBookReturnEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is MysticBookReturnSearchEventDefinition d
            ? new(task.Id, task.ResolutionStep, d.Id, task.ForceId, task.OfficerId, d.MysticOfficerId, d.PlaceId,
                d.TreasureId, MysticBook.FirstUnknown(BeginMutation().Officers[task.OfficerId], d)) : null;
    }

    public ScholarInsultPrompt? GetScholarInsultPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is ScholarInsultEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is ScholarInsultSearchEventDefinition definition
            ? new(task.Id, task.ResolutionStep, encounter.EventId, task.ForceId, task.OfficerId, definition.ScholarOfficerId,
                task.Journey!.DestinationPlaceId) : null;
    }

    public LongevityPrompt? GetLongevityPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is LongevityEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is LongevitySearchEventDefinition definition
            ? new(task.Id, task.ResolutionStep, encounter.EventId, task.ForceId, task.OfficerId, definition.PlaceId,
                definition.Cost, definition.MinimumLifespanTier, SearchEventResources.Account(BeginMutation(), task)) : null;
    }

    public TreasureMonumentPrompt? GetTreasureMonumentPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is TreasureMonumentEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is TreasureMonumentSearchEventDefinition definition
            ? new(task.Id, task.ResolutionStep, encounter.EventId, task.ForceId, task.OfficerId, definition.PlaceId,
                definition.TreasureId, definition.Cost, SearchEventResources.Account(BeginMutation(), task)) : null;
    }

    public ScholarReturnPrompt? GetScholarReturnPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is ScholarReturnEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is ScholarReturnSearchEventDefinition definition
            ? new(task.Id, task.ResolutionStep, encounter.EventId, task.ForceId, task.OfficerId, definition.ScholarOfficerId, definition.PlaceId) : null;
    }

    public FoodTradeQuote GetFoodTradeQuote(int forceId, int settlementId, System.Collections.Immutable.ImmutableArray<int> officerIds, FoodTradeDirection direction)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return FoodTrade.Quote(BeginMutation(), forceId, settlementId, officerIds, direction, _rules.Military);
    }

    public MerchantInvestmentPrompt? GetMerchantInvestmentPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        if (task.SearchEncounter is not MerchantInvestmentEncounter encounter ||
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is not MerchantInvestmentDefinition d) return null;
        var world = BeginMutation(); var category = MerchantInvestment.Category(task, d)!;
        return new(task.Id, task.ResolutionStep, d.Id, task.ForceId, task.OfficerId, task.Journey!.DestinationPlaceId, category.Id,
            MerchantInvestment.Account(world, task), category.RewardResource, d.MinimumInvestment, MerchantInvestment.MaximumInvestment(world, task, d),
            MerchantInvestment.SuccessChance(world, task, d), world.Simulation.FoodExchangeRate);
    }

    public CommunitySearchPrompt? GetCommunitySearchPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        if (task.SearchEncounter is not CommunitySearchEncounter encounter ||
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is not CommunitySearchEventDefinition d) return null;
        var world = BeginMutation();
        return new(task.Id, task.ResolutionStep, d.Id, task.ForceId, task.OfficerId, task.Journey!.DestinationPlaceId,
            (world.Clock.Month - 1) / 3, SearchEventResources.Account(world, task),
            d is CommemorationSearchEventDefinition memorial ? CommunitySearch.Site(task, memorial)?.RequiredTreasureId : null,
            d is TrainingSiteSearchEventDefinition training ? CommunitySearch.Site(task, training)?.Category : null,
            CommunitySearch.Options(world, task, d))
        {
            OfferedSoldiers = d is CivicSearchEventDefinition { Activity: CivicSearchKind.Volunteers } volunteers
                ? CommunitySearch.VolunteerSoldiers(world, task, volunteers) : 0,
            OfferedMoney = d is CivicSearchEventDefinition civic ? civic.BaseMoneyReward : 0
        };
    }

    public SearchConflictPrompt? GetSearchConflictPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        if (task.SearchEncounter is not ConflictSearchEncounter encounter ||
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is not ConflictSearchEventDefinition d) return null;
        var world = BeginMutation();
        return new(task.Id, task.ResolutionStep, d.Id, task.ForceId, task.OfficerId, task.Journey!.DestinationPlaceId,
            encounter.OtherOfficerId, SearchEventResources.Account(world, task), SearchConflicts.Options(world, task, d));
    }

    public TigerSearchPrompt? GetTigerSearchPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is TigerSearchEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is TigerSearchEventDefinition d
            ? new(task.Id, task.ResolutionStep, d.Id, task.ForceId, task.OfficerId, task.Journey!.DestinationPlaceId,
                TigerSearch.BattleChance(BeginMutation(), task.OfficerId, d)) : null;
    }

    public BeastSearchPrompt? GetBeastSearchPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.PendingDailyTask is not { } pending) return null;
        var task = _world.Simulation.Tasks.Single(t => t.Id == pending.RemainingTaskIds[0]);
        return task.SearchEncounter is BeastSearchEncounter encounter &&
            _rules.Personnel.SearchEvents.GetValueOrDefault(encounter.EventId) is BeastSearchEventDefinition definition
            ? new(task.Id, task.ResolutionStep, encounter.EventId, task.ForceId, task.OfficerId, task.Journey!.DestinationPlaceId,
                SearchEvents.BattleChance(BeginMutation(), task.OfficerId, definition)) : null;
    }

    public AllianceParticipationPrompt? GetAllianceParticipationPrompt()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return AllianceFormation.Prompt(BeginMutation(), _rules);
    }

    public CommandAdvice GetBurnAdvice(int forceId, int officerId, int targetSettlementId)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return BurnStrategies.Advice(PreparationWorld(), forceId, officerId, targetSettlementId, _rules);
    }

    public CommandAdvice GetAlienateAdvice(int forceId, int officerId, int targetOfficerId)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return AlienateStrategies.Advice(PreparationWorld(), forceId, officerId,
            targetOfficerId, _rules);
    }

    public CommandAdvice GetSeizeAdvice(int forceId, int officerId, int targetSettlementId)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return SeizeStrategies.Advice(PreparationWorld(), forceId, officerId,
            targetSettlementId, _rules);
    }

    public CommandAdvice GetGossipAdvice(int forceId, int officerId, int firstTargetForceId,
        int secondTargetForceId)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return GossipStrategies.Advice(PreparationWorld(), forceId, officerId,
            firstTargetForceId, secondTargetForceId, _rules);
    }

    public CommandAdvice GetUnitStrategyAdvice(int forceId, int officerId, UnitStrategyKind strategy, int targetUnitId)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return UnitStrategies.Advice(PreparationWorld(), forceId, officerId, strategy, targetUnitId, _rules);
    }

    public AttackWarning GetAttackWarning(int forceId, MilitaryOrder order)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        return MilitaryDiplomacy.Warning(BeginMutation(), forceId, order, _rules.Military);
    }

    /// <summary>Executes the command and returns its outcome. A caller may read the current state or capture a snapshot separately.</summary>
    public CommandOutcome Execute(CommandContext context, GameCommand command) =>
        Evaluate(context, command, commit: true);

    private CommandOutcome Evaluate(CommandContext context, GameCommand command, bool commit,
        Action<IReadOnlyList<DomainEvent>>? preview = null, MilitaryMovement.DeploymentPreparation? deployment = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        var rejection = ValidateEnvelope(context, command);
        if (rejection != CommandRejection.None) return Reject(rejection);
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            DevelopmentOutcome? development = null;
            if (PendingResponseCoordinator.IsResponse(command))
            {
                var response = PendingResponseCoordinator.Resolve(mutation, command, _rules, _pipeline, events);
                if (response.Rejection != CommandRejection.None) return Reject(response.Rejection);
                if (response.ResumeFrom is { } resume) ContinueAfterDecision(mutation, resume, events);
            }
            else
            switch (command)
            {
                case ExecutePrisonerCommand execution:
                    var executionRejection = PrisonerExecution.Start(mutation, execution, _rules, events);
                    if (executionRejection != CommandRejection.None) return Reject(executionRejection);
                    break;
                case DemandSurrenderCommand surrender:
                    var surrenderRejection = SurrenderDiplomacy.Start(mutation, context, surrender, _rules, events);
                    if (surrenderRejection != CommandRejection.None) return Reject(surrenderRejection);
                    break;
                case RequestAttackCommand attackRequest:
                    var requestRejection = AttackRequestDiplomacy.Start(mutation, context, attackRequest, _rules, events);
                    if (requestRejection != CommandRejection.None) return Reject(requestRejection);
                    break;
                case ReturnPrisonerCommand prisonerReturn:
                    var prisonerRejection = PrisonerReturnDiplomacy.Start(mutation, context, prisonerReturn, _rules, events);
                    if (prisonerRejection != CommandRejection.None) return Reject(prisonerRejection);
                    break;
                case GiftCommand gift:
                    var giftRejection = GiftDiplomacy.Start(mutation, context, gift, _rules, events);
                    if (giftRejection != CommandRejection.None) return Reject(giftRejection);
                    break;
                case WaitCommand:
                    break;
                case BurnCommand burn:
                    var burnRejection = BurnStrategies.Start(mutation, context, burn, _rules, events);
                    if (burnRejection != CommandRejection.None) return Reject(burnRejection);
                    break;
                case OfficerStrategyCommand officers:
                    var officersRejection = OfficerStrategies.Start(mutation, context, officers, _rules, events);
                    if (officersRejection != CommandRejection.None) return Reject(officersRejection);
                    break;
                case AlienateCommand alienate:
                    var alienateRejection = AlienateStrategies.Start(mutation, context, alienate, _rules, events);
                    if (alienateRejection != CommandRejection.None) return Reject(alienateRejection);
                    break;
                case SeizeCommand seize:
                    var seizeRejection = SeizeStrategies.Start(mutation, context, seize, _rules, events);
                    if (seizeRejection != CommandRejection.None) return Reject(seizeRejection);
                    break;
                case GossipCommand gossip:
                    var gossipRejection = GossipStrategies.Start(mutation, context, gossip, _rules, events);
                    if (gossipRejection != CommandRejection.None) return Reject(gossipRejection);
                    break;
                case UnitStrategyCommand strategy:
                    var strategyRejection = UnitStrategies.Start(mutation, context, strategy, _rules, events);
                    if (strategyRejection != CommandRejection.None) return Reject(strategyRejection);
                    break;
                case SelectTacticCommand tactic:
                    var tacticRejection = MilitaryTactics.Select(mutation, tactic, _rules, events);
                    if (tacticRejection != CommandRejection.None) return Reject(tacticRejection);
                    break;
                case DeployUnitCommand deploy:
                    var deployRejection = deployment is null
                        ? MilitaryMovement.Deploy(mutation, deploy, _rules.Military, _rules.Governance, _rules.Treasures, events)
                        : MilitaryMovement.ApplyDeployment(mutation, deploy, _rules.Governance, events, deployment);
                    if (deployRejection != CommandRejection.None) return Reject(deployRejection);
                    break;
                case TransportUnitCommand transport:
                    var transportRejection = MilitaryMovement.Transport(mutation, transport, _rules.Military, _rules.Governance, _rules.Treasures, events);
                    if (transportRejection != CommandRejection.None) return Reject(transportRejection);
                    break;
                case SetUnitPoliciesCommand policies:
                    var policyRejection = MilitaryPolicies.Set(mutation, policies, events);
                    if (policyRejection != CommandRejection.None) return Reject(policyRejection);
                    break;
                case DemolishFacilityCommand demolish:
                    var demolitionRejection = FacilityDemolition.Apply(mutation, demolish, _rules, events);
                    if (demolitionRejection != CommandRejection.None) return Reject(demolitionRejection);
                    break;
                case ConstructFacilityCommand construct:
                    var constructionRejection = FacilityConstruction.Start(mutation, construct, _rules, events);
                    if (constructionRejection != CommandRejection.None) return Reject(constructionRejection);
                    break;
                case OrderUnitsCommand orders:
                    var ordersRejection = MilitaryMovement.Orders(mutation, orders, _rules.Military, events);
                    if (ordersRejection != CommandRejection.None) return Reject(ordersRejection);
                    break;
                case OrderUnitCommand order:
                    var orderRejection = MilitaryMovement.Order(mutation, order, _rules.Military, events);
                    if (orderRejection != CommandRejection.None) return Reject(orderRejection);
                    break;
                case SetCorpsDelegationCommand delegation:
                    var delegationRejection = CorpsDelegations.Set(mutation, delegation, _rules.Military, events);
                    if (delegationRejection != CommandRejection.None) return Reject(delegationRejection);
                    break;
                case DissolveCorpsCommand dissolve:
                    var dissolveRejection = CorpsGovernance.Dissolve(mutation, dissolve, _rules.Governance, events);
                    if (dissolveRejection != CommandRejection.None) return Reject(dissolveRejection);
                    break;
                case CreateCorpsCommand create:
                    var createRejection = CorpsGovernance.Create(mutation, create, _rules.Personnel, _rules.Governance, _rules.Military, events);
                    if (createRejection != CommandRejection.None) return Reject(createRejection);
                    break;
                case ChangeCorpsCommand change:
                    var changeRejection = CorpsGovernance.Change(mutation, change, _rules.Personnel, _rules.Governance, _rules.Military, events);
                    if (changeRejection != CommandRejection.None) return Reject(changeRejection);
                    break;
                case AppointAdviserCommand appoint:
                    var appointRejection = PersonnelAppointments.Apply(mutation, appoint, events);
                    if (appointRejection != CommandRejection.None) return Reject(appointRejection);
                    break;
                case AssignOfficesCommand offices:
                    var officesRejection = PersonnelOffices.Apply(mutation, offices, _rules.Governance, events);
                    if (officesRejection != CommandRejection.None) return Reject(officesRejection);
                    break;
                case RewardOfficerCommand reward:
                    var rewardRejection = PersonnelRewards.Apply(mutation, reward, events);
                    if (rewardRejection != CommandRejection.None) return Reject(rewardRejection);
                    break;
                case GrantTreasureCommand grant:
                    var grantRejection = PersonnelTreasures.Grant(mutation, grant, _rules.Treasures, _rules.Economy, events);
                    if (grantRejection != CommandRejection.None) return Reject(grantRejection);
                    break;
                case ConfiscateTreasureCommand confiscate:
                    var confiscateRejection = PersonnelTreasures.Confiscate(mutation, confiscate, _rules.Treasures, _rules.Economy, events);
                    if (confiscateRejection != CommandRejection.None) return Reject(confiscateRejection);
                    break;
                case ExileOfficerCommand exile:
                    var exileRejection = PersonnelExile.Apply(mutation, exile, _rules.Personnel, _rules.Economy, _rules.Governance, events);
                    if (exileRejection != CommandRejection.None) return Reject(exileRejection);
                    break;
                case ReleasePrisonerCommand release:
                    var releaseRejection = PrisonerRelease.Apply(mutation, release, release.OfficerId, _rules.Personnel, _rules.Economy, events);
                    if (releaseRejection != CommandRejection.None) return Reject(releaseRejection);
                    break;
                case SearchCommand search:
                    var searchRejection = PersonnelMissions.StartSearch(mutation, context, search, _rules.Personnel, _rules.Military, events);
                    if (searchRejection != CommandRejection.None) return Reject(searchRejection);
                    break;
                case RecruitOfficersCommand recruit:
                    var recruitRejection = PersonnelMissions.StartRecruit(mutation, context, recruit, _rules, events);
                    if (recruitRejection != CommandRejection.None) return Reject(recruitRejection);
                    break;
                case MoveOfficersCommand move:
                    var moveRejection = PersonnelMissions.StartMove(mutation, context, move, _rules.Personnel, _rules.Military, _rules.Governance, events);
                    if (moveRejection != CommandRejection.None) return Reject(moveRejection);
                    break;
                case FoodTradeCommand trade:
                    if (!FoodTrade.Apply(mutation, trade, _rules.Military, events)) return Reject(CommandRejection.FoodTradeFailed);
                    break;
                case DevelopCommand develop:
                    if (develop.Development is null || develop.Development.ForceId != command.IssuerId)
                        return Reject(CommandRejection.NotActiveController);
                    development = DomesticDevelopmentHandler.Apply(mutation, develop.Development, _rules.Economy, _rules.Military, events);
                    if (!development.Value.Accepted) return Reject(CommandRejection.DevelopmentFailed, development);
                    events.Add(new DevelopmentCompletedEvent(mutation.Clock, develop.Development,
                        development.Value.Increment, development.Value.Cost) { Bonus = development.Value.Bonus });
                    break;
                case StartTaskCommand start:
                    var rule = _rules.FindTask(start.Kind);
                    if (rule is null) return Reject(CommandRejection.UnsupportedCommand);
                    var task = new PersistentTask(start.CommandId, start.Kind, context.ControllerId, start.IssuerId,
                        start.OfficerId, start.TargetId, mutation.Clock, mutation.Clock, 0, mutation.Simulation.NextSequence);
                    int duration = rule.DurationDays(task);
                    if (duration <= 0) return Reject(CommandRejection.InvalidTask);
                    GameClock due = mutation.Clock;
                    for (int day = 0; day < duration; day++) due = due.NextDay();
                    task = task with { Due = due };
                    if (!ResolutionPipeline.TaskReferencesValid(mutation, task) ||
                        mutation.Officers[task.OfficerId].Acted || mutation.IsBusy(task.OfficerId) ||
                        !rule.Validate(mutation, task)) return Reject(CommandRejection.InvalidTask);
                    mutation.Replace(mutation.Officers[task.OfficerId] with { Acted = true });
                    mutation.SetSimulation(mutation.Simulation with { Tasks = mutation.Simulation.Tasks.Add(task) });
                    events.Add(new TaskStartedEvent(task));
                    break;
                default:
                    return Reject(CommandRejection.UnsupportedCommand);
            }
            mutation.SetSimulation(mutation.Simulation with
            {
                NextSequence = checked(mutation.Simulation.NextSequence + 1),
            });
            AttackRequests.Cleanup(mutation, events);
            CorpsDelegations.Cleanup(mutation, _rules.Military, events);
            mutation.MaintainDerivedState(events);
            if (!commit)
            {
                preview?.Invoke(events);
                return new(CommandSubmissionResult.Success, [], development);
            }
            _world.Commit(mutation);
            events.Add(new CommandResolvedEvent(command.CommandId, command.IssuerId, command.GetType().Name)
                { Sequence = command.Sequence });
            return new(CommandSubmissionResult.Success, events.AsReadOnly(), development);
        }
        finally { _world.ExitExecution(); }
    }

    private WorldSnapshot? _abilitySnapshot;
    private System.Collections.Immutable.ImmutableDictionary<int, OfficerAbilities>? _abilityProjection;

    public System.Collections.Immutable.ImmutableDictionary<int, OfficerAbilities> GetAbilities(WorldSnapshot snapshot)
    {
        // The projection depends only on base abilities, injuries, offices and treasure holdings.
        // Orders, action flags and loyalty changes do not invalidate it. Keep only the latest view.
        bool same = _abilitySnapshot is { } previous && previous.Officers.Count == snapshot.Officers.Count &&
            previous.Treasures.SequenceEqual(snapshot.Treasures);
        if (same && !ReferenceEquals(_abilitySnapshot!.Officers, snapshot.Officers))
            for (int i = 0; i < snapshot.Officers.Count; i++)
            {
                var before = _abilitySnapshot.Officers[i];
                var after = snapshot.Officers[i];
                if (before.Id == after.Id && before.BaseAbilities == after.BaseAbilities &&
                    before.Injury == after.Injury && before.OfficeId == after.OfficeId) continue;
                same = false;
                break;
            }
        if (!same) _abilityProjection = _rules.Abilities.EvaluateMany(snapshot.Officers, snapshot.Treasures);
        _abilitySnapshot = snapshot;
        return _abilityProjection!;
    }

    private CommandRejection ValidateEnvelope(CommandContext context, GameCommand command)
    {
        if (command.IssuerId < 0) return CommandRejection.NegativeIssuerId;
        if (command.Sequence < 0) return CommandRejection.NegativeSequence;
        if (command.CommandId == Guid.Empty || SimulationIdentity.TryGetTaskSequence(command.CommandId, out _))
            return CommandRejection.InvalidCommandId;
        if (_world.IsExecuting || _world.Simulation.Boundary is not (SimulationBoundary.Stable or SimulationBoundary.AwaitingDecision))
            return CommandRejection.NotStable;
        if (_world.Simulation.Tasks.Any(t => t.Id == command.CommandId)) return CommandRejection.DuplicateCommandId;
        if (command.Sequence != _world.Simulation.NextSequence) return CommandRejection.WrongSequence;
        var sim = _world.Simulation;
        if (GetPendingResponse() is { } pending) return pending.Authorize(context, command);
        if (sim.Boundary != SimulationBoundary.Stable) return CommandRejection.NotStable;
        if (PendingResponseCoordinator.IsResponse(command)) return CommandRejection.InvalidDecision;
        if (sim.ActiveControl >= sim.Controls.Length) return CommandRejection.NotActiveController;
        var seat = sim.Controls[sim.ActiveControl];
        return CorpsControl.Authorize(_world, seat, context, command, Companion);
    }

    private static CommandOutcome Reject(CommandRejection rejection, DevelopmentOutcome? development = null) =>
        new(CommandSubmissionResult.Reject(rejection), [], development);

    public IReadOnlyList<DomainEvent> EndControl(CommandContext context)
    {
        var simulation = _world.Simulation;
        if (_world.IsExecuting || simulation.Boundary != SimulationBoundary.Stable || ActiveControl is not { } seat)
            throw new InvalidOperationException("No active stable control.");
        if (seat.ControllerId != context.ControllerId) throw new InvalidOperationException("Not the active controller.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [new ControlEndedEvent(seat.ControllerId, seat.ForceId)];
            mutation.SetSimulation(simulation with { ActiveControl = simulation.ActiveControl + 1 });
            ThreeVisits.EnterControl(mutation, _rules, events);
            mutation.MaintainDerivedState(events);
            _world.Commit(mutation);
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    public AdvanceXunResult AdvanceXun()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.Boundary == SimulationBoundary.Terminal) return new([], Snapshot);
        if (_world.Simulation.Boundary != SimulationBoundary.Stable ||
            _world.Simulation.ActiveControl != _world.Simulation.Controls.Length)
            throw new InvalidOperationException("All controllers must finish before advancing.");
        if (KinshipXun.BlocksAdvance(_world.Simulation))
            throw new InvalidOperationException("A kinship decision is pending.");
        _world.EnterExecution();
        try
        {
            GameClock previous = _world.Clock;
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            MilitaryDiplomacy.BeginAdvance(mutation, _rules, events);
            ContinueXun(mutation, previous, events);
            TraineeXun.Process(mutation, events, TraineeProficiency.BuildCategoryTactics(_rules.Military),
                tactics: _rules.Military?.Tactics);
            KinshipXun.Process(mutation, events, _rules.Military);
            AttackRequests.Cleanup(mutation, events);
            CorpsDelegations.Cleanup(mutation, _rules.Military, events);
            mutation.MaintainDerivedState(events);
            _world.Commit(mutation);
            return new(events.AsReadOnly(), Snapshot);
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>Commits at most one day, stopping immediately at a player decision.</summary>
    public AdvanceXunResult AdvanceDay()
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        var state = _world.Simulation;
        bool starting = state.DailyAdvanceStarted is null;
        if (!CanAdvanceDay)
            throw new InvalidOperationException("All controllers must finish and no decision may be pending.");
        if (KinshipXun.BlocksAdvance(state))
            throw new InvalidOperationException("A kinship decision is pending.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            var started = state.DailyAdvanceStarted ?? _world.Clock;
            mutation.SetSimulation(state with { DailyAdvanceStarted = started, Boundary = SimulationBoundary.Advancing });
            if (starting) MilitaryDiplomacy.BeginAdvance(mutation, _rules, events);
            ContinueXun(mutation, started, events, days: 1);
            TraineeXun.Process(mutation, events, TraineeProficiency.BuildCategoryTactics(_rules.Military),
                tactics: _rules.Military?.Tactics);
            KinshipXun.Process(mutation, events, _rules.Military);
            AttackRequests.Cleanup(mutation, events);
            CorpsDelegations.Cleanup(mutation, _rules.Military, events);
            mutation.MaintainDerivedState(events);
            _world.Commit(mutation);
            return new(events.AsReadOnly(), Snapshot);
        }
        finally { _world.ExitExecution(); }
    }

    private void ContinueAfterDecision(WorldMutation mutation, GameClock started, List<DomainEvent> events)
    {
        ContinueXun(mutation, started, events,
            days: mutation.Simulation.DailyAdvanceStarted is null ? int.MaxValue : 0);
        // A daily task can pause an advance before the date moves. The resumed advance may cross a xun
        // boundary; run the trainee pipeline here too, or that boundary's decrement/activation is skipped.
        TraineeXun.Process(mutation, events, TraineeProficiency.BuildCategoryTactics(_rules.Military),
            tactics: _rules.Military?.Tactics);
        KinshipXun.Process(mutation, events, _rules.Military);
    }

    // Both batch and interactive callers use the same daily pipeline and boundary finalization.
    private void ContinueXun(WorldMutation mutation, GameClock previous, List<DomainEvent> events,
        int days = int.MaxValue)
    {
        GameClock next = previous.Advance();
        while (days-- > 0 && mutation.Clock != next && mutation.Simulation.Boundary != SimulationBoundary.Terminal &&
            !mutation.Simulation.HasPendingDailyResolution)
        {
            _pipeline.AdvanceDay(mutation, events, previous);
        }
        if (mutation.Simulation.Boundary == SimulationBoundary.Terminal)
            mutation.SetSimulation(mutation.Simulation with { DailyAdvanceStarted = null });
        else if (mutation.Clock == next && !mutation.Simulation.HasPendingDailyResolution)
        {
            mutation.SetSimulation(mutation.Simulation with { DailyAdvanceStarted = null });
            _pipeline.Prepare(mutation, events);
        }
        else if (mutation.Simulation.DailyAdvanceStarted is not null && !mutation.Simulation.HasPendingDailyResolution)
            mutation.SetSimulation(mutation.Simulation with { Boundary = SimulationBoundary.Advancing });
        if (mutation.Clock == next && !mutation.Simulation.HasPendingDailyResolution)
            events.Add(new XunAdvancedEvent(previous, mutation.Clock));
    }
}

public sealed record AdvanceXunResult(IReadOnlyList<DomainEvent> Events, WorldSnapshot Snapshot);
