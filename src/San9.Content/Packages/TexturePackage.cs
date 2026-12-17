using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Maps;

namespace San9.Content.Packages;

public sealed record TextureSourceStamp(string Name, long Length, string Sha256);

public sealed record CloudPlacement(int Side, int A, int B, int C);

public sealed record MapResources(MapSeason[] Seasons, ImageAsset[] Assets, MapMask[] Masks,
    MapComposition[] Compositions, MapAnimationClip[] Clips, int[] MaskPositions,
    int[] MaskHeightAdjustments, CloudPlacement[] CloudPlacements, byte[] MinimapColors)
{
    [System.Text.Json.Serialization.JsonRequired] public MapUnitCatalog Units { get; init; } = MapUnitCatalog.Empty;
    [System.Text.Json.Serialization.JsonRequired] public TerrainStyle[] TerrainStyles { get; init; } = [];
}

/// <summary>Source-version resources. No scenario state or scenario identifier belongs here.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(TexturePackageJsonConverter))]
public sealed record TexturePackage(int SchemaVersion, int ConversionVersion, string SourceBuild, TextureSourceStamp[] Sources,
    MapResources Map, InterfaceSkin Skin, TextureLibrary Library, PortraitDefinition[] Portraits)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, string> ImageSources { get; init; } = new Dictionary<string, string>();
    /// <summary>Runtime-only: transparent dialogue cutouts added or overridden by a user portrait pack.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, PortraitCutoutDefinition> PortraitCutouts { get; init; } = new Dictionary<string, PortraitCutoutDefinition>();
    /// <summary>Runtime-only: dialogue framing entries added or overridden by a user portrait pack.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, DialoguePortraitFraming> PortraitFramings { get; init; } = new Dictionary<string, DialoguePortraitFraming>();
    [System.Text.Json.Serialization.JsonIgnore]
    public TreasureIllustrationCatalog TreasureIllustrations { get; init; } = TreasureIllustrationCatalog.Empty;
    public const int CurrentSchemaVersion = 10;
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<ImageAsset> Assets => Map.Assets.Concat(Map.Seasons.SelectMany(s => s.Textures))
        .Concat(Skin.Assets).Concat(Library.Assets).Concat(Portraits.Select(p => p.Image)).Concat(TreasureIllustrations.Assets);

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion || Map.MinimapColors.Length != 32 || Map.MaskPositions.Length != 288 ||
            Map.MaskHeightAdjustments.Length != 16) throw new InvalidDataException("Invalid texture package.");
        if (Map.TerrainStyles.Select(s => s.Id).Distinct().Count() != Map.TerrainStyles.Length ||
            Map.TerrainStyles.Any(s => s.Id < 0 || s.VariantCount == 0 || s.Levels.Length == 0 ||
                s.Levels.Select(l => l.Elevation).Distinct().Count() != s.Levels.Length ||
                s.Levels.Any(l => l.Elevation < 0 || l.Resources.Length != 16 * s.VariantCount)))
            throw new InvalidDataException("Invalid terrain styles.");
        if (Sources.Any(s => string.IsNullOrWhiteSpace(s.Name) || s.Name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            s.Length < 0 || s.Sha256 is null || s.Sha256.Length != 64 || s.Sha256.Any(c => !Uri.IsHexDigit(c))))
            throw new InvalidDataException("Invalid texture source fingerprint.");
        if (Portraits.Select(p => p.Id).Distinct().Count() != Portraits.Length) throw new InvalidDataException("Duplicate portrait ID.");
        foreach (var portrait in Portraits) portrait.Validate();
        foreach (var (key, cutout) in PortraitCutouts)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("Missing portrait cutout key.");
            cutout.Validate();
        }
        foreach (var (key, framing) in PortraitFramings)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidDataException("Missing portrait framing key.");
            framing.ValidateValues();
        }
        Map.Units.Validate(Map.Clips.ToDictionary(c => c.Id), Map.Assets.Select(a => a.Id).ToHashSet());
        MapPackageFiles.ValidateBuildingSmoke(Map.Compositions, Map.Clips.ToDictionary(c => c.Id));
        Skin.Validate(); Library.Validate(); ImageAssetFiles.ValidateCatalog(Assets);
        MapPackageFiles.ValidateAnimations(new(Map.Clips, []), Map.Assets.ToDictionary(a => a.Id), new HashSet<int>());
    }
}

public static class TexturePackageFiles
{
    /// <summary>Materializes an already parsed manifest without reading or parsing its JSON again.</summary>
    public static TexturePackage Read(JsonElement manifest)
    {
        var package = TexturePackageJsonConverter.ReadManifest(manifest, PackageFiles.JsonOptions);
        package.Validate();
        return package;
    }

    private static ImageFileTable ReadFiles(JsonObject manifest)
    {
        var files = manifest["files"]?.Deserialize<ImageFile[]>(PackageFiles.JsonOptions)
            ?? throw new JsonException("Missing image file table.");
        ContentStructure.Validate(files);
        return new(files);
    }

    public static T ReadUnit<T>(JsonObject manifest, string unit)
    {
        return manifest[unit].Deserialize<T>(ReadFiles(manifest).Options(PackageFiles.JsonOptions))
            ?? throw new InvalidDataException($"Missing texture unit: {unit}");
    }

    /// <summary>Replaces a unit without interpreting its obsolete definitions. Retained file indices stay valid.</summary>
    public static TexturePackage ReplaceUnit<T>(JsonObject manifest, string unit, T replacement)
    {
        var table = ReadFiles(manifest);
        manifest[unit] = JsonSerializer.SerializeToNode(replacement, table.Options(PackageFiles.JsonOptions));
        manifest["files"] = JsonSerializer.SerializeToNode(table.Files, PackageFiles.JsonOptions);
        return manifest.Deserialize<TexturePackage>(PackageFiles.JsonOptions)
            ?? throw new InvalidDataException("Empty texture package.");
    }

    public static async Task<TexturePackage> LoadAsync(string root, CancellationToken token = default, string? portraitPackRoot = null,
        string? treasureIllustrationRoot = null)
    {
        var package = await PackageFiles.ReadAsync<TexturePackage>(Path.Combine(root, "textures.json"), token);
        package.Validate();
        if (portraitPackRoot is not null)
        {
            var pack = await PortraitPackFiles.LoadAsync(portraitPackRoot, token);
            if (pack.Portraits.Length > 0 || pack.Overrides.Length > 0)
            {
                var framings = PortraitFramingFiles.Load(root);
                var basisCutouts = PortraitDialogue.ContentCutouts(package.Portraits, package.Skin.Assets, package.Skin.Roles, framings);
                var resolved = pack.Resolve(package.Portraits, portraitPackRoot, basisCutouts);
                package = package with
                {
                    Portraits = resolved.Portraits, ImageSources = resolved.ImageSources,
                    PortraitCutouts = resolved.Cutouts, PortraitFramings = resolved.Framings
                };
                package.Validate();
            }
        }
        if (treasureIllustrationRoot is not null)
        {
            var pack = await TreasureIllustrationPackFiles.LoadAsync(treasureIllustrationRoot, token);
            var illustrations = pack.Resolve(treasureIllustrationRoot);
            package = package with { TreasureIllustrations = illustrations,
                ImageSources = package.ImageSources.Concat(illustrations.ImageSources).ToDictionary() };
            package.Validate();
        }
        return package;
    }
}
