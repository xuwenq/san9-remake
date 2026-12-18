using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Client.Godot.Diagnostics.VerificationSupport;

namespace San9.Client.Godot.Diagnostics;

public partial class ClientVerification
{
    /// <summary>
    /// 亲属 UI 的批量截图。页面走的是 F5 打开的同一套 <see cref="KinshipHudEntry"/> 预览入口和同一
    /// <see cref="TraineeWindow"/> 皮肤，不另造截图专用页面；一次落盘主页面、结义、婚姻、子嗣、设置，
    /// 有子女时再补一张子女详情。正式 892..1005 的 portrait + dialogue02 已接入，子女页直接显示真实立绘。
    /// </summary>
    private async Task RunKinshipChecks()
    {
        if (World.Session.View.PlayerForceId is not int force)
            throw new InvalidOperationException("Kinship capture needs a player force.");
        string directory = Path.GetDirectoryName(Options.Screenshot ??
            Path.GetFullPath(Path.Combine(Options.ContentRoot, "../verification/kinship/kinship.png")))!;
        var entry = Hud.GetNodeOrNull<KinshipHudEntry>("KinshipEntry")
            ?? throw new InvalidOperationException("The kinship entry is not on the HUD.");
        await WaitForOpeningMovie();
        await SettleEntrance();
        await Frames(this, 4);
        if (OS.GetCmdlineUserArgs().Contains("--kinship-name-input"))
        {
            await VerifyKinshipNameInput(entry, force);
            return;
        }
        await Capture(Path.Combine(directory, "kinship-01-hud-entry.png"));

        if (Options.KinshipL4)
        {
            await RunKinshipL4(force, entry, directory);
            return;
        }

        if (Options.KinshipShowcase)
        {
            var trainee = Hud.GetNodeOrNull<TraineeHudEntry>("TraineeEntry");
            bool wasProcessing = trainee?.IsProcessing() == true;
            trainee?.SetProcess(false);
            try { await RunKinshipShowcase(force, entry, directory); }
            finally { trainee?.SetProcess(wasProcessing); }
            return;
        }

        async Task Page(string name, Action show)
        {
            show();
            await Frames(this, 6);
            await Capture(Path.Combine(directory, name));
            foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
            await Frames(this, 3);
        }

        await Page("kinship-02-main.png", entry.PreviewMainScreen);
        await Page("kinship-03-sworn.png", entry.PreviewSwornScreen);
        await Page("kinship-04-marriage.png", entry.PreviewMarriageScreen);
        var overview = World.Session.Kinship(force);
        await Page("kinship-05-children.png", entry.PreviewChildrenScreen);
        if (overview.Children.Length + overview.AuthoredChildren.Length > 7)
            await VerifyRosterScroll(entry, directory);
        VerifyStrategyCommandsHidden();
        if (overview.Children.Length > 0)
        {
            await Page("kinship-06-child-detail.png", () => entry.PreviewChildScreen(overview.Children[0].Id));
        }
        else
        {
            GD.Print("KINSHIP_STATE no children: 子女详情页没有真实对象，跳过该张截图；列表页已单独落盘。");
        }
        await Page("kinship-07-settings.png", entry.PreviewSettingsScreen);

        GD.Print($"KINSHIP_SCREENS_OK entry, main, sworn, marriage, children, settings" +
                 (overview.Children.Length > 0 ? ", child-detail" : "") + $" -> {directory}");
    }

    private async Task VerifyRosterScroll(KinshipHudEntry entry, string? directory)
    {
        entry.PreviewChildrenScreen();
        await Frames(this, 4);
        var roster = Descendants<KinshipChildrenListView>(entry.Overlay).Single();
        var scrollbar = Descendants<SkinnedScrollBar>(roster).Single();
        Check(scrollbar.Up.Disabled && !scrollbar.Down.Disabled, "The roster did not start at the first row.");
        await ClickControl(scrollbar.Down);
        Check(scrollbar.Range.Value == 1 && !scrollbar.Up.Disabled, "The roster down arrow did not scroll one row.");
        if (directory is not null) await Capture(Path.Combine(directory, "kinship-05b-children-scrolled.png"));
        await ClickControl(scrollbar.Up);
        Check(scrollbar.Range.Value == 0, "The roster up arrow did not restore the first row.");
        roster.QueueFree();
        await Frames(this, 3);
        GD.Print("KINSHIP_ROSTER_SCROLL_OK");
    }

