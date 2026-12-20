using Godot;
using San9.Application;

namespace San9.Client.Godot;

public partial class KinshipMarriageView : KinshipPortraitPage
{
    public Action<int> Execute { get; init; } = _ => { };
    public Action<int, int>? MarriageConfirm { get; init; }
    public int InitialSpouseIndex { get; init; }
    private KinshipPickerView? _picker;
    private Control? _spouseSlot;
    private int _spouseIndex;
    private Button _previous = null!, _next = null!;
    private Control _weddingBadge = null!;
    private Label _pageNumber = null!;
    private int PageCount => Math.Max(1, Overview.Spouses.Length + (Overview.MarriageSpouseRemaining > 0 ? 1 : 0));

    protected override string Heading => "婚姻";
    protected override string HelpText =>
        $"当前爵位：{Overview.MarriageRankName}　上限 {Overview.MarriageSpouseLimit} 位　剩余 {Overview.MarriageSpouseRemaining} 席\n" +
        "各爵位配偶上限（位）\n" +
        string.Join("\n", Overview.MarriageRankLimits.Chunk(3)
            .Select(row => string.Join("　", row.Select(rank => $"{rank.Name} {rank.Limit}")))) + "\n" +
        "晋爵后按新爵位的上限开放席位。剧本预设配偶可能超过上限，仍会列出并占用席位。\n" +
        "男性君主可点击空席，选择本势力在职、未婚、非血亲的异性武将。对象须未被俘、未在途。\n" +
        $"下次婚礼需 {Overview.NextMarriageCost:N0} 金，每婚一次加 {Overview.MarriageCostStep:N0} 金（含已故配偶）。亡配偶腾出席位，婚礼消耗君主本旬行动。";

    protected override void BuildPortraits()
    {
        Inset(new(64, 102, 896, 548));
        Inset(new(100, 664, 740, 56), true);
        Center(Layout, $"{Overview.MarriageRankName}　　配偶 {Overview.Spouses.Length} / {Overview.MarriageSpouseLimit}　　空席 {Overview.MarriageSpouseRemaining}　　下次婚礼 {Overview.NextMarriageCost:N0} 金",
            new(110, 675, 720, 34), 18, new Color("f2d8a6"));
        Ruler(190);
        Layout.AddChild(KinshipChrome.Action(Textures, new(426, 110, 172, 42),
            "配偶一览", 18, OpenRoster));
        _weddingBadge = KinshipChrome.Surface(new(488, PortraitTop + 146, 48, 49), new Color("542523"), new Color("9d7046"));
        Layout.AddChild(_weddingBadge);
        Center(_weddingBadge, "囍", new(0, 0, 48, 49), 31, new Color("e6be74"));
        _previous = AddPageArrow("PreviousSpouse", "上一席", 112, -1);
        _next = AddPageArrow("NextSpouse", "下一席", 844, 1);
        _pageNumber = Center(Layout, "", new(452, 580, 120, 32), 22, new Color("dbc294"));
        _pageNumber.Name = "SpousePageNumber";
        _spouseIndex = Math.Clamp(InitialSpouseIndex, 0, PageCount - 1);
        ShowSpouse();
    }

    private Button AddPageArrow(string name, string hint, float x, int step)
    {
        var button = new Button
        {
            Name = name, Position = new(x, PortraitTop + 184), Size = new(68, 46),
            TooltipText = hint, MouseDefaultCursorShape = CursorShape.PointingHand
        };
        button.AddThemeStyleboxOverride("normal", KinshipChrome.Box(new Color("3d2a1c"), new Color("95734f")));
        button.AddThemeStyleboxOverride("hover", KinshipChrome.Box(new Color("503825"), new Color("b68f60")));
        button.AddThemeStyleboxOverride("pressed", KinshipChrome.Box(new Color("302016"), new Color("95734f")));
        button.AddThemeStyleboxOverride("focus", KinshipChrome.Box(Colors.Transparent, new Color("d7b477")));

        var arrow = new Node2D { Position = new(34, 23) };
        Vector2[] points = [new(10 * step, 0), new(-8 * step, -10), new(-8 * step, 10)];
        arrow.Draw += () => arrow.DrawColoredPolygon(points, new Color("ddbe87"));
        button.AddChild(arrow);
        button.Pressed += () => StepSpouse(step);
        Layout.AddChild(button);
        return button;
    }

    private void StepSpouse(int delta)
    {
        int index = _spouseIndex + delta;
        if (index < 0 || index >= PageCount) return;
        _spouseIndex = index;
        ShowSpouse();
    }

    private void ShowSpouse()
    {
        if (_spouseSlot is not null)
        {
            Layout.RemoveChild(_spouseSlot);
            _spouseSlot.QueueFree();
        }
        var spouse = _spouseIndex < Overview.Spouses.Length ? Overview.Spouses[_spouseIndex] : null;
        _spouseSlot = MakeSlot(554, "配偶", spouse?.Id, spouse is null ? null :
            PersonName(spouse.Name, spouse.NameKey), spouse?.PortraitKey,
            spouse is null ? SelectSpouse : null, "选择婚姻对象");
        _spouseSlot.Name = "SpouseSlot";
        _weddingBadge.Visible = spouse is not null;
        _previous.Visible = _spouseIndex > 0;
        _next.Visible = _spouseIndex < PageCount - 1;
        _pageNumber.Text = $"{_spouseIndex + 1} / {PageCount}";
    }

