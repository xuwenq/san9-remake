using System.Text;
using System.Text.RegularExpressions;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class ChronicleSaveCompatibilityTests
{
    [Fact]
    public void FactsWrittenBeforeParticipantsStillLoad()
    {
        var definition = MissionScenario.Create();
        var view = GameSession.Start(definition, 42).View;
        var clock = view.World.Clock;
        var fact = MeritAwards.Read(view, view, [new BattleDamageEvent(clock, 10, 20, null, 1_000, 0, 0, 0, 0, false)])
            .Single(f => f.Merit!.OfficerId == 3) with { Participants = [3] };

        var text = CanonicalJson.Text(new[] { fact });
        Assert.Contains("\"participants\":[", text);
        // Saves written before the chronicle extension carry no participants member at all.
        var legacy = Regex.Replace(text, ",?\"participants\":\\[[^\\]]*\\]", string.Empty);
        Assert.DoesNotContain("\"participants\"", legacy);

        var restored = StrictJson.Deserialize<ChronicleFact[]>(Encoding.UTF8.GetBytes(legacy));
        var loaded = Assert.Single(restored);
        Assert.Empty(loaded.Participants ?? []);
        Assert.Equal(fact.Merit, loaded.Merit);
        Assert.Equal(fact.Role, loaded.Role);
    }
}
