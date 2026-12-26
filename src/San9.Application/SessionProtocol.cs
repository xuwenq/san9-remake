using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

public static class SessionProtocol
{
    public const string RulesVersion = "san9-core-g10-v278-fork-052-siege-identity";
    public const int SaveFormatVersion = 144;
    public const int LogFormatVersion = 176;
}

/// <summary>Non-authoritative load diagnostics; never included in saves or deterministic hashes.</summary>
public sealed record RulesVersionWarning(string SavedVersion, string CurrentVersion)
{
    public string Message => $"档案规则版本为 {SavedVersion}，当前为 {CurrentVersion}。已按当前规则载入，后续结算或回放结果可能不同。";
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(CommandOperation), "command")]
[JsonDerivedType(typeof(EndControlOperation), "end-control")]
[JsonDerivedType(typeof(AdvanceOperation), "advance-xun")]
[JsonDerivedType(typeof(PrepareAdvanceOperation), "prepare-advance")]
[JsonDerivedType(typeof(AdvanceDayOperation), "advance-day")]
[JsonDerivedType(typeof(ChronicleOperation), "chronicle-note")]
[JsonDerivedType(typeof(PromoteTraineeOperation), "promote-trainee")]
[JsonDerivedType(typeof(TraineeProfileOperation), "trainee-profile")]
[JsonDerivedType(typeof(TraineeMentorOperation), "trainee-mentor")]
[JsonDerivedType(typeof(TraineeTeachingOperation), "trainee-teaching")]
[JsonDerivedType(typeof(SwearBrotherhoodOperation), "kinship-swear")]
[JsonDerivedType(typeof(SwearBrotherhoodsOperation), "kinship-swear-many")]
[JsonDerivedType(typeof(BreakBrotherhoodOperation), "kinship-break")]
[JsonDerivedType(typeof(MarriageOperation), "kinship-marry")]
[JsonDerivedType(typeof(PrenatalCareOperation), "kinship-prenatal")]
[JsonDerivedType(typeof(NameChildOperation), "kinship-name")]
[JsonDerivedType(typeof(ChildTacticOperation), "kinship-child-tactic")]
[JsonDerivedType(typeof(ChildTeachingOperation), "kinship-child-teaching")]
[JsonDerivedType(typeof(ChildMentorOperation), "kinship-child-mentor")]
[JsonDerivedType(typeof(ChildPortraitOperation), "kinship-child-portrait")]
[JsonDerivedType(typeof(SetKinshipSettingsOperation), "kinship-settings")]
[JsonDerivedType(typeof(EndingOperation), "ending")]
[JsonDerivedType(typeof(PkSettingsOperation), "pk-settings")]
[JsonDerivedType(typeof(ForceControlOperation), "force-control")]
[JsonDerivedType(typeof(HandOverAllForcesOperation), "hand-over-all-forces")]
[JsonDerivedType(typeof(SelectPlayerForcesOperation), "select-player-forces")]
[JsonDerivedType(typeof(ForceAiKindOperation), "force-ai-kind")]
[JsonDerivedType(typeof(AllForcesAiKindOperation), "all-forces-ai-kind")]
[JsonDerivedType(typeof(WorldEditOperation), "world-edit")]
[JsonDerivedType(typeof(SaveDeploymentPresetOperation), "save-deployment-preset")]
[JsonDerivedType(typeof(DeleteDeploymentPresetOperation), "delete-deployment-preset")]
public abstract record SessionOperation;
public sealed record SaveDeploymentPresetOperation(DeploymentPreset Preset) : SessionOperation;
public sealed record DeleteDeploymentPresetOperation(Guid PresetId) : SessionOperation;
public sealed record WorldEditOperation(WorldEditorKind Kind, ImmutableArray<WorldEdit> Edits) : SessionOperation;
public sealed record ForceControlOperation(int ForceId, ControllerKind Kind) : SessionOperation;
public sealed record HandOverAllForcesOperation : SessionOperation;
/// <summary>Sets exactly which eligible forces are player-controlled; an empty list delegates every force.</summary>
public sealed record SelectPlayerForcesOperation(ImmutableArray<int> ForceIds) : SessionOperation;
/// <summary>Switches one seat between the original and the enhanced AI. Replays pass the same refusal gate.</summary>
public sealed record ForceAiKindOperation(int ForceId, AiKind Kind) : SessionOperation;
/// <summary>Applies one AI kind to every seat, including player seats that may later be handed over.</summary>
public sealed record AllForcesAiKindOperation(AiKind Kind) : SessionOperation;
public sealed record PkSettingsOperation(bool OtherForceOrdersVisible,
    bool OtherForceTacticsVisible, bool BattleDeathsEnabled) : SessionOperation
{
    public bool TraineePromotionEnabled { get; init; } = true;
    public bool SwornBrotherhoodEnabled { get; init; } = true;
    public bool MarriageEnabled { get; init; } = true;
    public bool VirtualChildrenEnabled { get; init; } = true;
    public bool? EnhancedPregnancyChance { get; init; }
    public KinshipAdultPreset AdultPreset { get; init; } = KinshipAdultPreset.ThreeYears;
    public FamilyPeriods? Periods { get; init; }
    public int? MaxConcurrentPregnancies { get; init; }
    public int? ChildrenPerSpouse { get; init; }
}
public sealed record SwearBrotherhoodOperation(int ForceId, int RulerId, int TargetId) : SessionOperation;
public sealed record SwearBrotherhoodsOperation(int ForceId, int RulerId, ImmutableArray<int> TargetIds) : SessionOperation;
public sealed record BreakBrotherhoodOperation(int ForceId, int RulerId, int TargetId) : SessionOperation;
public sealed record MarriageOperation(int ForceId, int RulerId, int TargetId) : SessionOperation;
public sealed record PrenatalCareOperation(int ForceId, int PregnancyId, bool Rest) : SessionOperation;
public sealed record NameChildOperation(int ForceId, int ChildId, string GivenName) : SessionOperation;
public sealed record ChildTeachingOperation(int ForceId, int ChildId, int Step, int Project) : SessionOperation;
public sealed record ChildTacticOperation(int ForceId, int ChildId, int TacticId) : SessionOperation;
public sealed record ChildMentorOperation(int ForceId, int ChildId, int MentorId, int Policy) : SessionOperation;
public sealed record ChildPortraitOperation(int ForceId, int ChildId, int PortraitId) : SessionOperation;
public sealed record SetKinshipSettingsOperation(bool Trainee, bool Sworn, bool Marriage, bool Children,
    KinshipAdultPreset AdultPreset) : SessionOperation;
