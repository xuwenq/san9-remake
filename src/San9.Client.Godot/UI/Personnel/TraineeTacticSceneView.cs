using Godot;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>
/// 战法习得页的「有演出」分支：直接播放内容包里那一条战法的<b>原版战斗演出</b>，不重画、不裁剪、不加快。
/// 武斗系用 <see cref="BattleZoomPlayback"/> 采样原来的队列／投射物／命中帧，谋略系用原来的地图光效，
/// 幻术与妖术另有全屏前奏图；声音也走原来的 role 表。
///
/// 内容包里有 14 个战法没有演出定义（编组、建设、被动类），那些不会走到这里——调用方直接放对白。
/// </summary>
public partial class TraineeTacticSceneView : FixedPage
{
    private TextureScope _assets = null!;
    private BattleZoomPlayback? _zoom;
    private AudioStreams _audio = null!;
    private AudioStreamPlayer _loop = null!;
    private readonly List<AudioStreamPlayer> _oneShots = [];
    private readonly List<Label> _labels = [];
    private readonly GameTextPresenter _text = new();
    private int _playedSounds;
    private string? _loopRole;
    private double _elapsed, _preludeDuration, _duration;
    private bool _finished;

    public TraineeDrill Drill { get; init; } = null!;
    public TacticPresentationDefinition Presentation { get; init; } = null!;
    public BattlePresentationDefinition Battle { get; init; } = null!;
    public IReadOnlyDictionary<string, string> Sounds { get; init; } = null!;
    public string ContentRoot { get; init; } = "";
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    /// <summary>
    /// 左下角我方战报面板里要印的名字——培养中的小兵本人。原版这一格写的是出阵武将，
    /// 战法习得没有敌军，所以右上角敌方战报面板不画，左下角只留这个人。
    /// </summary>
    public string? OfficerNameKey { get; init; }
    /// <summary>
    /// 抓图专用：把演出钉在固定的一帧，避免截图落在动画半途。玩家路径永远不设置它；
    /// 它不是演出的开关，只是验收时把同一帧反复拍到的手段。
    /// </summary>
    public double? FreezeAt { get; init; }
    public Action Closed { get; init; } = () => { };
    protected override Color PageBackground => new(0, 0, 0, .88f);

    public override void _Ready()
    {
        base._Ready();
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;

        HashSet<string> resources = [];
        void Sprite(BattleSprite? sprite) { if (sprite is not null) resources.Add(sprite.Asset); }
        foreach (var sprite in Presentation.Prelude) Sprite(sprite);
        Sprite(Presentation.MapEffect);
        if (Presentation.Zoom is { } zoom)
        {
            void Body(BattleZoomBody body)
            {
                Sprite(body.Idle); Sprite(body.Attack); Sprite(body.Advance); Sprite(body.Ranged); Sprite(body.Wake);
                foreach (var effect in body.Effects.Concat(body.DamageEffects)) Sprite(effect.Sprite);
            }
            // 只取左下我方战报面板；右上敌方战报面板在培养场景里没有对手，不请求也不画。
            resources.Add(zoom.SourcePanel);
            Body(zoom.Source); Body(zoom.Target);
            Sprite(zoom.Impact); Sprite(zoom.Block); Sprite(zoom.Projectile); Sprite(zoom.Wave);
            foreach (var effect in zoom.WaveEffects) Sprite(effect.Sprite);
            foreach (var sprite in zoom.DoubleEffect) Sprite(sprite);
        }
        _assets = Service.CreateScope(Service.LibraryAssets);
        _assets.Request(resources);

        _preludeDuration = Presentation.Prelude.Sum(s => s.Columns * s.FrameMilliseconds / 1000.0);
        if (Presentation.Zoom is { } scene)
        {
            _zoom = new BattleZoomPlayback(scene, false, 0, n => 0, Battle.HitSound, Battle.BlockSound);
            _duration = _preludeDuration + _zoom.Duration;
        }
        else
        {
            _duration = _preludeDuration +
                (Presentation.MapEffect is { } effect ? effect.Columns * effect.FrameMilliseconds / 1000.0 : 0);
        }

        _audio = new(ContentRoot, Sounds);
        _loop = new() { Name = "Loop" }; AddChild(_loop);
        // 左下我方战报面板：原版这里印「势力名 / 出阵武将名」，培养没有敌军也没有出阵一说，
        // 只把培养中的小兵名字写进武将名那一行（原版坐标 x72 / y708）。
        // 战报面板只有一格：武将名后空两格接战法名，和玩家看到的战斗画面一致。
        string officer = OfficerNameKey is null ? "" : TraineeCopy.Of(Texts, OfficerNameKey);
        string tactic = TraineeCopy.Of(Texts, Drill.TacticNameKey);
        AddLabel(officer.Length == 0 ? tactic : $"{officer}  {tactic}",
            new(72, 700), new(700, 40), 24, GameTextRole.Region, HorizontalAlignment.Left);
    }

