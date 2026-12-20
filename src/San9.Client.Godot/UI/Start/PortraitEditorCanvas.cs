using Godot;
using San9.Content.Images;
using San9.Application.Authoring;

namespace San9.Client.Godot;

internal sealed class PortraitEditorImage : IDisposable
{
    private readonly TextureService _service;
    private readonly TextureScope? _scope;
    private readonly ImageTexture? _texture;
    private readonly string _key;
    public PortraitEditorImage(TextureService service, PortraitDefinition portrait, byte[]? pending, string path)
        : this(service, portrait.Image, pending, path, false) { }
    public static PortraitEditorImage Direct(TextureService service, ImageAsset asset, byte[]? pending, string path) =>
        new(service, asset, pending, path, true);
    private PortraitEditorImage(TextureService service, ImageAsset asset, byte[]? pending, string path, bool direct)
    {
        _service = service; _key = asset.Id;
        if (!direct && pending is null && service.Portraits.TryGetValue(_key, out var published) && published.Image == asset)
        {
            _scope = service.CreatePortraitScope(_key, PortraitView.Full); _scope.Request([_key]);
        }
        else
        {
            using var image = new Image();
            var error = pending is null ? image.Load(path) : image.LoadPngFromBuffer(pending);
            if (error != global::Godot.Error.Ok || image.GetWidth() != asset.Width || image.GetHeight() != asset.Height)
                throw new InvalidDataException("头像预览解码失败或尺寸不符。");
            _texture = ImageTexture.CreateFromImage(image);
        }
    }
    public Texture2D? Get(CanvasItem consumer) => _texture ?? _scope?.Get(_key, consumer);
    public string? Error => _scope?.Error?.Message;
    public void Dispose() { _scope?.Dispose(); if (_texture is not null) _service.Defer(_texture.Dispose); }
}

public partial class PortraitEditorCanvas : Control
{
    internal PortraitEditorImage? Source { get; set; }
    internal PortraitEditorImage? CutoutSource { get; set; }
    public PortraitDefinition? Portrait { get; set; }
    public PortraitCutoutDefinition? Cutout { get; set; }
    public PortraitView EditingView { get; set; } = PortraitView.Face;
    public bool EditingCutout { get; set; }
    public Action<PortraitDefinition, bool> AnchorChanged { get; set; } = null!;
    public Action<DialoguePortraitFraming, bool>? CutoutFramingChanged { get; set; }
    public Action<PortraitView>? ViewChanged { get; set; }
    public Action? ManualEditStarted { get; set; }
    public PortraitFaceCandidate[] Candidates { get; set; } = [];
    public Action<int>? FaceSelected { get; set; }
    private float _zoom = 1;
    private Vector2 _pan, _press, _startPan;
    private PortraitDefinition? _startPortrait;
    private DialoguePortraitFraming? _startFraming;
    private bool _drag, _panning, _resize;
    private Vector2 ImageSize => Portrait is null ? new(240, 240) : new(Portrait.Image.Width, Portrait.Image.Height);
    private Vector2 CutoutSize => Cutout is null ? new(240, 240) : new(Cutout.Image.Width, Cutout.Image.Height);
    private Vector2 ActiveSize => EditingCutout && Cutout is not null ? CutoutSize : ImageSize;
    private float ImageScale => Math.Max(.01f, Math.Min((Size.X - 32) / ActiveSize.X, (Size.Y - 32) / ActiveSize.Y)) * _zoom;
    private Rect2 ImageRect => new((Size - ActiveSize * ImageScale) / 2 + _pan, ActiveSize * ImageScale);

