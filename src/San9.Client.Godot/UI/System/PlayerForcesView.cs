using System.Collections.Immutable;
using Godot;
using San9.Application;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>
/// 选择由玩家控制的势力（可多选）。全托管（没有任何玩家势力）时也可打开并收回控制权；
/// 切换只在稳定战略边界生效，自动推进尚未停下时先提示并等待本旬结算结束。
/// </summary>
public partial class PlayerForcesView : Control
{
    public GameSession Session { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    public Func<ImmutableArray<int>, string?> Submit { get; init; } = null!;
    private readonly Dictionary<int, Button> _toggles = [];
    private Button _confirm = null!;
    private Label _status = null!;
    private bool _submitting;
    private bool? _lastCanChange;
    private string? _lastStatus;

    public override void _Ready()
    {
        Size = new(1024, 768);
        MouseFilter = MouseFilterEnum.Stop;
        Theme = GameDialogTheme.Create(this);
        AddChild(new ColorRect { Color = new(0, 0, 0, .45f), Size = Size, MouseFilter = MouseFilterEnum.Ignore });
        var panel = new PanelContainer { Position = new(202, 114), Size = new(620, 540) };
        var style = KinshipChrome.Box(new Color("191f24"), new Color("b49560"));
        style.ContentMarginLeft = style.ContentMarginRight = style.ContentMarginTop = style.ContentMarginBottom = 18;
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 10);
        panel.AddChild(root);
        var title = new Label { Text = "选择玩家势力" };
        title.AddThemeFontSizeOverride("font_size", 23);
        title.AddThemeColorOverride("font_color", new Color("f3e5bf"));
        root.AddChild(title);
        var note = new Label
        {
            Text = "勾选由玩家控制的势力（可多选），确定后立即生效。\n全托管（全部交给电脑）后也可在这里收回控制权。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        note.AddThemeFontSizeOverride("font_size", 15);
        note.AddThemeColorOverride("font_color", new Color("d6c8a8"));
        root.AddChild(note);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _status.AddThemeFontSizeOverride("font_size", 15);
        _status.AddThemeColorOverride("font_color", new Color("eac587"));
        root.AddChild(_status);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(0, 318), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        root.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(list);
        var current = Session.Snapshot.Simulation.Controls
            .Where(control => control.Kind == ControllerKind.Player).Select(control => control.ForceId).ToHashSet();
        var views = Session.View.Forces.ToDictionary(force => force.Id);
        var seats = Session.Snapshot.Simulation.Controls.Select(control => control.ForceId).ToHashSet();
        foreach (var force in Session.Snapshot.Forces
            .Where(force => !force.IsDormant && !force.IsEliminated && !force.IsBarbarian && seats.Contains(force.Id))
            .OrderBy(force => force.Id))
        {
            int id = force.Id;
            string name = views.TryGetValue(id, out var view) ? Texts.Resolve(view.NameKey) : $"势力 {id}";
            string ruler = force.LeaderId is int leader &&
                Session.View.Officers.FirstOrDefault(officer => officer.Id == leader) is { } leaderView
                ? "　君主：" + Texts.Resolve(leaderView.NameKey) : "";
            var toggle = new Button
            {
                Text = (current.Contains(id) ? "★ " : "") + name + ruler,
                ToggleMode = true, ButtonPressed = current.Contains(id),
                Alignment = HorizontalAlignment.Left, CustomMinimumSize = new(0, 38),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                MouseDefaultCursorShape = Control.CursorShape.PointingHand
            };
            toggle.Toggled += _ => { if (!_submitting) RefreshState(); };
            list.AddChild(toggle);
            _toggles[id] = toggle;
        }
        if (_toggles.Count == 0)
            list.AddChild(new Label { Text = "当前没有可选择控制权的势力。" });
        var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End };
        actions.AddThemeConstantOverride("separation", 14);
        root.AddChild(actions);
        var cancel = new Button { Text = "返回", CustomMinimumSize = new(110, 40) };
        cancel.Pressed += () => { if (!_submitting) Closed(); };
        _confirm = new Button { Text = "确定", CustomMinimumSize = new(110, 40) };
        _confirm.Pressed += Confirm;
        actions.AddChild(cancel); actions.AddChild(_confirm);
        RefreshState();
    }

    public override void _Process(double delta)
    {
        if (_submitting) return;
        bool canChange = Session.CanChangeForceControl;
        if (_lastCanChange != canChange) RefreshState();
    }

    private ImmutableArray<int> Selected() =>
        [.. _toggles.Where(pair => pair.Value.ButtonPressed).Select(pair => pair.Key).Order()];

    private ImmutableArray<int> CurrentPlayerForces() =>
        [.. Session.Snapshot.Simulation.Controls.Where(control => control.Kind == ControllerKind.Player)
            .Select(control => control.ForceId).Order()];

    private void RefreshState()
    {
        bool canChange = Session.CanChangeForceControl;
        _lastCanChange = canChange;
        bool changed = !Selected().SequenceEqual(CurrentPlayerForces());
        string status = _submitting ? "正在切换…"
            : !canChange ? "电脑势力正在自动行动，将在本旬结算结束后自动停下，请稍候…"
            : !changed ? "请勾选要由玩家控制的势力（至少保留或收回一个也可全不选=全托管）。"
            : Selected().IsEmpty ? "全部势力将交给电脑托管（全托管）。"
            : $"将控制 {Selected().Length} 个势力：{string.Join("、", Selected().Select(ForceName))}";
        if (status != _lastStatus) { _lastStatus = status; _status.Text = status; }
        _confirm.Disabled = _submitting || !canChange || !changed;
        foreach (var toggle in _toggles.Values) toggle.Disabled = _submitting;
    }

    private string ForceName(int id) =>
        Session.View.Forces.FirstOrDefault(force => force.Id == id) is { } view
            ? Texts.Resolve(view.NameKey) : $"势力 {id}";

    private void Confirm()
    {
        if (_submitting || !Session.CanChangeForceControl) { RefreshState(); return; }
        var selected = Selected();
        if (selected.SequenceEqual(CurrentPlayerForces())) { RefreshState(); return; }
        _submitting = true;
        _lastCanChange = null;
        RefreshState();
        string? error = Submit(selected);
        if (error is null) return;
        _submitting = false;
        _lastCanChange = null;
        RefreshState();
        _status.Text = error;
        _lastStatus = error;
    }
}
