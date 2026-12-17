using San9.Content.Maps;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Content.Interface;

namespace San9.Content.Packages;

public sealed record ClientContentPackage(int SchemaVersion, MapPackage Map, ScenarioInitialState Scenario, TextCatalog Text, InterfaceSkin Skin, San9.Content.Images.TextureLibrary Textures)
{
    [System.Text.Json.Serialization.JsonIgnore] public SessionDefinitions Definitions { get; init; } = SessionDefinitions.Empty;

    [System.Text.Json.Serialization.JsonIgnore] public string TextureRoot { get; init; } = "";

    [System.Text.Json.Serialization.JsonIgnore] public San9.Content.Images.PortraitDefinition[] Portraits { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<string, string> ImageSources { get; init; } = new Dictionary<string, string>();
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<string, San9.Content.Images.PortraitCutoutDefinition> PortraitCutouts { get; init; }
        = new Dictionary<string, San9.Content.Images.PortraitCutoutDefinition>();
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<string, San9.Content.Images.DialoguePortraitFraming> PortraitFramings { get; init; }
        = new Dictionary<string, San9.Content.Images.DialoguePortraitFraming>();
    [System.Text.Json.Serialization.JsonIgnore] public San9.Content.Images.TreasureIllustrationCatalog TreasureIllustrations { get; init; }
        = San9.Content.Images.TreasureIllustrationCatalog.Empty;

    public CommandPresentation Presentation { get; init; } = CommandPresentation.Empty;
    [System.Text.Json.Serialization.JsonIgnore] public string ContentRoot { get; init; } = "";

    public void ValidateLinks()
    {
        if (SchemaVersion != ScenarioContent.CurrentSchemaVersion) throw new InvalidDataException("Unsupported client content version.");
        Definitions.Validate(Scenario);
        if (Text.MessagePeople.Keys.Except(Scenario.Officers.Select(o => o.State.Id).Concat(Definitions.Officers.Select(o => o.Id))).Any())
            throw new InvalidDataException("Message person profiles must reference scenario officers.");
        var images = Map.Assets.Concat(Map.Seasons.SelectMany(s => s.Textures)).Concat(Skin.Assets).Concat(Textures.Assets).ToArray();
        San9.Content.Images.ImageAssetFiles.ValidateCatalog(images);
        if (Scenario.Military is {} military && military.Formations.Any(f => !Map.Units.Formations.Any(v => v.FormationId == f.Id)))
            throw new InvalidDataException("Missing formation visual definition.");
        if (Map.Units.Formations.Length > 0)
        {
            var clips = Map.Animations.Clips.Select(c => c.Id).ToHashSet();
            foreach (int color in Scenario.Forces.Select(f => f.ColorCode).Distinct())
                foreach (int direction in Enumerable.Range(0, 8))
                    if (!clips.Contains($"unit-flag-{direction}-cloth-{color}"))
                        throw new InvalidDataException($"Missing unit flag color: {color}");
            foreach (int glyph in Scenario.Officers.Select(o => o.FlagGlyph).Concat(Definitions.Officers.Select(o => o.FlagGlyph)).Where(g => g >= 0).Distinct())
                foreach (int direction in Enumerable.Range(0, 8))
                    if (!clips.Contains($"unit-flag-{direction}-glyph-0-{glyph}") || !clips.Contains($"unit-flag-{direction}-glyph-1-{glyph}"))
                        throw new InvalidDataException($"Missing officer flag glyph: {glyph}");
        }
        foreach (string role in Scenario.Information.Formations.Where(f => f.Presentation is not null)
            .SelectMany(f => new[] { f.Presentation!.BackgroundRole, f.Presentation.AvailableRole }).OfType<string>())
            if (!Skin.Roles.ContainsKey(role)) throw new InvalidDataException($"Missing formation diagram: {role}");
        if (Scenario.Information.Formations.Any(f => f.Presentation is not null))
            foreach (string role in new[] { "formation-member", "formation-commander", "formation-panel-deployment", "formation-panel-detail" })
                if (!Skin.Roles.ContainsKey(role)) throw new InvalidDataException($"Missing formation interface image: {role}");
        foreach (var facility in Scenario.Military?.Facilities.Where(f => f.Buildable) ?? [])
            if (!Skin.Roles.ContainsKey($"catalog-facility-{facility.Id}"))
                throw new InvalidDataException($"Missing facility illustration: {facility.Id}");
        Presentation.Validate(Text, Scenario.Officers.Select(o => o.State.Id), Scenario.Settlements.Select(s => s.Id));
        Presentation.Diplomacy?.Validate(images);
        Presentation.Ending?.Validate(images, Presentation.Decisions.Shared.Keys.Where(k => k.StartsWith("ending-", StringComparison.Ordinal)).Select(k => k[7..]), Scenario.Information.CountryTitles.Select(t => t.Id));
        foreach (string illustration in Presentation.Events?.Messages.Values.Select(m => m.Illustration)
            .OfType<string>().Where(r => r != "actor") ?? [])
            if (!Skin.Roles.ContainsKey(illustration)) throw new InvalidDataException($"Missing event illustration: {illustration}.");
        Presentation.Capture?.ValidateReferences(Scenario.Military?.Facilities.Select(f => f.Id) ?? [], Skin.Roles);
        Presentation.Battle?.Validate(Text, Presentation.Sounds, Scenario.Officers.Select(o => o.State.Id),
            Scenario.Military?.Tactics.Where(t => Scenario.Information.Tactics.Any(c => c.Id == t.Id)) ?? [], images.DistinctBy(a => a.Id));
        Presentation.MapAudio?.ValidateReferences(Map.Units, Scenario.Information.Ranks.Select(r => r.Id), Map.BuildingTypes.Select(t => t.Id));
        if (Presentation.MapAudio is { } audio && (Scenario.Military?.Facilities.Where(f => f.Buildable)
            .Select(f => f.Id).Except(audio.ConstructionSounds.Keys).Any() ?? false))
            throw new InvalidDataException("Missing construction sound binding.");
        foreach (string illustration in Presentation.Decisions.Events.Values.SelectMany(d=>d.Introduction.Append(d.Prompt)
            .Concat(d.Results.Values.SelectMany(m=>m))).Concat(Presentation.Decisions.Shared.Values)
            .Select(m=>m.Illustration).OfType<string>().Where(r=>r.StartsWith("decision-",StringComparison.Ordinal)).Distinct())
            if(!Skin.Roles.ContainsKey(illustration)) throw new InvalidDataException($"Missing decision illustration: {illustration}.");
        foreach (string path in Presentation.Sounds.Values) _ = PackageFiles.Resolve(".", path);
        Scenario.Validate(); Text.Validate(); MessageGraph.ValidateCatalogReferences(Text.Messages, Scenario.Information); Skin.Validate(); Textures.Validate();
        CommandText.Validate(Text);
        _ = Text.Resolve(TextCatalog.ScenarioTitleKey);
        if (Map.BuildingTypes.Any(t => !Skin.BuildingTargetOffsets.ContainsKey(t.Id) || !Skin.BuildingArrowOffsets.ContainsKey(t.Id)))
            throw new InvalidDataException("Missing building target marker placement.");
        var markup = Text.Entries.Values
            .Concat(MessageGraph.Walk(Text.Messages.Values.SelectMany(m => m.Nodes)).SelectMany(n => n switch
            {
                MessageLiteral l => new[] { l.BbCode },
                _ => []
            }));
        foreach (string icon in markup.SelectMany(MessageMarkup.IconIds).Distinct())
            if (!Skin.Roles.ContainsKey($"text-icon-{icon}-16") && !Skin.Roles.ContainsKey($"text-icon-{icon}-24"))
                throw new InvalidDataException($"Missing inline image: {icon}");
        foreach (string key in Scenario.Officers.Select(o => o.BiographyKey).OfType<string>()) _ = Text.ResolveRich(key);
        _ = Text.ResolveRich(CommandMenuSkin.OfficerSelectionHintKey);
        foreach (string id in CommandMenuSkin.ReasonIds) _ = Text.ResolveRich(CommandMenuSkin.ReasonKey(id));
        foreach (string id in CommandMenuSkin.EntryIds)
        {
            _ = Text.ResolveRich(CommandMenuSkin.DescriptionKey(id));
            _ = Text.ResolveRich(CommandMenuSkin.HintKey(id));
        }
        foreach (string role in StrategyHintText.Roles) _ = Text.ResolveRich(StrategyHintText.Key(role));
        _ = Text.ResolveRich(WorldEditorText.ConfirmDiscardKey);
        foreach (string role in SpecialDeploymentText.Roles) _ = Text.ResolveRich(SpecialDeploymentText.Key(role));
        foreach (string column in ExecutionPanelSkin.Columns) _ = Text.ResolveRich(ExecutionPanelSkin.HeaderKey(column));
        foreach (string role in Scenario.Officers.Where(o => !Text.MessagePeople.TryGetValue(o.State.Id, out var person) || person.PortraitKey is not null)
                     .SelectMany(o => new[] { $"information-person-{o.State.Id}", $"catalog-person-{o.State.Id}" })
                     .Concat(Definitions.Officers.Where(p => p.PortraitKey is not null).SelectMany(p => new[] { $"information-person-{p.Id}", $"catalog-person-{p.Id}" })))
            if (!Skin.Roles.ContainsKey(role)) throw new InvalidDataException($"Missing information illustration: {role}");
        foreach (var treasure in Scenario.Information.Treasures.Where(t => t.ImageKey is not null))
            if (Skin.Roles.GetValueOrDefault(treasure.ImageRole!) != treasure.ImageKey)
                throw new InvalidDataException($"Missing or mismatched treasure illustration: {treasure.Id}");
        foreach (var person in Definitions.Officers)
        {
            if (!Text.MessagePeople.TryGetValue(person.Id, out var profile) || profile.PortraitKey != person.PortraitKey ||
                person.PortraitKey is { } portrait && !Portraits.Any(p => p.Image.Id == portrait))
                throw new InvalidDataException($"Invalid session person profile or portrait: {person.Id}.");
            foreach (string key in new[] { person.NameKey, person.CourtesyNameKey, person.BiographyKey }.OfType<string>()) _ = Text.ResolveRich(key);
        }
        if (Scenario.Military is { } geography && (geography.Width != Map.Width || geography.Height != Map.Height))
            throw new InvalidDataException("Scenario and map dimensions differ.");
        if (Scenario.Military is { } topology &&
            (!topology.TerrainIds.SequenceEqual(Map.Squares.Select(s => s.Terrain)) ||
             !topology.Elevations.SequenceEqual(Map.Squares.Select(s => s.Elevation)) ||
             !topology.RegionIds.SequenceEqual(Map.Squares.Select(s => s.RegionId < 0 ? (int?)null : s.RegionId))))
            throw new InvalidDataException("Domain geography and authored map cells differ; rebuild the map geography before loading.");
        if (Map.ScenarioId != Scenario.ScenarioId ||
            !Map.Buildings.Select(b => b.Id).Order().SequenceEqual(Scenario.Settlements.Select(s => s.Id).Order()))
            throw new InvalidDataException("Scenario and map identities differ.");
        var buildings = Map.Buildings.ToDictionary(b => b.Id);
        foreach (var s in Scenario.Settlements)
            if (s.X != buildings[s.Id].X || s.Y != buildings[s.Id].Y)
                throw new InvalidDataException("Scenario and map coordinates differ.");
        foreach (string key in Scenario.ForceDisplayNameKeys().Concat(Scenario.Settlements.Select(s => s.NameKey)).Concat(Scenario.RegionNameKeys.Values).Concat(Scenario.ProvinceNameKeys.Values).Concat(Scenario.FacilityNameSuffixKeys.Values).Concat(Scenario.Officers.SelectMany(o => new[] { o.NameKey, o.CourtesyNameKey }.OfType<string>())).Concat(Scenario.Information.CountryTitles.Select(t => t.NameKey)))
            _ = Text.Resolve(key);
    }
}

public static class ClientContentFiles
{
    public static async Task<ClientContentPackage> LoadAsync(string root, CancellationToken token = default, string? portraitPackRoot = null,
        string? treasureIllustrationRoot = null, PlayerContentPaths? player = null)
    {
        var manifest = await ScenarioContentFiles.ReadManifestAsync(root, token, player: player);
        string textureRoot = Path.GetFullPath(Path.Combine(root, manifest.Textures.Path));
        var scenarioTask = ScenarioContentFiles.LoadAsync(root, manifest, token, player);
        var texturesTask = Task.Run(() => TexturePackageFiles.LoadAsync(textureRoot, token, portraitPackRoot, treasureIllustrationRoot), token);
        await Task.WhenAll(scenarioTask, texturesTask);
        var instance = await scenarioTask;
        var content = Resolve(instance, await texturesTask, textureRoot) with { ContentRoot = instance.ResourceRoot };
        _ = AudioCatalogFiles.Load(content.ContentRoot);
        return content;
    }

