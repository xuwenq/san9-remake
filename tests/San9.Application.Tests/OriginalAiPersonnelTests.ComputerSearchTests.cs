using San9.Application.AI;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed partial class OriginalAiPersonnelTests
{
    [Fact]
    public void ComputerSearchTreasuresTargetsTreasureOnlyRegionsWhenEnabled()
    {
        var basis = Fixture();
        var content = basis with
        {
            Information = basis.Information with
            {
                Treasures = [new(901, "buried", 0, 10, null)],
                TreasureStates = [new(901, new RegionTreasurePlacement(2))]
            }
        };
        var h = new Harness(content, corpsId: 2, companion: new() { ComputerSearchTreasures = true });
        var report = h.Run(OriginalAiWork.Search);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(2, Assert.IsType<SearchCommand>(Assert.Single(h.Commands)).DestinationId);
    }

    [Fact]
    public void ComputerSearchDoesNotLeaveItsOwnTerritoryForTreasure()
    {
        var basis = Fixture();
        var content = basis with
        {
            Information = basis.Information with
            {
                Treasures = [new(901, "buried", 0, 10, null)],
                TreasureStates = [new(901, new RegionTreasurePlacement(1))]
            }
        };
        var h = new Harness(content, corpsId: 2, companion: new() { ComputerSearchTreasures = true });
        Assert.Equal(0, h.Run(OriginalAiWork.Search).Submitted);
        Assert.Empty(h.Commands);
    }

    [Fact]
    public void ComputerSearchStillFindsUndiscoveredOfficersWhenTreasureSearchIsEnabled()
    {
        var basis = Fixture();
        var content = basis with
        {
            Officers = [.. basis.Officers, new("hidden", new OfficerState(100, null, 2, new(50, 50, 50, 50), false)
                { Status = OfficerStatus.Undiscovered })]
        };
        var h = new Harness(content, corpsId: 2, companion: new() { ComputerSearchTreasures = true });
        var report = h.Run(OriginalAiWork.Search);
        Assert.Equal(1, report.Submitted);
        Assert.Equal(2, Assert.IsType<SearchCommand>(Assert.Single(h.Commands)).DestinationId);
    }
}
