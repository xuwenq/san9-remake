using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>Unique automatic control entry, including the original economic work cycle.</summary>
internal static class AutomaticTurnRunner
{
    internal static OriginalAiState EndControl(SimulationEngine engine, CommandContext context, List<DomainEvent> events,
        ScenarioSessionDefinition definition, OriginalAiState ai, List<OriginalAiWorkReport> reports, OriginalAiTerrainRoutes terrainRoutes)
    {
        if (engine.Boundary != SimulationBoundary.Stable || engine.ActiveControl is not { } seat ||
            seat.ControllerId != context.ControllerId)
            throw new InvalidOperationException("Not the active stable controller.");
        // Dispatch seam: an automatic seat marked Enhanced runs the second AI implementation, which currently falls back
        // to the original runner for every work item. Player seats always take the original path.
        ai = seat.Kind == ControllerKind.Automatic && seat.AiKind == AiKind.Enhanced
            ? EnhancedAiTurnRunner.Run(engine, definition, seat, ai, events, reports, terrainRoutes)
            : OriginalAiTurnRunner.Run(engine, definition, seat, ai, events, reports, terrainRoutes);
        if (engine.Boundary == SimulationBoundary.Stable)
            events.AddRange(engine.EndControl(context));
        AutomaticResponseRunner.Run(engine, events, definition.Rules.MilitaryCities);
        return ai;
    }

    internal static OriginalAiState Resume(SimulationEngine engine, List<DomainEvent> events,
        ScenarioSessionDefinition definition, OriginalAiState ai, List<OriginalAiWorkReport> reports, OriginalAiTerrainRoutes terrainRoutes)
    {
        if (ai.Continuation is not { } continuation || engine.Boundary != SimulationBoundary.Stable) return ai;
        return EndControl(engine, new(continuation.Seat.ControllerId), events, definition, ai, reports, terrainRoutes);
    }
}
