using Godot;
using San9.Application;
using San9.Content.Text;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>
/// 子女页：按 local/generated/design/kinship-children 的设计稿 1:1 实现。
/// 窗口 1474×970，九宫格绿框 + 深色面板；孕期条（空态/进度）与子女名册（筛选、行、滚动轨道），
/// 底部返回与查看子女档案。点行仍进入既有子女档案页。
/// </summary>
public partial class KinshipChildrenListView : FixedPage
{
    private const float S = 1024f / 1687f;
    private const float Ox = 107f, Oy = 148f;
    private const float W = 1474f, H = 970f;
    private const float RowTop = 384f, RowViewport = 434f, RowHeight = 62f;
    private int ChildCount => Overview.Children.Length + Overview.AuthoredChildren.Length;

    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Action<int> OpenChild { get; init; } = _ => { };
    public Action Back { get; init; } = () => { };
    public Action OpenSworn { get; init; } = () => { };
    public Action OpenMarriage { get; init; } = () => { };
    public Action OpenChildren { get; init; } = () => { };
    public Action Closed { get; init; } = () => { };

    private readonly GameTextPresenter _text = new();
    private Control? _rowContent;
    private SkinnedScrollBar? _scrollBar;

    private static readonly Color Ivory = new("f3e5bf");
    private static readonly Color Gold = new("d3ba84");
    private static readonly Color Text = new("ece3c9");
    private static readonly Color Dim = new("c2b6a0");
    private static readonly Color Line = new("6b5a42");

    public override void _Ready()
    {
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;
        DrawFrame();
        Panel();
        Pregnancy();
        Roster();
        Actions();
        Textures.BindRedraw(this);
    }

    private void DrawFrame() => AddChild(KinshipChrome.Window(Textures, L(0, 0, W, H), "子嗣", Close));

