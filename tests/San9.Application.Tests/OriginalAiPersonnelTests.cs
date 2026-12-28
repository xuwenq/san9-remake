using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

public sealed partial class OriginalAiPersonnelTests
{
    private static ScenarioInitialState Fixture()
    {
        var content = G01ScenarioTests.Fixture();
        return content with
        {
            Officers = content.Officers.Select(o => o with { State = o.State.WithLoyalty(o.State.OwnerId!.Value, 100)
                .WithLoyalty(o.State.OwnerId == 1 ? 2 : 1, 100) with
                { Status = o.State.Id is 1 or 4 ? OfficerStatus.Ruler : OfficerStatus.Serving, BirthYear = 170 } }).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c with { Treasury = new(10000, 50000) }).ToArray(), Relations = [new(1, 2, 50)] },
            CityConnections = [new(1, 2), new(2, 1)],
            RegionCityIds = new() { [1] = 1, [2] = 2 },
            RegionNameKeys = new() { [1] = "region.1", [2] = "region.2" },
            OriginalAi = OriginalAiDefinition.Default with { Advanced = true,
                WorkRules = OriginalAiDefinition.Default.WorkRules.ToImmutableDictionary(p => p.Key, p => p.Value with { OpeningWaitDays = 0, PeriodDays = 0 }) }
        };
    }

    private sealed class Harness
    {
        internal SimulationEngine Engine { get; }
        internal OriginalAiPersonnel Personnel { get; }
        internal OriginalAiState State { get; }
        internal List<GameCommand> Commands { get; } = [];
        internal List<DomainEvent> Events { get; } = [];
        internal Harness(ScenarioInitialState content, Func<int, int>? draw = null, bool reject = false, int corpsId = 1,
            Func<WorldSnapshot, WorldSnapshot>? change = null, CompanionSettings? companion = null)
        {
            var initial = new ScenarioSessionDefinition(content).CreateWorld(190).CreateSnapshot();
            initial = change?.Invoke(initial) ?? initial;
            Engine = GameSession.EngineFactory(content)(WorldState.Restore(initial with
                { Simulation = initial.Simulation with { Boundary = SimulationBoundary.Stable } }));
            if (companion is not null) Engine.ConfigureCompanion(companion);
            if (corpsId == 2) Engine.EndControl(new("player"));
            var context = new CommandContext(corpsId == 1 ? "player" : "ai:2");
            Personnel = new(Engine, content, corpsId, new(content, null, Engine.Snapshot), context, new OriginalAiRandom(draw ?? (_ => 0)), command =>
            {
                Commands.Add(command);
                if (reject) return false;
                var result = Engine.Execute(context, command);
                Events.AddRange(result.Events);
                Assert.True(result.Submission.Accepted, $"{command}: {result.Submission.Rejection}");
                return result.Submission.Accepted;
            });
            State = OriginalAiState.Create(content) with { Corps = [new(corpsId, OriginalAiMode.TargetForce, corpsId == 1 ? 2 : 1, null)] };
        }
        internal OriginalAiWorkReport Run(OriginalAiWork work, int attempts = 3, IReadOnlyDictionary<int, long>? quotas = null,
            OriginalAiState? state = null) => Personnel.Run(work, attempts, state ?? State, quotas ?? ImmutableDictionary<int, long>.Empty);
    }

    [Theory]
    [InlineData(OriginalAiWork.MoveOfficers, false)]
    [InlineData(OriginalAiWork.MoveOfficers, true)]
    [InlineData(OriginalAiWork.Search, false)]
    [InlineData(OriginalAiWork.Search, true)]
    [InlineData(OriginalAiWork.RecruitLocal, false)]
    [InlineData(OriginalAiWork.RecruitLocal, true)]
    [InlineData(OriginalAiWork.RecruitEnemy, false)]
    [InlineData(OriginalAiWork.RecruitEnemy, true)]
    public void BlockedSourcesDoNotConsumePersonnelAttempts(OriginalAiWork work, bool engaged)
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = [basis.Settlements[0], basis.Settlements[1] with { X = 3, Y = 1 }, basis.Settlements[0] with { Id = 3, X = 5 }],
            Officers = [.. basis.Officers, new("free", new(200, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Free }),
                new("undiscovered", new(201, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered })],
            Military = new(20, 3, Enumerable.Repeat(0, 60).ToImmutableArray(), [new(0, 1, null)],
                [new(400, 10, 0, 30000, 1, new(1, 1), TravelMode.Land)
                    { Combat = new(10, 10, 10, 10, 50), Attack = new(10, true), Positions = San9.Tests.FormationTestData.Layout([BattleRank.Middle]) }],
                [new(1, new(7, 7), new(1, 1)) { Combat = new(10, 10, 10, 10, 50) }, new(2, new(17, 7), new(1, 1)), new(3, new(27, 7), new(1, 1))])
        };
        var h = new Harness(content, change: w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = engaged ? 0 : 5 } : s).ToArray(),
            Units = engaged ? [new(900, 2, new(9, 7), 1000) { FormationId = 400, Morale = 100,
                Order = new(MilitaryOrderKind.AttackSettlement, null, 1) }] : [],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(engaged, MilitaryEngagementQuery.Capture(h.Engine.Snapshot, new(content.Military!)).Settlements.Contains(1));
        var before = h.Engine.Snapshot;
        var report = h.Run(work, quotas: new Dictionary<int, long> { [1] = 1, [3] = 1 });
        Assert.Equal(0, report.Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void ConfusedDestinationCanReceivePersonnelAndConfusedHomeCanReward()
    {
        var basis = Fixture();
        var content = basis with { Settlements = [.. basis.Settlements, basis.Settlements[0] with { Id = 3, X = 5 }] };
        var moving = new Harness(content, change: w => w with { Settlements = w.Settlements.Select(s => s.Id == 3
            ? s with { ConfusionDaysRemaining = 5 } : s).ToArray() });
        Assert.Equal(1, moving.Run(OriginalAiWork.MoveOfficers,
            quotas: new Dictionary<int, long> { [1] = 2, [3] = 1 }).Submitted);
        Assert.Equal(3, Assert.IsType<MoveOfficersCommand>(Assert.Single(moving.Commands)).DestinationId);
        var rewarding = new Harness(basis, change: w => w with
        {
            Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { ConfusionDaysRemaining = 5 } : s).ToArray(),
            Officers = w.Officers.Select(p => p.Id == 2 ? p.WithLoyalty(1, 80) : p).ToArray()
        });
        Assert.Equal(1, rewarding.Run(OriginalAiWork.Reward).Submitted);
        Assert.IsType<RewardOfficerCommand>(Assert.Single(rewarding.Commands));
    }

    [Fact]
    public void AdviserRequiresFiveOrdinaryPeopleAndUsesCurrentIntelligenceLoyaltyAndStableTies()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Concat(Enumerable.Range(10, 3).Select(id => new OfficerInitialState($"officer.{id}",
            content.Officers[1].State with { Id = id, BaseAbilities = new(50, 90, 50, 50) }))).ToArray() };
        var h = new Harness(content);
        var report = h.Run(OriginalAiWork.Adviser);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(10, h.Engine.Snapshot.Forces.Single(f => f.Id == 1).AdviserId);
        var insufficient = new Harness(content with { Officers = content.Officers.Where(o => o.State.Id != 12).ToArray() });
        Assert.Equal(OriginalAiWorkEnd.PreparationFailed, insufficient.Run(OriginalAiWork.Adviser).End);
        var disloyal = new Harness(content with { Officers = content.Officers.Select(o => o.State.Id >= 10 ?
            o with { State = o.State.WithLoyalty(1, 79) } : o).ToArray() });
        Assert.Empty(disloyal.Commands);
        Assert.Equal(1, disloyal.Run(OriginalAiWork.Adviser).Submitted);
        Assert.Equal(3, Assert.IsType<AppointAdviserCommand>(Assert.Single(disloyal.Commands)).OfficerId);
    }

    [Fact]
    public void IncumbentAdviserWinsTheIntelligenceCapTieWithoutReplacement()
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 3 } : f).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 3 ? o with { State = o.State with { Status = OfficerStatus.Strategist,
                StatusStartYear = 170, BaseAbilities = new(50, 115, 50, 50) } } : o).Concat(Enumerable.Range(10, 4).Select(id => new OfficerInitialState($"officer.{id}",
                    content.Officers[1].State with { Id = id, StatusStartYear = 190, BaseAbilities = new(50, 115, 50, 50) }))).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(OriginalAiWork.Adviser).Submitted);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void OfficesReassignTheWholeEligibleRosterAndConvergeEvenAfterTheRulerActs()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Offices = [new(901, "office.a", 15000, 10) { GovernorPriority = 4 },
                new(902, "office.b", 15000, 10) { GovernorPriority = 3 }] },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Acted = true } } :
                o.State.Id == 3 ? o with { State = o.State with { OfficeId = 901 } } : o).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Offices).Submitted);
        var assignments = Assert.IsType<AssignOfficesCommand>(Assert.Single(h.Commands)).Assignments;
        Assert.Contains(assignments, a => a.OfficerId == 2 && a.OfficeId == 901);
        Assert.Contains(assignments, a => a.OfficerId == 3 && a.OfficeId == 902);
        Assert.Equal(0, h.Run(OriginalAiWork.Offices).Submitted);
        Assert.Single(h.Commands);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(8, false)]
    public void SpecialOfficesFollowPeerageEvenAfterRulerActs(int rankId, bool canAppoint)
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { RankId = rankId } : f).ToArray(),
            Information = content.Information with
            {
                Ranks = [new(0, "rank.emperor", 30000, 0, 0, 8), new(8, "rank.none", 10000, 0, 0, 0)],
                Offices = [new(901, "office.special", 20000, 10)
                    { GovernorPriority = 4, RequiredRankId = 0, FillBeforeOrdinaryOffices = true, AbilityBonuses = new(5, 5, 5, 5) }]
            },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Acted = true } } : o).ToArray()
        };
        var h = new Harness(content);
        h.Run(OriginalAiWork.Offices);
        Assert.Equal(canAppoint, h.Engine.Snapshot.Officers.Any(p => p.OwnerId == 1 && p.OfficeId == 901));
        Assert.True(h.Engine.Snapshot.Officers.Single(p => p.Id == 1).Acted);
    }

    [Fact]
    public void RewardUsesHighLoyaltyFirstAndPreservesTwoThousandRootFunds()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Corps = content.Information.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(2100, 50000) } : c).ToArray() },
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 30 : 99) } : o).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.Reward).Submitted);
        Assert.Equal(3, Assert.IsType<RewardOfficerCommand>(Assert.Single(h.Commands)).OfficerId);
        Assert.Equal(2000u, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        var before = h.Engine.Snapshot;
        Assert.Equal(0, h.Run(OriginalAiWork.Reward).Submitted);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Fact]
    public void GrantUsesSharedRetentionPoolAndConfiscationKeepsStrongestNonexclusiveItem()
    {
        var content = Fixture();
        var items = new[] { new TreasureDefinition(901, "item.a", 0, 10, null), new(902, "item.b", 0, 20, null),
            new(903, "item.c", 0, 30, null) };
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State.WithLoyalty(1, 70) } : o).ToArray(),
            Information = content.Information with { Treasures = items,
                TreasureStates = items.Select(i => new TreasureState(i.Id, new OfficerTreasurePlacement(1))).ToArray() }
        };
        var h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.GrantTreasure).Submitted);
        var grant = Assert.IsType<GrantTreasureCommand>(Assert.Single(h.Commands));
        Assert.Equal(901, grant.TreasureId);
        Assert.Equal(2, grant.OfficerId);
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State.WithLoyalty(1, 50) } : o).ToArray(),
            Information = content.Information with { Treasures = items.Select(i => i.Id == 901 ? i with { FavoredOwnerIds = [2] } : i).ToArray(),
                TreasureStates = items.Select(i => new TreasureState(i.Id, new OfficerTreasurePlacement(2))).ToArray() }
        };
        h = new Harness(content);
        Assert.Equal(1, h.Run(OriginalAiWork.ConfiscateTreasure).Submitted);
        Assert.Equal(902, Assert.IsType<ConfiscateTreasureCommand>(Assert.Single(h.Commands)).TreasureId);
        Assert.All(h.Engine.Snapshot.Treasures.Where(t => t.Id != 902), t => Assert.Equal(2, t.HolderId));
    }

    [Fact]
    public void GrantStopsAtFirstOverloadedRecipientAndRulerPersonalityGate()
    {
        var content = Fixture();
        var items = Enumerable.Range(900, 8).Select(id => new TreasureDefinition(id, $"item.{id}", 0, id - 899, null)).ToArray();
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State.WithLoyalty(1, o.State.Id == 2 ? 70 : 80) } : o).ToArray(),
            Information = content.Information with { Treasures = items,
                TreasureStates = items.Select((i, index) => new TreasureState(i.Id, new OfficerTreasurePlacement(index < 5 ? 2 : 1))).ToArray() }
        };
        var h = new Harness(content);
        Assert.Equal(OriginalAiWorkEnd.PreparationFailed, h.Run(OriginalAiWork.GrantTreasure).End);
        Assert.Empty(h.Commands);
        content = content with { Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Righteousness = 5, Ambition = 11 } } : o).ToArray() };
        h = new Harness(content);
        Assert.Equal(OriginalAiWorkEnd.PreparationFailed, h.Run(OriginalAiWork.GrantTreasure).End);
    }

    [Theory]
    [InlineData(19, 60, false, true)]
    [InlineData(20, 60, false, false)]
    [InlineData(19, 61, false, false)]
    [InlineData(100, 60, true, true)]
    public void CaptiveConfiscationUsesRelationshipBandAndRecruitingLoyalty(int relation, int loyalty, bool unaffiliated, bool eligible)
    {
        var content = Fixture();
        content = content with
        {
            Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State.WithLoyalty(1, loyalty) with
                { OwnerId = unaffiliated ? null : 2, Status = OfficerStatus.Captive, SettlementId = 1 } } : o).ToArray(),
            Information = content.Information with { Relations = [new(1, 2, relation)],
                Treasures = [new(901, "item.a", 0, 10, null), new(902, "item.b", 0, 20, null)],
                TreasureStates = [new(901, new OfficerTreasurePlacement(5)), new(902, new OfficerTreasurePlacement(5))] }
        };
        var h = new Harness(content);
        Assert.Equal(eligible ? 1 : 0, h.Run(OriginalAiWork.ConfiscateTreasure).Submitted);
        if (eligible) Assert.Equal(901, Assert.IsType<ConfiscateTreasureCommand>(Assert.Single(h.Commands)).TreasureId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocalRecruitUsesTargetFirstMaximumAbilityOrderConsumesRejectedPairAndKeepsRawScoresAbove100(bool reject)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State.WithLoyalty(2, 20) with
                { Status = OfficerStatus.Captive, SettlementId = 1, BaseAbilities = new(110, 40, 40, 40) } } :
            o.State.Id == 6 ? o with { State = o.State with { Status = OfficerStatus.Free, OwnerId = null } } : o).ToArray() };
        var h = new Harness(content, reject: reject);
        var freePreview = h.Engine.GetPersonnelJourney(1, 1, 6, PersonnelJourneyKind.Recruit);
        Assert.True(freePreview.Available, freePreview.ToString());
        Assert.True(h.Engine.GetRecruitmentThreshold(1, 6) >= 20, h.Engine.GetRecruitmentThreshold(1, 6).ToString());
        var before = h.Engine.Snapshot;
        var report = h.Run(OriginalAiWork.RecruitLocal, 2);
        var commands = h.Commands.Cast<RecruitOfficersCommand>().ToArray();
        Assert.Equal(2, commands.Length);
        Assert.Equal(5, commands[0].TargetOfficerId);
        Assert.Equal(2, Assert.Single(commands[0].OfficerIds));
        Assert.True(h.Engine.GetRecruitmentThreshold(2, 5) > 100);
        Assert.NotEqual(Assert.Single(commands[0].OfficerIds), Assert.Single(commands[1].OfficerIds));
        Assert.NotEqual(commands[0].TargetOfficerId, commands[1].TargetOfficerId);
        Assert.Equal(reject ? 2 : 0, report.Rejected);
        if (reject) StateAssert.Equal(before, h.Engine.Snapshot);
        else Assert.Equal(2, h.Engine.Snapshot.Simulation.Tasks.Count(t => t.Kind == "personnel-recruit"));
    }

    [Fact]
    public void EnemyRecruitUsesStrategicSettlementOwnerLoyaltyOrderAndSeparatePoliticsFloor()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id is 5 or 6 ?
                o with { State = o.State.WithLoyalty(2, o.State.Id == 5 ? 90 : 20) } :
                o.State.Id == 2 ? o with { State = o.State with { BaseAbilities = new(50, 50, 44, 50) } } : o).ToArray() };
        var h = new Harness(content);
        var state = h.State with { Corps = [new(1, OriginalAiMode.TargetSettlement, null, 2)] };
        var preview = h.Engine.GetPersonnelJourney(1, 1, 6, PersonnelJourneyKind.Recruit);
        Assert.True(preview.Available, preview.ToString());
        Assert.Equal(1, h.Run(OriginalAiWork.RecruitEnemy, 1, state: state).Submitted);
        var recruit = Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands));
        Assert.Equal(6, recruit.TargetOfficerId);
        Assert.NotEqual(2, Assert.Single(recruit.OfficerIds));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(255)]
    public void InfeasibleRecruitmentConsumesEmptyBudgetWithoutCommandsDrawsOrStateChanges(int attempts)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id is 5 or 6
            ? o with { State = o.State.WithLoyalty(2, 20).WithLoyalty(1, 0) } : o).ToArray() };
        var h = new Harness(content, _ => throw new InvalidOperationException("Unassigned recruitment must not draw."));
        var before = h.Engine.Snapshot;
        var report = h.Run(OriginalAiWork.RecruitEnemy, attempts);
        Assert.Equal(OriginalAiWorkEnd.AttemptsExhausted, report.End);
        Assert.Equal(attempts, report.EmptyPlans);
        Assert.Equal(attempts, report.Attempts);
        Assert.Empty(h.Commands);
        StateAssert.Equal(before, h.Engine.Snapshot);
    }

    [Theory]
    [InlineData(49, 0, 1)]
    [InlineData(50, 74, 2)]
    [InlineData(50, 75, 2)]
    public void RecruitmentGroupGatesShortCircuitInOrder(int first, int second, int expectedDraws)
    {
        var content = Fixture();
        int calls = 0;
        var h = new Harness(content, maximum => { Assert.Equal(100, maximum); return calls++ == 0 ? first : second; });
        var state = h.State with { Forces = h.State.Forces.Select(f => f with { Group = f.ForceId == 1 ? OriginalAiGroup.ReducedActivity : OriginalAiGroup.Favored }).ToImmutableArray() };
        var report = h.Run(OriginalAiWork.RecruitEnemy, 1, state: state);
        Assert.Equal(expectedDraws, calls);
        Assert.Equal(first < 50 || second < 75 ? OriginalAiWorkEnd.ProbabilityFailed : OriginalAiWorkEnd.NoCandidates, report.End);
    }

    [Fact]
    public void SearchRequiresUndiscoveredPeopleAndDoesNotRequireAnAdviser()
    {
        var content = Fixture();
        content = content with
        {
            Forces = content.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 3 } : f).ToArray(),
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 3, Y = 3 }).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 3 ? o with { State = o.State with { Status = OfficerStatus.Strategist,
                BaseAbilities = new(50, 115, 70, 50) } } : o).Concat(Enumerable.Range(100, 4).Select(id => new OfficerInitialState($"officer.{id}",
                    new(id, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered }))).ToArray()
        };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        Assert.Equal(1, h.Run(OriginalAiWork.Search, 2).Submitted);
        Assert.Equal(3, Assert.IsType<SearchCommand>(Assert.Single(h.Commands)).DestinationId);
        Assert.All(h.Engine.Snapshot.Officers.Where(p => p.Status == OfficerStatus.Undiscovered), p =>
            Assert.Equal(before.Officers.Single(o => o.Id == p.Id), p));
        var unknown = new Harness(content with { Forces = content.Forces.Select(f => f with { AdviserId = null }).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 3 ? o with { State = o.State with { Status = OfficerStatus.Serving } } : o).ToArray() });
        Assert.Equal(1, unknown.Run(OriginalAiWork.Search).Submitted);
        Assert.Equal(3, Assert.IsType<SearchCommand>(Assert.Single(unknown.Commands)).DestinationId);
        var empty = new Harness(content with { Officers = content.Officers.Where(o => o.State.Status != OfficerStatus.Undiscovered).ToArray() });
        Assert.Equal(0, empty.Run(OriginalAiWork.Search).Submitted);
    }

    [Fact]
    public void SearchChecksJourneyLimitForTheChosenDestination()
    {
        var content = Fixture();
        content = content with { Forces = content.Forces.Select(f => f with { AdviserId = null }).ToArray(),
            Settlements = [.. content.Settlements, content.Settlements[0] with { Id = 3, X = 1537, Y = 1 }],
            Officers = [.. content.Officers, new("far", new(100, null, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Undiscovered })] };
        var h = new Harness(content);
        Assert.Equal(256, h.Engine.GetPersonnelJourney(1, 2, 3, PersonnelJourneyKind.Search, includeAdvice: false).DistanceDays);
        Assert.Equal(0, h.Run(OriginalAiWork.Search, 1).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(true, 1, true)]
    [InlineData(true, 10, false)]
    [InlineData(false, 1, true)]
    [InlineData(false, 10, false)]
    public void SearchUsesBuiltPlaceCorpsOrUnbuiltRegionsCity(bool built, int governingCorps, bool expected)
    {
        var content = Fixture();
        // The built port and its city belong to different corps, so a fallback to the city is observable.
        int cityCorps = built ? (governingCorps == 1 ? 10 : 1) : governingCorps;
        var city = content.Settlements[0] with { Id = 3, CorpsId = cityCorps, X = 3 };
        var port = city with { Id = 4, CorpsId = governingCorps, Kind = SettlementKind.Facility, X = 4 };
        var hidden = new OfficerInitialState("hidden", new(100, null, built ? 4 : null, new(50, 50, 50, 50), false)
            { Status = OfficerStatus.Undiscovered, RegionId = built ? null : 4 });
        content = content with
        {
            Information = content.Information with { Corps = [.. content.Information.Corps, new(10, 1, 2, new(1000, 5000))] },
            Settlements = built ? [.. content.Settlements, city, port] : [.. content.Settlements, city],
            RegionCityIds = new(content.RegionCityIds) { [3] = 3, [4] = 3 },
            RegionNameKeys = new(content.RegionNameKeys) { [3] = "city", [4] = "port-region" },
            UnbuiltPlaces = built ? [] : [new(4, port.Position)],
            Officers = [.. content.Officers, hidden]
        };
        var h = new Harness(content);
        Assert.Contains(4, h.Engine.GetSearchPlaces(1));
        Assert.Equal(expected ? 1 : 0, h.Run(OriginalAiWork.Search).Submitted);
        if (expected) Assert.Equal(4, Assert.IsType<SearchCommand>(Assert.Single(h.Commands)).DestinationId);
        else Assert.Empty(h.Commands);
    }

    [Fact]
    public void SearchDoesNotSelectTreasureOnlyPlacesOrAlreadyDiscoveredPeople()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with
            {
                Treasures = [new(901, "buried", 0, 10, null)],
                TreasureStates = [new(901, new RegionTreasurePlacement(1))]
            },
            Officers = content.Officers.Append(new OfficerInitialState("free", new(100, null, 1,
                new(50, 50, 50, 50), false) { Status = OfficerStatus.Free })).ToArray()
        };
        var h = new Harness(content);
        Assert.Equal(0, h.Run(OriginalAiWork.Search).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(0, 60, 41, 89, 2)]
    [InlineData(0, 59, 41, 89, 0)]
    [InlineData(0, 39, 41, 89, 1)]
    [InlineData(0, 40, 41, 89, 0)]
    [InlineData(0, 39, 40, 89, 0)]
    [InlineData(0, 39, 41, 90, 0)]
    [InlineData(1, 9, 0, 115, 1)]
    [InlineData(1, 10, 41, 89, 0)]
    public void PrisonerClassificationPreservesStrictThresholdsAndCurrentAbilityProtection(int threshold, int relation, int affinity, int maximum, int expected)
    {
        Assert.Equal((PrisonerDisposition)expected, OriginalAiPersonnel.Disposition(threshold, relation, affinity, new(maximum, 1, 1, 1)));
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void CpuPrisonerExecutionUsesReducedProbabilityAndExhaustedDrawsProduceOneEmptyAttempt(int roll, bool execute)
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Relations = [new(1, 2, 0)] },
            Officers = content.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State with { Status = OfficerStatus.Captive, SettlementId = 1 } } : o).ToArray()
        };
        var h = new Harness(content, _ => roll);
        var progress = h.Personnel.PreparePrisoners();
        Assert.Equal(new[] { 5 }, progress.Execute);
        progress = h.Personnel.Dispose(progress, 2);
        Assert.Equal(1, progress.Attempts);
        Assert.Equal(execute ? 0 : 1, progress.EmptyPlans);
        Assert.Equal(execute ? 1 : 0, progress.Submitted);
        Assert.Empty(progress.Execute);
        Assert.Equal(execute ? OfficerStatus.Dead : OfficerStatus.Captive, h.Engine.Snapshot.Officers.Single(p => p.Id == 5).Status);
    }

    [Theory]
    [InlineData(49, true)]
    [InlineData(50, false)]
    public void UnaffiliatedPrisonerUsesDefaultRelationAndPublicExileCommand(int roll, bool release)
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Append(new OfficerInitialState("prisoner", new(900, null, 1,
            new(50, 50, 50, 50), false) { Status = OfficerStatus.Captive, ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(1, 0) })).ToArray() };
        var h = new Harness(content, _ => roll);
        var progress = h.Personnel.PreparePrisoners();
        Assert.Equal(new[] { 900 }, progress.Release);
        progress = h.Personnel.Dispose(progress, 2);
        Assert.Equal(release ? 1 : 0, progress.Submitted);
        if (release) Assert.IsType<ExileOfficerCommand>(Assert.Single(h.Commands));
        Assert.Equal(release ? OfficerStatus.Free : OfficerStatus.Captive, h.Engine.Snapshot.Officers.Single(p => p.Id == 900).Status);
    }

    [Fact]
    public void QuotasCountServingOccupiedPersonnelExcludeCaptivesAndUseWideArithmetic()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = [content.Settlements[0] with { Soldiers = 100, DraftPopulation = 100, Wounded = 50, MerchantPresenceChance = 100 }, content.Settlements[1]],
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State with { Acted = true } } : o)
                .Append(new("prisoner", new(900, 2, 1, new(100, 100, 100, 100), false) { Status = OfficerStatus.Captive })).ToArray()
        };
        var h = new Harness(content);
        var geography = new OriginalAiGeography(content, null, h.Engine.Snapshot);
        Assert.Equal(3, OriginalAiStaffing.Quotas(h.Engine.Snapshot, 1, geography)[1]);
        Assert.Equal(3, OriginalAiStaffing.Counts(h.Engine.Snapshot, 1)[1]);
        Assert.Equal(1000, OriginalAiStaffing.Demand(1000, uint.MaxValue, uint.MaxValue, uint.MaxValue,
            (long)uint.MaxValue * 2 + uint.MaxValue / 2, 2));
        Assert.Equal(2, OriginalAiStaffing.Demand(0, 0, 0, 0, 0, 2));
    }

    [Fact]
    public void MovementConsumesOnlySelectedSourceAndCurrentDestinationThenPublishesJourneys()
    {
        var content = Fixture();
        var city = content.Settlements[0];
        content = content with
        {
            Settlements = content.Settlements.Concat(Enumerable.Range(3, 4).Select(id => city with { Id = id, X = id, Y = id })).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State with { SettlementId = 3 } } : o)
                .Append(new("extra", content.Officers[1].State with { Id = 900, SettlementId = 4 })).ToArray()
        };
        var h = new Harness(content);
        var quotas = new Dictionary<int, long> { [1] = 1, [3] = 1, [4] = 0, [5] = 1, [6] = 1 };
        Assert.Equal(2, h.Run(OriginalAiWork.MoveOfficers, 5, quotas).Submitted);
        var moves = h.Commands.Cast<MoveOfficersCommand>().ToArray();
        Assert.Equal(new[] { 5, 6 }, moves.Select(m => m.DestinationId));
        Assert.Equal(2, moves.SelectMany(m => m.OfficerIds).Distinct().Count());
        Assert.Equal(1, OriginalAiStaffing.Counts(h.Engine.Snapshot, 1)[3]);
        Assert.DoesNotContain(4, OriginalAiStaffing.Counts(h.Engine.Snapshot, 1).Keys);
        Assert.All(h.Engine.Snapshot.Simulation.Tasks, t => Assert.Equal("personnel-move", t.Kind));
    }

    [Fact]
    public void EmptyCitiesBorrowWithoutSurplusButNeverEmptyTheSource()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Concat(Enumerable.Range(3, 3)
                .Select(id => content.Settlements[0] with { Id = id, X = id, Y = id })).ToArray()
        };
        var h = new Harness(content);
        var quotas = new Dictionary<int, long> { [1] = 3, [3] = 1, [4] = 1, [5] = 1 };
        var report = h.Run(OriginalAiWork.MoveOfficers, 255, quotas);
        Assert.Equal(2, report.Submitted);
        Assert.Equal(1, report.EmptyPlans);
        var moves = h.Commands.Cast<MoveOfficersCommand>().ToArray();
        Assert.Equal(new[] { 3, 4 }, moves.Select(m => m.DestinationId));
        Assert.All(moves, m => Assert.Single(m.OfficerIds));
        Assert.Equal(2, moves.SelectMany(m => m.OfficerIds).Distinct().Count());
        Assert.Equal(1, OriginalAiStaffing.Counts(h.Engine.Snapshot, 1)[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmergencyMovementSkipsUnavailableSurplusAndDoesNotSkipNextDestination(bool reject)
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Concat(Enumerable.Range(3, 3)
                .Select(id => content.Settlements[0] with { Id = id, X = id, Y = id })).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Acted = true } } :
                o.State.Id is 2 or 3 ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray()
        };
        var h = new Harness(content, reject: reject);
        var quotas = new Dictionary<int, long> { [1] = 0, [3] = 2, [4] = 1, [5] = 1 };
        var report = h.Run(OriginalAiWork.MoveOfficers, 255, quotas);
        var moves = h.Commands.Cast<MoveOfficersCommand>().ToArray();
        Assert.Equal(reject ? 2 : 1, moves.Length);
        Assert.Equal(4, moves[0].DestinationId);
        Assert.All(moves, m => Assert.Single(m.OfficerIds));
        if (reject)
        {
            Assert.Equal(5, moves[1].DestinationId);
            Assert.Equal(2, report.Rejected);
            Assert.Equal(2, OriginalAiStaffing.Counts(h.Engine.Snapshot, 1)[3]);
        }
        else
        {
            Assert.Equal(1, report.EmptyPlans);
            Assert.Equal(1, OriginalAiStaffing.Counts(h.Engine.Snapshot, 1)[3]);
        }
    }

    [Fact]
    public void RecruitmentForecastIsPureAndUsesTheResolutionThreshold()
    {
        var content = Fixture();
        content = content with { Officers = content.Officers.Select(o => o.State.Id == 5 ?
            o with { State = o.State.WithLoyalty(2, 20) } : o).ToArray() };
        var h = new Harness(content);
        var before = h.Engine.Snapshot;
        int threshold = h.Engine.GetRecruitmentThreshold(2, 5);
        Assert.Equal(threshold, h.Engine.GetRecruitmentThreshold(2, 5));
        StateAssert.Equal(before, h.Engine.Snapshot);
        Assert.Equal(1, h.Run(OriginalAiWork.RecruitEnemy, 1).Submitted);
        h.Engine.EndControl(new("player"));
        h.Engine.EndControl(new("ai:2"));
        var result = h.Engine.AdvanceXun();
        var resolved = Assert.Single(result.Events.OfType<RecruitmentResolvedEvent>());
        Assert.Equal(threshold, resolved.Threshold);
        Assert.Equal(5, resolved.TargetOfficerId);
    }

    private static ScenarioInitialState OrganizationFixture()
    {
        var content = Fixture();
        var settlements = content.Settlements.Concat(Enumerable.Range(3, 7).Select(id => content.Settlements[0] with
            { Id = id, X = id, Y = id, Soldiers = 0, DraftPopulation = 0 })).ToArray();
        return content with
        {
            Settlements = settlements.Select(s => s with { Soldiers = 0, DraftPopulation = 0, Morale = 0 }).ToArray(),
            CityProvinceIds = settlements.ToDictionary(s => s.Id, s => s.Id is 6 or 7 ? 1 : s.Id is 8 or 9 ? 2 : 0),
            ProvinceNameKeys = new() { [0] = "province.0", [1] = "province.1", [2] = "province.2" },
            RegionCityIds = settlements.ToDictionary(s => s.Id, s => s.Id),
            RegionNameKeys = settlements.ToDictionary(s => s.Id, s => $"region.{s.Id}"),
            CityConnections = [new(6, 2), new(8, 2)],
            Officers = content.Officers.Concat(Enumerable.Range(3, 7).Select(id => new OfficerInitialState($"officer.{100 + id}",
                content.Officers[1].State with { Id = 100 + id, SettlementId = id, IsCommander = true }))).ToArray()
        };
    }

    [Fact]
    public void OrganizationCreatesMultipleRegionsWithCurrentResourceSharesAndChosenGovernors()
    {
        var content = OrganizationFixture();
        var h = new Harness(content);
        bool Submit(GameCommand command)
        {
            h.Commands.Add(command);
            var result = h.Engine.Execute(new("player"), command);
            Assert.True(result.Submission.Accepted, result.Submission.Rejection.ToString());
            return true;
        }
        var before = h.Engine.Snapshot;
        var report = OriginalAiStaffing.Organize(h.Engine, content, 1, new(content, null, before), Submit);
        Assert.Equal(2, report.Submitted);
        var children = h.Engine.Snapshot.Corps.Where(c => c.OwnerId == 1 && !c.IsRoot).ToArray();
        Assert.Equal(new int?[] { 106, 108 }, children.Select(c => c.LeaderId));
        Assert.Equal(new uint[] { 12500, 12500 }, children.Select(c => c.Treasury.Food));
        Assert.Equal(10000UL, h.Engine.Snapshot.Corps.Where(c => c.OwnerId == 1).Aggregate(0UL, (sum, c) => sum + c.Treasury.Money));
        Assert.Equal(50000UL, h.Engine.Snapshot.Corps.Where(c => c.OwnerId == 1).Aggregate(0UL, (sum, c) => sum + c.Treasury.Food));
        Assert.All(h.Commands, c => Assert.NotNull(Assert.IsType<CreateCorpsCommand>(c).GovernorId));
    }

    [Fact]
    public void ProductionAppendsNewCorpsAndRecomputesRootQuotasBeforeSameXunMovementAndReplays()
    {
        var content = OrganizationFixture();
        var initial = new Harness(content).Engine.Snapshot;
        var session = GameSession.Restore(content, new(initial, [], [], 0) { OriginalAi = OriginalAiState.Create(content) }, GameSession.EngineFactory(content));
        // Explicitly delegate the root: descendants created by its public command must get a turn too.
        session.ConfigureCompanion(new() { AllowDelegatedCorpsOrders = true, PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        var result = session.Apply(session.Request(new EndControlOperation(), "player"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(2, result.Events.OfType<CorpsCreatedEvent>().Count());
        var children = session.Snapshot.Corps.Where(c => c.OwnerId == 1 && !c.IsRoot).ToArray();
        Assert.Equal(2, children.Length);
        foreach (var child in children)
        {
            Assert.Contains(session.LastOriginalAiWork, r => r.CorpsId == child.Id && r.Work == OriginalAiWork.MoveOfficers);
            Assert.Contains(session.OriginalAi.Corps, c => c.CorpsId == child.Id);
        }
        Assert.Null(session.OriginalAi.Continuation);
        Assert.DoesNotContain(result.Events.OfType<TaskStartedEvent>(), e => e.Task.ForceId == 1 && e.Task.ControllerId == "corps:1" &&
            children.Any(c => session.Snapshot.Settlements.Any(s => s.Id == e.Task.Journey?.DestinationPlaceId && s.CorpsId == c.Id)));
        var restored = SaveService.Decode(SaveService.Encode(session), content);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }

    [Fact]
    public void DissolvedQueuedCorpsAreRemovedAndRootSeesTheirTerritoryInTheSamePass()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Append(content.Settlements[0] with { Id = 3, X = 3, Y = 3, CorpsId = 10 }).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id == 2 ? o with { State = o.State with { Status = OfficerStatus.Governor, SettlementId = 3 } } : o).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Append(new(10, 1, 2, new(1000, 2000))
                { }).ToArray() }
        };
        var initial = new Harness(content).Engine.Snapshot;
        var session = GameSession.Restore(content, new(initial, [], [], 0) { OriginalAi = OriginalAiState.Create(content),
            PlayerForceController = ControllerKind.Player }, GameSession.EngineFactory(content));
        session.ConfigureCompanion(new() { PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full });
        var result = session.Apply(session.Request(new EndControlOperation(), "player"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Single(result.Events.OfType<CorpsDissolvedEvent>());
        Assert.DoesNotContain(session.Snapshot.Corps, c => c.Id == 10);
        Assert.DoesNotContain(session.LastOriginalAiWork, r => r.CorpsId == 10);
        Assert.Equal(1, session.Snapshot.Settlements.Single(s => s.Id == 3).CorpsId);
        Assert.Contains(session.LastOriginalAiWork, r => r.CorpsId == 1 && r.Work == OriginalAiWork.MoveOfficers);
    }

    [Fact]
    public void AutomaticExecutionPausesForPlayerSuccessionAndResumesTheRemainingWorkExactlyOnce()
    {
        var content = Fixture();
        content = content with
        {
            Information = content.Information with { Relations = [new(1, 2, 0)] },
            Officers = content.Officers.Select(o => o.State.Id == 1 ? o with { State = o.State with { Status = OfficerStatus.Captive, SettlementId = 2 } } : o).ToArray(),
            OriginalAi = content.OriginalAi with { WorkRules = content.OriginalAi.WorkRules.ToImmutableDictionary(p => p.Key,
                p => p.Value with { OpeningWaitDays = p.Key == OriginalAiWork.DisposePrisoner ? 0 : 100000 }) }
        };
        var initial = new Harness(content).Engine.Snapshot;
        const ulong runSeed = 9210881921195698695UL;
        var stream = new StableRandom(StableRandom.DeriveSeed(runSeed, "original-ai:2:68040"));
        Assert.Equal(0UL, stream.NextUInt64() % 100);
        initial = initial with { Simulation = initial.Simulation with { RunSeed = runSeed } };
        var session = GameSession.Restore(content, new(initial, [], [], 0) { OriginalAi = OriginalAiState.Create(content) }, GameSession.EngineFactory(content));
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(new EndControlOperation(), "player")).Disposition);
        var result = session.Apply(session.Request(new EndControlOperation(), "ai:2"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(SimulationBoundary.AwaitingDecision, session.Snapshot.Simulation.Boundary);
        var cursor = Assert.IsType<OriginalAiContinuation>(session.OriginalAi.Continuation);
        Assert.Equal(1, cursor.Prisoners!.Submitted);
        Assert.Equal(SaveFailure.NotStable, Assert.Throws<SaveException>(() => SaveService.Encode(session)).Failure);
        long sequence = session.Snapshot.Simulation.NextSequence;
        var command = new ChooseExecutionSuccessorCommand(Guid.NewGuid(), 1, sequence, 1, 2);
        var request = session.Request(new CommandOperation(command), "player", command.CommandId);
        result = session.Apply(request);
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Null(session.OriginalAi.Continuation);
        Assert.Equal(OfficerStatus.Dead, session.Snapshot.Officers.Single(p => p.Id == 1).Status);
        Assert.Equal(2, session.Snapshot.Forces.Single(f => f.Id == 1).LeaderId);
        Assert.Single(result.Events.OfType<ControlEndedEvent>());
        Assert.DoesNotContain(result.Events, e => e is StageCompletedEvent);
        Assert.DoesNotContain(session.LastOriginalAiWork, r => r.Work == OriginalAiWork.Offices);
        Assert.Contains(session.LastOriginalAiWork, r => r.Work == OriginalAiWork.GrantTreasure);
        Assert.Equal(1, session.LastOriginalAiWork.Single(r => r.Work == OriginalAiWork.DisposePrisoner).Submitted);
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
    }

    [Fact]
    public void DelegatedChildPersonnelCannotUseDirectRootPeopleOrTreasury()
    {
        var content = Fixture();
        content = content with
        {
            Settlements = content.Settlements.Concat(new[] { 3, 4 }.Select(id => content.Settlements[0] with { Id = id, X = id, Y = id, CorpsId = 10 })).ToArray(),
            Officers = content.Officers.Select(o => o.State.Id is 2 or 3 ? o with { State = o.State.WithLoyalty(1, 70) with
                { SettlementId = 3, Status = o.State.Id == 2 ? OfficerStatus.Governor : OfficerStatus.Serving } } : o).ToArray(),
            Information = content.Information with { Corps = content.Information.Corps.Append(new(10, 1, 2, new(5000, 3000))
                { }).ToArray() }
        };
        var initial = new Harness(content).Engine.Snapshot;
        var session = GameSession.Restore(content, new(initial, [], [], 0) { OriginalAi = OriginalAiState.Create(content) }, GameSession.EngineFactory(content));
        var root = session.Snapshot.Corps.Single(c => c.Id == 1);
        var result = session.Apply(session.Request(new EndControlOperation(), "player"));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        Assert.Equal(root.Treasury, session.Snapshot.Corps.Single(c => c.Id == 1).Treasury);
        Assert.False(session.Snapshot.Officers.Single(p => p.Id == 1).Acted);
        Assert.All(session.LastOriginalAiWork, r => Assert.Equal(10, r.CorpsId));
        Assert.DoesNotContain(result.Events.OfType<ResourceChangedEvent>(), e => e.Account == new ResourceAccount(ResourceOwnerKind.Corps, 1));
        Assert.All(result.Events.OfType<TaskStartedEvent>(), e => Assert.Contains(e.Task.OfficerId, new[] { 2, 3 }));
    }

    [Fact]
    public void FailedAdvanceRollsBackCreatedCorpsPersonnelStrategyAndCommandIdentity()
    {
        var content = OrganizationFixture();
        var rules = new FailAfterOrganization
        {
            Personnel = new(content.Settlements.Select(s => new PersonPlace(s.Id, s.Position)), content.RegionCityIds,
                content.CityConnections, content.CityProvinceIds)
        };
        var session = GameSession.Start(content, 190, world => new SimulationEngine(world, rules), playerForceController: ControllerKind.Automatic);
        var before = session.Capture();
        var request = session.Request(new AdvanceOperation());
        Assert.Throws<InvalidOperationException>(() => session.Apply(request));
        Assert.True(rules.SawCreatedCorps);
        StateAssert.Equal(before, session.Capture());
        Assert.Empty(session.LastOriginalAiWork);
        Assert.Equal(request.Sequence, session.Request(new AdvanceOperation()).Sequence);
    }

    private sealed class FailAfterOrganization : SimulationRules
    {
        internal bool SawCreatedCorps { get; private set; }
        internal override void ApplyStage(ResolutionStage stage, WorldMutation world, List<DomainEvent> events)
        {
            if (stage != ResolutionStage.BeforeDailyCommands) return;
            SawCreatedCorps = world.Corps.Count > 2;
            throw new InvalidOperationException("Injected failure after personnel and organization work.");
        }
    }
}
