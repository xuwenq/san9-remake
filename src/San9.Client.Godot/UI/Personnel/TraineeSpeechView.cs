using Godot;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>
/// ① and ④: the promotion dialogue, drawn as the original's 「02 旧木麻纸」 speech — the same five layers
/// (<c>narration-02-paper / fog / frame / plate / cloud</c> plus the transparent bust) that <see cref="CommandNarration"/>
/// composites for every other event. Reusing those layers rather than the map's small bubble is what makes a promotion
/// read as part of the event system instead of a second, unrelated wooden box.
///
/// It is a separate view, not <see cref="CommandNarration"/>, for one reason: that view resolves every speaker through
/// <c>StrategySnapshot.MessageSpeaker</c>, which throws for a generated candidate — he is a <c>TraineeRecord</c>, not an
/// officer yet. Here the speaker is a catalog key, so the student can talk before he exists.
///
/// Pages advance on click / Space / Enter: first through the text's own pages (the original paginates at 311px), then
/// through the dialogue's speakers. Esc leaves the whole conversation.
/// </summary>
public partial class TraineeSpeechView : FixedPage
{
    // 正式美术包按 1687×1271 的参考画布出图；1024×768 客户区用同一个等比缩放。
    // 雾按索引整块 244,515,627,391 铺开：贴图自身四边带渐变（右缘 ~600 列已透明到 0），不会盖住 800 起的正文。
    private const float ArtScale = 1024f / 1687f;
    private const float BodyWidth = 316f;
    // 立绘：608×968 的源取顶部 700 行，按效果图实测比例再放大 6%（608 → 346，纵向同比例 = 398），不变形。
    // 位置同样按效果图实测（354,520）后上移 16、横向按中心左收 10，底边 504+398=902 仍落在木框下边框带
    // （贴图第 261..289 行 → 参考 881.6..909）里，平切截口由边框盖住；宽度再大过 ~352 切口就会露出来。
    private const float PortraitSourceRows = 700f;
    private const float PortraitSourceWidth = 608f;
    private const float PortraitWidth = 346f;
    private static readonly Vector2 PortraitSlot = new(344 * ArtScale, 504 * ArtScale);
    private static readonly Vector2 PortraitSize =
        new(PortraitWidth * ArtScale, (PortraitWidth * PortraitSourceRows / PortraitSourceWidth) * ArtScale);

