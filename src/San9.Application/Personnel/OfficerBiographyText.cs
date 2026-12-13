using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Personnel;

internal static class OfficerBiographyText
{
    internal const string LegacyChildBiography = "君主子女。";

    internal static string Child(VirtualChildRecord child, Func<int, string?> parentName, Func<int, int?> tacticCategory)
    {
        string? father = parentName(child.FatherId), mother = parentName(child.MotherId);
        string[] parents = [.. new[] { father, mother }.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!)];
        string origin = parents.Length == 0 ? LegacyChildBiography :
            $"{string.Join("和", parents)}之{(child.IsFemale ? "女" : "子")}。";
        if (!child.IsAdult) return origin;

        var strongest = RankedAbilities(child.Current);
        string strengths = Strengths(strongest);
        var categories = child.LearnedTactics.Select(tacticCategory).OfType<int>()
            .GroupBy(category => category).OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
            .Select(group => group.Key);
        return origin + (strengths.Length == 0 ? $"四艺之中，以{strongest[0].Name}见长。" : strengths) + Tactics(categories);
    }

    internal static string Strengths(OfficerAbilities abilities) => Strengths(RankedAbilities(abilities));

    private static (string Name, int Score)[] RankedAbilities(OfficerAbilities abilities) =>
        new (string Name, int Score)[] { ("统率", abilities.Leadership), ("武力", abilities.War),
            ("智略", abilities.Intelligence), ("政务", abilities.Politics) }
            .OrderByDescending(item => item.Score).Take(2).ToArray();

    private static string Strengths((string Name, int Score)[] ranked)
    {
        var distinguished = ranked.Where(item => item.Score >= 75).Select(item => item.Name).ToArray();
        if (distinguished.Length > 0) return $"{string.Join('、', distinguished)}出众。";
        return ranked[0].Score >= 55 ? $"长于{ranked[0].Name}。" : "";
    }

    internal static string Tactics(IEnumerable<int> categories)
    {
        string[] names = [.. categories.Distinct().Where(id => id >= 0 && id < OfficerCatalog.TacticCategories.Count)
            .Take(3).Select(id => OfficerCatalog.TacticCategories[id])];
        return names.Length > 0 ? $"擅长{string.Join('、', names)}兵法。" : "";
    }
}
