using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Theory]
    [InlineData(1, false, 2, 0)]
    [InlineData(10, false, 2, 1)]
    [InlineData(1, true, 2, 1)]
    [InlineData(1, false, 3, 1)]
    public void EnhancedSortieKeepsTheRallyArmyOffLongSideTrips(int speed, bool onFront, int objective, int expected)
    {
        var basis = Fixture();
        var military = basis.Military!;
        var content = basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { X = 85, Kind = SettlementKind.Facility },
                basis.Settlements[1] with { Id = 3, X = 95, Soldiers = 50000 }],
            RegionCityIds = new() { [1] = 1, [2] = onFront ? 3 : 1, [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "primary" },
            CityConnections = [new(1, 3), new(3, 1)], MilitaryCityConnections = [new(1, 3), new(3, 1)],
            Military = military with
            {
                Width = 100, TerrainIds = Enumerable.Repeat(0, 300).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 300).Select(i => (int?)(i % 100 < 80 ? 1 : i % 100 < 90 ? 2 : 3)).ToImmutableArray(),
                Formations = military.Formations.Select(f => f with { MovementBudget = speed }).ToImmutableArray(),
                Places = [military.Places[0], new(2, new(427, 7), new(1, 1)) { Combat = military.Places[1].Combat },
                    new(3, new(477, 7), new(1, 1)) { Combat = military.Places[1].Combat }]
            }
        };
        var h = new Harness(content, enhanced: true);
        h.Military.WithCampaignPlan(new(3, 1, 20000, new Dictionary<int, long>(), objective == 3 ? new HashSet<int>() : new HashSet<int> { 3 }));
        var report = h.Military.Run(OriginalAiWork.Attack, 1, h.State, new(1, OriginalAiMode.TargetSettlement, null, objective));
        Assert.Equal(expected, report.Submitted);
        if (expected > 0) Assert.Equal(2, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Fact]
    public void EnhancedSortieUsesGarrisonTacticsWithoutExposingSiegeEnginesToASortie()
    {
        var basis = Fixture();
        var military = basis.Military!;
        var policy = basis.OriginalAi.Military;
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 15000 } : s).ToArray(),
            OriginalAi = basis.OriginalAi with { Military = policy with
                { Formations = policy.Formations.SetItem(OriginalAiFormationRole.SiegeTower, 401) } },
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1
                ? p with { State = p.State with { LearnedTactics = ImmutableSortedSet.Create(7000, 7001) } } : p).ToArray(),
            Military = military with
            {
                Formations = military.Formations
                    .Add(military.Formations[0] with { Id = 401, Combat = new(10, 400, 400, 20, 10) })
                    .Add(military.Formations[0] with { Id = 402, Combat = new(12, 350, 20, 20, 10) }),
                Tactics = [new(7000, 0, TacticEffect.Martial, 4, 1, 0, true, false, [400, 401, 402]),
                    new(7001, 3, TacticEffect.Martial, 2, 1, 0, true, true, [400, 401, 402])]
            }
        };
        var h = new Harness(content, enhanced: true);
        Assert.True(h.Run(OriginalAiWork.Attack).Submitted > 0);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), unit =>
        {
            Assert.Equal(402, unit.FormationId);
            Assert.All(unit.OfficerIds, id => Assert.Equal(7001, unit.Tactics[id]));
        });
    }

    [Theory]
    [InlineData(5000u, 0)]
    [InlineData(4000u, 1)]
    public void EnhancedSortieAvoidsDuplicatingADistantColumnOnlyWhenItMeetsDemand(uint marching, int expected)
    {
        var basis = Fixture();
        var content = basis with { Military = basis.Military! with
            { Formations = basis.Military.Formations.Select(f => f with { MovementBudget = 1 }).ToImmutableArray() } };
        var h = new Harness(content, w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 12 ? p with { SettlementId = null, UnitId = 900 } : p).ToArray(),
            Units = [new(900, 1, new(37, 7), marching)
            {
                FormationId = 400, CorpsId = 1, CommanderId = 12, ServicePlaceId = 1, Morale = 100,
                HasEnteredDailyCycle = true, Order = new(MilitaryOrderKind.AttackSettlement, null, 2),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(12, BattleRank.Middle))
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        }, enhanced: true);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack).Submitted);
        Assert.Equal(expected, h.Commands.Count);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(5, 3)]
    public void EnhancedSortieRequiresAnExecutableWave(int limit, int expected)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 25000 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1
                ? p with { State = p.State with { LearnedTactics = ImmutableSortedSet.Create(7000, 7001) } } : p).ToArray(),
            Military = basis.Military! with { Tactics = [
                new(7000, 7, TacticEffect.Heal, 1, 1, 0, true, false, [400]),
                new(7001, 7, TacticEffect.Illusion, 2, 1, 0, true, false, [400])] }
        };
        var h = new Harness(content, draw: _ => throw new InvalidOperationException("Unexpected sortie draw"), enhanced: true);
        var report = h.Run(OriginalAiWork.Attack, limit);
        Assert.Equal(expected, report.Submitted);
        var units = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(expected, units.Length);
        Assert.All(units, u =>
        {
            Assert.Equal(2, u.Order.SettlementId);
            Assert.All(u.OfficerIds, id => Assert.Equal(7001, u.Tactics[id]));
        });
        Assert.Equal(units.SelectMany(u => u.OfficerIds).Distinct().Count(), units.Sum(u => u.OfficerIds.Length));
        Assert.Equal(90000L - units.Sum(u => (long)u.Soldiers), h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(9, 1)]
    public void EnhancedSortieOnlyCountsSupportNearItsArrival(int delay, int expected)
    {
        var h = new Harness(Fixture(), w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 12 ? p with { SettlementId = null, UnitId = 900 } : p).ToArray(),
            Units = [new(900, 1, new(17, 7), 10000)
            {
                FormationId = 400, CorpsId = 1, CommanderId = 12, ServicePlaceId = 1, Morale = 100,
                HasEnteredDailyCycle = false, DepartureDaysRemaining = delay,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 2),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(12, BattleRank.Middle))
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        }, enhanced: true);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack).Submitted);
        Assert.Equal(expected, h.Commands.Count);
    }

    [Theory]
    [InlineData(false, 401, 7001)]
    [InlineData(true, 400, 7000)]
    public void EnhancedSortieMatchesFormationAndTacticToFieldRisk(bool intercepted, int formation, int tactic)
    {
        var basis = Fixture();
        var military = basis.Military!;
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1
                ? p with { State = p.State with { LearnedTactics = ImmutableSortedSet.Create(7000, 7001) } } : p).ToArray(),
            Military = military with
            {
                Formations = military.Formations.Add(military.Formations[0] with
                    { Id = 401, Combat = new(10, 400, 400, 20, 10) }),
                Tactics = [new(7000, 0, TacticEffect.Martial, 2, 1, 0, true, false, [400]),
                    new(7001, 0, TacticEffect.Martial, 3, 1, 0, true, true, [401])]
            }
        };
        var h = new Harness(content, w => intercepted ? EnemyArmy(w) : w, enhanced: true);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack).Submitted);
        var unit = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(formation, unit.FormationId);
        Assert.All(unit.OfficerIds, id => Assert.Equal(tactic, unit.Tactics[id]));
    }

    [Fact]
    public void EnhancedSortieReservesSharedFundsBeforeSendingTheFirstUnit()
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 25000 } : s).ToArray(),
            Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c.Id == 1
                ? c with { Treasury = c.Treasury with { Money = 700 } } : c).ToArray() },
            Military = basis.Military! with { Formations = basis.Military.Formations.Select(f => f.Id == 400
                ? f with { DeploymentCost = 400 } : f).ToImmutableArray() }
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(0, h.Run(OriginalAiWork.Attack).Submitted);
        Assert.Empty(h.Commands);
        Assert.Equal(90000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(700u, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
    }

    [Theory]
    [InlineData(19999u, 0)]
    [InlineData(20000u, 2)]
    public void EnhancedSortiePoolsOnlyDeployableTroopsAcrossCities(uint secondGarrison, int expected)
    {
        var basis = AttackAlignmentReserveContent(false, 25000);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3
                ? s with { Soldiers = secondGarrison, Morale = 100 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.Id is 11 or 12
                ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray()
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack).Submitted);
        var units = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(expected, units.Length);
        if (expected == 0) return;
        Assert.Equal(new[] { 1, 3 }, units.Select(u => u.SettlementId).Order());
        Assert.All(units, u => Assert.Equal(2, u.Order.SettlementId));
        Assert.All(h.Engine.Snapshot.Settlements.Where(s => s.OwnerId == 1), s => Assert.Equal(10000u, s.Soldiers));
    }

    [Theory]
    [InlineData(10000u, false, 0)]
    [InlineData(10002u, false, 1)]
    [InlineData(10002u, true, 0)]
    public void EnhancedSortieOccupiesVacantGroundOnlyWithSafeSpareTroops(uint garrison, bool threatened, int expected)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [basis.Settlements[0] with { Soldiers = garrison }, basis.Settlements[1],
                basis.Settlements[1] with { Id = 3, OwnerId = null, CorpsId = null, X = 6, Soldiers = 0, Morale = 0 }],
            CityConnections = [new(1, 3), new(3, 1)], MilitaryCityConnections = [new(1, 3), new(3, 1)],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "empty" },
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(3, new(32, 7), new(1, 1)) { Combat = new(1, 1, 1, 1, 10) }),
                RegionIds = basis.Military.RegionIds.Select((id, i) => i % 20 is >= 4 and < 10 ? (int?)3 : id).ToImmutableArray()
            }
        };
        var h = new Harness(content, w => threatened ? EnemyArmy(w) : w, enhanced: true);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack).Submitted);
        if (expected == 0) return;
        var unit = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, unit.Order.SettlementId);
        Assert.Equal(1u, unit.Soldiers);
        Assert.NotEqual(1, Assert.Single(unit.OfficerIds));
        Assert.Equal(10001u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
        Assert.Equal(0, h.Run(OriginalAiWork.Attack).Submitted);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(6, 6)]
    public void EnhancedSortieCanMassBeyondFiveTeamsWhenActualCapacityAllows(int attempts, int expected)
    {
        var basis = Fixture(32);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 56000 } : s).ToArray()
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack, attempts).Submitted);
        if (expected == 0) return;
        var units = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.Equal(70000L, units.Sum(u => (long)u.Soldiers));
        Assert.Equal(30, units.SelectMany(u => u.OfficerIds).Distinct().Count());
        Assert.Equal(20000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void EnhancedSortieReinforcesAnActiveAttackWithOnlyTheMissingWave(bool attacking, int expected)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 25000 } : s).ToArray()
        };
        var h = new Harness(content, w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 12 ? p with { SettlementId = null, UnitId = 900 } : p).ToArray(),
            Units = [new(900, 1, new(17, 7), 10000)
            {
                FormationId = 400, CorpsId = 1, CommanderId = 12, ServicePlaceId = 1, Morale = 100,
                Order = attacking ? new(MilitaryOrderKind.AttackSettlement, null, 2) : new(MilitaryOrderKind.Return, null, 1),
                MemberPositions = San9.Tests.FormationTestData.Members(ImmutableDictionary<int, BattleRank>.Empty.Add(12, BattleRank.Middle))
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        }, enhanced: true);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack, 1).Submitted);
        if (expected == 1) Assert.Equal(20000u, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Soldiers);
    }

    [Theory]
    [InlineData(false, 401, 7001)]
    [InlineData(true, 400, 7000)]
    public void EnhancedSortiePicksSpecialistsForTheRouteEvenOutsideTheTargetRegion(bool intercepted, int formation, int tactic)
    {
        var basis = Fixture();
        var military = basis.Military!;
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p.State.Id == 12 ? p with
            {
                State = p.State with
                {
                    BaseAbilities = new(50, 50, 50, 50),
                    LearnedTactics = ImmutableSortedSet.Create(7000, 7001)
                }
            } : p).ToArray(),
            Military = military with
            {
                Formations = military.Formations.Add(military.Formations[0] with
                    { Id = 401, Combat = new(10, 400, 400, 20, 10) }),
                Tactics = [new(7000, 0, TacticEffect.Martial, 2, 1, 0, true, false, [400]),
                    new(7001, 0, TacticEffect.Martial, 3, 1, 0, true, true, [401])]
            }
        };
        var h = new Harness(content, w =>
        {
            if (!intercepted) return w;
            var enemy = EnemyArmy(w);
            return enemy with { Units = [enemy.Units.Single() with
                { Position = new(37, 7), Order = new(MilitaryOrderKind.Move, new(37, 2), null) }] };
        }, enhanced: true);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack).Submitted);
        var unit = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(formation, unit.FormationId);
        Assert.Contains(12, unit.OfficerIds);
        Assert.Equal(tactic, unit.Tactics[12]);
    }

    [Fact]
    public void EnhancedSortieAccountsForFormationCapacityWhenReservingCommanders()
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 20000 } : s).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 400
                    ? f with { SoldierCapacity = 10000 } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(3, h.Run(OriginalAiWork.Attack).Submitted);
        Assert.All(h.Commands.Cast<DeployUnitCommand>(), u => Assert.Equal(10000u, u.Soldiers));
    }

    [Fact]
    public void EnhancedSortieCountsAnEnemyWaitingToDepartOnlyOnce()
    {
        var h = new Harness(Fixture(), w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = [enemy.Units.Single() with { HasEnteredDailyCycle = false, DepartureDaysRemaining = 2 }] };
        }, enhanced: true);
        // 1,000 garrison and 20,000 waiting at home. Two commands can field 30,000.
        Assert.Equal(2, h.Run(OriginalAiWork.Attack, 2).Submitted);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ExplicitAttackBuildingPrecedesFallbackCities(int target)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements, basis.Settlements[1] with { Id = 3, Kind = SettlementKind.Facility, X = 13, Y = 2 }],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 2 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "target" },
            Military = basis.Military! with { Places = basis.Military.Places.Add(new(3, new(67, 12), new(1, 1))
                { Combat = basis.Military.Places[1].Combat }) }
        };
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000, target);
        Assert.Equal(1, h.Military.Run(OriginalAiWork.Attack, 1, h.State,
            new(1, OriginalAiMode.TargetSettlement, null, target)).Submitted);
        Assert.Equal(target, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(10000u, 1)]
    [InlineData(1000u, 0)]
    public void AttackStrengthKeepsWeakCityNegativeContribution(uint weakTroops, int expected)
    {
        var basis = AttackAlignmentReserveContent(false, 40000);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = weakTroops, Morale = 100 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.Id == 12 ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray()
        };
        content.Validate();
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000);
        Assert.Equal(expected, h.Run(OriginalAiWork.Attack, 1).Submitted);
    }

    [Theory]
    [InlineData(false, 26000u, 0u)]
    [InlineData(true, 26000u, 0u)]
    [InlineData(false, 35000u, 0u)]
    [InlineData(true, 35000u, 0u)]
    [InlineData(false, 35001u, 20000u)]
    [InlineData(true, 35001u, 20000u)]
    [InlineData(false, 40000u, 20000u)]
    [InlineData(true, 40000u, 20000u)]
    public void CityAndPassStrengthExcludeTheGarrisonReservedByAllocation(bool pass, uint troops, uint deployed)
    {
        var content = AttackAlignmentReserveContent(pass, troops);
        content.Validate();
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, Math.Min(troops - 10000, 20000));
        Assert.Equal(deployed == 0 ? 0 : 1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        if (deployed == 0) Assert.Empty(h.Commands);
        else Assert.Equal(deployed, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Soldiers);
        Assert.Equal(troops - deployed, h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers);
    }

    [Theory]
    [InlineData(false, 499u, 0)]
    [InlineData(false, 500u, 1)]
    [InlineData(true, 499u, 1)]
    [InlineData(true, 500u, 1)]
    public void OrdinaryAttackOwnsTheFiveHundredMoneyGate(bool request, uint money, int expected)
    {
        var basis = AttackAlignmentRequest(Fixture());
        var content = basis with { Information = basis.Information with { Corps = basis.Information.Corps.Select(c => c.Id == 1
            ? c with { Treasury = c.Treasury with { Money = money } } : c).ToArray() } };
        var h = new Harness(content, w => w with { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } });
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000);
        Assert.Equal(expected, h.Run(request ? OriginalAiWork.FulfillRequest : OriginalAiWork.Attack, 1).Submitted);
    }

    [Theory]
    [InlineData(OriginalAiWork.Attack, 2, 1)]
    [InlineData(OriginalAiWork.Attack, 3, 2)]
    [InlineData(OriginalAiWork.Attack, 4, 2)]
    [InlineData(OriginalAiWork.FulfillRequest, 2, 1)]
    [InlineData(OriginalAiWork.FulfillRequest, 3, 2)]
    [InlineData(OriginalAiWork.FulfillRequest, 4, 2)]
    public void AttackCompanionBudgetCountsPeopleAfterTakingCommander(OriginalAiWork work, int available, int expected)
    {
        var content = Fixture(available);
        if (work == OriginalAiWork.FulfillRequest) content = AttackAlignmentRequest(content);
        var h = new Harness(content, w => work == OriginalAiWork.FulfillRequest ? w with
            { Simulation = w.Simulation with { AttackRequests = [new(1, 3, 2, 2, 19)] } } : w);
        Assert.Equal(1, h.Run(work, 1).Submitted);
        Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).OfficerIds.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoAttackTargetDoesNotStartIndependentConstruction(bool unbuilt)
    {
        var basis = unbuilt ? AttackAlignmentConstruction() : Fixture();
        var content = basis with { Information = basis.Information with { Relations = [new(1, 2, 100)] } };
        var h = new Harness(content);
        if (unbuilt) AssertAttackAlignmentConstructionAvailable(content, h.Engine, 3, 700, new(27, 7));
        Assert.Equal(0, h.Run(OriginalAiWork.Attack).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(44000u, 1, 0, false)]
    [InlineData(60000u, 1, 24, true)]
    [InlineData(60000u, 1, 25, false)]
    [InlineData(60000u, 2, 49, true)]
    [InlineData(60000u, 2, 50, false)]
    public void ConstructionConversionConsumesBothRouteEndpointsBeforeItsProbability(
        uint defenders, int intermediateCount, int draw, bool construct)
    {
        var basis = AttackAlignmentConstruction(intermediateCount);
        var content = basis with { Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s).ToArray() };
        var h = new Harness(content, draw: _ => draw);
        int region = intermediateCount == 1 ? 3 : 4;
        var position = intermediateCount == 1 ? new WorldPosition(27, 7) : new(42, 7);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, region, 700, position);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        if (construct) Assert.Equal(region, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).RegionId);
        else Assert.Equal(2, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ConstructionConversionAndMapCandidatesDoNotRequireFriendlyParentCity(int city)
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with { RegionCityIds = new(basis.RegionCityIds) { [3] = city } };
        var h = new Harness(content);
        var view = new San9.Application.Presentation.StrategySnapshot(content, h.Engine.Snapshot);
        Assert.Contains(ConstructionLocations.Read(view, 1, 700), s => s.RegionId == 3);
        var report = h.Run(OriginalAiWork.Attack, 1);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(0, report.EmptyPlans);
        var command = Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.RegionId);
        Assert.Equal(new(27, 7), command.Position);
        Assert.Single(h.Engine.Snapshot.Units);
    }

    [Fact]
    public void ConstructionConversionUsesTheRoutePrefixEndingAtTheInterceptingBuilding()
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 1000 } : s),
                basis.Settlements[1] with { Id = 3, X = 9, Soldiers = 60000, Kind = SettlementKind.Facility }],
            UnbuiltPlaces = [new(4, new(27, 7))],
            RegionCityIds = new() { [1] = 1, [2] = 2, [3] = 2, [4] = 1 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "intercepting", [4] = "unbuilt" },
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(3, new(47, 7), new(1, 1))
                    { Combat = basis.Military.Places[1].Combat, FacilityTypeId = 700 }),
                ConstructionSites = [new(4, new(27, 7), [700])],
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 4 ? 1 : i % 20 < 8 ? 4 : i % 20 < 11 ? 3 : 2)).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, 4, 700, new(27, 7));
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1).Submitted);
        Assert.Equal(4, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).RegionId);
    }

    [Theory]
    [InlineData(1000u, 2)]
    [InlineData(100000u, 3)]
    public void FailedSelectedTargetAllowsAnotherExecutableTargetFromTheSameCity(uint defenders, int target)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = defenders } : s),
                basis.Settlements[1] with { Id = 3, X = 13, Y = 13, Soldiers = 1000 }],
            MilitaryCityConnections = [new(1, 2), new(2, 1), new(1, 3), new(3, 1)],
            CityConnections = [new(1, 2), new(2, 1), new(1, 3), new(3, 1)],
            RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
            RegionNameKeys = new(basis.RegionNameKeys) { [3] = "weaker" },
            Military = basis.Military! with { Height = 20, TerrainIds = Enumerable.Repeat(0, 400).ToImmutableArray(),

                Places = basis.Military.Places.Add(new(3, new(67, 67), new(1, 1)) { Combat = basis.Military.Places[1].Combat }),
                RegionIds = Enumerable.Range(0, 400).Select(i => (int?)(i / 20 >= 10 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray() }
        };
        var h = new Harness(content);
        AssertAttackAlignmentCommandAvailable(content, h.Engine, 20000, 3);
        var other = new Harness(content);
        Assert.Equal(1, other.Military.Run(OriginalAiWork.Attack, 1, other.State, new(1, OriginalAiMode.TargetSettlement, null, 3)).Submitted);
        Assert.Equal(3, Assert.IsType<DeployUnitCommand>(Assert.Single(other.Commands)).Order.SettlementId);
        Assert.Equal(1, h.Military.Run(OriginalAiWork.Attack, 1, h.State, new(1, OriginalAiMode.TargetSettlement, null, 2)).Submitted);
        Assert.Equal(target, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Order.SettlementId);
    }

    [Theory]
    [InlineData(ConstructionDirection.None, false, false, 700)]
    [InlineData(ConstructionDirection.None, true, false, 700)]
    [InlineData(ConstructionDirection.Horizontal, true, false, 716)]
    [InlineData(ConstructionDirection.Vertical, true, false, 716)]
    [InlineData(ConstructionDirection.Horizontal | ConstructionDirection.Vertical, true, true, 711)]
    [InlineData(ConstructionDirection.Vertical, true, true, 712)]
    public void ConstructionShapePreferenceReadsItsOwnSitePermission(
        ConstructionDirection directions, bool prefer, bool elongated, int expected)
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1 ? p with { State = p.State with { LearnedTactics = [20] } } : p).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(20, 6, TacticEffect.StoneFormation, 0, 0, 0, false, false, [])],
                Facilities = basis.Military.Facilities.Add(new(716, 2000, 100, new(3, 3), 0, true, false, false, 30000, 20, null, null, []))
                    .Add(new(711, 3000, 100, new(3, 1), 0, true, false, false, 30000, null, null, null, []))
                    .Add(new(712, 4000, 100, new(1, 3), 0, true, false, false, 30000, null, null, null, [])),
                ConstructionSites = [new(3, new(27, 7), elongated ? [700, 711, 712] : [700, 716]) { PreferenceDirections = directions }]
            }
        };
        var h = new Harness(content);
        AssertAttackAlignmentConstructionAvailable(content, h.Engine, 3, expected, new(27, 7));
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1, prefer ? OriginalAiGroup.ReducedActivity : OriginalAiGroup.Unassigned).Submitted);
        Assert.Equal(expected, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).FacilityTypeId);
    }

    [Fact]
    public void EmptyHorizontalPreferenceFallsBackToOrdinaryRatherThanTryingVertical()
    {
        var basis = AttackAlignmentConstruction();
        var content = basis with { Military = basis.Military! with
        {
            Facilities = basis.Military.Facilities.Add(new(712, 4000, 100, new(1, 3), 0, true, false, false, 30000, null, null, null, [])),
            ConstructionSites = [new(3, new(27, 7), [700, 712])
                { PreferenceDirections = ConstructionDirection.Horizontal | ConstructionDirection.Vertical }]
        } };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack, 1, OriginalAiGroup.ReducedActivity).Submitted);
        Assert.Equal(700, Assert.IsType<ConstructFacilityCommand>(Assert.Single(h.Commands)).FacilityTypeId);
    }

    private static ScenarioInitialState AttackAlignmentReserveContent(bool pass, uint sourceTroops)
    {
        var basis = Fixture();
        return basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 1 ? s with
                { Kind = pass ? SettlementKind.Facility : SettlementKind.City, Soldiers = sourceTroops } : s with { Soldiers = 20000 }),
                basis.Settlements[0] with { Id = 3, X = 1, Y = 2, Soldiers = 0, Morale = 0 }],
            MilitaryCityConnections = pass ? [new(3, 2), new(2, 3)] : [new(1, 2), new(2, 1), new(3, 2), new(2, 3)],
            CityConnections = pass ? [new(3, 2), new(2, 3)] : [new(1, 2), new(2, 1), new(3, 2), new(2, 3)],
            RegionCityIds = new() { [1] = pass ? 3 : 1, [2] = 2, [3] = 3 },
            RegionNameKeys = new() { [1] = "one", [2] = "two", [3] = "three" },
            OriginalAi = basis.OriginalAi with { Military = basis.OriginalAi.Military with { FortifiedFacilityIds = [700] } },
            Military = basis.Military! with
            {
                Facilities = [new(700, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, []),
                    new(702, 0, 100, new(1, 1), 0, false, true, true, 500000, null, null, null, [])],
                Places = basis.Military.Places.Select(p => p with { FacilityTypeId = p.Id == 1 && pass ? 700 : 702 })
                    .Append(new(3, new(7, 12), new(1, 1)) { Combat = basis.Military.Places[0].Combat, FacilityTypeId = 702 }).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i / 20 == 2 ? 3 : i % 20 < 10 ? 1 : 2)).ToImmutableArray()
            }
        };
    }

    private static ScenarioInitialState AttackAlignmentConstruction(int intermediates = 1)
    {
        var basis = WithConstruction(Fixture());
        return basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 60000 } : s).ToArray(),
            OriginalAi = basis.OriginalAi with { Military = basis.OriginalAi.Military with { OrdinaryFacilityIds = [700] } },
            UnbuiltPlaces = intermediates == 1 ? basis.UnbuiltPlaces : [.. basis.UnbuiltPlaces, new(4, new(42, 7))],
            RegionCityIds = intermediates == 1 ? basis.RegionCityIds : new(basis.RegionCityIds) { [4] = 1 },
            RegionNameKeys = intermediates == 1 ? basis.RegionNameKeys : new(basis.RegionNameKeys) { [4] = "second-unbuilt" },
            Military = basis.Military! with
            {
                ConstructionSites = intermediates == 1 ? basis.Military.ConstructionSites : [new(4, new(42, 7), [700])],
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i % 20 < 4 ? 1 : i % 20 < 10
                    ? intermediates == 1 || i % 20 < 7 ? 3 : 4 : 2)).ToImmutableArray()
            }
        };
    }

    private static ScenarioInitialState AttackAlignmentRequest(ScenarioInitialState basis) => basis with
    {
        Forces = [.. basis.Forces, new(3, "requester", 3, 50) { LeaderId = 101 }],
        Settlements = [.. basis.Settlements, basis.Settlements[1] with { Id = 3, OwnerId = 3, CorpsId = 3, X = 17 }],
        Officers = [.. basis.Officers, new("requester", new(101, 3, 3, new(30, 30, 30, 30), false) { Status = OfficerStatus.Ruler })],
        RegionCityIds = new(basis.RegionCityIds) { [3] = 3 },
        RegionNameKeys = new(basis.RegionNameKeys) { [3] = "requester" },
        Information = basis.Information with { Corps = [.. basis.Information.Corps, new(3, 3, 101, new(1000, 1000)) { IsRoot = true }] },
        Military = basis.Military! with { Places = basis.Military.Places.Add(new(3, new(87, 7), new(1, 1))) }
    };

    private static void AssertAttackAlignmentCommandAvailable(ScenarioInitialState content, SimulationEngine engine, uint soldiers, int target = 2)
    {
        var command = new DeployUnitCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, 1, [1], soldiers, 400,
            new(MilitaryOrderKind.AttackSettlement, null, target)) { ConfirmAttack = true };
        Assert.Equal(CommandRejection.None, engine.GetPreparationEligibility(new("player"), command));
        Assert.True(GameSession.EngineFactory(content)(WorldState.Restore(engine.Snapshot)).Execute(new("player"), command).Submission.Accepted);
    }

    private static void AssertAttackAlignmentConstructionAvailable(ScenarioInitialState content, SimulationEngine engine,
        int region, int facility, WorldPosition position)
    {
        var command = new ConstructFacilityCommand(Guid.NewGuid(), 1, engine.Snapshot.Simulation.NextSequence, 1, [1], 20000, region, facility, position);
        Assert.Equal(CommandRejection.None, engine.GetPreparationEligibility(new("player"), command));
        Assert.True(GameSession.EngineFactory(content)(WorldState.Restore(engine.Snapshot)).Execute(new("player"), command).Submission.Accepted);
    }
}
