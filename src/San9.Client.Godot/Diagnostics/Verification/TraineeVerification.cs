using Godot;
using San9.Core.Domain;
using San9.Core.Simulation;
using static San9.Client.Godot.Diagnostics.VerificationSupport;

namespace San9.Client.Godot.Diagnostics;

public partial class ClientVerification
{
    /// <summary>
    /// One capture pass over every promotion surface. The pages normally wait for a candidate that only appears after
    /// a xun tick, so the check creates one through the session's own debug seam and then drives the HUD entry's
    /// preview methods — the same code the player's panel buttons call, not a redrawn mock-up. The window keeps its
    /// real skin scope, so a missing role fails the run instead of producing a pretty placeholder.
    /// </summary>
    private async Task RunTraineeChecks()
    {
        if (World.Session.View.PlayerForceId is not int force)
            throw new InvalidOperationException("Promotion capture needs a player force.");
        string directory = Path.GetDirectoryName(Options.Screenshot ??
            Path.GetFullPath(Path.Combine(Options.ContentRoot, "../verification/trainee/trainee.png")))!;
        var entry = Hud.GetNodeOrNull<TraineeHudEntry>("TraineeEntry")
            ?? throw new InvalidOperationException("The promotion entry is not on the HUD.");
        await WaitForOpeningMovie();
        await SettleEntrance();
        if (World.Session.Trainee(force) is null && !World.Session.TryCreateTraineeCandidate(force))
            throw new InvalidOperationException("The scenario supplied no discoverer for a promotion candidate.");
        // Let the HUD observe the waiting candidate before checking the map presentation.
        await Frames(this, 4);
        Check(!Hud.GetChildren().OfType<Label>().Any(label => label.Visible &&
            label.Text.StartsWith("发现值得提拔的士兵", StringComparison.Ordinal)),
            "The waiting trainee painted an unsolicited status on the map HUD.");
        await Capture(Path.Combine(directory, "trainee-01-hud-entry.png"));

        async Task Page(string name, Action show)
        {
            show();
            await Frames(this, 3);
            await Capture(Path.Combine(directory, name));
            foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
            await Frames(this, 2);
        }

        entry.PreviewMentorScreen();
        await Frames(this, 3);
        await Capture(Path.Combine(directory, "trainee-02-mentor.png"));
        entry.Overlay.GetChildren().OfType<TraineeMentorView>().LastOrDefault()?.PreviewPicker();
        await Frames(this, 3);
        await Capture(Path.Combine(directory, "trainee-02b-mentor-picker.png"));
        foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
        await Frames(this, 2);
        // ② is captured while the candidate still waits, which is the state the notice opens. A real mentor is then
        // assigned only if a xun-entry activation has already happened — assigning one to a waiting record writes the
        // mentor but not the countdown, and leaves a record that can never activate. Without an activation the page
        // is captured in its "not started" form, which is what the entry shows on a fresh candidate.
        AssignFirstMentor(force);
        await Frames(this, 3);
        await Page("trainee-03-training.png", entry.PreviewMainScreen);
        // 同一个 ③，但带上导师：倒计时条、已过一半的刻度和状态行只有这一版看得见。
        await Page("trainee-03b-training-countdown.png", entry.PreviewTrainingInProgress);
        int? chosen = null;
        entry.PreviewEventDialog(project => chosen = project);
        await Frames(this, 4);
        var eventPage = entry.Overlay.GetChildren().OfType<TraineeEventDialogView>().Single();
        var projectCard = Descendants<TraineeTrainingCard>(eventPage).First();
        var confirm = eventPage.GetNode<TraineeSkinButton>("ConfirmTrainingProject");
        Check(confirm.Disabled, "Training confirmation is available without a selected project.");
        await Capture(Path.Combine(directory, "trainee-04-event-dialog.png"));
        await ClickControl(projectCard);
        Check(chosen is null && projectCard.Selected && !confirm.Disabled, "Selecting a training card submitted it.");
        await Capture(Path.Combine(directory, "trainee-04b-event-selected.png"));
        int selectedProject = projectCard.Project;
        await ClickControl(confirm);
        Check(chosen == selectedProject, "Training confirmation did not submit the selected project.");
        GD.Print("TRAINEE_TRAINING_SELECTION_OK");
        await Page("trainee-05-graduation.png", () => entry.PreviewGraduationReport(allMasteryCategories: true));

        // ① 提拔对白与 ④ 事件对白：同一个语音框，三页 / 一页。第 1 页与第 2 页各照一张——第 2 页是学生本人，
        // 姓名、立绘一起换；他多半没有专用立绘，槽位留空正是要确认的行为。
        entry.PreviewActivationSpeech();
        await Frames(this, 4);
        await Capture(Path.Combine(directory, "trainee-07-speech-activation-1.png"));
        entry.AdvanceSpeech();
        await Frames(this, 3);
        await Capture(Path.Combine(directory, "trainee-08-speech-activation-2.png"));
        foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
        await Frames(this, 2);

        await Page("trainee-09-speech-event-15.png", () => entry.PreviewEventSpeech(15));
        await Page("trainee-10-speech-event-17.png", () => entry.PreviewEventSpeech(17));

        // 8 导师辞任是唯一一条两页的事件：走的人说一句，接手的人说一句。两页各照一张，确认翻页换人。
        entry.PreviewMentorChangeSpeech(8);
        await Frames(this, 4);
        await Capture(Path.Combine(directory, "trainee-11-speech-mentor-change-1.png"));
        entry.AdvanceSpeech();
        await Frames(this, 3);
        await Capture(Path.Combine(directory, "trainee-12-speech-mentor-change-2.png"));
        foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
        await Frames(this, 2);

        // 归来与失踪：两条都不在「点开就有」的路径上，要真的过旬才会出现。预览把同一个事件喂给
        // TraineeDialogues.From，所以照到的就是实景那一页；理由 12 是三条归来里最长的一句，版式最吃紧。
        await Page("trainee-13-speech-return-12.png", () => entry.PreviewReturnSpeech(12));
        await Page("trainee-14-speech-lost.png", entry.PreviewLostSpeech);

        // ⑤ 教学结算：原版有演出的战法先原样播战斗演出（战法 1「奋斗」，武斗 zoom）；FreezeAt 把演出钉在
        // 同一帧，贴图装配完再抓，不会拍到半途。演出之后的对白由 TraineeDialogues.Teaching 装配，页数随结算走：
        // 成功是学生「学会了」+（师傅同修时）导师「我也学会了」，失败只有学生一句。多翻一页就是空白——
        // 照的页数必须跟着队列，不能按固定的三页走。
        entry.PreviewTeaching(true, true, tacticId: 1, freezeAt: 2.0);
        await Frames(this, 120);
        var scene = Descendants<TraineeTacticSceneView>(entry.Overlay).Single();
        await Capture(Path.Combine(directory, "trainee-15-teaching-original-scene.png"));
        // FreezeAt disables automatic completion, so this asserts actual mouse delivery through the overlay.
        await ClickControl(scene);
        await Frames(this, 3);
        Check(!GodotObject.IsInstanceValid(scene) && Descendants<TraineeSpeechView>(entry.Overlay).Any(),
            "A single click did not skip the tactic animation and resume the speech.");
        GD.Print("TRAINEE_ACTUAL_POINTER_SKIP_OK");
        await Capture(Path.Combine(directory, "trainee-16-teaching-student-learned.png"));
        entry.AdvanceSpeech();
        await Frames(this, 3);
        await Capture(Path.Combine(directory, "trainee-17-teaching-mentor-shared.png"));
        foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
        await Frames(this, 2);

        // 失败没有演出，也没有导师自省那一页：整条链只有学生说「行不通」一句，所以只照一页。
        entry.PreviewTeaching(false, false);
        await Frames(this, 4);
        await Capture(Path.Combine(directory, "trainee-18-teaching-failure.png"));
        foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
        await Frames(this, 2);

        // 原版没有演出定义的战法（12「艨艟」是水军编组类，presentation.json 里没有它）：
        // 成功也只弹文字对白，不插演出页，第一页就是学生本人。
        entry.PreviewTeaching(true, false, tacticId: 12);
        await Frames(this, 4);
        await Capture(Path.Combine(directory, "trainee-19-teaching-no-scene.png"));
        foreach (var window in entry.Overlay.GetChildren().OfType<FixedPage>()) window.QueueFree();
        await Frames(this, 2);

        await VerifySharedPortraitsAndPriority(entry, directory);

        GD.Print($"TRAINEE_SCREENS_OK entry, mentor, training, event 25, graduation, activation speech, " +
                 $"event speech, return, lost, teaching original scene/no scene/student learned/mentor shared/failure -> {directory}");
        var session = World.Session;
        int candidateId = session.Trainees.Single(record => record.ForceId == force).OfficerId;
        entry.SetProcess(false);
        try
        {
            for (int attempt = 0; attempt < 56; attempt++)
            {
                if (session.Snapshot.Simulation.Boundary == SimulationBoundary.AwaitingDecision)
                {
                    AnswerPendingDecision(session);
                    continue;
                }
                var trainee = session.Trainees.FirstOrDefault(record => record.OfficerId == candidateId);
                if (trainee is null) break;
                if (trainee.Stage == TraineeStage.Training && trainee.MentorId is null or -1)
                {
                    var mentor = session.MentorChoices(force).First();
                    session.ChooseMentor(candidateId, mentor.OfficerId, 0);
                }
                if (!trainee.PendingMenu.IsDefaultOrEmpty)
                    Check(session.ChooseTeachingProject(candidateId, trainee.PendingMenu[0]).Accepted,
                        "The trainee's offered teaching project was rejected.");
                var progress = session.AdvanceXun();
                if (progress.Events.OfType<TraineeGraduatedEvent>().FirstOrDefault(e => e.OfficerId == candidateId) is not { } graduate)
                    continue;
                var official = session.Snapshot.Officers.Single(person => person.Id == graduate.OfficerId);
                Check(official.IsServing && official.OwnerId == force && official.Relations is { } relations &&
                    relations.Any(relation => relation.Kind == OfficerRelationKind.Mentor),
                    "The graduate did not join the roster with a mentor relationship.");
                GD.Print($"TRAINEE_ADMITTED id={official.Id} xun={attempt + 1} tactics={string.Join(',', official.LearnedTactics)}");
                return;
            }
            throw new InvalidOperationException($"Trainee {candidateId} did not graduate in the acceptance campaign.");
        }
        finally { entry.SetProcess(true); }
    }

