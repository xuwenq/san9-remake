using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public enum UnitPurpose { Combat, Construction, Transport }

/// <summary>Content-owned formations for a unit whose purpose does not permit formation selection.</summary>
public sealed record FixedUnitFormations(int LandFormationId, [property: JsonRequired] int? NavalFormationId);

public sealed partial class MilitaryRulebook
{
    public FixedUnitFormations? ConstructionFormations { get; }
    public FixedUnitFormations? TransportFormations { get; }

    // The fixed land formation persists through movement, return and idle orders. No second mutable purpose state is needed.
    public UnitPurpose Purpose(int formationId) => formationId == ConstructionFormations?.LandFormationId
        ? UnitPurpose.Construction : formationId == TransportFormations?.LandFormationId ? UnitPurpose.Transport : UnitPurpose.Combat;

    public bool IsFixedFormation(int id) => ConstructionFormations is { } construction &&
        (id == construction.LandFormationId || id == construction.NavalFormationId) || TransportFormations is { } transport &&
        (id == transport.LandFormationId || id == transport.NavalFormationId);

    public bool CanSelectFormation(ForceState force, int id) => CanSelectFormation(force, id, false);

    public bool CanSelectFormation(ForceState force, int id, bool playerForeignFormations) => !IsFixedFormation(id) &&
        Formations.TryGetValue(id, out var formation) &&
        (formation.IsCandidateFor(force) || playerForeignFormations && ForeignFormationIds.Contains(formation.Id));

    /// <summary>蛮族/异族专属阵型，与剧本以 Barbarian 条件授予蛮族势力的阵型一致（倭/乌丸/羌/山越/南蛮/异船）。
    /// 伴侣「启用玩家蛮族阵型」开启时玩家势力可选择它们。</summary>
    public static readonly ImmutableHashSet<int> ForeignFormationIds = [15, 16, 17, 18, 19, 26];

    public bool ValidUnitFormations(int formationId, int? navalFormationId)
    {
        if (!ValidFormationPair(formationId, navalFormationId)) return false;
        var fixedPair = Purpose(formationId) switch
        {
            UnitPurpose.Construction => ConstructionFormations,
            UnitPurpose.Transport => TransportFormations,
            _ => null
        };
        return fixedPair is not null ? navalFormationId == fixedPair.NavalFormationId :
            !IsFixedFormation(formationId) && (navalFormationId is not int naval || !IsFixedFormation(naval));
    }

    public bool AllowsOrder(int formationId, MilitaryOrder? order) => order is null || order.Kind switch
    {
        MilitaryOrderKind.Transport => Purpose(formationId) == UnitPurpose.Transport,
        MilitaryOrderKind.Construct => Purpose(formationId) == UnitPurpose.Construction,
        MilitaryOrderKind.AttackUnit or MilitaryOrderKind.AttackSettlement => Purpose(formationId) == UnitPurpose.Combat,
        _ => true
    };

    private void ValidateFixedFormations()
    {
        var identities = new HashSet<int>();
        foreach (var pair in new[] { ConstructionFormations, TransportFormations })
        {
            if (pair is null) continue;
            if (!Formations.TryGetValue(pair.LandFormationId, out var land) || land.TravelMode != TravelMode.Land ||
                !ValidFormationPair(pair.LandFormationId, pair.NavalFormationId) || !identities.Add(pair.LandFormationId) ||
                pair.NavalFormationId is int naval && !identities.Add(naval))
                throw new ArgumentException("Invalid fixed unit formations.");
        }
        if (BasicNavalFormationId is int basic && IsFixedFormation(basic))
            throw new ArgumentException("Default combat vessel cannot be a fixed-purpose formation.");
        if (DefaultDeploymentFormationId is int preferred && (IsFixedFormation(preferred) || preferred == UnformedFormationId))
            throw new ArgumentException("Default deployment formation must be a combat formation.");
    }
}
