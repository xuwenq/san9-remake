using System.Collections.Immutable;
using Godot;
using San9.Application;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Text;

namespace San9.Client.Godot;

/// <summary>
/// 特殊探索 / 祭祀事件一览：按事件列出效果、地点与依赖条件、本局执行情况（含执行人），
/// 可按「未执行优先 / 本势力辖区优先 / 地点 / 名称」排序。
/// </summary>
public partial class SearchEventsView : Control
{
    public GameSession Session { get; init; } = null!;
    public TextCatalog Texts { get; init; } = null!;
    public CommandPresentation Presentation { get; init; } = CommandPresentation.Empty;
    public Action Closed { get; init; } = null!;

    private enum SortMode { Unfinished, Territory, Place, Name }

    private const float NameWidth = 150, EffectWidth = 220, PlaceWidth = 310, StatusWidth = 190;
    private readonly Dictionary<SortMode, Button> _sortButtons = [];
    private Label _summary = null!;
    private VBoxContainer _list = null!;
    private ScrollContainer _scroll = null!;
    private SortMode _sort = SortMode.Unfinished;
    private bool _descending;
    private long _lastRevision = -1;
    private ImmutableArray<SearchEventRow> _rows = [];
    private readonly List<Label> _columnHeaders = [];

    public override void _Ready()
    {
        Size = new(1024, 768);
        MouseFilter = MouseFilterEnum.Stop;
        Theme = GameDialogTheme.Create(this);
        AddChild(new ColorRect { Color = new(0, 0, 0, .45f), Size = Size, MouseFilter = MouseFilterEnum.Ignore });
        var panel = new PanelContainer { Position = new(32, 44), Size = new(960, 680) };
        var style = KinshipChrome.Box(new Color("191f24"), new Color("b49560"));
        style.ContentMarginLeft = style.ContentMarginRight = style.ContentMarginTop = style.ContentMarginBottom = 18;
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);
        var root = new VBoxContainer();
        root.AddThemeConstantOverride("separation", 8);
        panel.AddChild(root);

