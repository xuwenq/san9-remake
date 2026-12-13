using System.Text.Json;
using San9.Content.Packages;

namespace San9.Content.Scenarios;

/// <summary>Structural comparison for authoring differences, independent of dictionary insertion order.</summary>
public static class ContentComparison
{
    private const int MaxDepth = 64;
    private const int MaxValueLength = 96;

    public static bool Equal<T>(T first, T second) => FirstDifference(first, second) is null;

    /// <summary>
    /// Returns the first structural difference as <c>path: first vs second</c>, or null when both payloads
    /// serialize identically. The path is a JSONPath-style route, so a failed round-trip names the exact
    /// field that moved instead of only reporting that something did.
    /// </summary>
    public static string? FirstDifference<T>(T first, T second) => Compare(
        JsonSerializer.SerializeToElement(first, ScenarioContentFiles.DataJsonOptions),
        JsonSerializer.SerializeToElement(second, ScenarioContentFiles.DataJsonOptions), "$", 0);

    private static string? Compare(JsonElement first, JsonElement second, string path, int depth)
    {
        if (depth > MaxDepth) return $"{path}: nested deeper than {MaxDepth} levels";
        if (first.ValueKind != second.ValueKind) return $"{path}: {Show(first)} vs {Show(second)}";
        switch (first.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in first.EnumerateObject())
                {
                    if (!second.TryGetProperty(property.Name, out var peer))
                        return $"{path}.{property.Name}: {Show(property.Value)} vs (absent)";
                    if (Compare(property.Value, peer, $"{path}.{property.Name}", depth + 1) is { } nested) return nested;
                }
                foreach (var property in second.EnumerateObject())
                    if (!first.TryGetProperty(property.Name, out _))
                        return $"{path}.{property.Name}: (absent) vs {Show(property.Value)}";
                return null;
            case JsonValueKind.Array:
                int count = first.GetArrayLength();
                if (count != second.GetArrayLength()) return $"{path}.Length: {count} vs {second.GetArrayLength()}";
                var left = first.EnumerateArray().ToArray();
                var right = second.EnumerateArray().ToArray();
                for (int index = 0; index < count; index++)
                    if (Compare(left[index], right[index], $"{path}[{index}]", depth + 1) is { } item) return item;
                return null;
            default:
                return first.GetRawText() == second.GetRawText() ? null : $"{path}: {Show(first)} vs {Show(second)}";
        }
    }

    private static string Show(JsonElement value)
    {
        string text = value.ValueKind switch
        {
            JsonValueKind.Undefined => "(undefined)",
            JsonValueKind.String => value.GetString() ?? "",
            _ => value.GetRawText()
        };
        return text.Length <= MaxValueLength ? text : text[..MaxValueLength] + "…";
    }
}
