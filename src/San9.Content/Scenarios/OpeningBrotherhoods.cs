using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Content.Scenarios;

/// <summary>Applies authored initial oaths and the built-in official-library oath.</summary>
public static class OpeningBrotherhoods
{
    // Content name keys of Liu Bei, Guan Yu and Zhang Fei in the official officer library used by the local catalog.
    private static readonly string[] PeachGarden = ["officer.621", "officer.95", "officer.416"];

    internal static OfficerInitialState[] Apply(ScenarioOfficerState[] authored, OfficerInitialState[] compiled)
    {
        var byId = compiled.Select((person, index) => (person.State.Id, index)).ToDictionary(p => p.Id, p => p.index);
        var explicitOaths = new HashSet<int>();
        for (int index = 0; index < authored.Length; index++)
        {
            if (authored[index].Spouses is { } spouses)
            {
                int personId = authored[index].Id;
                if (spouses.IsDefault || spouses.Distinct().Count() != spouses.Length ||
                    spouses.Any(peer => peer == personId || !byId.ContainsKey(peer)))
                    throw new InvalidDataException($"剧本武将 {personId} 的预置配偶无效。");
                foreach (int spouse in spouses) Link(compiled, index, byId[spouse], OfficerRelationKind.Spouse);
            }
            if (authored[index].SwornBrothers is not { } peers) continue;
            int id = authored[index].Id;
            explicitOaths.Add(id);
            if (peers.IsDefault || peers.Distinct().Count() != peers.Length ||
                peers.Any(peer => peer == id || !byId.ContainsKey(peer)))
                throw new InvalidDataException($"剧本武将 {id} 的预置义兄弟无效。");
            foreach (int peer in peers) Link(compiled, index, byId[peer]);
        }
        var defaults = PeachGarden.Select(key => Array.FindIndex(compiled, person => person.NameKey == key)).ToArray();
        if (defaults.Any(index => index < 0)) return compiled;
        for (int i = 0; i < defaults.Length; i++)
            for (int j = i + 1; j < defaults.Length; j++)
                if (!explicitOaths.Contains(compiled[defaults[i]].State.Id) &&
                    !explicitOaths.Contains(compiled[defaults[j]].State.Id))
                    Link(compiled, defaults[i], defaults[j]);
        return compiled;
    }

    private static void Link(OfficerInitialState[] compiled, int first, int second,
        OfficerRelationKind kind = OfficerRelationKind.SwornBrother)
    {
        var (a, b) = OfficerRelations.LinkBoth(compiled[first].State, kind, compiled[second].State);
        compiled[first] = compiled[first] with { State = a };
        compiled[second] = compiled[second] with { State = b };
    }

    // Dead participants remain in authored data; they do not occupy live brotherhood slots at game start.
    public static IEnumerable<OfficerState> CreateOfficers(ScenarioInitialState scenario)
    {
        var dead = scenario.Officers.Where(person => person.State.Status == OfficerStatus.Dead)
            .Select(person => person.State.Id).ToHashSet();
        foreach (var initial in scenario.Officers)
        {
            var person = initial.CreateState(scenario.Year);
            if (person.Relations is { } relations)
            {
                ImmutableArray<OfficerRelation> live = [.. relations.Where(relation =>
                    relation.Kind is not (OfficerRelationKind.SwornBrother or OfficerRelationKind.Spouse) ||
                    (!dead.Contains(person.Id) && !dead.Contains(relation.OtherId)))];
                person = person with { Relations = live };
            }
            yield return person;
        }
    }
}
