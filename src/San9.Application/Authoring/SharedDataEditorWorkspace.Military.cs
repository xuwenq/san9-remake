using System.Collections.Immutable;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Authoring;

public sealed partial class SharedDataEditorWorkspace
{
    private readonly Dictionary<int, (FormationRule Rule, FormationCatalogDefinition Catalog)> _formationBaselines;
    private readonly Dictionary<int, (TacticRule Rule, TacticCatalogDefinition Catalog)> _tacticBaselines;

    public FormationRule GetFormation(int id) => Catalog.FormationRules[id];
    public bool IsFormationChanged(int id) => !ContentComparison.Equal(GetFormation(id), SavedCatalog.FormationRules.GetValueOrDefault(id)) ||
        !ContentComparison.Equal(GetFormationCatalog(id), SavedCatalog.FormationDefinitions.GetValueOrDefault(id));

    public MilitaryEditConfirmation? SetFormation(FormationRule formation) => EditFormation(formation);

    public MilitaryEditConfirmation? RestoreFormation(int id) => EditFormation(_formationBaselines[id].Rule, restoreCatalog: true);

    private MilitaryEditConfirmation? EditFormation(FormationRule formation, bool restoreCatalog = false)
    {
        ContentStructure.Validate(formation);
        if (!Catalog.FormationRules.TryGetValue(formation.Id, out var current))
            throw new InvalidDataException("只能修改现有阵形，不能改变阵形身份。");
        var military = Definitions.Military!;
        ValidateFormationEdit(military, current, formation);
        var automatic = formation.Tactics?.AutomaticTactics ?? [];
        var candidate = military with
        {
            Formations = military.Formations.Replace(current, formation),
            Tactics = automatic.IsEmpty ? military.Tactics :
                ChangeFormationCompatibility(military.Tactics, formation.Id, t => automatic.Contains(t.Id))
        };
        var baseline = _formationBaselines[formation.Id];
        var draft = Definitions with { Military = candidate };
        return ApplyMilitaryEdit(restoreCatalog ? WithFormationCatalog(draft, baseline.Catalog) : ProjectFormation(draft, baseline, formation));
    }

    public FormationCatalogDefinition GetFormationCatalog(int id) => Catalog.FormationDefinitions[id];
    public void SetFormationCatalog(FormationCatalogDefinition value) => Definitions = WithFormationCatalog(Definitions, value);

    private static ScenarioDefinitions WithFormationCatalog(ScenarioDefinitions draft, FormationCatalogDefinition value)
    {
        var entries = draft.Information.Formations.ToArray();
        int index = Array.FindIndex(entries, f => f.Id == value.Id);
        if (index < 0) throw new InvalidDataException("找不到阵形。");
        entries[index] = value;
        return draft with { Information = draft.Information with { Formations = entries } };
    }

    public TacticRule GetTactic(int id) => Catalog.TacticRules[id];
    public TacticCatalogDefinition GetTacticCatalog(int id) => Catalog.TacticDefinitions[id];
    public bool IsTacticChanged(int id) => !ContentComparison.Equal(GetTactic(id), SavedCatalog.TacticRules.GetValueOrDefault(id)) ||
        !ContentComparison.Equal(GetTacticCatalog(id), SavedCatalog.TacticDefinitions.GetValueOrDefault(id));
    public MilitaryEditConfirmation? SetTactic(TacticRule value) => EditTactic(value);

    public MilitaryEditConfirmation? RestoreTactic(int id) => EditTactic(_tacticBaselines[id].Rule, restoreCatalog: true);

    private MilitaryEditConfirmation? EditTactic(TacticRule value, bool restoreCatalog = false)
    {
        ContentStructure.Validate(value);
        if (!Catalog.TacticRules.TryGetValue(value.Id, out var current))
            throw new InvalidDataException("只能修改现有兵法。");
        var military = Definitions.Military!;
        var baseline = _tacticBaselines[value.Id];
        if (value.Effect != baseline.Rule.Effect)
            throw new InvalidDataException("本页保留兵法效果类型。");
        if (value.TargetTerrain != TacticTargetTerrain.Any && value.AffectsFacilities)
            throw new InvalidDataException($"兵法「{MilitaryTacticName(value.Id)}」不能同时限制部队目标地形和作用于设施。");
        foreach (int id in value.CompatibleFormations)
            if (!military.Formations.Any(f => f.Id == id))
                throw new InvalidDataException($"兵法「{MilitaryTacticName(value.Id)}」引用的适配阵形 ID {id} 已不存在。");
        var removed = current.CompatibleFormations.Except(value.CompatibleFormations).ToHashSet();
        var candidate = military with
        {
            Tactics = military.Tactics.Replace(current, value),
            Formations = removed.Count == 0 ? military.Formations : military.Formations.Select(f =>
                removed.Contains(f.Id) && f.Tactics is { } profile && profile.AutomaticTactics.Contains(value.Id)
                    ? f with { Tactics = profile with { AutomaticTactics = profile.AutomaticTactics.Remove(value.Id) } }
                    : f).ToImmutableArray()
        };
        var draft = Definitions with { Military = candidate };
        return ApplyMilitaryEdit(restoreCatalog ? WithTacticCatalog(draft, baseline.Catalog) : draft);
    }
    public void SetTacticCatalog(TacticCatalogDefinition value) => Definitions = WithTacticCatalog(Definitions, value);

