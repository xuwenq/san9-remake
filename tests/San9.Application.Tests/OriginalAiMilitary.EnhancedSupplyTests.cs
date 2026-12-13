using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Theory]
    [InlineData(77000u, 250000u, 0u, 3000u)]
    [InlineData(77000u, 79500u, 500u, 2000u)]
    [InlineData(77000u, 78000u, 1000u, 0u)]
    [InlineData(80000u, 250000u, 0u, 0u)]
    public void EnhancedSupplyRespectsWoundedBedsAndAlreadyDispatchedTroops(
        uint soldiers, uint capacity, uint wounded, uint expected)
    {
        // Enemy approaches are directed. The front need not have a reciprocal route.
        var content = SplitTransportFixture() with { MilitaryCityConnections = [new(2, 1), new(3, 1)] };
        var h = new Harness(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with
                { Soldiers = soldiers, SoldierCapacity = capacity, Wounded = wounded } : s).ToArray()
        }, draw: _ => throw new InvalidOperationException("Unexpected supply draw"), enhanced: true);
        Assert.Equal(expected > 0 ? 1 : 0, h.Run(OriginalAiWork.Transport).Submitted);
        if (expected == 0)
        {
            Assert.Empty(h.Commands);
            return;
        }
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(1, command.DestinationId);
        Assert.Equal(expected, command.Soldiers);
        Assert.Equal(0, h.Run(OriginalAiWork.Transport).Submitted);
        Assert.Single(h.Commands);
    }

    [Theory]
    [InlineData(11000u, 70, true, 6000u)]
    [InlineData(9999u, 100, true, 0u)]
    [InlineData(11000u, 69, true, 0u)]
    [InlineData(11000u, 100, false, 0u)]
    public void EnhancedSupplyKeepsTheRulerAndRearGarrison(uint soldiers, int morale, bool escort, uint expected)
    {
        var h = new Harness(SplitTransportFixture(), w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = 6000 },
                3 => s with { Soldiers = soldiers, Morale = morale },
                _ => s
            }).ToArray(),
            Officers = w.Officers.Select(p => p.OwnerId != 1 ? p :
                p with { SettlementId = p.Id == 1 || p.Id == 2 && escort ? 3 : 1 }).ToArray()
        }, enhanced: true);
        Assert.Equal(expected > 0 ? 1 : 0, h.Run(OriginalAiWork.Transport).Submitted);
        if (expected == 0)
        {
            Assert.Empty(h.Commands);
            return;
        }
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(2, Assert.Single(command.OfficerIds));
        Assert.Equal(expected, command.Soldiers);
        Assert.Equal(5000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnhancedSupplyHonorsReceiverPermissionsAndTransportFormationCapacity(bool planned)
    {
        var c = SplitTransportFixture();
        var content = c with
        {
            Settlements = c.Settlements.Select(s => s.Id == 1 ? s with { CorpsId = 3, Soldiers = 30000 } : s).ToArray(),
            Officers = c.Officers.Select(p => p.State.Id switch
            {
                1 => p with { State = p.State with { SettlementId = 3 } },
                7 => p with { State = p.State with { Status = OfficerStatus.Governor } },
                _ => p
            }).ToArray(),
            Information = c.Information with { Corps = [.. c.Information.Corps, new(3, 1, 7, new(1000, 1000))] },
            Military = c.Military! with { Formations = c.Military.Formations.Select(f => f.Id == 500
                ? f with { SoldierCapacity = 3500 } : f).ToImmutableArray() }
        };
        var h = new Harness(content, enhanced: true);
        if (planned) h.Military.WithCampaignPlan(new(2, 1, 36500,
            new Dictionary<int, long> { [1] = 20000, [3] = 5000 }, new HashSet<int>()));
        h.Engine.ConfigureCompanion(new() { PlayerDelegatedCorpsOptions = new() { CrossCorpsTransport = false } });
        Assert.Equal(0, h.Run(OriginalAiWork.Transport).Attempts);
        h.Engine.ConfigureCompanion(new() { PlayerDelegatedCorpsOptions = new() { CrossCorpsTransport = true } });
        Assert.Equal(planned ? 2 : 1, h.Run(OriginalAiWork.Transport).Submitted);
        Assert.Equal(3500u, Assert.IsType<TransportUnitCommand>(h.Commands[0]).Soldiers);
        if (planned) Assert.Equal(3000u, Assert.IsType<TransportUnitCommand>(h.Commands[1]).Soldiers);
    }

    [Fact]
    public void EnhancedSupplyRecognizesAnIncomingArmyEvenAfterItsHomeIsUnstaffed()
    {
        var h = new Harness(SplitTransportFixture(), w => EnemyArmy(w with
        {
            Settlements = w.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = 35000 },
                3 => s with { Soldiers = 16000 },
                _ => s
            }).ToArray()
        }, target: 3), enhanced: true);
        Assert.Equal(1, h.Run(OriginalAiWork.Transport).Submitted);
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(1, command.SettlementId);
        Assert.Equal(3, command.DestinationId);
        Assert.Equal(4000u, command.Soldiers);
    }

    private static ScenarioInitialState FourCitySupplyFixture()
    {
        var c = SplitTransportFixture();
        return c with
        {
            Settlements = c.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = 68000 },
                3 => s with { Soldiers = 15000 },
                _ => s
            }).Append(c.Settlements[0] with { Id = 4, X = 5, Soldiers = 14000 }).ToArray(),
            Officers = c.Officers.Select(p => p.State.Id is 5 or 6 ? p with
                { State = p.State with { SettlementId = 4 } } : p).ToArray(),
            MilitaryCityConnections = [.. c.MilitaryCityConnections, new(4, 1)],
            CityConnections = [.. c.CityConnections, new(4, 1)],
            RegionCityIds = new(c.RegionCityIds) { [4] = 4 },
            RegionNameKeys = new(c.RegionNameKeys) { [4] = "rear.4" },
            Military = c.Military! with
            {
                Places = c.Military.Places.Add(new(4, new(27, 7), new(1, 1))),
                RegionIds = c.Military.RegionIds.Select((id, i) => i % 20 == 5 ? 4 : id).ToImmutableArray()
            }
        };
    }

    [Theory]
    [InlineData(false, false, 2000u)]
    [InlineData(false, true, 9000u)]
    [InlineData(true, false, 2000u)]
    [InlineData(true, true, 9000u)]
    public void EnhancedSupplySharesOnlyAcceptedDeliveriesAcrossRearCities(bool planned, bool rejectFirst, uint second)
    {
        var h = new Harness(FourCitySupplyFixture(), w => !planned ? w : w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = 23000 } : s).ToArray()
        }, rejectCommand: command =>
            rejectFirst && command is TransportUnitCommand { SettlementId: 3 }, enhanced: true);
        if (planned) h.Military.WithCampaignPlan(new(2, 1, 80000,
            new Dictionary<int, long> { [1] = 20000, [3] = 5000, [4] = 5000 }, new HashSet<int>()));
        var report = h.Run(OriginalAiWork.Transport);
        Assert.Equal(rejectFirst ? 1 : 2, report.Submitted);
        Assert.Equal(rejectFirst ? 1 : 0, report.Rejected);
        Assert.Collection(h.Commands,
            first => Assert.True(first is TransportUnitCommand { SettlementId: 3, DestinationId: 1, Soldiers: 10000 }),
            next =>
            {
                var command = Assert.IsType<TransportUnitCommand>(next);
                Assert.Equal(4, command.SettlementId);
                Assert.Equal(1, command.DestinationId);
                Assert.Equal(second, command.Soldiers);
            });
    }

    [Theory]
    [InlineData(0, 55000, 22000u, 3)]
    [InlineData(5000, 55000, 17000u, 2)]
    [InlineData(0, 45500, 15500u, 2)]
    public void CampaignSupplyStagesBeforeEnemyContactAndCountsEarlierConvoys(
        int reserve, int goal, uint sent, int convoys)
    {
        var content = SplitTransportFixture() with { MilitaryCityConnections = [new(3, 1)] };
        var h = new Harness(content, w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = 30000 },
                3 => s with { Soldiers = 22000 },
                _ => s
            }).ToArray()
        }, draw: _ => throw new InvalidOperationException("Unexpected supply draw"), enhanced: true);
        h.Military.WithCampaignPlan(new(2, 1, goal, new Dictionary<int, long> { [1] = 5000, [3] = reserve }, new HashSet<int>()));

        Assert.Equal(1, h.Run(OriginalAiWork.Transport, 1).Submitted);
        Assert.Equal(convoys - 1, h.Run(OriginalAiWork.Transport).Submitted);
        Assert.Equal(0, h.Run(OriginalAiWork.Transport).Attempts);
        var orders = h.Commands.OfType<TransportUnitCommand>().ToArray();
        Assert.Equal(convoys, orders.SelectMany(c => c.OfficerIds).Distinct().Count());
        Assert.All(orders, c => Assert.Equal(1, c.DestinationId));
        Assert.Equal((long)sent, orders.Sum(c => (long)c.Soldiers));
        Assert.Equal(22000u - sent, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
    }

    [Theory]
    [InlineData(12000u, false, 12000u)]
    [InlineData(32000u, false, 12000u)]
    [InlineData(62000u, false, 22000u)]
    [InlineData(32000u, true, 32000u)]
    public void CampaignSupplyOnlyDrawsSpareTroopsFromQuietFlanksAndLeavesACaretaker(
        uint soldiers, bool attacked, uint left)
    {
        var content = SplitTransportFixture() with { MilitaryCityConnections = [new(2, 3), new(3, 1)] };
        var h = new Harness(content, w =>
        {
            w = w with
            {
                Settlements = w.Settlements.Select(s => s.Id switch
                {
                    1 => s with { Soldiers = 30000 },
                    3 => s with { Soldiers = soldiers },
                    _ => s
                }).ToArray()
            };
            return attacked ? EnemyArmy(w, target: 3) : w;
        }, enhanced: true);
        h.Military.WithCampaignPlan(new(2, 1, 95000,
            new Dictionary<int, long> { [1] = 5000, [3] = 12000 }, new HashSet<int>()));
        h.Run(OriginalAiWork.Transport);
        Assert.Equal(left, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
        Assert.Contains(h.Engine.Snapshot.Officers, p => p.OwnerId == 1 && p.SettlementId == 3 && p.UnitId is null);
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 1)]
    public void CampaignSupplyPrefersRallyOverNearerFrontUnlessReliefIsUrgent(bool attacked, int expected)
    {
        var h = new Harness(FourCitySupplyFixture(), w =>
        {
            w = w with { Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 16000 } : s).ToArray() };
            return attacked ? EnemyArmy(w, target: 1) : w;
        }, enhanced: true);
        h.Military.WithCampaignPlan(new(2, 4, 30000,
            new Dictionary<int, long> { [1] = 17000, [3] = 5000, [4] = 5000 }, new HashSet<int>()));
        Assert.Equal(1, h.Run(OriginalAiWork.Transport, 1).Submitted);
        var order = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, order.SettlementId);
        Assert.Equal(expected, order.DestinationId);
    }
}
