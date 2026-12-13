using System.Collections.Immutable;
using System.Text.Json;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;

namespace San9.Application.Authoring;

/// <summary>An editor visit over shared catalogs and player officer edits.</summary>
public sealed partial class SharedDataEditorWorkspace
{
    private readonly ScenarioDefinitions _baseDefinitions;
    private readonly Dictionary<int, OfficeDefinition> _officeBaselines;
    private Dictionary<int, int> _officeOrderBaseline;
    private ScenarioDefinitions _saved;
    private byte[]? _expectedRules, _expectedOfficers;
    private readonly PlayerContentPaths _player;
    private readonly OfficerDefaultsCatalog _baseOfficers;
    private ImmutableHashSet<int> _changedOfficers = [];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly HashSet<int> _baseOfficerIds;
    private readonly Dictionary<int, OfficerDefaults> _officerBaselines;
    private OfficerDefaultsCatalog _savedOfficers;
    public OfficerDefaultsCatalog OfficerCatalog { get; private set; }
    public string OfficerPath { get; }
    public string PlayerOfficerPath => _player.Officers;
    private readonly Dictionary<string, byte[]> _inputs;
    private sealed record ScenarioReference(string Id, string Root, ScenarioContentManifest Manifest);
    private readonly ScenarioReference[] _scenarios;
    private byte[]? _openedPlayerScenarios;
    public ScenarioDefinitions Definitions { get; private set; }
    public string DefinitionPath { get; }
    public string PlayerDefinitionPath => _player.PlayerPath(DefinitionPath);
    public bool HasPlayerCopy => _expectedRules is not null || _expectedOfficers is not null;
    public TreasureIllustrationWorkspace? Illustrations { get; private set; }
    public IReadOnlyDictionary<int, string> FacilityNames { get; private set; } = new Dictionary<int, string>();
    private IReadOnlyDictionary<int, string>? _regionNames;
    public IReadOnlyDictionary<int, string> RegionNames => _regionNames ??= ReadRegionNames();

    private IReadOnlyDictionary<int, string> ReadRegionNames()
    {
        var reference = _scenarios.Single(e => e.Id == ReferenceScenarioId);
        string path = PackageFiles.Resolve(reference.Root, reference.Manifest.Geography);
        using var stream = File.OpenRead(PlayerDefinitionFiles.ActivePath(path, _player));
        var geography = JsonSerializer.Deserialize<ScenarioGeography>(stream, ScenarioContentFiles.DataJsonOptions)
            ?? throw new InvalidDataException("缺少地域资料。");
        using var textStream = File.OpenRead(PackageFiles.Resolve(reference.Root, reference.Manifest.Text));
        var text = JsonSerializer.Deserialize<StaticTextContent>(textStream, ScenarioContentFiles.DataJsonOptions)
            ?? throw new InvalidDataException("缺少地域名称资料。");
        return geography.RegionNameKeys.ToDictionary(p => p.Key, p => text.Entries.GetValueOrDefault(p.Value, p.Value));
    }

    public string ReferenceScenarioId { get; }
    public IReadOnlyDictionary<int, string> FormationNames => Catalog.FormationNames;
    public ImmutableArray<FormationRule> Formations => Catalog.Formations;
    public IReadOnlyList<OfficeDefinition> Offices => Definitions.Information.Offices;
    public IReadOnlyList<RankDefinition> Ranks => Definitions.Information.Ranks;
    public IReadOnlyList<OfficerDefaults> Officers => OfficerCatalog.Officers;
    public ImmutableArray<TacticRule> Tactics => Catalog.Tactics;
    public int ScenarioCount => _scenarios.Length;
    public void SetContentSetId(string value) => OfficerCatalog = OfficerCatalog with { ContentSetId = value.Trim() };
    public bool HasChanges => OfficerCatalog.ContentSetId != _savedOfficers.ContentSetId || !ContentComparison.Equal(Definitions, _saved) || _changedOfficers.Count != 0 || OfficerCatalog.NextOfficerId != _savedOfficers.NextOfficerId || Illustrations?.HasChanges == true;