        var header = new HBoxContainer();
        header.AddThemeConstantOverride("separation", 12);
        root.AddChild(header);
        var title = new Label { Text = "探索事件一览" };
        title.AddThemeFontSizeOverride("font_size", 23);
        title.AddThemeColorOverride("font_color", new Color("f3e5bf"));
        header.AddChild(title);
        _summary = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, HorizontalAlignment = HorizontalAlignment.Right };
        _summary.AddThemeFontSizeOverride("font_size", 14);
        _summary.AddThemeColorOverride("font_color", new Color("d6c8a8"));
        header.AddChild(_summary);
        var close = new Button { Text = "返回", CustomMinimumSize = new(90, 34) };
        close.Pressed += () => Closed();
        header.AddChild(close);

        var note = new Label
        {
            Text = "列出本局特殊探索、祭祀、学者、访问、神兽、异书等事件（不含除虎害、治疗、商人投资、民变等可重复随机事件）。\n"
                + "「执行情况」按本局记录显示执行人与时间；旧存档仅能确认是否已执行。条件按当前本势力状态提示。",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        note.AddThemeFontSizeOverride("font_size", 14);
        note.AddThemeColorOverride("font_color", new Color("c8b998"));
        root.AddChild(note);

        var sortBar = new HBoxContainer();
        sortBar.AddThemeConstantOverride("separation", 8);
        root.AddChild(sortBar);
        var sortLabel = new Label { Text = "排序：" };
        sortLabel.AddThemeFontSizeOverride("font_size", 14);
        sortLabel.AddThemeColorOverride("font_color", new Color("eac587"));
        sortBar.AddChild(sortLabel);
        foreach (var (mode, text) in new[] { (SortMode.Unfinished, "未执行优先"), (SortMode.Territory, "本势力辖区优先"),
            (SortMode.Place, "按地点"), (SortMode.Name, "按名称") })
        {
            var modeCopy = mode;
            var button = new Button { CustomMinimumSize = new(118, 30) };
            button.AddThemeFontSizeOverride("font_size", 14);
            button.Pressed += () => SelectSort(modeCopy);
            sortBar.AddChild(button);
            _sortButtons[mode] = button;
        }

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 8);
        root.AddChild(columns);
        AddColumn(columns, "事件名称", NameWidth, new Color("eac587"));
        AddColumn(columns, "效果", EffectWidth, new Color("eac587"));
        AddColumn(columns, "执行地点与条件", PlaceWidth, new Color("eac587"));
        AddColumn(columns, "执行情况", StatusWidth, new Color("eac587"));

        _scroll = new ScrollContainer
        {
            CustomMinimumSize = new(0, 430), SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        root.AddChild(_scroll);
        _list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _list.AddThemeConstantOverride("separation", 4);
        _scroll.AddChild(_list);

        UpdateSortButtons();
        Refresh();
    }

    public override void _Process(double delta)
    {
        if (Session.Snapshot.Revision != _lastRevision) Refresh();
    }

    private void AddColumn(HBoxContainer parent, string text, float width, Color color)
    {
        var label = new Label
        {
            Text = text, CustomMinimumSize = new Vector2(width, 0), SizeFlagsVertical = SizeFlags.ShrinkBegin
        };
        label.AddThemeFontSizeOverride("font_size", 15);
        label.AddThemeColorOverride("font_color", color);
        parent.AddChild(label);
        _columnHeaders.Add(label);
    }

    private void SelectSort(SortMode mode)
    {
        if (_sort == mode) _descending = !_descending;
        else { _sort = mode; _descending = false; }
        UpdateSortButtons();
        RebuildList();
    }

    private void UpdateSortButtons()
    {
        foreach (var (mode, button) in _sortButtons)
        {
            bool active = mode == _sort;
            string baseText = mode switch
            {
                SortMode.Unfinished => "未执行优先",
                SortMode.Territory => "本势力辖区优先",
                SortMode.Place => "按地点",
                _ => "按名称"
            };
            button.Text = active ? $"{baseText} {(_descending ? "▼" : "▲")}" : baseText;
        }
    }

    private void Refresh()
    {
        _lastRevision = Session.Snapshot.Revision;
        _rows = Session.SearchEventJournal(Texts, Presentation);
        int executed = _rows.Count(row => row.Executed);
        int territory = _rows.Count(row => row.InTerritory);
        int searchable = _rows.Count(row => !row.Executed && row.Searchable);
        _summary.Text = $"共 {_rows.Length} 项 · 未执行 {_rows.Length - executed} · 本势力辖区 {territory} · 可探索 {searchable}";
        RebuildList();
    }

    private IEnumerable<SearchEventRow> SortedRows()
    {
        IEnumerable<SearchEventRow> ordered = _sort switch
        {
            SortMode.Unfinished => _rows.OrderBy(row => row.Executed ? 1 : 0)
                .ThenBy(row => row.InTerritory ? 0 : 1).ThenBy(row => row.PlaceName, StringComparer.Ordinal)
                .ThenBy(row => row.Name, StringComparer.Ordinal),
            SortMode.Territory => _rows.OrderBy(row => row.InTerritory ? 0 : 1)
                .ThenBy(row => row.Executed ? 1 : 0).ThenBy(row => row.PlaceName, StringComparer.Ordinal)
                .ThenBy(row => row.Name, StringComparer.Ordinal),
            SortMode.Place => _rows.OrderBy(row => row.PlaceName, StringComparer.Ordinal)
                .ThenBy(row => row.Executed ? 1 : 0).ThenBy(row => row.Name, StringComparer.Ordinal),
            _ => _rows.OrderBy(row => row.Name, StringComparer.Ordinal)
                .ThenBy(row => row.PlaceName, StringComparer.Ordinal)
        };
        if (!_descending) return ordered;
        // 反向显示主排序方向；未执行/辖区优先的降序即“已执行/非辖区优先”。
        return _sort switch
        {
            SortMode.Unfinished => _rows.OrderByDescending(row => row.Executed ? 1 : 0)
                .ThenBy(row => row.InTerritory ? 0 : 1).ThenBy(row => row.PlaceName, StringComparer.Ordinal)
                .ThenBy(row => row.Name, StringComparer.Ordinal),
            SortMode.Territory => _rows.OrderByDescending(row => row.InTerritory ? 0 : 1)
                .ThenBy(row => row.Executed ? 1 : 0).ThenBy(row => row.PlaceName, StringComparer.Ordinal)
                .ThenBy(row => row.Name, StringComparer.Ordinal),
            SortMode.Place => _rows.OrderByDescending(row => row.PlaceName, StringComparer.Ordinal)
                .ThenBy(row => row.Executed ? 1 : 0).ThenBy(row => row.Name, StringComparer.Ordinal),
            _ => _rows.OrderByDescending(row => row.Name, StringComparer.Ordinal)
                .ThenBy(row => row.PlaceName, StringComparer.Ordinal)
        };
    }

    private void RebuildList()
    {
        foreach (Node child in _list.GetChildren()) { _list.RemoveChild(child); child.QueueFree(); }
        int count = 0;
        foreach (var row in SortedRows())
        {
            _list.AddChild(BuildRow(row, count++));
        }
        if (count == 0)
            _list.AddChild(new Label { Text = "当前剧本没有可列出的特殊探索事件。" });
    }

    private Control BuildRow(SearchEventRow row, int index)
    {
        var fill = row.Executed ? new Color("1c2226") : index % 2 == 0 ? new Color("232b31") : new Color("1f262c");
        var edge = row.InTerritory && !row.Executed ? new Color("8a7a52") : new Color("3f3a31");
        var box = KinshipChrome.Box(fill, edge);
        box.ContentMarginLeft = box.ContentMarginRight = 6;
        box.ContentMarginTop = box.ContentMarginBottom = 5;
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", box);
        var line = new HBoxContainer();
        line.AddThemeConstantOverride("separation", 8);
        panel.AddChild(line);

        var nameColor = row.Executed ? new Color("9fb4a6") : new Color("f3e5bf");
        AddCell(line, row.Name, NameWidth, nameColor, 15);
        AddCell(line, row.Effect, EffectWidth, new Color("d6c8a8"), 14);
        string placeText = row.PlaceName + TerritoryTag(row) + "\n" + row.Condition;
        var placeColor = row.InTerritory ? new Color("a8d8a0") : row.Searchable ? new Color("c8b998") : new Color("b59a8a");
        AddCell(line, placeText, PlaceWidth, placeColor, 14);
        var statusColor = row.Executed ? new Color("8fd18f") : new Color("eac587");
        AddCell(line, row.Status, StatusWidth, statusColor, 14);
        return panel;
    }

    private static string TerritoryTag(SearchEventRow row)
    {
        if (row.PlaceId <= 0) return "";
        if (row.InTerritory) return "（本势力辖区）";
        return row.Searchable ? "（无主/可探索）" : "（他势力）";
    }

    private static void AddCell(HBoxContainer line, string text, float width, Color color, int fontSize)
    {
        var label = new Label
        {
            Text = text, CustomMinimumSize = new Vector2(width, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_color", color);
        line.AddChild(label);
    }
}
