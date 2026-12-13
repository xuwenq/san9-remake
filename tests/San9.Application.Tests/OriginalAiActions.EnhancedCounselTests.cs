using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiActionsTests
{
    private static WorldSnapshot CounselSeat(WorldSnapshot world, ControllerKind kind, AiKind ai) => world with
    {
        Simulation = world.Simulation with
        {
            Controls = world.Simulation.Controls.Select(c => c.ForceId == 1
                ? c with { Kind = kind, AiKind = ai } : c).ToImmutableArray()
        }
    };

    [Theory]
    [InlineData(ControllerKind.Automatic, AiKind.Enhanced, 50, 21)]
    [InlineData(ControllerKind.Automatic, AiKind.Enhanced, 115, 20)]
    [InlineData(ControllerKind.Automatic, AiKind.Original, 50, 20)]
    [InlineData(ControllerKind.Player, AiKind.Enhanced, 50, 20)]
    public void EnhancedCounselWeighsRealFeasibilityAndTroopsAtRisk(
        ControllerKind kind, AiKind ai, int intelligence, int first)
    {
        var content = Fixture();
        var officer = Person(19, 2, null, intelligence);
        var wave = content.Units.Single(u => u.Id == 20) with
        {
            Id = 21, CommanderId = 19, Position = new(25, 7), Soldiers = 18000,
            MemberPositions = San9.Tests.FormationTestData.Members(
                ImmutableDictionary<int, BattleRank>.Empty.Add(19, BattleRank.Middle))
        };
        content = content with
        {
            Units = [.. content.Units, wave],
            Officers = [.. content.Officers, officer with { State = officer.State with { UnitId = wave.Id } }]
        };
        var h = new Harness(content, w => CounselSeat(w, kind, ai),
            draw: _ => throw new InvalidOperationException("Unexpected counsel draw"));
        Assert.Equal(1, h.Run(OriginalAiWork.FalseReport).Submitted);
        var mission = Assert.Single(h.Engine.Snapshot.Simulation.Tasks).Journey!.UnitStrategy!;
        Assert.Equal(UnitStrategyKind.FalseReport, mission.Strategy);
        Assert.Equal(first, mission.TargetUnitId);
        if (first != wave.Id) return;
        Assert.Equal(1, h.Run(OriginalAiWork.FalseReport, 3).Submitted);
        Assert.Equal(new[] { 21, 20 }, h.Commands.Cast<UnitStrategyCommand>().Select(c => c.TargetUnitId));
    }

    private static bool Join(Harness h, AllianceParticipationPrompt prompt, MilitaryCityNetwork cities)
    {
        var seat = h.Engine.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1);
        var response = new ResponseRequest("alliance-participation", seat)
            { Prompt = new ResponsePrompt<AllianceParticipationPrompt>(prompt) };
        var command = Assert.IsType<AllianceParticipationCommand>(AutomaticResponseRunner.Choose(h.Engine, response, cities));
        Assert.Equal(seat.ForceId, command.IssuerId);
        Assert.Equal(prompt.Proposal.TargetForceId, command.TargetForceId);
        return command.Join;
    }

    [Theory]
    [InlineData(AiKind.Enhanced, null, true, 50000u, false)]
    [InlineData(AiKind.Enhanced, true, true, 50000u, false)]
    [InlineData(AiKind.Enhanced, false, true, 50000u, true)]
    [InlineData(AiKind.Enhanced, true, false, 50000u, true)]
    [InlineData(AiKind.Enhanced, true, true, 32000u, true)]
    [InlineData(AiKind.Original, true, true, 50000u, true)]
    public void EnhancedCounselOnlyProtectsAReachableOpportunityThatMembershipWouldClose(
        AiKind ai, bool? otherJoining, bool outbound, uint soldiers, bool expected)
    {
        var h = new Harness(change: w => CounselSeat(w, ControllerKind.Automatic, ai) with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers } : s).ToArray()
        });
        var prompt = new AllianceParticipationPrompt(new(3, [1, 2], [new(1, null), new(2, otherJoining)]), []);
        var cities = new MilitaryCityNetwork([outbound ? new CityConnection(1, 2) : new CityConnection(2, 1)]);
        Assert.Equal(expected, Join(h, prompt, cities));
    }

    [Theory]
    [InlineData(8000u, true, true, true)]
    [InlineData(8000u, false, true, false)]
    [InlineData(100000u, true, true, false)]
    [InlineData(100000u, true, false, true)]
    public void EnhancedCounselPrioritizesAnExposedCityOverPreservingAnOffensiveOrder(
        uint soldiers, bool visible, bool recall, bool expected)
    {
        var h = new Harness(change: w =>
        {
            var current = CounselSeat(w, ControllerKind.Automatic, AiKind.Enhanced);
            return current with
            {
                Simulation = current.Simulation with { OtherForceOrdersVisible = visible },
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = soldiers } : s).ToArray(),
                Units = [.. w.Units.Select(u => u.Id == 10
                    ? u with { Order = new(MilitaryOrderKind.AttackSettlement, null, 3) } : u)]
            };
        });
        var prompt = new AllianceParticipationPrompt(new(2, [1, 3], [new(1, null), new(3, true)]),
            [new(10, 1, true, recall)]);
        Assert.Equal(expected, Join(h, prompt, MilitaryCityNetwork.Empty));
    }
}
