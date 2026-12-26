using San9.Application.Presentation;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed class OfficeAppointmentPlanTests
{
    [Fact]
    public void FillVacanciesKeepsHighLeadershipInMilitaryOfficesAndCivilOfficesForCivilCandidates()
    {
        var baseline = G01ScenarioTests.Fixture();
        var definition = baseline with
        {
            Information = baseline.Information with
            {
                Ranks = [new(8, "rank", 20000, 0, 0, 12)],
                Offices =
                [
                    // 秘书令：文职型（智力+3/政治+3），优先级 45 高于左将军 41——旧逻辑会先把它塞给统率最高的人。
                    new(400, "secretary", 20000, 7) { RequiredRankId = 8, AbilityBonuses = new(0, 3, 3, 0), GovernorPriority = 45 },
                    new(401, "general", 35000, 7) { RequiredRankId = 8, AbilityBonuses = new(2, 0, 0, 2), GovernorPriority = 41 },
                ]
            },
            Forces = baseline.Forces.Select(f => f with { RankId = 8 }).ToArray(),
            Officers = baseline.Officers.Select(o => o.State.Id switch
            {
                2 => o with { State = o.State with { BaseAbilities = new OfficerAbilities(90, 20, 20, 95) } },
                3 => o with { State = o.State with { BaseAbilities = new OfficerAbilities(20, 95, 90, 40) } },
                _ => o
            }).ToArray()
        };
        var session = GameSession.Start(definition, 190);
        var plan = new OfficeAppointmentPlan(session.View, [2, 3], [400, 401]);

        plan.FillVacancies();

        Assert.Equal(401, plan.OfficeFor(2));
        Assert.Equal(400, plan.OfficeFor(3));
        Assert.Equal(35000u, plan.Capacity(2));
        Assert.Equal(20000u, plan.Capacity(3));
    }

    [Fact]
    public void PromoteDoesNotCrossCivilAndMilitaryOfficeKinds()
    {
        var baseline = G01ScenarioTests.Fixture();
        var definition = baseline with
        {
            Information = baseline.Information with
            {
                Ranks = [new(8, "rank", 20000, 0, 0, 12)],
                Offices =
                [
                    new(400, "secretary", 20000, 7) { RequiredRankId = 8, AbilityBonuses = new(0, 3, 3, 0), GovernorPriority = 45 },
                    new(401, "general", 35000, 7) { RequiredRankId = 8, AbilityBonuses = new(2, 0, 0, 2), GovernorPriority = 41 },
                    new(402, "junior-general", 15000, 5) { RequiredRankId = 8, AbilityBonuses = new(1, 0, 0, 1), GovernorPriority = 9 },
                ]
            },
            Forces = baseline.Forces.Select(f => f with { RankId = 8 }).ToArray()
        };
        var session = GameSession.Start(definition, 190);
        // 2 持有武官（少将军），3 持有文职（秘书令）；右进时武将不应被提到文职空缺。
        var plan = new OfficeAppointmentPlan(session.View, [2, 3], [400, 401, 402]);
        Assert.True(plan.Assign(2, 402));
        Assert.True(plan.Assign(3, 400));

        plan.Promote();

        Assert.Equal(401, plan.OfficeFor(2));
        Assert.Equal(400, plan.OfficeFor(3));
    }
}
