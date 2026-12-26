using System.Collections.Immutable;
using San9.Application.AI;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

public sealed partial class GameSession
{
    // Captured on the owner thread. Calculation forks the engine and never accesses the live session.
    internal sealed record OperationInput(SimulationEngine Simulation, ScenarioSessionDefinition Definition,
        StrategySnapshot View, long Sequence, OriginalAiState OriginalAi, AI.Mushu.MushuAiState MushuAi,
        SavedEnding? Ending, ImmutableDictionary<int, StrategicContextState> StrategicContexts, MeritLedger Ledger,
        ImmutableArray<DeploymentPreset> DeploymentPresets, Personnel.TraineeNamePools? Names);

    internal sealed record OperationCommit(SimulationEngine Simulation, OriginalAiState OriginalAi,
        AI.Mushu.MushuAiState MushuAi, ImmutableArray<OriginalAiWorkReport> AiReports, SavedEnding? Ending, ImmutableDictionary<int, StrategicContextState> StrategicContexts,
        MeritLedger Ledger, SessionRecord[] Records, ChronicleEntry? Note, ImmutableArray<DeploymentPreset> DeploymentPresets,
        San9.Content.Scenarios.SessionDefinitions? UpdatedIdentity);

    internal sealed record PreparedOperation(SessionResult Result, StrategySnapshot View,
        OperationCommit? Commit = null)
    {
        public IReadOnlyList<Presentation.ResolutionPresentationTransition> Transitions { get; init; } = [];
    }

    private OperationInput CaptureOperationInput() => new(_simulation, _definition, View,
        NextOperationSequence, _originalAi, _mushuAi, _ending, _strategicContexts, Ledger, DeploymentPresets, TraineeNames);

    public event Action<string>? Diagnostic;

    private void TraceOperation(SessionRequest? request, string status, Exception? error = null)
    {
        if (Diagnostic is not { } sink) return;
        try
        {
            string type = request?.Operation is CommandOperation command ? command.Command?.GetType().Name ?? "null" :
                request?.Operation?.GetType().Name ?? "none";
            sink($"seq={request?.Sequence ?? NextOperationSequence} op={type} day={Snapshot.Clock.DayNumber} " +
                $"boundary={Snapshot.Simulation.Boundary} aiPending={AiContinuationPending} {status} {error}");
        }
        catch (Exception) { /* A diagnostic listener must never affect publication. */ }
    }

    public SessionResult Apply(SessionRequest request)
    {
        if (_executing)
        {
            TraceOperation(request, "rejected NotStable");
            return Rejected(SessionRejection.NotStable);
        }
        TraceOperation(request, "begin sync");
        var input = CaptureOperationInput();
        _executing = true;
        PreparedOperation prepared;
        try { prepared = CalculateOperation(input, request); }
        catch (Exception error)
        {
            _executing = false;
            TraceOperation(request, "calculation failed", error);
            throw;
        }
        return PublishOperation(request, prepared);
    }

