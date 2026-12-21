using Godot;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Client.Godot.Diagnostics.VerificationSupport;

namespace San9.Client.Godot.Diagnostics;

public partial class ClientVerification : Node
{
    public MapWorld World { get; init; } = null!;
    public StrategySelection Selection { get; init; } = null!;
    public StrategyHud Hud { get; init; } = null!;
    public ClientOptions Options { get; init; } = null!;
    private async Task VerifyBulkAi()
    {
        await WaitForOpeningMovie();
        await SettleEntrance();
        var menu = Hud.SystemMenu;
        var initial = World.Session.Snapshot.Simulation.Controls;
        var regular = World.Session.Snapshot.Forces.Where(f => !f.IsDormant && !f.IsEliminated && !f.IsBarbarian)
            .Select(f => f.Id).ToHashSet();
        void Verify(AiKind kind)
        {
            var expected = initial.Select(c => regular.Contains(c.ForceId) ? c with { AiKind = kind } : c);
            Check(expected.SequenceEqual(World.Session.Snapshot.Simulation.Controls), $"Unexpected controls for {kind}.");
        }
        async Task<KinshipPkSettingsView> Open()
        {
            menu.OpenMenu();
            await Frames(this, 6);
            await ClickControl(MenuButton(menu, "PK设定"));
            var panel = Descendants<KinshipPkSettingsView>(menu).Single(view => view.IsVisibleInTree());
            await ClickControl(panel.GetChildren().OfType<EnvironmentOptionButton>().Single(b => b.Title == "AI"));
            Check(panel.AiForces.Count > 5, "Need multiple AI pages.");
            return panel;
        }
        Verify(AiKind.Enhanced);
        var pk = await Open();
        EnvironmentOptionButton Button(string title) =>
            Descendants<EnvironmentOptionButton>(pk).Single(b => b.Title == title);
        Task Finish(string title) => ClickControl(Descendants<SaveLoadButton>(pk).Single(b => b.Title == title));
        Check(Button("全部小兵").Selected, "New campaigns should start with enhanced AI.");
        if (Options.Screenshot is {} path) await Capture(Path.Combine(Path.GetDirectoryName(path)!, "pk-ai.png"));
        await ClickControl(Button("全部原版"));
        await ClickControl(Button("下一页"));
        var rows = Descendants<EnvironmentOptionButton>(pk).Where(b => b.Title == "原版").ToArray();
        Check(rows.Length > 0 && rows.All(b => b.Selected), "Bulk change did not reach the next page.");
        await ClickControl(Descendants<EnvironmentOptionButton>(pk).First(b => b.Title == "小兵AI"));
        Check(!Button("全部小兵").Selected && !Button("全部原版").Selected, "Mixed AI display incorrect.");
        await Finish("中止");
        Verify(AiKind.Enhanced);
        pk = await Open();
        await ClickControl(Button("全部原版"));
        await Finish("执行");
        Verify(AiKind.Original);
        pk = await Open();
        Check(Button("全部原版").Selected, "Settings failed to reopen with original AI.");
        await ClickControl(Button("全部小兵"));
        await Finish("执行");
        Verify(AiKind.Enhanced);
        GD.Print($"PK_AI_SMOKE_OK {regular.Count} regular forces, all pages, cancel, off, on, controllers unchanged");
    }

