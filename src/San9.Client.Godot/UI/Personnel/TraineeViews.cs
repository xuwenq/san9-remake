using System.Collections.Immutable;
using Godot;
using San9.Application.Presentation;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>
/// ② The mentor screen: the candidate's card on the left, four abilities and learned tactics on the right, the
/// three policies at the bottom. Coordinates come from the formal pack's 1687x1271 reference canvas
/// (panel <c>mentor_policy</c>), converted with <see cref="TraineeWindow.RefRect"/>.
/// Nothing is written until 「决定」 — closing the window leaves the candidate waiting, which is what the
/// original does when the player backs out of the conversation.
/// </summary>
public partial class TraineeMentorView : TraineeWindow
{
    public Action? EditProfile { get; init; }
    public TraineeMentorScreen Screen { get; init; } = null!;
    /// <summary>九类目战法表，来自武将详情那张兵法页的同一份目录。</summary>
    public ImmutableArray<TacticGridRow> TacticRows { get; init; } = [];
    public Action<int, int> Chosen { get; init; } = (_, _) => { };
    protected override Rect2 FrameBounds => new(164, 143, 1360, 978);
    protected override string? Subtitle => "择师定策";
    private int _mentorId = -1;
    private int _policy;
    private Label? _mentorChoice;
    private CatalogView? _picker;
    private TraineeSkinButton _confirm = null!;

    protected override void Build()
    {
        if (EditProfile is not null)
            AddChild(KinshipChrome.Action(Textures, new Rect2(RefPos(300, 920), new Vector2(232, 34)),
                "姓名、立绘与培养期", 16, EditProfile));
        _policy = Screen.Policies.FirstOrDefault(p => p.Selected)?.Policy ?? 0;
        Body.Visible = false;

        FullPortraitAt(RefRect(293, 260, 352, 524), Screen.PortraitKey, Screen.OfficerId);
        Plate("trainee-ui-dialogue-name", RefRect(310, 800, 318, 53));
        At(Screen.NameKey is { } key ? Text(key) : $"#{Screen.OfficerId}", RefRect(342, 809, 254, 38), TitleStyle)
            .HorizontalAlignment = HorizontalAlignment.Center;
        At($"{Text("trainee.field.age")} {Screen.Age}", RefRect(336, 879, 147, 32), BodyStyle with { FontSize = 16 });
        At($"{Text(TraineeTextKeys.AptitudeLabel)}：{Text(Screen.AptitudeKey)}", RefRect(488, 879, 190, 32),
            BodyStyle with { FontSize = 16 });

        var reading = BodyStyle with { FontSize = 17 };
        var heading = HeadingStyle with { FontSize = 18 };
        At("四维·当前能力", RefRect(760, 261, 300, 31), heading);
        var radar = RefRect(826, 329, 145, 133);
        Radar(radar, [..RadarAbilityOrder.Select(i => (float)Screen.Abilities[i].Current)]);
        RadarAxisLabels(radar, fontSize: 13);
        for (int place = 0; place < 4 && place < Screen.Abilities.Length; place++)
        {
            var row = Screen.Abilities[DisplayAbilityOrder[place]];
            float y = 319 + place * 42;
            At(TraineeCopy.Of(Texts, row.LabelKey), RefRect(1039, y, 85, 34), reading);
            At(row.Current.ToString(), RefRect(1147, y, 59, 34), reading);
            At(TraineeCopy.Of(Texts, TraineeTextKeys.Aptitude(row.Band)), RefRect(1225, y, 96, 34), reading);
            Rule(RefRect(1039, y + 37, 280, 1));
        }

        At("已学兵法", RefRect(760, 548, 244, 32), heading);
        At($"{Screen.InitialTacticKeys.Length} 项", RefRect(1165, 549, 147, 29), reading)
            .HorizontalAlignment = HorizontalAlignment.Right;
        TacticGrid(RefRect(750, 590, 574, 295), TacticRows, [..IdsOf(Screen.InitialTacticKeys)], fontSize: 14);

        At(Text("trainee.field.mentor"), RefRect(758, 929, 158, 34), heading);
        _mentorChoice = At(Text(TraineeTextKeys.MentorNone), RefRect(909, 929, 167, 34), reading);
        if (!Screen.Mentors.IsEmpty)
            AddChild(KinshipChrome.Action(Textures, new Rect2(RefPos(1080, 920), new Vector2(RefSize(250, 0).X, 40)),
                "选择指导武将", 16, OpenPicker));

        At(Text("trainee.field.policy"), RefRect(445, 982, 155, 36), heading);
        var group = new ButtonGroup { AllowUnpress = false };
        for (int slot = 0; slot < Screen.Policies.Length; slot++)
        {
            var policy = Screen.Policies[slot];
            // 三段贴图同为 40 逻辑像素高，按原高对齐，避免中段被截断。
            var center = RefPos(572 + slot * 204, 1028);
            var rect = new Rect2(center - new Vector2(0, 20), new Vector2(RefSize(196, 0).X, 40));
            var button = new EnvironmentOptionButton
            {
                Textures = Textures, Title = Text(policy.LabelKey), FontSize = 16,
                Position = rect.Position, Size = rect.Size, ToggleMode = true,
                ButtonGroup = group, ButtonPressed = policy.Policy == _policy
            };
            button.Toggled += selected => { if (selected) _policy = policy.Policy; };
            AddChild(button);
        }
        // 椭圆内沿位于九宫格的原尺寸右下角，和参考画布的缩放无关。
        var confirmBounds = new Rect2(CardRect.End - new Vector2(151, 86), new Vector2(113, 49));
        _confirm = SkinButton(confirmBounds, Text("trainee.action.confirm"),
            TraineeSkinButton.Variant.Confirm, 19,
            () => { Chosen(_mentorId, _policy); Close(); });
        _confirm.Disabled = true;
    }

