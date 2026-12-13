using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed partial class SharedDataEditorWorkspaceTests
{
    [Fact]
    public async Task LegacyMigrationValidatesAndPublishesPlayerDataAsOneBatch()
    {
        await CreatePeopleAndTactics();
        string definitionsPath = Path.Combine(_root, "shared/definitions.json");
        var current = await PackageFiles.ReadAsync<ScenarioDefinitions>(definitionsPath);
        var land = Assert.Single(current.Military!.Tactics) with { TargetTerrain = TacticTargetTerrain.Land };
        await AuthoringTestStorage.WriteJsonAsync(definitionsPath, current with
            { Military = current.Military with { Tactics = [land] } });
        var definitions = JsonNode.Parse(await File.ReadAllBytesAsync(definitionsPath))!;
        definitions["schemaVersion"] = 12;
        UseLegacyTactic(definitions["military"]!, water: false);
        string overlay = PlayerDefinitionFiles.PlayerPath(definitionsPath);
        byte[] oldDefinitions = await AuthoringTestStorage.WriteJsonAsync(overlay, definitions);

        // An old shared copy and the separate player file can both contain one person.
        string officersPath = Path.Combine(_root, "shared/officers.json");
        var officers = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(officersPath);
        var original = Assert.Single(officers.Officers);
        var created = OfficerDefaults.Create(9002);
        var editedOriginal = original with { War = 99 };
        string legacyOfficers = PlayerDefinitionFiles.PlayerPath(officersPath);
        byte[] oldOfficers = await AuthoringTestStorage.WriteJsonAsync(legacyOfficers, officers with
            { Officers = [editedOriginal, created], NextOfficerId = 9003 });
        byte[] personal = await AuthoringTestStorage.WriteJsonAsync(Player.Officers, officers with
            { Officers = [created with { Name = "玩家自建" }], NextOfficerId = 9004 });

        string package = Path.Combine(_root, "player-scenarios", "copy");
        await AuthoringTestStorage.WriteJsonAsync(ContentCatalogFiles.PlayerScenariosPath(_root),
            new[] { new ScenarioCatalogEntry("copy", "player-scenarios/copy") });
        var manifest = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(_root, "private/content.json")))!;
        manifest["resourceRoot"] = "../..";
        manifest["scenario"] = "player-scenarios/copy/scenario.json";
        manifest["schemaVersion"] = 264;
        string manifestPath = Path.Combine(package, "content.json");
        byte[] oldManifest = await AuthoringTestStorage.WriteJsonAsync(manifestPath, manifest);
        var world = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(_root, "private/scenario.json")))!;
        world["scenarioId"] = "incorrect";
        UseLegacyTactic(world["definitionOverrides"]!["military"]!["value"]!, water: true);
        string worldPath = Path.Combine(package, "scenario.json");
        await AuthoringTestStorage.WriteJsonAsync(worldPath, world);
        await Assert.ThrowsAsync<InvalidDataException>(() => PlayerContentUpgrade.ApplyAsync(Player));
        Assert.Equal(oldDefinitions, await File.ReadAllBytesAsync(overlay));
        Assert.Equal(oldManifest, await File.ReadAllBytesAsync(manifestPath));
        Assert.Equal(personal, await File.ReadAllBytesAsync(Player.Officers));
        Assert.False(File.Exists(Player.PlayerPath(definitionsPath)));
        world["scenarioId"] = "copy";
        await AuthoringTestStorage.WriteJsonAsync(worldPath, world);

        Assert.True(await PlayerContentUpgrade.ApplyAsync(Player) > 0);
        Assert.Equal(0, await PlayerContentUpgrade.ApplyAsync(Player));
        Assert.Equal(oldOfficers, await File.ReadAllBytesAsync(legacyOfficers));
        Assert.Equal(oldDefinitions, await File.ReadAllBytesAsync(overlay));
        var saved = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(Player.Officers);
        Assert.Equal(2, saved.Officers.Length);
        Assert.Equal(9004, saved.NextOfficerId);
        var copy = await ScenarioContentFiles.LoadScenarioAsync(package, player: Player);
        var shared = await ScenarioContentFiles.LoadScenarioAsync(Path.Combine(_root, "a"), player: Player);
        Assert.Equal(TacticTargetTerrain.Water, Assert.Single(copy.Military!.Tactics).TargetTerrain);
        Assert.Equal(TacticTargetTerrain.Land, Assert.Single(shared.Military!.Tactics).TargetTerrain);
        Assert.Equal(99, shared.OfficerCatalog[original.Id].War);
        Assert.Equal("玩家自建", shared.OfficerCatalog[created.Id].Name);
        Assert.Equal(6000, Assert.Single(copy.Officers).State.LearnedTactics.Single());
    }

    [Fact]
    public async Task LegacyBaseAndScenarioOverridesCanBeReadWithoutRewritingContent()
    {
        await CreatePeopleAndTactics();
        string sharedPath = Path.Combine(_root, "shared/definitions.json");
        string manifestPath = Path.Combine(_root, "private/content.json");
        string worldPath = Path.Combine(_root, "private/scenario.json");
        var shared = JsonNode.Parse(await File.ReadAllBytesAsync(sharedPath))!;
        var manifest = JsonNode.Parse(await File.ReadAllBytesAsync(manifestPath))!;
        var world = JsonNode.Parse(await File.ReadAllBytesAsync(worldPath))!;
        shared["schemaVersion"] = 12;
        manifest["schemaVersion"] = 264;
        var baseTactic = shared["military"]!["tactics"]![0]!.AsObject();
        baseTactic.Remove("targetTerrain");
        baseTactic["requiresWaterTarget"] = false;
        var overrideTactic = world["definitionOverrides"]!["military"]!["value"]!["tactics"]![0]!.AsObject();
        overrideTactic.Remove("targetTerrain");
        overrideTactic["requiresWaterTarget"] = true;
        var originals = new Dictionary<string, byte[]>
        {
            [sharedPath] = JsonSerializer.SerializeToUtf8Bytes(shared),
            [manifestPath] = JsonSerializer.SerializeToUtf8Bytes(manifest),
            [worldPath] = [.. System.Text.Encoding.UTF8.GetPreamble(), .. JsonSerializer.SerializeToUtf8Bytes(world)]
        };
        foreach (var (path, bytes) in originals) await File.WriteAllBytesAsync(path, bytes);

        Assert.Equal(0, await PlayerContentUpgrade.ApplyAsync(Player));
        var sharedScenario = await ScenarioContentFiles.LoadScenarioAsync(Path.Combine(_root, "a"), player: Player);
        var privateScenario = await ScenarioContentFiles.LoadScenarioAsync(Path.GetDirectoryName(manifestPath)!, player: Player);
        Assert.Equal(TacticTargetTerrain.Any, Assert.Single(sharedScenario.Military!.Tactics).TargetTerrain);
        Assert.Equal(TacticTargetTerrain.Water, Assert.Single(privateScenario.Military!.Tactics).TargetTerrain);
        foreach (var (path, bytes) in originals) Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    private static void UseLegacyTactic(JsonNode military, bool water)
    {
        var tactic = military["tactics"]![0]!.AsObject();
        tactic.Remove("targetTerrain");
        tactic["requiresWaterTarget"] = water;
    }

    [Fact]
    public async Task PlayerDirectoriesKeepEditsSeparateWhenTheyShareTheSameContent()
    {
        await CreatePeopleAndTactics();
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        var person = await editor.CreateOfficerAsync();
        editor.SetOfficer(editor.GetOfficer(9001) with { War = 80 });
        editor.SetDefensiveTacticChance(45);
        await editor.SaveAsync();
        Assert.Empty(Directory.EnumerateFiles(_root, "*.player.json", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.lock", SearchOption.AllDirectories));
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal(45, reopened.Definitions.Military!.DefensiveTacticChance);
        Assert.Equal(80, reopened.GetOfficer(9001).War);
        Assert.Equal(person.Id, reopened.GetOfficer(person.Id).Id);
        var secondPlayer = new PlayerContentPaths(_root, UserRoot + "-other");
        var second = await SharedDataEditorWorkspace.OpenAsync(secondPlayer);
        Assert.Equal(0, second.Definitions.Military!.DefensiveTacticChance);
        Assert.DoesNotContain(second.Officers, p => p.Id == person.Id);
        Assert.Equal(70, second.GetOfficer(9001).War);
    }

    private async Task CreateSharedMilitary()
    {
        await CreatePeopleAndTactics();
        // This fixture's worlds inherit the same rules. Explicit full replacements
        // are covered separately and intentionally retain their replacement meaning.
        await EditMilitaryWorld("private", d => d with { DefinitionOverrides = new() });
    }

    private async Task EditMilitaryWorld(string id, Func<ScenarioDocument, ScenarioDocument> edit)
    {
        string path = Path.Combine(_root, id, "scenario.json");
        var document = JsonSerializer.Deserialize<ScenarioDocument>(await File.ReadAllTextAsync(path), ScenarioContentFiles.DataJsonOptions)!;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(edit(document), ScenarioContentFiles.DataJsonOptions));
    }

    [Fact]
    public async Task SharedMilitaryCreationCopiesRulesAndSurvivesSaveWithoutWorldEdits()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var world = await File.ReadAllBytesAsync(Path.Combine(_root, "a/scenario.json"));
        var formation = await workspace.CreateFormationAsync();
        var formationCopy = await workspace.CreateFormationAsync(7000);
        var tactic = await workspace.CreateTacticAsync();
        var tacticCopy = await workspace.CreateTacticAsync(6000);
        Assert.True(formation.IsCommon);
        Assert.True(workspace.IsCreatedFormation(formation.Id));
        Assert.True(workspace.IsCreatedTactic(tactic.Id));
        Assert.Equal(workspace.GetFormation(7000) with { Id = formationCopy.Id }, formationCopy);
        Assert.Equal(workspace.GetTactic(6000) with { Id = tacticCopy.Id }, tacticCopy);
        Assert.Equal(7000, workspace.GetFormationCatalog(formationCopy.Id).MapAppearanceId);
        Assert.Equal(new[] { 7000, formationCopy.Id }, tacticCopy.CompatibleFormations);
        Assert.DoesNotContain(tactic.Id, workspace.GetOfficer(9001).LearnedTactics);
        await workspace.SaveAsync();
        Assert.Equal(world, await File.ReadAllBytesAsync(Path.Combine(_root, "a/scenario.json")));
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.False(reopened.HasChanges);
        Assert.True(ContentComparison.Equal(formation, reopened.GetFormation(formation.Id)));
        Assert.True(ContentComparison.Equal(tactic, reopened.GetTactic(tactic.Id)));
        foreach (string id in new[] { "a", "b", "private" })
        {
            var content = await ScenarioContentFiles.LoadAsync(Path.Combine(_root, id), player: Player);
            var rules = new MilitaryRulebook(content.Scenario.Military!);
            Assert.Contains(formation.Id, rules.Formations.Keys);
            Assert.Contains(tactic.Id, rules.Tactics.Keys);
        }
    }

    [Fact]
    public async Task NavalCopySavesAndRestoresAutomaticTacticsAndCompatibility()
    {
        await CreateSharedNavalRules();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var copy = await workspace.CreateFormationAsync(7001);
        Assert.Equal(6000, Assert.Single(copy.Tactics!.AutomaticTactics));
        Assert.Contains(copy.Id, workspace.GetTactic(6000).CompatibleFormations);
        Assert.Contains(copy.Id, workspace.GetTactic(6002).CompatibleFormations);
        Assert.DoesNotContain(copy.Id, workspace.GetTactic(6001).CompatibleFormations);
        await workspace.SaveAsync();

        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var tactic = workspace.GetTactic(6000);
        workspace.SetTactic(tactic with { CompatibleFormations = tactic.CompatibleFormations.Remove(copy.Id) });
        Assert.Empty(workspace.GetFormation(copy.Id).Tactics!.AutomaticTactics);
        Assert.Contains(6000, workspace.GetFormation(7001).Tactics!.AutomaticTactics);
        await workspace.SaveAsync();

        workspace.RestoreFormation(copy.Id);
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal(6000, Assert.Single(workspace.GetFormation(copy.Id).Tactics!.AutomaticTactics));
        Assert.Contains(copy.Id, workspace.GetTactic(6000).CompatibleFormations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NavalEditRequiresConsentForEachAffectedPreset(bool disablePhase)
    {
        await CreateSharedNavalRules();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var tactic = workspace.GetTactic(6000);
        var ship = workspace.GetFormation(7001);
        MilitaryEditConfirmation? Edit() => disablePhase ? workspace.SetFormation(ship with { Tactics = null }) :
            workspace.SetTactic(tactic with { CompatibleFormations = tactic.CompatibleFormations.Remove(ship.Id) });
        var draft = workspace.Definitions;
        var conflict = Assert.IsType<MilitaryEditConfirmation>(Edit());
        Assert.Contains("试船", conflict.Message);
        Assert.Contains("水军后备预设", conflict.Message);
        Assert.Equal(disablePhase, conflict.Message.Contains("禁用自动兵法预设", StringComparison.Ordinal));
        Assert.Same(draft, workspace.Definitions);

        var renamed = workspace.GetTacticCatalog(6000) with { Name = "已改名" };
        workspace.SetTacticCatalog(renamed);
        Assert.Throws<InvalidDataException>(conflict.Apply);
        Assert.Equal(renamed, workspace.GetTacticCatalog(6000));
        Assert.IsType<MilitaryEditConfirmation>(Edit()).Apply();
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var presets = workspace.Definitions.Military!.CompanionTactics!;
        Assert.Null(presets.NavalFallback);
        Assert.Equal(disablePhase ? null : new NavalTacticReference(ship.Id, 6002), presets.SuppressedNavalTactic);
        Assert.Equal(disablePhase, workspace.GetTactic(6000).CompatibleFormations.Contains(ship.Id));
        Assert.Empty(workspace.GetFormation(ship.Id).Tactics?.AutomaticTactics ?? []);
    }

    [Fact]
    public async Task TacticRestoreRejectsDeletedCompatibleFormationBeforeChangingDraft()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var copy = await workspace.CreateFormationAsync(7000);
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);

        await workspace.DeleteFormationAsync(copy.Id, removeCompatibility: true);
        var draft = workspace.Definitions;
        var error = Assert.Throws<InvalidDataException>(() => workspace.RestoreTactic(6000));
        Assert.Contains(copy.Id.ToString(), error.Message);
        Assert.Same(draft, workspace.Definitions);
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.DoesNotContain(copy.Id, workspace.GetTactic(6000).CompatibleFormations);
        Assert.Contains(7000, workspace.GetTactic(6000).CompatibleFormations);
    }

    [Fact]
    public async Task OfficerRestoreRejectsDeletedLearnedTacticWithoutChangingTheDraft()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var tactic = await workspace.CreateTacticAsync();
        var officer = await workspace.CreateOfficerAsync();
        workspace.SetOfficer(officer with { LearnedTactics = [tactic.Id] });
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);

        workspace.SetOfficer(workspace.GetOfficer(officer.Id) with { LearnedTactics = [], War = 80 });
        await workspace.DeleteTacticAsync(tactic.Id);
        var draft = workspace.GetOfficer(officer.Id);
        var error = Assert.Throws<InvalidDataException>(() => workspace.RestoreOfficer(officer.Id));
        Assert.Contains($"已学兵法引用不存在的兵法 {tactic.Id}", error.Message);
        Assert.Equal(draft, workspace.GetOfficer(officer.Id));
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Empty(workspace.GetOfficer(officer.Id).LearnedTactics);
    }

    [Fact]
    public async Task RestoreRejectsReferencesDeletedAndSavedDuringTheSameSession()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var parent = await workspace.CreateOfficerAsync();
        var child = await workspace.CreateOfficerAsync();
        var tactic = await workspace.CreateTacticAsync();
        var treasure = await workspace.CreateTreasureAsync();
        workspace.SetOfficer(child with { ParentId = parent.Id });
        workspace.SetTreasure(treasure with { TacticId = tactic.Id });
        await workspace.SaveAsync();
        workspace = await SharedDataEditorWorkspace.OpenAsync(Player);

        workspace.SetOfficer(child);
        workspace.SetTreasure(treasure);
        await workspace.DeleteOfficerAsync(parent.Id);
        await workspace.DeleteTacticAsync(tactic.Id);
        await workspace.SaveAsync();

        Assert.Contains("亲代", Assert.Throws<InvalidDataException>(() => workspace.RestoreOfficer(child.Id)).Message);
        Assert.Contains("持有兵法", Assert.Throws<InvalidDataException>(() => workspace.RestoreTreasure(treasure.Id)).Message);
        Assert.False(workspace.HasChanges);
    }

    [Fact]
    public async Task SharedSavePublishesOnlyTheDraftCapturedWhenItStarted()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var officer = workspace.GetOfficer(9001);
        var formation = workspace.GetFormation(7000);
        workspace.SetFormation(formation with { MovementBudget = 51 });
        workspace.SetOfficer(officer with { War = 81 });

        var save = workspace.SaveAsync();
        workspace.SetFormation(formation with { MovementBudget = 52 });
        workspace.SetOfficer(officer);
        await save;

        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal(51, reopened.GetFormation(7000).MovementBudget);
        Assert.Equal(81, reopened.GetOfficer(9001).War);
        Assert.True(workspace.IsOfficerChanged(9001));
        await workspace.SaveAsync();
        reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.Equal(52, reopened.GetFormation(7000).MovementBudget);
        Assert.Equal(officer.War, reopened.GetOfficer(9001).War);
        Assert.False(workspace.HasChanges);
    }

    [Fact]
    public async Task FormationEditsIdentifyCombatAndTravelDependenciesBeforeSaving()
    {
        await CreateSharedNavalRules();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var ship = workspace.GetFormation(7001);
        var draft = workspace.Definitions;
        Assert.Contains("基础船型", Assert.Throws<InvalidDataException>(() =>
            workspace.SetFormation(ship with { TravelMode = TravelMode.Land })).Message);
        Assert.Contains("普通攻击", Assert.Throws<InvalidDataException>(() =>
            workspace.SetFormation(ship with { Combat = null })).Message);
        Assert.Same(draft, workspace.Definitions);
        workspace.SetFormation(ship with { Combat = null, Attack = null });
        await workspace.SaveAsync();
    }

    [Fact]
    public async Task TacticEditChecksWaterTargetAndNavalFallbackFacilityDependency()
    {
        await CreateSharedNavalRules();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var fallback = workspace.GetTactic(6001);
        var draft = workspace.Definitions;
        Assert.Contains("限制部队目标地形", Assert.Throws<InvalidDataException>(() =>
            workspace.SetTactic(fallback with { TargetTerrain = TacticTargetTerrain.Water })).Message);
        Assert.IsType<MilitaryEditConfirmation>(workspace.SetTactic(fallback with { AffectsFacilities = false }));
        Assert.Same(draft, workspace.Definitions);

        Assert.IsType<MilitaryEditConfirmation>(workspace.SetTactic(fallback with
        { TargetTerrain = TacticTargetTerrain.Water, AffectsFacilities = false })).Apply();
        await workspace.SaveAsync();
    }

    private async Task CreateSharedNavalRules()
    {
        await CreateSharedMilitary();
        string path = Path.Combine(_root, "shared/definitions.json");
        var definitions = JsonSerializer.Deserialize<ScenarioDefinitions>(await File.ReadAllTextAsync(path), ScenarioContentFiles.DataJsonOptions)!;
        var military = definitions.Military!;
        var ship = military.Formations[0] with
        {
            Id = 7001, TravelMode = TravelMode.Water, Combat = new(10, 10, 0, 10, 0), Attack = new(5, false),
            Tactics = new FormationTactics(15, 2, [], [6000]) { AutomaticOpportunityChance = 10 }
        };
        var preferred = military.Tactics[0] with { CompatibleFormations = [7000, ship.Id] };
        var fallback = preferred with { Id = 6001, AffectsFacilities = true, CompatibleFormations = [] };
        var ordinary = preferred with { Id = 6002, CompatibleFormations = [ship.Id] };
        definitions = definitions with
        {
            Information = definitions.Information with
            {
                Formations = [.. definitions.Information.Formations, new(ship.Id, "试船")],
                Tactics = [.. definitions.Information.Tactics, new(fallback.Id, "后备兵法"), new(ordinary.Id, "普通兵法")]
            },
            Military = military with
            {
                Formations = military.Formations.Add(ship),
                Tactics = [preferred, fallback, ordinary],
                BasicNavalFormationId = ship.Id,
                CompanionTactics = new([], new(ship.Id, preferred.Id, fallback.Id, 5), new(ship.Id, ordinary.Id))
            }
        };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(definitions, ScenarioContentFiles.DataJsonOptions));
    }

    [Fact]
    public async Task MilitaryIdentitiesAreNotReusedAfterDeletionOrReopening()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var formation = await workspace.CreateFormationAsync();
        var tactic = await workspace.CreateTacticAsync();
        await workspace.DeleteFormationAsync(formation.Id);
        await workspace.DeleteTacticAsync(tactic.Id);
        await workspace.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.True((await reopened.CreateFormationAsync()).Id > formation.Id);
        Assert.True((await reopened.CreateTacticAsync()).Id > tactic.Id);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.DeleteFormationAsync(7000));
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.DeleteTacticAsync(6000));
    }

    [Fact]
    public async Task MilitaryRestoreUsesCreationBaselineEvenAfterSave()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var formation = await workspace.CreateFormationAsync();
        var tactic = await workspace.CreateTacticAsync();
        workspace.SetFormation(formation with { MovementBudget = 71, Positions = [new(0, BattleRank.Front)] });
        workspace.SetTactic(tactic with { Power = 42 });
        await workspace.SaveAsync();
        workspace.RestoreFormation(formation.Id); workspace.RestoreTactic(tactic.Id);
        Assert.Equal(formation, workspace.GetFormation(formation.Id));
        Assert.Equal(tactic, workspace.GetTactic(tactic.Id));
        Assert.Equal(new FormationSlot(1, 1), Assert.Single(workspace.GetFormationCatalog(formation.Id).Presentation!.Slots));
        Assert.True(workspace.IsFormationChanged(formation.Id));
        Assert.True(workspace.IsTacticChanged(tactic.Id));
    }

    [Fact]
    public async Task FormationDeletionRejectsTacticReferencesAndKeepsTheWholeDraft()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var formation = await workspace.CreateFormationAsync();
        var tactic = await workspace.CreateTacticAsync();
        workspace.SetTactic(tactic with { CompatibleFormations = [formation.Id] });
        var draft = workspace.Definitions;
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.DeleteFormationAsync(formation.Id));
        Assert.Same(draft, workspace.Definitions);
        workspace.SetTactic(tactic);
        await workspace.DeleteFormationAsync(formation.Id);
        Assert.DoesNotContain(workspace.Formations, f => f.Id == formation.Id);
    }

    [Fact]
    public async Task TacticDeletionRejectsUndeployedPeopleAndWorldOverrides()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var tactic = await workspace.CreateTacticAsync();
        var person = await workspace.CreateOfficerAsync();
        workspace.SetOfficer(person with { LearnedTactics = [tactic.Id] });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => workspace.DeleteTacticAsync(tactic.Id));
        Assert.Contains(person.Id.ToString(), error.Message);
        workspace.SetOfficer(person);
        await EditMilitaryWorld("b", d => d with { Officers = d.Officers.Select(o => o with
            { Overrides = o.Overrides with { LearnedTactics = new([tactic.Id]) } }).ToArray() });
        error = await Assert.ThrowsAsync<InvalidDataException>(() => workspace.DeleteTacticAsync(tactic.Id));
        Assert.Contains("剧本 b", error.Message);
        Assert.Contains(workspace.Tactics, t => t.Id == tactic.Id);
    }

    [Fact]
    public async Task SaveRechecksReferencesAddedAfterMilitaryDeletion()
    {
        await CreateSharedMilitary();
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        var tactic = await workspace.CreateTacticAsync();
        await workspace.SaveAsync();
        await workspace.DeleteTacticAsync(tactic.Id);
        byte[] saved = await File.ReadAllBytesAsync(workspace.PlayerDefinitionPath);
        await EditMilitaryWorld("b", d => d with { Officers = d.Officers.Select(o => o with { EquippedTacticId = tactic.Id }).ToArray() });
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.SaveAsync());
        Assert.Equal(saved, await File.ReadAllBytesAsync(workspace.PlayerDefinitionPath));
    }

    [Fact]
    public async Task MilitaryAllocationReservesScenarioPrivateRulesAndInternalRules()
    {
        await CreatePeopleAndTactics();
        await EditMilitaryWorld("private", d => d with { DefinitionOverrides = d.DefinitionOverrides with
        {
            Military = new(d.DefinitionOverrides.Military!.Value! with
            {
                Formations = [.. d.DefinitionOverrides.Military.Value!.Formations,
                    new(10000, 50, 0, 10000, 1, new(1, 1), TravelMode.Land)],
                Tactics = [.. d.DefinitionOverrides.Military.Value!.Tactics,
                    new(20000, 0, TacticEffect.Martial, 10, 5, 0, true, false, [])]
            })
        } });
        var workspace = await SharedDataEditorWorkspace.OpenAsync(Player);
        Assert.True((await workspace.CreateFormationAsync()).Id > 10000);
        Assert.True((await workspace.CreateTacticAsync()).Id > 20000);
    }
}
