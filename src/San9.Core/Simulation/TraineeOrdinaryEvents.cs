using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// Ordinary events 15..24 plus the four extreme-value events 1..4 (RE-0149 §普通事件). 15..22 are the ones that
/// actually move the teaching evaluation through the one-step helpers — "just a message" was the old draft's
/// mistake. 15..24 leave no history entry; only 1..4 do.
/// </summary>
internal static class TraineeOrdinaryEvents
{
    internal static readonly ImmutableDictionary<int, TraineeEventHandler> Handlers =
        new Dictionary<int, TraineeEventHandler>
        {
            [15] = Understands,
            [16] = Confused,
            [17] = Encouraged,
            [18] = Scolded,
            [19] = ApproachesMentor,
            [20] = LosesConfidence,
            [1] = Admiration,
            [2] = AdmirationFades,
            [3] = Argument,
            [4] = FallsIll,
            [21] = HardTrainingRecovers,
            [22] = HardTrainingDespairs,
            [23] = Fatigue,
            [24] = Recovers
        }.ToImmutableDictionary();

    /// <summary>15 理解指导: E≥2; the mentor must be ahead of the student, then a second roll on his intellect.</summary>
    private static bool Understands(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation < 2)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;

        int advantage = (Sum(mentor.BaseAbilities) - Sum(record.Base)) / 4;
        if (!context.IsForced && (!context.Random.P(Percent(advantage)))) return false;
        int second = Math.Max(5, (mentor.BaseAbilities.Intelligence - 70) / 3 + 5);
        if (!context.IsForced && (!context.Random.P(Percent(second)))) return false;

