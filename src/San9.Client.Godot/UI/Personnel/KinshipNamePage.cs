using Godot;
using San9.Application;

namespace San9.Client.Godot;

/// <summary>Names the child with the shared officer portrait frame and surname locked in place.</summary>
public partial class KinshipNamePage : TraineeWindow
{
    public GameSession Session { get; init; } = null!;
    public KinshipOverview Overview { get; init; } = null!;
    public KinshipChildView Child { get; init; } = null!;
    public Func<KinshipChildView, string, string?> SubmitName { get; init; } = (_, _) => null;
    private LineEdit _input = null!;
    private Label _error = null!;
    private bool _submitting;
    protected override Rect2 FrameBounds => new(248, 210, 1192, 848);
    protected override bool CenterTitle => true;
    protected override Color PageBackground => Colors.Transparent;
    protected override bool ShowClose => false;
    protected override string? TitleOverride => "子女取名";
    protected override void ReturnFromPage() { }

    protected override void Build()
    {
        Body.Visible = false;
        FullPortraitAt(RefRect(357, 345, 330, 488), Child.PortraitKey, Child.Id);
        var style = BodyStyle with { FontSize = 19 };
        string mother = Child.MotherNameKey is { } motherKey ? Text(motherKey) : Child.MotherName;
        At($"{(Child.IsFemale ? "女婴" : "男婴")}　母亲 {mother}", RefRect(358, 852, 331, 42), style)
            .HorizontalAlignment = HorizontalAlignment.Center;
        At("请为孩子取名", RefRect(755, 390, 552, 51), HeadingStyle with { FontSize = 25 });
        At("名字可填一至两个汉字。", RefRect(755, 454, 552, 40), style);

        var surname = RefRect(755, 526, 120, 69);
        var givenName = RefRect(896, 526, 412, 69);
        var baseColor = new Color("231b14");
        var border = new Color("8d7350");
        AddChild(KinshipChrome.Surface(surname, baseColor, border));
        AddChild(KinshipChrome.Surface(givenName, baseColor, border));
        string lockedSurname = Child.Named && Child.Name.EndsWith(Child.GivenName, StringComparison.Ordinal)
            ? Child.Name[..^Child.GivenName.Length] : Child.Name;
        At(lockedSurname, surname, style with { FontSize = 24 }).HorizontalAlignment = HorizontalAlignment.Center;
        _input = new LineEdit
        {
            PlaceholderText = "输入名字", Position = givenName.Position + new Vector2(10, 0),
            Size = givenName.Size - new Vector2(20, 0), Flat = true, MaxLength = 2
        };
        _input.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        _input.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        _input.AddThemeFontSizeOverride("font_size", 24);
        _input.AddThemeColorOverride("font_color", new Color("f0e6cf"));
        _input.AddThemeColorOverride("font_placeholder_color", new Color("b9ad95"));
        _input.TextChanged += _ => _error.Text = "";
        _input.TextSubmitted += _ => Submit();
        AddChild(_input);
        _error = At("", RefRect(755, 621, 552, 42), style with { Foreground = new Color("eda18b") });

        SkinButton(new(CardRect.End - new Vector2(151, 86), new Vector2(113, 49)), "确定",
            TraineeSkinButton.Variant.Confirm, 18, Submit);
        _input.CallDeferred("grab_focus");
    }

    private void Submit()
    {
        if (_submitting) return;
        string given = _input.Text.Trim();
        if (given.Length is < 1 or > 2 || given.Any(c => c is < '\u4e00' or > '\u9fff') || given == Child.Name)
        {
            _error.Text = "请输入一至两个汉字作为名字。";
            return;
        }
        _submitting = true;
        string? rejection = SubmitName(Child, given);
        if (rejection is null) return;
        _error.Text = rejection;
        _submitting = false;
    }
}
