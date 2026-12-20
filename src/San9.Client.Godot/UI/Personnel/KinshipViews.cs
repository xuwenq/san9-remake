using System.Collections.Immutable;
using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>
/// 亲属系统的正式页面。皮肤、木纹内衬、标题牌、关闭按钮和按钮底图全部复用小兵培养的
/// <see cref="TraineeWindow"/> 体系，不另画一套临时 PanelContainer。页面只读
/// <see cref="KinshipOverview"/>，所有写操作仍交给 <see cref="GameSession"/> 的公开指令。
/// </summary>
public abstract partial class KinshipWindow : TraineeWindow
{
    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    protected override string TitleKey => "kinship.title";
    protected override bool UseReferenceFrameOrigin => true;
    protected override string TitlePlateRole => "kinship-ui-plaque_gold";
    protected override string CloseRole => "kinship-ui-close_round";
    // 亲属页专用前景色：从当日参考 home.png 笔画中心采样取主色（象牙 f4e5ca / 暖灰棕 b4a995 / 君主观 ceb58d / 菱形金字 d2b68a），
    // 描边由默认深绿改为深棕 3a2a1a；只覆写亲属侧，TraineeControls 默认色与小兵培养页不受影响。
    protected static readonly Color KinIvory = new("f4e5ca");
    protected static readonly Color KinLo = new("b4a995");
    protected static readonly Color KinRuler = new("ceb58d");
    protected static readonly Color KinGlyph = new("d2b68a");
    private static readonly Color KinEdge = new("3a2a1a");
    protected override GameTextStyle TitleStyle => base.TitleStyle with { Foreground = KinIvory, EffectColor = KinEdge };
    protected override GameTextStyle BodyStyle => base.BodyStyle with { Foreground = KinLo, EffectColor = KinEdge };
    protected override GameTextStyle SubtitleStyle => base.SubtitleStyle with { Foreground = KinLo, EffectColor = KinEdge };
    protected override GameTextStyle HeadingStyle => base.HeadingStyle with { Foreground = KinIvory, EffectColor = KinEdge };
    protected override string CloseHoverRole => "kinship-ui-close_round";
    protected override Rect2 TitlePlateRect() => RefRect(FrameBounds.Position.X + 48, FrameBounds.Position.Y + 42, 380, 61);
    protected override Rect2 TitleTextRect() => RefRect(FrameBounds.Position.X + 48, FrameBounds.Position.Y + 45, 380, 56);
    protected override Rect2 CloseRect() => RefRect(FrameBounds.End.X - 52, FrameBounds.Position.Y + 49, 24, 24);

    /// <summary>关闭钮整块位图：含金环、红体与紧邻红角饰，从参考图 1:1 贴回；「关闭」字已烘在位图内。</summary>
    protected void CloseCluster(Rect2 rect, Action action)
    {
        var button = new TextureButton
        {
            Position = rect.Position, Size = rect.Size, IgnoreTextureSize = true,
            StretchMode = TextureButton.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Stop,
            TextureNormal = Textures.Get("kinship-ui-home_close", this)
        };
        button.Pressed += action;
        AddChild(button);
    }

    protected void ArtButton(string role, Rect2 rect, string title, Action pressed, int fontSize = 18) =>
        AddChild(KinshipChrome.Action(Textures, rect, title, fontSize, pressed,
            primary: role.Contains("green", StringComparison.Ordinal),
            cancel: role.Contains("red", StringComparison.Ordinal) || title == "取消"));

    /// <summary>结义/配偶/子女三页共用正式包的左页签；只切页，不改数据。</summary>
    protected void SectionTabs(string current, Action sworn, Action marriage, Action children)
    {
        (string Title, Action Action)[] tabs =
            [("结义", sworn), ("配偶", marriage), ("子女", children)];
        int[] xs = [214, 385, 556];
        for (int i = 0; i < tabs.Length; i++)
        {
            var rect = OutlineSectionTabs ? RefRect(xs[i], 270, 153, 50) : RefRect(xs[i], 271, 153, 51);
            bool active = tabs[i].Title == current;
            if (OutlineSectionTabs)
            {
                // 参考图里非当前页签是「石墙透底 + 外框 + 只在上/左/右出现的内线」，当前页签才有木纹洗底与底部 2px 金线。
                if (active) TintPlate("kinship-ui-tab_on", rect, new Color(0.641f, 0.640f, 0.404f));
                HairlineBox(rect, new Color("7e6d58"));
                float px = RefSize(0, 1).Y;
                float inset = RefSize(4, 4).X;
                var inner = rect.Position + new Vector2(inset, inset);
                var innerSize = rect.Size - new Vector2(inset * 2, inset * 2);
                Hairline(new Rect2(inner, new Vector2(innerSize.X, px)), new Color("937c62"));
                Hairline(new Rect2(inner, new Vector2(px, innerSize.Y)), new Color("937c62"));
                Hairline(new Rect2(inner + new Vector2(innerSize.X - px, 0), new Vector2(px, innerSize.Y)),
                    new Color("937c62"));
                if (active)
                    Hairline(new Rect2(rect.Position + new Vector2(RefSize(3, 0).X, rect.Size.Y - px * 2),
                        new Vector2(rect.Size.X - RefSize(6, 0).X, px * 2)), new Color("d6a871"));
            }
            else
                Plate(active ? "kinship-ui-tab_on" : "kinship-ui-tab_off", rect);
            var button = new Button
            {
                Text = tabs[i].Title, Flat = true, Position = rect.Position,
                Size = rect.Size, MouseFilter = MouseFilterEnum.Stop, FocusMode = FocusModeEnum.None
            };
            foreach (string state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
                button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
            button.AddThemeColorOverride("font_color", new Color("f2e0bd"));
            button.AddThemeColorOverride("font_hover_color", new Color("fff4d6"));
            button.AddThemeFontSizeOverride("font_size", OutlineSectionTabs ? 16 : 17);
            Action action = tabs[i].Action;
            button.Pressed += action;
            AddChild(button);
        }
        At($"{PersonName(Overview.RulerName, Overview.RulerNameKey)} · {FamilyName()}",
            FamilyLabelRect(), SubtitleStyle with { FontSize = OutlineSectionTabs ? 15 : 14 })
            .HorizontalAlignment = HorizontalAlignment.Right;
    }

    /// <summary>设计稿的页签/次级按钮是「石墙透底 + 内外双线框」，不是木纹实底；子女页按这个走。</summary>
    protected virtual bool OutlineSectionTabs => false;

    /// <summary>君主当前据点名；缺失时返回空串。</summary>
    protected string CityName() => Overview.RulerCityKey is { } key ? TraineeCopy.Of(Texts, key) : "";

    /// <summary>一条实色细线；厚度按 1 设计像素换算，避免 1687→1024 的缩放把线吃掉。</summary>
    protected void Hairline(Rect2 rect, Color color) =>
        AddChild(new ColorRect
        {
            Position = rect.Position, Size = rect.Size, Color = color, MouseFilter = MouseFilterEnum.Ignore
        });

    /// <summary>四边框线；inset 为逻辑像素，用于设计稿的内外双线。</summary>
    protected void HairlineBox(Rect2 rect, Color color, float inset = 0f)
    {
        float t = RefSize(0, 1).Y; // 1 设计单位＝0.607 逻辑 px，刚好落成屏幕 1px
        var p = rect.Position + new Vector2(inset, inset);
        var s = rect.Size - new Vector2(inset * 2, inset * 2);
        if (s.X <= t * 2 || s.Y <= t * 2) return;
        Hairline(new Rect2(p, new Vector2(s.X, t)), color);
        Hairline(new Rect2(p + new Vector2(0, s.Y - t), new Vector2(s.X, t)), color);
        Hairline(new Rect2(p, new Vector2(t, s.Y)), color);
        Hairline(new Rect2(p + new Vector2(s.X - t, 0), new Vector2(t, s.Y)), color);
    }

    /// <summary>半透明色块：深色内嵌条、按钮浅洗底，不额外占贴图。</summary>
    protected void Wash(Rect2 rect, Color color) =>
        AddChild(new ColorRect
        {
            Position = rect.Position, Size = rect.Size, Color = color, MouseFilter = MouseFilterEnum.Ignore
        });

    /// <summary>与 PanelInset 同构，但按当日效果图的实测均值做整体增益。</summary>
    protected void TintPanel(Rect2 rect, string role, Color tint)
    {
        PanelInset(rect, role).Modulate = tint;
    }

    /// <summary>带增益的底图：正式包切图整体比当日效果图暗一档，按参考均值补回来。</summary>
    protected void TintPlate(string role, Rect2 rect, Color tint)
    {
        if (!Textures.Assets.ContainsKey(role)) return;
        AddChild(new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            Position = rect.Position, Size = rect.Size, Modulate = tint,
            Texture = Textures.Get(role, this), MouseFilter = MouseFilterEnum.Ignore
        });
    }

