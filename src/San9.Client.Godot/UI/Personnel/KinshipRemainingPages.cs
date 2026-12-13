using Godot;
using San9.Application;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>
/// 两个收口窗共用 1000×680 绿框基线：婚姻确认、破誓确认。难产事件页已随本版本下线。
/// 几何与 local/tools/ui-design/design_kinship_remaining.py 一一对应。
/// </summary>
public abstract partial class KinshipDesignPage : FixedPage
{
    protected const float S = 1024f / 1687f;
    protected const float Ox = 343f, Oy = 295f;
    protected const float W = 1000f, H = 680f;

    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Action Closed { get; init; } = () => { };

    protected static readonly Color Ivory = new("f3e5bf");
    protected static readonly Color Gold = new("d3ba84");
    protected static readonly Color InkText = new("ece3c9");
    protected static readonly Color Dim = new("c2b6a0");
    protected static readonly Color Danger = new("c98a76");

    protected virtual string PageTitle => "";
    protected virtual string PageSubtitle => "";

    private readonly GameTextPresenter _text = new();

    public override void _Ready()
    {
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;
        AddChild(KinshipChrome.Scrim(Size));
        DrawFrame();
        Panel((72, 96, 856, 520), new Color("162638b8"));
        BuildBackdrop();
        Title();
        BuildBody();
        Textures.BindRedraw(this);
    }

    public override void _ExitTree() => _text.Dispose();

    protected abstract void BuildBody();

    protected virtual void BuildBackdrop() { }

    private void DrawFrame() => AddChild(KinshipChrome.Window(Textures, L(0, 0, W, H), PageTitle));

    protected void Panel((float X, float Y, float W, float H) rect, Color fill)
    {
        var panel = new Panel { Position = L(rect.X, rect.Y), Size = V(rect.W, rect.H), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = fill, BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(panel);
    }

    protected void Box(float x, float y, float w, float h, Color fill, Color border, int width = 1, int radius = 0)
    {
        var panel = new Panel { Position = L(x, y), Size = V(w, h), MouseFilter = MouseFilterEnum.Ignore };
        var style = new StyleBoxFlat
        {
            BgColor = fill, BorderColor = border,
            BorderWidthLeft = width, BorderWidthTop = width, BorderWidthRight = width, BorderWidthBottom = width
        };
        if (radius > 0)
        {
            style.CornerRadiusTopLeft = radius;
            style.CornerRadiusTopRight = radius;
            style.CornerRadiusBottomLeft = radius;
            style.CornerRadiusBottomRight = radius;
        }
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);
    }

    private void Title()
    {
        Label(PageSubtitle, L(356, 34, 320, 32), FS(17), HorizontalAlignment.Left, Gold);
    }

