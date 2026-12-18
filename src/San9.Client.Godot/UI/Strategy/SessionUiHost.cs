using System.Collections.Immutable;
using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Client.Godot.Diagnostics;
using San9.Client.Godot.Persistence;
using San9.Client.Godot.Settings;
using San9.Content.Packages;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Rendering;

namespace San9.Client.Godot;

public enum SessionReplacementKind { Startup, Load, ControlChange }

/// <summary>Owns session UI replacement while retaining its last complete presentation.</summary>
public partial class SessionUiHost : Node
{
    public MapWorld World { get; init; } = null!;
    public TextureService Textures { get; init; } = null!;
    public ClientContentPackage Content { get; init; } = null!;
    public ScenarioInitialState Definition { get; init; } = null!;
    public ClientDataPaths DataPaths { get; init; } = null!;
    public UiPreferencesSession Preferences { get; init; } = new();
    public Func<UserSettings> ReadSettings { get; init; } = null!;
    public Action<UserSettings> ApplySettings { get; init; } = null!;
    public SlotSaveStore SaveStore { get; init; } = null!;
    public SceneMusicPlayer Music { get; init; } = null!;
    public GameSession InitialSession { get; init; } = null!;
    public SessionReplacementKind InitialSessionKind { get; init; } = SessionReplacementKind.Startup;
    public Func<Task> ReturnToOpening { get; init; } = null!;
    public Func<SlotSaveDocument, Task> LoadGame { get; init; } = null!;
    public GameSession Session => _session ?? InitialSession;
    public StrategySelection Selection { get; private set; } = null!;
    public MapMessageLog RecordsLog { get; private set; } = null!;
    public StrategyHud Hud { get; private set; } = null!;
    public bool IsSwitching => _pending is not null;
    public bool CanSave => !IsSwitching && Hud.CanQuickSave;
    public bool IsBlocked => IsSwitching || Hud.SystemMenu?.IsVisibleInTree() == true;
    private GameSession? _session;
    private Action? _refreshOfficerAssets;
    private Node? _sessionUi;
    private GameSession? _pending;
    private SessionReplacementKind _pendingKind;
    private CompanionSettingsStore _companionStore = null!;
    private OfficerTraitStore _officerTraitStore = null!;
    private CompanionConfiguration _companionSettings = CompanionConfiguration.Default;
#if !SAN9_EXPORT_IMPORTER
    private DebugPanel? _debugPanel;
#endif
    private bool _bound;
    private AutoSaveQueue _autoSaves = null!;
    private readonly CancellationTokenSource _lifetime = new();
    private Label _autoSaveNotice = null!;
    private double _noticeRemaining;

