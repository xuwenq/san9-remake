using System.Collections.Immutable;
using San9.Application.AI;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class OriginalDomesticWorkTests
{
    [Fact]
    public void EnhancedRecruitmentUsesOnlyWorkingCashAndKeepsTheBestTrainerAvailable()
    {
        var site = Site(1, [1, 2, 3], 9000);
        var input = Input(site) with { Money = 115, SalaryDemand = 100, RationDays = 90,
            Abilities = Abilities((1, new(100, 50, 50, 100)), (2, new(80, 70, 60, 90)), (3, new(50, 50, 50, 70))) };
        var commands = new List<DevelopmentCommand>();
        EnhancedMobilization.Develop(DomesticActivity.Recruit, 1, () => input, command => { commands.Add(command); return true; });
        var recruit = Assert.Single(commands);
        Assert.Equal(150u, recruit.RecruitAmount);
        Assert.Equal(new[] { 2 }, recruit.OfficerIds);

        input = input with { Food = 300, RationDemand = 500 };
        EnhancedMobilization.Develop(DomesticActivity.Recruit, 1, () => input,
            _ => throw new InvalidOperationException("An army already short of rations cannot add another garrison."));
    }

    [Fact]
    public void EnhancedTradeSellsOnlyTheFundingGapAndKeepsTheFrontlineCommander()
    {
        var site = Site(1, [1, 2, 3], 9000) with { HasFrontierInCity = true };
        var input = Input(site) with { Money = 1000, SalaryDemand = 500, Food = 600000, RationDemand = 100000,
            Abilities = Abilities((1, new(95, 80, 90, 99)), (2, new(60, 70, 90, 60)), (3, new(40, 50, 70, 40))) };
        var trade = EnhancedMobilization.Trade(input, 5, 12000, 30000);
        Assert.Equal(new OriginalFoodTradePlan(FoodTradeDirection.Sell, 3250), trade);
        Assert.Equal(new[] { 2, 3 }, EnhancedMobilization.Traders(site, input));
        Assert.Null(EnhancedMobilization.Trade(input with { Food = 110000 }, 5, 12000, 30000));
        Assert.Null(EnhancedMobilization.Trade(input with { Money = 1650 }, 5, 12000, 30000));
    }

    [Fact]
    public void EnhancedRecruitmentOmitsAnExtraOfficerWhoWouldLowerTheRecruitCount()
    {
        var site = Site(1, [1, 2, 3, 4], 9000);
        var input = Input(site) with { RationDays = 90,
            Abilities = Abilities((1, new(100, 50, 50, 100)), (2, new(80, 70, 60, 90)),
                (3, new(50, 50, 50, 70)), (4, new(40, 40, 40, 10))) };
        var commands = new List<DevelopmentCommand>();
        EnhancedMobilization.Develop(DomesticActivity.Recruit, 1, () => input, command => { commands.Add(command); return true; });
        var recruit = Assert.Single(commands);
        Assert.Equal(new[] { 2, 3 }, recruit.OfficerIds);
        Assert.Equal(3999u, recruit.RecruitAmount);
    }

    [Fact]
    public void EnhancedTradeKeepsTheOnlyFrontierOfficerUnlessRationsRunShort()
    {
        var site = Site(1, [1]) with { HasFrontierInCity = true };
        var input = Input(site) with { RationDemand = 500, Food = 500 };
        Assert.Empty(EnhancedMobilization.Traders(site, input));
        Assert.Equal(new[] { 1 }, EnhancedMobilization.Traders(site, input with { Food = 499 }));
    }

    [Theory]
    [InlineData(9000, 1)]
    [InlineData(0, 2)]
    public void EnhancedTradeUsesTheSmallestCrewThatCanBuyTheRequestedGrain(int initialFood, int expectedCrew)
    {
        var content = G01ScenarioTests.Fixture();
        content = content with
        {
            Settlements = [content.Settlements[0] with { MerchantPresenceChance = 100 }, content.Settlements[1]],
            Information = content.Information with { Corps = content.Information.Corps.Select(c =>
                c.Id == 1 ? c with { Treasury = new(30000, (uint)initialFood) } : c).ToArray() }
        };
        var engine = GameSession.EngineFactory(content)(WorldState.Restore(GameSession.Start(content, 190).Snapshot));
        var projection = new OriginalAiProjection(engine, content, 1, new OriginalAiGeography(content, null, engine.Snapshot), true);
        var input = projection.Domestic();
        var site = Assert.Single(input.Sites) with { HasFrontierInCity = true };
        input = input with { RationDemand = 500, Sites = [site] };
        var report = OriginalAiEconomy.Trade(1, 1, () => input, () => engine.Snapshot,
            (place, people, direction) => engine.GetFoodTradeQuote(1, place, people, direction),
            (place, people, plan) =>
            {
                long sequence = engine.Snapshot.Simulation.NextSequence;
                return engine.Execute(new("player"), new FoodTradeCommand(SimulationIdentity.Command(sequence, 1),
                    1, sequence, place, people, plan.Direction, plan.FoodAmount)).Submission.Accepted;
            }, mobilize: true);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(10500u, projection.Domestic().Food);
        Assert.Equal(expectedCrew, engine.Snapshot.Officers.Count(p => p.OwnerId == 1 && p.Acted));
        Assert.False(engine.Snapshot.Officers.Single(p => p.Id == 1).Acted);
    }

    [Fact]
    public void EnhancedRecruitmentCanRebuildAnEmptyCityAndLeaveATrainerForTheNewGarrison()
    {
        var old = Site(1, [1, 2], 50000);
        var captured = Site(2, [3, 4], 3000);
        captured = captured with { Settlement = captured.Settlement with
            { Soldiers = 0, UnavailableActivities = [DomesticActivity.Train] } };
        var input = Input(old, captured) with { Abilities = Abilities(
            (1, new(100, 60, 60, 60)), (2, new(40, 60, 60, 10)),
            (3, new(100, 60, 60, 80)), (4, new(40, 60, 60, 100))) };
        var orders = new List<DevelopmentCommand>();
        EnhancedMobilization.Develop(DomesticActivity.Recruit, 1, () => input, order => { orders.Add(order); return true; });
        var order = Assert.Single(orders);
        Assert.Equal(2, order.SettlementId);
        Assert.Equal(3000u, order.RecruitAmount);
        Assert.Equal(new[] { 4 }, order.OfficerIds);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(21, 1)]
    public void EnhancedPatrolFavorsExtraDraftOnlyBeforeAnActiveQuarterlyUpdate(int startDay, int expectedCity)
    {
        var world = new WorldSnapshot(new(190, 3, 21), new(new(190, 3, startDay), 17))
        {
            Settlements = [
                new(1, 1, 10000, 100, 100, 90, 200, 0, 0, 0, 0) { Population = 500000 },
                new(2, 1, 10000, 100, 100, 90, 500, 0, 0, 0, 0) { Population = 500000 }]
        };
        var first = Site(1, [1]);
        var input = Input(first with { Settlement = first.Settlement with { PublicOrder = 200 } },
            Site(2, [2, 3, 4, 5, 6]));
        input = input with { Abilities = input.Abilities.SetItem(1, new(60, 0, 60, 60)) };
        var orders = new List<DevelopmentCommand>();
        EnhancedMobilization.Develop(DomesticActivity.Patrol, 1, () => input, order => { orders.Add(order); return true; }, world);
        Assert.Equal(expectedCity, Assert.Single(orders).SettlementId);
    }

    [Fact]
    public void EnhancedTrainingLeavesPatrolStaffBeforeQuarterEndWhenCombatReady()
    {
        var world = new WorldSnapshot(new(190, 3, 21), new(new(190, 1, 1), 17));
        var site = Site(1, [1, 2]);
        var input = Input(site with { Settlement = site.Settlement with { Morale = 90 } }) with
            { Abilities = Abilities((1, new(100, 100, 70, 70)), (2, new(85, 50, 70, 70))) };
        var orders = new List<DevelopmentCommand>();
        EnhancedMobilization.Develop(DomesticActivity.Train, 1, () => input, order => { orders.Add(order); return true; }, world);
        Assert.Equal(new[] { 2 }, Assert.Single(orders).OfficerIds);
    }

    [Fact]
    public void EnhancedTradeFundsPendingRewardsOnlyFromTheRootAccount()
    {
        var world = new WorldSnapshot(new(190, 3, 21), new(new(190, 1, 1), 17))
        {
            Forces = [new(1, 50) { LeaderId = 1 }],
            Settlements = [new(1, 1, 10000, 100, 100, 90, 200, 0, 0, 0, 0)],
            Corps = [new(1, 1, 1, new(2000, 600000)) { IsRoot = true }],
            Officers = [new OfficerState(1, 1, 1, default, false).WithLoyalty(1, 80),
                new OfficerState(2, 1, 1, default, false).WithLoyalty(1, 80),
                new OfficerState(3, 1, 1, default, false) { RewardedThisXun = true }.WithLoyalty(1, 80)]
        };
        var site = Site(1, [1, 2, 3]);
        var input = Input(site) with { Money = 2000, Food = 600000, RationDemand = 100000 };
        Assert.Equal(new OriginalFoodTradePlan(FoodTradeDirection.Sell, 500),
            EnhancedMobilization.Trade(input, 5, 12000, 30000, world));
        var child = input with { Sites = [site with { Settlement = site.Settlement with { AccountId = 2 } }] };
        Assert.Null(EnhancedMobilization.Trade(child, 5, 12000, 30000, world));
    }

    [Fact]
    public void EnhancedRecruitmentAndTradeCoverTheSkippedOpeningHarvest()
    {
        var world = new WorldSnapshot(new(190, 6, 21), new(new(190, 6, 21), 17));
        var input = Input(Site(1, [1, 2])) with { Food = 900, RationDays = 10, RationDemand = 200 };
        var report = EnhancedMobilization.Develop(DomesticActivity.Recruit, 1, () => input, _ => true, world);
        Assert.Empty(report.Steps);
        Assert.Equal(new OriginalFoodTradePlan(FoodTradeDirection.Buy, 16500),
            EnhancedMobilization.Trade(input, 5, 30000, 30000, world));
    }

    [Fact]
    public void PatrolFiltersIntelligenceButRollsPoliticsAndStopsAfterHalfOfOriginalPool()
    {
        var input = Input(Site(1, [8, 3, 9, 2])) with
        {
            Abilities = Abilities((8, new(0, 100, 0, 0)), (3, new(0, 90, 100, 0)),
                (9, new(0, 34, 100, 0)), (2, new(0, 0, 100, 0))),
        };
        int draws = 0;
        var command = Assert.Single(Commands(input, DomesticActivity.Patrol, () => { draws++; return 0; }));
        Assert.Equal(new[] { 3 }, command.OfficerIds);
        Assert.Equal(2, draws);
    }

    [Fact]
    public void SpecializationAdjustmentAndStableTiesDetermineWhoIsChecked()
    {
        var input = Input(Site(1, [90, 4, 2, 1])) with
        {
            Abilities = Abilities((90, new(0, 0, 80, 0)), (4, new(100, 100, 85, 100)),
                (2, new(0, 0, 80, 0)), (1, new(0, 0, 80, 0))),
        };
        // Specialized 80 has key 79, generalist 85 has key 77. The equal-key
        // officers retain collector order, rather than being sorted by entity ID.
        Assert.Equal(new[] { 90, 2 }, Assert.Single(Commands(input, DomesticActivity.Commerce)).OfficerIds);
    }

    [Fact]
    public void FailedRollsKeepTheLocalCheckBudgetAndContinueToTheNextCity()
    {
        var input = Input(Site(1, [1, 2, 3, 4]), Site(2, [5])) with
        {
            Abilities = Enumerable.Range(1, 5).ToImmutableDictionary(id => id,
                id => id == 5 ? new OfficerAbilities(100, 100, 100, 100) : new(50, 50, 50, 50)),
        };
        int draws = 0, submits = 0;
        var result = OriginalDomesticWork.Run(DomesticActivity.Commerce, 10, () => input,
            () => { draws++; return 99; }, _ => { submits++; return true; });
        Assert.Equal(OriginalDomesticEnd.NoCandidates, result.End);
        Assert.Equal(new[] { OriginalDomesticAttempt.PreparationFailed, OriginalDomesticAttempt.Submitted }, result.Steps.Select(s => s.Outcome));
        Assert.True(result.Steps[0].ProbabilityFailed);
        Assert.Equal(3, draws);
        Assert.Equal(1, submits);
    }

    [Theory]
    [InlineData(DomesticActivity.Patrol)]
    [InlineData(DomesticActivity.Commerce)]
    [InlineData(DomesticActivity.Cultivation)]
    [InlineData(DomesticActivity.Repair)]
    [InlineData(DomesticActivity.Recruit)]
    [InlineData(DomesticActivity.Train)]
    public void IncapableFirstCityDoesNotConsumeTheOnlyAttemptForAStaffedCity(DomesticActivity activity)
    {
        var first = Site(1, [1], 2000) with { HasExpandedFrontier = true };
        var input = Input(first, Site(2, [2])) with
        {
            Sites = [first with { Settlement = first.Settlement with { Morale = 90 } },
                Site(2, [2]) with { Settlement = Site(2, [2]).Settlement with { Morale = 90 } }],
            Abilities = Abilities((1, new(0, 0, 0, 0)), (2, new(100, 100, 100, 100))),
        };
        var submitted = new List<DevelopmentCommand>();
        var result = OriginalDomesticWork.Run(activity, 1, () => input, () => 0,
            command => { submitted.Add(command); return true; });
        Assert.Equal(2, Assert.Single(submitted).SettlementId);
        Assert.Equal(OriginalDomesticAttempt.PreparationFailed, result.Steps[0].Outcome);
        Assert.Equal(OriginalDomesticAttempt.Submitted, result.Steps[1].Outcome);
    }

    [Fact]
    public void AbilityThresholdUsesUnfilteredPoolSizeAndIncludesThirtyFive()
    {
        var input = Input(Site(1, [1, 2, 3, 4, 5, 6])) with
        {
            Abilities = Enumerable.Range(1, 6).ToImmutableDictionary(id => id,
                id => new OfficerAbilities(0, 0, id <= 3 ? 35 : 34, 0)),
        };
        Assert.Equal(new[] { 1, 2, 3 }, Assert.Single(Commands(input, DomesticActivity.Cultivation)).OfficerIds);
    }

    [Fact]
    public void GuaranteedProbabilitiesStillDrawAndSelectionStopsAtFive()
    {
        var ids = Enumerable.Range(1, 20).ToImmutableArray();
        var input = Input(Site(1, ids)) with
        {
            Abilities = ids.ToImmutableDictionary(id => id, _ => new OfficerAbilities(200, 200, 200, 200)),
        };
        int draws = 0;
        Assert.Equal(5, Assert.Single(Commands(input, DomesticActivity.Repair, () => { draws++; return 99; })).OfficerIds.Length);
        Assert.Equal(5, draws);
    }

    [Fact]
    public void CandidateOrderingUsesWidePopulationScoreAndStableTies()
    {
        var input = Input(Site(90, [1], uint.MaxValue), Site(2, [2], uint.MaxValue), Site(1, [3], 1));
        Assert.Equal(new[] { 90, 2, 1 }, Commands(input, DomesticActivity.Commerce).Select(c => c.SettlementId));
    }

    [Theory]
    [InlineData(DomesticActivity.Repair)]
    [InlineData(DomesticActivity.Train)]
    public void RelationBonusPrecedesLargerUnprioritizedGap(DomesticActivity activity)
    {
        var first = Site(1, [1]);
        var second = Site(2, [2]) with { HasExpandedFrontier = true };
        first = first with { Settlement = first.Settlement with { Morale = 1, Durability = 0 } };
        second = second with { Settlement = second.Settlement with { Morale = 99, Durability = 99 } };
        Assert.Equal(new[] { 2, 1 }, Commands(Input(first, second), activity).Select(c => c.SettlementId));
    }

    [Fact]
    public void RecruitmentPrioritizesPopulationWithRelationBonusAndSelectsFiveWithoutRolling()
    {
        var input = Input(Site(1, [1, 2, 3, 4, 5, 6], 499999), Site(2, [7], 1) with { HasFrontierInCity = true });
        input = input with { Sites = input.Sites.Select(s => s with
            { Settlement = s.Settlement with { Morale = 90 } }).ToImmutableArray() };
        var commands = Commands(input, DomesticActivity.Recruit, () => throw new InvalidOperationException());
        Assert.Equal(new[] { 2, 1 }, commands.Select(c => c.SettlementId));
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, commands[1].OfficerIds);
    }

    [Fact]
    public void TrainingUsesWarWithoutMinimumAbilityOrMoneyReserve()
    {
        var input = Input(Site(1, [1, 2])) with { Money = 0,
            Abilities = Abilities((1, new(34, 100, 100, 100)), (2, new(0, 100, 100, 100))) };
        Assert.Equal(new[] { 1 }, Assert.Single(Commands(input, DomesticActivity.Train, () => 33)).OfficerIds);
        Assert.Empty(Commands(input, DomesticActivity.Train, () => 34));
    }

    [Theory]
    [InlineData(9999, 89, 2000, 2501, true, true)]
    [InlineData(10000, 89, 2000, 2501, true, false)]
    [InlineData(10000, 90, 2000, 2501, true, true)]
    [InlineData(499999, 90, 2000, 2501, true, true)]
    [InlineData(500000, 90, 2000, 2501, true, false)]
    [InlineData(10000, 90, 1999, 2501, true, false)]
    [InlineData(10000, 90, 2000, 2500, true, false)]
    [InlineData(10000, 90, 2000, 2501, false, false)]
    public void RecruitmentUsesStrictGatesAndIntegerReserve(uint soldiers, int morale, uint money,
        uint food, bool allowed, bool expected)
    {
        var site = Site(1, [1]) with { Settlement = Site(1, [1]).Settlement with { Soldiers = soldiers, Morale = morale } };
        var input = Input(site) with { Money = money, Food = food, SalaryDemand = 1000, RationDemand = 1001,
            RecruitmentAllowed = allowed };
        Assert.Equal(expected, Commands(input, DomesticActivity.Recruit,
            () => throw new InvalidOperationException("Recruitment must not roll.")).Count > 0);
    }

    [Fact]
    public void RejectionConsumesTargetAndAttemptWithoutDebitingPrivateFunds()
    {
        var input = Input(Site(1, [1]), Site(2, [2]));
        var visited = new List<int>();
        var result = OriginalDomesticWork.Run(DomesticActivity.Commerce, 2, () => input, () => 0,
            c => { visited.Add(c.SettlementId); return false; });
        Assert.Equal(new[] { 1, 2 }, visited);
        Assert.All(result.Steps, s => Assert.Equal(OriginalDomesticAttempt.Rejected, s.Outcome));
        Assert.Equal(OriginalDomesticEnd.NoCandidates, result.End);
        visited.Clear();
        result = OriginalDomesticWork.Run(DomesticActivity.Commerce, 1, () => input, () => 0,
            c => { visited.Add(c.SettlementId); return false; });
        Assert.Equal(new[] { 1 }, visited);
        Assert.Equal(OriginalDomesticEnd.AttemptsExhausted, result.End);
    }

    [Fact]
    public void NextCandidateSeesActualFundsAndPersonnelAfterSubmission()
    {
        var input = Input(Site(1, [1]), Site(2, [2])) with { Money = 300 };
        int submitted = 0;
        var result = OriginalDomesticWork.Run(DomesticActivity.Commerce, 10, () => input, () => 0, _ =>
        {
            submitted++;
            input = input with { Money = 249 };
            return true;
        });
        Assert.Equal(1, submitted);
        Assert.Equal(OriginalDomesticEnd.ReserveReached, result.End);

        input = Input(Site(1, [1]), Site(2, [2]), Site(3, [3]));
        result = OriginalDomesticWork.Run(DomesticActivity.Commerce, 10, () => input, () => 0, _ =>
        {
            input = input with { Sites = input.Sites.Select(s => s.Settlement.Id == 2 ? s with
                { Settlement = s.Settlement with { OfficerIds = [] } } : s).ToImmutableArray() };
            return true;
        });
        Assert.Equal(OriginalDomesticEnd.NoCandidates, result.End);
        Assert.Equal(OriginalDomesticAttempt.Submitted, result.Steps[0].Outcome);
        Assert.Equal(OriginalDomesticAttempt.PreparationFailed, result.Steps[1].Outcome);
        Assert.Equal(3, result.Steps[2].SettlementId);
        Assert.Equal(OriginalDomesticAttempt.Submitted, result.Steps[2].Outcome);
    }

    [Fact]
    public void RecruitmentStopsForSharedFoodReserveBeforeCheckingLaterCities()
    {
        var input = Input(Site(1, [1]), Site(2, [2])) with { Food = 1000 };
        input = input with { Sites = input.Sites.Select(s => s with
            { Settlement = s.Settlement with { Morale = 90 } }).ToImmutableArray() };
        int submitted = 0;
        var result = OriginalDomesticWork.Run(DomesticActivity.Recruit, 10, () => input,
            () => throw new InvalidOperationException("Recruitment selection must not roll."), _ =>
            {
                submitted++;
                input = input with { Food = 999 };
                return true;
            });
        Assert.Equal(1, submitted);
        Assert.Equal(OriginalDomesticEnd.ReserveReached, result.End);
    }

    [Fact]
    public void NonCityAndUsedActivitiesAreExcludedWithoutDrawing()
    {
        var city = Site(1, [1]);
        var input = Input(city with { IsCity = false }, Site(2, [2]) with
            { Settlement = Site(2, [2]).Settlement with { UnavailableActivities = [DomesticActivity.Commerce] } });
        Assert.Empty(Commands(input, DomesticActivity.Commerce,
            () => throw new InvalidOperationException("Excluded targets must not draw.")));
        Assert.Equal(2, Commands(input, DomesticActivity.Repair).Count);
    }

    [Fact]
    public void RealPublicSubmissionChangesResourcesAndOfficersBeforeFollowingWork()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190);
        var context = new CommandContext("player");
        var seat = session.Snapshot.Simulation.Controls[0];
        OriginalDomesticInputs Capture()
        {
            var engine = new SimulationEngine(WorldState.Restore(session.Snapshot));
            var observed = DomesticObservation.Capture(session.Snapshot, seat, context, engine.GetAbilities(session.Snapshot));
            return new(seat.ForceId, observed.Settlements[0].Money, observed.Settlements[0].Food, 0, 0, true,
                observed.Settlements.Select(s => new OriginalDomesticSite(s, true, false, false)).ToImmutableArray(), observed.Abilities);
        }
        bool Submit(DevelopmentCommand development)
        {
            var command = new DevelopCommand(Guid.NewGuid(), seat.ForceId,
                session.Snapshot.Simulation.NextSequence, development);
            return session.Execute(context, command).Submission.Accepted;
        }
        uint before = Capture().Money;
        var commerce = OriginalDomesticWork.Run(DomesticActivity.Commerce, 10, Capture, () => 0, Submit);
        var cultivation = OriginalDomesticWork.Run(DomesticActivity.Cultivation, 10, Capture, () => 0, Submit);
        Assert.Equal(OriginalDomesticAttempt.Submitted, Assert.Single(commerce.Steps).Outcome);
        Assert.Equal(OriginalDomesticAttempt.Submitted, Assert.Single(cultivation.Steps).Outcome);
        var city = session.Snapshot.Settlements.Single(s => s.Id == 1);
        Assert.True(city.Commerce > 300 && city.Cultivation > 200);
        Assert.Equal(before - 100, Capture().Money);
        Assert.Equal(2, session.Snapshot.Officers.Count(o => o.OwnerId == 1 && o.Acted));
        Assert.Equal(2, session.Snapshot.Simulation.NextSequence);
        Assert.Empty(OriginalDomesticWork.Run(DomesticActivity.Commerce, 10, Capture,
            () => throw new InvalidOperationException(), Submit).Steps);
    }

    private static OriginalDomesticSite Site(int id, ImmutableArray<int> people, uint population = 1000) =>
        new(new(id, 1, 10000, 100000, 10000, 50, 500, 50, 100, people)
        { DraftPopulation = population, SoldierCapacity = 500000, Commerce = 300, MaxCommerce = 500,
            Cultivation = 200, MaxCultivation = 500 }, true, false, false);

    private static OriginalDomesticInputs Input(params OriginalDomesticSite[] sites) =>
        new(1, 10000, 100000, 0, 0, true, sites.ToImmutableArray(),
            sites.SelectMany(s => s.Settlement.OfficerIds).Distinct()
                .ToImmutableDictionary(id => id, _ => new OfficerAbilities(100, 100, 100, 100)));

    private static ImmutableDictionary<int, OfficerAbilities> Abilities(params (int Id, OfficerAbilities Value)[] values) =>
        values.ToImmutableDictionary(p => p.Id, p => p.Value);

    private static List<DevelopmentCommand> Commands(OriginalDomesticInputs input, DomesticActivity activity, Func<int>? roll = null)
    {
        var commands = new List<DevelopmentCommand>();
        OriginalDomesticWork.Run(activity, int.MaxValue, () => input, roll ?? (() => 0), c => { commands.Add(c); return true; });
        return commands;
    }
}
