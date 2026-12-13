using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>An in-memory request for one training event at the next xun.</summary>
public sealed record TrainingEventDebug(int OfficerId, int EventId, int Xun)
{
    public static ImmutableArray<int> TraineeEvents { get; } = [.. Enumerable.Range(1, 27)];
    public static ImmutableArray<int> ChildEvents => KinshipTrainingEvents.Pool;

    public static bool CanSchedule(WorldSnapshot world, bool child, int officerId)
    {
        if (child)
        {
            var pupil = world.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == officerId);
            return pupil is { IsTraining: true, MentorId: int mentor } && pupil.PendingTeaching is null && pupil.PendingTacticChoices.IsDefaultOrEmpty &&
                CanTrain(world, pupil.ForceId, mentor);
        }
        var trainee = world.Simulation.Trainees.FirstOrDefault(t => t.OfficerId == officerId);
        return trainee is { Stage: TraineeStage.Training, MentorId: int teacher } && trainee.PendingMenu.IsEmpty &&
            (trainee.Flags & TraineeFlags.Away) == 0 && CanTrain(world, trainee.ForceId, teacher);
    }

    private static bool CanTrain(WorldSnapshot world, int force, int mentor) =>
        world.Simulation.Controls.Any(seat => seat.Kind == ControllerKind.Player && seat.ForceId == force) &&
        world.Officers.Any(p => p.Id == mentor && p.IsServing && p.OwnerId == force);

    internal static TrainingEventDebug? Take(WorldMutation world, bool child)
    {
        var request = child ? world.Simulation.ChildTrainingDebug : world.Simulation.TraineeTrainingDebug;
        if (request is null || KinshipRules.CurrentXun(world.Clock) < request.Xun) return null;
        world.SetSimulation(child ? world.Simulation with { ChildTrainingDebug = null }
            : world.Simulation with { TraineeTrainingDebug = null });
        return request;
    }
}

public sealed partial class SimulationEngine
{
    public bool SetPregnancyChanceDebug(int? permille)
    {
        if (permille is < 0 or > 1000) return false;
        return MutateKinship((world, _) =>
        {
            world.SetSimulation(world.Simulation with { PregnancyChanceDebugPermille = permille });
            return CommandRejection.None;
        }).Accepted;
    }

    public bool SetTrainingEventDebug(bool child, int officerId, int? eventId)
    {
        if (eventId is int id && (!(child ? TrainingEventDebug.ChildEvents : TrainingEventDebug.TraineeEvents).Contains(id) ||
            !TrainingEventDebug.CanSchedule(Snapshot, child, officerId))) return false;
        return MutateKinship((world, _) =>
        {
            var request = eventId is int chosen
                ? new TrainingEventDebug(officerId, chosen, KinshipRules.CurrentXun(world.Clock) + 1) : null;
            world.SetSimulation(child ? world.Simulation with { ChildTrainingDebug = request }
                : world.Simulation with { TraineeTrainingDebug = request });
            return CommandRejection.None;
        }).Accepted;
    }
}