    private SharedDataEditorWorkspace(string path, string reference, ScenarioDefinitions definitions,
        string officerPath, OfficerDefaultsCatalog officers, Dictionary<string, byte[]> inputs, byte[]? expectedPlayer,
        byte[]? expectedOfficers, ScenarioReference[] scenarios, OfficerDefaultsCatalog baseOfficers, ScenarioDefinitions baseDefinitions, PlayerContentPaths player)
    {
        DefinitionPath = path; ReferenceScenarioId = reference;
        _saved = Definitions = definitions;
        OfficerPath = officerPath; OfficerCatalog = _savedOfficers = officers;
        _baseOfficers = baseOfficers;
        _baseOfficerIds = baseOfficers.Officers.Select(p => p.Id).ToHashSet();
        _officerBaselines = officers.Officers.ToDictionary(p => p.Id);
        _baseDefinitions = baseDefinitions;
        _officeBaselines = Offices.ToDictionary(o => o.Id);
        _treasureBaselines = Treasures.ToDictionary(t => t.Id);
        _officeOrderBaseline = Offices.ToDictionary(o => o.Id, o => o.GovernorPriority);
        _rankBaselines = Ranks.ToDictionary(r => r.Id);
        _rankOrderBaseline = Ranks.ToDictionary(r => r.Id, r => r.Precedence);
        _formationBaselines = Formations.ToDictionary(f => f.Id, f => (f, GetFormationCatalog(f.Id)));
        _tacticBaselines = Tactics.ToDictionary(t => t.Id, t => (t, GetTacticCatalog(t.Id)));
        _expectedOfficers = expectedOfficers;
        _inputs = inputs; _expectedRules = expectedPlayer; _scenarios = scenarios; _player = player;
    }

