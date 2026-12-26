using Godot;
using San9.Application;
using San9.Application.Personnel;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using System.Collections.Immutable;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>
/// ⑥ The promotion entry on the strategy HUD and the queued training dialogues.
///
/// The entry is a live session feature, not an advertisement: it appears only while a candidate is actually in
/// training. Before activation and after graduation the HUD shows no 培养 button, because there is nothing to open.
/// </summary>
public partial class TraineeHudEntry : Node
{
    public GameSession Session { get; init; } = null!;
    /// <summary>The package catalog and the scenario's tactic names; kept apart so the merged view can be rebuilt.</summary>
    public TextCatalog Catalog { get; init; } = null!;
    public ImmutableArray<TacticCatalogDefinition> Tactics { get; init; } = [];
    /// <summary>
    /// The package's own battle presentation, already bound to the scenario's tactic ids. 战法习得 plays the
    /// tactic's original animation from here; a tactic absent from <c>Battle.Tactics</c> has no animation in the
    /// original and therefore gets no extra page — only the result conversation.
    /// </summary>
    public BattlePresentationDefinition? Battle { get; init; }
    public IReadOnlyDictionary<string, string> Sounds { get; init; } = new Dictionary<string, string>();
    public string ContentRoot { get; init; } = "";
    /// <summary>
    /// Copy for the pages, rebuilt when the candidate changes. A candidate is appended to the session's own
    /// definitions the moment it appears, so its <c>created.{id}.name</c> key only exists after that append; a
    /// catalog merged once at HUD construction would print the raw key for the rest of the session.
    /// </summary>
    public TextCatalog Texts { get; private set; } = null!;
    public TextureService Service { get; init; } = null!;
    public StrategyOverlayHost Overlay { get; init; } = null!;
    public StrategyHud Anchor { get; init; } = null!;
    private readonly List<InformationMenuButton> _pendingEntries = [];
    private Label _notice = null!;
    private TextureScope _ui = null!;
    /// <summary>At most one promotion page is on screen; reports and conversations queue behind it in operation order.</summary>
    private FixedPage? _page;
    private readonly System.Collections.Generic.Queue<TraineeDialogue> _dialogues = new();
    private readonly System.Collections.Generic.Queue<TraineeGraduationReport> _reports = new();
    /// <summary>
    /// Success-only original tactic animations. A cue is queued only when the package defines a presentation for
    /// that tactic; the result conversation is queued with it so nothing can slip between the two. Tactics the
    /// original leaves without an animation never enter this queue.
    /// </summary>
    private readonly System.Collections.Generic.Queue<TraineeTacticCue> _scenes = new();
    /// <summary>Previews freeze one frame so a screenshot cannot land halfway through the animation.</summary>
    private double? _freezeScene;

    /// <summary>
    /// One learned tactic plus the original presentation the package supplies for it. The name is carried because
    /// the left report panel must print the trainee — the original prints the attacking officer there.
    /// </summary>
    private sealed record TraineeTacticCue(TraineeDrill Drill, TacticPresentationDefinition Presentation,
        string OfficerNameKey);
    /// <summary>Set by 中段报告 (countdown 5): the line says 「已过一半」, and the page behind it is the standing.</summary>
    private readonly Queue<(int OfficerId, FollowUp Page)> _followUps = new();
    private readonly Queue<TraineeGraduationReport> _announcements = new();
    private enum FollowUp { Main, Mentor, Menu }
    private double _noticeRemaining;
    private SessionDefinitions? _textDefinitions;
    private long _revision = -1;
    private bool IsEnabled => Session.Snapshot.Simulation.TraineePromotionEnabled;

    /// <summary>True while a promotion speech (or its follow-up page) owns the screen; the turn HUD uses this to stay quiet.</summary>
    internal bool HasSpeechPresentation =>
        _page is not null || _dialogues.Count > 0 || _scenes.Count > 0 || _reports.Count > 0 ||
        _followUps.Count > 0 || _announcements.Count > 0;

    /// <summary>
    /// The merged catalog: built-in promotion copy under whatever the content package already carries, plus the
    /// scenario's tactic names. Tactic names are definition data rather than text slots, so they have to be folded
    /// in here — the pages print them through the same catalog and would otherwise hit a missing key.
    /// </summary>
    public static TextCatalog TextsFor(TextCatalog catalog, IEnumerable<TacticCatalogDefinition> tactics) =>
        TraineeTexts.Merge(catalog, tactics);

    /// <summary>
    /// The interface skin the promotion windows draw their frame and buttons from. One scope for the whole entry, so
    /// a page opened repeatedly never re-requests the same art; the scroll roles come along because the mentor list
    /// uses the native scrollbar.
    /// </summary>
    public override void _EnterTree()
    {
        _ui = Service.CreateScope();
        _ui.RequestPrefixes("information-", "scroll-track-", "scroll-thumb-",
            "button-scroll-", "trainee-ui-", "catalog-", "detail-tactic-", "deployment-edit", "environment-choice-");
        // ① and ④ are the original's 「02 旧木麻纸」 conversation reused as a modal, so the promotion reads as part of
        // the event system rather than as a second wooden box that happens to be nearby. The five board layers are
        // fixed; the speaker's bust is requested per conversation in ShowDialogue, because there are 836 of them and
        // a scope that asked for the whole family would carry every officer's shoulders around the map.
        _ui.Request(SpeechLayers);
        _ui.Request(["detail-portrait-frame"]);
    }

