using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>Unique automatic control entry, including the original economic work cycle.</summary>
internal static class AutomaticTurnRunner
{
    internal static (OriginalAiState Original, Mushu.MushuAiState Mushu) EndControl(SimulationEngine engine,
        CommandContext context, List<DomainEvent> events, ScenarioSessionDefinition definition,
        OriginalAiState ai, Mushu.MushuAiState mushu, List<OriginalAiWorkReport> reports,
        OriginalAiTerrainRoutes terrainRoutes, Mushu.OriginalAiTerrainRoutes mushuTerrainRoutes)
    {
        if (engine.Boundary != SimulationBoundary.Stable || engine.ActiveControl is not { } seat ||
            seat.ControllerId != context.ControllerId)
            throw new InvalidOperationException("Not the active stable controller.");
        // Dispatch seam: each automatic seat chooses its own implementation; player seats always take the original path.
        if (seat.Kind == ControllerKind.Automatic && seat.AiKind == AiKind.Mushu)
            mushu = MushuAiTurnRunner.Run(engine, definition, seat, mushu, events, reports, mushuTerrainRoutes);
        else if (seat.Kind == ControllerKind.Automatic && seat.AiKind == AiKind.Enhanced)
            ai = EnhancedAiTurnRunner.Run(engine, definition, seat, ai, events, reports, terrainRoutes);
        else
            ai = OriginalAiTurnRunner.Run(engine, definition, seat, ai, events, reports, terrainRoutes);
        if (engine.Boundary == SimulationBoundary.Stable)
            events.AddRange(engine.EndControl(context));
        AutomaticResponseRunner.Run(engine, events, definition.Rules.MilitaryCities);
        return (ai, mushu);
    }

    internal static (OriginalAiState Original, Mushu.MushuAiState Mushu) Resume(SimulationEngine engine, List<DomainEvent> events,
        ScenarioSessionDefinition definition, OriginalAiState ai, Mushu.MushuAiState mushu, List<OriginalAiWorkReport> reports,
        OriginalAiTerrainRoutes terrainRoutes, Mushu.OriginalAiTerrainRoutes mushuTerrainRoutes)
    {
        if (mushu.Continuation is { } continuation && engine.Boundary == SimulationBoundary.Stable)
            return EndControl(engine, new(continuation.Seat.ControllerId), events, definition, ai, mushu, reports,
                terrainRoutes, mushuTerrainRoutes);
        if (ai.Continuation is not { } original || engine.Boundary != SimulationBoundary.Stable) return (ai, mushu);
        return EndControl(engine, new(original.Seat.ControllerId), events, definition, ai, mushu, reports,
            terrainRoutes, mushuTerrainRoutes);
    }
}
