using System.Collections.Immutable;
using Godot;
using San9.Application.Presentation;
using San9.Client.Godot.Settings;
using San9.Core.Domain;

namespace San9.Client.Godot;

public partial class CompanionSettingsView
{
    private VBoxContainer? _traitListHost;
    private OfficerTraitStore? _traitStore;

    private void AddOfficerTraits(VBoxContainer list, Option option)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", CompanionPanelStyle.Card()); list.AddChild(card);
        var body = new VBoxContainer(); body.AddThemeConstantOverride("separation", 8); card.AddChild(body);
        var header = new HBoxContainer(); header.AddThemeConstantOverride("separation", 12); body.AddChild(header);
        var heading = new Label { Text = "武将特性", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        heading.AddThemeFontSizeOverride("font_size", 18); header.AddChild(heading);
        var add = new Button { Text = "新建特性", CustomMinimumSize = new(120, 32) };
        add.Pressed += () => EditTrait(null);
        header.AddChild(add);
        body.AddChild(Note("特性定义保存在 userdata\\officer-traits.json；增删改后立即持久化，并在「武将个性化」页签中可选。"));
        _traitListHost = new VBoxContainer(); _traitListHost.AddThemeConstantOverride("separation", 6); body.AddChild(_traitListHost);
        _officerListRefreshers.Add(RebuildTraitList);
        RebuildTraitList();
    }

    private void RebuildTraitList()
    {
        if (_traitListHost is null) return;
        foreach (var child in _traitListHost.GetChildren()) { _traitListHost.RemoveChild(child); child.QueueFree(); }
        var traits = _settings.OfficerTraits.Values.OrderBy(trait => trait.Id, StringComparer.Ordinal).ToArray();
        if (traits.Length == 0)
        {
            _traitListHost.AddChild(Note("当前没有特性定义，点击「新建特性」添加。"));
            return;
        }
        foreach (var trait in traits)
        {
            var rowCard = new PanelContainer();
            rowCard.AddThemeStyleboxOverride("panel", CompanionPanelStyle.Card()); _traitListHost.AddChild(rowCard);
            var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 10); rowCard.AddChild(row);
            var info = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            info.AddThemeConstantOverride("separation", 2); row.AddChild(info);
            info.AddChild(new Label
            {
                Text = OfficerTraitSummary.Describe(trait, TacticChoices),
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            });
            if (trait.Description.Length > 0) info.AddChild(Note(trait.Description));
            var edit = new Button { Text = "编辑", CustomMinimumSize = new(72, 32) };
            var remove = new Button { Text = "删除", CustomMinimumSize = new(72, 32) };
            string traitId = trait.Id;
            edit.Pressed += () => EditTrait(trait);
            remove.Pressed += () => DeleteTrait(traitId);
            row.AddChild(edit); row.AddChild(remove);
        }
    }

    private void EditTrait(OfficerTraitDefinition? existing)
    {
        string id = existing?.Id ?? NewTraitId();
        OfficerTraitEditor.Show(this, existing, id, TacticChoices, trait =>
        {
            ApplyTraitChange(_settings.OfficerTraits.SetItem(trait.Id, trait));
        });
    }

    private string NewTraitId()
    {
        string id;
        do { id = "trait-" + Guid.NewGuid().ToString("N")[..8]; } while (_settings.OfficerTraits.ContainsKey(id));
        return id;
    }

    private void DeleteTrait(string traitId)
    {
        if (!_settings.OfficerTraits.TryGetValue(traitId, out var trait)) return;
        var dialog = new ConfirmationDialog
        {
            Title = "删除特性",
            DialogText = $"确定删除特性「{trait.Name}」？\n已分配该特性的武将会同时移除它。",
            OkButtonText = "删除", CancelButtonText = "取消", Exclusive = true,
        };
        dialog.Confirmed += () =>
        {
            var traits = _settings.OfficerTraits.Remove(traitId);
            var personalities = _settings.OfficerPersonalities;
            foreach (var (officerId, personalization) in _settings.OfficerPersonalities)
            {
                if (personalization.TraitIds.IsDefaultOrEmpty || personalization.TraitIds.IndexOf(traitId) < 0) continue;
                var next = personalization with
                {
                    TraitIds = personalization.TraitIds.Where(id => id != traitId).ToImmutableArray(),
                };
                personalities = next.IsActive ? personalities.SetItem(officerId, next) : personalities.Remove(officerId);
            }
            try
            {
                SaveTraitFile(traits);
                Edit(_settings with { OfficerTraits = traits, OfficerPersonalities = personalities });
                RebuildTraitList();
                RefreshPersonalizationOfficerList();
                RebuildPersonalizationEditor();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidDataException or System.Text.Json.JsonException)
            {
                _failure.Text = $"特性保存失败：{error.Message}"; _failure.Show();
            }
            dialog.QueueFree();
        };
        dialog.Canceled += () => dialog.QueueFree();
        AddChild(dialog);
        dialog.PopupCentered(new(420, 200));
    }

    private void ApplyTraitChange(ImmutableDictionary<string, OfficerTraitDefinition> traits)
    {
        try
        {
            SaveTraitFile(traits);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            _failure.Text = $"特性保存失败：{error.Message}"; _failure.Show();
            return;
        }
        Edit(_settings with { OfficerTraits = traits });
        RebuildTraitList();
        RefreshPersonalizationOfficerList();
        RebuildPersonalizationEditor();
    }

    private void SaveTraitFile(ImmutableDictionary<string, OfficerTraitDefinition> traits)
    {
        if (string.IsNullOrWhiteSpace(OfficerTraitsPath)) return;
        _traitStore ??= new OfficerTraitStore(OfficerTraitsPath);
        _traitStore.Save(traits);
    }
}