    public override void _Ready()
    {
        _autoSaves = new(SaveStore);
        _autoSaveNotice = new Label { Position = new(16, 112), ZIndex = 1000,
            MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _autoSaveNotice.AddThemeConstantOverride("outline_size", 6);
        _autoSaveNotice.AddThemeColorOverride("font_outline_color", Colors.Black);
        AddChild(_autoSaveNotice);
        _companionStore = new(DataPaths.CompanionSettings);
        _officerTraitStore = new(DataPaths.OfficerTraits);
        LoadCompanionSettings();
        Music.SetEnabled(ReadSettings().MusicEnabled);
        World.SetEdgeScrollMode(Preferences.Current.EdgeScrollMode);
        World.ConfigureMapDrag(ReadSettings().MapDrag);
        World.EdgeScrollModeChanged += RememberEdgeScrollMode;
        Activate(InitialSession, InitialSessionKind);
    }
    private void RememberEdgeScrollMode(EdgeScrollMode mode)
        => Preferences.Update(p => p with { EdgeScrollMode = mode });

    public void Activate(GameSession next, SessionReplacementKind kind)
    {
        if (IsSwitching) return;
        next.ConfigureCompanion(_companionSettings.Rules with
            { SuppressSearchChoiceEvents = ReadSettings().SuppressSearchChoiceEvents });
        ConfigureTraineeNames(next);
        next.EnableXunStartCheckpoints();
        _pending = next;
        _pendingKind = kind;
        if (_sessionUi is not null) _sessionUi.ProcessMode = ProcessModeEnum.Disabled;
        _bound = false;
        BindPendingScene();
    }

    /// <summary>
    /// Promotion names are display data owned by the text catalog, so the host has to hand the pool to the session;
    /// without it the four creation triggers stay deliberately inert rather than inventing names. Every replacement
    /// path — startup, load, new game and control hand-over — reaches the session through here.
    /// </summary>
    private void ConfigureTraineeNames(GameSession session)
    {
        if (session.Snapshot.Simulation.Boundary != San9.Core.Simulation.SimulationBoundary.Stable)
        {
            GD.PushWarning("会话未在稳定边界，小兵提拔的姓名池暂未注入。");
            return;
        }
        session.ConfigureTraineeNames(Content.Text);
    }

    private void LoadCompanionSettings()
    {
        ImmutableDictionary<string, OfficerTraitDefinition> traits;
        try { traits = _officerTraitStore.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or
            System.Text.DecoderFallbackException or InvalidDataException or ArgumentException)
        {
            traits = ImmutableDictionary<string, OfficerTraitDefinition>.Empty;
            GD.PushWarning($"特性定义读取失败，已忽略特性：{error.Message}");
        }
        try { _companionSettings = _companionStore.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or
            System.Text.DecoderFallbackException or InvalidDataException)
        {
            _companionSettings = CompanionConfiguration.Default;
            GD.PushWarning($"优化伴侣配置读取失败，已使用默认值：{error.Message}");
        }
        _companionSettings = _companionSettings with
            { Rules = _companionSettings.Rules with { OfficerTraits = traits } };
    }

    private void BindPendingScene()
    {
        try
        {
            World.BindSession(_pending!);
            World.ConfigureFormationAppearance(_companionSettings.FormationAppearanceEnabled);
            _bound = true;
        }
        catch (Exception error)
        {
            SessionLog.Current?.Write($"bind failed {error}");
            RestoreSession(error.Message);
            return;
        }
        // Initial UI subscribes to map readiness; replacements keep the complete old HUD until ready.
        if (_sessionUi is null || World.IsVisibleReady) CompleteSwitch();
    }

    private static void LogOperation(string message) => SessionLog.Current?.Write(message);

    private string DiagnosticState() =>
        $"day={Session.Snapshot.Clock.DayNumber} seq={Session.NextOperationSequence} screen={Hud.Turn.Screen} " +
        $"paused={Hud.Turn.Paused} computing={Hud.Turn.IsComputing} modal={Hud.OverlayHost.HasModal} " +
        $"mapReady={World.IsVisibleReady} canEdit={Session.CanEditWorld} " +
        $"postErrors={Session.PostCommitFailures.Count} {SessionLog.Describe(Session.Snapshot.Simulation)}";

    internal string ExportDiagnostics()
    {
        try
        {
            if (SessionLog.Current is not { } log) return "日志未初始化";
            return "最近诊断已导出：" + log.Export(DiagnosticState());
        }
        catch (Exception e) { return "诊断导出失败：" + e.Message; }
    }

#if SAN9_EXPORT_IMPORTER
    public override void _Input(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.F3 } || IsSwitching || Hud is null) return;
        GetViewport().SetInputAsHandled();
        _autoSaveNotice.Text = ExportDiagnostics();
        _autoSaveNotice.Show();
        _noticeRemaining = 8;
    }
