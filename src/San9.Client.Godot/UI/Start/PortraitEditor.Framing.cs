using Godot;
using San9.Application.Authoring;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Client.Godot;

public partial class PortraitEditor
{
    private static double BaseWidthFraction(PortraitView view) => view switch
    {
        PortraitView.Bust => 160d / 240, PortraitView.Face => 96d / 240, PortraitView.Duel => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    private void SelectView(PortraitView view)
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        _cutoutView.SetPressedNoSignal(false);
        bool face = _faceView.ButtonPressed, bust = _bustView.ButtonPressed, duel = _duelView.ButtonPressed;
        if (view == PortraitView.Duel)
        {
            if (duel) { _faceView.SetPressedNoSignal(false); _bustView.SetPressedNoSignal(false); face = bust = false; }
            else if (!face && !bust) _duelView.SetPressedNoSignal(true);
        }
        else
        {
            if (duel) _duelView.SetPressedNoSignal(false);
            if (view == PortraitView.Face && !face && !bust) _faceView.SetPressedNoSignal(true);
            if (view == PortraitView.Bust && !bust && !face) _bustView.SetPressedNoSignal(true);
        }
        _canvas.EditingCutout = false;
        _canvas.MoveBoth = _faceView.ButtonPressed && _bustView.ButtonPressed;
        _canvas.EditingView = _canvas.MoveBoth ? view : _duelView.ButtonPressed ? PortraitView.Duel
            : _faceView.ButtonPressed ? PortraitView.Face : PortraitView.Bust;
        ShowCurrent();
    }

