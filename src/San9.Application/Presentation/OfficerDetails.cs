using San9.Application.Personnel;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Presentation;

/// <summary>武将详情中的一个关系分组。</summary>
public sealed record OfficerRelationView(string Label, string Name)
{
    public string Text => Name.Length == 0 ? Label : $"{Label}：{Name}";
}

public enum OfficerDetailPage { Status, Tactics }
public sealed class OfficerDetailState
{
    public const int VisibleRows = 18;
    public int[] Candidates { get; private set; } = [];
    public int CurrentId { get; private set; }
    public int? FocusedId { get; private set; }
    public int Offset { get; private set; }
    public OfficerDetailPage Page { get; private set; }
    public void Open(IEnumerable<int> candidates, int current)
    {
        var ids = candidates.ToArray();
        if (ids.Distinct().Count() != ids.Length || !ids.Contains(current)) throw new ArgumentException("Invalid detail candidates.");
        Candidates = ids; CurrentId = current; FocusedId = null; Page = OfficerDetailPage.Status;
        Scroll(Array.IndexOf(ids, current));
    }
    public void Refresh(IEnumerable<int> candidates)
    {
        var available = candidates.ToHashSet();
        Candidates = Candidates.Where(available.Contains).Concat(available.Except(Candidates)).ToArray();
        if (!available.Contains(CurrentId) && Candidates.Length > 0) CurrentId = Candidates[0];
        if (FocusedId is int focused && !available.Contains(focused)) FocusedId = null;
        Scroll(Offset);
    }
    public void PointAt(int id)
    {
        if (!Candidates.Contains(id)) throw new ArgumentOutOfRangeException(nameof(id));
        FocusedId = id;
    }
    public void ClearFocus() => FocusedId = null;
    public void Activate(int id) { PointAt(id); CurrentId = id; }
    public void SelectPage(OfficerDetailPage page)
    {
        if (!Enum.IsDefined(page)) throw new ArgumentOutOfRangeException(nameof(page));
        Page = page;
    }
    public void Scroll(int offset) => Offset = Math.Clamp(offset, 0, Math.Max(0, Candidates.Length - VisibleRows));
    public void MoveFocus(int delta)
    {
        int index = Math.Clamp(Array.IndexOf(Candidates, FocusedId ?? CurrentId) + delta, 0, Candidates.Length - 1);
        PointAt(Candidates[index]);
        if (index < Offset) Scroll(index);
        else if (index >= Offset + VisibleRows) Scroll(index - VisibleRows + 1);
    }
}

public sealed record OfficerDetailData(string Name, string Biography, string PortraitRole, OfficerAbilities RadarAbilities,
    string[] AbilityValues, InformationField[][] Fields, OfficerTacticGroup[] Tactics, int[] Treasures,
    OfficerRelationView[] Relations)
{ public bool IsDeceased { get; init; } public string[] TraitLines { get; init; } = [];
  public OfficerTraitView[] TraitEntries { get; init; } = []; }
public enum OfficerTacticCapTier { Normal, Green, Orange, Red }
public sealed record OfficerTacticGroup(string Name, int Proficiency, OfficerTactic[] Tactics)
{
    /// <summary>Cap tier for this system from the effective cap: 1001..1499 green, 1500..1999 orange, ≥2000 red.</summary>
    public OfficerTacticCapTier CapTier { get; init; }
}
public sealed record OfficerTraitView(string Name, int Tier, string Effects);
public sealed record OfficerTactic(string Name, bool Available)
{
    /// <summary>True when this officer's trait/manual personalization shortens this tactic's interval.</summary>
    public bool IntervalReduced { get; init; }
    public int? EffectiveInterval { get; init; }
    public int? BaseInterval { get; init; }
}

public static class OfficerDetails
{
    private static readonly string[][] FieldIds =
    [
        ["force", "corps", "home", "location", "service", "status"],
        ["office", "capacity", "salary", "loyalty"],
        ["gender", "personality", "affinity", "age", "health"],
        ["order", "target-person", "target-place", "arrival", "formation", "equipped-tactic"]
    ];
    private static OfficerTacticCapTier TierFor(StrategySnapshot view, int officerId, int category)
    {
        int cap = OfficerCatalog.ProficiencyCap(view, officerId, category);
        return cap >= 2000 ? OfficerTacticCapTier.Red
            : cap >= 1500 ? OfficerTacticCapTier.Orange
            : cap > 1000 ? OfficerTacticCapTier.Green
            : OfficerTacticCapTier.Normal;
    }

