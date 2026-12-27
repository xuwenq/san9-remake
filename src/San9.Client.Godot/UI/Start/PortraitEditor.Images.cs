using Godot;
using San9.Application.Authoring;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Client.Godot;

public partial class PortraitEditor
{
    private const int CropTargetWidth = 502, CropTargetHeight = 800;
    private Task<(string Key, string Name, bool IsFemale)[]> ReadCurrentUsers(CancellationToken token) =>
        Task.Run(() => PortraitUsage.ReadDetailedAsync(Player, token), token);

    private Task<(Rect2I Rect, bool SyncCutout)?> ChooseCropAsync(Image source, string subject,
        bool cutoutSyncAvailable = false, bool cutoutSyncDefault = true)
    {
        var completion = new TaskCompletionSource<(Rect2I, bool)?>();
        var dialog = new PortraitCropDialog { Source = source, Subject = subject,
            CutoutSyncAvailable = cutoutSyncAvailable, CutoutSyncDefault = cutoutSyncDefault };
        void Close((Rect2I, bool)? result)
        {
            if (ReferenceEquals(_cropDialog, dialog)) _cropDialog = null;
            completion.TrySetResult(result);
        }
        dialog.Confirmed = rect => Close((rect, dialog.CutoutSyncChecked));
        dialog.Canceled = () => Close(null);
        dialog.TreeExited += () => { if (ReferenceEquals(_cropDialog, dialog)) _cropDialog = null; completion.TrySetResult(null); };
        _cropDialog = dialog; AddChild(dialog);
        return completion.Task;
    }
    private (bool Available, bool DefaultChecked) CutoutSyncInfo(string key, int fullWidth, int fullHeight)
    {
        if (_workspace?.Cutout(key) is not { } cutout) return (false, false);
        double ratio = (double)cutout.Image.Width / cutout.Image.Height, fullRatio = (double)fullWidth / fullHeight;
        if (Math.Abs(ratio - fullRatio) > 0.003) return (false, false);
        var framing = cutout.Framing;
        bool unadjusted = Math.Abs(framing.X) < 1e-9 && Math.Abs(framing.Y) < 1e-9 && Math.Abs(framing.Scale - 1) < 1e-9;
        return (true, unadjusted);
    }
    private Image? LoadCutoutForCrop(string key)
    {
        if (CutoutSource(key) is not { } source) return null;
        var image = new Image();
        var error = source.Pending is null ? image.Load(source.Path) : image.LoadPngFromBuffer(source.Pending);
        if (error != Error.Ok) { image.Dispose(); return null; }
        return image;
    }
    private static Image LoadCropImage(string path)
    {
        var image = new Image();
        try
        {
            if (image.Load(path) != Error.Ok) throw new InvalidDataException("无法读取图片。");
            if (image.GetWidth() < 16 || image.GetHeight() < 16) throw new InvalidDataException("请选择至少16×16的图片。");
            return image;
        }
        catch { image.Dispose(); throw; }
    }
    private static PngImage CropPortrait(Image source, Rect2I region, bool alpha)
    {
        if (region.Position.X < 0 || region.Position.Y < 0 || region.Size.X <= 0 || region.Size.Y <= 0 ||
            region.Position.X + region.Size.X > source.GetWidth() || region.Position.Y + region.Size.Y > source.GetHeight())
            throw new InvalidDataException("裁剪区域超出图片范围。");
        var cropped = source.GetRegion(region);
        if (cropped.GetWidth() != CropTargetWidth || cropped.GetHeight() != CropTargetHeight)
            cropped.Resize(CropTargetWidth, CropTargetHeight, Image.Interpolation.Lanczos);
        cropped.Convert(alpha ? Image.Format.Rgba8 : Image.Format.Rgb8);
        return new(cropped.GetWidth(), cropped.GetHeight(), alpha ? 4 : 3, cropped.GetData());
    }
    private static Rect2I ScaleRegion(Rect2I region, int sourceWidth, int sourceHeight, int targetWidth, int targetHeight)
    {
        int x = (int)Math.Round(region.Position.X * (double)targetWidth / sourceWidth);
        int y = (int)Math.Round(region.Position.Y * (double)targetHeight / sourceHeight);
        int w = (int)Math.Round(region.Size.X * (double)targetWidth / sourceWidth);
        int h = (int)Math.Round(region.Size.Y * (double)targetHeight / sourceHeight);
        x = Math.Clamp(x, 0, targetWidth - 1); y = Math.Clamp(y, 0, targetHeight - 1);
        w = Math.Clamp(w, 1, targetWidth - x); h = Math.Clamp(h, 1, targetHeight - y);
        return new(x, y, w, h);
    }