    private static ScenarioDefinitions WithTacticCatalog(ScenarioDefinitions draft, TacticCatalogDefinition value)
    {
        var entries = draft.Information.Tactics.ToArray();
        int index = Array.FindIndex(entries, t => t.Id == value.Id);
        if (index < 0) throw new InvalidDataException("找不到兵法。");
        entries[index] = value;
        return draft with { Information = draft.Information with { Tactics = entries } };
    }

    public bool IsCreatedFormation(int id) => Formations.Any(f => f.Id == id) &&
        _baseDefinitions.Military?.Formations.Any(f => f.Id == id) != true;
    public bool IsCreatedTactic(int id) => Tactics.Any(t => t.Id == id) &&
        _baseDefinitions.Military?.Tactics.Any(t => t.Id == id) != true;
    public IReadOnlyList<FormationCatalogDefinition> FormationAppearances => _baseDefinitions.Information.Formations
        .DistinctBy(f => f.MapAppearanceId).ToArray();
    public IReadOnlyList<TacticCatalogDefinition> TacticAppearances(TacticEffect effect) => _baseDefinitions.Information.Tactics
        .Where(t => t.BattleAppearanceId is not null && _baseDefinitions.Military!.Tactics.Any(r => r.Id == t.Id && r.Effect == effect))
        .DistinctBy(t => t.BattleAppearanceId).ToArray();

    public async Task<FormationRule> CreateFormationAsync(int? copyFrom = null, CancellationToken token = default)
    {
        var draft = Definitions;
        var source = copyFrom is int original ? GetFormation(original) : null;
        var appearance = source is not null ? GetFormationCatalog(source.Id) :
            FormationAppearances.FirstOrDefault(f => _baseDefinitions.Military!.Formations.Any(r => r.Id == f.Id && r.TravelMode == TravelMode.Land))
                ?? throw new InvalidDataException("请先提供可复用的陆上阵形外观。");
        int id = await AllocateDefinitionIdentityAsync(DefinitionKind.Formation, token);
        EnsureDefinitionDraft(draft, token);
        var rule = source is not null ? source with { Id = id } :
            new FormationRule(id, 50, 0, 100000, 1, new(3, 3), TravelMode.Land)
            {
                Positions = [new(1, BattleRank.Middle)], Vision = new(15, 360),
                Combat = new(10, 10, 0, 10, 50), Attack = new(10, false), Tactics = new(15, 2, [], []),
                PlayerOnly = true
            };
        var catalog = source is not null ? appearance with { Id = id, Name = appearance.Name + "副本" } :
            new FormationCatalogDefinition(id, "新阵形") { MapAppearanceId = appearance.MapAppearanceId,
                Presentation = new(3, 3, [new(1, 1)], 3, 360, null, null) };
        var military = draft.Military!;
        Definitions = draft with
        {
            NextFormationId = (long)id + 1,
            Military = military with
            {
                Formations = military.Formations.Add(rule),
                Tactics = source is null ? military.Tactics :
                    ChangeFormationCompatibility(military.Tactics, id, t => t.CompatibleFormations.Contains(source.Id))
            },
            Information = draft.Information with { Formations = [.. draft.Information.Formations, catalog] }
        };
        _formationBaselines.Add(id, (rule, catalog));
        return rule;
    }

    public async Task<TacticRule> CreateTacticAsync(int? copyFrom = null, CancellationToken token = default)
    {
        if (Definitions.Military is null) throw new InvalidDataException("内容库没有军事规则。");
        var draft = Definitions;
        var source = copyFrom is int original ? GetTactic(original) : null;
        int id = await AllocateDefinitionIdentityAsync(DefinitionKind.Tactic, token);
        EnsureDefinitionDraft(draft, token);
        var rule = source is not null ? source with { Id = id } : new TacticRule(id, 0, TacticEffect.Martial, 10, 5, 100, true, false, []);
        var catalog = source is not null ? GetTacticCatalog(source.Id) with { Id = id, Name = GetTacticCatalog(source.Id).Name + "副本" } :
            new TacticCatalogDefinition(id, "新兵法") { BattleAppearanceId = TacticAppearances(TacticEffect.Martial).FirstOrDefault()?.BattleAppearanceId };
        Definitions = draft with
        {
            NextTacticId = (long)id + 1,
            Military = draft.Military with { Tactics = draft.Military.Tactics.Add(rule) },
            Information = draft.Information with { Tactics = [.. draft.Information.Tactics, catalog] }
        };
        _tacticBaselines.Add(id, (rule, catalog));
        return rule;
    }