public sealed record CommandOperation(GameCommand Command) : SessionOperation;
public sealed record EndControlOperation : SessionOperation;
public sealed record AdvanceOperation : SessionOperation;
public sealed record PrepareAdvanceOperation : SessionOperation;
public sealed record AdvanceDayOperation : SessionOperation;
public sealed record ChronicleOperation(string Text) : SessionOperation;
/// <summary>
/// The player answered the mentor conversation: who guides the candidate and which policy applies. It is an
/// operation rather than a bare method call because a command log can only replay requests, and promotion decisions
/// must replay like every other one (18-06).
/// </summary>
public sealed record PromoteTraineeOperation(int ForceId) : SessionOperation;
public sealed record TraineeProfileOperation(int OfficerId, string Surname, string GivenName, int Duration,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? PortraitId = null) : SessionOperation;
public sealed record TraineeMentorOperation(int OfficerId, int MentorId, int Policy) : SessionOperation;
/// <summary>The player answered event 25 with one of the four menu slots; replays pass the same refusal gate.</summary>
public sealed record TraineeTeachingOperation(int OfficerId, int Project) : SessionOperation;
public sealed record EndingSelection([property: JsonRequired] EndingPolicy Policy, [property: JsonRequired] EndingOfficeholders? Officeholders);

public sealed record SavedEnding([property: JsonRequired] EndingPolicy Policy, [property: JsonRequired] EndingOfficeholders? Officeholders)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EndingResult? Result { get; init; }
}
public sealed record EndingOperation(EndingSelection Selection) : SessionOperation;

public sealed record SessionRequest(Guid Id, long Sequence, string ControllerId, SessionOperation Operation);
public enum SessionDisposition { Accepted, AlreadyProcessed, Rejected }
public enum SessionRejection { None, InvalidRequest, OutOfOrder, CommandRejected, NotStable, Terminal, AutomaticResponseFailed }

public sealed record SessionResult(SessionDisposition Disposition, SessionRejection Rejection,
    IReadOnlyList<DomainEvent> Events, WorldSnapshot Snapshot,
    CommandRejection CommandRejection = CommandRejection.None, DevelopmentOutcome? Development = null, AI.AutomaticResponseFailure? AutomaticResponseFailure = null);

public sealed record SessionCommandResult(CommandSubmissionResult Submission,
    IReadOnlyList<DomainEvent> Events, WorldSnapshot Snapshot, DevelopmentOutcome? Development = null);

public sealed record SessionSnapshot(WorldSnapshot World, ImmutableArray<SessionRecord> Records,
    ImmutableArray<ChronicleEntry> Chronicle, long NextOperationSequence)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ScenarioId { get; init; }
    [JsonRequired] public string ContentSetId { get; init; } = San9.Content.Scenarios.ScenarioInitialState.OriginalContentSetId;
    [JsonRequired] public San9.Content.Scenarios.SessionDefinitions Definitions { get; init; } = San9.Content.Scenarios.SessionDefinitions.Empty;
    [JsonRequired] public ImmutableArray<DeploymentPreset> DeploymentPresets { get; init; } = [];
    [JsonRequired] public ImmutableList<ChronicleFact> History { get; init; } = [];
    [JsonRequired] public SavedEnding? Ending { get; init; }
    [JsonRequired] public ImmutableDictionary<int, Presentation.StrategicContextState> StrategicContexts { get; init; } = ImmutableDictionary<int, Presentation.StrategicContextState>.Empty;
    [JsonRequired] public ImmutableArray<int> InitialPlayerForceIds { get; init; } = [];
    [JsonRequired] public ControllerKind PlayerForceController { get; init; } = ControllerKind.Player;
    [JsonRequired] public AI.OriginalAiState OriginalAi { get; init; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AI.Mushu.MushuAiState? MushuAi { get; init; }
}
