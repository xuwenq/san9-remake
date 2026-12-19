using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// Promotion (talent development) records. Each write is one validated world transaction, so a record can never be
/// half-inserted and a save always holds a collection that satisfies <see cref="TraineeRecords.Validate"/>.
/// </summary>
public sealed partial class SimulationEngine
{
    public ImmutableArray<TraineeRecord> Trainees => _world.Simulation.Trainees;

    /// <summary>
    /// Who may mentor this force's candidate: serving officers, ruler included, ascending. The panel reads the same
    /// list the assignment command validates against, so the two can never disagree.
    /// </summary>
    public ImmutableArray<int> TraineeMentorCandidates(int forceId) =>
        TraineeMentors.Candidates(_world.CreateSnapshot(), forceId, excludeRuler: false);

    /// <summary>Event 25's menu while it waits for a choice; empty once settled or when the event never hit.</summary>
    public ImmutableArray<int> TraineeMenu(int officerId)
    {
        var record = _world.Simulation.Trainees.FirstOrDefault(t => t.OfficerId == officerId);
        return record is null ? [] : record.PendingMenu;
    }

    /// <summary>
    /// Settles the player's event 25 choice and closes the menu. A project the menu did not offer is refused before
    /// any die is thrown: no stream moves, no record changes, nothing is committed.
    /// </summary>
    public TraineeTeachingOutcome SettleTraineeTeaching(int officerId, int project)
    {
        var tactics = _rules.Military?.Tactics;
        var refused = new TraineeTeachingOutcome(false, project, [], []);
        if (tactics is null) return refused;
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Settling a training choice requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            var student = mutation.Simulation.Trainees.FirstOrDefault(t => t.OfficerId == officerId);
            var mentor = student?.MentorId is int mentorId && mutation.AllOfficers.TryGetValue(mentorId, out var found)
                ? found
                : null;
            if (student is null || !student.PendingMenu.Contains(project) ||
                !TraineeTeaching.CanSettle(student, mentor, project, tactics)) return refused;

            List<DomainEvent> events = [];
            var learned = TraineeTeaching.Settle(mutation, events, officerId, project, tactics);
            mutation.ReplaceTrainee(mutation.Simulation.Trainees.First(t => t.OfficerId == officerId) with
            {
                PendingMenu = []
            });
            TraineeGraduation.Mark(mutation);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return new(true, project, learned, events.AsReadOnly());
        }
        finally { _world.ExitExecution(); }
    }

    public void AddTrainee(TraineeRecord record) => ChangeTrainees(mutation => mutation.AddTrainee(record));

    public void ReplaceTrainee(TraineeRecord record) => ChangeTrainees(mutation => mutation.ReplaceTrainee(record));

    public void RemoveTrainee(int officerId) => ChangeTrainees(mutation => mutation.RemoveTrainee(officerId));

    /// <summary>
    /// State of this force's private stream. Unstarted streams are derived from the run seed, never from the global
    /// stream, so a candidate draw cannot change any other simulation result.
    /// </summary>
    public ulong TraineeRandomState(int forceId)
    {
        string name = TraineeStreamName(forceId);
        var stream = _world.Simulation.RandomStreams.SingleOrDefault(s => s.Name == name);
        return stream?.State ?? StableRandom.DeriveSeed(_world.Simulation.RunSeed, name);
    }

    /// <summary>
    /// Commits a generated candidate and the RNG state it used in one transaction. A reroll keeps the existing
    /// officer id: the record is a slot in the force's promotion state, and the display definition is replaced with it.
    /// </summary>
    public void CommitTrainee(int forceId, TraineeRecord record, ulong randomState)
    {
        if (record.ForceId != forceId) throw new ArgumentException("The candidate belongs to a different force.");
        ChangeTrainees(mutation =>
        {
            mutation.SetRandomStreamState(TraineeStreamName(forceId), randomState);
            var existing = mutation.Simulation.Trainees.FirstOrDefault(t => t.ForceId == forceId);
            if (existing is null)
            {
                if (mutation.AllOfficers.ContainsKey(record.OfficerId) ||
                    mutation.Simulation.VirtualChildren.Any(child => child.Id == record.OfficerId))
                    throw new ArgumentException("The officer identity is already in use.");
                mutation.AddTrainee(record);
            }
            else
            {
                if (existing.OfficerId != record.OfficerId)
                    throw new ArgumentException("A reroll must reuse the candidate's officer id.");
                mutation.ReplaceTrainee(record);
            }
        });
    }

    public TraineeActivatedEvent PromoteNow(int forceId)
    {
        var snapshot = Snapshot;
        var record = Trainees.Single(t => t.ForceId == forceId);
        if (!snapshot.Simulation.TraineePromotionEnabled || record.Stage != TraineeStage.WaitingForActivation ||
            !TraineeActivation.HasRuler(snapshot, forceId) || !TraineeActivation.HasAvailablePerson(snapshot, forceId))
            throw new InvalidOperationException("当前无法提拔。");
        List<DomainEvent> events = [];
        ChangeTrainees(mutation => TraineeActivation.Activate(mutation, events, snapshot, record));
        return (TraineeActivatedEvent)events.Single();
    }

    public ImmutableArray<TraineeTriggerFact> RouteTraineeFacts(ImmutableArray<TraineeTriggerFact> incoming)
    {
        var state = _world.Simulation;
        var stored = state.DeferredTraineeFacts;
        var facts = stored is { IsDefaultOrEmpty: false } previous ? previous.AddRange(incoming) : incoming;
        bool stable = state.Boundary == SimulationBoundary.Stable;
        var retain = !stable && state.TraineePromotionEnabled && state.Boundary != SimulationBoundary.Terminal &&
            !facts.IsDefaultOrEmpty;
        ImmutableArray<TraineeTriggerFact>? pending = retain ? facts : null;
        if (stored != pending)
        {
            _world.EnterExecution();
            try
            {
                var mutation = BeginMutation();
                mutation.SetSimulation(state with { DeferredTraineeFacts = pending });
                _world.Commit(mutation);
            }
            finally { _world.ExitExecution(); }
        }
        return stable && state.TraineePromotionEnabled ? facts : [];
    }

    private static string TraineeStreamName(int forceId) => TraineeActivation.StreamName(forceId);

    /// <summary>Assigns a mentor and policy without resetting the countdown.</summary>
    public void AssignTraineeMentor(int officerId, int mentorId, int policy)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Mentor assignment requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            TraineeMentors.Assign(mutation, officerId, mentorId, policy);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>Repairs broken mentor references at the xun entry, before events and growth.</summary>
    public IReadOnlyList<DomainEvent> RepairTraineeMentors()
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Mentor repair requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            TraineeMentors.Repair(mutation, events);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>
    /// Runs the full trainee xun pipeline on demand (decrement → activation → active) at the current date.
    /// <paramref name="trace"/> is a test-only phase probe; production never supplies one.
    /// </summary>
    /// <summary>
    /// Converts every finished record into a serving officer. The surname is display data the rules never store, so
    /// the session supplies it: Core decides who graduates, the session decides what they are called.
    /// </summary>
    public IReadOnlyList<DomainEvent> CompleteTraineeGraduations(Func<int, string?> surnameOf)
    {
        ArgumentNullException.ThrowIfNull(surnameOf);
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Completing a promotion requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            TraineeGraduation.Apply(mutation, events, surnameOf);
            if (events.Count > 0)
            {
                mutation.MaintainDerivedState(events);
                WorldInvariants.Validate(mutation);
                _world.Commit(mutation);
            }
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    public IReadOnlyList<DomainEvent> RunTraineeXun(Action<string>? trace = null)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Trainee xun processing requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            TraineeXun.Process(mutation, events,
                categoryTactics: TraineeProficiency.BuildCategoryTactics(_rules.Military), trace: trace,
                tactics: _rules.Military?.Tactics);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>Runs the activation gate on demand (the xun pipeline also calls it at each month boundary).</summary>
    public IReadOnlyList<DomainEvent> ActivateTrainees()
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Trainee activation requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            TraineeActivation.TryActivate(mutation, events);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>
    /// Forces a teaching evaluation. Ordinary conversation events go through the one-step helpers; dedicated events
    /// and debug commands also use this entry to write the extreme values the helpers never reach.
    /// </summary>
    public IReadOnlyList<DomainEvent> SetTraineeEvaluation(int officerId, int evaluation)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Changing a trainee evaluation requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            TraineeEvaluation.Set(mutation, events, officerId, evaluation);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    /// <summary>Applies one ordinary step of the teaching evaluation (better or worse).</summary>
    public IReadOnlyList<DomainEvent> AdjustTraineeEvaluation(int officerId, bool improve)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Changing a trainee evaluation requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            if (improve) TraineeEvaluation.Improve(mutation, events, officerId);
            else TraineeEvaluation.Worsen(mutation, events, officerId);
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return events.AsReadOnly();
        }
        finally { _world.ExitExecution(); }
    }

    private void ChangeTrainees(Action<WorldMutation> change)
    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Changing promotion records requires a stable strategy boundary.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            change(mutation);
            List<DomainEvent> events = [];
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
        }
        finally { _world.ExitExecution(); }
    }
}
