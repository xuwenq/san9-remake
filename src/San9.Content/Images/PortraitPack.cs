using System.Globalization;
using System.Text.Json;
using San9.Content.Packages;

namespace San9.Content.Images;

/// <summary>Transparent dialogue portrait crop and placement, expressed over its own source image.</summary>
public sealed record DialoguePortraitFraming
{
    /// <summary>Crop width fraction of the cutout image (0..1).</summary>
    public double X { get; init; }
    /// <summary>Crop top, expressed against the 608x968 reference height (0..1).</summary>
    public double Y { get; init; }
    /// <summary>Retained fraction of the standard crop (0.5..1).</summary>
    public double Scale { get; init; } = 1;
    public double ShiftX { get; init; }
    public double DisplayScale { get; init; } = 1;
    public double FadeLeft { get; init; }
    public double FadeRight { get; init; }

    public static DialoguePortraitFraming Default { get; } = new();

    /// <summary>Reference height: the cutout canvas is normalized to the legacy 608x968 aspect.</summary>
    public static double ReferenceHeight(double imageWidth) => imageWidth * 968d / 608d;

    /// <summary>Standard crop height for a cutout image width (top 700/968 of the reference height).</summary>
    public static double StandardHeight(double imageWidth) => imageWidth * 700d / 608d;

    /// <summary>Crop rectangle in cutout image pixels.</summary>
    public (double X, double Y, double Width, double Height) Crop(int imageWidth)
    {
        double width = imageWidth * Scale;
        return (imageWidth * X, ReferenceHeight(imageWidth) * Y, width, StandardHeight(imageWidth) * Scale);
    }

    public void ValidateValues()
    {
        if (!double.IsFinite(X) || !double.IsFinite(Y) || !double.IsFinite(Scale) ||
            !double.IsFinite(ShiftX) || !double.IsFinite(DisplayScale) || !double.IsFinite(FadeLeft) || !double.IsFinite(FadeRight) ||
            X < 0 || Y < 0 || Scale is < .5 or > 1 || ShiftX is < -.20 or > .24 || DisplayScale is < .85 or > 1.18 ||
            FadeLeft is < 0 or > .18 || FadeRight is < 0 or > .18)
            throw new InvalidDataException("Invalid dialogue portrait framing.");
    }

    public void Validate(int imageWidth, int imageHeight)
    {
        ValidateValues();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(imageHeight);
        var (x, y, width, height) = Crop(imageWidth);
        if (x < 0 || y < 0 || x + width > imageWidth + .01 || y + height > imageHeight + .01)
            throw new InvalidDataException("Dialogue portrait framing is outside the cutout image.");
    }
}

/// <summary>Transparent cutout source paired with a portrait's opaque illustration.</summary>
public sealed record PortraitCutoutDefinition(ImageAsset Image, DialoguePortraitFraming Framing)
{
    public void Validate()
    {
        Image.Validate();
        Framing.Validate(Image.Width, Image.Height);
    }
}

/// <summary>Role and framing-key conventions shared by content and user portrait packs.</summary>
public static class PortraitDialogue
{
    public const string RolePrefix = "narration-02-person-";

    /// <summary>Role name of a portrait's transparent dialogue cutout.</summary>
    public static string RoleOf(string portraitAssetId) =>
        portraitAssetId.StartsWith("portrait/", StringComparison.Ordinal) &&
        int.TryParse(portraitAssetId.AsSpan("portrait/".Length), out int id) && id >= 0
            ? $"{RolePrefix}{id}"
            : $"{RolePrefix}{portraitAssetId}";

    /// <summary>Framing dictionary key for a portrait asset id: numeric id for content, asset id for user portraits.</summary>
    public static string FramingKey(string portraitAssetId) =>
        portraitAssetId.StartsWith("portrait/", StringComparison.Ordinal) &&
        int.TryParse(portraitAssetId.AsSpan("portrait/".Length), out int id) && id >= 0
            ? id.ToString(CultureInfo.InvariantCulture)
            : portraitAssetId;

    public static string? KeyOfRole(string role) =>
        role.StartsWith(RolePrefix, StringComparison.Ordinal) ? role[RolePrefix.Length..] : null;

