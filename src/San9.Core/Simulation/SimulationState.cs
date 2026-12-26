using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Simulation;

public enum SimulationBoundary { New, Stable, Terminal, AwaitingDecision, Advancing }
public enum ControllerKind { Player, Automatic }
/// <summary>Which AI implementation drives an automatic seat. Never part of any random derivation key.</summary>
public enum AiKind { Original = 0, Enhanced = 1, Mushu = 2 }
/// <summary>
/// One control seat. The AI kind is orthogonal to the controller kind: player seats ignore it and it survives every
/// control transfer. It is a required save field, so the save format version moves with it; seats that do not opt in
/// keep the original AI.
/// </summary>
public sealed record ControlSeat(string ControllerId, int ForceId, ControllerKind Kind)
{
    [JsonRequired] public AiKind AiKind { get; init; } = AiKind.Original;
}
public readonly record struct CommandContext(string ControllerId);
public sealed record RandomStreamState(string Name, ulong State);
public readonly record struct TraineeTriggerFact(int ForceId, int Code, int? OfficerId);
public enum TaskResolutionPhase { DailyCommands, XunBoundary }

public sealed record DailyTaskDecision(
    [property: JsonRequired] GameClock XunStarted,
    [property: JsonRequired] int RespondingForceId,
    [property: JsonRequired] ImmutableArray<Guid> RemainingTaskIds)
{
    [JsonRequired] public TaskResolutionPhase Phase { get; init; }
}

public sealed record PersistentTask(Guid Id, string Kind, string ControllerId, int ForceId,
    int OfficerId, int OriginSettlementId, GameClock Started, GameClock Due, int ProgressDays, long Sequence)
{
    [JsonRequired] public int? StudyTacticId { get; init; }
    [JsonIgnore] public int ResolutionStep { get; init; }
    [JsonIgnore] public SearchEncounter? SearchEncounter { get; init; }
    [JsonRequired] public PersonnelJourney? Journey { get; init; }
    [JsonRequired] public ReinforcementTroops? Reinforcements { get; init; }
    [JsonRequired] public GiftMission? Gift { get; init; }
    [JsonRequired] public ReturnCargo? ReturnCargo { get; init; }
    [JsonRequired] public PrisonerReturnMission? PrisonerReturn { get; init; }
    [JsonRequired] public AttackRequestMission? AttackRequest { get; init; }
    [JsonRequired] public SurrenderMission? Surrender { get; init; }
}

public sealed record ReinforcementTroops(uint Soldiers, int Morale, int DemobilizationCityId)
{
    [JsonRequired] public uint Wounded { get; init; }
}

public sealed record PersonnelJourney(int DestinationPlaceId, int? TargetOfficerId, int? SuccessRoll)
{
    [JsonRequired] public int? RecruitmentUnitId { get; init; }
    [JsonRequired] public PersonnelRoute Route { get; init; } = null!;
    [JsonRequired] public UnitStrategyMission? UnitStrategy { get; init; }
    [JsonRequired] public BurnMission? Burn { get; init; }
    [JsonRequired] public SeizeMission? Seize { get; init; }
    [JsonRequired] public GossipMission? Gossip { get; init; }
    public PersonnelReturnLeg? ReturnLeg { get; init; }
}
public sealed record PersonnelRoute(
    [property: JsonRequired] San9.Core.Domain.WorldPosition Origin,
    [property: JsonRequired] San9.Core.Domain.WorldPosition Destination,
    [property: JsonRequired] bool FieldDestination)
{
    [JsonIgnore] public int Days => San9.Core.Domain.PersonnelRulebook.JourneyDays(Origin, Destination);
    [JsonIgnore] public int XunRoundedDays => Math.Max(10, checked((Days + 9) / 10 * 10));
}
public sealed record PersonnelReturnLeg(int OriginPlaceId, int CountdownDays, bool AfterDailyCommands)
{
    [JsonRequired] public bool FieldTravel { get; init; }
    [JsonRequired] public bool DiplomaticEnvoy { get; init; }
    [JsonRequired] public int? CorpsId { get; init; }
}