    private void Select(int id)
    {
        _mentorId = id;
        _confirm.Disabled = false;
        var mentor = Screen.Mentors.FirstOrDefault(m => m.OfficerId == id);
        if (_mentorChoice is not null)
            _mentorChoice.Text = mentor is null ? Text(TraineeTextKeys.MentorNone) : MentorName(mentor);
    }

    private void OpenPicker()
    {
        if (_picker is not null || Screen.Mentors.IsEmpty) return;
        var columns = new[]
        {
            new CatalogColumn("name", "姓名", 16, CatalogAlignment.Left),
            new CatalogColumn("affinity", "相性", 8, CatalogAlignment.Right),
            new CatalogColumn("distance", "君主相性差", 12, CatalogAlignment.Right),
            new CatalogColumn("personality", "性格", 10, CatalogAlignment.Left),
            new CatalogColumn("leadership", "统率", 7, CatalogAlignment.Right),
            new CatalogColumn("war", "武力", 7, CatalogAlignment.Right),
            new CatalogColumn("intelligence", "智力", 7, CatalogAlignment.Right),
            new CatalogColumn("politics", "政治", 7, CatalogAlignment.Right),
            new CatalogColumn("learned", "学得", 7, CatalogAlignment.Right)
        };
        var rows = Screen.Mentors.Select(m => new CatalogRow(m.OfficerId,
        [
            new CatalogCell(Text(m.NameKey) + (m.IsRuler ? "（君主）" : "")),
            new CatalogCell(m.Affinity.ToString(), m.Affinity),
            new CatalogCell(Math.Abs(Screen.RulerAffinity - m.Affinity).ToString(),
                Math.Abs(Screen.RulerAffinity - m.Affinity)),
            new CatalogCell(Text(TraineeTextKeys.Personality(m.Personality))),
            new CatalogCell(m.Abilities.Leadership.ToString(), m.Abilities.Leadership),
            new CatalogCell(m.Abilities.War.ToString(), m.Abilities.War),
            new CatalogCell(m.Abilities.Intelligence.ToString(), m.Abilities.Intelligence),
            new CatalogCell(m.Abilities.Politics.ToString(), m.Abilities.Politics),
            new CatalogCell(m.LearnedTactics.ToString(), m.LearnedTactics)
        ])).ToArray();
        _picker = new CatalogView
        {
            Title = "选择指导武将",
            HintText = "选择一名指导武将；点选后返回「择师定策」。",
            CloseTitle = "中止",
            Textures = Textures,
            Service = Service,
            Pages = [new CatalogPage("候选", columns)],
            ReadRows = _ => rows,
            InitialCurrentId = _mentorId >= 0 ? _mentorId : null,
            Activated = id => { Select(id); ClosePicker(); },
            Closed = ClosePicker
        };
        SetChromeVisible(false);
        AddChild(_picker);
    }

    private void ClosePicker()
    {
        if (_picker is null) return;
        RemoveChild(_picker);
        _picker.QueueFree();
        _picker = null;
        SetChromeVisible(true);
    }