    public static async Task<SharedDataEditorWorkspace> OpenAsync(PlayerContentPaths player, string? referenceScenarioId = null,
        CancellationToken token = default, string? treasureIllustrationRoot = null)
    {
        string contentRoot = player.ContentRoot;
        var files = new ContentReadSession(player);
        var catalog = await files.ReadAsync<ContentCatalog>(Path.Combine(contentRoot, "catalog.json"), token);
        ContentCatalogFiles.Validate(contentRoot, catalog);
        string playerIndex = player.ScenarioIndex;
        var playerScenarios = await PlayerDefinitionFiles.ReadOptionalAsync(playerIndex, token);
        catalog = ContentCatalogFiles.WithPlayerScenarios(contentRoot, catalog, playerScenarios);
        var reference = referenceScenarioId is null ? catalog.Scenarios.FirstOrDefault()
            : catalog.Scenarios.SingleOrDefault(s => s.Id == referenceScenarioId);
        if (reference is null) throw new InvalidDataException("找不到共享数据编辑的参考剧本。");
        var entries = new List<ScenarioReference>();
        foreach (var entry in catalog.Scenarios)
        {
            string package = PackageFiles.Resolve(contentRoot, entry.Package);
            string manifestPath = Path.Combine(package, "content.json"), baseline = player.BasePath(manifestPath), active = files.ActivePath(manifestPath);
            var manifest = await files.ReadAsync<ScenarioContentManifest>(active, token);
            if (active != baseline && manifest.Locations is null)
                manifest = manifest with { Locations = (await files.ReadAsync<ScenarioContentManifest>(baseline, token)).Locations };
            if (manifest.SchemaVersion != ScenarioContent.CurrentSchemaVersion)
                throw new InvalidDataException("内容包版本不符，请先重建世界内容。");
            entries.Add(new(entry.Id, ScenarioContentFiles.ResolveResourceRoot(package, manifest.ResourceRoot), manifest));
        }
        var selected = entries.Single(e => e.Id == reference.Id);
        string path = PackageFiles.Resolve(selected.Root, selected.Manifest.Definitions);
        var baseDefinitions = await files.ReadAsync<ScenarioDefinitions>(path, token);
        string activePath = files.ActivePath(path);
        var definitions = await files.ReadDefinitionsAsync(path, token);
        var inputs = files.Snapshots();
        byte[]? expectedPlayer = activePath == path ? null : inputs[activePath];
        if (definitions.SchemaVersion != ScenarioDefinitions.CurrentSchemaVersion || baseDefinitions.SchemaVersion != ScenarioDefinitions.CurrentSchemaVersion)
            throw new InvalidDataException("共享定义版本不符，请先重建世界内容。");
        if (definitions.NextFormationId < 0 || definitions.NextTacticId < 0 || definitions.NextOfficeId < 0 || definitions.NextRankId < 0 || definitions.NextTreasureId < 0 ||
            baseDefinitions.NextFormationId < 0 || baseDefinitions.NextTacticId < 0 || baseDefinitions.NextOfficeId < 0 || baseDefinitions.NextRankId < 0 || baseDefinitions.NextTreasureId < 0)
            throw new InvalidDataException("共享资料身份分配记录无效。");
        string officerPath = PackageFiles.Resolve(selected.Root, selected.Manifest.OfficerDefaults);
        var baseOfficers = await files.ReadAsync<OfficerDefaultsCatalog>(officerPath, token);
        var personal = await PlayerDefinitionFiles.ReadOptionalAsync(player.Officers, token);
        var officers = PlayerOfficerFiles.Merge(baseOfficers, personal);
        if (officers.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion || baseOfficers.NextOfficerId < 0)
            throw new InvalidDataException("人物资料版本或身份分配记录无效，请检查人物资料。");
        var scenarios = entries.Where(e => PackageFiles.Resolve(e.Root, e.Manifest.Definitions)
            .Equals(path, StringComparison.OrdinalIgnoreCase) || PackageFiles.Resolve(e.Root, e.Manifest.OfficerDefaults)
            .Equals(officerPath, StringComparison.OrdinalIgnoreCase)).ToArray();
        var workspace = new SharedDataEditorWorkspace(path, reference.Id, definitions, officerPath, officers,
            files.Snapshots(), expectedPlayer, personal, scenarios, baseOfficers, baseDefinitions, player)
        {
            _openedPlayerScenarios = playerScenarios
        };
        if (definitions.FacilityNameSuffixKeys.Count > 0)
        {
            var text = await files.ReadAsync<StaticTextContent>(PackageFiles.Resolve(selected.Root, selected.Manifest.Text), token);
            workspace.FacilityNames = definitions.FacilityNameSuffixKeys.Where(p => text.Entries.ContainsKey(p.Value))
                .ToDictionary(p => p.Key, p => text.Entries[p.Value]);
        }
        if (treasureIllustrationRoot is not null)
            workspace.Illustrations = await TreasureIllustrationWorkspace.OpenAsync(treasureIllustrationRoot, token);
        return workspace;
    }

    private sealed record DraftSnapshot(ScenarioDefinitions Definitions, OfficerDefaultsCatalog People,
        ImmutableHashSet<int> ChangedOfficers, ImmutableHashSet<int> RemovedTreasures);

    private DraftSnapshot CaptureDraft(ScenarioDefinitions definitions)
    {
        var ids = definitions.Information.Treasures.Select(t => t.Id).ToHashSet();
        var removedTreasures = _removedTreasures.Union(Definitions.Information.Treasures.Where(t => !ids.Contains(t.Id)).Select(t => t.Id));
        return new(definitions, OfficerCatalog, _changedOfficers, removedTreasures);
    }

