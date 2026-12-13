using System.Collections.Immutable;
using Godot;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Rendering;
using San9.Core.Domain;

namespace San9.Client.Godot;

/// <summary>
/// A candidate's bust. The promotion screens are new surfaces, so they prefer the transparent half-body portrait —
/// <c>portrait/{n}</c> is the raw 608x968 cut-out with an alpha channel, which is exactly the picture the wood
/// dialogue crops. The trailing digits are read out of either <c>portrait/{n}</c> or the older <c>portrait-{n}</c>
/// so a save written before the key was normalized still shows its picture instead of an empty frame.
/// </summary>
public partial class TraineePortrait : AsyncPortrait
{
    /// <summary>Reads the trailing number out of <c>portrait/822</c> or <c>portrait-822</c>; -1 when there is none.</summary>
    public static int IdOf(string? key)
    {
        if (key is not null && key.StartsWith("kinship/", StringComparison.Ordinal))
            return KinshipPortraits.IdOf(key);
        if (key is null) return -1;
        int end = key.Length, start = end;
        while (start > 0 && char.IsAsciiDigit(key[start - 1])) start--;
        return start < end && int.TryParse(key.AsSpan(start, end - start), out int id) && id >= 0 ? id : -1;
    }

    /// <summary>The asset role for a stored portrait key; null when the key carries no usable id.</summary>
    public static string? RoleOf(string? key) => IdOf(key) is var id and >= 0 ? $"portrait/{id}" : null;

    public static TraineePortrait Create(TextureService service, string? portraitKey, Vector2 size) => new()
    {
        Service = service, Role = RoleOf(portraitKey), Stretch = StretchModeEnum.KeepAspectCentered,
        Position = Vector2.Zero, Size = size, CustomMinimumSize = size, MouseFilter = MouseFilterEnum.Ignore
    };
}

/// <summary>
/// 正式包的雷达图：背面网格来自 <c>radar_back</c>，本控件只叠四个彩色象限与边框。轴按顺时针
/// 统率/政治/智力/武力，与切图上的轴标一致；半径按 0..100 的比值取，不按个人上限，和旁边的数值保持同一口径。
/// </summary>
public partial class TraineeRadar : Control
{
    private static readonly Color LeadershipAxis = new("c8a76c"), PoliticsAxis = new("75a7a4"),
        IntelligenceAxis = new("92ab76"), WarAxis = new("b57058");
    /// <summary>上、右、下、左四轴依次读 统率、政治、智力、武力——调用方已按雷达轴序排好，这里不再重排。</summary>
    public float[] Values { get; init; } = [];
    private const float AbilityScale = 100f;

    public override void _Ready() => MouseFilter = MouseFilterEnum.Ignore;

    public override void _Draw()
    {
        if (Values.Length < 4) return;
        var center = Size / 2;
        float radius = Mathf.Min(Size.X, Size.Y) / 2 - 1;
        int[] source = [0, 1, 2, 3];
        Color[] colors = [LeadershipAxis, PoliticsAxis, IntelligenceAxis, WarAxis];
        var points = new Vector2[4];
        for (int i = 0; i < 4; i++)
        {
            float angle = -Mathf.Pi / 2 + i * Mathf.Pi / 2;
            float value = Mathf.Clamp(Values[source[i]] / AbilityScale, 0, 1) * radius;
            points[i] = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * value;
        }
        for (int i = 0; i < 4; i++)
            DrawColoredPolygon([center, points[i], points[(i + 1) % 4]], new Color(colors[i], .55f));
        for (int i = 0; i < 4; i++)
            DrawLine(points[i], points[(i + 1) % 4], new Color("e8d6ae"), 1);
        DrawCircle(center, 2f, new Color("f0e2c0"));
    }
}

/// <summary>
/// The four ability bars. Current fills on the absolute 0..100 scale and the starting point keeps a tick, so growth
/// reads without arithmetic. The scale is deliberately not the ceiling: a bar drawn against the cap would hand the
/// player the very number the screen hides — he gets 「卓著」 next to the value instead, and has to guess the rest.
/// </summary>
public partial class TraineeAbilityBars : VBoxContainer
{
    public TextCatalog Texts { get; init; } = null!;
    public ImmutableArray<TraineeAbilityRow> Rows { get; init; } = [];
    /// <summary>The window's label presenter. Shared so four rows cost one settings object per style, not eight.</summary>
    public GameTextPresenter Text { get; init; } = null!;
    public GameTextStyle Style { get; init; } = GameTextStyles.For(GameTextRole.Building);

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 2);
        foreach (var row in Rows)
        {
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 8);
            AddChild(line);
            line.AddChild(Make(TraineeCopy.Of(Texts, row.LabelKey), 40));
            line.AddChild(new Bar { Row = row, CustomMinimumSize = new(176, 12) });
            line.AddChild(Make($"{row.Current} {TraineeCopy.Of(Texts, TraineeTextKeys.Aptitude(row.Band))}", 64));
        }

        Label Make(string text, int width)
        {
            var label = new Label { Text = text, CustomMinimumSize = new(width, 0), VerticalAlignment = VerticalAlignment.Center };
            Text.Apply(label, Style);
            return label;
        }
    }

    private partial class Bar : Control
    {
        // Warm, low-saturation colours: the bar sits on the wooden information frame, where the old dark-navy track
        // and cyan fill read as a different application.
        private static readonly Color Track = new(0, 0, 0, .45f), Fill = new("c8a24f"), Start = new("f0f0f0"), Edge = new("6b5233");
        /// <summary>The ability scale itself, not the candidate's ceiling — see the class summary.</summary>
        private const float AbilityScale = 100f;
        public TraineeAbilityRow Row { get; init; } = null!;

        public override void _Draw()
        {
            var size = Size;
            DrawRect(new(Vector2.Zero, size), Track);
            float ratio = Mathf.Clamp(Row.Current / AbilityScale, 0, 1);
            DrawRect(new(Vector2.Zero, new Vector2(size.X * ratio, size.Y)), Fill);
            if (Row.Initial > 0)
            {
                float start = Mathf.Clamp(Row.Initial / AbilityScale, 0, 1);
                DrawLine(new(size.X * start, 0), new(size.X * start, size.Y), Start, 2);
            }
            DrawRect(new(Vector2.Zero, size), Edge, false, 1);
        }
    }
}

