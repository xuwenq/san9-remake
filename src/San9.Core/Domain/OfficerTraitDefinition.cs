using System.Collections.Immutable;

namespace San9.Core.Domain;

/// <summary>Stable flag names usable in trait definitions; they mirror <see cref="OfficerPersonalization"/> switches.</summary>
public static class OfficerTraitFlags
{
    public const string Alienate = "alienate";
    public const string Burn = "burn";
    public const string Seize = "seize";
    public const string Gossip = "gossip";
    public const string FalseReport = "false-report";
    public const string Disorder = "disorder";
    public const string Inspire = "inspire";
    public const string Reinforce = "reinforce";
    public const string PreventFalseReport = "prevent-false-report";
    public const string PreventDisorder = "prevent-disorder";
    public const string AlwaysSeizeOpportunity = "always-seize-opportunity";
    public const string NeverResisted = "never-resisted";
    public const string AlwaysResist = "always-resist";
    public const string AlwaysLink = "always-link";
    public const string ForceDouble = "force-double";
    public const string BlockOpponentSpecial = "block-opponent-special";

    public static readonly ImmutableArray<string> All =
    [
        Alienate, Burn, Seize, Gossip, FalseReport, Disorder, Inspire, Reinforce,
        PreventFalseReport, PreventDisorder, AlwaysSeizeOpportunity, NeverResisted, AlwaysResist,
        AlwaysLink, ForceDouble, BlockOpponentSpecial
    ];
}

/// <summary>A named trait stored in the player's officer-traits.json file. Traits bundle personalization effects;
/// an officer may have several traits and manual overrides take precedence over traits.</summary>
public sealed record OfficerTraitDefinition(string Id, string Name)
{
    public string Description { get; init; } = "";
    /// <summary>特性档位：0=顶级(T0 红)、1=专科(T1 橙)、2=通用(T2 绿)。</summary>
    public int Tier { get; init; } = 2;
    /// <summary>兵科索引(0..8) → 熟练度上限（绝对上限）。</summary>
    public ImmutableDictionary<int, int> ProficiencyCaps { get; init; } = ImmutableDictionary<int, int>.Empty;
    /// <summary>兵科索引(0..8) → 该兵科兵法发动间隔的增减（天，可为负）。</summary>
    public ImmutableDictionary<int, int> CategoryIntervalDeltas { get; init; } = ImmutableDictionary<int, int>.Empty;
    /// <summary>兵法 id → 该兵法发动间隔的增减（天，可为负）。</summary>
    public ImmutableDictionary<int, int> TacticIntervalDeltas { get; init; } = ImmutableDictionary<int, int>.Empty;
    /// <summary>来自 <see cref="OfficerTraitFlags"/> 的开关名。</summary>
    public ImmutableArray<string> Flags { get; init; } = [];
    public double PowerMultiplier { get; init; } = 1;
    /// <summary>普通能力成长概率倍率；1=不生效，可选 2/4/10。</summary>
    public int AbilityGrowthMultiplier { get; init; } = 1;
    /// <summary>能力成长倍率可选项（含 1=不生效）。</summary>
    public static readonly ImmutableArray<int> AllowedAbilityGrowthMultipliers = [1, 2, 4, 10];

    public bool HasFlag(string flag) => Flags.IndexOf(flag) >= 0;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) throw new ArgumentException("Trait id must not be empty.", nameof(Id));
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("Trait name must not be empty.", nameof(Name));
        foreach (var (category, cap) in ProficiencyCaps)
        {
            if (category is < 0 or > 8) throw new ArgumentOutOfRangeException(nameof(ProficiencyCaps), "Tactic category must be between 0 and 8.");
            if (cap < 0) throw new ArgumentOutOfRangeException(nameof(ProficiencyCaps), "Proficiency caps must be non-negative.");
        }
        foreach (var (category, _) in CategoryIntervalDeltas)
            if (category is < 0 or > 8) throw new ArgumentOutOfRangeException(nameof(CategoryIntervalDeltas), "Tactic category must be between 0 and 8.");
        foreach (var (tacticId, _) in TacticIntervalDeltas)
            if (tacticId < 0) throw new ArgumentOutOfRangeException(nameof(TacticIntervalDeltas), "Tactic ids must be non-negative.");
        foreach (string flag in Flags)
            if (OfficerTraitFlags.All.IndexOf(flag) < 0)
                throw new ArgumentException($"Unknown trait flag '{flag}'.", nameof(Flags));
        if (double.IsNaN(PowerMultiplier) || PowerMultiplier is < 1 or > 10)
            throw new ArgumentOutOfRangeException(nameof(PowerMultiplier), "The tactic power multiplier must be between 1 and 10.");
        if (AllowedAbilityGrowthMultipliers.IndexOf(AbilityGrowthMultiplier) < 0)
            throw new ArgumentOutOfRangeException(nameof(AbilityGrowthMultiplier), "The ability growth multiplier must be 1, 2, 4 or 10.");
        if (Tier is < 0 or > 2)
            throw new ArgumentOutOfRangeException(nameof(Tier), "Trait tier must be 0, 1 or 2.");
    }
}