    private async Task VerifySharedPortraitsAndPriority(TraineeHudEntry entry, string directory)
    {
        Hud.Information.Open(San9.Application.Presentation.InformationCategory.Officers);
        await Frames(this, 6);
        await Capture(Path.Combine(directory, "portrait-officer-list.png"));
        Hud.Information.Back();
        await Frames(this, 4);

        var session = World.Session;
        var flow = Hud.GetChildren().OfType<SessionPresentationFlow>().Single();
        int speaker = session.Kinship(session.View.PlayerForceId!.Value).RulerId;
        entry.PreviewReturnSpeech(12);
        var dialogue = entry.Overlay.GetChildren().OfType<TraineeSpeechView>().Single();
        flow.OpenNarration([new(new("verification-recruitment", session.Snapshot.Clock, "久闻明公贤名，愿效犬马之劳。"),
            null, null) { IllustrationPersonId = speaker }], session.View);
        await Frames(this, 4);
        Check(!flow.HasNarration, "A normal report interrupted a training dialogue.");
        dialogue.QueueFree();
        await Frames(this, 12);
        Check(flow.HasNarration, "The queued report did not resume after the training dialogue.");
        await Capture(Path.Combine(directory, "portrait-system-report.png"));
        for (int step = 0; step < 6 && flow.HasNarration; step++)
        {
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Space, Pressed = true }, true);
            GetViewport().PushInput(new InputEventKey { Keycode = Key.Space }, true);
            await Frames(this, 3);
        }
        Check(!flow.HasNarration, "The normal report did not finish after input.");
        GD.Print("PERSONNEL_PRIORITY_OK and system report captured");
    }

    /// <summary>
    /// Picks the first mentor the session offers under the balanced policy, but only once the record has passed
    /// activation: <c>ChooseMentor</c> writes the mentor, policy and evaluation and never touches the countdown, and
    /// the activation pass skips records whose mentor is already chosen — so assigning one early strands the
    /// candidate in a stage that can neither train nor graduate.
    /// </summary>
    private void AssignFirstMentor(int force)
    {
        if (World.Session.Trainee(force) is not { Stage: San9.Core.Domain.TraineeStage.Training, MentorId: null } waiting)
        {
            GD.Print("TRAINEE_STATE waiting-for-activation: ③ shows the not-started form");
            return;
        }
        var mentors = World.Session.MentorChoices(force);
        if (mentors.IsEmpty) return;
        try
        {
            World.Session.ChooseMentor(waiting.OfficerId, mentors[0].OfficerId, 0);
            GD.Print("TRAINEE_STATE training: ③ shows the assigned mentor and the xun countdown");
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            GD.PushWarning($"Skipping the mentor assignment: {error.Message}");
        }
    }

    /// <summary>A new game starts its opening movie over the world, and a capture under it shows the movie, not the map.</summary>
    private async Task WaitForOpeningMovie()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (GetTree().Root.FindChild("OpeningMovie", recursive: true, owned: false) is not null)
        {
            if (watch.Elapsed.TotalSeconds > 120) throw new TimeoutException("The opening movie did not finish.");
            await Frames(this, 6);
        }
    }

    /// <summary>
    /// The entrance narration — 「开始战略之前，先确认我军现在的状况吧！」 — lands a beat after the movie ends and
    /// shares the overlay with the promotion pages, so a capture taken under it photographs 张宝 instead of the
    /// candidate. It is the same page the player clicks through, so it is cleared the same way: one Space per page.
    /// </summary>
    private async Task SettleEntrance()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Give it the beat it needs; a scenario without an entrance simply spends the wait.
        while (FindNarration() is null && watch.Elapsed.TotalSeconds < 2) await Frames(this, 2);
        while (FindNarration() is not null)
        {
            if (watch.Elapsed.TotalSeconds > 90) throw new TimeoutException("The entrance narration did not finish.");
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.Space, Pressed = true });
            Input.ParseInputEvent(new InputEventKey { Keycode = Key.Space, Pressed = false });
            await Frames(this, 3);
        }
    }

    /// <summary>C# pages carry no global class name, so the node is found by walking rather than by a type filter.</summary>
    private CommandNarration? FindNarration() => Find<CommandNarration>(GetTree().Root);

    private static T? Find<T>(Node node) where T : Node
    {
        if (node is T match) return match;
        foreach (var child in node.GetChildren())
            if (Find<T>(child) is { } found) return found;
        return null;
    }
}