    public static OfficerDetailData Read(StrategySnapshot view, TextCatalog texts, int id)
    {
        var officer = view.Officers.Single(o => o.Id == id);
        var person = view.World.Officers.Single(o => o.Id == id);
        var values = new Dictionary<string, InformationField>();
        var tactics = new List<OfficerTacticGroup>();
        var tacticRules = view.MilitaryRules?.Tactics;
        var pages = OfficerCatalog.Pages(view, texts);
        for (int page = 0; page < pages.Count; page++)
        {
            var definition = pages[page];
            var row = OfficerCatalog.Read(view, texts, page, null, null, id).Rows.Single(r => r.Key.Id == id);
            for (int c = 0; c < definition.Columns.Length; c++)
                values[definition.Columns[c].Id] = new(definition.Columns[c].Title, row.Cells[c].Text);
            if (page >= 4)
            {
                var cells = definition.Columns.Select((column, index) => (Column: column, Cell: row.Cells[index])).ToArray();
                tactics.Add(new(definition.Title,
                    (int)cells.Single(c => c.Column.Id.StartsWith("proficiency.", StringComparison.Ordinal)).Cell.Number!.Value,
                    cells.Where(c => c.Column.Id.StartsWith("tactic.", StringComparison.Ordinal))
                        .Select(c =>
                        {
                            int tacticId = int.Parse(c.Column.Id.AsSpan("tactic.".Length));
                            int? baseInterval = null;
                            int? effectiveInterval = null;
                            if (tacticRules is not null && tacticRules.TryGetValue(tacticId, out var rule))
                            {
                                baseInterval = rule.MinimumInterval;
                                effectiveInterval = OfficerPersonalizationRules.TacticInterval(view.Companion, id, tacticId, rule.Category, rule.MinimumInterval);
                            }
                            return new OfficerTactic(c.Column.Title, c.Cell.Number > 0)
                            {
                                IntervalReduced = baseInterval is int baseValue && effectiveInterval is int effectiveValue && effectiveValue < baseValue,
                                BaseInterval = baseInterval,
                                EffectiveInterval = effectiveInterval
                            };
                        }).ToArray())
                    { CapTier = TierFor(view, id, page - 4) });
            }
        }
        string name = texts.Resolve(officer.NameKey);
        if (officer.CourtesyNameKey is string courtesy) name += $"〈{texts.Resolve(courtesy)}〉";
        int[] Base(OfficerAbilities a) => [a.Leadership, a.War, a.Intelligence, a.Politics];
        var current = Base(officer.Abilities);
        var abilityValues = Base(person.BaseAbilities).Select((value, i) => current[i] == value ? $"{value}" : $"{value}{current[i] - value:+0;-0}").ToArray();
        var visibleNames = view.Officers.ToDictionary(o => o.Id);
        string? VisibleName(int officerId) => visibleNames.TryGetValue(officerId, out var related)
            ? texts.Resolve(related.NameKey) : null;
        var child = view.World.Simulation.VirtualChildren.FirstOrDefault(item => item.Id == id && item.IsAdult);
        var parent = view.World.Officers.FirstOrDefault(item => item.Id == person.ParentId);
        var relations = new List<OfficerRelationView>();
        AddRelation("父亲", parent is { IsFemale: false } ? [parent.Id] : []);
        AddRelation("母亲", child is not null ? [child.MotherId] : parent is { IsFemale: true } ? [parent.Id] : []);
        var namedRelations = person.Relations ?? [];
        AddRelation("义兄弟", namedRelations.Where(relation => relation.Kind == OfficerRelationKind.SwornBrother)
            .Select(relation => relation.OtherId));
        AddRelation("配偶", namedRelations.Where(relation => relation.Kind == OfficerRelationKind.Spouse)
            .Select(relation => relation.OtherId));

        void AddRelation(string label, IEnumerable<int> officerIds)
        {
            string names = string.Join("、", officerIds.Distinct().Select(VisibleName)
                .Where(name => !string.IsNullOrWhiteSpace(name)));
            if (names.Length > 0) relations.Add(new(label, names));
        }
        string biography = officer.BiographyKey is string bio ? texts.ResolveRich(bio) : "";
        if ((string.IsNullOrWhiteSpace(biography) || biography.Trim() == OfficerBiographyText.LegacyChildBiography) &&
            child is not null)
        {
            string? ParentName(int parentId) => visibleNames.TryGetValue(parentId, out var related) &&
                texts.Entries.TryGetValue(related.NameKey, out string? parentName) ? parentName : null;
            biography = MessageMarkup.Escape(OfficerBiographyText.Child(child, ParentName, view.TacticCategory));
        }
        return new(name, biography, $"information-person-{id}",
            officer.Abilities, abilityValues, FieldIds.Select(column => column.Select(key => values[key]).ToArray()).ToArray(),
            tactics.ToArray(), view.World.Treasures.Where(t => t.HolderId == id).Select(t => t.Id).ToArray(), relations.ToArray())
        {
            IsDeceased = person.Status == OfficerStatus.Dead,
            TraitLines = OfficerTraitSummary.Lines(view, id),
            TraitEntries = OfficerPersonalizationRules.Traits(view.Companion, id)
                .Select(trait => new OfficerTraitView(trait.Name, trait.Tier, OfficerTraitSummary.Effects(trait, CompanionTacticCatalog.For(view)))).ToArray()
        };
    }
}