    /// <summary>次级按钮：参考图是浅色透明洗底 + 内外双线框，文字压在框内。</summary>
    protected void GhostButton(string title, Rect2 rect, Action pressed, int fontSize = 16)
    {
        // 实测参考图按钮内部就是木纹本身，没有浅色洗底；只有内外两道细框。
        HairlineBox(rect, new Color("816c54"));
        HairlineBox(rect, new Color("94815e"), RefSize(4, 4).X);
        var button = new Button
        {
            Text = title, Position = rect.Position, Size = rect.Size, Flat = true,
            MouseFilter = MouseFilterEnum.Stop, FocusMode = FocusModeEnum.None
        };
        foreach (string state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        button.AddThemeColorOverride("font_color", new Color("f2ead6"));
        button.AddThemeColorOverride("font_hover_color", new Color("fff7e0"));
        button.AddThemeColorOverride("font_pressed_color", new Color("d8c49a"));
        button.AddThemeFontSizeOverride("font_size", fontSize);
        button.Pressed += pressed;
        AddChild(button);
    }

    /// <summary>筛选芯片：实色木底 + 细框；选中项底色更亮、文字转深。</summary>
    protected void Chip(Rect2 rect, string label, bool selected, int fontSize)
    {
        // 实测选中/未选中都是暗木底，差别只在描边亮度；文字统一象牙白。
        Wash(rect, selected ? new Color("5c422b") : new Color("5f402c"));
        HairlineBox(rect, new Color("dfae70"));
        At(label, new Rect2(rect.Position - new Vector2(0, RefSize(0, 2).Y), rect.Size),
            BodyStyle with { FontSize = fontSize, Foreground = new Color("ece3c9") })
            .HorizontalAlignment = HorizontalAlignment.Center;
    }

    /// <summary>小标签（待决/婴儿等）：半透明色底 + 细框，文字居中。</summary>
    protected void Tag(Rect2 rect, string label, Color fill, Color border, Color text, int fontSize)
    {
        Wash(rect, fill);
        HairlineBox(rect, border);
        At(label, rect, BodyStyle with { FontSize = fontSize, Foreground = text })
            .HorizontalAlignment = HorizontalAlignment.Center;
    }

    /// <summary>孕期进度：暗轨 + 上下金线 + 实心进度条 + 当前位置与末端两枚竖标。</summary>
    protected void ProgressTrack(Rect2 bar, int progress)
    {
        Wash(bar, new Color("1f1b16"));
        float t = RefSize(0, 1).Y;
        Hairline(new Rect2(bar.Position, new Vector2(bar.Size.X, t)), new Color("837356"));
        Hairline(new Rect2(bar.Position + new Vector2(0, bar.Size.Y - t), new Vector2(bar.Size.X, t)), new Color("837356"));
        if (progress > 0)
        {
            float p = Math.Clamp(progress, 0, PregnancyRecord.BirthXun) / (float)PregnancyRecord.BirthXun;
            Wash(new Rect2(bar.Position + new Vector2(t, t), new Vector2(bar.Size.X * p, bar.Size.Y - t * 2)),
                new Color("ae8051"));
            Hairline(new Rect2(new Vector2(bar.Position.X + bar.Size.X * p + RefSize(2, 0).X, bar.Position.Y - RefSize(0, 6).Y),
                new Vector2(RefSize(2, 0).X, bar.Size.Y + RefSize(0, 12).Y)), new Color("bfa06a"));
        }
        Hairline(new Rect2(new Vector2(bar.Position.X + bar.Size.X + RefSize(2, 0).X, bar.Position.Y - RefSize(0, 6).Y),
            new Vector2(RefSize(2, 0).X, bar.Size.Y + RefSize(0, 12).Y)), new Color("c8ad7a"));
    }
    /// <summary>右侧君主·家族名标签的参考矩形；页签布局不同的子类可覆写。</summary>
    protected virtual Rect2 FamilyLabelRect() => RefRect(1085, 225, 375, 38);

    protected string FamilyName() =>
        Overview.FamilyKey == 0 || Overview.RulerSurname.Length == 0
            ? "通用家族" : $"{Overview.RulerSurname}氏家族";

    /// <summary>参考主页副标题为「据点 · 家族」；据点取君主当前所在据点，缺失时只显示家族。</summary>
    protected string CityPrefix() => CityName() is { Length: > 0 } city ? $"{city} · " : "";

    protected string PersonName(string fallback, string? key) =>
        key is null ? fallback : TraineeCopy.Of(Texts, key);

    protected void RulerPortrait(Rect2 rect)
    {
        PortraitOrPlaceholder(rect, Overview.RulerPortrait, Overview.RulerId,
            PersonName(Overview.RulerName, Overview.RulerNameKey), "君主");
    }

    /// <summary>有正式家属图就按透明切图铺；没有真实图才把头像框做成木纹占位并写明原因。</summary>
    protected void PortraitOrPlaceholder(Rect2 rect, string? portraitKey, int personId, string name, string hint)
    {
        string? resolved = KinshipPortraits.Resolve(portraitKey);
        if (TraineePortrait.IdOf(resolved) >= 0)
        {
            // 立绘按框裁切：容器裁剪 + Cover，避免身高超过画框压到名牌和底部按钮。
            var clip = new Control
            {
                Position = rect.Position, Size = rect.Size, ClipContents = true, MouseFilter = MouseFilterEnum.Ignore
            };
            AddChild(clip);
            string? cutout = TraineeSpeechView.BustRole(Service, personId, resolved);
            Control portrait = cutout is { } role
                ? new TraineePortrait
                {
                    Service = Service, Role = role, Stretch = TextureRect.StretchModeEnum.KeepAspectCovered,
                    Size = rect.Size, CustomMinimumSize = rect.Size, MouseFilter = MouseFilterEnum.Ignore
                }
                : Portrait(resolved, personId, rect.Size);
            portrait.Position = Vector2.Zero;
            portrait.Size = rect.Size;
            clip.AddChild(portrait);
            return;
        }
        PanelInset(rect);
        var label = At($"{hint}\n临时头像", rect, BodyStyle with { FontSize = 16 });
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
    }

    protected TraineeSkinButton RowButton(Rect2 rect, string title, Action pressed, bool selected = false)
    {
        var button = SkinButton(rect, title, TraineeSkinButton.Variant.Pick, 14, pressed, selected);
        button.ZIndex = 10;
        return button;
    }

    protected TraineeChoiceList ChoiceList(Rect2 rect, IEnumerable<Control> items, int columns = 1)
    {
        var list = new TraineeChoiceList
        {
            Textures = Textures, Columns = columns, Items = [.. items],
            Position = rect.Position, Size = rect.Size
        };
        AddChild(list);
        return list;
    }

    protected TraineeSkinButton NavButton(Rect2 rect, string title, Action action, bool primary = false,
        bool selected = false, bool disabled = false)
    {
        var button = SkinButton(rect, title, primary ? TraineeSkinButton.Variant.Pick : TraineeSkinButton.Variant.Policy,
            14, action, selected);
        button.ZIndex = 10;
        if (disabled)
        {
            button.MouseFilter = Control.MouseFilterEnum.Ignore;
            button.FocusMode = Control.FocusModeEnum.None;
            button.Modulate = new Color(0.62f, 0.58f, 0.52f, 0.9f);
        }
        return button;
    }

    protected static string OnOff(bool value) => value ? "开" : "关";

    /// <summary>底部椭圆是窗口自带的返回位；用透明按钮只叠文字，避免矩形皮再盖一层造成错位。</summary>
    protected void BackButton(Action back)
    {
        var button = new Button
        {
            Text = "返回", Flat = true, Position = RefRect(1300, 1000, 140, 50).Position,
            Size = RefRect(1300, 1000, 140, 50).Size, MouseFilter = MouseFilterEnum.Stop
        };
        foreach (var state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
            button.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        button.AddThemeColorOverride("font_color", new Color("f0e6cf"));
        button.AddThemeColorOverride("font_hover_color", new Color("fff4d6"));
        button.AddThemeColorOverride("font_pressed_color", new Color("d8c49a"));
        button.AddThemeFontSizeOverride("font_size", 15);
        button.Pressed += back;
        AddChild(button);
    }

    protected string PersonList(ImmutableArray<KinshipPersonView> people) =>
        people.IsEmpty ? "（暂无）" : string.Join("、", people.Select(p => PersonName(p.Name, p.NameKey)));
}

/// <summary>结义/婚姻共用页：上方显示已有关系，下方列出当前可执行的候选人。</summary>
public partial class KinshipRelationView : KinshipWindow
{
    public string Mode { get; init; } = "sworn";
    public Action<int> Execute { get; init; } = _ => { };
    public Action<int>? MarriageConfirm { get; init; }
    public Action<int> Break { get; init; } = _ => { };
    public Action<int>? BreakConfirm { get; init; }
    public Action Back { get; init; } = () => { };
    public Action OpenSworn { get; init; } = () => { };
    public Action OpenMarriage { get; init; } = () => { };
    public Action OpenChildren { get; init; } = () => { };
    private KinshipPickerView? _picker;
    // 结义/配偶模式走整窗烘位图路径；其余页保留旧九宫格框体，不随本屏改动。
    protected override Rect2 FrameBounds => Mode == "sworn" || Mode == "marriage" ? new(108, 150, 1474, 970) : new(127, 146, 1433, 987);
    protected override string? BakedFrameRole => Mode == "sworn" ? "kinship-ui-frame_sworn" : Mode == "marriage" ? "kinship-ui-frame_mate" : null;
    protected override bool BakedFrameHasTitle => Mode == "sworn" || Mode == "marriage";
    protected override bool ShowClose => false;
    protected override string TitleOverride => Mode == "sworn" ? "结义" : "配偶";
    protected override string? Subtitle => null;
    protected override Rect2 FamilyLabelRect() => RefRect(1085, 278, 375, 38);

    protected override void Build()
    {
        Body.Visible = false;
        int remaining = Math.Max(0, 2 - Overview.SwornCount);
        SectionTabs(Mode == "sworn" ? "结义" : "配偶", OpenSworn, OpenMarriage, OpenChildren);
        At($"亲属 · {CityName()}", RefRect(560, 205, 250, 35), SubtitleStyle with { FontSize = 14 });
        if (Mode == "sworn")
        {
            PanelInset(RefRect(214, 370, 744, 558), "kinship-ui-texture_wood");
            HairlineBox(RefRect(214, 370, 744, 558), new Color("806c58"));
            PanelInset(RefRect(982, 370, 489, 558), "kinship-ui-texture_stone");
            HairlineBox(RefRect(982, 370, 489, 558), new Color("806c58"));
            At("义兄弟名册", RefRect(243, 390, 310, 42), HeadingStyle with { FontSize = 20 });
            Hairline(RefRect(240, 440, 690, 1), new Color("8a6a45"));
            At($"新增名额　余 {Math.Max(0, 2 - Overview.SwornCount)}",
                RefRect(690, 396, 240, 47), BodyStyle with { FontSize = 14 })
                .HorizontalAlignment = HorizontalAlignment.Right;
        }
        else
        {
            PanelInset(RefRect(214, 330, 428, 630), "kinship-ui-texture_stone");
            HairlineBox(RefRect(214, 330, 428, 630), new Color("806c58"));
            PanelInset(RefRect(668, 370, 804, 262), "kinship-ui-texture_wood");
            HairlineBox(RefRect(668, 370, 804, 262), new Color("806c58"));
            PanelInset(RefRect(668, 651, 804, 295), "kinship-ui-texture_stone");
            HairlineBox(RefRect(668, 651, 804, 295), new Color("806c58"));
        }

        if (Mode == "sworn")
        {
            for (int i = 0; i < 2; i++)
            {
                bool filled = i < Overview.Sworn.Length;
                var seat = RefRect(243, 483 + i * 157, 686, 137);
                Plate(filled ? "kinship-ui-oath_seat_filled" : "kinship-ui-oath_seat_empty", seat);
                Plate(filled ? "kinship-ui-seal_on" : "kinship-ui-seal_empty", RefRect(270, 522 + i * 157, 56, 56));
                At(i == 0 ? "一" : "二", RefRect(270, 522 + i * 157, 56, 56), TitleStyle with { FontSize = 13 })
                    .HorizontalAlignment = HorizontalAlignment.Center;
                string name = filled ? PersonName(Overview.Sworn[i].Name, Overview.Sworn[i].NameKey) : "席位空缺";
                At(name, RefRect(349, 508 + i * 157, 427, 48), TitleStyle with { FontSize = 17 });
                At(filled ? $"与{PersonName(Overview.RulerName, Overview.RulerNameKey)}已结义 · {CityName()}" : "可另择一人结义",
                    RefRect(349, 557 + i * 157, 405, 39), BodyStyle with { FontSize = 12 });
                if (filled)
                {
                    Plate("kinship-ui-tag_gold", RefRect(808, 530 + i * 157, 95, 35));
                    At("已结义", RefRect(808, 530 + i * 157, 95, 35), BodyStyle with { FontSize = 12 })
                        .HorizontalAlignment = HorizontalAlignment.Center;
                }
            }
        }
        else
        {
            var spouse = Overview.Spouses.FirstOrDefault();
            if (spouse is not null)
            {
                PortraitOrPlaceholder(RefRect(265, 368, 355, 532), spouse.PortraitKey, spouse.Id, spouse.Name, "配偶");
                Plate("kinship-ui-plaque_gold", RefRect(265, 905, 363, 51));
                At(PersonName(spouse.Name, spouse.NameKey), RefRect(265, 905, 363, 51), TitleStyle)
                    .HorizontalAlignment = HorizontalAlignment.Center;
            }
            else
            {
                At("尚无配偶", RefRect(249, 620, 358, 60), HeadingStyle)
                    .HorizontalAlignment = HorizontalAlignment.Center;
                At("可从右侧名册选择婚姻对象", RefRect(249, 686, 358, 40), BodyStyle with { FontSize = 13 })
                    .HorizontalAlignment = HorizontalAlignment.Center;
            }

            At("配偶名册", RefRect(698, 402, 315, 43), HeadingStyle with { FontSize = 20 });
            At($"可滚动查看全部配偶 ｜ 在列 {Overview.Spouses.Length} 人",
                RefRect(1030, 397, 405, 48), BodyStyle with { FontSize = 12 })
                .HorizontalAlignment = HorizontalAlignment.Right;
            for (int i = 0; i < Math.Min(2, Overview.Spouses.Length); i++)
            {
                var person = Overview.Spouses[i];
                var row = RefRect(698, 480 + i * 62, 720, 60);
                Plate(i % 2 == 0 ? "kinship-ui-list_row_odd" : "kinship-ui-list_row_even", row);
                At(PersonName(person.Name, person.NameKey), RefRect(710, 480 + i * 62, 260, 60),
                    TitleStyle with { FontSize = 17 });
                Plate("kinship-ui-eligible", RefRect(1038, 490 + i * 62, 120, 36));
                At($"忠诚 {person.Loyalty}", RefRect(1038, 490 + i * 62, 120, 36),
                    BodyStyle with { FontSize = 12 })
                    .HorizontalAlignment = HorizontalAlignment.Center;
                if (CityName() is { Length: > 0 } city)
                    At($"{city} · 在列", RefRect(1196, 480 + i * 62, 190, 60),
                        BodyStyle with { FontSize = 12, Foreground = new Color("c8b79a") })
                        .HorizontalAlignment = HorizontalAlignment.Right;
            }
            if (Overview.Spouses.Length == 0)
                At("尚无配偶，可从下方选择婚姻对象。", RefRect(698, 500, 650, 40), BodyStyle with { FontSize = 13, Foreground = new Color("b7a98c") });
            Plate("kinship-ui-scroll_track", RefRect(1418, 480, 22, 137));

            At("再娶", RefRect(698, 678, 300, 42), HeadingStyle with { FontSize = 20 });
            At("本君主累计计算", RefRect(1180, 684, 255, 34), BodyStyle with { FontSize = 13 })
                .HorizontalAlignment = HorizontalAlignment.Right;
            Rule(RefRect(698, 735, 774, 1));
            At("下次婚姻费用", RefRect(708, 762, 260, 34), BodyStyle with { FontSize = 13 });
            At($"{Overview.NextMarriageCost:N0} 金", RefRect(1180, 758, 255, 40),
                TitleStyle with { Foreground = KinRuler })
                .HorizontalAlignment = HorizontalAlignment.Right;
            Rule(RefRect(698, 825, 774, 1));
            At("暂无符合条件的人选", RefRect(698, 848, 400, 32), HeadingStyle);
            At("仅男性君主可发起。对象须为本势力未婚异性，且非血亲。",
                RefRect(704, 893, 760, 32), BodyStyle with { FontSize = 12, Foreground = new Color("b7a98c") });
        }

        if (Mode == "sworn")
        {
            At("结义条件", RefRect(1009, 396, 460, 42), HeadingStyle with { FontSize = 20 });
            Hairline(RefRect(1000, 448, 450, 1), new Color("806c58"));
            (string Label, string Value)[] conditions =
            [
                ("范围", "本势力在职、同性、非血缘"),
                ("状态", "非俘虏、非在途"),
                ("品行", "忠诚不少于 85，义理不少于 8"),
                ("相性", "距离不超过 30"),
                ("代价", $"每人 {Overview.SwornCost:N0} 金，消耗君主本旬行动"),
            ];
            for (int i = 0; i < conditions.Length; i++)
            {
                At(conditions[i].Label, RefRect(1000, 468 + i * 60, 140, 44), BodyStyle with { FontSize = 13 });
                At(conditions[i].Value, RefRect(1140, 468 + i * 60, 330, 44), BodyStyle with { FontSize = 13 });
                Hairline(RefRect(1000, 520 + i * 60, 450, 1), new Color("806c58"));
            }
            At("满足全部条件即可结义。", RefRect(1005, 822, 440, 38),
                BodyStyle with { FontSize = 12, Foreground = new Color("b7a98c") });
        }

        if (Mode == "sworn")
            At("破誓只能对已结义且同据点的在职对象发起。",
                RefRect(243, 837, 670, 24), BodyStyle with { FontSize = 12, Foreground = new Color("b7a98c") });

        // 关闭簇先画，避免 248×104 位图左侧的金饰尾巴压在绿色主按钮上。
        CloseCluster(RefRect(1307, 1019, 248, 104), Close);
        ArtButton("kinship-ui-button_wood", RefRect(214, 982, 177, 57), "返回亲属", Back, 16);
        if (Mode == "sworn")
        {
            ArtButton("kinship-ui-button_wood", RefRect(1008, 982, 184, 57), "破誓", () =>
            {
                var first = Overview.Sworn.FirstOrDefault();
                if (first is null) GD.Print("KINSHIP_NO_SWORN");
                else AskBreak(first);
            }, 16);
            ArtButton(remaining > 0 ? "kinship-ui-confirm_green" : "kinship-ui-confirm_disabled",
                RefRect(1219, 982, 219, 57), "选择结义对象", remaining > 0 ? OpenPicker : () => { }, 16);
        }
        else
        {
            ArtButton("kinship-ui-button_green", RefRect(1197, 983, 251, 56), "选择婚姻对象", OpenPicker, 16);
        }
    }

    private void OpenPicker()
    {
        if (_picker is not null) return;
        var candidates = Session.KinshipCandidates(Overview.ForceId, Mode);
        if (candidates.IsDefaultOrEmpty) return;
        var ruler = Session.Snapshot.Officers.FirstOrDefault(o => o.Id == Overview.RulerId);
        _picker = new KinshipPickerView
        {
            Title = Mode == "sworn" ? "选择结义对象" : "选择婚姻对象",
            Texts = Texts,
            Service = Service,
            Textures = Textures,
            Session = Session,
            Candidates = candidates.ToArray(),
            RulerAffinity = ruler?.Affinity ?? 0,
            Selected = id =>
            {
                ClosePicker();
                var candidate = candidates.FirstOrDefault(c => c.OfficerId == id);
                if (candidate is not null) AskExecute(candidate);
            },
            Closed = ClosePicker
        };
        SetChromeVisible(false);
        AddChild(_picker);
    }

    private void ClosePicker()
    {
        if (_picker is null) return;
        RemoveChild(_picker);
        _picker.QueueFree();
        _picker = null;
        SetChromeVisible(true);
    }

    internal void OpenPickerPreview() => OpenPicker();

    /// <summary>结义和婚姻都一次性花钱且关系落地，先让玩家看清对象与费用再提交。</summary>
    private void AskExecute(KinshipCandidateView candidate)
    {
        if (Mode != "sworn" && MarriageConfirm is not null)
        {
            MarriageConfirm(candidate.OfficerId);
            return;
        }
        string name = PersonName(candidate.Name, candidate.NameKey);
        string title = Mode == "sworn" ? "确认结义" : "确认婚姻";
        string detail = Mode == "sworn"
            ? $"与 {name} 结为义兄弟。\n费用 {Overview.SwornCost:N0} 金，双方忠诚 +10；每方最多 2 名义兄弟。"
            : $"迎娶 {name}。\n费用 {Overview.NextMarriageCost} 金；配偶忠诚锁定 255，君主身故后不改嫁。";
        var dialog = new ConfirmationDialog
        {
            Theme = GameDialogTheme.Create(this),
            Title = title,
            DialogText = detail,
            OkButtonText = Mode == "sworn" ? "确认结义" : "确认婚姻",
            CancelButtonText = "取消"
        };
        dialog.Confirmed += () => Execute(candidate.OfficerId);
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(440, 180));
    }

    /// <summary>破誓不可逆，先弹一次明确确认，避免误点。</summary>
    private void AskBreak(KinshipPersonView person)
    {
        if (BreakConfirm is not null)
        {
            BreakConfirm(person.Id);
            return;
        }
        var dialog = new ConfirmationDialog
        {
            Theme = GameDialogTheme.Create(this),
            Title = "确认破誓",
            DialogText = $"与 {person.Name} 破誓后，对方将转为在野，并在 10 年内不得仕于本势力。\n" +
                "同组其他义兄弟忠诚 −5，关系不可恢复。",
            OkButtonText = "确认破誓",
            CancelButtonText = "取消"
        };
        dialog.Confirmed += () => Break(person.Id);
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(420, 170));
    }
}

