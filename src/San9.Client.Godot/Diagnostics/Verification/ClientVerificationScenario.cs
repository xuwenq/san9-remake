using San9.Content.Scenarios;

namespace San9.Client.Godot.Diagnostics;

internal static class ClientVerificationScenario
{
    public static ScenarioInitialState WithoutSwornRelations(ScenarioInitialState initial) => initial with
    {
        Officers = initial.Officers.Select(person => person.State.Relations is { } relations
            ? person with { State = person.State with
                { Relations = [.. relations.Where(relation => relation.Kind != San9.Core.Domain.OfficerRelationKind.SwornBrother)] } }
            : person).ToArray()
    };

    // In-memory fixture only; the imported package is never modified.
    public static ScenarioInitialState Create(ScenarioInitialState initial) => initial with
    {
        Settlements = initial.Settlements.Select(s => s.Id == 15
            ? s with { Commerce = 300, Cultivation = 150 } : s).ToArray()
    };

    // Keep the converted content and presentation rules. Put a hostile garrison by the
    // capital and make the rolls reliable so this check spends its time on battle playback.
    public static ScenarioInitialState NearbyKinshipBattle(ScenarioInitialState initial)
    {
        int force = initial.PlayerForceId ?? throw new ArgumentException("Select a player force for battle verification.");
        var ruler = initial.Forces.Single(candidate => candidate.Id == force).LeaderId;
        int homeId = initial.Officers.Single(person => person.State.Id == ruler).State.SettlementId
            ?? throw new ArgumentException("The ruler needs a deployment city.");
        var home = initial.Settlements.Single(place => place.Id == homeId);
        var occupied = initial.Officers.Select(person => person.State.SettlementId).ToHashSet();
        var gate = initial.Settlements.Where(place => place.Id != homeId && place.OwnerId == force &&
                !place.IsDormant && place.Soldiers > 0 && !occupied.Contains(place.Id))
            .MinBy(place => Math.Abs(place.X - home.X) + Math.Abs(place.Y - home.Y))
            ?? throw new ArgumentException("The verification scenario needs a nearby unoccupied friendly garrison.");
        int enemy = initial.Forces.First(candidate => !candidate.IsBarbarian && !candidate.IsDormant &&
            candidate.LeaderId is not null && candidate.Id != force).Id;
        var military = initial.Military ?? throw new ArgumentException("Missing military rules.");
        return initial with
        {
            Settlements = initial.Settlements.Select(place => place.Id == gate.Id
                ? place with { OwnerId = enemy, CorpsId = null, Soldiers = 12000, Morale = 70 }
                : place.Id == homeId ? place with { Soldiers = 30000, Morale = 100 } : place).ToArray(),
            Military = military with
            {
                LinkRules = military.LinkRules with { RelationshipsEnabled = true, KinshipBonus = 100 },
                Formations = [.. military.Formations.Select(formation => formation.Tactics is { } tactics
                    ? formation with { Tactics = tactics with { OpportunityChance = 100 } } : formation)]
            }
        };
    }
}