/// <summary>
/// ③ The xun countdown as a bar rather than a number. Nine xun is a budget, and a budget is read at a glance: the
/// bar empties toward the right as the countdown drops, keeps a tick at 「已过一半」 and shows the frozen state while
/// the candidate is away, because 「剩余 9 旬」 and 「剩余 9 旬（暂离）」 are the same number but not the same situation.
/// </summary>
public partial class TraineeCountdownBar : Control
{
    // Same palette as the ability bars: both sit on the wooden information frame.
    private static readonly Color Track = new(0, 0, 0, .45f), Fill = new("c8a24f"),
        Halfway = new("f0f0f0"), Frozen = new("8a8f96"), Edge = new("6b5233");

    public int Remaining { get; init; }
    public int Total { get; init; } = 9;
    /// <summary>The Away flag: the bar is drawn flat so a frozen countdown never looks like progress.</summary>
    public bool IsAway { get; init; }

    public override void _Draw()
    {
        var size = Size;
        DrawRect(new(Vector2.Zero, size), Track);
        float ratio = Total <= 0 ? 0 : Mathf.Clamp(Remaining / (float)Total, 0, 1);
        DrawRect(new(Vector2.Zero, new Vector2(size.X * ratio, size.Y)), IsAway ? Frozen : Fill);
        float halfway = Mathf.Clamp(5 / (float)Math.Max(1, Total), 0, 1);
        DrawLine(new(size.X * halfway, 0), new(size.X * halfway, size.Y), Halfway, 1);
        DrawRect(new(Vector2.Zero, size), Edge, false, 1);
    }
}

/// <summary>
/// 正式美术包里的按钮：浅色的「决定/接受」和深色的方针条各有一套底图。文字是客户端叠的，按钮状态只换底图，
/// 所以同一行的文字不会因为悬停而跳动。
/// </summary>
public partial class TraineeSkinButton : Control
{
    public enum Variant { Accept, Policy, Confirm, Pick, Row }

    public TextureScope Textures { get; init; } = null!;
    public Variant Kind { get; init; } = Variant.Accept;
    private string _title = "";
    public string Title { get => _title; set { _title = value; if (_label is not null) _label.Text = value; } }
    public Action Pressed { get; set; } = () => { };
    public HorizontalAlignment TextAlignment { get; init; } = HorizontalAlignment.Center;
    public Vector4 TextInsets { get; init; } = Vector4.Zero;
    public int FontSize { get; init; } = 14;
    public bool LightText { get; init; }
    public bool Selected { get; set; }
    private bool _disabled;
    public bool Disabled
    {
        get => _disabled;
        set
        {
            _disabled = value;
            _down = false;
            Modulate = value ? new Color(.65f, .65f, .65f) : Colors.White;
            QueueRedraw();
        }
    }
    private Label _label = null!;
    private bool _hover, _down;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        _label = new Label
        {
            Text = Title, Position = new(TextInsets.X, TextInsets.Y),
            Size = new(Size.X - TextInsets.X - TextInsets.Z, Size.Y - TextInsets.Y - TextInsets.W),
            HorizontalAlignment = TextAlignment, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _label.AddThemeFontSizeOverride("font_size", FontSize);
        var light = LightText || Kind is Variant.Confirm or Variant.Pick;
        _label.AddThemeColorOverride("font_color", Color.FromHtml(light ? "#f8efdc" : "#3e2d17"));
        if (light)
        {
            // 红底按钮上深褐色几乎看不见（用户反馈），浅字再压一层暗描边，缩到 1024 也读得清。
            _label.AddThemeColorOverride("font_outline_color", Color.FromHtml("#40231a"));
            _label.AddThemeConstantOverride("outline_size", 2);
        }
        AddChild(_label);
        Resized += LayoutLabel;
        LayoutLabel();
        Textures.BindRedraw(this);
    }

    private void LayoutLabel()
    {
        if (_label is null) return;
        _label.Position = new(TextInsets.X, TextInsets.Y);
        _label.Size = new(Size.X - TextInsets.X - TextInsets.Z, Size.Y - TextInsets.Y - TextInsets.W);
    }