    public override async void _Ready()
    {
        try
        {
            await VerificationSupport.WaitForView(this, World, requirePresentedView: false);
            if (Options.PatrolSmoke) await Hud.RunPatrolVerificationAsync();
            if (Options.InformationSmoke) await RunInformationChecks();
            if (OS.GetCmdlineUserArgs().Contains("--pk-ai-smoke")) await VerifyBulkAi();
            if (Options.TraineeSmoke) await RunTraineeChecks();
            if (Options.KinshipSmoke) await RunKinshipChecks();
            if (Options.KinshipBattle) await RunKinshipBattle();
#if DEBUG
            if (OS.GetCmdlineUserArgs().Contains("--officer-defection-smoke")) await VerifyOfficerDefectionReport();
#endif
            if (Options.MapSmoke) await RunMapChecks();
            if (Options.UiSmoke) await Hud.RunSmokeAsync();
            if (Options.RuntimeSmoke) await RunRuntimeChecks();
            if (Options.PresentationOrderSmoke) await RunPresentationOrderChecks();
            if (Options.PersonnelCheckSlot is int slot) await RunPersonnelSaveCheck(slot);
            await WaitForView();
            if (Options.Screenshot is {} path)
            {
                if (Options.UiSmoke) await CaptureUiVariants(path);
                await Capture(path);
            }
            if (Options.Quit) GetTree().Quit();
        }
        catch (Exception e) { GD.PushError($"CLIENT_VERIFICATION_FAILED {e}"); GetTree().Quit(1); }
    }
#if DEBUG
    private async Task VerifyOfficerDefectionReport()
    {
        await WaitForOpeningMovie();
        await SettleEntrance();
        var session = World.Session;
        int forceId = session.View.RequirePlayerForce();
        var force = session.Snapshot.Forces.Single(item => item.Id == forceId);
        var officers = session.Snapshot.Officers.Where(person => person.OwnerId == forceId &&
            person.Id != force.LeaderId && person.IsVisible && !person.IsDormant).ToArray();
        Check(officers.Length >= 12, "The test needs a large faction.");
        var operation = new San9.Application.WorldEditOperation(WorldEditorKind.Officers, [.. officers.Select(person =>
            new OfficerEdit(person.Id, person.BaseAbilities, person.Personality, person.Righteousness, person.Ambition,
                person.Affinity, person.LifespanTier, 0, person.TacticProficiencies, person.MasteredCategories, person.LearnedTactics))]);
        var edit = session.Apply(session.Request(operation));
        Check(edit.Disposition == San9.Application.SessionDisposition.Accepted && officers.All(person =>
            session.Snapshot.Officers.Single(item => item.Id == person.Id).Loyalty == 0), "The loyalty edit did not commit.");
        GD.Print($"DEFECTION_FIXTURE force={forceId} ruler={force.LeaderId} loyaltyZero={officers.Length}");

        // Submit real recruitment expeditions from an opposing seat, since the AI need not choose recruitment.
        var targets = officers.Where(person => person.IsServing && !person.IsCommander && person.SettlementId is not null).ToArray();
        var plans = new List<(int Recruiter, int Target, int Days, int Threshold)>();
        int opponent = -1;
        foreach (var rival in session.Snapshot.Forces.Where(side => side.Id != forceId && !side.IsBarbarian && !side.IsEliminated))
        {
            var candidates = from recruiter in session.Snapshot.Officers.Where(person =>
                    person.OwnerId == rival.Id && person.IsServing && !person.IsDormant && person.SettlementId is not null)
                    .OrderByDescending(person => person.BaseAbilities.Politics).Take(12)
                from target in targets
                let journey = session.GetPersonnelJourney(rival.Id, recruiter.Id, target.Id, PersonnelJourneyKind.Recruit, includeAdvice: false)
                where journey is { Available: true, Days: >= 1, RecruitmentThreshold: >= 65 }
                select (Recruiter: recruiter.Id, Target: target.Id, Days: journey.Days!.Value, Threshold: journey.RecruitmentThreshold!.Value);
            foreach (var arrivals in candidates.GroupBy(plan => (plan.Days - 1) / 10).OrderBy(group => group.Key))
            {
                var matched = new List<(int Recruiter, int Target, int Days, int Threshold)>();
                foreach (var plan in arrivals.OrderByDescending(plan => plan.Threshold).ThenBy(plan => plan.Days))
                {
                    if (matched.Any(used => used.Recruiter == plan.Recruiter || used.Target == plan.Target)) continue;
                    matched.Add(plan);
                    if (matched.Count == 5) break;
                }
                if (matched.Count > plans.Count)
                {
                    plans = matched;
                    opponent = rival.Id;
                }
            }
        }
        Check(plans.Count >= 3 && session.TakeOverForce(opponent).Disposition == San9.Application.SessionDisposition.Accepted,
            "Could not arrange enough genuine rival recruitment orders for one xun.");
        GD.Print($"DEFECTION_EXPEDITIONS opponent={opponent} plans={string.Join(';', plans)}");
        bool sent = false;

        string directory = Path.GetDirectoryName(Options.Screenshot ?? throw new InvalidOperationException("Supply --map-screenshot."))!;
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        int turns = 0;
        long settledEntrance = -1;
        while (timeout.Elapsed < TimeSpan.FromMinutes(4))
        {
            Check(Hud.Turn.Screen != TurnScreen.Failed, Hud.Turn.Error ?? "Defection test turn failed.");
            if (FindNarration() is { } narration)
            {
                if (narration.CurrentMessage is { } message &&
                    message.Message.Key.StartsWith("own-officer-defected.", StringComparison.Ordinal) &&
                    int.TryParse(message.Message.Key.Split('.')[1], out int recipient))
                {
                    var roster = officers.Select(person => person.Id).ToHashSet();
                    var grouped = narration.View.Officers.Where(person => roster.Contains(person.Id) &&
                        message.Message.BbCode.Contains(narration.Texts.Resolve(person.NameKey), StringComparison.Ordinal)).ToArray();
                    GD.Print($"DEFECTION_REPORT force={narration.View.PlayerForceId} recipient={recipient} officers={string.Join(',', grouped.Select(person => person.Id))} {message.Message.BbCode}");
                    if (grouped.Length >= 2 && narration.View.PlayerForceId == forceId)
                    {
                        Check(Hud.Turn.Screen == TurnScreen.Strategy &&
                            grouped.All(report => narration.View.World.Officers.Any(person =>
                                person.Id == report.Id && person.OwnerId == recipient)),
                            "Report did not match actual defections at strategy entrance.");
                        var adviser = narration.View.World.Forces.Single(item => item.Id == forceId).AdviserId;
                        Check(adviser is null || adviser == message.SpeakerId, "The remaining adviser was not the speaker.");
                        await Frames(this, 8);
                        await Capture(Path.Combine(directory, "officer-defection-report.png"));
                        GD.Print($"OFFICER_DEFECTION_REPORT_OK {message.Message.BbCode}");
                        return;
                    }
                }
                GetViewport().PushInput(new InputEventKey { Keycode = Key.Space, Pressed = true }, true);
                GetViewport().PushInput(new InputEventKey { Keycode = Key.Space }, true);
            }
            else if (Hud.Turn.Screen == TurnScreen.AwaitingDecision &&
                Find<DecisionView>(GetTree().Root) is { Pending: false } decision)
            {
                var option = decision.Draft.Options.FirstOrDefault(item => item.Input == DecisionInputKind.Immediate &&
                    item.Role is "reject" or "decline" or "refuse") ?? decision.Draft.Options[0];
                decision.SubmitAnswer(option, option.Candidates.Select(id => (int?)id).FirstOrDefault(), option.Minimum);
            }
            else if (Hud.Turn.CanAdvance && !Hud.OverlayHost.HasModal)
            {
                if (settledEntrance != Hud.Turn.StrategyEntrance)
                {
                    settledEntrance = Hud.Turn.StrategyEntrance;
                    await Frames(this, 24);
                    continue;
                }
                if (!sent && session.View.PlayerForceId == opponent)
                {
                    foreach (var plan in plans)
                    {
                        var request = session.Request(new San9.Application.AdvanceOperation());
                        var command = new RecruitOfficersCommand(request.Id, opponent, session.Snapshot.Simulation.NextSequence,
                            [plan.Recruiter], plan.Target);
                        var result = session.Execute(new("player"), command);
                        Check(result.Submission.Accepted, $"Rival recruitment was rejected: {result.Submission.Rejection}.");
                    }
                    sent = true;
                }
                if (++turns > 24) break;
                Check(Hud.Turn.Request(requireConfirmation: false), "Could not advance the defection test.");
            }
            await Frames(this, 3);
        }
        throw new InvalidOperationException("No grouped defection report appeared in the test campaign.");
    }
#endif