    public static ClientContentPackage Resolve(ScenarioContent instance, TexturePackage textures, string textureRoot)
    {
        if (instance.SchemaVersion != ScenarioContent.CurrentSchemaVersion) throw new InvalidDataException("Unsupported scenario content version.");
        if (textures.SourceBuild != instance.Map.Definition.SourceBuild) throw new InvalidDataException("Texture source build differs.");
        var roles = new Dictionary<string,string>(textures.Skin.Roles);
        foreach (var role in instance.IllustrationRoles) roles.Add(role.Key, role.Value);
        foreach (var treasure in instance.Scenario.Information.Treasures.Where(t => t.ImageKey is not null))
            roles.Add(treasure.ImageRole!, treasure.ImageKey!);
        var assets = textures.Skin.Assets.Concat(textures.Library.Assets)
            .Concat(textures.Portraits.Select(p => p.Image)).Concat(textures.TreasureIllustrations.Assets).ToList();
        foreach (var (portraitId, cutout) in textures.PortraitCutouts)
        {
            string role = San9.Content.Images.PortraitDialogue.RoleOf(portraitId);
            roles[role] = cutout.Image.Id;
            if (!assets.Any(a => a.Id == cutout.Image.Id)) assets.Add(cutout.Image);
        }
        var skin = textures.Skin with { Roles = roles, Assets = assets.ToArray() };
        var content = new ClientContentPackage(ScenarioContent.CurrentSchemaVersion, instance.Map.Resolve(textures.Map, instance.Scenario), instance.Scenario,
            instance.Text, skin, textures.Library)
        { TextureRoot = textureRoot, Portraits = textures.Portraits, ImageSources = textures.ImageSources,
            PortraitCutouts = textures.PortraitCutouts, PortraitFramings = textures.PortraitFramings,
            TreasureIllustrations = textures.TreasureIllustrations, Presentation = instance.Presentation };
        content.ValidateLinks();
        MapPackageFiles.Validate(content.Map);
        return content;
    }
}