/// <summary>子嗣列表页。点击一行进入该子女的详情；未成年子女可选择导师、取名。</summary>
public partial class KinshipChildrenView : KinshipWindow{
    public Action<int> OpenChild { get; init; } = _ => { };
    public Action Back { get; init; } = () => { };
    public Action OpenSworn { get; init; } = () => { };
    public Action OpenMarriage { get; init; } = () => { };
    public Action OpenChildren { get; init; } = () => { };
    protected override Rect2 FrameBounds => new(107, 148, 1474, 970);
    // 整窗位图：边框、四角龙纹、标题牌「子女」、右上 ?/X 烘在 frame_child.png 里 1:1 铺；内部面板与文案由代码重画。
    protected override string? BakedFrameRole => "kinship-ui-frame_child";
    protected override bool BakedFrameHasTitle => true;
    protected override bool ShowClose => false;
    protected override string TitleOverride => "子女";
    protected override bool OutlineSectionTabs => true;
    protected override Rect2 FamilyLabelRect() => RefRect(1100, 278, 373, 38);

    protected override void Build()
    {
        Body.Visible = false;
        SectionTabs("子女", OpenSworn, OpenMarriage, OpenChildren);
        At(CityName() is { Length: > 0 } city ? $"亲属 · {city}" : "亲属",
            RefRect(579, 202, 260, 30), SubtitleStyle with { FontSize = 15 });

        // 孕期木纹横条：左「孕期」，右侧深色预设条只写年限（设计稿没有「出生后 n 旬」）。
        // 灰木纹实测比正式包切图亮/黄一档，按参考中位色 41,31,12 做整体增益。
        TintPanel(RefRect(214, 370, 1259, 229), "kinship-ui-texture_wood", new Color(0.775f, 0.775f, 0.81f));
        HairlineBox(RefRect(214, 370, 1259, 229), new Color("806c58"));
        Hairline(RefRect(214, 573, 1259, 1), new Color("7d6d53"));
        At("孕期", RefRect(244, 390, 320, 44), HeadingStyle with { FontSize = 19, Foreground = KinGlyph });
        Hairline(RefRect(243, 440, 1210, 1), new Color("65533a"));
        Wash(RefRect(947, 392, 490, 45), new Color("211a12"));
        At($"当前成年预设　{PresetName(Overview.AdultPreset)}", RefRect(947, 392, 496, 45),
            BodyStyle with { FontSize = 14, Foreground = KinIvory })
            .HorizontalAlignment = HorizontalAlignment.Right;
        if (Overview.Pregnancies.Length == 0)
        {
            At("当前无孕期", RefRect(243, 463, 400, 44), BodyStyle with { FontSize = 18, Foreground = KinIvory });
            At("在「配偶」页完成婚姻后，孕期会在这里显示。", RefRect(243, 505, 900, 30),
                BodyStyle with { FontSize = 13, Foreground = KinLo });
            // 空孕期没有进度可画，参考图也不显示轨道。
        }
        else
        {
            var pregnancy = Overview.Pregnancies[0];
            At(PersonName(pregnancy.MotherName, pregnancy.MotherNameKey),
                RefRect(248, 464, 240, 44), BodyStyle with { FontSize = 19, Foreground = KinIvory });
            ProgressTrack(RefRect(244, 524, 664, 19), pregnancy.Progress);
            At($"第 {pregnancy.Progress} / {PregnancyRecord.BirthXun} 旬", RefRect(944, 512, 240, 43),
                BodyStyle with { FontSize = 14, Foreground = KinGlyph });
        }

        // 子女名册：标题、深色条目的「家谱 n 条」、筛选条与条目。
        PanelInset(RefRect(214, 607, 1259, 339), "kinship-ui-texture_stone");
        HairlineBox(RefRect(214, 607, 1259, 339), new Color("806c58"));
        At("子女名册", RefRect(245, 620, 320, 52), HeadingStyle with { FontSize = 19, Foreground = KinGlyph });
        Hairline(RefRect(243, 674, 1210, 1), new Color("5f5446"));
        Wash(RefRect(1243, 624, 197, 45), new Color("211a12"));
        At($"家谱 {Overview.Children.Length} 条", RefRect(1238, 627, 202, 43),
            BodyStyle with { FontSize = 15, Foreground = KinGlyph })
            .HorizontalAlignment = HorizontalAlignment.Right;

        Wash(RefRect(243, 686, 1188, 60), new Color("231b17"));
        HairlineBox(RefRect(243, 686, 1188, 60), new Color("8c673f"));
        (string Label, int X, int W)[] filters =
            [("全部", 262, 72), ("婴儿", 343, 72), ("培养中", 424, 95), ("已成年", 528, 95), ("待命名", 632, 95)];
        for (int i = 0; i < filters.Length; i++)
            Chip(RefRect(filters[i].X, 705, filters[i].W, 43), filters[i].Label, i == 0, 14);

        if (Overview.Children.Length == 0)
            At("尚无子女。", RefRect(260, 766, 600, 44), BodyStyle with { FontSize = 15, Foreground = KinLo });
        else
        {
            int listBottom = 925;
            for (int i = 0; i < Overview.Children.Length; i++)
            {
                int y = 756 + i * 62;
                if (y >= listBottom) break;
                var child = Overview.Children[i];
                bool chosen = i == 0;
                // 参考行是纯色底 + 四边 1px 分隔线，选中行另加 3px 左侧金边。
                // 切图 list_row_* 自带 4px 边，拉伸到 1175 宽后会把边放成 49px，不能直接用。
                float px = RefSize(0, 1).Y;
                var plate = RefRect(243, y - 2, 1175, Math.Min(62, listBottom - (y - 2)));
                Wash(plate, chosen ? new Color("49361f") : i % 2 == 1 ? new Color("35291c") : new Color("2b231b"));
                Hairline(new Rect2(plate.Position + new Vector2(0, px * 0.5f), new Vector2(plate.Size.X, px)), new Color("8a6c44"));
                Hairline(new Rect2(plate.Position + new Vector2(0, plate.Size.Y - px), new Vector2(plate.Size.X, px)),
                    new Color("624e32"));
                Hairline(new Rect2(plate.Position + new Vector2(plate.Size.X - px * 2, 0), new Vector2(px, plate.Size.Y)),
                    new Color("8a6c44"));
                Hairline(new Rect2(plate.Position + new Vector2(plate.Size.X, 0), new Vector2(px, plate.Size.Y)),
                    new Color("a08053"));
                if (chosen)
                    Hairline(new Rect2(plate.Position + new Vector2(px, px),
                        new Vector2(RefSize(3, 0).X, plate.Size.Y - px * 2)), new Color("d9b074"));
                At(child.Name, RefRect(260, y, 170, 62),
                    BodyStyle with { FontSize = 16, Foreground = chosen ? new Color("ffdb97") : KinIvory });
                Tag(RefRect(598, y + 15, 76, 30), StateOf(child),
                    new Color("273425"), new Color("777b52"), new Color("cab38d"), 13);
                At(child.IsAdult ? child.TalentName : $"{child.TalentName}(预测)", RefRect(827, y, 220, 62),
                    BodyStyle with { FontSize = 15, Foreground = KinIvory });
                At(child.MentorId is null ? "导师 未指定" : $"导师 {PersonName(child.MentorName ?? "", child.MentorNameKey)}",
                    RefRect(1079, y - 0.5f, 150, 62), BodyStyle with { FontSize = 13, Foreground = new Color("c6b08a") });
                Hairline(RefRect(1201, y + 21, 1, 20), new Color("c1b37f"));
                At($"{child.Current.Leadership} / {child.Current.War} / {child.Current.Intelligence} / {child.Current.Politics}",
                    RefRect(1215, y, 183, 62), BodyStyle with { FontSize = 12, Foreground = new Color("c1b085") });
                var hit = new Button
                {
                    Flat = true, Position = plate.Position,
                    Size = plate.Size,
                    MouseFilter = MouseFilterEnum.Stop, FocusMode = FocusModeEnum.None
                };
                foreach (string state in new[] { "normal", "hover", "pressed", "focus", "disabled" })
                    hit.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
                hit.Pressed += () => OpenChild(child.Id);
                AddChild(hit);
            }
        }
        if (Overview.Children.Length * 62 > 169)
        {
            Plate("kinship-ui-scroll_track", RefRect(1418, 756, 22, 169));
            Plate("kinship-ui-scroll_thumb_gold", RefRect(1422, 756, 14, 34));
        }

        GhostButton("返回亲属", RefRect(214, 981, 177, 57), Back, 16);
        ArtButton("kinship-ui-confirm_green", RefRect(1225, 983, 224, 57), "查看子女档案",
            () => { if (Overview.Children.Length > 0) OpenChild(Overview.Children[0].Id); }, 16);
        CloseCluster(RefRect(1307, 1019, 248, 104), Close);
    }