    private void DeletePortrait()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_publishing || _workspace is null || _current is null || !_workspace.IsAuthored(_current)) return;
        string key = _current;
        var dialog = new ConfirmationDialog { Title = "删除头像", DialogText = $"删除“{_workspace.Name(key)}”？",
            OkButtonText = "删除", CancelButtonText = "取消" };
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            _ = Publish(async token =>
            {
                var references = await ReadCurrentUsers(token);
                token.ThrowIfCancellationRequested();
                _savedReferences = references.ToLookup(p => p.Key, p => p.Name);
                ApplyUsageGenders(references);
                _workspace.Delete(key, PortraitUsers(key));
                RefreshSelection();
            }, "删除失败");
        };
        dialog.Canceled += () => dialog.QueueFree(); AddChild(dialog); dialog.PopupCentered(new(440, 160));
    }
    private void RestoreOriginal()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_workspace is null || _current is null || _workspace.IsAuthored(_current)) return;
        _workspace.RestoreOriginal(_current); RefreshSelection();
    }
    private void ReplaceImage()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_workspace is null || _current is null || _importCancellation is not null) return;
        string key = _current;
        var dialog = ImageFileDialog.Create(Preferences, "替换大图立绘");
        dialog.FileSelected += path => { dialog.QueueFree(); ImageFileDialog.Remember(Preferences, path); ImportOptions([path], key); };
        dialog.Canceled += () => dialog.QueueFree(); AddChild(dialog); dialog.PopupCentered(new(800, 560));
    }
    private void ReplaceCutoutImage()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_workspace is null || _current is null || _importCancellation is not null) return;
        string key = _current;
        var dialog = ImageFileDialog.Create(Preferences, "替换无背景立绘（RGBA 透明图）", filter: ImageFileDialog.CutoutFilter);
        dialog.FileSelected += path => { dialog.QueueFree(); ImageFileDialog.Remember(Preferences, path); ImportOptions([path], key, cutout: true); };
        dialog.Canceled += () => dialog.QueueFree(); AddChild(dialog); dialog.PopupCentered(new(800, 560));
    }
    private async void CropCurrentImage()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_workspace is null || _current is null || _importCancellation is not null || _cropDialog is not null) return;
        string key = _current;
        try
        {
            var (portrait, path, pending) = ImageSource(key);
            using var source = new Image();
            var error = pending is null ? source.Load(path) : source.LoadPngFromBuffer(pending);
            if (error != Error.Ok) throw new InvalidDataException("无法读取当前大图。");
            var sync = CutoutSyncInfo(key, portrait.Image.Width, portrait.Image.Height);
            var picked = await ChooseCropAsync(source, $"裁剪当前大图：{_workspace.Name(key)}", sync.Available, sync.DefaultChecked);
            if (picked is null || _lifetime.IsCancellationRequested || _workspace is null) return;
            var (region, syncCutout) = picked.Value;
            using var cutoutSource = syncCutout ? LoadCutoutForCrop(key) : null;
            _workspace.Replace(key, CropPortrait(source, region, alpha: false));
            if (cutoutSource is not null)
            {
                var mapped = ScaleRegion(region, source.GetWidth(), source.GetHeight(), cutoutSource.GetWidth(), cutoutSource.GetHeight());
                _workspace.ReplaceCutout(key, CropPortrait(cutoutSource, mapped, alpha: true));
            }
            _current = key; RefreshSelection(); await DetectFace();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_lifetime.IsCancellationRequested) ShowError("裁剪失败：" + error.Message); }
    }
    private async void CropCurrentCutout()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_workspace is null || _current is null || _importCancellation is not null || _cropDialog is not null) return;
        string key = _current;
        try
        {
            using var source = LoadCutoutForCrop(key);
            if (source is null) throw new InvalidDataException("当前头像没有无背景立绘。");
            var picked = await ChooseCropAsync(source, $"裁剪当前无背景立绘：{_workspace.Name(key)}");
            if (picked is null || _lifetime.IsCancellationRequested || _workspace is null) return;
            _workspace.ReplaceCutout(key, CropPortrait(source, picked.Value.Rect, alpha: true));
            _current = key; RefreshSelection();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_lifetime.IsCancellationRequested) ShowError("裁剪失败：" + error.Message); }
    }
    private void RemoveCutout()
    {
        FinishName(); ApplyCoordinates(); _canvas.CancelGesture(); CancelAnalysis();
        if (_workspace is null || _current is null || !_workspace.HasCutoutOverride(_current)) return;
        try { _workspace.RemoveCutout(_current); }
        catch (InvalidDataException error) { ShowError(error.Message); return; }
        RefreshSelection();
    }
    private async Task ReplaceImage(string path, int width, string key, bool cropPortrait = false)
    {
        if (_workspace is null || _lifetime.IsCancellationRequested) return;
        try
        {
            PngImage image;
            if (cropPortrait)
            {
                using var source = LoadCropImage(path);
                var picked = await ChooseCropAsync(source, $"裁剪替换：{Path.GetFileName(path)}");
                if (picked is null || _lifetime.IsCancellationRequested) return;
                image = CropPortrait(source, picked.Value.Rect, alpha: false);
            }
            else image = ReadImportImage(path, width, alpha: false);
            _workspace.Replace(key, image);
            _current = key; RefreshSelection(); await DetectFace();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_lifetime.IsCancellationRequested) ShowError("替换失败：" + error.Message); }
    }
    private async Task ReplaceCutout(string path, int width, string key, bool cropPortrait = false)
    {
        if (_workspace is null || _lifetime.IsCancellationRequested) return;
        try
        {
            PngImage image;
            if (cropPortrait)
            {
                using var source = LoadCropImage(path);
                var picked = await ChooseCropAsync(source, $"裁剪无背景立绘：{Path.GetFileName(path)}");
                if (picked is null || _lifetime.IsCancellationRequested) return;
                image = CropPortrait(source, picked.Value.Rect, alpha: true);
            }
            else image = ReadImportImage(path, width, alpha: true);
            _workspace.ReplaceCutout(key, image);
            _current = key; RefreshSelection();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!_lifetime.IsCancellationRequested) ShowError("替换无背景立绘失败：" + error.Message); }
    }
    private void Import()
    {
        FinishName();
        if (_workspace is null || _importCancellation is not null) return;
        CancelAnalysis(); _canvas.CancelGesture();
        var dialog = ImageFileDialog.Create(Preferences, "新增大图立绘（同级「无背景」目录同名文件自动配对）", multiple: true);
        AddChild(dialog);
        dialog.FilesSelected += paths =>
        {
            ImageFileDialog.Remember(Preferences, paths);
            try { ImportOptions(paths); }
            catch (Exception error) { ShowError("导入失败：" + error.Message); }
            finally { dialog.QueueFree(); }
        };
        dialog.Canceled += () => dialog.QueueFree(); dialog.PopupCentered(new(800, 560));
    }
    private void ImportOptions(string[] paths, string? replacementKey = null, bool cutout = false)
    {
        if (paths.Length == 0) return;
        var pairs = paths.Select(path => (Path: path, Cutout: FindCutout(path))).ToArray();
        int paired = pairs.Count(pair => pair.Cutout is not null);
        string title = cutout ? "替换无背景立绘" : replacementKey is null ? "导入立绘" : "替换大图立绘";
        var dialog = new ConfirmationDialog { Title = title,
            OkButtonText = replacementKey is null && !cutout ? "导入并自动取景" : "替换并自动取景", CancelButtonText = "取消" };
        var fields = new VBoxContainer(); fields.AddThemeConstantOverride("separation", 12); dialog.AddChild(fields);
        fields.AddChild(new Label
        {
            Text = cutout ? "已选择 1 张图片（无背景透明立绘）"
                : paired > 0 ? $"已选择 {paths.Length} 张大图，按「无背景」目录配对到 {paired} 张无背景立绘"
                : $"已选择 {paths.Length} 张图片（未找到「无背景」目录中的同名立绘）",
            TooltipText = string.Join("\n", pairs.Select(pair => pair.Path + (pair.Cutout is null ? "" : "\n  → " + pair.Cutout)))
        });
        var crop = new CheckBox { Text = cutout ? "先裁剪为 502×800 透明立绘（拖动截取保留区域）" : "先裁剪为 502×800（拖动截取全身立绘）",
            ButtonPressed = true, Name = "PortraitCropOption", SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            TooltipText = "从原图截取一部分作为立绘，统一输出 502×800；关闭后按原图尺寸或指定宽度等比导入。" };
        fields.AddChild(crop);
        var original = new CheckBox { Text = "保留原图尺寸", ButtonPressed = true, SizeFlagsHorizontal = SizeFlags.ShrinkBegin }; fields.AddChild(original);
        var row = new HBoxContainer(); row.AddThemeConstantOverride("separation", 8); fields.AddChild(row);
        row.AddChild(new Label { Text = "保存宽度" });
        var size = new SpinBox { MinValue = 16, MaxValue = 16384, Step = 1, Rounded = true,
            Value = 512, Editable = false, CustomMinimumSize = new(140, 34), Suffix = "px" };
        row.AddChild(size);
        void SyncSizeControls()
        {
            original.Disabled = crop.ButtonPressed;
            size.Editable = !crop.ButtonPressed && !original.ButtonPressed;
        }
        original.Toggled += _ => SyncSizeControls();
        crop.Toggled += _ => SyncSizeControls();
        SyncSizeControls();
        var pairToggle = new CheckBox { Text = "自动配对「无背景」目录中的同名立绘", ButtonPressed = true,
            Visible = replacementKey is null && !cutout, SizeFlagsHorizontal = SizeFlags.ShrinkBegin };
        fields.AddChild(pairToggle);
        var overwrite = new CheckBox { Text = "同名覆盖", Visible = replacementKey is null && !cutout, SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            TooltipText = "按文件名匹配左侧图片名，包括固有头像编号（忽略扩展名和大小写）；保留原头像身份与使用者。多个同名目标会跳过。" };
        fields.AddChild(overwrite);
        dialog.Confirmed += async () =>
        {
            size.Apply();
            int target = original.ButtonPressed ? 0 : (int)size.Value;
            bool cropPortrait = crop.ButtonPressed;
            dialog.QueueFree();
            if (cutout) await ReplaceCutout(paths[0], target, replacementKey!, cropPortrait);
            else if (replacementKey is null) await ImportImages(pairs, target, overwrite.ButtonPressed, pairToggle.ButtonPressed, cropPortrait);
            else await ReplaceImage(paths[0], target, replacementKey, cropPortrait);
        };
        dialog.Canceled += () => dialog.QueueFree();
        AddChild(dialog); dialog.PopupCentered(new(500, 400));
    }
    /// <summary>Finds the paired transparent cutout under a sibling or parent 「无背景」 directory.</summary>
    private static string? FindCutout(string path)
    {
        string directory = Path.GetDirectoryName(path)!;
        string name = Path.GetFileNameWithoutExtension(path);
        string parent = Path.GetDirectoryName(directory) ?? directory;
        foreach (string folder in new[] { Path.Combine(directory, "无背景"), Path.Combine(parent, "无背景") })
        {
            if (!Directory.Exists(folder)) continue;
            foreach (string extension in new[] { ".png", ".webp", ".jpg", ".jpeg" })
            {
                string candidate = Path.Combine(folder, name + extension);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
    private static PngImage ReadImportImage(string path, int width, bool alpha)
    {
        using var image = new Image();
        if (image.Load(path) != Error.Ok) throw new InvalidDataException("无法读取图片。");
        if (image.GetWidth() < 16 || image.GetHeight() < 16)
            throw new InvalidDataException("请选择至少16×16的图片；不自动裁切或拉伸图片。");
        if (width != 0 && width != image.GetWidth())
        {
            int height = Math.Max(1, (int)Math.Round((double)image.GetHeight() * width / image.GetWidth()));
            image.Resize(width, height, Image.Interpolation.Lanczos);
        }
        image.Convert(alpha ? Image.Format.Rgba8 : Image.Format.Rgb8);
        return new(image.GetWidth(), image.GetHeight(), alpha ? 4 : 3, image.GetData());
    }
    private (PortraitDefinition Portrait, string Path, byte[]? Pending) ImageSource(string key)
    {
        var catalog = _workspace!.Catalog;
        var portrait = _workspace.Portrait(key);
        string path = catalog.ImageSources.TryGetValue(portrait.Image.Path, out var source)
            ? source : PackageFiles.Resolve(_textureRoot, portrait.Image.Path);
        return (portrait, path, _workspace.PendingImage(key));
    }
    private (PortraitCutoutDefinition Cutout, string Path, byte[]? Pending)? CutoutSource(string key)
    {
        if (_workspace is null) return null;
        var cutout = _workspace.Cutout(key);
        if (cutout is null) return null;
        string path = _workspace.Catalog.ImageSources.TryGetValue(cutout.Image.Path, out var source)
            ? source : PackageFiles.Resolve(_textureRoot, cutout.Image.Path);
        return (cutout, path, _workspace.PendingCutout(key));
    }
    private async Task ImportImages((string Path, string? Cutout)[] pairs, int width, bool overwriteSameName, bool pairCutout, bool cropPortrait)
    {
        if (_workspace is null || _importCancellation is not null || _lifetime.IsCancellationRequested) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _importCancellation = cancellation;
        var progress = new ConfirmationDialog { Title = "导入立绘", CancelButtonText = "停止",
            DialogText = "正在导入…" };
        progress.GetOkButton().Hide();
        progress.Canceled += cancellation.Cancel;
        AddChild(progress); progress.PopupCentered(new(540, 180));
        var issues = new List<string>();
        string? lastImported = null;
        int imported = 0;
        try
        {
            CancelAnalysis();
            var batch = new PortraitImportBatch(_workspace, overwriteSameName);
            for (int i = 0; i < pairs.Length; i++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                string path = pairs[i].Path, name = Path.GetFileNameWithoutExtension(path);
                progress.DialogText = $"正在导入 {i + 1}/{pairs.Length}：{Path.GetFileName(path)}";
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                cancellation.Token.ThrowIfCancellationRequested();
                string key;
                try
                {
                    PngImage image;
                    PngImage? cutout = null;
                    if (cropPortrait)
                    {
                        using var source = LoadCropImage(path);
                        progress.Hide();
                        var picked = await ChooseCropAsync(source, $"裁剪导入：{Path.GetFileName(path)}（{i + 1}/{pairs.Length}）");
                        cancellation.Token.ThrowIfCancellationRequested();
                        progress.Show();
                        if (picked is null) { issues.Add($"{name}：已取消裁剪，未导入。"); continue; }
                        var region = picked.Value.Rect;
                        image = CropPortrait(source, region, alpha: false);
                        if (pairCutout && pairs[i].Cutout is { } croppedCutoutPath)
                        {
                            try
                            {
                                using var cutoutSource = LoadCropImage(croppedCutoutPath);
                                var mapped = ScaleRegion(region, source.GetWidth(), source.GetHeight(), cutoutSource.GetWidth(), cutoutSource.GetHeight());
                                cutout = CropPortrait(cutoutSource, mapped, alpha: true);
                            }
                            catch (Exception error) { issues.Add($"{name}：无背景立绘读取失败（{error.Message}），仅导入大图。"); }
                        }
                    }
                    else
                    {
                        if (pairCutout && pairs[i].Cutout is { } cutoutPath)
                        {
                            try { cutout = ReadImportImage(cutoutPath, width, alpha: true); }
                            catch (Exception error) { issues.Add($"{name}：无背景立绘读取失败（{error.Message}），仅导入大图。"); }
                        }
                        image = ReadImportImage(path, width, alpha: false);
                    }
                    key = batch.Import(name, image, cutout);
                    lastImported = key; imported++;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception error) { issues.Add($"{Path.GetFileName(path)}：导入失败，{error.Message}"); continue; }
                try
                {
                    var (portrait, sourcePath, pending) = ImageSource(key);
                    var faces = await _detector.DetectAsync(() => ReadAnalysisImage(portrait.Image, sourcePath, pending), cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (faces.Length == 1)
                    {
                        double heightUnits = 240.0 * portrait.Image.Height / portrait.Image.Width;
                        var suggestion = AutomaticPortraitFraming.Suggest(faces[0], heightUnits, estimateScale: true);
                        _workspace.ApplyAutomaticFace(key, suggestion.FaceAnchor, suggestion.FaceScale);
                        if (suggestion.IsLimited) issues.Add($"{name}：取景已到边界，需手动微调。");
                    }
                    else issues.Add(faces.Length == 0 ? $"{name}：未识别人脸，已保留默认取景。"
                        : $"{name}：存在多个人脸，请选择该头像后点击自动取景，点选目标人脸。");
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
                catch (Exception error) { issues.Add($"{name}：图片已导入，自动取景失败，{error.Message}"); }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            _importCancellation = null;
            progress.QueueFree();
        }
        if (_lifetime.IsCancellationRequested) return;
        if (lastImported is not null)
        {
            _current = lastImported; _search.Text = ""; _modified.ButtonPressed = false;
            _filter.Select(0); _kinshipFilter.Select(0);
            RefreshSelection();
        }
        ShowImportResult(imported, pairs.Length, cancellation.IsCancellationRequested, issues);
    }
    private void ShowImportResult(int imported, int total, bool stopped, List<string> issues)
    {
        var result = new AcceptDialog { Title = stopped ? "导入已停止" : "导入完成", OkButtonText = "关闭" };
        var column = new VBoxContainer(); column.AddThemeConstantOverride("separation", 10); result.AddChild(column);
        column.AddChild(new Label { Text = $"已导入 {imported}/{total} 张，尚未保存。" });
        if (issues.Count > 0)
        {
            var scroll = new ScrollContainer { CustomMinimumSize = new(540, 240),
                SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            column.AddChild(scroll);
            scroll.AddChild(new Label { Text = string.Join("\n\n", issues), AutowrapMode = TextServer.AutowrapMode.WordSmart,
                SizeFlagsHorizontal = SizeFlags.ExpandFill });
        }
        result.Confirmed += () => result.QueueFree(); result.Canceled += () => result.QueueFree();
        AddChild(result); result.PopupCentered(new(580, issues.Count > 0 ? 360 : 150));
    }
}
