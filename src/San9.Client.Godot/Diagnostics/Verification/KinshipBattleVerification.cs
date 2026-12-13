using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Client.Godot.Diagnostics.VerificationSupport;

namespace San9.Client.Godot.Diagnostics;

public partial class ClientVerification
{
    private async Task RunKinshipBattle()
    {
        var session = World.Session;
        int force = session.View.PlayerForceId ?? throw new InvalidOperationException("A player force is required.");
        await WaitForOpeningMovie();
        await SettleEntrance();
        var overview = session.Kinship(force);
        var ruler = session.Snapshot.Officers.Single(person => person.Id == overview.RulerId);
        int home = ruler.SettlementId ?? throw new InvalidOperationException("The ruler must be in a city.");
        string pair = Options.KinshipBattlePair;
        Check(session.SetKinshipSettings(pair == "trainee", true, true, false, KinshipAdultPreset.OneXun).Accepted,
            "Battle settings rejected.");
        var available = new DeploymentDraft(session.View, home);
        int commanderId = ruler.Id;
        var eligible = pair switch
        {
            "sworn" or "marriage" => session.KinshipCandidates(force, pair).Where(person => person.Eligible)
                .Select(person => person.OfficerId).ToHashSet(),
            "child" or "child-mother" or "trainee" => new HashSet<int> { PrepareGraduate(session, force, ruler.Id, available, pair, out commanderId) },
            _ => throw new ArgumentException($"Unknown battle pair: {pair}.")
        };
        string directory = Path.GetDirectoryName(Options.Screenshot ?? throw new InvalidOperationException("Supply --map-screenshot."))!;
        if (pair == "child")
        {
            Hud.Information.OpenContext(new("武将", new("武将", InformationCategory.Officers), eligible.Single()));
            await Frames(this, 7);
            var detail = Descendants<OfficerDetailView>(Hud.Information).Single();
            Check(Descendants<Label>(detail).Any(label => label.Text.StartsWith("父亲：") && label.Text.Contains("　母亲：")),
                "The adult child's officer page did not display the father and mother.");
            await Capture(Path.Combine(directory, "child-officer-relations.png"));
            Hud.Information.Back();
            await Frames(this, 5);
        }
        available = new DeploymentDraft(session.View, home);
        int partnerId = 0;
        int formationId = 0;
        int firstTactic = 0;
        int secondTactic = 0;
        bool configured = false;
        foreach (int candidate in available.Candidates.Where(eligible.Contains))
        {
            if (!available.SetMembers([commanderId, candidate])) continue;
            foreach (var formation in available.Formations(false).Where(f => f.Tactics is { OpportunityChance: > 0 })
                .OrderByDescending(f => f.Tactics!.OpportunityChance))
            {
                var matching = from first in available.AvailableTactics(commanderId)
                    where first.Effect == TacticEffect.Martial && first.AffectsFacilities && first.CompatibleFormations.Contains(formation.Id)
                    from second in available.AvailableTactics(candidate)
                    where second.Effect == TacticEffect.Martial && second.AffectsFacilities && second.Category == first.Category &&
                        second.CompatibleFormations.Contains(formation.Id)
                    orderby first.Power + second.Power descending
                    select (first, second);
                if (matching.FirstOrDefault() is not ({ } firstRule, { } secondRule)) continue;
                (partnerId, formationId, firstTactic, secondTactic) = (candidate, formation.Id, firstRule.Id, secondRule.Id);
                configured = true;
                break;
            }
            if (configured) break;
        }
        Check(configured, $"No deployable {pair} partner at the capital shares a usable assault tactic.");
        if (pair is "sworn" or "marriage")
        {
            var union = pair == "sworn" ? session.SwearBrotherhood(force, commanderId, partnerId)
                : session.Marry(force, commanderId, partnerId);
            Check(union.Accepted, $"{pair} was rejected: {union.Rejection}.");
            session.AdvanceXun();
        }

        var draft = new DeploymentDraft(session.View, home);
        Check(draft.SetMembers([commanderId, partnerId]) && draft.SetFormation(formationId, false) &&
            draft.SetTactic(commanderId, firstTactic) && draft.SetTactic(partnerId, secondTactic) && draft.CanProceed,
            "Oath partners could not be deployed.");
        var targets = new DeploymentTargets(draft);
        var enemies = session.View.World.Forces.Where(f => !f.IsBarbarian && f.Id != force).Select(f => f.Id).ToHashSet();
        var sourcePlace = session.View.Settlements.Single(place => place.Id == home);
        var places = session.View.Settlements
            .Where(place => place.OwnerId is int owner && enemies.Contains(owner) && place.Soldiers > 0 &&
                targets.Candidates.TryGetValue(new(place.Id, false), out var marker) && marker == MilitaryMarker.Attack)
            .OrderBy(place => Math.Abs(place.X - sourcePlace.X) + Math.Abs(place.Y - sourcePlace.Y));
        int? targetId = null;
        foreach (var place in places)
        {
            if (!targets.Select(new(place.Id, false)) || !targets.Reachable) continue;
            targetId = place.Id;
            break;
        }
        Check(targetId is not null, "No reachable enemy garrison.");
        Check(targets.BeginPolicies(), "Deployment policies could not open.");
        var request = session.Request(new San9.Application.AdvanceOperation());
        var command = targets.CreateCommand(request.Id, session.Snapshot.Simulation.NextSequence, confirmAttack: true);
        var result = session.Execute(new("player"), command);
        Check(result.Submission.Accepted, $"Battle deployment rejected: {result.Submission.Rejection}.");
        GD.Print($"KINSHIP_BATTLE_DEPLOYED pair={pair} home={home} target={targetId} roster={commanderId},{partnerId} tactics={firstTactic},{secondTactic} route={targets.Route.Length}");
        World.FocusBuilding(targetId!.Value);
        Hud.Turn.SyncCalendar(session.Snapshot.Clock);

        var timeout = System.Diagnostics.Stopwatch.StartNew();
        var captured = new HashSet<int>();
        string? identifiedDay = null;
        int factIndex = -1;
        var expected = new[] { commanderId, partnerId };
        int xuns = 0;
        while (timeout.Elapsed < TimeSpan.FromMinutes(7))
        {
            Check(Hud.Turn.Screen != TurnScreen.Failed, Hud.Turn.Error ?? "Battle playback failed.");
            if (Hud.Turn.Screen == TurnScreen.AwaitingDecision && FindNarration() is null &&
                Find<DecisionView>(GetTree().Root) is { Pending: false } decision)
            {
                var options = decision.Draft.Options;
                var choice = options.FirstOrDefault(option => option.Input == DecisionInputKind.Immediate &&
                    option.Role is "reject" or "decline" or "refuse") ??
                    options.FirstOrDefault(option => option.Input == DecisionInputKind.Immediate) ?? options[0];
                int? selected = choice.Candidates.Select(id => (int?)id).FirstOrDefault();
                decision.SubmitAnswer(choice, selected, choice.Minimum);
                GD.Print($"KINSHIP_BATTLE_DECISION {decision.Draft.Role}:{choice.Role}");
                await Frames(this, 3);
                continue;
            }
            if (Find<TraineeSpeechView>(GetTree().Root) is { } trainingSpeech)
            {
                trainingSpeech.Advance();
                await Frames(this, 3);
                continue;
            }
            if (Find<TraineeReportView>(GetTree().Root) is not null)
            {
                GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, true);
                GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape }, true);
                await Frames(this, 3);
                continue;
            }
            if (Hud.Turn.CanAdvance && FindNarration() is null && !Hud.OverlayHost.HasModal)
            {
                if (++xuns > 14) break;
                GD.Print($"KINSHIP_BATTLE_ADVANCE clock={session.Snapshot.Clock} xun={xuns}");
                Check(Hud.Turn.Request(requireConfirmation: false), "Could not advance the battle.");
            }
            if (Hud.Turn.Day is { Battle: { } plan } day)
            {
                var activation = day.Events.OfType<TacticActivatedEvent>().FirstOrDefault(e =>
                    e.Participants.Length == 2 && expected.All(id => e.Participants.Any(participant => participant.OfficerId == id)));
                if (activation is not null)
                {
                    string id = $"{activation.Clock}/{activation.SourceId}/{activation.TacticId}";
                    if (identifiedDay is null)
                    {
                        identifiedDay = id;
                        factIndex = Array.IndexOf(day.Events.ToArray(), activation);
                        var speeches = plan.Messages.Where(cue => cue.FactIndex == factIndex)
                            .Select(cue => cue.Message.SpeakerId).ToArray();
                        Check(expected.All(id => speeches.Contains(id)), "The battle plan omitted a linked speaker.");
                        var responses = plan.Records.Count(cue => cue.FactIndex == factIndex && cue.Record.Id.Contains(":link:", StringComparison.Ordinal));
                        Check(responses == 1, $"Expected one response record, got {responses}.");
                        GD.Print($"KINSHIP_BATTLE_LINK pair={pair} clock={activation.Clock} participants={string.Join(',', activation.Participants.Select(participant => $"{participant.OfficerId}:{participant.TacticId}"))}");
                    }
                    if (id == identifiedDay && FindNarration()?.CurrentMessage is { SpeakerId: int speaker } message &&
                        expected.Contains(speaker) && plan.Messages.Any(cue => cue.FactIndex == factIndex &&
                            ReferenceEquals(cue.Message, message)) && captured.Add(speaker))
                    {
                        await Capture(Path.Combine(directory, $"kinship-battle-{speaker}.png"));
                        if (captured.Count == 2) return;
                    }
                }
            }
            if (FindNarration() is not null)
            {
                var viewport = GetViewport();
                viewport.PushInput(new InputEventKey { Keycode = Key.Space, Pressed = true }, true);
                viewport.PushInput(new InputEventKey { Keycode = Key.Space }, true);
            }
            await Frames(this, 4);
        }
        throw new InvalidOperationException(identifiedDay is null
            ? "The roster did not produce a linked tactic before the battle limit."
            : $"The linked activation was seen, but only {captured.Count}/2 participant dialogues were captured.");
    }

    private static int PrepareGraduate(GameSession session, int force, int rulerId, DeploymentDraft draft, string pair, out int commanderId)
    {
        int[] tactics = draft.AvailableTactics(rulerId).Select(rule => rule.Id).ToArray();
        int graduateId;
        commanderId = rulerId;
        if (pair is "child" or "child-mother")
        {
            var spouse = session.KinshipCandidates(force, "marriage").First(candidate => candidate.Eligible);
            Check(session.Marry(force, rulerId, spouse.OfficerId).Accepted, "Could not establish the child's family.");
            if (pair == "child-mother")
            {
                commanderId = spouse.OfficerId;
                tactics = draft.AvailableTactics(commanderId).Select(rule => rule.Id).ToArray();
            }
            int xun = (int)(session.Snapshot.Clock.DayNumber / 10);
            var child = session.DiagnosticAddChild(force, new SimulationEngine.KinshipDiagnosticSeed(
                "宁", KinshipTalentType.Warrior, KinshipPortraitCategory.MartialMale, 0, false,
                new OfficerAbilities(80, 80, 70, 70), VirtualChildRecord.MaximumGrowthSteps, rulerId, xun - 12)
            {
                LearnedTactics = [.. tactics]
            });
            graduateId = child.Id;
        }
        else
        {
            Check(session.TryCreateTraineeCandidate(force), "Could not generate a trainee.");
            var trainee = session.Trainees.Single(record => record.ForceId == force);
            session.ReplaceTrainee(trainee with { Stage = TraineeStage.Training, MentorId = rulerId, Countdown = 1,
                History = [0, 0, 0], LearnedTactics = [.. tactics] });
            graduateId = trainee.OfficerId;
        }
        for (int attempt = 0; attempt < 16 &&
            !session.Snapshot.Officers.Any(o => o.Id == graduateId); attempt++)
        {
            if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                AnswerPendingDecision(session);
            else
                session.AdvanceXun();
            var training = session.Trainees.FirstOrDefault(t => t.OfficerId == graduateId);
            if (training is not null)
                GD.Print($"KINSHIP_BATTLE_TRAINING clock={session.Snapshot.Clock} stage={training.Stage} countdown={training.Countdown} mentor={training.MentorId}");
        }
        var graduate = session.Snapshot.Officers.FirstOrDefault(o => o.Id == graduateId)
            ?? throw new InvalidOperationException($"{pair} did not graduate through a normal xun.");
        int senior = commanderId;
        bool related = pair switch
        {
            "child" => graduate.ParentId == senior,
            "child-mother" => (graduate.Relations ?? []).Any(r => r.Kind == OfficerRelationKind.MaternalKin && r.OtherId == senior),
            _ => (graduate.Relations ?? []).Any(r => r.Kind == OfficerRelationKind.Mentor && r.OtherId == senior)
        };
        Check(related, $"{pair} graduated without the expected relationship.");
        return graduateId;
    }
}