    private static string ChildState(KinshipChildView child) =>
        child.IsAdult ? "成年" : child.Named ? $"{child.TalentName}　成长 {child.GrowthSteps}/9" +
            (child.Injury > 0 ? $"　伤 {child.Injury}/3" : "") : "待取名";

    private static string PresetName(KinshipAdultPreset preset) => preset switch
    {
        KinshipAdultPreset.ThreeYears => "3年",
        KinshipAdultPreset.TwelveXun => "12年",
        KinshipAdultPreset.SixteenXun => "16年",
        _ => "1年"
    };

    private static int AdultXunOf(KinshipAdultPreset preset) => preset switch
    {
        KinshipAdultPreset.ThreeYears => 108,
        KinshipAdultPreset.TwelveXun => 156,
        KinshipAdultPreset.SixteenXun => 208,
        _ => 13
    };

    private static string StateOf(KinshipChildView child) =>
        child.IsAdult ? "已成年" : !child.Named ? "待命名" : child.AgeXun < 12 ? "婴儿" : "培养中";
}

/// <summary>单个子女的详情页：资质、成长、导师、取名都在同一张卡上完成。</summary>
public partial class KinshipChildDetailView : KinshipWindow
{
    public KinshipChildView Child { get; init; } = null!;
    public Action<KinshipChildView, string> SubmitName { get; init; } = (_, _) => { };
    public Action<KinshipChildView, int, int> ChooseMentor { get; init; } = (_, _, _) => { };
    public Action<KinshipChildView, int> ChooseTactic { get; init; } = (_, _) => { };
    public Action<KinshipChildView> OpenNameWindow { get; init; } = _ => { };
    public Action PreviewAdult { get; init; } = () => { };
    private int _policy;
    private KinshipPickerView? _mentorPicker;
    public Action Back { get; init; } = () => { };
    protected override Rect2 FrameBounds => new(243.5f, 205.5f, 1200, 860);
    protected override string TitleOverride => "子女档案";
    protected override string? Subtitle => null;
    protected override bool ShowClose => false;

