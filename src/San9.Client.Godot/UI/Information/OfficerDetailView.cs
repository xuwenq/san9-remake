using Godot;
using San9.Application.Presentation;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>Officer browser presentation; navigation and selected identity are owned by the application state.</summary>
public partial class OfficerDetailView : FixedPage, IInformationPage, IModalInputRouter
{
    protected override Color PageBackground => Colors.Black;
    public OfficerDetailState State { get; init; } = null!;
    public Func<int, OfficerDetailData> Read { get; init; } = null!;
    public Func<int, string> ReadName { get; init; } = null!;
    public Action<int> OpenTreasures { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public Action<int> CurrentChanged { get; init; } = null!;
    public Action Closed { get; init; } = null!;
    private readonly GameTextPresenter _text = new();
    private OfficerDetailData _data = null!;
    private Control _body = null!;
    private Control? _overlay;
    private readonly List<DetailNameButton> _names = [];
    private SkinnedScrollBar _scroll = null!;
    private DetailActionButton _status = null!, _tactics = null!, _treasure = null!;
    private bool _refreshing;
    private GameMessageBar _message = null!;
    private DetailActionButton? _hintButton;

    public override void _Ready()
    {
        Size = new(1024, 768); MouseFilter = MouseFilterEnum.Stop;
        for (int row = 0; row < OfficerDetailState.VisibleRows; row++)
        {
            int slot = row;
            var button = new DetailNameButton { Textures = Textures, Position = new(907, 124 + row * 20), Size = new(64,16) };
            button.MouseEntered += () =>
            {
                int index = State.Offset + slot;
                if (index < State.Candidates.Length) { State.PointAt(State.Candidates[index]); RefreshNames(); }
            };
            button.Pressed += () => Activate(State.Candidates[State.Offset + slot]);
            AddChild(button); _names.Add(button);
        }
        _scroll = new SkinnedScrollBar { Skin = ScrollBarSkin.FromCatalog(Textures), Position = new(975,124), Size = new(16,358), ContextRequested = Closed };
        AddChild(_scroll);
        _scroll.Range.Page = OfficerDetailState.VisibleRows;
        _scroll.Range.MaxValue = Math.Max(OfficerDetailState.VisibleRows, State.Candidates.Length);
        _scroll.Range.MouseEntered += ClearNameFocus;
        _scroll.Up.MouseEntered += ClearNameFocus; _scroll.Down.MouseEntered += ClearNameFocus;
        _scroll.Range.ValueChanged += value => { if (!_refreshing) { State.Scroll((int)value); RefreshNames(); } };
        _message = new GameMessageBar { Textures = Textures }; AddChild(_message);
        _treasure = Action("宝物", "treasure", new(888,533), new(120,40), ShowTreasures, hint: "officer-detail-treasures");
        _status = Action("状态", "tab", new(888,585), new(120,40), () => SelectPage(OfficerDetailPage.Status), hint: "officer-detail-status");
        _tactics = Action("兵法", "tab", new(888,629), new(120,40), () => SelectPage(OfficerDetailPage.Tactics), hint: "officer-detail-tactics");
        Action("关闭", "close", new(875,687), new(108,44), Closed, hint: "detail-close");
        Icon("close-icon",new(964,56), Closed);
        Icon("help",new(934,33), ShowHelp);
        RefreshNames(); RefreshBody();
    }

    private void ClearNameFocus() { State.ClearFocus(); RefreshNames(); }
    public void RefreshData() { _scroll.Range.MaxValue = Math.Max(OfficerDetailState.VisibleRows, State.Candidates.Length); RefreshNames(); RefreshBody(); }
    private void Activate(int id) { State.Activate(id); CurrentChanged(id); RefreshNames(); RefreshBody(); }
    private void SelectPage(OfficerDetailPage page) { State.SelectPage(page); RefreshBody(); }
    private DetailActionButton Action(string title, string role, Vector2 position, Vector2 size, Action action, Control? parent = null, string? hint = null)
    {
        var button = new DetailActionButton { Title = title, Role = role, Textures = Textures, Position = position, Size = size };
        button.MouseEntered += ClearNameFocus;
        if (hint is not null)
        {
            button.HintRole = hint;
            button.MouseEntered += () => { _hintButton = button; RefreshHint(); };
            button.MouseExited += () => { if (_hintButton == button) _hintButton = null; RefreshHint(); };
        }
        button.Pressed += action; (parent ?? this).AddChild(button); return button;
    }
    private void RefreshHint()
    {
        string role = _hintButton?.HintRole ?? "officer-detail";
        if (_hintButton == _treasure && _treasure.Disabled) role = "officer-detail-treasures-empty";
        _message.SetMessage(Texts.ResolveRich(StrategyHintText.Key(role)), _hintButton is null || !_hintButton.Disabled);
    }
    private void Icon(string role, Vector2 position, Action action)
    {
        var button = new TextureButton { Position = position, TextureNormal = Textures.Get("detail-"+role, this), TextureHover = Textures.Get("detail-"+role+"-1", this), TexturePressed = Textures.Get("detail-"+role+"-2", this) };
        button.MouseEntered += ClearNameFocus;
        button.Pressed += action; AddChild(button);
    }
    private Label Label(string value, Rect2 rect, int fontSize = 16, HorizontalAlignment alignment = HorizontalAlignment.Left, Control? parent = null, Color? color = null)
    {
        var label = new Label { Text = value, Position = rect.Position, Size = rect.Size, ClipText = true, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = alignment, MouseFilter = MouseFilterEnum.Ignore };
        (parent ?? _body).AddChild(label);
        _text.Apply(label, GameTextStyles.CatalogRow with { FontSize = fontSize, Foreground = color ?? new Color("f0f0f0") });
        return label;
    }
    private void RefreshNames()
    {
        _refreshing = true;
        for (int i = 0; i < _names.Count; i++)
        {
            int index = State.Offset + i;
            _names[i].Visible = index < State.Candidates.Length;
            if (_names[i].Visible) _names[i].Bind(ReadName(State.Candidates[index]), State.FocusedId == State.Candidates[index]);
        }
        _scroll.Visible = State.Candidates.Length > OfficerDetailState.VisibleRows;
        _scroll.Range.Value = State.Offset; _scroll.UpdateArrows(); _refreshing = false;
    }
    private void RefreshBody()
    {
        _data = Read(State.CurrentId);
        if (_body is not null) { RemoveChild(_body); _body.QueueFree(); }
        _body = new Control { MouseFilter = MouseFilterEnum.Ignore }; AddChild(_body);
        Label("武将情报",new(108,50,112,28),24,HorizontalAlignment.Center);
        Label(_data.Name,new(232,50,196,28),24,HorizontalAlignment.Center);
        var portrait = new AsyncPortrait { Service = Service, Role = _data.PortraitRole, IsDeceased = () => _data.IsDeceased, Position = new(82,102), Size = new(273,408), Stretch = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore };
        _body.AddChild(portrait);
        _body.AddChild(new PortraitCornerOverlay { Textures = Textures, MouseFilter = MouseFilterEnum.Ignore });
        _body.AddChild(new OfficerAbilityRadar { Abilities = _data.RadarAbilities, Textures = Textures,
            Layout = OfficerAbilityRadarLayout.Detail, Position = new(458,143) });
        string[] names = ["统率","武力","智力","政治"];
        for (int i = 0; i < 4; i++)
        {
            Label(names[i],new(704,131+i*32,48,24),16,HorizontalAlignment.Center);
            Label(_data.AbilityValues[i],new(758,131+i*32,80,24),16,HorizontalAlignment.Center);
        }
        if (State.Page == OfficerDetailPage.Status)
        {
            int[] xs = [98,290,482,674];
            for (int column = 0; column < _data.Fields.Length; column++)
            for (int row = 0; row < _data.Fields[column].Length; row++)
            {
                int x=xs[column], y=532+32*row, labelWidth=column==3?80:64;
                var field=_data.Fields[column][row];
                Label(field.Label,new(x,y,labelWidth,24),16,HorizontalAlignment.Center);
                Label(field.Value,new(x+labelWidth+8,y,column switch{0=>100,3=>92,_=>88},24),16,HorizontalAlignment.Center);
            }
            Label("列传",new(400,376,64,24),16,HorizontalAlignment.Center);
            var biography = new GameRichTextLabel { Position = new(410,410), Size = new(416,84), Textures = Textures };
            _body.AddChild(biography); biography.Present(BiographyText(_data.Biography), GameTextStyles.CatalogRow);
            biography.AutowrapMode=TextServer.AutowrapMode.Arbitrary;
            if (_data.Relations.Length > 0)
            {
                string summary = string.Join("　", _data.Relations.Select(relation => relation.Text));
                var relations = Label(summary, new(100, 714, 752, 24), 15);
                if (relations.LabelSettings.Font.GetStringSize(summary, fontSize: 15).X > relations.Size.X)
                {
                    relations.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                    relations.TooltipText = summary;
                    relations.MouseFilter = MouseFilterEnum.Pass;
                }
            }
        }
        else
        {
            Label("兵法",new(400,364,52,24),16,HorizontalAlignment.Center);
            for(int i=0;i<_data.Tactics.Length;i++)
            {
                var group=_data.Tactics[i];int y=396+32*i;
                Color? tierColor=group.CapTier switch
                {
                    OfficerTacticCapTier.Green=>new Color("56e05a"),
                    OfficerTacticCapTier.Orange=>new Color("ff9f2e"),
                    OfficerTacticCapTier.Red=>new Color("ff5252"),
                    _=>null
                };
                var nameLabel=Label(group.Name,new(402,y,52,24),16,HorizontalAlignment.Center,color:tierColor);
                if(tierColor is not null && nameLabel.LabelSettings is { } settings)
                {
                    // Label has no bold flag; a FontVariation emboldens the same theme font.
                    var boldSettings=(LabelSettings)settings.Duplicate();
                    boldSettings.Font=new FontVariation{BaseFont=settings.Font,VariationEmbolden=0.5f};
                    nameLabel.LabelSettings=boldSettings;
                }
                Label(group.Proficiency.ToString(),new(462,y,48,24),16,HorizontalAlignment.Center);
                for(int j=0;j<group.Tactics.Length;j++)
                {
                    var tactic=group.Tactics[j];
                    var tacticLabel=Label(tactic.Name,new(518+72*j,y,68,24),16,HorizontalAlignment.Center,
                        color:tactic.IntervalReduced?new Color("ffd966"):new Color(tactic.Available?"f0f0f0":"a4a4a4"));
                    if(tactic.IntervalReduced)
                    {
                        // 高亮：特性/个性化缩短了该兵法的发动间隔。
                        if(tacticLabel.LabelSettings is { } tacticSettings)
                        {
                            var bold=(LabelSettings)tacticSettings.Duplicate();
                            bold.Font=new FontVariation{BaseFont=tacticSettings.Font,VariationEmbolden=0.5f};
                            tacticLabel.LabelSettings=bold;
                        }
                        if(tactic.BaseInterval is int baseInterval && tactic.EffectiveInterval is int effectiveInterval)
                            tacticLabel.TooltipText=$"{tactic.Name}：发动间隔 {effectiveInterval} 天（原 {baseInterval} 天）";
                        tacticLabel.MouseFilter=MouseFilterEnum.Pass;
                    }
                }
            }
            // 特性：在立绘下方框内逐行显示（特性名加粗按档位着色 + 效果说明）。
            if(_data.TraitEntries.Length>0)
            {
                Label("武将特性",new(166,532,104,24),16,HorizontalAlignment.Center);
                var traitsBox=new VBoxContainer{Position=new(94,562),Size=new(248,166),MouseFilter=MouseFilterEnum.Ignore};
                traitsBox.AddThemeConstantOverride("separation",4);
                _body.AddChild(traitsBox);
                foreach(var trait in _data.TraitEntries)
                {
                    Color color=trait.Tier switch
                    {
                        0=>new Color("ff5252"),
                        1=>new Color("ff9f2e"),
                        _=>new Color("56e05a")
                    };
                    string effects=trait.Effects.Length>0?"："+trait.Effects:"";
                    string markup=$"[color=#{color.ToHtml(false)}][b]{trait.Name}[/b][/color]{effects}";
                    var traitLabel=new GameRichTextLabel
                    {
                        Textures=Textures, FitContent=true, ScrollActive=false,
                        AutowrapMode=TextServer.AutowrapMode.WordSmart,
                        SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,
                        MouseFilter=MouseFilterEnum.Pass,
                    };
                    traitsBox.AddChild(traitLabel);
                    traitLabel.Present(markup,GameTextStyles.CatalogRow with{FontSize=14,Foreground=new Color("f0f0f0")});
                }
            }
        }
        _status.Selected=State.Page==OfficerDetailPage.Status; _tactics.Selected=State.Page==OfficerDetailPage.Tactics;
        _treasure.Disabled=_data.Treasures.Length==0;
        RefreshHint();
        QueueRedraw();
    }
    private void CloseOverlay()
    {
        if (_overlay is null) return;
        RemoveChild(_overlay); _overlay.QueueFree(); _overlay=null;
    }
    private Control Overlay()
    {
        CloseOverlay();
        _overlay=new Panel { Position=new(260,190),Size=new(520,390),MouseFilter=MouseFilterEnum.Stop };
        _overlay.AddThemeStyleboxOverride("panel",new StyleBoxFlat { BgColor=new Color("241e13"),BorderColor=new Color("a08b48"),BorderWidthLeft=2,BorderWidthRight=2,BorderWidthTop=2,BorderWidthBottom=2 });
        ModalStack.Find(this)?.Register(_overlay);
        AddChild(_overlay);return _overlay;
    }
    private void ShowHelp()
    {
        var panel=Overlay();
        Label("武将情报",new(20,12,480,36),24,parent:panel);
        Label("单击右侧姓名或按回车切换武将。\n上下键移动名单焦点，滚轮翻阅名单。\n状态、兵法页在切换武将后保持。\n宝物显示当前武将持有的可见宝物。\nEsc 或右键返回。",new(24,68,472,230),18,parent:panel);
        Action("关闭","close",new(206,330),new(108,44),CloseOverlay,panel);
    }
    private void ShowTreasures()
    {
        if (_data.Treasures.Length > 0) OpenTreasures(State.CurrentId);
    }
    public override void _Input(InputEvent input)
    {
        if(!IsVisibleInTree())return;
        if(input is InputEventKey {Pressed:true,Keycode:Key.Escape} || input is InputEventMouseButton {Pressed:true,ButtonIndex:MouseButton.Right})
        { GetViewport().SetInputAsHandled(); if(_overlay is not null)CloseOverlay();else Closed();return; }
        if(_overlay is not null)return;
        if(input is InputEventMouseButton {Pressed:true} mouse && new Rect2(872,72,152,460).HasPoint(GetLocalMousePosition()) && mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {State.Scroll(State.Offset+(mouse.ButtonIndex==MouseButton.WheelDown?1:-1));GetViewport().SetInputAsHandled();RefreshNames();}
        if(input is not InputEventKey {Pressed:true} key)return;
        if(key.Keycode is Key.Up or Key.Down)
        {State.MoveFocus(key.Keycode==Key.Down?1:-1);GetViewport().SetInputAsHandled();RefreshNames();}
        else if(key.Keycode==Key.Enter && State.FocusedId is int id)
        {GetViewport().SetInputAsHandled();Activate(id);}
    }
    private void Tile(string role,Rect2 rect)
    {
        new DetailSkinPainter(this, Textures).Tile(role, rect);
    }
    private void Strip(string role,Rect2 rect)
    {
        new DetailSkinPainter(this, Textures).Strip(role, rect);
    }
    private void Panel(Rect2 r)
    {
        new DetailSkinPainter(this, Textures).Panel(r);
    }
    /// <summary>Catalog biographies carry hard line breaks sized for the original text box.
    /// Drop the single breaks so the text reflows to the panel width with equal side margins;
    /// blank-line paragraph breaks are kept.</summary>
    private static string BiographyText(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text.Replace("\r\n", "\n"), "(?<!\n)\n(?!\n)", "");
    /// <summary>Nine-slice the square portrait frame so it can wrap a 2:3 portrait.</summary>
    private void DrawPortraitFrame(Rect2 rect, float inset = 17)
    {
        var tex = Textures.Get("detail-portrait-frame", this);
        float w = tex.GetWidth(), h = tex.GetHeight();
        float innerW = rect.Size.X - inset * 2, innerH = rect.Size.Y - inset * 2;
        void Part(Rect2 dest, Rect2 src) => DrawTextureRectRegion(tex, dest, src);
        Part(new(rect.Position, new(inset, inset)), new(0, 0, inset, inset));
        Part(new(rect.Position + new Vector2(rect.Size.X - inset, 0), new(inset, inset)), new(w - inset, 0, inset, inset));
        Part(new(rect.Position + new Vector2(0, rect.Size.Y - inset), new(inset, inset)), new(0, h - inset, inset, inset));
        Part(new(rect.Position + new Vector2(rect.Size.X - inset, rect.Size.Y - inset), new(inset, inset)), new(w - inset, h - inset, inset, inset));
        Part(new(rect.Position + new Vector2(inset, 0), new(innerW, inset)), new(inset, 0, w - inset * 2, inset));
        Part(new(rect.Position + new Vector2(inset, rect.Size.Y - inset), new(innerW, inset)), new(inset, h - inset, w - inset * 2, inset));
        Part(new(rect.Position + new Vector2(0, inset), new(inset, innerH)), new(0, inset, inset, h - inset * 2));
        Part(new(rect.Position + new Vector2(rect.Size.X - inset, inset), new(inset, innerH)), new(w - inset, inset, inset, h - inset * 2));
    }
    public override void _Draw()
    {
        if(_data is null)return;
        DrawTexture(Textures.Get("detail-background", this),Vector2.Zero);
        DrawTextureRectRegion(Textures.Get("detail-list-top", this),new(872,72,152,352),new(0,0,152,352));
        DrawTexture(Textures.Get("detail-list-bottom", this),new(872,424));
        Strip("title",new(56,34,568,60));Strip("name",new(232,50,196,28));
        DrawPortraitFrame(new(78,99,280,413));
        Panel(new(380,99,488,249));DrawTexture(Textures.Get("detail-radar-background", this),new(410,108));
        for(int i=0;i<4;i++){Strip("label",new(704,131+i*32,48,24));Strip("field",new(758,131+i*32,80,24));}
        if(State.Page==OfficerDetailPage.Status)
        {
            Panel(new(78,520,790,220));Panel(new(380,352,488,160));
            DrawTextureRect(Textures.Get("detail-biography-field", this),new(396,400,444,100),false);
            int[] xs=[98,290,482,674];
            for(int column=0;column<4;column++)
            for(int row=0;row<_data.Fields[column].Length;row++)
            {int x=xs[column],y=532+32*row,w=column==3?80:64;Strip("label",new(x,y,w,24));Strip("field",new(x+w+8,y,column switch{0=>100,3=>92,_=>88},24));}
            foreach(int x in new[]{282,474,666})DrawLine(new(x,528),new(x,708),new Color("79683e"));
            Strip("label",new(400,376,64,24));
            if (_data.Relations.Length > 0) Strip("field",new(98,714,754,24));
        }
        else
        {
            Panel(new(380,356,488,384));DrawTextureRect(Textures.Get("detail-tactics-field", this),new(392,392,452,336),false);Strip("label",new(400,364,52,24));
            if(_data.TraitEntries.Length>0){Panel(new(78,520,280,220));Strip("label",new(166,532,104,24));}
            for(int i=0;i<9;i++)
            {int y=396+32*i;Strip("tactic-category",new(402,y,52,24));Strip("field",new(462,y,48,24));
                for(int j=0;j<_data.Tactics[i].Tactics.Length;j++)DrawTexture(Textures.Get($"detail-tactic-{i}"+(_data.Tactics[i].Tactics[j].Available?"":"-1"), this),new(518+72*j,y));}
        }
    }
    public override void _ExitTree()=>_text.Dispose();
}

/// <summary>Portrait frame geometry measured from the original 武将情报 page; the nine-slice body sits
/// behind the artwork while its four corner ornaments must stay above it, so the overlay redraws them.</summary>
public sealed partial class PortraitCornerOverlay : Control
{
    public TextureScope Textures { get; init; } = null!;
    public static readonly Rect2 Frame = new(78, 99, 280, 413);
    public Rect2 Bounds { get; init; } = Frame;
    public override void _Draw()
    {
        var tex = Textures.Get("detail-portrait-frame", this);
        float w = tex.GetWidth(), h = tex.GetHeight();
        var r = Bounds;
        DrawTextureRectRegion(tex, new(r.Position, new(17, 17)), new(0, 0, 17, 17));
        DrawTextureRectRegion(tex, new(new(r.End.X - 17, r.Position.Y), new(17, 17)), new(w - 17, 0, 17, 17));
        DrawTextureRectRegion(tex, new(new(r.Position.X, r.End.Y - 17), new(17, 17)), new(0, h - 17, 17, 17));
        DrawTextureRectRegion(tex, new(new(r.End.X - 17, r.End.Y - 17), new(17, 17)), new(w - 17, h - 17, 17, 17));
    }
}

public partial class DetailActionButton : BaseButton
{
    public string? HintRole {get;set;}
    public string Title {get;init;}="";
    public string Role {get;init;}="";
    public TextureScope Textures {get;init;}=null!;
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; if (_label is not null) Refresh(); }
    }
    private readonly GameTextPresenter _text=new();
    private Label _label=null!;
    public override void _Ready()
    {
        _label=new Label {Text=Title,Size=Size,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,MouseFilter=MouseFilterEnum.Ignore};AddChild(_label);
        ButtonVisualRefresh.Connect(this, Refresh);
        Refresh();
    }
    private void RefreshText()
    {
        bool pressed = !Disabled && (Selected || ButtonPressed);
        bool highlighted = IsHovered() || HasFocus();
        _label.Position = pressed ? new(2,2) : Vector2.Zero;
        _text.Apply(_label, GameTextStyles.Button(Role == "treasure" ? GameButtonTextRole.Facilities : GameButtonTextRole.MapMode,
            highlighted, pressed, Disabled) with { FontSize = 20 });
    }
    private (bool Disabled, bool Selected, bool Pressed, bool Hovered, bool Focused)? _visual;
    private void Refresh()
    {
        var state = (Disabled, Selected, ButtonPressed, IsHovered(), HasFocus());
        if (_visual == state) return;
        _visual = state; RefreshText(); QueueRedraw();
    }
    public override void _Draw()
    {
        Refresh();
        int frame=Disabled?3:Selected||ButtonPressed?2:IsHovered()||HasFocus()?1:0;
        if(Role is "tab" or "treasure" or "chronicle-input")DrawTexture(Textures.Get("detail-button-shadow", this),Vector2.Zero);
        DrawTexture(Textures.Get("detail-"+Role+(frame==0?"":$"-{frame}"), this),Role is "tab" or "treasure" or "chronicle-input" ? new(4,4) : Vector2.Zero);
    }
    public override void _ExitTree()=>_text.Dispose();
}

