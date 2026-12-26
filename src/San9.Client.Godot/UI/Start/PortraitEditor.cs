using Godot;
using San9.Application.Authoring;
using San9.Content.Images;
using San9.Content.Packages;

namespace San9.Client.Godot;

/// <summary>Independent portrait authoring page. Saving never publishes character drafts.</summary>
public partial class PortraitEditor : ModalView
{
    public PlayerContentPaths Player { get; init; } = null!;
    public Settings.UiPreferencesSession Preferences { get; init; } = new();
    private string ContentRoot => Player.ContentRoot;
    public string PackRoot { get; init; } = "";
    /// <summary>Edit the content package itself instead of the per-user portrait pack.</summary>
    public bool ContentMode { get; init; }
    public TextureService Service { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    private PortraitEditorWorkspace? _workspace;
    private PortraitEditorImage? _image, _cutoutImage;
    private string? _current;
    private ILookup<string, string> _savedReferences = Array.Empty<(string Key, string Name)>().ToLookup(p => p.Key, p => p.Name);
    private readonly CancellationTokenSource _lifetime = new();
    private Tree _list = null!;
    private LineEdit _search = null!, _name = null!;
    private CheckBox _modified = null!;
    private OptionButton _genderFilter = null!, _categoryFilter = null!, _kinshipFilter = null!;
    private HashSet<string> _femalePortraits = new(StringComparer.Ordinal), _malePortraits = new(StringComparer.Ordinal);
    private Label _framingHint = null!, _identity = null!, _references = null!;
    private AcceptDialog _errorDialog = null!;
    private global::Godot.Timer _saveFeedbackTimer = null!;
    private PortraitEditorCanvas _canvas = null!;
    private PortraitEditorPreviews _previews = null!;
    private SpinBox _x = null!, _y = null!, _width = null!;
    private Button _faceView = null!, _duelView = null!, _cutoutView = null!;
    private Button _automatic = null!;
    private MenuButton _more = null!;
    private readonly PortraitFaceDetector _detector = new();
    private CancellationTokenSource? _analysisCancellation;
    private CancellationTokenSource? _importCancellation;
    private int _analysisVersion;
    private string _textureRoot = "";
    private string? _candidateKey;
    private PortraitCropDialog? _cropDialog;
    private Button _save = null!, _import = null!, _undo = null!, _redo = null!;
    private bool _refreshing, _previousAutoQuit, _xDirty, _yDirty, _widthDirty, _nameDirty, _publishing;

    private async void Load()
    {
        try
        {
            var token = _lifetime.Token;
            var catalog = await ContentCatalogFiles.LoadAsync(ContentRoot, token, Player);
            _textureRoot = PackageFiles.Resolve(ContentRoot, catalog.Textures);
            var textures = await TexturePackageFiles.LoadAsync(_textureRoot, token);
            if (ContentMode)
                _workspace = await PortraitEditorWorkspace.OpenContentAsync(_textureRoot, textures, EncodeWebp, token);
            else
            {
                var cutouts = PortraitDialogue.ContentCutouts(textures.Portraits, textures.Skin.Assets, textures.Skin.Roles,
                    PortraitFramingFiles.Load(_textureRoot));
                _workspace = await PortraitEditorWorkspace.OpenAsync(PackRoot, textures.Portraits, token, cutouts);
            }
            token.ThrowIfCancellationRequested();
            string? usageError = null;
            try
            {
                var references = await ReadCurrentUsers(token);
                _savedReferences = references.ToLookup(p => p.Key, p => p.Name);
                ApplyUsageGenders(references);
            }
            catch (Exception error) when (error is not OperationCanceledException) { usageError = error.Message; }
            token.ThrowIfCancellationRequested();
            _current = _workspace.Catalog.Portraits.FirstOrDefault()?.Image.Id;
            _save.Disabled = _import.Disabled = false; RefreshSelection();
            if (usageError is not null) ShowError("无法核对全部头像使用者：" + usageError);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_lifetime.IsCancellationRequested)
            { GD.PushError($"头像编辑器读取失败：{error}"); ShowError("读取失败：" + error.Message); }
        }
    }

