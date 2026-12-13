using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Packages;

/// <summary>Moves legacy edits into the player library and upgrades them before publication.</summary>
public static class PlayerContentUpgrade
{
    public static async Task<int> ApplyAsync(PlayerContentPaths player, CancellationToken token = default)
    {
        if (PlayerDefinitionFiles.Exists(player.MigrationMarker)) return 0;
        string root = player.ContentRoot;
        var catalog = await ContentCatalogFiles.LoadBaseAsync(root, token);
        var inputs = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase)
        {
            [player.MigrationMarker] = null
        };
        var changes = new Dictionary<string, ScenarioDataFiles.PlayerDocument>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task<byte[]?> Read(string path)
        {
            if (!inputs.TryGetValue(path, out var bytes))
                inputs[path] = bytes = await PlayerDefinitionFiles.ReadOptionalAsync(path, token);
            return bytes;
        }

        async Task Stage(string path, object value)
        {
            var expected = await Read(path);
            if (expected is not null)
            {
                if (JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(expected),
                    JsonSerializer.SerializeToElement(value, value.GetType(), ScenarioContentFiles.DataJsonOptions))) return;
                if (path != player.Officers)
                    throw new InvalidDataException($"旧资料与玩家目录中的文件冲突：{path}");
            }
            changes[path] = new(path, value, expected);
        }

        var legacyIndex = await Read(ContentCatalogFiles.PlayerScenariosPath(root));
        var index = legacyIndex ?? await Read(player.ScenarioIndex);
        var combined = ContentCatalogFiles.WithPlayerScenarios(root, catalog, index);
        if (legacyIndex is not null) await Stage(player.ScenarioIndex, JsonSerializer.Deserialize<JsonElement>(legacyIndex));
        await Definitions(root, catalog.Definitions);
        if (catalog.SharedMap is { } sharedMap)
        {
            await Overlay(root, sharedMap.Definition);
            await Overlay(root, sharedMap.Geography);
            await Overlay(root, sharedMap.Locations);
        }
        foreach (var entry in combined.Scenarios)
        {
            string package = PackageFiles.Resolve(root, entry.Package);
            string path = Path.Combine(package, "content.json");
            bool custom = !catalog.Scenarios.Contains(entry);
            if (custom && player.OwnedPath(path) == path)
                throw new InvalidDataException($"自制剧本目录无效：{entry.Package}");
            var baseline = custom ? await Manifest(path, player.OwnedPath(path)) :
                await ScenarioContentFiles.ReadManifestAsync(package, token, usePlayerManifest: false);
            if (baseline is null) throw new InvalidDataException($"缺少剧本入口：{path}");
            if (custom)
            {
                string resources = Resources(package, baseline);
                string world = PackageFiles.Resolve(resources, baseline.Scenario);
                if (player.OwnedPath(world) != world)
                    await Migrate(world, player.OwnedPath(world), ConvertWorld);
            }
            var edited = await Manifest(PlayerDefinitionFiles.PlayerPath(path), player.PlayerPath(path));
            var effective = edited is null ? baseline : edited with { Locations = edited.Locations ?? baseline.Locations };
            string active = Resources(package, effective);
            await Definitions(active, effective.Definitions);
            await Overlay(active, effective.Geography);
            if (effective.Locations is { } locations) await Overlay(active, locations);
            var map = await PackageFiles.ReadAsync<ScenarioMapManifest>(PackageFiles.Resolve(active, effective.Map), token);
            await Overlay(active, map.Definition);
            string activeWorld = PackageFiles.Resolve(active, effective.Scenario);
            await Migrate(PlayerDefinitionFiles.PlayerPath(activeWorld), player.PlayerPath(activeWorld), ConvertWorld);
        }

        string officersPath = PackageFiles.Resolve(root, catalog.OfficerDefaults);
        if (await Read(PlayerDefinitionFiles.PlayerPath(officersPath)) is { } legacyBytes)
        {
            var baseline = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(officersPath, token);
            var edits = PlayerOfficerFiles.Describe(baseline, PlayerOfficerFiles.Read(legacyBytes));
            // The independently saved player file takes precedence over the older full catalog.
            if (await Read(player.Officers) is { } personalBytes)
            {
                var personal = PlayerOfficerFiles.Read(personalBytes);
                edits = PlayerOfficerFiles.Merge(edits, personal with
                {
                    ContentSetId = personal.ContentSetId == baseline.ContentSetId ? edits.ContentSetId : personal.ContentSetId
                });
            }
            await Stage(player.Officers, edits);
        }

        int migrated = changes.Count;
        await Stage(player.MigrationMarker, new { schemaVersion = 1 });
        await ScenarioDataFiles.WritePlayerDocumentsAsync(changes.Values.ToArray(), token, inputs,
            migrated == 0 ? null : Validate, player);
        return migrated;

        async Task Validate(IReadOnlyDictionary<string, string> temporary, CancellationToken cancellation)
        {
            var staged = player.WithStaged(temporary);
            foreach (var entry in combined.Scenarios)
            {
                string package = PackageFiles.Resolve(root, entry.Package);
                try
                {
                    var manifest = await ScenarioContentFiles.ReadManifestAsync(package, cancellation, player: staged);
                    var scenario = await ScenarioDataFiles.LoadScenarioAsync(Resources(package, manifest), manifest, cancellation, player: staged);
                    scenario.Validate();
                    if (scenario.ScenarioId != entry.Id || manifest.Preview is { } preview && preview.Id != entry.Id)
                        throw new InvalidDataException("剧本身份与目录不符。");
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new InvalidDataException($"剧本 {entry.Id} 的玩家资料无法升级：{error.Message}", error);
                }
            }
        }

        string Resources(string package, ScenarioContentManifest manifest)
        {
            string resources = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
            string relative = Path.GetRelativePath(root, resources);
            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] == "..")
                throw new InvalidDataException($"剧本资源超出资料目录：{package}");
            return resources;
        }

        async Task Migrate(string source, string target, Action<JsonObject>? convert = null)
        {
            if (!visited.Add(target) || await Read(source) is not { } bytes) return;
            if (convert is null)
            {
                await Stage(target, JsonSerializer.Deserialize<JsonElement>(bytes));
                return;
            }
            var data = JsonNode.Parse(bytes) as JsonObject ?? throw new InvalidDataException($"预期资料对象：{source}");
            convert(data);
            await Stage(target, JsonSerializer.SerializeToElement(data));
        }

        async Task<ScenarioContentManifest?> Manifest(string source, string target)
        {
            await Migrate(source, target, data =>
            {
                int version = Version(data, source);
                if (version == 264) data["schemaVersion"] = ScenarioContent.CurrentSchemaVersion;
                else if (version != ScenarioContent.CurrentSchemaVersion) throw Unsupported(source, version);
            });
            if (changes.TryGetValue(target, out var document))
                return ((JsonElement)document.Value).Deserialize<ScenarioContentManifest>(PackageFiles.JsonOptions);
            return await Read(target) is { } bytes ? JsonSerializer.Deserialize<ScenarioContentManifest>(bytes, PackageFiles.JsonOptions) : null;
        }

        Task Overlay(string resources, string relative)
        {
            string path = PackageFiles.Resolve(resources, relative);
            return Migrate(PlayerDefinitionFiles.PlayerPath(path), player.PlayerPath(path));
        }

        async Task Definitions(string resources, string relative)
        {
            string path = PackageFiles.Resolve(resources, relative);
            string source = PlayerDefinitionFiles.PlayerPath(path);
            if (await Read(source) is not { } bytes || !visited.Add(player.PlayerPath(path))) return;
            var data = JsonNode.Parse(bytes)!.AsObject();
            int version = Version(data, source);
            var current = await PackageFiles.ReadAsync<ScenarioDefinitions>(path, token);
            if (version == 12)
            {
                var landTactics = current.Military?.Tactics.Where(t => t.TargetTerrain == TacticTargetTerrain.Land)
                    .Select(t => t.Id).ToHashSet() ?? [];
                ConvertTactics(data["military"], source, landTactics);
                data["schemaVersion"] = ScenarioDefinitions.CurrentSchemaVersion;
            }
            else if (version != ScenarioDefinitions.CurrentSchemaVersion) throw Unsupported(source, version);
            var edited = data.Deserialize<ScenarioDefinitions>(ScenarioContentFiles.DataJsonOptions)
                ?? throw new InvalidDataException($"玩家规则资料为空：{source}");
            await Stage(player.PlayerPath(path), PlayerRuleFiles.Describe(current, edited));
        }

        static void ConvertWorld(JsonObject data)
        {
            int version = Version(data, "scenario");
            if (version != ScenarioDocument.CurrentSchemaVersion) throw Unsupported("scenario", version);
            ConvertTactics(data["definitionOverrides"]?["military"]?["value"], "scenario");
        }
    }

    private static int Version(JsonObject data, string path) => data["schemaVersion"] is JsonValue value && value.TryGetValue<int>(out int version)
        ? version : throw new InvalidDataException($"无效的资料版本：{path}");

    private static InvalidDataException Unsupported(string path, int version) => new($"无法升级玩家资料版本 {version}：{path}");

    internal static bool ConvertTactics(JsonNode? military, string path, IReadOnlySet<int>? landTactics = null,
        bool requireLegacy = false)
    {
        if (military is null) return false;
        if (military["tactics"] is not JsonArray tactics) throw new InvalidDataException($"缺少兵法目录：{path}");
        bool converted = false;
        foreach (var node in tactics)
        {
            var tactic = node?.AsObject() ?? throw new InvalidDataException($"兵法记录为空：{path}");
            if (!requireLegacy && landTactics is null && !tactic.ContainsKey("requiresWaterTarget") && tactic.ContainsKey("targetTerrain")) continue;
            if (tactic["requiresWaterTarget"] is not JsonValue value || !value.TryGetValue<bool>(out bool water) || tactic.ContainsKey("targetTerrain"))
                throw new InvalidDataException($"兵法目标地形字段无效：{path}");
            tactic.Remove("requiresWaterTarget");
            var terrain = TacticTargetTerrain.Any;
            if (water) terrain = TacticTargetTerrain.Water;
            else if (landTactics?.Contains(tactic["id"]!.GetValue<int>()) == true) terrain = TacticTargetTerrain.Land;
            tactic["targetTerrain"] = (int)terrain;
            converted = true;
        }
        return converted;
    }
}
