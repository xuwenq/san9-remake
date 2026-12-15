using Godot;
using San9.Application.Presentation;

namespace San9.Client.Godot;

/// <summary>Per-tactic cooldown overrides for one officer. Unchecked rows keep the authored interval (plus trait deltas);
/// checked rows replace it (0 = no cooldown).</summary>
internal static class TacticIntervalEditor
{
    internal static void Show(Node owner, IReadOnlyList<CompanionTacticChoice> tactics,
        IReadOnlyDictionary<int, int> current, Action<IReadOnlyDictionary<int, int>> confirmed)
    {
        var working = current.ToDictionary(pair => pair.Key, pair => pair.Value);
        var dialog = new ConfirmationDialog
        {
            Title = "兵法发动间隔覆盖", OkButtonText = "确定", CancelButtonText = "取消", Exclusive = true,
        };
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 6); dialog.AddChild(column);
        column.AddChild(new Label
        {
            Text = "勾选 = 覆盖原间隔（0 表示无冷却）；不勾选 = 沿用原间隔（特性增减仍生效）。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        });
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(520, 560), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 2); scroll.AddChild(list);

        int? lastCategory = null;
        bool hasHeader = false;
        foreach (var tactic in tactics)
        {
            if (!hasHeader || tactic.Category != lastCategory)
            {
                lastCategory = tactic.Category; hasHeader = true;
                string heading = tactic.Category is int category && category >= 0 &&
                    category < OfficerCatalog.TacticCategories.Count
                    ? OfficerCatalog.TacticCategories[category] : "设施";
                var title = new Label { Text = heading };
                title.AddThemeFontSizeOverride("font_size", 16);
                list.AddChild(title);
            }
            var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); list.AddChild(row);
            bool overridden = working.TryGetValue(tactic.Id, out int overrideValue);
            var check = new CheckBox
            {
                Text = tactic.Name, ButtonPressed = overridden, CustomMinimumSize = new(120, 0),
            };
            row.AddChild(check);
            row.AddChild(new Label
            {
                Text = $"原间隔 {tactic.MinimumInterval} 天", CustomMinimumSize = new(110, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var spin = new SpinBox
            {
                MinValue = 0, MaxValue = 99, Step = 1,
                Value = overridden ? overrideValue : tactic.MinimumInterval, Editable = overridden,
                CustomMinimumSize = new(90, 0),
            };
            row.AddChild(spin);
            int id = tactic.Id;
            check.Toggled += on =>
            {
                if (on) working[id] = (int)spin.Value; else working.Remove(id);
                spin.Editable = on;
            };
            spin.ValueChanged += value =>
            {
                if (check.ButtonPressed) working[id] = (int)value;
            };
        }
        dialog.Confirmed += () => { confirmed(working); dialog.QueueFree(); };
        dialog.Canceled += () => dialog.QueueFree();
        owner.AddChild(dialog);
        dialog.PopupCentered(new(560, 660));
    }
}
