using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class OfficerPersonalizationTests
{
    private static CompanionSettings WithTrait(CompanionSettings settings, int officerId,
        OfficerPersonalization personalization, params OfficerTraitDefinition[] traits) => settings with
        {
            OfficerPersonalities = settings.OfficerPersonalities.SetItem(officerId, personalization),
            OfficerTraits = traits.ToImmutableDictionary(trait => trait.Id, StringComparer.Ordinal)
        };

    [Fact]
    public void ManualOverridesTraitsAndTraitsOverrideGlobal()
    {
        var trait = new OfficerTraitDefinition("feijiang", "飞将")
        {
            ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1600).Add(2, 1600),
            CategoryIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(1, -1).Add(2, -1),
            Flags = [OfficerTraitFlags.AlwaysLink],
            PowerMultiplier = 2
        };
        var traitsOnly = WithTrait(CompanionSettings.Default, 1,
            OfficerPersonalization.Default with { TraitIds = ["feijiang"] }, trait);
        Assert.Equal(1600, OfficerPersonalizationRules.ProficiencyCap(traitsOnly, 1, 1, 1000));
        Assert.Equal(1000, OfficerPersonalizationRules.ProficiencyCap(traitsOnly, 1, 0, 1000));
        Assert.Equal(8, OfficerPersonalizationRules.TacticInterval(traitsOnly, 1, 9000, 1, 9));
        Assert.Equal(9, OfficerPersonalizationRules.TacticInterval(traitsOnly, 1, 9000, 0, 9));
        Assert.True(OfficerPersonalizationRules.HasFlag(traitsOnly, 1, OfficerTraitFlags.AlwaysLink));
        Assert.False(OfficerPersonalizationRules.HasFlag(traitsOnly, 1, OfficerTraitFlags.ForceDouble));
        Assert.Equal(2, OfficerPersonalizationRules.PowerMultiplier(traitsOnly, 1));

        var caps = Enumerable.Repeat(0, 9).ToArray();
        caps[1] = 2000;
        var manual = traitsOnly with
        {
            TacticProficiencyCaps = ImmutableDictionary<int, ImmutableArray<int>>.Empty.Add(1, caps.ToImmutableArray()),
            OfficerPersonalities = traitsOnly.OfficerPersonalities.SetItem(1,
                OfficerPersonalization.Default with
                {
                    TraitIds = ["feijiang"],
                    TacticIntervals = ImmutableDictionary<int, int>.Empty.Add(9000, 0),
                    PowerMultiplier = 3,
                    ForceDouble = true
                })
        };
        Assert.Equal(2000, OfficerPersonalizationRules.ProficiencyCap(manual, 1, 1, 1000));
        Assert.Equal(0, OfficerPersonalizationRules.TacticInterval(manual, 1, 9000, 1, 9));
        Assert.Equal(3, OfficerPersonalizationRules.PowerMultiplier(manual, 1));
        Assert.True(OfficerPersonalizationRules.HasFlag(manual, 1, OfficerTraitFlags.ForceDouble));
        Assert.True(OfficerPersonalizationRules.HasFlag(manual, 1, OfficerTraitFlags.AlwaysLink));
    }

    [Fact]
    public void MultipleTraitsStackCapsByMaximumAndIntervalsBySum()
    {
        var first = new OfficerTraitDefinition("a", "甲")
        {
            ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1200),
            CategoryIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(1, -1)
        };
        var second = new OfficerTraitDefinition("b", "乙")
        {
            ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1600),
            CategoryIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(1, -1)
        };
        var settings = CompanionSettings.Default with
        {
            OfficerTraits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty.Add("a", first).Add("b", second),
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty.Add(1,
                OfficerPersonalization.Default with { TraitIds = ["a", "b"] })
        };
        Assert.Equal(1600, OfficerPersonalizationRules.ProficiencyCap(settings, 1, 1, 1000));
        Assert.Equal(7, OfficerPersonalizationRules.TacticInterval(settings, 1, 9000, 1, 9));
        Assert.Equal(0, OfficerPersonalizationRules.TacticInterval(settings, 1, 9000, 1, 1));
    }

    [Fact]
    public void AbilityGrowthMultiplierUsesLargestTraitAndLegacyBoostListWins()
    {
        var four = new OfficerTraitDefinition("a", "甲") { AbilityGrowthMultiplier = 4 };
        var ten = new OfficerTraitDefinition("b", "乙") { AbilityGrowthMultiplier = 10 };
        var settings = CompanionSettings.Default with
        {
            OfficerTraits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty.Add("a", four).Add("b", ten),
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty
                .Add(1, OfficerPersonalization.Default with { TraitIds = ["a"] })
                .Add(2, OfficerPersonalization.Default with { TraitIds = ["a", "b"] })
        };
        Assert.Equal(1, OfficerPersonalizationRules.AbilityGrowthMultiplier(settings, 3));
        Assert.Equal(4, OfficerPersonalizationRules.AbilityGrowthMultiplier(settings, 1));
        Assert.Equal(10, OfficerPersonalizationRules.AbilityGrowthMultiplier(settings, 2));

        var manual = settings with { GrowthBoostOfficerIds = [1], GrowthBoostMultiplier = 2 };
        Assert.Equal(2, OfficerPersonalizationRules.AbilityGrowthMultiplier(manual, 1));
    }

    [Fact]
    public void InvalidTraitDefinitionsAndPersonalizationsAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new OfficerTraitDefinition("bad", "坏") { Flags = ["unknown"] }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new OfficerTraitDefinition("bad", "坏") { PowerMultiplier = 11 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new OfficerTraitDefinition("bad", "坏") { AbilityGrowthMultiplier = 3 }.Validate());
        var mismatched = CompanionSettings.Default with
        {
            OfficerTraits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty
                .Add("key", new OfficerTraitDefinition("other", "名"))
        };
        Assert.Throws<ArgumentException>(mismatched.Validate);
        var badPersonalization = CompanionSettings.Default with
        {
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty.Add(1,
                OfficerPersonalization.Default with { PowerMultiplier = 0.5 })
        };
        Assert.Throws<ArgumentOutOfRangeException>(badPersonalization.Validate);
    }

    [Fact]
    public void BlockOpponentSpecialSuppressesBothSpecialStrikeKinds()
    {
        // Parry miss, damage roll; a zero roll would trigger FinishingStrike/DoubleStrike without suppression.
        var random = new Queue<ulong>([99, 0, 0, 0]);
        var result = DuelStrike.Resolve(new(80, 1, 100, 0), new(80, 1, 100, 0, BlocksOpponentSpecial: true), random.Dequeue);
        Assert.Equal(DuelStrikeKind.Normal, result.Kind);
        Assert.Equal(2, random.Count);
    }

    [Fact]
    public void MartialDamagePowerMultiplierScalesDamage()
    {
        var members = new[] { new MartialTacticMember(10, 0, 0, false) };
        var baseline = TacticMath.MartialDamage(members, false, 10, false, 50000);
        var boosted = TacticMath.MartialDamage(members, false, 10, false, 50000, powerMultiplier: 2);
        Assert.Equal(baseline.Calculated * 2, boosted.Calculated);
        Assert.Equal(baseline.Applied * 2, boosted.Applied);
    }

    [Fact]
    public void UnitStrategyPersonalizationKeepsFormationDefenseAndPrevention()
    {
        var rules = UnitStrategyTests.Rules();
        var world = UnitStrategyTests.World();
        var mission = new UnitStrategyMission(UnitStrategyKind.FalseReport, 5);
        var cheated = CompanionSettings.Default with
        {
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty.Add(11,
                OfficerPersonalization.Default with { FalseReport = true })
        };
        var state = world.BeginMutation(rules.Abilities, companion: cheated);
        Assert.Equal(100, UnitStrategies.Threshold(state, 11, mission, rules));

        var defensiveRules = UnitStrategyTests.Rules(defensive: true);
        var defensiveState = world.BeginMutation(defensiveRules.Abilities, companion: cheated);
        Assert.Equal(50, UnitStrategies.Threshold(defensiveState, 11, mission, defensiveRules));

        var protectedCompanion = CompanionSettings.Default with
        {
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty
                .Add(11, OfficerPersonalization.Default with { FalseReport = true })
                .Add(22, OfficerPersonalization.Default with { PreventFalseReport = true })
        };
        var protectedState = world.BeginMutation(rules.Abilities, companion: protectedCompanion);
        Assert.Equal(0, UnitStrategies.Threshold(protectedState, 11, mission, rules));

        var blockedState = world.BeginMutation(rules.Abilities, companion: cheated);
        blockedState.Replace(blockedState.Units[5] with { Condition = UnitCondition.HighSpirits });
        Assert.Equal(0, UnitStrategies.Threshold(blockedState, 11, new UnitStrategyMission(UnitStrategyKind.Disorder, 5), rules));
    }
}