    private async Task<ContentReadSession> ValidateDraftAsync(DraftSnapshot snapshot, CancellationToken token)
    {
        var draft = snapshot.Definitions;
        var people = snapshot.People.Officers;
        ContentStructure.Validate(draft);
        if (string.IsNullOrWhiteSpace(snapshot.People.ContentSetId)) throw new InvalidDataException("请填写资料集标识。");
        ValidateLocalRules(draft);
        ValidateProfiles(draft, people, "共享武将");
        foreach (var treasure in draft.Information.Treasures)
            if (treasure.DefaultPlacement is OfficerTreasurePlacement held && !people.Any(o => o.Id == held.OfficerId))
                throw new InvalidDataException($"宝物「{treasure.Name}」的默认持有人 {held.OfficerId} 不在共享武将目录中。");
        foreach (var formation in draft.Military?.Formations ?? [])
            if ((!formation.Positions.IsEmpty || formation.Attack is not null) && formation.Positions.Length != formation.OfficerCapacity)
                throw new InvalidDataException($"{draft.Information.Formations.FirstOrDefault(f => f.Id == formation.Id)?.Name ?? formation.Id.ToString()}：武将上限 {formation.OfficerCapacity} 与阵位数 {formation.Positions.Length} 不一致，请在阵位页调整。");
        var deletedOfficers = _savedOfficers.Officers.Select(p => p.Id).Except(people.Select(p => p.Id)).ToHashSet();
        if (deletedOfficers.Count > 0)
            ValidateDeletedOfficerReferences(PersonReferences(people, "共享武将").Concat(RuleReferences(draft, "共享规则")), deletedOfficers);
        // Each validation owns a fresh read session. Shared geography and person defaults are
        // parsed once for this operation, even when many scenarios reference them.
        var files = new ContentReadSession(_player);
        bool treasureDeleted = !snapshot.RemovedTreasures.IsEmpty;
        bool checkRules = treasureDeleted || RulesRequireScenarioValidation(draft);
        var previousOfficers = _savedOfficers.Officers.ToDictionary(o => o.Id);
        var affectedOfficers = new HashSet<int>();
        foreach (var person in people.Where(p => snapshot.ChangedOfficers.Contains(p.Id)))
        {
            if (string.IsNullOrWhiteSpace(person.Name)) throw new InvalidDataException("武将姓名不能为空。");
            if (string.IsNullOrWhiteSpace(person.Surname)) throw new InvalidDataException($"武将「{person.Name}」的姓不能为空。");
            if (!previousOfficers.TryGetValue(person.Id, out var previous) || !ContentComparison.Equal(previous,
                person with { Name = previous.Name, Surname = previous.Surname, CourtesyName = previous.CourtesyName, Biography = previous.Biography }))
                affectedOfficers.Add(person.Id);
        }
        var addedTreasures = draft.Information.Treasures.Select(t => t.Id).Except(_saved.Information.Treasures.Select(t => t.Id)).ToHashSet();
        if (!checkRules && affectedOfficers.Count == 0 && deletedOfficers.Count == 0 && addedTreasures.Count == 0) return files;
        var validation = new ScenarioValidationContext();
        bool validateMessages = treasureDeleted || CatalogIdentitiesChanged(draft);
        foreach (var entry in _scenarios)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string officersPath = PackageFiles.Resolve(entry.Root, entry.Manifest.OfficerDefaults);
                string definitionsPath = PackageFiles.Resolve(entry.Root, entry.Manifest.Definitions);
                bool usesOfficers = officersPath.Equals(OfficerPath, StringComparison.OrdinalIgnoreCase);
                bool usesRules = definitionsPath.Equals(DefinitionPath, StringComparison.OrdinalIgnoreCase);
                if (!(usesRules && checkRules || usesOfficers && deletedOfficers.Count > 0))
                {
                    if (!(usesOfficers && affectedOfficers.Count > 0 || usesRules && addedTreasures.Count > 0)) continue;
                    var path = files.ActivePath(PackageFiles.Resolve(entry.Root, entry.Manifest.Scenario));
                    var references = await files.ReadAsync<ScenarioCatalogReferences>(path, token);
                    if (!(usesOfficers && (references.Officers.Any(p => affectedOfficers.Contains(p.Id)) ||
                        references.AdditionalOfficerDefaults.Any(p => affectedOfficers.Contains(p.Id))) ||
                        usesRules && references.Information.TreasureStates.Any(t => addedTreasures.Contains(t.Id)))) continue;
                }
                var document = await files.ReadScenarioAsync(entry.Root, entry.Manifest, token);
                var officers = usesOfficers ? snapshot.People
                    : await files.ReadAsync<OfficerDefaultsCatalog>(officersPath, token);
                var definitions = definitionsPath.Equals(DefinitionPath, StringComparison.OrdinalIgnoreCase) ? draft
                    : await files.ReadDefinitionsAsync(definitionsPath, token);
                string geographyPath = PackageFiles.Resolve(entry.Root, entry.Manifest.Geography);
                var geography = await files.ReadAsync<ScenarioGeography>(files.ActivePath(geographyPath), token);
                if (geography.Military is not null)
                {
                    var mapManifest = await files.ReadAsync<ScenarioMapManifest>(PackageFiles.Resolve(entry.Root, entry.Manifest.Map), token);
                    var map = await files.ReadAsync<MapDefinition>(files.ActivePath(PackageFiles.Resolve(entry.Root, mapManifest.Definition)), token);
                    if (entry.Manifest.Locations is { } locationPath)
                    {
                        var sites = await files.ReadAsync<SharedMapSites>(files.ActivePath(PackageFiles.Resolve(entry.Root, locationPath)), token);
                        mapManifest = mapManifest with { Buildings = sites.Buildings(document.Settlements.Select(s => s.Id)) };
                    }
                    map = mapManifest.ApplyLayout(map, document, definitions);
                    geography = San9.Content.Maps.MapGeographyCompiler.Resolve(mapManifest, map, geography, document, definitions, officers, token);
                }
                var effectiveDefinitions = document.DefinitionOverrides.Apply(definitions);
                var missingActiveTreasures = document.Information.TreasureStates.Where(t => !effectiveDefinitions.Information.Treasures.Any(d => d.Id == t.Id)).Select(t => t.Id).ToArray();
                if (missingActiveTreasures.Length > 0)
                    throw new InvalidDataException($"宝物 {string.Join('、', missingActiveTreasures)} 仍有剧本安置，请先在剧本编辑器中取消投放。");
                if (officers.SchemaVersion != OfficerDefaultsCatalog.CurrentSchemaVersion)
                    throw new InvalidDataException("人物默认资料版本不符。");
                if (deletedOfficers.Count > 0 && officersPath.Equals(OfficerPath, StringComparison.OrdinalIgnoreCase))
                    ValidateDeletedOfficerReferences(ScenarioReferences(document, effectiveDefinitions, $"剧本 {entry.Id}"), deletedOfficers);
                var scenario = document.Compile(definitions, officers.Officers, geography);
                foreach (var person in scenario.Officers)
                    if (person.State.OfficeId is int office && !scenario.Information.Offices.Any(o => o.Id == office))
                        throw new InvalidDataException($"武将 {person.State.Id} 的初始官职引用不存在的官职 {office}。");
                scenario.Validate(validation);
                var profiles = OfficerComposition.Profiles(document.Officers, [.. officers.Officers, .. document.AdditionalOfficerDefaults]);
                ValidateProfiles(effectiveDefinitions, profiles, $"剧本 {entry.Id}");
                if (scenario.Forces.Any(f => f.ProvidedTactics.Any(id => scenario.Military?.Tactics.Any(t => t.Id == id) != true)))
                    throw new InvalidDataException("势力授予兵法引用不存在的兵法。");
                if (definitionsPath.Equals(DefinitionPath, StringComparison.OrdinalIgnoreCase) && draft.Military is { } military &&
                    geography.Military is { } militaryGeography)
                    validation.ValidateMilitary(military.Compile(militaryGeography, []));
                if (validateMessages)
                {
                    var messages = await ReadMessagesAsync(entry, files, token);
                    MessageGraph.ValidateCatalogReferences(messages, scenario.Information);
                }
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or OverflowException)
            { throw new InvalidDataException($"剧本 {entry.Id} 的共享数据校验失败：{error.Message}", error); }
        }
        return files;
    }

    private sealed record CatalogId(int Id);
    private sealed record ScenarioInventory(CatalogId[] TreasureStates);
    private sealed record ScenarioCatalogReferences(CatalogId[] Officers, CatalogId[] AdditionalOfficerDefaults, ScenarioInventory Information);

    private static async Task<Dictionary<string, MessageDefinition>> ReadMessagesAsync(ScenarioReference entry,
        ContentReadSession files, CancellationToken token)
    {
        Dictionary<string, MessageDefinition> shared = new(StringComparer.Ordinal), own = new(StringComparer.Ordinal);
        if (entry.Manifest.SharedMessages is { } path)
        {
            string full = PackageFiles.Resolve(entry.Root, path);
            var library = await files.ReadAsync<MessageLibraryManifest>(full, token);
            if (library.SchemaVersion != MessageLibraryManifest.CurrentSchemaVersion) throw new InvalidDataException("消息库版本不符。");
            foreach (string relative in library.Files)
            foreach (var (key, value) in await files.ReadAsync<Dictionary<string, MessageDefinition>>(PackageFiles.Resolve(Path.GetDirectoryName(full)!, relative), token))
                if (!shared.TryAdd(key, value)) throw new InvalidDataException($"重复消息：{key}");
        }
        foreach (string relative in entry.Manifest.Messages)
        foreach (var (key, value) in await files.ReadAsync<Dictionary<string, MessageDefinition>>(PackageFiles.Resolve(entry.Root, relative), token))
            if (!own.TryAdd(key, value)) throw new InvalidDataException($"重复消息：{key}");
        return ScenarioContentFiles.ComposeMessages(shared, own, entry.Manifest.MessageOverrides);
    }

    public async Task SaveAsync(CancellationToken token = default)
    {
        await _saveGate.WaitAsync(token);
        try
        {
            if (HasChanges) await SaveDraftAsync(CaptureDraft(Definitions), Illustrations?.CapturePublication(), token);
        }
        finally { _saveGate.Release(); }
    }

    private async Task SaveDraftAsync(DraftSnapshot draft, TreasureIllustrationWorkspace.Publication? images, CancellationToken token)
    {
        var dependencies = _inputs.ToDictionary(p => p.Key, p => (byte[]?)p.Value, StringComparer.OrdinalIgnoreCase);
        dependencies[_player.ScenarioIndex] = _openedPlayerScenarios;
        dependencies[PlayerDefinitionPath] = _expectedRules;
        dependencies[PlayerOfficerPath] = _expectedOfficers;
        await ScenarioDataFiles.CheckInputsAsync(dependencies, token);
        var validation = await ValidateDraftAsync(draft, token);
        foreach (var (path, bytes) in validation.Snapshots()) dependencies.TryAdd(path, bytes);
        foreach (var (path, expected) in validation.PlayerInputs()) dependencies.TryAdd(path, expected);
        var documents = new List<ScenarioDataFiles.PlayerDocument>();
        var people = draft.People;
        if (!ContentComparison.Equal(draft.Definitions, _saved))
            documents.Add(new(PlayerDefinitionPath, PlayerRuleFiles.Describe(_baseDefinitions, draft.Definitions), _expectedRules));
        if (draft.ChangedOfficers.Count > 0 || people.ContentSetId != _savedOfficers.ContentSetId || people.NextOfficerId != _savedOfficers.NextOfficerId)
            documents.Add(new(PlayerOfficerPath, PlayerOfficerFiles.Describe(_baseOfficers, people), _expectedOfficers));
        var createdImages = new List<string>();
        IReadOnlyDictionary<string, byte[]> published;
        try
        {
            if (images is not null && Illustrations is { } illustrations)
            {
                illustrations.PrepareImages(images, createdImages, token);
                documents.Add(images.Document);
            }
            published = await ScenarioDataFiles.WritePlayerDocumentsAsync(documents, token, dependencies, player: _player);
        }
        catch
        {
            foreach (string path in createdImages) File.Delete(path);
            throw;
        }
        if (images is not null && Illustrations is { } savedIllustrations)
            savedIllustrations.Saved(images, published[savedIllustrations.ManifestPath]);
        if (published.TryGetValue(PlayerDefinitionPath, out var definitions)) _inputs[PlayerDefinitionPath] = _expectedRules = definitions;
        if (published.TryGetValue(PlayerOfficerPath, out var officers)) _expectedOfficers = officers;
        _saved = draft.Definitions;
        _savedOfficers = people;
        _removedTreasures = _removedTreasures.Except(draft.RemovedTreasures);
        foreach (int id in _changedOfficers.Union(draft.ChangedOfficers)) UpdateOfficerChange(id);
    }

    /// <summary>Operation-local reuse only. Nothing survives into a later save.</summary>
    private sealed class ContentReadSession(PlayerContentPaths player)
    {
        private sealed class Entry(byte[] bytes)
        {
            public byte[] Bytes { get; } = bytes;
            public Dictionary<Type, object> Values { get; } = [];
        }
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, string> _activePaths = new(StringComparer.OrdinalIgnoreCase);

        public string ActivePath(string path)
        {
            if (!_activePaths.TryGetValue(path, out var active))
                _activePaths[path] = active = player.ActivePath(path);
            return active;
        }

        public IEnumerable<KeyValuePair<string, byte[]?>> PlayerInputs()
        {
            foreach (var (path, active) in _activePaths)
            {
                string overlay = player.PlayerPath(path);
                yield return new(overlay, StringComparer.OrdinalIgnoreCase.Equals(active, overlay) ? _entries[active].Bytes : null);
            }
        }

        public async Task<T> ReadAsync<T>(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            path = Path.GetFullPath(path);
            if (!_entries.TryGetValue(path, out var entry))
            {
                entry = new(await File.ReadAllBytesAsync(path, token));
                _entries.Add(path, entry);
            }
            if (entry.Values.TryGetValue(typeof(T), out var parsed)) return (T)parsed;
            var value = PackageFiles.ReadContent<T>(entry.Bytes, ScenarioContentFiles.DataJsonOptions);
            ContentStructure.Validate(value);
            entry.Values.Add(typeof(T), value);
            return value;
        }

        public async Task<ScenarioDefinitions> ReadDefinitionsAsync(string path, CancellationToken token)
        {
            string active = ActivePath(path);
            if (active == path) return await ReadAsync<ScenarioDefinitions>(active, token);
            var baseline = await ReadAsync<ScenarioDefinitions>(path, token);
            return PlayerRuleFiles.Apply(baseline, await ReadAsync<PlayerRuleFiles.Edit>(active, token));
        }

        public async Task<ScenarioDocument> ReadScenarioAsync(string root, ScenarioContentManifest manifest, CancellationToken token)
        {
            var path = ActivePath(PackageFiles.Resolve(root, manifest.Scenario));
            if (manifest.Locations is null) return await ReadAsync<ScenarioDocument>(path, token);
            var sites = await ReadAsync<SharedMapSites>(ActivePath(PackageFiles.Resolve(root, manifest.Locations)), token);
            return sites.Resolve<ScenarioDocument>(await ReadAsync<JsonElement>(path, token));
        }

        public Dictionary<string, byte[]> Snapshots() => _entries.ToDictionary(e => e.Key, e => e.Value.Bytes, StringComparer.OrdinalIgnoreCase);
    }

}
