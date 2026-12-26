using Godot;
using San9.Application;
using San9.Application.Presentation;

namespace San9.Client.Godot;

/// <summary>Shows the same portrait, ability comparison and tactic grid as other training profiles.</summary>
public partial class KinshipChildDetailPage : TraineeWindow
{
    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public KinshipChildView Child { get; init; } = null!;
    public Action<KinshipChildView, int, int> ChooseMentor { get; init; } = (_, _, _) => { };
    public Action<KinshipChildView, int> ChooseTactic { get; init; } = (_, _) => { };
    public Action<KinshipChildView, int> ChoosePortrait { get; init; } = (_, _) => { };
    public Action<KinshipChildView> OpenNameWindow { get; init; } = _ => { };
    public Action OpenTeaching { get; init; } = () => { };
    public Action Back { get; init; } = () => { };

    private KinshipPickerView? _mentorPicker;
    private readonly List<TraineeSkinButton> _policies = [];
    private Label _mentorLabel = null!;
    private TraineeSkinButton? _confirm;
    private int? _mentorId;
    private int _policy;
    protected override Rect2 FrameBounds => new(150, 132, 1385, 1010);
    protected override bool CenterTitle => true;
    protected override Color PageBackground => Colors.Transparent;
    protected override string? TitleOverride => "子女档案";
    protected override void ReturnFromPage() => Back();

    protected override void Build()
    {
        Body.Visible = false;
        _policy = Child.Policy;
        _mentorId = Child.MentorId;
        ProfilePortrait(Child.PortraitKey, Child.Id, Child.Name);
        ProfileAbilities(Child.Initial, Child.Current);
        ProfileTactics(SharedTacticRows(Session.View, Texts), Child.LearnedTactics);

        var style = BodyStyle with { FontSize = 16 };
        string mother = Child.MotherNameKey is { } key ? Text(key) : Child.MotherName;
        string mentor = Child.MentorNameKey is { } name ? Text(name) : Child.MentorName ?? "未定";
        string status = Child.IsAdult ? "已入仕" : !Child.Named ? "待取名" : Child.PendingTeaching is not null ? "待选培养" :
            Child.GrowthSteps == San9.Core.Simulation.VirtualChildRecord.MaximumGrowthSteps ? "待成年" :
            Child.MentorId is null ? "等待拜师" : !Child.MentorAvailable ? "导师已不可用" : "培养中";
        At($"母亲　{mother}", RefRect(275, 822, 407, 33), style);
        _mentorLabel = At($"指导武将　{mentor}", RefRect(275, 861, 407, 33), style);
        string evaluation = Child.Named && Child.MentorId is not null
            ? $"　评价 {Text(TraineeTextKeys.Evaluation(Child.Evaluation))}" : "";
        At($"状态　{status}{evaluation}", RefRect(275, 900, 407, 33), style);
        if (!Child.Named)
        {
            Primary("前往取名", () => OpenNameWindow(Child));
            return;
        }
        if (Child.IsAdult)
        {
            Primary("返回", Back);
            return;
        }

        string[] labels = ["均衡锻炼", "严加锻炼", "兵法为主"];
        for (int index = 0; index < labels.Length; index++)
        {
            int policy = index;
            var button = SkinButton(RefRect(270 + index * 126, 948, 116, 49),
                labels[index], TraineeSkinButton.Variant.Policy, 16, () => SetPolicy(policy), index == _policy);
            _policies.Add(button);
        }
        if (Child.PendingTeaching is not null && Overview.ChildrenEnabled)
            ActionButton("选择培养", 815, 1031, OpenTeaching);
        ActionButton(Child.MentorId is null ? "选择导师" : "更换导师", 1015, 1031, OpenMentorPicker);
        ActionButton("更换立绘", 615, 1031, OpenPortraitPicker);
        _confirm = Primary("确定", SaveSettings);
        _confirm.Disabled = !Child.MentorAvailable;
        for (int index = 0; index < Child.PendingTacticChoices.Length; index++)
        {
            int choice = index;
            ActionButton(Child.PendingTacticNames[index], 709 + index * 140, 975,
                () => ChooseTactic(Child, Child.PendingTacticChoices[choice]), width: 132);
        }
    }

    private void SetPolicy(int policy)
    {
        _policy = policy;
        for (int index = 0; index < _policies.Count; index++)
        {
            _policies[index].Selected = index == policy;
            _policies[index].QueueRedraw();
        }
    }

    private void SaveSettings()
    {
        if (_mentorId is not int mentorId) return;
        if (mentorId == Child.MentorId && _policy == Child.Policy)
        {
            Back();
            return;
        }
        ChooseMentor(Child, mentorId, _policy);
    }

    private TraineeSkinButton Primary(string title, Action pressed) =>
        SkinButton(new(CardRect.End - new Vector2(151, 86), new Vector2(113, 49)), title,
            TraineeSkinButton.Variant.Confirm, 16, pressed);

    private InformationMenuButton ActionButton(string text, float x, float y, Action pressed, float width = 182)
    {
        // The edit skin draws at its native height. Its text inset accounts for the transparent bottom edge.
        var bounds = new Rect2(RefPos(x, y), new Vector2(RefSize(width, 0).X, 40));
        var button = KinshipChrome.Action(Textures, bounds, text, 16, pressed);
        AddChild(button);
        return button;
    }

    internal void OpenMentorPickerPreview() => OpenMentorPicker();

    /// <summary>手动更换子女立绘：12 血统池 892..987 与通用池 988..1003 任选，婴儿图 1004/1005 不参与。</summary>
    private void OpenPortraitPicker() =>
        OfficerPortraitPicker.Show(this, Service, KinshipPortraits.Resolve(Child.PortraitKey),
            key => ChoosePortrait(Child, KinshipPortraits.IdOf(key)),
            portraitFilter: portrait => San9.Core.Simulation.KinshipBirth.IsSelectablePortrait(portrait.Id));

    private void OpenMentorPicker()
    {
        if (_mentorPicker is not null) return;
        var mentors = Session.KinshipCandidates(Overview.ForceId, "mentor");
        if (mentors.IsDefaultOrEmpty) return;
        var ruler = Session.Snapshot.Officers.FirstOrDefault(person => person.Id == Overview.RulerId);
        _mentorPicker = new KinshipPickerView
        {
            Title = Child.MentorId is null ? "选择指导武将" : "更换指导武将",
            Texts = Texts, Service = Service, Textures = Textures, Session = Session,
            Candidates = mentors.ToArray(), RulerAffinity = ruler?.Affinity ?? 0,
            Selected = id =>
            {
                CloseMentorPicker();
                _mentorId = id;
                var mentor = mentors.First(item => item.OfficerId == id);
                _mentorLabel.Text = $"指导武将　{(mentor.NameKey is { } key ? Text(key) : mentor.Name)}";
                if (_confirm is not null) _confirm.Disabled = false;
            },
            Closed = CloseMentorPicker
        };
        SetChromeVisible(false);
        AddChild(_mentorPicker);
    }

    private void CloseMentorPicker()
    {
        if (_mentorPicker is null) return;
        RemoveChild(_mentorPicker);
        _mentorPicker.QueueFree();
        _mentorPicker = null;
        SetChromeVisible(true);
        Body.Visible = false;
    }

}
