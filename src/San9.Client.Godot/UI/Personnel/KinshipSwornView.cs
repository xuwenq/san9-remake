using Godot;
using San9.Application;

namespace San9.Client.Godot;

public partial class KinshipSwornView : KinshipPortraitPage
{
    public Action<int[]> ExecuteMany { get; init; } = _ => { };
    public Action<int>? BreakConfirm { get; init; }
    public Action<int> Break { get; init; } = _ => { };
    private KinshipPickerView? _picker;

    protected override string Heading => "结义";
    public Action<int> ChooseActor { get; init; } = _ => { };
    protected override string HelpText =>
        $"本势力在职、未行动且不在途的武将可发起，不限性别、相性和忠诚。每组最多五人。\n" +
        $"新成员须在职、不在途、无义兄弟且与组员无血缘。每人 {Overview.SwornCost:N0} 金，消耗发起人行动。\n" +
        "点击破誓按钮可解除关系，双方须同据点。不能逐出君主。";

    protected override void BuildPortraits()
    {
        Inset(new(48, 102, 928, 548));
        MakeSlot(76, "发起人", Overview.RulerId, PersonName(Overview.RulerName, Overview.RulerNameKey), Overview.RulerPortrait);
        Center(Layout, $"结义同伴　{Overview.SwornCount} / 4", new(396, 113, 254, 40), 22, new Color("e3c88c"));
        Layout.AddChild(KinshipChrome.Action(Textures, new(688, 114, 238, 40), "结义一览 · 更换发起人", 17, Browse));
        for (int i = 0; i < 4; i++)
        {
            float x = 385 + i % 2 * 285, y = 168 + i / 2 * 181;
            Inset(new(x, y, 276, 170), true);
            if (i >= Overview.Sworn.Length)
            {
                Center(Layout, "空席", new(x, y + 32, 276, 42), 23, new Color("b9a582"));
                Layout.AddChild(KinshipChrome.Action(Textures, new(x + 60, y + 88, 156, 38), "选择武将", 16, SelectSeat));
                continue;
            }
            var person = Overview.Sworn[i];
            // 先画边框再画头像，与武将情报/发起人槽一致：头像盖住边框内侧，只露出 4px 细边，
            // 否则 17px 的九宫格边框会盖在头像上，只露出中间一部分面容。
            Layout.AddChild(new NinePatchRect { Position = new(x + 11, y + 20), Size = new(104, 128), DrawCenter = false,
                Texture = Textures.Get("detail-portrait-frame", this), PatchMarginLeft = 17, PatchMarginRight = 17,
                PatchMarginTop = 17, PatchMarginBottom = 17, MouseFilter = MouseFilterEnum.Ignore });
            Layout.AddChild(new AsyncPortrait { Service = Service, Role = person.PortraitKey,
                View = San9.Content.Images.PortraitView.Face, Position = new(x + 15, y + 24), Size = new(96, 120), MouseFilter = MouseFilterEnum.Ignore });
            Center(Layout, PersonName(person.Name, person.NameKey), new(x + 118, y + 23, 145, 36), 21);
            Center(Layout, $"忠诚　{person.Loyalty}", new(x + 118, y + 63, 145, 28), 16, new Color("e3c88c"));
            Layout.AddChild(KinshipChrome.Action(Textures, new(x + 137, y + 102, 108, 36), "破誓", 16, () => ManageOath(person), cancel: true));
        }
        Center(Layout, $"每人 {Overview.SwornCost:N0} 金　·　消耗发起人本旬行动", new(385, 535, 560, 34), 17);
        Center(Layout, Overview.RulerCanAct ? "可一次选择多名武将共同结义" : "发起人本旬无法行动，可在一览中更换",
            new(385, 575, 560, 34), 16, new Color("dbc294"));
    }

