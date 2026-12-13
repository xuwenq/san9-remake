using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>One event id settled for a trainee; the id is also the message key the UI resolves.</summary>
public sealed record TraineeEventResolvedEvent(GameClock Clock, int ForceId, int OfficerId, int EventId) : DomainEvent
{
    /// <summary>
    /// The mentor who was in charge before the event ran, for the two events that replace him (6 学生换师, 8 导师辞任).
    /// Without it the page has only the live record, which already names the successor — and event 8's 「属下才具不足」
    /// would be spoken by the man who just took over.
    /// </summary>
    public int? PreviousMentorId { get; init; }
}

/// <summary>
/// Special events 5..14 (RE-0149 §特殊事件). Only 5/6/8/9/11/12/14 are attempts; 7, 10 and 13 are outcome codes
/// recorded by the refusal branches of 6, 9 and 12 and are never tried as events of their own.
/// </summary>
internal static class TraineeSpecialEvents
{
    /// <summary>Both the officer's and the student's training wounds stop at 7.</summary>
    internal const int MaximumInjury = 7;

    internal static readonly ImmutableDictionary<int, TraineeEventHandler> Handlers =
        new Dictionary<int, TraineeEventHandler>
        {
            [5] = Extend,
            [6] = RequestChangeMentor,
            [8] = MentorResigns,
            [9] = LeaveGuidance,
            [11] = GoHome,
            [12] = RequestTravel,
            [14] = Clash
        }.ToImmutableDictionary();

    /// <summary>
    /// 5 延长: only at C=2 (the window plus C div 3 = 0), not already extended. Δ is the growth since the starting
    /// snapshot; the chance is max(0, 70−Δ), then at least two items must still have more than 10 headroom.
    /// </summary>
    private static bool Extend(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && ((record.Flags & TraineeFlags.Extended) != 0)) return false;
        if (!context.IsForced && record.Countdown / 3 != 0) return false;
        int grown = Sum(record.Base) - record.InitialSum;
        if (!context.IsForced && (!context.Random.P(Math.Max(0, 70 - grown)))) return false;
        int headroom = 0;
        if (record.Caps.War - record.Base.War > 10) headroom++;
        if (record.Caps.Intelligence - record.Base.Intelligence > 10) headroom++;
        if (record.Caps.Politics - record.Base.Politics > 10) headroom++;
        if (record.Caps.Leadership - record.Base.Leadership > 10) headroom++;
        if (!context.IsForced && (headroom < 2)) return false;

