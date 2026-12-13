using System.Text.Json;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Authoring;

/// <summary>One scenario draft, with shared defaults retained as references until composition.</summary>
public sealed partial class ScenarioEditorWorkspace
{
    private readonly PlayerContentPaths _player;
    private SharedMapSites? _sites;
    private readonly ScenarioContentManifest _manifest;
    private readonly ScenarioDocument _opened;
    private readonly ScenarioPreviewEntry _openedPreview;
    private readonly SharedScenarioData _shared;
    private readonly Dictionary<string, byte[]?> _inputs;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private (ScenarioMapManifest Manifest, MapDefinition Definition)? _map;
    private byte[] _savedDocument;
    private byte[]? _validatedDocument;
    private ScenarioPreviewEntry _savedPreview;
    public string ScenarioPath { get; }
    public string ManifestPath { get; }
    public string PlayerScenarioPath => _player.PlayerPath(ScenarioPath);
    public string PlayerManifestPath => _player.PlayerPath(ManifestPath);
    public ScenarioDocument Document { get; private set; }
    public ScenarioPreviewEntry Preview { get; private set; }
    public TextCatalog Text { get; }
    public ScenarioDefinitions Definitions => Document.DefinitionOverrides.Apply(_shared.Definitions);
    public IEnumerable<int> RegionIds => _shared.Geography.RegionNameKeys.Keys;
    public bool HasChanges => !ContentComparison.Equal(Preview, _savedPreview) || !DocumentBytes(Document).AsSpan().SequenceEqual(_savedDocument);

    private static byte[] DocumentBytes(ScenarioDocument document) =>
        JsonSerializer.SerializeToUtf8Bytes(document, ScenarioContentFiles.DataJsonOptions);

    private ScenarioEditorWorkspace(string scenarioPath, string manifestPath, ScenarioContentManifest manifest,
        ScenarioDocument document, SharedScenarioData shared, TextCatalog text, Dictionary<string, byte[]?> inputs, PlayerContentPaths player)
    {
        ScenarioPath = scenarioPath; ManifestPath = manifestPath; _manifest = manifest; _shared = shared;
        Document = _opened = document; _savedDocument = DocumentBytes(document);
        Preview = _savedPreview = _openedPreview = manifest.Preview!;
        Text = text; _inputs = inputs; _player = player;
    }

