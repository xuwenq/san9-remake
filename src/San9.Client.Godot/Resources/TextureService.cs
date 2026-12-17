using Godot;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Rendering;

namespace San9.Client.Godot;

public partial class TextureService : Node
{
    private Dictionary<string, PortraitDefinition> _portraits = [];
    private IReadOnlyDictionary<string, string> _imageSources = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, ImageAsset> ImageAssets { get; private set; } = null!;
    public IReadOnlyDictionary<string, PortraitDefinition> Portraits => _portraits;
    internal DialogPortraitFraming DialogueFraming { get; private set; } = DialogPortraitFraming.Default;
    private DialogPortraitFraming _baseFraming = DialogPortraitFraming.Default;
    private TextureCache<ImageTexture> _cache = null!;
    private readonly Dictionary<ImageAsset, AlphaMask> _masks = [];
    private readonly Dictionary<ImageFile, ImageAsset[]> _maskSources = [];
    private readonly HashSet<TextureScope> _scopes = [];
    private readonly List<TextureScope> _refreshing = [];
    private readonly List<(long Frame, Action Release)> _retired = [];
    private long _frame;
    private bool _closed;
    private double _frameUploadMilliseconds;
    private long _generatedUploadOverruns;
    public bool CanUpload => _frameUploadMilliseconds < 2;
    public IReadOnlyDictionary<string, ImageAsset> MapAssets { get; private set; } = null!;
    public IReadOnlyDictionary<string, ImageAsset> LibraryAssets { get; private set; } = null!;
    public IReadOnlyDictionary<string, San9.Content.Maps.MapAnimationClip> AnimationClips { get; private set; } = null!;
    public IReadOnlyDictionary<string, ImageAsset> Roles { get; private set; } = null!;
    public IReadOnlyDictionary<int, TargetMarkerOffset> BuildingTargetOffsets { get; private set; } = null!;
    public IReadOnlyDictionary<int, TargetMarkerOffset> BuildingArrowOffsets { get; private set; } = null!;
    public IReadOnlyDictionary<string, CursorDefinition> Cursors { get; private set; } = null!;
    public IReadOnlyDictionary<string, ImageAsset> CursorAssets { get; private set; } = null!;
    public TextureCache<ImageTexture> Cache => _cache;
    public OverviewMapRenderer OverviewMap { get; private set; } = null!;
    public ImageTexture MinimapTerrain { get; private set; } = null!;
    public void Initialize(ClientContentPackage package, string root)
    {
        _baseFraming = DialogPortraitFraming.Load(root);
        DialogueFraming = _baseFraming.With(package.PortraitFramings);
        _imageSources = package.ImageSources;
        Initialize(package, (file, token) => ClientImageFiles.LoadFile(root, file, token, _imageSources));
        ApplyCutouts(package.PortraitCutouts);
        var map = package.Map;
        OverviewMap = new(map.Width, map.Height, map.Squares, package.Scenario.RegionCityIds);
        MinimapTerrain = CreateTexture(MinimapRenderer.Compile(map.Width, map.Height, map.Squares, map.MinimapColors));
    }
    public void Initialize(TexturePackage package, string root)
    {
        _baseFraming = DialogPortraitFraming.Load(root);
        DialogueFraming = _baseFraming.With(package.PortraitFramings);
        _imageSources = package.ImageSources;
        Initialize(package.Portraits, package.Map.Assets, package.Library, package.Map.Clips, package.Skin, package.Map.Units,
            (file, token) => ClientImageFiles.LoadFile(root, file, token, _imageSources));
        ApplyCutouts(package.PortraitCutouts);
        UpdateTreasureIllustrations(package.TreasureIllustrations);
    }

    public void UpdatePortraitCatalog(PortraitCatalog catalog)
    {
        _portraits = catalog.Portraits.ToDictionary(p => p.Image.Id);
        _imageSources = _imageSources.Where(p => !p.Key.StartsWith("portrait-packs/", StringComparison.Ordinal))
            .Concat(catalog.ImageSources).ToDictionary();
        var roles = Roles.Where(p => !p.Key.StartsWith("user/", StringComparison.Ordinal) &&
            !(PortraitDialogue.KeyOfRole(p.Key)?.StartsWith("user/", StringComparison.Ordinal) ?? false)).ToDictionary();
        foreach (var portrait in catalog.Portraits) roles[portrait.Image.Id] = portrait.Image;
        foreach (var (portraitId, cutout) in catalog.Cutouts)
        {
            roles[PortraitDialogue.RoleOf(portraitId)] = cutout.Image;
            roles[cutout.Image.Id] = cutout.Image;
        }
        Roles = roles;
        DialogueFraming = _baseFraming.With(catalog.Framings);
    }

