using Godot;
using San9.Application.Presentation;
using San9.Core.Simulation;

namespace San9.Client.Godot.Diagnostics;

public partial class DebugPanel
{
    private sealed record TrainingControls(bool Child, OptionButton Pupil, OptionButton Event, Button Queue,
        Button Cancel, Label Status);
    private readonly List<TrainingControls> _trainingControls = [];

    private void BuildTrainingEventsDebug(VBoxContainer body)
    {
        body.AddChild(new HSeparator());
        Heading(body, "下一旬训练事件");
        Text(body, "选择已配师、没有待决选项的对象。每类可预约一次，预约仅在本次会话有效。", muted: true);
        AddTrainingControls(body, false, "小兵");
        AddTrainingControls(body, true, "子嗣");

        body.AddChild(new HSeparator());
        Heading(body, "每旬怀孕概率");
        Text(body, "仅替换本次会话的概率；配偶、孕期和冷却条件仍照常检查。", muted: true);
        var row = new HBoxContainer();
        body.AddChild(row);
        var chance = new SpinBox { MinValue = 0, MaxValue = 100, Step = .1, Value = 3, Suffix = "%" };
        row.AddChild(chance);
        void SetChance(int? value)
        {
            if (!Host.Session.SetPregnancyChanceDebug(value))
            {
                Feedback("无法设置。请在策略阶段重试。", error: true);
                return;
            }
            Feedback(value is int rate ? $"每旬怀孕概率已设为 {rate / 10.0:0.#}%。" : "已恢复默认怀孕概率。", error: false);
        }
        Action(row, "设定", () => SetChance((int)Math.Round(chance.Value * 10)));
        Action(row, "恢复默认", () => SetChance(null));
    }

    private void AddTrainingControls(VBoxContainer body, bool child, string label)
    {
        Heading(body, label);
        var filters = new HBoxContainer();
        body.AddChild(filters);
        var pupil = Options(filters);
        var events = Options(filters);
        foreach (int id in child ? TrainingEventDebug.ChildEvents : TrainingEventDebug.TraineeEvents)
            events.AddItem($"{id:D2}  {TraineeTexts.TrainingEventTitle(id)}", id);
        var actions = new HBoxContainer();
        body.AddChild(actions);
        var status = Text(body, "", muted: true);
        void Set(int? id)
        {
            if (!Host.Session.SetTrainingEventDebug(child, pupil.GetSelectedId(), id))
                Feedback("无法预约。请确认已配师、没有待决选项，并处于策略阶段。", error: true);
            RefreshTrainingEvents();
        }
        var queue = Action(actions, "预约下一旬", () => Set(events.GetSelectedId()));
        var cancel = Action(actions, "取消预约", () => Set(null));
        _trainingControls.Add(new(child, pupil, events, queue, cancel, status));
    }

    private void RefreshTrainingEvents()
    {
        var session = Host.Session;
        var snapshot = session.Snapshot;
        bool idle = !Host.IsSwitching && !Host.IsBlocked && Host.Hud.CanQuickSave;
        foreach (var row in _trainingControls)
        {
            var choices = row.Child
                ? snapshot.Simulation.VirtualChildren.Where(record => TrainingEventDebug.CanSchedule(snapshot, true, record.Id))
                    .Select(record => (record.Id, record.FullName)).ToArray()
                : session.Trainees.Where(record => TrainingEventDebug.CanSchedule(snapshot, false, record.OfficerId))
                    .Select(record => (record.OfficerId, session.Definitions.Officers.FirstOrDefault(p => p.Id == record.OfficerId)?.Name
                        ?? $"#{record.OfficerId}")).ToArray();
            if (row.Pupil.ItemCount != choices.Length || choices.Where((item, index) =>
                item.Item1 != row.Pupil.GetItemId(index) || item.Item2 != row.Pupil.GetItemText(index)).Any())
            {
                int selected = row.Pupil.GetSelectedId();
                row.Pupil.Clear();
                foreach (var (id, name) in choices) row.Pupil.AddItem(name, id);
                int index = Array.FindIndex(choices, item => item.Item1 == selected);
                if (index >= 0) row.Pupil.Select(index);
            }
            var pending = row.Child ? snapshot.Simulation.ChildTrainingDebug : snapshot.Simulation.TraineeTrainingDebug;
            row.Pupil.Disabled = !idle || choices.Length == 0;
            row.Event.Disabled = row.Pupil.Disabled;
            row.Queue.Disabled = row.Pupil.Disabled;
            row.Cancel.Disabled = !idle || pending is null;
            row.Status.Text = pending is null
                ? choices.Length == 0 ? "暂无可预约的培养对象。" : "暂无预约。"
                : $"下一旬将触发 #{pending.OfficerId} · {TraineeTexts.TrainingEventTitle(pending.EventId)}";
        }
    }
}
