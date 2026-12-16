using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Content.Text;

namespace San9.Client.Godot;

public partial class InformationRowButton : BaseButton
{
    public TextureScope Textures { get; init; } = null!;
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; Refresh(); }
    }
    public override void _Ready()
    {
        FocusMode = FocusModeEnum.All; MouseFilter = MouseFilterEnum.Pass;
        ButtonVisualRefresh.Connect(this, Refresh);
    }
    private (bool Selected, bool Focused, bool Hovered)? _visual;
    private void Refresh()
    {
        var state = (Selected, HasFocus(), IsHovered());
        if (_visual == state) return;
        _visual = state; QueueRedraw();
    }
    public override void _Draw()
    {
        Refresh();
        if (!Selected && !HasFocus() && !IsHovered()) return;
        DrawTextureRect(Textures.Get("roster-row-left-1", this), new(0, 4, 8, 16), false);
        DrawTextureRect(Textures.Get("roster-row-middle-1", this), new(8, 4, Size.X - 16, 16), false);
        DrawTextureRect(Textures.Get("roster-row-right-1", this), new(Size.X - 8, 4, 8, 16), false);
    }
}
