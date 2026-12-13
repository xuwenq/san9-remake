using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// The player-force trainee xun pipeline. RE-0149 fixes one order at the force-action entry:
/// decrement → activation → active processing. Decrement runs first so a candidate activated in this very xun
/// keeps its countdown of 9 until the next one; activation then fills empty waiting slots; active processing
/// finally repairs references and (in later units) resolves events, growth, reports and graduation against the
/// post-event state.
/// </summary>
internal static class TraineeXun
{
    /// <summary>
    /// One deterministic pass at a stable strategy boundary. <paramref name="trace"/> is only supplied by tests
    /// that assert the phase order; production calls never pass it.
    /// </summary>
    internal static void Process(WorldMutation world, List<DomainEvent> events,
        IReadOnlyDictionary<int, ImmutableHashSet<int>>? categoryTactics = null,
        Func<int, TraineeEventHandler?>? resolve = null, Action<string>? trace = null,
        IReadOnlyDictionary<int, TacticRule>? tactics = null)
    {
        if (!world.Simulation.TraineePromotionEnabled) return;
        bool fresh = Decrement(world, events, trace);
        TraineeActivation.TryActivate(world, events);
        trace?.Invoke("activate");
        ProcessActive(world, events, fresh, categoryTactics, resolve, trace, tactics);
    }

    /// <summary>
    /// Phase 1: one decrement per xun boundary for records already in training and not paused. A consumed-event
    /// key makes the pass idempotent across repeated entries on the same date (AdvanceXun / AdvanceDay / decisions).
    /// Freshly activated records are still WaitingForActivation here, so they cannot be reduced this xun.
    /// </summary>
    internal static bool Decrement(WorldMutation world, List<DomainEvent> events, Action<string>? trace = null)
    {
        trace?.Invoke("decrement");
        var clock = world.Clock;
        if (!clock.IsXunBoundary) return false;
        // No trainee records means this feature is dormant for the whole world. Do not write an idempotency key
        // in that case: it would consume a ConsumedEventKeys slot on every ordinary xun and break scenarios
        // that have nothing to do with promotion.
        if (world.Simulation.Trainees.Length == 0) return false;
        string key = $"trainee-xun/{clock.DayNumber}";
        if (world.Simulation.ConsumedEventKeys.Any(k => k.Value == key)) return false;

        foreach (var record in world.Simulation.Trainees
            .Where(t => t.Stage == TraineeStage.Training && (t.Flags & TraineeFlags.Away) == 0)
            .OrderBy(t => t.ForceId).ToArray())
        {
            world.ReplaceTrainee(record with { Countdown = Math.Max(0, record.Countdown - 1) });
        }
        world.SetSimulation(world.Simulation with
        {
            ConsumedEventKeys = world.Simulation.ConsumedEventKeys
                .Append(new PersistentEventKey(key)).OrderBy(k => k.Value, StringComparer.Ordinal).ToImmutableArray()
        });
        return true;
    }

    /// <summary>
    /// Phase 3: host sync, away-return, permanent-loss check, mentor repair, then events, and finally growth,
    /// mid-term report and graduation read the post-event countdown and pause bit. Host sync, away-return,
    /// permanent loss and event dispatch arrive with U-09..U-14; they append to this phase in the RE-0149 order,
    /// never before activation.
    /// </summary>
    internal static void ProcessActive(WorldMutation world, List<DomainEvent> events, bool fresh,
        IReadOnlyDictionary<int, ImmutableHashSet<int>>? categoryTactics = null,
        Func<int, TraineeEventHandler?>? resolve = null, Action<string>? trace = null,
        IReadOnlyDictionary<int, TacticRule>? tactics = null)
    {
        trace?.Invoke("active");
        // RE-0149 fixes the tail of the active phase: away-return, permanent loss, mentor repair, then the event
        // tiers; whoever returned or had a mentor reselected sits this xun's events out. All of it rolls dice, so
        // it stays inside the `fresh` gate — a same-date re-entry must not reroll the return or the loss.
        if (fresh)
        {
            // RE-0149 opens the active phase with the reference audit: the force still eligible, then the introducer.
            // The mentor's own repair follows the away/loss checks.
            TraineeReferences.Synchronize(world, events);
            TraineeReferences.RefreshReferrers(world);

            var blocked = TraineeAway.Return(world, events);
            blocked = blocked.Union(TraineeAway.Lose(world, events));
            blocked = blocked.Union(TraineeMentors.Repair(world, events));

            // RE-0149 orders this tail as events, then growth, then the report; growth reads the countdown and
            // pause bit the events left behind (05-06).
            TraineeEvents.Dispatch(world, events, resolve, tactics, blocked);
            TraineeGrowth.Apply(world, events);
            TraineeProficiency.Apply(world, events, categoryTactics ?? TraineeProficiency.BuildCategoryTactics(null));
        }
        // RE-0149 orders the tail of this phase as growth, mid-term report, graduation. The report has no node of
        // its own, so it reads whatever countdown the events left behind. Marking only advances the stage; the
        // session converts the person once it can supply the display identity (names are not simulation state).
        TraineeMidterm.Report(world, events);
        TraineeGraduation.Mark(world);
    }
}
