using Godot;

namespace San9.Client.Godot;

/// <summary>模态裁剪框：导入/替换大图时从原图截取一块 502×800 区域作为立绘。</summary>
public partial class PortraitCropDialog : Control
{
    public Image Source { get; init; } = null!;
    public string Subject { get; init; } = "裁剪大图";
    /// <summary>存在同源同比例的无背景立绘时显示「同步裁剪无背景立绘」勾选框。</summary>
    public bool CutoutSyncAvailable { get; init; }
    /// <summary>无背景立绘未手工调整过时默认勾选；调整过则默认不勾选。</summary>
    public bool CutoutSyncDefault { get; init; } = true;
    public bool CutoutSyncChecked { get; private set; }
    public Action<Rect2I>? Confirmed { get; set; }
    public Action? Canceled { get; set; }
    private PortraitCropCanvas _canvas = null!;
    private CheckBox? _syncCutout;
    private bool _done;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.7f), MouseFilter = MouseFilterEnum.Stop };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(shade);
        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Pass };
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(center);
        var panel = new PanelContainer(); center.AddChild(panel);
        panel.AddThemeStyleboxOverride("panel", ContentEditorStyle.Surface("1b222c", "394758", 12));
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 10); panel.AddChild(column);
        var viewport = GetViewport().GetVisibleRect().Size;
        column.AddChild(new Label { Text = Subject, Name = "CropTitle" });
        var hint = new Label { Text = "拖动框选择要保留的区域，拖右下角小方块改大小（锁定 502×800 比例）；方向键微调，Shift 加速。",
            MouseFilter = MouseFilterEnum.Ignore };
        hint.AddThemeColorOverride("font_color", ContentEditorStyle.Muted);
        column.AddChild(hint);
        if (CutoutSyncAvailable)
        {
            _syncCutout = new CheckBox { Text = "同时把无背景立绘裁剪到相同位置", Name = "CropSyncCutout",
                ButtonPressed = CutoutSyncDefault, SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
                TooltipText = CutoutSyncDefault
                    ? "无背景立绘与有背景立绘同源同比例，按同一裁剪区域一起裁剪为 502×800 透明立绘"
                    : "无背景立绘已手工调整过，默认不跟随大图裁剪；勾选后将按相同位置重新裁剪无背景立绘" };
            column.AddChild(_syncCutout);
        }
        _canvas = new PortraitCropCanvas { Source = Source,
            CustomMinimumSize = new(Math.Clamp((int)viewport.X - 180, 360, 900), Math.Clamp((int)viewport.Y - 250, 240, 580)),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        column.AddChild(_canvas);
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 10); column.AddChild(row);
        var info = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        info.AddThemeColorOverride("font_color", ContentEditorStyle.Muted);
        row.AddChild(info);
        var cancel = new Button { Text = "取消", CustomMinimumSize = new(0, 34) }; row.AddChild(cancel);
        var ok = new Button { Text = "确定裁剪（502×800）", CustomMinimumSize = new(180, 34) };
        CompanionPanelStyle.Primary(ok); row.AddChild(ok);
        void UpdateInfo() { var c = _canvas.Crop; info.Text = $"保留区域：{c.Size.X}×{c.Size.Y} px（输出 502×800）"; }
        _canvas.CropChanged = UpdateInfo; UpdateInfo();
        cancel.Pressed += Cancel;
        ok.Pressed += Confirm;
        _canvas.GrabFocus();
    }
    private void Confirm()
    {
        if (_done) return; _done = true;
        CutoutSyncChecked = _syncCutout?.ButtonPressed ?? false;
        Confirmed?.Invoke(_canvas.Crop); QueueFree();
    }
    private void Cancel()
    {
        if (_done) return; _done = true;
        Canceled?.Invoke(); QueueFree();
    }
    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.Keycode == Key.Escape) { Cancel(); GetViewport().SetInputAsHandled(); }
        else if (key.Keycode is Key.Enter or Key.KpEnter) { Confirm(); GetViewport().SetInputAsHandled(); }
    }
}

/// <summary>裁剪框画布：显示原图与 502:800 比例的可拖动/可缩放裁剪区域（源图像素坐标）。</summary>
public partial class PortraitCropCanvas : Control
{
    public Image Source { get; init; } = null!;
    public const float Aspect = 502f / 800f;
    public Action? CropChanged { get; set; }
    private Texture2D? _texture;
    private Rect2 _crop;
    private bool _drag, _resize;
    private Vector2 _press;
    private Rect2 _startCrop;
    private int SrcW => Source.GetWidth();
    private int SrcH => Source.GetHeight();

    public Rect2I Crop
    {
        get
        {
            int x = Math.Clamp(Mathf.RoundToInt(_crop.Position.X), 0, SrcW - 1);
            int y = Math.Clamp(Mathf.RoundToInt(_crop.Position.Y), 0, SrcH - 1);
            int w = Math.Clamp(Mathf.RoundToInt(_crop.Size.X), 1, SrcW - x);
            int h = Math.Clamp(Mathf.RoundToInt(_crop.Size.Y), 1, SrcH - y);
            return new(x, y, w, h);
        }
    }