        // +3 xun and the one-shot extended flag; the growth that C=2 would have awarded is skipped.
        Commit(context, record with
        {
            Countdown = Math.Min(TraineeRecord.InitialCountdown, record.Countdown + 3), Flags = record.Flags | TraineeFlags.Extended
        }, 5);
        return true;
    }

    /// <summary>
    /// 6/7 学生换师. The qualification person is the first stored serving non-ruler, non-mentor officer; at least
    /// one of his current abilities must beat the mentor by more than 10. A successful roll then needs either the
    /// latest history entry to be 14 or a ruler that sits closer to the student than to the mentor (P(50)); that
    /// reselects and records 6, otherwise the request is refused and 7 is recorded.
    /// </summary>
    private static bool RequestChangeMentor(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HasHistory(record, 6) || TraineeEvents.HasHistory(record, 7))) return false;
        if (!context.IsForced && (record.Countdown is 8 or 0)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;
        var ruler = Ruler(context);
        if (!context.IsForced && (ruler is not null && ruler.Id == mentor.Id)) return false;

        if (context.ForcedEventId is int choice)
        {
            Commit(context, choice == 6 ? Reselect(context, record, mentor.Id) : record, choice,
                choice == 6 ? mentor.Id : null);
            return true;
        }

        var choices = TraineeMentors.Candidates(Snapshot(context.World), record.ForceId,
            excludeRuler: true, excludedMentor: mentor.Id);
        if (choices.IsEmpty || !context.World.AllOfficers.TryGetValue(choices[0], out var challenger)) return false;
        if (!context.IsForced && (!AnyItemAbove(challenger.BaseAbilities, mentor.BaseAbilities, 10))) return false;
        if (!context.IsForced && (!context.Random.P(2 * (8 - record.Countdown)))) return false;

        bool lastWasClash = TraineeEvents.LatestHistory(record) == 14;
        bool rulerPrefers = !lastWasClash && ruler is not null &&
            Distance(ruler.Affinity, mentor.Affinity) > Distance(ruler.Affinity, record.Affinity) &&
            context.Random.P(50);
        if (lastWasClash || rulerPrefers)
        {
            Commit(context, Reselect(context, record, mentor.Id), 6, mentor.Id);
            return true;
        }
        Commit(context, record, 7);
        return true;
    }

    /// <summary>
    /// 8 导师辞任. Same first-person rule, but only leadership is compared (the original calls the "highest item"
    /// selector and then reads leadership in every branch) and the chance is min(10, 2×difference).
    /// </summary>
    private static bool MentorResigns(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HasHistory(record, 8))) return false;
        if (!context.IsForced && (record.Countdown is 8 or 0)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;
        var ruler = Ruler(context);
        if (!context.IsForced && (ruler is not null && ruler.Id == mentor.Id)) return false;

        if (context.IsForced)
        {
            Commit(context, Reselect(context, record, mentor.Id), 8, mentor.Id);
            return true;
        }

        var choices = TraineeMentors.Candidates(Snapshot(context.World), record.ForceId,
            excludeRuler: true, excludedMentor: mentor.Id);
        if (choices.IsEmpty || !context.World.AllOfficers.TryGetValue(choices[0], out var challenger)) return false;
        int difference = challenger.BaseAbilities.Leadership - mentor.BaseAbilities.Leadership;
        if (!context.IsForced && (difference <= 0)) return false;
        if (!context.IsForced && (!context.Random.P(Math.Min(10, 2 * difference)))) return false;

        Commit(context, Reselect(context, record, mentor.Id), 8, mentor.Id);
        return true;
    }

    /// <summary>
    /// 9/10 不堪指导. A second roll against the ruler distance decides whether the student actually leaves
    /// (record 9, paused) or merely records the complaint (10, keeps training).
    /// </summary>
    private static bool LeaveGuidance(in TraineeEventContext context)
    {
        var record = context.Record;
        foreach (int blocked in new[] { 9, 10, 12, 13 })
            if (!context.IsForced && TraineeEvents.HasHistory(record, blocked)) return false;
        if (!context.IsForced && (record.Countdown is 8 or 0)) return false;
        if (!context.IsForced && (record.Evaluation == 4)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;

        int chance = (record.Policy == 1 ? 10 : 0) + Distance(mentor.Affinity, record.Affinity) / 7;
        if (!context.IsForced && (!context.Random.P(chance))) return false;

        var ruler = Ruler(context);
        int rulerDistance = ruler is null ? 0 : Distance(ruler.Affinity, record.Affinity);
        if (context.ForcedEventId == 9 || (!context.IsForced && context.Random.P(rulerDistance)))
            Commit(context, record with { Flags = record.Flags | TraineeFlags.Away }, 9);
        else
            Commit(context, record, 10);
        return true;
    }

    /// <summary>11 返乡: chance 10−C, records 11 and pauses.</summary>
    private static bool GoHome(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HasHistory(record, 11))) return false;
        if (!context.IsForced && (record.Countdown == 0)) return false;
        if (!context.IsForced && (!context.Random.P(10 - record.Countdown))) return false;
        Commit(context, record with { Flags = record.Flags | TraineeFlags.Away }, 11);
        return true;
    }

    /// <summary>
    /// 12/13 请求旅行: chance 10−C, then R(100) against 5×righteousness decides travel (12, paused) versus a
    /// refused request (13, keeps training).
    /// </summary>
    private static bool RequestTravel(in TraineeEventContext context)
    {
        var record = context.Record;
        foreach (int blocked in new[] { 9, 10, 12, 13 })
            if (!context.IsForced && TraineeEvents.HasHistory(record, blocked)) return false;
        if (!context.IsForced && (record.Countdown is 8 or 0)) return false;
        if (!context.IsForced && (!context.Random.P(10 - record.Countdown))) return false;

        if (context.ForcedEventId == 12 || (!context.IsForced && context.Random.R(100) >= 5 * record.Righteousness))
            Commit(context, record with { Flags = record.Flags | TraineeFlags.Away }, 12);
        else
            Commit(context, record, 13);
        return true;
    }

    /// <summary>
    /// 14 师生冲突: a strict, low-education mentor in a bad relationship with an able student. The injury lands on
    /// the mentor when the student is more than twice as strong, on the student when the mentor is stronger, and
    /// nowhere in between.
    /// </summary>
    private static bool Clash(in TraineeEventContext context)
    {
        var record = context.Record;
        if (!context.IsForced && (TraineeEvents.HasHistory(record, 14))) return false;
        if (!context.IsForced && (record.Countdown < 3)) return false;
        var mentor = Mentor(context);
        if (mentor is null) return false;
        var ruler = Ruler(context);
        if (!context.IsForced && (ruler is not null && ruler.Id == mentor.Id)) return false;
        if (!context.IsForced && (mentor.BaseAbilities.Intelligence >= 70 || mentor.BaseAbilities.Politics >= 70)) return false;
        if (!context.IsForced && (mentor.Personality is not (0 or 1))) return false;
        if (!context.IsForced && (record.Policy != 1)) return false;
        if (!context.IsForced && (record.Evaluation < 2)) return false;

        int chance = Math.Max(10, Distance(mentor.Affinity, record.Affinity) / 2);
        if (!context.IsForced && (!context.Random.P(chance))) return false;

        TraineeRecord updated = record;
        if (record.Base.War > 2 * mentor.BaseAbilities.War)
            context.World.Replace(mentor with
            {
                Injury = Math.Min(MaximumInjury, mentor.Injury + 1)
            });
        else if (mentor.BaseAbilities.War > record.Base.War)
            updated = record with { Injury = Math.Min(MaximumInjury, record.Injury + 1) };

        Commit(context, updated, 14);
        return true;
    }

    /// <summary>
    /// The replacement mentor. RE-0149 says the qualification person is not the designated new mentor, so this
    /// mirrors the reference-repair search (ruler allowed, previous mentor excluded) instead of reusing the
    /// challenger that opened the event.
    /// </summary>
    private static TraineeRecord Reselect(in TraineeEventContext context, TraineeRecord record, int oldMentor)
    {
        var choices = TraineeMentors.Candidates(Snapshot(context.World), record.ForceId,
            excludeRuler: false, excludedMentor: oldMentor);
        if (choices.IsEmpty) return record;
        TraineeMentors.Assign(context.World, record.OfficerId, choices[0], record.Policy);
        return TrainingStudent.Find(context.World, record.OfficerId)!;
    }

    private static void Commit(in TraineeEventContext context, TraineeRecord updated, int eventId,
        int? previousMentorId = null) => TraineeEvents.Settle(context, updated, eventId, previousMentorId);

    private static OfficerState? Mentor(in TraineeEventContext context) =>
        context.Record.MentorId is int id && context.World.AllOfficers.TryGetValue(id, out var mentor) &&
        mentor.IsServing && mentor.OwnerId == context.Record.ForceId ? mentor : null;

    private static OfficerState? Ruler(in TraineeEventContext context)
    {
        if (!context.World.AllForces.TryGetValue(context.Record.ForceId, out var force) ||
            force.LeaderId is not int rulerId) return null;
        return context.World.AllOfficers.TryGetValue(rulerId, out var ruler) ? ruler : null;
    }

    private static WorldSnapshot Snapshot(WorldMutation world) => new(world.Clock, world.Simulation)
    {
        Forces = world.AllForces.Values.ToImmutableArray(),
        Officers = world.Officers.Values.ToImmutableArray()
    };

    /// <summary>RE-0149 d(A,B): 150-point ring distance, then truncated to 50.</summary>
    private static int Distance(int first, int second)
    {
        int raw = Math.Abs(first - second);
        return Math.Min(50, Math.Min(raw, 150 - raw));
    }

    private static int Sum(OfficerAbilities abilities) =>
        abilities.War + abilities.Intelligence + abilities.Politics + abilities.Leadership;

    private static bool AnyItemAbove(OfficerAbilities abilities, OfficerAbilities reference, int margin) =>
        abilities.War > reference.War + margin || abilities.Intelligence > reference.Intelligence + margin ||
        abilities.Politics > reference.Politics + margin || abilities.Leadership > reference.Leadership + margin;
}