    protected override void Build()
    {
        Body.Visible = false;
        _policy = Child.Policy;

        PanelInset(RefRect(337, 426, 1014, 128), "kinship-ui-panel_ink");
        At($"{Child.Name}　{(Child.IsAdult ? "成年" : Child.Named ? "培养中" : "待取名")}　{Child.TalentName}",
            RefRect(355, 445, 976, 34), BodyStyle with { FontSize = 15 });
        int currentXun = (int)(Session.Snapshot.Clock.DayNumber / 10);
        At(Child.Named
                ? $"成长 {Child.GrowthSteps}/9　出生 {(currentXun <= Child.BornXun ? "本旬" : $"{currentXun - Child.BornXun} 旬前")}　成年 {(Child.AdultXun <= currentXun ? "已成年" : $"{Child.AdultXun - currentXun} 旬后")}"
                : "资质待军师揭示　尚未开蒙",
            RefRect(355, 481, 620, 28), BodyStyle with { FontSize = 12 });
        At($"统率 {Child.Current.Leadership}　武力 {Child.Current.War}　" +
            $"智力 {Child.Current.Intelligence}　政治 {Child.Current.Politics}",
            RefRect(690, 481, 641, 28), BodyStyle with { FontSize = 12 }).HorizontalAlignment = HorizontalAlignment.Right;
        At($"母亲：{PersonName(Child.MotherName, Child.MotherNameKey)}　体弱：{(Child.IsWeak ? "是" : "否")}　伤势：{Child.Injury}/3",
            RefRect(355, 515, 900, 26), BodyStyle with { FontSize = 12 });

        PanelInset(RefRect(337, 578, 1014, 114), "kinship-ui-panel_ink");
        At("导师", RefRect(355, 597, 180, 32), HeadingStyle with { FontSize = 15 });
        At(Child.MentorId is not null
                ? PersonName(Child.MentorName ?? "", Child.MentorNameKey)
                : "尚未指定导师",
            RefRect(440, 597, 520, 32), BodyStyle);
        At($"成年预设　{PresetName(Child.Preset)}　培养方针　{PolicyName(Child.Policy)}",
            RefRect(440, 638, 800, 32), BodyStyle with { FontSize = 13 });

        PanelInset(RefRect(339, 714, 1012, 86), "kinship-ui-panel_ink");
        At("培养方针", RefRect(357, 732, 150, 48), HeadingStyle with { FontSize = 15 });
        string[] policies = ["均衡", "严格", "亲授"];
        var policyButtons = new TraineeSkinButton[3];
        for (int i = 0; i < policies.Length; i++)
        {
            int policy = i;
            policyButtons[i] = NavButton(RefRect(500 + i * 150, 732, 140, 48), policies[i],
                () =>
                {
                    _policy = policy;
                    for (int j = 0; j < policyButtons.Length; j++) policyButtons[j].Selected = j == policy;
                }, policy == _policy, policy == _policy);
        }

        if (Child.Named && !Child.PendingTacticChoices.IsDefaultOrEmpty)
        {
            At("培养事件给出四门兵法，任选一门；选择前本旬推进暂停。", RefRect(356, 816, 780, 28),
                BodyStyle with { FontSize = 12 });
            for (int i = 0; i < Math.Min(4, Child.PendingTacticChoices.Length); i++)
                RowButton(RefRect(900 + i * 112, 810, 104, 38),
                    Child.PendingTacticNames[i], () => ChooseTactic(Child, Child.PendingTacticChoices[i]));
        }
        else if (!Child.Named)
            At("姓氏已锁定；取名会打开独立窗体，错误只显示在输入框下。",
                RefRect(356, 816, 780, 28), BodyStyle with { FontSize = 12 });
        else if (Child.IsAdult)
            At("已成年并入仕，不再改名或指定导师。", RefRect(356, 816, 700, 28),
                BodyStyle with { FontSize = 12 });

        ArtButton("kinship-ui-button_wood", RefRect(343, 880, 165, 58), "返回子女", Back, 15);
        if (!Child.Named)
            ArtButton("kinship-ui-confirm_green", RefRect(824, 880, 235, 58), "前往取名",
                () => OpenNameWindow?.Invoke(Child), 15);
        else if (!Child.IsAdult)
            ArtButton("kinship-ui-button_green", RefRect(824, 880, 235, 58), "选择导师",
                OpenMentorPicker, 15);
        ArtButton("kinship-ui-button_wood", RefRect(1070, 880, 249, 58), "预览元服", PreviewAdult, 15);
    }

    private static string PresetName(KinshipAdultPreset preset) => preset switch
    {
        KinshipAdultPreset.ThreeYears => "3年",
        KinshipAdultPreset.TwelveXun => "12年",
        KinshipAdultPreset.SixteenXun => "16年",
        _ => "1年"
    };

    private static string PolicyName(int policy) => policy switch { 1 => "严格", 2 => "亲授", _ => "均衡" };

    private void OpenMentorPicker()
    {
        if (_mentorPicker is not null) return;
        var mentors = Session.KinshipCandidates(Overview.ForceId, "mentor");
        if (mentors.IsDefaultOrEmpty) return;
        var ruler = Session.Snapshot.Officers.FirstOrDefault(o => o.Id == Overview.RulerId);
        _mentorPicker = new KinshipPickerView
        {
            Title = Child.MentorId is null ? "选择指导武将" : "更换指导武将",
            ShowSummary = true,
            Texts = Texts,
            Service = Service,
            Textures = Textures,
            Session = Session,
            Candidates = mentors.ToArray(),
            RulerAffinity = ruler?.Affinity ?? 0,
            Selected = id =>
            {
                CloseMentorPicker();
                ChooseMentor(Child, id, _policy);
            },
            Closed = CloseMentorPicker
        };
        SetChromeVisible(false);
        AddChild(_mentorPicker);
    }

    private void CloseMentorPicker()
    {
        if (_mentorPicker is null) return;
        RemoveChild(_mentorPicker);
        _mentorPicker.QueueFree();
        _mentorPicker = null;
        SetChromeVisible(true);
    }

    internal void OpenMentorPickerPreview() => OpenMentorPicker();
}

/// <summary>亲属四个开关和成年预设。设置写入会话，不抹除既有对象。</summary>
public partial class KinshipSettingsView : KinshipWindow
{
    public Action<bool, bool, bool, bool, KinshipAdultPreset> Apply { get; init; } = (_, _, _, _, _) => { };
    public Action Back { get; init; } = () => { };
    protected override Rect2 FrameBounds => new(164, 143, 1360, 978);
    protected override string? Subtitle => "开关与成年预设";

