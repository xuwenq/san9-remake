using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>
/// Second AI implementation, selected per seat by ControlSeat.AiKind.
/// The default combo uses the campaign planner. Alternative routes are opt-in.
/// </summary>
internal static class EnhancedAiTurnRunner
{
    internal static OriginalAiState Run(SimulationEngine engine, ScenarioSessionDefinition definition, ControlSeat seat,
        OriginalAiState state, List<DomainEvent> events, List<OriginalAiWorkReport> reports, OriginalAiTerrainRoutes terrainRoutes)
    {
        var route = EnhancedArchitecture.Route();
        if (route is "utility" or "full")
        {
            var parameters = EnhancedArchitecture.Parameters.FromEnvironment();
            var next = OriginalAiTurnRunner.Run(engine, definition, seat, state, events, reports, terrainRoutes,
                (e, c, m, r, g, t, id, ctx, rnd, submit) =>
                    new OriginalAiMilitary(e, c, m, r, g, t, id, ctx, rnd, submit, demandCapped: true,
                        influenceWeighted: parameters.InfluenceWeight > 0,
                        citiesOnly: true),
                EnhancedArchitecture.Utility.PrepareCorps);
            return next with { Enhanced = EnhancedArchitecture.UpdateMemory(next, engine.Snapshot, definition) };
        }
        bool influence = route is not ("none" or "legacy220");
        return OriginalAiTurnRunner.Run(engine, definition, seat, state, events, reports, terrainRoutes,
            (e, c, m, r, g, t, id, ctx, rnd, submit) =>
                new OriginalAiMilitary(e, c, m, r, g, t, id, ctx, rnd, submit, demandCapped: true,
                    influenceWeighted: influence));
    }
}