        TraineeEvaluation.Improve(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 15);
        return true;
    }

    /// <summary>16 难以理解: E≤2 and a mentor whose fighting strength is under 30.</summary>
    private static bool Confused(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation > 2)) return false;
        var mentor = Mentor(context);
        if (mentor is null || (!context.IsForced && mentor.BaseAbilities.War >= 30)) return false;
        if (!context.IsForced && (!context.Random.P(Percent((50 - mentor.BaseAbilities.Intelligence) / 3)))) return false;

        TraineeEvaluation.Worsen(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 16);
        return true;
    }

    /// <summary>17 受到勉励: not strict, E≥2; the closer the pair, the likelier.</summary>
    private static bool Encouraged(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Policy == 1 || record.Evaluation < 2)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;
        if (!context.IsForced && (!context.Random.P(Percent(85 - Distance(mentor.Affinity, record.Affinity) / 8)))) return false;

        TraineeEvaluation.Improve(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 17);
        return true;
    }

    /// <summary>18 受到斥责: E≤2, reachable under a strict policy too; the farther apart, the likelier.</summary>
    private static bool Scolded(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation > 2)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;
        if (!context.IsForced && (!context.Random.P(Percent(Math.Max(1, Distance(mentor.Affinity, record.Affinity) / 7))))) return false;

        TraineeEvaluation.Worsen(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 18);
        return true;
    }

    /// <summary>19 接近老师: ambitious student already close to the mentor in at least two abilities.</summary>
    private static bool ApproachesMentor(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Ambition <= 10)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;
        int close = 0;
        if (Math.Abs(record.Base.War - mentor.BaseAbilities.War) < 10) close++;
        if (Math.Abs(record.Base.Intelligence - mentor.BaseAbilities.Intelligence) < 10) close++;
        if (Math.Abs(record.Base.Politics - mentor.BaseAbilities.Politics) < 10) close++;
        if (Math.Abs(record.Base.Leadership - mentor.BaseAbilities.Leadership) < 10) close++;
        if (!context.IsForced && (close < 2)) return false;
        if (!context.IsForced && (!context.Random.P(20))) return false;

        TraineeEvaluation.Improve(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 19);
        return true;
    }

    /// <summary>
    /// 20 失去自信: a strong mentor first passes a roll driven by how far above 85 he is, then must actually
    /// outclass the student by more than 40 in at least two abilities.
    /// </summary>
    private static bool LosesConfidence(in TraineeEventContext context)
    {
        var record = context.Record;
        var mentor = Mentor(context);
        if (mentor is null) return false;

        var mentorBase = mentor.BaseAbilities;
        int pressure = Math.Max(0, mentorBase.War - 85) + Math.Max(0, mentorBase.Intelligence - 85) +
            Math.Max(0, mentorBase.Politics - 85) + Math.Max(0, mentorBase.Leadership - 85);
        if (!context.IsForced && (!context.Random.P(Percent(pressure / 4)))) return false;

        int outclassed = 0;
        if (mentorBase.War - record.Base.War > 40) outclassed++;
        if (mentorBase.Intelligence - record.Base.Intelligence > 40) outclassed++;
        if (mentorBase.Politics - record.Base.Politics > 40) outclassed++;
        if (mentorBase.Leadership - record.Base.Leadership > 40) outclassed++;
        if (!context.IsForced && (outclassed < 2)) return false;

        TraineeEvaluation.Worsen(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 20);
        return true;
    }

    /// <summary>1 仰慕激励: opposite sex, history room, forced to E=0 and recorded.</summary>
    private static bool Admiration(in TraineeEventContext context) => AdmirationStep(context, 1, 0);

    /// <summary>2 仰慕消沉: same gate but forced to E=4.</summary>
    private static bool AdmirationFades(in TraineeEventContext context) => AdmirationStep(context, 2, 4);

    private static bool AdmirationStep(in TraineeEventContext context, int eventId, int target)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HistoryFull(record) || TraineeEvents.HasHistory(record, eventId))) return false;
        if (!context.IsForced && (record.Evaluation == (target == 0 ? 0 : 4))) return false;
        var mentor = Mentor(context);
        if (mentor is null || (!context.IsForced && mentor.IsFemale == record.IsFemale)) return false;

        int age = context.World.Clock.Year + 1 - record.BirthYear;
        int chance = Math.Max(75 - Distance(mentor.Affinity, record.Affinity), 3 * (35 - age));
        if (!context.IsForced && (!context.Random.P(Percent(chance)))) return false;
        if (!context.IsForced && (!context.Random.P(25))) return false;

        TraineeEvaluation.Set(context.World, context.Events, record.OfficerId, target);
        Settle(context, eventId);
        return true;
    }

    /// <summary>3 争论: a coin decides whether the argument ends in admiration (0) or despair (4).</summary>
    private static bool Argument(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HistoryFull(record) || TraineeEvents.HasHistory(record, 3))) return false;
        if (!context.IsForced && (record.Countdown == 0)) return false;
        if (!context.IsForced && (record.Evaluation is 0 or 4)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;

        int chance = Math.Min(5, (record.Policy == 1 ? 10 : 0) + Distance(mentor.Affinity, record.Affinity) / 7);
        if (!context.IsForced && (!context.Random.P(Percent(chance)))) return false;

        TraineeEvaluation.Set(context.World, context.Events, record.OfficerId, context.Random.P(50) ? 0 : 4);
        Settle(context, eventId: 3);
        return true;
    }

    /// <summary>4 病倒休养: E≤2, forced to 3 and recorded, but never paused and never wounded.</summary>
    private static bool FallsIll(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HistoryFull(record) || TraineeEvents.HasHistory(record, 4))) return false;
        if (!context.IsForced && (record.Evaluation > 2)) return false;
        if (!context.IsForced && (!context.Random.P(10))) return false;

        TraineeEvaluation.Set(context.World, context.Events, record.OfficerId, 3);
        Settle(context, eventId: 4);
        return true;
    }

    /// <summary>21 严训振作: strict only.</summary>
    private static bool HardTrainingRecovers(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Policy != 1 || record.Evaluation == 0)) return false;
        if (!context.IsForced && (!context.Random.P(10))) return false;

        TraineeEvaluation.Improve(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 21);
        return true;
    }

    /// <summary>22 严训消沉: strict only.</summary>
    private static bool HardTrainingDespairs(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Policy != 1 || record.Evaluation == 4)) return false;
        if (!context.IsForced && (!context.Random.P(10))) return false;

        TraineeEvaluation.Worsen(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 22);
        return true;
    }

    /// <summary>23 疲劳不适: E≤1, worsens the mood but never wounds.</summary>
    private static bool Fatigue(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation > 1)) return false;
        if (!context.IsForced && (!context.Random.P(10))) return false;

        TraineeEvaluation.Worsen(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 23);
        return true;
    }

    /// <summary>24 身体好转: E≥2.</summary>
    private static bool Recovers(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (record.Evaluation < 2)) return false;
        if (!context.IsForced && (!context.Random.P(10))) return false;

        TraineeEvaluation.Improve(context.World, context.Events, record.OfficerId);
        TraineeEvents.Report(context, record.OfficerId, 24);
        return true;
    }

    /// <summary>Writes the history entry for the four recorded ordinary events and reports them.</summary>
    private static void Settle(in TraineeEventContext context, int eventId)
    {
        int officerId = context.Record.OfficerId;
        var current = TrainingStudent.Find(context.World, officerId)!;
        TraineeEvents.Settle(context, current, eventId);
    }

    /// <summary>RE-0149 probabilities are raw integer divisions and can fall outside 0..100 on edited input.</summary>
    private static int Percent(int value) => Math.Clamp(value, 0, 100);

    private static OfficerState? Mentor(in TraineeEventContext context) =>
        context.Record.MentorId is int id && context.World.AllOfficers.TryGetValue(id, out var mentor) &&
        mentor.IsServing && mentor.OwnerId == context.Record.ForceId ? mentor : null;

    /// <summary>RE-0149 d(A,B): 150-point ring distance, then truncated to 50.</summary>
    private static int Distance(int first, int second)
    {
        int raw = Math.Abs(first - second);
        return Math.Min(50, Math.Min(raw, 150 - raw));
    }

    private static int Sum(OfficerAbilities abilities) =>
        abilities.War + abilities.Intelligence + abilities.Politics + abilities.Leadership;
}
