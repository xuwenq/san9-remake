using Godot;
using San9.Application;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>亲属总览与三个簿册入口。</summary>
public partial class KinshipMainView : FixedPage
{
    private const float S = 1024f / 1687f;
    private const float Ox = 220f, Oy = 272f, W = 1246f, H = 726f;

    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Action Closed { get; init; } = () => { };
    public Action OpenSworn { get; init; } = () => { };
    public Action OpenMarriage { get; init; } = () => { };
    public Action OpenChildren { get; init; } = () => { };
    public Action OpenSettings { get; init; } = () => { };

    private readonly GameTextPresenter _text = new();

    private static readonly Color Ivory = new("f3e5bf");
    private static readonly Color Gold = new("d3ba84");
    private static readonly Color Text = new("ece3c9");
    private static readonly Color Dim = new("c2b6a0");
    private static readonly Color GlyphInk = new("f3e1b4");
    private static readonly Color CardTitle = new("f3e9cd");
    private static readonly Color CardLine = new("d6c8a8");

    public override void _Ready()
    {
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;
        AddChild(KinshipChrome.Scrim(Size));
        DrawFrame();
        Panel();
        Header();
        Cards();
        Footer();
        Textures.BindRedraw(this);
    }

    private void DrawFrame() => AddChild(KinshipChrome.Window(Textures, L(0, 0, W, H), "亲属", Close));

    private void Panel()
    {
        var panel = new Panel { Position = L(96, 96), Size = V(1054, 534), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("101d32a8"),
            BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(panel);
    }

    private void Header()
    {
        Label(Subtitle(), L(350, 32, 720, 32), FS(20), HorizontalAlignment.Left, Gold);
        Label("君主", L(130, 108, 64, 28), FS(19), HorizontalAlignment.Left, Dim);
        Label(Ruler(), L(204, 106, 300, 36), FS(22), HorizontalAlignment.Left, Text);
    }

    private void Cards()
    {
        int needingName = Overview.Children.Count(child => !child.Named);
        string childStatus = needingName > 0 ? $"{needingName} 名待取名" :
            Overview.Pregnancies.Length > 0 ? $"{Overview.Pregnancies.Length} 人怀孕" : $"{Overview.Children.Length} 名子女";
        (string Glyph, string Title, string Status, string Detail, Action Open)[] cards =
        [
            ("誓", "结义", $"{Overview.SwornCount} / 2 席", Overview.SwornEnabled ? $"每人 {Overview.SwornCost:N0} 金" : "结义已关闭", OpenSworn),
            ("婚", "配偶", $"{Overview.Spouses.Length} 位配偶", Overview.MarriageEnabled ? $"婚礼 {Overview.NextMarriageCost:N0} 金起" : "婚姻已关闭", OpenMarriage),
            ("嗣", "子女", childStatus, Overview.ChildrenEnabled ? "查看子女与培养进度" : "子女功能已关闭", OpenChildren)
        ];
        float y = 160;
        float[] xs = [112, 458, 804];
        for (int i = 0; i < cards.Length; i++)
        {
            float x = xs[i];
            AddChild(KinshipChrome.Surface(L(x, y, 330, 326), new Color("332a20"), new Color("776242")));
            var diamond = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore,
                Texture = Textures.Get("kinship-ui-entry_diamond", this),
                Position = L(x + 109, 192), Size = V(112, 112)
            };
            AddChild(diamond);
            Label(cards[i].Glyph, L(x, 226, 330, 48), FS(24), HorizontalAlignment.Center, GlyphInk);
            Label(cards[i].Title, L(x, 302, 330, 48), FS(31), HorizontalAlignment.Center, CardTitle);
            Label(cards[i].Status, L(x, 360, 330, 34), FS(24), HorizontalAlignment.Center, CardLine);
            Label(cards[i].Detail, L(x, 401, 330, 34), FS(20), HorizontalAlignment.Center, CardLine);
            Action open = cards[i].Open;
            var hit = new Button
            {
                Position = L(x, y), Size = V(330, 326), MouseFilter = MouseFilterEnum.Stop
            };
            hit.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            var highlight = new StyleBoxFlat
            {
                BgColor = new Color(1, .86f, .59f, .06f), BorderColor = Gold,
                BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
            };
            hit.AddThemeStyleboxOverride("hover", highlight);
            hit.AddThemeStyleboxOverride("pressed", highlight);
            hit.AddThemeStyleboxOverride("focus", highlight);
            hit.Pressed += open;
            AddChild(hit);
        }
    }

    private void Footer()
    {
        Label("府库", L(130, 529, 105, 42), FS(20), HorizontalAlignment.Left, Dim);
        Label($"{Session.View.PlayerCorps?.Treasury.Money ?? 0:N0} 金", L(226, 529, 300, 42), FS(25),
            HorizontalAlignment.Left, Gold);
        AddChild(KinshipChrome.Action(Textures, L(917, 523, 216, 58), "亲属设定", FS(20), OpenSettings));
    }

    private string Ruler()
    {
        string name = Overview.RulerNameKey is { } key ? TraineeCopy.Of(Texts, key) : Overview.RulerName;
        return name;
    }

    private string Subtitle()
    {
        string city = Overview.RulerCityKey is { } key ? TraineeCopy.Of(Texts, key) : "";
        string family = Overview.FamilyKey == 0 || Overview.RulerSurname.Length == 0
            ? "通用家族" : $"{Overview.RulerSurname}氏家族";
        return city.Length > 0 ? $"{city} · {family}" : family;
    }

    private void Label(string text, Rect2 rect, int size, HorizontalAlignment align, Color color,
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
    }

    private static int FS(int n) => Math.Max(14, (int)MathF.Round(n * .74f));
    private static Vector2 L(float x, float y) => new((Ox + x) * S, (Oy + y) * S);
    private static Vector2 V(float w, float h) => new(w * S, h * S);
    private static Rect2 L(float x, float y, float w, float h) => new((Ox + x) * S, (Oy + y) * S, w * S, h * S);

    protected void Close()
    {
        Closed();
        QueueFree();
    }

    public override void _Input(InputEvent input) => HandleRightBack(input, Close);

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        GetViewport().SetInputAsHandled();
        Close();
    }
}