    public override void _Draw()
    {
        string state = Selected ? "selected" : _hover ? "hover" : "normal";
        string role = Kind switch
        {
            Variant.Policy => $"trainee-ui-mentor-policy-{state}",
            Variant.Confirm => $"trainee-ui-training-confirm-{(_hover ? "hover" : "normal")}",
            Variant.Pick => $"trainee-ui-mentor-pick-{(_hover ? "hover" : "normal")}",
            Variant.Row => "trainee-ui-officer-row-mid",
            _ => $"trainee-ui-officer-accept-{(_hover ? "hover" : "normal")}"
        };
        if (!Textures.Assets.ContainsKey(role)) return;
        DrawTextureRect(Textures.Get(role, this), new Rect2(Vector2.Zero, Size), false);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (Disabled) return;
        PersonnelInputTrace.Input("skin-button", this, @event, $"page={PersonnelInputTrace.Describe(GetParent())} armed={_down}");
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            if (button.Pressed) { _down = true; QueueRedraw(); AcceptEvent(); }
            else if (_down) { _down = false; QueueRedraw(); Pressed(); AcceptEvent(); }
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseEnter) { _hover = true; QueueRedraw(); }
        else if (what == NotificationMouseExit) { _hover = false; _down = false; QueueRedraw(); }
    }
}

/// <summary>
/// ⑤ 训练选择卡：一张不带动画的纸卡底图，标题和副文由客户端叠。点击只选中，确定后提交。
/// </summary>
public partial class TraineeTrainingCard : Control
{
    public TextureScope Textures { get; init; } = null!;
    public int Project { get; init; }
    public string CardTitle { get; init; } = "";
    public string CardSubtitle { get; init; } = "";
    public Action Pressed { get; set; } = () => { };
    private bool _hover;
    public bool Selected { get; set; }

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        MouseDefaultCursorShape = CursorShape.PointingHand;
        float textX = Size.X * .36f;
        var title = new Label
        {
            Text = CardTitle, Position = new(textX, 7), Size = new(Size.X - textX - 8, 36),
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        title.AddThemeFontSizeOverride("font_size", 17);
        title.AddThemeColorOverride("font_color", Color.FromHtml("#3e2d17"));
        AddChild(title);
        var subtitle = new Label
        {
            Text = CardSubtitle, Position = new(textX, 47), Size = new(Size.X - textX - 8, Size.Y - 49),
            AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, MouseFilter = MouseFilterEnum.Ignore
        };
        subtitle.AddThemeFontSizeOverride("font_size", 14);
        subtitle.AddThemeColorOverride("font_color", Color.FromHtml("#564021"));
        AddChild(subtitle);
        Textures.BindRedraw(this);
    }

    public override void _Draw()
    {
        string role = $"trainee-ui-training-card-{Project:00}-{(_hover || Selected ? "hover" : "normal")}";
        if (!Textures.Assets.ContainsKey(role)) return;
        DrawTextureRect(Textures.Get(role, this), new Rect2(Vector2.Zero, Size), false);
        if (Selected) DrawRect(new Rect2(new(2, 2), Size - new Vector2(4, 4)), new Color("f1d289"), false, 2);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
        {
            AcceptEvent();
            Pressed();
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationMouseEnter) { _hover = true; QueueRedraw(); }
        else if (what == NotificationMouseExit) { _hover = false; QueueRedraw(); }
    }
}

/// <summary>
/// The native button grid with the interface scrollbar. Rows step 24 like every native menu, so the scrollbar moves a
/// row at a time instead of by pixels; the container's own bar is hidden because its modern grey track is the one
/// piece of this screen the skin cannot cover.
/// </summary>
public partial class TraineeChoiceList : Control
{
    public TextureScope Textures { get; init; } = null!;
    public int Columns { get; init; } = 2;
    /// <summary>Buttons to place, left to right, top to bottom. The view builds them so it keeps their identity.</summary>
    public IReadOnlyList<Control> Items { get; init; } = [];
    private ScrollContainer _scroll = null!;
    private GridContainer _grid = null!;
    private SkinnedScrollBar _bar = null!;
    private VScrollBar _range = null!;
    private bool _syncing;
    private float _rowHeight = TraineeWindow.RowStep;

