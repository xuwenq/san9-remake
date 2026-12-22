using San9.Application.AI.Mushu;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class MushuPlanningViewTests
{
    [Fact]
    public void MushuPersonnelStrengthHandlesSmallAvailableWithoutDivideByZero()
    {
        Assert.Equal(0, San9.Application.AI.Mushu.OriginalAiMilitary.CompanionPersonnelStrength(4999, 1));
        Assert.True(San9.Application.AI.Mushu.OriginalAiMilitary.CompanionPersonnelStrength(5000, 1) > 0);
        Assert.True(San9.Application.AI.Mushu.OriginalAiMilitary.CompanionPersonnelStrength(5999, 1) > 0);
        Assert.True(San9.Application.AI.Mushu.OriginalAiMilitary.CompanionPersonnelStrength(120000, 2) > 0);
        Assert.True(San9.Application.AI.Mushu.OriginalAiMilitary.CompanionPersonnelStrength(120000, 20) > 0);
    }

    [Fact]
    public void LostSettlementReferencingEnemyNewCorpsKeepsProjectedSnapshotValid()
    {
        var opening = WorldState.Create(new(190, 1, 1), 1,
            [new(7, 100) { LeaderId = 1 }, new(2, 100) { LeaderId = 2 }],
            [new(1, 7, 0, 100, 100, 0, 0, 0, 100, 0, 100) { CorpsId = 7 },
             new(3, 7, 0, 100, 100, 0, 0, 0, 100, 0, 100) { CorpsId = 7 },
             new(2, 2, 0, 100, 100, 0, 0, 0, 100, 0, 100) { CorpsId = 2 }],
            [new(1, 7, 3, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler },
             new(2, 2, 2, new(50, 50, 50, 50), false) { Status = OfficerStatus.Ruler }],
            corps: [new(7, 7, 1, new(1000, 1000)) { IsRoot = true }, new(2, 2, 2, new(1000, 1000)) { IsRoot = true }],
            controls: [new("ai:7", 7, ControllerKind.Automatic), new("ai:2", 2, ControllerKind.Automatic)])
            .CreateSnapshot();
        // During the xun, force 2 creates corps 53 and captures force 7's city 1 with it.
        var current = opening with
        {
            Settlements = opening.Settlements.Select(s => s.Id == 1 ? s with { OwnerId = 2, CorpsId = 53 } : s).ToArray(),
            Corps = [.. opening.Corps, new CorpsState(53, 2, 2, new(100, 100))]
        };

        var projected = OriginalAiPlanningView.Project(opening, current, 7);
        var synthetic = Assert.Single(projected.Corps, c => c.Id == 53);
        Assert.Equal(2, synthetic.OwnerId);
        Assert.Equal(0u, synthetic.Treasury.Money);
        Assert.Equal(0u, synthetic.Treasury.Food);

        var restored = WorldState.Restore(projected with { Simulation = projected.Simulation with { Boundary = SimulationBoundary.Stable } });
        Assert.Equal(53, restored.CreateSnapshot().Settlements.Single(s => s.Id == 1).CorpsId);
    }
}
