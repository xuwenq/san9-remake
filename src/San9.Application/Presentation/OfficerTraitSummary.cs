using San9.Core.Domain;

namespace San9.Application.Presentation;

/// <summary>Builds human-readable trait lines for the officer detail tactics page, e.g.
/// "飞将：骑兵、弓骑熟练度上限【1600】，兵法发动间隔【8】天".</summary>
public static class OfficerTraitSummary
{
    public static string[] Lines(StrategySnapshot view, int officerId)
    {
        var traits = OfficerPersonalizationRules.Traits(view.Companion, officerId).ToArray();
        if (traits.Length == 0) return [];
        var tactics = CompanionTacticCatalog.For(view);
        return traits.Select(trait => Describe(trait, tactics)).ToArray();
    }

    /// <summary>One-line description of a trait definition (used by the personalization editor and the detail page).</summary>
    public static string Describe(StrategySnapshot view, OfficerTraitDefinition trait) =>
        Describe(trait, CompanionTacticCatalog.For(view));

    public static string Describe(OfficerTraitDefinition trait, IReadOnlyList<CompanionTacticChoice> tactics)
    {
        string effects = Effects(trait, tactics);
        return effects.Length == 0 ? trait.Name : $"{trait.Name}：{effects}";
    }

    /// <summary>Effect description without the trait name (used by the detail page name+description display).</summary>
    public static string Effects(OfficerTraitDefinition trait, IReadOnlyList<CompanionTacticChoice> tactics)
    {
        var parts = new List<string>();
        foreach (var group in trait.ProficiencyCaps.GroupBy(pair => pair.Value).OrderByDescending(group => group.Key))
        {
            string names = string.Join("、", group.Select(pair => CategoryName(pair.Key)).Where(name => name.Length > 0));
            if (names.Length > 0) parts.Add($"{names}熟练度上限【{group.Key}】");
        }
        parts.AddRange(IntervalParts(tactics, trait));
        foreach (string flag in trait.Flags)
        {
            string label = FlagLabel(flag);
            if (label.Length > 0) parts.Add(label);
        }
        if (trait.PowerMultiplier != 1) parts.Add($"兵法威力×{trait.PowerMultiplier:0.##}");
        if (trait.AbilityGrowthMultiplier != 1) parts.Add($"能力成长×{trait.AbilityGrowthMultiplier}");
        if (parts.Count == 0 && trait.Description.Length > 0) parts.Add(trait.Description);
        return string.Join("，", parts);
    }

    private static IEnumerable<string> IntervalParts(IReadOnlyList<CompanionTacticChoice> tactics, OfficerTraitDefinition trait)
    {
        if (tactics.Count == 0) yield break;
        var entries = new List<(string Name, int? Effective, int Delta)>();
        foreach (var (category, delta) in trait.CategoryIntervalDeltas.OrderBy(pair => pair.Key))
        {
            var bases = tactics.Where(tactic => tactic.Category == category)
                .Select(tactic => tactic.MinimumInterval).Distinct().ToArray();
            if (bases.Length == 0) continue;
            string name = CategoryName(category);
            entries.Add(bases.Length == 1 ? (name, Math.Max(0, bases[0] + delta), delta) : (name, null, delta));
        }
        if (entries.Count > 0 && entries.All(entry => entry.Effective is not null) &&
            entries.Select(entry => entry.Effective).Distinct().Count() == 1)
        {
            yield return $"兵法发动间隔【{entries[0].Effective}】天";
        }
        else
        {
            foreach (var (name, effective, delta) in entries)
                yield return effective is int value
                    ? $"{name}兵法发动间隔【{value}】天"
                    : $"{name}兵法发动间隔{delta:+0;-0}天";
        }
        foreach (var (tacticId, delta) in trait.TacticIntervalDeltas.OrderBy(pair => pair.Key))
        {
            var tactic = tactics.FirstOrDefault(choice => choice.Id == tacticId);
            if (tactic is null) continue;
            yield return $"{tactic.Name}发动间隔【{Math.Max(0, tactic.MinimumInterval + delta)}】天";
        }
    }

    private static string CategoryName(int category) =>
        category >= 0 && category < OfficerCatalog.TacticCategories.Count ? OfficerCatalog.TacticCategories[category] : "";

    public static string FlagLabel(string flag) => flag switch
    {
        OfficerTraitFlags.Alienate => "离间必定成功",
        OfficerTraitFlags.Burn => "烧夷必定成功",
        OfficerTraitFlags.Seize => "夺取必定成功",
        OfficerTraitFlags.Gossip => "流言必定成功",
        OfficerTraitFlags.FalseReport => "伪报必定成功",
        OfficerTraitFlags.Disorder => "扰乱必定成功",
        OfficerTraitFlags.Inspire => "激励必定成功",
        OfficerTraitFlags.Reinforce => "救援必定成功",
        OfficerTraitFlags.PreventFalseReport => "防止伪报",
        OfficerTraitFlags.PreventDisorder => "防止扰乱",
        OfficerTraitFlags.AlwaysSeizeOpportunity => "兵法发动机会必把握",
        OfficerTraitFlags.NeverResisted => "兵法不被抵挡",
        OfficerTraitFlags.AlwaysResist => "一定抵挡敌方兵法",
        OfficerTraitFlags.AlwaysLink => "兵法联动必定成功",
        OfficerTraitFlags.ForceDouble => "兵法威力一定加倍",
        OfficerTraitFlags.BlockOpponentSpecial => "单挑阻止对手必杀",
        _ => ""
    };
}
