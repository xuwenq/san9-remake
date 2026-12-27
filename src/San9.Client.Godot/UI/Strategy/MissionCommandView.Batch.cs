using Godot;
using San9.Application.Presentation;
using San9.Core.Simulation;

namespace San9.Client.Godot;

public partial class MissionCommandView
{
    private sealed record BatchRow(BatchTarget Target, CheckBox Select, OptionButton Kind, OptionButton Officer, Label Status)
    {
        public UnitStrategyKind Strategy => Kind.Selected == 0 ? UnitStrategyKind.FalseReport : UnitStrategyKind.Disorder;
        public StrategyPick? Locked;
        public StrategyPick? Assigned;
        public StrategyPick[] Candidates = [];
    }

    private void OpenBatch()
    {
        var plan = new BatchStrategy(Session, Draft);
        if (!plan.Current || plan.Targets.Count == 0) { Notice("当前没有可施计的敌军。"); return; }
        var panel = new PanelContainer { Position = new(24, 65), Size = new(976, 638),
            Theme = CompanionPanelStyle.Create(GetThemeFont("font")), MouseFilter = MouseFilterEnum.Stop };
        panel.AddThemeStyleboxOverride("panel", CompanionPanelStyle.Card());
        var body = new VBoxContainer(); panel.AddChild(body);
        body.AddThemeConstantOverride("separation", 10);
        var view = Draft.View;
        var units = view.World.Units.ToDictionary(x => x.Id);
        var officers = view.Officers.ToDictionary(o => o.Id, o => Texts.Resolve(o.NameKey));
        var places = view.Settlements.ToDictionary(s => s.Id, s => s.ResolveName(Texts));
        var forces = view.Forces.ToDictionary(x => x.Id, x => Texts.Resolve(x.NameKey));
        body.AddChild(new Label { Text = $"批量计略 · {places[Draft.Home.Id]}　可用武将 {Draft.Actors.Length} 人　｜　攻打我方设施的敌军优先，其余按预计抵达时间排序" });
        var tools = new HBoxContainer(); body.AddChild(tools);
        var late = new CheckBox { Text = "允许迟到" };
        var duplicate = new CheckBox { Text = "允许重复派计" };
        var reserved = new HashSet<int>();
        var rows = new List<BatchRow>();
        var grid = new GridContainer { Columns = 9 };
        grid.AddThemeConstantOverride("h_separation", 6);
        var scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddChild(scroll); scroll.AddChild(grid);
        var summary = new Label(); body.AddChild(summary);
        body.AddChild(new Label { Text = "选将即锁定，选「自动」解锁。○ 军师看好，× 不看好。抵达未知时仍可派遣，结果以实际结算为准。" });
        var footer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End }; body.AddChild(footer);
        var execute = new Button { Text = "确认派遣" };
        Label Cell(string text, int width)
        {
            var cell = new Label { Text = text, TooltipText = text, CustomMinimumSize = new(width, 32),
                ClipText = true, VerticalAlignment = VerticalAlignment.Center };
            grid.AddChild(cell); return cell;
        }
        void ActionButton(HBoxContainer parent, string title, Action action)
        {
            var button = new Button { Text = title }; button.Pressed += action; parent.AddChild(button);
        }
        bool Delayed(BatchRow row, StrategyPick pick) => row.Target.Days is > 0 && pick.Days > row.Target.Days.Value;
        void Refresh()
        {
            if (!plan.Current) { execute.Disabled = true; summary.Text = "战局已变化，请重新打开。"; return; }
            foreach (var row in rows)
            {
                bool sent = !duplicate.ButtonPressed && plan.InFlight(row.Target.Id, row.Strategy);
                var pool = sent ? Array.Empty<StrategyPick>() : plan.Options(row.Target.Id, row.Strategy);
                row.Candidates = pool.Where(p => !reserved.Contains(p.Actor) && (late.ButtonPressed || !Delayed(row, p))).OrderBy(p => Delayed(row, p)).ToArray();
                row.Select.Disabled = row.Candidates.Length == 0;
                if (row.Select.Disabled) row.Select.SetPressedNoSignal(false);
                if (!row.Select.ButtonPressed || !row.Candidates.Contains(row.Locked)) row.Locked = null;
                row.Status.Text = sent ? "已派同计" : pool.Count == 0 ? "不符条件" :
                    pool.All(p => reserved.Contains(p.Actor)) ? "武将已保留" : row.Select.Disabled ? "来不及" : "—";
                row.Status.TooltipText = row.Select.Disabled ? row.Status.Text : "";
            }
            var chosen = rows.Where(r => r.Select.ButtonPressed).ToArray();
            var locks = chosen.Select(r => r.Locked).OfType<StrategyPick>().ToArray();
            var matched = BatchStrategy.Match(chosen.Select(r => r.Candidates).ToArray(), locks);
            foreach (var row in rows)
            {
                row.Assigned = matched.GetValueOrDefault(row.Target.Id);
                var picker = row.Officer;
                picker.Clear(); picker.AddItem("自动", 0);
                foreach (var p in row.Candidates)
                {
                    int index = picker.ItemCount;
                    picker.AddItem($"{officers[p.Actor]} {p.Days}天 {MissionDraft.AdviceSymbol(p.Opinion)}", index);
                    picker.SetItemDisabled(index, locks.Any(l => l.Unit != p.Unit && l.Actor == p.Actor));
                    if (row.Locked == p) picker.Select(index);
                }
                picker.Disabled = row.Select.Disabled;
                if (row.Assigned is { } pick)
                {
                    if (row.Locked is null) picker.SetItemText(0, $"自动 · {officers[pick.Actor]}");
                    row.Status.Text = $"{pick.Days}天 {MissionDraft.AdviceSymbol(pick.Opinion)}" + (Delayed(row, pick) ? " 迟到" : "");
                }
                else if (row.Select.ButtonPressed) row.Status.Text = "人手不足";
                row.Status.Modulate = row.Assigned is { } p1 && Delayed(row, p1) ? new Color("ffb45c") : Colors.White;
            }
            summary.Text = $"已选 {chosen.Length} 队　匹配 {matched.Count} 人　未匹配 {chosen.Length - matched.Count} 队　手动锁定 {locks.Length} 人";
            execute.Disabled = matched.Count == 0;
        }
        void Select(Func<BatchRow, bool> predicate)
        {
            foreach (var row in rows) row.Select.SetPressedNoSignal(!row.Select.Disabled && predicate(row));
            Refresh();
        }
        void ChangeAll(int index)
        {
            foreach (var row in rows) row.Kind.Select(index);
            Refresh();
        }
        ActionButton(tools, "全选可用", () => Select(_ => true));
        ActionButton(tools, "攻本城", () => Select(r => r.Target.Destination == Draft.Home.Id));
        ActionButton(tools, "本旬抵达", () => Select(r => r.Target.Days is <= 10));
        ActionButton(tools, "清空", () => Select(_ => false));
        ActionButton(tools, "全伪报", () => ChangeAll(0));
        ActionButton(tools, "全扰乱", () => ChangeAll(1));
        tools.AddChild(late); tools.AddChild(duplicate);
        late.Toggled += _ => Refresh(); duplicate.Toggled += _ => Refresh();
        Cell("选", 36); Cell("主将", 105); Cell("势力", 90); Cell("兵力", 76); Cell("攻向", 100);
        Cell("敌抵达", 76); Cell("计略", 82); Cell("执行武将", 178); Cell("施计 / 建议", 115);
        foreach (var target in plan.Targets)
        {
            var unit = units[target.Id];
            var select = new CheckBox(); grid.AddChild(select);
            Cell(officers.GetValueOrDefault(unit.CommanderId ?? -1, $"部队{unit.Id}"), 105);
            Cell(forces.GetValueOrDefault(unit.OwnerId, "未知"), 90); Cell($"{unit.Soldiers:N0}", 76);
            Cell(places.GetValueOrDefault(target.Destination ?? -1, "—"), 100);
            Cell(target.Days is int days ? $"{days}天" : "未知", 76);
            var kind = new OptionButton(); kind.AddItem("伪报"); kind.AddItem("扰乱");
            kind.Select(Draft.Kind == "disorder" ? 1 : 0); grid.AddChild(kind);
            var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new(178, 36) }; grid.AddChild(picker);
            var row = new BatchRow(target, select, kind, picker, Cell("", 115)); rows.Add(row);
            select.Toggled += _ => Refresh(); kind.ItemSelected += _ => Refresh();
            picker.ItemSelected += index =>
            {
                row.Locked = index == 0 ? null : row.Candidates[(int)index - 1];
                select.SetPressedNoSignal(true); Refresh();
            };
        }
        var reserve = new MenuButton { Text = "保留武将", TooltipText = "勾选的武将不参与本次派遣" };
        var menu = reserve.GetPopup();
        menu.HideOnCheckableItemSelection = false;
        foreach (int id in Draft.Actors) menu.AddCheckItem(officers[id], id);
        menu.IdPressed += value =>
        {
            int id = (int)value;
            if (!reserved.Add(id)) reserved.Remove(id);
            menu.SetItemChecked(menu.GetItemIndex(id), reserved.Contains(id));
            reserve.Text = $"保留武将（{reserved.Count}）";
            Refresh();
        };
        footer.AddChild(reserve);
        ActionButton(footer, "清除锁定并重配", () => { foreach (var r in rows) r.Locked = null; Refresh(); });
        ActionButton(footer, "返回", CloseChild);
        footer.AddChild(execute); CompanionPanelStyle.Primary(execute);
        execute.Pressed += () =>
        {
            execute.Disabled = true;
            var picks = rows.Select(r => r.Assigned).OfType<StrategyPick>().ToArray();
            var results = plan.Dispatch(picks);
            int accepted = results.Count(r => r.Rejection == CommandRejection.None);
            int selected = rows.Count(r => r.Select.ButtonPressed);
            var failures = results.Where(r => r.Rejection != CommandRejection.None)
                .Select(r => $"{officers[r.Pick.Actor]}：{CommandFailureText.Describe(Texts, r.Rejection)}").Take(3);
            BatchFinished($"已派遣 {accepted} 人，未派遣 {selected - accepted} 队。" +
                (results.Count < picks.Length ? "战局变化，已停止。" : "") + string.Join("\n", failures.Prepend("")));
        };
        ReplaceChild(panel);
        Refresh();
    }
}
