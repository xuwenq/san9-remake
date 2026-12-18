using Godot;
using San9.Application;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>亲属簿册与选人窗口共用的底色、边框和标题区。</summary>
internal static class KinshipChrome
{
    internal static Control Scrim(Vector2 size) => new ColorRect
    {
        Size = size, Color = new Color(0, 0, 0, .35f), MouseFilter = Control.MouseFilterEnum.Ignore
    };

    internal static CommandWindow Window(TextureScope textures, Rect2 frame, string title, Action? close = null) => new()
    {
        Textures = textures, Title = title, Position = frame.Position + new Vector2(58, 76),
        Size = frame.Size - new Vector2(112, 132), ShowActions = false,
        ShowClose = close is not null, Closed = close!
    };

    internal static InformationMenuButton Action(TextureScope textures, Rect2 rect, string title, int fontSize,
        Action pressed, bool primary = false, bool disabled = false, bool cancel = false)
    {
        string skin = cancel ? "cancel" : primary ? "accept" : "edit";
        var button = CommandWindow.CreateActionButton(textures, title, skin, rect, pressed, fontSize);
        button.Disabled = disabled;
        return button;
    }

    internal static TraineePortrait Bust(TextureService service, Rect2 slot, int personId, string? portraitKey) => new()
    {
        Service = service, Role = TraineeSpeechView.BustRole(service, personId, portraitKey),
        Position = slot.Position, Size = slot.Size, MouseFilter = Control.MouseFilterEnum.Ignore
    };

    internal static StyleBoxFlat Box(Color fill, Color edge) => new()
    {
        BgColor = fill, BorderColor = edge,
        BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
        CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4,
        CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4
    };

    internal static Panel Surface(Rect2 rect, Color color, Color edge)
    {
        var panel = new Panel { Position = rect.Position, Size = rect.Size, MouseFilter = Control.MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", Box(color, edge));
        return panel;
    }
}

/// <summary>结义和婚姻共用武将情报的大头像规格、金框和按钮锚点。</summary>
public abstract partial class KinshipPortraitPage : FixedPage
{
    private static readonly Rect2 TitlePlate = new(326, 33, 372, 60);
    private static readonly Rect2 ReturnSlot = new(875, 684, 113, 49);
    protected const float PortraitTop = 170;
    private const float PortraitWidth = 280, PortraitHeight = 413;

    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Action Closed { get; init; } = () => { };
    public Action Back { get; init; } = () => { };

    protected Control Layout { get; private set; } = null!;
    private readonly GameTextPresenter _text = new();
    private GameDialog? _notice;
    protected abstract string Heading { get; }
    protected abstract string HelpText { get; }
    protected abstract void BuildPortraits();

    internal static readonly string[] ArtRoles =
    [
        "detail-portrait-frame", "detail-title-left", "detail-title-middle", "detail-title-right",
        "detail-name-left", "detail-name-middle", "detail-name-right",
        "detail-help", "detail-help-1", "detail-help-2",
        "detail-close-icon", "detail-close-icon-1", "detail-close-icon-2"
    ];

    protected override Color PageBackground => new(0, 0, 0, .4f);
    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        Layout = new Control { Size = Size, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(Layout);
        var art = new Node2D();
        art.Draw += () =>
        {
            art.DrawTexture(Textures.Get("trainee-ui-common-frame-gold", art), new(-2, -2));
            DrawStrip(art, "detail-title", TitlePlate);
        };
        Layout.AddChild(art);
        Textures.BindRedraw(art);
        Center(Layout, Heading, new(TitlePlate.Position.X, 44, TitlePlate.Size.X, 35), 31);

        Icon("detail-help", "Help", new(933, 32), "说明", () => Notice(HelpText));
        Icon("detail-close-icon", "Close", new(964, 56), "关闭", Back);
        var back = new TraineeSkinButton
        {
            Name = "Return", Textures = Textures, Kind = TraineeSkinButton.Variant.Confirm,
            Position = ReturnSlot.Position, Size = ReturnSlot.Size, Title = "返回", FontSize = 23, Pressed = Back
        };
        Layout.AddChild(back);
        BuildPortraits();
    }

    private void Icon(string role, string name, Vector2 at, string hint, Action pressed)
    {
        var button = new TextureButton { Name = name, Position = at, TooltipText = hint,
            TextureNormal = Textures.Get(role, this), TextureHover = Textures.Get(role + "-1", this),
            TexturePressed = Textures.Get(role + "-2", this) };
        button.Pressed += pressed;
        Layout.AddChild(button);
    }

    private void DrawStrip(CanvasItem canvas, string role, Rect2 bounds) =>
        SkinPainter.Strip(canvas, Textures.Get(role + "-left", canvas), Textures.Get(role + "-middle", canvas),
            Textures.Get(role + "-right", canvas), bounds);

    protected string PersonName(string fallback, string? key) => key is null ? fallback : TraineeCopy.Of(Texts, key);

    protected void Inset(Rect2 bounds, bool copper = false)
    {
        Layout.AddChild(new TextureRect { Position = bounds.Position, Size = bounds.Size,
            Texture = Textures.Get(copper ? "kinship-ui-panel_copper" : "kinship-ui-panel_ink", this),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, MouseFilter = MouseFilterEnum.Ignore });
    }