    public override void _Ready()
    {
        _scroll = new ScrollContainer
        {
            Position = Vector2.Zero, Size = Size, VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        AddChild(_scroll);
        _grid = new GridContainer { Columns = Columns };
        _grid.AddThemeConstantOverride("h_separation", 8);
        _grid.AddThemeConstantOverride("v_separation", 0);
        _scroll.AddChild(_grid);
        foreach (var item in Items) _grid.AddChild(item);
        _range = _scroll.GetVScrollBar();
        _range.Visible = false;
        _range.ValueChanged += value => { if (!_syncing) SetBar((int)value / (int)Math.Max(1, _rowHeight)); };
        _bar = new SkinnedScrollBar { Skin = ScrollBarSkin.FromInterface(Textures) };
        AddChild(_bar);
        _bar.Range.ValueChanged += value => { if (_syncing) return; SetScroll((int)value * (int)Math.Max(1, _rowHeight)); };
        Resized += Layout;
        Layout();
    }

    private void Layout()
    {
        float rowHeight = Math.Max(TraineeWindow.RowStep,
            Items.Count == 0 ? TraineeWindow.RowStep : Items.Max(item => item.Size.Y));
        _rowHeight = rowHeight;
        int visible = Math.Max(1, (int)(Size.Y / rowHeight));
        int rows = (Items.Count + Columns - 1) / Math.Max(1, Columns);
        float width = Math.Max(0, Size.X - 24);
        float column = (width - (Columns - 1) * 8) / Columns;
        // Whole rows only: a viewport that ends mid-row shows a clipped line under the scrollbar.
        float height = Math.Min(Size.Y, visible * rowHeight);
        foreach (var item in Items) item.CustomMinimumSize = new(column, rowHeight);
        _scroll.Size = new(width, height);
        _grid.CustomMinimumSize = new(width, rows * rowHeight);
        _bar.Position = new(Size.X - 16, 0);
        _bar.Size = new(16, height);
        _bar.Visible = rows > visible;
        _syncing = true;
        _bar.Range.MaxValue = Math.Max(visible, rows);
        _bar.Range.Page = visible;
        _syncing = false;
        _bar.UpdateArrows();
    }

    private void SetBar(int row)
    {
        _syncing = true;
        _bar.Range.Value = row;
        _syncing = false;
        _bar.UpdateArrows();
    }

    private void SetScroll(int pixels)
    {
        _syncing = true;
        _range.Value = pixels;
        _syncing = false;
    }
}

/// <summary>
/// Copy for the promotion screens with the failure mode removed. <see cref="TextCatalog.Resolve"/> throws on a key
/// the catalog does not carry; inside a view that turns one missing string into a blank window, which reads as
/// "the feature is broken" rather than "this line has no text". Printing the key and warning is louder and cheaper.
/// </summary>
internal static class TraineeCopy
{
    public static string Of(TextCatalog texts, string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        try { return texts.Resolve(key); }
        catch (InvalidDataException error)
        {
            GD.PushWarning($"人才培养文案缺失 {key}：{error.Message}");
            return key;
        }
    }
}

/// <summary>
/// Shared shell for the promotion windows: the native information frame, a 24px title row, the close button in the
/// same row, and a body the four screens fill. The frame and the buttons come from the interface skin so the pages
/// sit in the same family as the information and context menus; the body keeps plain containers because the content
/// inside is ours, not the original's.
/// </summary>
public abstract partial class TraineeWindow : FixedPage
{
    /// <summary>The native button strip is 8x24, so every row in these pages steps 24.</summary>
    public const int RowStep = 24;
    public const int Inset = 16;

    protected override Color PageBackground => new(0, 0, 0, .55f);
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    /// <summary>The interface skin scope owned by the HUD entry; the frame and the buttons both draw from it.</summary>
    public TextureScope Textures { get; init; } = null!;
    public Action Closed { get; init; } = () => { };
    protected VBoxContainer Body { get; private set; } = null!;
    /// <summary>事件横幅会盖住标题牌，子类可把标题抬到横幅之上。</summary>
    protected TextureRect TitlePlate { get; private set; } = null!;
    protected Label TitleLabel { get; private set; } = null!;
    /// <summary>正式美术包按 1687×1271 的参考画布出图；窗口外框在画布里的位置就是这一页的卡面。</summary>
    protected virtual Rect2 FrameBounds => new(164, 143, 1360, 978);
    /// <summary>外框右上的页名，和标题卷轴上的「人才培养」一起构成 02 的抬头。</summary>
    protected virtual string? Subtitle => null;
    protected virtual string TitleKey => TraineeTextKeys.TabLabel;
    /// <summary>页面可以换用正式包的标题牌、关闭圆钮；缺省仍走小兵培养的同一套外框。</summary>
    protected virtual string FrameRole => "trainee-ui-common-frame-gold";

    /// <summary>窗体在原画里是烘死的页面，直接按效果图位图 1:1 铺，不再走九宫格。</summary>
    protected virtual string? BakedFrameRole => null;
    protected virtual bool BakedFrameHasTitle => false;
    protected virtual string TitlePlateRole => "trainee-ui-common-title-gold";
    protected virtual string CloseRole => "trainee-ui-common-close-normal";
    protected virtual string CloseHoverRole => "trainee-ui-common-close-hover";
    protected virtual string? TitleOverride => null;
    /// <summary>取名等待决页不能给关闭捷径，只能完成当前选择；其余页保持右上关闭。</summary>
    protected virtual bool ShowClose => true;
    protected virtual bool CenterTitle => false;
    protected virtual Rect2 TitlePlateRect() => RefRect(CenterTitle ? FrameBounds.GetCenter().X - 234 : FrameBounds.Position.X + 56,
        FrameBounds.Position.Y + 27, 468, 60);
    protected virtual Rect2 TitleTextRect() => CenterTitle
        ? RefRect(FrameBounds.GetCenter().X - 184, FrameBounds.Position.Y + 39, 368, 38)
        : RefRect(FrameBounds.Position.X + 120, FrameBounds.Position.Y + 39, 368, 38);
    protected virtual Rect2 CloseRect() => RefRect(FrameBounds.End.X - 73, FrameBounds.Position.Y + 31, 36, 32);
    /// <summary>参考画布 1687×1271 到 1024×768 客户区的等比缩放；所有切图和文字区域都用它换算。</summary>
    public const float ArtScale = 1024f / 1687f;

    /// <summary>frame_gold 的九宫格边界，取自 切图索引.json 的 stretch_insets_ltrb；饰角按原尺寸绘制。</summary>
    public const int FrameInsetLeft = 259, FrameInsetTop = 153, FrameInsetRight = 185, FrameInsetBottom = 166;
    /// <summary>正式外包按参考画布绝对坐标摆放时置 true；小兵培养沿用居中卡面。</summary>
    protected virtual bool UseReferenceFrameOrigin => false;
    private readonly GameTextPresenter _text = new();
    private Rect2 _card;
    protected Rect2 CardRect => _card;

