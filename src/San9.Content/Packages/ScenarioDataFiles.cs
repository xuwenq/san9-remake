using System.Text.Json;
using San9.Content.Scenarios;
using San9.Content.Text;

namespace San9.Content.Packages;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record OfficerDefaultsCatalog(int SchemaVersion, OfficerDefaults[] Officers)
{
    public const int CurrentSchemaVersion = 4;
    public string ContentSetId { get; init; } = ScenarioInitialState.OriginalContentSetId;
    // Allocation history is authoring state: deleting an item must not recycle its identity.
    [System.Text.Json.Serialization.JsonRequired]
    public long NextOfficerId { get; init; } = (long)Officers.Select(p => p.Id).DefaultIfEmpty(-1).Max() + 1;
}

/// <summary>Explicitly owned reusable inputs; no automatic discovery or content-based relocation.</summary>
public sealed record SharedScenarioData(string DefinitionsPath, string OfficersPath, string GeographyPath,
    ScenarioDefinitions Definitions, OfficerDefaultsCatalog Officers, ScenarioGeography Geography)
{
    public static SharedScenarioData From(ScenarioInitialState scenario, string definitionsPath, string officersPath, string geographyPath,
        TextCatalog texts, long minimumNextOfficerId = 0, long minimumNextTreasureId = 0)
    {
        var officers = new OfficerDefaultsCatalog(OfficerDefaultsCatalog.CurrentSchemaVersion,
            scenario.Officers.Select(p => OfficerDefaults.From(p, texts)).ToArray()) { ContentSetId = scenario.ContentSetId };
        var definitions = ScenarioDefinitions.From(scenario);
        return new(definitionsPath, officersPath, geographyPath,
            definitions with { NextTreasureId = Math.Max(definitions.NextTreasureId, minimumNextTreasureId) },
            officers with { NextOfficerId = Math.Max(officers.NextOfficerId, minimumNextOfficerId) }, ScenarioGeography.From(scenario));
    }

    public ScenarioDocument Describe(ScenarioInitialState scenario, TextCatalog texts)
    {
        Validate();
        ContentStructure.Validate(scenario);
        if (scenario.SchemaVersion != ScenarioInitialState.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported compiled scenario state version.");
        if (!ContentComparison.Equal(Geography, ScenarioGeography.From(scenario)))
            throw new InvalidDataException("Scenario geography differs from its explicitly referenced shared geography.");
        var document = ScenarioDocument.From(scenario, Definitions, Officers.Officers, texts);
        var compiled = document.Compile(Definitions, Officers.Officers, Geography) with { ContentSetId = Officers.ContentSetId };
        // Importers publish the compiled state directly instead of rebuilding it through Compile, so they never
        // materialize what Compile injects implicitly (the official-library opening oath, next to authored oaths).
        // Apply that same step to a copy before comparing: the check still rejects real authoring loss, including
        // a relation order that differs from the authoring projection.
        var authored = scenario with
        {
            Officers = OpeningBrotherhoods.Apply(document.Officers, (OfficerInitialState[])scenario.Officers.Clone())
        };
        if (ContentComparison.FirstDifference(authored, compiled) is { } difference)
            throw new InvalidDataException(
                $"Authored scenario composition changed the compiled initial state. First difference {difference}.");
        return document;
    }

    public void Validate()
    {
        ContentStructure.Validate(this);
        if (Definitions.SchemaVersion != ScenarioDefinitions.CurrentSchemaVersion ||
            Officers.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion ||
            Geography.SchemaVersion != ScenarioGeography.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported shared scenario data version; reconvert the package.");
        if (string.IsNullOrWhiteSpace(Officers.ContentSetId)) throw new InvalidDataException("缺少资料集标识 contentSetId。");
        OfficerComposition.Index(Officers.Officers);
    }

    internal string[] ResolvePaths(string resourceRoot)
    {
        var paths = new[] { DefinitionsPath, OfficersPath, GeographyPath }.Select(p => PackageFiles.Resolve(resourceRoot, p)).ToArray();
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new InvalidDataException("Shared scenario inputs must use distinct paths.");
        return paths;
    }
}

public static class ScenarioDataFiles
{
    public sealed record PlayerDocument(string Path, object Value, byte[]? Expected);

    /// <summary>Publishes complete player documents as one rollback-protected transaction.</summary>
    public static async Task<IReadOnlyDictionary<string, byte[]>> WritePlayerDocumentsAsync(
        IReadOnlyList<PlayerDocument> documents, CancellationToken token = default,
        IReadOnlyDictionary<string, byte[]?>? readDependencies = null,
        Func<IReadOnlyDictionary<string, string>, CancellationToken, Task>? validateStaged = null,
        PlayerContentPaths? player = null)
    {
        if (documents.Select(d => Path.GetFullPath(d.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != documents.Count)
            throw new InvalidDataException("Duplicate player document path.");
        if (player is not null && documents.Any(d => !player.Owns(d.Path)))
            throw new InvalidDataException("玩家资料必须保存在玩家目录。");
        var expected = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        if (readDependencies is not null)
            foreach (var input in readDependencies) expected.Add(Path.GetFullPath(input.Key), input.Value);
        foreach (var document in documents) expected[Path.GetFullPath(document.Path)] = document.Expected;
        var prepared = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var staged = new List<(string Pending, string Target)>();
        var locks = new List<FileStream>();
        string transaction = Guid.NewGuid().ToString("N");
        try
        {
            // Every writer locks the same target set in a canonical order, across processes.
            foreach (string path in expected.Keys.Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (player is not null && !player.Owns(path)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                try { locks.Add(new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
                catch (IOException error) { throw new IOException("无法取得保存锁，其他进程可能正在保存；请稍后重试。", error); }
            }
            foreach (var document in documents)
            {
                ContentStructure.Validate(document.Value);
                string pending = document.Path + "." + transaction + ".pending";
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document.Value,
                    document.Value.GetType(), ScenarioContentFiles.DataJsonOptions));
                staged.Add((pending, document.Path));
                await File.WriteAllBytesAsync(pending, bytes, token);
                prepared.Add(document.Path, bytes);
            }
            if (validateStaged is not null)
                await validateStaged(staged.ToDictionary(pair => pair.Target, pair => pair.Pending, StringComparer.OrdinalIgnoreCase), token);
            await CheckInputsAsync(expected, token);
            token.ThrowIfCancellationRequested();
            ContentPublication.PublishFiles(staged);
            return prepared;
        }
        finally
        {
            try { foreach (var (pending, _) in staged) File.Delete(pending); }
            finally { foreach (var handle in locks) handle.Dispose(); }
            // Keep lock files: unlinking them would let writers acquire different file objects.
        }
    }

    public static async Task CheckInputsAsync(IReadOnlyDictionary<string, byte[]?> inputs, CancellationToken token)
    {
        foreach (var (path, expected) in inputs)
        {
            var current = await PlayerDefinitionFiles.ReadOptionalAsync(path, token);
            if (expected is null ? current is not null : current is null || !current.AsSpan().SequenceEqual(expected))
                throw new InvalidDataException("内容已被其他操作修改，请重新打开编辑器。当前草稿已保留。");
        }
    }

    public static async Task<SharedScenarioData> LoadAsync(string resourceRoot, ScenarioContentManifest manifest, CancellationToken token = default,
        PlayerContentPaths? player = null)
    {
        string path = PackageFiles.Resolve(resourceRoot, manifest.Definitions);
        var definitions = await PlayerRuleFiles.LoadAsync(path, player, token);
        var officers = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(PackageFiles.Resolve(resourceRoot, manifest.OfficerDefaults), token);
        officers = await PlayerOfficerFiles.LoadAsync(officers, player?.OfficersReadPath, token);
        string geographyPath = PackageFiles.Resolve(resourceRoot, manifest.Geography);
        var geography = await PackageFiles.ReadAsync<ScenarioGeography>(PlayerDefinitionFiles.ActivePath(geographyPath, player), token);
        var result = new SharedScenarioData(manifest.Definitions, manifest.OfficerDefaults, manifest.Geography, definitions, officers, geography);
        result.Validate();
        return result;
    }

    public static async Task<ScenarioInitialState> LoadScenarioAsync(string resourceRoot, ScenarioContentManifest manifest, CancellationToken token = default, PlayerContentPaths? player = null)
        => (await LoadScenarioWithProfilesAsync(resourceRoot, manifest, token, player: player)).Scenario;

    internal static async Task<(ScenarioInitialState Scenario, OfficerDefaults[] Profiles, MapInstance? Map)> LoadScenarioWithProfilesAsync(
        string resourceRoot, ScenarioContentManifest manifest, CancellationToken token, bool includeMap = false, PlayerContentPaths? player = null)
    {
        var sites = manifest.Locations is null ? null : await PackageFiles.ReadAsync<SharedMapSites>(
            PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(resourceRoot, manifest.Locations), player), token);
        string path = PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(resourceRoot, manifest.Scenario), player);
        var document = sites is null ? await PackageFiles.ReadAsync<ScenarioDocument>(path, token)
            : sites.Resolve<ScenarioDocument>(await PackageFiles.ReadAsync<JsonElement>(path, token));
        var shared = await LoadAsync(resourceRoot, manifest, token, player);
        var geography = shared.Geography;
        MapInstance? instance = null;
        if (includeMap || geography.Military is not null)
        {
            var mapManifest = await ReadAsync<ScenarioMapManifest>(resourceRoot, manifest.Map, token);
            if (sites is not null) mapManifest = mapManifest with { Buildings = sites.Buildings(document.Settlements.Select(s => s.Id)) };
            var authored = await PackageFiles.ReadAsync<MapDefinition>(PlayerDefinitionFiles.ActivePath(PackageFiles.Resolve(resourceRoot, mapManifest.Definition), player), token);
            if (authored.SchemaVersion != MapDefinition.CurrentSchemaVersion)
                throw new InvalidDataException("Unsupported map definition version; reconvert the package.");
            var map = mapManifest.ApplyLayout(authored, document, shared.Definitions);
            instance = new(map, mapManifest.Buildings);
            geography = San9.Content.Maps.MapGeographyCompiler.Resolve(mapManifest, map, geography,
                document, shared.Definitions, shared.Officers, token);
        }
        var scenario = document.Compile(shared.Definitions, shared.Officers.Officers, geography) with { ContentSetId = shared.Officers.ContentSetId };
        ContentStructure.Validate(scenario);
        return (scenario, OfficerComposition.Profiles(document.Officers, [.. shared.Officers.Officers, .. document.AdditionalOfficerDefaults]), instance);
    }

    // Selection deliberately skips rule and map payloads, while sharing the exact person composition.
    public static async Task<ScenarioSelectionState> LoadSelectionAsync(string resourceRoot, ScenarioContentManifest manifest, CancellationToken token = default)
        => (await LoadSelectionWithProfilesAsync(resourceRoot, manifest, token)).Scenario;

    internal static async Task<(ScenarioSelectionState Scenario, OfficerDefaults[] Profiles)> LoadSelectionWithProfilesAsync(
        string resourceRoot, ScenarioContentManifest manifest, CancellationToken token, PlayerContentPaths? player = null)
    {
        var document = await SharedMapSites.ReadScenarioAsync<SelectionDocument>(resourceRoot, manifest, token, includeMilitary: false, player: player);
        string definitionsPath = PackageFiles.Resolve(resourceRoot, manifest.Definitions);
        SelectionDefinitions definitions;
        if (player is null || player.ActivePath(definitionsPath) == definitionsPath)
            definitions = await PackageFiles.ReadAsync<SelectionDefinitions>(definitionsPath, token);
        else
        {
            var rules = await PlayerRuleFiles.LoadAsync(definitionsPath, player, token);
            definitions = new(rules.SchemaVersion, rules.Information);
        }
        string officersPath = PackageFiles.Resolve(resourceRoot, manifest.OfficerDefaults);
        var officers = await PackageFiles.ReadAsync<OfficerDefaultsCatalog>(officersPath, token);
        officers = await PlayerOfficerFiles.LoadAsync(officers, player?.OfficersReadPath, token);
        if (document.SchemaVersion != ScenarioDocument.CurrentSchemaVersion ||
            definitions.SchemaVersion is not (LegacyScenarioContent.DefinitionsVersion or ScenarioDefinitions.CurrentSchemaVersion) ||
            officers.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion)
            throw new InvalidDataException("Unsupported authored scenario data version; reconvert the package.");
        var catalog = document.DefinitionOverrides.Information is { } change ? change.Value.Apply(definitions.Information) : definitions.Information;
        ContentStructure.Validate(catalog);
        return (new(ScenarioInitialState.CurrentSchemaVersion, document.Year, document.Month, document.Day,
            document.Forces, document.Settlements, OfficerComposition.Compile(document.Officers, [.. officers.Officers, .. document.AdditionalOfficerDefaults]),
            document.Units, catalog.Compile(document.Information), document.Alliance),
            OfficerComposition.Profiles(document.Officers, [.. officers.Officers, .. document.AdditionalOfficerDefaults]));
    }

    public static async Task WriteSharedAsync(string resourceRoot, SharedScenarioData shared, CancellationToken token = default,
        ContentPublication? publication = null)
    {
        shared.Validate();
        using var own = publication is null ? new ContentPublication() : null;
        var batch = publication ?? own!;
        await batch.StageAsync(PackageFiles.Resolve(resourceRoot, shared.DefinitionsPath), shared.Definitions, ScenarioContentFiles.DataJsonOptions, token);
        await batch.StageAsync(PackageFiles.Resolve(resourceRoot, shared.OfficersPath), shared.Officers, ScenarioContentFiles.DataJsonOptions, token);
        await batch.StageAsync(PackageFiles.Resolve(resourceRoot, shared.GeographyPath), shared.Geography, ScenarioContentFiles.DataJsonOptions, token);
        own?.Commit(token);
    }

    private static Task<T> ReadAsync<T>(string root, string path, CancellationToken token) =>
        PackageFiles.ReadAsync<T>(PackageFiles.Resolve(root, path), token);

    private sealed record SelectionDefinitions(int SchemaVersion, InformationCatalog Information);
    private sealed record SelectionOverrides(ContentOverride<ScenarioInformationCatalog>? Information = null);
    private sealed record SelectionDocument(int SchemaVersion, int Year, int Month, int Day,
        Scenarios.ForceInitialState[] Forces, Scenarios.SettlementInitialState[] Settlements, ScenarioOfficerState[] Officers,
        OfficerDefaults[] AdditionalOfficerDefaults, San9.Core.Domain.UnitState[] Units, ScenarioInformationState Information,
        San9.Core.Domain.AllianceState? Alliance, SelectionOverrides DefinitionOverrides);
}
