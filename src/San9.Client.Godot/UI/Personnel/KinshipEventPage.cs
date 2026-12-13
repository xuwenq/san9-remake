using Godot;
using San9.Application;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>
/// 礼仪事件窗：按 local/generated/design/kinship-event 的设计稿 1:1 实现。
/// 窗口 1000×680；上部 856×340 事件图，图下 112 高铁黑标题带，底部参与人/说明与继续。
/// 婚礼、出生、破誓、元服共用本页，只换 EventRole / Headline / Subtitle / Detail。
/// </summary>
public partial class KinshipEventPage : FixedPage
{
    private const float S = 1024f / 1687f;
    private const float Ox = 343f, Oy = 295f;
    private const float W = 1000f, H = 680f;

    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public string EventRole { get; init; } = "kinship-ui-event_oath";
    public string Headline { get; init; } = "";
    public string SubtitleText { get; init; } = "";
    public string Detail { get; init; } = "";
    public Action Continue { get; init; } = () => { };
    public Action Closed { get; init; } = () => { };

    private static readonly Color Ivory = new("f3e5bf");
    private static readonly Color Gold = new("d3ba84");
    private static readonly Color Text = new("ece3c9");

    public override void _Ready()
    {
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;
        if (EventRole is "kinship-ui-event_oath" or "kinship-ui-event_wedding" or "kinship-ui-event_pregnancy" or "kinship-ui-event_birth" or "kinship-ui-event_adult")
        {
            BuildCeremony();
            return;
        }
        AddChild(KinshipChrome.Scrim(Size));
        DrawFrame();
        Panel((72, 96, 856, 520));
        Title();
        Picture();
        Copy();
        Textures.BindRedraw(this);
    }

    private void BuildCeremony()
    {
        var content = new Rect2(208, 217, 608, 358);
        AddChild(new CommandWindow
        {
            Textures = Textures, Title = Headline, Position = content.Position, Size = content.Size,
            AcceptTitle = "继续", Accepted = Continue, Closed = Continue, ShowCancel = false
        });
        var picture = new Rect2(216, 220, 592, 260);
        if (Textures.Assets.ContainsKey(EventRole))
        {
            var artwork = new Node2D();
            artwork.Draw += () => artwork.DrawTextureRect(Textures.Get(EventRole, artwork), picture, false);
            AddChild(artwork);
            AddChild(KinshipChrome.Surface(picture, Colors.Transparent, new Color("b29a68")));
        }

        string[] copy = Detail.Split('\n', 2);
        Label(copy[0], new(216, 489, 592, 36), 26, HorizontalAlignment.Center, Ivory, shadow: true);
        if (copy.Length == 2)
            Label(copy[1], new(222, 528, 580, 44), 19, HorizontalAlignment.Center, Text, shadow: true);
    }

    private void DrawFrame() => AddChild(KinshipChrome.Window(Textures, L(0, 0, W, H), Headline, Continue));

    private void Panel((float X, float Y, float W, float H) rect)
    {
        var panel = new Panel { Position = L(rect.X, rect.Y), Size = V(rect.W, rect.H), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("162638b8"),
            BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(panel);
    }

    private void Title()
    {
        Label("亲属 · 礼仪", L(356, 34, 320, 32), FS(20), HorizontalAlignment.Left, Gold);
    }

    private void Picture()
    {
        var clip = new Control
        {
            Position = L(110, 104), Size = V(780, 340), ClipContents = true, MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(clip);
        var art = new EventArt
        {
            Art = Textures.Get(EventRole, this), Position = Vector2.Zero, Size = V(780, 340),
            MouseFilter = MouseFilterEnum.Ignore
        };
        clip.AddChild(art);

        var border = new Panel { Position = L(110, 104), Size = V(780, 340), MouseFilter = MouseFilterEnum.Ignore };
        border.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = Colors.Transparent, BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(border);

        AddChild(new ColorRect
        {
            Position = L(110, 444), Size = V(780, 112),
            Color = new Color("30261d"), MouseFilter = MouseFilterEnum.Ignore
        });
        AddChild(new ColorRect
        {
            Position = L(110, 444), Size = V(780, 1),
            Color = new Color(128 / 255f, 106 / 255f, 74 / 255f), MouseFilter = MouseFilterEnum.Ignore
        });
    }

    private void Copy()
    {
        Label(Headline, L(150, 444, 720, 40), FS(30), HorizontalAlignment.Left, new Color("f5e8c6"), shadow: true);
        Label(SubtitleText, L(150, 490, 720, 32), FS(19), HorizontalAlignment.Left, Gold);
        string[] lines = Detail.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > 0)
            Label(lines[0], L(148, 550, 490, 32), FS(18), HorizontalAlignment.Left, Gold);
        if (lines.Length > 1)
            Label(string.Join(' ', lines.Skip(1)), L(148, 580, 490, 32), FS(14), HorizontalAlignment.Left, Text);

        GreenButton("继续", 650, 552, 220, 56, Continue);
    }

    private void GreenButton(string title, float x, float y, float w, float h, Action pressed) =>
        AddChild(KinshipChrome.Action(Textures, L(x, y, w, h), title, FS(20), pressed, primary: true));

    private Label Label(string text, Rect2 rect, int size, HorizontalAlignment align, Color color,
        bool shadow = false)
    {
        var label = new Label
        {
            Text = text, Position = rect.Position, Size = rect.Size, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = align, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(label, shadow
            ? new GameTextStyle(size, color, GameTextEffect.Shadow, new Color(0, 0, 0, .8f))
            : new GameTextStyle(size, color, GameTextEffect.None, Colors.Transparent));
        AddChild(label);
        return label;
    }

    public override void _Input(InputEvent input) => HandleRightBack(input, Continue);

    private partial class EventArt : Control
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
            Rect2 target = new(Vector2.Zero, V(780, 340));
            DrawTextureRect(Art, target, false);
        }
    }

    private readonly GameTextPresenter _text = new();

    private static int FS(int n) => Math.Max(14, (int)MathF.Round(n * .74f));
    private static Vector2 L(float x, float y) => new((Ox + x) * S, (Oy + y) * S);
    private static Vector2 V(float w, float h) => new(w * S, h * S);
    private static Rect2 L(float x, float y, float w, float h) => new((Ox + x) * S, (Oy + y) * S, w * S, h * S);
}
