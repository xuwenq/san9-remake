using System.Collections.Immutable;
using Godot;
using San9.Application.Presentation;
using San9.Core.Domain;

namespace San9.Client.Godot;

/// <summary>Create/edit dialog for an officer trait definition.</summary>
internal static class OfficerTraitEditor
{
    internal static void Show(Node owner, OfficerTraitDefinition? existing, string id,
        IReadOnlyList<CompanionTacticChoice> tactics, Action<OfficerTraitDefinition> confirmed)
    {
        bool creating = existing is null;
        var definition = existing ?? new OfficerTraitDefinition(id, "");
        var tacticDeltas = definition.TacticIntervalDeltas.ToDictionary(pair => pair.Key, pair => pair.Value);
        var dialog = new ConfirmationDialog
        {
            Title = creating ? "新建特性" : "编辑特性", OkButtonText = "确定", CancelButtonText = "取消", Exclusive = true,
        };
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 8); dialog.AddChild(column);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(680, 560), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        column.AddChild(scroll);
        var body = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 8); scroll.AddChild(body);
        body.AddChild(new Label { Text = $"特性编号：{id}（自动生成，不可修改）" });

        var nameRow = new HBoxContainer(); nameRow.AddThemeConstantOverride("separation", 8); body.AddChild(nameRow);
        nameRow.AddChild(new Label { Text = "名称", CustomMinimumSize = new(64, 0) });
        var nameEdit = new LineEdit
        {
            Text = definition.Name, PlaceholderText = "例如：飞将", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        nameRow.AddChild(nameEdit);
        var descriptionRow = new HBoxContainer(); descriptionRow.AddThemeConstantOverride("separation", 8); body.AddChild(descriptionRow);
        descriptionRow.AddChild(new Label { Text = "说明", CustomMinimumSize = new(64, 0) });
        var descriptionEdit = new LineEdit
        {
            Text = definition.Description, PlaceholderText = "可选", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        descriptionRow.AddChild(descriptionEdit);
        var tierRow = new HBoxContainer(); tierRow.AddThemeConstantOverride("separation", 8); body.AddChild(tierRow);
        tierRow.AddChild(new Label { Text = "档位", CustomMinimumSize = new(64, 0) });
        var tierOption = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        tierOption.AddItem("T0 顶级（红）", 0);
        tierOption.AddItem("T1 专科（橙）", 1);
        tierOption.AddItem("T2 通用（绿）", 2);
        tierOption.Selected = Math.Clamp(definition.Tier, 0, 2);
        tierRow.AddChild(tierOption);
        var powerRow = new HBoxContainer(); powerRow.AddThemeConstantOverride("separation", 8); body.AddChild(powerRow);
        powerRow.AddChild(new Label { Text = "兵法威力倍率（1.0=不生效）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var powerSpin = new SpinBox
        {
            MinValue = 1, MaxValue = 10, Step = 0.1, Value = definition.PowerMultiplier, CustomMinimumSize = new(100, 0),
        };
        powerRow.AddChild(powerSpin);
        var growthRow = new HBoxContainer(); growthRow.AddThemeConstantOverride("separation", 8); body.AddChild(growthRow);
        growthRow.AddChild(new Label { Text = "能力成长倍率（普通能力成长概率）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var growthOption = new OptionButton { CustomMinimumSize = new(140, 0) };
        int growthIndex = 0;
        for (int index = 0; index < OfficerTraitDefinition.AllowedAbilityGrowthMultipliers.Length; index++)
        {
            int multiplier = OfficerTraitDefinition.AllowedAbilityGrowthMultipliers[index];
            growthOption.AddItem(multiplier == 1 ? "不生效（1x）" : $"{multiplier}x", multiplier);
            if (multiplier == definition.AbilityGrowthMultiplier) growthIndex = index;
        }
        growthOption.Selected = growthIndex;
        growthRow.AddChild(growthOption);

        body.AddChild(new Label { Text = "熟练度上限（0=不设置）" });
        var capGrid = new GridContainer { Columns = 4 };
        capGrid.AddThemeConstantOverride("h_separation", 8); capGrid.AddThemeConstantOverride("v_separation", 4);
        body.AddChild(capGrid);
        var capSpins = new SpinBox[OfficerCatalog.TacticCategories.Count];
        for (int category = 0; category < capSpins.Length; category++)
        {
            int cat = category;
            capGrid.AddChild(new Label { Text = OfficerCatalog.TacticCategories[cat], CustomMinimumSize = new(52, 0) });
            var spin = new SpinBox
            {
                MinValue = 0, MaxValue = 65535, Step = 100,
                Value = definition.ProficiencyCaps.TryGetValue(cat, out int cap) ? cap : 0,
                CustomMinimumSize = new(110, 0),
            };
            capSpins[cat] = spin; capGrid.AddChild(spin);
        }

        body.AddChild(new Label { Text = "兵科发动间隔增减（天，正数增加/负数减少，0=不变）" });
        var deltaGrid = new GridContainer { Columns = 4 };
        deltaGrid.AddThemeConstantOverride("h_separation", 8); deltaGrid.AddThemeConstantOverride("v_separation", 4);
        body.AddChild(deltaGrid);
        var categorySpins = new SpinBox[OfficerCatalog.TacticCategories.Count];
        for (int category = 0; category < categorySpins.Length; category++)
        {
            int cat = category;
            deltaGrid.AddChild(new Label { Text = OfficerCatalog.TacticCategories[cat], CustomMinimumSize = new(52, 0) });
            var spin = new SpinBox
            {
                MinValue = -99, MaxValue = 99, Step = 1,
                Value = definition.CategoryIntervalDeltas.TryGetValue(cat, out int delta) ? delta : 0,
                CustomMinimumSize = new(110, 0),
            };
            categorySpins[cat] = spin; deltaGrid.AddChild(spin);
        }

        body.AddChild(new Label { Text = "逐兵法发动间隔增减（天）" });
        var tacticButton = new Button
        {
            Text = tacticDeltas.Count == 0 ? "设置逐兵法间隔增减" : $"设置逐兵法间隔增减（已覆盖 {tacticDeltas.Count} 项）",
        };
        tacticButton.Pressed += () => TraitTacticDeltaEditor.Show(dialog, tactics, tacticDeltas, result =>
        {
            tacticDeltas.Clear();
            foreach (var pair in result) tacticDeltas[pair.Key] = pair.Value;
            tacticButton.Text = tacticDeltas.Count == 0
                ? "设置逐兵法间隔增减" : $"设置逐兵法间隔增减（已覆盖 {tacticDeltas.Count} 项）";
        });
        body.AddChild(tacticButton);

        body.AddChild(new Label { Text = "开关效果（可多选）" });
        var flagGrid = new GridContainer { Columns = 2 };
        flagGrid.AddThemeConstantOverride("h_separation", 16); body.AddChild(flagGrid);
        var flagChecks = new Dictionary<string, CheckBox>();
        foreach (string flag in OfficerTraitFlags.All)
        {
            var check = new CheckBox
            {
                Text = OfficerTraitSummary.FlagLabel(flag), ButtonPressed = definition.Flags.IndexOf(flag) >= 0,
            };
            flagChecks[flag] = check; flagGrid.AddChild(check);
        }

        var okButton = dialog.GetOkButton();
        void RefreshOk() => okButton.Disabled = string.IsNullOrWhiteSpace(nameEdit.Text);
        nameEdit.TextChanged += _ => RefreshOk();
        RefreshOk();

        dialog.Confirmed += () =>
        {
            string name = nameEdit.Text.Trim();
            if (name.Length == 0) return;
            var caps = ImmutableDictionary.CreateBuilder<int, int>();
            for (int category = 0; category < capSpins.Length; category++)
                if ((int)capSpins[category].Value > 0) caps[category] = (int)capSpins[category].Value;
            var categoryDeltas = ImmutableDictionary.CreateBuilder<int, int>();
            for (int category = 0; category < categorySpins.Length; category++)
                if ((int)categorySpins[category].Value != 0) categoryDeltas[category] = (int)categorySpins[category].Value;
            var tacticMap = tacticDeltas.Where(pair => pair.Value != 0)
                .ToImmutableDictionary(pair => pair.Key, pair => pair.Value);
            var flags = OfficerTraitFlags.All.Where(flag => flagChecks[flag].ButtonPressed).ToImmutableArray();
            var result = new OfficerTraitDefinition(id, name)
            {
                Description = descriptionEdit.Text.Trim(),
                Tier = tierOption.Selected,
                ProficiencyCaps = caps.ToImmutable(),
                CategoryIntervalDeltas = categoryDeltas.ToImmutable(),
                TacticIntervalDeltas = tacticMap,
                Flags = flags,
                PowerMultiplier = Math.Round(powerSpin.Value, 1),
                AbilityGrowthMultiplier = growthOption.GetSelectedId(),
            };
            result.Validate();
            confirmed(result);
            dialog.QueueFree();
        };
        dialog.Canceled += () => dialog.QueueFree();
        owner.AddChild(dialog);
        dialog.PopupCentered(new(720, 660));
    }
}

/// <summary>Per-tactic interval delta editor used inside the trait editor.</summary>
internal static class TraitTacticDeltaEditor
{
    internal static void Show(Node owner, IReadOnlyList<CompanionTacticChoice> tactics,
        IReadOnlyDictionary<int, int> current, Action<IReadOnlyDictionary<int, int>> confirmed)
    {
        var working = current.ToDictionary(pair => pair.Key, pair => pair.Value);
        var dialog = new ConfirmationDialog
        {
            Title = "逐兵法发动间隔增减", OkButtonText = "确定", CancelButtonText = "取消", Exclusive = true,
        };
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 6); dialog.AddChild(column);
        column.AddChild(new Label
        {
            Text = "勾选 = 生效；数值为正数增加间隔、负数减少间隔（0 不生效）。",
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
            bool active = working.TryGetValue(tactic.Id, out int delta);
            var check = new CheckBox
            {
                Text = tactic.Name, ButtonPressed = active, CustomMinimumSize = new(120, 0),
            };
            row.AddChild(check);
            row.AddChild(new Label
            {
                Text = $"原间隔 {tactic.MinimumInterval} 天", CustomMinimumSize = new(110, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var spin = new SpinBox
            {
                MinValue = -99, MaxValue = 99, Step = 1, Value = active ? delta : 0, Editable = active,
                CustomMinimumSize = new(90, 0),
            };
            row.AddChild(spin);
            int id = tactic.Id;
            check.Toggled += on =>
            {
                if (on) { if ((int)spin.Value != 0) working[id] = (int)spin.Value; }
                else working.Remove(id);
                spin.Editable = on;
            };
            spin.ValueChanged += value =>
            {
                if (!check.ButtonPressed) return;
                if ((int)value != 0) working[id] = (int)value; else working.Remove(id);
            };
        }
        dialog.Confirmed += () => { confirmed(working); dialog.QueueFree(); };
        dialog.Canceled += () => dialog.QueueFree();
        owner.AddChild(dialog);
        dialog.PopupCentered(new(560, 660));
    }
}