    protected override void Build()
    {
        Body.Visible = false;
        RulerPortrait(RefRect(245, 258, 412, 656));
        Plate("trainee-ui-dialogue-name", RefRect(299, 877, 318, 53));
        At(PersonName(Overview.RulerName, Overview.RulerNameKey), RefRect(331, 887, 254, 38), TitleStyle)
            .HorizontalAlignment = HorizontalAlignment.Center;

        PanelInset(RefRect(737, 246, 727, 430));
        At("功能开关", RefRect(760, 262, 260, 30), HeadingStyle);
        At("设置随存档保存；关闭开关不会清除已有对象。点击右侧“开/关”立即切换。", RefRect(760, 540, 680, 26),
            BodyStyle with { FontSize = 12, Foreground = new Color("b7a98c") });
        ToggleRow(RefRect(760, 308, 640, 44), "小兵培养", Overview.TraineeEnabled,
            value => Apply(value, Overview.SwornEnabled, Overview.MarriageEnabled, Overview.ChildrenEnabled,
                Overview.AdultPreset));
        ToggleRow(RefRect(760, 364, 640, 44), "结义", Overview.SwornEnabled,
            value => Apply(Overview.TraineeEnabled, value, Overview.MarriageEnabled, Overview.ChildrenEnabled,
                Overview.AdultPreset));
        ToggleRow(RefRect(760, 420, 640, 44), "君主婚姻", Overview.MarriageEnabled,
            value => Apply(Overview.TraineeEnabled, Overview.SwornEnabled, value, Overview.ChildrenEnabled,
                Overview.AdultPreset));
        ToggleRow(RefRect(760, 476, 640, 44), "虚拟子嗣", Overview.ChildrenEnabled,
            value => Apply(Overview.TraineeEnabled, Overview.SwornEnabled, Overview.MarriageEnabled, value,
                Overview.AdultPreset));

        PanelInset(RefRect(737, 700, 727, 300));
        At("成年预设", RefRect(760, 716, 260, 30), HeadingStyle);
        At("预设 1年 / 3年 / 12年 / 16年：出生后 13 / 108 / 156 / 208 旬。", RefRect(760, 758, 680, 28),
            BodyStyle with { FontSize = 13 });
        var presets = new[]
        {
            (KinshipAdultPreset.OneXun, "1年"), (KinshipAdultPreset.ThreeYears, "3年"),
            (KinshipAdultPreset.TwelveXun, "12年"),
            (KinshipAdultPreset.SixteenXun, "16年")
        };
        for (int i = 0; i < presets.Length; i++)
        {
            var preset = presets[i];
            NavButton(RefRect(760 + i * 168, 804, 158, 48), preset.Item2,
                () => Apply(Overview.TraineeEnabled, Overview.SwornEnabled, Overview.MarriageEnabled,
                    Overview.ChildrenEnabled, preset.Item1), preset.Item1 == Overview.AdultPreset,
                preset.Item1 == Overview.AdultPreset);
        }

        BackButton(Back);
    }

    private void ToggleRow(Rect2 rect, string label, bool value, Action<bool> changed)
    {
        At(label, new Rect2(rect.Position, new Vector2(220, rect.Size.Y)), BodyStyle);
        SkinButton(new Rect2(rect.Position + new Vector2(260, 0), new Vector2(160, rect.Size.Y)),
            value ? "开" : "关", value ? TraineeSkinButton.Variant.Pick : TraineeSkinButton.Variant.Policy,
            14, () => changed(!value), value);
    }
}

/// <summary>
/// 正式包的通用武将选择框：1687×1271 舞台上 1199×901 的绿框，10 列横表，行高 49。
/// 它比小兵培养的五列 CatalogView 多了相性距、性格、政治与禁用原因；选人逻辑仍只回传 officer id。
/// </summary>
public partial class KinshipPickerView : FixedPage
{
    public TextCatalog Texts { get; init; } = null!;
    public TextureService Service { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public KinshipCandidateView[] Candidates { get; init; } = [];
    public string Title { get; init; } = "选择武将";
    public Func<int[], string>? GroupReason { get; init; }
    public int RulerAffinity { get; init; }
    public int MaxSelection { get; init; } = 1;
    public string PromptText { get; init; } = "从候选武将中选择一位；未选中时「决定」不可用。";
    public bool ShowSummary { get; init; }
    public Action<int> Selected { get; init; } = _ => { };
    public Action<int[]>? SelectedMany { get; init; }
    public Action Closed { get; init; } = () => { };
    private readonly GameTextPresenter _text = new();
    private readonly List<KinshipPickerRow> _selectedRows = [];
    private InformationMenuButton? _confirm;
    private Label? _status;
    private readonly List<int> _selectedIds = [];

    private Rect2 Content => ShowSummary ? new(155, 215, 714, 350) : new(155, 225, 714, 330);
    public override void _Input(InputEvent input) => HandleRightBack(input, Closed);

    internal const float TableWidth = 680;
    internal const float RowHeight = 32;
    private const float TableLeft = 10;
    private float HeaderTop => ShowSummary ? 28 : 6;
    private const float HeaderHeight = 27;
    private int VisibleRows => ShowSummary ? 8 : 9;

    internal static readonly (float X, float Width, HorizontalAlignment Align)[] PickerColumns =
    [
        (26, 113, HorizontalAlignment.Left),
        (145, 43, HorizontalAlignment.Center),
        (194, 51, HorizontalAlignment.Center),
        (251, 50, HorizontalAlignment.Center),
        (308, 36, HorizontalAlignment.Center),
        (350, 36, HorizontalAlignment.Center),
        (392, 36, HorizontalAlignment.Center),
        (434, 36, HorizontalAlignment.Center),
        (476, 76, HorizontalAlignment.Center),
        (560, 112, HorizontalAlignment.Left),
    ];

    public override void _Ready()
    {
        Size = new(ClientLayout.ContentWidth, ClientLayout.ContentHeight);
        MouseFilter = MouseFilterEnum.Stop;
        AddChild(KinshipChrome.Scrim(Size));
        var window = new CommandWindow
        {
            Textures = Textures, Title = Title, Position = Content.Position, Size = Content.Size,
            Closed = Closed, Cancelled = Closed, Accepted = Confirm, Help = ShowHelp,
            AcceptTitle = "决定", CancelTitle = "取消", CanAccept = false
        };
        AddChild(window);
        _confirm = window.AcceptButton!;

        var panel = new Panel { Position = Content.Position, Size = Content.Size, MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.075f, 0.063f, 0.055f, .95f), BorderColor = new Color("6a7d8b"),
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1
        });
        AddChild(panel);

        if (ShowSummary)
        {
            Label("候选武将", Bounds(TableLeft, 3, 180, 24), BodyStyle, HorizontalAlignment.Left, new Color("d3ba84"));
            _status = Label(StatusText(), Bounds(456, 3, 234, 24), BodyStyle,
                HorizontalAlignment.Right, new Color("b09e7e"));
        }

        var header = Bounds(TableLeft, HeaderTop, TableWidth, HeaderHeight);
        AddChild(new ColorRect { Position = header.Position, Size = header.Size, Color = new Color("1b1713"),
            MouseFilter = MouseFilterEnum.Ignore });
        AddChild(new ColorRect { Position = new Vector2(header.Position.X, header.End.Y - 1), Size = new Vector2(TableWidth, 1),
            Color = new Color("7a653e"), MouseFilter = MouseFilterEnum.Ignore });
        string[] columns = ["武将", "相性", "相性距", "性格", "统率", "武力", "智力", "政治", "状态", "不可选原因"];
        int sorted = -1;
        bool descending = false;
        var headers = new List<Label>();
        var list = new VBoxContainer { CustomMinimumSize = new Vector2(TableWidth, 0) };
        var scroll = new ScrollContainer();
        for (int i = 0; i < columns.Length; i++)
        {
            var column = PickerColumns[i];
            int index = i;
            var rect = Bounds(TableLeft + column.X, HeaderTop, column.Width, HeaderHeight);
            var label = Label(columns[i], rect, BodyStyle, column.Align, new Color("d3ba84"));
            headers.Add(label);
            var hit = new Button { Position = rect.Position, Size = rect.Size, Flat = true,
                TooltipText = $"按{columns[i]}排序，再次点击反向", MouseDefaultCursorShape = CursorShape.PointingHand };
            hit.Pressed += () =>
            {
                descending = sorted == index ? !descending : index is >= 4 and <= 7;
                sorted = index;
                var items = list.GetChildren().OfType<KinshipPickerRow>();
                var ordered = (descending ? items.OrderByDescending(r => r.SortValue(index)) : items.OrderBy(r => r.SortValue(index)))
                    .ThenBy(r => r.Candidate.OfficerId).ToArray();
                for (int j = 0; j < ordered.Length; j++)
                {
                    list.MoveChild(ordered[j], j);
                    ordered[j].Reindex(j);
                }
                scroll.ScrollVertical = 0;
                for (int j = 0; j < headers.Count; j++) headers[j].Text = columns[j];
                label.Text += descending ? "↓" : "↑";
            };
            AddChild(hit);
        }

        var rows = Bounds(TableLeft, HeaderTop + HeaderHeight, TableWidth + 18, RowHeight * VisibleRows);
        scroll.Position = rows.Position; scroll.Size = rows.Size;
        scroll.HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled;
        scroll.VerticalScrollMode = ScrollContainer.ScrollMode.Auto;
        scroll.ClipContents = true;
        AddChild(scroll);
        list.AddThemeConstantOverride("separation", 0);
        scroll.AddChild(list);
        foreach (var candidate in Candidates)
        {
            var officer = SessionOfficers(candidate.OfficerId);
            var row = new KinshipPickerRow
            {
                Candidate = candidate,
                Officer = officer,
                RulerAffinity = RulerAffinity,
                RowIndex = list.GetChildCount(),
                Textures = Textures,
                Texts = Texts,
                Presenter = _text
            };
            row.Picked += picked =>
            {
                bool already = _selectedIds.Contains(picked);
                if (already && MaxSelection > 1)
                {
                    _selectedIds.Remove(picked);
                    _selectedRows.Remove(row);
                    row.SetSelected(false);
                }
                else if (!already)
                {
                    if (MaxSelection > 1 && _selectedIds.Count >= MaxSelection) return;
                    int[] next = MaxSelection == 1 ? [picked] : [.. _selectedIds, picked];
                    if (GroupReason?.Invoke(next) is { Length: > 0 }) return;
                    if (MaxSelection == 1)
                    {
                        foreach (var previous in _selectedRows) previous.SetSelected(false);
                        _selectedIds.Clear();
                        _selectedRows.Clear();
                    }
                    _selectedIds.Add(picked);
                    _selectedRows.Add(row);
                    row.SetSelected(true);
                }
                _confirm!.Disabled = _selectedIds.Count == 0;
                if (_status is not null) _status.Text = StatusText();
                if (GroupReason is { } describe && MaxSelection > 1)
                    foreach (var option in list.GetChildren().OfType<KinshipPickerRow>())
                    {
                        int id = option.Candidate.OfficerId;
                        string reason = !option.Candidate.Eligible ? option.Candidate.Reason ?? "不可选" :
                            _selectedIds.Contains(id) ? "" : describe([.. _selectedIds, id]);
                        option.SetAvailability(reason);
                    }
            };
            list.AddChild(row);
        }
        if (Candidates.Length == 0)
            Label("当前没有候选武将。", Bounds(TableLeft + 8, HeaderTop + HeaderHeight, 400, RowHeight),
                BodyStyle, HorizontalAlignment.Left, new Color("e2d0ae"));

