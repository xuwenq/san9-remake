using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

public sealed record AutomaticResponseFailure(string Code, string Kind, string ControllerId,
    CommandRejection Rejection = CommandRejection.None);

internal sealed class AutomaticResponseException(AutomaticResponseFailure failure) : Exception(failure.Code)
{
    internal AutomaticResponseFailure Failure { get; } = failure;
}

/// <summary>Mandatory choices consume pending decisions independently of turn work.</summary>
internal static class AutomaticResponseRunner
{
    internal static void Run(SimulationEngine engine, List<DomainEvent> events, MilitaryCityNetwork? cities = null)
    {
        var pending = engine.GetPendingResponse();
        while (pending is { Owner.Kind: ControllerKind.Automatic } response)
        {
            CommandOutcome result;
            try
            {
                var command = Choose(engine, response, cities);
                result = engine.Execute(new(response.Owner.ControllerId), command);
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException)
            {
                throw new AutomaticResponseException(new("response-rule-fault", response.Kind,
                    response.Owner.ControllerId));
            }
            if (!result.Submission.Accepted) Fail(response, "response-rejected", result.Submission.Rejection);
            pending = engine.GetPendingResponse();
            if (response.HasSameDecision(pending)) Fail(response, "response-no-progress");
            events.AddRange(result.Events);
        }
    }

    internal static GameCommand Choose(SimulationEngine engine, ResponseRequest response, MilitaryCityNetwork? cities = null)
    {
        long sequence = engine.NextCommandSequence;
        var id = SimulationIdentity.Command(sequence, response.Owner.ForceId);
        if (response.Prompt is ResponsePrompt<CapturedRulerPrompt> { Value: var captive })
        {
            var random = AiPlanningContext.Create(AiObservation.FromSnapshot(response.Owner.ForceId, engine.Snapshot),
                $"response:{response.Kind}:{captive.RulerId}", new(1, 0)).CreateAnalysisRandom();
            var action = captive.IsAllianceTarget || random.NextUInt64() % 100 < (ulong)ExecutionChance(captive)
                ? CapturedRulerAction.Execute : CapturedRulerAction.Release;
            if (!captive.LegalActions.Contains(action)) Fail(response, "response-no-legal-option");
            return new ChooseCapturedRulerDispositionCommand(id, response.Owner.ForceId,
                sequence, captive.RulerId, action);
        }
        if (response.Prompt is ResponsePrompt<ExecutionSuccessionPrompt> { Value: var succession })
        {
            if (succession.CandidateIds.IsEmpty) Fail(response, "response-no-legal-option");
            // The rule-defined automatic succession order is an explicit legal option, even with zero search.
            return new ChooseExecutionSuccessorCommand(id, response.Owner.ForceId,
                sequence, succession.RulerId, null);
        }
        if (response.Prompt is ResponsePrompt<SnipingSuccessionPrompt> { Value: var sniping })
            return new ChooseSnipingSuccessorCommand(id, response.Owner.ForceId, sequence, sniping.RulerId, null);
        if (response.Prompt is ResponsePrompt<DuelSuccessionPrompt> { Value: var duel })
            return new ChooseDuelSuccessorCommand(id, response.Owner.ForceId, sequence, duel.RulerId, null);
        if (response.Prompt is ResponsePrompt<OfficeRequestPrompt> { Value: var office })
        {
            var snapshot = engine.Snapshot;
            var person = snapshot.Officers.Single(p => p.Id == office.OfficerId);
            var ruler = snapshot.Officers.Single(p => p.Id == snapshot.Forces.Single(f => f.Id == response.Owner.ForceId).LeaderId);
            int distance = PersonnelRulebook.AffinityDistance(person, ruler);
            var random = AiPlanningContext.Create(AiObservation.FromSnapshot(response.Owner.ForceId, snapshot),
                $"response:office-request:{person.Id}", new(1, 0)).CreateAnalysisRandom();
            bool accept = random.NextUInt64() % 100 < (ulong)Math.Max(0, 100 - distance * distance);
            return new RespondOfficeRequestCommand(id, response.Owner.ForceId, sequence,
                office.OfficerId, accept ? EventChoice.Accept : EventChoice.Reject);
        }
        if (response.Prompt is ResponsePrompt<EmperorTransferPrompt> { Value: var emperor })
            return new RespondEmperorTransferCommand(id, response.Owner.ForceId, sequence,
                emperor.EmperorId, emperor.CityId, EmperorTransferChoice.Support);
        if (response.Prompt is ResponsePrompt<CountryTitlePrompt> { Value: var title })
        {
            var random = AiPlanningContext.Create(AiObservation.FromSnapshot(response.Owner.ForceId, engine.Snapshot),
                "response:country-title", new(1, 0)).CreateAnalysisRandom();
            int? selected = engine.GetAutomaticCountryTitle(response.Owner.ForceId, () => random.NextUInt64());
            if (selected is not int choice || !title.CandidateIds.Contains(choice)) Fail(response, "response-no-legal-option");
            return new ChooseCountryTitleCommand(id, response.Owner.ForceId, sequence, selected!.Value);
        }
        if (response.Prompt is ResponsePrompt<AllianceParticipationPrompt> { Value: var alliance })
        {
            int target = alliance.Proposal.TargetForceId;
            return new AllianceParticipationCommand(id, response.Owner.ForceId, sequence, target,
                EnhancedCounsel.JoinAlliance(engine.Snapshot, response.Owner, alliance, cities ?? MilitaryCityNetwork.Empty));
        }
        if (response.Daily is { } daily)
            return Daily(engine, id, response, sequence, daily);
        Fail(response, "response-unsupported");
        throw new InvalidOperationException("Unreachable response dispatch.");
    }

    private static RespondDailyTaskCommand Daily(SimulationEngine engine, Guid id, ResponseRequest request, long sequence, DailyDecisionPrompt prompt)
    {
        int force = request.Owner.ForceId;
        var response = new RespondDailyTaskCommand(id, force, sequence, prompt.TaskId, prompt.Step, false);
        if (prompt.Kind is "diplomacy-attack-request" or "diplomacy-prisoner-return")
            return engine.GetAutomaticDiplomacyResponse(id, force, sequence);
        if (request.Prompt is ResponsePrompt<SearchRecruitmentPrompt>) return response with { Accept = true };
        // The remaining search/study prompts require direct player control in Core.
        Fail(request, "response-unsupported");
        throw new InvalidOperationException("Unreachable response dispatch.");
    }

    internal static int ExecutionChance(CapturedRulerPrompt captive)
    {
        var a = captive.RulerAbilities;
        int best = Math.Max(Math.Max(a.War, a.Intelligence), Math.Max(a.Politics, a.Leadership));
        return Math.Max(0, 70 - captive.CaptorBaseTrust / 10 - best / 2 - captive.RelationValue);
    }

    private static void Fail(ResponseRequest response, string code, CommandRejection rejection = CommandRejection.None) =>
        throw new AutomaticResponseException(new(code, response.Kind, response.Owner.ControllerId, rejection));
}