    internal void PreviewPicker() => OpenPicker();

    private string MentorName(San9.Application.Personnel.TraineeMentorOption mentor)
    {
        string name = Text(mentor.NameKey);
        return mentor.IsRuler ? name + "（君主）" : name;
    }


}

/// <summary>③ The training page: who guides, under which policy, how many xun are left, and the last three events.</summary>
public partial class TraineeMainView : TraineeWindow
{
    public TraineeMainScreen Screen { get; init; } = null!;
    /// <summary>九类目战法表，来自武将详情那张兵法页的同一份目录。</summary>
    public ImmutableArray<TacticGridRow> TacticRows { get; init; } = [];
    protected override Rect2 FrameBounds => new(150, 132, 1385, 1010);
    protected override bool CenterTitle => true;

    protected override void Build()
    {
        Body.Visible = false;
        ProfilePortrait(Screen.PortraitKey, Screen.OfficerId, Screen.NameKey is { } key ? Text(key) : $"#{Screen.OfficerId}");
        var rows = Screen.Abilities;
        ProfileAbilities(new(rows[0].Initial, rows[1].Initial, rows[2].Initial, rows[3].Initial),
            new(rows[0].Current, rows[1].Current, rows[2].Current, rows[3].Current),
            [.. DisplayAbilityOrder.Select(index => Text(TraineeTextKeys.Aptitude(rows[index].Band)))]);
        ProfileTactics(TacticRows, [.. Screen.TacticGroups.SelectMany(group => group.TacticIds).Distinct()]);

        var states = new List<string>();
        if (Screen.IsAway) states.Add(Text(TraineeTextKeys.StatusAway));
        if (Screen.IsExtended) states.Add(Text(TraineeTextKeys.StatusExtended));
        if (Screen.Injury > 0) states.Add($"{Text(TraineeTextKeys.Injury)} {Screen.Injury}");
        string status = states.Count == 0 ? (Screen.MentorId < 0 ? "等待拜师" : "培养中") : string.Join("／", states);
        string mentor = Screen.MentorNameKey is { } name ? Text(name) : "未定";
        string[] lines = [$"指导武将　{mentor}", $"指导方针　{Text(Screen.PolicyKey)}",
            $"评价　{Text(TraineeTextKeys.Evaluation(Screen.Evaluation))}", $"状态　{status}"];
        for (int i = 0; i < lines.Length; i++)
            At(lines[i], RefRect(305, 830 + i * 46, 376, 36), BodyStyle with { FontSize = 17 });
        SkinButton(new(CardRect.End - new Vector2(151, 86), new Vector2(113, 49)), "关闭",
            TraineeSkinButton.Variant.Confirm, 18, Close);
    }
}

/// <summary>Uses the same officer profile for the final training report.</summary>
public partial class TraineeReportView : TraineeWindow
{
    public TraineeGraduationReport Report { get; init; } = null!;
    public ImmutableArray<TacticGridRow> TacticRows { get; init; } = [];
    protected override Rect2 FrameBounds => new(150, 132, 1385, 1010);
    protected override bool CenterTitle => true;
    protected override string? TitleOverride => "出师报告";

    protected override void Build()
    {
        Body.Visible = false;
        ProfilePortrait(Report.PortraitKey, Report.OfficerId, Report.NameKey is { } key ? Text(key) : $"#{Report.OfficerId}");
        var rows = Report.Changes;
        ProfileAbilities(new(rows[0].Before, rows[1].Before, rows[2].Before, rows[3].Before),
            new(rows[0].After, rows[1].After, rows[2].After, rows[3].After));
        ProfileTactics(TacticRows, [.. Report.TacticGroups.SelectMany(group => group.TacticIds).Distinct()]);

        string posting = Report.SettlementNameKey is { } settlement ? Text(settlement) : Text(TraineeTextKeys.PlacementNone);
        string[] categories = [.. Report.MasteredCategoryIds.Where(id => id >= 0 && id < OfficerCatalog.TacticCategories.Count)
            .Select(id => OfficerCatalog.TacticCategories[id])];
        At($"安置　{posting}", RefRect(305, 833, 376, 36), BodyStyle with { FontSize = 17 });
        At($"忠诚　{Report.Loyalty}", RefRect(305, 879, 376, 36), BodyStyle with { FontSize = 17 });
        At("精通", RefRect(305, 925, 64, 36), BodyStyle with { FontSize = 17 });
        string[] masteryRows = categories.Length == 0 ? ["—"] :
            [.. categories.Chunk(3).Select(row => string.Join("、", row))];
        for (int index = 0; index < masteryRows.Length; index++)
            At(masteryRows[index], RefRect(375, 925 + 32 * index, 310, 33), BodyStyle with { FontSize = 16 });
        SkinButton(new(CardRect.End - new Vector2(151, 86), new Vector2(113, 49)), "关闭",
            TraineeSkinButton.Variant.Confirm, 18, Close);
    }
}