    protected virtual GameTextStyle TitleStyle => GameTextStyles.For(GameTextRole.Region) with { FontSize = 19 };
    protected virtual GameTextStyle SubtitleStyle => GameTextStyles.For(GameTextRole.Region) with { FontSize = 14 };
    protected virtual GameTextStyle BodyStyle => GameTextStyles.For(GameTextRole.Building) with { FontSize = 14 };
    protected virtual GameTextStyle HeadingStyle => GameTextStyles.For(GameTextRole.Region) with { FontSize = 15 };
    /// <summary>The candidate's name: the native pale yellow with the dark green edge, one step above body text.</summary>
    protected GameTextStyle NameStyle => TitleStyle;
    /// <summary>Shared label presenter, so the ability bars reuse the same settings objects as the surrounding lines.</summary>
    protected GameTextPresenter Presenter => _text;

    /// <summary>
    /// The pack prints 统率 / 武力 / 智力 / 政治; the domain stores 武力 / 智力 / 政治 / 统率. These two index maps keep
    /// the flip in one place: <see cref="DisplayAbilityOrder"/> reorders the printed rows, <see cref="RadarAbilityOrder"/>
    /// is the four axes clockwise from the top (统率 / 政治 / 智力 / 武力).
    /// </summary>
    internal static readonly int[] DisplayAbilityOrder = [3, 0, 1, 2];
    internal static readonly int[] RadarAbilityOrder = [3, 2, 1, 0];

    /// <summary>参考画布坐标到页面坐标：先减外框原点，再乘等比缩放。</summary>
    protected Vector2 RefPos(float x, float y) => _card.Position + (new Vector2(x, y) - FrameBounds.Position) * ArtScale;
    protected Vector2 RefSize(float width, float height) => new(width * ArtScale, height * ArtScale);
    protected Rect2 RefRect(float x, float y, float width, float height) => new(RefPos(x, y), RefSize(width, height));