public partial class DetailNameButton : BaseButton
{
    public TextureScope Textures {get;init;}=null!;
    private readonly GameTextPresenter _text=new();private Label _label=null!;private bool _focused;
    public override void _Ready()
    {FocusMode=FocusModeEnum.None;_label=new Label {Size=Size,VerticalAlignment=VerticalAlignment.Center,MouseFilter=MouseFilterEnum.Ignore,ClipText=true};AddChild(_label);_text.Apply(_label,GameTextStyles.CatalogRow);ButtonVisualRefresh.Connect(this, Refresh);}
    public void Bind(string name, bool focused)
    {
        if (_label.Text == name && _focused == focused) return;
        _label.Text = name; _focused = focused; QueueRedraw();
    }
    private bool _pressed;
    private void Refresh()
    {
        if (_pressed == ButtonPressed) return;
        _pressed = ButtonPressed; _label.Position = _pressed ? new(2,2) : Vector2.Zero; QueueRedraw();
    }
    public override void _Draw()
    {
        Refresh();
        int frame=ButtonPressed?2:_focused?1:0;
        string suffix=frame==0?"":$"-{frame}";
        DrawTexture(Textures.Get("roster-row-left"+suffix, this),Vector2.Zero);
        var middle = Textures.Get("roster-row-middle" + suffix, this);
        for (float x = 8; x < Size.X - 8; x += middle.GetWidth())
        {
            float width = Math.Min(middle.GetWidth(), Size.X - 8 - x);
            DrawTextureRectRegion(middle, new(x, 0, width, 16), new(0, 0, width, 16));
        }
        DrawTexture(Textures.Get("roster-row-right"+suffix, this),new(Size.X-8,0));
    }
    public override void _ExitTree()=>_text.Dispose();
}
