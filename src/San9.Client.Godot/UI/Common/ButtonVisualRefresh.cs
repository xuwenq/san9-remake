using Godot;

namespace San9.Client.Godot;

/// <summary>
/// Re-evaluates a button's visual state from input signals instead of polling in <c>_Process</c>.
/// Programmatic <c>Disabled</c> / <c>ButtonPressed</c> changes make the engine queue a redraw, so
/// controls also call their refresh at the top of <c>_Draw</c>; custom properties call it from their setter.
/// </summary>
internal static class ButtonVisualRefresh
{
    public static void Connect(Control control, Action refresh)
    {
        control.MouseEntered += refresh;
        control.MouseExited += refresh;
        control.FocusEntered += refresh;
        control.FocusExited += refresh;
        if (control is not BaseButton button) return;
        button.ButtonDown += refresh;
        button.ButtonUp += refresh;
        button.Toggled += _ => refresh();
    }
}