    public override void _Ready()
    {
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;
        _card = UseReferenceFrameOrigin
            ? new(FrameBounds.Position * ArtScale, FrameBounds.Size * ArtScale)
            : new(new Vector2((ClientLayout.ContentWidth - FrameBounds.Size.X * ArtScale) / 2,
                (ClientLayout.ContentHeight - FrameBounds.Size.Y * ArtScale) / 2), FrameBounds.Size * ArtScale);
        if (BakedFrameRole is { } baked)
        {
            var bakedFrame = new TextureRect
            {
                Position = _card.Position, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale, Size = _card.Size,
                MouseFilter = MouseFilterEnum.Ignore
            };
            bakedFrame.Texture = Textures.Get(baked, this);
            AddChild(bakedFrame);
        }
        else
        {
            var frame = new NinePatchRect
            {
                Texture = Textures.Get(FrameRole, this), Position = _card.Position,
                Size = _card.Size, PatchMarginLeft = FrameInsetLeft, PatchMarginTop = FrameInsetTop,
                PatchMarginRight = FrameInsetRight, PatchMarginBottom = FrameInsetBottom,
                MouseFilter = MouseFilterEnum.Ignore
            };
            AddChild(frame);
        }
        var plateRect = TitlePlateRect();
        var plate = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Position = plateRect.Position, Size = plateRect.Size,
            Texture = Textures.Get(TitlePlateRole, this), MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(plate);
        TitlePlate = plate;
        var titleRect = TitleTextRect();
        var title = new Label
        {
            Text = TitleOverride ?? Text(TitleKey),
            Position = titleRect.Position,
            Size = titleRect.Size, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _text.Apply(title, TitleStyle);
        AddChild(title);
        TitleLabel = title;
        if (BakedFrameHasTitle)
        {
            plate.Visible = false;
            title.Visible = false;
        }
        if (Subtitle is { Length: > 0 } subtitleText)
        {
            var subtitle = new Label
            {
                Text = subtitleText,
                Position = RefRect(FrameBounds.Position.X + 540, FrameBounds.Position.Y + 44, 270, 28).Position,
                Size = RefSize(270, 28), VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left, MouseFilter = MouseFilterEnum.Ignore
            };
            _text.Apply(subtitle, SubtitleStyle);
            AddChild(subtitle);
        }
        var closeRect = CloseRect();
        if (ShowClose)
        {
            var close = new TextureButton
            {
                TextureNormal = Textures.Get(CloseRole, this),
                TextureHover = Textures.Assets.ContainsKey(CloseHoverRole) ? Textures.Get(CloseHoverRole, this) : Textures.Get(CloseRole, this),
                Position = closeRect.Position,
                Size = closeRect.Size,
                IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.KeepAspectCentered,
                TooltipText = Text("trainee.action.close")
            };
            close.Pressed += ReturnFromPage;
            AddChild(close);
        }
        Body = new VBoxContainer
        {
            Position = _card.Position + new Vector2(Inset, 58),
            Size = new(_card.Size.X - 2 * Inset, _card.Size.Y - 58 - Inset)
        };
        Body.AddThemeConstantOverride("separation", 6);
        AddChild(Body);
        Textures.BindRedraw(this);
        // A page that throws while building used to leave an empty card behind, which hides the reason. Report it in
        // the card instead: the panel is a debug surface, so the message is the useful part.
        try { Build(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            GD.PushError($"人才培养页面构建失败（{GetType().Name}）：{error}");
            Body.AddChild(Line($"页面构建失败：{error.GetType().Name} · {error.Message}", 14));
        }
    }

    /// <summary>The formal frame is a NinePatch child, so there is no custom background draw left here.</summary>

    protected abstract void Build();

    /// <summary>Hides the mentor page entirely while the shared catalog popup draws its own information frame.</summary>
    public void SetChromeVisible(bool visible)
    {
        foreach (var child in GetChildren())
        {
            if (child is CanvasItem item) item.Visible = visible;
        }
    }

    protected virtual void ReturnFromPage() => Close();

    protected void Close()
    {
        PersonnelInputTrace.Log("training-close", this);
        Closed();
        QueueFree();
    }

    /// <summary>The close key doubles as the escape hatch: a window that cannot be dismissed is a trap.</summary>
    public override void _Input(InputEvent input)
    {
        PersonnelInputTrace.Input("training-input", this, input);
        HandleRightBack(input, ReturnFromPage);
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        GetViewport().SetInputAsHandled();
        ReturnFromPage();
    }

    /// <summary>正式包按钮的直接落位：底图按参考坐标的尺寸铺满，文字居中；状态只换底图。</summary>
    protected TraineeSkinButton SkinButton(Rect2 rect, string title, TraineeSkinButton.Variant kind,
        int fontSize, Action pressed, bool selected = false)
    {
        var button = new TraineeSkinButton
        {
            Textures = Textures, Kind = kind, Title = title, FontSize = fontSize,
            LightText = kind is TraineeSkinButton.Variant.Policy or TraineeSkinButton.Variant.Row,
            Selected = selected, Position = rect.Position, Size = rect.Size
        };
        button.Pressed += pressed;
        AddChild(button);
        return button;
    }

    /// <summary>
    /// The native strip art has four frames — normal, hover, pressed, disabled — and no selected frame, so the current
    /// item is marked with a leading triangle instead of borrowing a texture role from another control family.
    /// </summary>
    protected static string Mark(string title, bool selected) => selected ? $"▶ {title}" : title;

    protected Label Line(string text, int size = 14) => StyledText(text, BodyStyle with { FontSize = size });

    /// <summary>A wrapped label carrying one of the native text styles; the presenter owns the shared settings.</summary>
    protected Label StyledText(string text, GameTextStyle style)
    {
        var label = new Label
        {
            Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center
        };
        _text.Apply(label, style);
        return label;
    }

    protected HBoxContainer Row()
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        return row;
    }

    protected Label Heading(string text) => StyledText(text, HeadingStyle);

    /// <summary>A formal inset block: the wood panel art is a plain NinePatch, so callers only give the rect.</summary>
    protected NinePatchRect PanelInset(Rect2 rect, string role = "trainee-ui-common-wood-inset")
    {
        var panel = new NinePatchRect
        {
            Texture = Textures.Get(role, this), Position = rect.Position, Size = rect.Size,
            PatchMarginLeft = 18, PatchMarginTop = 18, PatchMarginRight = 18, PatchMarginBottom = 18,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(panel);
        return panel;
    }

    protected Label At(string text, Rect2 rect, GameTextStyle style)
    {
        var label = new Label
        {
            Text = text, Position = rect.Position, Size = rect.Size,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore
        };
        Presenter.Apply(label, style);
        AddChild(label);
        return label;
    }

    /// <summary>一张拉伸的装饰底图（名牌、标题卷轴、细线）；缺图时安静跳过，不留空洞的占位。</summary>
    protected void Plate(string role, Rect2 rect)
    {
        if (!Textures.Assets.ContainsKey(role)) return;
        // 先写 ExpandMode 再写 Size：KEEP_SIZE 时 Godot 会把 Size 顶回贴图原始像素，
        // 于是 637×397 的雾、264×232 的雷达会按原图铺开，把所有参考坐标都盖掉。
        AddChild(new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Position = rect.Position, Size = rect.Size,
            Texture = Textures.Get(role, this), MouseFilter = MouseFilterEnum.Ignore
        });
    }

    /// <summary>正式包的 1px 分隔线；等比缩放后仍在屏幕上留 1px，不因亚像素而消失。</summary>
    protected void Rule(Rect2 rect, string role = "trainee-ui-common-rule") =>
        Plate(role, new Rect2(rect.Position, new Vector2(rect.Size.X, Mathf.Max(1, rect.Size.Y))));

    /// <summary>以人物档案取景显示全尺寸立绘；子嗣使用当前成长阶段的立绘键。</summary>
    protected void FullPortraitAt(Rect2 rect, string? portraitKey, int officerId)
    {
        string officerRole = $"information-person-{officerId}";
        string? portraitRole = TraineePortrait.RoleOf(portraitKey);
        bool useChildPortrait = portraitKey?.StartsWith("kinship/", StringComparison.Ordinal) == true &&
            portraitRole is not null && Service.Roles.ContainsKey(portraitRole);
        AddChild(new AsyncPortrait
        {
            Service = Service,
            Role = !useChildPortrait && Service.Roles.ContainsKey(officerRole) ? officerRole : portraitRole,
            Position = rect.Position, Size = rect.Size,
            Stretch = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore
        });
        AddChild(KinshipChrome.Surface(rect, Colors.Transparent, new Color("967a3c")));
        AddChild(new PortraitCornerOverlay
        {
            Textures = Textures, Position = rect.Position, Size = rect.Size,
            Bounds = new Rect2(Vector2.Zero, rect.Size), MouseFilter = MouseFilterEnum.Ignore
        });
    }

    protected TraineePortrait PortraitAt(Rect2 rect, string? portraitKey, int officerId)
    {
        // 效果图里人物是透明切图；portrait/{id} 是带背景的立绘照片，直接铺进卡面就是一块硬边矩形。
        // 有 02 立绘切图的武将优先用切图，没有的才退回照片版。
        string? cutout = TraineeSpeechView.BustRole(Service, officerId, portraitKey);
        var portrait = cutout is { } role
            ? new TraineePortrait
            {
                Service = Service, Role = role, Stretch = TextureRect.StretchModeEnum.KeepAspectCentered,
                Size = rect.Size, CustomMinimumSize = rect.Size, MouseFilter = MouseFilterEnum.Ignore
            }
            : Portrait(portraitKey, officerId, rect.Size);
        portrait.Position = rect.Position;
        AddChild(portrait);
        return portrait;
    }

    protected void ProfilePortrait(string? portraitKey, int id, string name)
    {
        FullPortraitAt(RefRect(270, 254, 332, 484), portraitKey, id);
        Plate("trainee-ui-dialogue-name", RefRect(277, 752, 318, 53));
        At(name, RefRect(309, 758, 254, 40), NameStyle).HorizontalAlignment = HorizontalAlignment.Center;
    }

    protected void ProfileAbilities(OfficerAbilities initial, OfficerAbilities current, IReadOnlyList<string>? aptitude = null)
    {
        At("四维能力", RefRect(711, 255, 360, 41), HeadingStyle with { FontSize = 21 });
        var radar = RefRect(781, 335, 176, 163);
        Radar(radar, [current.Leadership, current.Politics, current.Intelligence, current.War]);
        RadarAxisLabels(radar, fontSize: 15);
        string[] labels = ["统率", "武力", "智力", "政治"];
        int[] before = [initial.Leadership, initial.War, initial.Intelligence, initial.Politics];
        int[] after = [current.Leadership, current.War, current.Intelligence, current.Politics];
        var heading = HeadingStyle with { FontSize = 15 };
        var body = BodyStyle with { FontSize = 19 };
        var highlight = body with { Foreground = new Color("f5df98") };
        At("初始", RefRect(1138, 294, 94, 32), heading).HorizontalAlignment = HorizontalAlignment.Center;
        At("当前", RefRect(1245, 294, 94, 32), heading).HorizontalAlignment = HorizontalAlignment.Center;
        for (int index = 0; index < labels.Length; index++)
        {
            float y = 339 + index * 48;
            At(labels[index], RefRect(1035, y, 94, 38), body);
            At(before[index].ToString(), RefRect(1138, y, 94, 38), body).HorizontalAlignment = HorizontalAlignment.Center;
            At(after[index].ToString(), RefRect(1245, y, 94, 38), highlight).HorizontalAlignment = HorizontalAlignment.Center;
            if (aptitude is not null) At(aptitude[index], RefRect(1350, y, 94, 38), heading);
            Rule(RefRect(1035, y + 40, 414, 1));
        }
    }

    protected void ProfileTactics(ImmutableArray<TacticGridRow> rows, IReadOnlyCollection<int> learned)
    {
        At("已学兵法", RefRect(709, 566, 240, 35), HeadingStyle with { FontSize = 20 });
        At($"{learned.Count} 项", RefRect(1306, 567, 134, 35), BodyStyle with { FontSize = 16 })
            .HorizontalAlignment = HorizontalAlignment.Right;
        TacticGrid(RefRect(707, 616, 740, 351), rows, learned, fontSize: 14);
    }

    internal static ImmutableArray<TacticGridRow> SharedTacticRows(StrategySnapshot view, TextCatalog texts) =>
        [.. OfficerCatalog.Pages(view, texts).Skip(4).Select(page => new TacticGridRow(page.Title,
            [.. page.Columns.Where(column => column.Id.StartsWith("tactic.", StringComparison.Ordinal))
                .Select(column => new TacticGridCell(int.Parse(column.Id.AsSpan("tactic.".Length),
                    System.Globalization.CultureInfo.InvariantCulture), column.Title))]))];

    /// <summary>四维雷达：切图当网格，<see cref="TraineeRadar"/> 只画数据。</summary>
    protected void Radar(Rect2 rect, float[] values)
    {
        if (Textures.Assets.ContainsKey("trainee-ui-common-radar-back"))
            AddChild(new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                Position = rect.Position, Size = rect.Size,
                Texture = Textures.Get("trainee-ui-common-radar-back", this),
                Modulate = new Color(1, 1, 1, .85f), MouseFilter = MouseFilterEnum.Ignore
            });
        AddChild(new TraineeRadar { Values = values, Position = rect.Position, Size = rect.Size });
    }

