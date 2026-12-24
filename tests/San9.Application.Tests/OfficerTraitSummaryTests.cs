using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed class OfficerTraitSummaryTests
{
    [Fact]
    public void TraitSummaryGroupsCapsAndComputesEffectiveIntervals()
    {
        var tactics = new List<CompanionTacticChoice>
        {
            new(0, "奋战", 1, 9),
            new(1, "突破", 1, 9),
            new(2, "骑射", 2, 9)
        };
        var trait = new OfficerTraitDefinition("feijiang", "飞将")
        {
            ProficiencyCaps = ImmutableDictionary<int, int>.Empty.Add(1, 1600).Add(2, 1600),
            CategoryIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(1, -1).Add(2, -1)
        };
        Assert.Equal("飞将：骑兵、弓骑熟练度上限【1600】，兵法发动间隔【8】天",
            OfficerTraitSummary.Describe(trait, tactics));
    }

    [Fact]
    public void TraitSummaryShowsAbilityGrowthMultiplier()
    {
        var trait = new OfficerTraitDefinition("xueshen", "学神")
        {
            ProficiencyCaps = Enumerable.Range(0, 9).ToImmutableDictionary(category => category, _ => 2000),
            AbilityGrowthMultiplier = 4
        };
        string description = OfficerTraitSummary.Describe(trait, []);
        Assert.Contains("熟练度上限【2000】", description);
        Assert.EndsWith("，能力成长×4", description);
    }

    [Fact]
    public void TraitSummaryShowsPerTacticIntervalReductions()
    {
        var tactics = new List<CompanionTacticChoice>
        {
            new(23, "混乱", 7, 6),
            new(26, "幻术", 7, 15),
            new(28, "鼓舞", 8, 6)
        };
        var trait = new OfficerTraitDefinition("shensuan", "神算")
        {
            TacticIntervalDeltas = ImmutableDictionary<int, int>.Empty.Add(23, -1).Add(26, -2)
        };
        Assert.Equal("神算：混乱发动间隔【5】天，幻术发动间隔【13】天",
            OfficerTraitSummary.Describe(trait, tactics));
    }
}
