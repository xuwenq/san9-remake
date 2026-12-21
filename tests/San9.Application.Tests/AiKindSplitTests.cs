using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

/// <summary>
/// AI type split invariants: the seat carries the AI kind, control transfers preserve it, it survives a save round trip,
/// and each strategy remains deterministic and isolated from the choice of another seat.
/// </summary>
public sealed class AiKindSplitTests
{
    [Fact]
    public void SeatsDefaultToTheOriginalAiAndTheSelectorAssignsPerForce()
    {
        var plain = GameSession.Start(G01ScenarioTests.Fixture(), 190);
        Assert.All(plain.Snapshot.Simulation.Controls, c => Assert.Equal(AiKind.Original, c.AiKind));

        var split = GameSession.Start(G01ScenarioTests.Fixture(), 190,
            aiKindSelector: id => id == 2 ? AiKind.Enhanced : AiKind.Original);
        Assert.Equal(AiKind.Original, split.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1).AiKind);
        Assert.Equal(AiKind.Enhanced, split.Snapshot.Simulation.Controls.Single(c => c.ForceId == 2).AiKind);
    }

    [Fact]
    public void ControlTransfersPreserveTheAiKind()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190, aiKindSelector: _ => AiKind.Enhanced);
        Assert.Equal(SessionDisposition.Accepted, session.HandOverForce(1).Disposition);
        Assert.Equal(AiKind.Enhanced, session.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1).AiKind);
        Assert.Equal(SessionDisposition.Accepted, session.TakeOverForce(1).Disposition);
        Assert.Equal(AiKind.Enhanced, session.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1).AiKind);
        Assert.Equal(SessionDisposition.Accepted, session.HandOverForce(1).Disposition);
        Assert.All(session.Snapshot.Simulation.Controls, c => Assert.Equal(AiKind.Enhanced, c.AiKind));
    }

    [Fact]
    public void TheAiKindIsSavedAndRestored()
    {
        var scenario = G01ScenarioTests.Fixture();
        var session = GameSession.Start(scenario, 190, aiKindSelector: id => id == 2 ? AiKind.Enhanced : AiKind.Original);
        var encoded = SaveService.Encode(session);
        Assert.Contains("aiKind", System.Text.Encoding.UTF8.GetString(encoded));
        var restored = SaveService.Decode(encoded, scenario);
        Assert.Equal(AiKind.Enhanced, restored.Snapshot.Simulation.Controls.Single(c => c.ForceId == 2).AiKind);
        StateAssert.Equal(session.Capture(), restored.Capture());
    }

    [Fact]
    public void TheInGameSwitchRewritesSeatAiKindsWithoutTouchingControl()
    {
        var session = GameSession.Start(G01ScenarioTests.Fixture(), 190);
        Assert.All(session.Snapshot.Simulation.Controls, c => Assert.Equal(AiKind.Original, c.AiKind));
        var before = session.Snapshot.Simulation.Controls.Select(c => (c.ControllerId, c.ForceId, c.Kind)).ToArray();

        Assert.Equal(SessionDisposition.Accepted, session.SetForceAiKind(2, AiKind.Enhanced).Disposition);
        Assert.Equal(AiKind.Enhanced, session.Snapshot.Simulation.Controls.Single(c => c.ForceId == 2).AiKind);
        Assert.Equal(AiKind.Original, session.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1).AiKind);
        // Control kind, controller id and seat order must be exactly what they were: the kind is orthogonal to rotation.
        Assert.Equal(before, session.Snapshot.Simulation.Controls.Select(c => (c.ControllerId, c.ForceId, c.Kind)).ToArray());

        Assert.Equal(SessionDisposition.Accepted, session.SetAllForcesAiKind(AiKind.Enhanced).Disposition);
        Assert.All(session.Snapshot.Simulation.Controls, c => Assert.Equal(AiKind.Enhanced, c.AiKind));
        Assert.Equal(SessionDisposition.Accepted, session.SetForceAiKind(2, AiKind.Original).Disposition);
        Assert.Equal(AiKind.Original, session.Snapshot.Simulation.Controls.Single(c => c.ForceId == 2).AiKind);
    }

    [Fact]
    public void TheSwitchRejectsUnknownForcesAndSurvivesControlTransferAndSave()
    {
        var scenario = G01ScenarioTests.Fixture();
        var session = GameSession.Start(scenario, 190);
        Assert.Equal(SessionRejection.InvalidRequest, session.SetForceAiKind(999, AiKind.Enhanced).Rejection);
        Assert.All(session.Snapshot.Simulation.Controls, c => Assert.Equal(AiKind.Original, c.AiKind));

        // Marking a player seat and handing it over is the "let the new AI play the player's role" path.
        Assert.Equal(SessionDisposition.Accepted, session.SetForceAiKind(1, AiKind.Enhanced).Disposition);
        Assert.Equal(SessionDisposition.Accepted, session.HandOverForce(1).Disposition);
        var handed = session.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1);
        Assert.Equal(ControllerKind.Automatic, handed.Kind);
        Assert.Equal(AiKind.Enhanced, handed.AiKind);

        var restored = SaveService.Decode(SaveService.Encode(session), scenario);
        var saved = restored.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1);
        Assert.Equal(ControllerKind.Automatic, saved.Kind);
        Assert.Equal(AiKind.Enhanced, saved.AiKind);
    }

    [Theory]
    [InlineData(AiKind.Original)]
    [InlineData(AiKind.Enhanced)]
    [InlineData(AiKind.Mushu)]
    public void EachAutomaticStrategyIsDeterministicAcrossXuns(AiKind kind)
    {
        var scenario = G01ScenarioTests.Fixture();
        GameSession Start() => GameSession.Start(scenario, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: _ => kind);
        var first = Start();
        var repeat = Start();
        for (int xun = 0; xun < 3; xun++)
        {
            first.AdvanceXun();
            repeat.AdvanceXun();
            Assert.All(first.Snapshot.Simulation.Controls, seat => Assert.Equal(kind, seat.AiKind));
            StateAssert.Equal(first.Capture(), repeat.Capture());
        }
    }

    [Theory]
    [InlineData(AiKind.Original)]
    [InlineData(AiKind.Enhanced)]
    [InlineData(AiKind.Mushu)]
    public void ChangingTheNextSeatDoesNotAlterTheCurrentAutomaticTurn(AiKind current)
    {
        var scenario = G01ScenarioTests.Fixture();
        var baseline = GameSession.Start(scenario, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: _ => current);
        var active = baseline.Snapshot.Simulation.Controls[0];
        var other = current == AiKind.Original ? AiKind.Enhanced : current == AiKind.Enhanced ? AiKind.Mushu : AiKind.Original;
        var mixed = GameSession.Start(scenario, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: id => id == active.ForceId ? current : other);

        baseline.EndControl(new(active.ControllerId));
        mixed.EndControl(new(active.ControllerId));
        var simulation = mixed.Snapshot.Simulation;
        Assert.Contains(simulation.Controls, seat => seat.ForceId != active.ForceId && seat.AiKind == other);
        Assert.Equal(current, simulation.Controls.Single(seat => seat.ForceId == active.ForceId).AiKind);
        // Compare only this seat's turn. The next seat is free to take different actions when its turn starts.
        StateAssert.Equal(baseline.Snapshot, mixed.Snapshot with
        {
            Simulation = simulation with
            {
                Controls = simulation.Controls.Select(seat => seat with { AiKind = current }).ToImmutableArray()
            }
        });
    }

    [Fact]
    public void MushuStateSurvivesSaveAndReplayWithMixedSeats()
    {
        var scenario = G01ScenarioTests.Fixture();
        var session = GameSession.Start(scenario, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: id => id == 1 ? AiKind.Mushu : AiKind.Original);
        Assert.Contains("mushuAi", System.Text.Encoding.UTF8.GetString(SaveService.Encode(session)));
        session.AdvanceXun();
        var restored = SaveService.Decode(SaveService.Encode(session), scenario);
        StateAssert.Equal(session.Capture(), restored.Capture());
        Assert.NotNull(restored.MushuAi.TurnOpening is null ? restored.MushuAi : restored.MushuAi);
        restored.AdvanceXun();
        Assert.Equal(AiKind.Mushu, restored.Snapshot.Simulation.Controls.Single(c => c.ForceId == 1).AiKind);
    }

    [Fact]
    public void MushuTurnsReplayFromCommandLog()
    {
        var scenario = G01ScenarioTests.Fixture();
        GameSession Start() => GameSession.Start(scenario, 190, playerForceController: ControllerKind.Automatic,
            aiKindSelector: id => id == 1 ? AiKind.Mushu : AiKind.Original);
        var session = Start();
        var header = San9.Application.Persistence.CommandLogService.CreateHeader(session);
        var requests = new List<SessionRequest>();
        for (int xun = 0; xun < 2; xun++)
        {
            var request = session.Request(new AdvanceOperation());
            Assert.Equal(SessionDisposition.Accepted, session.Apply(request).Disposition);
            requests.Add(request);
        }
        string path = Path.Combine(Path.GetTempPath(), $"san9-mushu-{Guid.NewGuid():N}.jsonl");
        try
        {
            San9.Application.Persistence.CommandLogService.Write(path, header, requests);
            var replay = Start();
            var result = San9.Application.Persistence.CommandLogService.Replay(path, replay);
            Assert.Null(result.FirstFailure);
            StateAssert.Equal(session.Capture(), replay.Capture());
        }
        finally { File.Delete(path); }
    }
}
