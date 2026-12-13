using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class EnhancedCampaignPolicyTests
{
    private static readonly EnhancedCampaignPolicy Campaign = EnhancedCampaignPolicy.Select(null, null);

    [Theory]
    [InlineData("no-offices", OriginalAiWork.Offices)]
    [InlineData("no-mobilization", OriginalAiWork.Recruit)]
    [InlineData("no-supply", OriginalAiWork.Transport)]
    public void MatchedControlRestoresOnlyTheExcludedCalendar(string variant, OriginalAiWork excluded)
    {
        var control = EnhancedCampaignPolicy.Select("combo", variant);
        var rules = OriginalAiDefinition.Default.WorkRules;
        foreach (var work in new[] { OriginalAiWork.Offices, OriginalAiWork.Recruit, OriginalAiWork.Attack, OriginalAiWork.Transport })
            Assert.Equal(work == excluded ? rules[work] : Campaign.Timing(work, rules[work], true),
                control.Timing(work, rules[work], true));
    }

    [Fact]
    public void ControlsCanRevertRankingAloneOrTheEntireCampaign()
    {
        Assert.Equal(Campaign with { Targets = false }, EnhancedCampaignPolicy.Select(null, "no-targets"));
        Assert.Equal(EnhancedCampaignPolicy.Disabled, EnhancedCampaignPolicy.Select("influence", null));
        var prior = EnhancedCampaignPolicy.Select("combo", "0");
        var mode = OriginalAiMode.Domestic;
        var batch = OriginalAiDefinition.Default.SecondaryBatches[mode];
        Assert.Equal(batch, prior.Schedule(batch, mode, new GeneralDelegation()));
        foreach (var (work, rule) in OriginalAiDefinition.Default.WorkRules)
            Assert.Equal(rule, prior.Timing(work, rule, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DomesticOrdersNeverAddAnAttackOrBypassTheRecruitmentOption(bool recruit)
    {
        var batch = OriginalAiDefinition.Default.SecondaryBatches[OriginalAiMode.Domestic];
        if (recruit) batch = batch.Add(OriginalAiWork.Recruit);
        var works = Campaign.Schedule(batch, OriginalAiMode.Domestic, new DomesticDelegation());
        Assert.DoesNotContain(OriginalAiWork.Attack, works);
        Assert.Equal(recruit ? 1 : 0, works.Count(w => w == OriginalAiWork.Recruit));
        Assert.Equal(batch.Order(), works.Order());
    }

    [Theory]
    [InlineData(OriginalAiMode.General)]
    [InlineData(OriginalAiMode.Domestic)]
    [InlineData(OriginalAiMode.MilitaryPreparation)]
    public void GeneralOrdersAssessOneSortieBeforeMobilizingAndTraining(OriginalAiMode mode)
    {
        var batch = OriginalAiDefinition.Default.SecondaryBatches[mode];
        var works = Campaign.Schedule(batch, mode, new GeneralDelegation());
        Assert.Single(works, w => w == OriginalAiWork.Attack);
        Assert.Single(works, w => w == OriginalAiWork.Recruit);
        Assert.True(works.IndexOf(OriginalAiWork.Attack) < works.IndexOf(OriginalAiWork.Recruit));
        Assert.True(works.IndexOf(OriginalAiWork.Recruit) < works.IndexOf(OriginalAiWork.Train));
        Assert.True(works.IndexOf(OriginalAiWork.Train) < works.IndexOf(OriginalAiWork.Patrol));
    }

    [Theory]
    [InlineData(false, 12)]
    [InlineData(true, 6)]
    public void OpeningProtectionBlocksProactiveAttacksButAllowsInterception(bool advanced, int waitXun)
    {
        var rules = OriginalAiDefinition.Default.WorkRules;
        var start = new GameClock(190, 12, 11);
        var clock = start;
        bool Allows(OriginalAiWork work) => OriginalAiWorkGate.Calendar(clock, start, 0,
            Campaign.Timing(work, rules[work], clock == start), advanced);
        for (int elapsed = 0; elapsed < waitXun; elapsed++, clock = clock.Advance())
        {
            Assert.False(Allows(OriginalAiWork.Attack));
            Assert.False(Allows(OriginalAiWork.RequestAttack));
            Assert.True(Allows(OriginalAiWork.Deploy));
        }
        Assert.True(Allows(OriginalAiWork.Attack));
    }

    [Fact]
    public void EarlyOfficesDoNotSuspendNormalRotationOrChangeOtherRules()
    {
        var rules = OriginalAiDefinition.Default.WorkRules;
        var start = new GameClock(190, 1, 1);
        bool Eligible(OriginalAiWork work, int key, GameClock clock) =>
            OriginalAiWorkGate.Calendar(clock, start, key, Campaign.Timing(work, rules[work], clock == start), true);
        for (int key = 0; key < 30; key += 10)
        {
            Assert.True(Eligible(OriginalAiWork.Offices, key, start));
            Assert.False(Eligible(OriginalAiWork.Attack, key, start));
        }
        var next = new GameClock(190, 1, 11);
        Assert.Single(new[] { 0, 10, 20 }, key => Eligible(OriginalAiWork.Offices, key, next));
        Assert.Equal(rules[OriginalAiWork.RequestAttack],
            Campaign.Timing(OriginalAiWork.RequestAttack, rules[OriginalAiWork.RequestAttack], true));
    }
}
