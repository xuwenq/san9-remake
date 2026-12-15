using Godot;

namespace San9.Client.Godot;

/// <summary>Checkbox roster used by companion settings to pick a set of officers by id.</summary>
internal static class OfficerMultiSelect
{
    internal static void Show(Node owner, IReadOnlyList<(int Id, string Name)> officers,
        IReadOnlyCollection<int> current, Action<IReadOnlyList<int>> confirmed)
    {
        if (officers.Count == 0) return;
        var selected = new HashSet<int>(current);
        bool onlySelected = false;
        int page = 0;
        const int PageSize = 20;

        var dialog = new ConfirmationDialog
        {
            Title = "选择武将", OkButtonText = "确定", CancelButtonText = "取消", Exclusive = true,
        };
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 8); dialog.AddChild(column);
        var searchRow = new HBoxContainer(); searchRow.AddThemeConstantOverride("separation", 8); column.AddChild(searchRow);
        var filter = new LineEdit
        {
            PlaceholderText = "搜索武将编号或姓名", Name = "OfficerSearch", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        searchRow.AddChild(filter);
        var selectedFilter = new Button
        {
            Text = "已选", Name = "OfficerOnlySelected", ToggleMode = true, CustomMinimumSize = new(64, 0),
            TooltipText = "仅显示已选武将",
        };
        searchRow.AddChild(selectedFilter);
        var count = new Label { Name = "OfficerSelectedCount" }; column.AddChild(count);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(420, 430), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);
        var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 2); scroll.AddChild(list);
        var navigation = new PaginationBar { Name = "OfficerPagination" }; column.AddChild(navigation);

        (int Id, string Name)[] Matching() =>
            officers.Where(o => (!onlySelected || selected.Contains(o.Id)) &&
                $"{o.Id} {o.Name}".Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();

        void Refresh()
        {
            foreach (var child in list.GetChildren()) { list.RemoveChild(child); child.QueueFree(); }
            var matching = Matching();
            int pages = Math.Max(1, (matching.Length + PageSize - 1) / PageSize);
            page = Math.Clamp(page, 0, pages - 1);
            navigation.SetPage(page, pages, $"{matching.Length} 名武将");
            foreach (var officer in matching.Skip(page * PageSize).Take(PageSize))
            {
                var check = new CheckBox { Text = $"{officer.Id} {officer.Name}", ButtonPressed = selected.Contains(officer.Id) };
                check.Toggled += on =>
                {
                    if (on) selected.Add(officer.Id); else selected.Remove(officer.Id);
                    count.Text = $"已选 {selected.Count} 名";
                    if (onlySelected) Callable.From(Refresh).CallDeferred();
                };
                list.AddChild(check);
            }
            count.Text = $"已选 {selected.Count} 名";
            scroll.ScrollVertical = 0;
        }

        navigation.PageChanged += value => { page = value; Refresh(); };
        filter.TextChanged += _ => { page = 0; Refresh(); };
        selectedFilter.Toggled += on => { onlySelected = on; page = 0; Refresh(); };
        dialog.Confirmed += () =>
        {
            confirmed(selected.Order().ToArray());
            dialog.QueueFree();
        };
        dialog.Canceled += () => dialog.QueueFree();
        owner.AddChild(dialog);
        Refresh();
        dialog.PopupCentered(new(460, 620));
    }
}