    private void VerifyStrategyCommandsHidden()
    {
        var commands = (Control)Hud.FindChild("CommandsMotion", recursive: true, owned: false);
        Check(!commands.Visible, "Execution commands are visible in strategy.");
        GD.Print("STRATEGY_COMMAND_PANEL_HIDDEN_OK");
    }

    /// <summary>
    /// 给策划复查用的演出态：在真实会话里完成一次结义、婚姻、怀孕、出生、取名和导师设置，
    /// 不直接改存档字段，所有截图仍是运行时页面和真实规则结果。
    /// </summary>
    private async Task VerifyKinshipNameInput(KinshipHudEntry entry, int force)
    {
        var session = World.Session;
        int xun = (int)(session.Snapshot.Clock.DayNumber / 10);
        var sample = session.DiagnosticAddChild(force, new SimulationEngine.KinshipDiagnosticSeed(
            "安", KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, 0, false,
            new OfficerAbilities(40, 40, 40, 40), 0, null, xun));
        var overview = session.Kinship(force);
        var child = overview.Children.Single(item => item.Id == sample.Id) with
            { Named = false, GivenName = "", Name = sample.Surname };
        int submissions = 0;
        using var textures = entry.Service.CreateScope();
        textures.Request(KinshipPortraitPage.ArtRoles);
        textures.RequestPrefixes("trainee-ui-", "kinship-ui-", "information-", "deployment-", "dialog-", "message-");
        var page = new KinshipNamePage
        {
            Session = session, Overview = overview, Child = child, Texts = entry.Catalog,
            Textures = textures, Service = entry.Service,
            SubmitName = (_, _) => ++submissions == 1 ? "重试" : null
        };
        entry.Overlay.AddPriorityWorkflow(page);
        await Frames(this, 4);
        var input = Descendants<LineEdit>(page).Single();
        input.Text = "嗣";
        input.EmitSignal(LineEdit.SignalName.TextSubmitted, input.Text);
        input.EmitSignal(LineEdit.SignalName.TextSubmitted, input.Text);
        input.EmitSignal(LineEdit.SignalName.TextSubmitted, input.Text);
        Check(submissions == 2, $"Expected one retry and one success, received {submissions} submissions.");
        page.QueueFree();
        await Frames(this, 3);
        GD.Print("KINSHIP_NAMING_DUPLICATE_INPUT_OK");
    }

