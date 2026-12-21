using System.Collections.Immutable;

namespace San9.Core.Simulation;

public sealed partial class SimulationEngine
{
    /// <summary>Changes control without reopening completed seats or changing orders and corps delegation.</summary>
    public void SetForceControl(int forceId, ControllerKind kind) => SetForceControls([forceId], kind);

    /// <summary>
    /// Replaces the whole player-controlled set in one stable-boundary transaction. Seats in the set become
    /// player-controlled and the rest become computer-controlled; this is also how an observer (all forces
    /// delegated) takes a force back. Seat order keeps completed seats and puts player seats first afterwards.
    /// </summary>
    public void SetPlayerForces(IReadOnlyCollection<int> forceIds)
    {
        ArgumentNullException.ThrowIfNull(forceIds);
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Control changes require a stable strategy boundary.");
        var state = Snapshot;
        var target = forceIds.ToHashSet();
        if (target.Count != forceIds.Count || target.Any(id =>
            !state.Forces.Any(f => f.Id == id && !f.IsDormant && !f.IsEliminated && !f.IsBarbarian) ||
            !state.Simulation.Controls.Any(c => c.ForceId == id)))
            throw new ArgumentException("Invalid player force selection.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            var active = state.Simulation.ActiveControl;
            var controls = mutation.Simulation.Controls.Select(c =>
            {
                bool player = target.Contains(c.ForceId);
                if (player == (c.Kind == ControllerKind.Player)) return c;
                return player
                    ? new ControlSeat("player", c.ForceId, ControllerKind.Player) { AiKind = c.AiKind }
                    : new ControlSeat($"ai:{c.ForceId}", c.ForceId, ControllerKind.Automatic) { AiKind = c.AiKind };
            }).ToArray();
            var ordered = controls.Take(active).Concat(controls.Skip(active)
                .OrderBy(c => c.Kind == ControllerKind.Player ? 0 : 1));
            mutation.SetSimulation(mutation.Simulation with { Controls = ordered.ToImmutableArray() });
            _world.Commit(mutation);
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>Delegates all player seats together, preserving their relative action order.</summary>
    public void HandOverAllForces() => SetForceControls(Snapshot.Simulation.Controls
        .Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).ToHashSet(), ControllerKind.Automatic);

    /// <summary>Changes which AI implementation drives a seat. Control kind, controller id, seat order and corps
    /// delegation stay untouched, so a later control transfer inherits the new choice.</summary>
    public void SetForceAiKind(int forceId, AiKind kind) => SetForceAiKinds([forceId], kind);

    /// <summary>Applies one AI kind to every seat, so a force handed to the computer keeps the same choice.</summary>
    public void SetAllForcesAiKind(AiKind kind) => SetForceAiKinds(Snapshot.Simulation.Controls.Select(c => c.ForceId).ToHashSet(), kind);

    private void SetForceAiKinds(HashSet<int> forceIds, AiKind kind)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("AI kind changes require a stable strategy boundary.");
        var state = Snapshot;
        if (!Enum.IsDefined(kind) || forceIds.Count == 0 || forceIds.Any(forceId =>
            !state.Simulation.Controls.Any(c => c.ForceId == forceId)))
            throw new ArgumentException("Invalid AI kind transition.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            // Seat order and controller ids must not move: the AI kind is orthogonal to the control rotation.
            var controls = mutation.Simulation.Controls.Select(c =>
                forceIds.Contains(c.ForceId) ? c with { AiKind = kind } : c).ToImmutableArray();
            mutation.SetSimulation(mutation.Simulation with { Controls = controls });
            _world.Commit(mutation);
        }
        finally { _world.ExitExecution(); }
    }

    private void SetForceControls(HashSet<int> forceIds, ControllerKind kind)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Control changes require a stable strategy boundary.");
        var state = Snapshot;
        if (!Enum.IsDefined(kind) || forceIds.Count == 0 || forceIds.Any(forceId =>
            !state.Forces.Any(f => f.Id == forceId && !f.IsDormant && !f.IsEliminated && !f.IsBarbarian) ||
            !state.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind != kind)))
            throw new ArgumentException("Invalid force control transition.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            var controls = mutation.Simulation.Controls.Select(c =>
                forceIds.Contains(c.ForceId) ? new ControlSeat(kind == ControllerKind.Player ? "player" : $"ai:{c.ForceId}", c.ForceId, kind) { AiKind = c.AiKind } :
                c).ToArray();
            var ordered = controls.Take(state.Simulation.ActiveControl).Concat(controls.Skip(state.Simulation.ActiveControl)
                .OrderBy(c => c.Kind == ControllerKind.Player ? 0 : 1));
            mutation.SetSimulation(mutation.Simulation with { Controls = ordered.ToImmutableArray() });
            _world.Commit(mutation);
        }
        finally { _world.ExitExecution(); }
    }
}