    private void ApplyCutouts(IReadOnlyDictionary<string, PortraitCutoutDefinition> cutouts)
    {
        if (cutouts.Count == 0) return;
        var roles = new Dictionary<string, ImageAsset>(Roles);
        foreach (var (portraitId, cutout) in cutouts)
        {
            roles[PortraitDialogue.RoleOf(portraitId)] = cutout.Image;
            roles[cutout.Image.Id] = cutout.Image;
        }
        Roles = roles;
    }

    /// <summary>
    /// Rebuilds the person roles after a session adds an officer that the content package never knew. The session
    /// supplies a full role map (base roles plus the generated ids); values are asset ids that must already live in
    /// <see cref="Roles"/> or the portrait table, otherwise the role is left out rather than bound to a wrong face.
    /// </summary>
    public void UpdateRoles(IReadOnlyDictionary<string, string> roles)
    {
        var next = Roles.Where(p => !p.Key.StartsWith("information-person-", StringComparison.Ordinal) &&
            !p.Key.StartsWith("catalog-person-", StringComparison.Ordinal)).ToDictionary();
        foreach (var (role, assetId) in roles)
        {
            // 基础角色的值仍是资源 id；Roles 的键是角色名，不是资源 id，所以先按角色名找，再按画像 id 找。
            if (Roles.TryGetValue(role, out var current) && current.Id == assetId) next[role] = current;
            else if (Roles.TryGetValue(KinshipPortraits.Resolve(assetId) ?? assetId, out var asset)) next[role] = asset;
        }
        Roles = next;
    }

    internal void Initialize(ClientContentPackage package, Func<ImageFile, CancellationToken, PngImage> load)
    {
        Initialize(package.Portraits, package.Map.Assets, package.Textures, package.Map.Animations.Clips, package.Skin, package.Map.Units, load);
        UpdateTreasureIllustrations(package.TreasureIllustrations);
    }

    public void UpdateTreasureIllustrations(TreasureIllustrationCatalog catalog)
    {
        ImageAssets = LibraryAssets.Concat(catalog.Assets.Select(a => KeyValuePair.Create(a.Id, a))).ToDictionary();
        _imageSources = _imageSources.Where(p => !p.Key.StartsWith("treasure-illustrations/", StringComparison.Ordinal))
            .Concat(catalog.ImageSources).ToDictionary();
    }

