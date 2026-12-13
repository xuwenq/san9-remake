namespace San9.Headless;

public sealed record HeadlessFailure(string Code, string Message, int? Line = null);
public sealed record ContentCoverage(int Forces, int Settlements, int Officers, int Units, int Corps, int Treasures, int Relations);
public sealed record EvaluationMachine(string Framework, string OperatingSystem, string Architecture, int LogicalProcessors);
public sealed record OriginalAiXunMeasurement(Core.Simulation.GameClock Clock, long Microseconds, long AllocatedBytes);
public sealed class OriginalAiWorkMeasurement(int corpsId, string work)
{
    public int CorpsId { get; } = corpsId;
    public string Work { get; } = work;
    public int Runs { get; set; }
    public long Attempts { get; set; }
    public long Submitted { get; set; }
    public long TotalMicroseconds { get; set; }
    public long MaximumMicroseconds { get; set; }
    public long AllocatedBytes { get; set; }
    public long PathQueries { get; set; }
    public long PathSearches { get; set; }
    public long PathExpanded { get; set; }
    public long PathEndpointExpanded { get; set; }
}

/// <summary>One per-force observation taken at the end of a xun. Pure observation: reading the published snapshot never changes the world.</summary>
public sealed record ForceSample(int Xun, int ForceId, string Group, int AiKind, int Cities, long Soldiers,
    int Officers, long Money, long Food)
{
    /// <summary>Displayed trust and the base trust the search event gates read; both decide which events can fire.</summary>
    public int Trust { get; init; }
    public int BaseTrust { get; init; }
}

/// <summary>
/// One search encounter the player seat was actually asked about. `Options` is the option list the public prompt
/// returned, so the report shows what the player would have seen, not a reconstruction.
/// </summary>
public sealed record SearchEncounterRecord(int Xun, int ForceId, int OfficerId, int PlaceId, string Encounter,
    string? EventId, int Step, string Answer, string[] Options);

/// <summary>Per-force event totals. Group A is the candidate side of the split, group B the control side; both carry the AI kind actually in use.</summary>
public sealed class ForceOutcome(int forceId, string group, int aiKind)
{
    public int ForceId { get; } = forceId;
    public string Group { get; } = group;
    public int AiKind { get; } = aiKind;
    public int Captures { get; set; }
    public int Losses { get; set; }
    public long AttackSubmissions { get; set; }
    public long WorkSubmissions { get; set; }
    public int? EliminatedXun { get; set; }
}

public sealed class HeadlessReport
{
    public string Goal { get; set; } = "G03";
    public string Policy { get; set; } = "replay";
    public Dictionary<string, int> Activities { get; set; } = [];
    public long ResourceShortfall { get; set; }
    public long SaturationLoss { get; set; }
    public string Mode { get; set; } = "unknown";
    public bool Success { get; set; }
    public string RulesVersion { get; init; } = Application.SessionProtocol.RulesVersion;
    public List<Application.RulesVersionWarning> RulesVersionWarnings { get; set; } = [];
    public ulong? Seed { get; set; }
    public string? CommandLog { get; set; }
    public string? EventLog { get; set; }
    public string? AttemptLog { get; set; }
    public long CompletedXun { get; set; }
    public string TerminationReason { get; set; } = "failure";
    public Core.Simulation.TerminalResult? Terminal { get; set; }
    public Core.Domain.EndingResult? Ending { get; set; }
    public HeadlessFailure? FirstFailure { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int AcceptedOperations { get; set; }
    public int AlreadyProcessedOperations { get; set; }
    public int DevelopmentCommands { get; set; }
    public int WaitCommands { get; set; }
    public Dictionary<string, int> PersonnelEvents { get; set; } = [];
    public Dictionary<string, int> LifecycleEvents { get; set; } = [];
    public Dictionary<string, int> MilitaryEvents { get; set; } = [];
    public Dictionary<string, int> DiplomacyStrategyEvents { get; set; } = [];
    public int RestoreCount { get; set; }
    public ContentCoverage? Coverage { get; set; }
    public EvaluationMachine Machine { get; } = new(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        System.Runtime.InteropServices.RuntimeInformation.OSDescription,
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(), Environment.ProcessorCount);
    public long BattleSoldierLoss { get; set; }
    public long BattleDead { get; set; }
    public long UnrecoveredSoldiers { get; set; }
    public string ProactiveAi { get; } = Application.AI.OriginalAiState.CurrentVersion;
    public List<OriginalAiXunMeasurement> OriginalAiXuns { get; } = [];
    public List<OriginalAiWorkMeasurement> OriginalAiWorkCosts { get; } = [];
    public string AiSplit { get; set; } = "none";
    public bool AiControl { get; set; }
    public int SampleEvery { get; set; } = 1;
    public List<int> GroupAForceIds { get; } = [];
    public List<int> EnhancedForceIds { get; } = [];
    public List<ForceSample> ForceSamples { get; } = [];
    public List<ForceOutcome> ForceOutcomes { get; } = [];
    public string SearchPolicy { get; set; } = "none";
    public bool SearchAllTargets { get; set; }
    public List<int> SearchTargets { get; } = [];
    public int SearchLimit { get; set; } = 1;
    public string SearchAnswer { get; set; } = "decline";
    public bool SuppressSearchChoices { get; set; }
    public int SearchCommands { get; set; }
    public List<SearchEncounterRecord> SearchEncounters { get; } = [];
    public Dictionary<string, int> SearchEventResolutions { get; set; } = [];
    public string Scope { get; set; } = "Original economic AI cycle and optional player scripts, save and replay; later personnel, military and diplomacy policies remain pending.";
}