    public TraineeDialogue Dialogue { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public StrategySnapshot? View { get; init; }
    public Action Closed { get; init; } = () => { };
    /// <summary>亲属系统用正式包的对白层：新雾底、02 木框、纸面、名牌、云和箭头；其他旁白保持旧布局。</summary>
    public bool KinshipSkin { get; init; }
    public Settings.DialogueStyle DialogueStyle { get; init; } = Settings.DialogueStyle.Full;
    private bool Full => DialogueStyle == Settings.DialogueStyle.Full;
    protected override Color PageBackground => Full ? Colors.Transparent : new(0, 0, 0, .28f);

    /// <summary>
    /// The bust role for a speaker. <c>narration-02-person-{N}</c> is indexed by **portrait id**, never by officer id:
    /// officer 394 (张纮) may wear portrait 101, and asking for 394 returns whoever happens to own that number — a
    /// different face entirely. An officer is resolved through his <c>information-person-{id}</c> role, the same path
    /// <see cref="CommandNarration"/> takes. A generated candidate has no such role — he is not in the content package —
    /// so his portrait travels on the page itself and wins over the lookup. Null means no bust; the slot stays empty
    /// rather than borrowing one.
    /// </summary>
    internal static string? BustRole(TextureService service, int officerId, string? portraitKey = null)
    {
        string? assetId = null;
        if (portraitKey is not null)
        {
            if (service.Roles.TryGetValue(portraitKey, out var direct)) assetId = direct.Id;
            else if (KinshipPortraits.Resolve(portraitKey) is { } resolved && service.Roles.TryGetValue(resolved, out var resolvedAsset))
                assetId = resolvedAsset.Id;
            else if (PortraitIdOf(portraitKey) is int numeric) assetId = $"portrait/{numeric}";
        }
        if (assetId is null && officerId >= 0 &&
            service.Roles.TryGetValue($"information-person-{officerId}", out var asset))
            assetId = asset.Id;
        if (assetId is null) return null;
        string role = San9.Content.Images.PortraitDialogue.RoleOf(assetId);
        return service.Roles.ContainsKey(role) ? role : null;
    }

    /// <summary>
    /// The number at the end of a portrait asset id — <c>portrait/786</c> and <c>portrait-786</c> both mean 786.
    /// <c>kinship/...</c> keys are resolved through <see cref="TraineePortrait.IdOf"/> first, so a virtual child's
    /// semantic key reaches his real <c>narration-02-person-{id}</c> cutout instead of its trailing slot digit.
    /// Kept separate from <see cref="BustRole"/> so the one rule that can silently show a stranger's face is
    /// assertable without building a texture service.
    /// </summary>
    internal static int? PortraitIdOf(string? assetId)
    {
        int id = TraineePortrait.IdOf(assetId);
        return id >= 0 ? id : null;
    }

    private readonly GameTextPresenter _text = new();
    private Control? _body;
    private TextureRect? _bust;
    private ShaderMaterial? _portraitMaterial;
    private GamePagedText? _message;
    private Label? _name;
    private Label? _force;
    private string _bustRole = "";
    private int _page;

    public override void _Ready()
    {
        base._Ready();
        MouseFilter = MouseFilterEnum.Stop;
        Textures.BindRedraw(this);
        BuildFrame();
        ShowPage(0);
    }

    /// <summary>
    /// Everything that does not change between pages: the five layers, the bust slot, the two plates and one paged
    /// text. Built once, because the frame is the same 694x178 board whichever speaker is talking.
    /// </summary>
    private void BuildFrame()
    {
        if (_body is not null || Dialogue.Pages.IsEmpty) return;
        _body = new Control { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_body);
        if (Full)
        {
            _bust = FullDialogueArt.AddPortrait(_body);
            (_name, _force) = FullDialogueArt.AddLayers(_body, _text);
            _message = new GamePagedText { Textures = Textures };
            _body.AddChild(_message);
            FullDialogueArt.AddNext(_body, _text);
            return;
        }

        if (KinshipSkin)
        {
            Layer("kinship-ui-dialog_paper", 270, 708, 1158, 273);
            Layer("kinship-ui-dialog_fog", 252, 563, 637, 397);
            _bust = new TextureRect
            {
                Position = new(333 * ArtScale, 593 * ArtScale), Size = new(436 * ArtScale, 373 * ArtScale),
                MouseFilter = MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, Visible = false
            };
            _body.AddChild(_bust);
            Layer("kinship-ui-dialog_frame_02", 268, 686, 1162, 298);
            Layer("kinship-ui-dialog_nameplate", 761, 690, 241, 70);
            Layer("kinship-ui-dialog_cloud", 1190, 836, 215, 116);
            Layer("kinship-ui-dialog_next_arrow", 1176, 887, 42, 26);
        }
        else
        {
            Layer("trainee-ui-dialogue-paper", 262, 646, 1140, 269);
            // 雾按索引的整块 244,515,627,391 铺开：贴图四边本身带渐变（右侧到 ~600 列已透明到 0），
            // 所以右缘压到 871 也不会盖住 800 起的正文；先前把它压成 430 宽，反而切出硬边、位置也偏下。
            Layer("trainee-ui-dialogue-fog", 244, 515, 627, 391);
            // 人物夹在雾与木框之间：肩膀从木框下沿穿过去，不能画在框上。
            _bust = new TextureRect
            {
                Position = PortraitSlot, Size = PortraitSize, MouseFilter = MouseFilterEnum.Ignore,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                Visible = false
            };
            _body.AddChild(_bust);
            Layer("trainee-ui-dialogue-wood-frame", 260, 625, 1144, 293);
            Layer("trainee-ui-dialogue-name", 746, 626, 237, 69);
            Layer("trainee-ui-dialogue-cloud", 1168, 768, 211, 114);
            Layer("trainee-ui-dialogue-next", 1166, 818, 34, 21);
        }

        _name = new Label
        {
            Position = KinshipSkin ? new(769 * ArtScale, 700 * ArtScale) : new(769 * ArtScale, 637 * ArtScale),
            Size = KinshipSkin ? new(225 * ArtScale, 44 * ArtScale) : new(189 * ArtScale, 42 * ArtScale),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(_name, GameTextStyles.NarrationName with { FontSize = 22 });
        _body.AddChild(_name);

        _message = new GamePagedText { Textures = Textures, MouseFilter = MouseFilterEnum.Ignore };
        _body.AddChild(_message);
        _message.AddThemeConstantOverride("line_separation", 27);
    }

    /// <summary>Swaps the speaker-dependent half — name, body and bust — leaving the board untouched.</summary>
    private void ShowPage(int index)
    {
        if (Dialogue.Pages.IsEmpty) { Close(); return; }
        _page = index;
        var page = Dialogue.Pages[index];
        PersonnelInputTrace.Log("speech-page", this, $"chain={Dialogue.Id} page={index + 1}/{Dialogue.Pages.Length} key={page.BodyKey}");
        if (_name is not null) _name.Text = TraineeCopy.Of(Texts, page.SpeakerNameKey);
        string markup = MessageMarkup.Escape(page.BodyOverride ?? TraineeCopy.Of(Texts, page.BodyKey));
        if (_message is not null && Full)
        {
            if (_force is not null && View is { } view)
                _force.Text = FullDialogueArt.FormatForce(Texts,
                    FullDialogueArt.ForceName(view, Texts, FullDialogueArt.SpeakerForce(view, page.SpeakerId)));
            if (_bust is not null)
            {
                var previous = _portraitMaterial;
                _portraitMaterial = FullDialogueArt.SetPortrait(_bust, Textures,
                    BustRole(Service, page.SpeakerId, page.PortraitKey));
                previous?.Dispose();
            }
            FullDialogueArt.PresentText(_message, markup);
            return;
        }
        if (_message is not null)
        {
            _message.Present(markup,
                new GameTextStyle(20, Colors.Black, GameTextEffect.None, Colors.Transparent));
            _message.Position = KinshipSkin ? new(819 * ArtScale, 793 * ArtScale) :
                new(800 * ArtScale, 719 * ArtScale);
            float rightEdge = (KinshipSkin ? 1352 : 1320) * ArtScale;
            _message.Paginate(Mathf.Min(BodyWidth, rightEdge - _message.Position.X));
        }
        // Candidates are generated people: most have no bust at all. Leaving the slot empty is honest — borrowing
        // another officer's face would read as that officer speaking.
        _bustRole = BustRole(Service, page.SpeakerId, page.PortraitKey) ?? string.Empty;
        if (_bustRole.Length != 0) Textures.Request([_bustRole]);
        if (_bust is not null) _bust.Visible = false;
        ApplyBust();
        QueueRedraw();
    }

    /// <summary>
    /// The bust arrives a frame or two after it is requested, so the slot fills itself in rather than staying blank:
    /// the first frame it is ready, the texture is installed and the retries stop costing anything.
    /// </summary>
    private void ApplyBust()
    {
        if (_bust is null || _bust.Visible || _bustRole.Length == 0) return;
        if (!GodotObject.IsInstanceValid(_bust) || !Textures.TryGetReadyResource(_bustRole, out var source)) return;
        var asset = Service.Roles[_bustRole];
        var framing = Service.DialogueFraming.For(_bustRole, asset.Width, asset.Height);
        var crop = framing.Crop;
        if (source is AtlasTexture atlas) crop.Position += atlas.Region.Position;
        var slot = KinshipSkin ? new Rect2(new Vector2(333, 593) * ArtScale, new Vector2(436, 373) * ArtScale)
            : new Rect2(PortraitSlot, PortraitSize);
        var placement = framing.InSlot(slot, (KinshipSkin ? 809 : 790) * ArtScale);
        _bust.Position = placement.Position;
        _bust.Size = placement.Size;
        _bust.Material = null;
        _portraitMaterial?.Dispose();
        _portraitMaterial = DialogPortraitFraming.EdgeMaterial(framing, asset);
        _bust.Material = _portraitMaterial;
        _bust.Texture = new AtlasTexture
        {
            Atlas = source is AtlasTexture original ? original.Atlas : source,
            Region = crop,
            FilterClip = true
        };
        _bust.Visible = true;
    }

    public override void _Process(double delta) => ApplyBust();

    private void Layer(string role, float x, float y, float width, float height)
    {
        if (_body is null || !Textures.Assets.ContainsKey(role)) return;
        // ExpandMode 必须在 Size 之前落定，否则 TextureRect 按贴图原始像素撑开控制节点，
        // 637×397 的雾就会铺到正文上，而不是参考坐标里的 430×391。
        _body.AddChild(new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Position = new Vector2(x * ArtScale, y * ArtScale), Size = new Vector2(width * ArtScale, height * ArtScale),
            Texture = Textures.Get(role, this), MouseFilter = MouseFilterEnum.Ignore
        });
    }

    /// <summary>Text pages first (the frame is 311px wide, so a sentence can wrap past one page), then the next
    /// speaker, then the end.</summary>
    private void Next()
    {
        if (_message is { } message && message.Advance())
        {
            PersonnelInputTrace.Log("speech-text-page", this, $"page={message.PageIndex + 1}/{message.PageCount}");
            return;
        }
        if (_page + 1 < Dialogue.Pages.Length) { ShowPage(_page + 1); return; }
        Close();
    }

    internal void Advance() => Next();

    private void Close()
    {
        PersonnelInputTrace.Log("speech-close", this);
        Closed();
        QueueFree();
    }

    public override void _Input(InputEvent input)
    {
        if (IsQueuedForDeletion() || !IsVisibleInTree()) return;
        PersonnelInputTrace.Input("speech-input", this, input);
        if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
        {
            GetViewport().SetInputAsHandled();
            Next();
            return;
        }
        HandleRightBack(input, Close);
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.Keycode is Key.Escape) { GetViewport().SetInputAsHandled(); Close(); return; }
        if (key.Keycode is Key.Space or Key.Enter or Key.KpEnter) { GetViewport().SetInputAsHandled(); Next(); }
    }

    public override void _ExitTree()
    {
        _portraitMaterial?.Dispose();
        _text.Dispose();
    }
}