    /// <summary>
    /// 雷达四角的轴标：上统率、右政治、下智力、左武力。效果图把轴名压在菱形外面，分值行在右边，
    /// 少了这四行就只剩一个看不出方向的方块。
    /// </summary>
    protected void RadarAxisLabels(Rect2 rect, IReadOnlyList<string>? names = null, int fontSize = 11)
    {
        float cx = rect.Position.X + rect.Size.X / 2, cy = rect.Position.Y + rect.Size.Y / 2;
        var style = GameTextStyles.For(GameTextRole.Building) with { FontSize = fontSize };
        void Place(string key, string? name, float x, float y, HorizontalAlignment align)
        {
            var label = At(names is { Count: >= 4 } ? name! : Text(key), new Rect2(x, y, 44, 16), style);
            label.HorizontalAlignment = align;
        }
        Place(TraineeTextKeys.Ability(3), names?[0], cx - 22, rect.Position.Y - 18, HorizontalAlignment.Center);
        Place(TraineeTextKeys.Ability(1), names?[1], cx - 22, rect.Position.Y + rect.Size.Y + 2, HorizontalAlignment.Center);
        Place(TraineeTextKeys.Ability(0), names?[2], rect.Position.X - 46, cy - 8, HorizontalAlignment.Right);
        Place(TraineeTextKeys.Ability(2), names?[3], rect.Position.X + rect.Size.X + 2, cy - 8, HorizontalAlignment.Left);
    }

