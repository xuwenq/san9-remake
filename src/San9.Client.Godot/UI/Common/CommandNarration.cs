using Godot;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>A retained sequence: advancing or repainting never re-evaluates messages or gameplay.</summary>
public partial class CommandNarration : FixedPage
{
    private const double ContinuationFrameSeconds = .1;
    private static readonly int[] PortraitFrames = [5,5,5,5,5,5,5,0,1,2,3,2,3,4];
    private Rect2 _resultFrameBounds;
    private Rect2? _imageFrameBounds;
    private TextureScope? _illustration, _speakerArt;
    private AsyncPortrait? _portrait;
    public IReadOnlyList<CommandMessage> Messages { get; init; } = [];
    internal CommandMessage? CurrentMessage => _index < Messages.Count ? Messages[_index] : null;
    public StrategySnapshot View { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public San9.Content.Interface.DiplomacyPresentationDefinition? DiplomacyPresentation { get; init; }
    public DiplomacyScene? MeetingScene { get; init; }
    public bool RetainMeeting { get; init; }
    public Action? MeetingClosed { get; init; }
    private DiplomacyScene? _ownedMeeting;
    private DiplomacyScene? Meeting => MeetingScene ?? _ownedMeeting;
    private bool _leavingMeeting;
    public IReadOnlyDictionary<string,string> Sounds { get; init; } = null!;
    public string ContentRoot { get; init; } = "";
    public bool SoundEnabled { get; init; } = true;
    public Func<Settings.MessageSpeed> ReadMessageSpeed { get; init; } = () => Settings.MessageSpeed.Normal;
    public double IllustrationFadeSeconds { get; init; }
    private TextureRect? _image;
    private ShaderMaterial? _deceasedMaterial, _dialoguePortraitMaterial;
    private double _imageElapsed;
    private readonly Settings.MessagePageTimer _pageTimer = new();
    public string? InitialSoundRole { get; init; }
    public Func<string,bool,IDisposable>? BeginMusic { get; init; }
    private IDisposable? _music;
    private string? _musicRole;
    private bool _musicLoop;
    public Action Closed { get; init; } = null!;
    public Action<CommandMessage>? MessagePresented { get; init; }
    public Func<MapSpeechMessage, bool>? IsMapSpeechComplete { get; init; }
    public Action<MapSpeechMessage>? DismissMapSpeech { get; init; }
    public ISceneMedia Media { get; init; } = new SilentSceneMedia();
    public Func<bool> MoviesEnabled { get; init; } = () => true;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _moviePending;
    private bool IsMapSpeech => Messages[_index] is { WaitForMapSpeech: true, MapSpeech: not null };
    private int _index, _frame;
    private double _elapsed;
    private Control? _body;
    private GamePagedText _message = null!;
    private TextureRect? _continuation;
    private AudioStreamPlayer _audio = null!;
    private AudioStreams _streams = null!;
    private readonly GameTextPresenter _text = new();
    private StyleBoxTexture _resultFrame = null!;
    private static readonly string[] WoodLayers = ["paper", "fog", "frame", "plate", "cloud"];
    private bool HasWoodFrame => WoodLayers.All(layer => Textures.Assets.ContainsKey($"narration-02-{layer}"));
    private int? PortraitPerson => Messages[_index].IllustrationPersonId;
    private bool HasIllustration => Messages[_index].IllustrationRole is not null ||
        !HasWoodFrame && PortraitPerson is int person && Service.Roles.ContainsKey($"information-person-{person}");
    private int? DialoguePerson => HasIllustration ? null : PortraitPerson ?? Messages[_index].SpeakerId;
    private bool HasPerson => DialoguePerson is not null;
    public Settings.DialogueStyle DialogueStyle { get; init; } = Settings.DialogueStyle.Full;
    public override void _Ready()
    {
        Size = new(1024,768); MouseFilter = MouseFilterEnum.Stop;
        _resultFrame = new() { Texture = Textures.Get("dialog-frame", this), TextureMarginLeft = 96, TextureMarginRight = 96,
            TextureMarginTop = 56, TextureMarginBottom = 56, AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.Tile,
            AxisStretchVertical = StyleBoxTexture.AxisStretchMode.Tile };
        _streams = new(ContentRoot, Sounds);
        _audio = new(); AddChild(_audio);
        if (InitialSoundRole is string sound) PlaySound(sound);
        Present();
    }
    private void Present()
    {
        if (!RetainMeeting && Messages[_index].Diplomacy is null && Meeting is { Active: true } active)
        {
            _leavingMeeting = true;
            if (_body is not null) _body.Visible = false;
            active.Finish(() => { _leavingMeeting = false; MeetingClosed?.Invoke(); Present(); });
            QueueRedraw(); return;
        }
        if (_body is not null) { RemoveChild(_body); _body.QueueFree(); }
        _illustration?.Dispose(); _illustration=null; _imageFrameBounds=null;
        _speakerArt?.Dispose(); _speakerArt = null;
        _dialoguePortraitMaterial?.Dispose(); _dialoguePortraitMaterial = null;
        _portrait = null;
        _image = null; _imageElapsed = 0;
        var entry = Messages[_index];
        bool full = HasPerson && DialogueStyle == Settings.DialogueStyle.Full;
        // Diplomacy anchors the shared portrait frame at y=480 rather than the ordinary y=260.
        // Move its complete body so the portrait, labels, text and continuation keep one origin.
        _body = new Control { MouseFilter = MouseFilterEnum.Ignore,
            Position = !full && HasPerson && entry.Diplomacy is not null ? new(0, 480 - 260) : Vector2.Zero };
        AddChild(_body);
        if (entry.Diplomacy is not null)
        {
            // 没有外交场景定义（或调用方选择不建场景）时按普通对白显示，不能把整页旁白留在半初始化状态。
            if (Meeting is null && DiplomacyPresentation is not null)
            {
                _ownedMeeting = new() { Definition = DiplomacyPresentation,
                    Service = Service, View = View, Texts = Texts, ShowBehindParent = true };
                AddChild(_ownedMeeting);
            }
            if (Meeting is { } meeting)
            {
                meeting.Present(entry);
                _body.Visible = meeting.IsReady;
            }
        }
        if (_musicRole != entry.BackgroundMusicRole || _musicLoop != entry.BackgroundMusicLoop)
        {
            _music?.Dispose(); _music = null; _musicRole = entry.BackgroundMusicRole; _musicLoop = entry.BackgroundMusicLoop;
            if (_musicRole is string music) _music = BeginMusic?.Invoke(music, _musicLoop);
        }
        MessagePresented?.Invoke(entry);
        if (IsMapSpeech)
        {
            _continuation = null;
            if (entry.SoundRole is string speechSound) PlaySound(speechSound);
            QueueRedraw();
            return;
        }
        bool wood = HasWoodFrame && HasPerson;
        if (DialoguePerson is int id)
        {
            var person = View.MessageSpeaker(id);
            if (full)
            {
                // 雾带先落地、立绘后绘制：立绘整幅盖在雾上，下半身不会被雾吃掉（dialogue02 只缩放不裁剪）。
                var labels = FullDialogueArt.AddLayers(_body, _text);
                string? portraitRole = TraineeSpeechView.BustRole(Service, id);
                if (portraitRole is not null &&
                    Service.Roles.TryGetValue(portraitRole, out var asset))
                {
                    _speakerArt = Service.CreateScope(new Dictionary<string, San9.Content.Images.ImageAsset> { [portraitRole] = asset });
                    _dialoguePortraitMaterial = FullDialogueArt.SetPortrait(FullDialogueArt.AddPortrait(_body),
                        _speakerArt, portraitRole, entry.IllustrationDeceased);
                }
                var speaker = entry.SpeakerId == id ? entry.Speaker : null;
                labels.Name.Text = speaker?.Name ?? Texts.Resolve(person.NameKey);
                labels.Faction.Text = FullDialogueArt.FormatForce(Texts,
                    speaker is null ? FullDialogueArt.ForceName(View, Texts, person.OwnerId) : speaker.ForceName);
            }
            else if (wood)
            {
                PresentWoodDialogue(id, entry, person);
            }
            else
            {
            _portrait = new AsyncPortrait { Service = Service, Role = $"information-person-{id}", View = San9.Content.Images.PortraitView.Bust, Position = new(216,300), Size = new(160,180), MouseFilter = MouseFilterEnum.Ignore };
            _body.AddChild(_portrait);
            Art("portrait-frame",new(168,260));
            for (int i=0;i<7;i++) Art("middle",new(544+i*24,332));
            Art("right",new(712,332));
            NameLabel(entry.Speaker?.Name ?? Texts.Resolve(person.NameKey),new(404,316,104,32),24);
            }
        }
        _message = new GamePagedText { Textures = Textures };
        _body.AddChild(_message);
        if (full) FullDialogueArt.PresentText(_message, entry.Message.BbCode);
        else _message.Present(entry.Message.BbCode, new(24, Colors.Black, GameTextEffect.None, Colors.Transparent));
        float resultBodyHeight = 0;
        if (!full && HasPerson)
        {
            _message.Paginate(wood ? 311 : 376);
            _message.Position = wood ? new(495,438) : new(432,384);
            if (wood) _message.AddThemeConstantOverride("line_separation",31);
        }
        else if (!HasPerson) resultBodyHeight = LayoutResult(_message);
        if (HasIllustration)
        {
            string imageRole = entry.IllustrationPersonId is int imagePerson ? $"information-person-{imagePerson}" : entry.IllustrationRole!;
            _illustration = entry.IllustrationPersonId is not null ? Service.CreatePortraitScope(imageRole,San9.Content.Images.PortraitView.Full) :
                Service.CreateScope(new Dictionary<string,San9.Content.Images.ImageAsset> { [imageRole]=Service.Roles[imageRole] });
            _illustration.Request([imageRole]);
            var asset=_illustration.Assets[imageRole];
            // Portrait and illustration resolution describes sampling quality, not the event's logical layout.
            var logicalSize = entry.IllustrationPersonId is not null
                ? new Vector2(240f * asset.Width / asset.Height, 240)
                : imageRole.StartsWith("information-treasure-", StringComparison.Ordinal)
                    ? new Vector2(384f * asset.Width / Math.Max(asset.Width, asset.Height),
                        384f * asset.Height / Math.Max(asset.Width, asset.Height))
                    : new Vector2(512, 384);
            float scale=Math.Min(1,Math.Min(928f/logicalSize.X,(592-resultBodyHeight)/logicalSize.Y));
            var imageSize=logicalSize*scale;
            float top=(768-imageSize.Y-64-(resultBodyHeight+112))/2;
            _imageFrameBounds=new((1024-imageSize.X-64)/2,top,imageSize.X+64,imageSize.Y+64);
            _image = new TextureRect { Texture=_illustration.Get(imageRole, this),Position=_imageFrameBounds.Value.Position+new Vector2(32,32),
                PivotOffset=Vector2.Zero,Scale=imageSize/new Vector2(asset.Width,asset.Height),MouseFilter=MouseFilterEnum.Ignore,
                Modulate = new Color(1, 1, 1, SceneOpacity.Darken(0, IllustrationFadeSeconds)) };
            if(entry.IllustrationDeceased) _image.Material=_deceasedMaterial ??= PortraitMaterials.Deceased();
            _body.AddChild(_image);
            float dy=(imageSize.Y+96)/2;
            _resultFrameBounds=new(_resultFrameBounds.Position+new Vector2(0,dy),_resultFrameBounds.Size);
            _message.Position+=new Vector2(0,dy);
        }
        if (entry.SoundRole is string role) PlaySound(role);
        // Result content has 24px logical lines; the source anchor is 46px above its bottom.
        _continuation = null;
        if (full) FullDialogueArt.AddNext(_body, _text);
        else
        {
            _continuation = new TextureRect { Position = HasPerson ? (wood ? new(707,492) : new(632,452)) :
                new(_message.Position.X + _message.Size.X + 8, _message.Position.Y + resultBodyHeight - 46), MouseFilter = MouseFilterEnum.Ignore };
            _body.AddChild(_continuation);
        }
        _frame = 0; _elapsed = 0; _pageTimer.Reset(); UpdateContinuation(); QueueRedraw();
    }
    private void PlaySound(string role)
    {
        if (!SoundEnabled) return;
        if (_streams.Get(role, loop: false) is not { } stream) return;
        _audio.Stream = stream;
        _audio.Play();
    }
    private float LayoutResult(GamePagedText message)
    {
        // Measure shaped rich text before wrapping, including styles and inline images.
        // Text owns the centered anchor; the decorative frame fits around it in native 24px tiles.
        float contentWidth = Math.Clamp(message.UnwrappedWidth,24,848);
        message.Paginate(contentWidth);
        float bodyHeight = Math.Max(24, message.MaximumPageLayoutHeight);
        float width = 192 + 24 * MathF.Ceiling(Math.Max(0, contentWidth - 32) / 24f);
        float height = 112 + 24 * MathF.Ceiling(Math.Max(0, bodyHeight - 32) / 24f);
        message.Position = new(512-contentWidth/2,384-bodyHeight/2);
        _resultFrameBounds = new(message.Position-new Vector2(80,40),new(width,height));
        return bodyHeight;
    }
    private void Art(string role, Vector2 position) => _body!.AddChild(new TextureRect { Texture = Textures.Get("narration-"+role, this), Position = position, MouseFilter = MouseFilterEnum.Ignore });

    // 02 旧木麻纸布局：把 1714x918 参考图按 s=0.5975 等比映射到 1024x768 逻辑画布，
    // 木框缩放后 694x178、占画布 67.8%（与效果图一致），中心落在 (512,461)。
    // 关键：Godot 4.8 TextureRect 会把 Size 强制重置为纹理固有尺寸，必须用 Scale+PivotOffset=0 缩放。
    private const float WoodScale = 0.5975f;
    private static readonly Vector2 WoodOrigin = new(4.7f, 131.6f);

    // 小兵培养对白立绘右移量：仅培养对白使用，通用武将发言仍用 303。
    internal const float TraineePortraitX = 337f;
    // 保留原插槽高度，让每张取景的底边仍压在木框里。
    private const float PortraitSlotRows = 484f;

    private void PresentWoodDialogue(int officerId, CommandMessage entry, (string NameKey, int? OwnerId) person)
    {
        // 按参考图像素坐标放置：pos = WoodOrigin + ref*s，缩放用 Scale（Size 会被 Godot 强制还原）。
        void Layer(string role, float rx, float ry)
        {
            var tex = Textures.Get(role, this);
            _body!.AddChild(new TextureRect { Texture = tex,
                Position = WoodOrigin + new Vector2(rx, ry) * WoodScale,
                PivotOffset = Vector2.Zero, Scale = Vector2.One * WoodScale,
                MouseFilter = MouseFilterEnum.Ignore });
        }

        Layer("narration-02-paper", 270, 424);
        Layer("narration-02-fog", 252, 279);
        string? portraitRole = TraineeSpeechView.BustRole(Service, officerId);
        if (portraitRole is not null && Textures.Assets.TryGetValue(portraitRole, out var asset))
        {
            _speakerArt = Service.CreateScope(new Dictionary<string, San9.Content.Images.ImageAsset> { [portraitRole] = asset });
            _speakerArt.Request([portraitRole]);
            var source = _speakerArt.Get(portraitRole, this);
            var framing = Service.DialogueFraming.For(portraitRole, asset.Width, asset.Height);
            var region = new AtlasTexture { Atlas = source, Region = framing.Crop, FilterClip = true };
            float height = WoodScale * (515f / 608f) * PortraitSlotRows;
            var slot = new Rect2(WoodOrigin + new Vector2(303, 273) * WoodScale,
                new Vector2(height * framing.Crop.Size.X / framing.Crop.Size.Y, height));
            var placement = framing.InSlot(slot, WoodOrigin.X + 785 * WoodScale);
            _dialoguePortraitMaterial = DialogPortraitFraming.EdgeMaterial(framing, asset, entry.IllustrationDeceased);
            var portrait = new TextureRect { Texture = region, Position = placement.Position,
                Scale = Vector2.One * (placement.Size.Y / framing.Crop.Size.Y),
                Material = _dialoguePortraitMaterial, MouseFilter = MouseFilterEnum.Ignore };
            _body!.AddChild(portrait);
        }
        else
        {
            _portrait = new AsyncPortrait { Service = Service, Role = $"information-person-{officerId}",
                View = San9.Content.Images.PortraitView.Bust, Position = new(200, 309), Size = new(207, 229),
                IsDeceased = () => entry.IllustrationDeceased, MouseFilter = MouseFilterEnum.Ignore };
            _body!.AddChild(_portrait);
        }
        Layer("narration-02-frame", 268, 402);
        Layer("narration-02-plate", 761, 406);
        Layer("narration-02-cloud", 1190, 552);
        // 姓名居中于缩放后的木名牌（中心参考 x=881,y=441 -> 逻辑 531,395）。
        var label = new Label { Text = (entry.SpeakerId == officerId ? entry.Speaker?.Name : null) ?? Texts.Resolve(person.NameKey),
            Position = new Vector2(459, 374), Size = new Vector2(144, 42),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore };
        _body.AddChild(label); _text.Apply(label, GameTextStyles.NarrationName with { FontSize = 24 });
    }

    private void NameLabel(string value, Rect2 rect, int size)
    {
        var label = new Label { Text = value, Position = rect.Position, Size = rect.Size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        _body!.AddChild(label); _text.Apply(label, GameTextStyles.NarrationName with { FontSize = size });
    }
    private async void Next()
    {
        if (_moviePending) return;
        if (_leavingMeeting) { Meeting?.SkipAnimation(); return; }
        if (Meeting is { Active: true, IsReady: false } meeting)
        { meeting.SkipAnimation(); return; }
        if(_illustration is { IsReady:false }) return;
        // 立绘尚未解码/上传完成时，手动点击先不翻页，避免翻过去只有空框（自动播放已同样挡）。
        if(_speakerArt is { IsReady:false }) return;
        _pageTimer.Reset();
        if (IsMapSpeech) DismissMapSpeech?.Invoke(Messages[_index].MapSpeech!);
        else if (_message is null) { AdvanceMessage(); return; }
        else if (_message.Advance())
        {
            _frame = 0; _elapsed = 0; UpdateContinuation();
            return;
        }
        if (MoviesEnabled() && Messages[_index].MovieRole is string movie)
        {
            _moviePending = true;
            bool visible = Visible;
            Hide();
            try { await Media.PlayMovieAsync(new(movie, MovieBackdrop.GameScene), _lifetime.Token); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
            finally
            {
                _moviePending = false;
                if (!_lifetime.IsCancellationRequested && IsInsideTree()) Visible = visible;
            }
            if (_lifetime.IsCancellationRequested) return;
        }
        if (!RetainMeeting && Meeting is { Active: true } active &&
            (_index + 1 == Messages.Count || Messages[_index + 1].Diplomacy != Messages[_index].Diplomacy))
        {
            _leavingMeeting = true; _body!.Visible = false; QueueRedraw();
            active.Finish(() => { _leavingMeeting = false; MeetingClosed?.Invoke(); AdvanceMessage(); });
        }
        else AdvanceMessage();
    }
    private void AdvanceMessage()
    {
        if (++_index == Messages.Count) { _index--; Closed(); return; }
        Present();
    }
    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left }) Next();
        AcceptEvent();
    }
    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree()) return;
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right } mouse)
        {
            GetViewport().SetInputAsHandled();
            if (mouse.Pressed) Next();
        }
    }
    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.Space or Key.Escape })
        { GetViewport().SetInputAsHandled(); Next(); }
    }
    public override void _Process(double delta)
    {
        if (_leavingMeeting) return;
        if (Messages[_index].Diplomacy is not null && Meeting is { } meeting)
        {
            if (_body is not null) _body.Visible = meeting.IsReady;
            QueueRedraw();
            if (!meeting.IsReady) return;
        }
        if (IsMapSpeech)
        {
            if (IsMapSpeechComplete?.Invoke(Messages[_index].MapSpeech!) == true) Next();
            return;
        }
        if (_image is not null && _illustration?.IsReady == true)
        {
            _imageElapsed += delta;
            _image.Modulate = new Color(1, 1, 1, SceneOpacity.Darken(_imageElapsed, IllustrationFadeSeconds));
        }
        _elapsed += delta;
        int frame = (int)(_elapsed / ContinuationFrameSeconds);
        if (frame != _frame) { _frame = frame; UpdateContinuation(); }
        if (_pageTimer.Advance(delta, ReadMessageSpeed(), IsVisibleInTree() && Textures.IsReady &&
            _illustration is not { IsReady: false } && _speakerArt is not { IsReady: false } && _portrait is not { IsResourceReady: false } && (_musicRole is null || _musicLoop))) Next();
    }
    public override void _Draw()
    {
        DrawLayoutDiagnostic();
        if (IsMapSpeech || _leavingMeeting || _body is { Visible: false }) return;
        if (!HasPerson) DrawStyleBox(_resultFrame,_resultFrameBounds);
        if (_imageFrameBounds is { } image) DrawImageFrame(image);
    }
    // 临时诊断层（补丁集 007）：content 根目录放 GRID_DIAG.on 或设 SAN9_GRID_DIAG=1 即开启。
    // 画逻辑 100px 网格（品红=200px 主网格）+ viewport/window/stretch 实测值，
    // 用于从真机截图反推「逻辑坐标 -> 屏幕像素」映射，重标 02 布局参数。
    private void DrawLayoutDiagnostic()
    {
        if (System.Environment.GetEnvironmentVariable("SAN9_GRID_DIAG") != "1" &&
            !System.IO.File.Exists(System.IO.Path.Combine(ContentRoot, "GRID_DIAG.on"))) return;
        Color fine = new(0f, 1f, 1f, 0.35f), bold = new(1f, 0.35f, 0.9f, 0.65f);
        for (int x = 0; x <= 1800; x += 100)
            DrawLine(new Vector2(x, 0), new Vector2(x, 900), x % 200 == 0 ? bold : fine, x % 200 == 0 ? 2f : 1f);
        for (int y = 0; y <= 900; y += 100)
            DrawLine(new Vector2(0, y), new Vector2(1800, y), y % 200 == 0 ? bold : fine, y % 200 == 0 ? 2f : 1f);
        Font font = ThemeDB.FallbackFont;
        for (int x = 0; x <= 1800; x += 200) DrawString(font, new Vector2(x + 3, 16), x.ToString(), modulate: Colors.Cyan);
        for (int y = 100; y <= 900; y += 100) DrawString(font, new Vector2(3, y - 3), y.ToString(), modulate: Colors.Cyan);
        Viewport vp = GetViewport();
        Vector2I win = DisplayServer.WindowGetSize();
        string[] info =
        [
            $"VIEWPORT base={GetViewportRect().Size} visible={vp.GetVisibleRect().Size} win={win}",
            $"STRETCH={vp.GetStretchTransform()} canvas={GetCanvasTransform()} global={GetGlobalTransform()}",
            $"PAGE pos={Position} size={Size} body={_body?.Position} diag=GRID100/BOLD200",
        ];
        for (int i = 0; i < info.Length; i++) DrawString(font, new Vector2(8, 36 + i * 20), info[i], modulate: Colors.Yellow);
    }
    private void DrawImageFrame(Rect2 bounds)
    {
        Texture2D Part(string part) => Textures.Get("narration-image-frame-"+part, this);
        foreach (var edge in new[] { "top", "bottom" })
        {
            var texture=Part(edge);
            float gap = bounds.Size.X-Part("top-left").GetWidth()-Part("top-right").GetWidth();
            int count = Math.Max(1,(int)Math.Ceiling(gap/texture.GetWidth()));
            if (count%2==0) count++;
            float x=(bounds.Size.X-count*texture.GetWidth())/2;
            for(int i=0;i<count;i++) DrawTexture(texture,bounds.Position+new Vector2(x+i*texture.GetWidth(),edge=="top" ? 0 : bounds.Size.Y-texture.GetHeight()));
        }
        foreach(var edge in new[] { "left", "right" })
        {
            var texture=Part(edge);
            float top = Part("top-"+edge).GetHeight();
            float gap = bounds.Size.Y-top-Part("bottom-"+edge).GetHeight();
            int count = Math.Max(0,(int)Math.Ceiling(gap/texture.GetHeight()));
            for(int i=0;i<count;i++) DrawTexture(texture,bounds.Position+new Vector2(edge=="left" ? 0 : bounds.Size.X-texture.GetWidth(),top+i*texture.GetHeight()));
        }
        foreach(var corner in new[] { "top-left", "top-right", "bottom-left", "bottom-right" })
        {
            var texture=Part(corner);
            DrawTexture(texture,bounds.Position+new Vector2(corner.EndsWith("right",StringComparison.Ordinal) ? bounds.Size.X-texture.GetWidth() : 0,
                corner.StartsWith("bottom",StringComparison.Ordinal) ? bounds.Size.Y-texture.GetHeight() : 0));
        }
    }
    private void UpdateContinuation()
    {
        string role = HasPerson ? $"narration-portrait-next-{PortraitFrames[_frame%PortraitFrames.Length]}" : $"narration-result-next-{_frame%7}";
        if (_continuation is not null) _continuation.Texture = Textures.Get(role, this);
    }
    public override void _ExitTree()
    {
        _lifetime.Cancel(); _lifetime.Dispose();
        _music?.Dispose(); _music = null;
        _audio.Stop(); _audio.Stream = null;
        _streams.Dispose();
        _resultFrame.Dispose(); _text.Dispose();
        _illustration?.Dispose();
        _speakerArt?.Dispose();
        _dialoguePortraitMaterial?.Dispose();
        if(_deceasedMaterial is not null) { _deceasedMaterial.Shader.Dispose(); _deceasedMaterial.Dispose(); }
    }
}