    private void SelectCutoutView()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_cutoutView.ButtonPressed)
        { _faceView.SetPressedNoSignal(false); _bustView.SetPressedNoSignal(false); _duelView.SetPressedNoSignal(false); }
        else if (!_faceView.ButtonPressed && !_bustView.ButtonPressed && !_duelView.ButtonPressed)
            _cutoutView.SetPressedNoSignal(true);
        _canvas.EditingCutout = _cutoutView.ButtonPressed;
        _canvas.MoveBoth = false;
        ShowCurrent();
    }

    private void SyncView(PortraitView view)
    {
        _faceView.SetPressedNoSignal(view == PortraitView.Face);
        _bustView.SetPressedNoSignal(view == PortraitView.Bust);
        _duelView.SetPressedNoSignal(view == PortraitView.Duel);
        if (_cutoutView is not null) _cutoutView.SetPressedNoSignal(false);
    }

    private void UpdateCoordinates(PortraitDefinition portrait)
    {
        _refreshing = true;
        if (_canvas.EditingCutout && _canvas.Cutout is { } cutout)
        {
            int w = cutout.Image.Width, h = cutout.Image.Height;
            var framing = cutout.Framing;
            double referenceHeight = DialoguePortraitFraming.ReferenceHeight(w);
            _x.MaxValue = w; _x.Value = Math.Round(framing.X * w);
            _y.MaxValue = h; _y.Value = Math.Round(framing.Y * referenceHeight);
            _width.MinValue = Math.Max(16, Math.Ceiling(w * 0.5)); _width.MaxValue = w;
            _width.Value = Math.Round(w * framing.Scale);
            _x.TooltipText = $"无背景立绘裁剪横坐标（像素）；归一化 {framing.X:F6}";
            _y.TooltipText = $"无背景立绘裁剪纵坐标（参考像素，高度 {h}）；归一化 {framing.Y:F6}";
            _width.TooltipText = $"裁剪宽度（像素）；缩放 {framing.Scale:F4}（标准取景的 50%~100%）";
        }
        else
        {
            var view = _canvas.EditingView;
            var anchor = portrait.Anchor(view);
            double scale = portrait.Scale(view);
            int w = portrait.Image.Width, h = portrait.Image.Height;
            var (width, height) = PortraitGeometry.Size(view, w, h, scale);
            // Existing fractional metadata is displayed at its actual rounded crop origin without rewriting it.
            _x.MaxValue = Math.Max(0, Math.Floor((1 - width) * w + 1e-9));
            _y.MaxValue = Math.Max(0, Math.Floor((1 - height) * h + 1e-9));
            _x.Value = Math.Round(anchor.X * w); _y.Value = Math.Round(anchor.Y * h);
            double maxWidth = MaxWidthPx(portrait, view);
            _width.MinValue = 16; _width.MaxValue = Math.Max(16, Math.Floor(maxWidth));
            _width.Value = Math.Round(w * BaseWidthFraction(view) * scale);
            string name = view switch { PortraitView.Face => "面部", PortraitView.Bust => "半身", PortraitView.Duel => "单挑", _ => "取景" };
            _x.TooltipText = $"{name}框母图横坐标；归一化 {anchor.X:F6}";
            _y.TooltipText = $"{name}框母图纵坐标；归一化 {anchor.Y:F6}";
            _width.TooltipText = $"{name}框宽度（像素）；缩放 {scale:F4}（宽高比固定）";
        }
        _refreshing = false; _xDirty = _yDirty = _widthDirty = false;
    }

    private static double MaxWidthPx(PortraitDefinition portrait, PortraitView view)
    {
        double w = portrait.Image.Width, h = portrait.Image.Height;
        return view switch
        {
            PortraitView.Bust => Math.Min(w, h * 8 / 9),
            PortraitView.Face => Math.Min(w, h * 4 / 5),
            PortraitView.Duel => w,
            _ => w
        };
    }

    private void CoordinateChanged()
    {
        if (_refreshing || _canvas.Portrait is not { } portrait) return;
        CancelAnalysis();
        if (_canvas.EditingCutout && _canvas.Cutout is { } cutout)
        {
            int w = cutout.Image.Width;
            double scale = Math.Clamp(_width.Value / w, .5, 1);
            double referenceHeight = DialoguePortraitFraming.ReferenceHeight(w);
            double cropWidth = w * scale, cropHeight = DialoguePortraitFraming.StandardHeight(w) * scale;
            double x = Math.Clamp(_x.Value, 0, Math.Max(0, w - cropWidth));
            double y = Math.Clamp(_y.Value, 0, Math.Max(0, cutout.Image.Height - cropHeight));
            CutoutFramingChanged(cutout.Framing with { X = x / w, Y = y / referenceHeight, Scale = scale }, true);
            return;
        }
        var view = _canvas.EditingView;
        double newScale = Math.Max(.01, _width.Value / (portrait.Image.Width * BaseWidthFraction(view)));
        var anchor = new PortraitAnchor(_x.Value / portrait.Image.Width, _y.Value / portrait.Image.Height);
        PortraitDefinition next;
        if (_canvas.MoveBoth && view is PortraitView.Bust or PortraitView.Face)
        {
            var moved = portrait.MoveTogether(view, anchor.SnapToPixels(view, portrait.Image.Width, portrait.Image.Height, portrait.Scale(view)));
            next = moved.WithView(view, moved.Anchor(view), newScale);
            next = next.WithAnchor(view, next.Anchor(view).SnapToPixels(view, portrait.Image.Width, portrait.Image.Height, newScale));
        }
        else next = portrait.WithView(view, anchor.SnapToPixels(view, portrait.Image.Width, portrait.Image.Height, newScale), newScale);
        AnchorChanged(next, true);
    }

    private void AnchorChanged(PortraitDefinition next, bool commit)
    {
        if (_workspace is null || _current is null) return;
        _canvas.Portrait = _previews.Portrait = next; UpdateCoordinates(next);
        _canvas.QueueRedraw(); _previews.QueueRedraw();
        if (commit)
        {
            CancelAnalysis();
            try { _workspace.SetFraming(_current, next); }
            catch (InvalidDataException error) { ShowError(error.Message); return; }
            RefreshList(); UpdateHistory();
        }
    }

    private void CutoutFramingChanged(DialoguePortraitFraming framing, bool commit)
    {
        if (_workspace is null || _current is null) return;
        if (_canvas.Cutout is not { } cutout) return;
        var next = cutout with { Framing = framing };
        _canvas.Cutout = _previews.Cutout = next;
        if (_canvas.Portrait is { } portrait) UpdateCoordinates(portrait);
        _canvas.QueueRedraw(); _previews.QueueRedraw();
        if (commit)
        {
            CancelAnalysis();
            try { _workspace.SetCutoutFraming(_current, framing); }
            catch (InvalidDataException error) { ShowError(error.Message); return; }
            RefreshList(); UpdateHistory();
        }
    }

    private void CancelAnalysis()
    {
        _analysisVersion++; _analysisCancellation?.Cancel(); _analysisCancellation = null;
        if (_framingHint is not null) FramingHint("");
        _candidateKey = null;
        if (_canvas is not null) { _canvas.Candidates = []; _canvas.QueueRedraw(); }
        if (_automatic is not null) { _automatic.Text = "自动面部取景"; _automatic.Disabled = _workspace is null || _current is null; }
    }

    private void EstimateBust()
    {
        FinishName();
        if (_workspace is null || _current is null) return;
        ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        var current = _workspace.Portrait(_current);
        var bust = PortraitGeometry.BustFromFace(current.FaceAnchor, current.Image.Width, current.Image.Height)
            .SnapToPixels(PortraitView.Bust, current.Image.Width, current.Image.Height, current.BustScale);
        try { _workspace.SetFraming(_current, current with { BustAnchor = bust }); }
        catch (InvalidDataException error) { ShowError(error.Message); return; }
        RefreshList(); ShowCurrent();
    }

    private async Task DetectFace()
    {
        FinishName();
        if (_workspace is null || _current is null) return;
        ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        string key = _current;
        var (portrait, path, pending) = ImageSource(key);
        int version = _analysisVersion;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _analysisCancellation = cancellation;
        _automatic.Disabled = true; _automatic.Text = "正在识别…";
        try
        {
            var faces = await _detector.DetectAsync(() => ReadAnalysisImage(portrait.Image, path, pending), cancellation.Token);
            if (cancellation.IsCancellationRequested || version != _analysisVersion || _current != key) return;
            if (faces.Length == 0) FramingHint("未识别人脸，请手动取景");
            else if (faces.Length == 1) ApplyFace(faces[0]);
            else
            {
                _candidateKey = key; _canvas.Candidates = faces; _canvas.QueueRedraw();
                FramingHint("请选择绿色人脸框");
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        { if (!cancellation.IsCancellationRequested && version == _analysisVersion) ShowError("自动取景失败：" + error.Message); }
        finally
        {
            if (ReferenceEquals(_analysisCancellation, cancellation)) _analysisCancellation = null;
            cancellation.Dispose();
            if (!_lifetime.IsCancellationRequested && version == _analysisVersion)
            { _automatic.Text = "自动面部取景"; _automatic.Disabled = false; }
        }
    }

    private static PngImage ReadAnalysisImage(ImageAsset asset, string path, byte[]? pending)
    {
        using var image = new Image();
        var error = pending is null ? image.Load(path) : image.LoadPngFromBuffer(pending);
        if (error != Error.Ok || image.GetWidth() != asset.Width || image.GetHeight() != asset.Height)
            throw new InvalidDataException("头像读取失败或尺寸与资料不符。");
        image.Convert(Image.Format.Rgb8);
        // Analyze in a width-240 space that preserves the image aspect, matching the width-based crop geometry.
        int width = 240, height = Math.Max(1, (int)Math.Round(240.0 * asset.Height / asset.Width));
        if (image.GetWidth() != width || image.GetHeight() != height) image.Resize(width, height, Image.Interpolation.Lanczos);
        return new(image.GetWidth(), image.GetHeight(), 3, image.GetData());
    }

    private void ApplyFace(PortraitFaceCandidate face)
    {
        if (_workspace is null || _current is null) return;
        var portrait = _workspace.Portrait(_current);
        double heightUnits = 240.0 * portrait.Image.Height / portrait.Image.Width;
        var suggestion = AutomaticPortraitFraming.Suggest(face, heightUnits, estimateScale: true);
        CancelAnalysis();
        try { _workspace.ApplyAutomaticFace(_current, suggestion.FaceAnchor, suggestion.FaceScale); }
        catch (InvalidDataException error) { ShowError(error.Message); return; }
        _cutoutView.SetPressedNoSignal(false); _canvas.EditingCutout = false;
        _canvas.EditingView = PortraitView.Face; if (!_canvas.MoveBoth) SyncView(PortraitView.Face);
        RefreshList(); ShowCurrent();
        if (suggestion.IsLimited) FramingHint("取景已到边界，请手动微调");
    }

    private void ApplyCoordinates()
    {
        string yText = _y.GetLineEdit().Text, widthText = _width.GetLineEdit().Text;
        bool yDirty = _yDirty, widthDirty = _widthDirty;
        if (_xDirty) _x.Apply();
        if (yDirty) { _y.GetLineEdit().Text = yText; _y.Apply(); }
        if (widthDirty) { _width.GetLineEdit().Text = widthText; _width.Apply(); }
        _xDirty = _yDirty = _widthDirty = false;
    }
}