    protected Label Label(string text, Rect2 rect, int size, HorizontalAlignment align, Color color,
        bool shadow = false)
    {
        var label = new Label
        {
            Text = text, Position = rect.Position, Size = rect.Size, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = align, MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(label, shadow
            ? new GameTextStyle(size, color, GameTextEffect.Shadow, new Color(0, 0, 0, .8f))
            : new GameTextStyle(size, color, GameTextEffect.None, Colors.Transparent));
        AddChild(label);
        return label;
    }

    protected void Tag(string text, float x, float y, float w, float h, int size, Color fg, Color fill, Color border)
    {
        Box(x, y, w, h, fill, border);
        Label(text, L(x, y, w, h), FS(size), HorizontalAlignment.Center, fg);
    }

    protected void NineButton(string role, string title, float x, float y, float w, float h, Action pressed,
        Color? labelColor = null)
    {
        AddChild(KinshipChrome.Action(Textures, L(x, y, w, h), title, FS(20), pressed,
            primary: role.Contains("green", StringComparison.Ordinal),
            cancel: role.Contains("red", StringComparison.Ordinal)));
    }

    protected void OutlineButton(string title, float x, float y, float w, float h, Action pressed, Color labelColor) =>
        AddChild(KinshipChrome.Action(Textures, L(x, y, w, h), title, FS(20), pressed, cancel: true));

    protected void Portrait(int officerId, string? portraitKey, float x, float y, float w, float h) =>
        AddChild(KinshipChrome.Bust(Service, L(x, y, w, h), officerId, portraitKey));

    /// <summary>
    /// TextureRect 在实机上会按纹理原始尺寸溢出，这里统一走自绘目标矩形，外层再裁一次。
    /// </summary>
    protected void Art(Texture2D texture, float x, float y, float w, float h)
    {
        var clip = new Control
        {
            Position = L(x, y), Size = V(w, h), ClipContents = true, MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(clip);
        var art = new ScaledArt { Art = texture, Position = Vector2.Zero, Size = V(w, h), MouseFilter = MouseFilterEnum.Ignore };
        clip.AddChild(art);
    }

    protected static int FS(int n) => Math.Max(14, (int)MathF.Round(n * .74f));
    protected static Vector2 L(float x, float y) => new((Ox + x) * S, (Oy + y) * S);
    protected static Vector2 V(float w, float h) => new(w * S, h * S);
    protected static Rect2 L(float x, float y, float w, float h) => new((Ox + x) * S, (Oy + y) * S, w * S, h * S);

    private partial class ScaledArt : Control
    {
        public Texture2D? Art { get; init; }

        public override void _Ready()
        {
            MouseFilter = MouseFilterEnum.Ignore;
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (Art is null) return;
            DrawTextureRect(Art, new Rect2(Vector2.Zero, Size), false);
        }
    }
}

/// <summary>破誓确认：红褐警示条、四行后果、红色危险按钮。</summary>
public partial class KinshipBreakConfirmPage : KinshipDesignPage
{
    public string RulerName { get; init; } = "";
    public string TargetName { get; init; } = "";
    public Action ConfirmAction { get; init; } = () => { };
    public Action CancelAction { get; init; } = () => { };

    protected override string PageTitle => "破誓确认";
    protected override string PageSubtitle => "亲属 · 结义";

    protected override void BuildBody()
    {
        Box(110, 150, 780, 58, new Color(48 / 255f, 28 / 255f, 24 / 255f, 235 / 255f), new Color("965246"));
        Label($"解除 {RulerName} 与 {TargetName} 的义兄弟关系", L(110, 150, 780, 58), FS(21),
            HorizontalAlignment.Center, Ivory, shadow: true);

        var rules = new (string Tag, string Text)[]
        {
            ("离职", $"{TargetName}转为在野，免去官位、退出部队并取消任务；宝物随身。"),
            ("禁止", "十年内不得被本势力登用或招募；不影响被俘或仕于他势力。"),
            ("余波", $"{TargetName}与组内所有人的义兄弟关系解除；其余成员互指保留。"),
            ("名额", "同组其余义兄弟忠诚 −5（若有），君主释放一个名额。")
        };
        for (int i = 0; i < rules.Length; i++)
        {
            float y = 238 + i * 58;
            Tag(rules[i].Tag, 120, y + 8, 70, 30, 13, Gold,
                new Color(39 / 255f, 52 / 255f, 37 / 255f, 255 / 255f), new Color(119 / 255f, 123 / 255f, 82 / 255f));
            Label(rules[i].Text, L(212, y + 4, 660, 38), FS(14), HorizontalAlignment.Left, InkText);
            AddChild(new ColorRect
            {
                Position = L(120, y + 50), Size = V(760, 1),
                Color = new Color(72 / 255f, 62 / 255f, 48 / 255f, 160 / 255f), MouseFilter = MouseFilterEnum.Ignore
            });
        }

        Label("此操作不可撤销。", L(150, 506, 500, 28), FS(14), HorizontalAlignment.Left, Danger);
        OutlineButton("取消", 430, 552, 160, 56, CancelAction, Dim);
        NineButton("kinship-ui-confirm_red_emphasis", "确认破誓", 650, 552, 220, 56, ConfirmAction,
            new Color("fae8d0"));
    }
}