    private async Task RunKinshipShowcase(int force, KinshipHudEntry entry, string directory)
    {
        var session = World.Session;
        for (int i = 0; i < 120 && !session.CanEditWorld; i++) await Frames(this, 2);
        GD.Print($"KINSHIP_SHOWCASE boundary={session.Snapshot.Simulation.Boundary} can-edit={session.CanEditWorld} " +
                 $"control={session.Snapshot.Simulation.ActiveControl}");
        async Task Shot(string name, Action show, string? extraName = null, Action? extra = null)
        {
            Hud.Turn.SyncCalendar(session.Snapshot.Clock);
            var previous = entry.Overlay.GetChildren().ToHashSet();
            show();
            await Frames(this, 6);
            var page = entry.Overlay.GetChildren().OfType<Control>()
                .FirstOrDefault(view => !previous.Contains(view) && view.IsVisibleInTree());
            Check(page is not null, $"{name}: requested screen did not open.");
            await Capture(Path.Combine(directory, name));
            if (extra is not null && extraName is not null)
            {
                extra();
                await Frames(this, 6);
                Check(Descendants<KinshipPickerView>(page!).Any(view => view.IsVisibleInTree()),
                    $"{extraName}: requested picker did not open.");
                await Capture(Path.Combine(directory, extraName));
            }
            foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
            foreach (var window in entry.Overlay.GetChildren().OfType<Control>().Where(c => c is KinshipPkSettingsView))
                window.QueueFree();
            await Frames(this, 3);
        }

        var treasury = session.Snapshot.Corps.Single(corps => corps.IsRoot && corps.OwnerId == force);
        var funding = new WorldEditOperation(WorldEditorKind.Corps,
            [new CorpsEdit(treasury.Id, Math.Max(30000u, treasury.Treasury.Money), treasury.Treasury.Food)]);
        Check(session.Apply(session.Request(funding)).Disposition == SessionDisposition.Accepted,
            "Could not fund the showcase marriage and oath.");
        var overview = session.Kinship(force);
        Hud.Turn.SyncCalendar(session.Snapshot.Clock);
        await Frames(this, 6);
        await Capture(Path.Combine(directory, "kinship-01-hud-entry.png"));
        await Shot("kinship-02-main.png", entry.PreviewMainScreen);

        // 结义：名册 → 通用选人框 → 二次确认 → 破誓确认 → 礼仪图，再真正落关系。
        await Shot("kinship-03-sworn.png", entry.PreviewSwornScreen, "kinship-03a-sworn-picker.png",
            entry.PreviewSwornPicker);
        await Shot("kinship-03c-sworn-confirm.png", () => entry.PreviewConfirm("sworn"));
        var sworn = session.KinshipCandidates(force, "sworn").FirstOrDefault(c => c.Eligible);
        if (sworn is not null)
            GD.Print($"KINSHIP_SHOWCASE sworn {session.SwearBrotherhood(force, overview.RulerId, sworn.OfficerId).Rejection}");
        else
            GD.Print("KINSHIP_SHOWCASE no eligible sworn candidate");
        overview = session.Kinship(force);
        await Shot("kinship-03b-sworn-filled.png", entry.PreviewSwornScreen);
        await Shot("kinship-03d-break-confirm.png", entry.PreviewBreakConfirm);
        await Shot("kinship-03e-oath-event.png", () => entry.PreviewEvent("kinship-ui-event_oath"));
        session.AdvanceXun();

        // 婚姻：名册 → 选人框 → 确认 → 婚礼礼仪，再真正落关系。
        overview = session.Kinship(force);
        await Shot("kinship-04-marriage.png", entry.PreviewMarriageScreen, "kinship-04a-marriage-picker.png",
            () => entry.PreviewMarriagePicker());
        await Shot("kinship-04b-marriage-confirm.png", () => entry.PreviewConfirm("marriage"));
        var ruler = session.Snapshot.Officers.Single(person => person.Id == overview.RulerId);
        var spouse = session.KinshipCandidates(force, "marriage")
            .Where(candidate => candidate.Eligible && session.Snapshot.Officers.Any(person =>
                person.Id == candidate.OfficerId && person.SettlementId == ruler.SettlementId))
            .OrderByDescending(candidate => overview.RulerName == "曹操" && candidate.Name == "夏侯氏")
            .FirstOrDefault();
        if (spouse is not null)
            GD.Print($"KINSHIP_SHOWCASE marriage {session.Marry(force, overview.RulerId, spouse.OfficerId).Rejection}");
        else
            GD.Print("KINSHIP_SHOWCASE no eligible marriage candidate");
        overview = session.Kinship(force);
        await Shot("kinship-04c-marriage-spouse.png", entry.PreviewMarriageScreen);
        await Shot("kinship-04d-wedding-event.png", () => entry.PreviewEvent("kinship-ui-event_wedding"));
        session.AdvanceXun();
        if (!overview.Spouses.IsEmpty)
            await VerifyMarriagePages(entry, directory, Math.Max(1, overview.Spouses.Length + (overview.MarriageSpouseRemaining > 0 ? 1 : 0)), overview.Spouses.Length);

        Check(session.SetPregnancyChanceDebug(1000), "Could not configure the pregnancy fixture.");
        for (int i = 0; i < 30; i++)
        {
            overview = session.Kinship(force);
            if (overview.Pregnancies.Length > 0) break;
            try { session.AdvanceXun(); }
            catch (InvalidOperationException error)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                {
                    GD.Print($"KINSHIP_SHOWCASE answering pending decision at {i}");
                    AnswerPendingDecision(session);
                    continue;
                }
                GD.Print($"KINSHIP_SHOWCASE advance blocked at {i}: {error.Message}");
                break;
            }
            if (i % 20 == 0)
                GD.Print($"KINSHIP_SHOWCASE loop {i} clock={session.Snapshot.Clock} spouses={overview.SpouseCount} preg={overview.Pregnancies.Length}");
        }
        overview = session.Kinship(force);
        Check(overview.Pregnancies.Length > 0, "The eligible spouses in the showcase did not conceive.");
        Check(session.SetPregnancyChanceDebug(null), "Could not clear the pregnancy fixture override.");
        GD.Print($"KINSHIP_SHOWCASE pregnancy {overview.Pregnancies.Length} child {overview.Children.Length}");
        for (int i = 0; i < 30; i++)
        {
            overview = session.Kinship(force);
            if (overview.Pregnancies.Any(p => p.Progress >= PregnancyRecord.CareXun)) break;
            try { session.AdvanceXun(); }
            catch (InvalidOperationException error)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision) { AnswerPendingDecision(session); continue; }
                GD.Print($"KINSHIP_SHOWCASE pregnancy advance blocked: {error.Message}");
                break;
            }
        }
        overview = session.Kinship(force);
        GD.Print($"KINSHIP_SHOWCASE care-stage progress={overview.Pregnancies.FirstOrDefault()?.Progress}");
        await Shot("kinship-05-children.png", entry.PreviewChildrenScreen);
        await Shot("kinship-05b-pregnancy-celebration.png", () => entry.PreviewEvent("kinship-ui-event_pregnancy"));

        for (int i = 0; i < 80 && session.Kinship(force).Children.Length == 0; i++)
        {
            try { session.AdvanceXun(); }
            catch (InvalidOperationException error)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                {
                    AnswerPendingDecision(session);
                    continue;
                }
                GD.Print($"KINSHIP_SHOWCASE birth advance blocked: {error.Message}");
                break;
            }
        }
        overview = session.Kinship(force);
        var child = overview.Children.FirstOrDefault();
        GD.Print($"KINSHIP_SHOWCASE birth children {overview.Children.Length}");
        Check(child is not null, "A pregnancy was recorded but no child was born in the acceptance campaign.");
        await Shot("kinship-06a-birth-event.png", () => entry.PreviewEvent("kinship-ui-event_birth"));
        if (child is not null)
        {
            var born = session.Snapshot.Simulation.VirtualChildren.Single(pupil => pupil.Id == child.Id);
            Check(born.FatherId == ruler.Id && spouse?.OfficerId == born.MotherId,
                "The showcase child did not belong to the selected parents.");
            var parents = session.Snapshot.Officers.Where(person => person.Id == born.FatherId || person.Id == born.MotherId);
            var inheritedPool = parents.SelectMany(person => person.LearnedTactics).ToHashSet();
            Check(child.LearnedTactics.All(inheritedPool.Contains) &&
                child.LearnedTactics.Distinct().Count() == child.LearnedTactics.Length &&
                child.LearnedTactics.Length >= Math.Min(2, inheritedPool.Count) &&
                child.LearnedTactics.Length <= Math.Min(6, inheritedPool.Count),
                "The newborn's tactics did not match the parents' inheritance pool.");
            GD.Print($"KINSHIP_CHILD_BIRTH father={overview.RulerName} mother={child.MotherName} id={child.Id} " +
                $"war={child.Initial.War} int={child.Initial.Intelligence} pol={child.Initial.Politics} lead={child.Initial.Leadership} " +
                $"inherited={string.Join(',', child.LearnedTactics)} pool={string.Join(',', inheritedPool.Order())}");
            await Shot("kinship-06b-newborn.png", () => entry.PreviewChildScreen(child.Id));
            await Shot("kinship-06c-name.png", () => entry.PreviewNameScreen(child.Id));
            string[] names = ["嗣", "安", "宁"];
            foreach (var name in names)
            {
                if (session.NameChild(force, child.Id, name).Accepted) { GD.Print($"KINSHIP_SHOWCASE named {name}"); break; }
            }
            overview = session.Kinship(force);
            child = overview.Children.First();
            await Shot("kinship-07-reveal.png", () => entry.PreviewChildScreen(child.Id),
                "kinship-07b-mentor-picker.png", entry.PreviewChildMentorPicker);
            await Shot("kinship-07c-reveal-speech.png", entry.PreviewRevealSpeech);

            var mentor = session.KinshipCandidates(force, "mentor").FirstOrDefault(c => c.Eligible);
            Check(child.GrowthSteps == 0 && child.PortraitKey.StartsWith("kinship/baby/", StringComparison.Ordinal),
                "The named child lost the baby portrait before starting training.");
            Check(mentor is not null && session.ChooseChildMentor(force, child.Id, mentor.OfficerId, 0).Accepted,
                "The child could not start training.");
            var enrolled = session.Kinship(force).Children.Single(pupil => pupil.Id == child.Id);
            Check(enrolled.GrowthSteps == 0 && enrolled.PortraitKey == child.PortraitKey,
                "The baby's portrait changed when the mentor was confirmed.");
            await Shot("kinship-07d-mentor-confirmed.png", () => entry.PreviewChildScreen(child.Id));
            for (int attempt = 0; attempt < 20 && (int)(session.Snapshot.Clock.DayNumber / 10) <= enrolled.BornXun; attempt++)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision) AnswerPendingDecision(session);
                else session.AdvanceXun();
            }
            var started = session.Kinship(force).Children.Single(pupil => pupil.Id == child.Id);
            Check((int)(session.Snapshot.Clock.DayNumber / 10) == enrolled.BornXun + 1 && started.GrowthSteps == 0 &&
                !started.PortraitKey.StartsWith("kinship/baby/", StringComparison.Ordinal),
                "The training portrait was not ready on the next xun.");
            await Shot("kinship-07e-portrait-next-xun.png", () => entry.PreviewChildScreen(child.Id));
            GD.Print($"KINSHIP_CHILD_PORTRAIT_TRANSITION_OK {enrolled.PortraitKey} -> {started.PortraitKey}");

            // 名册预览需要多行：验证入口按真实记录结构补两名已取名、已配导师的子嗣；
            // 不再长循环自然孕育，避免推进中堆积待决演出把名册页盖住。
            int currentXun = (int)(session.Snapshot.Clock.DayNumber / 10);
            int? mentorId = mentor?.OfficerId;
            session.DiagnosticAddChild(force, new SimulationEngine.KinshipDiagnosticSeed(
                "和", KinshipTalentType.Strategist, KinshipPortraitCategory.CivilMale, 0, false,
                new OfficerAbilities(29, 64, 49, 48), 1, mentorId, currentXun - 14));
            session.DiagnosticAddChild(force, new SimulationEngine.KinshipDiagnosticSeed(
                "恪", KinshipTalentType.Commander, KinshipPortraitCategory.MartialMale, 0, false,
                new OfficerAbilities(71, 42, 28, 69), 1, mentorId, currentXun - 14));
            overview = session.Kinship(force);
            GD.Print($"KINSHIP_SHOWCASE final children {overview.Children.Length}");
            await Shot("kinship-08c-children-rows.png", entry.PreviewChildrenScreen);
            await Shot("kinship-08-training.png", () => entry.PreviewChildScreen(child.Id));
            await Shot("kinship-08b-child-speech.png", () => entry.PreviewChildSpeech(child.Id));
            int childId = child.Id;
            bool scheduledLesson = false;
            bool choseTeachingInGame = false;
            int midtermReports = 0;
            var trainingSteps = new HashSet<int>();
            var growthNodes = new HashSet<int>();
            for (int attempt = 0; attempt < 28 && !session.Kinship(force).Children.Single(c => c.Id == childId).IsAdult; attempt++)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                {
                    AnswerPendingDecision(session);
                    continue;
                }
                foreach (var pupil in session.Kinship(force).Children.Where(c => c.PendingTeaching is not null))
                {
                    if (pupil.Id != childId || choseTeachingInGame)
                    {
                        Check(session.ChooseChildTeaching(force, pupil.Id, pupil.PendingTeaching!.Step, pupil.PendingTeaching.Projects[0]).Accepted,
                            "A later or diagnostic child's pending lesson did not resolve.");
                        continue;
                    }
                    bool opens = entry.OpenPendingChild(pupil.Id);
                    Check(opens, "Could not reopen a pending child teaching request.");
                    await Frames(this, 7);
                    var choice = Descendants<TraineeEventDialogView>(entry.Overlay).Single();
                    Check(choice.OfficerId == pupil.Id && Descendants<TraineeTrainingCard>(choice).Select(card => card.Project)
                        .SequenceEqual(pupil.PendingTeaching!.Projects),
                        "The pending child did not receive all four training choices.");
                    string? portraitRole = KinshipPortraits.Resolve(pupil.PortraitKey);
                    Check(portraitRole is not null &&
                        Descendants<AsyncPortrait>(choice).Any(portrait => portrait.Role == portraitRole),
                        "The training choice used the cached newborn portrait.");
                    Check(Descendants<Label>(choice).Any(label => label.Text == $"成长预测：{pupil.TalentName}"),
                        "The training screen did not show the child's talent type below the portrait.");
                    await Capture(Path.Combine(directory, "kinship-08d-teaching-choice.png"));
                    await ClickControl(Descendants<TraineeTrainingCard>(choice).First());
                    Check(session.Kinship(force).Children.Single(item => item.Id == pupil.Id).PendingTeaching is not null,
                        "Choosing a card settled the growth before pressing confirm.");
                    await ClickControl(Descendants<TraineeSkinButton>(choice).Single(button => button.Name == "ConfirmTrainingProject"));
                    Check(session.Kinship(force).Children.Single(item => item.Id == pupil.Id).PendingTeaching is null,
                        "Confirm did not finish the child teaching request.");
                    choseTeachingInGame = true;
                    await Frames(this, 7);
                    if (Descendants<TraineeTacticSceneView>(entry.Overlay).FirstOrDefault() is { } drill)
                    {
                        await Capture(Path.Combine(directory, "kinship-08e-teaching-drill.png"));
                        await ClickControl(drill);
                        await Frames(this, 6);
                    }
                    var teachingResult = Descendants<TraineeSpeechView>(entry.Overlay).Single();
                    var afterLesson = session.Kinship(force).Children.Single(item => item.Id == pupil.Id);
                    GD.Print($"KINSHIP_CHILD_LESSON step={pupil.PendingTeaching!.Step} outcome={teachingResult.Dialogue.Id} " +
                        $"learned={string.Join(',', afterLesson.LearnedTactics.Except(pupil.LearnedTactics))}");
                    Check(teachingResult.Dialogue.Id.StartsWith("teaching-", StringComparison.Ordinal),
                        "The child did not receive the shared teaching result dialogue.");
                    await Capture(Path.Combine(directory, "kinship-08f-teaching-result.png"));
                    for (int page = 0; page < 16 && GodotObject.IsInstanceValid(teachingResult); page++)
                    {
                        await ClickControl(teachingResult);
                        await Frames(this, 3);
                    }
                    Check(!GodotObject.IsInstanceValid(teachingResult), "The teaching result did not finish.");
                }
                foreach (var pupil in session.Kinship(force).Children.Where(c => !c.PendingTacticChoices.IsDefaultOrEmpty))
                    Check(session.ChooseChildTactic(force, pupil.Id, pupil.PendingTacticChoices[0]).Accepted,
                        "A child's offered tactic was not accepted.");
                var current = session.Kinship(force).Children.Single(c => c.Id == childId);
                if (current.IsAdult) break;
                if (!current.MentorAvailable && mentorId is int teacher)
                    Check(session.ChooseChildMentor(force, childId, teacher, 0).Accepted, "A child could not resume teaching.");
                if (!scheduledLesson && !choseTeachingInGame && current.GrowthSteps == 1)
                {
                    Check(session.SetTrainingEventDebug(child: true, childId, 25),
                        "Could not schedule the shared training project choice.");
                    scheduledLesson = true;
                }
                var advancement = session.AdvanceXun();
                var latest = session.Snapshot.Simulation.VirtualChildren.Single(pupil => pupil.Id == childId);
                var gains = advancement.Events.OfType<TraineeAbilityGrownEvent>().Where(item => item.OfficerId == childId).ToArray();
                foreach (var step in advancement.Events.OfType<ChildGrewEvent>().Where(item => item.ChildId == childId))
                {
                    Check(trainingSteps.Add(step.Step), "A teaching step was awarded twice.");
                    if (gains.Length > 0) Check(growthNodes.Add(step.Step), "A regular growth node was awarded twice.");
                    GD.Print($"KINSHIP_CHILD_STEP step={step.Step} regularGrowth={gains.Length} eval={latest.Evaluation} " +
                        $"war={latest.Current.War} int={latest.Current.Intelligence} pol={latest.Current.Politics} lead={latest.Current.Leadership} " +
                        $"tactics={string.Join(',', latest.LearnedTactics)} proficiency={string.Join(',', latest.Proficiencies)}");
                }
                var reports = advancement.Events.OfType<ChildMidtermEvent>().Where(item => item.ChildId == childId).ToArray();
                if (reports.Length > 0)
                {
                    midtermReports += reports.Length;
                    await Shot("kinship-08g-midterm-profile.png", () => entry.PreviewChildScreen(childId));
                }
                if (advancement.Events.OfType<ChildAdultEvent>().SingleOrDefault(report => report.ChildId == childId) is { } joined)
                {
                    while (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision) AnswerPendingDecision(session);
                    Hud.Turn.SyncCalendar(session.Snapshot.Clock);
                    entry.CollectNotices([joined]);
                    await Frames(this, 8);
                    var ceremony = Descendants<KinshipEventPage>(entry.Overlay).Single();
                    await Capture(Path.Combine(directory, "kinship-09b-adult-live.png"));
                    await ClickControl(Descendants<CommandWindow>(ceremony).Single().AcceptButton!);
                    await Frames(this, 6);
                    var speech = Descendants<TraineeSpeechView>(entry.Overlay).Single();
                    var line = Descendants<GameRichTextLabel>(speech).Single().Text;
                    Check(line.Contains("已入仕") && line.Contains("现归属"), "The adviser did not announce the child's posting.");
                    await Capture(Path.Combine(directory, "kinship-09d-admission-report.png"));
                    await ClickControl(speech);
                    await Frames(this, 6);
                }
            }
            Check(choseTeachingInGame, "Did not receive the shared teaching request for the real child.");
            var grown = session.Kinship(force).Children.Single(c => c.Id == childId);
            var adultOfficer = session.Snapshot.Officers.SingleOrDefault(person => person.Id == childId);
            Check(grown.IsAdult && adultOfficer is { IsServing: true } && adultOfficer.ParentId == overview.RulerId,
                "The child produced by the actual birth did not join the officer roster.");
            var finalChild = session.Snapshot.Simulation.VirtualChildren.Single(pupil => pupil.Id == childId);
            Check(grown.GrowthSteps == VirtualChildRecord.MaximumGrowthSteps && trainingSteps.Count == grown.GrowthSteps &&
                midtermReports == 1 && growthNodes.SetEquals(new[] { 1, 3, 5, 7 }),
                "The child did not receive exactly nine steps, four regular growth nodes and one midterm report.");
            Check(adultOfficer!.BaseAbilities == finalChild.Current && adultOfficer.LearnedTactics.SetEquals(finalChild.LearnedTactics) &&
                adultOfficer.TacticProficiencies.SequenceEqual(finalChild.Proficiencies),
                "Admission did not preserve the child's training results.");
            GD.Print($"KINSHIP_CHILD_ADMITTED name={grown.Name} id={childId} growth={grown.GrowthSteps} father={adultOfficer.ParentId} " +
                $"midterm={midtermReports} tactics={string.Join(',', adultOfficer.LearnedTactics)} prof={string.Join(',', finalChild.Proficiencies)}");
            await Shot("kinship-09c-adult-roster.png", () => entry.PreviewChildScreen(childId));
            Hud.Information.OpenContext(new("武将", new("武将", InformationCategory.Officers), childId));
            await Frames(this, 7);
            var officerPage = Descendants<OfficerDetailView>(Hud.Information).Single();
            Check(Descendants<Label>(officerPage).Any(label => label.Text == grown.Name), "The admitted child's officer page did not display the child's name.");
            await Capture(Path.Combine(directory, "kinship-09e-adult-officer-detail.png"));
            Hud.Information.Back();
            await Frames(this, 5);
        }
        else
        {
            await Shot("kinship-06b-newborn.png", entry.PreviewChildrenScreen);
        }

        // 破誓礼仪和元服礼仪使用同一套仪式窗；元服当前没有成年对象，仍用当前子女的真实姓名做 UI 预览。
        if (overview.Sworn.FirstOrDefault() is { } swornPerson)
        {
            var broken = session.BreakBrotherhood(force, overview.RulerId, swornPerson.Id);
            GD.Print($"KINSHIP_SHOWCASE break {broken.Rejection}");
            await Shot("kinship-09a-rupture-event.png", () => entry.PreviewEvent("kinship-ui-event_rupture"));
        }
        await Shot("kinship-09b-adult-event.png", () => entry.PreviewEvent("kinship-ui-event_adult"));

        await Shot("kinship-10-pk-original.png", () => entry.PreviewPkSettings(0));
        await Shot("kinship-10a-pk-kinship.png", () => entry.PreviewPkSettings(1));
        await Shot("kinship-10b-pk-ai.png", () => entry.PreviewPkSettings(3));
        GD.Print($"KINSHIP_SHOWCASE_OK -> {directory}");
    }
    /// <summary>只回答推进过程中挡路的普通事件，选的是验证策略的第一项，不替玩家改亲属关系。</summary>
    private static void AnswerPendingDecision(GameSession session)
    {
        var state = session.Snapshot.Simulation;
        int force = state.PendingSniping?.RespondingForceId
            ?? state.PendingCapturedRuler?.CaptorId
            ?? state.PendingDuel?.RespondingForceId
            ?? state.PendingTacticStudy?.RespondingForceId
            ?? state.PendingExecutionSuccession?.RespondingForceId
            ?? state.PendingDailyTask?.RespondingForceId
            ?? state.PendingEvent!.RespondingForceId;
        var seat = state.Controls.Single(c => c.ForceId == force);
        var request = session.Request(new EndControlOperation(), seat.ControllerId);
        GameCommand answer;
        if (session.GetSnipingSuccessionPrompt() is { } sniping)
            answer = new ChooseSnipingSuccessorCommand(request.Id, force, state.NextSequence, sniping.RulerId, sniping.CandidateIds[0]);
        else if (session.GetDuelSuccessionPrompt() is { } duel)
            answer = new ChooseDuelSuccessorCommand(request.Id, force, state.NextSequence, duel.RulerId, duel.CandidateIds[0]);
        else if (session.GetTacticStudyPrompt() is { } study)
            answer = new ChooseTacticStudentCommand(request.Id, force, state.NextSequence, study.CityId, study.CandidateIds[0]);
        else if (session.GetCapturedRulerPrompt() is { } captive)
            answer = new ChooseCapturedRulerDispositionCommand(request.Id, force, state.NextSequence, captive.RulerId, CapturedRulerAction.Release);
        else if (session.GetExecutionSuccessionPrompt() is { } succession)
            answer = new ChooseExecutionSuccessorCommand(request.Id, force, state.NextSequence, succession.RulerId, succession.CandidateIds[0]);
        else if (state.PendingDailyTask is { } daily)
        {
            var task = state.Tasks.Single(t => t.Id == daily.RemainingTaskIds[0]);
            answer = new RespondDailyTaskCommand(request.Id, force, state.NextSequence, task.Id, task.ResolutionStep, false);
        }
        else if (session.GetEmperorTransferPrompt() is { } emperor)
            answer = new RespondEmperorTransferCommand(request.Id, force, state.NextSequence,
                emperor.EmperorId, emperor.CityId, EmperorTransferChoice.Support);
        else if (session.GetCountryTitlePrompt() is { } title)
            answer = new ChooseCountryTitleCommand(request.Id, force, state.NextSequence, title.CandidateIds[0]);
        else if (session.GetOfficeRequestPrompt() is { } officeRequest)
            answer = new RespondOfficeRequestCommand(request.Id, force, state.NextSequence, officeRequest.OfficerId, EventChoice.Accept);
        else
            answer = new AllianceParticipationCommand(request.Id, force, state.NextSequence,
                ((AllianceEventSession)state.PendingEvent!).Proposal.TargetForceId, true);
        session.Apply(session.Request(new CommandOperation(answer), seat.ControllerId, request.Id));
    }

    private async Task VerifyMarriagePages(KinshipHudEntry entry, string directory, int limit, int occupied)
    {
        entry.PreviewMarriageScreen();
        await Frames(this, 6);
        var page = entry.Overlay.GetChildren().OfType<KinshipMarriageView>().Single();
        var previous = Descendants<Button>(page).Single(b => b.Name == "PreviousSpouse");
        var next = Descendants<Button>(page).Single(b => b.Name == "NextSpouse");
        var number = Descendants<Label>(page).Single(b => b.Name == "SpousePageNumber");
        Check(!previous.IsVisibleInTree() && next.IsVisibleInTree() == (limit > 1) && number.Text == $"1 / {limit}",
            "Marriage first page arrow visibility is incorrect.");
        Check(!Descendants<Button>(page).Any(b => b.Name == "PortraitAction"),
            "The existing spouse portrait should be read-only.");
        await ClickControl(Descendants<Control>(page).Single(c => c.Name == "SpouseSlot"));
        Check(!Descendants<KinshipPickerView>(page).Any(), "Clicking a spouse opened the picker.");

        await ClickControl(Descendants<TextureButton>(page).Single(b => b.Name == "Help"));
        var help = Descendants<GameDialog>(page).Single();
        await Capture(Path.Combine(directory, "kinship-04g-marriage-help.png"));
        await ClickControl(Descendants<StrategyButton>(help).Single(b => b.IsVisibleInTree()));

        for (int index = 2; index <= limit; index++)
        {
            await ClickControl(next);
            Check(number.Text == $"{index} / {limit}", $"Marriage did not reach page {index}.");
            Check(previous.IsVisibleInTree() && next.IsVisibleInTree() == (index < limit),
                $"Unexpected arrow visibility on marriage page {index}.");
            if (index == 2) await Capture(Path.Combine(directory, "kinship-04e-marriage-empty.png"));
        }

        await Capture(Path.Combine(directory, "kinship-04f-marriage-last.png"));
        if (occupied < limit)
        {
            await ClickControl(Descendants<Button>(page).Single(b => b.Name == "PortraitAction"));
            var picker = Descendants<KinshipPickerView>(page).Single(p => p.IsVisibleInTree());
            await ClickControl(MenuButton(picker, "取消"));
        }
        if (limit > 1)
        {
            await ClickControl(previous);
            Check(number.Text == $"{limit - 1} / {limit}" && next.IsVisibleInTree(),
                "Marriage did not return from the last page.");
        }
        page.QueueFree();
        await Frames(this, 3);
        GD.Print($"KINSHIP_MARRIAGE_PAGES_OK count={limit} occupied-read-only empty-slot-pickers");
    }

}


