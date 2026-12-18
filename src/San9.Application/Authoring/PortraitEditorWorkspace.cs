using System.Globalization;
using System.Text.Json;
using San9.Application.Persistence;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Application.Authoring;

/// <summary>
/// Owns the complete portrait draft, history and manifest publication. In user mode the draft
/// publishes to <c>portraits.json</c>; in content mode it edits the content package's
/// <c>textures.json</c>, portrait images and <c>dialog02-framing.json</c> directly.
/// </summary>
public sealed class PortraitEditorWorkspace : IDisposable
{
    private readonly PortraitDefinition[] _basis;
    private readonly IReadOnlyDictionary<string, PortraitDefinition> _baseByKey;
    private readonly IReadOnlyDictionary<string, PortraitCutoutDefinition> _basisCutouts;
    private Dictionary<string, PortraitDefinition> _savedPortraits;
    private PortraitPack _resolvedPack;
    private PortraitCatalog _catalog;
    private Dictionary<string, PortraitDefinition> _portraits;
    private readonly PortraitPack _opened;
    private PortraitPack _saved;
    private byte[]? _expected;
    private readonly Dictionary<string, byte[]> _images = [];
    private readonly HashSet<string> _ownedImages = [];
    private readonly Dictionary<string, AuthoredPortrait> _created = [];
    private readonly Stack<PortraitPack> _undo = [], _redo = [];
    private TexturePackage? _content;
    private Dictionary<string, DialoguePortraitFraming> _contentFramings;
    private readonly Func<PngImage, byte[]>? _encoder;
    private int _nextContentId;

    public string Root { get; }
    public bool ContentMode => _content is not null;
    public string ManifestPath => Path.Combine(Root, ContentMode ? "textures.json" : "portraits.json");
    public PortraitPack Pack { get; private set; }
    public bool HasChanges => !Equal(Pack, _saved);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    private string Extension => ContentMode && _encoder is not null ? ".webp" : ".png";

    public PortraitCatalog Catalog
    {
        get
        {
            if (!ReferenceEquals(_resolvedPack, Pack))
            {
                var resolved = Pack.Resolve(_basis, Root, _basisCutouts);
                var cutouts = new Dictionary<string, PortraitCutoutDefinition>(_basisCutouts, StringComparer.Ordinal);
                foreach (var (key, cutout) in resolved.Cutouts) cutouts[key] = cutout;
                _catalog = resolved with { Cutouts = cutouts };
                _portraits = _catalog.Portraits.ToDictionary(p => p.Image.Id);
                _resolvedPack = Pack;
            }
            return _catalog;
        }
    }

    public PortraitDefinition Portrait(string key) { _ = Catalog; return _portraits[key]; }

    public PortraitCutoutDefinition? Cutout(string key) => Catalog.Cutouts.TryGetValue(key, out var cutout) ? cutout : null;

    private PortraitEditorWorkspace(string root, PortraitDefinition[] basis, PortraitPack pack, byte[]? expected,
        IReadOnlyDictionary<string, PortraitCutoutDefinition> basisCutouts, TexturePackage? content = null,
        Dictionary<string, DialoguePortraitFraming>? contentFramings = null, Func<PngImage, byte[]>? encoder = null)
    {
        Root = root; _basis = basis.ToArray(); _baseByKey = _basis.ToDictionary(p => p.Image.Id);
        _basisCutouts = basisCutouts; _content = content; _contentFramings = contentFramings ?? new(StringComparer.Ordinal); _encoder = encoder;
        _nextContentId = _basis.Length == 0 ? 0 : _basis.Max(p => p.Id) + 1;
        Pack = _opened = _saved = _resolvedPack = pack; _expected = expected;
        var resolved = pack.Resolve(_basis, root, _basisCutouts);
        var cutouts = new Dictionary<string, PortraitCutoutDefinition>(_basisCutouts, StringComparer.Ordinal);
        foreach (var (key, cutout) in resolved.Cutouts) cutouts[key] = cutout;
        _catalog = resolved with { Cutouts = cutouts };
        _portraits = _catalog.Portraits.ToDictionary(p => p.Image.Id);
        _savedPortraits = _portraits;
        _ownedImages.UnionWith(pack.ImageFiles().Select(p => p.Path));
    }

