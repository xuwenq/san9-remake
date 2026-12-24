using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Core.Tests;

public sealed class OfficerGrowthTests
{
    private static WorldMutation World(int ability = 99, ulong seed = 52, CompanionSettings? companion = null, OfficerGrowthRules? growth = null)
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 0) { LeaderId = 1 }],
            [new(1, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100)],
            [new(1, 1, 1, new(ability, ability, ability, ability), false) { Status = OfficerStatus.Ruler }], corps: [new San9.Core.Domain.CorpsState(1, 1, 1, new(1000, 1000)) { IsRoot = true }]);
        var mutation = world.BeginMutation(new OfficerAbilityRules(TreasureRulebook.Empty, new([]), growth), companion: companion);
        mutation.SetSimulation(mutation.Simulation with { RandomStreams = [new("growth", seed)] });
        return mutation;
    }

    [Fact]
    public void CompanionCapAppliesToDirectRewardsAndPreservesExistingExcess()
    {
        var settings = new CompanionSettings { OfficerAbilityCap = 125 };
        foreach (int before in new[] { 124, 130 })
        {
            var world = World(before, companion: settings);
            List<DomainEvent> events = [];
            OfficerAbilityGrowth.Increase(world, 1, OfficerAbility.War, int.MaxValue, events);
            Assert.Equal(before == 124 ? 125 : before, world.Officers[1].BaseAbilities.War);
            Assert.Equal(52UL, Assert.Single(world.Simulation.RandomStreams).State);
        }
    }

    [Theory]
    [InlineData(94, true, 95)]
    [InlineData(95, true, 95)]
    [InlineData(95, false, 96)]
    [InlineData(125, false, 125)]
    public void DynamicGrowthUsesBaseAbilityAndPlayerForceAndSkipsRandomAtConfiguredCap(int before, bool player, int expected)
    {
        ulong seed = TestSeeds.StateForRoll(1);
        var world = World(before, seed, new() { DynamicOfficerAbilityGrowth = true, OfficerAbilityCap = 125 });
        world.Replace(world.Officers[1] with { Injury = 14 });
        world.SetSimulation(world.Simulation with { Controls = [new("owner", 1, player ? ControllerKind.Player : ControllerKind.Automatic)] });
        List<DomainEvent> events = [];
        OfficerAbilityGrowth.TryIncrease(world, 1, OfficerAbility.War, "growth", events);
        Assert.Equal(expected, world.Officers[1].BaseAbilities.War);
        Assert.Equal(before == 125, Assert.Single(world.Simulation.RandomStreams).State == seed);
    }

    [Fact]
    public void GrantsIgnoreLearningOrderAndDoNotRepeatLearningEvents()
    {
        var world = World();
        List<DomainEvent> events = [];
        var original = world.Officers[1];
        foreach (int id in new[] { 30, 10, 20, 10 })
            OfficerTacticGrowth.Grant(world, 1, id, events);

        Assert.Equal(new[] { 10, 20, 30 }, world.Officers[1].LearnedTactics);
        Assert.Equal(new[] { 30, 10, 20 }, events.OfType<TacticLearnedEvent>().Select(e => e.TacticId));
        Assert.Empty(original.LearnedTactics);
    }

    [Theory]
    [InlineData(52UL, 99, 100)]
    [InlineData(56UL, 99, 99)]
    [InlineData(52UL, 100, 100)]
    [InlineData(56UL, 100, 100)]
    [InlineData(52UL, 120, 120)]
    public void OrdinaryAbilityGrowthUsesStrictThreePercentAndSkipsRandomAtCap(ulong seed, int before, int expected)
    {
        foreach (var ability in Enum.GetValues<OfficerAbility>())
        {
            var world = World(before, seed);
            List<DomainEvent> events = [];
            OfficerAbilityGrowth.TryIncrease(world, 1, ability, "growth", events);
            var random = new StableRandom(seed);
            Assert.Equal(seed == 52 ? 2UL : 3UL, random.NextUInt64() % 100);
            Assert.Equal(before >= 100 ? seed : random.State, Assert.Single(world.Simulation.RandomStreams).State);
            if (expected == before) Assert.Empty(events);
            else Assert.Equal(new OfficerAbilityGrownEvent(world.Clock, 1, ability.ToString().ToLowerInvariant(), before, expected) { Occurrence = new(1, 1, null) }, Assert.Single(events));
            var actual = world.Officers[1].BaseAbilities;
            Assert.Equal(ability == OfficerAbility.War ? expected : before, actual.War);
            Assert.Equal(ability == OfficerAbility.Intelligence ? expected : before, actual.Intelligence);
            Assert.Equal(ability == OfficerAbility.Politics ? expected : before, actual.Politics);
            Assert.Equal(ability == OfficerAbility.Leadership ? expected : before, actual.Leadership);
        }
    }

    [Theory]
    [InlineData(1, 11, 99)]
    [InlineData(4, 11, 100)]
    [InlineData(10, 29, 100)]
    public void TraitGrowthMultiplierScalesOrdinaryGrowthChance(int multiplier, int roll, int expected)
    {
        var settings = new CompanionSettings
        {
            OfficerTraits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty.Add("xueba",
                new OfficerTraitDefinition("xueba", "学霸") { AbilityGrowthMultiplier = multiplier }),
            OfficerPersonalities = ImmutableDictionary<int, OfficerPersonalization>.Empty.Add(1,
                OfficerPersonalization.Default with { TraitIds = ["xueba"] })
        };
        var world = World(99, TestSeeds.StateForRoll(roll), settings);
        List<DomainEvent> events = [];
        OfficerAbilityGrowth.TryIncrease(world, 1, OfficerAbility.War, "growth", events);
        Assert.Equal(expected, world.Officers[1].BaseAbilities.War);
        if (expected == 99) Assert.Empty(events);
        else Assert.IsType<OfficerAbilityGrownEvent>(Assert.Single(events));
    }

    [Fact]
    public void DirectRewardsSaturateWithoutRandomAndDoNotReduceAuthorDefinedAbilities()
    {
        var world = World(95);
        List<DomainEvent> events = [];
        OfficerAbilityGrowth.Increase(world, 1, OfficerAbility.War, int.MaxValue, events);
        OfficerAbilityGrowth.Increase(world, 1, OfficerAbility.War, 1, events);
        Assert.Equal(100, world.Officers[1].BaseAbilities.War);
        Assert.Single(events);
        Assert.Equal(52UL, Assert.Single(world.Simulation.RandomStreams).State);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(9)]
    public void InvalidProficiencyCategoriesHaveNoEffect(int category)
    {
        var world = World();
        List<DomainEvent> events = [];
        OfficerTacticGrowth.Increase(world, 1, category, 3, events);
        Assert.All(world.Officers[1].TacticProficiencies, value => Assert.Equal(0, value));
        Assert.Empty(events);
    }

    [Theory]
    [InlineData(600, 599, 600)]
    [InlineData(600, 1000, 1000)]
    [InlineData(1500, 999, 1002)]
    [InlineData(1500, 1499, 1500)]
    public void ProficiencyUsesContentCapForEveryCategoryAndPreservesExistingExcess(int cap, int before, int expected)
    {
        var world = World(growth: new(100) { TacticProficiencyCap = cap });
        world.Replace(world.Officers[1] with { TacticProficiencies = [before, before, before, before, before, before, before, before, before] });
        List<DomainEvent> events = [];
        for (int category = 0; category < 9; category++) OfficerTacticGrowth.Increase(world, 1, category, 3, events);
        Assert.All(world.Officers[1].TacticProficiencies, value => Assert.Equal(expected, value));
        Assert.Equal(before == expected ? 0 : 9, events.Count);
    }

    [Theory]
    [InlineData(false, 3, 3)]
    [InlineData(true, 3, 9)]
    [InlineData(true, int.MaxValue, 1000)]
    public void ProficiencyAppliesMasteryAndSaturatesWithoutOverflow(bool mastered, int amount, int expected)
    {
        var world = World();
        world.Replace(world.Officers[1] with { MasteredCategories = mastered ? [0] : [] });
        List<DomainEvent> events = [];
        OfficerTacticGrowth.Increase(world, 1, 0, amount, events);
        Assert.Equal(expected, world.Officers[1].TacticProficiencies[0]);
        Assert.Single(events);
        Assert.Equal(52UL, Assert.Single(world.Simulation.RandomStreams).State);
    }

    [Fact]
    public void BatchLearningCanonicalizesCallerOrderAndSkipsIneligibleMembersWithoutDrawing()
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 0)],
            [new(1, 1, 0, 100, 100, 0, 0, 0, 100, 0, 100)],
            [.. new[] { 10, 20, 30, 40 }.Select(id => new OfficerState(id, 1, 1, new(80, 80, 80, 80), false)
            {
                TacticProficiencies = [id == 20 ? 99 : 100, 0, 0, 0, 0, 0, 0, 0, 0],
                LearnedTactics = id == 30 ? [10001] : []
            })], corps: [new San9.Core.Domain.CorpsState(1, 1, null, new(1000, 1000)) { IsRoot = true }]).BeginMutation();
        world.SetSimulation(world.Simulation with { RandomStreams = [new("military-tactic-learning", 52)] });
        var tactic = new TacticRule(10001, 0, TacticEffect.Martial, 1, 1, 100, true, false, []);
        List<DomainEvent> events = [];
        var members = new[] { 40, 30, 20, 10 }.Select(id => world.Officers[id]).ToArray();

        // Rolls are 2, 88, 14: 10 learns first, 40 fails; 20 and 30 consume nothing.
        BattleLearning.Learn(world, members, tactic, events);

        Assert.Equal(10, Assert.IsType<TacticLearnedEvent>(Assert.Single(events)).OfficerId);
        Assert.Empty(world.Officers[40].LearnedTactics);
        Assert.Empty(world.Officers[20].LearnedTactics);
        var random = new StableRandom(52);
        random.NextUInt64();
        random.NextUInt64();
        Assert.Equal(random.State, Assert.Single(world.Simulation.RandomStreams).State);
        // Reusing the original snapshots must still use current eligibility for the next attempt.
        BattleLearning.Learn(world, members, tactic, events);
        Assert.Equal(new[] { 10, 40 }, events.OfType<TacticLearnedEvent>().Select(e => e.OfficerId));
    }

    [Theory]
    [InlineData(100, 65UL, true)]
    [InlineData(100, 270UL, false)]
    [InlineData(104, 270UL, false)]
    [InlineData(105, 270UL, true)]
    [InlineData(300, 182UL, true)]
    [InlineData(300, 18UL, false)]
    [InlineData(1000, 18UL, false)]
    public void OrdinaryLearningUsesStrictThirtyToSeventyPercentAndFivePointSteps(int proficiency, ulong seed, bool learns)
    {
        var world = World(seed: seed);
        world.Replace(world.Officers[1] with { TacticProficiencies = [proficiency, 0, 0, 0, 0, 0, 0, 0, 0] });
        var tactic = new TacticRule(10001, 0, TacticEffect.Martial, 1, 1, 100, true, false, []);
        List<DomainEvent> events = [];

        OfficerTacticGrowth.TryLearn(world, 1, tactic, "growth", events);

        Assert.Equal(learns, world.Officers[1].LearnedTactics.Contains(tactic.Id));
        Assert.Equal(learns ? 1 : 0, events.OfType<TacticLearnedEvent>().Count());
        var random = new StableRandom(seed);
        random.NextUInt64();
        Assert.Equal(random.State, Assert.Single(world.Simulation.RandomStreams).State);
    }

    [Fact]
    public void DirectTeachingBypassesOrdinaryGateAndIsIdempotent()
    {
        var world = World();
        var tactic = new TacticRule(10001, 0, TacticEffect.Martial, 1, 1, 500, true, false, []);
        List<DomainEvent> events = [];
        OfficerTacticGrowth.TryLearn(world, 1, tactic, "growth", events);
        Assert.Empty(events);
        OfficerTacticGrowth.Grant(world, 1, tactic, events);
        OfficerTacticGrowth.Grant(world, 1, tactic, events);
        OfficerTacticGrowth.TryLearn(world, 1, tactic, "growth", events);
        Assert.Equal(10001, Assert.Single(world.Officers[1].LearnedTactics));
        Assert.IsType<TacticLearnedEvent>(Assert.Single(events));
        Assert.Equal(52UL, Assert.Single(world.Simulation.RandomStreams).State);
    }
}
