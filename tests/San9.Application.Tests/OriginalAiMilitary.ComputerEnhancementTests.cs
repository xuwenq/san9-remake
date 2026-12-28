using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.Tests;

public sealed partial class OriginalAiMilitaryTests
{
    [Fact]
    public void AggressiveAttacksAllowLowMoraleSourcesToAttack()
    {
        var basis = Fixture();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Morale = 85 } : s).ToArray()
        };
        var normal = new Harness(content);
        Assert.Equal(0, normal.Run(OriginalAiWork.Attack, 1).Submitted);

        var aggressive = new Harness(content, companion: new() { ComputerAggressiveAttacks = true });
        Assert.True(aggressive.Run(OriginalAiWork.Attack, 1).Submitted > 0);
    }
}
