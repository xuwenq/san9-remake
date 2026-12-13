using System.Collections.Immutable;
using System.Text.Json;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Theory]
    [InlineData(AiKind.Original, false, false)]
    [InlineData(AiKind.Enhanced, false, true)]
    [InlineData(AiKind.Enhanced, true, false)]
    public void EnhancedCampaignOnlyPersistsAnObjectiveForTheAutomaticGeneralCorps(AiKind kind, bool domestic, bool expected)
    {
        var content = Fixture();
        if (domestic)
        {
            content = content with
            {
                // Keep the deliberately small delegated corps intact for this scheduling check.
                OriginalAi = content.OriginalAi with { WorkRules = content.OriginalAi.WorkRules.SetItem(OriginalAiWork.CreateCorps,
                    content.OriginalAi.WorkRules[OriginalAiWork.CreateCorps] with { OpeningWaitDays = 10000 }) },
                Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, CorpsId = 3, X = 18 }],
                Officers = content.Officers.Select(o => o.State.Id == 2
                    ? o with { State = o.State with { SettlementId = 3, Status = OfficerStatus.Governor } } : o).ToArray(),
                Information = content.Information with { Corps = [.. content.Information.Corps,
                    new CorpsState(3, 1, 2, new(1000, 10000)) { Delegation = new DomesticDelegation() }] },
                RegionCityIds = new(content.RegionCityIds) { [3] = 3 },
                RegionNameKeys = new(content.RegionNameKeys) { [3] = "region.3" },
                CityConnections = [.. content.CityConnections, new(3, 2), new(2, 3)],
                MilitaryCityConnections = [new(1, 2), new(2, 1), new(3, 2), new(2, 3)],
                Military = content.Military! with { Places = content.Military.Places.Add(new(3, new(92, 7), new(1, 1))) }
            };
        }
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic, aiKindSelector: _ => kind);
        var world = session.Snapshot;
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(world));
        var definition = new ScenarioSessionDefinition(content);
        var seat = world.Simulation.Controls.Single(c => c.ForceId == 1);
        List<OriginalAiWorkReport> reports = [];
        var state = kind == AiKind.Enhanced
            ? EnhancedAiTurnRunner.Run(engine, definition, seat, session.OriginalAi, [], reports, new())
            : OriginalAiTurnRunner.Run(engine, definition, seat, session.OriginalAi, [], reports, new());
        Assert.Equal(world.Clock, engine.Clock);
        Assert.Equal(expected, state.Enhanced!.Corps.ContainsKey(domestic ? 3 : 1));
        if (expected) Assert.Equal(2, state.Enhanced.Corps[1].TargetSettlementId);
        if (domestic)
        {
            Assert.Contains(reports, r => r.CorpsId == 3);
            Assert.DoesNotContain(reports, r => r.CorpsId == 3 && r.Work == OriginalAiWork.Attack);
        }
    }

    [Theory]
    [InlineData(false, 3000, 1)]
    [InlineData(true, 3000, 0)]
    [InlineData(true, 100, 1)]
    public void EnhancedSiegeWaitsForASecondColumnOnlyWhenTheCorpsCanConcentrate(bool secondCity, int durability, int sent)
    {
        var basis = Fixture();
        var fort = basis.Settlements[1] with
        {
            Kind = SettlementKind.Facility, Soldiers = 10000, Durability = durability, MaxDurability = 3000
        };
        var content = basis with
        {
            Settlements = [basis.Settlements[0], fort],
            RegionCityIds = new() { [1] = 1, [2] = 1 },
            MilitaryCityConnections = [], CityConnections = []
        };
        var h = new Harness(content, enhanced: true);
        var world = h.Engine.Snapshot;
        if (secondCity)
            world = world with { Settlements = [.. world.Settlements, world.Settlements[0] with { Id = 3 }] };
        h.Military.WithCampaignPlan(Forecast(world));
        var report = h.Run(OriginalAiWork.Attack, 1);
        Assert.Equal(sent, report.Submitted);
        Assert.Equal(sent, h.Commands.Count);
    }

    [Theory]
    [InlineData(41000, 240, true, 300, 100, true)]
    [InlineData(35000, 240, true, 300, 100, false)]
    [InlineData(41000, 240, false, 300, 100, false)]
    [InlineData(41000, 240, true, 20000, 100, false)]
    [InlineData(41000, 240, true, 300, 0, false)]
    [InlineData(35000, 180, true, 300, 100, false)]
    public void EnhancedRecruitmentNeedsStockAndFundedMarketAccessBeforeCountingFuturePurchases(
        int food, int days, bool market, long salary, int revenue, bool recruits)
    {
        var initial = CampaignMap();
        var city = initial.Settlements[0] with { MerchantPresent = market, Commerce = 1000, Population = 500000 };
        var world = initial with
        {
            Clock = new(190, 11, 1),
            Settlements = [city, initial.Settlements[1], initial.Settlements[2]],
            Simulation = initial.Simulation with
            {
                FoodExchangeRate = 10,
                Controls = [.. initial.Simulation.Controls.Select(c => c with { Kind = ControllerKind.Automatic })]
            }
        };
        var site = new DomesticSettlementObservation(1, 1, 50000, (uint)food, 10000, 100, 800, 100, 100, [1, 2])
            { DraftPopulation = 30000, SoldierCapacity = 500000 };
        var abilities = System.Collections.Immutable.ImmutableDictionary<int, OfficerAbilities>.Empty
            .Add(1, new(95, 70, 70, 70)).Add(2, new(50, 90, 70, 70));
        var input = new OriginalDomesticInputs(1, 50000, (uint)food, salary, 200L * days, true,
            [new(site, true, false, false)], abilities) { RationDays = days };
        var result = EnhancedMobilization.Develop(DomesticActivity.Recruit, 1, () => input, _ => true, world,
            new() { ComputerRevenuePercent = revenue });
        Assert.Equal(recruits, !result.Steps.IsEmpty);
    }

    private static WorldSnapshot CampaignMap()
    {
        var initial = new Harness(Fixture()).Engine.Snapshot;
        var home = initial.Settlements.Single(s => s.Id == 1);
        var rival = initial.Settlements.Single(s => s.Id == 2) with { DraftPopulation = 0, Soldiers = 20000 };
        var ruler = initial.Officers.Single(p => p.Id == 100);
        return initial with
        {
            Forces = [.. initial.Forces, initial.Forces.Single(f => f.Id == 2) with { Id = 3, LeaderId = 101 }],
            Settlements = [home, rival, rival with { Id = 3, OwnerId = 3 }],
            Officers = [.. initial.Officers, ruler with { Id = 101, OwnerId = 3, SettlementId = 3 }]
        };
    }

    private static EnhancedCampaignPlan Forecast(WorldSnapshot world, EnhancedAiCorpsMemory? previous = null,
        params CityConnection[] beyond)
    {
        var graph = new MilitaryCityNetwork([new(1, 2), new(2, 1), new(1, 3), new(3, 1), .. beyond]);
        return EnhancedCampaignPlan.Build(world, world.Corps.Single(c => c.Id == 1),
            new(Fixture(), null, world), null, previous, graph);
    }

    [Fact]
    public void EnhancedCampaignValuesTalentedRecruitsAndTheNextWeakCityWithoutChangingAllegiance()
    {
        var w = CampaignMap();
        Assert.Equal(2, Forecast(w).TargetId);
        var talent = new OfficerState(202, 3, 3, new(85, 78, 94, 33), false);
        Assert.Equal(3, Forecast(w with { Officers = [.. w.Officers, talent] }).TargetId);
        var next = w.Settlements[2] with { Id = 4, Soldiers = 2000, OwnerId = null };
        Assert.Equal(3, Forecast(w with { Settlements = [.. w.Settlements, next] }, null, new CityConnection(3, 4)).TargetId);
        Assert.Equal(2, Forecast(w with { Officers = [.. w.Officers, talent], Relations = [new(1, 3, 80)] }).TargetId);
    }

    [Fact]
    public void EnhancedCampaignSparesABufferButCanTakeAnIsolatedOutpostOfTheLargestForce()
    {
        var w = CampaignMap();
        var large = w.Forces[2] with { Id = 4, LeaderId = 102 };
        var flank = w.Settlements[1] with { OwnerId = 4, Id = 4, Soldiers = 300000 };
        var remote = w with
        {
            Forces = [.. w.Forces, large],
            Settlements = [.. w.Settlements, flank],
            Officers = [.. w.Officers, new(102, 4, 4, new(70, 70, 70, 70), false), new(103, 4, 4, new(80, 80, 80, 80), false)]
        };
        Assert.Equal(2, Forecast(remote).TargetId);
        Assert.Equal(3, Forecast(remote, null, new CityConnection(2, 4)).TargetId);
        var isolated = remote with
        {
            Settlements = remote.Settlements.Select(s => s.Id == 3 ? s with { OwnerId = 4, Soldiers = 1000 } : s).ToArray()
        };
        Assert.Equal(3, Forecast(isolated).TargetId);
    }

    [Fact]
    public void EnhancedCampaignWaitsUntilTheOtherFrontSplitsAndDoesNotSpendTransportReservesTwice()
    {
        var w = CampaignMap();
        var exposed = w with
        {
            Settlements = [w.Settlements[0] with { Soldiers = 55000 }, w.Settlements[1] with { Soldiers = 10000 },
                w.Settlements[2] with { Soldiers = 40000 }],
            Officers = [.. w.Officers, .. Enumerable.Range(105, 4).Select(id => new OfficerState(id, 3, 3, new(80, 70, 70, 70), false))]
        };
        var hold = Forecast(exposed);
        Assert.True(hold.ShouldWait(2));
        Assert.True(hold.Reserve(1) >= 40000);
        var split = Forecast(exposed with
        {
            Settlements = [exposed.Settlements[0], exposed.Settlements[1], exposed.Settlements[2] with { Soldiers = 20000 }]
        });
        Assert.False(split.ShouldWait(2));
        Assert.True(split.Reserve(1) < hold.Reserve(1));
        Assert.True(split.AttackReserveFor(1, 2) >= 20000);
    }

    [Fact]
    public void EnhancedCampaignDoesNotRelyOnAThirdPartyToWinAndReassessesReturningDefenders()
    {
        var w = CampaignMap();
        var third = new UnitState(901, 3, new(27, 7), 25000)
        {
            FormationId = 400, ServicePlaceId = 3, Order = new(MilitaryOrderKind.AttackSettlement, null, 2)
        };
        var race = w with
        {
            Settlements = [w.Settlements[0] with { Soldiers = 60000 }, w.Settlements[1] with { Soldiers = 40000 }, w.Settlements[2]],
            Units = [third]
        };
        Assert.True(Forecast(race).ShouldWait(2));
        var away = third with { Id = 902, OwnerId = 2, ServicePlaceId = 2, Order = new(MilitaryOrderKind.AttackSettlement, null, 3) };
        Assert.False(Forecast(race with { Units = [third, away] }).ShouldWait(2));
        Assert.True(Forecast(race with { Units = [third, away with { Order = new(MilitaryOrderKind.Return, null, 2) }] }).ShouldWait(2));
        var alone = Forecast(race with { Units = [] });
        Assert.False(alone.ShouldWait(2));
    }

    [Fact]
    public void EnhancedCampaignOnlyEmptiesRearCityWhenItsReliefCanStayAndRespond()
    {
        var w = CampaignMap();
        var rear = w.Settlements[0] with { Id = 4, Soldiers = 20000 };
        var map = w with { Settlements = [.. w.Settlements, rear] };
        Assert.True(Forecast(map).Reserve(4) > 0);
        var covered = Forecast(map, null, new CityConnection(1, 4));
        Assert.Equal(0, covered.Reserve(4));
        Assert.True(covered.AttackReserveFor(1, covered.TargetId!.Value) >= 10000);
        var threatened = EnemyArmy(map, target: 4);
        Assert.True(Forecast(threatened, null, new CityConnection(1, 4)).Reserve(4) >= 20000);
    }

    [Fact]
    public void EnhancedCampaignFocusSurvivesSerializationButExpiresAndDoesNotFollowACapturedTown()
    {
        var w = CampaignMap();
        var withTalent = w with { Officers = [.. w.Officers, new(107, 3, 3, new(85, 80, 70, 70), false)] };
        var plan = Forecast(withTalent);
        var state = plan.Remember(OriginalAiState.Create(Fixture()), withTalent, 1);
        var memory = JsonSerializer.Deserialize<EnhancedAiMemory>(JsonSerializer.Serialize(state.Enhanced))!.Corps[1];
        Assert.Equal(3, Forecast(w, memory).TargetId);
        Assert.Equal(2, Forecast(w, memory with { UntilDay = (int)w.Clock.DayNumber }).TargetId);
        var captured = w with { Settlements = [w.Settlements[0], w.Settlements[1], w.Settlements[2] with { OwnerId = 1 }] };
        Assert.Equal(2, Forecast(captured, memory).TargetId);
        Assert.Equal(memory, plan.Remember(state, withTalent, 1).Enhanced!.Corps[1]);
    }

    [Fact]
    public void EnhancedCampaignWaitingActuallyPreventsAnOtherwiseLegalAttack()
    {
        var h = new Harness(Fixture(), enhanced: true);
        h.Military.WithCampaignPlan(new(2, 1, 40000, new Dictionary<int, long>(), new HashSet<int> { 2 }));
        Assert.Equal(0, h.Run(OriginalAiWork.Attack).Submitted);
        Assert.Empty(h.Commands);
        h.Military.WithCampaignPlan(new(2, 1, 40000, new Dictionary<int, long>(), new HashSet<int>()));
        Assert.True(h.Run(OriginalAiWork.Attack).Submitted > 0);
    }

    [Fact]
    public void EnhancedCampaignWeighsADistantLargeGarrisonDifferentlyFromAnArmyAlreadyMarching()
    {
        var w = CampaignMap();
        var map = w with
        {
            Settlements = [w.Settlements[0] with { Soldiers = 64000 }, w.Settlements[1] with { Soldiers = 40000 },
                w.Settlements[2] with { Soldiers = 110000 }],
            Officers = [.. w.Officers, .. Enumerable.Range(110, 8).Select(id => new OfficerState(id, 3, 3, new(80, 80, 80, 80), false))]
        };
        var content = Fixture();
        var rules = new MilitaryRulebook(content.Military! with { Places = content.Military.Places.Add(new(3, new(97, 7), new(1, 1))) });
        var network = new MilitaryCityNetwork([new(1, 2), new(2, 1), new(1, 3), new(3, 1)]);
        EnhancedCampaignPlan Decide(WorldSnapshot now) => EnhancedCampaignPlan.Build(now, now.Corps.Single(c => c.Id == 1),
            new(content, rules, now), rules, null, network);
        var opening = Decide(map);
        Assert.Equal(2, opening.TargetId);
        Assert.False(opening.ShouldWait(2));
        Assert.True(64000 - opening.AttackReserveFor(1, 2) >= 46000);
        var incoming = new UnitState(911, 3, new(37, 7), 40000)
        {
            FormationId = 400, ServicePlaceId = 3, Order = new(MilitaryOrderKind.AttackSettlement, null, 1)
        };
        Assert.True(Decide(map with { Units = [incoming] }).ShouldWait(2));
    }

    private static EnhancedCampaignPlan CampaignWithRearCity(Harness h)
    {
        var world = h.Engine.Snapshot;
        return Forecast(world with { Settlements = [.. world.Settlements, world.Settlements[0] with { Id = 3 }] });
    }

    [Theory]
    [InlineData(false, 30000, 12000)]
    [InlineData(true, 30000, 20000)]
    [InlineData(true, 24000, 14000)]
    [InlineData(true, 19000, 0)]
    public void CampaignSortieFitsOneCommandToAvailableSupport(bool secondCity, uint garrison, uint expected)
    {
        var basis = Fixture();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s with { Soldiers = s.Id == 1 ? garrison : 8000u }).ToArray()
        }, enhanced: true);
        h.Military.WithCampaignPlan(secondCity ? CampaignWithRearCity(h) : Forecast(h.Engine.Snapshot));

        h.Run(OriginalAiWork.Attack);
        if (expected == 0) Assert.Empty(h.Commands);
        else Assert.Equal(expected, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Soldiers);
        Assert.True(h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers >= 10000);
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 3)]
    public void CampaignSortieEquipsOneFamilyAndUsesActualFrontRank(bool duel, int front)
    {
        var basis = Fixture(8);
        var military = basis.Military!;
        var shape = military.Formations[0] with
        {
            Positions = San9.Tests.FormationTestData.Layout([BattleRank.Rear, BattleRank.Middle,
                BattleRank.Front, BattleRank.Middle, BattleRank.Rear]),
            DoublesDuelChance = duel, Tactics = new(15, 2, [2], [])
        };
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p.State.OwnerId != 1 ? p : p with
            {
                State = p.State with
                {
                    BaseAbilities = new(p.State.Id == 3 ? 98 : 60, 70, 70, 90),
                    LearnedTactics = p.State.Id switch
                    {
                        2 => ImmutableSortedSet.Create(7000, 7002),
                        4 => ImmutableSortedSet.Create(7001),
                        _ => ImmutableSortedSet.Create(7000)
                    }
                }
            }).ToArray(),
            Military = military with
            {
                Formations = [shape, military.Formations[1], shape with { Id = 401, Tactics = new(15, 2, [3], []) }],
                Tactics = [new(7000, 3, TacticEffect.Martial, 10, 1, 0, true, true, [400, 401]),
                    new(7001, 3, TacticEffect.Martial, 17, 1, 0, true, true, [400, 401]),
                    new(7002, 2, TacticEffect.Martial, 20, 1, 0, true, true, [400, 401])]
            }
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(401, command.FormationId);
        Assert.Equal(5, command.OfficerIds.Length);
        Assert.Equal(7000, command.Tactics[2]);
        Assert.Equal(BattleRank.Front, command.Positions[front].Rank);
    }

    [Fact]
    public void CampaignSortieDistributesCommandAndLeadershipAcrossShortHandedWave()
    {
        var basis = Fixture(9);
        var content = basis with
        {
            Information = basis.Information with
            {
                Offices = [new(5, "a", 15000, 0), new(6, "b", 15000, 0),
                    new(7, "c", 10000, 0) { AppointmentGroup = OfficeAppointmentGroup.Civil }]
            },
            Settlements = basis.Settlements.Select(s => s.Id == 2 ? s with { Soldiers = 25000 } : s).ToArray(),
            Officers = basis.Officers.Select(p => p.State.OwnerId != 1 ? p : p with
            {
                State = p.State with
                {
                    OfficeId = p.State.Id switch { 2 => 5, 3 => 6, 4 => 7, _ => null },
                    BaseAbilities = new(70, 70, 70, p.State.Id is 1 or 4 or 5 ? 95 : 55),
                    LearnedTactics = ImmutableSortedSet.Create(7000)
                }
            }).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7000, 3, TacticEffect.Martial, 12, 1, 0, true, true, [400])]
            }
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(3, h.Run(OriginalAiWork.Attack).Submitted);
        var wave = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(wave, unit =>
        {
            Assert.InRange(unit.OfficerIds.Length, 2, 4);
            Assert.Single(unit.OfficerIds, id => id is 1 or 2 or 3);
            Assert.Single(unit.OfficerIds, id => id is 1 or 4 or 5);
        });
        Assert.Contains(wave, unit => unit.OfficerIds.Contains(4) && unit.OfficerIds.Any(id => id is 2 or 3));
        Assert.Equal(wave.Sum(u => u.OfficerIds.Length), wave.SelectMany(u => u.OfficerIds).Distinct().Count());
    }

    [Fact]
    public void CampaignSortieKeepsSpareMilitaryOfficeButUsesCivilianForLink()
    {
        var basis = Fixture(6);
        var content = basis with
        {
            Information = basis.Information with
            {
                Offices = [new(5, "marshal", 25000, 0), new(6, "general", 15000, 0),
                    new(7, "secretary", 10000, 0) { AppointmentGroup = OfficeAppointmentGroup.Civil }]
            },
            Officers = basis.Officers.Select(p => p.State.OwnerId != 1 ? p : p with
            {
                State = p.State with
                {
                    BaseAbilities = new(70, 70, 70, p.State.Id == 2 ? 90 : 60),
                    OfficeId = p.State.Id switch { 2 => 5, 3 => 6, 4 => 7, _ => null },
                    LearnedTactics = p.State.Id is 2 or 3 or 4 ? ImmutableSortedSet.Create(7000) : []
                }
            }).ToArray(),
            Military = basis.Military! with
            {
                Tactics = [new(7000, 3, TacticEffect.Martial, 12, 1, 0, true, true, [400])]
            }
        };
        var h = new Harness(content, enhanced: true);
        Assert.Equal(1, h.Run(OriginalAiWork.Attack).Submitted);
        var command = Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(new[] { 2, 4 }, command.OfficerIds.Order());
        Assert.All(command.OfficerIds, id => Assert.Equal(7000, command.Tactics[id]));
    }

    [Fact]
    public void CampaignSortieKeepsGarrisonTacticsWhenAnEnemyIsBeyondTheTarget()
    {
        var basis = Fixture();
        var military = basis.Military!;
        var content = basis with
        {
            Officers = basis.Officers.Select(p => p.State.OwnerId == 1 ? p with
            {
                State = p.State with { LearnedTactics = ImmutableSortedSet.Create(7000, 7001) }
            } : p).ToArray(),
            Military = military with
            {
                Formations = military.Formations.Add(military.Formations[0] with
                    { Id = 401, Combat = new(10, 400, 400, 20, 10) }),
                Tactics = [new(7000, 0, TacticEffect.Martial, 3, 1, 0, true, false, [400]),
                    new(7001, 0, TacticEffect.Martial, 2, 1, 0, true, true, [401])]
            }
        };
        var h = new Harness(content, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with { Units = [enemy.Units.Single() with
                { Position = new(92, 7), Order = new(MilitaryOrderKind.Move, new(92, 2), null) }] };
        }, enhanced: true);
        h.Military.WithCampaignPlan(CampaignWithRearCity(h));

        h.Run(OriginalAiWork.Attack);
        var wave = h.Commands.Select(c => Assert.IsType<DeployUnitCommand>(c)).ToArray();
        Assert.Equal(60000L, wave.Sum(c => (long)c.Soldiers));
        Assert.All(wave, command =>
        {
            Assert.Equal(2, command.Order.SettlementId);
            Assert.Equal(401, command.FormationId);
            Assert.All(command.OfficerIds, id => Assert.Equal(7001, command.Tactics[id]));
        });
    }

    [Theory]
    [InlineData(false, false, 0u, 1u)]
    [InlineData(true, false, 0u, 20000u)]
    [InlineData(true, true, 0u, 0u)]
    [InlineData(true, false, 5000u, 0u)]
    public void ForwardBaseOnlyLendsReservesForAnExposedVacancy(bool field, bool incoming, uint defenders, uint sent)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [basis.Settlements[0] with { Kind = SettlementKind.Facility, Soldiers = 42000 },
                basis.Settlements[1] with { Soldiers = defenders, Morale = defenders == 0 ? 0 : 100 }],
            RegionCityIds = new() { [1] = 2, [2] = 2 },
            MilitaryCityConnections = [], CityConnections = [],
            Military = basis.Military! with { RegionIds = basis.Military.RegionIds
                .Select((region, i) => i % 20 >= 17 ? (int?)null : region).ToImmutableArray() }
        };
        var h = new Harness(content, world =>
        {
            var enemy = EnemyArmy(world);
            if (!field) return enemy with { Units = [enemy.Units.Single() with { Position = new(92, 2),
                Order = new(MilitaryOrderKind.Move, new(92, 7), null) }] };
            if (incoming) return enemy;
            return enemy with { Units = [enemy.Units.Single() with
                { Order = new(MilitaryOrderKind.Move, new(57, 2), null) }] };
        }, enhanced: true);
        var w = h.Engine.Snapshot;
        var plan = Forecast(w with { Settlements = [.. w.Settlements,
            w.Settlements[0] with { Kind = SettlementKind.City, Id = 3 },
            w.Settlements[0] with { Kind = SettlementKind.City, Id = 4 }] });
        h.Military.WithCampaignPlan(plan with { TargetId = null, Waiting = new HashSet<int>(),
            Reserves = new Dictionary<int, long> { [1] = 40000 } });
        h.Run(OriginalAiWork.Attack);
        if (sent == 0) Assert.Empty(h.Commands);
        else Assert.Equal(sent, Assert.IsType<DeployUnitCommand>(Assert.Single(h.Commands)).Soldiers);
    }

    [Fact]
    public void EnhancedCampaignSharesTheSurplusWhenAFullFirstTeamWouldStrandTheLast()
    {
        var basis = Fixture(24);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s with { Soldiers = s.Id == 1 ? 64000u : 40000u }).ToArray()
        };
        var h = new Harness(content, enhanced: true);
        h.Military.WithCampaignPlan(new(2, 1, 75000, new Dictionary<int, long> { [1] = 15000 }, new HashSet<int>()));
        Assert.True(h.Run(OriginalAiWork.Attack).Submitted > 0);
        var teams = h.Commands.Cast<DeployUnitCommand>().ToArray();
        Assert.All(teams, team => Assert.True(team.Soldiers >= 10000));
        Assert.InRange(teams.Sum(team => (long)team.Soldiers), 46000, 49000);
        Assert.True(h.Engine.Snapshot.Settlements.Single(s => s.Id == 1).Soldiers >= 15000);
    }

    [Fact]
    public void EnhancedCampaignTwoRearTownsCannotBothSendTheirLastGarrison()
    {
        var w = CampaignMap();
        var one = w.Settlements[0] with { Id = 4, Soldiers = 10000 };
        var two = one with { Id = 5 };
        var pair = w with
        {
            Settlements = [.. w.Settlements, one, two],
            Officers = [.. w.Officers, new(202, 1, 4, new(80, 70, 60, 50), false), new(203, 1, 4, new(60, 70, 60, 50), false),
                new(204, 1, 5, new(70, 60, 80, 50), false), new(205, 1, 5, new(50, 60, 80, 60), false)]
        };
        var decision = Forecast(pair, null, new CityConnection(4, 5), new CityConnection(5, 4));
        Assert.Single(new[] { 4, 5 }, id => decision.Reserve(id) == 0);
        Assert.True(decision.Reserve(4) + decision.Reserve(5) >= 10000);
    }
}