    public static async Task<ScenarioEditorWorkspace> OpenAsync(PlayerContentPaths player, string scenarioId, CancellationToken token = default)
    {
        var inputs = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        async Task<byte[]?> Snapshot(string path, CancellationToken cancellation)
        {
            if (!inputs.TryGetValue(path, out var bytes))
                inputs[path] = bytes = await PlayerDefinitionFiles.ReadOptionalAsync(path, cancellation);
            return bytes;
        }
        T Parse<T>(string path, byte[] bytes)
        {
            var value = PackageFiles.ReadContent<T>(bytes, ScenarioContentFiles.DataJsonOptions);
            ContentStructure.Validate(value);
            return value;
        }
        async Task<T> Read<T>(string path)
        {
            path = player.BasePath(path);
            byte[] bytes = await Snapshot(path, token) ?? throw new FileNotFoundException("缺少内容文件。", path);
            return Parse<T>(path, bytes);
        }
        async Task<T> ReadActive<T>(string path)
        {
            string edited = player.PlayerPath(path);
            var bytes = await Snapshot(edited, token);
            return bytes is null ? await Read<T>(path) : Parse<T>(edited, bytes);
        }
        string contentRoot = player.ContentRoot;
        var catalog = await Read<ContentCatalog>(Path.Combine(contentRoot, "catalog.json"));
        ContentCatalogFiles.Validate(contentRoot, catalog);
        string playerIndex = player.ScenarioIndex;
        catalog = ContentCatalogFiles.WithPlayerScenarios(contentRoot, catalog, await Snapshot(playerIndex, token));
        string package = PackageFiles.Resolve(contentRoot, catalog.RequireScenario(scenarioId).Package);
        string manifestPath = Path.Combine(package, "content.json");
        var manifest = await ReadActive<ScenarioContentManifest>(manifestPath);
        if (manifest.Locations is null && inputs[player.PlayerPath(manifestPath)] is not null)
            manifest = manifest with { Locations = (await Read<ScenarioContentManifest>(manifestPath)).Locations };
        if (manifest.SchemaVersion != ScenarioContent.CurrentSchemaVersion || manifest.Preview?.Id != scenarioId)
            throw new InvalidDataException("剧本入口版本或身份无效，请重建内容包。");
        string root = ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot);
        string scenarioPath = PackageFiles.Resolve(root, manifest.Scenario);
        var sites = manifest.Locations is null ? null : await ReadActive<SharedMapSites>(PackageFiles.Resolve(root, manifest.Locations));
        var document = sites is null ? await ReadActive<ScenarioDocument>(scenarioPath) : sites.Resolve<ScenarioDocument>(await ReadActive<JsonElement>(scenarioPath));
        if (document.ScenarioId != scenarioId) throw new InvalidDataException("剧本身份与目录不一致。");
        var definitions = await PlayerRuleFiles.LoadAsync(PackageFiles.Resolve(root, manifest.Definitions), player, token, Snapshot);
        var officers = PlayerOfficerFiles.Merge(
            await Read<OfficerDefaultsCatalog>(PackageFiles.Resolve(root, manifest.OfficerDefaults)), await Snapshot(player.Officers, token));
        var geography = await ReadActive<ScenarioGeography>(PackageFiles.Resolve(root, manifest.Geography));
        (ScenarioMapManifest Manifest, MapDefinition Definition)? authoredMap = null;
        if (geography.Military is not null)
        {
            var mapManifest = await Read<ScenarioMapManifest>(PackageFiles.Resolve(root, manifest.Map));
            if (sites is not null) mapManifest = mapManifest with { Buildings = sites.Buildings(document.Settlements.Select(s => s.Id)) };
            var map = await ReadActive<MapDefinition>(PackageFiles.Resolve(root, mapManifest.Definition));
            var effectiveMap = mapManifest.ApplyLayout(map, document, definitions);
            geography = San9.Content.Maps.MapGeographyCompiler.Resolve(mapManifest, effectiveMap, geography, document, definitions, officers, token);
            authoredMap = (mapManifest with
            {
                GeographyInputHash = San9.Content.Maps.MapGeographyCompiler.InputHash(effectiveMap, geography, document, definitions)
            }, map);
        }
        var shared = new SharedScenarioData(manifest.Definitions, manifest.OfficerDefaults, manifest.Geography, definitions, officers, geography);
        shared.Validate();
        document.Compile(definitions, officers.Officers, geography);
        var text = await Read<StaticTextContent>(PackageFiles.Resolve(root, manifest.Text));
        if (text.SharedCommands is { } commands)
            text = text.WithCommands(await Read<Dictionary<string, string>>(PackageFiles.Resolve(root, commands)));
        var catalogText = new TextCatalog(text.SchemaVersion, text.Entries) { MessagePeople = text.MessagePeople, MessageTags = text.MessageTags };
        return new(scenarioPath, manifestPath, manifest, document, shared, catalogText, inputs, player) { _map = authoredMap, _sites = sites };
    }

    public IEnumerable<OfficerDefaults> UnplacedOfficers => _shared.Officers.Officers
        .ExceptBy(Document.Officers.Select(o => o.Id), p => p.Id);

    public void AddOfficer(int id)
    {
        if (!UnplacedOfficers.Any(o => o.Id == id)) throw new InvalidDataException($"武将 {id} 不在可安置人物中。");
        var city = Document.Settlements.FirstOrDefault(s => !s.IsDormant && s.Kind == SettlementKind.City && s.CanHostPersons);
        var placement = ScenarioOfficerState.Unplaced(id);
        if (city is not null) placement = placement with { SettlementId = city.Id, Status = OfficerStatus.Free, IsDormant = false };
        Update(Document with { Officers = [..Document.Officers, placement] });
    }

    public string OfficerName(int id)
    {
        var defaults = _shared.Officers.Officers.Concat(Document.AdditionalOfficerDefaults).SingleOrDefault(o => o.Id == id);
        if (defaults is null) return $"未知武将 #{id}";
        var placement = Document.Officers.SingleOrDefault(o => o.Id == id);
        return placement?.Overrides.Apply(defaults).Name ?? defaults.Name;
    }

    public string Name(ForceInitialState force) =>
        force.FollowsRulerName && force.LeaderId is int leader
            ? OfficerName(leader) : Name(force.NameKey);

    public string Name(SettlementInitialState place)
    {
        if (!place.UseRegionalFacilityName) return Name(place.NameKey);
        var type = Document.MilitaryPlaces.FirstOrDefault(p => p.Id == place.Id)?.FacilityTypeId;
        var (name, suffix) = SettlementInitialState.DisplayNameKeys(place, place.Id, type,
            _shared.Geography.RegionNameKeys, Definitions.FacilityNameSuffixKeys);
        return Name(name) + (suffix is null ? "" : Name(suffix));
    }

    public string Name(string key) => Text.Entries.TryGetValue(key, out var name) ? name :
        _shared.Officers.Officers.Concat(Document.AdditionalOfficerDefaults).FirstOrDefault(o => o.NameKey == key)?.Name ?? key;
    public string RegionName(int id) => _shared.Geography.RegionNameKeys.TryGetValue(id, out string? key) ? Name(key) : $"地域 {id}";
    public int? SettlementCity(SettlementInitialState place)
    {
        if (place.Kind == SettlementKind.City) return place.Id;
        var geography = _shared.Geography;
        if (geography.RegionCityIds.TryGetValue(place.Id, out int city)) return city;
        var map = geography.Military;
        return map is not null && !map.RegionIds.IsDefaultOrEmpty && (uint)place.X < map.Width && (uint)place.Y < map.Height &&
            map.RegionIds[place.Y * map.Width + place.X] is int region && geography.RegionCityIds.TryGetValue(region, out city)
            ? city : null;
    }

    public TreasurePlacement? GetTreasurePlacement(int id)
    {
        if (!Definitions.Information.Treasures.Any(t => t.Id == id)) throw new InvalidDataException("找不到宝物定义。");
        return Document.Information.TreasureStates.SingleOrDefault(t => t.Id == id)?.Placement;
    }

    public void SetTreasurePlacement(int id, TreasurePlacement? placement)
    {
        if (!Definitions.Information.Treasures.Any(t => t.Id == id)) throw new InvalidDataException("找不到宝物定义。");
        var treasure = placement is null ? null : new TreasureState(id, placement);
        if (treasure is not null && !treasure.IsValid) throw new InvalidDataException("宝物安置无效。");
        if (treasure?.HolderId is int holder && !Document.Officers.Any(o => o.Id == holder && o.Status != OfficerStatus.Dead))
            throw new InvalidDataException("宝物持有者必须是当前剧本中存活的武将。");
        if (treasure?.RegionId is int region && !_shared.Geography.RegionNameKeys.ContainsKey(region))
            throw new InvalidDataException("宝物埋藏地点必须引用当前地图中的地域。");
        var states = Document.Information.TreasureStates.Where(t => t.Id != id);
        if (treasure is not null) states = states.Append(treasure);
        Update(Document with { Information = Document.Information with { TreasureStates = states.OrderBy(t => t.Id).ToArray() } });
    }

    public void Update(ScenarioDocument document)
    {
        if (_sites is not null && document.UnbuiltPlaces.Any(p => !_sites.Sites.TryGetValue(p.Id, out var site) ||
            MapCoordinates.Center(site.Cell) != p.Position))
            throw new InvalidDataException("地点位置由共享地图定义。");
        ContentStructure.Validate(document);
        if (document.SchemaVersion != ScenarioDocument.CurrentSchemaVersion || document.ScenarioId != _opened.ScenarioId)
            throw new InvalidDataException("剧本身份与格式版本不能修改。");
        // Display placements and geography are authored by the map tools.
        if (!document.Settlements.Select(s => (s.Id, s.X, s.Y, s.Kind, s.Appearance)).OrderBy(s => s.Id)
                .SequenceEqual(_opened.Settlements.Select(s => (s.Id, s.X, s.Y, s.Kind, s.Appearance)).OrderBy(s => s.Id)) ||
            !ContentComparison.Equal(document.MilitaryPlaces, _opened.MilitaryPlaces))
            throw new InvalidDataException("首版剧本编辑器保留地图布局、据点类型与外观，请在原有据点上配置初始状态。");
        Document = document;
    }

    public void SetDescription(string title, string description) => Preview = Preview with { Title = title, Description = description };
    public void RestoreOpened() { Document = _opened; Preview = _openedPreview; }
    private object ScenarioData(ScenarioDocument document) => _sites is null ? document : SharedMapSites.StateOnly(document);
    public string ExportJson() => JsonSerializer.Serialize(ScenarioData(Document), new JsonSerializerOptions(ScenarioContentFiles.DataJsonOptions) { WriteIndented = true });
    public void ApplyJson(string json)
    {
        var document = _sites is not null ? _sites.Resolve<ScenarioDocument>(JsonSerializer.Deserialize<JsonElement>(json)) : JsonSerializer.Deserialize<ScenarioDocument>(json,
            new JsonSerializerOptions(ScenarioContentFiles.DataJsonOptions) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow })
            ?? throw new InvalidDataException("剧本数据不能为空。");
        Validate(document);
        Update(document);
    }

    private void Validate(ScenarioDocument document)
    {
        if (FindIssue(document) is { } issue) throw new InvalidDataException(issue.Message);
        var geography = _map is { } map ? San9.Content.Maps.MapGeographyCompiler.Resolve(map.Manifest,
            map.Manifest.ApplyLayout(map.Definition, document, _shared.Definitions),
            _shared.Geography, document, _shared.Definitions, _shared.Officers) : _shared.Geography;
        var scenario = document.Compile(_shared.Definitions, _shared.Officers.Officers, geography);
        var profiles = OfficerComposition.Profiles(document.Officers, [.. _shared.Officers.Officers, .. document.AdditionalOfficerDefaults]);
        var text = OfficerComposition.ProjectText(Text, profiles);
        text.Validate();
        foreach (string key in scenario.ForceDisplayNameKeys().Concat(scenario.Settlements.Select(s => s.NameKey))) _ = text.Resolve(key);
        if (scenario.Day is not (1 or 11 or 21)) throw new InvalidDataException("开局日期必须位于旬首（1、11或21日）。");
        // Exercise the same domain construction used by new-game startup.
        _ = new ScenarioSessionDefinition(scenario).CreateWorld(0);
        _validatedDocument = DocumentBytes(document);
    }

    private ScenarioPreviewEntry PreparePreview(ScenarioDocument document, ScenarioPreviewEntry preview, bool validateWorld = true)
    {
        if (string.IsNullOrWhiteSpace(preview.Title) || string.IsNullOrWhiteSpace(preview.Description))
            throw new InvalidDataException("剧本标题和简介不能为空。");
        MessageStyles.ValidateMarkup(preview.Description);
        if (validateWorld) Validate(document);
        return preview with
        {
            Year = document.Year, Month = document.Month,
            CityColors = document.Settlements.Where(s => s.Kind == SettlementKind.City && !s.IsDormant && s.OwnerId is not null)
                .ToDictionary(s => s.Id, s => $"color-{document.Forces.Single(f => f.Id == s.OwnerId).ColorCode}")
        };
    }

    public async Task<ScenarioPreviewEntry> SaveAsAsync(string title, string description, string categoryId, CancellationToken token = default)
    {
        await _saveGate.WaitAsync(token);
        try
        {
            string id = $"custom-{Guid.NewGuid():N}";
            var document = Document with { ScenarioId = id };
            var preview = PreparePreview(document, Preview with
            {
                Id = id, Title = title.Trim(), Description = description.Trim(), CategoryId = categoryId
            });
            var catalog = await ContentCatalogFiles.LoadBaseAsync(_player.ContentRoot, token);
            string indexPath = _player.ScenarioIndex;
            var indexBytes = await PlayerDefinitionFiles.ReadOptionalAsync(indexPath, token);
            var combined = ContentCatalogFiles.WithPlayerScenarios(_player.ContentRoot, catalog, indexBytes);
            if (categoryId != Preview.CategoryId && !(await ContentCatalogFiles.LoadPreviewsAsync(_player.ContentRoot, combined, token, _player))
                .Any(p => p.CategoryId == categoryId))
                throw new InvalidDataException("请选择已有剧本分类。");

            string sourcePackage = Path.GetDirectoryName(ManifestPath)!;
            string resources = ScenarioContentFiles.ResolveResourceRoot(sourcePackage, _manifest.ResourceRoot);
            string package = Path.Combine(resources, "player-scenarios", id);
            string relativePackage = Path.GetRelativePath(_player.ContentRoot, package).Replace('\\', '/');
            _ = PackageFiles.Resolve(_player.ContentRoot, relativePackage);
            var additions = combined.Scenarios.Skip(catalog.Scenarios.Length).Append(new ScenarioCatalogEntry(id, relativePackage)).ToArray();
            string worldPath = Path.Combine(package, "scenario.json");
            var manifest = _manifest with
            {
                Preview = preview, Scenario = Path.GetRelativePath(resources, worldPath).Replace('\\', '/'),
                ResourceRoot = Path.GetRelativePath(package, resources).Replace('\\', '/'),
                Textures = new(Path.GetRelativePath(package, Path.GetFullPath(Path.Combine(sourcePackage, _manifest.Textures.Path))).Replace('\\', '/'))
            };
            var published = await ScenarioDataFiles.WritePlayerDocumentsAsync([
                new(_player.OwnedPath(worldPath), ScenarioData(document), null),
                new(_player.OwnedPath(Path.Combine(package, "content.json")), manifest, null),
                new(indexPath, additions, indexBytes)], token, _inputs, player: _player);
            _inputs[indexPath] = published[indexPath];
            return preview;
        }
        finally { _saveGate.Release(); }
    }

    public async Task SaveAsync(CancellationToken token = default)
    {
        await _saveGate.WaitAsync(token);
        try
        {
            var document = Document;
            var previewAtStart = Preview;
            byte[] bytes = DocumentBytes(document);
            bool worldChanged = !bytes.AsSpan().SequenceEqual(_savedDocument);
            if (!worldChanged && ContentComparison.Equal(previewAtStart, _savedPreview)) return;
            var preview = PreparePreview(document, previewAtStart, validateWorld: worldChanged && !bytes.AsSpan().SequenceEqual(_validatedDocument));
            var published = await ScenarioDataFiles.WritePlayerDocumentsAsync([
                new(PlayerScenarioPath, ScenarioData(document), _inputs[PlayerScenarioPath]),
                new(PlayerManifestPath, _manifest with { Preview = preview }, _inputs[PlayerManifestPath])], token, _inputs, player: _player);
            _inputs[PlayerScenarioPath] = published[PlayerScenarioPath];
            _inputs[PlayerManifestPath] = published[PlayerManifestPath];
            _savedDocument = bytes; _savedPreview = preview;
            // Callers may continue editing while the asynchronous publication is in flight.
            if (ReferenceEquals(Preview, previewAtStart)) Preview = preview;
        }
        finally { _saveGate.Release(); }
    }
}