        if (ShowSummary)
            Label(PromptText, Bounds(TableLeft, HeaderTop + HeaderHeight + RowHeight * VisibleRows + 6, TableWidth, 25),
                BodyStyle, HorizontalAlignment.Left, new Color("c6b796"));
    }

    private void ShowHelp()
    {
        var notice = new GameDialog { Textures = Textures, PreferredWidth = 550 };
        notice.SetNotice(PromptText + "\n相性距表示与当前参考武将的相性差。不可选的原因列在右侧。");
        notice.Closed += notice.QueueFree;
        AddChild(notice);
        notice.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        ModalStack.Find(this)?.Register(notice);
    }

    private string StatusText()
    {
        if (_selectedIds.Count == 0) return $"候选 {Candidates.Length} 位　·　未选中";
        return MaxSelection > 1
            ? $"候选 {Candidates.Length} 位　·　已选 {_selectedIds.Count} / {MaxSelection}"
            : $"候选 {Candidates.Length} 位　·　已选中";
    }

    private OfficerState? SessionOfficers(int id)
    {
        return _session?.Snapshot.Officers.FirstOrDefault(o => o.Id == id);
    }

    private GameSession? _session;
    public GameSession Session { get => _session!; init => _session = value; }

    private void Confirm()
    {
        if (_selectedIds.Count == 0) return;
        if (SelectedMany is not null) SelectedMany(_selectedIds.ToArray());
        else Selected(_selectedIds[0]);
    }

    private Label Label(string text, Rect2 rect, GameTextStyle style, HorizontalAlignment align, Color? color = null)
    {
        var label = new Label
        {
            Text = text, Position = rect.Position, Size = rect.Size, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = align, MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(label, color is { } c ? style with { Foreground = c } : style);
        AddChild(label);
        return label;
    }

    private Rect2 Bounds(float x, float y, float width, float height) =>
        new(Content.Position + new Vector2(x, y), new Vector2(width, height));

    private static GameTextStyle BodyStyle => GameTextStyles.For(GameTextRole.Building) with { FontSize = 14 };

    public override void _ExitTree() => _text.Dispose();
}

/// <summary>候选武将行，与表头共用列位。</summary>
public partial class KinshipPickerRow : Control
{
    private const float TableW = KinshipPickerView.TableWidth;
    private const float RowH = KinshipPickerView.RowHeight;
    private static readonly Color RowColor = new("171411");
    private static readonly Color RowAltColor = new("1b1814");
    private static readonly Color HoverColor = new("252019");
    private static readonly Color TextColor = new("e7dbbc");
    private static readonly Color TextSelected = new("fff0c9");
    public KinshipCandidateView Candidate { get; init; } = null!;
    public OfficerState? Officer { get; init; }
    public int RulerAffinity { get; init; }
    public int RowIndex { get; set; }
    internal IComparable SortValue(int column) => column switch
    {
        0 => _labels[0].Text,
        1 => Officer?.Affinity ?? -1,
        2 => Officer is null ? -1 : EconomyMath.AffinityDistance(Officer.Affinity, RulerAffinity),
        3 => Officer?.Personality ?? -1,
        4 => Officer?.BaseAbilities.Leadership ?? -1,
        5 => Officer?.BaseAbilities.War ?? -1,
        6 => Officer?.BaseAbilities.Intelligence ?? -1,
        7 => Officer?.BaseAbilities.Politics ?? -1,
        8 => _eligible ? 0 : 1,
        _ => _labels[9].Text
    };
    internal void Reindex(int index)
    {
        RowIndex = index;
        if (!_selected) _background.Color = index % 2 == 0 ? RowColor : RowAltColor;
    }
    public TextureScope Textures { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public GameTextPresenter Presenter { get; init; } = null!;
    public Action<int> Picked { get; set; } = _ => { };
    private ColorRect _background = null!;
    private Panel _highlight = null!;
    private TextureRect _check = null!;
    private Label[] _labels = [];
    private Label _chipText = null!;
    private Panel _chip = null!;
    private bool _selected;
    private bool _eligible;

    public override void _Ready()
    {
        CustomMinimumSize = new Vector2(TableW, RowH);
        Size = new Vector2(TableW, RowH);
        MouseFilter = MouseFilterEnum.Stop;

        _highlight = KinshipChrome.Surface(new Rect2(Vector2.Zero, new Vector2(TableW, RowH - 1)),
            new Color("405448"), new Color("b2b183"));
        _highlight.Visible = false;
        _highlight.ZIndex = 1;
        AddChild(_highlight);

        _background = new ColorRect
        {
            Position = Vector2.Zero, Size = new Vector2(TableW, RowH - 1), MouseFilter = MouseFilterEnum.Ignore,
            Color = RowIndex % 2 == 0 ? RowColor : RowAltColor, ZIndex = 0
        };
        AddChild(_background);
        var separator = new ColorRect
        {
            Position = new Vector2(0, RowH - 1), Size = new Vector2(TableW, 1),
            Color = new Color("28241d"), MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(separator);

        MouseEntered += () => { if (!_selected) _background.Color = HoverColor; };
        MouseExited += () => { if (!_selected) _background.Color = RowIndex % 2 == 0 ? RowColor : RowAltColor; };
        GuiInput += input =>
        {
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } && _eligible)
            {
                Picked(Candidate.OfficerId);
                AcceptEvent();
            }
        };
        MouseDefaultCursorShape = Candidate.Eligible ? CursorShape.PointingHand : CursorShape.Forbidden;

        _check = new TextureRect
        {
            Position = new Vector2(6, 8), Size = new Vector2(16, 16),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = MouseFilterEnum.Ignore, ZIndex = 2
        };
        _check.Texture = Textures.Get("kinship-ui-picker_check_off", this);
        AddChild(_check);

        string personality = (Officer?.Personality ?? 0) switch
        {
            0 => "莽撞", 1 => "刚胆", 2 => "冷静", _ => "慎重"
        };
        string[] cells =
        [
            TraineeCopy.Of(Texts, Candidate.NameKey ?? Candidate.Name),
            Officer is null ? "—" : Officer.Affinity.ToString(),
            Officer is null ? "—" : EconomyMath.AffinityDistance(Officer.Affinity, RulerAffinity).ToString(),
            personality,
            Officer is null ? "—" : Officer.BaseAbilities.Leadership.ToString(),
            Officer is null ? "—" : Officer.BaseAbilities.War.ToString(),
            Officer is null ? "—" : Officer.BaseAbilities.Intelligence.ToString(),
            Officer is null ? "—" : Officer.BaseAbilities.Politics.ToString(),
            Candidate.Eligible ? "可选" : "不可选",
            Candidate.Reason ?? "",
        ];
        _labels = new Label[cells.Length];
        for (int i = 0; i < cells.Length; i++)
        {
            var c = KinshipPickerView.PickerColumns[i];
            if (i == 8) continue;
            var label = new Label
            {
                Text = cells[i], Position = new Vector2(c.X, 0), Size = new Vector2(c.Width, RowH),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = c.Align,
                MouseFilter = MouseFilterEnum.Ignore, ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, ZIndex = 2
            };
            var style = GameTextStyles.For(GameTextRole.Building) with
            {
                FontSize = i == 0 ? 16 : 14, Foreground = TextColor
            };
            if (i == 9)
                style = style with { FontSize = 14, Foreground = Candidate.Eligible ? TextColor : new Color("cc8470") };
            Presenter.Apply(label, style);
            AddChild(label);
            _labels[i] = label;
        }

        var c8 = KinshipPickerView.PickerColumns[8];
        const int chipWidth = 64, chipHeight = 24;
        float chipX = c8.X + (c8.Width - chipWidth) / 2f;
        _chip = new Panel
        {
            Position = new Vector2(chipX, (RowH - chipHeight) / 2f), Size = new Vector2(chipWidth, chipHeight),
            MouseFilter = MouseFilterEnum.Ignore, ZIndex = 1
        };
        AddChild(_chip);
        _chipText = new Label
        {
            Size = _chip.Size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore, ZIndex = 2
        };
        _chip.AddChild(_chipText);
        SetAvailability(Candidate.Eligible ? "" : Candidate.Reason ?? "不可选");
    }

    internal void SetAvailability(string reason)
    {
        _eligible = reason.Length == 0;
        MouseDefaultCursorShape = _eligible ? CursorShape.PointingHand : CursorShape.Forbidden;
        _labels[9].Text = reason;
        _labels[9].TooltipText = reason;
        _chipText.Text = _eligible ? "可选" : "不可选";
        _chip.AddThemeStyleboxOverride("panel", KinshipChrome.Box(
            _eligible ? new Color("1c2c18") : new Color("36201c"),
            _eligible ? new Color("72944c") : new Color("a85442")));
        Presenter.Apply(_chipText, GameTextStyles.For(GameTextRole.Building) with
        {
            FontSize = 14, Foreground = _eligible ? new Color("c4daa8") : new Color("e2ac96")
        });
    }

