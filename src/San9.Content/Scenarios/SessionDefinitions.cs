using System.Collections.Immutable;
using System.Text.Json.Serialization;
using San9.Content.Text;

namespace San9.Content.Scenarios;

public sealed record SessionForceDefinition(int Id, int FounderId);

/// <summary>Display identity of a person the session created; the scenario catalog knows only authored people.</summary>
public sealed record SessionOfficerIdentity(int Id, string NameKey, string Name, string Surname,
    string? CourtesyNameKey, string? CourtesyName, string? BiographyKey, string? Biography,
    string? PortraitKey, int FlagGlyph);

/// <summary>References for opening deployments outside the scenario's initial roster.</summary>
public sealed record SessionDefinitions
{
    [JsonRequired] public ImmutableArray<int> OfficerIds { get; init; } = [];
    [JsonRequired] public ImmutableArray<SessionForceDefinition> Forces { get; init; } = [];
    public ImmutableArray<SessionOfficerIdentity> Identities { get; init; } = [];
    [JsonIgnore] public ImmutableArray<OfficerDefaults> OpeningOfficers { get; init; } = [];
    [JsonInclude, JsonPropertyName("openingOfficers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private ImmutableArray<OfficerDefaults>? SavedOpeningOfficers
    {
        get => OpeningOfficers.IsEmpty ? null : OpeningOfficers;
        init => OpeningOfficers = value ?? [];
    }
    [JsonIgnore] public ImmutableArray<OfficerDefaults> Officers { get; init; } = [];
    public static SessionDefinitions Empty { get; } = new();

    public void Validate()
    {
        if (OfficerIds.IsDefault || Forces.IsDefault || OfficerIds.Any(id => id < 0) ||
            OfficerIds.Distinct().Count() != OfficerIds.Length ||
            Identities.Any(p => p is null || !OfficerIds.Contains(p.Id) ||
                string.IsNullOrWhiteSpace(p.NameKey) || string.IsNullOrWhiteSpace(p.Name) || p.Surname is null) ||
            Identities.Select(p => p.Id).Distinct().Count() != Identities.Length ||
            OpeningOfficers.IsDefault || OpeningOfficers.Any(p => p is null || !OfficerIds.Contains(p.Id) ||
                string.IsNullOrWhiteSpace(p.NameKey) || string.IsNullOrWhiteSpace(p.Name) || p.Surname is null) ||
            OpeningOfficers.Select(p => p.Id).Distinct().Count() != OpeningOfficers.Length ||
            OpeningOfficers.Any(p => Identities.Any(identity => identity.Id == p.Id)) ||
            Forces.Any(f => f is null || f.Id < 0 || !OfficerIds.Contains(f.FounderId)) ||
            Forces.Select(f => f.Id).Distinct().Count() != Forces.Length)
            throw new InvalidDataException("Invalid session definitions.");
    }

    public void Validate(ScenarioInitialState source)
    {
        Validate();
        if (OfficerIds.Any(id => source.Officers.Any(o => o.State.Id == id)) || Forces.Any(f => source.Forces.Any(o => o.Id == f.Id)))
            throw new InvalidDataException("Session definitions collide with base content.");
    }

    public SessionDefinitions Resolve(ScenarioInitialState source)
    {
        Validate(source);
        var identities = Identities.ToDictionary(p => p.Id);
        var opening = OpeningOfficers.ToDictionary(p => p.Id);
        foreach (int id in OfficerIds)
        {
            if (opening.ContainsKey(id) || identities.ContainsKey(id)) continue;
            if (!source.OfficerCatalog.TryGetValue(id, out var legacy))
                throw new MissingOfficerDefinitionException(id);
            opening.Add(id, legacy);
        }
        return this with
        {
            OpeningOfficers = opening.Values.OrderBy(p => p.Id).ToImmutableArray(),
            Officers = OfficerIds.Select(id => opening.TryGetValue(id, out var authored)
                ? authored : Rebuild(identities[id])).ToImmutableArray()
        };
    }

    public static SessionOfficerIdentity Identity(OfficerDefaults person) => new(person.Id, person.NameKey, person.Name,
        person.Surname, person.CourtesyNameKey, person.CourtesyName, person.BiographyKey, person.Biography,
        person.PortraitKey, person.FlagGlyph);

    private static OfficerDefaults Rebuild(SessionOfficerIdentity identity) => OfficerDefaults.Create(identity.Id) with
    {
        NameKey = identity.NameKey, Name = identity.Name, Surname = identity.Surname,
        CourtesyNameKey = identity.CourtesyNameKey, CourtesyName = identity.CourtesyName,
        BiographyKey = identity.BiographyKey, Biography = identity.Biography,
        PortraitKey = identity.PortraitKey, FlagGlyph = identity.FlagGlyph
    };

    public TextCatalog AddText(TextCatalog source) => OfficerComposition.ProjectText(source, Officers);

    public Dictionary<string, string> AddPortraits(IReadOnlyDictionary<string, string> source) =>
        OfficerComposition.ProjectPortraits(source, Officers);
}

public sealed class MissingOfficerDefinitionException(int id) : Exception($"当前游戏资料缺少武将 ID {id}。");
