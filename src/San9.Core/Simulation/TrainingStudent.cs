using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>Adapts either student's training data without adding children to the promotion roster.</summary>
internal static class TrainingStudent
{
    internal static VirtualChildRecord? Child(WorldMutation world, int officerId) =>
        world.Simulation.VirtualChildren.FirstOrDefault(child => child.Id == officerId && !child.IsAdult);

    internal static TraineeRecord? Find(WorldMutation world, int officerId) =>
        world.Simulation.Trainees.FirstOrDefault(record => record.OfficerId == officerId)
        ?? (Child(world, officerId) is { } child ? Read(world, child) : null);

    internal static TraineeRecord Read(WorldMutation world, VirtualChildRecord child) => new(child.Id, child.ForceId)
    {
        Stage = TraineeStage.Training, MentorId = child.MentorId, Policy = child.Policy,
        Initial = child.Initial, InitialSum = KinshipBirth.AbilitySum(child.Initial),
        Base = child.Current, Caps = new(100, 100, 100, 100),
        Countdown = VirtualChildRecord.MaximumGrowthSteps - child.GrowthSteps,
        Affinity = child.Affinity, Personality = child.Personality, Injury = child.Injury,
        BirthYear = world.Clock.Year - 16, IsFemale = child.IsFemale, Ambition = 10,
        History = child.TrainingHistory, Evaluation = child.Evaluation, Proficiencies = child.Proficiencies,
        PendingMenu = child.PendingTeaching?.Projects ?? [],
        LearnedTactics = child.LearnedTactics.ToImmutableSortedSet()
    };

    internal static void Store(WorldMutation world, TraineeRecord student)
    {
        if (Child(world, student.OfficerId) is not { } child)
        {
            world.ReplaceTrainee(student);
            return;
        }
        KinshipTraining.Store(world, child with
        {
            Current = student.Base, MentorId = student.MentorId, Policy = student.Policy, Injury = student.Injury,
            Evaluation = student.Evaluation, TrainingHistory = student.History, Proficiencies = student.Proficiencies,
            LearnedTactics = [.. student.LearnedTactics],
            PendingTeaching = student.PendingMenu.IsEmpty ? null : new(child.GrowthSteps, student.PendingMenu)
        });
    }

    internal static string StreamName(WorldMutation world, TraineeRecord student) =>
        Child(world, student.OfficerId) is null
            ? TraineeActivation.StreamName(student.ForceId)
            : $"child-training/{student.OfficerId}";
}