    protected AcceptDialog Roster(string title)
    {
        var theme = new Theme { DefaultFont = GetThemeFont("font"), DefaultFontSize = 17 };
        foreach (string type in new[] { "Button", "LineEdit", "Label" })
        {
            theme.SetColor("font_color", type, new Color("f3e5bf"));
            theme.SetColor("font_hover_color", type, new Color("ffe7a2"));
            theme.SetColor("font_disabled_color", type, new Color("b8aa91"));
        }
        foreach (var (state, fill, edge) in new[] { ("normal", "242929", "796341"), ("hover", "433722", "cda45c"),
            ("pressed", "5a3022", "e3ba75"), ("disabled", "201f20", "50463a") })
            theme.SetStylebox(state, "Button", KinshipChrome.Box(new Color(fill), new Color(edge)));
        theme.SetStylebox("normal", "LineEdit", KinshipChrome.Box(new Color("141b20"), new Color("836f4c")));
        var panel = KinshipChrome.Box(new Color("191f24"), new Color("b49560"));
        panel.ContentMarginLeft = panel.ContentMarginRight = panel.ContentMarginTop = panel.ContentMarginBottom = 14;
        theme.SetStylebox("panel", "AcceptDialog", panel);
        return new AcceptDialog { Theme = theme, Title = title, OkButtonText = "返回", Exclusive = true };
    }

    protected void Ruler(float x) => MakeSlot(x, "君主", Overview.RulerId,
        PersonName(Overview.RulerName, Overview.RulerNameKey), Overview.RulerPortrait);

    protected Control MakeSlot(float x, string relationship, int? personId, string? name, string? portraitKey,
        Action? activate = null, string? hint = null)
    {
        var slot = new Control { Position = new(x, PortraitTop), Size = new(PortraitWidth, PortraitHeight),
            MouseFilter = MouseFilterEnum.Ignore };
        Layout.AddChild(slot);
        Center(slot, relationship, new(0, -53, PortraitWidth, 35), 21, new Color("dbc294"));
        slot.AddChild(new NinePatchRect
        {
            Texture = Textures.Get("detail-portrait-frame", this), Size = slot.Size, DrawCenter = false,
            PatchMarginLeft = 17, PatchMarginRight = 17, PatchMarginTop = 17, PatchMarginBottom = 17,
            MouseFilter = MouseFilterEnum.Ignore
        });
        if (personId is int id)
        {
            string role = $"information-person-{id}";
            var portrait = new AsyncPortrait
            {
                Service = Service, Role = Service.Roles.ContainsKey(role) ? role : TraineePortrait.RoleOf(portraitKey),
                Position = new(4, 3), Size = new(273, 408), Stretch = TextureRect.StretchModeEnum.KeepAspectCovered,
                MouseFilter = MouseFilterEnum.Ignore
            };
            slot.AddChild(portrait);
        }
        else
        {
            slot.AddChild(new ColorRect { Position = new(2, 2), Size = slot.Size - new Vector2(4, 4),
                Color = new Color("100c0a99"), MouseFilter = MouseFilterEnum.Ignore });
            Center(slot, "＋", new(0, 151, PortraitWidth, 64), 44, new Color("c2a272"));
            Center(slot, "选择对象", new(0, 213, PortraitWidth, 43), 23, new Color("d2b984"));
        }
        slot.AddChild(new PortraitCornerOverlay
        {
            Textures = Textures, Bounds = new(Vector2.Zero, slot.Size), Size = slot.Size, MouseFilter = MouseFilterEnum.Ignore
        });
        if (name is not null)
        {
            var strip = new Node2D();
            strip.Draw += () => DrawStrip(strip, "detail-name", new(35, 429, 210, 28));
            slot.AddChild(strip);
            Textures.BindRedraw(strip);
            Center(slot, name, new(35, 429, 210, 28), 26);
        }
        if (activate is not null)
        {
            var target = new Button { Name = "PortraitAction", Size = slot.Size, Flat = true,
                TooltipText = hint ?? "选择对象", MouseDefaultCursorShape = CursorShape.PointingHand };
            target.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
            target.AddThemeStyleboxOverride("hover", KinshipChrome.Box(new Color("ffffff0d"), new Color("dfbd70")));
            target.AddThemeStyleboxOverride("pressed", KinshipChrome.Box(new Color("ffffff18"), new Color("dfbd70")));
            target.AddThemeStyleboxOverride("focus", KinshipChrome.Box(Colors.Transparent, new Color("dfbd70")));
            target.Pressed += activate;
            slot.AddChild(target);
        }
        return slot;
    }

    protected Label Center(Control parent, string value, Rect2 bounds, int size, Color? color = null)
    {
        var label = new Label { Text = value, Position = bounds.Position, Size = bounds.Size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        _text.Apply(label, new GameTextStyle(size, color ?? new Color("f3e6cb"),
            GameTextEffect.Outline, new Color("20170d")));
        parent.AddChild(label);
        return label;
    }

    protected void Notice(string message)
    {
        if (_notice is not null) return;
        var notice = new GameDialog { Textures = Textures, PreferredWidth = 640 };
        _notice = notice;
        notice.SetNotice(message);
        notice.Closed += notice.QueueFree;
        notice.TreeExiting += () => _notice = null;
        AddChild(notice);
        notice.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        ModalStack.Find(this)?.Register(notice);
    }

    public override void _Input(InputEvent input) => HandleRightBack(input, Back);

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        GetViewport().SetInputAsHandled();
        if (_notice is not null) _notice.QueueFree();
        else Back();
    }

    public override void _ExitTree() => _text.Dispose();
}