    private void Initialize(PortraitDefinition[] portraits, ImageAsset[] mapAssets, TextureLibrary library,
        San9.Content.Maps.MapAnimationClip[] clips, InterfaceSkin skin, San9.Content.Maps.MapUnitCatalog units,
        Func<ImageFile, CancellationToken, PngImage> load)
    {
        _portraits = portraits.ToDictionary(p => p.Image.Id);
        MapAssets = mapAssets.ToDictionary(a => a.Id);
        LibraryAssets = library.Assets.ToDictionary(a => a.Id);
        ImageAssets = LibraryAssets;
        AnimationClips = clips.ToDictionary(c => c.Id);
        var ui = skin.Assets.ToDictionary(a => a.Id);
        Roles = skin.Roles.Select(p => KeyValuePair.Create(p.Key, ui[p.Value]))
            .Concat(portraits.Select(p => KeyValuePair.Create(p.Image.Id, p.Image))).ToDictionary();
        BuildingTargetOffsets = skin.BuildingTargetOffsets;
        BuildingArrowOffsets = skin.BuildingArrowOffsets;
        Cursors = skin.Cursors;
        CursorAssets = Cursors.ToDictionary(p => p.Key, p => ui[p.Value.Asset]);
        var unitClips = units.Bodies.SelectMany(body => body.DirectionClips
            .Concat(body.Attacks.SelectMany(a => a.Actions).SelectMany(a => a.DirectionClips))).ToHashSet();
        var unitFrames = clips.Where(clip => unitClips.Contains(clip.Id) ||
                clip.Id.StartsWith("unit-flag-", StringComparison.Ordinal))
            .SelectMany(clip => clip.Frames.Concat(clip.SeasonFrames.Values.SelectMany(frames => frames)))
            .ToHashSet();
        var hitImages = MapAssets.Values.Where(a => a.Id.StartsWith("building-", StringComparison.Ordinal) || unitFrames.Contains(a.Id))
            .Concat(Roles.Where(p => p.Key is "top-frame" or "radar-frame" or "sidebar-frame" or "ruler-frame" or "target-footer" || p.Key.StartsWith("target-title-", StringComparison.Ordinal) || p.Key.StartsWith("button-overview-", StringComparison.Ordinal)).Select(p => p.Value));
        foreach (var group in hitImages.Distinct().GroupBy(a => a.File)) _maskSources[group.Key] = group.ToArray();
        _cache = new(load, Upload, t => t.Dispose());
        ProcessPriority = -100;
    }
    private ImageTexture Upload(ImageFile file, PngImage pixels)
    {
        if (_maskSources.TryGetValue(file, out var assets))
            foreach (var asset in assets)
                if (!_masks.ContainsKey(asset)) _masks.Add(asset, new(pixels, asset, asset.Id.StartsWith("building-", StringComparison.Ordinal) ? (byte)128 : (byte)1));
        return CreateTexture(pixels);
    }
    private static ImageTexture CreateTexture(PngImage pixels)
    {
        using var image = Image.CreateFromData(pixels.Width, pixels.Height, false,
            pixels.Channels switch { 1 => Image.Format.L8, 3 => Image.Format.Rgb8, _ => Image.Format.Rgba8 }, pixels.Pixels);
        return ImageTexture.CreateFromImage(image);
    }
    public ImageTexture UploadGenerated(PngImage pixels)
    {
        if (!CanUpload) throw new InvalidOperationException("The frame upload budget is exhausted.");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var texture = CreateTexture(pixels);
        double elapsed = watch.Elapsed.TotalMilliseconds;
        _frameUploadMilliseconds += elapsed; if (elapsed > 2) _generatedUploadOverruns++;
        return texture;
    }
    public Rect2 HitBounds(ImageAsset asset)
    {
        if (!_masks.TryGetValue(asset, out var mask)) return default;
        var bounds = mask.Bounds;
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
    public bool Hit(ImageAsset asset, int x, int y) => _masks.TryGetValue(asset, out var mask) && mask.Contains(x, y);
    public Bitmap? ClickMask(ImageAsset asset)
    {
        if (!_masks.TryGetValue(asset, out var mask)) return null;
        var bitmap = new Bitmap(); bitmap.Create(new(mask.Width, mask.Height));
        for (int y = 0; y < mask.Height; y++) for (int x = 0; x < mask.Width; x++) bitmap.SetBit(x, y, mask.Contains(x, y));
        return bitmap;
    }
    public TextureScope CreatePortraitScope(string role, PortraitView view)
    {
        var image = Roles[role];
        if (_portraits.TryGetValue(image.Id, out var portrait)) image = portrait.GetView(view);
        return CreateScope(new Dictionary<string, ImageAsset> { [role] = image });
    }
    public TextureScope CreateScope(IReadOnlyDictionary<string, ImageAsset>? assets = null)
    {
        var scope = new TextureScope(this, assets ?? Roles);
        _scopes.Add(scope); return scope;
    }
    public bool ActiveReady => _scopes.All(s => s.IsReady);
    public Exception? ActiveError => _scopes.Select(s => s.Error).FirstOrDefault(e => e is not null);
    public void Defer(Action release) { if (_closed) release(); else _retired.Add((_frame + 2, release)); }
    internal void ScheduleRefresh(TextureScope scope)
    {
        if (!_refreshing.Contains(scope)) _refreshing.Add(scope);
    }
    internal void RetryFailed(IEnumerable<ImageFile> failedFiles)
    {
        var files = failedFiles.ToHashSet();
        _cache.RetryFailed(files);
        // Leases share file requests, so every failed consumer must observe the same retry.
        foreach (var scope in _scopes) scope.RetryFailed(files);
    }
    internal void Retire(TextureScope scope, Action release)
    {
        _scopes.Remove(scope);
        _refreshing.Remove(scope);
        if (_closed) release(); else _retired.Add((_frame + 2, release));
    }
    public override void _Process(double delta)
    {
        _frame++;
        for (int i = 0; i < _retired.Count;)
        {
            var item = _retired[i];
            if (item.Frame > _frame) { i++; continue; }
            _retired.RemoveAt(i); item.Release();
        }
        double previousUploads = _cache.UploadMilliseconds;
        _cache.Pump();
        _frameUploadMilliseconds = _cache.UploadMilliseconds - previousUploads;
        for (int i = _refreshing.Count - 1; i >= 0; i--)
        {
            var scope = _refreshing[i]; scope.Refresh();
            if (!scope.NeedsRefresh) _refreshing.RemoveAt(i);
        }
    }
    public string Statistics => $"GPU估算 {_cache.Bytes / 1048576.0:F1} MiB（固定 {_cache.PinnedBytes / 1048576.0:F1} / 闲置 {(_cache.Bytes - _cache.PinnedBytes) / 1048576.0:F1}）\n" +
        $"纹理 {_cache.Count} 命中 {_cache.Hits} 缺失 {_cache.Misses} 淘汰 {_cache.Evictions} 待上传 {_cache.PendingBytes / 1048576.0:F1} MiB\n" +
        $"解码 {_cache.DecodeMilliseconds:F1} ms 上传 {_cache.UploadMilliseconds:F1} ms 单次超时 {_cache.UploadOverruns + _generatedUploadOverruns}";
    public override void _ExitTree()
    {
        _closed = true;
        foreach (var scope in _scopes.ToArray()) scope.Dispose();
        foreach (var item in _retired) item.Release(); _retired.Clear();
        MinimapTerrain?.Dispose();
        _cache.Dispose(); _masks.Clear();
    }
}