    private void OpenRoster()
    {
        var dialog = Roster($"配偶一览 · 剩余 {Overview.MarriageSpouseRemaining} 席");
        var scroll = new ScrollContainer { CustomMinimumSize = new(530, 390) };
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 7);
        dialog.AddChild(scroll);
        scroll.AddChild(rows);
        void Jump(int index)
        {
            dialog.Hide();
            _spouseIndex = index;
            ShowSpouse();
        }
        if (Overview.MarriageSpouseRemaining > 0 && !Overview.RulerIsFemale)
        {
            var invite = new Button { Text = $"前往迎娶空席 · {Overview.NextMarriageCost:N0} 金" };
            invite.Pressed += () => Jump(Overview.Spouses.Length);
            rows.AddChild(invite);
        }
        int index = 0;
        foreach (var spouse in Overview.Spouses.Concat(Overview.LateSpouses))
        {
            int page = index++;
            bool late = page >= Overview.Spouses.Length;
            var officer = Session.Snapshot.Officers.First(o => o.Id == spouse.Id);
            string? place = Session.View.Settlements.FirstOrDefault(s => s.Id == officer.SettlementId)?.NameKey;
            string status = late ? "已故 · 不占席" : officer.Status == San9.Core.Domain.OfficerStatus.Captive ? "被俘" :
                officer.UnitId is not null ? "出征" : place is null ? "在外" : Texts.Resolve(place);
            var line = new HBoxContainer();
            rows.AddChild(line);
            line.AddChild(new AsyncPortrait { Service = Service, Role = spouse.PortraitKey,
                View = San9.Content.Images.PortraitView.Face, CustomMinimumSize = new(48, 60),
                IsDeceased = () => late, MouseFilter = MouseFilterEnum.Ignore });
            var row = new Button { Text = $"{page + 1}　{PersonName(spouse.Name, spouse.NameKey)}　{status}" +
                (late ? "" : $"　忠诚 {spouse.Loyalty}"), Disabled = late, SizeFlagsHorizontal = SizeFlags.ExpandFill };
            if (!late) row.Pressed += () => Jump(page);
            line.AddChild(row);
        }
        dialog.VisibilityChanged += () => { if (!dialog.Visible) dialog.QueueFree(); };
        AddChild(dialog);
        dialog.PopupCentered(new(580, 490));
    }

    private void SelectSpouse()
    {
        if (!Overview.MarriageEnabled) Notice("婚姻功能已关闭。");
        else if (Overview.RulerIsFemale) Notice("只有男性君主可以发起婚姻。");
        else if (Overview.MarriageSpouseRemaining == 0) Notice("配偶名额已满。");
        else if (!Overview.RulerCanAct) Notice("君主本旬无法行动，请下旬再试。");
        else OpenPicker();
    }

    internal void OpenPickerPreview() => OpenPicker();

    private void OpenPicker()
    {
        if (_picker is not null) return;
        var candidates = Session.KinshipCandidates(Overview.ForceId, "marriage");
        if (candidates.IsDefaultOrEmpty) { Notice("当前没有候选武将。"); return; }
        var ruler = Session.Snapshot.Officers.FirstOrDefault(o => o.Id == Overview.RulerId);
        _picker = new KinshipPickerView
        {
            Title = "选择婚姻对象",
            Texts = Texts,
            Service = Service,
            Textures = Textures,
            Session = Session,
            Candidates = candidates.ToArray(),
            RulerAffinity = ruler?.Affinity ?? 0,
            Selected = id =>
            {
                ClosePicker();
                var candidate = candidates.FirstOrDefault(c => c.OfficerId == id);
                if (candidate is not null) AskExecute(candidate);
            },
            Closed = ClosePicker
        };
        Layout.Hide();
        AddChild(_picker);
    }

    private void ClosePicker()
    {
        if (_picker is null) return;
        RemoveChild(_picker);
        _picker.QueueFree();
        _picker = null;
        Layout.Show();
    }

    private void AskExecute(KinshipCandidateView candidate)
    {
        if (MarriageConfirm is not null)
        {
            MarriageConfirm(candidate.OfficerId, _spouseIndex);
            return;
        }
        string name = PersonName(candidate.Name, candidate.NameKey);
        var dialog = new ConfirmationDialog
        {
            Theme = GameDialogTheme.Create(this),
            Title = "确认婚姻",
            DialogText = $"迎娶 {name}。\n费用 {Overview.NextMarriageCost} 金；配偶忠诚锁定 255，君主身故后不改嫁。",
            OkButtonText = "确认婚姻",
            CancelButtonText = "取消"
        };
        dialog.Confirmed += () => Execute(candidate.OfficerId);
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(440, 180));
    }

}
