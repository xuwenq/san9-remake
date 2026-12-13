using System.Collections.Immutable;
using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiPersonnelTests
{
    private static OriginalAiWorkReport RunTalent(Harness h, OriginalAiWork work, int attempts = 1,
        OriginalAiState? state = null, long reserve = 2000) =>
        h.Personnel.Run(work, attempts, state ?? h.State, ImmutableDictionary<int, long>.Empty,
            enhancedOffices: true, rewardReserve: reserve, enhancedTalent: true);

    [Fact]
    public void EnhancedTalentCanPoachWithoutWarTargetAndChoosesSkillOverLowestLoyalty()
    {
        var basis = Fixture();
        var content = basis with { Officers = basis.Officers.Select(o => o.State.Id switch
        {
            5 => o with { State = o.State.WithLoyalty(2, 50) with { BaseAbilities = new(97, 85, 82, 96) } },
            6 => o with { State = o.State.WithLoyalty(2, 20) with { BaseAbilities = new(40, 40, 40, 40) } },
            _ => o
        }).ToArray() };
        var h = new Harness(content, _ => throw new InvalidOperationException());
        var state = h.State with { Corps = [new(1, OriginalAiMode.General, null, null)] };
        Assert.Equal(OriginalAiWorkEnd.PreparationFailed, h.Run(OriginalAiWork.RecruitEnemy, state: state).End);
        Assert.Equal(1, RunTalent(h, OriginalAiWork.RecruitEnemy, state: state).Submitted);
        Assert.Equal(5, Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands)).TargetOfficerId);
        var friendly = new Harness(content with { Information = content.Information with { Relations = [new(1, 2, 60)] } });
        Assert.Equal(0, RunTalent(friendly, OriginalAiWork.RecruitEnemy, state: state).Submitted);
        Assert.Empty(friendly.Commands);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EnhancedTalentCanApproachAFavoredRivalWithOrWithoutAnAssignedWar(bool assigned)
    {
        var basis = Fixture();
        var content = basis with { Officers = basis.Officers.Select(o => o.State.Id == 5
            ? o with { State = o.State.WithLoyalty(2, 35) with { BaseAbilities = new(92, 96, 80, 70) } } : o).ToArray() };
        var h = new Harness(content, _ => throw new InvalidOperationException("Unexpected group lottery"));
        var state = h.State with
        {
            Corps = assigned ? h.State.Corps : [new(1, OriginalAiMode.General, null, null)],
            Forces = h.State.Forces.Select(f => f with
                { Group = f.ForceId == 1 ? OriginalAiGroup.ReducedActivity : OriginalAiGroup.Favored }).ToImmutableArray()
        };
        Assert.Equal(1, RunTalent(h, OriginalAiWork.RecruitEnemy, state: state).Submitted);
        Assert.Equal(5, Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands)).TargetOfficerId);
    }

    [Fact]
    public void EnhancedTalentChecksAdviserAndDoesNotWasteAnEnvoyOnAnImpossibleStar()
    {
        var basis = Fixture();
        var content = basis with
        {
            Forces = basis.Forces.Select(f => f.Id == 1 ? f with { AdviserId = 3 } : f).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id switch
            {
                3 => o with { State = o.State with { Status = OfficerStatus.Strategist, BaseAbilities = new(50, 110, 70, 50) } },
                5 => o with { State = o.State.WithLoyalty(2, 20).WithLoyalty(1, 0) with { BaseAbilities = new(99, 99, 99, 99) } },
                6 => o with { State = o.State.WithLoyalty(2, 20) },
                _ => o
            }).ToArray()
        };
        var h = new Harness(content, _ => throw new InvalidOperationException());
        Assert.Equal(AdviserOpinion.Unfavorable, h.Engine.GetPersonnelJourney(1, 2, 5, PersonnelJourneyKind.Recruit).Advice.Opinion);
        Assert.Equal(AdviserOpinion.Favorable, h.Engine.GetPersonnelJourney(1, 2, 6, PersonnelJourneyKind.Recruit).Advice.Opinion);
        var report = RunTalent(h, OriginalAiWork.RecruitEnemy, 2);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(1, report.EmptyPlans);
        Assert.Equal(6, Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands)).TargetOfficerId);
    }

    [Fact]
    public void EnhancedTalentProtectsCaptiveBeforeAndDuringRecruitmentAndAvoidsDuplicateTrips()
    {
        var basis = Fixture();
        var content = basis with
        {
            Information = basis.Information with { Relations = [new(1, 2, 0)] },
            Officers = basis.Officers.Select(o => o.State.Id == 5 ? o with { State = o.State.WithLoyalty(2, 20) with
                { Status = OfficerStatus.Captive, SettlementId = 1 } } : o).ToArray()
        };
        var h = new Harness(content);
        Assert.Contains(5, h.Personnel.PreparePrisoners().Execute);
        Assert.Empty(h.Personnel.PreparePrisoners(enhancedTalent: true).Execute);
        Assert.Equal(1, RunTalent(h, OriginalAiWork.RecruitLocal).Submitted);
        Assert.Equal(0, RunTalent(h, OriginalAiWork.RecruitLocal).Submitted);
        Assert.Empty(h.Personnel.PreparePrisoners(enhancedTalent: true).Execute);
        Assert.Equal(5, Assert.IsType<RecruitOfficersCommand>(Assert.Single(h.Commands)).TargetOfficerId);
    }

    [Fact]
    public void EnhancedTalentKeepsNewSpecialistFirstWhenOnlyOneRewardFits()
    {
        var basis = Fixture();
        var content = basis with { Officers = basis.Officers.Select(o => o.State.Id switch
        {
            2 => o with { State = o.State.WithLoyalty(1, 70) with { StatusStartYear = 180 } },
            3 => o with { State = o.State.WithLoyalty(1, 75) with { StatusStartYear = 190, BaseAbilities = new(45, 99, 84, 50) } },
            _ => o
        }).ToArray() };
        var h = new Harness(content);
        Assert.Equal(1, RunTalent(h, OriginalAiWork.Reward, reserve: 9900).Submitted);
        Assert.Equal(3, Assert.IsType<RewardOfficerCommand>(Assert.Single(h.Commands)).OfficerId);
        Assert.Equal(9900u, h.Engine.Snapshot.Corps.Single(c => c.Id == 1).Treasury.Money);
        Assert.Equal(0, RunTalent(h, OriginalAiWork.Reward, reserve: 9900).Submitted);
    }

    [Fact]
    public void EnhancedTalentUsesClosePromotionToSecureANewCommanderWithoutReplacingIncumbents()
    {
        var basis = CampaignOfficeFixture();
        var content = basis with { Officers = basis.Officers.Select(o => o.State.Id == 3
            ? o with { State = o.State.WithLoyalty(1, 75) with { StatusStartYear = 190, BaseAbilities = new(95, 88, 81, 93) } }
            : o).ToArray() };
        var h = new Harness(content);
        Assert.Equal(1, RunTalent(h, OriginalAiWork.Offices).Submitted);
        var promoted = h.Engine.Snapshot.Officers.Single(p => p.Id == 3);
        Assert.Equal(902, promoted.OfficeId);
        Assert.True(promoted.Loyalty > 75);
        Assert.Equal(0, RunTalent(h, OriginalAiWork.Offices).Submitted);
    }
}
