using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>The teaching evaluation of a trainee moved by one step, or was forced to an extreme value.</summary>
public sealed record TraineeEvaluationChangedEvent(GameClock Clock, int ForceId, int OfficerId,
    int Previous, int Current) : DomainEvent;

/// <summary>
/// Teaching evaluation E, 0..4, smaller is better. RE-0149 §评价 calls for two one-step helpers plus dedicated
/// events that write the extremes directly: improving never reaches 0 from 1, worsening never reaches 4 from 3.
/// Every ordinary conversation event (15..22) goes through these helpers, which is why "just a message" is wrong.
/// </summary>
public static class TraineeEvaluation
{
    public const int Minimum = 0;
    public const int Maximum = TraineeRecord.MaximumEvaluation;

    /// <summary>Balanced and strict start at 1, hands-on at 2 (RE-0149 §激活).</summary>
    public static int Initial(int policy)
    {
        if (policy is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(policy));
        return policy == 2 ? 2 : 1;
    }

    /// <summary>One step better: 2→1, 3→2, 4→3. Values 0 and 1 are already as good as a helper may go.</summary>
    public static int Improve(int evaluation)
    {
        EnsureRange(evaluation);
        return evaluation switch { 2 => 1, 3 => 2, 4 => 3, _ => evaluation };
    }

    /// <summary>One step worse: 0→1, 1→2, 2→3. Values 3 and 4 are already as bad as a helper may go.</summary>
    public static int Worsen(int evaluation)
    {
        EnsureRange(evaluation);
        return evaluation switch { 0 => 1, 1 => 2, 2 => 3, _ => evaluation };
    }

    internal static void Improve(WorldMutation world, List<DomainEvent> events, int officerId) =>
        Write(world, events, officerId, record => Improve(record.Evaluation));

    internal static void Worsen(WorldMutation world, List<DomainEvent> events, int officerId) =>
        Write(world, events, officerId, record => Worsen(record.Evaluation));

    /// <summary>
    /// Forces an extreme value. Only dedicated events (1/2/3/4) and debug commands may call this; the ordinary
    /// helpers above must never reach 0 or 4 on their own.
    /// </summary>
    internal static void Set(WorldMutation world, List<DomainEvent> events, int officerId, int evaluation)
    {
        EnsureRange(evaluation);
        Write(world, events, officerId, _ => evaluation);
    }

    private static void Write(WorldMutation world, List<DomainEvent> events, int officerId,
        Func<TraineeRecord, int> next)
    {
        var record = TrainingStudent.Find(world, officerId) ?? throw new InvalidOperationException("Unknown training student.");
        int value = next(record);
        if (value == record.Evaluation) return;
        TrainingStudent.Store(world, record with { Evaluation = value });
        events.Add(new TraineeEvaluationChangedEvent(world.Clock, record.ForceId, officerId,
            record.Evaluation, value));
    }

    private static void EnsureRange(int evaluation)
    {
        if (evaluation is < Minimum or > Maximum)
            throw new ArgumentOutOfRangeException(nameof(evaluation), evaluation, "Evaluation must be 0..4.");
    }
}
