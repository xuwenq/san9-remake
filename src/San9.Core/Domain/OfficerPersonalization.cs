using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

/// <summary>Per-officer personalization (武将个性化): optional traits plus manual overrides.
/// Every flag defaults off; the record is optional in the settings JSON.
/// Effective values combine manual (highest), traits, then global defaults.</summary>
public sealed record OfficerPersonalization
{
    /// <summary>Assigned trait ids, looked up in <see cref="CompanionSettings.OfficerTraits"/>.</summary>
    public ImmutableArray<string> TraitIds { get; init; } = [];

    // 计略个性化：以下八种计略指令必定成功（教谕、阵形抵抗、高士气、熟练度减伤等防御判定仍照常生效）。
    public bool Alienate { get; init; }
    public bool Burn { get; init; }
    public bool Seize { get; init; }
    public bool Gossip { get; init; }
    public bool FalseReport { get; init; }
    public bool Disorder { get; init; }
    public bool Inspire { get; init; }
    public bool Reinforce { get; init; }
    /// <summary>目标部队含此武将时，敌方「伪报」必定失败。</summary>
    public bool PreventFalseReport { get; init; }
    /// <summary>目标部队含此武将时，敌方「扰乱」必定失败。</summary>
    public bool PreventDisorder { get; init; }

    // 兵法个性化
    /// <summary>所在部队的兵法发动机会把握概率视为 100%（设施兵法按其发动武将判定）。</summary>
    public bool AlwaysSeizeOpportunity { get; init; }
    /// <summary>此武将发动的兵法一定不被敌方熟练度抵挡。</summary>
    public bool NeverResisted { get; init; }
    /// <summary>此武将所在部队一定抵挡敌方兵法（防御优先于攻击）。</summary>
    public bool AlwaysResist { get; init; }
    /// <summary>此武将参与或发动兵法时，同系兵法联动必定成功。</summary>
    public bool AlwaysLink { get; init; }
    /// <summary>此武将发动的兵法威力一定加倍（出动画）。</summary>
    public bool ForceDouble { get; init; }
    /// <summary>此武将发动的兵法威力倍率（1 表示不生效，范围 1..10）。联动时只按发动者计算。</summary>
    public double PowerMultiplier { get; init; } = 1;
    /// <summary>逐兵法最小间隔覆盖：tacticId → 间隔（0 表示无冷却）；未列出的兵法沿用原值。</summary>
    public ImmutableDictionary<int, int> TacticIntervals { get; init; } = ImmutableDictionary<int, int>.Empty;

    // 单挑个性化
    /// <summary>此武将单挑时，对手无法发动动画必杀与双倍必杀。</summary>
    public bool BlockOpponentSpecial { get; init; }

    public static OfficerPersonalization Default { get; } = new();

    /// <summary>True when any personalization option or trait assignment is set (used by the editor to list configured officers).</summary>
    [JsonIgnore]
    public bool IsActive => !TraitIds.IsDefaultOrEmpty || Alienate || Burn || Seize || Gossip || FalseReport ||
        Disorder || Inspire || Reinforce || PreventFalseReport || PreventDisorder || AlwaysSeizeOpportunity ||
        NeverResisted || AlwaysResist || AlwaysLink || ForceDouble || PowerMultiplier != 1 ||
        !TacticIntervals.IsEmpty || BlockOpponentSpecial;

    public void Validate()
    {
        if (double.IsNaN(PowerMultiplier) || PowerMultiplier is < 1 or > 10)
            throw new ArgumentOutOfRangeException(nameof(PowerMultiplier), "The tactic power multiplier must be between 1 and 10.");
        foreach (var (tacticId, interval) in TacticIntervals)
        {
            if (tacticId < 0)
                throw new ArgumentOutOfRangeException(nameof(TacticIntervals), "Tactic ids must be non-negative.");
            if (interval < 0)
                throw new ArgumentOutOfRangeException(nameof(TacticIntervals), "Tactic intervals must be non-negative.");
        }
        foreach (string traitId in TraitIds)
            if (string.IsNullOrWhiteSpace(traitId))
                throw new ArgumentException("Trait ids must not be empty.", nameof(TraitIds));
    }
}