/// <summary>
/// ④ Event 25's dialog. The buttons are exactly the stored menu: a project the player was not offered has no button,
/// so the page cannot be talked into an answer the session would refuse. Closing keeps the menu open on purpose.
/// </summary>
public partial class TraineeEventDialogView : TraineeWindow
{
    public TraineeEventDialog Screen { get; init; } = null!;
    public Action<int> Chosen { get; init; } = _ => { };
    public Func<int, bool>? TryChoose { get; init; }
    public string? DialogHeading { get; init; }
    public string? PortraitCaption { get; init; }
    public string? OfficerName { get; init; }
    public ImmutableArray<TacticGridRow> TacticRows { get; init; } = [];
    public ImmutableArray<int> LearnedTactics { get; init; } = [];
    protected override string? TitleOverride => DialogHeading;
    public string? PortraitKey { get; init; }
    public string? OfficerNameKey { get; init; }
    public int OfficerId { get; init; }
    protected override Rect2 FrameBounds => new(164, 143, 1360, 978);
    protected override string? Subtitle => null;
    private readonly List<TraineeTrainingCard> _cards = [];
    private int? _selectedProject;

    protected override void Build()
    {
        Body.Visible = false;
        FullPortraitAt(RefRect(305, 273, 322, 480), PortraitKey, OfficerId);
        Plate("trainee-ui-dialogue-name", RefRect(307, 777, 318, 53));
        At(OfficerName ?? (OfficerNameKey is { } key ? Text(key) : $"#{OfficerId}"), RefRect(339, 787, 254, 38), TitleStyle)
            .HorizontalAlignment = HorizontalAlignment.Center;
        if (PortraitCaption is { } caption)
            At(caption, RefRect(307, 845, 318, 35), BodyStyle with { FontSize = 17 })
                .HorizontalAlignment = HorizontalAlignment.Center;

        if (!Screen.ShowsButtons)
        {
            At(Text(TraineeTextKeys.HistoryEmpty), RefRect(680, 366, 400, 40), BodyStyle);
            return;
        }
        var slots = new[]
        {
            RefRect(680, 242, 345, 150), RefRect(1045, 242, 345, 150),
            RefRect(680, 404, 345, 150), RefRect(1045, 404, 345, 150)
        };
        if (!TacticRows.IsEmpty)
        {
            At("已学兵法", RefRect(682, 570, 240, 38), HeadingStyle with { FontSize = 18 });
            TacticGrid(RefRect(680, 611, 706, 350), TacticRows, LearnedTactics, fontSize: 14);
        }
        var confirm = SkinButton(new Rect2(CardRect.End - new Vector2(151, 86), new Vector2(113, 49)),
            Text("trainee.action.confirm"), TraineeSkinButton.Variant.Confirm, 19, () =>
            {
                if (_selectedProject is not int project) return;
                if (TryChoose is { } submit)
                {
                    if (!submit(project)) return;
                }
                else Chosen(project);
                Close();
            });
        confirm.Name = "ConfirmTrainingProject";
        confirm.Disabled = true;
        int slot = 0;
        foreach (var choice in Screen.Choices)
        {
            if (slot >= slots.Length) break;
            int project = choice.Project;
            string label = choice.IsActing ? "听从导师安排" : Text(choice.LabelKey);
            string subtitle = Text(choice.HintKey);
            var card = new TraineeTrainingCard
            {
                Textures = Textures, Project = project, CardTitle = label, CardSubtitle = subtitle,
                Position = slots[slot].Position, Size = slots[slot].Size,
                Pressed = () =>
                {
                    _selectedProject = project;
                    confirm.Disabled = false;
                    foreach (var option in _cards)
                    {
                        option.Selected = option.Project == project;
                        option.QueueRedraw();
                    }
                }
            };
            _cards.Add(card);
            AddChild(card);
            slot++;
        }
    }
}