#endif

    private (TurnScreen Screen, long Sequence, long Publication)? _lastProgress;
    private double _unchangedSeconds;
    public override void _Process(double delta)
    {
        if (!IsSwitching && Hud?.Turn is { } turn && SessionLog.Current is { } log)
        {
            var progress = (turn.Screen, Session.NextOperationSequence, turn.Publication);
            if (_lastProgress != progress || turn.IsStrategy || turn.Paused) _unchangedSeconds = 0;
            else if ((_unchangedSeconds += delta) >= 30)
            {
                log.Write("unchanged 30s " + DiagnosticState());
                _unchangedSeconds = 0;
            }
            _lastProgress = progress;
        }
        if (_noticeRemaining > 0)
        {
            _noticeRemaining -= delta;
            if (_noticeRemaining <= 0) _autoSaveNotice.Hide();
        }
        if (!IsSwitching) return;
        if (_pending is null || !_bound) return;
        if (World.LoadError is { } error) RestoreSession(error);
        else if (World.IsVisibleReady) CompleteSwitch();
    }

    private void RestoreSession(string error)
    {
        SessionLog.Current?.Write($"switch failed {error}");
        _pending = null;
        _bound = false;
        World.BindSession(Session);
        if (_sessionUi is not null)
        {
            _sessionUi.ProcessMode = ProcessModeEnum.Inherit;
            Hud.SystemMenu.ShowLoadFailure(error);
        }
        GD.PushError($"会话显示切换失败：{error}");
    }

    private void CompleteSwitch()
    {
        UnbindOfficerAssets();
        _sessionUi?.Free();
        _session = _pending!;
        _session.Diagnostic += LogOperation;
        SessionLog.Current?.Write($"activate kind={_pendingKind} scenario={Content.Scenario.ScenarioId} day={Session.Snapshot.Clock.DayNumber} seq={Session.NextOperationSequence}");
        Selection = new(Session);
        RecordsLog = new();
        _sessionUi = new Node { Name = "SessionUi" }; AddChild(_sessionUi);
        var backdropHost = new Node(); _sessionUi.AddChild(backdropHost);
        // 小兵出师会把人写进会话定义，而不是资料集。HUD 的武将列表、出征选人、内政选人都拿这一份文本目录，
        // 所以运行期新增的 created.{id}.name 必须在这里并进来；只给培养页合并会让这些列表抛出 Missing text。
        var installedPortraits = Content.Portraits.Select(portrait => portrait.Image.Id).ToHashSet(StringComparer.Ordinal);
        var display = KinshipPortraits.ForDisplay(Session.Definitions, installedPortraits);
        var texts = display.AddText(Content.Text);
        var portraits = display.AddPortraits(Content.Skin.Roles);
        var skin = Content.Skin with { Roles = portraits };
        Textures.UpdateRoles(portraits);
        _refreshOfficerAssets = () =>
        {
            var current = KinshipPortraits.ForDisplay(Session.Definitions, installedPortraits);
            var updated = current.AddText(Content.Text);
            foreach (var (key, value) in updated.Entries) texts.Entries[key] = value;
            foreach (var (id, profile) in updated.MessagePeople) texts.MessagePeople[id] = profile;
            var roles = current.AddPortraits(Content.Skin.Roles);
            portraits.Clear();
            foreach (var (role, asset) in roles) portraits[role] = asset;
            Textures.UpdateRoles(portraits);
        };
        Session.OfficerDefinitionsChanged += _refreshOfficerAssets;
        var overlayHost = StrategyOverlayHost.Create();
        var media = new SceneMoviePlayer
        {
            ContentRoot = Content.ContentRoot, OverlayHost = overlayHost,
            Music = Music, ReadSettings = ReadSettings
        };
        _sessionUi.AddChild(media);
        Hud = new StrategyHud
        {
            IntroduceNewGame = _pendingKind == SessionReplacementKind.Startup,
            ResumeStrategy = _pendingKind == SessionReplacementKind.ControlChange,
            CommandPresentation = Content.Presentation, ContentRoot = Content.ContentRoot,
            SaveStore = SaveStore,
            DataPaths = DataPaths,
            StrategyReady = SavePendingCheckpoint,
            SaveSummary = note => SaveSlotSummaryFactory.Create(Session, Definition, texts, portraits, note),
            ActivateSession = next => Activate(next, SessionReplacementKind.Load),
            ReturnToOpening = ReturnToOpening, LoadGame = LoadSlot,
            ControlDelegated = () => Activate(Session, SessionReplacementKind.ControlChange),
            StartNewGame = OpenNewGame,
            Music = Music, OverlayHost = overlayHost, SceneMedia = media,
            ReadSettings = ReadSettings,
            Preferences = Preferences,
            ReadFormationAppearance = () => _companionSettings.FormationAppearanceEnabled,
            ApplyCompanionSettings = draft =>
            {
                if (!Session.CanEditWorld) throw new InvalidOperationException("当前阶段不能应用优化伴侣配置。");
                if (World.Day is not null && draft.FormationAppearanceEnabled != _companionSettings.FormationAppearanceEnabled)
                    throw new InvalidOperationException("当前地图演出尚未结束，暂不能切换阵型外观。");
                _companionStore.Save(draft);
                var rules = draft.Rules with { SuppressSearchChoiceEvents = ReadSettings().SuppressSearchChoiceEvents };
                if (Session.Companion != rules) Session.ConfigureCompanion(rules);
                World.ConfigureFormationAppearance(draft.FormationAppearanceEnabled);
                _companionSettings = draft;
            },
            ApplySettings = draft =>
            {
                ApplySettings(draft);
                if (Session.Companion.SuppressSearchChoiceEvents != draft.SuppressSearchChoiceEvents)
                    Session.ConfigureCompanion(Session.Companion with { SuppressSearchChoiceEvents = draft.SuppressSearchChoiceEvents });
                World.ConfigureMapDrag(draft.MapDrag);
                Music.SetEnabled(draft.MusicEnabled);
            },
            BackdropHost = backdropHost, World = World, Selection = Selection, Session = Session, RecordsLog = RecordsLog,
            Texts = texts, Skin = skin, Textures = Textures
        };
        _sessionUi.AddChild(overlayHost);
        overlayHost.AddBackground(Hud);
        _sessionUi.AddChild(Hud);
        // The promotion entry owns its own notice line and polls the session, so it is attached after the HUD is in
        // the tree; the merged catalog keeps the built-in promotion copy under whatever the package carries.
        Hud.AddChild(new TraineeHudEntry
        {
            Session = Session, Catalog = texts, Tactics = [.. Content.Scenario.Information.Tactics],
            // 战法习得只播内容包自己的战斗演出：同一份已绑定剧本战法 id 的 presentation 与声音表。
            Battle = Content.Presentation.Battle, Sounds = Content.Presentation.Sounds,
            ContentRoot = Content.ContentRoot,
            Service = Textures,
            Overlay = overlayHost, Anchor = Hud, Name = "TraineeEntry"
        });
        Hud.AddChild(new KinshipHudEntry
        {
            Session = Session, Catalog = texts, Service = Textures,
            Overlay = overlayHost, Anchor = Hud, Name = "KinshipEntry"
        });
        _sessionUi.MoveChild(overlayHost, _sessionUi.GetChildCount() - 1);
#if !SAN9_EXPORT_IMPORTER
        if (_debugPanel is null)
        {
            _debugPanel = new DebugPanel { World = World, Host = this };
            AddChild(_debugPanel);
        }
        var debug = _debugPanel;
        MoveChild(debug, GetChildCount() - 1);
        bool DebugCovers(Vector2 p) => debug.Visible && debug.GetRect().HasPoint(p);
#else
        static bool DebugCovers(Vector2 _) => false;
#endif
        World.IsInspectionBlocked = p => IsSwitching || DebugCovers(p);
        World.IsInputBlocked = p => IsSwitching || Hud.Overview.IsOpen ||
            DebugCovers(p) || Hud.IsBlockedPoint(p) || Hud.IsSpeechPoint(p);
        World.IsNavigationBlocked = p => IsSwitching ||
            DebugCovers(p) || Hud.IsNavigationBlocked(p) || Hud.IsSpeechPoint(p);
        World.CanNavigate = () => !IsSwitching && Hud.CanNavigateMap;
        World.CanIssueOrders = () => !IsSwitching && Hud.CanIssueOrders;
        _pending = null;
        _autoSaveNotice.Hide();
        SavePendingCheckpoint();
        if (_pendingKind is (SessionReplacementKind.Startup or SessionReplacementKind.Load) && !Session.RulesVersionWarnings.IsEmpty)
            Hud.SystemMenu.ShowLoadWarning(string.Join("\n", Session.RulesVersionWarnings.Select(w => w.Message)));
        if (_pendingKind == SessionReplacementKind.ControlChange)
            Hud.Turn.ContinueAutomaticControls();
    }

    public void RequestQuickLoad() => Hud.SystemMenu.RequestLoad(async token =>
    {
        var loaded = await Task.Run(() => San9.Application.Persistence.SaveService.Read(DataPaths.QuickSave, Definition), token);
        token.ThrowIfCancellationRequested();
        var text = loaded.Definitions.AddText(Content.Text);
        var portraits = loaded.Definitions.AddPortraits(Content.Skin.Roles);
        var document = SlotSaveStore.Capture(loaded, SaveSlotSummaryFactory.Create(loaded, Definition, text, portraits, "快速存档"));
        await LoadSlot(document);
    });

    private async void OpenNewGame()
    {
        try { await ReturnToOpening(); }
        catch (Exception error) { Hud.SystemMenu.ShowLoadFailure(error.Message); GD.PushError(error.ToString()); }
    }

    private Task LoadSlot(SlotSaveDocument document) => LoadGame(document);

    private async void SavePendingCheckpoint()
    {
        var session = Session;
        var token = _lifetime.Token;
        try
        {
            long? sequence = await _autoSaves.Enqueue(session, view => SaveSlotSummaryFactory.Create(view, Definition,
                session.Definitions.AddText(Content.Text), session.Definitions.AddPortraits(Content.Skin.Roles), "旬开始自动存档"));
            if (sequence is null || token.IsCancellationRequested || !ReferenceEquals(session, Session)) return;
            session.MarkSaved(sequence.Value);
        }
        catch (San9.Application.Persistence.SaveException error)
        {
            SessionLog.Current?.Write($"autosave failed {error}");
            GD.PushWarning(error.ToString());
            if (token.IsCancellationRequested || !ReferenceEquals(session, Session)) return;
            _autoSaveNotice.Text = $"自动存档失败：{SaveFailureMessages.Describe(error)}";
            _autoSaveNotice.Show();
            _noticeRemaining = 5;
        }
    }

    private void UnbindOfficerAssets()
    {
        if (_session is not null) _session.Diagnostic -= LogOperation;
        if (_session is not null && _refreshOfficerAssets is not null)
            _session.OfficerDefinitionsChanged -= _refreshOfficerAssets;
        _refreshOfficerAssets = null;
    }

    public override void _ExitTree()
    {
        UnbindOfficerAssets();
        _lifetime.Cancel(); _lifetime.Dispose();
        World.EdgeScrollModeChanged -= RememberEdgeScrollMode;
        _pending = null;
        World.IsInputBlocked = null;
        World.IsNavigationBlocked = null;
        World.CanNavigate = null;
        World.CanIssueOrders = null;
    }
}
