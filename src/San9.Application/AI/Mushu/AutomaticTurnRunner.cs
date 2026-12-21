using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

/// <summary>Unique automatic control entry, including the original economic work cycle.</summary>
internal static class AutomaticTurnRunner
{
    internal static MushuAiState EndControl(SimulationEngine engine, CommandContext context, List<DomainEvent> events,
        ScenarioSessionDefinition definition, MushuAiState ai, List<OriginalAiWorkReport> reports, OriginalAiTerrainRoutes terrainRoutes)
    {
        if (engine.Boundary != SimulationBoundary.Stable || engine.ActiveControl is not { } seat ||
            seat.ControllerId != context.ControllerId)
            throw new InvalidOperationException("Not the active stable controller.");
        ai = OriginalAiTurnRunner.Run(engine, definition, seat, ai, events, reports, terrainRoutes);
        if (engine.Boundary == SimulationBoundary.Stable)
            events.AddRange(engine.EndControl(context));
        AutomaticResponseRunner.Run(engine, events);
        return ai;
    }

    internal static MushuAiState Resume(SimulationEngine engine, List<DomainEvent> events,
        ScenarioSessionDefinition definition, MushuAiState ai, List<OriginalAiWorkReport> reports, OriginalAiTerrainRoutes terrainRoutes)
    {
        if (ai.Continuation is not { } continuation || engine.Boundary != SimulationBoundary.Stable) return ai;
        return EndControl(engine, new(continuation.Seat.ControllerId), events, definition, ai, reports, terrainRoutes);
    }
}