    /// <summary>Catalog text for a key; a key that is missing prints itself rather than aborting the page.</summary>
    protected string Text(string key) => TraineeCopy.Of(Texts, key);

    /// <summary>
    /// 已学兵法改成武将详情那张「兵法」页的标准样式：九行类目，每行五个战法格，格子直接用原版的
    /// <c>detail-tactic-{i}</c>（未学用 <c>-1</c>），已学白字、未学灰字。数据来自
    /// <see cref="OfficerCatalog.Pages"/>，和详情页同一个来源，不另造一份战法表。
    /// </summary>
    protected void TacticGrid(Rect2 area, ImmutableArray<TacticGridRow> rows, IReadOnlyCollection<int> learned, int fontSize = 11)
    {
        if (rows.IsEmpty || area.Size.Y <= 0) return;
        float rowHeight = area.Size.Y / rows.Length;
        float labelWidth = Mathf.Min(area.Size.X * .18f, 104f * ArtScale);
        float cellWidth = (area.Size.X - labelWidth) / 5f;
        var style = GameTextStyles.For(GameTextRole.Building) with { FontSize = fontSize };
        for (int i = 0; i < rows.Length; i++)
        {
            float y = area.Position.Y + i * rowHeight;
            var title = At(rows[i].Title, new Rect2(area.Position.X, y, labelWidth, rowHeight), style);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.HorizontalAlignment = HorizontalAlignment.Center;
            for (int j = 0; j < 5; j++)
            {
                float x = area.Position.X + labelWidth + j * cellWidth;
                bool filled = j < rows[i].Cells.Length;
                bool known = filled && learned.Contains(rows[i].Cells[j].Id);
                string role = $"detail-tactic-{i}" + (known ? "" : "-1");
                if (Textures.Assets.ContainsKey(role))
                    AddChild(new TextureRect
                    {
                        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                        StretchMode = TextureRect.StretchModeEnum.Scale,
                        Position = new Vector2(x, y), Size = new Vector2(cellWidth, Mathf.Max(1, rowHeight - 1)),
                        Texture = Textures.Get(role, this), MouseFilter = MouseFilterEnum.Ignore
                    });
                if (!filled) continue;
                var cell = At(rows[i].Cells[j].Name, new Rect2(x, y, cellWidth, rowHeight - 1), style);
                cell.HorizontalAlignment = HorizontalAlignment.Center;
                cell.VerticalAlignment = VerticalAlignment.Center;
                cell.AddThemeColorOverride("font_color", Color.FromHtml(known ? "#f0f0f0" : "#a4a4a4"));
            }
        }
    }

    /// <summary>战法键（<c>tactic.{id}</c>）里的 id；解析不出来就当作未学，不抛。</summary>
    protected static IEnumerable<int> IdsOf(IEnumerable<string> keys)
    {
        foreach (string key in keys)
        {
            int dot = key.LastIndexOf('.');
            if (dot >= 0 && int.TryParse(key.AsSpan(dot + 1), out int id)) yield return id;
        }
    }

    protected TraineePortrait Portrait(string? portraitKey, int officerId, Vector2 size) =>
        TraineePortrait.Create(Service, portraitKey, size);

    public override void _ExitTree() => _text.Dispose();
}

/// <summary>兵法标准网格里的一格：战法 id 与文本目录里的名字。</summary>
public sealed record TacticGridCell(int Id, string Name);

/// <summary>兵法标准网格里的一行：类目名（步兵…策略）与编制好的战法格，按目录顺序。</summary>
public sealed record TacticGridRow(string Title, ImmutableArray<TacticGridCell> Cells);

/// <summary>① The one-line notice. A banner rather than a log record, so it can sit next to the entry it announces.</summary>
public sealed record TraineeNoticeLine(int OfficerId, int ForceId, string Text)
{
    // The notice is a finished sentence ("发现值得提拔的士兵。"), so the name follows it directly; a colon here read as
    // "…士兵。：颜巫女" next to the entry.
    public static TraineeNoticeLine Of(TraineeNotice notice, TextCatalog texts) =>
        new(notice.OfficerId, notice.ForceId,
            TraineeCopy.Of(texts, notice.TextKey) + (notice.NameKey is { } name ? TraineeCopy.Of(texts, name) : string.Empty));
}

