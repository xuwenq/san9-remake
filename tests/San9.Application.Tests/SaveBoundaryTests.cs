using San9.Tests;
using System.Text.Json.Nodes;
using San9.Application.Persistence;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class SaveBoundaryTests
{
    [Fact]
    public void PregnancyEnhancementDefaultsOffAndPersistsThroughPkSettingsAndSave()
    {
        var definition = G01ScenarioTests.Fixture();
        var session = GameSession.Start(definition, 42);
        Assert.False(session.Snapshot.Simulation.EnhancedPregnancyChance);

        PkSettingsOperation change = new(true, true, true) { EnhancedPregnancyChance = true };
        Assert.Equal(SessionDisposition.Accepted, session.Apply(session.Request(change)).Disposition);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        Assert.True(restored.Snapshot.Simulation.EnhancedPregnancyChance);

        Assert.Equal(SessionDisposition.Accepted, restored.Apply(restored.Request(new PkSettingsOperation(false, true, true))).Disposition);
        Assert.True(restored.Snapshot.Simulation.EnhancedPregnancyChance);
        Assert.Equal(SessionDisposition.Accepted, restored.Apply(restored.Request(change with { EnhancedPregnancyChance = false })).Disposition);
        Assert.False(restored.Snapshot.Simulation.EnhancedPregnancyChance);
    }

    [Fact]
    public void StableSaveOmitsInteractionStateAndRejectsForgedDecisionBoundary()
    {
        var definition = G01ScenarioTests.Fixture();
        var session = GameSession.Start(definition, 42);
        var bytes = SaveService.Encode(session);
        var simulation = JsonNode.Parse(bytes)!["session"]!["world"]!["simulation"]!.AsObject();
        foreach (string field in new[] { "pendingDuel", "pendingAlliance", "pendingDailyTask", "pendingTacticStudy", "pendingExecutionSuccession" })
            Assert.False(simulation.ContainsKey(field));
        StateAssert.Equal(session.Capture(), SaveService.Decode(bytes, definition).Capture());

        var snapshot = session.Capture();
        var forged = snapshot with { World = snapshot.World with
            { Simulation = snapshot.World.Simulation with { Boundary = SimulationBoundary.AwaitingDecision } } };

        Assert.Throws<ArgumentException>(() => GameSession.Restore(definition, forged));
    }

    [Theory]
    [InlineData("pendingDuel")]
    [InlineData("pendingAlliance")]
    [InlineData("pendingDailyTask")]
    [InlineData("pendingTacticStudy")]
    [InlineData("pendingExecutionSuccession")]
    public void RemovedInteractionFieldsAreRejectedRatherThanSilentlyIgnored(string field)
    {
        var definition = G01ScenarioTests.Fixture();
        var json = JsonNode.Parse(SaveService.Encode(GameSession.Start(definition, 42)))!;
        json["session"]!["world"]!["simulation"]![field] = null;
        Assert.Equal(SaveFailure.InvalidFormat, Assert.Throws<SaveException>(() =>
            SaveService.Decode(System.Text.Encoding.UTF8.GetBytes(json.ToJsonString()), definition)).Failure);
    }

    [Fact]
    public void AdmittedChildKeepsTheirIdentityAndBothParentsAcrossSave()
    {
        var original = G01ScenarioTests.Fixture();
        var definition = original with
        {
            OfficerCatalog = new Dictionary<int, San9.Content.Scenarios.OfficerDefaults>
            {
                [1] = San9.Content.Scenarios.OfficerDefaults.Create(1) with { Name = "刘备", Surname = "刘" },
                [2] = San9.Content.Scenarios.OfficerDefaults.Create(2) with { Name = "孙尚香", Surname = "孙", IsFemale = true }
            },
            Officers = original.Officers.Select(o => o.State.Id switch
            {
                1 => o with { State = o.State with { Surname = "刘", Status = San9.Core.Domain.OfficerStatus.Ruler } },
                2 => o with { State = o.State with { Surname = "孙", IsFemale = true } },
                _ => o
            }).ToArray(),
            Information = original.Information with
            {
                Corps = [.. original.Information.Corps.Select(c => c.Id == 1
                    ? c with { Treasury = c.Treasury with { Money = 10000 } } : c)]
            }
        };
        var session = GameSession.Start(definition, 42);
        Assert.True(session.SetKinshipSettings(false, true, true, false, KinshipAdultPreset.OneXun).Accepted);
        var wedding = session.Marry(1, 1, 2);
        Assert.True(wedding.Accepted, wedding.Rejection.ToString());
        int xun = (int)(session.Snapshot.Clock.DayNumber / 10);
        var child = session.DiagnosticAddChild(1, new SimulationEngine.KinshipDiagnosticSeed(
            "宁", KinshipTalentType.Warrior, KinshipPortraitCategory.MartialMale, 0, false,
            new San9.Core.Domain.OfficerAbilities(80, 80, 70, 70), VirtualChildRecord.MaximumGrowthSteps, 1, xun - 12));
        Assert.Equal("刘备和孙尚香之子。", session.Definitions.Officers.Single(person => person.Id == child.Id).Biography);
        var changes = 0;
        session.OfficerDefinitionsChanged += () => changes++;

        Assert.Contains(session.AdvanceXun().Events, fact => fact is ChildAdultEvent e && e.ChildId == child.Id);
        Assert.Equal(1, changes);
        var restore = SaveService.Decode(SaveService.Encode(session), definition);
        StateAssert.Equal(session.Capture(), restore.Capture());
        var officer = Assert.Single(restore.Snapshot.Officers, o => o.Id == child.Id);
        Assert.Equal(1, officer.ParentId);
        Assert.Equal(2, child.MotherId);
        Assert.Contains(officer.Relations!.Value, r => r.Kind == San9.Core.Domain.OfficerRelationKind.MaternalKin &&
            r.OtherId == child.MotherId);
        var identity = Assert.Single(restore.Definitions.Officers, o => o.Id == child.Id);
        Assert.Equal(child.FullName, identity.Name);
        Assert.Equal(restore.Kinship(1).Children.Single().PortraitKey, identity.PortraitKey);
        Assert.DoesNotContain("/baby/", identity.PortraitKey);
        Assert.Equal("刘备和孙尚香之子。武力、智略出众。", identity.Biography);

        string daughter = Personnel.OfficerBiographyText.Child(child with
        {
            IsAdult = true, IsFemale = true, Current = new(84, 47, 54, 90), LearnedTactics = [3, 4, 30]
        }, id => definition.OfficerCatalog[id].Name, id => id == 30 ? 8 : 1);
        Assert.Equal("刘备和孙尚香之女。统率、武力出众。擅长骑兵、策略兵法。", daughter);

        var save = session.Capture();
        var legacy = GameSession.Restore(definition, save with { Definitions = save.Definitions with
        {
            Identities = [.. save.Definitions.Identities.Select(item => item.Id == child.Id
                ? item with { Biography = "君主子女。" } : item)]
        } });
        var names = definition.Officers.Select(person => person.NameKey)
            .Concat(definition.Settlements.Select(place => place.NameKey))
            .Concat(definition.Forces.Select(force => force.NameKey)).Distinct().ToDictionary(key => key, key => key);
        names[legacy.View.Officers.Single(person => person.Id == 1).NameKey] = "刘备";
        names[legacy.View.Officers.Single(person => person.Id == 2).NameKey] = "孙尚香";
        var catalog = legacy.Definitions.AddText(new San9.Content.Text.TextCatalog(San9.Content.Text.TextCatalog.CurrentSchemaVersion, names));
        var childDetail = Presentation.OfficerDetails.Read(legacy.View, catalog, child.Id);
        Assert.Equal(identity.Biography, childDetail.Biography);
        Assert.Equal(new[] { "父亲：刘备", "母亲：孙尚香" }, childDetail.Relations.Select(relation => relation.Text));
        Assert.Equal(new[] { "配偶：刘备" },
            Presentation.OfficerDetails.Read(legacy.View, catalog, 2).Relations.Select(relation => relation.Text));

        var father = restore.Snapshot.Officers.Single(person => person.Id == 1);
        var rules = new San9.Core.Domain.TacticLinkRules(true, 20, []);
        var unrelated = officer with { ParentId = null };
        Assert.Equal(rules.KinshipBonus, rules.Chance(father, officer, 2) - rules.Chance(father, unrelated, 2));
        Assert.Equal(rules.KinshipBonus, rules.Chance(officer, father, 2) - rules.Chance(unrelated, father, 2));
        Assert.Equal("君主子女。", legacy.Definitions.Identities.Single(item => item.Id == child.Id).Biography);
    }

    [Fact]
    public void RuntimeHashIncludesUnserializedDecisionProgress()
    {
        var snapshot = GameSession.Start(G01ScenarioTests.Fixture(), 42).Snapshot;
        var first = snapshot with { Simulation = snapshot.Simulation with
            { Boundary = SimulationBoundary.AwaitingDecision, PendingTacticStudy = new(1, 1) } };
        var second = first with { Simulation = first.Simulation with { PendingTacticStudy = new(2, 1) } };
        Assert.Equal(CanonicalJson.Text(first), CanonicalJson.Text(second));
        StateAssert.NotEqual(first, second);
    }
}
