using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

internal enum FeedbackKind { Outcome, Progress, Execution, Capture, Casualty, WorldEvent, Report, MapSpeech, Mission, Strategy, Personnel, Task }

internal sealed record FeedbackBatch(long Revision, int FactIndex, FeedbackKind Kind, ExecutionOutput Output)
{
    internal static string MessageId(long revision, int factIndex, FeedbackKind kind, int index) => $"feedback:{revision}:{factIndex}:{kind}:message:{index}";
    internal string MessageId(int index) => MessageId(Revision, FactIndex, Kind, index);
    internal string RecordId(int index) => $"feedback:{Revision}:{FactIndex}:{Kind}:record:{index}";
}

/// <summary>Owns feedback generation and identity; consumers choose only when each item is published.</summary>
internal static class OccurrenceFeedback
{
    internal static IReadOnlyList<FeedbackBatch> Read(StrategySnapshot before, StrategySnapshot occurrenceBefore,
        StrategySnapshot after, WorldMessageContext context, WorldMessageContext occurrenceContext,
        TextCatalog texts, CommandPresentation content, IReadOnlyList<DomainEvent> events, int index,
        IReadOnlySet<Guid>? alreadyPresented = null, bool executionMap = true)
    {
        List<FeedbackBatch> batches = [];
        List<CommandMessage> messages = [];
        List<MapMessageRecord> records = [];
        void Flush(FeedbackKind kind)
        {
            if (messages.Count + records.Count == 0) return;
            batches.Add(new(before.World.Revision, index, kind, new(messages.ToArray(), records.ToArray())));
            messages.Clear(); records.Clear();
        }
        var fact = events[index];
        var nonExecutionPolicy = !executionMap && fact is UnitPolicyRespondedEvent policy &&
            ProgressFeedback.IsPolicyDecision(policy.Response) ? policy : null;
        if (content.Progress is { } feedback)
        {
            var outcome = OutcomeFeedback.Read(occurrenceBefore, after, occurrenceContext, texts, feedback, events, index, executionMap);
            messages.AddRange(outcome.Messages); records.AddRange(outcome.Records);
            Flush(FeedbackKind.Outcome);
            if (nonExecutionPolicy is null && (executionMap || fact is not OfficerAbilityGrownEvent))
                records.AddRange(ProgressFeedback.Records(occurrenceBefore, after, occurrenceContext, texts, feedback, events, index));
            if (nonExecutionPolicy is not null)
                messages.AddRange(ProgressFeedback.PolicyPrompts(occurrenceBefore, occurrenceContext, texts, feedback, nonExecutionPolicy, index));
            if (!executionMap && fact is OfficerAbilityGrownEvent)
                messages.AddRange(ProgressFeedback.GrowthPrompts(occurrenceBefore, occurrenceContext, texts, feedback, [fact]));
        }
        Flush(FeedbackKind.Progress);
        var random = new StableRandom(StableRandom.DeriveSeed((ulong)before.World.Revision, $"publication:{index}"));
        int Pick(int count) => (int)(random.NextUInt64() % (ulong)count);
        if (fact is OfficerDiedEvent { Cause: OfficerDeathCause.Execution } death && content.Execution is { } execution &&
            events.OfType<PrisonerExecutedEvent>().SingleOrDefault(e => e.OfficerId == death.OfficerId && e.Clock == death.Clock) is { } executed)
        {
            bool Player(int? force) => before.World.Simulation.Controls.Any(c => c.ForceId == force && c.Kind == ControllerKind.Player);
            if (Player(executed.ExecutingForceId) || Player(death.PreviousForceId))
            {
                var sequence = ExecutionPresentation.Create(occurrenceContext.AtOccurrence(death.Clock), execution, executed, Pick);
                messages.AddRange(Player(executed.ExecutingForceId) ? sequence : sequence.Skip(2));
            }
        }
        Flush(FeedbackKind.Execution);
        if (content.Capture is { } captureContent && fact is SettlementCapturedEvent captured)
            messages.AddRange(CapturePresentation.Create(occurrenceBefore, occurrenceContext, texts, captureContent, captured));
        bool IsPlayer(int? force) => before.World.Simulation.Controls.Any(seat =>
            seat.ForceId == force && seat.Kind == ControllerKind.Player);
        void DetentionMessage(int prisoner, int settlement, int speaker, GameClock clock)
        {
            var officer = after.Officers.FirstOrDefault(person => person.Id == prisoner);
            var place = after.Settlements.FirstOrDefault(location => location.Id == settlement);
            if (officer is null || place is null) return;
            string name = texts.Resolve(officer.NameKey);
            string city = texts.Resolve(place.NameKey);
            messages.Add(new(new($"prisoner-detained.{prisoner}", clock,
                MessageMarkup.Escape($"主公，俘虏{name}已押解至{city}关押，请发落。")), speaker, null));
        }
        if (fact is UnitAbsorbedEvent arrival && !arrival.DetainedOfficerIds.IsDefaultOrEmpty &&
            arrival.Source.CommanderId is int commander && IsPlayer(arrival.Source.ForceId))
            foreach (int prisoner in arrival.DetainedOfficerIds)
                DetentionMessage(prisoner, arrival.SettlementId, commander, arrival.Clock);
        if (fact is OfficerCapturedEvent { SettlementId: int detention } capture && IsPlayer(capture.CaptorId))
        {
            int? speaker = events.OfType<BattlePersonnelResolvedEvent>().FirstOrDefault(outcome =>
                outcome.Clock == capture.Clock && outcome.Captor.ForceId == capture.CaptorId &&
                outcome.CapturedIds.Contains(capture.OfficerId))?.Captor.CommanderId
                ?? events.OfType<SettlementCapturedEvent>().FirstOrDefault(conquest => conquest.Clock == capture.Clock &&
                    conquest.SettlementId == detention && conquest.Source.ForceId == capture.CaptorId)?.Source.CommanderId;
            if (speaker is int captor) DetentionMessage(capture.OfficerId, detention, captor, capture.Clock);
        }
        Flush(FeedbackKind.Capture);
        if (content.Events is { } eventContent)
        {
            if (fact is OfficerDiedEvent casualty && casualty.Cause is OfficerDeathCause.Melee or OfficerDeathCause.Sniping or OfficerDeathCause.Duel)
            {
                string role = casualty.Cause switch { OfficerDeathCause.Melee => "melee-announcement", OfficerDeathCause.Sniping => "sniping-announcement", _ => "duel-announcement" };
                messages.Add(ProgressMessageProducer.Produce(eventContent.Messages[role], occurrenceContext.AtOccurrence(casualty.Clock), texts,
                    new Dictionary<string, MessageBinding> { ["actor"] = ProgressMessageProducer.Person(casualty.OfficerId) }, Pick));
            }
            Flush(FeedbackKind.Casualty);
            var scene = WorldEventPresentation.ReadOccurrence(occurrenceBefore, after, occurrenceContext, texts, eventContent, events, index);
            messages.AddRange(scene.Messages); records.AddRange(scene.Records);
        }
        Flush(FeedbackKind.WorldEvent);
        if (content.Progress is { } progress)
        {
            var reportBefore = fact is ForceEliminatedEvent or ForceLeaderChangedEvent or OfficerDiedEvent
                ? occurrenceBefore : before;
            var reportContext = ReferenceEquals(reportBefore, before) ? context : occurrenceContext;
            records.AddRange(ProgressMessages.Read(reportBefore, after, reportContext, texts, progress, events, index));
            Flush(FeedbackKind.Report);
            if (nonExecutionPolicy is null)
                messages.AddRange(MapNotificationSpeeches.Read(occurrenceBefore, after, occurrenceContext, texts, progress, fact, index));
        }
        Flush(FeedbackKind.MapSpeech);
        bool interruptedJourney = content.Personnel is not null && fact is TaskCancelledEvent cancelled &&
            events.OfType<PersonnelJourneyInterruptedEvent>().Any(e => e.TaskId == cancelled.TaskId);
        var mission = MissionPresentation.Results(before, texts, interruptedJourney ? [] : [fact], alreadyPresented, content.Missions, context, content.Decisions.People);
        messages.AddRange(mission.Messages);
        records.AddRange(mission.Records);
        Flush(FeedbackKind.Mission);
        var strategy = StrategyFeedback.Read(occurrenceBefore, after, occurrenceContext, texts, content, fact, index);
        messages.AddRange(strategy.Messages); records.AddRange(strategy.Records);
        Flush(FeedbackKind.Strategy);
        if (content.Personnel is { } personnel && fact is SearchResolvedEvent or RecruitmentResolvedEvent)
        {
            var clock = fact is SearchResolvedEvent search ? search.Clock : ((RecruitmentResolvedEvent)fact).Clock;
            DomainEvent[] related = fact is RecruitmentResolvedEvent recruitment
                ? new[] { fact }.Concat(events.Skip(index + 1).TakeWhile(e => e is not RecruitmentResolvedEvent)
                    .OfType<PersonnelTerritoryTransferredEvent>().Where(e => e.OfficerId == recruitment.TargetOfficerId &&
                        e.Clock == recruitment.Clock && e.ForceId == recruitment.Occurrence.ForceId)).ToArray()
                : [fact];
            messages.AddRange(PersonnelPresentation.Results(before, context.AtOccurrence(clock), texts, personnel, related, Pick));
        }
        Flush(FeedbackKind.Personnel);
        if (content.Personnel is { } journeys && fact is PersonnelJourneyInterruptedEvent or OfficerMovedEvent or PersonnelReturnedEvent or
            ReturnCargoDeliveredEvent or ReturnCargoLostEvent)
        {
            var journey = PersonnelJourneyPresentation.Read(occurrenceBefore, occurrenceContext, texts, journeys, events, index, Pick);
            messages.AddRange(journey.Messages); records.AddRange(journey.Records);
        }
        Flush(FeedbackKind.Personnel);
        if (fact is TaskCompletedEvent completed)
            messages.AddRange(ExecutionMessages.Read(before, context.AtOccurrence(completed.Clock), texts, content.Decisions,
                new[] { fact }.Concat(events.OfType<TacticLearnedEvent>()).ToArray()));
        Flush(FeedbackKind.Task);
        return batches;
    }
}