    /// <summary>Builds the cutout table for content portraits from the texture package's skin roles.</summary>
    public static Dictionary<string, PortraitCutoutDefinition> ContentCutouts(
        IEnumerable<PortraitDefinition> portraits, IEnumerable<ImageAsset> skinAssets,
        IReadOnlyDictionary<string, string> skinRoles,
        IReadOnlyDictionary<string, DialoguePortraitFraming> framings)
    {
        var assets = skinAssets.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First());
        var output = new Dictionary<string, PortraitCutoutDefinition>(StringComparer.Ordinal);
        foreach (var portrait in portraits)
        {
            string role = RoleOf(portrait.Image.Id);
            if (!skinRoles.TryGetValue(role, out var assetId) || !assets.TryGetValue(assetId, out var asset)) continue;
            var framing = framings.TryGetValue(FramingKey(portrait.Image.Id), out var stored) ? stored : DialoguePortraitFraming.Default;
            output[portrait.Image.Id] = new(asset, framing);
        }
        return output;
    }
}

/// <summary>Reads and writes dialog02-framing.json (framing key → crop/placement).</summary>
public static class PortraitFramingFiles
{
    public const string FileName = "dialog02-framing.json";

    public static Dictionary<string, DialoguePortraitFraming> Load(string root)
    {
        string path = Path.Combine(root, FileName);
        if (!File.Exists(path)) return new(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, DialoguePortraitFraming>>(File.ReadAllText(path), PackageFiles.JsonOptions)
                ?? new(StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(StringComparer.Ordinal);
        }
    }

    public static byte[] Serialize(IReadOnlyDictionary<string, DialoguePortraitFraming> framings) =>
        JsonSerializer.SerializeToUtf8Bytes(framings, PackageFiles.JsonOptions);
}

public sealed record AuthoredPortrait(string Id, string Name, ImageFile Image, PortraitAnchor BustAnchor, PortraitAnchor FaceAnchor)
{
    public double BustScale { get; init; } = 1;
    public double FaceScale { get; init; } = 1;
    public PortraitAnchor DuelAnchor { get; init; } = new(0, 0);
    public double DuelScale { get; init; } = 1;
    /// <summary>Optional transparent dialogue cutout image stored beside the opaque illustration.</summary>
    public ImageFile? Cutout { get; init; }
    public DialoguePortraitFraming? CutoutFraming { get; init; }
}

public sealed record PortraitOverride(string Target, PortraitAnchor BustAnchor, PortraitAnchor FaceAnchor)
{
    public ImageFile? Image { get; init; }
    /// <summary>Null keeps the base scale; non-null overrides it.</summary>
    public double? BustScale { get; init; }
    public double? FaceScale { get; init; }
    public PortraitAnchor? DuelAnchor { get; init; }
    public double? DuelScale { get; init; }
    public ImageFile? Cutout { get; init; }
    public DialoguePortraitFraming? CutoutFraming { get; init; }
}

/// <summary>User-owned images and explicit crop overrides; independent of source-version packages.</summary>
public sealed record PortraitPack(int SchemaVersion, string Id, AuthoredPortrait[] Portraits, PortraitOverride[] Overrides)
{
    public const int CurrentSchemaVersion = 2;
    public static PortraitPack Empty => new(CurrentSchemaVersion, "my-portraits", [], []);

    /// <summary>
    /// Runtime-only switch used by the content authoring mode: newly authored portraits join the
    /// content namespace (<c>portrait/{numericId}</c>) instead of the user namespace.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ContentNamespace { get; init; }

    public string Key(string id) => ContentNamespace ? $"portrait/{id}" : $"user/{Id}/{id}";

