using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public sealed record FacilityAttackModifier(bool UsesRockfallPower, int RangeBonus);
public sealed record FacilityAttackProfile(OrdinaryAttack? Attack, bool UsesRockfallPower);

public enum TacticTargetTerrain { Any, Land, Water }

public enum TacticEffect
{
    Martial, FormationTechnology, Construction, StoneFormation, CounterConfusion, CounterTrap,
    Confusion, TrapSelection, Trap, Defection, Illusion, Taunt, Inspire, Heal, Sorcery, FacilityAttack
}

public sealed record TacticRule(int Id, int? Category, TacticEffect Effect, int Power, int MinimumInterval,
    int TrainingRequirement, bool Selectable, bool AffectsFacilities, ImmutableArray<int> CompatibleFormations)
{
    [JsonIgnore] public bool IsOfficerTactic => Category is not null &&
        (Selectable || Effect is TacticEffect.FormationTechnology or TacticEffect.Construction or TacticEffect.StoneFormation);

    [JsonRequired] public int EffectRadius { get; init; }
    [JsonRequired] public bool CanRescuePrisoners { get; init; }
    [JsonRequired] public int? SnipingProficiencyCategory { get; init; }
    [JsonRequired] public int? ContactRange { get; init; }
    [JsonRequired] public TacticTargetTerrain TargetTerrain { get; init; }
    [JsonRequired] public FacilityAttackModifier? FacilityAttack { get; init; }
    /// <summary>Highest training tier in every officer tactic family, including ties.</summary>
    public static ImmutableHashSet<int> HighestTrainingTier(IEnumerable<TacticRule> tactics) =>
        tactics.Where(tactic => tactic.IsOfficerTactic)
            .GroupBy(tactic => tactic.Category)
            .Where(group => group.Select(tactic => tactic.TrainingRequirement).Distinct().Skip(1).Any())
            .SelectMany(group =>
            {
                int highest = group.Max(tactic => tactic.TrainingRequirement);
                return group.Where(tactic => tactic.TrainingRequirement == highest);
            }).Select(tactic => tactic.Id).ToImmutableHashSet();

    internal void Validate(IReadOnlyDictionary<int, FormationRule> formations)
    {
        if (SnipingProficiencyCategory is < 0 or > 8 || SnipingProficiencyCategory is not null && Effect != TacticEffect.Martial)
            throw new ArgumentException("Invalid sniping proficiency category.");
        if (!Enum.IsDefined(TargetTerrain) || TargetTerrain != TacticTargetTerrain.Any && (Effect != TacticEffect.Martial || AffectsFacilities))
            throw new ArgumentException("Terrain restrictions require a martial unit target and a valid terrain setting.");
        if (Id < 0 || EffectRadius < 0 || CanRescuePrisoners && Effect != TacticEffect.Martial || ContactRange is <= 0 || ContactRange is not null && Effect != TacticEffect.Martial || Category is < 0 or > 8 || !Enum.IsDefined(Effect) || Power < 0 || MinimumInterval < 0 ||
            TrainingRequirement < 0 || CompatibleFormations.IsDefault ||
            CompatibleFormations.Distinct().Count() != CompatibleFormations.Length ||
            CompatibleFormations.Any(id => !formations.ContainsKey(id)) ||
            (Effect == TacticEffect.FacilityAttack) != (Category is null) ||
            (Effect == TacticEffect.FacilityAttack) != (FacilityAttack is not null) || FacilityAttack is { RangeBonus: < 0 } ||
            Selectable && Effect is not (TacticEffect.Martial or TacticEffect.Confusion or TacticEffect.TrapSelection or
                TacticEffect.Defection or TacticEffect.Illusion or TacticEffect.Taunt or TacticEffect.Inspire or TacticEffect.Heal or TacticEffect.Sorcery or
                TacticEffect.CounterConfusion or TacticEffect.CounterTrap))
            throw new ArgumentException("Invalid tactic definition.");
        int? denominator = Effect switch
        {
            TacticEffect.Taunt => 10, TacticEffect.Defection => 30,
            TacticEffect.Illusion or TacticEffect.Sorcery => 33,
            TacticEffect.Trap or TacticEffect.Heal => 20, TacticEffect.Inspire => 15, _ => null
        };
        if (denominator is int maximum && Power >= maximum)
            throw new ArgumentException("Tactic power produces an undefined effect divisor.");
    }
}
