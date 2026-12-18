using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>子女的六类资质。数值顺序同时是出生抽签顺序，不要重排。</summary>
public enum KinshipTalentType { Commander = 0, Warrior = 1, Strategist = 2, Advisor = 3, Administrator = 4, Generalist = 5 }

/// <summary>八格头像池的四格：武男、文男、武女、文女。</summary>
public enum KinshipPortraitCategory { MartialMale = 0, CivilMale = 1, MartialFemale = 2, CivilFemale = 3 }

/// <summary>成年预设是倍率，不是真实年数。</summary>
public enum KinshipAdultPreset { OneXun = 1, ThreeYears = 3, TwelveXun = 12, SixteenXun = 16 }

public sealed record FamilyPeriods
{
    public int Pregnancy { get; init; } = 18;
    public int Recovery { get; init; } = 9;
    public int Adult { get; init; } = 108;
    public int Opening { get; init; } = 12;
    public int Interval { get; init; } = 11;
    public int Trainee { get; init; } = 9;
    [JsonIgnore] public int LastLesson => Opening + (VirtualChildRecord.MaximumGrowthSteps - 1) * Interval;
    [JsonIgnore] public bool Valid => Pregnancy is >= 1 and <= 108 && Recovery is >= 0 and <= 108 &&
        Adult is >= 10 and <= 720 && Opening is >= 1 and <= 720 && Interval is >= 1 and <= 90 &&
        LastLesson < Adult && Trainee is >= 1 and <= 99;
    public static FamilyPeriods FromPreset(KinshipAdultPreset preset) => preset == KinshipAdultPreset.ThreeYears ? new() :
        new() { Adult = 13 * (int)preset, Opening = 4 * (int)preset, Interval = (int)preset };
}

public enum KinshipDecisionKind { None = 0, ChildName = 2 } // PrenatalCare = 1 已下线，仅保留编号兼容旧存档

/// <summary>一名君主配偶的孕期。ProgressXun 每旬 +1，18 旬正常出生；本版本不设安胎/难产。</summary>
public sealed record PregnancyRecord(
    int Id,
    int ForceId,
    int FatherId,
    int MotherId,
    int StartXun,
    int ProgressXun,
    int CareChoice,
    bool Completed)
{
    // 以下三个 Care 常量只用于读旧档与边界校验，本版本不再写入待决/静养。
    public const int CareUndecided = 0;
    public const int CareRest = 1;
    public const int CareNormal = 2;
    public const int CareXun = 6;
    public const int BirthXun = 18;
    public const int LegacyBirthXun = 27;
    // Old saves predate duration snapshots and ran for 27 xun.
    public int Duration { get; init; } = LegacyBirthXun;
    public const int RecoveryXuns = 9;
}

/// <summary>
/// 虚拟子女。出生即预留一个武将 id，但不进入武将列表；成年时才转成 OfficerState。
/// Initial 出生定稿，Current 只增不减，GrowthSteps 到 9 后停止成长。
/// </summary>
public sealed record VirtualChildRecord(
    int Id,
    int ForceId,
    int FatherId,
    int MotherId,
    string Surname,
    string GivenName,
    bool IsFemale,
    KinshipTalentType Talent,
    KinshipPortraitCategory Category,
    int PortraitSlot,
    string PortraitKey,
    int TalentSum,
    OfficerAbilities Initial,
    OfficerAbilities Current,
    int GrowthSteps,
    int BornXun,
    KinshipAdultPreset Preset,
    int? MentorId,
    int Policy,
    ImmutableArray<int> CandidateTactics,
    ImmutableArray<int> LearnedTactics,
    int Affinity,
    int Personality,
    int LifespanTier,
    bool IsWeak,
    bool Named,
    bool IsAdult,
    ImmutableArray<string> EventLog,
    int Injury = 0,
    ImmutableArray<int> PendingTacticChoices = default)
{
    public const int MaximumGrowthSteps = 9;
    public FamilyPeriods? Periods { get; init; }

    public int Evaluation { get; init; } = 1;
    public ImmutableArray<int> TrainingHistory { get; init; } = [0, 0, 0];
    public ImmutableArray<int> Proficiencies { get; init; } = [0, 0, 0, 0, 0, 0, 0, 0, 0];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ChildTeachingPrompt? PendingTeaching { get; init; }

    public ImmutableArray<int> PendingTacticChoices { get; init; } =
        PendingTacticChoices.IsDefault ? [] : PendingTacticChoices;

    [JsonIgnore] public string FullName => Surname + GivenName;
    [JsonIgnore] public bool IsTraining => Named && !IsAdult && GrowthSteps < MaximumGrowthSteps;
}

/// <summary>
/// 一个势力的血统键与通用池占位。FamilyKey 在第一次进入本系统时写一次，换君不变；0 表示通用池。
/// </summary>
public sealed record KinshipForceState(
    int ForceId,
    int FamilyKey,
    int NextConceptionXun,
    int GenericMartialMale,
    int GenericMartialFemale,
    int GenericCivilMale,
    int GenericCivilFemale)
{
    public static KinshipForceState Create(int forceId, int familyKey) =>
        new(forceId, familyKey, 0, 0, 1, 0, 1);
}

/// <summary>破誓后的十年禁仕。绑势力，不随换君解除。</summary>
public sealed record KinshipBan(int ForceId, int OfficerId, int UntilYear);

/// <summary>指令结果：拒绝原因与本次产生的事件。成功时 Rejection 为 None。</summary>
public sealed record KinshipActionResult(CommandRejection Rejection, IReadOnlyList<DomainEvent> Events)
{
    public bool Accepted => Rejection == CommandRejection.None;
    public static KinshipActionResult Reject(CommandRejection rejection) => new(rejection, []);
}
