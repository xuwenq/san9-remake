using Godot;
using San9.Content.Images;
using San9.Content.Maps;
using San9.Rendering;
using San9.Core.Domain;
using System.Diagnostics;

namespace San9.Client.Godot;

// Main-map input and camera controller. MapSceneView owns all visual rendering.
public partial class MapWorld : Node2D
{
    private Camera2D _camera = null!;
    private MapPackage? _map;
    private MapPackage? _sourceMap;
    private MapSurface? _surface;
    private bool _formationAppearanceEnabled;
    private readonly MapSceneProjectionCache _projections = new();
    private MapViewport _requested = new(0, 0, 1);
    private MapSceneView? _display;
    private TerrainChunkCache<ImageTexture>? _terrain;
    private TextureScope? _flags;
    private Dictionary<string, PngImage>? _common;
    private CancellationTokenSource _cancellation = new();
    private Task<LoadedTerrain>? _loading;
    private string _packageRoot = "";
    private string? _error;
    private string? _requestedSeason;
    public string? PreviewSeasonOverride { get; private set; }
    internal string? PresentationSeason { get; set; }
    private bool _showBoundaries = true, _awaitingSeason;
    private readonly MapDragController _mapDrag = new();
    private readonly Stopwatch _navigation = new(), _loadWatch = new();
    private double? _fixedAnimationTime;
    private double _animationMilliseconds;
    private readonly UnitPositionClock _unitPositionClock = new();
    internal double UnitPositionTime => _fixedAnimationTime ?? _unitPositionClock.Milliseconds;
    private TerrainRenderer? _announcedTerrain;
    private sealed record LoadedTerrain(Dictionary<string, PngImage> Common, TerrainRenderer Renderer, string Season);
    internal MapScene? Scene { get; private set; }
    internal double AnimationTime => _fixedAnimationTime ?? _animationMilliseconds;
    public TurnDayPresentation? Day { get; set; }
    public bool IsDayReady => IsVisibleReady && ReferenceEquals(_display?.Presented?.Region.Scene.Day, Day) &&
        ReferenceEquals(_display?.Presented?.Region.Scene.MapFrame, Day?.MapFrame);
    internal TerrainChunkCache<ImageTexture> Terrain => _terrain!;
    public MapSceneView? Display => _display;
    internal bool TrySpeechUnitAnchor(int id, out Vector2 anchor, out int direction)
    {
        var scene = _display?.Presented?.Region.Scene;
        var unit = scene?.Units.FirstOrDefault(unit => unit.Id == id);
        if (scene is null || unit is null) { anchor = default; direction = 0; return false; }
        var sampled = scene.Playback.Sample(unit);
        anchor = new(sampled.AnchorX,sampled.AnchorY);
        direction = sampled.Direction;
        return true;
    }
    public San9.Application.GameSession Session { get; set; } = null!;
    public San9.Application.Presentation.StrategySnapshot? Presentation { get; set; }
    public San9.Application.Presentation.StrategySnapshot View => Presentation ?? Session.View;
    public TextureService Textures { get; set; } = null!;
    public long StateRevision => Scene?.State.World.Revision ?? -1;
    public MapPackage? Package => _map;
    public string Season => _display?.Presented?.Region.Scene.Season ?? "";
    public long CacheBytes => _terrain?.Bytes ?? 0;
    public long CpuSourceBytes => Scene?.Terrain.SourceBytes ?? 0;
    public bool HasCompleteView => _display?.Presented is not null;
    public Vector2 ViewportSize => GetViewportRect().Size;
    public bool HasCompleteViewport => _display?.Presented is { } frame && frame.Size == ViewportSize;
    public Rect2 PresentedViewportBounds
    {
        get
        {
            var size = _display?.Presented?.Size ?? Vector2.Zero;
            var bounds = ClientLayout.PresentedMapBounds(new(ViewportSize.X, ViewportSize.Y), new(size.X, size.Y));
            return new((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height);
        }
    }
    public bool IsVisibleReady => HasCompleteViewport && !IsLoading && _display!.IsReady && _display.Presented!.Camera == _requested;
    public bool IsLoading => _loading is not null || _awaitingSeason;
    public string? LoadError => _error ?? _display?.Error;
    public long ViewRevision => _display?.Revision ?? 0;
    public Vector2 RequestedPosition => new((float)_requested.X, (float)_requested.Y);
    public float RequestedZoom => (float)_requested.Zoom;
    public Vector2 CameraPosition => _camera.Position;
    public float ZoomFactor => _camera.Zoom.X;
    public long TerrainDraws => _display?.TerrainDraws ?? 0;
    public long WaterDraws => _display?.WaterDraws ?? 0;
    public long ObjectDraws => _display?.ObjectDraws ?? 0;
    public double TotalChunkRenderMilliseconds => _terrain?.RenderMilliseconds ?? 0;
    public double TotalUploadMilliseconds => _terrain?.UploadMilliseconds ?? 0;
    public double LastNavigationMilliseconds { get; private set; }
    public double LastProcessMilliseconds { get; private set; }
    public string StatusText => LoadError ?? (IsLoading ? "正在准备地图…" : $"{Season} · 缩放 {ZoomFactor:0.00}×");
    public IReadOnlyList<MapBuilding> RuntimeBuildings => Scene?.Buildings ?? [];
    public MapObjectTarget? HoveredObject => _display?.Hovered;
    public int? HoveredBuildingId => HoveredObject is { IsUnit: false } target ? target.Id : null;
    public Func<Vector2, bool>? IsInputBlocked { get; set; }
    public Func<Vector2, bool>? IsInspectionBlocked { get; set; }
    public Func<bool>? CanIssueOrders { get; set; }
    public Action<MapObjectTarget?>? TargetPicked { get; set; }
    internal object? TargetInputOwner { get; set; }
    public Func<MapObjectTarget, bool>? TargetAllowed { get; set; }
    public Func<MapObjectTarget, bool>? CommandSourceAllowed { get; set; }
    public Func<MapObjectTarget, bool>? ContextAllowed { get; set; }
    public event Action<MapObjectPickRequest, Vector2>? ObjectChoiceRequested;
    public Action<MapCell>? WaypointPicked { get; set; }
    public Action<MapCell>? SitePicked { get; set; }
    public event Action<int, Vector2>? BuildingContextRequested;
    public event Action<int, Vector2>? UnitContextRequested;
    public event Action<Vector2>? EmptyContextRequested;
    public event Action<MapObjectTarget, Vector2>? CommandMenuRequested;
    public event Action? MapReady;
    public event Action? ViewportPresentationChanged;
    public bool ShowBoundaries
    {
        get => _showBoundaries;
        set { if (_showBoundaries == value) return; _showBoundaries = value; RequestDisplay(); }
    }
    public override void _Ready()
    {
        _camera = GetNode<Camera2D>("%MapCamera");
        _camera.Position = Vector2.Zero;
        GetWindow().MouseExited += ResetNavigation;
        GetWindow().FocusExited += ResetNavigation;
        GetViewport().GuiFocusChanged += OnNavigationFocusChanged;
        GetViewport().SizeChanged += OnViewportResized;
    }
    private void OnViewportResized()
    {
        _mapDrag.Cancel(); _edgeScroll.CancelGesture(); HoverObject(null);
        _camera.ForceUpdateScroll();
        RequestDisplay();
        ViewportPresentationChanged?.Invoke();
    }
    public void LoadMap(MapPackage map, string root, string? season = null, double? animationTime = null)
    {
        _sourceMap = map;
        _surface = new(map.Width, map.Height, map.Squares);
        _map = _formationAppearanceEnabled ? map with { Units = map.Units.WithFormationAppearance() } : map;
        _packageRoot = root; _fixedAnimationTime = animationTime;
        _requested = _requested.Clamp(map.Squares, map.Width, map.Height);
        _terrain ??= new(Textures.UploadGenerated, texture => Textures.Defer(texture.Dispose));
        if (_display is null)
        {
            _display = new() { Textures = Textures, Terrain = _terrain, AnimationTime = () => AnimationTime };
            _display.Committed += OnCommitted; AddChild(_display);
        }
        _flags ??= Textures.CreateScope(Textures.MapAssets);
        _edgeCursor.Initialize(Textures);
        PreviewSeasonOverride = season;
        BeginLoad(DesiredSeason);
    }
    private string DesiredSeason => PreviewSeasonOverride ?? PresentationSeason ?? CalendarSeason.ForMonth(View.Month);

    public void ConfigureFormationAppearance(bool enabled)
    {
        if (_formationAppearanceEnabled == enabled) return;
        if (Day is not null) throw new InvalidOperationException("不能在日段演出期间切换阵型外观。");
        _formationAppearanceEnabled = enabled;
        if (_sourceMap is null) return;
        _map = enabled ? _sourceMap with { Units = _sourceMap.Units.WithFormationAppearance() } : _sourceMap;
        if (Scene is null) return;
        // All views, attack plans, audio and resource leases consume the same selected catalog.
        Scene = new(_map, Scene.Terrain, Scene.Season, View, Textures.MapAssets, () => UnitPositionTime,
            projection: _projections.Get(View, _map));
        RequestDisplay();
    }
    private void SynchronizeSeason()
    {
        if (_map is not null && DesiredSeason != _requestedSeason) BeginLoad(DesiredSeason);
    }
    private void BeginLoad(string season)
    {
        _requestedSeason = season;
        _cancellation.Cancel(); _cancellation.Dispose(); _cancellation = new();
        if (_loading is { } abandoned) _ = abandoned.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
        var token = _cancellation.Token; var map = _map!; var common = _common; string root = _packageRoot;
        _error = null; _awaitingSeason = true; _loadWatch.Restart();
        _loading = Task.Run(() =>
        {
            var shared = common ?? ClientImageFiles.Load(root, map.Assets.Where(a => map.Masks.Any(m => m.WeightAsset == a.Id || m.CoverageAsset == a.Id) || a.Id == "cloud-fill"), token);
            var definition = map.Seasons.SingleOrDefault(s => s.Id == season) ?? throw new InvalidDataException("Unknown season.");
            var land = ClientImageFiles.Load(root, definition.Textures, token).ToDictionary(p => int.Parse(p.Key), p => p.Value);
            return new LoadedTerrain(shared, new(map, shared, land), season);
        }, token);
    }
    private (Vector2 Position, MapCell? Cell) ConstructionHit(Vector2 viewportPoint)
    {
        var point = ViewportToWorld(viewportPoint);
        int width = _map!.Width;
        MapCell? cell = _surface!.PickCell(point.X, point.Y) is int i ? new(i % width, i / width) : null;
        return (point, cell);
    }

    public override void _Process(double delta)
    {
        if (_display is not null)
        {
            _display.ConstructionPointer = SitePicked is not null && NavigationAvailable && IsInputBlocked?.Invoke(_pointer) != true
                ? ConstructionHit(_pointer) : null;
            _display.PersonnelHoverPlace = null;
            if (_display.PersonnelTargets is { Kind: "search" } search && NavigationAvailable &&
                GetViewportRect().HasPoint(_pointer) &&
                IsInputBlocked?.Invoke(_pointer) != true)
            {
                var point = ViewportToWorld(_pointer);
                if (MapGeometry.TrySquare(point.X, point.Y, out int x, out int y, _map!.Width, _map.Height))
                    _display.PersonnelHoverPlace = search.PlaceAt(_map, new(x, y));
            }
        }
        if (_selectionGesture.Start is not null && (!NavigationAvailable || TargetPicked is not null ||
            CanIssueOrders?.Invoke() == false || Input.IsMouseButtonPressed(DragBindings.Pan) ||
            !Input.IsMouseButtonPressed(DragBindings.Select))) _selectionGesture.Cancel();
        _animationMilliseconds += delta * 1000;
        _unitPositionClock.Advance(delta, Day);
        long start = Stopwatch.GetTimestamp();
        if (!Input.IsMouseButtonPressed(DragBindings.Pan)) _mapDrag.Cancel();
        SynchronizeSeason();
        if (_loading is { IsCompleted: true } completed)
        {
            _loading = null;
            try
            {
                var loaded = completed.GetAwaiter().GetResult(); _common = loaded.Common;
                Scene = new(_map!, loaded.Renderer, loaded.Season, View, Textures.MapAssets, () => UnitPositionTime, Scene, Day,
                    projection: _projections.Get(View, _map!, Day));
                RequestDisplay();
            }
            catch (Exception error) { _error = error.Message; _awaitingSeason = false; GD.PushError(_error); }
        }
        if (Scene is not null && (!ReferenceEquals(Scene.State, View) || !ReferenceEquals(Scene.Day, Day) ||
            !ReferenceEquals(Scene.MapFrame, Day?.MapFrame))) RefreshRuntimeObjects();
        if (Scene is { HasExpiredRetirements: true }) { Scene = Scene.PruneRetirements(); RequestDisplay(); }
        _terrain?.Pump(() => Textures.CanUpload);
        if (_display?.Error is not null) _awaitingSeason = false;
        if (!UpdateKeyboardScrolling(delta)) UpdateEdgeScrolling(delta);
        LastProcessMilliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    private void OnCommitted()
    {
        var frame = _display!.Presented!;
        _camera.Position = new((float)frame.Camera.X, (float)frame.Camera.Y);
        _camera.Zoom = Vector2.One * (float)frame.Camera.Zoom; _camera.ForceUpdateScroll();
        ViewportPresentationChanged?.Invoke();
        LastNavigationMilliseconds = _navigation.Elapsed.TotalMilliseconds; _navigation.Stop();
        if (!ReferenceEquals(_announcedTerrain, frame.Region.Scene.Terrain))
        {
            _announcedTerrain = frame.Region.Scene.Terrain;
            if (frame.Region.Scene.Season == _requestedSeason) _awaitingSeason = false;
            GD.Print($"MAP_READY season={Season} seconds={_loadWatch.Elapsed.TotalSeconds:F3}"); MapReady?.Invoke();
        }
    }
    private void RequestDisplay()
    {
        if (Scene is not null) _display!.Request(Scene, _requested, ViewportSize, ShowBoundaries, true);
    }
    internal MapDayPlan PrepareDay(San9.Application.Presentation.StrategySnapshot state, IReadOnlyList<San9.Core.Simulation.DomainEvent> events) =>
        new(_map!, state, events, _projections.Get(state, _map!));
    public void RefreshRuntimeObjects()
    {
        if (Scene is null) return;
        var previous = Scene;
        Scene = ReferenceEquals(Scene.State, View) && ReferenceEquals(Scene.Day, Day) && Day is not null
            ? Scene.RefreshMapFrame()
            : new(Scene.Map, Scene.Terrain, Scene.Season, View, Textures.MapAssets, () => UnitPositionTime, Scene, Day,
                projection: _projections.Get(View, Scene.Map, Day));
        if (!ReferenceEquals(previous, Scene)) RequestDisplay();
    }
    public void BindSession(San9.Application.GameSession session)
    {
        if (!ReferenceEquals(Session, session)) PreviewSeasonOverride = null;
        PresentationSeason = null;
        Session = session; Presentation = null; Day = null;
        SynchronizeSeason();
        ResetNavigation(); HoverObject(null);
        TargetInputOwner = null; TargetPicked = null; TargetAllowed = null; WaypointPicked = null; SitePicked = null;
        if (_display is not null) { _display.Targets = null; _display.PersonnelTargets = null; _display.CommandTargets = null; }
        if (Scene is null) return;
        // Retain terrain resources, but never carry motion history across player loads.
        Scene = new(Scene.Map, Scene.Terrain, Scene.Season, View, Textures.MapAssets, () => UnitPositionTime,
            projection: _projections.Get(View, Scene.Map));
        RequestDisplay();
    }
    public void PreviewSeason(string? season)
    {
        if (season is not (null or "spring" or "summer" or "autumn" or "winter"))
            throw new ArgumentException("Unknown season.", nameof(season));
        PreviewSeasonOverride = season;
        SynchronizeSeason();
    }
    internal void RetrySeasonResources()
    {
        _display?.RetryFailedRequest();
        BeginLoad(DesiredSeason);
    }
    public void HoverBuilding(int? id) => HoverObject(id is int value ? new(value, false) : null);
    public void HoverObject(MapObjectTarget? target)
    {
        if (_display is not null) _display.Hovered = target;
    }
    public int? BuildingAtViewport(Vector2 point) => ObjectAtViewport(point) is { IsUnit: false } target ? target.Id : null;
    public MapObjectTarget? ObjectAtViewport(Vector2 point) => CanPickAt(point) ? ObjectAt(ViewportToWorld(point)) : null;
    private void PickObject(Vector2 point, IReadOnlyList<MapObjectTarget> hits, Func<MapObjectTarget, bool>? allowed,
        Func<bool> current, Action<MapObjectTarget> selected)
    {
        var session = Session;
        var inputOwner = TargetInputOwner;
        long revision = session.Snapshot.Revision;
        var request = new MapObjectPickRequest(hits, target => allowed?.Invoke(target) != false,
            () => ReferenceEquals(Session, session) && ReferenceEquals(TargetInputOwner, inputOwner) &&
                Session.Snapshot.Revision == revision && current(), selected);
        if (request.Candidates.Count == 1) request.TrySelect(request.Candidates[0]);
        else if (request.Candidates.Count > 1) ObjectChoiceRequested?.Invoke(request, point);
    }
    private IReadOnlyList<MapObjectTarget> ObjectsAtViewport(Vector2 point) =>
        CanPickAt(point) ? _display?.ObjectsAt(ViewportToWorld(point)) ?? [] : [];
    private bool CanPickAt(Vector2 point) => HasCompleteView && !IsLoading && PresentedViewportBounds.HasPoint(point);
    private MapObjectTarget? ObjectAt(Vector2 point) => _display?.ObjectAt(point);
    private IEnumerable<string> HoverFlagAssets(int color, int glyph)
    {
        if (Scene is null) yield break;
        yield return Scene.Clips["flag-pole-back"].SeasonFrames["autumn"][2];
        yield return Scene.Clips[$"flag-cloth-{color}"].SeasonFrames["autumn"][2];
        if (glyph >= 0)
        {
            int ink = new[] { 3,6,7,8,11,16,18,21,22,23,24,26,27,29,31,33,38,39,40,46,49,50 }.Contains(color) ? 1 : 0;
            yield return Scene.Clips[$"flag-glyph-{ink}-{glyph}"].SeasonFrames["autumn"][2];
        }
        yield return Scene.Clips["flag-pole-front"].SeasonFrames["autumn"][2];
    }
    public void PrepareHoverFlag(int color, int glyph) => _flags?.Request(HoverFlagAssets(color, glyph));
    public void DrawHoverFlag(Node2D target, int color, int glyph, Vector2 position)
    {
        if (_flags is null) return;
        foreach (string id in HoverFlagAssets(color, glyph))
            if (_flags.TryGetReady(id, target, out var texture)) target.DrawTexture(texture, position);
    }
    public void FocusWorld(Vector2 point) => RequestView(new(point.X, point.Y, RequestedZoom));
    public void FocusCell(San9.Core.Domain.MapCell cell)
    { var point = MapGeometry.Center(cell.X,cell.Y, _map!.Height); FocusWorld(new(point.X,point.Y)); }
    // All relative navigation uses world-space displacement; absolute focus and zoom remain separate.
    public void MoveWorld(double dx, double dy)
    {
        if (_map is null) return;
        var point = MapCameraBoundary.Move(_requested.X, _requested.Y, dx, dy, _map.Squares, _map.Width, _map.Height);
        RequestView(_requested with { X = point.X, Y = point.Y });
    }
    public void FocusBuilding(int id)
    {
        var b = Session.View.Settlements.Single(b => b.Id == id); var c = MapGeometry.Center(b.X, b.Y, _map!.Height); FocusWorld(new(c.X, c.Y));
    }
    public void FocusUnit(int id)
    {
        var unit = Session.View.World.Units.SingleOrDefault(u => u.Id == id);
        if (unit is null) return;
        var center = MapGeometry.Center(unit.Cell.X, unit.Cell.Y, _map!.Height);
        FocusWorld(new(center.X, center.Y));
    }
    public Vector2 WorldToViewport(Vector2 world) => GetViewport().CanvasTransform * world;
    public Vector2 ViewportToWorld(Vector2 viewport) => GetViewport().CanvasTransform.AffineInverse() * viewport;
    public void SetZoom(float zoom)
    {
        if (!float.IsFinite(zoom) || zoom <= 0) throw new ArgumentOutOfRangeException(nameof(zoom));
        RequestView(_requested with { Zoom = Math.Clamp(zoom, .25f, 2) });
    }
    private void RequestView(MapViewport view)
    {
        view = _map is null ? view : view.Clamp(_map.Squares, _map.Width, _map.Height);
        if (_requested == view && LoadError is null) return;
        _requested = view; _error = null; _display?.RetryFailedRequest(); _navigation.Restart(); RequestDisplay();
    }
    public override void _UnhandledInput(InputEvent input)
    {
        if (_map is null) return;
        if (HandleNavigationKey(input)) return;
        if (input is InputEventMouseButton button)
        {
            if (!GetViewportRect().HasPoint(button.Position)) return;
            if (!CanPickAt(button.Position)) { _mapDrag.Cancel(); return; }
            if (IsInputBlocked?.Invoke(button.Position) == true) { _mapDrag.Cancel(); return; }
            if (button.ButtonIndex == DragBindings.Pan)
            {
                if (button.Pressed)
                {
                    _dragAppend = button.ShiftPressed;
                    _mapDrag.Press(new(button.Position.X, button.Position.Y));
                }
                GetViewport().SetInputAsHandled(); return;
            }
            if (button.ButtonIndex is MouseButton.Left or MouseButton.Right && TargetPicked is { } pick)
            {
                if (button.Pressed)
                {
                    if (button.ButtonIndex == MouseButton.Right) pick(null);
                    else PickCommandTarget(button.Position, pick);
                }
                GetViewport().SetInputAsHandled(); return;
            }
            if (button.ButtonIndex is MouseButton.Left or MouseButton.Right && CanIssueOrders?.Invoke() == false)
            { GetViewport().SetInputAsHandled(); return; }
            if (button.Pressed && button.ButtonIndex == MouseButton.Right)
            {
                _mapDrag.Cancel();
                if (ObjectsAtViewport(button.Position) is { Count: > 0 } hits)
                    PickObject(button.Position, hits, ContextAllowed, () => TargetPicked is null, target =>
                    {
                        if (target.IsUnit) UnitContextRequested?.Invoke(target.Id, button.Position);
                        else BuildingContextRequested?.Invoke(target.Id, button.Position);
                    });
                else EmptyContextRequested?.Invoke(button.Position);
                GetViewport().SetInputAsHandled();
            }
            else if (button.Pressed && button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                if (_mapDrag.IsHeld || Input.IsMouseButtonPressed(DragBindings.Pan))
                { GetViewport().SetInputAsHandled(); return; }
                var offset = button.Position - ViewportSize / 2;
                float zoom = Math.Clamp(RequestedZoom * (button.ButtonIndex == MouseButton.WheelUp ? 1.2f : 1 / 1.2f), .25f, 2);
                var center = RequestedPosition + offset / RequestedZoom - offset / zoom;
                RequestView(new(center.X, center.Y, zoom)); GetViewport().SetInputAsHandled();
            }
            else if (button.Pressed && button.ButtonIndex == DragBindings.Select)
            {
                _selectionGesture.Press(new(button.Position.X, button.Position.Y), button.ShiftPressed);
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void PickCommandTarget(Vector2 position, Action<MapObjectTarget?> pick)
    {
        if (SitePicked is { } sitePick)
        {
            if (ConstructionHit(position).Cell is { } cell) sitePick(cell);
        }
        else if (ObjectsAtViewport(position) is { Count: > 0 } hits)
            PickObject(position, hits, TargetAllowed, () => TargetPicked == pick, target => pick(target));
        else
        {
            var point = ViewportToWorld(position);
            if (MapGeometry.TrySquare(point.X, point.Y, out int x, out int y, _map!.Width, _map.Height))
                WaypointPicked?.Invoke(new(x, y));
        }
    }

    public override void _ExitTree()
    {
        GetWindow().MouseExited -= ResetNavigation;
        GetWindow().FocusExited -= ResetNavigation;
        GetViewport().GuiFocusChanged -= OnNavigationFocusChanged;
        GetViewport().SizeChanged -= OnViewportResized;
        _edgeCursor.Dispose();
        _cancellation.Cancel(); _cancellation.Dispose();
        if (_loading is { } loading) _ = loading.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
        _flags?.Dispose(); _terrain?.Dispose();
    }
}