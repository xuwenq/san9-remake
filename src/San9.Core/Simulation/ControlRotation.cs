using System.Collections.Immutable;

namespace San9.Core.Simulation;

/// <summary>Preserves the next unfinished seat, or the completed round, when force identities change.</summary>
internal static class ControlRotation
{
    internal static AiKind NewForceAi(WorldMutation world)
    {
        // Existing mixed campaigns (including one-seat benchmarks) keep their
        // original default. A unanimous non-barbarian roster carries its choice forward.
        bool any = false;
        foreach (var seat in world.Simulation.Controls)
        {
            var force = world.AllForces[seat.ForceId];
            if (force.IsBarbarian || force.IsEliminated || force.IsDormant) continue;
            if (seat.AiKind != AiKind.Enhanced) return AiKind.Original;
            any = true;
        }
        return any ? AiKind.Enhanced : AiKind.Original;
    }

    internal static void Replace(WorldMutation world, ImmutableArray<ControlSeat> controls)
    {
        var simulation = world.Simulation;
        var remaining = simulation.Controls.Skip(simulation.ActiveControl)
            .FirstOrDefault(seat => controls.Any(c => c.ForceId == seat.ForceId));
        int next = remaining is null ? controls.Length :
            controls.IndexOf(controls.Single(c => c.ForceId == remaining.ForceId));
        world.SetSimulation(simulation with { Controls = controls, ActiveControl = next });
    }
}