    private void ApplyUsageGenders((string Key, string Name, bool IsFemale)[] references)
    {
        _femalePortraits = references.Where(p => p.IsFemale).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        _malePortraits = references.Where(p => !p.IsFemale).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
    }
    private void RefreshList()
    {
        if (_workspace is null) return;
        _refreshing = true; _list.Clear();
        var root = _list.CreateItem();
        string filter = _search.Text.Trim();
        int gender = _genderFilter?.Selected ?? 0;
        var category = (PortraitCategory)(_categoryFilter?.Selected ?? 0);
        int kinshipPool = category == PortraitCategory.Kinship ? (_kinshipFilter?.Selected ?? 0) : 0;
        bool trainee = category == PortraitCategory.Trainee;
        var modifiedKeys = _workspace.ModifiedKeys;
        foreach (var portrait in _workspace.Catalog.Portraits)
        {
            string key = portrait.Image.Id, name = _workspace.Name(key);
            var users = PortraitUsers(key);
            bool modified = modifiedKeys.Contains(key);
            if (!PortraitCategories.Matches(category, portrait.Id)) continue;
            if (kinshipPool > 0 && !PortraitCategories.MatchesKinship(kinshipPool, portrait.Id)) continue;
            if (_modified.ButtonPressed && !modified || !trainee && (gender == 1 && !_malePortraits.Contains(key) || gender == 2 && !_femalePortraits.Contains(key)) ||
                !name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !users.Any(user => user.Contains(filter, StringComparison.OrdinalIgnoreCase))) continue;
            var item = _list.CreateItem(root); item.SetMetadata(0, key);
            item.SetText(0, (modified ? "* " : "") + name); item.SetTooltipText(0, name);
            item.SetText(1, users.Length == 0 ? "未使用" : UserNames(users));
            item.SetTooltipText(1, users.Length == 0 ? "未使用" : string.Join("、", users));
            item.SetText(2, PortraitCategories.Describe(portrait.Id)); item.SetTooltipText(2, PortraitCategories.Describe(portrait.Id));
            if (key == _current) item.Select(0);
        }
        _refreshing = false;
    }
    private static string UserNames(string[] users) => users.Length > 2 ? $"{users.Length}人" :
        string.Join("、", users.Select(name => name.Split("（剧本 ", 2)[0]));

    private string[] PortraitUsers(string key) => _savedReferences[key].ToArray();