    private static PreparedOperation CalculateOperation(OperationInput input, SessionRequest request, bool captureTransitions = false)
    {
        PreparedOperation Rejected(SessionRejection reason, CommandRejection command = CommandRejection.None,
            DevelopmentOutcome? development = null) =>
            new(new(SessionDisposition.Rejected, reason, [], input.View.World, command, development), input.View);

        if (request is null || request.Id == Guid.Empty || request.Sequence < 0 ||
            string.IsNullOrWhiteSpace(request.ControllerId) || request.Operation is null)
            return Rejected(SessionRejection.InvalidRequest);
        if (request.Sequence < input.Sequence)
            return new(new(SessionDisposition.AlreadyProcessed, SessionRejection.None, [], input.View.World), input.View);
        if (request.Sequence != input.Sequence || input.Sequence == long.MaxValue)
            return Rejected(SessionRejection.OutOfOrder);
        if (input.View.World.Simulation.Boundary == SimulationBoundary.Terminal && request.Operation is not EndingOperation)
            return Rejected(SessionRejection.Terminal);
        try
        {
            // One operation can close several controls and advance. Publish only after all validation succeeds.
            San9.Content.Scenarios.SessionDefinitions? updatedIdentity = null;
            var candidate = input.Simulation.Fork();
            var originalAi = input.OriginalAi;
            var mushuAi = input.MushuAi;
            if (HasMushuSeat(candidate.Snapshot))
                mushuAi = mushuAi.ObserveTurnOpening(candidate.Snapshot, input.Definition.Rules.Governance);
            List<OriginalAiWorkReport> aiReports = [];
            var terrainRoutes = new OriginalAiTerrainRoutes();
            var mushuTerrainRoutes = new AI.Mushu.OriginalAiTerrainRoutes();
            List<DomainEvent> events = [];
            List<ResolutionPresentationTransition> transitions = [];
            using var observation = captureTransitions ? candidate.ObserveResolution(transition => transitions.Add(new(transition.Phase,
                events.Count + transition.EventIndex, input.View.ForWorld(transition.Snapshot)))) : null;
            DevelopmentOutcome? development = null;
            ChronicleEntry? note = null;
            var ending = input.Ending;
            var deploymentPresets = input.DeploymentPresets;
            switch (request.Operation)
            {
                case SaveDeploymentPresetOperation savePreset:
                    if (request.ControllerId != "player" || savePreset.Preset is null ||
                        input.View.PlayerForceId != savePreset.Preset.ForceId)
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable || (originalAi.Continuation is not null || mushuAi.Continuation is not null))
                        return Rejected(SessionRejection.NotStable);
                    var previousPreset = deploymentPresets.FirstOrDefault(p => p.Id == savePreset.Preset.Id);
                    if (previousPreset is not null && previousPreset.ForceId != savePreset.Preset.ForceId)
                        return Rejected(SessionRejection.InvalidRequest);
                    try
                    {
                        // Renaming an unavailable old preference does not submit a new deployment layout.
                        savePreset.Preset.ValidateStored(input.View.World);
                        bool renameOnly = previousPreset is not null &&
                            previousPreset.Members.SequenceEqual(savePreset.Preset.Members) &&
                            (previousPreset with { Name = savePreset.Preset.Name, Members = savePreset.Preset.Members }) == savePreset.Preset;
                        if (!renameOnly) savePreset.Preset.Validate(input.View);
                    }
                    catch (ArgumentException) { return Rejected(SessionRejection.InvalidRequest); }
                    deploymentPresets = previousPreset is null ? deploymentPresets.Add(savePreset.Preset)
                        : deploymentPresets.Replace(previousPreset, savePreset.Preset);
                    break;
                case DeleteDeploymentPresetOperation deletePreset:
                    var removedPreset = deploymentPresets.FirstOrDefault(p => p.Id == deletePreset.PresetId);
                    if (request.ControllerId != "player" || removedPreset is null || input.View.PlayerForceId != removedPreset.ForceId)
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable || (originalAi.Continuation is not null || mushuAi.Continuation is not null))
                        return Rejected(SessionRejection.NotStable);
                    deploymentPresets = deploymentPresets.Remove(removedPreset);
                    break;
                case WorldEditOperation edit:
                    if (request.ControllerId != "player") return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable || (originalAi.Continuation is not null || mushuAi.Continuation is not null))
                        return Rejected(SessionRejection.NotStable);
                    try { events.AddRange(candidate.EditWorld(edit.Kind, edit.Edits)); }
                    catch (ArgumentException) { return Rejected(SessionRejection.InvalidRequest); }
                    break;
                case EndingOperation selection:
                    if (request.ControllerId != "player" || ending is not null || selection.Selection is null) return Rejected(SessionRejection.InvalidRequest);
                    try
                    {
                        ending = new SavedEnding(selection.Selection.Policy, selection.Selection.Officeholders) { Result = EndingSession.Resolve(input.Definition, candidate.Snapshot, selection.Selection) };
                    }
                    catch (ArgumentException) { return Rejected(SessionRejection.InvalidRequest); }
                    break;
                case ForceControlOperation:
                case HandOverAllForcesOperation:
                case SelectPlayerForcesOperation:
                    if (request.ControllerId != "player")
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable || (originalAi.Continuation is not null || mushuAi.Continuation is not null))
                        return Rejected(SessionRejection.NotStable);
                    try
                    {
                        if (request.Operation is ForceControlOperation control)
                            candidate.SetForceControl(control.ForceId, control.Kind);
                        else if (request.Operation is HandOverAllForcesOperation)
                            candidate.HandOverAllForces();
                        else
                            candidate.SetPlayerForces(((SelectPlayerForcesOperation)request.Operation).ForceIds);
                    }
                    catch (ArgumentException) { return Rejected(SessionRejection.InvalidRequest); }
                    break;
                case ForceAiKindOperation:
                case AllForcesAiKindOperation:
                    if (request.ControllerId != "player")
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable || (originalAi.Continuation is not null || mushuAi.Continuation is not null))
                        return Rejected(SessionRejection.NotStable);
                    try
                    {
                        if (request.Operation is ForceAiKindOperation aiKind)
                            candidate.SetForceAiKind(aiKind.ForceId, aiKind.Kind);
                        else
                            candidate.SetAllForcesAiKind(((AllForcesAiKindOperation)request.Operation).Kind);
                    }
                    catch (ArgumentException) { return Rejected(SessionRejection.InvalidRequest); }
                    break;
                case PkSettingsOperation pk:
                    if (request.ControllerId != "player") return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    if (pk.Periods is { Valid: false } || pk.MaxConcurrentPregnancies is < 1 or > 3 || pk.ChildrenPerSpouse is < 1 or > 4 || !Enum.IsDefined(pk.AdultPreset))
                        return Rejected(SessionRejection.InvalidRequest);
                    candidate.SetPkSettings(pk.OtherForceOrdersVisible, pk.OtherForceTacticsVisible,
                        pk.BattleDeathsEnabled, pk.TraineePromotionEnabled, pk.SwornBrotherhoodEnabled,
                        pk.MarriageEnabled, pk.VirtualChildrenEnabled, pk.AdultPreset, pk.EnhancedPregnancyChance,
                        pk.MaxConcurrentPregnancies, pk.ChildrenPerSpouse, pk.Periods);
                    break;
                case SwearBrotherhoodOperation sworn:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, sworn.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var swornResult = candidate.SwearBrotherhood(sworn.ForceId, sworn.RulerId, sworn.TargetId);
                    if (!swornResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, swornResult.Rejection);
                    events.AddRange(swornResult.Events);
                    break;
                case SwearBrotherhoodsOperation swornMany:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, swornMany.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var swornManyResult = candidate.SwearBrotherhoodTogether(swornMany.ForceId, swornMany.RulerId,
                        swornMany.TargetIds);
                    if (!swornManyResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, swornManyResult.Rejection);
                    events.AddRange(swornManyResult.Events);
                    break;
                case BreakBrotherhoodOperation broken:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, broken.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var brokenResult = candidate.BreakBrotherhood(broken.ForceId, broken.RulerId, broken.TargetId);
                    if (!brokenResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, brokenResult.Rejection);
                    events.AddRange(brokenResult.Events);
                    break;
                case MarriageOperation marriage:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, marriage.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var marriageResult = candidate.Marry(marriage.ForceId, marriage.RulerId, marriage.TargetId);
                    if (!marriageResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, marriageResult.Rejection);
                    events.AddRange(marriageResult.Events);
                    break;
                case PrenatalCareOperation care:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, care.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var careResult = candidate.ChoosePrenatalCare(care.ForceId, care.PregnancyId, care.Rest);
                    if (!careResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, careResult.Rejection);
                    events.AddRange(careResult.Events);
                    break;
                case NameChildOperation naming:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, naming.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var reserved = input.Definition.Definitions.Officers
                        .Concat(input.Definition.Content.OfficerCatalog.Values).Select(p => p.Name)
                        .Concat(candidate.Snapshot.Simulation.VirtualChildren.Where(c => c.Named).Select(c => c.FullName))
                        .ToHashSet(StringComparer.Ordinal);
                    var nameResult = candidate.NameChild(naming.ForceId, naming.ChildId, naming.GivenName, reserved);
                    if (!nameResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, nameResult.Rejection);
                    events.AddRange(nameResult.Events);
                    break;
                case ChildTeachingOperation teaching:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, teaching.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var teachingResult = candidate.ChooseChildTeaching(teaching.ForceId, teaching.ChildId, teaching.Step, teaching.Project);
                    if (!teachingResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, teachingResult.Rejection);
                    events.AddRange(teachingResult.Events);
                    break;
                case ChildTacticOperation childTactic:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, childTactic.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var tacticResult = candidate.ChooseChildTactic(childTactic.ForceId, childTactic.ChildId,
                        childTactic.TacticId);
                    if (!tacticResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, tacticResult.Rejection);
                    events.AddRange(tacticResult.Events);
                    break;
                case ChildMentorOperation childMentor:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, childMentor.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var mentorResult = candidate.ChooseChildMentor(childMentor.ForceId, childMentor.ChildId,
                        childMentor.MentorId, childMentor.Policy);
                    if (!mentorResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, mentorResult.Rejection);
                    events.AddRange(mentorResult.Events);
                    break;
                case ChildPortraitOperation childPortrait:
                    if (request.ControllerId != "player" || !IsPlayerForce(candidate, childPortrait.ForceId))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var childPortraitResult = candidate.ChooseChildPortrait(childPortrait.ForceId, childPortrait.ChildId,
                        childPortrait.PortraitId);
                    if (!childPortraitResult.Accepted)
                        return Rejected(SessionRejection.CommandRejected, childPortraitResult.Rejection);
                    events.AddRange(childPortraitResult.Events);
                    break;
                case SetKinshipSettingsOperation kinshipSettings:
                    if (request.ControllerId != "player") return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    var kinshipSettingsResult = candidate.SetKinshipSettings(kinshipSettings.Trainee, kinshipSettings.Sworn,
                        kinshipSettings.Marriage, kinshipSettings.Children, kinshipSettings.AdultPreset);
                    events.AddRange(kinshipSettingsResult.Events);
                    break;
                case CommandOperation execute:
                    if (execute.Command is null || execute.Command.CommandId != request.Id)
                        return Rejected(SessionRejection.InvalidRequest);
                    var command = candidate.Execute(new(request.ControllerId), execute.Command);
                    if (!command.Submission.Accepted)
                        return Rejected(SessionRejection.CommandRejected, command.Submission.Rejection, command.Development);
                    development = command.Development;
                    events.AddRange(command.Events);
                    break;
                case EndControlOperation:
                    if (candidate.Boundary != SimulationBoundary.Stable ||
                        candidate.ActiveControl?.ControllerId != request.ControllerId)
                        return Rejected(SessionRejection.NotStable);
                    (originalAi, mushuAi) = AutomaticTurnRunner.EndControl(candidate, new(request.ControllerId), events, input.Definition, originalAi, mushuAi, aiReports, terrainRoutes, mushuTerrainRoutes);
                    break;
                case PrepareAdvanceOperation:
                case AdvanceOperation:
                    if (request.ControllerId != "player") return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Boundary != SimulationBoundary.Stable)
                        return Rejected(SessionRejection.NotStable);
                    if (KinshipXun.BlocksAdvance(candidate.Snapshot.Simulation))
                        return Rejected(SessionRejection.CommandRejected, CommandRejection.KinshipPendingDecision);
                    bool closedPlayer = false;
                    while (candidate.Boundary == SimulationBoundary.Stable && candidate.ActiveControl is { } seat)
                    {
                        if (request.Operation is PrepareAdvanceOperation && closedPlayer && seat.Kind == ControllerKind.Player) break;
                        closedPlayer |= seat.Kind == ControllerKind.Player;
                        (originalAi, mushuAi) = AutomaticTurnRunner.EndControl(candidate, new(seat.ControllerId), events, input.Definition, originalAi, mushuAi, aiReports, terrainRoutes, mushuTerrainRoutes);
                    }
                    if (request.Operation is AdvanceOperation && candidate.Boundary == SimulationBoundary.Stable)
                    {
                        var advance = candidate.AdvanceXun();
                        events.AddRange(advance.Events);
                        events.AddRange(CompleteTraineeGraduations(candidate, input.Definition));
                    }
                    break;
                case AdvanceDayOperation:
                    if (request.ControllerId != "player") return Rejected(SessionRejection.InvalidRequest);
                    if (!candidate.CanAdvanceDay)
                        return Rejected(SessionRejection.NotStable);
                    if (KinshipXun.BlocksAdvance(candidate.Snapshot.Simulation))
                        return Rejected(SessionRejection.CommandRejected, CommandRejection.KinshipPendingDecision);
                    events.AddRange(candidate.AdvanceDay().Events);
                    events.AddRange(CompleteTraineeGraduations(candidate, input.Definition));
                    break;
                case ChronicleOperation chronicle:
                    if (request.ControllerId != "player" || chronicle.Text is null || chronicle.Text.Trim().Length is < 1 or > 240)
                        return Rejected(SessionRejection.InvalidRequest);
                    if (input.View.PlayerForceId is not int noteForce) return Rejected(SessionRejection.InvalidRequest);
                    var clock = candidate.Clock;
                    note = new(clock.Year, clock.Month, clock.Day, noteForce, chronicle.Text.Trim());
                    break;
                case PromoteTraineeOperation promotion:
                {
                    int owner = promotion.ForceId;
                    if (request.ControllerId != "player" || input.View.PlayerForceId != owner ||
                        candidate.Boundary != SimulationBoundary.Stable || (originalAi.Continuation is not null || mushuAi.Continuation is not null) ||
                        !candidate.Snapshot.Simulation.TraineePromotionEnabled || !IsPlayerForce(candidate, owner))
                        return Rejected(SessionRejection.InvalidRequest);
                    var held = candidate.Trainees.FirstOrDefault(t => t.ForceId == owner);
                    if (held is { Stage: not TraineeStage.WaitingForActivation }) return Rejected(SessionRejection.InvalidRequest);
                    if (held is null)
                    {
                        if (input.Names is not { IsUsable: true } pools ||
                            Personnel.TraineeTriggers.AtCapacity(candidate.Snapshot, owner) ||
                            Personnel.TraineeTriggers.Manual(input.Definition, candidate, pools, owner) is not { } generated)
                            return Rejected(SessionRejection.InvalidRequest);
                        var draft = generated.Draft;
                        updatedIdentity = input.Definition.PrepareIdentity(draft.Definition, false);
                        candidate.CommitTrainee(owner, draft.Record with { ManualRecruit = true }, generated.State);
                        candidate.ReserveOfficerId(draft.Record.OfficerId);
                    }
                    events.Add(candidate.PromoteNow(owner));
                    break;
                }
                case TraineeProfileOperation profile:
                {
                    var record = candidate.Trainees.FirstOrDefault(t => t.OfficerId == profile.OfficerId);
                    var person = input.Definition.Definitions.Officers.FirstOrDefault(p => p.Id == profile.OfficerId);
                    static bool ValidPart(string? part) => part is { Length: 1 or 2 } && part.All(c => c is >= '\u4e00' and <= '\u9fff');
                    if (request.ControllerId != "player" || candidate.Boundary != SimulationBoundary.Stable ||
                        (originalAi.Continuation is not null || mushuAi.Continuation is not null) || person is null || record is not { Stage: TraineeStage.Training } ||
                        !IsPlayerForce(candidate, record.ForceId) || !ValidPart(profile.Surname) || !ValidPart(profile.GivenName) ||
                        profile.Duration is < 1 or > 99 || record.Countdown <= 0)
                        return Rejected(SessionRejection.InvalidRequest);
                    int? portraitId = profile.PortraitId;
                    if (portraitId is int pid && (pid < Personnel.TraineeGeneration.FirstCandidatePortrait ||
                        pid >= Personnel.TraineeGeneration.FirstCandidatePortrait + Personnel.TraineeGeneration.CandidatePortraitCount))
                        return Rejected(SessionRejection.InvalidRequest);
                    string name = profile.Surname + profile.GivenName;
                    if (input.Definition.Content.OfficerCatalog.Values.Concat(input.Definition.Definitions.Officers)
                        .Any(p => p.Id != person.Id && p.Name == name) ||
                        candidate.Snapshot.Simulation.VirtualChildren.Any(c => c.Named && c.FullName == name))
                        return Rejected(SessionRejection.InvalidRequest);
                    int elapsed = record.TrainingDuration - record.Countdown;
                    if (profile.Duration <= elapsed) return Rejected(SessionRejection.InvalidRequest);
                    var updated = person with { Name = name, Surname = profile.Surname };
                    if (portraitId is int chosenPortrait)
                        updated = updated with { PortraitKey = $"portrait/{chosenPortrait}" };
                    updatedIdentity = input.Definition.PrepareIdentity(updated, true);
                    candidate.ReplaceTrainee(record with
                    {
                        TrainingDuration = profile.Duration, Countdown = profile.Duration - elapsed
                    });
                    break;
                }
                case TraineeMentorOperation mentorChoice:
                case TraineeTeachingOperation teachingChoice:
                    if (request.ControllerId != "player") return Rejected(SessionRejection.InvalidRequest);
                    if (candidate.Snapshot.Simulation.Boundary != SimulationBoundary.Stable ||
                        (originalAi.Continuation is not null || mushuAi.Continuation is not null))
                        return Rejected(SessionRejection.NotStable);
                    int choiceOfficer = request.Operation is TraineeMentorOperation pickMentor
                        ? pickMentor.OfficerId
                        : ((TraineeTeachingOperation)request.Operation).OfficerId;
                    // Promotion is a force's private stream: reading or steering someone else's leaks their dice.
                    var choiceRecord = candidate.Trainees.FirstOrDefault(t => t.OfficerId == choiceOfficer);
                    if (choiceRecord is null || !candidate.Snapshot.Simulation.Controls.Any(c =>
                            c.ForceId == choiceRecord.ForceId && c.Kind == ControllerKind.Player))
                        return Rejected(SessionRejection.InvalidRequest);
                    if (request.Operation is TraineeMentorOperation mentor)
                    {
                        if (mentor.Policy is < 0 or > 2 ||
                            !candidate.TraineeMentorCandidates(choiceRecord.ForceId).Contains(mentor.MentorId))
                            return Rejected(SessionRejection.InvalidRequest);
                        try { candidate.AssignTraineeMentor(mentor.OfficerId, mentor.MentorId, mentor.Policy); }
                        catch (ArgumentException) { return Rejected(SessionRejection.InvalidRequest); }
                    }
                    else
                    {
                        var choice = candidate.SettleTraineeTeaching(choiceOfficer,
                            ((TraineeTeachingOperation)request.Operation).Project);
                        if (!choice.Accepted) return Rejected(SessionRejection.InvalidRequest);
                        events.AddRange(choice.Events);
                    }
                    break;
                default:
                    return Rejected(SessionRejection.InvalidRequest);
            }
            // A graduation can be marked while the boundary is still awaiting a decision. The advance branch above
            // cannot convert it in that frame; the next operation that returns to a stable boundary must do so, or the
            // record stays at 0 旬 forever and its save later fails the identity check.
            events.AddRange(CompleteTraineeGraduations(candidate, input.Definition));
            AutomaticResponseRunner.Run(candidate, events, input.Definition.Rules.MilitaryCities);
            (originalAi, mushuAi) = AutomaticTurnRunner.Resume(candidate, events, input.Definition, originalAi, mushuAi, aiReports, terrainRoutes, mushuTerrainRoutes);
            if (candidate.Trainees.Any(t => t.Stage == TraineeStage.Completed))
                events.AddRange(CompleteTraineeGraduations(candidate, input.Definition));
            var completed = events.OfType<DevelopmentCompletedEvent>().Select(e =>
                new SessionRecord(e.Clock, e.Command.ForceId, e.Command.SettlementId, e.Command.OfficerIds[0],
                    e.Command.Activity, e.Increment, e.Cost)).ToArray();
            var snapshot = candidate.Snapshot;
            originalAi = originalAi.Reconcile(snapshot);
            mushuAi = mushuAi.Reconcile(snapshot);
            if (HasMushuSeat(snapshot))
                mushuAi = mushuAi.ObserveTurnOpening(snapshot, input.Definition.Rules.Governance);
            var view = input.View.ForWorld(snapshot);
            var history = input.Ledger.Append(ChronicleHistory.Read(input.View, view, events, input.Definition.Content.Terminal));
            var strategicContexts = input.StrategicContexts.Where(p => snapshot.Simulation.Controls.Any(c =>
                c.ForceId == p.Key && c.Kind == ControllerKind.Player)).ToImmutableDictionary();
            if (view.PlayerForceId is int force)
                strategicContexts = strategicContexts.SetItem(force, Presentation.StrategicContext.Prepare(view,
                    strategicContexts.GetValueOrDefault(force, StrategicContextState.Empty)));
            strategicContexts = Presentation.StrategicContext.TrackOfficerReports(strategicContexts, input.View.World, snapshot, events);
            var publishedEvents = events.ToImmutableArray();
            var commit = new OperationCommit(candidate, originalAi, mushuAi, aiReports.ToImmutableArray(),
                ending, strategicContexts, history, completed, note, deploymentPresets, updatedIdentity);
            return new(new(SessionDisposition.Accepted, SessionRejection.None, publishedEvents, snapshot, Development: development),
                view, commit) { Transitions = transitions.ToArray() };
        }
        catch (AutomaticResponseException failure)
        {
            var rejected = Rejected(SessionRejection.AutomaticResponseFailed);
            return rejected with { Result = rejected.Result with { AutomaticResponseFailure = failure.Failure } };
        }
    }

    /// <summary>
    /// The xun tail marks finished records; the session converts them here, because only the officer definitions know
    /// what the person is called. It runs right after the advance, so the promotion belongs to the same operation's
    /// events, history and published snapshot. A day advance may stop at a pending decision, leaving the boundary
    /// unsettled; the finished record simply waits for the next pass that reaches a stable boundary.
    /// </summary>
    private static IReadOnlyList<DomainEvent> CompleteTraineeGraduations(SimulationEngine candidate,
        ScenarioSessionDefinition definition) => candidate.Snapshot.Simulation.Boundary == SimulationBoundary.Stable
            ? candidate.CompleteTraineeGraduations(id =>
                definition.Definitions.Officers.FirstOrDefault(p => p.Id == id)?.Surname)
            : [];

    // Both synchronous and background operations commit here, exactly once on the owner thread.
    private SessionResult PublishOperation(SessionRequest request, PreparedOperation prepared)
    {
        try
        {
            if (prepared.Commit is { } commit)
            {
                if (commit.UpdatedIdentity is { } updated) _definition.PublishIdentity(updated);
                _simulation = commit.Simulation;
                _view = prepared.View;
                _originalAi = commit.OriginalAi;
                _mushuAi = commit.MushuAi;
                LastOriginalAiWork = commit.AiReports;
                _ending = commit.Ending;
                _strategicContexts = commit.StrategicContexts;
                Ledger = commit.Ledger;
                DeploymentPresets = commit.DeploymentPresets;
                _records.AddRange(commit.Records);
                if (_records.Count > RecentRecordLimit) _records.RemoveRange(0, _records.Count - RecentRecordLimit);
                if (commit.Note is not null) _chronicle.Add(commit.Note);
                NextOperationSequence++;
                HasUnsavedChanges = true;
                _capture = null;
            }
        }
        finally { _executing = false; }
        if (prepared.Commit is not null)
        {
            // Candidate creation reacts to the committed events at a stable boundary; the definitions and the
            // record are published before the xun checkpoint so a retry never loses a generated candidate.
            // G13：这些步骤跑在 NextOperationSequence++ 之后，任何一步抛异常都会让玩家重试时拿到
            // AlreadyProcessed + SessionRejection.None（界面显示「推进失败：None」）并永远卡在这一步。
            // 逐步容错并把首次异常记进 PostCommitFailures，绝不让一次提交后补账把整局卡死。
            if (prepared.Commit.UpdatedIdentity is not null) RunPostCommit("RefreshTraineeProfile", RefreshDefinitions);
            RunPostCommit("PublishKinshipIdentities", () => PublishKinshipIdentities(prepared.Result.Events));
            RunPostCommit("PublishTraineeGraduations", () => PublishTraineeGraduations(prepared.Result.Events));
            RunPostCommit("TraineeTriggers.Process", () => Personnel.TraineeTriggers.Process(this, prepared.Result.Events));
            RunPostCommit("QueueTraineeReports", () => QueueTraineeReports(prepared.Result.Events));
            RunPostCommit("PrepareXunStartCheckpoint", PrepareXunStartCheckpoint);
        }
        if (Diagnostic is not null)
            TraceOperation(request, $"end {prepared.Result.Disposition} reason={prepared.Result.Rejection} command={prepared.Result.CommandRejection} {prepared.Result.AutomaticResponseFailure}");
        return prepared.Result;
    }

    /// <summary>本局出现过的提交后补账失败（诊断用）；空表示从未出错。</summary>
    public System.Collections.Generic.List<string> PostCommitFailures { get; } = [];

    /// <summary>
    /// Runs one post-commit step. The operation sequence is already advanced, so a throw here can never be retried:
    /// the next attempt would be rejected as AlreadyProcessed and surface as "推进失败：None". Record and continue.
    /// </summary>
    private void RunPostCommit(string step, Action action)
    {
        try { action(); }
        catch (Exception error)
        {
            TraceOperation(null, $"post-commit failed step={step} previousSeq={NextOperationSequence - 1}", error);
            PostCommitFailures.Add($"{step}: {error.GetType().Name}: {error.Message}");
            System.Diagnostics.Trace.TraceError($"[San9] post-commit step '{step}' failed: {error}");
        }
    }
}
