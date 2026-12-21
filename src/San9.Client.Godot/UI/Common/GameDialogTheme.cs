using Godot;

namespace San9.Client.Godot;

/// <summary>
/// 统一原生弹窗（AcceptDialog / ConfirmationDialog）的按钮、输入框与面板配色，
/// 使用墨底、铜边与浅金字，和亲属/小兵培养页的正式皮肤保持一致，替代 Godot 默认蓝灰按钮。
/// </summary>
internal static class GameDialogTheme
{
    internal static Theme Create(Control owner) => Create(owner.GetThemeFont("font"));

    internal static Theme Create(Node owner) => Create(owner is Control control ? control.GetThemeFont("font") : ThemeDB.FallbackFont);

    private static Theme Create(Font font)
    {
        var theme = new Theme { DefaultFont = font, DefaultFontSize = 17 };
        foreach (string type in new[] { "Button", "LineEdit", "Label", "CheckBox", "CheckButton", "OptionButton" })
        {
            theme.SetColor("font_color", type, new Color("f3e5bf"));
            theme.SetColor("font_hover_color", type, new Color("ffe7a2"));
            theme.SetColor("font_pressed_color", type, new Color("ffe7a2"));
            theme.SetColor("font_hover_pressed_color", type, new Color("ffe7a2"));
            theme.SetColor("font_disabled_color", type, new Color("b8aa91"));
        }
        foreach (var (state, fill, edge) in new[] { ("normal", "2c241b", "7d6742"), ("hover", "453724", "cda45c"),
            ("pressed", "4a3a22", "e3ba75"), ("hover_pressed", "5a4728", "f0d3a3"),
            ("disabled", "201f20", "50463a"), ("focus", "00000000", "cda45c") })
            theme.SetStylebox(state, "Button", KinshipChrome.Box(new Color(fill), new Color(edge)));
        theme.SetStylebox("normal", "LineEdit", KinshipChrome.Box(new Color("141b20"), new Color("836f4c")));
        theme.SetStylebox("focus", "LineEdit", KinshipChrome.Box(new Color("141b20"), new Color("cda45c")));
        var panel = KinshipChrome.Box(new Color("191f24"), new Color("b49560"));
        panel.ContentMarginLeft = panel.ContentMarginRight = panel.ContentMarginTop = panel.ContentMarginBottom = 14;
        theme.SetStylebox("panel", "AcceptDialog", panel);
        theme.SetColor("title_color", "Window", new Color("f3e5bf"));
        return theme;
    }
}
