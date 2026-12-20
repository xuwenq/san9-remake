using Godot;
using San9.Content.Authoring;
using San9.Content.Scenarios;

namespace San9.Client.Godot;

public partial class OfficerEditorPage : SharedCatalogEditorPage
{
    public TextureService? PortraitService { get; init; }
    public Settings.UiPreferencesSession Preferences { get; init; } = new();
    private CenterContainer? _flagPreview;
    public OfficerFlagCatalog? Flags { get; init; }
    private int _tab;
    private OptionButton? _listFilter;
    private static readonly string[] ListFilterLabels = ["全部武将", "原武将", "新武将", "只看男性", "只看女性"];
    protected override bool IsFiltering => base.IsFiltering || _listFilter is { Selected: > 0 };
    protected override void BuildListFilter(VBoxContainer sidebar)
    {
        _listFilter = new OptionButton { Name = "OfficerEditorFilter", TooltipText = "按武将来源或性别筛选列表", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (string label in ListFilterLabels) _listFilter.AddItem(label);
        _listFilter.ItemSelected += _ => RefreshList();
        sidebar.AddChild(_listFilter);
    }
    protected override bool PassesListFilter(int id) => (_listFilter?.Selected ?? 0) switch
    {
        1 => !Workspace.IsCreatedOfficer(id),
        2 => Workspace.IsCreatedOfficer(id),
        3 => !Workspace.GetOfficer(id).IsFemale,
        4 => Workspace.GetOfficer(id).IsFemale,
        _ => true
    };
    protected override bool ScrollForm => false;
    protected override string Subject => "武将";
    protected override IEnumerable<(int Id, string Name)> Entries => Workspace.Officers.Select(p => (p.Id, p.Name));
    protected override bool Changed(int id) => Workspace.IsOfficerChanged(id);
    protected override void Restore(int id) => Workspace.RestoreOfficer(id);
    private void Edit(int id, Func<OfficerDefaults, OfficerDefaults> change)
    {
        var original = Workspace.GetOfficer(id);
        var updated = change(original);
        if (updated.Surname != original.Surname && Preferences.Current.AutoAssignOfficerFlag && Flags is not null)
            updated = updated with { FlagGlyph = Flags.Resolve(updated.Surname) };
        Workspace.SetOfficer(updated);
        if (updated.FlagGlyph != original.FlagGlyph && _flagPreview is not null)
            OfficerFlagField.Refresh(_flagPreview, PortraitService, Flags, updated.FlagGlyph);
    }

    // Portrait key -> names of the officers currently using it, for the portrait picker captions.
    private IReadOnlyDictionary<string, IReadOnlyList<string>> PortraitNames() =>
        Workspace.Officers.Where(p => p.PortraitKey is not null)
            .GroupBy(p => p.PortraitKey!)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(p => p.Name).ToList());

    protected override void BuildForm(int id)
    {
        var tabs = new TabContainer { Name = "OfficerPages", SizeFlagsVertical = SizeFlags.ExpandFill };
        foreach (string title in new[] { "基本资料", "兵法", "特性" })
            tabs.AddChild(new ScrollContainer { Name = title, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled });

        void ShowPage(int index)
        {
            var scroll = (ScrollContainer)tabs.GetTabControl(index);
            if (scroll.GetChildCount() != 0) return;
            var body = ContentEditorControls.PageBody(scroll);
            OfficerEditorValues Read() => OfficerEditorValues.From(Workspace.GetOfficer(id));
            var edit = Guard<Func<OfficerEditorValues, OfficerEditorValues>>(change => Edit(id, p => change(OfficerEditorValues.From(p)).Apply(p)));
            switch (index)
            {
                case 0:
                    OfficerEditorForm.BuildBasic(tabs, body, Read, edit, PortraitService,
                        parent => BuildFlags(parent, id), parent => BuildRelationships(parent, id), Rebuild, PortraitNames);
                    break;
                case 1:
                    var tactics = Workspace.Tactics.Where(t => t.IsOfficerTactic)
                        .Select(t => new OfficerTacticChoice(t.Id, Workspace.GetTacticCatalog(t.Id).Name, t.Category!.Value)).ToArray();
                    OfficerEditorForm.BuildTraining(body, Read, edit, tactics, Workspace.Definitions.OfficerGrowth.TacticProficiencyCap);
                    break;
                case 2:
                    OfficerEditorForm.BuildTraits(body, Read(), edit);
                    break;
            }
        }
        _flagPreview = null;
        Form.AddChild(tabs);
        tabs.CurrentTab = _tab;
        ShowPage(_tab);
        tabs.TabChanged += index => { _tab = (int)index; ShowPage(_tab); };
    }

    private void BuildFlags(Node parent, int id)
    {
        var person = Workspace.GetOfficer(id);
        var change = Guard<int>(glyph => { Edit(id, p => p with { FlagGlyph = glyph }); Rebuild(); });
        _flagPreview = OfficerFlagField.Add(parent, PortraitService, Flags, person.FlagGlyph, () =>
        {
            if (Flags is { } flags && PortraitService is { } service)
                OfficerFlagField.Show(this, service, flags, Workspace.GetOfficer(id).FlagGlyph, change);
        }, () => { if (Flags is { } flags) change(flags.Resolve(Workspace.GetOfficer(id).Surname)); });
        ContentEditorControls.Toggle(parent, "按姓氏自动关联", Preferences.Current.AutoAssignOfficerFlag,
            enabled => Preferences.Update(p => p with { AutoAssignOfficerFlag = enabled }), "AutoAssignOfficerFlag");
    }

    private void BuildRelationships(Node parent, int id)
    {
        var person = Workspace.GetOfficer(id);
        void Reference(string title, int? current, bool allowSelf, Action<int?> changed)
        {
            (string, int?)[] Candidates() => Workspace.Officers.Where(p => allowSelf || p.Id != id)
                .Select(p => ($"{p.Name}（{p.Id}）", (int?)p.Id)).Prepend(("无" + title, (int?)null)).ToArray();
            var relative = Workspace.Officers.FirstOrDefault(p => p.Id == current && (allowSelf || p.Id != id));
            string label = current is null ? "无" + title : relative is null ? $"人物 {current}（不在可选人物目录中）" : $"{relative.Name}（{relative.Id}）";
            SearchableReferenceField.Add(parent, title, Candidates, current, label, Guard(changed),
                allowSelf ? "ChooseBloodline" : "ChooseParent", "按姓名搜索共享目录中的人物。");
        }
        Reference("亲代", person.ParentId, false, value => Edit(id, p => p with { ParentId = value }));
        Reference("血缘", person.BloodlineId, true, value => Edit(id, p => p with { BloodlineId = value }));
    }
}
