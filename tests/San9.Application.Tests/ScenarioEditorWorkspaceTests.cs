using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.Authoring;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed class ScenarioEditorWorkspaceTests : IDisposable
{
    private readonly AuthoringTestStorage _storage = new();
    private string _root => _storage.ContentRoot;
    private PlayerContentPaths Player => _storage.Player;
    private string Package => Path.Combine(_root, "scenario");
    private const string ScenarioId = "g01-public";

    private async Task Create(ScenarioInitialState? scenario = null)
    {
        scenario ??= G01ScenarioTests.Fixture();
        scenario = scenario with { Settlements = scenario.Settlements.Select(s => s with { Kind = SettlementKind.City }).ToArray() };
        var entries = scenario.Forces.Select(f => f.NameKey).Concat(scenario.Settlements.Select(s => s.NameKey))
            .Concat(scenario.Officers.Select(o => o.NameKey))
            .Concat(scenario.RegionNameKeys.Values).Distinct(StringComparer.Ordinal).ToDictionary(key => key, key => key);
        entries[TextCatalog.ScenarioTitleKey] = "原剧本";
        var text = new TextCatalog(TextCatalog.CurrentSchemaVersion, entries);
        var shared = SharedScenarioData.From(scenario, "shared/definitions.json", "shared/officers.json", "shared/geography.json", text);
        await ScenarioDataFiles.WriteSharedAsync(_root, shared);
        var content = new ScenarioContent(ScenarioContent.CurrentSchemaVersion, new("textures"),
            new(new(MapDefinition.CurrentSchemaVersion, "fixture", scenario.Military?.Width ?? 4, scenario.Military?.Height ?? 4,
                Enumerable.Repeat(new San9.Content.Maps.MapCellDefinition(0, 0, 0, null),
                    (scenario.Military?.Width ?? 4) * (scenario.Military?.Height ?? 4)).ToArray(), []), []), scenario, text, [])
        { Preview = new(ScenarioId, "historical", 190, 1, "原剧本", "原简介", new() { [1] = "color-1", [2] = "color-2" }) };
        await ScenarioContentFiles.WriteAsync(Package, content, resourceRoot: _root, sharedScenario: shared);
        var catalog = new ContentCatalog(ContentCatalog.CurrentSchemaVersion, "textures", "opening.json", [new(ScenarioId, "scenario")])
        { OfficerFlags = "flags.json", Definitions = shared.DefinitionsPath, OfficerDefaults = shared.OfficersPath };
        await File.WriteAllTextAsync(Path.Combine(_root, "catalog.json"), JsonSerializer.Serialize(catalog, PackageFiles.JsonOptions));
    }

    [Fact]
    public async Task SaveAsPublishesDraftAlongsideSourceAndLaterSavesOnlyEditTheCopy()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { Settlements = [.. fixture.Settlements, new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var source = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        source.Update(source.Document with { Year = 211, Settlements = source.Document.Settlements.Select(s =>
            s.Id == 30 ? s with { OwnerId = 2, CorpsId = source.Document.Information.Corps.Single(c => c.OwnerId == 2 && c.IsRoot).Id } : s).ToArray() });
        var preview = await source.SaveAsAsync("独立剧本", "开局简介", source.Preview.CategoryId);
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: Player);
        Assert.Equal(2, catalog.Scenarios.Length);
        Assert.False(File.Exists(ContentCatalogFiles.PlayerScenariosPath(_root)));
        Assert.False(Directory.Exists(Path.Combine(_root, "player-scenarios")));
        var previews = await ContentCatalogFiles.LoadPreviewsAsync(_root, catalog, player: Player);
        Assert.Equal("原剧本", previews.Single(p => p.Id == ScenarioId).Title);
        Assert.Equal("color-2", previews.Single(p => p.Id == preview.Id).CityColors[30]);
        var package = PackageFiles.Resolve(_root, catalog.RequireScenario(preview.Id).Package);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(package, player: Player);
        Assert.Equal(211, selection.Scenario.Year);
        Assert.Equal("独立剧本", selection.Text.Resolve(TextCatalog.ScenarioTitleKey));
        var copy = await ScenarioEditorWorkspace.OpenAsync(Player, preview.Id);
        Assert.False(copy.HasChanges);
        copy.Update(copy.Document with { Year = 212 });
        await copy.SaveAsync();
        var originalWorld = (await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario;
        var copyWorld = (await ScenarioContentFiles.LoadAsync(package, player: Player)).Scenario;
        Assert.Equal(190, GameSession.Start(originalWorld, 1).Snapshot.Clock.Year);
        Assert.Equal(212, GameSession.Start(copyWorld, 1).Snapshot.Clock.Year);
        Assert.Null(originalWorld.Settlements.Single(s => s.Id == 30).OwnerId);
        Assert.Equal(2, copyWorld.Settlements.Single(s => s.Id == 30).OwnerId);
        Assert.False(File.Exists(source.PlayerScenarioPath));
        Assert.Equal(2, (await SharedDataEditorWorkspace.OpenAsync(Player)).ScenarioCount);
    }

    [Fact]
    public async Task SaveAsRejectsInvalidDraftBeforePublishingAnEntry()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.Update(workspace.Document with { Day = 4 });
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.SaveAsAsync("副本", "简介", workspace.Preview.CategoryId));
        Assert.Single((await ContentCatalogFiles.LoadAsync(_root, player: Player)).Scenarios);
        Assert.True(workspace.HasChanges);
    }

    [Fact]
    public async Task AuthoredForceGarrisonAndDiplomacyReachTheIndependentWorld()
    {
        var fixture = TreasureScenario();
        await Create(fixture with { Settlements = [.. fixture.Settlements,
            new(30, "city.blank", null, 3, 1, 0, 100, 100, 0, []),
            new(31, "city.transfer", 1, 4, 1, 0, 100, 100, 0, [])] });
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var founder = await shared.CreateOfficerAsync();
        var first = await shared.CreateOfficerAsync();
        var second = await shared.CreateOfficerAsync();
        await shared.SaveAsync();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.FoundForce(founder.Id, 30);
        int force = editor.Document.Forces.Single(f => f.LeaderId == founder.Id).Id;
        editor.DeployOfficers([first.Id, second.Id], 31, true);
        editor.TransferSettlement(31, force, 1);
        Assert.All(editor.Document.Officers.Where(o => o.Id == first.Id || o.Id == second.Id), o =>
        { Assert.Equal(1, o.OwnerId); Assert.Equal(1, o.SettlementId); });
        editor.SetTreasurePlacement(7001, new OfficerTreasurePlacement(first.Id));
        var before = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.WithdrawOfficers([second.Id, first.Id]));
        Assert.Same(before, editor.Document);
        editor.SetTreasurePlacement(7001, null);
        editor.WithdrawOfficers([first.Id, second.Id]);
        editor.DeployOfficers([first.Id, second.Id], 31, true);
        editor.SetForceOffice(force, second.Id, false);
        editor.SetRelation(force, 2, 84);
        editor.SetAlliance(new(1, force, [2, force], 18));
        editor.SetAttackRequest(force, new(force, 2, 1, 6));
        await editor.SaveAsync();
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var world = GameSession.Start(content.Scenario, 12).Snapshot;
        Assert.Equal(founder.Id, world.Corps.Single(c => c.IsRoot && c.OwnerId == force).LeaderId);
        Assert.Equal(force, world.Settlements.Single(s => s.Id == 31).OwnerId);
        Assert.Equal(second.Id, world.Forces.Single(f => f.Id == force).AdviserId);
        Assert.Equal(84, world.Relations.Single(r => r.FirstId == 2 && r.SecondId == force).Value);
        Assert.Equal(force, world.Simulation.Alliance!.LeaderForceId);
        Assert.Equal(1, Assert.Single(world.Simulation.AttackRequests).TargetSettlementId);

        editor.DeleteForce(force);
        await editor.SaveAsync();
        var after = GameSession.Start((await ScenarioContentFiles.LoadAsync(Package, player: Player)).Scenario, 12).Snapshot;
        Assert.DoesNotContain(after.Forces, f => f.Id == force);
        Assert.DoesNotContain(after.Corps, c => c.OwnerId == force);
        Assert.Null(after.Settlements.Single(s => s.Id == 31).OwnerId);
        var formerRuler = after.Officers.Single(o => o.Id == founder.Id);
        Assert.Equal(OfficerStatus.Free, formerRuler.Status);
        Assert.Equal(30, formerRuler.SettlementId);
        Assert.DoesNotContain(force, formerRuler.ForceLoyalties.Keys);
        Assert.Null(after.Simulation.Alliance);
        Assert.Empty(after.Simulation.AttackRequests);
        Assert.DoesNotContain(after.Relations, r => r.FirstId == force || r.SecondId == force);
    }

    [Fact]
    public async Task RulerSuccessionAllowsWithdrawingFounderAndReopeningScenario()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { Settlements = [.. fixture.Settlements, new(30, "city.blank", null, 3, 1, 0, 100, 100, 0, [])] });
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var founder = await shared.CreateOfficerAsync();
        var successor = await shared.CreateOfficerAsync();
        await shared.SaveAsync();

        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.FoundForce(founder.Id, 30);
        int forceId = editor.Document.Forces.Single(f => f.LeaderId == founder.Id).Id;
        Assert.Throws<InvalidDataException>(() => editor.SetForceOffice(forceId, null, true));
        editor.DeployOfficers([successor.Id], 30, true);
        editor.SetForceOffice(forceId, successor.Id, true);
        editor.WithdrawOfficers([founder.Id]);
        await editor.SaveAsync();

        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        reopened.CheckDraft();
        var force = reopened.Document.Forces.Single(f => f.Id == forceId);
        Assert.Equal(successor.Id, force.LeaderId);
        Assert.Equal(successor.Name, reopened.Name(force));
        Assert.DoesNotContain(reopened.Document.Officers, o => o.Id == founder.Id);
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var view = GameSession.Start(content.Scenario, 12).View;
        Assert.Equal(successor.NameKey, view.Forces.Single(f => f.Id == forceId).NameKey);
    }

    [Fact]
    public async Task ValidationIdentifiesTheConflictingRecordAndRejectsPartialTransfers()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var valid = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.TransferSettlement(1, 2, null));
        Assert.Same(valid, editor.Document);
        editor.Update(valid with { Settlements = valid.Settlements.Select(s => s.Id == 1 ? s with { CorpsId = 2 } : s).ToArray() });
        Assert.Equal(("据点", 1), (editor.FindIssue()!.Page, editor.FindIssue()!.ObjectId));
        Assert.Throws<InvalidDataException>(editor.CheckDraft);
        editor.RestoreOpened();
        editor.SetForceOffice(1, 2, true);
        Assert.Equal(2, editor.Document.Information.Corps.Single(c => c.OwnerId == 1 && c.IsRoot).LeaderId);
        editor.CheckDraft();
    }

    [Fact]
    public async Task GarrisonEditsSynchronizeMoraleAndProtectStationedOfficersFromDormancy()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var draft = editor.Document;
        var conflict = Assert.Throws<InvalidDataException>(() => editor.SetSettlementDormancy(1, true));
        Assert.Contains(editor.OfficerName(1), conflict.Message);
        Assert.Same(draft, editor.Document);

        Assert.Equal(0, editor.SetSettlementSoldiers(1, 0).Morale);
        Assert.Throws<InvalidDataException>(() => editor.SetSettlementMorale(1, 30));
        Assert.Equal(70, editor.SetSettlementSoldiers(1, 120).Morale);
        editor.SetSettlementMorale(1, 45);
        editor.SetSettlementSoldiers(1, 100);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var garrison = reopened.Document.Settlements.Single(s => s.Id == 1);
        Assert.Equal((100u, 45), (garrison.Soldiers, garrison.Morale));
    }

    [Fact]
    public async Task OfficerLocationEditsReplaceTheOtherLocationAndProtectServingOfficers()
    {
        await Create(TreasureScenario());
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var draft = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerRegion(3, 701));
        Assert.Same(draft, editor.Document);

        editor.SetOfficerStatus(3, OfficerStatus.Free);
        editor.SetOfficerRegion(3, 701);
        var region = editor.Document.Officers.Single(o => o.Id == 3);
        Assert.Equal(((int?)null, (int?)701), (region.SettlementId, region.RegionId));
        editor.SetOfficerSettlement(3, 2);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var placed = reopened.Document.Officers.Single(o => o.Id == 3);
        Assert.Equal(((int?)2, (int?)null, (int?)null), (placed.SettlementId, placed.RegionId, placed.OwnerId));
    }

    [Fact]
    public async Task ServingOfficerChangesFactionOnlyTogetherWithAValidNewResidence()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var draft = editor.Document;
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAffiliation(2, 2));
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAffiliation(2, 2, 1));
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerAffiliation(1, 2, 2));
        Assert.Same(draft, editor.Document);

        editor.SetOfficerAffiliation(2, 2, 2);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var stationed = reopened.Document.Officers.Single(o => o.Id == 2);
        Assert.Equal(((int?)2, (int?)2, OfficerStatus.Serving), (stationed.OwnerId, stationed.SettlementId, stationed.Status));
    }

    [Fact]
    public async Task ChangingAdviserStatusClearsTheAppointmentAndAllowsDormancy()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.SetForceOffice(1, 2, ruler: false);
        var draft = editor.Document;
        Assert.Contains("军师", Assert.Throws<InvalidDataException>(() => editor.SetOfficerDormancy(2, true)).Message);
        Assert.Throws<InvalidDataException>(() => editor.SetOfficerStatus(1, OfficerStatus.Free));
        Assert.Same(draft, editor.Document);

        editor.SetOfficerStatus(2, OfficerStatus.Serving);
        editor.SetOfficerDormancy(2, true);
        await editor.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Null(reopened.Document.Forces.Single(f => f.Id == 1).AdviserId);
        var officer = reopened.Document.Officers.Single(o => o.Id == 2);
        Assert.Equal(OfficerStatus.Serving, officer.Status);
        Assert.True(officer.IsDormant);
    }

    [Fact]
    public async Task SettlementTransferWarnsOfAffectedAttackRequestBeforeApplying()
    {
        var fixture = G01ScenarioTests.Fixture();
        await Create(fixture with { Settlements = [.. fixture.Settlements, new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var founder = await shared.CreateOfficerAsync();
        await shared.SaveAsync();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.FoundForce(founder.Id, 30);
        int force = editor.Document.Forces.Single(f => f.LeaderId == founder.Id).Id;
        editor.SetAttackRequest(force, new(force, 2, 1, 6));

        Assert.Null(editor.SettlementTransferWarning(1, 1));
        string? warning = editor.SettlementTransferWarning(1, 2);
        Assert.NotNull(warning);
        Assert.Contains("攻打委托", warning);
        Assert.Contains(editor.Name(editor.Document.Forces.Single(f => f.Id == force)), warning);
        var draft = editor.Document;
        Assert.Equal(warning, Assert.Throws<InvalidDataException>(() => editor.TransferSettlement(1, 2, null)).Message);
        Assert.Same(draft, editor.Document);
    }

    [Fact]
    public async Task PortraitUsageIncludesSavedScenarioOverridesAndAdditionalOfficers()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var additional = OfficerDefaults.Create(7101) with { PortraitKey = "portrait/test-extra", IsFemale = true };
        editor.Update(editor.Document with
        {
            Officers = editor.Document.Officers.Select(o => o.Id == 2 ? o with
                { Overrides = o.Overrides with { PortraitKey = new("portrait/test-override"), IsFemale = new(true) } } : o).ToArray(),
            AdditionalOfficerDefaults = [additional]
        });
        await editor.SaveAsync();

        var usage = await PortraitUsage.ReadAsync(Player);
        Assert.Contains(usage, p => p.Key == "portrait/test-override" && p.Name.Contains(ScenarioId, StringComparison.Ordinal));
        Assert.Contains(usage, p => p.Key == "portrait/test-extra" && p.Name.Contains(ScenarioId, StringComparison.Ordinal));
        var detailed = await PortraitUsage.ReadDetailedAsync(Player);
        Assert.Contains(detailed, p => p.Key == "portrait/test-override" && p.IsFemale && p.Name.Contains(ScenarioId, StringComparison.Ordinal));
        Assert.Contains(detailed, p => p.Key == "portrait/test-extra" && p.IsFemale && p.Name.Contains(ScenarioId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlayerScenarioReachesSelectionFullContentAndNewGameWhileSharedDefaultsRemainInherited()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        byte[] baseline = await File.ReadAllBytesAsync(workspace.ScenarioPath);
        workspace.SetDescription("自制[剧本]", "自制简介");
        workspace.Update(workspace.Document with
        {
            Year = 200, Month = 6, Day = 11,
            Forces = workspace.Document.Forces.Select(f => f.Id == 1 ? f with { Trust = 700 } : f with { ColorCode = 3 }).ToArray(),
            Settlements = workspace.Document.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 23000, Population = 50000 } : s).ToArray(),
            Officers = workspace.Document.Officers.Select(o => o.Id == 2 ? o with { OwnerId = 2, SettlementId = 2 } : o).ToArray()
        });
        await workspace.SaveAsync();
        Assert.False(workspace.HasChanges);
        Assert.Equal(baseline, await File.ReadAllBytesAsync(workspace.ScenarioPath));
        var preview = await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player);
        Assert.Equal((200, 6, "自制[剧本]", "自制简介"), (preview.Year, preview.Month, preview.Title, preview.Description));
        Assert.Equal("color-3", preview.CityColors[2]);
        var selection = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        var full = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        Assert.Equal(700, selection.Scenario.Forces.Single(f => f.Id == 1).Trust);
        Assert.Equal(23000u, full.Scenario.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(2, selection.Scenario.Officers.Single(o => o.State.Id == 2).State.OwnerId);
        Assert.Equal("自制[剧本]", selection.Text.Resolve(TextCatalog.ScenarioTitleKey));
        Assert.Equal("自制[剧本]", full.Text.Resolve(TextCatalog.ScenarioTitleKey));
        Assert.Equal(200, GameSession.Start(full.Scenario, 1).Snapshot.Clock.Year);

        string defaultsPath = Path.Combine(_root, "shared/officers.json");
        var defaults = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(defaultsPath);
        await File.WriteAllTextAsync(Player.Officers, JsonSerializer.Serialize(defaults with
        { Officers = defaults.Officers.Select(o => o.Id == 2 ? o with { War = 123 } : o).ToArray() }, ScenarioContentFiles.DataJsonOptions));
        var inherited = await ScenarioContentFiles.LoadSelectionAsync(Package, player: Player);
        Assert.Equal(123, inherited.Scenario.Officers.Single(o => o.State.Id == 2).State.BaseAbilities.War);

        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(200, reopened.Document.Year); Assert.False(reopened.HasChanges);
        reopened.Update(reopened.Document with { Month = 7 }); await reopened.SaveAsync();
        reopened.RestoreOpened(); Assert.Equal(6, reopened.Document.Month); Assert.True(reopened.HasChanges);
    }

    [Fact]
    public async Task SharedOfficerFollowsPlayerDataWhileSaveKeepsTheCurrentWorld()
    {
        var source = TreasureScenario();
        await Create(source with { Settlements = [..source.Settlements, new(30, "city.empty", null, 3, 1, 0, 100, 100, 0, [])] });
        var template = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var shared = await ScenarioDataFiles.LoadAsync(_root, await ScenarioContentFiles.ReadManifestAsync(Package));
        string secondPackage = Path.Combine(_root, "other");
        await ScenarioContentFiles.WriteAsync(secondPackage, template with { Scenario = template.Scenario with { ScenarioId = "other" },
            Preview = template.Preview! with { Id = "other" } }, resourceRoot: _root, sharedScenario: shared);
        var catalog = await ContentCatalogFiles.LoadAsync(_root, player: Player);
        await File.WriteAllTextAsync(Path.Combine(_root, "catalog.json"), JsonSerializer.Serialize(catalog with
            { Scenarios = [..catalog.Scenarios, new("other", "other")] }, PackageFiles.JsonOptions));
        var editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        editor.SetContentSetId("lu-heng");
        var person = await editor.CreateOfficerAsync();
        editor.SetOfficer(person with { Surname = "陆", Name = "陆衡", War = 82, Biography = "原列传" });
        await editor.SaveAsync();

        var other = await ScenarioContentFiles.LoadAsync(secondPackage, player: Player);
        var opening = new NewGameDraft(other.Scenario, other.Text, other.IllustrationRoles);
        Assert.Contains(opening.Candidates, p => p.Id == person.Id);
        opening.SetForces([new(person.Id, 30)]);
        var otherSession = GameSession.Start(other.Scenario, 42, setup: opening.Setup);
        Assert.Contains(otherSession.Snapshot.Officers, p => p.Id == person.Id && p.Status == OfficerStatus.Ruler);
        var authored = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        authored.AddOfficer(person.Id);
        Assert.Throws<InvalidDataException>(() => authored.AddOfficer(person.Id));
        authored.Update(authored.Document with { Officers = authored.Document.Officers.Select(o => o.Id == person.Id
            ? o with { SettlementId = 1, Status = OfficerStatus.Serving, OwnerId = 1 } : o).ToArray() });
        authored.SetTreasurePlacement(7001, new OfficerTreasurePlacement(person.Id));
        await authored.SaveAsync();
        var content = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        var draft = new NewGameDraft(content.Scenario, content.Text, content.IllustrationRoles);
        Assert.DoesNotContain(draft.Candidates, p => p.Id == person.Id);
        var session = GameSession.Start(content.Scenario, 73);
        Assert.Equal(person.Id, session.Snapshot.Treasures.Single(t => t.Id == 7001).HolderId);

        editor = await SharedDataEditorWorkspace.OpenAsync(Player);
        editor.SetOfficer(editor.GetOfficer(person.Id) with { War = 30, Biography = "新列传" });
        await editor.SaveAsync();
        var confiscate = new San9.Core.Simulation.ConfiscateTreasureCommand(Guid.NewGuid(), 1, 0, 7001);
        Assert.True(session.Execute(new("player"), confiscate).Submission.Accepted);
        var grant = new San9.Core.Simulation.GrantTreasureCommand(Guid.NewGuid(), 1, 1, 7001, 2);
        Assert.True(session.Execute(new("player"), grant).Submission.Accepted);
        var saved = San9.Application.Persistence.SaveService.Encode(session);

        var files = Directory.GetFiles(_root, "*", SearchOption.AllDirectories);
        var copy = Path.Combine(_root, "portable");
        foreach (var file in files)
        {
            var target = Path.Combine(copy, Path.GetRelativePath(_root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var portable = await ScenarioContentFiles.LoadAsync(Path.Combine(copy, "scenario"),
            player: new PlayerContentPaths(copy, _storage.UserRoot));
        var restored = San9.Application.Persistence.SaveService.Decode(saved, portable.Scenario);
        var officer = restored.View.Officers.Single(o => o.Id == person.Id);
        Assert.Equal("新列传", portable.Text.ResolveRich(officer.BiographyKey!));
        Assert.Equal(82, restored.Snapshot.Officers.Single(o => o.Id == person.Id).BaseAbilities.War);
        Assert.Equal(2, restored.Snapshot.Treasures.Single(t => t.Id == 7001).HolderId);
        var wrongSet = Assert.Throws<San9.Application.Persistence.SaveException>(() =>
            San9.Application.Persistence.SaveService.Decode(saved, portable.Scenario with { ContentSetId = "another" }));
        Assert.Equal(San9.Application.Persistence.SaveFailure.MissingContent, wrongSet.Failure);
    }

    [Fact]
    public async Task InvalidDraftAndUnavailablePublicationLockRetainDraftWithoutPublishingEitherFile()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.Update(workspace.Document with { Officers = workspace.Document.Officers.Select(o => o.Id == 2 ? o with { OwnerId = 999 } : o).ToArray() });
        await Assert.ThrowsAsync<InvalidDataException>(() => workspace.SaveAsync());
        Assert.True(workspace.HasChanges); Assert.False(File.Exists(workspace.PlayerScenarioPath)); Assert.False(File.Exists(workspace.PlayerManifestPath));
        workspace.RestoreOpened(); workspace.Update(workspace.Document with { Year = 200 });
        Directory.CreateDirectory(Path.GetDirectoryName(workspace.PlayerManifestPath)!);
        using (var handle = new FileStream(workspace.PlayerManifestPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => workspace.SaveAsync());
        Assert.True(workspace.HasChanges); Assert.False(File.Exists(workspace.PlayerScenarioPath)); Assert.False(File.Exists(workspace.PlayerManifestPath));
        await workspace.SaveAsync(); Assert.False(workspace.HasChanges);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(workspace.PlayerManifestPath)!, "*.pending"));
    }

    [Fact]
    public async Task ChangesInsideValidatedDraftAreCheckedAgainAtSave()
    {
        await Create();
        var editor = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        editor.SetForceOffice(1, 2, true);
        var forces = editor.Document.Forces;
        forces[0] = forces[0] with { LeaderId = null };
        await Assert.ThrowsAsync<InvalidDataException>(() => editor.SaveAsync());
        Assert.False(File.Exists(editor.PlayerScenarioPath));
    }

    [Fact]
    public async Task ConcurrentEditorAndNewSharedPlayerCopyAreDetectedBeforePublication()
    {
        await Create();
        var first = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var second = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        first.Update(first.Document with { Year = 200 }); await first.SaveAsync();
        second.Update(second.Document with { Year = 201 });
        await Assert.ThrowsAsync<InvalidDataException>(() => second.SaveAsync());
        Assert.True(second.HasChanges);
        Assert.Equal(200, (await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player)).Year);
        var third = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        third.Update(third.Document with { Year = 202 });
        string path = Path.Combine(_root, "shared/definitions.json");
        var rules = await PackageFiles.ReadAsync<ScenarioDefinitions>(path);
        string overlay = Player.PlayerPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(overlay)!);
        await File.WriteAllBytesAsync(overlay, JsonSerializer.SerializeToUtf8Bytes(PlayerRuleFiles.Describe(rules, rules), ScenarioContentFiles.DataJsonOptions));
        await Assert.ThrowsAsync<InvalidDataException>(() => third.SaveAsync());
        Assert.True(third.HasChanges);
    }

    [Fact]
    public async Task CompleteDataRejectsUnknownFieldsIdentityAndMapEditsWithoutReplacingDraft()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var original = workspace.Document;
        var json = JsonNode.Parse(workspace.ExportJson())!;
        json["officers"]![0]!["misspelledField"] = 1;
        Assert.Throws<JsonException>(() => workspace.ApplyJson(json.ToJsonString()));
        Assert.Throws<InvalidDataException>(() => workspace.Update(original with { ScenarioId = "other" }));
        Assert.Throws<InvalidDataException>(() => workspace.Update(original with { Settlements = original.Settlements.Select(s => s with { X = s.X + 1 }).ToArray() }));
        Assert.Same(original, workspace.Document); Assert.False(workspace.HasChanges);
    }

    [Fact]
    public async Task SharedCatalogDeletionChecksReferencesIntroducedByPlayerScenario()
    {
        await Create();
        var shared = await SharedDataEditorWorkspace.OpenAsync(Player);
        var office = await shared.CreateOfficeAsync(); await shared.SaveAsync();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.Update(workspace.Document with
        { Officers = workspace.Document.Officers.Select(o => o.Id == 2 ? o with { OfficeId = office.Id } : o).ToArray() });
        await workspace.SaveAsync();
        var reopened = await SharedDataEditorWorkspace.OpenAsync(Player);
        await Assert.ThrowsAsync<InvalidDataException>(() => reopened.DeleteOfficeAsync(office.Id));
        Assert.Contains(reopened.Offices, o => o.Id == office.Id);
    }

    [Fact]
    public async Task PreviewRebuildUpdatesTheBaseEntryAndPreservesPlayerDescription()
    {
        await Create();
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.SetDescription("玩家标题", "玩家简介"); await workspace.SaveAsync();
        var baseline = await ScenarioContentFiles.ReadManifestAsync(Package, usePlayerManifest: false);
        await ScenarioContentFiles.WritePreviewAsync(Package, baseline.Preview! with { Title = "重建标题" });
        Assert.Equal("重建标题", (await ScenarioContentFiles.ReadManifestAsync(Package, usePlayerManifest: false)).Preview!.Title);
        Assert.Equal("玩家标题", (await ScenarioContentFiles.LoadPreviewAsync(Package, player: Player)).Title);
    }

    private static ScenarioInitialState TreasureScenario()
    {
        var scenario = G01ScenarioTests.Fixture();
        return scenario with
        {
            RegionNameKeys = new() { [1] = "region.city", [701] = "region.remote" },
            RegionCityIds = new() { [1] = 1, [701] = 2 },
            UnbuiltPlaces = [new(701, MapCoordinates.Center(new(3, 3)))],
            Officers = scenario.Officers.Select(o => o.State.Id == 6 ? o with { State = o.State with { IsDormant = true, Status = OfficerStatus.Dead } } : o).ToArray(),
            Information = scenario.Information with
            {
                Treasures = [new(7001, "treasure.weapon", 1, 10, null) { AbilityBonuses = new(5, 0, 0, 0) },
                    new(7002, "treasure.book", 8, 0, null), new(7003, "treasure.disabled", 11, 0, null)],
                TreasureStates = [new(7001, new OfficerTreasurePlacement(1)), new(7002, new RegionTreasurePlacement(701))]
            }
        };
    }

    [Theory]
    [InlineData("none")]
    [InlineData("officer")]
    [InlineData("region")]
    public async Task TreasurePlacementEditsReachNewGameAndPreserveOtherPlacements(string kind)
    {
        await Create(TreasureScenario());
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var untouched = workspace.Document.Information.TreasureStates.Where(t => t.Id != 7001).ToArray();
        TreasurePlacement? placement = kind switch
        {
            "officer" => new OfficerTreasurePlacement(1),
            "region" => new RegionTreasurePlacement(1),
            _ => null
        };
        workspace.SetTreasurePlacement(7001, placement);
        await workspace.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Equal(placement, reopened.GetTreasurePlacement(7001));
        Assert.Equal(untouched, reopened.Document.Information.TreasureStates.Where(t => t.Id != 7001));
        var full = await ScenarioContentFiles.LoadAsync(Package, player: Player);
        Assert.Equal(placement, GameSession.Start(full.Scenario, 1).Snapshot.Treasures.SingleOrDefault(t => t.Id == 7001)?.Placement);
    }

    [Fact]
    public async Task TreasureEditingReplacesPlacementAndRejectsInvalidReferencesWithoutChangingDraft()
    {
        await Create(TreasureScenario());
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        workspace.SetTreasurePlacement(7001, null);
        workspace.SetTreasurePlacement(7003, new OfficerTreasurePlacement(1));
        workspace.SetTreasurePlacement(7003, new RegionTreasurePlacement(701));
        var draft = workspace.Document;
        Assert.Throws<InvalidDataException>(() => workspace.SetTreasurePlacement(90000, null));
        foreach (var invalid in new TreasurePlacement[] { new OfficerTreasurePlacement(999), new OfficerTreasurePlacement(6),
            new OfficerTreasurePlacement(-1), new RegionTreasurePlacement(999), new RegionTreasurePlacement(-1) })
        {
            Assert.Throws<InvalidDataException>(() => workspace.SetTreasurePlacement(7001, invalid));
            Assert.Same(draft, workspace.Document);
        }
        await workspace.SaveAsync();
        var reopened = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        Assert.Null(reopened.GetTreasurePlacement(7001));
        Assert.Equal(new RegionTreasurePlacement(701), reopened.GetTreasurePlacement(7003));
    }

    [Fact]
    public async Task TreasureFormAndCompleteDataShareOneDraftAndOpeningRestoreBaseline()
    {
        await Create(TreasureScenario());
        var workspace = await ScenarioEditorWorkspace.OpenAsync(Player, ScenarioId);
        var original = workspace.GetTreasurePlacement(7001);
        workspace.SetTreasurePlacement(7001, new OfficerTreasurePlacement(2));
        var json = JsonNode.Parse(workspace.ExportJson())!;
        var treasure = json["information"]!["treasureStates"]!.AsArray().Single(t => t!["id"]!.GetValue<int>() == 7001)!;
        Assert.Equal(2, treasure["placement"]!["officerId"]!.GetValue<int>());
        treasure["placement"] = new JsonObject { ["kind"] = "region", ["regionId"] = 701 };
        workspace.ApplyJson(json.ToJsonString());
        Assert.Equal(new RegionTreasurePlacement(701), workspace.GetTreasurePlacement(7001));
        await workspace.SaveAsync();
        workspace.RestoreOpened();
        Assert.Equal(original, workspace.GetTreasurePlacement(7001)); Assert.True(workspace.HasChanges);
    }

    public void Dispose() => _storage.Dispose();
}
