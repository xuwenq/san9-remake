using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// One event attempt for one trainee: the mutation to write through, the event list to report into, the record as
/// it stood when the pass started, the force's named random stream, and the tactic catalogue the teaching events
/// read. Handlers must not re-read the record from the world; the dispatcher owns the stream and persists it even
/// when the attempt fails (the dice were consumed).
/// </summary>
internal readonly record struct TraineeEventContext(WorldMutation World, List<DomainEvent> Events,
    TraineeRecord Record, TraineeRandom Random, IReadOnlyDictionary<int, TacticRule>? Tactics = null)
{
    public int? ForcedEventId { get; init; }
    public bool IsForced => ForcedEventId.HasValue;
}

/// <summary>
/// Resolves one event id for one trainee. Returns true when the event settled (hit) — even if the event itself
/// produced no reward — and false when its gates or rolls failed, so the dispatcher may try the next id.
/// </summary>
internal delegate bool TraineeEventHandler(in TraineeEventContext context);

/// <summary>
/// Event dispatch. RE-0149 §调度与全部事件 fixes three tiers tried in order inside the active phase:
/// special (C=8/5/2, H&lt;3) 5→6→8→9→11→12→14, then teaching 25→26→27, then ordinary
/// 15→16→17→18→19→20→1→2→3→21→22→23→4→24. Teaching and ordinary share one outer gate of C&lt;9 with no C&gt;0
/// gate. The first hit ends the pass; a failed id never falls back to a later one.
/// </summary>
internal static class TraineeEvents
{
    /// <summary>Countdowns where the special tier is attempted at all.</summary>
    internal static readonly ImmutableArray<int> SpecialWindow = [8, 5, 2];

    internal static readonly ImmutableArray<int> SpecialOrder = [5, 6, 8, 9, 11, 12, 14];
    internal static readonly ImmutableArray<int> TeachingOrder = [25, 26, 27];
    internal static readonly ImmutableArray<int> OrdinaryOrder =
        [15, 16, 17, 18, 19, 20, 1, 2, 3, 21, 22, 23, 4, 24];

    /// <summary>
    /// Handlers by event id: teaching 25..27, special 5..14, then ordinary 15..24 and 1..4. An id without a handler
    /// is simply not eligible, which keeps the tier order observable before every event exists.
    /// </summary>
    private static readonly ImmutableDictionary<int, TraineeEventHandler> Registry =
        TraineeTeachingEvents.Handlers
            .AddRange(TraineeSpecialEvents.Handlers)
            .AddRange(TraineeOrdinaryEvents.Handlers);

    /// <summary>
    /// Settles a hit that must remember its event id: writes the id into the history and reports the event. Events
    /// 15..24 use <see cref="Report"/> instead because they leave no trace in the history.
    /// </summary>
    internal static void Settle(in TraineeEventContext context, TraineeRecord updated, int eventId,
        int? previousMentorId = null)
    {
        TrainingStudent.Store(context.World, updated with
        {
            History = Remember(updated.History, eventId)
        });
        Report(context, updated.OfficerId, eventId, previousMentorId);
    }

    internal static void Report(in TraineeEventContext context, int officerId, int eventId, int? previousMentorId = null)
    {
        if (TrainingStudent.Child(context.World, officerId) is { } child)
        {
            KinshipTraining.Store(context.World, child with { EventLog = child.EventLog.Add(eventId.ToString()) });
            if (eventId == 25)
            {
                if (child.PendingTeaching is { } prompt)
                    context.Events.Add(new ChildTeachingRequestedEvent(context.World.Clock, child.ForceId, officerId, prompt.Step));
                return;
            }
            context.Events.Add(new ChildTrainingEvent(context.World.Clock, child.ForceId, officerId, eventId, previousMentorId, child.MentorId));
            return;
        }
        context.Events.Add(new TraineeEventResolvedEvent(context.World.Clock, context.Record.ForceId, officerId,
            eventId) { PreviousMentorId = previousMentorId });
    }

    internal static bool IsPaused(TraineeRecord record) => (record.Flags & TraineeFlags.Away) != 0;

    internal static bool InSpecialWindow(TraineeRecord record) => SpecialWindow.Contains(record.Countdown);

