namespace San9.Application.Presentation;

public sealed record CompanionTacticChoice(int Id, string Name, int? Category, int MinimumInterval);

/// <summary>Tactic metadata for the companion personalization interval editor.</summary>
public static class CompanionTacticCatalog
{
    public static IReadOnlyList<CompanionTacticChoice> For(StrategySnapshot view)
    {
        var names = view.Information.Tactics.ToDictionary(tactic => tactic.Id, tactic => tactic.Name);
        var rules = view.MilitaryRules?.Tactics;
        if (rules is null) return [];
        return rules.Values
            .OrderBy(rule => rule.Category is int category ? category : int.MaxValue)
            .ThenBy(rule => rule.Id)
            .Select(rule => new CompanionTacticChoice(rule.Id,
                names.TryGetValue(rule.Id, out string? name) ? name : $"#{rule.Id}", rule.Category, rule.MinimumInterval))
            .ToArray();
    }
}