    public override void _Ready()
    {
        ClipContents = true; FocusMode = FocusModeEnum.All;
        MouseDefaultCursorShape = CursorShape.Drag;
        FocusExited += CancelGesture;
        Resized += () => { CancelGesture(); QueueRedraw(); };
    }
    public void ResetView() { CancelGesture(); _zoom = 1; _pan = Vector2.Zero; QueueRedraw(); }
    public void CancelGesture()
    {
        if (_drag && Portrait is not null)
        {
            if (EditingCutout && _startFraming is not null && Cutout is not null)
            { Cutout = Cutout with { Framing = _startFraming }; CutoutFramingChanged?.Invoke(_startFraming, false); }
            else
            { Portrait = _startPortrait!; AnchorChanged(Portrait, false); }
        }
        _drag = _panning = _resize = false; QueueRedraw();
    }
    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut) CancelGesture();
    }
    private Rect2 FrameRect(PortraitView view)
    {
        var region = Portrait!.GetView(view);
        return new(ImageRect.Position + new Vector2(region.X - Portrait.Image.X, region.Y - Portrait.Image.Y) * ImageScale,
            new Vector2(region.Width, region.Height) * ImageScale);
    }
    private Rect2 CutoutFrameRect()
    {
        var (x, y, width, height) = Cutout!.Framing.Crop(Cutout.Image.Width);
        return new(ImageRect.Position + new Vector2((float)x, (float)y) * ImageScale, new Vector2((float)width, (float)height) * ImageScale);
    }
    public override void _Draw()
    {
        DrawRect(new(Vector2.Zero, Size), new Color("121923"));
        if (Portrait is null || Source is null) return;
        var target = ImageRect;
        if (EditingCutout && Cutout is not null && CutoutSource is not null)
        {
            var cutoutTexture = CutoutSource.Get(this);
            if (cutoutTexture is not null) DrawTextureRect(cutoutTexture, target, false);
            var box = CutoutFrameRect();
            DrawRect(box, new Color("a8ef91"), false, 3);
            DrawRect(new(box.End - new Vector2(10, 10), new Vector2(10, 10)), new Color("a8ef91"), false, 2);
            var (x, y, _, _) = Cutout.Framing.Crop(Cutout.Image.Width);
            var cutoutOrigin = target.Position + new Vector2((float)x, (float)y) * ImageScale;
            DrawLine(cutoutOrigin - new Vector2(8, 0), cutoutOrigin + new Vector2(8, 0), Colors.White, 1);
            DrawLine(cutoutOrigin - new Vector2(0, 8), cutoutOrigin + new Vector2(0, 8), Colors.White, 1);
            return;
        }
        var texture = Source.Get(this);
        if (texture is not null) DrawTextureRect(texture, target, false);
        foreach (var (view, color) in new[] { (PortraitView.Face, new Color("72d8e8")), (PortraitView.Duel, new Color("a8ef91")) })
        {
            var box = FrameRect(view);
            DrawRect(box, color, false, view == EditingView ? 3 : 1);
        }
        var activeBox = FrameRect(EditingView);
        DrawRect(new(activeBox.End - new Vector2(10, 10), new Vector2(10, 10)), Colors.White, false, 2);
        for (int i = 0; i < Candidates.Length; i++)
        {
            var face = Candidates[i];
            var box = new Rect2(target.Position + new Vector2((float)face.Left, (float)face.Top) * target.Size,
                new Vector2((float)face.Width, (float)face.Height) * target.Size);
            DrawRect(box, new Color("a8ef91"), false, 2);
            DrawString(GetThemeDefaultFont(), box.Position + new Vector2(2, 16), (i + 1).ToString(), fontSize: 14);
        }
        var active = Portrait.GetView(EditingView);
        var origin = target.Position + new Vector2(active.X - Portrait.Image.X, active.Y - Portrait.Image.Y) * ImageScale;
        DrawLine(origin - new Vector2(8, 0), origin + new Vector2(8, 0), Colors.White, 1);
        DrawLine(origin - new Vector2(0, 8), origin + new Vector2(0, 8), Colors.White, 1);
    }
    public override void _GuiInput(InputEvent input)
    {
        if (Portrait is null) return;
        if (input is InputEventMouseButton mouse)
        {
            if (mouse.Pressed && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                CancelGesture();
                float factor = mouse.ButtonIndex == MouseButton.WheelUp ? 1.2f : 1 / 1.2f;
                float next = Math.Clamp(_zoom * factor, .25f, 8);
                _pan = (mouse.Position - Size / 2) - (mouse.Position - Size / 2 - _pan) * (next / _zoom);
                _zoom = next; QueueRedraw(); AcceptEvent();
            }
            else if (mouse.ButtonIndex == MouseButton.Middle)
            { _panning = mouse.Pressed; _press = mouse.Position; _startPan = _pan; AcceptEvent(); }
            else if (mouse.ButtonIndex == MouseButton.Left)
            {
                if (mouse.Pressed)
                {
                    GrabFocus();
                    if (EditingCutout && Cutout is not null)
                    {
                        if (CutoutFrameRect().Grow(8).HasPoint(mouse.Position))
                        {
                            ManualEditStarted?.Invoke();
                            _drag = true; _resize = (CutoutFrameRect().End - mouse.Position).Length() <= 14;
                            _press = mouse.Position; _startFraming = Cutout.Framing;
                        }
                        AcceptEvent(); return;
                    }
                    if (Candidates.Length > 0)
                    {
                        var point = (mouse.Position - ImageRect.Position) / ImageRect.Size;
                        int index = Array.FindIndex(Candidates, face => new Rect2((float)face.Left, (float)face.Top,
                            (float)face.Width, (float)face.Height).HasPoint(point));
                        if (index >= 0) FaceSelected?.Invoke(index);
                        AcceptEvent(); return;
                    }
                    PortraitView? hit = null;
                    // Borders select a crop; dragging inside honors the explicit view selector.
                    foreach (var view in new[] { PortraitView.Face, PortraitView.Duel })
                    {
                        var rect = FrameRect(view);
                        if (rect.HasPoint(mouse.Position) && !rect.Grow(-6).HasPoint(mouse.Position)) { hit = view; break; }
                    }
                    if (hit is null)
                        foreach (var view in new[] { EditingView, PortraitView.Face, PortraitView.Duel }.Distinct())
                            if (FrameRect(view).HasPoint(mouse.Position)) { hit = view; break; }
                    if (hit is { } selected)
                    {
                        ManualEditStarted?.Invoke(); EditingView = selected; ViewChanged?.Invoke(selected);
                        _drag = true; _press = mouse.Position; _startPortrait = Portrait;
                        _resize = (FrameRect(EditingView).End - mouse.Position).Length() <= 14;
                    }
                }
                else if (_drag)
                { _drag = false; _resize = false; Commit(); }

                AcceptEvent();
            }
            else if (mouse.ButtonIndex == MouseButton.Right && mouse.Pressed) { CancelGesture(); AcceptEvent(); }
        }
        else if (input is InputEventMouseMotion motion)
        {
            if (_panning) { _pan = _startPan + motion.Position - _press; QueueRedraw(); }
            else if (_drag)
            {
                if (EditingCutout && _startFraming is not null && Cutout is not null) DragCutout(motion.Position, false);
                else if (_resize) ResizeFrame(motion.Position, false);
                else
                {
                    var delta = (motion.Position - _press) / ImageRect.Size;
                    var origin = _startPortrait!.Anchor(EditingView);
                    MoveAnchor(origin.X + delta.X, origin.Y + delta.Y, false);
                }
            }
        }
        else if (input is InputEventKey { Pressed: true } key)
        {
            if (key.Keycode == Key.Escape && (_drag || _panning)) { CancelGesture(); AcceptEvent(); return; }
            var delta = key.Keycode switch { Key.Left => Vector2.Left, Key.Right => Vector2.Right,
                Key.Up => Vector2.Up, Key.Down => Vector2.Down, _ => Vector2.Zero };
            if (delta != Vector2.Zero)
            {
                CancelGesture();
                ManualEditStarted?.Invoke();
                double step = key.ShiftPressed ? 10d : 1d;
                if (EditingCutout && Cutout is not null)
                    DragCutoutPixels(delta.X * step, delta.Y * step, true);
                else
                {
                    var anchor = Portrait.Anchor(EditingView).SnapToPixels(EditingView, Portrait.Image.Width, Portrait.Image.Height, Portrait.Scale(EditingView));
                    MoveAnchor(anchor.X + delta.X * step / Portrait.Image.Width, anchor.Y + delta.Y * step / Portrait.Image.Height, true);
                }
                AcceptEvent();
            }
        }
    }
    private void Commit()
    {
        if (EditingCutout && Cutout is not null) CutoutFramingChanged?.Invoke(Cutout.Framing, true);
        else AnchorChanged(Portrait!, true);
        _resize = false;
    }
    private void DragCutout(Vector2 position, bool commit)
    {
        if (Cutout is null || _startFraming is null) return;
        var delta = (position - _press) / ImageScale;
        DragCutoutPixels(delta.X, delta.Y, commit);
    }
    private void DragCutoutPixels(double dx, double dy, bool commit)
    {
        if (Cutout is null) return;
        var start = _startFraming ?? Cutout.Framing;
        double width = Cutout.Image.Width, referenceHeight = DialoguePortraitFraming.ReferenceHeight(width);
        var (sx, sy, sw, sh) = start.Crop(Cutout.Image.Width);
        double x, y, scale = start.Scale;
        if (_resize)
        {
            scale = Math.Clamp((sw + dx) / width, .5, 1);
            x = sx; y = sy;
        }
        else { x = sx + dx; y = sy + dy; }
        double cropWidth = width * scale, cropHeight = DialoguePortraitFraming.StandardHeight(width) * scale;
        x = Math.Clamp(x, 0, Math.Max(0, width - cropWidth));
        y = Math.Clamp(y, 0, Math.Max(0, Cutout.Image.Height - cropHeight));
        var framing = start with { X = x / width, Y = y / referenceHeight, Scale = scale };
        Cutout = Cutout with { Framing = framing };
        CutoutFramingChanged?.Invoke(framing, commit); QueueRedraw();
    }
    private void ResizeFrame(Vector2 position, bool commit)
    {
        if (Portrait is null || _startPortrait is null) return;
        var basis = _startPortrait;
        double left = ImageRect.Position.X + (basis.Anchor(EditingView).X * basis.Image.Width - basis.Image.X) * ImageScale;
        double widthPx = Math.Max(16, (position.X - left) / ImageScale);
        double imageWidth = basis.Image.Width;
        double baseWidth = imageWidth * BaseWidthFraction(EditingView);
        double scale = Math.Clamp(widthPx / baseWidth, .02, MaxScale(basis, EditingView));
        var anchor = basis.Anchor(EditingView).Clamp(EditingView, basis.Image.Width, basis.Image.Height, scale);
        if (EditingView == PortraitView.Face)
        {
            // The bust crop is hidden in the editor but still backs the dialogue fallback; keep it in step.
            Portrait = basis.MoveFace(basis.Anchor(PortraitView.Face), scale);
        }
        else Portrait = basis.WithView(EditingView, anchor, scale);
        AnchorChanged(Portrait, commit); QueueRedraw();
    }
    private static double BaseWidthFraction(PortraitView view) => view switch
    {
        PortraitView.Face => 96d / 240, PortraitView.Duel => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };
    private static double MaxScale(PortraitDefinition portrait, PortraitView view)
    {
        double w = portrait.Image.Width, h = portrait.Image.Height;
        return view switch
        {
            PortraitView.Face => Math.Min(w, h * 4 / 5) / (w * 96d / 240),
            PortraitView.Duel => 1,
            _ => 1
        };
    }
    private void MoveAnchor(double x, double y, bool commit)
    {
        if (Portrait is null) return;
        var basis = _drag ? _startPortrait! : Portrait;
        var target = new PortraitAnchor(x, y);
        if (EditingView == PortraitView.Face)
            Portrait = basis.MoveFace(target, basis.FaceScale);
        else
        {
            double scale = basis.Scale(EditingView);
            Portrait = basis.WithAnchor(EditingView, target.Clamp(EditingView, basis.Image.Width, basis.Image.Height, scale)
                .SnapToPixels(EditingView, basis.Image.Width, basis.Image.Height, scale));
        }
        AnchorChanged(Portrait, commit); QueueRedraw();
    }
}