    public override void _Ready()
    {
        ClipContents = true; FocusMode = FocusModeEnum.All; MouseDefaultCursorShape = CursorShape.Cross;
        _texture = ImageTexture.CreateFromImage(Source);
        float w = SrcW, h = SrcH, cw, ch;
        if (w / h > Aspect) { ch = h; cw = ch * Aspect; }
        else { cw = w; ch = cw / Aspect; }
        _crop = new Rect2((w - cw) / 2, (h - ch) / 2, cw, ch);
        Resized += QueueRedraw;
    }
    private float ViewScale => Math.Max(.001f, Math.Min((Size.X - 24) / SrcW, (Size.Y - 24) / SrcH));
    private Rect2 ImageRect => new(new Vector2((Size.X - SrcW * ViewScale) / 2, (Size.Y - SrcH * ViewScale) / 2),
        new Vector2(SrcW * ViewScale, SrcH * ViewScale));
    private Rect2 ToView(Rect2 rect) => new(ImageRect.Position + rect.Position * ViewScale, rect.Size * ViewScale);
    private Vector2 ClampPosition(Vector2 position, Vector2 size) => new(
        Mathf.Clamp(position.X, 0, Math.Max(0, SrcW - size.X)), Mathf.Clamp(position.Y, 0, Math.Max(0, SrcH - size.Y)));

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("121923"));
        if (_texture is null) return;
        var image = ImageRect; var view = ToView(_crop);
        DrawTextureRect(_texture, image, false);
        var dim = new Color(0, 0, 0, .55f);
        DrawRect(new(new(image.Position.X, image.Position.Y), new(image.Size.X, Math.Max(0, view.Position.Y - image.Position.Y))), dim);
        DrawRect(new(new(image.Position.X, view.End.Y), new(image.Size.X, Math.Max(0, image.End.Y - view.End.Y))), dim);
        DrawRect(new(new(image.Position.X, view.Position.Y), new(Math.Max(0, view.Position.X - image.Position.X), view.Size.Y)), dim);
        DrawRect(new(new(view.End.X, view.Position.Y), new(Math.Max(0, image.End.X - view.End.X), view.Size.Y)), dim);
        for (int i = 1; i < 3; i++)
        {
            float x = view.Position.X + view.Size.X * i / 3f, y = view.Position.Y + view.Size.Y * i / 3f;
            DrawLine(new(x, view.Position.Y), new(x, view.End.Y), new Color(1, 1, 1, .35f), 1);
            DrawLine(new(view.Position.X, y), new(view.End.X, y), new Color(1, 1, 1, .35f), 1);
        }
        DrawRect(view, new Color("72d8e8"), false, 3);
        DrawRect(new(view.End - new Vector2(10, 10), new Vector2(10, 10)), Colors.White, false, 2);
    }
    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
        {
            if (mouse.Pressed)
            {
                GrabFocus();
                _press = mouse.Position; _startCrop = _crop;
                var view = ToView(_crop);
                if ((view.End - mouse.Position).Length() <= 16) { _drag = true; _resize = true; }
                else if (view.HasPoint(mouse.Position)) { _drag = true; _resize = false; }
                else if (ImageRect.HasPoint(mouse.Position))
                {
                    var point = (mouse.Position - ImageRect.Position) / ViewScale;
                    _crop.Position = ClampPosition(new Vector2(point.X - _crop.Size.X / 2, point.Y - _crop.Size.Y / 2), _crop.Size);
                    _drag = true; _resize = false; _startCrop = _crop;
                    CropChanged?.Invoke(); QueueRedraw();
                }
                AcceptEvent();
            }
            else if (_drag) { _drag = false; _resize = false; CropChanged?.Invoke(); AcceptEvent(); }
        }
        else if (input is InputEventMouseMotion motion && _drag)
        {
            if (_resize)
            {
                float maxW = Math.Min(SrcW - _startCrop.Position.X, (SrcH - _startCrop.Position.Y) * Aspect);
                float newW = Math.Clamp(_startCrop.Size.X + (motion.Position.X - _press.X) / ViewScale, 24f, Math.Max(24f, maxW));
                _crop = new Rect2(_startCrop.Position, new Vector2(newW, newW / Aspect));
            }
            else
            {
                var delta = (motion.Position - _press) / ViewScale;
                _crop.Position = ClampPosition(_startCrop.Position + delta, _crop.Size);
            }
            CropChanged?.Invoke(); QueueRedraw(); AcceptEvent();
        }
        else if (input is InputEventKey { Pressed: true } key)
        {
            var delta = key.Keycode switch { Key.Left => new Vector2(-1, 0), Key.Right => new Vector2(1, 0),
                Key.Up => new Vector2(0, -1), Key.Down => new Vector2(0, 1), _ => Vector2.Zero };
            if (delta == Vector2.Zero) return;
            float step = key.ShiftPressed ? 10f : 1f;
            _crop.Position = ClampPosition(_crop.Position + delta * step, _crop.Size);
            CropChanged?.Invoke(); QueueRedraw(); AcceptEvent();
        }
    }
    public override void _ExitTree() { _texture?.Dispose(); _texture = null; }
}