    private async Task RunRuntimeChecks()
    {
        var session = World.Session;
        var before = session.Snapshot;
        var officer = session.View.Officers.Where(o => o.SettlementId == 15 && o.OwnerId == 5 && o.IsAvailable)
            .OrderByDescending(o => o.Abilities.Politics).First();
        if (Options.Screenshot is { } path) await Capture(Path.Combine(Path.GetDirectoryName(path)!, "runtime-before.png"));
        var result = session.Develop(new(5, 15, [officer.Id], San9.Core.Domain.DomesticActivity.Commerce));
        if (!result.Accepted || session.Snapshot.Corps.Single(f => f.IsRoot && f.OwnerId == 5).Treasury.Money != before.Corps.Single(f => f.IsRoot && f.OwnerId == 5).Treasury.Money-50 ||
            session.Snapshot.Settlements.Single(s => s.Id == 15).Commerce <= 300 || session.Snapshot.Clock != before.Clock)
            throw new InvalidOperationException("Runtime development transaction failed.");
        await VerificationSupport.Frames(this, 2);
        if (World.StateRevision != session.Snapshot.Revision || Hud.DisplayedMoney != session.Snapshot.Corps.Single(f => f.IsRoot && f.OwnerId == 5).Treasury.Money.ToString())
            throw new InvalidOperationException("Runtime map or HUD did not consume the committed snapshot.");
        var after = session.Snapshot;
        if (session.Develop(new(5, 15, [officer.Id], San9.Core.Domain.DomesticActivity.Commerce)).Accepted || session.Snapshot.Revision != after.Revision)
            throw new InvalidOperationException("Rejected runtime command changed the world.");
        GD.Print($"RUNTIME_SMOKE_OK development={result.Increment} cost={result.Cost} revision={World.StateRevision} old_snapshot_money={before.Corps.Single(f => f.IsRoot && f.OwnerId == 5).Treasury.Money}");
    }
    // Run in Yellow Turban Storm as Cao Cao. Two controlled forces make the envoy stop at a real answer.
    private async Task RunPresentationOrderChecks()
    {
        await WaitForOpeningMovie();
        await SettleEntrance();
        var session = World.Session;
        var flow = Hud.GetChildren().OfType<SessionPresentationFlow>().Single();
        var trainee = Hud.GetNode<TraineeHudEntry>("TraineeEntry");
        await VerifyMissionAdvice(flow);
        if (OS.GetCmdlineUserArgs().Contains("--command-advice-only"))
        {
            await VerifyPersonnelAdvice(flow);
            foreach (var menu in Descendants<MapCommandPopup>(GetTree().Root).Where(view => view.IsVisibleInTree()).ToArray())
                menu.Close();
            await Frames(this, 6);
            await VerifyChildSettings();
            await VerifyChildPortraitTransition();
            return;
        }
        Check(session.View.PlayerForceId == 0 && session.TakeOverForce(9).Disposition == San9.Application.SessionDisposition.Accepted,
            "Use Yellow Turban Storm with Cao Cao (force 0).");
        Check(session.SetKinshipSettings(true, true, true, false, KinshipAdultPreset.OneXun).Accepted &&
            session.TryCreateTraineeCandidate(0), "Could not create the training candidate.");
        const int force = 0;
        var family = session.Kinship(force);
        if (family.Spouses.IsEmpty)
        {
            var ruler = session.Snapshot.Officers.Single(person => person.Id == family.RulerId);
            var spouse = session.KinshipCandidates(force, "marriage").First(candidate => candidate.Eligible &&
                session.Snapshot.Officers.Any(person => person.Id == candidate.OfficerId && person.SettlementId == ruler.SettlementId));
            var marriage = session.Marry(force, family.RulerId, spouse.OfficerId);
            Check(marriage.Accepted, $"Could not set up pregnancy: {marriage.Rejection}.");
        }
        for (int turn = 0; turn < 10 && session.Trainee(0)?.Stage != TraineeStage.Training; turn++)
            AdvanceToNotice();
        Check(session.Trainee(0)?.Stage == TraineeStage.Training, "The trainee activation notice was not generated.");
        var order = new RequestAttackCommand(Guid.NewGuid(), 0, session.Snapshot.Simulation.NextSequence, 60, 9, 89);
        Check(session.Execute(new("player"), order).Submission.Accepted, "The envoy could not depart.");
        for (int turn = 0; turn < 10 && session.GetAttackRequestPrompt() is null; turn++)
            AdvanceToNotice();
        Check(session.GetAttackRequestPrompt() is { TargetSettlementId: 89 }, "The Zhongmou request did not arrive.");
        await WaitUntil(() => Find<DiplomacyDecisionView>(GetTree().Root) is not null);
        var decision = Find<DecisionView>(GetTree().Root)!;
        Check(decision.Draft.Role == "attack-request" && trainee.HasSpeechPresentation &&
            Find<TraineeSpeechView>(GetTree().Root) is null, "The diplomacy prompt must own input while training waits.");
        var choice = decision.Draft.Options.First(option => option.Role is "reject" or "decline" or "refuse");
        long before = Hud.Turn.CommittedPublication;
        decision.SubmitAnswer(choice, null, choice.Minimum);
        decision.SubmitAnswer(choice, null, choice.Minimum);
        await WaitUntil(() => !flow.HasDecision);
        Check(Hud.Turn.CommittedPublication == before + 1, "The diplomacy response did not commit exactly once.");
        GD.Print("PRESENTATION_ORDER_DIPLOMACY_OK");

        await WaitUntil(() => Find<TraineeSpeechView>(GetTree().Root) is not null);
        bool ordinaryFinished = false;
        flow.OpenNarration([new(new("verification.order", session.Snapshot.Clock, "普通事件验证。"), null, null)],
            session.View, () => ordinaryFinished = true);
        await Frames(this, 12);
        Check(!flow.HasNarration && !ordinaryFinished, "An ordinary result interrupted training.");
        await WaitUntil(() => ordinaryFinished, closePersonnel: true);
        await WaitUntil(() => Hud.Turn.Screen == TurnScreen.Strategy && !Hud.OverlayHost.HasModal);
        Check(!flow.HasQueuedNarration && !trainee.HasSpeechPresentation && Hud.Turn.CanAdvance,
            "Closing the notices must return control to the player.");
        GD.Print("PRESENTATION_ORDER_PERSONNEL_OK");

        // Keep the same real session, then commit a new pregnancy through the interactive turn driver.
        Check(session.HandOverForce(9).Disposition == San9.Application.SessionDisposition.Accepted &&
            session.View.PlayerForceId == force, "Could not return to Cao Cao's strategy phase.");
        Check(session.SetKinshipSettings(false, true, true, true, KinshipAdultPreset.OneXun).Accepted,
            "Could not enable family notices.");
        Check(session.SetPregnancyChanceDebug(1000), "Could not set the pregnancy rate.");
        Check(Hud.Turn.Request(requireConfirmation: false), "Could not advance toward the pregnancy report.");
        await WaitUntil(() => Find<KinshipEventPage>(GetTree().Root)?.EventRole == "kinship-ui-event_pregnancy");
        var ceremony = Find<KinshipEventPage>(GetTree().Root)!;
        Check(ceremony.Headline == "报喜" && ceremony.Detail.Contains("有喜", StringComparison.Ordinal),
            "The pregnancy event did not open the correct ceremony.");
        if (Options.Screenshot is { } path)
            await Capture(Path.Combine(Path.GetDirectoryName(path)!, "pregnancy-live.png"));
        ordinaryFinished = false;
        flow.OpenNarration([new(new("verification.family", session.Snapshot.Clock, "亲属报喜之后的普通事件。"), null, null)],
            session.View, () => ordinaryFinished = true);
        await Frames(this, 12);
        Check(!flow.HasNarration && !ordinaryFinished, "An ordinary result interrupted pregnancy news.");
        ceremony.Continue();
        await WaitUntil(() => ordinaryFinished);
        await WaitUntil(() => Hud.Turn.Screen == TurnScreen.Strategy && !Hud.OverlayHost.HasModal);
        GD.Print("PRESENTATION_ORDER_PREGNANCY_OK");
        VerifyStrategyCommandsHidden();

        family = session.Kinship(force);
        int count = family.Children.Length + family.AuthoredChildren.Length;
        int currentXun = (int)(session.Snapshot.Clock.DayNumber / 10);
        for (int i = count; i < 8; i++)
            session.DiagnosticAddChild(force, new SimulationEngine.KinshipDiagnosticSeed(
                "和安宁瑞吉祥清逸"[i].ToString(), KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, i % 2, false,
                new OfficerAbilities(29, 64, 49, 48), 1, null, currentXun));
        await VerifyRosterScroll(Hud.GetNode<KinshipHudEntry>("KinshipEntry"),
            Options.Screenshot is { } screenshot ? Path.GetDirectoryName(screenshot) : null);

        void AdvanceToNotice()
        {
            if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                AnswerPendingDecision(session);
            else
                session.AdvanceXun();
        }

        async Task WaitUntil(Func<bool> reached, bool closePersonnel = false)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!reached())
            {
                Check(Hud.Turn.Screen != TurnScreen.Failed, Hud.Turn.Error ?? "Turn failed.");
                if (watch.Elapsed.TotalSeconds > 50)
                    throw new TimeoutException($"Presentation stalled on {Hud.Turn.Screen} with " +
                        $"decision={flow.HasDecision}, narration={flow.HasNarration}, trainee={trainee.HasSpeechPresentation}, " +
                        $"windows={string.Join(',', Hud.OverlayHost.GetChildren().Select(node => node.GetType().Name))}.");
                if (FindNarration() is not null)
                {
                    GetViewport().PushInput(new InputEventKey { Keycode = Key.Space, Pressed = true }, true);
                    GetViewport().PushInput(new InputEventKey { Keycode = Key.Space }, true);
                }
                else if (closePersonnel && Find<TraineeSpeechView>(GetTree().Root) is { } speech)
                    speech.Advance();
                else if (closePersonnel && Hud.OverlayHost.GetChildren().OfType<FixedPage>().FirstOrDefault() is { } page)
                    page.QueueFree();
                await Frames(this, 3);
            }
        }
    }

    private async Task VerifyPersonnelAdvice(SessionPresentationFlow presentation)
    {
        var session = World.Session;
        int force = session.View.PlayerForceId ?? throw new InvalidOperationException("No player force.");
        int speaker = session.View.World.Forces.Single(person => person.Id == force).AdviserId
            ?? throw new InvalidOperationException("The test force needs an adviser.");
        var home = session.View.Settlements.First(place => place.OwnerId == force &&
            PersonnelDraft.UnavailableReasonKey(session.View, place.Id, "employ") is null &&
            new PersonnelDraft(session, place.Id, "employ").Targets.Length > 1);
        World.FocusBuilding(home.Id);
        await WaitForView();
        var center = GetViewport().GetVisibleRect().Size / 2;
        var point = (from dy in Enumerable.Range(-14, 29)
                     from dx in Enumerable.Range(-14, 29)
                     let candidate = center + new Vector2(dx * 8, dy * 8)
                     where World.BuildingAtViewport(candidate) == home.Id && !Hud.IsBlockedPoint(candidate)
                     orderby candidate.DistanceSquaredTo(center)
                     select (Vector2?)candidate).First()!.Value;
        Hud.ShowCommandMenu(new(home.Id, false), point);
        await Frames(this, 4);
        var menu = Descendants<MapCommandPopup>(GetTree().Root).Single(view => view.IsVisibleInTree());
        await ClickControl(Descendants<MapCommandList>(menu).Single().Items.Single(item => item.Entry.Id == "talent").Button);
        await ClickControl(MenuButton(menu, "登庸"));
        var view = Hud.OverlayHost.GetChildren().OfType<PersonnelCommandView>().Single();
        var button = Descendants<InformationMenuButton>(view).First(item => item.SkinPrefix == "deployment-edit");
        await ClickControl(button);
        var picker = Descendants<CatalogView>(view).Single();
        int target = picker.TableState.Rows[picker.TableState.Offset].Id;
        var header = Descendants<CatalogSkinButton>(picker).First(item => item.Kind == CatalogButtonKind.Header);
        await ClickPoint(header.GetGlobalRect().GetCenter() + new Vector2(0, 24));
        await Frames(this, 8);
        Check(view.Draft.TargetId == target && view.IsVisibleInTree(), "Recruitment target selection did not commit.");
        var narration = Hud.OverlayHost.GetChildren().OfType<CommandNarration>().SingleOrDefault();
        if (narration?.CurrentMessage?.SpeakerId != speaker || !Hud.OverlayHost.IsTopModal(narration))
        {
            bool queued = presentation.HasQueuedNarration;
            view.Closed();
            await Frames(this, 8);
            bool late = Hud.OverlayHost.GetChildren().OfType<CommandNarration>()
                .Any(item => item.CurrentMessage?.SpeakerId == speaker);
            throw new InvalidOperationException($"Recruitment adviser did not appear until the command closed. queued={queued} late={late}");
        }
        if (Options.Screenshot is { } path)
            await Capture(Path.Combine(Path.GetDirectoryName(path)!, "recruit-advice-live.png"));
        await DismissCommandAdvice(presentation);
        Check(Hud.OverlayHost.IsTopModal(view) && view.Draft.TargetId == target && !presentation.HasQueuedNarration,
            "Dismissing recruitment advice did not preserve the command, or advice was also queued as an event.");
        view.Closed();
        await Frames(this, 8);
        Check(!presentation.HasNarration, "Closing recruitment replayed the same advice.");
        GD.Print("PRESENTATION_ORDER_PERSONNEL_ADVICE_OK");
    }

    private async Task VerifyChildSettings()
    {
        var session = World.Session;
        int force = session.View.RequirePlayerForce();
        var mentors = session.KinshipCandidates(force, "mentor").Where(item => item.Eligible).Take(2).ToArray();
        Check(mentors.Length == 2, "The child settings test needs two mentors.");
        var child = session.DiagnosticAddChild(force, new SimulationEngine.KinshipDiagnosticSeed(
            "安", KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, 0, false,
            new OfficerAbilities(30, 55, 55, 30), 0, mentors[0].OfficerId, (int)(session.Snapshot.Clock.DayNumber / 10)));
        var kinship = Hud.GetChildren().OfType<KinshipHudEntry>().Single();
        San9.Application.KinshipChildView Saved() => session.Kinship(force).Children.Single(item => item.Id == child.Id);
        async Task<KinshipChildDetailPage> Open()
        {
            Check(kinship.OpenPendingChild(child.Id),
                $"Could not open the child settings. modal={Hud.OverlayHost.HasModal}, " +
                $"overlays={string.Join(",", Hud.OverlayHost.GetChildren().Select(node => node.GetType().Name))}");
            await Frames(this, 6);
            return Find<KinshipChildDetailPage>(GetTree().Root)!;
        }
        static TraineeSkinButton Action(KinshipChildDetailPage page, string text) =>
            Descendants<TraineeSkinButton>(page).Single(button => button.Title == text);
        async Task Edit(KinshipChildDetailPage page)
        {
            await ClickControl(Action(page, "兵法为主"));
            await ClickControl(MenuButton(page, "更换导师"));
            var picker = Find<KinshipPickerView>(page)!;
            await ClickControl(Descendants<KinshipPickerRow>(picker)
                .Single(row => row.Candidate.OfficerId == mentors[1].OfficerId));
            await ClickControl(MenuButton(picker, "决定"));
            Check(Saved().MentorId == mentors[0].OfficerId && Saved().Policy == child.Policy,
                "Editing the child settings wrote them before confirmation.");
        }

        var page = await Open();
        await Edit(page);
        await ClickControl(page.GetChildren().OfType<TextureButton>().Single());
        Check(Saved().MentorId == mentors[0].OfficerId && Saved().Policy == child.Policy,
            "Closing the child settings kept unconfirmed changes.");
        await ClickControl(MenuButton(Find<KinshipChildrenListView>(GetTree().Root)!, "返回"));
        page = await Open();
        await Edit(page);
        if (Options.Screenshot is { } path)
            await Capture(Path.Combine(Path.GetDirectoryName(path)!, "child-settings-before-confirm.png"));
        await ClickControl(Action(page, "确定"));
        Check(Saved().MentorId == mentors[1].OfficerId && Saved().Policy == 2,
            "The child settings confirmation did not save the mentor and policy together.");
        GD.Print("CHILD_SETTINGS_CONFIRM_OK");
    }

    private async Task VerifyChildPortraitTransition()
    {
        var session = World.Session;
        int forceId = session.View.RequirePlayerForce();
        var kinship = Hud.GetNode<KinshipHudEntry>("KinshipEntry");
        var previous = Find<KinshipChildDetailPage>(GetTree().Root)!;
        await ClickControl(previous.GetChildren().OfType<TextureButton>().Single());
        await ClickControl(MenuButton(Find<KinshipChildrenListView>(GetTree().Root)!, "返回"));
        var child = session.DiagnosticAddChild(forceId, new SimulationEngine.KinshipDiagnosticSeed(
            "宁", KinshipTalentType.Strategist, KinshipPortraitCategory.CivilFemale, 0, true,
            new OfficerAbilities(30, 55, 55, 30), 0, null, (int)(session.Snapshot.Clock.DayNumber / 10)));
        string Portrait() => session.Kinship(forceId).Children.Single(item => item.Id == child.Id).PortraitKey;
        Check(kinship.OpenPendingChild(child.Id), "Could not open the newborn's profile.");
        await Frames(this, 6);
        var detail = Find<KinshipChildDetailPage>(GetTree().Root)!;
        await ClickControl(MenuButton(detail, "选择导师"));
        var picker = Find<KinshipPickerView>(detail)!;
        await ClickControl(Descendants<KinshipPickerRow>(picker).First(row => row.Candidate.Eligible));
        await ClickControl(MenuButton(picker, "决定"));
        await ClickControl(Descendants<TraineeSkinButton>(detail).Single(button => button.Title == "确定"));
        Check(Portrait() == child.PortraitKey && Portrait().StartsWith("kinship/baby/", StringComparison.Ordinal),
            "Confirming the first mentor changed the baby's portrait.");
        if (Options.Screenshot is { } path)
            await Capture(Path.Combine(Path.GetDirectoryName(path)!, "child-portrait-same-xun.png"));

        detail = Find<KinshipChildDetailPage>(GetTree().Root)!;
        await ClickControl(detail.GetChildren().OfType<TextureButton>().Single());
        await ClickControl(MenuButton(Find<KinshipChildrenListView>(GetTree().Root)!, "返回"));
        for (int attempt = 0; attempt < 20 && (int)(session.Snapshot.Clock.DayNumber / 10) == child.BornXun; attempt++)
        {
            if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision) AnswerPendingDecision(session);
            else session.AdvanceXun();
        }
        var trained = session.Kinship(forceId).Children.Single(item => item.Id == child.Id);
        Check((int)(session.Snapshot.Clock.DayNumber / 10) == child.BornXun + 1 && trained.GrowthSteps == 0 &&
            !trained.PortraitKey.StartsWith("kinship/baby/", StringComparison.Ordinal),
            "The formal portrait did not appear on the next xun before the first lesson.");
        Hud.Turn.SyncCalendar(session.Snapshot.Clock);
        Check(kinship.OpenPendingChild(child.Id), "Could not reopen the child's next-xun profile.");
        await Frames(this, 6);
        if (Options.Screenshot is { } nextPath)
            await Capture(Path.Combine(Path.GetDirectoryName(nextPath)!, "child-portrait-next-xun.png"));
        GD.Print("KINSHIP_CHILD_PORTRAIT_TRANSITION_OK");
    }

    private async Task DismissCommandAdvice(SessionPresentationFlow presentation)
    {
        for (int i = 0; i < 60 && presentation.HasNarration; i++)
        {
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Space, Pressed = true }, true);
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Space }, true);
            await Frames(this, 3);
        }
        Check(!presentation.HasNarration, "Could not dismiss the narration.");
    }

    private async Task VerifyMissionAdvice(SessionPresentationFlow presentation)
    {
        var session = World.Session;
        var mission = Hud.GetChildren().OfType<MissionCommandFlow>().Single();
        int home = session.View.Settlements.First(place => place.OwnerId == session.View.PlayerForceId &&
            new MissionDraft(session, place.Id, "burn").Targets.Length > 1).Id;
        mission.Open(home, "burn");
        var view = Hud.OverlayHost.GetChildren().OfType<MissionCommandView>().Single();
        var targetButton = Descendants<InformationMenuButton>(view).First(button => button.SkinPrefix == "deployment-edit");
        await ClickControl(targetButton);
        if (!view.Visible) Hud.GetChildren().OfType<CommandTargetFlow>().Single().ShowList();
        var picker = Descendants<CatalogView>(view).Single();
        int target = picker.TableState.Rows[picker.TableState.Offset].Id;
        var header = Descendants<CatalogSkinButton>(picker).First(button => button.Kind == CatalogButtonKind.Header);
        bool ordinaryFinished = false;
        presentation.OpenNarration([new(new("verification.mission", session.Snapshot.Clock, "普通事件验证。"), null, null)],
            session.View, () => ordinaryFinished = true);

        await ClickPoint(header.GetGlobalRect().GetCenter() + new Vector2(0, 24));
        await Frames(this, 8);
        var narration = Hud.OverlayHost.GetChildren().OfType<CommandNarration>().SingleOrDefault();
        Check(narration?.CurrentMessage?.SpeakerId is int speaker && speaker == view.Draft.Advice?.AdviserId &&
            Hud.OverlayHost.IsTopModal(narration) && view.IsVisibleInTree() && view.Draft.TargetId == target &&
            presentation.HasQueuedNarration && !ordinaryFinished,
            "The adviser should respond in the open mission and leave ordinary narration pending.");
        if (Options.Screenshot is { } path)
            await Capture(Path.Combine(Path.GetDirectoryName(path)!, "mission-advice-live.png"));

        await DismissCommandAdvice(presentation);
        Check(Hud.OverlayHost.IsTopModal(view) && view.Draft.TargetId == target && !ordinaryFinished,
            "Dismissing the advice should return to the same mission selection.");
        mission.Close();
        await Frames(this, 6);
        await DismissCommandAdvice(presentation);
        Check(ordinaryFinished && !presentation.HasQueuedNarration && !Hud.OverlayHost.HasModal,
            "Ordinary narration did not finish after the command closed.");
        GD.Print("PRESENTATION_ORDER_MISSION_ADVICE_OK");
    }

    private async Task RunPersonnelSaveCheck(int slot)
    {
        await SettleEntrance();
        var session = World.Session;
        var kinship = Hud.GetNode<KinshipHudEntry>("KinshipEntry");
        string directory = Path.GetDirectoryName(Options.Screenshot!)!;
        if (slot == 4)
        {
            int graduate = session.Snapshot.Simulation.PromotedOfficers.Single();
            Hud.Information.OpenContext(new("武将", new("武将", InformationCategory.Officers), graduate));
            await Frames(this, 5);
            var detail = Find<OfficerDetailView>(Hud.Information);
            Check(detail is not null && Descendants<Label>(detail).Any(label => label.Text.Contains("颜节")),
                "The graduate's information body did not open.");
            await Capture(Path.Combine(directory, "slot04-officer.png"));
            Hud.Information.Back();
            await Frames(this, 4);
            GD.Print("PERSONNEL_SLOT04_DETAIL_OK");
            Hud.Information.Open(InformationCategory.Officers);
            await Frames(this, 6);
            var catalog = Find<CatalogView>(Hud.Information)
                ?? throw new InvalidOperationException("The officer catalog did not open.");
            int row = Array.FindIndex(catalog.ReadRows(0), person => person.Id == graduate);
            Check(row >= 0 && catalog.Portrait?.Invoke(graduate) is { Length: > 0 }, "The graduate is missing a catalog portrait.");
            PressKey(Key.Home);
            for (int i = 0; i < row / 15; i++) PressKey(Key.Pagedown);
            for (int i = 0; i < row % 15; i++) PressKey(Key.Down);
            await Frames(this, 6);
            var portrait = Find<AsyncPortrait>(catalog);
            Check(portrait is { Visible: true } && portrait.Role == catalog.Portrait?.Invoke(graduate),
                "The officer list did not show the graduate's small portrait.");
            await Capture(Path.Combine(directory, "slot04-small-portrait.png"));
            Hud.Information.Back();
            await Frames(this, 4);
            GD.Print("PERSONNEL_SLOT04_SMALL_PORTRAIT_OK");
            return;
        }
        if (slot == 11)
        {
            await RunSlot11Checks(kinship, directory);
            return;
        }
        if (slot == 5)
        {
            var candidate = session.Trainees.Single();
            Check(candidate.ForceId != session.View.PlayerForceId, "The fixture requires a candidate from the other player force.");
            for (int turn = 0; turn < 8 && session.Trainee(candidate.ForceId)?.Stage != TraineeStage.Training; turn++)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                    AnswerPendingDecision(session);
                else session.AdvanceXun();
            }
            await Frames(this, 8);
            var speech = Find<TraineeSpeechView>(GetTree().Root);
            Check(speech is not null && speech.Dialogue.Pages.Length >= 3 &&
                speech.Dialogue.Pages[0].SpeakerId != session.Snapshot.Forces.Single(force => force.Id == candidate.ForceId).LeaderId &&
                speech.Dialogue.Pages[1].SpeakerId == candidate.OfficerId &&
                speech.Dialogue.Pages[2].SpeakerId == speech.Dialogue.Pages[0].SpeakerId,
                "The recommend/introduce/assess pages used the wrong officers.");
            Press(MouseButton.Left);
            await Frames(this, 4);
            Press(MouseButton.Left);
            await Frames(this, 4);
            await Capture(Path.Combine(directory, "slot05-recommendation.png"));
            for (int i = 0; i < 12 && Find<TraineeMentorView>(GetTree().Root) is null; i++)
            {
                Press(MouseButton.Left);
                await Frames(this, 3);
            }
            var mentor = Find<TraineeMentorView>(GetTree().Root);
            Check(mentor?.Screen.OfficerId == candidate.OfficerId, "The mentor page did not follow the recommending dialogue.");
            var scores = mentor!.Screen.Mentors.Select(person =>
                person.Abilities.Leadership + person.Abilities.War + person.Abilities.Intelligence +
                person.Abilities.Politics - Math.Abs(person.Affinity - mentor.Screen.RulerAffinity)).ToArray();
            Check(scores.SequenceEqual(scores.OrderDescending()), "Mentors are not ordered by abilities and ruler affinity.");
            await Capture(Path.Combine(directory, "slot05-mentor.png"));
            GD.Print("PERSONNEL_SLOT05_RECOMMENDATION_AND_POINTER_OK");
            int instructor = mentor.Screen.Mentors[0].OfficerId;
            Press(MouseButton.Right);
            await Frames(this, 5);
            session.ChooseMentor(candidate.OfficerId, instructor, 0);
            var training = session.Trainees.Single();
            session.ReplaceTrainee(training with { Countdown = 6 });
            for (int turn = 0; turn < 5; turn++)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                    AnswerPendingDecision(session);
                var result = session.AdvanceXun();
                if (result.Events.OfType<TraineeMidtermReportedEvent>().Any(report => report.OfficerId == candidate.OfficerId)) break;
            }
            ResumePersonnelAfterDecisions();
            await Frames(this, 6);
            for (int i = 0; i < 16 && Find<TraineeMainView>(GetTree().Root) is null; i++)
            {
                Press(MouseButton.Left);
                await Frames(this, 4);
            }
            Check(Find<TraineeMainView>(GetTree().Root)?.Screen.OfficerId == candidate.OfficerId,
                "The midterm dialogue did not return to this trainee's profile.");
            var midterm = Find<TraineeMainView>(GetTree().Root)!;
            await Capture(Path.Combine(directory, "slot05-midterm.png"));
            var close = Descendants<TraineeSkinButton>(midterm).Single(button => button.Title == "关闭");
            await ClickControl(close);
            await Frames(this, 5);
            Check(!GodotObject.IsInstanceValid(midterm) || !midterm.IsInsideTree(),
                "The training profile did not close from its bottom button.");
            Check(Find<TraineeMainView>(GetTree().Root) is null,
                "The training profile reopened after its bottom button was clicked.");
            GD.Print("PERSONNEL_SLOT05_MIDTERM_CLOSE_OK");

            session.ReplaceTrainee(session.Trainees.Single() with { Countdown = 1 });
            for (int turn = 0; turn < 6 && session.Trainees.Any(); turn++)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                    AnswerPendingDecision(session);
                session.AdvanceXun();
            }
            ResumePersonnelAfterDecisions();
            await Frames(this, 6);
            for (int i = 0; i < 16 && Find<TraineeReportView>(GetTree().Root) is null; i++)
            {
                Press(MouseButton.Left);
                await Frames(this, 4);
            }
            Check(Find<TraineeReportView>(GetTree().Root)?.Report.OfficerId == candidate.OfficerId,
                "The trainee's graduation report did not open.");
            await Capture(Path.Combine(directory, "slot05-graduation.png"));
            Press(MouseButton.Right);
            await Frames(this, 6);
            var reportLine = Find<TraineeSpeechView>(GetTree().Root)?.Dialogue.Pages[0];
            Check(reportLine?.BodyOverride?.Contains("已加入我军") == true &&
                reportLine.BodyOverride.Contains("现归属") && reportLine.SpeakerId != candidate.OfficerId,
                "The graduation announcement omitted the joining message or posting, or used the graduate as speaker.");
            await Capture(Path.Combine(directory, "slot05-graduation-announcement.png"));
            GD.Print("PERSONNEL_SLOT05_MIDTERM_AND_GRADUATION_OK");
            return;
        }
        if (slot is 8 or 9)
        {
            Check(session.View.PlayerForceId is not null, $"Slot {slot} did not restore a player force.");
            // A long-running save proves the journals really open on their newest line.
            int scrolling = 0;
            foreach (var category in new[] { InformationCategory.Chronicle, InformationCategory.Records })
            {
                if (category == InformationCategory.Records)
                {
                    // A freshly loaded save has no orders yet, so seed a screenful of records for the scroll.
                    for (int i = 0; i < 30; i++)
                    {
                        string key = $"verification.records.{i}";
                        Hud.RecordsLog.Append(new(key,
                            new(key, session.Snapshot.Clock, $"验证记录第{i + 1}条。"),
                            Importance: MapReportImportance.Detailed));
                    }
                }
                Hud.Information.Open(category);
                await Frames(this, 5);
                var journal = Find<JournalPage>(Hud.Information);
                Check(journal is not null, $"{category} did not open as a journal page.");
                var (position, count) = journal!.JournalScroll;
                GD.Print($"JOURNAL_SCROLL {category} position={position} count={count} visible={ProgressRecordHistory.VisibleRows}");
                if (count > ProgressRecordHistory.VisibleRows)
                {
                    scrolling++;
                    Check(position == count - ProgressRecordHistory.VisibleRows,
                        $"{category} opened at row {position} of {count} instead of the newest page.");
                }
                else Check(position == 0, $"{category} scrolled past a page that fits on screen.");
                await Capture(Path.Combine(directory, $"slot{slot}-journal-{category.ToString().ToLowerInvariant()}.png"));
                Hud.Information.Back();
                await Frames(this, 4);
            }
            Check(scrolling > 0, "No journal had enough lines to prove the newest-line scroll.");
            GD.Print("PERSONNEL_SLOT08_JOURNAL_LATEST_OK");
            return;
        }
        var child = session.Snapshot.Simulation.VirtualChildren.Single(item => item.Named && !item.IsAdult);
        int owner = child.ForceId;
        Check(owner != session.View.PlayerForceId && kinship.OpenPendingChild(child.Id), "Could not open the other force's pupil.");
        await Frames(this, 6);
        var detailPage = Find<KinshipChildDetailPage>(GetTree().Root);
        Check(detailPage?.Overview.ForceId == owner, "The child detail opened with the wrong force.");
        await Capture(Path.Combine(directory, "slot07-child.png"));
        detailPage!.OpenMentorPickerPreview();
        await Frames(this, 6);
        var picker = Find<KinshipPickerView>(detailPage);
        Check(picker is not null && picker.Candidates.Length > 0, "Could not open child's mentor selector.");
        var first = picker!.Candidates.First(candidate => candidate.Eligible);
        picker.Selected(first.OfficerId);
        await ClickControl(Descendants<TraineeSkinButton>(detailPage).Single(button => button.Title == "确定"));
        await Frames(this, 8);
        Check(session.Kinship(owner).Children.Single(item => item.Id == child.Id).MentorId == first.OfficerId,
            "The selected mentor did not persist for the right child.");
        Press(MouseButton.Right);
        await Frames(this, 6);
        Check(Find<KinshipChildrenListView>(GetTree().Root)?.Overview.ForceId == owner,
            "Returning from child detail changed the displayed family.");
        await Capture(Path.Combine(directory, "slot07-family.png"));
        Press(MouseButton.Right);
        await Frames(this, 6);

        int xun = (int)(session.Snapshot.Clock.DayNumber / 10);
        foreach (string name in new[] { "安", "清" })
            session.DiagnosticAddChild(owner, new SimulationEngine.KinshipDiagnosticSeed(
                name, KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, 0, false,
                new OfficerAbilities(30, 55, 55, 30), 0, null, xun));
        var trainee = session.Trainees.Single();
        session.ReplaceTrainee(trainee with { Stage = TraineeStage.Training, Countdown = 9 });
        await Frames(this, 6);
        var entries = Descendants<InformationMenuButton>(Hud).Where(button => button.IsVisibleInTree() &&
            (button.Title == "等待拜师" || button.Title.Contains("子嗣待拜师"))).ToArray();
        Check(entries.Length == 3 && entries.Select(button => button.Position.Y).Distinct().Count() == 3,
            "One trainee plus two waiting children must show three distinct entries.");
        await Capture(Path.Combine(directory, "slot07-pending.png"));
        GD.Print("PERSONNEL_SLOT07_RESTORE_FAMILY_AND_PENDING_OK");

        void ResumePersonnelAfterDecisions()
        {
            // The save can advance into AI diplomacy. In play the mandatory prompt is answered before
            // optional reports are presented. Answer it before yielding to the UI in this fixture as well.
            for (int prompt = 0; prompt < 30 && session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision; prompt++)
                AnswerPendingDecision(session);
            Check(session.CanEditWorld, "Could not finish the save fixture's mandatory decisions.");
            Hud.Turn.SyncCalendar(session.Snapshot.Clock);
        }

        void PressKey(Key key)
        {
            GetViewport().PushInput(new InputEventKey { Keycode = key, Pressed = true }, true);
            GetViewport().PushInput(new InputEventKey { Keycode = key }, true);
        }

        void Press(MouseButton button)
        {
            Vector2 point = new(530, 480);
            foreach (bool pressed in new[] { true, false })
                GetViewport().PushInput(new InputEventMouseButton { ButtonIndex = button, Pressed = pressed,
                    Position = point, GlobalPosition = point }, true);
        }
    }

    private async Task RunSlot11Checks(KinshipHudEntry kinship, string directory)
    {
        var session = World.Session;
        var trainee = session.Trainees.Single();
        var child = session.Snapshot.Simulation.VirtualChildren.Single();
        Check(trainee.ForceId == child.ForceId && trainee.ForceId != session.View.PlayerForceId && !trainee.PendingMenu.IsEmpty,
            "Slot 11 needs the other player force's training choice.");
        var entry = Descendants<InformationMenuButton>(Hud).Single(button => button.Title == "培养待选择" && button.IsVisibleInTree());
        await ClickControl(entry);
        var menu = Find<TraineeEventDialogView>(GetTree().Root);
        Check(menu?.OfficerId == trainee.OfficerId && menu.LearnedTactics.SequenceEqual(trainee.LearnedTactics),
            "The visible training menu must include the actual trainee's learned tactics.");
        await Capture(Path.Combine(directory, "slot11-training.png"));
        var card = Descendants<TraineeTrainingCard>(menu!).First();
        await ClickControl(card);
        Check(!session.Trainees.Single().PendingMenu.IsEmpty, "Selecting a card applied the action early.");
        var confirm = Descendants<TraineeSkinButton>(menu!).Single(button => button.Name == "ConfirmTrainingProject");
        await ClickControl(confirm);
        Check(session.Trainees.Single().PendingMenu.IsEmpty, "The actual training choice was not accepted.");

        async Task Drain()
        {
            var owner = Hud.GetNode<TraineeHudEntry>("TraineeEntry");
            for (int page = 0; page < 20 && owner.HasSpeechPresentation; page++)
            {
                var before = Find<TraineeSpeechView>(GetTree().Root);
                if (before is null)
                {
                    if (Find<TraineeTacticSceneView>(GetTree().Root) is { } animation)
                    {
                        await ClickControl(animation);
                        Check(!GodotObject.IsInstanceValid(animation) || !animation.IsInsideTree(),
                            "One click did not skip the training tactic animation.");
                        GD.Print("PERSONNEL_SLOT11_TACTIC_SKIP_OK");
                    }
                    else await Frames(this, 15);
                    continue;
                }
                var body = Find<GamePagedText>(before)!;
                int oldPage = body.PageIndex;
                string oldMarkup = Find<GameRichTextLabel>(body)!.Text;
                await ClickControl(before);
                if (GodotObject.IsInstanceValid(before) && before.IsInsideTree())
                    Check(body.PageIndex != oldPage || Find<GameRichTextLabel>(body)!.Text != oldMarkup,
                        "One click did not advance the current speech page.");
            }
            Check(!owner.HasSpeechPresentation, "A training dialogue stayed open after clicking all pages.");
        }
        await Drain();

        kinship.CollectNotices([new ChildTrainingEvent(session.Snapshot.Clock, child.ForceId, child.Id, 16,
            child.MentorId, child.MentorId), new ChildTrainingEvent(session.Snapshot.Clock, child.ForceId, child.Id, 23,
            child.MentorId, child.MentorId)]);
        await Frames(this, 8);
        var teacher = Find<TraineeSpeechView>(GetTree().Root);
        Check(teacher?.Dialogue.Pages[0].SpeakerId == child.MentorId, "The mentor's reprimand used the pupil's name or portrait.");
        await Capture(Path.Combine(directory, "slot11-mentor-speaking.png"));
        await ClickControl(teacher!);
        await Frames(this, 6);
        var pupil = Find<TraineeSpeechView>(GetTree().Root);
        Check(pupil?.Dialogue.Pages[0].SpeakerId == child.Id, "The fatigue dialogue used the wrong speaker.");
        var text = Find<GamePagedText>(pupil!)!;
        Check(text.Position.X + text.Size.X < 840, "The child dialogue extended beyond the right side of the paper.");
        await Capture(Path.Combine(directory, "slot11-child-speaking.png"));
        await ClickControl(pupil!);
        await Frames(this, 5);
        Check(Find<TraineeSpeechView>(GetTree().Root) is null, "The child's fatigue dialogue did not close.");

        int treasure = session.View.Information.Treasures.Single(item => item.Name == "长信宫灯").Id;
        var assetRole = session.View.Information.Treasures.Single(item => item.Id == treasure).ImageRole;
        Check(assetRole is not null, "The palace lamp has no illustration.");
        var assets = kinship.Service.Roles;
        Check(assets[assetRole!].Width == 480 && assets[assetRole!].Height == 480, "The palace lamp still uses the old source crop.");
        Hud.Information.OpenContext(new("宝物", new("宝物", InformationCategory.Treasures), treasure));
        await Frames(this, 6);
        Check(Find<TreasureDetailView>(Hud.Information) is not null, "Could not open the palace lamp detail.");
        await Capture(Path.Combine(directory, "slot11-palace-lamp.png"));
        Hud.Information.Back();
        GD.Print("PERSONNEL_SLOT11_UI_OK");
    }

    private Task WaitForView() => VerificationSupport.WaitForView(this, World);

    private Task Capture(string path) => VerificationSupport.Capture(this, path, World.Textures, World);
}
