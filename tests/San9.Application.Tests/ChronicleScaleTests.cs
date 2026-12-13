using System.Collections.Immutable;
using System.Diagnostics;
using San9.Application.Persistence;
using San9.Application.Presentation;

namespace San9.Application.Tests;

/// <summary>Budget for a long campaign: thirty years of journal plus merit must still save, open and fold quickly.</summary>
public sealed class ChronicleScaleTests
{
    [Fact]
    public void ThirtyYearsOfJournalAndMeritStayWithinBudget()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var seed = session.History.First(f => f.ForceId == 1);
        int ruler = session.Snapshot.Forces.First(f => f.Id == 1).LeaderId!.Value;
        // 40,000 facts is roughly thirty years of a busy campaign (~3.6 facts per day).
        var history = ImmutableList.CreateBuilder<ChronicleFact>();
        for (int index = 0; index < 40_000; index++)
            history.Add(index % 10 == 0
                ? new(seed.Clock, 1, ChronicleForkMessages.MeritRole, null, seed.Values.Clear(), seed.TextKeys.Clear())
                    { Merit = new MeritEntry(ruler, MeritDimension.EnemyDefeated, index % 100) }
                : seed with { Role = index % 7 == 0 ? "succession" : "rule" });
        var restored = GameSession.Restore(definition, session.Capture() with { History = history.ToImmutable() });
        Assert.Equal(36_001, restored.History.Count);
        Assert.Equal(180_000, Assert.Single(restored.Ledger.ForForce(1)).Points);
        byte[] bytes = SaveService.Encode(restored);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(restored.View));

        var watch = Stopwatch.StartNew();
        var page = ChroniclePresentation.Read(restored, texts, ChronicleTestContent.Definition());
        watch.Stop();

        Assert.InRange(bytes.Length, 1, 40_000_000);
        Assert.Equal(36_000, page.Lines.Length);
        // Magnitude guard, not a benchmark: the whole solution's suites run in parallel, so a wall-clock budget tight
        // enough to catch a quadratic render would fire on machine load instead.
        Assert.True(watch.ElapsedMilliseconds < 20_000, $"Opening {page.Lines.Length} lines took {watch.ElapsedMilliseconds} ms.");
        // Merit facts never become journal lines but still fold into one board row.
        Assert.Single(MeritCatalog.Read(restored, texts).Rows);
    }
}