    private void Browse()
    {
        var dialog = Roster("结义一览 · 点击成员切换发起人");
        var body = new VBoxContainer();
        var search = new LineEdit { PlaceholderText = "搜索武将姓名", CustomMinimumSize = new(0, 38) };
        var scroll = new ScrollContainer { CustomMinimumSize = new(720, 420) };
        var rows = new VBoxContainer();
        dialog.AddChild(body); body.AddChild(search); body.AddChild(scroll); scroll.AddChild(rows);
        var world = Session.Snapshot;
        var people = world.Officers.Where(o => o.OwnerId == Overview.ForceId && o.IsServing).OrderBy(o => o.Id).ToArray();
        var groups = people.GroupBy(o => string.Join(",", (o.Relations ?? [])
            .Where(r => r.Kind == San9.Core.Domain.OfficerRelationKind.SwornBrother).Select(r => r.OtherId).Append(o.Id).Order()))
            .OrderByDescending(g => g.Key.Contains(',')).ToArray();
        foreach (var group in groups)
        {
            var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); rows.AddChild(row);
            row.AddChild(new Label { Text = group.Key.Contains(',') ? "已结义" : "未结义" });
            var names = new List<string>();
            foreach (var o in group)
            {
                var identity = Session.View.Officers.FirstOrDefault(p => p.Id == o.Id);
                string name = identity is null ? $"武将{o.Id}" : Texts.Resolve(identity.NameKey);
                names.Add(name);
                var pick = new Button { Text = name + (o.Acted ? "·已动" : ""), CustomMinimumSize = new(116, 38) };
                pick.Pressed += () => { dialog.Hide(); ChooseActor(o.Id); };
                row.AddChild(pick);
            }
            search.TextChanged += query => row.Visible = names.Any(name => name.Contains(query.Trim()));
        }
        dialog.VisibilityChanged += () => { if (!dialog.Visible) dialog.QueueFree(); };
        AddChild(dialog); dialog.PopupCentered(new(790, 570));
    }

    private void ManageOath(KinshipPersonView person)
    {
        if (!Overview.RulerCanAct) { Notice("发起人本旬无法行动。"); return; }
        var candidate = Session.KinshipCandidates(Overview.ForceId, "break", Overview.RulerId).FirstOrDefault(c => c.OfficerId == person.Id);
        if (candidate is { Eligible: true }) AskBreak(person);
        else Notice(candidate?.Reason is { Length: > 0 } reason ? reason : "当前无法破誓。");
    }

    private void SelectSeat()
    {
        if (!Overview.SwornEnabled) Notice("结义功能已关闭。");
        else if (!Overview.RulerCanAct) Notice("发起人本旬无法行动，请下旬再试。");
        else OpenPicker();
    }

    private void OpenPicker()
    {
        if (_picker is not null) return;
        var candidates = Session.KinshipCandidates(Overview.ForceId, "sworn", Overview.RulerId);
        if (candidates.IsDefaultOrEmpty) { Notice("当前没有候选武将。"); return; }
        int remaining = Overview.SwornRemaining;
        if (remaining == 0) return;
        var ruler = Session.Snapshot.Officers.FirstOrDefault(o => o.Id == Overview.RulerId);
        _picker = new KinshipPickerView
        {
            Title = "选择结义对象",
            PromptText = remaining > 1
                ? "可一次选择多名对象，共同结义；未选中时「决定」不可用。"
                : "选择一个对象结义；未选中时「决定」不可用。",
            MaxSelection = remaining,
            GroupReason = Session.KinshipSwornGroupReason(Overview.ForceId, Overview.RulerId),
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
                if (candidate is not null) AskExecute([id]);
            },
            SelectedMany = ids =>
            {
                ClosePicker();
                var chosen = candidates.Where(c => ids.Contains(c.OfficerId)).ToArray();
                if (chosen.Length > 0) AskExecute(chosen.Select(c => c.OfficerId).ToArray(), chosen);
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

    internal void OpenPickerPreview() => OpenPicker();

    private void AskExecute(int[] targetIds, KinshipCandidateView[]? chosen = null)
    {
        chosen ??= targetIds.Select(id => Session.KinshipCandidates(Overview.ForceId, "sworn", Overview.RulerId)
            .FirstOrDefault(c => c.OfficerId == id)).Where(c => c is not null).Select(c => c!).ToArray();
        string names = string.Join("、", chosen.Select(c => PersonName(c.Name, c.NameKey)));
        int cost = Overview.SwornCost * targetIds.Length;
        int remaining = Overview.SwornRemaining;
        KinshipConfirmView view = null!;
        view = new KinshipConfirmView
        {
            Mode = "sworn",
            Overview = Overview, Texts = Texts, Textures = Textures,
            DisplayTitle = targetIds.Length > 1 ? "确认共同结义" : "确认结义",
            TargetName = names,
            Cost = cost,
            BodyText = $"与 {names} 结为义兄弟。\n\n" +
                $"{cost:N0} 金，使用 {targetIds.Length} / {remaining} 个空席。\n" +
                "消耗发起人本旬行动。同组武将同队出征时更容易连携。",
            ConfirmAction = () =>
            {
                view.CloseNow();
                ExecuteMany(targetIds);
            },
            Closed = () => { }
        };
        AddChild(view);
    }

    private void AskBreak(KinshipPersonView person)
    {
        if (BreakConfirm is not null)
        {
            BreakConfirm(person.Id);
            return;
        }
        var dialog = new ConfirmationDialog
        {
            Theme = GameDialogTheme.Create(this),
            Title = "确认破誓",
            DialogText = $"与 {person.Name} 破誓后，对方将转为在野，并在 10 年内不得仕于本势力。\n" +
                "同组其他义兄弟忠诚 −5，关系不可恢复。",
            OkButtonText = "确认破誓",
            CancelButtonText = "取消"
        };
        dialog.Confirmed += () => Break(person.Id);
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(420, 170));
    }

}
