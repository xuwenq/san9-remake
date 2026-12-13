using Godot;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Text;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>Command navigation; the caller owns executable workflows.</summary>
public partial class MapCommandPopup : ModalView
{
    public Func<IReadOnlyList<OverlayBounds>> Obstacles { get; init; } = () => [];
    private IReadOnlyList<OverlayBounds> _lastObstacles = [];
    public TextureScope Textures { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public Action<string>? Activated { get; init; }
    private MapCommandList? _primaryMenu;
    private IReadOnlyList<(InformationMenuButton Button, MapCommandEntry Entry)> _primary => _primaryMenu?.Items ?? [];
    private readonly List<(InformationMenuButton Button, MapCommandEntry Entry)> _secondary = [];
    private Rect2 _menu;
    private Rect2? _submenu;
    private Vector2 _art;
    private MapCommandSummary? _summary;
    private MapCommandEntry? _hovered, _illustrated;
    private double _hoverTime;
    private bool _conditionVisible;
    private Vector2 _anchor, _pointer;
    private InformationMenuButton? _expandedButton;
    private string? _expandedGroupId;
    public (Vector2 Anchor, string? GroupId) Navigation => (_anchor, _expandedGroupId);
    public string Hint => _hovered is { } entry
        ? entry.UnavailableReasonKey is { } reason ? Texts.Resolve(reason)
            : entry.Hint ?? Texts.Resolve(CommandMenuSkin.HintKey(entry.Id))
        : "";

    public bool HintEnabled => _hovered?.Enabled ?? true;

    public override void _Ready()
    {
        Size = GetViewportRect().Size; MouseFilter = MouseFilterEnum.Stop; Hide();
        GetViewport().SizeChanged += Relayout;
    }

    public override void _ExitTree() => GetViewport().SizeChanged -= Relayout;

    private void Relayout()
    {
        Size = GetViewportRect().Size;
        _lastObstacles = Obstacles();
        if (_primary.Count == 0) return;
        var fitted = CommandMenuGeometry.PlacePrimary(_anchor.X, _anchor.Y, _primary.Count, Size.X, Size.Y, _lastObstacles);
        float x = (float)fitted.X, y = (float)fitted.Y;
        _menu = new(new(x, y), new((float)fitted.Width, (float)fitted.Height));
        var (artX, artY) = CommandMenuGeometry.Illustration(x, y, Size.X); _art = new(artX, artY);
        _primaryMenu!.Position = _menu.Position;
        if (_expandedButton is not null) LayoutSubmenu();
        var occupied = _lastObstacles.Concat(new[] { new OverlayBounds(_menu.Position.X, _menu.Position.Y, _menu.Size.X, _menu.Size.Y) }).ToList();
        if (_submenu is { } sub) occupied.Add(new(sub.Position.X, sub.Position.Y, sub.Size.X, sub.Size.Y));
        var art = OverlayLayout.Place(new(_art.X, _art.Y, 188, 278), new(268, 0, Math.Max(0, Size.X - 268), Size.Y), occupied);
        _art = new((float)art.X, (float)art.Y);
        QueueRedraw();
    }

    private void LayoutSubmenu()
    {
        var (x, y) = CommandMenuGeometry.Secondary(_expandedButton!.GlobalPosition.X - GlobalPosition.X, _expandedButton.GlobalPosition.Y - GlobalPosition.Y,
            _secondary.Count, Size.X, Size.Y);
        var fitted = OverlayLayout.Place(new(x, y, 68, _secondary.Count * 28), new(0, 0, Size.X, Size.Y),
            _lastObstacles.Concat(new[] { new OverlayBounds(_menu.Position.X, _menu.Position.Y, _menu.Size.X, _menu.Size.Y) }).ToArray());
        x = (float)fitted.X; y = (float)fitted.Y;
        _submenu = new(new(x, y), new(68, _secondary.Count * 28));
        for (int i = 0; i < _secondary.Count; i++) _secondary[i].Button.Position = new(x, y + 28 * i);
    }

    public void Open(IReadOnlyList<MapCommandEntry> entries, MapCommandSummary summary, Vector2 point, string? groupId = null)
    {
        Close();
        if (entries.Count == 0) return;
        _summary = summary;
        _anchor = _pointer = point;
        _primaryMenu = new MapCommandList { Textures = Textures, Texts = Texts, Activated = (entry, button) =>
        {
            if (entry.Children.Count > 0) Expand(entry, button);
            else Activated?.Invoke(entry.Id);
        } };
        AddChild(_primaryMenu); _primaryMenu.SetEntries(entries);
        if (_primary.FirstOrDefault(item => item.Entry.Id == groupId) is { Entry: { Children.Count: > 0 } group } item)
            Expand(group, item.Button);
        Relayout(); Show();
    }

    private InformationMenuButton AddSecondaryButton(MapCommandEntry entry, Vector2 point)
    {
        var button = new InformationMenuButton {
            Title = entry.Label ?? CommandText.Resolve(Texts, "title." + entry.Id), Disabled = !entry.Enabled, Textures = Textures, Position = point, Size = new(68, 28),
            SkinPrefix = $"command-secondary-{entry.Tone.ToString().ToLowerInvariant()}"
        };
        button.Pressed += () =>
        {
            if (!entry.Enabled) return;
            if (entry.Children.Count > 0) Expand(entry, button);
            else Activated?.Invoke(entry.Id);
        };
        AddChild(button);
        return button;
    }

    private void Expand(MapCommandEntry entry, InformationMenuButton selected)
    {
        foreach (var item in _secondary) { RemoveChild(item.Button); item.Button.QueueFree(); }
        _secondary.Clear();
        _expandedGroupId = entry.Id;
        _expandedButton = selected;
        for (int i = 0; i < entry.Children.Count; i++)
        {
            var child = entry.Children[i];
            var button = AddSecondaryButton(child, Vector2.Zero);
            _secondary.Add((button, child));
        }
        Relayout();
    }

    public void Close()
    {
        Hide();
        foreach (Node child in GetChildren()) { RemoveChild(child); child.QueueFree(); }
        _primaryMenu = null; _secondary.Clear(); _submenu = null; _summary = null; _expandedButton = null; _expandedGroupId = null;
        _hovered = _illustrated = null; _hoverTime = 0; _conditionVisible = false;
    }

    public override void _Process(double delta)
    {
        if (!Visible) return;
        if (!_lastObstacles.SequenceEqual(Obstacles())) Relayout();
        var hovered = _secondary.Concat(_primary).FirstOrDefault(item => item.Button.GetGlobalRect().HasPoint(_pointer)).Entry;
        if (_hovered != hovered)
        {
            _hovered = hovered; _hoverTime = 0; _conditionVisible = false;
            if (hovered is not null) _illustrated = hovered;
            QueueRedraw();
        }
        if (_hovered is { Children.Count: 0 } && !_conditionVisible)
        {
            _hoverTime += delta;
            if (_hoverTime >= 1) { _conditionVisible = true; QueueRedraw(); }
        }
    }

    public override void _Input(InputEvent input)
    {
        if (!Visible) return;
        if (input is InputEventMouseMotion motion) _pointer = motion.Position;
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        { Close(); GetViewport().SetInputAsHandled(); }
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right } mouse)
        {
            // Consume the release as well so dismissing cannot open the map's right-click menu.
            if (!mouse.Pressed) Close();
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mouse &&
            !_menu.HasPoint(mouse.Position) && _submenu?.HasPoint(mouse.Position) != true) Close();
        AcceptEvent();
    }

    private void Text(string value, Vector2 point, int width, int size = 16, HorizontalAlignment alignment = HorizontalAlignment.Center)
    {
        var font = GetThemeFont("font");
        var style = GameTextStyles.For(size == 24 ? GameTextRole.Header : GameTextRole.DetailBody);
        float baseline = (size - font.GetHeight(size)) / 2 + font.GetAscent(size);
        float textWidth = font.GetStringSize(value, fontSize: size).X;
        float offset = alignment == HorizontalAlignment.Right ? width - textWidth : alignment == HorizontalAlignment.Center ? (width - textWidth) / 2 : 0;
        GameTextPresenter.Draw(this, font, value, point + new Vector2(offset, baseline), style);
    }

    public override void _Draw()
    {
        if (_summary is not {} summary) return;
        DrawTexture(Textures.Get("command-summary-" + summary.Kind, this), new(8, 120));
        Text(summary.Name, new(38, 142), 120, 24);
        Text(summary.Status, new(177, 145), 32);
        if (summary.Icon is {} icon) DrawTexture(Textures.Get("command-summary-" + icon, this), new(225, 142));
        foreach (var row in summary.Rows)
        {
            Text(row.Label, new(48, row.Y), 64);
            Text(row.Value, new(148, row.Y), 85, alignment: row.Numeric ? HorizontalAlignment.Right : HorizontalAlignment.Center);
        }
        if (_illustrated is {} entry)
        {
            DrawTexture(Textures.Get("command-illustration-frame", this), _art);
            var artPosition = _art + new Vector2(14, 18);
            if (entry.IllustrationRole is { } role && Textures.Assets.ContainsKey(role))
            {
                if (Textures.TryGetReady(role, this, out var art))
                {
                    var size = new Vector2(160, 128);
                    var source = art.GetSize();
                    var crop = size * Math.Min(source.X / size.X, source.Y / size.Y);
                    DrawTextureRectRegion(art, new Rect2(artPosition, size), new Rect2((source - crop) / 2, crop));
                }
            }
            else
            {
                var fallback = entry.IllustrationRole is null ? entry.Id : "employ";
                DrawTexture(Textures.Get("command-illustration-" + fallback, this), artPosition);
            }
            if (_conditionVisible && _hovered == entry)
            {
                var card = _art + new Vector2(8, 162);
                DrawTexture(Textures.Get("command-condition", this), card);
                string[] lines = (entry.Hint ?? Texts.Resolve(CommandMenuSkin.DescriptionKey(entry.Id))).Split('\n');
                for (int i = 0; i < lines.Length; i++) Text(lines[i], card + new Vector2(2, 6 + i * 16), 168, alignment: HorizontalAlignment.Left);
            }
        }
    }
}