    private void Select(string key)
    {
        FinishName(); CancelAnalysis(); _canvas.CancelGesture(); _current = key;
        _automatic.Disabled = false;
        _image?.Dispose(); _image = null;
        _cutoutImage?.Dispose(); _cutoutImage = null;
        try
        {
            var (portrait, path, pending) = ImageSource(key);
            _image = new(Service, portrait, pending, path);
        }
        catch (Exception error) { ShowError("预览失败：" + error.Message); }
        try
        {
            if (CutoutSource(key) is { } cutout)
                _cutoutImage = PortraitEditorImage.Direct(Service, cutout.Cutout.Image, cutout.Pending, cutout.Path);
        }
        catch (Exception error) { ShowError("无背景立绘预览失败：" + error.Message); }
        _canvas.Source = _previews.Source = _image;
        _canvas.CutoutSource = _previews.CutoutSource = _cutoutImage;
        _canvas.ResetView(); ShowCurrent();
    }
    private void RefreshSelection()
    {
        if (_workspace is null) return;
        var portraits = _workspace.Catalog.Portraits;
        if (!portraits.Any(p => p.Image.Id == _current)) _current = portraits.FirstOrDefault()?.Image.Id;
        RefreshList();
        if (_current is { } key) Select(key);
        else
        {
            _image?.Dispose(); _image = null; _cutoutImage?.Dispose(); _cutoutImage = null;
            _canvas.Source = _previews.Source = _canvas.CutoutSource = _previews.CutoutSource = null;
            _canvas.Portrait = _previews.Portrait = null; _canvas.Cutout = _previews.Cutout = null;
            _identity.Text = "暂无头像";
            _name.Text = ""; _name.Editable = false; _references.Hide();
            _canvas.QueueRedraw(); _previews.QueueRedraw();
        }
        UpdateHistory();
    }
    private void ShowCurrent()
    {
        if (_workspace is null || _current is null) return;
        var portrait = _workspace.Portrait(_current);
        var cutout = _workspace.Cutout(_current);
        _canvas.Portrait = _previews.Portrait = portrait;
        _canvas.Cutout = _previews.Cutout = cutout;
        _cutoutView.Disabled = cutout is null;
        if (cutout is null && _cutoutView.ButtonPressed) { _cutoutView.SetPressedNoSignal(false); SyncView(PortraitView.Face); }
        _canvas.EditingCutout = _cutoutView.ButtonPressed && cutout is not null;
        if (!_nameDirty)
        {
            _refreshing = true; _name.Text = _workspace.Name(_current); _refreshing = false;
        }
        _name.Editable = _workspace.IsAuthored(_current);
        _identity.Text = cutout is null
            ? $"{portrait.Image.Width}×{portrait.Image.Height} · 未配透明立绘"
            : $"{portrait.Image.Width}×{portrait.Image.Height} · 无背景 {cutout.Image.Width}×{cutout.Image.Height}";
        var references = PortraitUsers(_current);
        _references.Visible = references.Length > 0;
        _references.Text = "使用者：" + UserNames(references);
        _references.TooltipText = string.Join("\n", references.Take(12)) + (references.Length > 12 ? "…" : "");
        UpdateCoordinates(portrait); _canvas.QueueRedraw(); _previews.QueueRedraw(); UpdateHistory();
    }
    private void Restore(bool basis)
    {
        FinishName();
        CancelAnalysis(); _canvas.CancelGesture();
        if (_workspace is null || _current is null) return;
        try { _workspace.Restore(_current, basis); RefreshSelection(); }
        catch (InvalidDataException error) { ShowError(error.Message); }
    }
    private void UpdateHistory()
    {
        _undo.Disabled = _workspace?.CanUndo != true; _redo.Disabled = _workspace?.CanRedo != true;
        var menu = _more.GetPopup();
        bool authored = _current is not null && _workspace?.IsAuthored(_current) == true;
        bool hasCutout = _current is not null && _workspace?.Cutout(_current) is not null;
        menu.SetItemDisabled(menu.GetItemIndex(4), _current is null);
        menu.SetItemDisabled(menu.GetItemIndex(7), _current is null);
        menu.SetItemDisabled(menu.GetItemIndex(8), _current is null || _workspace?.HasCutoutOverride(_current) != true);
        menu.SetItemDisabled(menu.GetItemIndex(9), _current is null);
        menu.SetItemDisabled(menu.GetItemIndex(5), _current is null || authored);
        menu.SetItemDisabled(menu.GetItemIndex(6), _current is null || !authored);
        _cutoutView.Disabled = _current is null || !hasCutout;
        if (_workspace?.HasChanges == true) { _saveFeedbackTimer.Stop(); _save.Text = "保存"; }
    }
    private void FinishName()
    {
        if (!_nameDirty || _workspace is null || _current is null) return;
        _nameDirty = false;
        if (!_workspace.IsAuthored(_current)) return;
        try { _workspace.Rename(_current, _name.Text); }
        catch (InvalidDataException error) { ShowError(error.Message); }
        _refreshing = true; _name.Text = _workspace.Name(_current); _refreshing = false;
        RefreshList(); UpdateHistory();
    }
    private void ShowHelp()
    {
        var help = new AcceptDialog { Title = "取景操作", OkButtonText = "知道了",
            DialogText = "流程：先「更多 → 裁剪当前大图」把有背景立绘截取为 502×800（同源未手工调整的无背景立绘会一起按相同位置裁剪），再用「面部」「单挑」微调，最后用「无背景」调整对白取景。\n蓝框：面部/头像（所有小头像共用）；绿框：单挑面板（4:5）。\n拖动取景框移动位置，拖右下角小方块改大小（或输入X、Y、宽）。\n无背景页签：调整无背景立绘的裁剪位置与缩放（对白/兵法/培养/亲属/势力选择使用）。\n方向键微调，Shift加速；Esc或右键取消拖动。滚轮缩放画布，中键平移。" };
        help.Confirmed += () => help.QueueFree(); help.Canceled += () => help.QueueFree();
        AddChild(help); help.PopupCentered(new(560, 240));
    }
    private Task<bool> Save()
    {
        if (_publishing || _workspace is null || _importCancellation is not null) return Task.FromResult(false);
        FinishName();
        CancelAnalysis(); _canvas.CancelGesture();
        ApplyCoordinates();
        return Publish(async token =>
        {
            var users = _workspace.RemovedKeys.Count == 0 ? null : (await ReadCurrentUsers(token)).Select(p => p.Key).ToHashSet();
            token.ThrowIfCancellationRequested();
            _workspace.Save(users);
            Service.UpdatePortraitCatalog(_workspace.Catalog);
            RefreshList(); UpdateHistory(); _save.Text = "已保存"; _saveFeedbackTimer.Start();
        }, "保存失败，草稿已保留");
    }

