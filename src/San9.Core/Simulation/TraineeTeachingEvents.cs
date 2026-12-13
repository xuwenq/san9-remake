using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// Teaching events 25/26/27 (RE-0149 §教学事件). All three need a serving mentor and a trainee whose evaluation is
/// not 4. Event 25 only opens the menu — the choice of project belongs to the interaction layer (U-16) — while
/// 26 and 27 grant on the spot because they carry no decision.
/// </summary>
internal static class TraineeTeachingEvents
{
    /// <summary>Tactic ids the event 26 ENTRY pool never offers (first tactics of each category plus 28).</summary>
    private static readonly ImmutableHashSet<int> InsightEntryBlocked = [0, 3, 6, 9, 12, 16, 20, 24, 27, 28];

    /// <summary>
    /// Tactic ids the event 26 EFFECT pool never offers (highest tactics of each category plus 29). D-07 keeps the
    /// original's mismatch: a hit may grant nothing, or grant something the entry pool had excluded.
    /// </summary>
    private static readonly ImmutableHashSet<int> InsightEffectBlocked = [2, 5, 8, 11, 14, 18, 22, 26, 29, 30];

    internal static readonly ImmutableDictionary<int, TraineeEventHandler> Handlers =
        new Dictionary<int, TraineeEventHandler>
        {
            [25] = SelectTraining,
            [26] = JointInsight,
            [27] = MasteryTransfer
        }.ToImmutableDictionary();

    /// <summary>
    /// 25 选择训练: E!=4, unlearned tactics remain, then P(35/30/45 by policy). The four-slot menu is drawn here,
    /// when the event hits, and written to the record: the interaction layer only reads it, so a query consumes no
    /// randomness and a reload cannot reshuffle the slots. The choice itself is settled by
    /// <see cref="TraineeTeaching.Settle"/> from the command side.
    /// </summary>
    private static bool SelectTraining(in TraineeEventContext context)
    {
        if (context.Tactics is null) return false;
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation == TraineeRecord.MaximumEvaluation)) return false;
        if (Mentor(context) is not { } mentor) return false;
        if (!context.IsForced && (TraineeTeaching.OfficerTactics(context.Tactics).All(record.LearnedTactics.Contains))) return false;
        if (!context.IsForced && (!context.Random.P(TraineeTeaching.SelectChance(record.Policy)))) return false;

        var eligible = TraineeTeaching.Eligible(record, mentor, context.Tactics);
        var menu = TraineeTeaching.Menu(eligible, TraineeTeaching.ActingAllowed(context.World, record, mentor),
            context.Random);
        // A menu too short to show still counts as settled and still blocks 26/27 (RE-0149: 调度成功仍拦住).
        if (!menu.IsEmpty) TrainingStudent.Store(context.World, record with { PendingMenu = menu });
        TraineeEvents.Report(context, record.OfficerId, 25);
        return true;
    }

    /// <summary>
    /// 26 共同领悟: the entry pool excludes the "first" tactics, the effect pool the "highest" ones. A hit with an
    /// empty effect pool still counts as settled and still blocks 27.
    /// </summary>
    private static bool JointInsight(in TraineeEventContext context)
    {
        if (context.Tactics is null) return false;
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation == TraineeRecord.MaximumEvaluation)) return false;
        if (Mentor(context) is not { } mentor) return false;

        var entry = Unshared(context.Tactics, record, mentor, InsightEntryBlocked);
        if (!context.IsForced && (entry.IsEmpty)) return false;
        if (!context.IsForced && (!context.Random.P(Math.Clamp((record.Base.Intelligence - 25) / 3, 0, 100)))) return false;

        TraineeEvents.Report(context, record.OfficerId, 26);
        var effect = Unshared(context.Tactics, record, mentor, InsightEffectBlocked);
        if (effect.IsEmpty) return true;

        int tacticId = effect[context.Random.R(effect.Length)];
        bool mentorShares = context.Random.P(50);
        TraineeTeaching.Award(context.World, context.Events, record.OfficerId, tacticId, mentorShares,
            context.Random, context.Tactics);
        return true;
    }

    /// <summary>27 掌握传授: the mentor knows it, the student does not; the chance is policy + evaluation + his intellect.</summary>
    private static bool MasteryTransfer(in TraineeEventContext context)
    {
        if (context.Tactics is null) return false;
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation == TraineeRecord.MaximumEvaluation)) return false;
        if (Mentor(context) is not { } mentor) return false;

        var pool = TraineeTeaching.OfficerTactics(context.Tactics)
            .Where(id => mentor.LearnedTactics.Contains(id) && !record.LearnedTactics.Contains(id)).ToImmutableArray();
        if (!context.IsForced && (pool.IsEmpty)) return false;

        int chance = TraineeTeaching.MasteryChance(record.Policy, record.Evaluation,
            mentor.BaseAbilities.Intelligence);
        if (!context.IsForced && (!context.Random.P(chance))) return false;

        TraineeEvents.Report(context, record.OfficerId, 27);
        if (pool.IsEmpty) return true;
        // "导师不加熟练度": the transfer deliberately skips the mentor's proficiency, so no sharing flag here.
        TraineeTeaching.Award(context.World, context.Events, record.OfficerId,
            pool[context.Random.R(pool.Length)], mentorShares: false, context.Random, context.Tactics);
        return true;
    }

    /// <summary>Tactics neither side knows, minus the pool's own exclusions, inside 0..30.</summary>
    private static ImmutableArray<int> Unshared(IReadOnlyDictionary<int, TacticRule> tactics, TraineeRecord record,
        OfficerState mentor, ImmutableHashSet<int> blocked) =>
        [.. TraineeTeaching.OfficerTactics(tactics)
            .Where(id => !blocked.Contains(id) && !record.LearnedTactics.Contains(id) &&
                         !mentor.LearnedTactics.Contains(id))];

    private static OfficerState? Mentor(in TraineeEventContext context) =>
        context.Record.MentorId is int id && context.World.AllOfficers.TryGetValue(id, out var mentor) &&
        mentor.IsServing && mentor.OwnerId == context.Record.ForceId ? mentor : null;
}
