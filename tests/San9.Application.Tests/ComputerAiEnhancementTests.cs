using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using San9.Application.AI;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using Veteran = San9.Application.AI.Mushu;

namespace San9.Application.Tests;

public sealed class ComputerAiEnhancementTests
{
    [Theory]
    [InlineData(90, false)]
    [InlineData(50, true)]
    public void GroupAttackPrioritizesPlayerOnlyWhenRelationIsHostile(int relation, bool attacksPlayer)
    {
        var basis = G01ScenarioTests.Fixture();
        var content = basis with
        {
            Information = basis.Information with { Relations = [new(1, 2, relation)] },
            CityConnections = [new(1, 2), new(2, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2" }
        };
        var session = GameSession.Start(content, 190, playerForceIds: [2]);
        var world = session.Snapshot;
        var enabled = CompanionSettings.Default with { ComputerGroupAttack = true };
        Assert.Equal(attacksPlayer, OriginalAiStrategy.IsOpponent(world, 1, 2, enabled));
        var state = session.OriginalAi.Restore(world, content);
        var geography = new OriginalAiGeography(content, null, world);
        var result = OriginalAiStrategy.PrepareCorps(world, world.Corps.Single(c => c.Id == 1), state, geography,
            new OriginalAiRandom(_ => 0), enabled);
        if (attacksPlayer)
        {
            Assert.Equal(OriginalAiMode.TargetForce, result.Mode);
            Assert.Equal(2, result.TargetForceId);
        }
        else
        {
            Assert.NotEqual(OriginalAiMode.TargetForce, result.Mode);
        }
    }

    [Fact]
    public void CompanionAiOptionsRoundTripAndOldLogsWithoutThemStillLoad()
    {
        var settings = CompanionSettings.Default with
        {
            ComputerGroupAttack = true, ComputerAggressiveAttacks = true, ComputerUnlimitedSortie = true,
            ComputerRelayRelief = true, ComputerFrontierFocusPlayer = true, ComputerSearchTreasures = true,
            ComputerAggressiveRecruit = true, ComputerAttackNoOpeningWait = true
        };
        var json = JsonSerializer.Serialize(settings, StrictJson.Options);
        var node = JsonNode.Parse(json)!.AsObject();
        foreach (string name in new[] { "computerGroupAttack", "computerAggressiveAttacks", "computerUnlimitedSortie",
            "computerRelayRelief", "computerFrontierFocusPlayer", "computerSearchTreasures",
            "computerAggressiveRecruit", "computerAttackNoOpeningWait" })
            Assert.True(node.Remove(name));
        var old = StrictJson.Deserialize<CompanionSettings>(Encoding.UTF8.GetBytes(node.ToJsonString()));
        Assert.False(old.ComputerGroupAttack);
        Assert.False(old.ComputerAggressiveAttacks);
        Assert.False(old.ComputerUnlimitedSortie);
        Assert.False(old.ComputerRelayRelief);
        Assert.False(old.ComputerFrontierFocusPlayer);
        Assert.False(old.ComputerSearchTreasures);
        Assert.False(old.ComputerAggressiveRecruit);
        Assert.False(old.ComputerAttackNoOpeningWait);
        var roundTrip = StrictJson.Deserialize<CompanionSettings>(Encoding.UTF8.GetBytes(json));
        Assert.True(roundTrip.ComputerGroupAttack);
        Assert.True(roundTrip.ComputerSearchTreasures);
    }

    [Theory]
    [InlineData(90, false)]
    [InlineData(50, true)]
    public void VeteranAiGroupAttackAlsoRespectsRelationAndPrioritizesHostilePlayer(int relation, bool attacksPlayer)
    {
        var basis = G01ScenarioTests.Fixture();
        var content = basis with
        {
            Information = basis.Information with { Relations = [new(1, 2, relation)] },
            CityConnections = [new(1, 2), new(2, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2" }
        };
        var session = GameSession.Start(content, 190, playerForceIds: [2]);
        var world = session.Snapshot;
        var enabled = CompanionSettings.Default with { ComputerGroupAttack = true };
        var state = Veteran.MushuAiState.Create(content);
        var geography = new Veteran.OriginalAiGeography(content, null, world);
        var result = Veteran.OriginalAiStrategy.PrepareCorps(world, world.Corps.Single(c => c.Id == 1), state, geography,
            new Veteran.OriginalAiRandom(_ => 0), enabled);
        if (attacksPlayer)
        {
            Assert.Equal(OriginalAiMode.TargetForce, result.Mode);
            Assert.Equal(2, result.TargetForceId);
        }
        else
        {
            Assert.NotEqual(OriginalAiMode.TargetForce, result.Mode);
        }
    }

    [Fact]
    public void AggressiveRecruitDropsTheMoraleAndLowGarrisonRequirement()
    {
        var observation = new DomesticSettlementObservation(1, 1, 100000, 100000, 16000, 50, 1000, 1000, 1000, [1])
        {
            DraftPopulation = 9000, SoldierCapacity = 500000
        };
        var site = new OriginalDomesticSite(observation, true, false, false);
        var input = new OriginalDomesticInputs(1, 100000, 100000, 0, 0, true, [site],
            ImmutableDictionary<int, OfficerAbilities>.Empty.Add(1, new(100, 100, 100, 100))) { RationDays = 30 };

        var normal = new List<DevelopmentCommand>();
        var normalResult = OriginalDomesticWork.Run(DomesticActivity.Recruit, 5, () => input, () => 0, command =>
        {
            normal.Add(command);
            return true;
        });
        Assert.Equal(0, normalResult.Steps.Count(s => s.Outcome == OriginalDomesticAttempt.Submitted));
        Assert.Empty(normal);

        var aggressive = new List<DevelopmentCommand>();
        var aggressiveResult = OriginalDomesticWork.Run(DomesticActivity.Recruit, 5, () => input, () => 0, command =>
        {
            aggressive.Add(command);
            return true;
        }, aggressiveRecruit: true);
        Assert.Equal(1, aggressiveResult.Steps.Count(s => s.Outcome == OriginalDomesticAttempt.Submitted));
        Assert.Equal(DomesticActivity.Recruit, Assert.Single(aggressive).Activity);
    }
}