    private void Panel()
    {
        var panel = new Panel { Position = L(96, 96), Size = V(1282, 778), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("101d32a8"),
            BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(panel);
    }

    private void Pregnancy()
    {
        Block(124, 126, 1254, 151);
        Label("孕期", L(152, 138, 260, 40), FS(24), HorizontalAlignment.Left, new Color("f3e9cd"));
        SmallLabel($"新生儿成年　{Session.Snapshot.Simulation.Periods.Adult} 旬", L(W - 456, 142, 324, 26), FS(19),
            HorizontalAlignment.Right, Gold, 3f);
        Rule(182, 152, 1350);

        if (Overview.Pregnancies.IsEmpty)
            Label("当前无孕期", L(152, 193, 320, 36), FS(22), HorizontalAlignment.Left, Text);
        for (int i = 0; i < Overview.Pregnancies.Length; i++)
        {
            var pregnancy = Overview.Pregnancies[i];
            int x = 152 + 400 * i;
            Label(PersonName(pregnancy.MotherName, pregnancy.MotherNameKey), L(x, 193, 170, 36), FS(22),
                HorizontalAlignment.Left, Text);
            SmallLabel($"{pregnancy.Progress}/{pregnancy.Progress + pregnancy.Remaining} 旬 · 余 {pregnancy.Remaining} 旬", L(x + 175, 198, 215, 28), FS(19),
                HorizontalAlignment.Left, Gold);
            Progress(x, 244, 365, 14, pregnancy.Progress, pregnancy.Progress + pregnancy.Remaining);
        }
    }

    private void Roster()
    {
        Block(124, 299, 1254, 541);
        Label($"子女名册　{ChildCount} 人", L(152, 308, 620, 40), FS(24),
            HorizontalAlignment.Left, new Color("f3e9cd"));
        Rule(350, 152, 1350);

        SmallLabel("姓名", L(176, 350, 160, 38), FS(19), HorizontalAlignment.Left, Gold);
        SmallLabel("状态", L(360, 350, 150, 38), FS(19), HorizontalAlignment.Left, Gold);
        SmallLabel("资质", L(560, 350, 180, 38), FS(19), HorizontalAlignment.Left, Gold);
        SmallLabel("导师", L(790, 350, 190, 38), FS(19), HorizontalAlignment.Left, Gold);
        SmallLabel("培养进度", L(1080, 350, 212, 38), FS(19), HorizontalAlignment.Right, Gold);

        var clip = new Control
        {
            Position = L(152, RowTop), Size = V(1180, RowViewport),
            ClipContents = true, MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(clip);
        _rowContent = new Control
        {
            Position = Vector2.Zero, Size = V(1180, Math.Max(1, ChildCount) * RowHeight),
            MouseFilter = MouseFilterEnum.Ignore
        };
        clip.AddChild(_rowContent);

        if (ChildCount == 0)
            SmallLabel("尚无子女。", L(152, RowTop + 8, 620, 28), FS(21), HorizontalAlignment.Left, Dim);
        for (int i = 0; i < Overview.Children.Length; i++)
            BuildRow(Overview.Children[i], null, i);
        for (int i = 0; i < Overview.AuthoredChildren.Length; i++)
            BuildRow(null, Overview.AuthoredChildren[i], Overview.Children.Length + i);

        if (ChildCount * RowHeight <= RowViewport) return;

        _scrollBar = new SkinnedScrollBar
        {
            Skin = ScrollBarSkin.FromCatalog(Textures), Position = L(1342, RowTop),
            Size = new(16, RowViewport * S)
        };
        AddChild(_scrollBar);
        _scrollBar.Range.MaxValue = ChildCount;
        _scrollBar.Range.Page = RowViewport / RowHeight;
        _scrollBar.Range.ValueChanged += row => _rowContent.Position = new(0, -(float)row * RowHeight * S);
        _scrollBar.UpdateArrows();
    }

    private void BuildRow(KinshipChildView? child, KinshipPersonView? authored, int index)
    {
        float y = index * RowHeight;
        var panel = new Panel
        {
            Position = V(0, y), Size = V(1180, 58), MouseFilter = MouseFilterEnum.Ignore
        };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = index % 2 == 0 ? new Color(43 / 255f, 35 / 255f, 27 / 255f)
                : new Color(53 / 255f, 41 / 255f, 28 / 255f),
            BorderColor = new Color(88 / 255f, 72 / 255f, 52 / 255f),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        _rowContent!.AddChild(panel);
        if (authored is not null)
        {
            ChildLabel(PersonName(authored.Name, authored.NameKey), 24, y + 10, 174, 38, FS(21), Text);
            StateTag("已成年", 208, y + 15, 116, 28);
            ChildLabel("—", 408, y + 10, 204, 38, FS(19), Dim);
            ChildLabel("—", 638, y + 10, 220, 38, FS(19), Dim);
            ChildLabel("培养完成", 928, y + 10, 212, 38, FS(19), Gold, HorizontalAlignment.Right);
            return;
        }
        if (child is null) return;
        ChildLabel(child.Named ? child.Name : $"{child.Name}（未命名）", 24, y + 10, 174, 38, FS(21), Text);
        StateTag(StateOf(child), 208, y + 15, 116, 28);
        ChildLabel(child.Named ? child.TalentName : "—", 408, y + 10, 204, 38, FS(19), Text);
        ChildLabel(child.MentorId is null ? "—" : PersonName(child.MentorName ?? "", child.MentorNameKey),
            638, y + 10, 220, 38, FS(19), Text);
        string progress = child.IsAdult ? "已入仕" : child.Named ? $"{child.GrowthSteps} / 9 次" : "—";
        ChildLabel(progress, 928, y + 10, 212, 38, FS(19), Gold, HorizontalAlignment.Right);

        var hit = new Button
        {
            Position = V(0, y), Size = V(1180, 58), MouseFilter = MouseFilterEnum.Pass
        };
        hit.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        var highlight = KinshipChrome.Box(new Color(1, .86f, .59f, .05f), Gold);
        hit.AddThemeStyleboxOverride("hover", highlight);
        hit.AddThemeStyleboxOverride("pressed", highlight);
        hit.AddThemeStyleboxOverride("focus", highlight);
        hit.Pressed += () => OpenChild(child.Id);
        _rowContent.AddChild(hit);
    }

    private void ChildLabel(string text, float x, float y, float w, float h, int size, Color color,
        HorizontalAlignment align = HorizontalAlignment.Left)
    {
        var label = new Label
        {
            Text = text, Position = V(x, y), Size = V(w, h), VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = align, MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(label, new GameTextStyle(size, color, GameTextEffect.None, Colors.Transparent));
        _rowContent!.AddChild(label);
    }

    private void StateTag(string title, float x, float y, float w, float h)
    {
        var panel = new Panel { Position = V(x, y), Size = V(w, h), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(39 / 255f, 52 / 255f, 37 / 255f),
            BorderColor = new Color(119 / 255f, 123 / 255f, 82 / 255f),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        _rowContent!.AddChild(panel);
        ChildLabel(title, x, y, w, h, FS(16), new Color("ded0ae"), HorizontalAlignment.Center);
    }


    private void Progress(float x, float y, float w, float h, int progress, int duration)
    {
        AddChild(new ColorRect { Position = L(x, y), Size = V(w, h), Color = new Color("1f1b16"), MouseFilter = MouseFilterEnum.Ignore });
        AddChild(new ColorRect { Position = L(x, y), Size = V(w, 1), Color = new Color("837356"), MouseFilter = MouseFilterEnum.Ignore });
        AddChild(new ColorRect { Position = L(x, y + h - 1), Size = V(w, 1), Color = new Color("837356"), MouseFilter = MouseFilterEnum.Ignore });
        float p = Math.Clamp(progress, 0, duration) / (float)duration;
        if (p > 0)
            AddChild(new ColorRect
            {
                Position = L(x + 2, y + 2), Size = V(Math.Max(1, (w - 4) * p), h - 4),
                Color = new Color("a98c5f"), MouseFilter = MouseFilterEnum.Ignore
            });
        AddChild(new ColorRect { Position = L(x, y - 2), Size = V(2, h + 4), Color = new Color("c8ae7e"), MouseFilter = MouseFilterEnum.Ignore });
        AddChild(new ColorRect { Position = L(x + w - 2, y - 2), Size = V(2, h + 4), Color = new Color("c8ae7e"), MouseFilter = MouseFilterEnum.Ignore });
    }

    private void Actions() => AddChild(KinshipChrome.Action(Textures, L(1102, 908, 142, 64),
        "返回", 19, Back, cancel: true));

    private void Block(float x, float y, float w, float h)
    {
        var panel = new Panel { Position = L(x, y), Size = V(w, h), MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color("162638b8"),
            BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(panel);
    }

    private void WoodButton(string title, float x, float y, float w, float h, Action pressed, int size = 18) =>
        AddChild(KinshipChrome.Action(Textures, L(x, y, w, h), title, FS(size), pressed));

    private void Rule(float y, float x1, float x2, Color? color = null) =>
        AddChild(new ColorRect
        {
            Position = L(x1, y), Size = V(x2 - x1, 1),
            Color = color ?? Line, MouseFilter = MouseFilterEnum.Ignore
        });

    public override void _Input(InputEvent input) => HandleRightBack(input, Back);

    public override void _UnhandledInput(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            Close();
            return;
        }
        if (input is not InputEventMouseButton { Pressed: true } wheel) return;
        if (wheel.ButtonIndex is not (MouseButton.WheelUp or MouseButton.WheelDown)) return;
        if (!L(152, RowTop, 1180, RowViewport).HasPoint(GetLocalMousePosition())) return;
        if (_scrollBar is null) return;
        _scrollBar.Range.Value += wheel.ButtonIndex == MouseButton.WheelDown ? 1 : -1;
        GetViewport().SetInputAsHandled();
    }

    private static string StateOf(KinshipChildView child) =>
        child.IsAdult ? "已成年" : !child.Named ? "待命名" :
            child.PortraitKey.StartsWith("kinship/baby/", StringComparison.Ordinal) &&
            child.AgeXun < 4 * KinshipTraining.Multiplier(child.Preset) ? "婴儿" :
            child.PendingTeaching is not null ? "待选培养" : child.MentorId is null ? "待指导" :
            !child.MentorAvailable ? "待换导师" : "培养中";

    private static string PresetName(KinshipAdultPreset preset) => preset switch
    {
        KinshipAdultPreset.ThreeYears => "3年",
        KinshipAdultPreset.TwelveXun => "12年",
        KinshipAdultPreset.SixteenXun => "16年",
        _ => "1年"
    };

    private string Ruler() => PersonName(Overview.RulerName, Overview.RulerNameKey);

    private string CityName() => Overview.RulerCityKey is { } key ? TraineeCopy.Of(Texts, key) : "";

    private string PersonName(string fallback, string? key) =>
        key is null ? fallback : TraineeCopy.Of(Texts, key);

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

    private void SmallLabel(string text, Rect2 rect, int size, HorizontalAlignment align, Color color,
        float lift = 3f)
    {
        rect = new Rect2(rect.Position - new Vector2(0, lift * S), rect.Size);
        Label(text, rect, size, align, color);
    }

    protected void Close()
    {
        Closed();
        QueueFree();
    }

    private static int FS(int n) => Math.Max(14, (int)MathF.Round(n * .74f));
    private static Vector2 L(float x, float y) => new((Ox + x) * S, (Oy + y) * S);
    private static Vector2 V(float w, float h) => new(w * S, h * S);
    private static Rect2 L(float x, float y, float w, float h) => new((Ox + x) * S, (Oy + y) * S, w * S, h * S);
}
