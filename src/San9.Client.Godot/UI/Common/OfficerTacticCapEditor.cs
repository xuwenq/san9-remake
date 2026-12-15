using Godot;
using San9.Application.Presentation;

namespace San9.Client.Godot;

/// <summary>Per-officer tactic proficiency cap overrides across the nine systems; 0 keeps the global cap.</summary>
internal static class OfficerTacticCapEditor
{
    internal static void Show(Node owner, IReadOnlyList<(int Id, string Name)> officers,
        IReadOnlyDictionary<int, int[]> current, Action<IReadOnlyDictionary<int, int[]>> confirmed)
    {
        var working = current.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        int? selected = null;
        bool loading = false;
        bool onlySelected = false;
        int page = 0;
        const int PageSize = 16;

        var dialog = new ConfirmationDialog
        {
            Title = "熟练度上限覆盖", OkButtonText = "确定", CancelButtonText = "取消", Exclusive = true,
        };
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 8); dialog.AddChild(column);
        var body = new HBoxContainer(); body.AddThemeConstantOverride("separation", 16); column.AddChild(body);

        var left = new VBoxContainer { CustomMinimumSize = new(300, 0) };
        left.AddThemeConstantOverride("separation", 6); body.AddChild(left);
        var searchRow = new HBoxContainer(); searchRow.AddThemeConstantOverride("separation", 6); left.AddChild(searchRow);
        var filter = new LineEdit
        {
            PlaceholderText = "搜索武将编号或姓名", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        searchRow.AddChild(filter);
        var selectedFilter = new Button
        {
            Text = "已选", Name = "TacticCapOnlySelected", ToggleMode = true, CustomMinimumSize = new(56, 0),
            TooltipText = "仅显示已配置上限的武将",
        };
        searchRow.AddChild(selectedFilter);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(300, 470), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        left.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 2); scroll.AddChild(list);
        var navigation = new PaginationBar(); left.AddChild(navigation);

        var right = new VBoxContainer { CustomMinimumSize = new(320, 0) };
        right.AddThemeConstantOverride("separation", 4); body.AddChild(right);
        var heading = new Label { Text = "请选择武将" };
        heading.AddThemeFontSizeOverride("font_size", 18); right.AddChild(heading);
        var boxes = new SpinBox[OfficerCatalog.TacticCategories.Count];
        for (int index = 0; index < boxes.Length; index++)
        {
            var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 12); right.AddChild(row);
            var label = new Label
            {
                Text = OfficerCatalog.TacticCategories[index], CustomMinimumSize = new(64, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.AddChild(label);
            var box = new SpinBox
            {
                MinValue = 0, MaxValue = 10000, Step = 100, Value = 0,
                CustomMinimumSize = new(140, 30), TooltipText = "0 表示沿用全局上限",
            };
            box.ValueChanged += _ => Write();
            row.AddChild(box);
            boxes[index] = box;
        }
        var clear = new Button { Text = "清除该武将覆盖" }; right.AddChild(clear);

        void Write()
        {
            if (loading || selected is not int id) return;
            var values = boxes.Select(box => (int)box.Value).ToArray();
            if (values.Any(value => value > 0)) working[id] = values; else working.Remove(id);
            RefreshList();
        }

        void Load()
        {
            loading = true;
            if (selected is int id)
            {
                var values = working.TryGetValue(id, out var caps) ? caps : new int[9];
                for (int index = 0; index < boxes.Length; index++) boxes[index].Value = index < values.Length ? values[index] : 0;
                string name = officers.FirstOrDefault(officer => officer.Id == id).Name ?? $"#{id}";
                heading.Text = $"{id} {name}";
            }
            else
            {
                for (int index = 0; index < boxes.Length; index++) boxes[index].Value = 0;
                heading.Text = "请选择武将";
            }
            loading = false;
        }

        (int Id, string Name)[] Matching() =>
            officers.Where(o => (!onlySelected || working.ContainsKey(o.Id)) &&
                $"{o.Id} {o.Name}".Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

        void RefreshList()
        {
            foreach (var child in list.GetChildren()) { list.RemoveChild(child); child.QueueFree(); }
            var matching = Matching();
            int pages = Math.Max(1, (matching.Length + PageSize - 1) / PageSize);
            page = Math.Clamp(page, 0, pages - 1);
            navigation.SetPage(page, pages, $"{matching.Length} 名武将");
            foreach (var officer in matching.Skip(page * PageSize).Take(PageSize))
            {
                bool overridden = working.ContainsKey(officer.Id);
                string prefix = officer.Id == selected ? "▶ " : overridden ? "● " : "";
                var button = new Button
                {
                    Text = $"{prefix}{officer.Id} {officer.Name}", Alignment = HorizontalAlignment.Left,
                    TooltipText = overridden ? "已设置上限覆盖" : "",
                };
                int id = officer.Id;
                button.Pressed += () => { selected = id; Load(); RefreshList(); };
                list.AddChild(button);
            }
            scroll.ScrollVertical = 0;
        }

        clear.Pressed += () =>
        {
            if (selected is not int id) return;
            working.Remove(id);
            loading = true;
            for (int index = 0; index < boxes.Length; index++) boxes[index].Value = 0;
            loading = false;
            RefreshList();
        };
        navigation.PageChanged += value => { page = value; RefreshList(); };
        filter.TextChanged += _ => { page = 0; RefreshList(); };
        selectedFilter.Toggled += on => { onlySelected = on; page = 0; RefreshList(); };
        dialog.Confirmed += () =>
        {
            confirmed(working);
            dialog.QueueFree();
        };
        dialog.Canceled += () => dialog.QueueFree();
        owner.AddChild(dialog);
        Load();
        RefreshList();
        dialog.PopupCentered(new(680, 640));
    }
}