    public string[] FormationCompatibilityNames(int id) => (Definitions.Military?.Tactics ?? [])
        .Where(t => t.CompatibleFormations.Contains(id)).Select(t => MilitaryTacticName(t.Id)).ToArray();

    public Task DeleteFormationAsync(int id, CancellationToken token = default) =>
        DeleteFormationAsync(id, removeCompatibility: false, token);

    public async Task DeleteFormationAsync(int id, bool removeCompatibility, CancellationToken token = default)
    {
        if (!IsCreatedFormation(id)) throw new InvalidDataException("仅能删除自建阵形，原有阵形可编辑、可复制。");
        var draft = Definitions;
        var military = draft.Military!;
        if (!removeCompatibility && FormationCompatibilityNames(id) is { Length: > 0 } compatible)
            throw new InvalidDataException($"阵形「{MilitaryFormationName(id)}」仍适配以下兵法，请先在兵法页解除适配。\n{string.Join('、', compatible)}");
        var candidate = draft with
        {
            Military = military with
            {
                Formations = military.Formations.Remove(GetFormation(id)),
                Tactics = removeCompatibility ? ChangeFormationCompatibility(military.Tactics, id, _ => true, enabled: false) : military.Tactics
            },
            Information = draft.Information with { Formations = draft.Information.Formations.Where(f => f.Id != id).ToArray() }
        };
        await ValidateDefinitionDeletionAsync(draft, candidate, "阵形", token);
        _formationBaselines.Remove(id);
    }

    public async Task DeleteTacticAsync(int id, CancellationToken token = default)
    {
        if (!IsCreatedTactic(id)) throw new InvalidDataException("仅能删除自建兵法，原有兵法可编辑、可复制。");
        var draft = Definitions;
        var candidate = draft with
        {
            Military = draft.Military! with { Tactics = draft.Military.Tactics.Remove(GetTactic(id)) },
            Information = draft.Information with { Tactics = draft.Information.Tactics.Where(t => t.Id != id).ToArray() }
        };
        await ValidateDefinitionDeletionAsync(draft, candidate, "兵法", token);
        _tacticBaselines.Remove(id);
    }

    private static void ValidateProfiles(ScenarioDefinitions definitions, IEnumerable<OfficerDefaults> profiles, string scope)
    {
        var tactics = (definitions.Military?.Tactics ?? []).Select(t => t.Id).ToHashSet();
        foreach (var person in profiles)
        {
            if (person.Biography is { } biography)
            {
                try { MessageStyles.ValidateMarkup(biography); }
                catch (InvalidDataException error) { throw new InvalidDataException($"{scope}：{person.Name}（{person.Id}）的列传格式无效：{error.Message}", error); }
            }
            if (person.LearnedTactics.FirstOrDefault(id => !tactics.Contains(id), -1) is >= 0 and var missing)
                throw new InvalidDataException($"{scope}：{person.Name}（{person.Id}）的已学兵法引用不存在的兵法 {missing}。");
        }
    }
    private static ScenarioDefinitions ProjectFormation(ScenarioDefinitions definitions,
        (FormationRule Rule, FormationCatalogDefinition Catalog) baseline, FormationRule rule)
    {
        int index = Array.FindIndex(definitions.Information.Formations, f => f.Id == rule.Id);
        if (index < 0 || baseline.Catalog.Presentation is not { } presentation)
            return definitions;
        var original = baseline.Rule;
        bool changedPositions = !rule.Positions.SequenceEqual(original.Positions);
        bool changedVision = rule.Vision != original.Vision;
        int visionRadius = rule.Vision is { } vision
            ? (int)Math.Min(int.MaxValue, ((long)vision.Radius + MapCoordinates.UnitsPerCell - 1) / MapCoordinates.UnitsPerCell) : 0;
        var catalogs = definitions.Information.Formations.ToArray();
        catalogs[index] = catalogs[index] with { Presentation = presentation with
        {
            Columns = changedPositions ? Math.Max(1, rule.Positions.Select(p => p.Column + 1).DefaultIfEmpty(1).Max()) : presentation.Columns,
            Slots = changedPositions ? rule.Positions.Select(p => new FormationSlot(p.Column, p.Row)).ToImmutableArray() : presentation.Slots,
            VisionRadius = changedVision ? visionRadius : presentation.VisionRadius,
            VisionAngleDegrees = changedVision ? rule.Vision?.ArcDegrees ?? 0 : presentation.VisionAngleDegrees,
            BackgroundRole = changedPositions ? null : presentation.BackgroundRole,
            AvailableRole = changedPositions ? null : presentation.AvailableRole
        } };
        return definitions with { Information = definitions.Information with
        {
            Formations = catalogs
        } };
    }

}
