using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class KinshipTrainingEvents
{
    internal static readonly ImmutableArray<int> Pool =
        [3, 4, 6, 7, 8, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27];

    internal static void Resolve(WorldMutation world, List<DomainEvent> events,
        TraineeRecord student, MilitaryRulebook? military, int? forcedEvent)
    {
        var stream = TrainingStudent.StreamName(world, student);
        var random = new TraineeRandom(world.RandomStreamState(stream));
        var context = new TraineeEventContext(world, events, student, random, military?.Tactics);
        if (forcedEvent is int id && Pool.Contains(id))
        {
            var directed = context with { ForcedEventId = id };
            if (TraineeEvents.DefaultResolver(id == 7 ? 6 : id)?.Invoke(directed) != true)
                TraineeEvents.Report(directed, student.OfficerId, id);
        }
        else if (forcedEvent is null)
            TraineeEvents.DispatchStudent(context, id => Pool.Contains(id) ? TraineeEvents.DefaultResolver(id) : null);
        world.SetRandomStreamState(stream, random.State);
    }
}
