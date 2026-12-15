using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using San9.Application.Persistence;
using San9.Core.Domain;

namespace San9.Client.Godot.Settings;

/// <summary>Loads officer trait definitions from userdata/officer-traits.json; creates a sample file when missing.</summary>
public sealed class OfficerTraitStore
{
    private const int FormatVersion = 1;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };
    private readonly string _path;

    public OfficerTraitStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("An absolute filesystem path is required.", nameof(path));
        _path = Path.GetFullPath(path);
    }

    public ImmutableDictionary<string, OfficerTraitDefinition> Load()
    {
        string json;
        try { json = File.ReadAllText(_path, Utf8); }
        catch (FileNotFoundException) { WriteDefault(); json = File.ReadAllText(_path, Utf8); }
        catch (DirectoryNotFoundException)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            WriteDefault();
            json = File.ReadAllText(_path, Utf8);
        }
        var document = JsonSerializer.Deserialize<TraitDocument>(json, JsonOptions)
            ?? throw new InvalidDataException("Officer traits document is null.");
        if (document.Version != FormatVersion) throw new InvalidDataException("Unsupported officer traits version.");
        var traits = document.Traits ?? throw new InvalidDataException("Officer traits are missing.");
        var result = ImmutableDictionary.CreateBuilder<string, OfficerTraitDefinition>(StringComparer.Ordinal);
        foreach (var trait in traits)
        {
            trait.Validate();
            if (!result.TryAdd(trait.Id, trait))
                throw new InvalidDataException($"Duplicate officer trait id '{trait.Id}'.");
        }
        return result.ToImmutable();
    }

    public void Save(IReadOnlyDictionary<string, OfficerTraitDefinition> traits)
    {
        ArgumentNullException.ThrowIfNull(traits);
        var ordered = traits.Values.OrderBy(trait => trait.Id, StringComparer.Ordinal).ToArray();
        foreach (var trait in ordered) trait.Validate();
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var document = new TraitDocument { Version = FormatVersion, Traits = ordered };
        AtomicFile.Write(_path, Utf8.GetBytes(JsonSerializer.Serialize(document, JsonOptions) + "\n"));
    }

    private void WriteDefault()
    {
        var document = new TraitDocument
        {
            Version = FormatVersion,
            Traits =
            [
                new OfficerTraitDefinition("qijiang", "骑将")
                {
                    ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1200),
                },
                new OfficerTraitDefinition("feijiang", "飞将")
                {
                    ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1600).Add(2, 1600),
                    CategoryIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(1, -1).Add(2, -1),
                }
            ]
        };
        AtomicFile.Write(_path, Utf8.GetBytes(JsonSerializer.Serialize(document, JsonOptions) + "\n"));
    }

    private sealed class TraitDocument
    {
        public required int Version { get; init; }
        public required OfficerTraitDefinition[]? Traits { get; init; }
    }
}
