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
}