    public override void _Ready()
    {
        RefreshTexts();
        // StrategyHud initializes Turn in its own Ready callback after its children.
        // The first Process tick builds the entries once the HUD is ready.
        _notice = new Label
        {
            Position = new(16, 220), Size = new(440, 24), Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _notice.AddThemeColorOverride("font_outline_color", Colors.Black);
        _notice.AddThemeConstantOverride("outline_size", 6);
        Anchor.AddChild(_notice);
    }

    private bool? _pendingVisible;
    public override void _Process(double delta)
    {
        bool strategy = Anchor.Turn.IsStrategy;
        if (_pendingVisible != strategy)
        {
            _pendingVisible = strategy;
            foreach (var button in _pendingEntries) button.Visible = strategy;
        }
        if (_noticeRemaining > 0)
        {
            _noticeRemaining -= delta;
            if (_noticeRemaining <= 0) _notice.Hide();
        }
        if (_revision != Session.Snapshot.Revision)
        {
            _revision = Session.Snapshot.Revision;
            RefreshTexts();
            RefreshPendingEntries();
        }
    }

    internal bool PresentPriority()
    {
        PumpDialogue();
        return HasSpeechPresentation;
    }

    /// <summary>
    /// Drains the session's promotion outbox into queued dialogues. The events are the only record of 15..24 —
    /// those never touch <c>History</c>, so a snapshot diff cannot recover them.
    /// </summary>
    internal void CollectPriorityReports()
    {
        RefreshTexts();
        var reports = Session.TakeTraineeReports();
        if (reports.Count == 0) return;
        foreach (var resolved in reports)
        {
            int officerId = resolved switch
            {
                TraineeActivatedEvent e => e.OfficerId,
                TraineeEventResolvedEvent e => e.OfficerId,
                TraineeMidtermReportedEvent e => e.OfficerId,
                TraineeGraduatedEvent e => e.OfficerId,
                TraineeReturnedEvent e => e.OfficerId,
                TraineeMentorReassignedEvent e => e.OfficerId,
                TraineeLostEvent e => e.OfficerId,
                TraineeAbandonedEvent e => e.OfficerId,
                _ => -1
            };
            if (officerId < 0) continue;
            // 出师是「先看这一旬练成了什么，再看师徒告别，最后才交报告」。报告不能先入队，否则 PumpDialogue
            // 会在对白之前把它抽走，玩家看到的就是训练结果还没说、出师纸先拍在脸上。
            TraineeGraduationReport? report = null;
            if (resolved is TraineeGraduatedEvent graduated && Session.TraineeGraduation(graduated) is { } card)
                report = card;
            if (resolved is TraineeMidtermReportedEvent midterm)
            {
                _followUps.Enqueue((officerId, FollowUp.Main));
                PersonnelInputTrace.Log("midterm-queued", this,
                    $"officer={officerId} force={midterm.ForceId} date={midterm.Clock} followups={_followUps.Count}");
            }
            if (resolved is TraineeActivatedEvent) _followUps.Enqueue((officerId, FollowUp.Mentor));
            if (resolved is TraineeEventResolvedEvent { EventId: TraineeDialogues.TeachingMenuEvent })
                _followUps.Enqueue((officerId, FollowUp.Menu));
            if (TraineeDialogues.From(resolved, Names(officerId, resolved)) is { IsEmpty: false } dialogue)
                _dialogues.Enqueue(dialogue);
            if (report is not null) _reports.Enqueue(report);
        }
    }

    /// <summary>
    /// Who a page may name. A graduated candidate has no record left, so the name key comes straight from the
    /// session definitions (<c>created.{id}.name</c>), which survive the graduation.
    /// </summary>
    private TraineeSpeechNames Names(int officerId, DomainEvent? resolved = null)
    {
        // Events 6 / 8 replaced the mentor, so the page needs the man who was in charge when the event ran.
        int? previous = (resolved as TraineeEventResolvedEvent)?.PreviousMentorId;
        string? previousKey = previous is int id
            ? Session.View.Officers.FirstOrDefault(o => o.Id == id)?.NameKey
            : null;
        if (OverviewForOfficer(officerId) is { } overview)
        {
            string? mentorKey = overview.MentorNameKey
                ?? Session.View.Officers.FirstOrDefault(o => o.Id == overview.MentorId)?.NameKey
                ?? Session.Definitions.Officers.FirstOrDefault(p => p.Id == overview.MentorId)?.NameKey;
            string? mentorPortrait = overview.MentorId is int mentor && Service.Roles.TryGetValue(
                $"information-person-{mentor}", out var mentorAsset) ? mentorAsset.Id : null;
            var referrerId = overview.DiscovererId;
            var referrerKey = overview.DiscovererNameKey;
            if (resolved is TraineeActivatedEvent)
            {
                int? ruler = Session.Snapshot.Forces.FirstOrDefault(force => force.Id == overview.ForceId)?.LeaderId;
                if (referrerId is null || referrerId == ruler || referrerId == officerId)
                {
                    var retainer = Session.View.Officers.Where(person => person.OwnerId == overview.ForceId &&
                        person.Status <= OfficerStatus.Serving && person.Id != ruler && person.Id != officerId)
                        .OrderBy(person => person.Id).FirstOrDefault();
                    referrerId = retainer?.Id;
                    referrerKey = retainer?.NameKey;
                }
            }
            return new(officerId, overview.NameKey ?? $"created.{officerId}.name", overview.MentorId,
                mentorKey, referrerId, referrerKey,
                TraineeScreens.AptitudeOf(overview.Caps), previous, previousKey, overview.PortraitKey,
                mentorPortrait);
        }
        // 过旬那一帧 Overview() 可能暂时不可用。回退不能把导师和学生一起丢掉：现场就是这个分支让导师台词
        // 挂上了学生名牌，又因为学生没有随页的立绘键，框里只剩一团黑雾。身份从权威记录里取，不从视图猜。
        var record = Session.Snapshot.Simulation.Trainees.FirstOrDefault(t => t.OfficerId == officerId);
        int? recordedMentor = record?.MentorId ?? Session.Snapshot.Officers.FirstOrDefault(p => p.Id == officerId)
            ?.Relations?.Where(relation => relation.Kind == OfficerRelationKind.Mentor)
            .Select(relation => (int?)relation.OtherId).FirstOrDefault();
        string? recordedMentorKey = recordedMentor is int mentorId
            ? Session.View.Officers.FirstOrDefault(o => o.Id == mentorId)?.NameKey
              ?? Session.Definitions.Officers.FirstOrDefault(p => p.Id == mentorId)?.NameKey
            : null;
        var student = Session.Definitions.Officers.FirstOrDefault(p => p.Id == officerId);
        string? recordedMentorPortrait = recordedMentor is int mid && Service.Roles.TryGetValue(
            $"information-person-{mid}", out var asset) ? asset.Id : null;
        return new(officerId, student?.NameKey ?? $"created.{officerId}.name", recordedMentor, recordedMentorKey,
            PreviousMentorId: previous, PreviousMentorNameKey: previousKey,
            StudentPortraitKey: student?.PortraitKey, MentorPortraitKey: recordedMentorPortrait);
    }

    /// <summary>One page at a time: a xun can resolve two events, and stacking bubbles would bury both.</summary>
    private void PumpDialogue()
    {
        // A page removed from the overlay by anything other than its own close button (a scenario change, the capture
        // harness) must not hold the queue hostage.
        if (_page is not null && !GodotObject.IsInstanceValid(_page)) _page = null;
        if (_page is not null) return;
        // Somebody else's page is up — the xun's own narration, the force panel, a diplomacy scene. A promotion
        // dialogue is an aside, not an interruption, so it waits its turn instead of covering the result the player
        // pressed 「进行」 to read. Our own page returns above, so this can never deadlock the queue.
        if (Overlay.HasModal) return;
        // An original tactic animation is queued together with its own result dialogue, so the demonstration
        // always precedes 「完成了」. Failure queues no animation, and neither does a tactic the original leaves
        // without one — both go straight to the conversation.
        if (_scenes.Count > 0) { ShowTacticScene(_scenes.Dequeue()); return; }
        // 出师顺序：训练结果／战法演出 → 师徒对白 → 报告。报告永远最后一张纸，所以它排在所有对白之后。
        if (_dialogues.Count > 0) { ShowDialogue(_dialogues.Dequeue()); return; }
        if (_announcements.TryDequeue(out var announcement)) { AnnounceGraduate(announcement); return; }
        if (_reports.TryDequeue(out var report))
        {
            ShowReport(report);
            _announcements.Enqueue(report);
            return;
        }
        while (_followUps.TryDequeue(out var followUp))
        {
            if (OverviewForOfficer(followUp.OfficerId) is not { Stage: TraineeStage.Training } overview) continue;
            switch (followUp.Page)
            {
                case FollowUp.Mentor when overview.MentorId is null: ShowMentor(overview); return;
                case FollowUp.Menu when overview.HasOpenMenu: ShowDialog(overview); return;
                case FollowUp.Main:
                    PersonnelInputTrace.Log("midterm-open-profile", this,
                        $"officer={overview.OfficerId} force={overview.ForceId} followups={_followUps.Count}");
                    ShowMain(overview);
                    return;
            }
        }
    }

    private void RefreshPendingEntries()
    {
        foreach (var entry in _pendingEntries)
        {
            Anchor.RemoveChild(entry);
            entry.QueueFree();
        }
        _pendingEntries.Clear();
        var world = Session.Snapshot;
        var simulation = world.Simulation;
        var forces = simulation.Controls.Where(seat => seat.Kind == ControllerKind.Player)
            .Select(seat => seat.ForceId).ToHashSet();
        if (IsEnabled && (simulation.Trainees.Any(t => forces.Contains(t.ForceId)) ||
            world.Officers.Any(o => o.OwnerId is int owner && forces.Contains(owner) && simulation.PromotedOfficers.Contains(o.Id))))
        {
            var active = simulation.Trainees.Where(t => forces.Contains(t.ForceId)).ToArray();
            AddEntry(active.Any(t => !t.PendingMenu.IsEmpty) ? "培养待选择" : "小兵名册 · F4", OpenRoster);
        }
        if (!simulation.VirtualChildrenEnabled) return;
        foreach (var child in simulation.VirtualChildren.Where(child => !child.IsAdult && forces.Contains(child.ForceId))
            .OrderBy(child => child.ForceId != Session.View.PlayerForceId).ThenBy(child => child.BornXun).ThenBy(child => child.Id))
        {
            bool needsMentor = child.IsTraining && !KinshipTraining.HasAvailableMentor(child,
                world.Officers.FirstOrDefault(officer => officer.Id == child.MentorId));
            string? action = !child.Named ? "子嗣待取名" :
                child.PendingTeaching is not null ? "子嗣待选培养" :
                !child.PendingTacticChoices.IsDefaultOrEmpty ? "子嗣待选兵法" :
                needsMentor ? (child.MentorId is null ? "子嗣待拜师" : "子嗣待换导师") : null;
            if (action is null) continue;
            int id = child.Id;
            AddEntry(child.Named ? $"{child.Surname}{child.GivenName} · {action}" : $"{child.Surname}氏 · {action}",
                () => Anchor.GetNodeOrNull<KinshipHudEntry>("KinshipEntry")?.OpenPendingChild(id));
        }

        void AddEntry(string title, Action open)
        {
            var button = new InformationMenuButton
            {
                Textures = _ui, Title = title, Position = new(16, 152 + _pendingEntries.Count * 29),
                Size = new(192, 26), Visible = Anchor.Turn.IsStrategy
            };
            button.Pressed += open;
            Anchor.AddChild(button);
            Anchor.RegisterPersonnelEntry(button);
            _pendingEntries.Add(button);
        }
    }

    private TraineeOverview? OverviewForOfficer(int officerId)
    {
        var record = Session.Snapshot.Simulation.Trainees.FirstOrDefault(person => person.OfficerId == officerId);
        if (record is null || !Session.Snapshot.Simulation.Controls.Any(seat =>
            seat.ForceId == record.ForceId && seat.Kind == ControllerKind.Player)) return null;
        return Session.Trainee(record.ForceId);
    }

    private void AnnounceGraduate(TraineeGraduationReport report)
    {
        var force = Session.Snapshot.Forces.FirstOrDefault(item => item.Id == report.ForceId);
        if ((force?.AdviserId ?? force?.LeaderId) is not int speaker ||
            Session.View.Officers.FirstOrDefault(person => person.Id == speaker) is not { } adviser) return;
        string name = report.NameKey is { } key ? TraineeCopy.Of(Texts, key) : $"#{report.OfficerId}";
        string location = report.SettlementNameKey is { } place ? TraineeCopy.Of(Texts, place) : $"据点 {report.SettlementId}";
        ShowDialogue(new($"trainee-admitted-{report.OfficerId}", [
            new(speaker, adviser.NameKey, "") { BodyOverride = $"{name}已加入我军，现归属{location}，听候调遣。" }
        ]));
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F4 }) return;
        GetViewport().SetInputAsHandled();
        OpenRoster();
    }

    public override void _ExitTree() => _ui.Dispose();

    /// <summary>Refresh the text projection when session identities are created, replaced or admitted.</summary>
    private void RefreshTexts()
    {
        var definitions = Session.Definitions;
        if (ReferenceEquals(_textDefinitions, definitions)) return;
        _textDefinitions = definitions;
        var merged = TextsFor(Catalog, Tactics);
        Texts = definitions.Officers.IsEmpty ? merged : definitions.AddText(merged);
    }

    private TraineeOverview? Overview()
    {
        if (Session.View.PlayerForceId is not int force) return null;
        try { return Session.Trainee(force); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Opens the page that matches the candidate's stage; event 25 takes priority over the training page.</summary>
    private AcceptDialog? _roster;
    private void OpenRoster()
    {
        if (!IsEnabled || !Anchor.Turn.IsStrategy || Overlay.HasModal || _page is not null || _roster is not null) return;
        var world = Session.Snapshot;
        var forces = world.Simulation.Controls.Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).ToHashSet();
        var dialog = _roster = new AcceptDialog { Title = "小兵名册 · 培养中与在任毕业生", OkButtonText = "返回", Exclusive = true,
            Theme = GameDialogTheme.Create(this) };
        var scroll = new ScrollContainer { CustomMinimumSize = new(700, 380) };
        var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        dialog.AddChild(scroll); scroll.AddChild(rows);
        string MentorName(int? mentorId)
        {
            if (mentorId is not int id || id < 0) return "无";
            var key = Session.View.Officers.FirstOrDefault(o => o.Id == id)?.NameKey
                ?? Session.Definitions.Officers.FirstOrDefault(p => p.Id == id)?.NameKey;
            if (key is not null) return TraineeCopy.Of(Texts, key);
            return Session.Definitions.Officers.FirstOrDefault(p => p.Id == id)?.Name
                ?? Session.View.World.Officers.FirstOrDefault(o => o.Id == id)?.Surname ?? "无";
        }
        foreach (var record in world.Simulation.Trainees.Where(t => forces.Contains(t.ForceId)))
        {
            int id = record.OfficerId;
            var overview = Session.Trainee(record.ForceId)!;
            string status = record.Stage == TraineeStage.WaitingForActivation ? "待提拔" :
                record.Stage == TraineeStage.Completed ? "待入仕" : overview.IsPaused ? "暂离" :
                overview.HasOpenMenu ? "待选兵法" : record.MentorId is null or -1 ? "待拜师" : "培养中";
            var name = Session.Definitions.Officers.FirstOrDefault(p => p.Id == id)?.Name ?? "待补全";
            var mentor = overview.MentorNameKey is { } key ? TraineeCopy.Of(Texts, key) : "无";
            var row = new Button { Text = $"{name}　{status}　剩余 {record.Countdown}/{record.TrainingDuration} 旬　导师：{mentor}",
                Disabled = record.Stage != TraineeStage.Training, CustomMinimumSize = new(0, 42) };
            row.Pressed += () => { dialog.Hide(); if (OverviewForOfficer(id) is { } current) Open(current); };
            rows.AddChild(row);
        }
        foreach (var officer in world.Officers.Where(o => o.IsServing && o.OwnerId is int owner && forces.Contains(owner) &&
            world.Simulation.PromotedOfficers.Contains(o.Id)))
        {
            var person = Session.Definitions.Officers.FirstOrDefault(p => p.Id == officer.Id);
            int? mentorId = officer.Relations?.Where(relation => relation.Kind == OfficerRelationKind.Mentor)
                .Select(relation => (int?)relation.OtherId).FirstOrDefault();
            var row = new Button
            {
                Text = $"{person?.Name ?? $"#{officer.Id}"}　已出师　忠诚 {officer.Loyalty}　导师：{MentorName(mentorId)}",
                TooltipText = person?.Biography ?? "", CustomMinimumSize = new(0, 38),
                MouseDefaultCursorShape = Control.CursorShape.PointingHand
            };
            row.Pressed += () =>
            {
                dialog.Hide();
                Anchor.Information.OpenContext(new MapContextEntry("武将",
                    new InformationLink("武将", InformationCategory.Officers), officer.Id));
            };
            rows.AddChild(row);
        }
        if (rows.GetChildCount() == 0) rows.AddChild(new Label { Text = "暂无培养记录" });
        dialog.VisibilityChanged += () => { if (!dialog.Visible) { _roster = null; dialog.QueueFree(); } };
        AddChild(dialog); dialog.PopupCentered(new(760, 480));
    }

    private void EditProfile(TraineeOverview overview)
    {
        var person = Session.Definitions.Officers.FirstOrDefault(p => p.Id == overview.OfficerId);
        if (person is null || _page is null) return;
        var dialog = new ConfirmationDialog { Title = "提拔 · 姓名、立绘与培养期", OkButtonText = "保存", CancelButtonText = "取消",
            DialogHideOnOk = false, Exclusive = true, Theme = GameDialogTheme.Create(this) };
        var scroll = new ScrollContainer { CustomMinimumSize = new(580, 430), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        dialog.AddChild(scroll);
        var body = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 8); scroll.AddChild(body);
        string selectedPortrait = person.PortraitKey ?? $"portrait/{TraineeGeneration.FirstCandidatePortrait}";
        string PortraitText(string key) => TraineePortrait.IdOf(key) is var id and >= 0
            ? $"编号 {id}（{(id - TraineeGeneration.FirstCandidatePortrait >= 35 ? "女" : "男")}立绘）" : "未设置";
        var portraitRow = new HBoxContainer(); portraitRow.AddThemeConstantOverride("separation", 14);
        body.AddChild(portraitRow);
        Control preview = OfficerPortraitPicker.Preview(Service, selectedPortrait, new(126, 170),
            San9.Content.Images.PortraitView.Full);
        portraitRow.AddChild(preview);
        var portraitColumn = new VBoxContainer(); portraitRow.AddChild(portraitColumn);
        var portraitLabel = new Label { Text = $"候选立绘：{PortraitText(selectedPortrait)}" };
        var pickPortrait = new Button { Text = "选择立绘" };
        pickPortrait.Pressed += () => OfficerPortraitPicker.Show(dialog, Service, selectedPortrait, key =>
        {
            selectedPortrait = key;
            portraitLabel.Text = $"候选立绘：{PortraitText(selectedPortrait)}";
            var next = OfficerPortraitPicker.Preview(Service, selectedPortrait, new(126, 170),
                San9.Content.Images.PortraitView.Full);
            portraitRow.AddChild(next); portraitRow.MoveChild(next, 0);
            preview.QueueFree(); preview = next;
        }, portraitFilter: portrait => portrait.Id >= TraineeGeneration.FirstCandidatePortrait &&
            portrait.Id < TraineeGeneration.FirstCandidatePortrait + TraineeGeneration.CandidatePortraitCount);
        portraitColumn.AddChild(portraitLabel); portraitColumn.AddChild(pickPortrait);
        portraitColumn.AddChild(new Label { Text = "50 个小兵立绘均可选（786–810 偏武将 / 811–820 偏军师 / 821–835 女）\n选择后仅更换立绘，不改变候选性别", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        body.AddChild(new Label { Text = "姓、名分别为一至两个汉字" });
        var surname = new LineEdit { Text = person.Surname, PlaceholderText = "姓", MaxLength = 2 };
        var given = new LineEdit { Text = person.GivenName, PlaceholderText = "名", MaxLength = 2 };
        body.AddChild(surname); body.AddChild(given);
        body.AddChild(new Label { Text = "培养总旬数（已过旬数不重置）" });
        var duration = new SpinBox { MinValue = 1, MaxValue = 99, Value = overview.TrainingDuration, Rounded = true };
        body.AddChild(duration);
        var error = new Label(); body.AddChild(error);
        dialog.Confirmed += () =>
        {
            duration.Apply();
            int portraitId = TraineePortrait.IdOf(selectedPortrait);
            var result = Session.Apply(Session.Request(new TraineeProfileOperation(person.Id, surname.Text.Trim(),
                given.Text.Trim(), (int)duration.Value, portraitId >= 0 ? portraitId : null)));
            if (result.Disposition != SessionDisposition.Accepted)
            { error.Text = "请检查姓名、重名、立绘及培养总旬数（须大于已过旬数）。"; return; }
            RefreshTexts();
            dialog.Hide();
            _followUps.Enqueue((person.Id, FollowUp.Mentor));
            _page?.QueueFree(); _page = null;
        };
        dialog.Canceled += dialog.QueueFree;
        _page.AddChild(dialog); dialog.PopupCentered(new(640, 600));
    }

    internal void Open()
    {
        if (Overview() is { } overview) Open(overview);
    }

    private void Open(TraineeOverview overview)
    {
        if (!IsEnabled || !Anchor.Turn.IsStrategy || Overlay.HasModal || _page is not null) return;
        if (overview.HasOpenMenu) { ShowDialog(overview); return; }
        if (overview.Stage == TraineeStage.Training && overview.MentorId is null or -1) { ShowMentor(overview); return; }
        ShowMain(overview);
    }

    /// <summary>
    /// Debug previews. They open the real views with the real records, so a layout check never needs a lucky xun;
    /// the report and the dialog fall back to a drawn sample only when the live candidate cannot supply one.
    /// </summary>
    internal void PreviewMentorScreen()
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        ShowMentor(overview);
    }

    internal void PreviewMainScreen()
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        ShowMain(overview);
    }

    /// <summary>
    /// ③ with a mentor in place. A candidate that has not passed activation can only ever show the 「未定」 form, so
    /// the countdown bar and the 已过一半 tick would never be reviewable; this fills the mentor, the countdown and the
    /// two flags as display data only. Nothing is written, so the record is not stranded in a stage that can neither
    /// train nor graduate.
    /// </summary>
    internal void PreviewTrainingInProgress()
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        var mentors = Session.MentorChoices(overview.ForceId).FirstOrDefault();
        var display = overview with
        {
            Countdown = 5, IsExtended = mentors is not null, Injury = mentors is not null ? 1 : 0,
            MentorId = mentors?.OfficerId ?? overview.MentorId,
            MentorNameKey = mentors?.NameKey ?? overview.MentorNameKey
        };
        GD.Print("TRAINEE_PREVIEW synthetic mentor: ③ 的倒计时条与状态行只作版式核对，不写回记录");
        Overlay.AddPriorityWorkflow(new TraineeMainView
        {
            Texts = Texts, Service = Service, Textures = _ui, TacticRows = BuildTacticGrid(),
            Screen = TraineeScreens.MainScreen(display, display.MentorId ?? -1, display.MentorNameKey,
                Session.TraineeTacticCategories())
        });
    }

    internal void PreviewEventDialog(Action<int>? onPreviewChosen = null)
    {
        var overview = Overview();
        if (onPreviewChosen is null && overview is { PendingMenu.IsEmpty: false }) { ShowDialog(overview); return; }
        ImmutableArray<TraineeProjectChoice> choices =
        [
            .. new[] { 0, 7, 12, ActingProject }.Select(p =>
                new TraineeProjectChoice(p, TraineeTextKeys.Project(p), TraineeTextKeys.ProjectHint(p),
                    p == ActingProject))
        ];
        Overlay.AddPriorityWorkflow(new TraineeEventDialogView
        {
            Texts = Texts, Service = Service, Textures = _ui,
            Screen = new TraineeEventDialog(25, TraineeTextKeys.EventTitle(25), choices),
            TacticRows = BuildTacticGrid(), LearnedTactics = overview?.LearnedTactics ?? [],
            PortraitKey = overview?.PortraitKey, OfficerId = overview?.OfficerId ?? -1,
            OfficerNameKey = overview?.NameKey,
            Chosen = onPreviewChosen ?? (_ => { })
        });
    }

    /// <summary>
    /// ⑤ 教学结算：成功（含师傅同学）与失败两条路径。这里只造结算结果，不写会话；随后走的是玩家选项目时
    /// 同一段装配与同一个播放队列，所以「有演出先播原版、无演出只播对白」的顺序能在实拍里逐页核对。
    /// </summary>
    internal void PreviewTeaching(bool success, bool mentorLearned, int? tacticId = null, double? freezeAt = null)
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        int tactic = tacticId ?? (overview.LearnedTactics.Length > 0 ? overview.LearnedTactics[0]
            : Tactics.FirstOrDefault()?.Id ?? 0);
        ImmutableArray<int> learned = success ? [tactic] : [];
        IReadOnlyList<DomainEvent> events = success
            ? [new TraineeTacticLearnedEvent(Session.Snapshot.Clock, overview.ForceId, overview.OfficerId,
                tactic, new OfficerAbilities(), 0, mentorLearned)]
            : [];
        var outcome = new TraineeTeachingOutcome(true, 0, learned, events);
        EnqueueTeaching(outcome, overview, PreviewNames(overview.OfficerId), freezeAt);
        GD.Print($"TRAINEE_PREVIEW teaching: {(success ? "成功" : "失败")}，师傅同学={mentorLearned}，战法={tactic}；只做呈现核对，不写回记录");
    }

    /// <summary>
    /// The single assembly point for 教学结算, used by both the live option callback and the capture previews:
    /// 原版有演出才播演出，之后接结果对白；原版没演出或判定失败时，队列里只有对白。
    /// </summary>
    private void EnqueueTeaching(TraineeTeachingOutcome outcome, TraineeOverview overview, TraineeSpeechNames names,
        double? freezeAt = null)
    {
        if (TraineeScreens.TeachingDrill(outcome, overview.OfficerId, overview.PortraitKey,
                Session.TraineeTacticCategories()) is { } drill &&
            Battle?.Tactics.GetValueOrDefault(drill.TacticId) is { } presentation)
        {
            _freezeScene = freezeAt;
            _scenes.Enqueue(new(drill, presentation, names.StudentNameKey));
        }
        if (TraineeDialogues.Teaching(outcome, names) is { } teaching) _dialogues.Enqueue(teaching);
    }

    /// <summary>① 提拔对白的三页，用真实记录与真实语音框；仅供版式核对。</summary>
    internal void PreviewActivationSpeech()
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        var activation = new TraineeActivatedEvent(Session.Snapshot.Clock, overview.ForceId, overview.OfficerId);
        ShowDialogue(TraineeDialogues.Activation(overview.OfficerId, Names(overview.OfficerId, activation)));
    }

    /// <summary>④ 某条事件的对白。事件 id 直接决定说话人与正文，所以验一条就等于验了整张表。</summary>
    internal void PreviewEventSpeech(int eventId)
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        ShowDialogue(TraineeDialogues.Event(overview.OfficerId, eventId, PreviewNames(overview.OfficerId)));
    }

    /// <summary>
    /// 6 / 8 的两页版式。实景里这两条只有真的换过人才成立，而且要求旧人与新人不同；这里拿两名真实武将拼出同一
    /// 段对白，只为核对「走的人说一句，接手的人说一句」的翻页——不写回记录。
    /// </summary>
    internal void PreviewMentorChangeSpeech(int eventId)
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        var incoming = Session.MentorChoices(overview.ForceId)
            .FirstOrDefault(m => m.OfficerId != overview.DiscovererId);
        if (incoming is null || overview.DiscovererId is not int previous)
        {
            Show("本势力没有第二位可当导师的人物。", 5);
            return;
        }
        GD.Print("TRAINEE_PREVIEW mentor change: 旧人=发现者，新人=导师列表首位，仅版式核对");
        ShowDialogue(TraineeDialogues.Event(overview.OfficerId, eventId, new TraineeSpeechNames(
            overview.OfficerId, overview.NameKey ?? $"created.{overview.OfficerId}.name",
            incoming.OfficerId, incoming.NameKey, previous, overview.DiscovererNameKey,
            TraineeScreens.AptitudeOf(overview.Caps), previous, overview.DiscovererNameKey, overview.PortraitKey)));
    }

    /// <summary>
    /// 归来与失踪只在过旬时出现，抓图跑不出来。这里照实景造同一个事件，再交给 <c>TraineeDialogues.From</c>——
    /// 走的是会话队列用的那条分支，所以归来按理由换句（9/11/12 各一句）也能逐条核对。
    /// </summary>
    internal void PreviewReturnSpeech(int reason)
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        ShowResolved(new TraineeReturnedEvent(Session.Snapshot.Clock, overview.ForceId, overview.OfficerId, reason),
            overview.OfficerId);
    }

    internal void PreviewLostSpeech()
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        ShowResolved(new TraineeLostEvent(Session.Snapshot.Clock, overview.ForceId, overview.OfficerId, 0),
            overview.OfficerId);
    }

    private void ShowResolved(DomainEvent resolved, int officerId)
    {
        if (TraineeDialogues.From(resolved, PreviewNames(officerId)) is { } dialogue) ShowDialogue(dialogue);
    }

    /// <summary>
    /// Preview names only: a fresh candidate has no mentor yet, so a mentor-voiced preview would fall back to the
    /// student and every bubble would show the same face. The discoverer stands in — a real officer with a real
    /// portrait, and in play he is often the one who takes the student anyway.
    /// </summary>
    private TraineeSpeechNames PreviewNames(int officerId)
    {
        var names = Names(officerId);
        return names.MentorNameKey is null && names.DiscovererId is int discoverer
            ? names with
            {
                MentorId = discoverer, MentorNameKey = names.DiscovererNameKey,
                MentorPortraitKey = Service.Roles.TryGetValue($"information-person-{discoverer}", out var asset)
                    ? asset.Id : null
            }
            : names;
    }

    /// <summary>
    /// Advances whatever is on screen. The capture harness uses it to photograph the second page, and to step past
    /// an original tactic animation into the result conversation without waiting for its timer.
    /// </summary>
    internal void AdvanceSpeech()
    {
        if (_page is TraineeTacticSceneView scene) { scene.Finish(); return; }
        (_page as TraineeSpeechView)?.Advance();
    }

    private void ShowDialogue(TraineeDialogue dialogue)
    {
        // Request only who actually speaks, resolved through each officer's portrait id: the bust family is indexed by
        // portrait, not by officer, so the officer's own id would both miss him and bind a stranger.
        _ui.Request(dialogue.Pages
            .Select(page => TraineeSpeechView.BustRole(Service, page.SpeakerId, page.PortraitKey))
            .OfType<string>().Distinct());
        var view = new TraineeSpeechView
        {
            Texts = Texts, Textures = _ui, Service = Service, Dialogue = dialogue,
            DialogueStyle = Anchor.ReadSettings().DialogueStyle, View = Session.View,
            Closed = () => _page = null
        };
        _page = view;
        Overlay.AddPriorityWorkflow(view);
    }

    /// <summary>⑤ 出师：the report card the operation itself produced, not a sample drawn from the live record.</summary>
    private void ShowReport(TraineeGraduationReport report)
    {
        var view = new TraineeReportView
        {
            Texts = Texts, Service = Service, Textures = _ui, Report = report, TacticRows = BuildTacticGrid(),
            Closed = () => _page = null
        };
        _page = view;
        Overlay.AddPriorityWorkflow(view);
    }

    /// <summary>
    /// 战法习得：只播内容包里那一条战法自己的原版战斗演出——前奏、地图光效、武斗镜头与声音，
    /// 一帧不多、一帧不少；「师傅也学会了」只是叠在底部的一行会话文字，不进演出。
    /// </summary>
    internal TraineeTacticSceneView? CreateTeachingScene(TraineeDrill drill, TextCatalog texts, string nameKey,
        Action closed, double? freezeAt = null)
    {
        if (Battle is not { } battle || battle.Tactics.GetValueOrDefault(drill.TacticId) is not { } presentation)
            return null;
        return new TraineeTacticSceneView
        {
            Texts = texts, Service = Service, Battle = battle, Sounds = Sounds, ContentRoot = ContentRoot,
            Drill = drill, Presentation = presentation, OfficerNameKey = nameKey, FreezeAt = freezeAt, Closed = closed
        };
    }

    private void ShowTacticScene(TraineeTacticCue cue)
    {
        var view = CreateTeachingScene(cue.Drill, Texts, cue.OfficerNameKey, () => _page = null, _freezeScene)!;
        _freezeScene = null;
        _page = view;
        Overlay.AddPriorityWorkflow(view);
    }

    private static readonly string[] SpeechLayers =
        ["trainee-ui-dialogue-paper", "trainee-ui-dialogue-fog", "trainee-ui-dialogue-wood-frame",
         "trainee-ui-dialogue-name", "trainee-ui-dialogue-cloud", "trainee-ui-dialogue-next"];

    internal void PreviewGraduationReport() => PreviewGraduationReport(false);

    internal void PreviewGraduationReport(bool allMasteryCategories)
    {
        if (Overview() is not { } overview) { Show(TraineeCopy.Of(Texts, TraineeTextKeys.TabEmpty), 5); return; }
        var initial = overview.Initial;
        var summary = new TraineeGraduationSummary(overview.Policy, initial,
            initial.War + initial.Intelligence + initial.Politics + initial.Leadership, overview.Base,
            overview.MasteredCategories.Length, overview.LearnedTactics.Length, overview.History);
        var graduated = new TraineeGraduatedEvent(Session.Snapshot.Clock, overview.ForceId, overview.OfficerId, 0, 80, summary);
        Overlay.AddPriorityWorkflow(new TraineeReportView
        {
            Texts = Texts, Service = Service, Textures = _ui, TacticRows = BuildTacticGrid(),
            Report = TraineeScreens.GraduationReport(graduated, null, overview.NameKey, overview.PortraitKey, null,
                Session.TraineeTacticCategories(),
                allMasteryCategories ? [.. Enumerable.Range(0, OfficerCatalog.TacticCategories.Count)] : overview.MasteredCategories,
                overview.LearnedTactics)
        });
    }

    private const int ActingProject = TraineeRecord.MaximumProject;

    private void ShowMentor(TraineeOverview overview)
    {
        var window = new TraineeMentorView
        {
            EditProfile = () => EditProfile(overview),
            Texts = Texts, Service = Service, Textures = _ui, Screen = MentorScreen(overview),
            TacticRows = BuildTacticGrid(),
            Closed = () => _page = null,
            Chosen = (mentorId, policy) => Decide(() =>
            {
                Session.ChooseMentor(overview.OfficerId, mentorId, policy);
                // 决策本身只写状态、不发事件，所以成功反馈必须在这里显式补一页师徒对白，玩家才知道配师成了。
                var names = Names(overview.OfficerId);
                _dialogues.Enqueue(new TraineeDialogue($"mentor-chosen-{overview.OfficerId}", [
                    names.MentorPage(TraineeDialogues.MentorAcceptedBodyKey),
                    names.StudentPage(TraineeDialogues.StudentAcceptedBodyKey)
                ]));
                return $"已指定指导武将，方针「{TraineeCopy.Of(Texts, TraineeTextKeys.Policy(policy))}」。";
            })
        };
        _page = window;
        Overlay.AddPriorityWorkflow(window);
    }

    private void ShowMain(TraineeOverview overview)
    {
        var mentorName = overview.MentorNameKey;
        var screen = TraineeScreens.MainScreen(overview, overview.MentorId ?? -1, mentorName,
            Session.TraineeTacticCategories());
        var window = new TraineeMainView { Texts = Texts, Service = Service, Textures = _ui, Screen = screen,
            TacticRows = BuildTacticGrid(),
            Closed = () => _page = null };
        _page = window;
        Overlay.AddPriorityWorkflow(window);
    }

    private void ShowDialog(TraineeOverview overview)
    {
        var dialog = TraineeScreens.TeachingDialog(overview);
        var window = new TraineeEventDialogView
        {
            Texts = Texts, Service = Service, Textures = _ui, Screen = dialog,
            TacticRows = BuildTacticGrid(), LearnedTactics = overview.LearnedTactics,
            PortraitKey = overview.PortraitKey, OfficerId = overview.OfficerId, OfficerNameKey = overview.NameKey,
            Closed = () => _page = null,
            TryChoose = project =>
            {
                if (!Session.CanEditWorld) { Show("请等当前操作完成后再选择。", 5); return false; }
                var outcome = Session.ChooseTeachingProject(overview.OfficerId, project);
                if (!outcome.Accepted) { Show("该项目未获接受，请重新选择。", 5); return false; }
                EnqueueTeaching(outcome, overview, Names(overview.OfficerId));
                Show($"已选择「{TraineeCopy.Of(Texts, TraineeTextKeys.Project(project))}」，习得 {outcome.Learned.Length} 项兵法。", 5);
                return true;
            }
        };
        _page = window;
        Overlay.AddPriorityWorkflow(window);
    }

    internal void PreviewTacticPerformance(int tacticId, double? freezeAt = null) =>
        PreviewTeaching(true, false, tacticId, freezeAt);

    private TraineeMentorScreen MentorScreen(TraineeOverview overview) =>
        TraineeScreens.MentorScreen(overview, Session.Snapshot.Clock.Year, Session.MentorChoices(overview.ForceId),
            TraineeScreens.InitialTactics(overview.LearnedTactics)) with
        {
            RulerAffinity = Session.Snapshot.Officers.FirstOrDefault(officer => officer.Id ==
                Session.Snapshot.Forces.FirstOrDefault(force => force.Id == overview.ForceId)?.LeaderId)?.Affinity ?? 0
        };

    /// <summary>
    /// 已学兵法那张表：直接读武将详情「兵法」页的同一份目录（<see cref="OfficerCatalog.Pages"/>），
    /// 类目名、战法名与顺序都一致，不在这里另造第二张战法表。战法 id 从列 id 的 <c>tactic.{id}</c> 里取。
    /// </summary>
    private ImmutableArray<TacticGridRow> BuildTacticGrid() => TraineeWindow.SharedTacticRows(Session.View, Texts);

    /// <summary>Runs one session decision and reports it in the notice line; a refusal is shown, never swallowed.</summary>
    private void Decide(Func<string> action)
    {
        try { Show(action(), 6); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        { Show(error.Message, 8); }
    }

    private void Show(string text, double seconds)
    {
        if (_notice is null) return;
        _notice.Text = text;
        _notice.Show();
        _noticeRemaining = seconds;
    }
}
