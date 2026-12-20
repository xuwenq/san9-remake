using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Content.Packages;
using San9.Content.Scenarios;

namespace San9.Application.Authoring;

public static class PortraitUsage
{
    private sealed record ScenarioPeople([property: JsonRequired] ScenarioPerson[] Officers,
        [property: JsonRequired] OfficerDefaults[] AdditionalOfficerDefaults);

    private sealed record ScenarioPerson([property: JsonRequired] int Id, [property: JsonRequired] OfficerDefaultsOverrides Overrides);

    public static async Task<(string Key, string Name)[]> ReadAsync(PlayerContentPaths player, CancellationToken token = default) =>
        (await ReadDetailedAsync(player, token)).Select(p => (p.Key, p.Name)).ToArray();

    /// <summary>头像使用者及其性别（来自武将默认资料、剧本追加武将和剧本覆盖），供按性别筛选头像。</summary>
    public static async Task<(string Key, string Name, bool IsFemale)[]> ReadDetailedAsync(PlayerContentPaths player, CancellationToken token = default)
    {
        string root = player.ContentRoot;
        var catalog = await ContentCatalogFiles.LoadAsync(root, token, player);
        byte[]? personal = await PlayerDefinitionFiles.ReadOptionalAsync(player.Officers, token);
        var defaults = new Dictionary<string, IReadOnlyDictionary<int, OfficerDefaults>>(StringComparer.OrdinalIgnoreCase);
        var users = new HashSet<(string Key, int Id, string Name, string? Scenario, bool IsFemale)>();
        await ReadDefaults(PackageFiles.Resolve(root, catalog.OfficerDefaults));
        foreach (var entry in catalog.Scenarios)
        {
            string package = PackageFiles.Resolve(root, entry.Package);
            var manifest = await ScenarioContentFiles.ReadManifestAsync(package, token, player: player);
            string resources = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
            var people = await ReadDefaults(PackageFiles.Resolve(resources, manifest.OfficerDefaults));
            string path = PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(resources, manifest.Scenario), player);
            await using var stream = File.OpenRead(path);
            var scenario = await JsonSerializer.DeserializeAsync<ScenarioPeople>(stream, ScenarioContentFiles.DataJsonOptions, token)
                ?? throw new InvalidDataException($"剧本 {entry.Id} 缺少武将资料。");
            var additional = scenario.AdditionalOfficerDefaults.ToDictionary(o => o.Id);
            foreach (var person in additional.Values)
                if (person.PortraitKey is { } key) users.Add((key, person.Id, person.Name, entry.Id, person.IsFemale));
            foreach (var person in scenario.Officers)
                if (person.Overrides.PortraitKey?.Value is { } key)
                {
                    var profile = additional.GetValueOrDefault(person.Id) ?? people.GetValueOrDefault(person.Id);
                    bool female = person.Overrides.IsFemale?.Value ?? profile?.IsFemale ?? false;
                    users.Add((key, person.Id, profile?.Name ?? $"武将 {person.Id}", entry.Id, female));
                }
        }
        return users.GroupBy(p => (p.Key, p.Id, p.Name, p.IsFemale)).Select(group =>
        {
            var scenarios = group.Select(p => p.Scenario).OfType<string>().Distinct().ToArray();
            string detail = scenarios.Length == 0 ? "" : $"（剧本 {string.Join("、", scenarios)}）";
            return (group.Key.Key, Name: group.Key.Name + detail, group.Key.IsFemale);
        }).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();

        async Task<IReadOnlyDictionary<int, OfficerDefaults>> ReadDefaults(string path)
        {
            if (defaults.TryGetValue(path, out var known)) return known;
            var data = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(path, token);
            if (data.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion)
                throw new InvalidDataException("人物资料版本不符，请重建内容包。");
            var index = PlayerOfficerFiles.Merge(data, personal).Officers.ToDictionary(o => o.Id);
            foreach (var person in index.Values)
                if (person.PortraitKey is { } key) users.Add((key, person.Id, person.Name, null, person.IsFemale));
            defaults.Add(path, index);
            return index;
        }
    }
}
