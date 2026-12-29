using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal static class OriginalAiTurnRunner
{
    internal static readonly ImmutableArray<OriginalAiWork> RootFirst = [OriginalAiWork.Offices, OriginalAiWork.CreateCorps,
        OriginalAiWork.Retreat, OriginalAiWork.Deploy, OriginalAiWork.Gift, OriginalAiWork.Surrender, OriginalAiWork.Trade,
        OriginalAiWork.RecruitLocal, OriginalAiWork.ReturnPrisoner, OriginalAiWork.MoveOfficers, OriginalAiWork.Adviser,
        OriginalAiWork.ConfiscateTreasure, OriginalAiWork.DisposePrisoner, OriginalAiWork.GrantTreasure, OriginalAiWork.Reward, OriginalAiWork.RequestAttack];
    internal static readonly ImmutableArray<OriginalAiWork> ChildFirst = [OriginalAiWork.Retreat, OriginalAiWork.Deploy,
        OriginalAiWork.Trade, OriginalAiWork.RecruitLocal, OriginalAiWork.MoveOfficers];
    internal static readonly ImmutableArray<OriginalAiWork> BarbarianFirst = [OriginalAiWork.Retreat, OriginalAiWork.Deploy,
        OriginalAiWork.Attack, OriginalAiWork.FulfillRequest, OriginalAiWork.Train, OriginalAiWork.Recruit, OriginalAiWork.Repair, OriginalAiWork.Gift];

    internal static ImmutableArray<OriginalAiWork> PrioritizeGeneralRepairs(ImmutableArray<OriginalAiWork> work)
    {
        int repair = work.IndexOf(OriginalAiWork.Repair);
        for (int i = 0; i < repair; i++)
            if (work[i] is OriginalAiWork.Commerce or OriginalAiWork.Cultivation or OriginalAiWork.Patrol)
                return work.RemoveAt(repair).Insert(i, OriginalAiWork.Repair);
        return work;
    }

    internal static MushuAiState Run(SimulationEngine engine, ScenarioSessionDefinition definition, ControlSeat seat,
        MushuAiState state, List<DomainEvent> events, List<OriginalAiWorkReport> reports, OriginalAiTerrainRoutes terrainRoutes)
    {
        var planning = new OriginalAiPlanningView(engine, seat.ForceId, state);
        var cursor = state.Continuation;
        if (cursor is null)
        {
            state = OriginalAiStrategy.PrepareGlobal(state.TurnOpening is { } opening && opening.Clock == planning.World.Clock
                ? opening : planning.World, state, engine.Snapshot);
            PlayerDomesticAutomation.Run(engine, definition, seat, state, events, reports, planning);
            cursor = new(seat, engine.Snapshot.Corps.Where(c => c.OwnerId == seat.ForceId)
                .OrderByDescending(c => c.IsRoot).Select(c => c.Id).ToImmutableArray(), [], 0, false, 0,
                ImmutableDictionary<int, long>.Empty, null);
        }
        else if (cursor.Seat != seat) throw new InvalidOperationException("Original AI continuation belongs to another control.");
        var force = engine.Snapshot.Forces.Single(f => f.Id == seat.ForceId);
        var simulation = engine.Snapshot.Simulation;
        bool advanced = simulation.NewGame.Difficulty == GameDifficulty.Advanced;
        var geographyContext = new OriginalAiGeographyContext(definition.Content, definition.MilitaryRules);
        var geography = geographyContext.Get(planning.World);
        while (!cursor.Queue.IsEmpty && engine.Boundary == SimulationBoundary.Stable)
        {
            int selected = cursor.Queue[0];
            var corps = engine.Snapshot.Corps.FirstOrDefault(c => c.Id == selected);
            if (corps is null || seat.Kind == ControllerKind.Player && corps.IsRoot && engine.Companion.PlayerCorpsAutomation != PlayerCorpsAutomationMode.Full)
            {
                cursor = cursor with { Queue = cursor.Queue.RemoveAt(0), Seen = cursor.Seen.Add(selected), Prepared = false, WorkIndex = 0 };
                continue;
            }
            geography = geographyContext.Get(planning.World);
            var context = new CommandContext(CorpsControl.ControllerId(corps.Id));
            var stream = new StableRandom(cursor.Prepared ? cursor.RandomState : StableRandom.DeriveSeed(simulation.RunSeed,
                FormattableString.Invariant($"original-ai:{corps.Id}:{engine.Clock.DayNumber}")));
            var random = new OriginalAiRandom(stream);
            var strategy = cursor.Prepared ? state.Corps.Single(c => c.CorpsId == corps.Id) :
                OriginalAiStrategy.PrepareCorps(planning.World, corps, state, geography, random, engine.Companion);
            if (!cursor.Prepared)
            {
                state = state with { Corps = state.Corps.Where(c => c.CorpsId != corps.Id).Append(strategy).OrderBy(c => c.CorpsId).ToImmutableArray() };
                cursor = cursor with { Prepared = true, Quotas = OriginalAiStaffing.Quotas(planning.World, corps.Id, geography) };
            }
            var forceState = state.Forces.Single(f => f.ForceId == seat.ForceId);
            var policy = state.Policy;
            var secondary = force.IsBarbarian ? ImmutableArray<OriginalAiWork>.Empty : policy.SecondaryBatches[strategy.Mode];
            if (!force.IsBarbarian && corps.Delegation is DomesticDelegation &&
                OriginalAiActionPermissions.CorpsOptions(engine.Snapshot, engine.Companion, seat.ForceId).DomesticDelegationRecruitment &&
                !secondary.Contains(OriginalAiWork.Recruit))
            {
                int training = secondary.IndexOf(OriginalAiWork.Train);
                secondary = secondary.Insert(training >= 0 ? training : 0, OriginalAiWork.Recruit);
            }
            bool aggressiveRecruit = seat.Kind == ControllerKind.Automatic && !force.IsBarbarian &&
                engine.Companion.ComputerAggressiveRecruit;
            if (aggressiveRecruit && !secondary.Contains(OriginalAiWork.Recruit))
            {
                int training = secondary.IndexOf(OriginalAiWork.Train);
                secondary = secondary.Insert(training >= 0 ? training : 0, OriginalAiWork.Recruit);
            }
            if (seat.Kind == ControllerKind.Automatic && !force.IsBarbarian && corps.Delegation is GeneralDelegation)
                secondary = PrioritizeGeneralRepairs(secondary);
            // R1.53 P6：小势力（ReducedActivity）把人事提到最前——招人和离间是它唯一能改变本钱的路。
            if (!force.IsBarbarian && forceState.Group == MushuAiGroup.ReducedActivity)
            {
                static bool Personnel(OriginalAiWork w) => w is OriginalAiWork.RecruitLocal or OriginalAiWork.RecruitEnemy
                    or OriginalAiWork.Alienate or OriginalAiWork.Search;
                secondary = [.. secondary.Where(Personnel), .. secondary.Where(w => !Personnel(w))];
            }
            var works = (force.IsBarbarian ? BarbarianFirst : corps.IsRoot ? RootFirst : ChildFirst)
                .Concat(secondary).Append(OriginalAiWork.Residual).ToArray();
            var domestic = new OriginalAiProjection(engine, definition.Content, corps.Id, geography, policy.RecruitmentEnabled, planning);
            OriginalDomesticInputs Capture() => domestic.Domestic();
            bool Submitted(CommandOutcome result)
            {
                if (result.Submission.Accepted)
                {
                    events.AddRange(result.Events);
                    AutomaticResponseRunner.Run(engine, events);
                }
                return result.Submission.Accepted;
            }
            bool Submit(GameCommand command) => Submitted(engine.Execute(context, command));
            (Guid Id, long Sequence) Identity()
            {
                long sequence = engine.NextCommandSequence;
                return (SimulationIdentity.Command(sequence, seat.ForceId), sequence);
            }
            bool Develop(DevelopmentCommand development)
            {
                var id = Identity();
                return Submit(new DevelopCommand(id.Id, seat.ForceId, id.Sequence, development));
            }
            var personnel = new OriginalAiPersonnel(engine, definition.Content, corps.Id, geography, context, random, Submit, planning, definition.MilitaryRules);
            for (int workIndex = cursor.WorkIndex; workIndex < works.Length; workIndex++)
            {
                if (!ReferenceEquals(geography, geographyContext.Get(planning.World)))
                {
                    geography = geographyContext.Get(planning.World);
                    domestic = new(engine, definition.Content, corps.Id, geography, policy.RecruitmentEnabled, planning);
                    personnel = new(engine, definition.Content, corps.Id, geography, context, random, Submit, planning);
                    cursor = cursor with { Quotas = OriginalAiStaffing.Quotas(planning.World, corps.Id, geography) };
                }
                var work = works[workIndex];
                long revision = engine.Revision;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                long allocated = GC.GetAllocatedBytesForCurrentThread();
                void Report(OriginalAiWorkReport report) => reports.Add(report with { InputRevision = revision,
                    ElapsedTimestampTicks = System.Diagnostics.Stopwatch.GetTimestamp() - started,
                    AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated });
                if (!policy.WorkRules.TryGetValue(work, out var rule))
                {
                    Report(new(corps.Id, work, OriginalAiWorkEnd.PreparationFailed, 0, 0));
                    continue;
                }
                if (force.IsBarbarian && !rule.AllowsBarbarians || !corps.IsRoot && !rule.AllowsChildCorps ||
                    !OriginalAiActionPermissions.Allows(engine.Snapshot, engine.Companion, seat.ForceId, work))
                {
                    Report(new(corps.Id, work, OriginalAiWorkEnd.Permission, 0, 0));
                    continue;
                }
                bool unrestrictedRewardTiming = seat.Kind == ControllerKind.Automatic && work == OriginalAiWork.Reward &&
                    engine.Companion.DisableComputerRewardTimingRestrictions;
                bool militaryReview = definition.MilitaryRules is not null && seat.Kind == ControllerKind.Automatic &&
                    work is (OriginalAiWork.Retreat or OriginalAiWork.Deploy);
                bool emptyFacilityReview = seat.Kind == ControllerKind.Automatic && work == OriginalAiWork.MoveOfficers;
                if (aggressiveRecruit && work == OriginalAiWork.Recruit)
                    rule = rule with { OpeningWaitDays = 0 };
                bool noAttackWait = seat.Kind == ControllerKind.Automatic && engine.Companion.ComputerAttackNoOpeningWait &&
                    work == OriginalAiWork.Attack;
                if (noAttackWait) rule = rule with { OpeningWaitDays = 0 };
                bool calendar = work == OriginalAiWork.Attack && OriginalAiFrenzy.Level(engine.Companion, engine.Snapshot) > 0 || noAttackWait ||
                    militaryReview || unrestrictedRewardTiming ||
                    OriginalAiWorkGate.Calendar(engine.Clock, simulation.Started, forceState.SchedulingKey, rule, advanced);
                if (!calendar && !emptyFacilityReview)
                {
                    Report(new(corps.Id, work, OriginalAiWorkEnd.Calendar, 0, 0));
                    continue;
                }
                int limit = calendar ? OriginalAiWorkGate.Attempts(rule, advanced, forceState.Group) : 0;
                // R1.48 放开：II/III 档把守城增援/向前沿运兵的单旬次数翻倍，解掉“一旬只送 3 趟”的瓶颈。
                if (OriginalAiFrenzy.Level(engine.Companion, engine.Snapshot) >= 2 && work is (OriginalAiWork.Reinforce or OriginalAiWork.Transport))
                    limit *= 2;
                if (militaryReview && work == OriginalAiWork.Retreat)
                    limit = Math.Max(limit, engine.Snapshot.Units.Count(u => u.OwnerId == corps.OwnerId));
                if (militaryReview && work == OriginalAiWork.Deploy) limit = Math.Max(1, limit);
                if (work <= OriginalAiWork.Train)
                {
                    var activity = work switch
                    {
                        OriginalAiWork.Patrol => DomesticActivity.Patrol,
                        OriginalAiWork.Commerce => DomesticActivity.Commerce,
                        OriginalAiWork.Cultivation => DomesticActivity.Cultivation,
                        OriginalAiWork.Repair => DomesticActivity.Repair,
                        OriginalAiWork.Recruit => DomesticActivity.Recruit,
                        OriginalAiWork.Train => DomesticActivity.Train,
                        _ => throw new InvalidOperationException("Unsupported domestic work."),
                    };
                    var result = OriginalDomesticWork.Run(activity, limit, Capture, () => random.Next(100), Develop,
                        aggressiveRecruit && activity == DomesticActivity.Recruit);
                    Report(result.ToReport(corps.Id, work));
                }
                else if (work == OriginalAiWork.Trade)
                    Report(OriginalAiEconomy.Trade(corps.Id, limit, Capture, () => planning.World,
                        (place, people, direction) => engine.GetFoodTradeQuote(seat.ForceId, place, people, direction),
                        (place, people, plan) =>
                        {
                            var id = Identity();
                            return Submit(new FoodTradeCommand(id.Id, seat.ForceId, id.Sequence, place, people, plan.Direction, plan.FoodAmount));
                        }));
                else if (work == OriginalAiWork.Residual)
                    Report(OriginalAiEconomy.Residual(corps.Id, force.IsBarbarian, limit, Capture, () => planning.World, Develop,
                        (person, place) =>
                        {
                            var id = Identity();
                            return Submit(new SearchCommand(id.Id, seat.ForceId, id.Sequence, [person], place));
                        }, domestic.Observe, definition.MilitaryRules));
                else if (work == OriginalAiWork.CreateCorps)
                {
                    var organization = OriginalAiStaffing.Organize(engine, definition.Content, corps.Id, geography, Submit, planning);
                    Report(organization);
                    if (organization.Submitted > 0)
                    {
                        cursor = cursor with { Quotas = OriginalAiStaffing.Quotas(planning.World, corps.Id, geography) };
                        var pending = cursor.Queue.Where(id => engine.Snapshot.Corps.Any(c => c.Id == id)).ToImmutableArray();
                        cursor = cursor with { Queue = pending.AddRange(engine.Snapshot.Corps.Where(c => c.OwnerId == seat.ForceId &&
                            !cursor.Seen.Contains(c.Id) && !pending.Contains(c.Id)).Select(c => c.Id)) };
                        state = state.Reconcile(engine.Snapshot);
                    }
                }
                else if (OriginalAiPersonnel.Handles(work))
                {
                    if (work == OriginalAiWork.MoveOfficers)
                        cursor = cursor with { Quotas = OriginalAiStaffing.Quotas(planning.World, corps.Id, geography) };
                    var result = personnel.Run(work, limit, state, cursor.Quotas, emptyFacilityReview);
                    Report(!calendar && result.Attempts == 0 ? result with { End = OriginalAiWorkEnd.Calendar } : result);
                }
                else if (OriginalAiActions.Handles(work))
                    Report(new OriginalAiActions(engine, definition.Content with { OriginalAi = policy }, definition.MilitaryRules, definition.Rules.Governance,
                        corps.Id, context, random, Submit, planning).Run(work, limit, state, strategy));
                else if (OriginalAiMilitary.Handles(work))
                {
                    if (definition.MilitaryRules is not { } military)
                        Report(new(corps.Id, work, OriginalAiWorkEnd.PreparationFailed, 0, 0));
                    else
                    {
                        var planner = new OriginalAiMilitary(engine, definition.Content with { OriginalAi = policy }, military, definition.Rules,
                            geographyContext, terrainRoutes, corps.Id, context, random, (command, prepared) => Submitted(
                                prepared is not null && prepared.Plan.BelongsTo(engine)
                                    ? engine.Execute(context, (DeployUnitCommand)command, prepared!)
                                    : engine.Execute(context, command)), planning,
                            useApprovedCompanionRules: true);
                        Report(planner.Run(work, limit, state, strategy));
                        state = state with { RelayPlans = planner.RelayPlans.IsEmpty ? null : planner.RelayPlans };
                    }
                }
                else if (work == OriginalAiWork.DisposePrisoner)
                {
                    var progress = personnel.Dispose(cursor.Prisoners ?? personnel.PreparePrisoners(), limit);
                    if (engine.Boundary == SimulationBoundary.AwaitingDecision)
                        return state with { Continuation = cursor with { WorkIndex = workIndex, RandomState = stream.State, Prisoners = progress } };
                    Report(new(corps.Id, work, progress.Attempts >= limit ? OriginalAiWorkEnd.AttemptsExhausted : OriginalAiWorkEnd.NoCandidates,
                        progress.Attempts, progress.Submitted) { Rejected = progress.Rejected, EmptyPlans = progress.EmptyPlans });
                    cursor = cursor with { Prisoners = null };
                }
                else throw new InvalidOperationException($"No production executor for original AI work {work}.");
                if (engine.Boundary == SimulationBoundary.Terminal) return state with { Continuation = null };
            }
            cursor = cursor with { Queue = cursor.Queue.RemoveAt(0), Seen = cursor.Seen.Add(corps.Id), Prepared = false, WorkIndex = 0 };
        }
        return state with { Continuation = null };
    }
}
