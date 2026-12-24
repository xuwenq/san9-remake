using System.Collections.Immutable;
using Godot;
using San9.Application.Presentation;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class CompanionSettingsView
{
    private int? _personalizationOfficerId;
    private int _personalizationPage;
    private LineEdit _personalizationSearch = null!;
    private CheckButton _personalizationOnlyConfigured = null!;
    private GridContainer _personalizationOfficerGrid = null!;
    private PaginationBar _personalizationPagination = null!;
    private Label _personalizationSelected = null!;
    private VBoxContainer _personalizationEditorHost = null!;

    private void AddOfficerPersonalization(VBoxContainer list, Option option)
    {
        var selectorCard = new PanelContainer();
        selectorCard.AddThemeStyleboxOverride("panel", CompanionPanelStyle.Card()); list.AddChild(selectorCard);
        var selectorBody = new VBoxContainer(); selectorBody.AddThemeConstantOverride("separation", 6); selectorCard.AddChild(selectorBody);
        var heading = new Label { Text = "选择武将" };
        heading.AddThemeFontSizeOverride("font_size", 18); selectorBody.AddChild(heading);
        selectorBody.AddChild(Note("选择武将后配置特性与各项个性化。手动配置优先于特性，特性优先于全局；默认全部关闭。"));

        var searchRow = new HBoxContainer(); searchRow.AddThemeConstantOverride("separation", 8); selectorBody.AddChild(searchRow);
        _personalizationSearch = new LineEdit
        {
            PlaceholderText = "搜索武将编号或姓名", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        searchRow.AddChild(_personalizationSearch);
        _personalizationOnlyConfigured = new CheckButton { Text = "已配置" };
        searchRow.AddChild(_personalizationOnlyConfigured);

        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(0, 200), SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        selectorBody.AddChild(scroll);
        _personalizationOfficerGrid = new GridContainer { Columns = 5, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _personalizationOfficerGrid.AddThemeConstantOverride("h_separation", 8);
        _personalizationOfficerGrid.AddThemeConstantOverride("v_separation", 4);
        scroll.AddChild(_personalizationOfficerGrid);

        var pagerRow = new HBoxContainer(); pagerRow.AddThemeConstantOverride("separation", 12); selectorBody.AddChild(pagerRow);
        _personalizationPagination = new PaginationBar();
        pagerRow.AddChild(_personalizationPagination);
        _personalizationSelected = Note("当前武将：未选择");
        pagerRow.AddChild(_personalizationSelected);

        _personalizationEditorHost = new VBoxContainer();
        _personalizationEditorHost.AddThemeConstantOverride("separation", 12);
        list.AddChild(_personalizationEditorHost);

        _personalizationSearch.TextChanged += _ => { _personalizationPage = 0; RefreshPersonalizationOfficerList(); };
        _personalizationOnlyConfigured.Toggled += _ => { _personalizationPage = 0; RefreshPersonalizationOfficerList(); };
        _personalizationPagination.PageChanged += page => { _personalizationPage = page; RefreshPersonalizationOfficerList(); };
        _officerListRefreshers.Add(() => { RefreshPersonalizationOfficerList(); RebuildPersonalizationEditor(); });
        RefreshPersonalizationOfficerList();
        RebuildPersonalizationEditor();
    }

    private void RefreshPersonalizationOfficerList()
    {
        if (_personalizationOfficerGrid is null) return;
        foreach (var child in _personalizationOfficerGrid.GetChildren()) { _personalizationOfficerGrid.RemoveChild(child); child.QueueFree(); }
        string query = _personalizationSearch.Text.Trim();
        bool onlyConfigured = _personalizationOnlyConfigured.ButtonPressed;
        var matching = OfficerChoices
            .Where(choice => (!onlyConfigured || IsOfficerPersonalizationConfigured(choice.Id)) &&
                $"{choice.Id} {choice.Name}".Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        const int PageSize = 20;
        int pages = Math.Max(1, (matching.Length + PageSize - 1) / PageSize);
        _personalizationPage = Math.Clamp(_personalizationPage, 0, pages - 1);
        _personalizationPagination.SetPage(_personalizationPage, pages, $"{matching.Length} 名武将");
        foreach (var officer in matching.Skip(_personalizationPage * PageSize).Take(PageSize))
        {
            string prefix = (officer.Id == _personalizationOfficerId ? "▶ " : "") +
                (IsOfficerPersonalizationConfigured(officer.Id) ? "● " : "");
            var button = new Button
            {
                Text = $"{prefix}{officer.Id} {officer.Name}", Alignment = HorizontalAlignment.Left,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true,
            };
            int id = officer.Id;
            button.Pressed += () =>
            {
                _personalizationOfficerId = id;
                RefreshPersonalizationOfficerList();
                RebuildPersonalizationEditor();
            };
            _personalizationOfficerGrid.AddChild(button);
        }
        _personalizationSelected.Text = _personalizationOfficerId is int selected
            ? $"当前武将：{OfficerName(selected)}（{selected}）" : "当前武将：未选择";
    }

    private void RebuildPersonalizationEditor()
    {
        if (_personalizationEditorHost is null) return;
        foreach (var child in _personalizationEditorHost.GetChildren())
        {
            _personalizationEditorHost.RemoveChild(child); child.QueueFree();
        }
        if (_personalizationOfficerId is not int officerId)
        {
            _personalizationEditorHost.AddChild(Note("请先在上方选择武将。"));
            return;
        }
        var current = OfficerPersonalizationRules.Manual(_settings, officerId);
        var headerRow = new HBoxContainer(); headerRow.AddThemeConstantOverride("separation", 12);
        _personalizationEditorHost.AddChild(headerRow);
        var heading = new Label { Text = $"武将个性化：{OfficerName(officerId)}（{officerId}）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        heading.AddThemeFontSizeOverride("font_size", 18);
        headerRow.AddChild(heading);
        var clearButton = new Button { Text = "清除该武将全部个性化", CustomMinimumSize = new(200, 32) };
        clearButton.TooltipText = "移除该武将的特性、手动开关、成长倍率名单与熟练度上限覆盖。";
        clearButton.Pressed += () => ClearOfficerPersonalization(officerId);
        headerRow.AddChild(clearButton);

        var traitDefinitions = _settings.OfficerTraits.Values.OrderBy(trait => trait.Id, StringComparer.Ordinal).ToArray();
        var selectedTraits = traitDefinitions
            .Where(trait => !current.TraitIds.IsDefaultOrEmpty && current.TraitIds.IndexOf(trait.Id) >= 0)
            .Select(trait => OfficerTraitSummary.Describe(trait, TacticChoices)).ToArray();
        if (selectedTraits.Length > 0)
        {
            var summary = new Label
            {
                Text = "已选特性：" + string.Join("；", selectedTraits),
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            };
            summary.AddThemeFontSizeOverride("font_size", 14);
            summary.AddThemeColorOverride("font_color", new("f0d890"));
            _personalizationEditorHost.AddChild(summary);
        }

        // 特性
        var traitBody = PersonalizationCard(_personalizationEditorHost, "特性（可多选，自动赋予效果）");
        if (traitDefinitions.Length == 0)
            traitBody.AddChild(Note("未找到特性定义（可在「武将特性」页签新建）。"));
        else
            foreach (var trait in traitDefinitions)
            {
                string id = trait.Id;
                string summaryText = OfficerTraitSummary.Describe(trait, TacticChoices);
                var check = new CheckBox
                {
                    Text = summaryText, ButtonPressed = !current.TraitIds.IsDefaultOrEmpty && current.TraitIds.IndexOf(id) >= 0,
                    TooltipText = summaryText,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                };
                check.Toggled += on => UpdatePersonalization(p => p with
                {
                    TraitIds = WithTrait(p.TraitIds, id, on),
                }, rebuildEditor: true);
                traitBody.AddChild(check);
            }

        // 能力成长倍率（迁入）
        var growthBody = PersonalizationCard(_personalizationEditorHost, "能力成长倍率");
        bool inBoost = !_settings.GrowthBoostOfficerIds.IsDefaultOrEmpty &&
            _settings.GrowthBoostOfficerIds.IndexOf(officerId) >= 0;
        var boostCheck = new CheckBox { Text = "列入成长倍率名单（只影响分档普通成长）", ButtonPressed = inBoost };
        growthBody.AddChild(boostCheck);
        boostCheck.Toggled += on => ApplyPersonalizationChange(_settings with
        {
            GrowthBoostOfficerIds = WithOfficer(_settings.GrowthBoostOfficerIds, officerId, on),
        });
        var boostRow = new HBoxContainer(); boostRow.AddThemeConstantOverride("separation", 8); growthBody.AddChild(boostRow);
        boostRow.AddChild(new Label { Text = "成长倍率（名单内武将共用，1～100）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var boostSpin = new SpinBox
        {
            MinValue = 1, MaxValue = 100, Step = 1, Value = _settings.GrowthBoostMultiplier,
            CustomMinimumSize = new(100, 0),
        };
        boostRow.AddChild(boostSpin);
        boostSpin.ValueChanged += value => ApplyPersonalizationChange(_settings with { GrowthBoostMultiplier = (int)value });

        // 熟练度上限（迁入）
        var capBody = PersonalizationCard(_personalizationEditorHost, "熟练度上限（0 = 不手动覆盖，沿用特性或全局）");
        var caps = _settings.TacticProficiencyCaps.TryGetValue(officerId, out var existingCaps) ? existingCaps : default;
        for (int category = 0; category < OfficerCatalog.TacticCategories.Count; category++)
        {
            int cat = category;
            int manualCap = !caps.IsDefaultOrEmpty && cat < caps.Length ? caps[cat] : 0;
            int effective = OfficerPersonalizationRules.ProficiencyCap(_settings, officerId, cat, ProficiencyCapDefault);
            var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); capBody.AddChild(row);
            row.AddChild(new Label { Text = OfficerCatalog.TacticCategories[cat], CustomMinimumSize = new(52, 0) });
            var spin = new SpinBox
            {
                MinValue = 0, MaxValue = 65535, Step = 100, Value = manualCap, CustomMinimumSize = new(110, 0),
                TooltipText = "0 = 不手动覆盖；否则作为该系熟练度上限",
            };
            row.AddChild(spin);
            var effectiveLabel = new Label { Text = $"生效上限 {effective}" };
            row.AddChild(effectiveLabel);
            spin.ValueChanged += value =>
            {
                UpdateTacticCap(officerId, cat, (int)value);
                effectiveLabel.Text = $"生效上限 {OfficerPersonalizationRules.ProficiencyCap(_settings, officerId, cat, ProficiencyCapDefault)}";
            };
        }

        // 计略个性化
        var plotBody = PersonalizationCard(_personalizationEditorHost, "计略个性化（必定成功；教谕、阵形抵抗等防御判定仍生效）");
        var plotGrid = new GridContainer { Columns = 2 };
        plotGrid.AddThemeConstantOverride("h_separation", 16);
        plotBody.AddChild(plotGrid);
        void AddPlotFlag(string title, Func<OfficerPersonalization, bool> read,
            Func<OfficerPersonalization, bool, OfficerPersonalization> write)
        {
            var check = new CheckBox { Text = title, ButtonPressed = read(current) };
            check.Toggled += on => UpdatePersonalization(p => write(p, on));
            plotGrid.AddChild(check);
        }
        AddPlotFlag("离间", p => p.Alienate, (p, on) => p with { Alienate = on });
        AddPlotFlag("烧夷", p => p.Burn, (p, on) => p with { Burn = on });
        AddPlotFlag("夺取（掠夺）", p => p.Seize, (p, on) => p with { Seize = on });
        AddPlotFlag("流言", p => p.Gossip, (p, on) => p with { Gossip = on });
        AddPlotFlag("伪报", p => p.FalseReport, (p, on) => p with { FalseReport = on });
        AddPlotFlag("扰乱", p => p.Disorder, (p, on) => p with { Disorder = on });
        AddPlotFlag("激励", p => p.Inspire, (p, on) => p with { Inspire = on });
        AddPlotFlag("救援", p => p.Reinforce, (p, on) => p with { Reinforce = on });
        AddPlotFlag("防止伪报", p => p.PreventFalseReport, (p, on) => p with { PreventFalseReport = on });
        AddPlotFlag("防止扰乱", p => p.PreventDisorder, (p, on) => p with { PreventDisorder = on });

        // 兵法个性化
        var tacticBody = PersonalizationCard(_personalizationEditorHost, "兵法个性化");
        void AddTacticFlag(string title, Func<OfficerPersonalization, bool> read,
            Func<OfficerPersonalization, bool, OfficerPersonalization> write)
        {
            var check = new CheckBox { Text = title, ButtonPressed = read(current) };
            check.Toggled += on => UpdatePersonalization(p => write(p, on));
            tacticBody.AddChild(check);
        }
        AddTacticFlag("提升兵法发动机会把握概率（100%）", p => p.AlwaysSeizeOpportunity, (p, on) => p with { AlwaysSeizeOpportunity = on });
        AddTacticFlag("兵法一定不被敌人抵挡", p => p.NeverResisted, (p, on) => p with { NeverResisted = on });
        AddTacticFlag("一定抵挡敌人兵法", p => p.AlwaysResist, (p, on) => p with { AlwaysResist = on });
        AddTacticFlag("提升兵法联动概率（必定联动）", p => p.AlwaysLink, (p, on) => p with { AlwaysLink = on });
        AddTacticFlag("兵法威力一定加倍（出动画）", p => p.ForceDouble, (p, on) => p with { ForceDouble = on });
        var powerRow = new HBoxContainer(); powerRow.AddThemeConstantOverride("separation", 8); tacticBody.AddChild(powerRow);
        powerRow.AddChild(new Label { Text = "兵法威力倍率（1.0 = 不生效，范围 1.0～10.0）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var powerSpin = new SpinBox
        {
            MinValue = 1, MaxValue = 10, Step = 0.1, Value = current.PowerMultiplier,
            CustomMinimumSize = new(100, 0),
        };
        powerRow.AddChild(powerSpin);
        powerSpin.ValueChanged += value => UpdatePersonalization(p => p with { PowerMultiplier = Math.Round(value, 1) });
        var intervalButton = new Button
        {
            Text = current.TacticIntervals.IsEmpty
                ? "设置兵法发动间隔" : $"设置兵法发动间隔（已覆盖 {current.TacticIntervals.Count} 项）",
        };
        intervalButton.Pressed += () => TacticIntervalEditor.Show(this, TacticChoices, current.TacticIntervals,
            result =>
            {
                UpdatePersonalization(p => p with { TacticIntervals = result.ToImmutableDictionary() });
                intervalButton.Text = result.Count == 0
                    ? "设置兵法发动间隔" : $"设置兵法发动间隔（已覆盖 {result.Count} 项）";
            });
        tacticBody.AddChild(intervalButton);

        // 单挑个性化
        var duelBody = PersonalizationCard(_personalizationEditorHost, "单挑个性化");
        var duelCheck = new CheckBox
        {
            Text = "阻止对手发动必杀（动画大必杀与双倍必杀）", ButtonPressed = current.BlockOpponentSpecial,
        };
        duelCheck.Toggled += on => UpdatePersonalization(p => p with { BlockOpponentSpecial = on });
        duelBody.AddChild(duelCheck);
    }

    private void UpdatePersonalization(Func<OfficerPersonalization, OfficerPersonalization> change, bool rebuildEditor = false)
    {
        if (_personalizationOfficerId is not int officerId) return;
        var current = OfficerPersonalizationRules.Manual(_settings, officerId);
        var next = change(current);
        var map = _settings.OfficerPersonalities;
        map = next.IsActive ? map.SetItem(officerId, next) : map.Remove(officerId);
        ApplyPersonalizationChange(_settings with { OfficerPersonalities = map }, rebuildEditor);
    }

    private void UpdateTacticCap(int officerId, int category, int value)
    {
        var current = _settings.TacticProficiencyCaps.TryGetValue(officerId, out var caps) && !caps.IsDefaultOrEmpty
            ? caps.ToArray() : new int[OfficerCatalog.TacticCategories.Count];
        if (current.Length != OfficerCatalog.TacticCategories.Count)
            Array.Resize(ref current, OfficerCatalog.TacticCategories.Count);
        current[category] = value;
        var map = _settings.TacticProficiencyCaps;
        map = current.All(entry => entry <= 0) ? map.Remove(officerId) : map.SetItem(officerId, current.ToImmutableArray());
        ApplyPersonalizationChange(_settings with { TacticProficiencyCaps = map });
    }

    private void ClearOfficerPersonalization(int officerId)
    {
        ApplyPersonalizationChange(_settings with
        {
            OfficerPersonalities = _settings.OfficerPersonalities.Remove(officerId),
            GrowthBoostOfficerIds = WithOfficer(_settings.GrowthBoostOfficerIds, officerId, false),
            TacticProficiencyCaps = _settings.TacticProficiencyCaps.Remove(officerId),
        }, rebuildEditor: true);
    }

    private void ApplyPersonalizationChange(CompanionSettings updated, bool rebuildEditor = false)
    {
        Edit(updated);
        RefreshPersonalizationOfficerList();
        if (rebuildEditor) RebuildPersonalizationEditor();
    }

    private bool IsOfficerPersonalizationConfigured(int officerId) =>
        (_settings.OfficerPersonalities.TryGetValue(officerId, out var personalization) && personalization.IsActive) ||
        (!_settings.GrowthBoostOfficerIds.IsDefaultOrEmpty && _settings.GrowthBoostOfficerIds.IndexOf(officerId) >= 0) ||
        (_settings.TacticProficiencyCaps.TryGetValue(officerId, out var caps) && !caps.IsDefaultOrEmpty && caps.Any(value => value > 0));

    private string OfficerName(int id) =>
        OfficerChoices.Where(choice => choice.Id == id).Select(choice => choice.Name).FirstOrDefault() ?? $"#{id}";

    private static VBoxContainer PersonalizationCard(VBoxContainer parent, string title)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", CompanionPanelStyle.Card()); parent.AddChild(card);
        var body = new VBoxContainer(); body.AddThemeConstantOverride("separation", 4); card.AddChild(body);
        var label = new Label { Text = title };
        label.AddThemeFontSizeOverride("font_size", 16);
        body.AddChild(label);
        return body;
    }

    private static ImmutableArray<int> WithOfficer(ImmutableArray<int> ids, int officerId, bool included)
    {
        var source = ids.IsDefault ? ImmutableArray<int>.Empty : ids;
        bool contains = source.IndexOf(officerId) >= 0;
        if (included == contains) return source;
        return included ? source.Add(officerId) : source.Where(id => id != officerId).ToImmutableArray();
    }

    private static ImmutableArray<string> WithTrait(ImmutableArray<string> ids, string traitId, bool included)
    {
        var source = ids.IsDefault ? ImmutableArray<string>.Empty : ids;
        bool contains = source.IndexOf(traitId) >= 0;
        if (included == contains) return source;
        return included ? source.Add(traitId) : source.Where(id => id != traitId).ToImmutableArray();
    }
}
