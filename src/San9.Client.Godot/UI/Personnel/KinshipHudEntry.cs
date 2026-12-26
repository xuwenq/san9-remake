using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Core.Simulation;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>Owns the city menu's kinship pages and the session's family notifications.</summary>
public partial class KinshipHudEntry : Node
{
    public GameSession Session { get; init; } = null!;
    public StrategyHud Anchor { get; init; } = null!;
    public StrategyOverlayHost Overlay { get; init; } = null!;
    public TextCatalog Catalog { get; init; } = null!;
    public TextureService Service { get; init; } = null!;

    private TextureScope _ui = null!;
    private FixedPage? _page;
    private PageKind _pageKind = PageKind.Main;
    private int _childId = -1;
    private int? _pageForceId;
    private long _observedPublication;
    private readonly Queue<DomainEvent> _familyNotices = [];
    private int _changingPage;
    internal bool OwnsPresentation => _changingPage > 0 || _page is not null;
    private bool HasPriority => OwnsPresentation || _familyNotices.Count > 0;

    private enum PageKind { Main, Sworn, Marriage, Children, Child, Settings, Name, Teaching }

    public override void _EnterTree()
    {
        _ui = Service.CreateScope();
        _ui.Request(KinshipPortraitPage.ArtRoles);
        _ui.RequestPrefixes("information-", "scroll-track-", "scroll-thumb-", "button-scroll-",
            "trainee-ui-", "kinship-ui-", "detail-tactic-", "catalog-", "catalog-scroll-", "narration-02-", "save-load-", "environment-", "deployment-", "dialog-", "message-");
    }

    internal void CollectPriorityReports()
    {
        if (_observedPublication != Anchor.Turn.CommittedPublication)
        {
            _observedPublication = Anchor.Turn.CommittedPublication;
            if (Anchor.Turn.LastResult is { } result) CollectNotices(result.Events);
        }
    }

    internal void CollectNotices(IEnumerable<DomainEvent> facts)
    {
        foreach (var fact in facts)
            if (NoticeForce(fact) is int owner && IsPlayerForce(owner)) _familyNotices.Enqueue(fact);
    }

    private static int? NoticeForce(DomainEvent notice) => notice switch
    {
        PregnancyStartedEvent pregnancy => pregnancy.ForceId,
        ChildBornEvent birth => birth.ForceId,
        ChildAdultEvent adult => adult.ForceId,
        ChildTrainingEvent training => training.ForceId,
        ChildTeachingRequestedEvent teaching => teaching.ForceId,
        ChildTeachingChosenEvent result => result.ForceId,
        ChildMidtermEvent midterm => midterm.ForceId,
        _ => null
    };

    private bool IsPlayerForce(int force) => Session.Snapshot.Simulation.Controls.Any(seat =>
        seat.ForceId == force && seat.Kind == ControllerKind.Player);

