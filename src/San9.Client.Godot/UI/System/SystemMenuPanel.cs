using Godot;
using San9.Client.Godot.Persistence;
using San9.Application;
using San9.Application.Persistence;
using San9.Content.Text;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>Strategy overlay owner; opening and closing releases its page and texture leases together.</summary>
public partial class SystemMenuPanel : ModalView, IModalInputRouter
{
    public Control MenuAnchor { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public SlotSaveStore Store { get; init; } = null!;
    public GameSession Session { get; init; } = null!;
    public string OfficerTraitsPath { get; init; } = "";
    public MapWorld World { get; init; } = null!;
    public San9.Content.Interface.InterfaceSkin Skin { get; init; } = null!;
    public San9.Content.Interface.CommandPresentation Presentation { get; init; } = San9.Content.Interface.CommandPresentation.Empty;
    public IReadOnlyDictionary<string, string> ExitMessages { get; init; } = null!;
    public Func<string, SaveSlotSummary> CreateSummary { get; init; } = null!;
    public Action<GameSession> ActivateSession { get; init; } = null!;
    public Func<Task> ReturnToOpening { get; init; } = null!;
    public Func<SlotSaveDocument, Task> LoadGame { get; init; } = null!;
    public Action ControlDelegated { get; init; } = null!;
    /// <summary>请求自动推进在本旬结算后停在战略画面（全托管观察者打开功能菜单时用）。</summary>
    public Action StopAutomaticRun { get; init; } = () => { };
    public Func<Settings.UserSettings> ReadSettings { get; init; } = null!;
    public Action<Settings.UserSettings> ApplySettings { get; init; } = null!;
    public Func<bool> ReadFormationAppearance { get; init; } = () => false;
    public Action<Settings.CompanionConfiguration> ApplyCompanionSettings { get; init; } = null!;
    public SaveLoadBrowser Browser { get; } = new();
    public Settings.UiPreferencesSession Preferences { get; init; } = new();
    private TextureScope? _textures;
    private Control? _page;
    private Control? _pageRoot;
    public InformationMenuButton? HoverMenuButton => (_page as FunctionsMenuView)?.HoverButton;
    private Control? _busyOverlay;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _busy;

    public override void _Ready()
    {
        Name = "SystemMenuPanel"; SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop; Hide();
    }
    public void OpenMenu()
    {
        if (_busy) return;
        Browser.Close();
        ReplacePage(null);
        // 全托管观察者：打开功能菜单时请求自动推进在本旬结束停在战略画面，以便收回控制权。
        if (Session.View.PlayerForceId is null) StopAutomaticRun();
        _textures ??= Service.CreateScope();
        _textures.RequestPrefixes("information-menu-", "save-load-", "message-");
        Show();
        ReplacePage(new FunctionsMenuView { AnchorControl = MenuAnchor, Textures = _textures, Texts = Texts, Open = Open,
            OpenEnvironment = OpenEnvironment, OpenPkSettings = OpenPkSettings, OpenExit = OpenExit, Closed = Close,
            OpenCompanionSettings = OpenCompanionSettings, OpenPlayerForces = OpenPlayerForces,
            OpenSearchEvents = OpenSearchEvents,
            CanConfigureCompanion = () => Session.CanEditWorld,
            ReturnToOpening = RequestReturnToOpening,
            OpenEditor = OpenEditor, CanEdit = kind => Session.CanEditWorld && WorldEditing.Candidates(Session.Snapshot, kind).Count > 0 });
    }

    private void OpenSearchEvents()
    {
        if (_busy) return;
        if (Session.View.PlayerForceId is null) StopAutomaticRun();
        _textures!.RequestPrefixes("save-load-", "message-");
        ReplacePage(new SearchEventsView
        {
            Session = Session, Texts = Texts, Presentation = Presentation, Closed = Close
        });
    }

    private void OpenPlayerForces()
    {
        if (_busy) return;
        if (Session.View.PlayerForceId is null) StopAutomaticRun();
        _textures!.RequestPrefixes("save-load-", "message-");
        ReplacePage(new PlayerForcesView
        {
            Session = Session, Texts = Texts, Closed = Close, Submit = SubmitPlayerForces
        });
    }

    private string? SubmitPlayerForces(System.Collections.Immutable.ImmutableArray<int> forceIds)
    {
        if (_busy) return "正在处理，请稍候。";
        var result = Session.Apply(Session.Request(new SelectPlayerForcesOperation(forceIds)));
        if (result.Disposition != SessionDisposition.Accepted)
            return $"切换失败：{result.Rejection}";
        _busy = true;
        var token = _lifetime.Token;
        Callable.From(() => { if (!token.IsCancellationRequested) ControlDelegated(); }).CallDeferred();
        return null;
    }
    private void OpenEditor(WorldEditorKind kind)
    {
        _textures!.RequestPrefixes("save-load-", "dialog-", "deployment-number-", "environment-", "editor-",
            "information-", "catalog-", "detail-", "roster-", "scroll-", "message-", "text-icon-", "overview-");
        ReplacePage(new WorldEditorView { Textures = _textures, Preferences = Preferences, Service = Service, Skin = Skin, Texts = Texts, Draft = new WorldEditorDraft(Session, kind, Texts),
            MapPreview = (id, readView) => World.CreateInformationPreview(id, Texts, readView: readView),
            Apply = edit => Session.Apply(Session.Request(edit)), Closed = Close });
    }
    private void OpenEnvironment()
    {
        _textures!.RequestPrefixes("environment-", "save-load-", "dialog-");
        ReplacePage(new EnvironmentSettingsView { Textures = _textures, Initial = ReadSettings(), Apply = ApplySettings, Closed = Close });
    }
    private void OpenPkSettings()
    {
        _textures!.RequestPrefixes("environment-", "save-load-", "dialog-");
        var seats = Session.Snapshot.Simulation.Controls.ToDictionary(control => control.ForceId);
        var forces = Session.View.Forces.ToDictionary(force => force.Id);
        ReplacePage(new KinshipPkSettingsView
        {
            Textures = _textures, Initial = Session.Snapshot.Simulation,
            InitialSettings = ReadSettings(), ApplySettings = ApplySettings,
            ApplyWorld = settings => Session.Apply(Session.Request(settings)),
            AiForces = Session.Snapshot.Forces
                .Where(force => !force.IsDormant && !force.IsEliminated && !force.IsBarbarian && seats.ContainsKey(force.Id))
                .OrderBy(force => force.Id)
                .Select(force => (force.Id, Texts.Resolve(forces[force.Id].NameKey), seats[force.Id].AiKind))
                .ToArray(),
            ApplyAiKind = operation => Session.Apply(Session.Request(operation)),
            Closed = Close
        });
    }
    public void OpenCompanionSettings()
    {
        if (_busy || !Session.CanEditWorld) return;
        Browser.Close();
        Show();
        ReplacePage(new CompanionSettingsView { Initial = new(Session.Companion, ReadFormationAppearance()),
            OfficerChoices = Session.View.OfficerIdentities().Select(officer => (officer.Id, Texts.Resolve(officer.NameKey))).ToArray(),
            OfficerTraitsPath = OfficerTraitsPath,
            TacticChoices = CompanionTacticCatalog.For(Session.View),
            ProficiencyCapDefault = Session.OfficerGrowth.TacticProficiencyCap,
            PromotionSession = Session,
            SaveAndApply = ApplyCompanionSettings, Closed = Close });
    }
    public async void Open(SaveLoadMode mode)
    {
        if (_busy) return;
        _textures ??= Service.CreateScope();
        _textures.RequestPrefixes("save-load-", "message-");
        Show();
        var token = _lifetime.Token;
        _busy = true;
        try
        {
            var (catalog, autoSave) = await Task.Run(() => (Store.ReadCatalog(Browser.SlotCount), Store.ReadAutoSaveCatalog()), token);
            if (token.IsCancellationRequested) return;
            Browser.SetEntries(catalog);
            Browser.SetAutoSaves(autoSave);
            Browser.Open(mode, Preferences.Current.SaveLoadPage);
            ReplacePage(new SaveLoadView { State = Browser, Preferences = Preferences, Textures = _textures!, Service = Service, Closed = Close, Requested = Request });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SaveException error) { SessionLog.Current?.Write($"slot failed {error}"); if (!token.IsCancellationRequested) ShowLoadFailure(SaveFailureMessages.Describe(error)); }
        finally { if (!token.IsCancellationRequested) HideBusy(); }
    }
    public void Close()
    {
        if (_busy) return;
        Browser.Close(); Hide(); ReplacePage(null);
        _textures?.Dispose(); _textures = null;
    }
    private void Request(SaveSlotRequest request)
    {
        if (request.Mode == SaveLoadMode.Save) Save(request);
        else ConfirmLoad(() => Load(async token =>
        {
            var document = await Task.Run(() => request.AutoSaveSlot is { } slot
                ? Store.ReadAutoSaveDocument(slot) : Store.ReadDocument(request.Slot), token);
            token.ThrowIfCancellationRequested();
            await LoadGame(document);
        }));
    }
    public void RequestLoad(Func<CancellationToken, Task> activate) => ConfirmLoad(() => Load(activate));
    private void ConfirmLoad(Action load)
    {
        if (_busy) return;
        Browser.Close();
        ReplacePage(null);
        _textures ??= Service.CreateScope();
        _textures.RequestPrefixes("dialog-");
        Show();
        if (!Session.HasUnsavedChanges) { load(); return; }
        var dialog = MapDialog();
        dialog.SetMessage("不储存现在的资料，\n而读取其他的进度。\n您确定吗？");
        dialog.Confirmed += load;
        dialog.Dismissed += Close;
        dialog.FocusDefaultButton();
    }
    private GameDialog MapDialog()
    {
        var dialog = new GameDialog { Textures = _textures! };
        dialog.Closed += Close;
        ReplacePage(dialog);
        return dialog;
    }
    public void ShowLoadFailure(string message) => ShowLoadNotice($"载入失败：\n{message}");
    public void ShowLoadWarning(string message) => ShowLoadNotice($"载入警告：\n{message}");
    private void ShowLoadNotice(string message)
    {
        HideBusy();
        _textures ??= Service.CreateScope();
        _textures.RequestPrefixes("dialog-");
        Show();
        var notice = MapDialog();
        notice.SetNotice(message);
        notice.FocusDefaultButton();
    }
    private async void Load(Func<CancellationToken, Task> activate)
    {
        if (_busy) return;
        var token = _lifetime.Token;
        _busy = true;
        ReplacePage(null);
        bool activating = false;
        try
        {
            await activate(token);
            activating = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SaveException error)
        {
            SessionLog.Current?.Write($"load failed {error}");
            if (!token.IsCancellationRequested) ShowLoadFailure(SaveFailureMessages.Describe(error));
            GD.PushWarning(error.ToString());
        }
        catch (Exception error)
        {
            SessionLog.Current?.Write($"load failed {error}");
            if (!token.IsCancellationRequested) ShowLoadFailure(error.Message);
            GD.PushWarning(error.ToString());
        }
        finally { if (!token.IsCancellationRequested && !activating) _busy = false; }
    }
    private async void Save(SaveSlotRequest request)
    {
        if (_busy) return;
        var token = _lifetime.Token;
        bool saved = false;
        ShowBusy("正在储存…");
        try
        {
            var document = SlotSaveStore.Capture(Session, CreateSummary(request.Note));
            long sequence = document.Save.Session.NextOperationSequence;
            await Store.WriteAsync(request.Slot, document);
            if (token.IsCancellationRequested) return;
            Session.MarkSaved(sequence);
            saved = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SaveException error)
        {
            SessionLog.Current?.Write($"save failed {error}");
            if (!token.IsCancellationRequested)
                ((SaveLoadView)_page!).ShowNotice($"储存失败：\n{SaveFailureMessages.Describe(error)}");
            GD.PushWarning(error.ToString());
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                HideBusy();
                if (saved) Close();
            }
        }
    }
    private void ShowBusy(string message)
    {
        _busy = true;
        var label = new Label { Text = message, Position = new(212, 350), Size = new(600, 64),
            HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", 24);
        label.AddThemeConstantOverride("outline_size", 4);
        _busyOverlay = OverlayPage.Create(label, new(0, 0, 0, .25f));
        AddChild(_busyOverlay);
    }
    private void HideBusy()
    {
        _busy = false;
        if (_busyOverlay is not null) { RemoveChild(_busyOverlay); _busyOverlay.QueueFree(); _busyOverlay = null; }
    }
    private void ReplacePage(Control? page)
    {
        if (_pageRoot is not null) { RemoveChild(_pageRoot); _pageRoot.QueueFree(); }
        _page = page;
        _pageRoot = page switch
        {
            null => null,
            FunctionsMenuView => page,
            CompanionSettingsView => page,
            _ => OverlayPage.Create(page, page is SaveLoadView ? Colors.Black : Colors.Transparent)
        };
        if (_pageRoot is not null) AddChild(_pageRoot);
        if (page is GameDialog) page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }
    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree()) return;
        if (_busy) { GetViewport().SetInputAsHandled(); return; }
        if (_page is WorldEditorView or CompanionSettingsView) return;
        if (_page is SettingsView settingsPage && input is InputEventMouseButton { ButtonIndex: MouseButton.Right } right)
        {
            GetViewport().SetInputAsHandled();
            if (right.Pressed) settingsPage.Back();
            return;
        }
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Right })
        {
            GetViewport().SetInputAsHandled();
            if (_page is SaveLoadView view) view.Back();
            else if (_page is SettingsView settings) settings.Back();
            else Close();
        }
    }
    public override void _GuiInput(InputEvent input) => AcceptEvent();
    public override void _ExitTree() { _lifetime.Cancel(); _lifetime.Dispose(); _textures?.Dispose(); }
}
