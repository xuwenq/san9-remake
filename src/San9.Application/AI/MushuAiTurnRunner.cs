using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;
using Mushu = San9.Application.AI.Mushu;

namespace San9.Application.AI;

/// <summary>Boundary between the shared AI state and the isolated 老兵AI（原木梳） implementation.</summary>
internal static class MushuAiTurnRunner
{
    internal static Mushu.MushuAiState Run(SimulationEngine engine, ScenarioSessionDefinition definition, ControlSeat seat,
        Mushu.MushuAiState state, List<DomainEvent> events, List<OriginalAiWorkReport> reports,
        Mushu.OriginalAiTerrainRoutes terrainRoutes)
    {
        var mushuReports = new List<Mushu.OriginalAiWorkReport>();
        var next = Mushu.OriginalAiTurnRunner.Run(engine, definition, seat, state, events, mushuReports, terrainRoutes);
        foreach (var report in mushuReports) reports.Add(Convert(report));
        return next;
    }

    private static OriginalAiWorkReport Convert(Mushu.OriginalAiWorkReport report) =>
        new(report.CorpsId, report.Work, (OriginalAiWorkEnd)(int)report.End, report.Attempts, report.Submitted)
        {
            InputRevision = report.InputRevision,
            ElapsedTimestampTicks = report.ElapsedTimestampTicks,
            AllocatedBytes = report.AllocatedBytes,
            EmptyPlans = report.EmptyPlans,
            Rejected = report.Rejected,
            PathQueries = report.PathQueries,
            PathSearches = report.PathSearches,
            PathExpanded = report.PathExpanded,
            PathEndpointExpanded = report.PathEndpointExpanded
        };
}