    private void AddLabel(string content, Vector2 position, Vector2 size, int fontSize, GameTextRole role,
        HorizontalAlignment alignment = HorizontalAlignment.Center)
    {
        var label = new Label
        {
            Text = content, Position = position, Size = size, HorizontalAlignment = alignment,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(label, GameTextStyles.For(role) with { FontSize = fontSize });
        AddChild(label); _labels.Add(label);
    }

    public override void _Process(double delta)
    {
        if (_finished) return;
        if (_assets.Error is not null) { Finish(); return; }
        if (!_assets.IsReady) return;
        if (FreezeAt is { } frozen)
        {
            // 验收帧：不推时间轴，也不播声音；画面仍按原版采样，只是停在指定时刻。
            _elapsed = Math.Min(frozen, _duration);
            QueueRedraw();
            return;
        }
        _elapsed += delta;
        AdvanceAudio();
        QueueRedraw();
        if (_elapsed >= _duration) Finish();
    }

    private void AdvanceAudio()
    {
        if (_zoom is not { } playback) return;
        double sceneTime = _elapsed - _preludeDuration;
        while (_playedSounds < playback.Sounds.Length && playback.Sounds[_playedSounds].Time <= sceneTime)
            PlayOnce(playback.Sounds[_playedSounds++].Role);
        // 前奏期间不播战斗段的循环声；进入原版战斗段后才按原来的时间轴播。
        string? role = sceneTime < 0 ? null : playback.LoopSounds
            .LastOrDefault(l => sceneTime >= l.Start && sceneTime < l.End)?.Role;
        if (role == _loopRole) return;
        _loopRole = role;
        if (role is null) { _loop.Stop(); _loop.Stream = null; return; }
        if (_audio.Get(role, loop: true) is not { } stream) return;
        _loop.Stream = stream; _loop.Play();
    }

    private void PlayOnce(string role)
    {
        if (_audio.Get(role, loop: false) is not { } stream) return;
        var player = new AudioStreamPlayer { Stream = stream };
        AddChild(player); _oneShots.Add(player); player.Play();
    }

    public override void _Draw()
    {
        if (!_assets.IsReady) return;
        double sceneTime = _elapsed - _preludeDuration;
        if (_elapsed < _preludeDuration && Presentation.Prelude.Length > 0)
            DrawPrelude(_elapsed);

        if (_zoom is { } playback && sceneTime >= 0)
        {
            var zoom = playback.Definition;
            // 只有左下我方战报面板；右上那块原本写敌军势力 / 武将名，培养里没有对手，留空。
            DrawTexture(_assets.Get(zoom.SourcePanel, this), new(0, 632));
            foreach (var frame in playback.SampleBodies(sceneTime).Concat(playback.SampleProjectiles(sceneTime))
                         .Concat(playback.SampleLocalEffects(sceneTime)).OrderBy(f => f.Depth ?? f.Y))
                DrawFrame(frame);
            foreach (var impact in playback.Impacts)
            {
                if (sceneTime < impact.Time) continue;
                int step = (int)((sceneTime - impact.Time) * 1000 / zoom.Impact.FrameMilliseconds);
                if (step >= 16) continue;
                DrawFrame(new(zoom.Impact, impact.X, impact.Y, step % zoom.Impact.Columns,
                    Math.Max(0, 128 - step * 8) / 256f, impact.Centered));
            }
        }
        else if (_zoom is null && Presentation.MapEffect is { } effect && sceneTime >= 0)
        {
            int step = (int)(sceneTime * 1000 / effect.FrameMilliseconds);
            // 谋略系的地图光效在原版是落在目标部队上的；培养场景没有敌军，就把目标点取在战斗画面中心，
            // 不能再从 y=0 起画——贴图自己的 offsetY 全是负数，贴上去整段都在屏幕外，玩家只看到黑屏。
            DrawFrame(new(effect, 512, 384, step % effect.Columns, effect.Opacity, true));
        }
    }

    private void DrawPrelude(double elapsed)
    {
        foreach (var sprite in Presentation.Prelude)
        {
            double length = sprite.Columns * sprite.FrameMilliseconds / 1000.0;
            if (elapsed >= length) { elapsed -= length; continue; }
            int frame = Math.Clamp((int)(elapsed * 1000 / sprite.FrameMilliseconds), 0, sprite.Columns - 1);
            DrawFrame(new(sprite, 512, 0, frame, sprite.Opacity, true));
            return;
        }
    }

    private void DrawFrame(BattleZoomFrame frame)
    {
        if (!_assets.TryGetReady(frame.Sprite.Asset, this, out var texture)) return;
        float width = texture.GetWidth() / frame.Sprite.Columns;
        var source = new Rect2(frame.Frame * width, 0, width, texture.GetHeight());
        float x = (float)frame.X + frame.Sprite.OffsetX - (frame.Centered ? width / 2f : 0);
        float y = (float)frame.Y + frame.Sprite.OffsetY;
        DrawTextureRectRegion(texture, new Rect2(x, y, width, texture.GetHeight()), source,
            new Color(1, 1, 1, frame.Sprite.Opacity * frame.Opacity));
    }

    public override void _Input(InputEvent input)
    {
        if (_finished || !IsVisibleInTree()) return;
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } or
            InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space or Key.Enter or Key.KpEnter or Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            Finish();
        }
    }

    internal void Finish()
    {
        if (_finished) return;
        _finished = true;
        _loop.Stop();
        Closed();
        QueueFree();
    }

    public override void _ExitTree()
    {
        _loop?.Stop();
        foreach (var player in _oneShots) player.Stop();
        _audio?.Dispose();
        _assets?.Dispose();
        _text.Dispose();
    }
}
