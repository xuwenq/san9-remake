using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Scenarios;

namespace San9.Content.Packages;

/// <summary>Reapplies a player's shared rule changes to the installed baseline.</summary>
public static class PlayerRuleFiles
{
    public sealed record Edit(JsonElement Baseline, JsonElement Edited);

    public static Edit Describe(ScenarioDefinitions baseline, ScenarioDefinitions edited) => new(
        JsonSerializer.SerializeToElement(baseline, ScenarioContentFiles.DataJsonOptions),
        JsonSerializer.SerializeToElement(edited, ScenarioContentFiles.DataJsonOptions));

    public static async Task<ScenarioDefinitions> LoadAsync(string path, PlayerContentPaths? player, CancellationToken token,
        Func<string, CancellationToken, Task<byte[]?>>? read = null)
    {
        read ??= PlayerDefinitionFiles.ReadOptionalAsync;
        string baselinePath = player?.BasePath(path) ?? path;
        byte[] baselineBytes = await read(baselinePath, token) ?? throw new FileNotFoundException("缺少共享规则。", baselinePath);
        var baseline = Parse<ScenarioDefinitions>(baselineBytes);
        if (player is null) return baseline;
        byte[]? edits = await read(player.OverlayReadPath(path), token);
        return edits is null ? baseline : Apply(baseline, Parse<Edit>(edits));
    }

    private static T Parse<T>(byte[] bytes)
    {
        var value = PackageFiles.ReadContent<T>(bytes, ScenarioContentFiles.DataJsonOptions);
        ContentStructure.Validate(value);
        return value;
    }

    public static ScenarioDefinitions Apply(ScenarioDefinitions baseline, Edit edit)
    {
        var current = JsonSerializer.SerializeToNode(baseline, ScenarioContentFiles.DataJsonOptions);
        var merged = Merge(JsonObject.Create(edit.Baseline), JsonObject.Create(edit.Edited), current);
        var value = merged.Deserialize<ScenarioDefinitions>(ScenarioContentFiles.DataJsonOptions)
            ?? throw new InvalidDataException("玩家规则资料为空。");
        ContentStructure.Validate(value);
        return value;
    }

    private static JsonNode? Merge(JsonNode? before, JsonNode? edited, JsonNode? current)
    {
        if (JsonNode.DeepEquals(before, edited)) return current?.DeepClone();
        if (before is JsonObject oldObject && edited is JsonObject editedObject && current is JsonObject currentObject)
        {
            var result = (JsonObject)currentObject.DeepClone();
            foreach (var (key, _) in oldObject)
                if (!editedObject.ContainsKey(key)) result.Remove(key);
            foreach (var (key, value) in editedObject)
            {
                if (!oldObject.TryGetPropertyValue(key, out var oldValue)) result[key] = value?.DeepClone();
                else if (!JsonNode.DeepEquals(oldValue, value)) result[key] = Merge(oldValue, value, currentObject[key]);
            }
            return result;
        }
        if (before is JsonArray oldArray && edited is JsonArray editedArray && current is JsonArray currentArray &&
            Index(oldArray) is { } oldItems && Index(editedArray) is { } editedItems && Index(currentArray) is { } currentItems)
        {
            var retained = oldItems.Keys.Where(editedItems.ContainsKey).ToArray();
            bool reordered = !retained.Concat(editedItems.Keys.Where(id => !oldItems.ContainsKey(id))).SequenceEqual(editedItems.Keys);
            var order = reordered ? editedItems.Keys.Union(currentItems.Keys) : currentItems.Keys.Union(editedItems.Keys);
            var result = new JsonArray();
            foreach (string id in order)
            {
                bool exists = currentItems.TryGetValue(id, out var present);
                bool existed = oldItems.TryGetValue(id, out var original);
                if (editedItems.TryGetValue(id, out var change))
                {
                    if (exists || !JsonNode.DeepEquals(original, change))
                        result.Add(Merge(original, change, present));
                }
                else if (!existed) result.Add(present!.DeepClone());
            }
            return result;
        }
        return edited?.DeepClone();
    }

    private static Dictionary<string, JsonObject>? Index(JsonArray array)
    {
        var items = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var item in array)
            if (item is not JsonObject row || row["id"] is not JsonValue id || !items.TryAdd(id.ToJsonString(), row))
                return null;
        return items;
    }
}
