using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class KinshipSeatSessionTests
{
    [Fact]
    public void CustomRankQuotesAndChargesTheSameMarriageCost()
    {
        var fixture = PoliticalEventSessionTests.Scenario();
        var scenario = fixture with
        {
            Forces = fixture.Forces.Select(f => f.Id == 1 ? f with { RankId = 700 } : f).ToArray(),
            Information = fixture.Information with { Ranks = fixture.Information.Ranks.Select(r => r.Id == 700
                ? r with { SpouseLimit = 2, FirstMarriageCost = 450, MarriageCostStep = 75 } : r).ToArray() },
            Officers = [.. fixture.Officers, Woman(41)]
        };
        var session = GameSession.Start(scenario, 17);
        Assert.Equal(2, session.Kinship(1).MarriageSpouseLimit);
        Assert.Equal(450, session.Kinship(1).NextMarriageCost);
        var result = session.Marry(1, 1, 41);
        Assert.Equal(450, Assert.Single(result.Events.OfType<MarriageFormedEvent>()).Cost);
        Assert.Equal(525, session.Kinship(1).NextMarriageCost);
    }

    [Fact]
    public void QuarterlyPromotionExpandsMarriageSeats()
    {
        var fixture = PoliticalEventSessionTests.Scenario();
        var scenario = fixture with
        {
            Forces = fixture.Forces.Select(force => force.Id == 1 ? force with { RankId = 700 } : force).ToArray(),
            Information = fixture.Information with
            {
                Ranks = [.. fixture.Information.Ranks, new(42, "州牧", 15000, 0, 1, 25)]
            },
            Officers = [.. fixture.Officers, Woman(41), Woman(43)]
        };
        var session = GameSession.Start(scenario, 17);
        Assert.True(session.Marry(1, 1, 41).Accepted);
        Assert.Equal(2, session.Kinship(1).MarriageSpouseRemaining);
        Assert.True(Bride(session, 43).Eligible);
        for (int i = 0; i < 3; i++) session.AdvanceXun();

        var overview = session.Kinship(1);
        Assert.Equal("州牧", overview.MarriageRankName);
        Assert.True(overview.MarriageSpouseLimit > 3);
        Assert.Equal(overview.MarriageSpouseLimit - 1, overview.MarriageSpouseRemaining);
        Assert.True(Bride(session, 43).Eligible);
        Assert.True(session.Marry(1, 1, 43).Accepted);
    }

    [Fact]
    public void NaturalDeathsFreeVisibleSeatsWhilePreservingMarriageCost()
    {
        var fixture = G01ScenarioTests.Fixture();
        var scenario = fixture with
        {
            OfficeRequestsEnabled = false,
            Officers = [.. fixture.Officers.Select(person => person.State.Id switch
            {
                1 => person with { State = person.State with
                    { Relations = [new(OfficerRelationKind.Spouse, 41), new(OfficerRelationKind.SwornBrother, 2)] } },
                2 => person with { State = person.State with { BirthYear = 90,
                    Relations = [new(OfficerRelationKind.SwornBrother, 1)] } },
                _ => person
            }), Woman(41, 90, 1), Woman(43)]
        };
        var session = GameSession.Start(scenario, 190);
        var before = session.Kinship(1);
        Assert.Single(before.Spouses);
        Assert.Single(before.Sworn);
        var deaths = Enumerable.Range(0, 36).SelectMany(_ => session.AdvanceXun().Events)
            .OfType<OfficerDiedEvent>().Select(death => death.OfficerId).ToArray();
        Assert.Contains(41, deaths);
        Assert.Contains(2, deaths);

        var after = session.Kinship(1);
        Assert.Empty(after.Spouses);
        Assert.Equal(41, Assert.Single(after.LateSpouses).Id);
        Assert.Empty(after.Sworn);
        Assert.Equal(3, after.MarriageSpouseRemaining);
        Assert.Equal(4, after.SwornRemaining);
        Assert.Equal(2000, after.NextMarriageCost);
        Assert.True(Bride(session, 43).Eligible);
    }

    [Fact]
    public void NamedChildBeforeAdmissionRoundTripsWithoutAnOfficerSlot()
    {
        var fixture = G01ScenarioTests.Fixture();
        var scenario = fixture with
        {
            Officers = [.. fixture.Officers.Select(person => person.State.Id == 1
                ? person with { State = person.State with { Surname = "曹", Relations = [new(OfficerRelationKind.Spouse, 41)] } }
                : person), Woman(41, spouse: 1)]
        };
        var session = GameSession.Start(scenario, 123);
        var child = session.DiagnosticAddChild(1, new SimulationEngine.KinshipDiagnosticSeed(
            "安", KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, 0, false,
            new(30, 45, 45, 30), 0, 1, (int)(session.Snapshot.Clock.DayNumber / 10)));

        var restored = Persistence.SaveService.Load(Persistence.SaveService.Encode(session), scenario);
        Assert.Contains(child.Id, restored.Definitions.OfficerIds);
        Assert.DoesNotContain(restored.Snapshot.Officers, officer => officer.Id == child.Id);
        Assert.Contains(restored.Kinship(1).Children, record => record.Id == child.Id && record.Named && !record.IsAdult);
    }

    [Fact]
    public void MissingNamedChildIdentityIsRebuiltBeforeAdmission()
    {
        var fixture = G01ScenarioTests.Fixture();
        var scenario = fixture with
        {
            Officers = [.. fixture.Officers.Select(person => person.State.Id == 1
                ? person with { State = person.State with { Surname = "曹", Relations = [new(OfficerRelationKind.Spouse, 41)] } }
                : person), Woman(41, spouse: 1)]
        };
        var session = GameSession.Start(scenario, 321);
        var child = session.DiagnosticAddChild(1, new SimulationEngine.KinshipDiagnosticSeed(
            "安", KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, 0, false,
            new(30, 45, 45, 30), 9, 1, (int)(session.Snapshot.Clock.DayNumber / 10) - 107));
        var snapshot = session.Capture();
        var definitions = snapshot.Definitions with
        {
            OfficerIds = [.. snapshot.Definitions.OfficerIds.Where(id => id != child.Id)],
            Identities = [.. snapshot.Definitions.Identities.Where(id => id.Id != child.Id)],
            Officers = [.. snapshot.Definitions.Officers.Where(id => id.Id != child.Id)]
        };
        var brokenOldSave = snapshot with { Definitions = definitions };
        var restored = GameSession.Restore(scenario, brokenOldSave);
        Assert.Contains(restored.Definitions.OfficerIds, id => id == child.Id);
        // This transition used to throw KeyNotFoundException while projecting the newly admitted officer.
        Assert.DoesNotContain(restored.Snapshot.Officers, officer => officer.Id == child.Id);
        restored.AdvanceXun();
        Assert.Contains(restored.Snapshot.Officers, officer => officer.Id == child.Id);
        var again = Persistence.SaveService.Decode(Persistence.SaveService.Encode(restored), scenario);
        Assert.Equal(child.FullName, again.Definitions.Officers.Single(p => p.Id == child.Id).Name);
    }

    [Fact]
    public void TwoChildrenKeepIndependentProjectChoicesThroughSaveAndSettlement()
    {
        var fixture = G01ScenarioTests.Fixture();
        var scenario = fixture with { OfficeRequestsEnabled = false, Officers = [.. fixture.Officers.Select(person =>
            person.State.Id == 1 ? person with { State = person.State with
                { Surname = "曹", Relations = [new(OfficerRelationKind.Spouse, 41)] } } : person), Woman(41, spouse: 1)] };
        var session = GameSession.Start(scenario, 123);
        int born = (int)(session.Snapshot.Clock.DayNumber / 10) - 5;
        var first = session.DiagnosticAddChild(1, new SimulationEngine.KinshipDiagnosticSeed("宁", KinshipTalentType.Strategist,
            KinshipPortraitCategory.CivilMale, 0, false, new(36, 45, 43, 32), 2, 1, born));
        var second = session.DiagnosticAddChild(1, new SimulationEngine.KinshipDiagnosticSeed("安", KinshipTalentType.Advisor,
            KinshipPortraitCategory.CivilMale, 1, false, new(36, 45, 43, 32), 2, 1, born));
        var snapshot = session.Capture();
        var world = snapshot.World with { Simulation = snapshot.World.Simulation with
        {
            VirtualChildren = [first with { PendingTeaching = new(2, [3, 5, 7]) },
                second with { PendingTeaching = new(2, [1, 4, 9]) }]
        }};
        var restored = Persistence.SaveService.Decode(Persistence.SaveService.EncodeSnapshot(snapshot with { World = world }), scenario);
        Assert.True(KinshipXun.BlocksAdvance(restored.Snapshot.Simulation));
        Assert.False(restored.ChooseChildTeaching(1, first.Id, 4, 7).Accepted);
        Assert.False(restored.ChooseChildTeaching(1, first.Id, 2, 9).Accepted);
        Assert.True(restored.ChooseChildTeaching(1, first.Id, 2, 7).Accepted);
        Assert.True(KinshipXun.BlocksAdvance(restored.Snapshot.Simulation));
        Assert.True(restored.ChooseChildTeaching(1, second.Id, 2, 9).Accepted);
        Assert.False(KinshipXun.BlocksAdvance(restored.Snapshot.Simulation));
    }

    private static KinshipCandidateView Bride(GameSession session, int id) =>
        Assert.Single(session.KinshipCandidates(1, "marriage"), person => person.OfficerId == id);

    private static OfficerInitialState Woman(int id, int born = 0, int? spouse = null) =>
        new($"officer.{id}", new(id, 1, 1, new(50, 50, 50, 50), false)
        {
            IsFemale = true, Status = OfficerStatus.Serving, BirthYear = born,
            Relations = spouse is int husband ? [new(OfficerRelationKind.Spouse, husband)] : []
        });
}