    internal bool PresentPriority()
    {
        if (_page is null && _changingPage == 0 && !Overlay.HasModal && _familyNotices.TryDequeue(out var notice))
        {
            if (NoticeForce(notice) is not int owner || !IsPlayerForce(owner) ||
                !Session.Snapshot.Forces.Any(force => force.Id == owner && !force.IsEliminated && force.LeaderId is not null))
                return HasPriority;
            var overview = Session.Kinship(owner);
            _pageForceId = owner;
            if (notice is PregnancyStartedEvent pregnancy)
            {
                var mother = overview.Pregnancies.FirstOrDefault(p => p.Id == pregnancy.PregnancyId);
                if (mother is not null)
                {
                    string name = mother.MotherNameKey is { } key ? TraineeCopy.Of(TextsFor(Catalog), key) : mother.MotherName;
                    PresentCeremony(overview, "kinship-ui-event_pregnancy", "报喜", "",
                        $"{name}有喜\n医者来报，夫人已有身孕。府中上下相告，盼母子平安。", null);
                }
            }
            else if (notice is ChildBornEvent birth && overview.Children.FirstOrDefault(child => child.Id == birth.ChildId) is { Named: false } newborn)
            {
                _childId = newborn.Id;
                PresentCeremony(overview, "kinship-ui-event_birth", "出生报喜", "",
                    BirthCeremonyCopy(newborn, TextsFor(Catalog)), PageKind.Name);
            }
            else if (notice is ChildAdultEvent adult && overview.Children.FirstOrDefault(child => child.Id == adult.ChildId) is { IsAdult: true } child)
            {
                _childId = child.Id;
                PresentCeremony(overview, "kinship-ui-event_adult", "元服", "",
                    $"{child.Name}\n今日行冠礼，志业自此始。礼毕入仕，听候调遣。", null,
                    after: () => AnnounceAdult(overview, adult.OfficerId));
            }
            else if (notice is ChildTeachingRequestedEvent teaching && overview.Children.Any(child =>
                child.Id == teaching.ChildId && child.PendingTeaching?.Step == teaching.Step) && overview.ChildrenEnabled)
            {
                _childId = teaching.ChildId;
                Show(PageKind.Teaching);
            }
            else if (notice is ChildTeachingChosenEvent learned &&
                overview.Children.FirstOrDefault(child => child.Id == learned.ChildId) is { } student)
            {
                var (names, texts) = ChildSpeech(student, student.MentorId);
                var outcome = new TraineeTeachingOutcome(true, learned.Project,
                    [.. learned.Learned.Select(item => item.TacticId)], learned.Learned);
                var dialogue = TraineeDialogues.Teaching(outcome, names);
                if (dialogue is not null)
                {
                    void Speak() => PresentSpeech(dialogue, texts, null);
                    var drill = TraineeScreens.TeachingDrill(outcome, student.Id, student.PortraitKey,
                        Session.TraineeTacticCategories());
                    var trainingUi = Anchor.GetNodeOrNull<TraineeHudEntry>("TraineeEntry");
                    if (drill is not null && trainingUi?.CreateTeachingScene(drill, texts, names.StudentNameKey, ClearPage) is { } scene)
                        PresentFamilyPage(scene, Speak);
                    else Speak();
                }
            }
            else if (notice is ChildMidtermEvent report &&
                overview.Children.FirstOrDefault(child => child.Id == report.ChildId) is { IsAdult: false } reviewed)
            {
                _childId = reviewed.Id;
                var (names, texts) = ChildSpeech(reviewed, reviewed.MentorId);
                var dialogue = TraineeDialogues.From(
                    new TraineeMidtermReportedEvent(report.Clock, report.ForceId, report.ChildId), names);
                if (dialogue is not null) PresentSpeech(dialogue, texts, () => Refresh(PageKind.Child));
            }
            else if (notice is ChildTrainingEvent training &&
                overview.Children.FirstOrDefault(child => child.Id == training.ChildId) is { } pupil)
            {
                _childId = pupil.Id;
                var (names, texts) = ChildSpeech(pupil, training.MentorId, training.PreviousMentorId);
                PresentSpeech(TraineeDialogues.Event(pupil.Id, training.EventId, names), texts, null);
            }
        }
        return HasPriority;
    }

    private (TraineeSpeechNames Names, TextCatalog Texts) ChildSpeech(KinshipChildView pupil, int? mentor,
        int? previousMentor = null)
    {
        var tactics = Anchor.GetNodeOrNull<TraineeHudEntry>("TraineeEntry")?.Tactics ?? [];
        var texts = TextsFor(TraineeTexts.Merge(Catalog, tactics));
        string studentKey = $"kinship.{pupil.Id}.name";
        var entries = new Dictionary<string, string>(texts.Entries, StringComparer.Ordinal) { [studentKey] = pupil.Name };
        string? NameOf(int? id) => id is int person ? Session.View.Officers.FirstOrDefault(officer => officer.Id == person)?.NameKey : null;
        return (new(pupil.Id, studentKey, mentor, NameOf(mentor), PreviousMentorId: previousMentor,
            PreviousMentorNameKey: NameOf(previousMentor), StudentPortraitKey: pupil.PortraitKey), texts with { Entries = entries });
    }

    private static string BirthCeremonyCopy(KinshipChildView newborn, TextCatalog texts)
    {
        string mother = newborn.MotherNameKey is { } key ? TraineeCopy.Of(texts, key) : newborn.MotherName;
        string infant = newborn.IsFemale ? "千金" : "麟儿";
        return $"{mother}喜得{infant}\n庭前灯火通明，一声啼哭报平安。府中都来道贺，只待为孩子取个好名字。";
    }

    private int? _oathActor;
    internal void OpenCityPage(string command)
    {
        _oathActor = null;
        _pageForceId = Session.View.PlayerForceId;
        Navigate(command switch
        {
            MapCommandMenu.KinshipSworn => PageKind.Sworn,
            MapCommandMenu.KinshipMarriage => PageKind.Marriage,
            MapCommandMenu.KinshipChildren => PageKind.Children,
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        });
    }

    public override void _ExitTree() => _ui.Dispose();

    private KinshipOverview? Overview()
    {
        if (Session.View.PlayerForceId is not int force) return null;
        try { return Session.Kinship(force); }
        catch (InvalidOperationException) { return null; }
    }

    internal bool OpenPendingDecision()
    {
        var child = KinshipXun.PendingDecisions(Session.Snapshot.Simulation, Session.View.PlayerForceId).FirstOrDefault();
        return child is not null && OpenPendingChild(child.Id);
    }

    internal bool OpenPendingChild(int childId)
    {
        if (Overlay.HasModal || _changingPage > 0) return false;
        var child = Session.Snapshot.Simulation.VirtualChildren.FirstOrDefault(item => item.Id == childId);
        if (child is null || !IsPlayerForce(child.ForceId) || child.IsAdult) return false;
        _pageForceId = child.ForceId;
        _childId = child.Id;
        Navigate(!child.Named ? PageKind.Name : child.PendingTeaching is not null ? PageKind.Teaching : PageKind.Child);
        return true;
    }

