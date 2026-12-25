using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Core.Tests;

public sealed class RulerShockTests
{
    private static (WorldMutation World, List<DomainEvent> Events) Fixture()
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new(1, 100) { LeaderId = 11 }, new(2, 100) { LeaderId = 21 }],
            [
                new SettlementState(1, 1, 10000, 500, 500, 80, 200, 500, 500, 500, 500),
                new SettlementState(2, 2, 10000, 500, 500, 80, 200, 500, 500, 500, 500),
                new SettlementState(3, 1, 1000, 500, 500, 60, 100, 0, 0, 0, 0)
            ],
            [
                new OfficerState(11, 1, 1, new(70, 70, 70, 70), false) { Status = OfficerStatus.Ruler },
                new OfficerState(12, 1, null, new(70, 70, 70, 96), false) { UnitId = 10 },
                new OfficerState(13, 1, null, new(70, 70, 70, 90), false) { UnitId = 11 },
                new OfficerState(14, 1, null, new(70, 70, 70, 80), false) { UnitId = 12 },
                new OfficerState(15, 1, null, new(70, 70, 70, 80), false) { UnitId = 13 },
                new OfficerState(16, 1, null, new(70, 70, 70, 80), false) { UnitId = 13, LearnedTactics = [22] },
                new OfficerState(17, 1, null, new(70, 70, 70, 80), false) { UnitId = 14 },
                new OfficerState(18, 1, null, new(70, 70, 70, 95), false) { UnitId = 15 },
                new OfficerState(21, 2, 2, new(70, 70, 70, 70), false) { Status = OfficerStatus.Ruler },
                new OfficerState(22, 2, null, new(70, 70, 70, 80), false) { UnitId = 16 }
            ],
            units:
            [
                new UnitState(10, 1, new(2, 2), 1000)
                {
                    CommanderId = 12, FormationId = 100, Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank> { [12] = BattleRank.Front })
                },
                new UnitState(11, 1, new(2, 2), 1000)
                {
                    CommanderId = 13, FormationId = 100, Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank> { [13] = BattleRank.Front })
                },
                new UnitState(12, 1, new(2, 2), 1000)
                {
                    CommanderId = 14, FormationId = 100, Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank> { [14] = BattleRank.Front })
                },
                new UnitState(13, 1, new(2, 2), 1000)
                {
                    CommanderId = 15, FormationId = 100, Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank>
                    {
                        [15] = BattleRank.Front, [16] = BattleRank.Middle
                    })
                },
                new UnitState(14, 1, new(2, 2), 1000)
                {
                    Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank> { [17] = BattleRank.Front })
                },
                new UnitState(15, 1, new(2, 2), 1000)
                {
                    CommanderId = 18, FormationId = 100, Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank> { [18] = BattleRank.Front })
                },
                new UnitState(16, 2, new(2, 2), 1000)
                {
                    CommanderId = 22, FormationId = 100, Morale = 100, MemberPositions = FormationTestData.Members(new Dictionary<int, BattleRank> { [22] = BattleRank.Front })
                }
            ],
            corps:
            [
                new CorpsState(1, 1, 11, new(10000, 10000)) { IsRoot = true },
                new CorpsState(2, 2, 21, new(10000, 10000)) { IsRoot = true }
            ]);
        var mutation = world.BeginMutation();
        return (mutation, []);
    }

    [Fact]
    public void CapturingRulerShocksOwnSettlementsAndUnitsWithLeadershipAndInstructionExemptions()
    {
        var (world, events) = Fixture();

        PersonnelTransitions.Capture(world, 11, 2, null, PersonnelRulebook.Empty, events);

        Assert.Equal(195, world.Settlements[1].PublicOrder);
        Assert.Equal(70, world.Settlements[1].Morale);
        Assert.Equal(9500u, world.Settlements[1].Soldiers);
        Assert.Equal(95, world.Settlements[3].PublicOrder);
        Assert.Equal(950u, world.Settlements[3].Soldiers);
        Assert.Equal(200, world.Settlements[2].PublicOrder);
        Assert.Equal(10000u, world.Settlements[2].Soldiers);

        Assert.Equal(90, world.Units[10].Morale);
        Assert.Equal(950u, world.Units[10].Soldiers);
        Assert.Equal(UnitCondition.Normal, world.Units[10].Condition); // commander leadership 96
        Assert.Equal(UnitCondition.Confused, world.Units[11].Condition); // 90 -> 2 days
        Assert.Equal(2, world.Units[11].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Confused, world.Units[12].Condition); // 80 -> 4 days
        Assert.Equal(4, world.Units[12].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Normal, world.Units[13].Condition); // learned instruction 22
        Assert.Equal(UnitCondition.Normal, world.Units[15].Condition); // commander leadership 95
        Assert.Equal(UnitCondition.Confused, world.Units[14].Condition); // no commander -> 4 days
        Assert.Equal(4, world.Units[14].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Normal, world.Units[16].Condition); // other force untouched
        Assert.Equal(1000u, world.Units[16].Soldiers);
    }

    [Fact]
    public void KillingRulerUsesStrongerShockAndSkipsNaturalDeath()
    {
        var (world, events) = Fixture();

        Assert.True(OfficerDeath.Remove(world, 11, OfficerDeathCause.Execution, PersonnelRulebook.Empty, events, false, out _));

        Assert.Equal(190, world.Settlements[1].PublicOrder);
        Assert.Equal(65, world.Settlements[1].Morale);
        Assert.Equal(9000u, world.Settlements[1].Soldiers);
        Assert.Equal(UnitCondition.Confused, world.Units[11].Condition); // 90 -> 3 days
        Assert.Equal(3, world.Units[11].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Confused, world.Units[12].Condition); // 80 -> 6 days
        Assert.Equal(6, world.Units[12].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Normal, world.Units[10].Condition);
        Assert.Equal(UnitCondition.Normal, world.Units[13].Condition);
        Assert.Equal(UnitCondition.Normal, world.Units[15].Condition);
        Assert.Equal(UnitCondition.Normal, world.Units[16].Condition);

        var (naturalWorld, naturalEvents) = Fixture();
        Assert.True(OfficerDeath.Remove(naturalWorld, 11, OfficerDeathCause.Natural, PersonnelRulebook.Empty,
            naturalEvents, false, out _));
        Assert.Equal(200, naturalWorld.Settlements[1].PublicOrder);
        Assert.Equal(10000u, naturalWorld.Settlements[1].Soldiers);
        Assert.Equal(UnitCondition.Normal, naturalWorld.Units[11].Condition);
    }

    [Fact]
    public void ExecutingCapturedRulerDoesNotStackTheCaptureAndKillShocks()
    {
        var (world, events) = Fixture();

        PersonnelTransitions.Capture(world, 11, 2, null, PersonnelRulebook.Empty, events);
        Assert.True(OfficerDeath.Remove(world, 11, OfficerDeathCause.Execution, PersonnelRulebook.Empty, events, false, out _));

        // Total equals one kill shock: order -10, morale -15, soldiers -10%, confusion 3/6 days.
        Assert.Equal(190, world.Settlements[1].PublicOrder);
        Assert.Equal(65, world.Settlements[1].Morale);
        Assert.Equal(9025u, world.Settlements[1].Soldiers);
        Assert.Equal(85, world.Units[11].Morale);
        Assert.Equal(903u, world.Units[11].Soldiers);
        Assert.Equal(UnitCondition.Confused, world.Units[11].Condition);
        Assert.Equal(3, world.Units[11].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Confused, world.Units[12].Condition);
        Assert.Equal(6, world.Units[12].ConditionDaysRemaining);
        Assert.Equal(UnitCondition.Normal, world.Units[10].Condition);
        Assert.Equal(UnitCondition.Normal, world.Units[13].Condition);
    }
}
