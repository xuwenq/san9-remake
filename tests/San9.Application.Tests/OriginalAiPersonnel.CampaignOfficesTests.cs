using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiPersonnelTests
{
    private static ScenarioInitialState CampaignOfficeFixture()
    {
        var basis = Fixture();
        return basis with
        {
            Forces = basis.Forces.Select(f => f.Id == 1 ? f with { RankId = 8 } : f).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State with { BaseAbilities = new(70, 71, 80, 98) } },
                3 => o with { State = o.State with { BaseAbilities = new(95, 97, 85, 80) } },
                _ => o
            }).ToArray(),
            Information = basis.Information with
            {
                Ranks = [new(0, "rank.emperor", 30000, 0, 0, 8), new(8, "rank.none", 20000, 0, 0, 0)],
                Offices = [
                    new(901, "office.high", 30000, 10) { RequiredRankId = 0 },
                    new(902, "office.mid", 15000, 4) { RequiredRankId = 8, AbilityBonuses = new(2, 0, 0, 0) },
                    new(903, "office.civil", 10000, 4) { RequiredRankId = 8, GovernorPriority = 10 }
                ]
            }
        };
    }

    [Fact]
    public void EnhancedOfficesUseRankAndCommandCapacityAndDoNotChurn()
    {
        var h = new Harness(CampaignOfficeFixture(), draw: _ => throw new InvalidOperationException());
        OriginalAiWorkReport Assign() => h.Personnel.Run(OriginalAiWork.Offices, 1, h.State,
            ImmutableDictionary<int, long>.Empty, enhancedOffices: true);
        Assert.Equal(1, Assign().Submitted);
        Assert.Equal(902, h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
        Assert.Equal(903, h.Engine.Snapshot.Officers.Single(p => p.Id == 3).OfficeId);
        Assert.Null(h.Engine.Snapshot.Officers.Single(p => p.Id == 1).OfficeId);
        Assert.Equal(0, Assign().Submitted);
        Assert.Single(h.Commands);
    }

    [Theory]
    [InlineData(1044u, 0)]
    [InlineData(1045u, 1)]
    [InlineData(1072u, 2)]
    public void EnhancedOfficesChargeOnlyTheAdditionalQuarterlyPay(uint cash, int count)
    {
        var h = new Harness(CampaignOfficeFixture(), change: world => world with
        {
            Clock = new(190, 1, 1),
            Corps = world.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(cash, 50000) } : c).ToArray()
        });
        h.Personnel.Run(OriginalAiWork.Offices, 1, h.State, ImmutableDictionary<int, long>.Empty, enhancedOffices: true);
        Assert.Equal(count, h.Engine.Snapshot.Officers.Count(p => p.OwnerId == 1 && p.OfficeId is not null));
        if (count == 1) Assert.Equal(902, h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
    }

    [Theory]
    [InlineData(AiKind.Enhanced, true)]
    [InlineData(AiKind.Original, false)]
    public void EnhancedOpeningUsesRealOfficeAndRecruitmentCommandsBeforeTheUsualWait(AiKind kind, bool immediate)
    {
        var basis = CampaignOfficeFixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1
                ? s with { DraftPopulation = 9000, Soldiers = 16000, Morale = 50 } : s).ToArray(),
            OriginalAi = basis.OriginalAi with
            {
                WorkRules = OriginalAiDefinition.Default.WorkRules,
                SecondaryBatches = basis.OriginalAi.SecondaryBatches.ToImmutableDictionary(p => p.Key,
                    _ => ImmutableArray.Create(OriginalAiWork.Patrol, OriginalAiWork.Train, OriginalAiWork.Recruit))
            }
        };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: id => id == 1 ? kind : AiKind.Original);
        var turn = session.Apply(session.Request(new EndControlOperation(), "ai:1"));
        Assert.Equal(SessionDisposition.Accepted, turn.Disposition);
        var reports = session.LastOriginalAiWork.Where(r => r.CorpsId == 1).ToList();
        Assert.Equal(immediate, turn.Events.OfType<OfficeAssignedEvent>().Any(e => e.OfficeId == 902 && e.OfficerId == 2));
        Assert.Equal(immediate, turn.Events.OfType<DevelopmentCompletedEvent>().Any(e => e.Command.Activity == DomesticActivity.Recruit));
        if (immediate)
        {
            Assert.True(reports.FindIndex(r => r.Work == OriginalAiWork.Offices) <
                reports.FindIndex(r => r.Work == OriginalAiWork.Recruit));
            Assert.True(reports.FindIndex(r => r.Work == OriginalAiWork.Recruit) <
                reports.FindIndex(r => r.Work == OriginalAiWork.Train));
            Assert.Equal(1, reports.Single(r => r.Work == OriginalAiWork.Train).Submitted);
        }
        else
        {
            Assert.Equal(OriginalAiWorkEnd.Calendar, reports.Single(r => r.Work == OriginalAiWork.Offices).End);
            Assert.Equal(OriginalAiWorkEnd.Calendar, reports.Single(r => r.Work == OriginalAiWork.Recruit).End);
        }
    }

    [Fact]
    public void EnhancedOfficesNeverChargeAChildCorpsSalaryToTheRoot()
    {
        var fixture = CampaignOfficeFixture();
        var content = fixture with
        {
            Settlements = [.. fixture.Settlements, fixture.Settlements[0] with { Id = 3, CorpsId = 3, X = 5 }],
            Officers = fixture.Officers.Select(p => p.State.Id == 2
                ? p with { State = p.State with { SettlementId = 3 } } : p).ToArray(),
            Information = fixture.Information with { Corps = [.. fixture.Information.Corps, new(3, 1, 2, new(50, 10000))] }
        };
        var h = new Harness(content);
        h.Personnel.Run(OriginalAiWork.Offices, 1, h.State, ImmutableDictionary<int, long>.Empty, enhancedOffices: true);
        Assert.Null(h.Engine.Snapshot.Officers.Single(p => p.Id == 2).OfficeId);
        Assert.Equal(902, h.Engine.Snapshot.Officers.Single(p => p.Id == 3).OfficeId);
    }

    [Theory]
    [InlineData(AiKind.Enhanced, 0)]
    [InlineData(AiKind.Original, 1)]
    public void EnhancedRewardsKeepEnoughMoneyForPayAndCurrentDraft(AiKind kind, int rewards)
    {
        var basis = CampaignOfficeFixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { DraftPopulation = 10000 } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State with { OfficeId = 902 } },
                3 => o with { State = o.State.WithLoyalty(1, 60) },
                _ => o
            }).ToArray(),
            Information = basis.Information with
            {
                // Session creation pays 120 + 1 before the first automatic seat acts.
                Corps = basis.Information.Corps.Select(c => c.Id == 1 ? c with { Treasury = new(2221, 50000) } : c).ToArray(),
                Offices = basis.Information.Offices.Select(o => o.Id == 902 ? o with { Salary = 120 } : o).ToArray()
            },
            OriginalAi = OriginalAiDefinition.Default
        };
        var session = GameSession.Start(content, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: _ => kind, companionSettings: new() { DisableComputerRewardTimingRestrictions = true });
        Assert.Equal(60, session.Snapshot.Officers.Single(p => p.Id == 3).Loyalty);
        Assert.Equal(2100u, session.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        var turn = session.Apply(session.Request(new EndControlOperation(), "ai:1"));
        Assert.Equal(SessionDisposition.Accepted, turn.Disposition);
        Assert.Equal(rewards, session.LastOriginalAiWork.Single(r => r.CorpsId == 1 && r.Work == OriginalAiWork.Reward).Submitted);
    }
}