    /// <summary>The shared teaching/ordinary outer gate: C &lt; 9 and no lower bound.</summary>
    internal static bool TeachingOrOrdinaryGate(TraineeRecord record) =>
        record.Countdown < TraineeRecord.InitialCountdown;

    internal static bool HistoryFull(TraineeRecord record) =>
        record.History.All(entry => entry != 0);

    internal static bool HasHistory(TraineeRecord record, int eventId) => record.History.Contains(eventId);

    /// <summary>
    /// Writes one event id into the first empty history slot; a full history is left unchanged (RE-0149: "写第一个
    /// 空位，满后不变" — the original never shifts older entries out).
    /// </summary>
    internal static ImmutableArray<int> Remember(ImmutableArray<int> history, int eventId)
    {
        int slot = history.IndexOf(0);
        return slot < 0 ? history : history.SetItem(slot, eventId);
    }

    /// <summary>The most recent recorded event id, or 0 when nothing has been recorded yet.</summary>
    internal static int LatestHistory(TraineeRecord record)
    {
        int latest = 0;
        foreach (int entry in record.History)
            if (entry != 0) latest = entry;
        return latest;
    }

    /// <summary>
    /// One pass over every training record. <paramref name="resolve"/> is a test seam that supplies handlers for
    /// ids a unit has not implemented yet; production resolves from <see cref="Registry"/>.
    /// </summary>
    internal static void Dispatch(WorldMutation world, List<DomainEvent> events,
        Func<int, TraineeEventHandler?>? resolve = null, IReadOnlyDictionary<int, TacticRule>? tactics = null,
        IReadOnlySet<int>? skip = null)
    {
        resolve ??= DefaultResolver;
        var debug = TrainingEventDebug.Take(world, child: false);
        foreach (var record in world.Simulation.Trainees
            .Where(t => t.Stage == TraineeStage.Training).OrderBy(t => t.ForceId).ToArray())
        {
            if (IsPaused(record)) continue;
            // Event 25's menu is still open: the original's handler object is occupied, so this xun adds no event.
            // Growth, proficiency and the mid-term report still run — only the event tier is held back.
            if (!record.PendingMenu.IsEmpty) continue;
            // RE-0149: a record that just returned or just had its mentor reselected sits this xun's events out.
            if (skip?.Contains(record.OfficerId) == true) continue;
            string stream = TraineeActivation.StreamName(record.ForceId);
            ulong before = world.RandomStreamState(stream);
            var random = new TraineeRandom(before);
            var context = new TraineeEventContext(world, events, record, random, tactics);

            if (debug?.OfficerId == record.OfficerId)
            {
                int id = debug.EventId;
                int handler = id switch { 7 => 6, 10 => 9, 13 => 12, _ => id };
                var directed = context with { ForcedEventId = id };
                if (DefaultResolver(handler)?.Invoke(directed) != true) Report(directed, record.OfficerId, id);
                if (random.State != before) world.SetRandomStreamState(stream, random.State);
                continue;
            }

            DispatchStudent(context, resolve);

            // The dispatcher persists the stream even for a failed attempt: those dice really were rolled, and a
            // reload must not replay them.
            if (random.State != before) world.SetRandomStreamState(stream, random.State);
        }
    }

    internal static void DispatchStudent(in TraineeEventContext context, Func<int, TraineeEventHandler?>? resolve = null)
    {
        resolve ??= DefaultResolver;
        var record = context.Record;
        bool hit = InSpecialWindow(record) && !HistoryFull(record) && TryTier(context, SpecialOrder, resolve);
        if (!hit && TeachingOrOrdinaryGate(record))
            _ = TryTier(context, TeachingOrder, resolve) || TryTier(context, OrdinaryOrder, resolve);
    }

    internal static TraineeEventHandler? DefaultResolver(int eventId) =>
        Registry.TryGetValue(eventId, out var handler) ? handler : null;

    private static bool TryTier(in TraineeEventContext context, ImmutableArray<int> order,
        Func<int, TraineeEventHandler?> resolve)
    {
        foreach (int eventId in order)
        {
            var handler = resolve(eventId);
            if (handler is null) continue;
            if (handler(context)) return true;
        }
        return false;
    }
}
