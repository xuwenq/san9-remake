using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>The opening roster has its own summary followed by the nine shared tactics pages.</summary>
public static class OpeningOfficerCatalog
{
    public static IReadOnlyList<CatalogPage> Pages(ScenarioInitialState source, TextCatalog texts) => new[]
    {
        new CatalogPage("君主", [
            .. OfficerCatalog.CorePages[0].Columns.Take(6),
            new CatalogColumn("gender", "性别", 1, CatalogAlignment.Center),
            new CatalogColumn("affinity", "相性", 4, CatalogAlignment.Center)
        ])
    }.Concat(OfficerCatalog.Pages(source.Information.Tactics, source.Military?.Tactics ?? [], texts).Skip(4)).ToArray();

    public static CatalogCell Cell(OfficerDefaults person, string field, int proficiencyCap = 1000)
    {
        if (field.StartsWith("mastery.", StringComparison.Ordinal))
        {
            int category = int.Parse(field.AsSpan(8));
            if (!person.MasteredCategories.Contains(category)) return new("");
            return new(proficiencyCap.ToString(), proficiencyCap);
        }
        if (field.StartsWith("proficiency.", StringComparison.Ordinal)) return person.TacticProficiencies[int.Parse(field.AsSpan(12))];
        if (field.StartsWith("tactic.", StringComparison.Ordinal))
        {
            bool learned = person.LearnedTactics.Contains(int.Parse(field.AsSpan(7)));
            return new(learned ? "○" : "", learned ? 1 : 0);
        }
        return field switch
        {
            "name" => person.Name, "leadership" => person.Leadership, "war" => person.War,
            "intelligence" => person.Intelligence, "politics" => person.Politics,
            "learned" => person.LearnedTactics.Count,
            "gender" => new CatalogCell(person.IsFemale ? "女" : "男", person.IsFemale ? 1 : 0),
            "affinity" => person.Affinity,
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }
}