    public void SetSelected(bool selected)
    {
        _selected = selected;
        if (_highlight is not null) _highlight.Visible = selected;
        if (_background is not null)
            _background.Color = selected ? new Color(0, 0, 0, 0) : RowIndex % 2 == 0 ? RowColor : RowAltColor;
        if (_check is not null)
            _check.Texture = Textures.Get(selected ? "kinship-ui-picker_check_on" : "kinship-ui-picker_check_off", this);
        if (_labels.Length > 0)
        {
            for (int i = 0; i < _labels.Length; i++)
            {
                if (_labels[i] is null) continue;
                var style = GameTextStyles.For(GameTextRole.Building) with
                {
                    FontSize = i == 0 ? 16 : 14,
                    Foreground = selected ? TextSelected : i == 9 ? new Color("cc8470") : TextColor
                };
                Presenter.Apply(_labels[i], style);
            }
        }
    }
}

/// <summary>
/// 正式包的独立取名窗体：姓已锁定，只填 1～2 个汉字；错误在名框正下方，待决状态不提供关闭捷径。
/// </summary>
public partial class KinshipNameView : KinshipWindow
{
    public KinshipChildView Child { get; init; } = null!;
    public Action<KinshipChildView, string> SubmitName { get; init; } = (_, _) => { };
    private LineEdit _input = null!;
    private Label _error = null!;
    protected override Rect2 FrameBounds => new(323.5f, 278, 1040, 715);
    protected override string TitleOverride => "子女取名";
    protected override bool ShowClose => false;

    protected override void Build()
    {
        Body.Visible = false;
        string surname = Child.GivenName.Length > 0 && Child.Name.EndsWith(Child.GivenName, StringComparison.Ordinal)
            ? Child.Name[..^Child.GivenName.Length] : Child.Name;
        At("母亲报喜后须完成取名，才能继续推进。\n姓氏已锁定，只填 1～2 个汉字，不能只写姓氏。",
            RefRect(406, 436, 846, 103),
            BodyStyle with { FontSize = 14, Foreground = new Color("d8c49a") });
        Plate("kinship-ui-input_base", RefRect(407, 556, 138, 71));
        At(surname, RefRect(407, 556, 138, 71), TitleStyle with { FontSize = 20 })
            .HorizontalAlignment = HorizontalAlignment.Center;
        Plate("kinship-ui-input_base", RefRect(561, 556, 689, 71));
        _input = new LineEdit
        {
            PlaceholderText = "输入 1 至 2 个汉字", Position = RefRect(579, 556, 652, 71).Position,
            Size = RefRect(579, 556, 652, 71).Size, Flat = true, MaxLength = 2
        };
        _input.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        _input.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _input.AddThemeColorOverride("font_color", new Color("f0e6cf"));
        _input.AddThemeFontSizeOverride("font_size", 22);
        _input.TextChanged += _ => _error.Text = "";
        _input.TextSubmitted += _ => Submit();
        AddChild(_input);
        _error = At("请输入名字。", RefRect(561, 650, 688, 58), BodyStyle with { FontSize = 13, Foreground = new Color("d98572") });
        ArtButton("kinship-ui-confirm_green", RefRect(1054, 834, 192, 59), "提交名字", Submit, 15);
        _input.CallDeferred("grab_focus");
    }

    private void Submit()
    {
        string given = _input.Text.Trim();
        if (given.Length is < 1 or > 2 || given.Any(c => c is < '\u4e00' or > '\u9fff') ||
            given == Child.Name || given == Child.GivenName)
        {
            _error.Text = "请输入 1～2 个汉字，且不能只写姓氏。";
            return;
        }
        SubmitName(Child, given);
    }
}

/// <summary>
/// 五张礼仪图共用一套 1295×881 的仪式窗：大图 cover，底部 1139×130 标题遮罩放标题/副题/参与人，继续只前进一步。
/// </summary>
public partial class KinshipEventView : KinshipWindow
{
    public string EventRole { get; init; } = "kinship-ui-event_oath";
    public string Headline { get; init; } = "";
    public string SubtitleText { get; init; } = "";
    public string Detail { get; init; } = "";
    public Action Continue { get; init; } = () => { };
    protected override Rect2 FrameBounds => new(196, 191, 1295, 881);
    protected override string? BakedFrameRole => "trainee-ui-common-frame-gold";
    protected override bool BakedFrameHasTitle => true;
    protected override string TitleOverride => Headline;
    protected override bool ShowClose => false;

    protected override void Build()
    {
        Body.Visible = false;
        var image = new TextureRect
        {
            Texture = Textures.Get(EventRole, this), Position = RefRect(274, 267, 1139, 581).Position,
            Size = RefRect(274, 267, 1139, 581).Size, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered, MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(image);
        TitlePlate.Visible = false;
        TitleLabel.Visible = false;
        MovieFrame(image);
        Plate("kinship-ui-event_title_shade", RefRect(274, 719, 1139, 130));
        At(Headline, RefRect(308, 739, 620, 80), TitleStyle with { FontSize = 31 });
        At(SubtitleText, RefRect(432, 755, 500, 48),
            BodyStyle with { FontSize = 15, Foreground = new Color("d8c49a") });
        At(Detail, RefRect(290, 872, 909, 110), BodyStyle with { FontSize = 14, Foreground = new Color("b7a98c") });
        ArtButton("kinship-ui-button_green", RefRect(1186, 925, 225, 58), "继续", Continue, 16);
    }

    private static void MovieFrame(TextureRect image)
    {
        // 包内事件图本身就是带边的横幅；不再叠另一层外框，避免把题字压到人物脸上。
        image.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
    }
}

/// <summary>结义/婚姻的二次确认：双方、费用、不可逆后果，确定才提交。</summary>
public partial class KinshipConfirmView : FixedPage
{
    public KinshipOverview Overview { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public string Mode { get; init; } = "sworn";
    public string TargetName { get; init; } = "";
    public int Cost { get; init; }
    public string DisplayTitle { get; init; } = "";
    public string BodyText { get; init; } = "";
    public Action ConfirmAction { get; init; } = () => { };
    public Action? CancelAction { get; init; }
    public Action Closed { get; init; } = () => { };

    private static readonly Rect2 Content = new(265, 328, 494, 164);
    private readonly GameTextPresenter _text = new();
    protected override Color PageBackground => new(0, 0, 0, .23f);

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        var title = DisplayTitle.Length > 0 ? DisplayTitle : Mode == "sworn" ? "结义确认" : "婚姻确认";
        AddChild(new CommandWindow
        {
            Textures = Textures, Title = title, Position = Content.Position, Size = Content.Size,
            AcceptTitle = "确定", CancelTitle = "取消", Accepted = ConfirmAction, Closed = Cancel
        });
        AddChild(KinshipChrome.Surface(Content, new Color("201a15f5"), new Color("8d7451")));

        var ruler = Overview.RulerNameKey is { } key ? TraineeCopy.Of(Texts, key) : Overview.RulerName;
        string body = BodyText.Length > 0 ? BodyText :
            $"{ruler} 与 {TargetName} {(Mode == "sworn" ? "结为义兄弟" : "结为夫妻")}。\n\n" +
            $"消耗 {Cost:N0} 金，并占用君主本旬行动。";
        var message = new Label
        {
            Text = body, Position = Content.Position + new Vector2(20, 14),
            Size = Content.Size - new Vector2(40, 28), VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore
        };
        _text.Apply(message, GameTextStyles.For(GameTextRole.Building) with { FontSize = 17, Foreground = new Color("e6d8b9") });
        AddChild(message);
    }

    private void Cancel()
    {
        if (CancelAction is { } cancel) cancel();
        else CloseNow();
    }

    public void CloseNow()
    {
        Closed();
        QueueFree();
    }

    public override void _Input(InputEvent input) => HandleRightBack(input, Cancel);

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        GetViewport().SetInputAsHandled();
        Cancel();
    }

    public override void _ExitTree() => _text.Dispose();
}

/// <summary>破誓确认：独立铜框、四条后果、红色强调，只能确认或关闭。</summary>
public partial class KinshipBreakView : KinshipWindow
{
    public string TargetName { get; init; } = "";
    public Action ConfirmAction { get; init; } = () => { };
    protected override Rect2 FrameBounds => new(326, 345, 1030, 595);
    protected override string TitleOverride => "破誓确认";
    protected override string CloseRole => "kinship-ui-close_round";
    protected override Rect2 CloseRect() => RefRect(1316, 380, 24, 24);

    protected override void Build()
    {
        Body.Visible = false;
        PanelInset(RefRect(404, 466, 874, 79), "kinship-ui-panel_copper");
        At($"解除 {PersonName(Overview.RulerName, Overview.RulerNameKey)} 与 {TargetName} 的义兄弟关系",
            RefRect(429, 481, 815, 43), TitleStyle with { FontSize = 18 });
        var rules = new (string Tag, string Text)[]
        {
            ("离职", $"{TargetName}转为在野，免去官位、退出部队并取消任务；宝物随身。"),
            ("禁止", "十年内不得被本势力登用或招募；不影响被俘或仕于他势力。"),
            ("余波", $"{TargetName}与组内所有人的义兄弟关系解除；其余成员互指保留。"),
            ("名额", "同组其余义兄弟忠诚 −5（若有），君主释放一个名额。")
        };
        for (int i = 0; i < rules.Length; i++)
        {
            int rowY = 563 + i * 50;
            Tag(RefRect(404, rowY + 8, 64, 32), rules[i].Tag,
                new Color("5c422b"), new Color("8a6a45"), KinIvory, 13);
            At(rules[i].Text, RefRect(484, rowY, 794, 44),
                BodyStyle with { FontSize = 14 });
        }
        At("此操作不可撤销。", RefRect(431, 820, 500, 42),
            BodyStyle with { FontSize = 14, Foreground = new Color("d98572") });
        ArtButton("kinship-ui-cancel_red", RefRect(1037, 822, 191, 56), "确认破誓", ConfirmAction, 15);
    }
}