    public IEnumerable<ImageFile> ImageFiles() => Portraits.Select(p => p.Image)
        .Concat(Portraits.Where(p => p.Cutout is not null).Select(p => p.Cutout!))
        .Concat(Overrides.Where(p => p.Image is not null).Select(p => p.Image!))
        .Concat(Overrides.Where(p => p.Cutout is not null).Select(p => p.Cutout!));

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion || !ValidId(Id) || Portraits.Select(p => p.Id).Distinct().Count() != Portraits.Length ||
            Overrides.Select(p => p.Target).Distinct().Count() != Overrides.Length)
            throw new InvalidDataException("Invalid portrait pack version or duplicate identity.");
        foreach (var portrait in Portraits)
        {
            if (!ValidId(portrait.Id) || string.IsNullOrWhiteSpace(portrait.Name) || portrait.Image.Channels != 3 ||
                (ContentNamespace && !int.TryParse(portrait.Id, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                throw new InvalidDataException("Invalid authored portrait.");
            _ = PackageFiles.Resolve(".", portrait.Image.Path);
            new PortraitDefinition(0, new(Key(portrait.Id), portrait.Image, 0, 0, portrait.Image.Width, portrait.Image.Height),
                portrait.BustAnchor, portrait.FaceAnchor)
            { BustScale = portrait.BustScale, FaceScale = portrait.FaceScale, DuelAnchor = portrait.DuelAnchor, DuelScale = portrait.DuelScale }.Validate();
            if (portrait.Cutout is { } cutout)
            {
                _ = PackageFiles.Resolve(".", cutout.Path);
                if (cutout.Channels != 4) throw new InvalidDataException("Invalid authored portrait cutout image.");
                (portrait.CutoutFraming ?? DialoguePortraitFraming.Default).Validate(cutout.Width, cutout.Height);
            }
        }
        foreach (var entry in Overrides)
        {
            if (string.IsNullOrWhiteSpace(entry.Target)) throw new InvalidDataException("Missing portrait override target.");
            if (entry.Image is { } image)
            {
                if (image.Channels != 3) throw new InvalidDataException("Invalid replacement portrait image.");
                _ = PackageFiles.Resolve(".", image.Path);
                new PortraitDefinition(0, new(entry.Target, image, 0, 0, image.Width, image.Height), entry.BustAnchor, entry.FaceAnchor)
                { BustScale = entry.BustScale ?? 1, FaceScale = entry.FaceScale ?? 1,
                  DuelAnchor = entry.DuelAnchor ?? new(0, 0), DuelScale = entry.DuelScale ?? 1 }.Validate();
            }
            else
            {
                // Anchor-only overrides are validated against the real base image when resolved.
                if (entry.BustAnchor.X < 0 || entry.BustAnchor.Y < 0 || entry.FaceAnchor.X < 0 || entry.FaceAnchor.Y < 0)
                    throw new InvalidDataException("Invalid normalized portrait anchor.");
                if (entry.BustScale is { } bustScale && (!double.IsFinite(bustScale) || bustScale <= 0) ||
                    entry.FaceScale is { } faceScale && (!double.IsFinite(faceScale) || faceScale <= 0) ||
                    entry.DuelScale is { } duelScale && (!double.IsFinite(duelScale) || duelScale <= 0))
                    throw new InvalidDataException("Invalid portrait view scale.");
            }
            if (entry.Cutout is { } cutout)
            {
                _ = PackageFiles.Resolve(".", cutout.Path);
                if (cutout.Channels != 4) throw new InvalidDataException("Invalid replacement cutout image.");
                (entry.CutoutFraming ?? DialoguePortraitFraming.Default).Validate(cutout.Width, cutout.Height);
            }
            else if (entry.CutoutFraming is { } framing)
            {
                // Framing-only overrides are validated against the base cutout when resolved.
                framing.ValidateValues();
            }
        }
    }

    private static bool ValidId(string value) => !string.IsNullOrEmpty(value) &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    public PortraitCatalog Resolve(IEnumerable<PortraitDefinition> basis, string root,
        IReadOnlyDictionary<string, PortraitCutoutDefinition>? basisCutouts = null)
    {
        Validate();
        var entries = basis.ToDictionary(p => p.Image.Id);
        var baseKeys = entries.Keys.ToHashSet();
        var sources = new Dictionary<string, string>();
        var allCutouts = new Dictionary<string, PortraitCutoutDefinition>(StringComparer.Ordinal);
        if (basisCutouts is not null) foreach (var (key, value) in basisCutouts) allCutouts[key] = value;
        var packCutouts = new Dictionary<string, PortraitCutoutDefinition>(StringComparer.Ordinal);
        var packFramings = new Dictionary<string, DialoguePortraitFraming>(StringComparer.Ordinal);
        // The numeric field is a runtime display ordinal. Persisted user identity is the namespaced key.
        int ordinal = entries.Values.Select(p => p.Id).DefaultIfEmpty(-1).Max();
        foreach (var entry in Portraits)
        {
            string path = $"portrait-packs/{Id}/{entry.Image.Path.Replace('\\', '/')}";
            var file = entry.Image with { Path = path };
            var image = new ImageAsset(Key(entry.Id), file, 0, 0, file.Width, file.Height);
            int id = ContentNamespace
                ? int.Parse(entry.Id, NumberStyles.None, CultureInfo.InvariantCulture)
                : checked(++ordinal);
            if (ContentNamespace) ordinal = Math.Max(ordinal, id);
            if (!entries.TryAdd(image.Id, new(id, image, entry.BustAnchor, entry.FaceAnchor)
                {
                    DisplayName = entry.Name, BustScale = entry.BustScale, FaceScale = entry.FaceScale,
                    DuelAnchor = entry.DuelAnchor, DuelScale = entry.DuelScale
                }))
                throw new InvalidDataException($"Duplicate portrait: {image.Id}");
            sources[path] = PackageFiles.Resolve(root, entry.Image.Path);
            if (entry.Cutout is { } cutout)
            {
                string cutoutPath = $"portrait-packs/{Id}/{cutout.Path.Replace('\\', '/')}";
                var cutoutFile = cutout with { Path = cutoutPath };
                var asset = new ImageAsset(Key(entry.Id) + "/cutout", cutoutFile, 0, 0, cutoutFile.Width, cutoutFile.Height);
                var framing = entry.CutoutFraming ?? DialoguePortraitFraming.Default;
                framing.Validate(cutoutFile.Width, cutoutFile.Height);
                var definition = new PortraitCutoutDefinition(asset, framing);
                allCutouts[image.Id] = packCutouts[image.Id] = definition;
                packFramings[PortraitDialogue.FramingKey(image.Id)] = framing;
                sources[cutoutPath] = PackageFiles.Resolve(root, cutout.Path);
            }
        }
        foreach (var entry in Overrides)
        {
            if (!baseKeys.Contains(entry.Target) || !entries.TryGetValue(entry.Target, out var portrait))
                throw new InvalidDataException($"Invalid base portrait override: {entry.Target}");
            if (entry.Image is { } replacement)
            {
                string path = $"portrait-packs/{Id}/{replacement.Path.Replace('\\', '/')}";
                var file = replacement with { Path = path };
                portrait = portrait with { Image = new(entry.Target, file, 0, 0, file.Width, file.Height) };
                sources[path] = PackageFiles.Resolve(root, replacement.Path);
            }
            portrait = portrait with
            {
                BustAnchor = entry.BustAnchor, FaceAnchor = entry.FaceAnchor,
                BustScale = entry.BustScale ?? portrait.BustScale, FaceScale = entry.FaceScale ?? portrait.FaceScale,
                DuelAnchor = entry.DuelAnchor ?? portrait.DuelAnchor, DuelScale = entry.DuelScale ?? portrait.DuelScale
            };
            portrait.Validate();
            entries[entry.Target] = portrait;
            if (entry.Cutout is { } cutout)
            {
                string path = $"portrait-packs/{Id}/{cutout.Path.Replace('\\', '/')}";
                var file = cutout with { Path = path };
                var asset = new ImageAsset(entry.Target + "/cutout", file, 0, 0, file.Width, file.Height);
                var framing = entry.CutoutFraming ?? (allCutouts.TryGetValue(entry.Target, out var existing) ? existing.Framing : DialoguePortraitFraming.Default);
                framing.Validate(file.Width, file.Height);
                var definition = new PortraitCutoutDefinition(asset, framing);
                allCutouts[entry.Target] = packCutouts[entry.Target] = definition;
                packFramings[PortraitDialogue.FramingKey(entry.Target)] = framing;
                sources[path] = PackageFiles.Resolve(root, cutout.Path);
            }
            else if (entry.CutoutFraming is { } framing)
            {
                if (!allCutouts.TryGetValue(entry.Target, out var existing))
                    throw new InvalidDataException($"Missing base portrait cutout: {entry.Target}");
                framing.Validate(existing.Image.Width, existing.Image.Height);
                var definition = existing with { Framing = framing };
                allCutouts[entry.Target] = packCutouts[entry.Target] = definition;
                packFramings[PortraitDialogue.FramingKey(entry.Target)] = framing;
            }
        }
        return new(entries.Values.ToArray(), sources, packCutouts, packFramings);
    }
}

public sealed record PortraitCatalog(PortraitDefinition[] Portraits, IReadOnlyDictionary<string, string> ImageSources,
    IReadOnlyDictionary<string, PortraitCutoutDefinition> Cutouts, IReadOnlyDictionary<string, DialoguePortraitFraming> Framings)
{
    public static PortraitCatalog Empty { get; } = new([], new Dictionary<string, string>(),
        new Dictionary<string, PortraitCutoutDefinition>(), new Dictionary<string, DialoguePortraitFraming>());
}

public static class PortraitPackFiles
{
    public static async Task<PortraitPack> LoadAsync(string root, CancellationToken token = default)
    {
        string path = Path.Combine(root, "portraits.json");
        if (!File.Exists(path)) return PortraitPack.Empty;
        var pack = await PackageFiles.ReadAsync<PortraitPack>(path, token);
        pack.Validate();
        foreach (var image in pack.ImageFiles())
            if (!File.Exists(PackageFiles.Resolve(root, image.Path)))
                throw new InvalidDataException($"Missing portrait image: {image.Path}");
        return pack;
    }
}
