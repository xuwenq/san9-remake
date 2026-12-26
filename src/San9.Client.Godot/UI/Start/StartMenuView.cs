using Godot;
using San9.Application.Authoring;
using San9.Content.Authoring;
using San9.Application.Presentation;
using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>Owns opening drafts and delegates confirmed game creation to the host.</summary>
public partial class StartMenuView : FixedPage, IModalInputRouter
{
    protected override Color PageBackground => Colors.Black;
    public StartMenuPresentation Definition { get; init; } = null!;
    public ScenarioSelectionPresentation SelectionDefinition { get; set; } = null!;
    public Func<string, CancellationToken, Task<NewGameDraft>> LoadScenario { get; init; } = null!;
    public Persistence.ClientDataPaths DataPaths { get; init; } = null!;
    public Func<string, int[], San9.Core.Domain.NewGameSettings, int, NewGameSetup, Task> BeginGame { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public Settings.UiPreferencesSession Preferences { get; init; } = new();
    public string ContentRoot { get; init; } = "";
    private SharedDataEditor? _sharedDataEditor;
    private PortraitEditor? _portraitEditor;
    private ScenarioEditor? _scenarioEditor;
    private MapEditor? _mapEditor;
    private FontSettingsView? _fontSettings;
    private TextureScope _textures = null!;
    private StartMenuArtwork _artwork = null!;
    private Label _hint = null!;
    private Control _controls = null!;
    private ScenarioSelectionView? _selection;
    private ForceSelectionView? _forces;
    private OpeningSettingsView? _settings;
    private GameDialog? _quit;
    private TextureScope _dialogTextures = null!;
    private Control? _returnPage, _returnFocus;
    private readonly GameTextPresenter _text = new();
    public bool IsReady => _textures.IsReady;
    public Exception? ResourceError => _textures.Error;
    public void FocusDefault() => _controls.GetNode<StartMenuButton>("new-game").GrabFocus();

    public override void _Ready()
    {
        ModalStack.Attach(this);
        MouseFilter = MouseFilterEnum.Stop;
        _textures = Service.CreateScope(Service.LibraryAssets);
        _textures.Request(Definition.Assets);
        _dialogTextures = Service.CreateScope(Service.Roles);
        _dialogTextures.RequestPrefixes("dialog-");
        _artwork = new StartMenuArtwork { Definition = Definition, Textures = _textures, Size = Size,
            MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_artwork);
        _controls = new Control { Name = "OpeningControls", Size = Size, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_controls);
        _hint = new Label { Position = new(0, 736), Size = new(1024, 24), Text = Definition.Prompt,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        _controls.AddChild(_hint);
        _text.Apply(_hint, GameTextStyles.For(GameTextRole.Message));
        StartMenuButton? first = null;
        foreach (var entry in Definition.Entries)
        {
            var button = AddButton(entry.Button, entry.Label);
            button.Name = entry.Id;
            if (entry.Id == "new-game") button.Pressed += OpenScenarioSelection;
            if (entry.Id == "load-game") button.Pressed += OpenLoad;
            if (entry.Id == "create-officer") button.Pressed += OpenOfficerEditor;
            if (entry.Id == "exit") button.Pressed += RequestQuit;
            button.MouseEntered += () => Select(entry);
            button.FocusEntered += () => Select(entry);
            button.MouseExited += RestorePrompt;
            first ??= button;
        }
        AddButton(Definition.Help, "").MouseEntered += RestorePrompt;
        var close = AddButton(Definition.Close, "");
        close.Name = "Close"; close.MouseEntered += RestorePrompt; close.Pressed += RequestQuit;
        AddEditorButton("OpenSharedDataEditor", "编辑游戏资料", "game-data-editor.svg", new(32, 560), OpenSharedDataEditor);
        AddEditorButton("OpenPortraitEditor", "编辑头像", "portrait-editor.svg", new(120, 560), OpenPortraitEditor);
        AddEditorButton("OpenScenarioEditor", "编辑剧本", "scenario-editor.svg", new(208, 560), OpenScenarioEditor);
        AddEditorButton("OpenMapEditor", "编辑地图", "map-editor.svg", new(296, 560), OpenMapEditor);
        AddEditorButton("OpenFontSettings", "字体设置", "font-settings.svg", new(384, 560), OpenFontSettings);
        first?.GrabFocus();
        RestorePrompt();
    }
    private void OpenFontSettings()
    {
        if (_fontSettings is not null) return;
        _controls.Hide();
        _fontSettings = new FontSettingsView { Name = "FontSettings", Preferences = Preferences, Closed = () =>
        {
            _fontSettings!.QueueFree(); _fontSettings = null; _controls.Show();
            _controls.GetNode<Button>("OpenFontSettings").GrabFocus();
        } };
        AddChild(_fontSettings);
    }

    private void AddEditorButton(string name, string title, string icon, Vector2 position, Action open)
    {
        var button = new Button
        {
            Name = name, AccessibilityName = title,
            Icon = GD.Load<Texture2D>("res://assets/icons/" + icon),
            IconAlignment = HorizontalAlignment.Center, ExpandIcon = true,
            Position = position, Size = new(80, 80),
            TextureFilter = TextureFilterEnum.LinearWithMipmaps
        };
        button.AddThemeConstantOverride("icon_max_width", 64);
        var style = new StyleBoxEmpty
        { ContentMarginLeft = 8, ContentMarginRight = 8, ContentMarginTop = 8, ContentMarginBottom = 8 };
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled", "focus" })
            button.AddThemeStyleboxOverride(state, style);
        button.AddThemeColorOverride("icon_normal_color", new(0.85f, 0.85f, 0.85f));
        button.AddThemeColorOverride("icon_hover_color", Colors.White);
        button.AddThemeColorOverride("icon_focus_color", Colors.White);
        button.AddThemeColorOverride("icon_pressed_color", new(0.65f, 0.65f, 0.65f));
        button.AddThemeColorOverride("icon_hover_pressed_color", new(0.65f, 0.65f, 0.65f));
        void ShowHint() => _hint.Text = title;
        button.MouseEntered += ShowHint;
        button.FocusEntered += ShowHint;
        button.MouseExited += RestorePrompt;
        button.FocusExited += RestorePrompt;
        button.Pressed += open; _controls.AddChild(button);
    }
    private StartMenuButton AddButton(StartMenuSprite sprite, string title)
    {
        var image = Service.LibraryAssets[sprite.Asset];
        var button = new StartMenuButton { Textures = _textures, Sprite = sprite, Title = title,
            Position = new(sprite.X, sprite.Y), Size = new(image.Width / sprite.Columns, image.Height) };
        _controls.AddChild(button);
        return button;
    }
    private void OpenOfficerEditor() => OpenSharedDataEditor(true);
    private void OpenSharedDataEditor() => OpenSharedDataEditor(false);
    private void OpenSharedDataEditor(bool officers)
    {
        if (_sharedDataEditor is not null) return;
        _controls.Hide();
        _sharedDataEditor = new SharedDataEditor { DataPaths = DataPaths, Preferences = Preferences, OpenOfficers = officers, Name = "SharedDataEditor", ContentRoot = ContentRoot, Service = Service, Closed = () =>
        {
            _sharedDataEditor!.QueueFree(); _sharedDataEditor = null; _controls.Show();
            if (officers) _controls.GetNode<StartMenuButton>("create-officer").GrabFocus();
            else _controls.GetNode<Button>("OpenSharedDataEditor").GrabFocus();
        } };
        AddChild(_sharedDataEditor);
    }
    private void OpenPortraitEditor()
    {
        if (_portraitEditor is not null) return;
        _controls.Hide();
        _portraitEditor = new PortraitEditor { Name = "PortraitEditor", Preferences = Preferences,
            PackRoot = DataPaths.PortraitPack, Player = DataPaths.ForContent(ContentRoot),
            Service = Service, Closed = () =>
            {
                _portraitEditor!.QueueFree(); _portraitEditor = null; _controls.Show();
                _controls.GetNode<Button>("OpenPortraitEditor").GrabFocus();
            } };
        AddChild(_portraitEditor);
    }
    private void OpenScenarioEditor()
    {
        if (_scenarioEditor is not null) return;
        _controls.Hide();
        _scenarioEditor = new ScenarioEditor { Player = DataPaths.ForContent(ContentRoot), Name = "ScenarioEditor",
            Geography = SelectionDefinition.Map, MapService = Service,
            CategoryLabels = SelectionDefinition.Categories.ToDictionary(c => c.Id, c => c.Label), Published = entries =>
        {
            SelectionDefinition = SelectionDefinition with { Entries = entries };
            _selection?.QueueFree(); _selection = null;
        }, Closed = () =>
        {
            _scenarioEditor!.QueueFree(); _scenarioEditor = null; _controls.Show();
            _controls.GetNode<Button>("OpenScenarioEditor").GrabFocus();
        } };
        AddChild(_scenarioEditor);
    }
    private void OpenMapEditor()
    {
        if (_mapEditor is not null) return;
        _controls.Hide();
        _mapEditor = new MapEditor { Player = DataPaths.ForContent(ContentRoot), Name = "MapEditor", Closed = () =>
        {
            _mapEditor!.QueueFree(); _mapEditor = null; _controls.Show();
            _selection?.QueueFree(); _selection = null;
            _controls.GetNode<Button>("OpenMapEditor").GrabFocus();
        } };
        AddChild(_mapEditor);
    }
    private void OpenScenarioSelection()
    {
        if (_selection is null)
        {
            _selection = new ScenarioSelectionView { Name = "ScenarioSelection", Definition = SelectionDefinition,
                Service = Service, Help = Definition.Help, Close = Definition.Close, Closed = ReturnToMenu, QuitRequested = RequestQuit, Selected = OpenForces };
            AddChild(_selection);
        }
        _controls.Hide(); _artwork.MenuVisible = false; _selection.Show(); _selection.FocusSelected();
    }
    private void OpenForces(ScenarioPreviewEntry entry)
    {
        if (_forces is not null) return;
        _selection!.Hide();
        _forces = new ForceSelectionView { DataPaths = DataPaths, Name = "ForceSelection", Preferences = Preferences, ContentRoot = ContentRoot, Definition = SelectionDefinition, Entry = entry,
            LoadScenario = cancellation => LoadScenario(entry.Id, cancellation),
            Service = Service, Help = Definition.Help, Close = Definition.Close, QuitRequested = RequestQuit,
            Confirmed = OpenSettings, Closed = () =>
            {
                _settings?.QueueFree(); _settings = null;
                _forces!.QueueFree(); _forces = null; _selection.Show(); _selection.FocusSelected();
            } };
        AddChild(_forces);
    }
    private void OpenSettings()
    {
        if (_settings is null)
        {
            _settings = new OpeningSettingsView { Name = "OpeningSettings", Definition = SelectionDefinition,
                Service = Service, Help = Definition.Help, Close = Definition.Close, QuitRequested = RequestQuit,
                Confirmed = (settings, damage) => BeginGame(_forces!.Entry.Id, _forces.Selected.Order().ToArray(), settings, damage, _forces.Setup),
                Closed = () =>
                {
                    _settings!.Hide(); _forces!.Show(); _forces.GetNode<StartMenuButton>("Confirm").GrabFocus();
                } };
            AddChild(_settings);
        }
        _forces!.Hide(); _settings.Show(); _settings.FocusDefault();
    }
    private void ReturnToMenu()
    {
        _selection!.Hide(); _artwork.MenuVisible = true; _controls.Show();
        _controls.GetNode<StartMenuButton>("new-game").GrabFocus(); RestorePrompt();
    }
    private void RequestQuit()
    {
        if (_quit is not null) return;
        _returnFocus = GetViewport().GuiGetFocusOwner();
        _returnPage = _settings is { Visible: true } ? _settings : _forces is { Visible: true } ? _forces : _selection is { Visible: true } ? _selection : _controls;
        _returnPage.Hide();
        _artwork.MenuVisible = true; _artwork.IllustrationVisible = false;
        _quit = new GameDialog { Name = "QuitConfirmation", Textures = _dialogTextures, Size = Size, PreferredWidth = 288 };
        _quit.SetRichMessage(Definition.QuitPrompt);
        _quit.Confirmed += () => GetTree().Quit();
        _quit.Dismissed += CancelQuit;
        AddChild(_quit); _quit.FocusDefaultButton();
    }
    private void CancelQuit()
    {
        if (_quit is null) return;
        RemoveChild(_quit); _quit.QueueFree(); _quit = null;
        _artwork.IllustrationVisible = true;
        _artwork.MenuVisible = _returnPage == _controls;
        _returnPage!.Show();
        if (IsInstanceValid(_returnFocus)) _returnFocus!.GrabFocus();
        _returnPage = null; _returnFocus = null;
    }
    public override void _Input(InputEvent input)
    {
        if (_loading) { GetViewport().SetInputAsHandled(); return; }
        if (_loadView is not null && (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right }))
        { GetViewport().SetInputAsHandled(); _loadView.Back(); return; }
        if (_quit is null || !(input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right })) return;
        GetViewport().SetInputAsHandled(); CancelQuit();
    }
    public override void _UnhandledInput(InputEvent input)
    {
        if (_quit is not null || !_controls.Visible) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); RequestQuit(); }
    }
    private void Select(StartMenuEntry entry)
    {
        _artwork.Select(entry);
        _hint.Text = entry.Hint;
    }
    private void RestorePrompt() => _hint.Text = Definition.Prompt;
    public override void _ExitTree()
    {
        _lifetime.Cancel(); _lifetime.Dispose();
        _textures.Dispose(); _dialogTextures.Dispose(); _loadTextures?.Dispose(); _text.Dispose();
    }
}