    /// <summary>页面之间切换时先让旧页真正退出，否则 ModalStack 会叠成两层。</summary>
    private void Navigate(PageKind kind)
    {
        if (kind is not (PageKind.Child or PageKind.Name or PageKind.Teaching)) _childId = -1;
        Refresh(kind);
    }

    private void Show(PageKind kind, int spouseIndex = 0)
    {
        if (_page is not null && GodotObject.IsInstanceValid(_page)) return;
        if (Overlay.HasModal) return;
        var childOwner = kind is PageKind.Child or PageKind.Name or PageKind.Teaching
            ? Session.Snapshot.Simulation.VirtualChildren.FirstOrDefault(child => child.Id == _childId)?.ForceId : null;
        int? force = childOwner ?? _pageForceId ?? Session.View.PlayerForceId;
        if (force is not int owner || !IsPlayerForce(owner)) return;
        _pageForceId = owner;
        var overview = Session.Kinship(owner);
        if (kind == PageKind.Sworn && _oathActor is int actor) overview = Session.OathOverview(owner, actor);
        _pageKind = kind;
        FixedPage page = kind switch
        {
            PageKind.Sworn => new KinshipSwornView
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                ChooseActor = id => { _oathActor = id; Refresh(PageKind.Sworn); },
                ExecuteMany = targets => ExecuteSworn(overview, targets),
                Break = target => Act(() => Session.BreakBrotherhood(overview.ForceId, overview.RulerId, target),
                    PageKind.Sworn),
                BreakConfirm = OpenBreakConfirm,
                Back = ClosePage,
                Closed = ClearPage
            },
            PageKind.Marriage => new KinshipMarriageView
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                Execute = target => Act(() => Session.Marry(overview.ForceId,
                    overview.RulerId, target), PageKind.Marriage),
                MarriageConfirm = OpenMarriageConfirm,
                InitialSpouseIndex = spouseIndex,
                Back = ClosePage,
                Closed = ClearPage
            },
            PageKind.Children => new KinshipChildrenListView
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                OpenChild = OpenChild,
                Back = ClosePage,
                OpenSworn = () => Navigate(PageKind.Sworn), OpenMarriage = () => Navigate(PageKind.Marriage),
                OpenChildren = () => Navigate(PageKind.Children), Closed = ClearPage
            },
            PageKind.Child => ChildPage(overview),
            PageKind.Name => NamePage(overview),
            PageKind.Teaching => TeachingPage(overview),
            PageKind.Settings => new KinshipSettingsView
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                Apply = (trainee, sworn, marriage, children, preset) => Act(
                    () => Session.SetKinshipSettings(trainee, sworn, marriage, children, preset), PageKind.Settings),
                Back = ClosePage, Closed = ClearPage
            },
            _ => new KinshipMainView
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                OpenSworn = () => Navigate(PageKind.Sworn),
                OpenMarriage = () => Navigate(PageKind.Marriage),
                OpenChildren = () => Navigate(PageKind.Children),
                OpenSettings = () => Navigate(PageKind.Settings),
                Closed = ClearPage
            }
        };
        _page = page;
        page.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(page);
    }

    private FixedPage ChildPage(KinshipOverview overview)
    {
        var child = overview.Children.FirstOrDefault(c => c.Id == _childId);
        if (child is null)
            return new KinshipChildrenListView
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                OpenChild = OpenChild,
                Back = ClosePage, Closed = ClearPage
            };
        _childId = child.Id;
        return new KinshipChildDetailPage
        {
            Session = Session, Overview = overview, Child = child, Texts = TraineeTexts.Merge(TextsFor(Catalog)), Service = Service,
            Textures = _ui,
            ChooseMentor = (view, mentorId, policy) => Act(
                () => Session.ChooseChildMentor(overview.ForceId, view.Id, mentorId, policy), PageKind.Child),
            ChooseTactic = (view, tacticId) => Act(
                () => Session.ChooseChildTactic(overview.ForceId, view.Id, tacticId), PageKind.Child),
            ChoosePortrait = (view, portraitId) => Act(
                () => Session.ChooseChildPortrait(overview.ForceId, view.Id, portraitId), PageKind.Child),
            OpenNameWindow = _ => Navigate(PageKind.Name),
            OpenTeaching = () => Navigate(PageKind.Teaching),
            Back = () => Navigate(PageKind.Children), Closed = ClearPage
        };
    }

    private FixedPage TeachingPage(KinshipOverview overview)
    {
        var child = overview.Children.FirstOrDefault(item => item.Id == _childId);
        if (!overview.ChildrenEnabled || child?.PendingTeaching is not { } prompt) return ChildPage(overview);
        var texts = TextsFor(TraineeTexts.Merge(Catalog));
        var choices = prompt.Projects.Select(project => new TraineeProjectChoice(project, TraineeTextKeys.Project(project),
            TraineeTextKeys.ProjectHint(project), project == TraineeTeaching.ActingProject));
        return new TraineeEventDialogView
        {
            Texts = texts, Textures = _ui, Service = Service, PortraitKey = child.PortraitKey,
            OfficerId = child.Id, OfficerName = child.Name, DialogHeading = "子嗣培养",
            PortraitCaption = $"成长预测：{child.TalentName}",
            Screen = new(25, "", [.. choices]), TacticRows = TraineeWindow.SharedTacticRows(Session.View, texts),
            LearnedTactics = child.LearnedTactics, Closed = ClearPage,
            TryChoose = project =>
            {
                var result = Session.ChooseChildTeaching(overview.ForceId, child.Id, prompt.Step, project);
                if (!result.Accepted) { ShowRejection(result.Rejection); return false; }
                CollectNotices(result.Events);
                return true;
            }
        };
    }

    private FixedPage ChildrenPage(KinshipOverview overview) => new KinshipChildrenListView
    {
        Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
        OpenChild = OpenChild,
        Back = ClosePage,
        OpenSworn = () => Navigate(PageKind.Sworn), OpenMarriage = () => Navigate(PageKind.Marriage),
        OpenChildren = () => Navigate(PageKind.Children), Closed = ClearPage
    };

    private FixedPage NamePage(KinshipOverview overview)
    {
        var child = overview.Children.FirstOrDefault(c => c.Id == _childId);
        if (child is null || child.Named) return ChildPage(overview);
        var openedSession = Session;
        return new KinshipNamePage
        {
            Session = Session, Overview = overview, Child = child, Texts = TraineeTexts.Merge(TextsFor(Catalog)), Service = Service,
            Textures = _ui,
            SubmitName = (view, givenName) =>
            {
                if (!ReferenceEquals(Session, openedSession)) return "对局已切换，请重新打开子嗣界面。";
                var current = Session.Snapshot.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == view.Id);
                if (current is null || current.ForceId != overview.ForceId || !IsPlayerForce(overview.ForceId))
                {
                    ClosePage();
                    return null;
                }
                if (current.Named)
                {
                    Refresh(PageKind.Child);
                    return null;
                }
                var result = Session.NameChild(overview.ForceId, view.Id, givenName);
                if (!result.Accepted) return RejectionText(result.Rejection);
                Refresh(PageKind.Child);
                return null;
            },
            Closed = ClearPage
        };
    }

    private void OpenChild(int childId)
    {
        _childId = childId;
        Navigate(PageKind.Child);
    }

    /// <summary>验收用：把子女本人送进 02 对白框，确认 `kinship/...` 语义键能解析到 `narration-02-person-{id}`。
    /// 只用于截图入口，不改变任何亲属状态；正常流程没有虚拟子嗣发言，这条路径专门验证对白立绘。
    /// </summary>
    public void PreviewChildSpeech(int childId)
    {
        if (Overview() is not { } overview) return;
        var child = overview.Children.FirstOrDefault(c => c.Id == childId);
        if (child is null || Overlay.HasModal) return;
        ShowSpeech(child.Id, child.Name, child.PortraitKey,
            "父亲大人，孩儿已按教导开始修习。", "kinship.child.preview.speech");
    }

    /// <summary>怀孕报告：用当前配偶的 dialogue02 立绘走正式 02 对白框。</summary>
    internal void PreviewPregnancySpeech()
    {
        if (Overview() is not { } overview || Overlay.HasModal) return;
        var spouse = overview.Spouses.FirstOrDefault();
        if (spouse is null) return;
        string spouseName = spouse.NameKey is null ? spouse.Name : TraineeCopy.Of(TextsFor(Catalog), spouse.NameKey);
        ShowSpeech(spouse.Id, spouseName, spouse.PortraitKey,
            "妾身已有身孕，盼能平安生产。", "kinship.pregnancy.preview.speech");
    }

    /// <summary>取名后的类型预测：军师在 02 对白框里揭示子女资质。</summary>
    internal void PreviewRevealSpeech()
    {
        if (Overview() is not { } overview || Overlay.HasModal) return;
        var child = overview.Children.FirstOrDefault();
        if (child is null) return;
        var force = Session.Snapshot.Forces.FirstOrDefault(force => force.Id == overview.ForceId);
        int speaker = child.MentorId ?? force?.AdviserId ?? overview.RulerId;
        var person = Session.Definitions.Officers.FirstOrDefault(officer => officer.Id == speaker);
        string? nameKey = Session.View.Officers.FirstOrDefault(officer => officer.Id == speaker)?.NameKey;
        string speakerName = nameKey is null ? overview.RulerName : TraineeCopy.Of(TextsFor(Catalog), nameKey);
        ShowSpeech(speaker, speakerName, person?.PortraitKey ?? (speaker == overview.RulerId ? overview.RulerPortrait : null),
            $"此子资质为{child.TalentName}，宜早定培养方针。", "kinship.reveal.preview.speech");
    }

    private void ShowSpeech(int speakerId, string speakerName, string? portraitKey, string body, string bodyKey, Action? after = null)
    {
        if (Overview() is not { } overview) return;
        var texts = TextsFor(Catalog);
        var entries = new Dictionary<string, string>(texts.Entries, StringComparer.Ordinal)
        {
            [bodyKey] = body,
            [$"speaker.{speakerId}.name"] = speakerName
        };
        var dialogue = new TraineeDialogue($"kinship-speech-{speakerId}-{bodyKey}", [
            new TraineeSpeechPage(speakerId, $"speaker.{speakerId}.name", bodyKey) { PortraitKey = portraitKey }
        ]);
        PresentSpeech(dialogue, texts with { Entries = entries }, after);
    }

    private void PresentSpeech(TraineeDialogue dialogue, TextCatalog texts, Action? after)
    {
        var view = new TraineeSpeechView
        {
            Dialogue = dialogue, Texts = texts, Textures = _ui, Service = Service, KinshipSkin = true,
            DialogueStyle = Anchor.ReadSettings().DialogueStyle, View = Session.View,
            Closed = ClearPage
        };
        PresentFamilyPage(view, after);
    }

    private void PresentFamilyPage(FixedPage view, Action? after)
    {
        _page = view;
        view.TreeExiting += () =>
        {
            ClearPage();
            if (after is null || !IsInsideTree() || IsQueuedForDeletion()) return;
            _changingPage++;
            Callable.From(() =>
            {
                _changingPage--;
                if (IsInsideTree() && !IsQueuedForDeletion()) after();
            }).CallDeferred();
        };
        Overlay.AddPriorityWorkflow(view);
    }

    private void AnnounceAdult(KinshipOverview overview, int officerId)
    {
        var force = Session.Snapshot.Forces.FirstOrDefault(item => item.Id == overview.ForceId);
        var officer = Session.View.Officers.FirstOrDefault(item => item.Id == officerId);
        var place = Session.View.Settlements.FirstOrDefault(item => item.Id == officer?.SettlementId);
        int speaker = force?.AdviserId ?? overview.RulerId;
        var reporter = Session.View.Officers.FirstOrDefault(item => item.Id == speaker);
        if (officer is null || place is null || reporter is null) return;
        var texts = TextsFor(Catalog);
        string name = overview.Children.FirstOrDefault(item => item.Id == officerId)?.Name ?? TraineeCopy.Of(texts, officer.NameKey);
        ShowSpeech(reporter.Id, TraineeCopy.Of(texts, reporter.NameKey), null,
            $"{name}已入仕，现归属{TraineeCopy.Of(texts, place.NameKey)}，听候调遣。", "kinship.adult.notice");
    }

    private void ExecuteSworn(KinshipOverview overview, int[] targetIds)
    {
        KinshipActionResult result;
        try
        {
            result = Session.SwearBrotherhoodTogether(overview.ForceId, overview.RulerId, targetIds);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            GD.PushWarning($"亲属操作失败：{error.Message}");
            Refresh(PageKind.Sworn);
            return;
        }
        if (!result.Accepted)
        {
            GD.Print($"KINSHIP_REJECTED {result.Rejection}");
            ShowRejection(result.Rejection);
            Refresh(PageKind.Sworn);
            return;
        }
        var fresh = Session.OathOverview(overview.ForceId, overview.RulerId);
        var copy = TextsFor(Catalog);
        string Display(string fallback, string? key) => key is null ? fallback : TraineeCopy.Of(copy, key);
        var names = fresh.Sworn.Where(s => targetIds.Contains(s.Id))
            .Select(s => Display(s.Name, s.NameKey)).ToArray();
        ShowSwornEvent(fresh, string.Join(" · ", names));
    }

    private void ShowSwornEvent(KinshipOverview overview, string names)
    {
        var copy = TextsFor(Catalog);
        string ruler = overview.RulerNameKey is { } key ? TraineeCopy.Of(copy, key) : overview.RulerName;
        string detail = $"{ruler} · {names}\n庭前设案，举酒盟誓。自此休戚与共，患难相扶。";
        PresentCeremony(overview, "kinship-ui-event_oath", "结义", "同心之誓", detail, PageKind.Sworn);
    }

    /// <summary>指令成功或失败都刷新当前页；拒绝原因只写日志，不伪装成成功。</summary>
    private void Act(Func<KinshipActionResult> action, PageKind kind)
    {
        try
        {
            var result = action();
            if (!result.Accepted)
            {
                GD.Print($"KINSHIP_REJECTED {result.Rejection}");
                ShowRejection(result.Rejection);
            }
            else if (result.Events.OfType<ChildAdultEvent>().FirstOrDefault() is { } adult)
            {
                _familyNotices.Enqueue(adult);
                _page?.QueueFree();
                return;
            }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            GD.PushWarning($"亲属操作失败：{error.Message}");
        }
        Refresh(kind);
    }

    private async void Refresh(PageKind kind, int spouseIndex = 0)
    {
        _changingPage++;
        try
        {
            await ClearForConfirm();
            if (IsInsideTree()) Show(kind, spouseIndex);
        }
        finally { _changingPage--; }
    }

    private void ClosePage() => _page?.QueueFree();

    private void ClearPage() => _page = null;

    private static string RejectionText(CommandRejection rejection) => rejection switch
    {
            CommandRejection.InvalidChildName => "名字必须是 1～2 个汉字，且不能只写姓氏。",
            CommandRejection.ChildNameTaken => "这个名字已经在本家族或本局子女中使用。",
            CommandRejection.KinshipFunds => "资金不足，无法完成本次结义或婚姻。",
            CommandRejection.KinshipQuotaFull => "义兄弟名额已满（双方各最多 2 名）。",
            CommandRejection.KinshipConditionFailed => "对象不满足忠诚或相性条件。",
            CommandRejection.PersonUnavailable => "君主本旬已经行动，请下一旬再试。",
            CommandRejection.KinshipDisabled => "对应功能已在设置中关闭。",
            CommandRejection.NoPendingChild => "没有可操作的子女对象。",
            CommandRejection.NoPendingPregnancy => "没有待处理的孕期。",
            CommandRejection.KinshipPendingDecision => "还有待决事项，请先完成当前选择。",
            CommandRejection.InvalidKinshipTarget => "对象或参数已变化，请刷新后重试。",
            CommandRejection.NotStable => "当前不是可操作状态，请先结束本旬。",
            _ => $"操作未完成（{rejection}）。"
    };

    private void ShowRejection(CommandRejection rejection, bool marriage = false)
    {
        var dialog = new GameDialog { Textures = _ui!, PreferredWidth = 640 };
        dialog.SetNotice(marriage && rejection == CommandRejection.KinshipQuotaFull
            ? "配偶名额已满。" : RejectionText(rejection));
        dialog.Closed += dialog.QueueFree;
        Overlay.AddPriorityWorkflow(dialog);
        dialog.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
    }

    private static TextCatalog TextsFor(TextCatalog catalog)
    {
        var entries = new Dictionary<string, string>(catalog.Entries, StringComparer.Ordinal);
        entries.TryAdd("kinship.title", "亲属");
        entries.TryAdd("trainee.action.close", "关闭");
        return catalog with { Entries = entries };
    }

    // ---- 截图入口：调用正式页面，不写回任何状态。 ----

    internal void PreviewMainScreen() => Show(PageKind.Main);
    internal void PreviewSwornScreen() => Show(PageKind.Sworn);
    internal void PreviewMarriageScreen() => Show(PageKind.Marriage);
    internal void PreviewChildrenScreen() => Show(PageKind.Children);
    internal void PreviewChildScreen(int? childId = null)
    {
        if (childId is int id) _childId = id;
        Show(PageKind.Child);
    }
    internal void PreviewSettingsScreen() => Show(PageKind.Settings);
    internal void PreviewNameScreen(int? childId = null)
    {
        if (childId is int id) _childId = id;
        Show(PageKind.Name);
    }

    /// <summary>正式包礼仪图的预览入口；角色图和数据都来自当前亲属快照，不改写世界状态。</summary>
    internal void PreviewEvent(string role)
    {
        if (Overview() is not { } overview || Overlay.HasModal) return;
        (string title, string subtitle) = role switch
        {
            "kinship-ui-event_wedding" => ("婚礼", "合卺之礼"),
            "kinship-ui-event_pregnancy" => ("报喜", ""),
            "kinship-ui-event_birth" => ("出生报喜", ""),
            "kinship-ui-event_rupture" => ("破誓", "昔誓已断"),
            "kinship-ui-event_adult" => ("元服", "冠礼既成"),
            _ => ("结义", "同心之誓")
        };
        var copy = TextsFor(Catalog);
        string Display(string fallback, string? key) => key is null ? fallback : TraineeCopy.Of(copy, key);
        string ruler = Display(overview.RulerName, overview.RulerNameKey);
        var spouse = overview.Spouses.FirstOrDefault();
        var child = overview.Children.FirstOrDefault();
        var sworn = overview.Sworn.FirstOrDefault();
        var mother = overview.Pregnancies.FirstOrDefault();
        string left = role switch
        {
            "kinship-ui-event_pregnancy" => $"{Display(mother?.MotherName ?? "夫人", mother?.MotherNameKey)}有喜",
            "kinship-ui-event_wedding" => $"{ruler} · {Display(spouse?.Name ?? "配偶", spouse?.NameKey)}",
            "kinship-ui-event_birth" => $"{ruler} · {Display(mother?.MotherName ?? spouse?.Name ?? "母亲", mother?.MotherNameKey)}",
            "kinship-ui-event_adult" => $"{child?.Name ?? "子女"} · {ruler}",
            _ => $"{ruler} · {Display(sworn?.Name ?? "义兄弟", sworn?.NameKey)}"
        };
        string line = role switch
        {
            "kinship-ui-event_pregnancy" => "医者来报，夫人已有身孕。府中上下相告，盼母子平安。",
            "kinship-ui-event_wedding" => "堂上华烛照夜，二人共饮合卺酒。既成夫妻，往后相扶。",
            "kinship-ui-event_birth" => "府中喜得子女，母女平安。",
            "kinship-ui-event_rupture" => "昔日盟誓就此解除，旧人从此去。",
            "kinship-ui-event_adult" => "元服礼毕，正式列入武将名册。",
            _ => "庭前设案，举酒盟誓。自此休戚与共，患难相扶。"
        };
        string detail = role == "kinship-ui-event_birth" && child is not null ? BirthCeremonyCopy(child, copy) : $"{left}\n{line}";
        var view = new KinshipEventPage
        {
            Session = Session, Overview = overview, Texts = copy, Service = Service, Textures = _ui,
            EventRole = role, Headline = title, SubtitleText = subtitle,
            Detail = detail, Continue = ClearPage, Closed = ClearPage
        };
        if (_page is { } under) under.Visible = false;
        _page = view;
        view.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(view);
    }

    internal void PreviewPkSettings(int tab)
    {
        if (Overlay.HasModal) return;
        var seats = Session.Snapshot.Simulation.Controls.ToDictionary(control => control.ForceId);
        var forces = Session.View.Forces.ToDictionary(force => force.Id);
        var view = new KinshipPkSettingsView
        {
            Textures = _ui, Initial = Session.Snapshot.Simulation,
            InitialSettings = new San9.Client.Godot.Settings.UserSettings(true, true, true,
                San9.Client.Godot.Settings.MessageSpeed.Normal, San9.Client.Godot.Settings.ProgressReportMode.Summary),
            ApplySettings = _ => { },
            ApplyWorld = settings => Session.Apply(Session.Request(settings)), Closed = ClearPage,
            AiForces = Session.Snapshot.Forces
                .Where(force => !force.IsDormant && !force.IsEliminated && !force.IsBarbarian && seats.ContainsKey(force.Id))
                .OrderBy(force => force.Id)
                .Select(force => (force.Id, Catalog.Resolve(forces[force.Id].NameKey), seats[force.Id].AiKind))
                .ToArray(),
            ApplyAiKind = operation => Session.Apply(Session.Request(operation)),
            InitialTab = tab
        };
        view.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(view);
    }

    /// <summary>正式婚姻入口：先撤掉名册页，再用新确认页提交，避免旧页与确认页叠成两层。</summary>
    private async void OpenMarriageConfirm(int targetId, int spouseIndex)
    {
        if (Overview() is not { } overview) return;
        var target = Session.KinshipCandidates(overview.ForceId, "marriage")
            .FirstOrDefault(c => c.OfficerId == targetId);
        if (target is null) return;
        await ClearForConfirm();
        if (Overlay.HasModal) return;
        var copy = TextsFor(Catalog);
        string ruler = overview.RulerNameKey is null ? overview.RulerName : TraineeCopy.Of(copy, overview.RulerNameKey);
        string targetName = target.NameKey is null ? target.Name : TraineeCopy.Of(copy, target.NameKey);
        var page = new KinshipConfirmView
        {
            Overview = overview, Texts = copy, Textures = _ui,
            Mode = "marriage", TargetName = targetName, Cost = overview.NextMarriageCost,
            ConfirmAction = () =>
            {
                var result = Session.Marry(overview.ForceId, overview.RulerId, targetId);
                if (!result.Accepted) { ShowRejection(result.Rejection, marriage: true); return; }
                PresentCeremony(Session.Kinship(overview.ForceId), "kinship-ui-event_wedding", "婚礼", "合卺之礼",
                    $"{ruler} · {targetName}\n堂上华烛照夜，二人共饮合卺酒。既成夫妻，往后相扶。", PageKind.Marriage, overview.Spouses.Length);
            },
            CancelAction = () => Refresh(PageKind.Marriage, spouseIndex), Closed = ClearPage
        };
        _page = page;
        page.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(page);
    }

    /// <summary>正式破誓入口：确认页提交后才落禁仕与名额，取消回名册。</summary>
    private async void OpenBreakConfirm(int targetId)
    {
        if (Overview() is not { } overview) return;
        if (_oathActor is int actor) overview = Session.OathOverview(overview.ForceId, actor);
        var target = overview.Sworn.FirstOrDefault(s => s.Id == targetId);
        if (target is null) return;
        await ClearForConfirm();
        if (Overlay.HasModal) return;
        var copy = TextsFor(Catalog);
        string ruler = overview.RulerNameKey is null ? overview.RulerName : TraineeCopy.Of(copy, overview.RulerNameKey);
        string targetName = target.NameKey is null ? target.Name : TraineeCopy.Of(copy, target.NameKey);
        var page = new KinshipBreakConfirmPage
        {
            Session = Session, Overview = overview, Texts = copy, Service = Service, Textures = _ui,
            RulerName = ruler, TargetName = targetName,
            ConfirmAction = () =>
            {
                var result = Session.BreakBrotherhood(overview.ForceId, overview.RulerId, targetId);
                if (!result.Accepted) { ShowRejection(result.Rejection); return; }
                PresentCeremony(Session.Kinship(overview.ForceId), "kinship-ui-event_rupture", "破誓", "昔誓已断",
                    $"{ruler} · {targetName}\n{targetName} 已离开本势力。", PageKind.Sworn);
            },
            CancelAction = () => Refresh(PageKind.Sworn), Closed = ClearPage
        };
        _page = page;
        page.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(page);
    }

    private async void PresentCeremony(KinshipOverview overview, string role, string title,
        string subtitle, string detail, PageKind? next, int spouseIndex = 0, Action? after = null)
    {
        _changingPage++;
        try
        {
            await ClearForConfirm();
            if (Overlay.HasModal) return;
            var page = new KinshipEventPage
            {
                Session = Session, Overview = overview, Texts = TextsFor(Catalog), Service = Service, Textures = _ui,
                EventRole = role, Headline = title, SubtitleText = subtitle, Detail = detail,
                Continue = () =>
                {
                    if (next is { } kind) Refresh(kind, spouseIndex);
                    else if (after is null) ClosePage();
                    else ContinueAfterCeremony(after);
                }
            };
            _page = page;
            page.TreeExiting += ClearPage;
            Overlay.AddPriorityWorkflow(page);
        }
        finally { _changingPage--; }
    }

    private async void ContinueAfterCeremony(Action after)
    {
        _changingPage++;
        try
        {
            await ClearForConfirm();
            if (IsInsideTree() && !IsQueuedForDeletion()) after();
        }
        finally { _changingPage--; }
    }

    private Task ClearForConfirm()
    {
        if (_page is not { } previous || !GodotObject.IsInstanceValid(previous)) return Task.CompletedTask;
        var removed = new TaskCompletionSource();
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(previous))
            {
                previous.GetParent()?.RemoveChild(previous);
                previous.QueueFree();
            }
            if (ReferenceEquals(_page, previous)) _page = null;
            removed.SetResult();
        }).CallDeferred();
        return removed.Task;
    }

    internal void PreviewConfirm(string mode)
    {
        if (Overview() is not { } overview || Overlay.HasModal) return;
        var target = Session.KinshipCandidates(overview.ForceId, mode).FirstOrDefault(c => c.Eligible);
        var copy = TextsFor(Catalog);
        string targetName = target is null ? (mode == "sworn" ? "义兄弟候选" : "婚姻候选") :
            target.NameKey is null ? target.Name : TraineeCopy.Of(copy, target.NameKey);
        var view = new KinshipConfirmView
        {
            Overview = overview, Texts = copy, Textures = _ui,
            Mode = mode, TargetName = targetName,
            Cost = mode == "sworn" ? overview.SwornCost : overview.NextMarriageCost,
            ConfirmAction = ClearPage, Closed = ClearPage
        };
        if (_page is { } under) under.Visible = false;
        _page = view;
        view.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(view);
    }

    internal void PreviewBreakConfirm()
    {
        if (Overview() is not { } overview || Overlay.HasModal) return;
        var copy = TextsFor(Catalog);
        string ruler = overview.RulerNameKey is null ? overview.RulerName : TraineeCopy.Of(copy, overview.RulerNameKey);
        string target = overview.Sworn.FirstOrDefault() is { } sworn
            ? (sworn.NameKey is null ? sworn.Name : TraineeCopy.Of(copy, sworn.NameKey))
            : "义兄弟";
        var view = new KinshipBreakConfirmPage
        {
            Session = Session, Overview = overview, Texts = copy, Service = Service, Textures = _ui,
            RulerName = ruler, TargetName = target,
            ConfirmAction = ClearPage, CancelAction = ClearPage, Closed = ClearPage
        };
        _page = view;
        view.TreeExiting += ClearPage;
        Overlay.AddPriorityWorkflow(view);
    }

    internal void PreviewSwornPicker()
    {
        if (_page is KinshipSwornView view) view.OpenPickerPreview();
        else if (_page is KinshipRelationView legacy) legacy.OpenPickerPreview();
    }
    internal void PreviewMarriagePicker()
    {
        if (_page is KinshipMarriageView view) view.OpenPickerPreview();
    }
    internal void PreviewChildMentorPicker()
    {
        if (_page is KinshipChildDetailPage view) view.OpenMentorPickerPreview();
    }
}