public partial class PortraitEditorPreviews : Control
{
    internal PortraitEditorImage? Source { get; set; }
    internal PortraitEditorImage? CutoutSource { get; set; }
    public PortraitDefinition? Portrait { get; set; }
    public PortraitCutoutDefinition? Cutout { get; set; }
    /// <summary>64×80 与 32×40 小头像与 96×120 使用同一面部框，默认折叠，点击展开。</summary>
    public bool ShowSmall { get; set; }
    private Rect2 _smallToggle;
    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click && _smallToggle.HasPoint(click.Position))
        {
            ShowSmall = !ShowSmall; QueueRedraw(); AcceptEvent(); return;
        }
        base._GuiInput(input);
    }
    public override void _Draw()
    {
        if (Portrait is null || Source is null) return;
        var texture = Source.Get(this);
        var font = GetThemeDefaultFont();
        float y = 20;
        void Preview(string label, float width, float height, PortraitView view)
        {
            DrawString(font, new(0, y), label, fontSize: 14); y += 8;
            DrawPreview(texture, new(0, y, width, height), view); y += height + 26;
        }
        Preview("头像 96×120", 96, 120, PortraitView.Face);
        _smallToggle = new Rect2(0, y - 14, 160, 22);
        DrawString(font, new(0, y), ShowSmall ? "▼ 收起 64×80 / 32×40 小头像" : "▶ 展开 64×80 / 32×40 小头像", fontSize: 13);
        y += 22;
        if (ShowSmall)
        {
            Preview("小头像 64×80", 64, 80, PortraitView.Face);
            Preview("小头像 32×40", 32, 40, PortraitView.Face);
        }
        var duel = Portrait.GetView(PortraitView.Duel);
        float duelHeight = 160f * duel.Height / Math.Max(1, duel.Width);
        Preview("单挑", 160, duelHeight, PortraitView.Duel);
        if (Cutout is { } cutout && CutoutSource is { } cutoutSource && cutoutSource.Get(this) is { } cutoutTexture)
        {
            DrawString(font, new(0, y), "无背景立绘", fontSize: 14); y += 8;
            var (x, cy, cw, ch) = cutout.Framing.Crop(cutout.Image.Width);
            float height = 160f * (float)ch / Math.Max(1, (float)cw);
            var target = new Rect2(0, y, 160, height);
            DrawRect(target, new Color("303d50"));
            DrawTextureRectRegion(cutoutTexture, target, new Rect2((float)x, (float)cy, (float)cw, (float)ch));
            y += height;
        }
        float wanted = MathF.Ceiling(y + 8);
        if (Math.Abs(CustomMinimumSize.Y - wanted) > 0.5f) CustomMinimumSize = new Vector2(160, wanted);
    }
    private void DrawPreview(Texture2D? texture, Rect2 target, PortraitView view)
    {
        DrawRect(target, new Color("303d50"));
        if (texture is null || Portrait is null) return;
        var crop = Portrait.GetView(view);
        DrawTextureRectRegion(texture, target, new Rect2(crop.X - Portrait.Image.X, crop.Y - Portrait.Image.Y, crop.Width, crop.Height));
    }
}