    public static async Task<PortraitEditorWorkspace> OpenAsync(string root, PortraitDefinition[] basis, CancellationToken token = default,
        IReadOnlyDictionary<string, PortraitCutoutDefinition>? basisCutouts = null)
    {
        root = Path.GetFullPath(root);
        string path = Path.Combine(root, "portraits.json");
        byte[]? bytes = File.Exists(path) ? await File.ReadAllBytesAsync(path, token) : null;
        var pack = bytes is null ? PortraitPack.Empty : JsonSerializer.Deserialize<PortraitPack>(bytes, PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("Empty portrait pack.");
        ContentStructure.Validate(pack);
        foreach (var image in pack.ImageFiles())
            if (!File.Exists(PackageFiles.Resolve(root, image.Path)))
                throw new InvalidDataException($"Missing portrait image: {image.Path}");
        return new(root, basis, pack, bytes, basisCutouts ?? new Dictionary<string, PortraitCutoutDefinition>());
    }

    /// <summary>Opens the content package itself for direct authoring of portraits, images and dialogue framing.</summary>
    public static async Task<PortraitEditorWorkspace> OpenContentAsync(string textureRoot, TexturePackage package,
        Func<PngImage, byte[]>? encoder = null, CancellationToken token = default)
    {
        textureRoot = Path.GetFullPath(textureRoot);
        string path = Path.Combine(textureRoot, "textures.json");
        byte[] expected = await File.ReadAllBytesAsync(path, token);
        var framings = PortraitFramingFiles.Load(textureRoot);
        var cutouts = PortraitDialogue.ContentCutouts(package.Portraits, package.Skin.Assets, package.Skin.Roles, framings);
        var pack = PortraitPack.Empty with { ContentNamespace = true };
        return new(textureRoot, package.Portraits, pack, expected, cutouts, package, framings, encoder);
    }

    public string Add(string name, PngImage image, PngImage? cutout = null)
    {
        ValidateImage(image);
        if (cutout is not null) ValidateCutout(cutout);
        string id, path;
        if (ContentMode)
        {
            id = (_nextContentId++).ToString(CultureInfo.InvariantCulture);
            path = $"images/portraits/{id}{Extension}";
        }
        else
        {
            id = Guid.NewGuid().ToString("N");
            path = $"images/{id}.png";
        }
        string? cutoutPath = cutout is null ? null : ContentMode ? $"images/dialogue02/person-{id}{Extension}" : $"images/cutout-{id}.png";
        var bust = PortraitGeometry.DefaultBust.SnapToPixels(PortraitView.Bust, image.Width, image.Height);
        var face = PortraitGeometry.FaceFromBust(PortraitGeometry.DefaultBust, image.Width, image.Height)
            .SnapToPixels(PortraitView.Face, image.Width, image.Height);
        var entry = new AuthoredPortrait(id, name.Trim(), new(path, image.Width, image.Height, 3), bust, face)
        {
            Cutout = cutout is null ? null : new ImageFile(cutoutPath!, cutout.Width, cutout.Height, 4),
            CutoutFraming = cutout is null ? null : DialoguePortraitFraming.Default
        };
        var next = Pack with { Portraits = [.. Pack.Portraits, entry] };
        Change(next); _images[path] = image.Encode(); _ownedImages.Add(path);
        if (cutout is not null && cutoutPath is not null) { _images[cutoutPath] = cutout.Encode(); _ownedImages.Add(cutoutPath); }
        _created[id] = entry;
        return Pack.Key(id);
    }

    public byte[]? PendingImage(string key)
    {
        var file = Pack.Portraits.SingleOrDefault(p => Pack.Key(p.Id) == key)?.Image
            ?? Pack.Overrides.SingleOrDefault(p => p.Target == key)?.Image;
        return file is not null && _images.TryGetValue(file.Path, out var bytes) ? bytes : null;
    }

    public byte[]? PendingCutout(string key)
    {
        var file = Pack.Portraits.SingleOrDefault(p => Pack.Key(p.Id) == key)?.Cutout
            ?? Pack.Overrides.SingleOrDefault(p => p.Target == key)?.Cutout;
        return file is not null && _images.TryGetValue(file.Path, out var bytes) ? bytes : null;
    }

    public string Name(string key)
    {
        var portrait = Portrait(key);
        return portrait.DisplayName ?? portrait.Id.ToString(CultureInfo.InvariantCulture);
    }

    public bool IsAuthored(string key) => Pack.Portraits.Any(p => Pack.Key(p.Id) == key);

    public bool HasCutoutOverride(string key) => IsAuthored(key)
        ? Pack.Portraits.Any(p => Pack.Key(p.Id) == key && p.Cutout is not null)
        : Pack.Overrides.Any(p => p.Target == key && (p.Cutout is not null || p.CutoutFraming is not null));

    public IReadOnlySet<string> RemovedKeys => _saved.Portraits.Select(p => Pack.Key(p.Id))
        .Except(Pack.Portraits.Select(p => Pack.Key(p.Id))).ToHashSet();

    public void Delete(string key, IReadOnlyCollection<string> users)
    {
        if (!IsAuthored(key)) throw new InvalidOperationException("固有头像不能删除。");
        if (users.Count > 0) throw new InvalidOperationException("头像仍在使用：" + string.Join("、", users));
        Change(Pack with { Portraits = Pack.Portraits.Where(p => Pack.Key(p.Id) != key).ToArray() });
    }

    public void Replace(string key, PngImage image)
    {
        ValidateImage(image);
        var current = Portrait(key);
        string path = ContentMode
            ? $"images/portraits/{current.Id.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}{Extension}"
            : $"images/{Guid.NewGuid():N}.png";
        var file = new ImageFile(path, image.Width, image.Height, 3);
        var bust = PortraitGeometry.DefaultBust.SnapToPixels(PortraitView.Bust, image.Width, image.Height);
        var face = PortraitGeometry.FaceFromBust(PortraitGeometry.DefaultBust, image.Width, image.Height)
            .SnapToPixels(PortraitView.Face, image.Width, image.Height);
        var existing = Pack.Overrides.SingleOrDefault(p => p.Target == key);
        var next = IsAuthored(key)
            ? Pack with { Portraits = Pack.Portraits.Select(p => Pack.Key(p.Id) == key
                ? p with { Image = file, BustAnchor = bust, FaceAnchor = face, BustScale = 1, FaceScale = 1,
                    DuelAnchor = new(0, 0), DuelScale = 1 } : p).ToArray() }
            : Pack with { Overrides = [.. Pack.Overrides.Where(p => p.Target != key),
                new(key, bust, face) { Image = file, BustScale = 1, FaceScale = 1, DuelAnchor = new(0, 0), DuelScale = 1,
                    Cutout = existing?.Cutout, CutoutFraming = existing?.CutoutFraming }] };
        Change(next); _images[path] = image.Encode(); _ownedImages.Add(path);
    }

    public void ReplaceCutout(string key, PngImage image)
    {
        ValidateCutout(image);
        _ = Portrait(key);
        string path = ContentMode
            ? $"images/dialogue02/person-{Portrait(key).Id.ToString(CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}{Extension}"
            : $"images/cutout-{Guid.NewGuid():N}.png";
        var framing = Cutout(key)?.Framing ?? DialoguePortraitFraming.Default;
        try { framing.Validate(image.Width, image.Height); }
        catch (InvalidDataException) { framing = DialoguePortraitFraming.Default; }
        SetCutout(key, new ImageFile(path, image.Width, image.Height, 4), framing);
        _images[path] = image.Encode(); _ownedImages.Add(path);
    }

    public void RemoveCutout(string key)
    {
        _ = Portrait(key);
        if (Cutout(key) is null) return;
        if (IsAuthored(key))
        {
            Change(Pack with { Portraits = Pack.Portraits.Select(p => Pack.Key(p.Id) == key
                ? p with { Cutout = null, CutoutFraming = null } : p).ToArray() });
            return;
        }
        var existing = Pack.Overrides.SingleOrDefault(p => p.Target == key);
        if (existing is null) return;
        var updated = existing with { Cutout = null, CutoutFraming = null };
        SetOverride(key, updated);
    }

    public void SetCutoutFraming(string key, DialoguePortraitFraming framing)
    {
        var cutout = Cutout(key) ?? throw new InvalidDataException("该头像没有无背景立绘。");
        framing.Validate(cutout.Image.Width, cutout.Image.Height);
        if (IsAuthored(key))
        {
            Change(Pack with { Portraits = Pack.Portraits.Select(p => Pack.Key(p.Id) == key
                ? p with { CutoutFraming = framing } : p).ToArray() });
            return;
        }
        var current = Portrait(key);
        var existing = Pack.Overrides.SingleOrDefault(p => p.Target == key);
        SetOverride(key, OverrideFor(key, current, existing) with { CutoutFraming = framing });
    }

    private void SetCutout(string key, ImageFile file, DialoguePortraitFraming framing)
    {
        if (IsAuthored(key))
        {
            Change(Pack with { Portraits = Pack.Portraits.Select(p => Pack.Key(p.Id) == key
                ? p with { Cutout = file, CutoutFraming = framing } : p).ToArray() });
            return;
        }
        var current = Portrait(key);
        var existing = Pack.Overrides.SingleOrDefault(p => p.Target == key);
        SetOverride(key, OverrideFor(key, current, existing) with { Cutout = file, CutoutFraming = framing });
    }

    private PortraitOverride OverrideFor(string key, PortraitDefinition current, PortraitOverride? existing) =>
        new(key, current.BustAnchor, current.FaceAnchor)
        {
            Image = existing?.Image, BustScale = current.BustScale, FaceScale = current.FaceScale,
            DuelAnchor = current.DuelAnchor, DuelScale = current.DuelScale,
            Cutout = existing?.Cutout, CutoutFraming = existing?.CutoutFraming
        };

    private void SetOverride(string key, PortraitOverride updated)
    {
        var original = _baseByKey[key];
        var others = Pack.Overrides.Where(p => p.Target != key);
        bool redundant = updated.Image is null && updated.Cutout is null && updated.CutoutFraming is null &&
            updated.BustAnchor == original.BustAnchor && updated.FaceAnchor == original.FaceAnchor &&
            (updated.BustScale ?? original.BustScale) == original.BustScale &&
            (updated.FaceScale ?? original.FaceScale) == original.FaceScale &&
            (updated.DuelAnchor ?? original.DuelAnchor) == original.DuelAnchor &&
            (updated.DuelScale ?? original.DuelScale) == original.DuelScale;
        Change(Pack with { Overrides = redundant ? others.ToArray() : [.. others, updated] });
    }

    public void RestoreOriginal(string key)
    {
        if (IsAuthored(key)) throw new InvalidOperationException("自建头像没有原版图片。");
        _ = _baseByKey[key];
        Change(Pack with { Overrides = Pack.Overrides.Where(p => p.Target != key).ToArray() });
    }

    public void Rename(string key, string name)
    {
        var authored = Pack.Portraits.SingleOrDefault(p => Pack.Key(p.Id) == key)
            ?? throw new InvalidOperationException("只能修改自建头像的名称。");
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("头像名称不能为空。");
        name = name.Trim();
        Change(Pack with { Portraits = Pack.Portraits.Select(p => p.Id == authored.Id ? p with { Name = name } : p).ToArray() });
    }

    public IReadOnlySet<string> ModifiedKeys
    {
        get
        {
            return Catalog.Portraits.Where(p => !_savedPortraits.TryGetValue(p.Image.Id, out var old) || p != old)
                .Select(p => p.Image.Id).ToHashSet();
        }
    }

    public void SetAnchor(string key, PortraitView view, PortraitAnchor anchor)
    {
        var current = Portrait(key);
        SetView(key, view, anchor, current.Scale(view));
    }

    public void SetView(string key, PortraitView view, PortraitAnchor anchor, double scale)
    {
        var current = Portrait(key);
        if (view == PortraitView.Full) throw new ArgumentOutOfRangeException(nameof(view));
        if (!double.IsFinite(scale) || scale <= 0) throw new InvalidDataException("Invalid view scale.");
        anchor = anchor.SnapToPixels(view, current.Image.Width, current.Image.Height, scale);
        SetFraming(key, current.WithView(view, anchor, scale));
    }

    public void SetAnchors(string key, PortraitAnchor bust, PortraitAnchor face)
    {
        var current = Portrait(key);
        SetFraming(key, current with { BustAnchor = bust, FaceAnchor = face });
    }

    public void ApplyAutomaticFace(string key, PortraitAnchor face, double? scale = null)
    {
        var current = Portrait(key);
        double faceScale = scale ?? current.FaceScale;
        face = face.SnapToPixels(PortraitView.Face, current.Image.Width, current.Image.Height, faceScale);
        var bust = PortraitGeometry.BustFromFace(face, current.Image.Width, current.Image.Height)
            .SnapToPixels(PortraitView.Bust, current.Image.Width, current.Image.Height, current.BustScale);
        SetFraming(key, current with { FaceAnchor = face, FaceScale = faceScale, BustAnchor = bust });
    }

    private static PortraitDefinition DefaultFraming(PortraitDefinition portrait)
    {
        int w = portrait.Image.Width, h = portrait.Image.Height;
        return portrait with
        {
            BustAnchor = PortraitGeometry.DefaultBust.SnapToPixels(PortraitView.Bust, w, h),
            FaceAnchor = PortraitGeometry.FaceFromBust(PortraitGeometry.DefaultBust, w, h).SnapToPixels(PortraitView.Face, w, h),
            BustScale = 1, FaceScale = 1, DuelAnchor = new(0, 0), DuelScale = 1
        };
    }

    private static AuthoredPortrait DefaultFraming(AuthoredPortrait portrait)
    {
        int w = portrait.Image.Width, h = portrait.Image.Height;
        return portrait with
        {
            BustAnchor = PortraitGeometry.DefaultBust.SnapToPixels(PortraitView.Bust, w, h),
            FaceAnchor = PortraitGeometry.FaceFromBust(PortraitGeometry.DefaultBust, w, h).SnapToPixels(PortraitView.Face, w, h),
            BustScale = 1, FaceScale = 1, DuelAnchor = new(0, 0), DuelScale = 1
        };
    }

    public void SetFraming(string key, PortraitDefinition portrait)
    {
        portrait.Validate();
        var authored = Pack.Portraits.SingleOrDefault(p => Pack.Key(p.Id) == key);
        if (authored is not null)
            Change(Pack with { Portraits = Pack.Portraits.Select(p => Pack.Key(p.Id) == key
                ? p with { BustAnchor = portrait.BustAnchor, FaceAnchor = portrait.FaceAnchor,
                    BustScale = portrait.BustScale, FaceScale = portrait.FaceScale,
                    DuelAnchor = portrait.DuelAnchor, DuelScale = portrait.DuelScale } : p).ToArray() });
        else
        {
            var original = _baseByKey[key];
            var existing = Pack.Overrides.SingleOrDefault(p => p.Target == key);
            SetOverride(key, OverrideFor(key, portrait, existing));
        }
    }

    public void Restore(string key, bool basis)
    {
        var authored = Pack.Portraits.SingleOrDefault(p => Pack.Key(p.Id) == key);
        if (authored is not null)
        {
            var baseline = _opened.Portraits.SingleOrDefault(p => p.Id == authored.Id) ?? _created[authored.Id];
            var restored = basis ? DefaultFraming(authored) : baseline;
            Change(Pack with { Portraits = Pack.Portraits.Select(p => p.Id == authored.Id ? restored : p).ToArray() });
            return;
        }
        if (basis)
        {
            var original = _baseByKey[key];
            SetFraming(key, DefaultFraming(original));
        }
        else
        {
            var opened = _opened.Overrides.SingleOrDefault(p => p.Target == key);
            Change(Pack with { Overrides = opened is null
                ? Pack.Overrides.Where(p => p.Target != key).ToArray()
                : [.. Pack.Overrides.Where(p => p.Target != key), opened] });
        }
    }

    public void Undo() { if (_undo.TryPop(out var pack)) { _redo.Push(Pack); Pack = pack; } }
    public void Redo() { if (_redo.TryPop(out var pack)) { _undo.Push(Pack); Pack = pack; } }

    private void Change(PortraitPack pack)
    {
        pack.Validate();
        if (Equal(Pack, pack)) return;
        _undo.Push(Pack); _redo.Clear(); Pack = pack;
    }

    private static bool Equal(PortraitPack a, PortraitPack b) => a.Id == b.Id && a.SchemaVersion == b.SchemaVersion &&
        a.ContentNamespace == b.ContentNamespace &&
        a.Portraits.SequenceEqual(b.Portraits) && a.Overrides.SequenceEqual(b.Overrides);

    public void Save() => Save(null);

    public void Save(IReadOnlySet<string>? usedKeys)
    {
        if (!HasChanges) return;
        if (ContentMode) { SaveContent(); return; }
        var removed = RemovedKeys;
        if (removed.Count > 0 && usedKeys is null) throw new InvalidOperationException("删除头像前必须重新核对使用者。");
        if (removed.Any(key => usedKeys!.Contains(key))) throw new InvalidOperationException("待删除头像仍在使用，请先更换使用者的头像。");
        _ = Catalog;
        Directory.CreateDirectory(Root);
        using var publicationLock = LockPublication();
        CheckSnapshot();
        var created = new List<string>();
        try
        {
            foreach (var entry in Pack.ImageFiles().Distinct())
            {
                string path = PackageFiles.Resolve(Root, entry.Path);
                if (_images.TryGetValue(entry.Path, out var bytes) && !File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    created.Add(path); output.Write(bytes); output.Flush(true);
                }
                var image = PngImage.Decode(File.ReadAllBytes(path));
                if (image.Width != entry.Width || image.Height != entry.Height || image.Channels != entry.Channels)
                    throw new InvalidDataException($"Portrait image metadata mismatch: {entry.Path}");
            }
            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(Pack, PackageFiles.JsonOptions);
            AtomicFile.Write(ManifestPath, manifest, CheckSnapshot);
            _expected = manifest; _saved = Pack; _savedPortraits = _portraits;
            _undo.Clear(); _redo.Clear();
            var baselines = _created.Values.Select(p => p.Image.Path).ToHashSet();
            foreach (string path in _images.Keys.Where(p => !baselines.Contains(p) || File.Exists(PackageFiles.Resolve(Root, p))).ToArray()) _images.Remove(path);
        }
        catch
        {
            foreach (string path in created) File.Delete(path);
            throw;
        }
    }

    private void SaveContent()
    {
        _ = Catalog;
        Directory.CreateDirectory(Root);
        using var publicationLock = LockPublication();
        CheckSnapshot();
        var created = new List<string>();
        try
        {
            // 1. Encode and write pending images to their final paths.
            foreach (var file in Pack.ImageFiles().Distinct())
            {
                if (!_images.TryGetValue(file.Path, out var png)) continue;
                var decoded = PngImage.Decode(png);
                if (decoded.Width != file.Width || decoded.Height != file.Height || decoded.Channels != file.Channels)
                    throw new InvalidDataException($"Portrait image metadata mismatch: {file.Path}");
                byte[] bytes = _encoder is null ? png : _encoder(decoded);
                string path = PackageFiles.Resolve(Root, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                AtomicWrite(path, bytes);
                created.Add(path);
                ImageAssetFiles.VerifyFile(Root, file);
            }
            // 2. Apply the draft to the content package.
            var package = _content!;
            var portraits = package.Portraits.ToList();
            var index = portraits.Select((p, i) => (p, i)).ToDictionary(t => t.p.Image.Id, t => t.i);
            var skinAssets = package.Skin.Assets.ToList();
            var skinRoles = new Dictionary<string, string>(package.Skin.Roles, StringComparer.Ordinal);
            var framings = new Dictionary<string, DialoguePortraitFraming>(_contentFramings, StringComparer.Ordinal);
            var removedPaths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in Pack.Portraits)
            {
                string key = Pack.Key(entry.Id);
                int numeric = int.Parse(entry.Id, CultureInfo.InvariantCulture);
                var image = new ImageAsset(key, entry.Image, 0, 0, entry.Image.Width, entry.Image.Height);
                var definition = new PortraitDefinition(numeric, image, entry.BustAnchor, entry.FaceAnchor)
                {
                    DisplayName = entry.Name, BustScale = entry.BustScale, FaceScale = entry.FaceScale,
                    DuelAnchor = entry.DuelAnchor, DuelScale = entry.DuelScale
                };
                definition.Validate();
                if (index.TryGetValue(key, out int at)) { removedPaths.Add(portraits[at].Image.Path); portraits[at] = definition; }
                else { index[key] = portraits.Count; portraits.Add(definition); }
                string role = PortraitDialogue.RoleOf(key);
                string assetId = $"ui-narration-02-person-{entry.Id}";
                if (entry.Cutout is { } cutout)
                {
                    var asset = new ImageAsset(assetId, cutout, 0, 0, cutout.Width, cutout.Height);
                    int existingAsset = skinAssets.FindIndex(a => a.Id == assetId);
                    if (existingAsset >= 0) { removedPaths.Add(skinAssets[existingAsset].Path); skinAssets[existingAsset] = asset; }
                    else skinAssets.Add(asset);
                    skinRoles[role] = assetId;
                    var framing = entry.CutoutFraming ?? DialoguePortraitFraming.Default;
                    framing.Validate(cutout.Width, cutout.Height);
                    framings[PortraitDialogue.FramingKey(key)] = framing;
                }
                else
                {
                    if (skinRoles.Remove(role, out var oldAsset))
                    {
                        int existingAsset = skinAssets.FindIndex(a => a.Id == oldAsset);
                        if (existingAsset >= 0) { removedPaths.Add(skinAssets[existingAsset].Path); skinAssets.RemoveAt(existingAsset); }
                    }
                    framings.Remove(PortraitDialogue.FramingKey(key));
                }
            }
            foreach (string key in RemovedKeys)
            {
                if (!index.TryGetValue(key, out int at)) continue;
                removedPaths.Add(portraits[at].Image.Path);
                string role = PortraitDialogue.RoleOf(key);
                if (skinRoles.Remove(role, out var assetId))
                {
                    int existingAsset = skinAssets.FindIndex(a => a.Id == assetId);
                    if (existingAsset >= 0) { removedPaths.Add(skinAssets[existingAsset].Path); skinAssets.RemoveAt(existingAsset); }
                }
                framings.Remove(PortraitDialogue.FramingKey(key));
                portraits.RemoveAt(at);
                index = portraits.Select((p, i) => (p, i)).ToDictionary(t => t.p.Image.Id, t => t.i);
            }
            foreach (var entry in Pack.Overrides)
            {
                if (!index.TryGetValue(entry.Target, out int at)) throw new InvalidDataException($"Invalid base portrait override: {entry.Target}");
                var current = portraits[at];
                if (entry.Image is { } replacement)
                {
                    removedPaths.Add(current.Image.Path);
                    current = current with { Image = new ImageAsset(entry.Target, replacement, 0, 0, replacement.Width, replacement.Height) };
                }
                current = current with
                {
                    BustAnchor = entry.BustAnchor, FaceAnchor = entry.FaceAnchor,
                    BustScale = entry.BustScale ?? current.BustScale, FaceScale = entry.FaceScale ?? current.FaceScale,
                    DuelAnchor = entry.DuelAnchor ?? current.DuelAnchor, DuelScale = entry.DuelScale ?? current.DuelScale
                };
                current.Validate();
                portraits[at] = current;
                string role = PortraitDialogue.RoleOf(entry.Target);
                if (entry.Cutout is { } cutout)
                {
                    string assetId = skinRoles.TryGetValue(role, out var roleAsset) ? roleAsset : $"ui-narration-02-person-{current.Id}";
                    int existingAsset = skinAssets.FindIndex(a => a.Id == assetId);
                    if (existingAsset >= 0) removedPaths.Add(skinAssets[existingAsset].Path);
                    var asset = new ImageAsset(assetId, cutout, 0, 0, cutout.Width, cutout.Height);
                    if (existingAsset >= 0) skinAssets[existingAsset] = asset; else skinAssets.Add(asset);
                    skinRoles[role] = assetId;
                    var framing = entry.CutoutFraming ?? DialoguePortraitFraming.Default;
                    framing.Validate(cutout.Width, cutout.Height);
                    framings[PortraitDialogue.FramingKey(entry.Target)] = framing;
                }
                else if (entry.CutoutFraming is { } framing && skinRoles.ContainsKey(role))
                {
                    framing.ValidateValues();
                    framings[PortraitDialogue.FramingKey(entry.Target)] = framing;
                }
            }
            // 3. Publish textures.json (backup + atomic) and dialog02-framing.json.
            var next = package with
            {
                Portraits = portraits.ToArray(),
                Skin = package.Skin with { Assets = skinAssets.ToArray(), Roles = skinRoles }
            };
            next.Validate();
            byte[] manifest = JsonSerializer.SerializeToUtf8Bytes(next, PackageFiles.JsonOptions);
            string manifestPath = ManifestPath;
            if (File.Exists(manifestPath)) File.Copy(manifestPath, manifestPath + ".bak", overwrite: true);
            // The manifest is the commit point. Never remove images referenced by a published manifest.
            string framingPath = Path.Combine(Root, PortraitFramingFiles.FileName);
            byte[] framingBytes = PortraitFramingFiles.Serialize(framings);
            byte[]? previous = File.Exists(framingPath) ? File.ReadAllBytes(framingPath) : null;
            bool changed = previous is null || !previous.AsSpan().SequenceEqual(framingBytes);
            if (changed) AtomicFile.Write(framingPath, framingBytes);
            try { AtomicFile.Write(manifestPath, manifest, CheckSnapshot); }
            catch
            {
                if (changed && File.ReadAllBytes(framingPath).AsSpan().SequenceEqual(framingBytes))
                {
                    if (previous is null) File.Delete(framingPath);
                    else AtomicFile.Write(framingPath, previous);
                }
                throw;
            }
            created.Clear();
            _expected = manifest; _saved = Pack; _savedPortraits = _portraits; _content = next; _contentFramings = framings;
            _undo.Clear(); _redo.Clear();
            var baselines = _created.Values.SelectMany(p => new[] { p.Image.Path, p.Cutout?.Path })
                .OfType<string>().Concat(_opened.ImageFiles().Select(p => p.Path)).ToHashSet(StringComparer.Ordinal);
            foreach (string path in _images.Keys.Where(p => !baselines.Contains(p) || File.Exists(PackageFiles.Resolve(Root, p))).ToArray())
                _images.Remove(path);
            // The backup manifest must still have its source images.
            var referenced = next.Assets.Concat(package.Assets).Select(a => a.Path).ToHashSet(StringComparer.Ordinal);
            foreach (string old in removedPaths)
            {
                if (referenced.Contains(old) || baselines.Contains(old)) continue;
                try { File.Delete(PackageFiles.Resolve(Root, old)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch
        {
            foreach (string path in created) { try { File.Delete(path); } catch (IOException) { } }
            throw;
        }
    }

    private static void AtomicWrite(string path, byte[] bytes)
    {
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { output.Write(bytes); output.Flush(true); }
            File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Dispose()
    {
        // Only remove images observed in this session, after the published manifest has been verified.
        // Keep opening baselines alive until close so Restore remains valid after saving.
        if (ContentMode || _ownedImages.Count == 0 || !Directory.Exists(Root)) return;
        try
        {
            using var publicationLock = LockPublication();
            CheckSnapshot();
            var keep = _saved.ImageFiles().Select(p => p.Path).ToHashSet();
            foreach (string relative in _ownedImages.Where(p => !keep.Contains(p)))
            {
                try { File.Delete(PackageFiles.Resolve(Root, relative)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private FileStream LockPublication() => new(ManifestPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static void ValidateImage(PngImage image)
    {
        if (image.Width < 16 || image.Height < 16 || image.Width > 16384 || image.Height > 16384 || image.Channels != 3)
            throw new InvalidDataException("头像须为至少16×16的不透明RGB图片。");
    }

    private static void ValidateCutout(PngImage image)
    {
        if (image.Width < 16 || image.Height < 16 || image.Width > 16384 || image.Height > 16384 || image.Channels != 4)
            throw new InvalidDataException("无背景立绘须为至少16×16的RGBA透明图片。");
    }

    private void CheckSnapshot()
    {
        byte[]? current = File.Exists(ManifestPath) ? File.ReadAllBytes(ManifestPath) : null;
        if (current is null != (_expected is null) || current is not null && !current.AsSpan().SequenceEqual(_expected))
            throw new IOException("头像包已被外部修改，请重新打开编辑器。");
    }
}