public sealed partial class OriginalAiPersonnelTests
{
    [Fact]
    public void EnhancedCampaignMovesFieldLeadersWhileLeavingRecruitersAndTrainersInPlace()
    {
        var original = Fixture();
        var basis = original.Officers.Single(o => o.State.Id == 2);
        var roster = Enumerable.Range(11, 4).Select(i => new OfficerInitialState($"leader.{i}", basis.State with
        {
            Id = i, BaseAbilities = i == 11 ? new(100, 100, 100, 60) : new(55, 55, 55, 55)
        }));
        var content = original with
        {
            Settlements = [.. original.Settlements, original.Settlements[0] with { Id = 3, X = 5 }],
            Officers = [.. original.Officers.Select(o => o.State.Id == 3
                ? o with { State = o.State with { SettlementId = 3 } } : o), .. roster]
        };
        var h = new Harness(content, change: w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1
                ? s with { Soldiers = 15000, DraftPopulation = 9000, Morale = 60, RecruitUsed = false, TrainUsed = false } : s).ToArray()
        });
        var plan = new EnhancedCampaignPlan(2, 3, 60000, new Dictionary<int, long> { [1] = 0, [3] = 15000 }, new HashSet<int>());
        var report = h.Personnel.Run(OriginalAiWork.MoveOfficers, 6, h.State, new Dictionary<int, long>(), campaignPlan: plan);
        Assert.Equal(1, report.Submitted);
        var move = Assert.IsType<MoveOfficersCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, move.DestinationId);
        Assert.Contains(11, move.OfficerIds);
        Assert.True(OriginalAiStaffing.Counts(h.Engine.Snapshot, 1)[1] >= 5);
    }

    [Fact]
    public void EnhancedCampaignVacancyTakesOneCaretakerFromRallyInsteadOfItsEntireQuota()
    {
        var original = Fixture();
        var content = original with { Settlements = [.. original.Settlements, original.Settlements[0] with { Id = 3, X = 5 }] };
        var h = new Harness(content);
        var plan = new EnhancedCampaignPlan(2, 1, 60000, new Dictionary<int, long> { [1] = 10000, [3] = 10000 }, new HashSet<int>());
        var quotas = new Dictionary<int, long> { [1] = 10, [3] = 8 };
        h.Personnel.Run(OriginalAiWork.MoveOfficers, 8, h.State, quotas, campaignPlan: plan);
        var move = Assert.IsType<MoveOfficersCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, move.DestinationId);
        Assert.Single(move.OfficerIds);
    }
}
