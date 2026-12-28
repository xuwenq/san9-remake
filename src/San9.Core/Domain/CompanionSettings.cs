using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public enum PlayerCorpsAutomationMode { Disabled, DomesticAndSearch, Full }

/// <summary>Companion options supplied by the host, independently of game saves.</summary>
public sealed record CompanionSettings
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SuppressSearchChoiceEvents { get; init; }
    public static CompanionSettings Default { get; } = new();

    [JsonRequired] public PlayerCorpsAutomationMode PlayerCorpsAutomation { get; init; }
    [JsonRequired] public bool AllowDelegatedCorpsOrders { get; init; }
    [JsonRequired] public bool PlayerAutoDomesticEnabled { get; init; }
    [JsonRequired] public bool PlayerAutoSearchEnabled { get; init; }
    [JsonRequired] public int PlayerAutoSearchMinimumPolitics { get; init; } = 45;
    [JsonRequired] public bool HideRoutineSearchReports { get; init; }
    [JsonRequired] public bool ConfigureTacticsOnFormationSelection { get; init; }
    /// <summary>Deployment starts from the last confirmed policy set. Older files lack the key, so it stays optional
    /// and falls back to the shipped default instead of failing the whole companion configuration.</summary>
    public bool RememberSortiePolicies { get; init; } = true;
    [JsonRequired] public bool DisableComputerForceConsolidation { get; init; }
    [JsonRequired] public bool DisableComputerRewardTimingRestrictions { get; init; }
    /// <summary>电脑群攻：电脑势力把玩家视为敌对目标，优先集中攻击玩家城池。</summary>
    public bool ComputerGroupAttack { get; init; }
    /// <summary>电脑积极进攻：降低进攻兵力门槛、允许落单攻势回退到常规出兵并放宽士气限制。</summary>
    public bool ComputerAggressiveAttacks { get; init; }
    /// <summary>电脑出征部队数目不限：一次攻势可由更多来源与主将分批出征。</summary>
    public bool ComputerUnlimitedSortie { get; init; }
    /// <summary>允许电脑接力救援：被攻击据点可从更远、更多的来源连续派兵救援。</summary>
    public bool ComputerRelayRelief { get; init; }
    /// <summary>电脑与玩家势力接壤时重点部署兵力：前线威胁评估提高对玩家兵力的权重。</summary>
    public bool ComputerFrontierFocusPlayer { get; init; }
    /// <summary>电脑可探索宝物：电脑势力探索时把埋藏宝物的地域纳入目标，并允许其发现宝物。</summary>
    public bool ComputerSearchTreasures { get; init; }
    /// <summary>电脑更积极征兵：取消征兵所需的士气/低兵力门槛，并在内政阶段优先安排征兵。</summary>
    public bool ComputerAggressiveRecruit { get; init; }
    /// <summary>电脑出征取消开局等待：进攻工作从开局即可执行。</summary>
    public bool ComputerAttackNoOpeningWait { get; init; }
    /// <summary>开启后，等待中的小兵候选跳过激活概率闸门（必提拔）。</summary>
    public bool TraineeAlwaysActivate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TraineeEveryXun { get; init; }
    /// <summary>新生成小兵候选的女性比例（0～100，默认30，与50张候选立绘中15张女性的原比例一致）。</summary>
    public int TraineeFemalePercent { get; init; } = 30;
    /// <summary>开启后，玩家势力可选择倭、乌丸、羌、山越、南蛮与异船等蛮族阵型。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlayerBarbarianFormations { get; init; }
    [JsonIgnore] public bool SimplifyPrisonerReturn { get; init; }
    [JsonInclude, JsonPropertyName("simplifyPrisonerReturn"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal bool? SavedSimplifyPrisonerReturn
    {
        get => SimplifyPrisonerReturn ? true : null;
        init => SimplifyPrisonerReturn = value ?? false;
    }
    [JsonRequired] public bool DisablePlayerPrisonerExecution { get; init; }
    [JsonRequired] public bool DisableComputerPrisonerExecution { get; init; }
    [JsonRequired] public int ComputerRevenuePercent { get; init; } = 100;
    [JsonRequired] public int ComputerHarvestPercent { get; init; } = 100;
    [JsonRequired] public AutomaticStrategyPermissions ComputerStrategyPermissions { get; init; } = AutomaticStrategyPermissions.All;
    [JsonRequired] public AutomaticStrategyPermissions PlayerDelegatedStrategyPermissions { get; init; } = AutomaticStrategyPermissions.All;
    [JsonRequired] public AutomaticDiplomacyPermissions ComputerDiplomacyPermissions { get; init; } = AutomaticDiplomacyPermissions.All;
    [JsonRequired] public AutomaticDiplomacyPermissions PlayerDelegatedDiplomacyPermissions { get; init; } = AutomaticDiplomacyPermissions.All;
    [JsonRequired] public AutomaticCorpsOptions ComputerCorpsOptions { get; init; } = AutomaticCorpsOptions.Default;
    [JsonRequired] public AutomaticCorpsOptions PlayerDelegatedCorpsOptions { get; init; } = AutomaticCorpsOptions.Default;
    [JsonRequired] public bool DynamicOfficerAbilityGrowth { get; init; }
    [JsonRequired] public bool InfiniteLifespan { get; init; }
    [JsonRequired] public int OfficerAbilityCap { get; init; } = 100;
    /// <summary>指定武将成长倍率：名单内武将的普通能力成长概率乘以 <see cref="GrowthBoostMultiplier"/>。
    /// 旧配置文件缺少该键时保持为空，不影响加载。</summary>
    public ImmutableArray<int> GrowthBoostOfficerIds { get; init; } = [];
    /// <summary>名单内武将的成长概率倍数，钳 1..100；倍率 ≤1 或名单为空时不生效。</summary>
    public int GrowthBoostMultiplier { get; init; } = 1;
    /// <summary>per-officer×系熟练度上限覆盖：officerId → 9 项上限（0 表示沿用全局）。
    /// 旧配置缺少该键时为空，不影响加载。</summary>
    public ImmutableDictionary<int, ImmutableArray<int>> TacticProficiencyCaps { get; init; } =
        ImmutableDictionary<int, ImmutableArray<int>>.Empty;
    /// <summary>武将个性化配置：officerId → 该武将的特性与手动配置。旧配置缺少该键时为空，不影响加载。</summary>
    public ImmutableDictionary<int, OfficerPersonalization> OfficerPersonalities { get; init; } =
        ImmutableDictionary<int, OfficerPersonalization>.Empty;
    /// <summary>特性定义（来自 userdata/officer-traits.json，运行期加载，不写入 companion-settings.json）。</summary>
    [JsonIgnore] public ImmutableDictionary<string, OfficerTraitDefinition> OfficerTraits { get; init; } =
        ImmutableDictionary<string, OfficerTraitDefinition>.Empty;
    [JsonRequired] public bool UseFacilityTacticPreset { get; init; }
    [JsonRequired] public bool EnableNavalTacticFallback { get; init; }
    [JsonRequired] public bool SuppressAdvancedNavalTactic { get; init; }
    [JsonRequired] public bool BoostMartialTacticDamage { get; init; }
    [JsonRequired] public bool ReduceSmallUnitTacticDamage { get; init; }
    [JsonRequired] public bool ReduceRangedTacticDamageAgainstFacilities { get; init; }
    [JsonRequired] public int MartialTacticDamageCoefficient { get; init; } = 10;
    [JsonRequired] public bool ReduceBattleWounded { get; init; }
    [JsonRequired] public int BattleDeathProtectionThreshold { get; init; } = 80;
    [JsonRequired] public bool AllowCommanderBattleDeaths { get; init; }
    /// <summary>女性武将免于战斗阵亡（近战、单挑、狙击）；旧配置缺少该键时默认关闭。</summary>
    public bool DisableFemaleBattleDeaths { get; init; }
    [JsonRequired] public int DuelDeathCoefficient { get; init; }
    /// <summary>单挑阵亡率上限（百分比，默认 30）；旧配置缺少该键时默认 30。</summary>
    public int DuelDeathMaxChance { get; init; } = 30;
    /// <summary>阵亡能力渐变：把「免阵亡门槛」的二元判定改为按 MAX(四维) 平滑渐变（默认关闭）。</summary>
    public bool DeathGradientEnabled { get; init; }
    /// <summary>渐变时能力极低者的阵亡率上限（百分比，默认 40）。</summary>
    public int DeathGradientLowRate { get; init; } = 40;
    /// <summary>已废弃：渐变免死阈值现统一使用 <see cref="BattleDeathProtectionThreshold"/>。
    /// 保留字段仅用于兼容仍含该键的旧配置文件。</summary>
    public int DeathGradientThreshold { get; init; } = 100;
    [JsonRequired] public bool IncreaseDurabilityDefense { get; init; }
    [JsonRequired] public int CityBattleDamagePercent { get; init; } = 100;
    [JsonRequired] public int NoRetreatCaptureBonus { get; init; } = 100;
    [JsonRequired] public bool UseHighestAbilityForCapture { get; init; }
    [JsonRequired] public bool AbilitiesAffectTacticAllocation { get; init; }
    [JsonRequired] public bool MoraleAffectsTacticCounters { get; init; }
    [JsonRequired] public bool RequireNavalTacticTraining { get; init; }
    [JsonRequired] public bool RedistributeFormationTacticBonuses { get; init; }
    [JsonRequired] public bool LeadersInspireInCombat { get; init; }
    [JsonRequired] public bool DynamicTacticProficiencyGrowth { get; init; }
    [JsonRequired] public bool AdjustIntelligenceTacticSuccess { get; init; }
    [JsonRequired] public bool ConfusionPowerAffectsDuration { get; init; }
    [JsonRequired] public bool RewardTacticParticipants { get; init; }
    [JsonRequired] public bool AffinityAffectsMartialChains { get; init; }
    [JsonRequired] public bool ProficiencyAffectsSiegePower { get; init; }
    [JsonRequired] public bool HalveFacilityIntelligenceCooldown { get; init; }
    [JsonRequired] public bool DisableDailyCombatProficiencyGain { get; init; }
    [JsonRequired] public bool AdjustSnipingChance { get; init; }
    [JsonRequired] public int SnipingChanceCoefficient { get; init; } = 5;
    [JsonRequired] public TacticAllocationCoefficients TacticAllocation { get; init; } = TacticAllocationCoefficients.Default;

    public void Validate()
    {
        if (!Enum.IsDefined(PlayerCorpsAutomation)) throw new ArgumentOutOfRangeException(nameof(PlayerCorpsAutomation));
        ArgumentOutOfRangeException.ThrowIfNegative(PlayerAutoSearchMinimumPolitics);
        ArgumentOutOfRangeException.ThrowIfNegative(ComputerRevenuePercent);
        ArgumentOutOfRangeException.ThrowIfNegative(ComputerHarvestPercent);
        ArgumentOutOfRangeException.ThrowIfNegative(CityBattleDamagePercent);
        ArgumentOutOfRangeException.ThrowIfNegative(BattleDeathProtectionThreshold);
        if (DeathGradientLowRate is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(DeathGradientLowRate), "The death gradient rate must be between 0 and 100.");
        if (DeathGradientThreshold is < 80 or > 120)
            throw new ArgumentOutOfRangeException(nameof(DeathGradientThreshold), "The death gradient threshold must be between 80 and 120.");
        if (DuelDeathCoefficient is < 0 or > 10)
            throw new ArgumentOutOfRangeException(nameof(DuelDeathCoefficient), "The duel death coefficient must be between 0 and 10.");
        if (DuelDeathMaxChance is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(DuelDeathMaxChance), "The duel death maximum chance must be between 0 and 100.");
        if (NoRetreatCaptureBonus is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(NoRetreatCaptureBonus), "The capture bonus must be between 0 and 100 percentage points.");
        ArgumentNullException.ThrowIfNull(ComputerStrategyPermissions);
        ArgumentNullException.ThrowIfNull(PlayerDelegatedStrategyPermissions);
        ArgumentNullException.ThrowIfNull(ComputerDiplomacyPermissions);
        ArgumentNullException.ThrowIfNull(PlayerDelegatedDiplomacyPermissions);
        ArgumentNullException.ThrowIfNull(ComputerCorpsOptions);
        ArgumentNullException.ThrowIfNull(PlayerDelegatedCorpsOptions);
        if (OfficerAbilityCap < 100)
            throw new ArgumentOutOfRangeException(nameof(OfficerAbilityCap), "The base ability cap must be at least 100.");
        if (GrowthBoostMultiplier is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(GrowthBoostMultiplier), "The growth boost multiplier must be between 1 and 100.");
        foreach (var (officerId, caps) in TacticProficiencyCaps)
        {
            if (caps.IsDefaultOrEmpty || caps.Length != 9)
                throw new ArgumentException($"Tactic proficiency caps for officer {officerId} must contain 9 entries.", nameof(TacticProficiencyCaps));
            for (int index = 0; index < caps.Length; index++)
                if (caps[index] < 0)
                    throw new ArgumentOutOfRangeException(nameof(TacticProficiencyCaps), "Tactic proficiency caps must be non-negative.");
        }
        foreach (var (officerId, personalization) in OfficerPersonalities)
        {
            if (officerId < 0) throw new ArgumentOutOfRangeException(nameof(OfficerPersonalities), "Officer ids must be non-negative.");
            if (personalization is null) throw new ArgumentNullException(nameof(OfficerPersonalities));
            personalization.Validate();
        }
        foreach (var (traitId, trait) in OfficerTraits)
        {
            if (trait is null) throw new ArgumentNullException(nameof(OfficerTraits));
            trait.Validate();
            if (!string.Equals(traitId, trait.Id, StringComparison.Ordinal))
                throw new ArgumentException($"Trait key '{traitId}' does not match trait id '{trait.Id}'.", nameof(OfficerTraits));
        }
        if (MartialTacticDamageCoefficient is < 5 or > 10)
            throw new ArgumentOutOfRangeException(nameof(MartialTacticDamageCoefficient), "Martial tactic damage coefficient must be between 5 and 10.");
        if (SnipingChanceCoefficient is < 0 or > 10)
            throw new ArgumentOutOfRangeException(nameof(SnipingChanceCoefficient), "Sniping chance coefficient must be between 0 and 10.");
        if (TraineeFemalePercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(TraineeFemalePercent), "The trainee female percentage must be between 0 and 100.");
        ArgumentNullException.ThrowIfNull(TacticAllocation);
        TacticAllocation.Validate();
    }
}
