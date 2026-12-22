using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class SearchEventJournalTests
{
    private static TextCatalog Texts() => new(TextCatalog.CurrentSchemaVersion, new Dictionary<string, string>
    {
        ["ruler"] = "君主", ["actor"] = "甲", ["home"] = "主城"
    })
    { MessageTags = [] };

    private static GameSession StartAcceptedMonument(out GameClock resolvedClock)
    {
        var definition = CommunitySearchSessionTests.Definition("monument");
        var session = GameSession.Start(definition, 20);
        Assert.True(session.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [2], 1)).Submission.Accepted);
        session.AdvanceXun();
        var prompt = Assert.IsType<CommunitySearchPrompt>(session.GetCommunitySearchPrompt());
        var result = session.Execute(new("player"), new RespondDailyTaskCommand(Guid.NewGuid(), 1,
            session.Snapshot.Simulation.NextSequence, prompt.TaskId, prompt.Step, true)
        { CommunitySearch = CommunitySearchChoice.Accept });
        Assert.True(result.Submission.Accepted);
        resolvedClock = Assert.Single(result.Events.OfType<CommunitySearchResolvedEvent>()).Clock;
        return session;
    }

    [Fact]
    public void AcceptedCommemorationRecordsExecutorAndShowsInJournal()
    {
        var session = StartAcceptedMonument(out var resolvedClock);
        var execution = Assert.Single(session.Snapshot.Simulation.SearchEventExecutions);
        Assert.Equal("monument", execution.EventId);
        Assert.Equal("monument.1", execution.SiteKey);
        Assert.Equal(1, execution.ForceId);
        Assert.Equal(2, execution.OfficerId);
        Assert.Equal(1, execution.PlaceId);
        Assert.Equal(EventResult.Succeeded, execution.Result);
        Assert.Equal(resolvedClock, execution.Clock);

        var row = Assert.Single(session.SearchEventJournal(Texts(), CommandPresentation.Empty));
        Assert.Equal("碑文祭祀", row.Name);
        Assert.Equal("主城", row.PlaceName);
        Assert.True(row.InTerritory);
        Assert.True(row.Executed);
        Assert.Contains("已执行", row.Status);
        Assert.Contains("甲", row.Status);
        Assert.Contains("君主", row.Status);
    }

    [Fact]
    public void DeclinedCommemorationLeavesSiteUnfinishedAndUnrecorded()
    {
        var definition = CommunitySearchSessionTests.Definition("monument");
        var session = GameSession.Start(definition, 20);
        Assert.True(session.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1, 0, [2], 1)).Submission.Accepted);
        session.AdvanceXun();
        var prompt = Assert.IsType<CommunitySearchPrompt>(session.GetCommunitySearchPrompt());
        Assert.True(session.Execute(new("player"), new RespondDailyTaskCommand(Guid.NewGuid(), 1,
            session.Snapshot.Simulation.NextSequence, prompt.TaskId, prompt.Step, false)
        { CommunitySearch = CommunitySearchChoice.Decline }).Submission.Accepted);

        Assert.Empty(session.Snapshot.Simulation.SearchEventExecutions);
        var row = Assert.Single(session.SearchEventJournal(Texts(), CommandPresentation.Empty));
        Assert.False(row.Executed);
        Assert.Equal("未执行", row.Status);
    }

    [Fact]
    public void ExecutionJournalSurvivesSaveRoundTripAndLegacySavesWithoutTheFieldLoad()
    {
        var definition = CommunitySearchSessionTests.Definition("monument");
        var session = StartAcceptedMonument(out _);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        var original = Assert.Single(session.Snapshot.Simulation.SearchEventExecutions);
        var reloaded = Assert.Single(restored.Snapshot.Simulation.SearchEventExecutions);
        Assert.Equal(original, reloaded);
        Assert.Equal(CanonicalJson.Text(original), CanonicalJson.Text(reloaded));

        // A save written before the journal field existed carries no searchEventExecutions member at all.
        string json = Encoding.UTF8.GetString(SaveService.Encode(session));
        Assert.Contains("\"searchEventExecutions\"", json);
        string legacy = Regex.Replace(json, ",?\"searchEventExecutions\":\\[[^\\]]*\\]", string.Empty);
        Assert.DoesNotContain("\"searchEventExecutions\"", legacy);
        var loaded = SaveService.Decode(Encoding.UTF8.GetBytes(legacy), definition);
        Assert.Empty(loaded.Snapshot.Simulation.SearchEventExecutions);
        Assert.Contains(loaded.Snapshot.Simulation.ConsumedEventKeys, key => key.Value == "monument.1");
        var row = Assert.Single(loaded.SearchEventJournal(Texts(), CommandPresentation.Empty));
        Assert.True(row.Executed);
        Assert.Contains("旧存档", row.Status);
    }

    [Fact]
    public void JournalListsEverySiteWithRequirementsAndSortableFlags()
    {
        var baseDefinition = CommunitySearchSessionTests.Definition("monument");
        var monument = (CommemorationSearchEventDefinition)baseDefinition.SearchEvents.Single();
        var definition = baseDefinition with
        {
            SearchEvents = [monument with { MinimumTrustExclusive = 80, MinimumMoneyExclusive = 4000 }]
        };
        var session = GameSession.Start(definition, 20);
        var row = Assert.Single(session.SearchEventJournal(Texts(), CommandPresentation.Empty));
        Assert.Equal("monument", row.EventId);
        Assert.Equal("monument.1", row.SiteKey);
        Assert.Contains("智力+2", row.Effect);
        Assert.Contains("信望+2", row.Effect);
        Assert.Contains("信望>80", row.Condition);
        Assert.Contains("资金>4000", row.Condition);
        Assert.Contains("花费1500两", row.Condition);
        Assert.False(row.Executed);
        Assert.True(row.Searchable);
    }
}