/// <summary>Authoritative scheduling state; immutable and included in every world transaction.</summary>
public sealed record SimulationState(GameClock Started, ulong InitialSeed)
{
    /// <summary>Runtime continuation for day-at-a-time advancement; never a save boundary.</summary>
    [JsonIgnore] public GameClock? DailyAdvanceStarted { get; init; }
    [JsonRequired] public San9.Core.Domain.NewGameSettings NewGame { get; init; } = new();
    [JsonRequired] public int FoodExchangeRate { get; init; } = 1;
    [JsonRequired] public GameClock? ThreeVisitsStarted { get; init; }
    [JsonRequired] public EmperorTransferPending? EmperorTransfer { get; init; }
    [JsonRequired] public bool ImperialCourtEnded { get; init; }
    [JsonRequired] public bool UnitDefectionsEnabled { get; init; } = true;
    [JsonRequired] public bool SettlementDefectionsEnabled { get; init; } = true;
    [JsonRequired] public bool CityIndependenceEnabled { get; init; } = true;
    [JsonRequired] public bool ForceEmergenceEnabled { get; init; } = true;
    [JsonRequired] public bool ForceConsolidationEnabled { get; init; } = true;
    [JsonRequired] public bool ForceConsolidationPending { get; init; }
    [JsonRequired] public bool OfficeRequestsEnabled { get; init; } = true;
    [JsonRequired] public bool FreeOfficerMigrationEnabled { get; init; } = true;
    [JsonRequired] public bool AnnualAppearancesEnabled { get; init; } = true;
    [JsonRequired] public bool NaturalDeathsEnabled { get; init; } = true;
    [JsonRequired] public bool BattleDeathsEnabled { get; init; }
    [JsonRequired] public bool OtherForceOrdersVisible { get; init; } = true;
    [JsonRequired] public bool OtherForceTacticsVisible { get; init; } = true;
    [JsonRequired] public San9.Core.Domain.AllianceState? Alliance { get; init; }
    [JsonIgnore] public SnipingCombatDecision? PendingSniping { get; init; }
    [JsonIgnore] public CapturedRulerDecision? PendingCapturedRuler { get; init; }
    [JsonIgnore] public bool HasPendingDailyResolution => PendingDailyTask is not null || PendingDuel is not null ||
        PendingCapturedRuler is not null || PendingSniping is not null || PendingExecutionSuccession?.XunStarted is not null;
    /// <summary>Whether the committed continuation has passed the countdown stage of its current date.</summary>
    [JsonIgnore] public bool CurrentDateCountdownConsumed => PendingDuel is not null || PendingSniping is not null ||
        PendingDailyTask is { Phase: TaskResolutionPhase.DailyCommands };
    [JsonIgnore] public DuelCombatDecision? PendingDuel { get; init; }
    [JsonIgnore] public EventSession? PendingEvent { get; init; }
    [JsonIgnore] public DailyTaskDecision? PendingDailyTask { get; init; }
    [JsonIgnore] public TacticStudyDecision? PendingTacticStudy { get; init; }
    [JsonIgnore] public ExecutionSuccessionDecision? PendingExecutionSuccession { get; init; }
    [JsonRequired] public ImmutableArray<San9.Core.Domain.AttackRequestState> AttackRequests { get; init; } = [];
    /// <summary>临时互不侵犯（可选，旧档缺省为空）。</summary>
    public ImmutableArray<San9.Core.Domain.TruceState> Truces { get; init; } = [];
    /// <summary>Consumed authored-event keys. This is authoritative world state, not a UI/session cache.</summary>
    [JsonRequired] public ImmutableArray<PersistentEventKey> ConsumedEventKeys { get; init; } = [];
    /// <summary>Special search-event resolutions (executor, place, time, result); absent from older saves.</summary>
    public ImmutableArray<SearchEventExecution> SearchEventExecutions { get; init; } = [];
    [JsonRequired] public int ComputerDamageBonusPercent { get; init; }
    [JsonRequired] public ulong RunSeed { get; init; } = InitialSeed;
    public SimulationBoundary Boundary { get; init; }
    [JsonIgnore]
    public bool CanPersist => (Boundary is SimulationBoundary.Stable or SimulationBoundary.Terminal) &&
        DailyAdvanceStarted is null && PendingDuel is null && PendingEvent is null && PendingDailyTask is null && PendingTacticStudy is null &&
        PendingExecutionSuccession is null && PendingCapturedRuler is null && PendingSniping is null && Tasks.All(t => t.ResolutionStep == 0 && t.SearchEncounter is null &&
            t.AttackRequest?.Offer is null && t.PrisonerReturn?.Offer is null);
    public string? TerminalReason { get; init; }
    // Only conquest has a winner. Missing in older saves, which remain readable.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TerminalWinnerId { get; init; }
    public ImmutableArray<ControlSeat> Controls { get; init; } = [];
    public int ActiveControl { get; init; }
    public long NextSequence { get; init; }
    [JsonRequired] public long NextTaskIdentity { get; init; }
    [JsonRequired] public long NextUnitId { get; init; }
    /// <summary>Monotonic corps identity counter; dissolved corps ids are never reused. Absent from older saves.</summary>
    public long NextCorpsId { get; init; }
    public ImmutableArray<PersistentTask> Tasks { get; init; } = [];
    /// <summary>Promotion (talent development) records. Absent from saves written before the feature, so optional with a default.</summary>
    public ImmutableArray<San9.Core.Domain.TraineeRecord> Trainees { get; init; } = [];
    /// <summary>
    /// Officers produced by promotion. The activation formula discounts a force by how many graduates still serve it;
    /// the original read that number from its fixed 800..849 slot table, which this remake does not reproduce.
    /// Kept as ids rather than a counter so a graduate who dies or defects stops counting without extra bookkeeping.
    /// Absent from saves written before the feature.
    /// </summary>
    public ImmutableHashSet<int> PromotedOfficers { get; init; } = ImmutableHashSet<int>.Empty;
    /// <summary>结义 / 婚姻 / 虚拟子嗣的世界规则开关。旧档缺字段按全开读入。</summary>
    public bool SwornBrotherhoodEnabled { get; init; } = true;
    public bool MarriageEnabled { get; init; } = true;
    public bool VirtualChildrenEnabled { get; init; } = true;
    /// <summary>小兵培养开关。旧档缺字段按开读入。</summary>
    public bool TraineePromotionEnabled { get; init; } = true;
    [JsonIgnore] public bool EnhancedPregnancyChance { get; init; }
    [JsonInclude, JsonPropertyName("enhancedPregnancyChance"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? SavedEnhancedPregnancyChance
    {
        get => EnhancedPregnancyChance;
        init => EnhancedPregnancyChance = value ?? false;
    }
    public KinshipAdultPreset AdultPreset { get; init; } = KinshipAdultPreset.ThreeYears;
    public FamilyPeriods? CustomPeriods { get; init; }
    [JsonIgnore] public FamilyPeriods Periods => CustomPeriods ?? FamilyPeriods.FromPreset(AdultPreset);
    public int MaxConcurrentPregnancies { get; init; } = 3;
    public int ChildrenPerSpouse { get; init; } = 2;
    public ImmutableArray<PregnancyRecord> Pregnancies { get; init; } = [];
    public ImmutableArray<VirtualChildRecord> VirtualChildren { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<TraineeTriggerFact>? DeferredTraineeFacts { get; init; }
    [JsonIgnore] public int? PregnancyChanceDebugPermille { get; init; }
    [JsonIgnore] public TrainingEventDebug? ChildTrainingDebug { get; init; }
    [JsonIgnore] public TrainingEventDebug? TraineeTrainingDebug { get; init; }
    public ImmutableArray<KinshipForceState> KinshipForces { get; init; } = [];
    public ImmutableArray<KinshipBan> KinshipBans { get; init; } = [];
    /// <summary>子嗣号段内的下一个候选号。旧档超出号段的共享计数不会继承。</summary>
    public long NextKinshipOfficerId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? NextTraineeOfficerId { get; init; }
    /// <summary>怀孕记录的独立编号；与武将 id 分开，避免占用未来人物槽位。</summary>
    public int NextKinshipRecordId { get; init; } = 1;
    /// <summary>最后一个已处理亲属系统的旬序号；用于同日多次 AdvanceDay 的幂等。</summary>
    public int LastKinshipXun { get; init; } = -1;

    public ImmutableArray<RandomStreamState> RandomStreams { get; init; } = [];
}
