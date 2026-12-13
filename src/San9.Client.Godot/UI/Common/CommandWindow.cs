using San9.Content.Text;
using Godot;

namespace San9.Client.Godot;

/// <summary>Command chrome anchored to the caller’s content rectangle. Content and command state belong to the caller.</summary>
public partial class CommandWindow : Control
{
    public TextCatalog Texts { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public string Title { get; init; } = "";
    public Action Help { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    public Action? Cancelled { get; init; }
    public Action Accepted { get; init; } = null!;
    public bool CanAccept { get; init; } = true;
    public InformationMenuButton? AcceptButton { get; private set; }
    public bool CanClose { get; init; } = true;
    public bool ShowActions { get; init; } = true;
    public bool ShowCancel { get; init; } = true;
    public bool ShowClose { get; init; } = true;
    public string? AcceptTitle { get; init; }
    public string? CancelTitle { get; init; }
    public int ActionRightInset { get; init; } = 42;
    public Action<string?>? HintChanged { get; init; }
    public string? AcceptHint { get; init; }
    public string? CancelHint { get; init; }
    public string? HelpHint { get; init; }
    public string? CloseHint { get; init; }
    private readonly GameTextPresenter _text = new();
    private Node2D _background = null!;
    private ShaderMaterial? _backgroundMaterial;
    private Vector2 _backgroundSize;
    private bool SmallFrame => Size.X < 416 || Size.Y < 312;
    private string FrameKey(string role) => "deployment-" + (SmallFrame && role is not ("left-edge" or "right-edge") ? "small-" : "") + role;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _background = new() { ShowBehindParent = true, Visible = false };
        _background.Draw += () => _background.DrawRect(new(new(-32, -64), Size + new Vector2(64, 128)), Colors.White);
        AddChild(_background);
        var title = new Label { Text = Title, Position = new(16, -60), Size = new(Title.Length * 24 + 8, 32),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(title);
        _text.Apply(title, new(24, new Color("f8f850"), GameTextEffect.Outline, new Color("5828c8")));
        if (Help is { } help) BindHint(Icon("help", new(Size.X - 40, -56), help), HelpHint);
        if (ShowClose) BindHint(Icon("close", new(Size.X - 8, -36), Closed, !CanClose), CloseHint);
        if (!ShowActions) return;
        var accept = ActionButton(AcceptTitle ?? CommandText.Resolve(Texts, "action.execute"), "accept", new(Size.X - (SmallFrame ? 26 : ActionRightInset) - (ShowCancel ? 168 : 124), Size.Y + (SmallFrame ? 21 : 20), 80, 48), Accepted);
        AcceptButton = accept;
        accept.Disabled = !CanAccept;
        BindHint(accept, AcceptHint);
        if (ShowCancel) BindHint(ActionButton(CancelTitle ?? CommandText.Resolve(Texts, "action.cancel"), "cancel", new(Size.X - (SmallFrame ? 26 : ActionRightInset) - 80, Size.Y + (SmallFrame ? 21 : 20), 80, 48), Cancelled ?? Closed), CancelHint);
    }

    public void BindHint(Control control, string? hint)
    {
        control.MouseEntered += () => HintChanged?.Invoke(hint);
        control.MouseExited += () => HintChanged?.Invoke(null);
    }

    public InformationMenuButton ActionButton(string title, string skin, Rect2 bounds, Action action)
    {
        var button = CreateActionButton(Textures, title, skin, bounds, action);
        AddChild(button);
        return button;
    }

    /// <summary>Creates an unparented button so page content can own its drawing and input layer.</summary>
    public static InformationMenuButton CreateActionButton(TextureScope textures, string title, string skin, Rect2 bounds, Action action, int? fontSize = null)
    {
        var button = new InformationMenuButton { Title = title, SkinPrefix = "deployment-" + skin, Textures = textures,
            Position = bounds.Position, Size = bounds.Size,
            // The edit skin reserves transparent space beyond its visible button plate.
            TextInsets = skin == "edit" ? new(0, 0, 8, 6) : Vector4.Zero,
            TextStyle = (hovered, pressed, disabled) => new(fontSize ?? (skin == "edit" ? 16 : 24),
                new Color(disabled ? hovered ? "000000" : "a4a4a4" : hovered || pressed ? "f0f0f0" : "d8d8d8"),
                GameTextEffect.Outline, new Color(disabled ? hovered ? "f0f0f0" : "000000" : hovered || pressed
                    ? skin == "edit" ? "800090" : skin == "cancel" ? "983810" : "005028" : "000000")) };
        button.Pressed += action;
        return button;
    }

    private TextureButton Icon(string role, Vector2 at, Action action, bool disabled = false)
    {
        var button = new TextureButton { Position = at, TextureNormal = Textures.Get("deployment-" + role, this),
            TextureHover = Textures.Get("deployment-" + role + "-1", this), TexturePressed = Textures.Get("deployment-" + role + "-2", this),
            TextureDisabled = Textures.Get("deployment-" + role + "-3", this), Disabled = disabled };
        button.Pressed += action; AddChild(button); return button;
    }

    public override void _Process(double delta)
    {
        // Derived from the current skin and content size; never persisted as content.
        if (_backgroundMaterial is not null && _backgroundSize == Size) return;
        // The command base selects background 270 independently of the frame size.
        string[] roles = ["deployment-background", FrameKey("cutout-top-left"), FrameKey("cutout-top-right"), FrameKey("cutout-bottom-left")];
        if (!Textures.AreReady(roles)) return;
        _backgroundMaterial ??= new() { Shader = GD.Load<Shader>("res://shaders/command_window_background.gdshader") };
        string[] names = ["background", "top_left", "top_right", "bottom_left"];
        for (int i = 0; i < roles.Length; i++)
        {
            var texture = (AtlasTexture)Textures.Get(roles[i], _background);
            var region = texture.Region;
            _backgroundMaterial.SetShaderParameter(names[i] + "_texture", texture.Atlas);
            _backgroundMaterial.SetShaderParameter(names[i] + "_region", new Vector4(region.Position.X, region.Position.Y, region.Size.X, region.Size.Y));
        }
        _backgroundMaterial.SetShaderParameter("surface_size", Size + new Vector2(64, 128));
        _background.Material = _backgroundMaterial; _backgroundSize = Size;
        _background.Show(); _background.QueueRedraw(); QueueRedraw();
    }
    public override void _Draw()
    {
        float titleWidth = 160 + Title.Length * 16;
        Strip("title", new(-24, -72, titleWidth, 56));
        Tile("top-edge", new(-24 + titleWidth, -72, Size.X - (SmallFrame ? 88 : 112) - (-24 + titleWidth), Textures.Get(FrameKey("top-edge"), this).GetHeight()));
        float footerLeft = Size.X - (SmallFrame ? 266 : 298);
        float edgeLeft = SmallFrame ? 28 : 116;
        Strip("footer", new(footerLeft, Size.Y + 16, SmallFrame ? 280 : 296, 56));
        Tile("edge", new(edgeLeft, Size.Y + 56, footerLeft - edgeLeft, Textures.Get(FrameKey("edge"), this).GetHeight()));
        Tile("left-edge", new(-36, SmallFrame ? 8 : 104, Textures.Get("deployment-left-edge", this).GetWidth(), Size.Y - (SmallFrame ? 28 : 136)));
        Tile("right-edge", new(Size.X + 25, SmallFrame ? 12 : 88, Textures.Get("deployment-right-edge", this).GetWidth(), Size.Y - (SmallFrame ? 28 : 120)));
        foreach (var (role, at) in new (string, Vector2)[] { ("top-left", new(-62, -79)), ("top-right", new(Size.X - 112, -80)),
            ("bottom-left", new(-64, Size.Y - 96)), ("bottom-right", new(Size.X - 24, Size.Y - 96)) })
            DrawTexture(Textures.Get(FrameKey(role), this), at);
    }
    private void Tile(string role, Rect2 rect) => SkinPainter.Tile(this, Textures.Get(FrameKey(role), this), rect);
    private void Strip(string role, Rect2 rect) => SkinPainter.Strip(this, Textures.Get(FrameKey(role + "-left"), this),
        Textures.Get(FrameKey(role + "-middle"), this), Textures.Get(FrameKey(role + "-right"), this), rect);
    public override void _ExitTree() { _text.Dispose(); _backgroundMaterial?.Dispose(); }
}