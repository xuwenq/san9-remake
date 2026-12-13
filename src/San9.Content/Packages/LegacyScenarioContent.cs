using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Scenarios;

namespace San9.Content.Packages;

/// <summary>Reads v0.5.0 split packages through the current content contract without writing them back.</summary>
internal static class LegacyScenarioContent
{
    internal const int ManifestVersion = 264;
    internal const int DefinitionsVersion = 12;

    internal static bool Supports<T>() => typeof(T) == typeof(ScenarioContentManifest) ||
        typeof(T) == typeof(ScenarioDefinitions) || typeof(T) == typeof(ScenarioDocument);

    private static bool HasVersion(JsonElement root, int expected) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schemaVersion", out var version) &&
        version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int value) && value == expected;

    internal static T? Read<T>(JsonElement root, JsonSerializerOptions options)
    {
        if (typeof(T) == typeof(ScenarioContentManifest) && HasVersion(root, ManifestVersion))
        {
            var data = JsonObject.Create(root)!;
            data["schemaVersion"] = ScenarioContent.CurrentSchemaVersion;
            return data.Deserialize<T>(options);
        }
        if (typeof(T) == typeof(ScenarioDefinitions) && HasVersion(root, DefinitionsVersion))
        {
            var data = JsonObject.Create(root)!;
            PlayerContentUpgrade.ConvertTactics(data["military"], "v0.5.0 共享定义", requireLegacy: true);
            data["schemaVersion"] = ScenarioDefinitions.CurrentSchemaVersion;
            return data.Deserialize<T>(options);
        }
        if (typeof(T) == typeof(ScenarioDocument) && HasVersion(root, ScenarioDocument.CurrentSchemaVersion) &&
            root.TryGetProperty("definitionOverrides", out var overrides) && overrides.ValueKind == JsonValueKind.Object &&
            overrides.TryGetProperty("military", out var military) && military.ValueKind == JsonValueKind.Object)
        {
            var data = JsonObject.Create(root)!;
            if (PlayerContentUpgrade.ConvertTactics(data["definitionOverrides"]?["military"]?["value"],
                "剧本兵法覆盖", requireLegacy: false))
                return data.Deserialize<T>(options);
        }
        return root.Deserialize<T>(options);
    }
}