    private async Task<bool> Publish(Func<CancellationToken, Task> action, string errorTitle)
    {
        if (_publishing) return false;
        var token = _lifetime.Token;
        var previousMode = ProcessMode;
        _publishing = true;
        ProcessMode = ProcessModeEnum.Disabled;
        try
        {
            await action(token);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) ShowError(errorTitle + "：" + error.Message);
            return false;
        }
        finally
        {
            _publishing = false;
            if (!token.IsCancellationRequested) ProcessMode = previousMode;
        }
    }
    private void FramingHint(string text)
    {
        _framingHint.Text = text;
        _framingHint.TooltipText = text;
    }
    private void ShowError(string text)
    {
        _errorDialog.DialogText = text;
        _errorDialog.PopupCentered(new(540, 180));
    }
    private void RequestClose()
    {
        if (_publishing || _cropDialog is not null) return;
        if (_importCancellation is not null) { _importCancellation.Cancel(); return; }
        FinishName();
        CancelAnalysis(); _canvas.CancelGesture(); ApplyCoordinates();
        if (_workspace?.HasChanges != true) { Closed(); return; }
        var dialog = new ConfirmationDialog { Title = "未保存的头像", DialogText = "是否保存头像修改？",
            OkButtonText = "保存并关闭", CancelButtonText = "继续编辑" };
        dialog.AddButton("放弃并关闭", false, "discard");
        dialog.Confirmed += async () => { dialog.QueueFree(); if (await Save()) Closed(); };
        dialog.CustomAction += action => { if (action == "discard") { dialog.QueueFree(); Closed(); } };
        dialog.Canceled += () => dialog.QueueFree(); AddChild(dialog); dialog.PopupCentered(new(530, 180));
    }
    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (_publishing || _importCancellation is not null || _cropDialog is not null || input is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.CtrlPressed && key.Keycode == Key.S) { _ = Save(); GetViewport().SetInputAsHandled(); }
        else if (key.Keycode == Key.Escape) { RequestClose(); GetViewport().SetInputAsHandled(); }
    }
    public override void _ExitTree()
    {
        GetWindow().CloseRequested -= RequestClose; GetTree().AutoAcceptQuit = _previousAutoQuit;
        CancelAnalysis(); _lifetime.Cancel(); _lifetime.Dispose(); _image?.Dispose(); _cutoutImage?.Dispose(); _detector.Dispose(); _workspace?.Dispose();
    }

    /// <summary>Encodes authored content images as lossy WebP with alpha, matching the shipped package.</summary>
    private static byte[] EncodeWebp(PngImage image)
    {
        using var gd = Image.CreateFromData(image.Width, image.Height, false,
            image.Channels switch { 1 => Image.Format.L8, 3 => Image.Format.Rgb8, _ => Image.Format.Rgba8 }, image.Pixels);
        byte[] bytes = gd.SaveWebpToBuffer(lossy: true, quality: 0.9f);
        return bytes.Length > 0 ? bytes : throw new InvalidDataException("WebP 编码失败，未保存立绘。");
    }
}
