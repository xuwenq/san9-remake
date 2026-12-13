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
    protected override string HelpText =>
        "结义对象须为本势力在职、同性、非血亲的武将，且不在途、未被俘。忠诚至少 85，相性距离至多 30。\n" +
        $"双方最多各有两位义兄弟。每人 {Overview.SwornCost:N0} 金，消耗君主本旬行动。结义后双方忠诚 +10，同队出征更容易发动兵法连携。";

    protected override void BuildPortraits()
    {
        Ruler(63);
        for (int seat = 0; seat < 2; seat++)
        {
            float x = 374 + 311 * seat;
            if (seat < Overview.Sworn.Length)
            {
                var person = Overview.Sworn[seat];
                MakeSlot(x, "义兄弟", person.Id, PersonName(person.Name, person.NameKey), person.PortraitKey,
                    () => ManageOath(person), "查看义兄弟关系");
            }
            else
                MakeSlot(x, "义兄弟", null, null, null, SelectSeat).Name = "VacantSeat" + seat;
        }
    }

    private void ManageOath(KinshipPersonView person)
    {
        var candidate = Session.KinshipCandidates(Overview.ForceId, "break").FirstOrDefault(c => c.OfficerId == person.Id);
        if (candidate is { Eligible: true }) AskBreak(person);
        else Notice(candidate?.Reason is { Length: > 0 } reason ? reason : "当前无法破誓。");
    }

    private void SelectSeat()
    {
        if (!Overview.SwornEnabled) Notice("结义功能已关闭。");
        else if (!Overview.RulerCanAct) Notice("君主本旬无法行动，请下旬再试。");
        else OpenPicker();
    }

    private void OpenPicker()
    {
        if (_picker is not null) return;
        var candidates = Session.KinshipCandidates(Overview.ForceId, "sworn");
        if (candidates.IsDefaultOrEmpty) { Notice("当前没有候选武将。"); return; }
        int remaining = Math.Min(2, Math.Max(0, 2 - Overview.SwornCount));
        if (remaining == 0) return;
        var ruler = Session.Snapshot.Officers.FirstOrDefault(o => o.Id == Overview.RulerId);
        _picker = new KinshipPickerView
        {
            Title = "选择结义对象",
            PromptText = remaining > 1
                ? "可一次选择两名对象，共同结义；未选中时「决定」不可用。"
                : "选择一个对象结义；未选中时「决定」不可用。",
            MaxSelection = remaining,
            GroupReason = Session.KinshipSwornGroupReason(Overview.ForceId),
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
        chosen ??= targetIds.Select(id => Session.KinshipCandidates(Overview.ForceId, "sworn")
            .FirstOrDefault(c => c.OfficerId == id)).Where(c => c is not null).Select(c => c!).ToArray();
        string names = string.Join("、", chosen.Select(c => PersonName(c.Name, c.NameKey)));
        int cost = Overview.SwornCost * targetIds.Length;
        int remaining = Math.Max(0, 2 - Overview.SwornCount);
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
                "消耗君主本旬行动。同组武将同队出征时更容易连携。",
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
