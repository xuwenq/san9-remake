using Godot;
using San9.Application;
using San9.Client.Godot.Settings;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>Settings tabs share a single draft and the environment settings controls.</summary>
public partial class KinshipPkSettingsView : SettingsView
{
    private static readonly string[] OriginalLabels =
        ["兵法演出", "单挑演出", "外交演出", "他势力部队的命令", "他势力部队的兵法", "武将的阵亡"];
    private static readonly string[] KinshipLabels =
        ["人才培养", "结义", "婚姻", "虚拟子女", "成年预设", "怀孕概率增强"];

    public SimulationState Initial { get; init; } = null!;
    public UserSettings InitialSettings { get; init; } = null!;
    public Action<UserSettings> ApplySettings { get; init; } = null!;
    public Func<PkSettingsOperation, SessionResult> ApplyWorld { get; init; } = null!;
    public int InitialTab { get; init; }
    /// <summary>Every switchable AI seat with its display name, ordered by force id.</summary>
    public IReadOnlyList<(int ForceId, string Name, AiKind Kind)> AiForces { get; init; } = [];
    public Func<ForceAiKindOperation, SessionResult> ApplyAiKind { get; init; } = null!;

    private PkSettingsOperation _worldDraft = null!;
    private PkSettingsOperation _initialWorld = null!;
    private UserSettings _settingsDraft = null!;
    private UserSettings _savedSettings = null!;
    private readonly Dictionary<int, AiKind> _aiDraft = [];
    private Dictionary<int, AiKind> _aiInitial = [];
    private int _aiPage;

    protected override string Title => "PK设定";
    protected override string[] Tabs => ["原有设定", "人才与亲属", "操作习惯", "AI"];
    protected override int StartTab => InitialTab;
    protected override string[] Labels => SelectedTab switch
    {
        0 => OriginalLabels,
        1 => KinshipLabels,
        2 => ["地图拖拽", "屏蔽探索选项事件", "对话框样式"],
        _ => AiLabels()
    };
    protected override int LabelWidth => 128;
    protected override int ColumnCount => 3;
    protected override int LabelFontSize => 14;
    protected override int ButtonFontSize => 22;
    protected override int MinimumRows => 8;

    public override void _Ready()
    {
        _worldDraft = _initialWorld = new(Initial.OtherForceOrdersVisible, Initial.OtherForceTacticsVisible,
            Initial.BattleDeathsEnabled)
        {
            TraineePromotionEnabled = Initial.TraineePromotionEnabled,
            SwornBrotherhoodEnabled = Initial.SwornBrotherhoodEnabled,
            MarriageEnabled = Initial.MarriageEnabled,
            VirtualChildrenEnabled = Initial.VirtualChildrenEnabled,
            EnhancedPregnancyChance = Initial.EnhancedPregnancyChance,
            AdultPreset = Initial.AdultPreset
        };
        _settingsDraft = _savedSettings = InitialSettings;
        _aiInitial = AiForces.ToDictionary(force => force.ForceId, force => force.Kind);
        foreach (var (forceId, kind) in _aiInitial) _aiDraft[forceId] = kind;
        base._Ready();
    }

    protected override void BuildOptions()
    {
        if (SelectedTab == 0)
        {
            Pair(0, "显示", "不显示", () => _settingsDraft.TacticScenesEnabled,
                value => _settingsDraft = _settingsDraft with { TacticScenesEnabled = value });
            Pair(1, "显示", "不显示", () => _settingsDraft.DuelScenesEnabled,
                value => _settingsDraft = _settingsDraft with { DuelScenesEnabled = value });
            Pair(2, "显示", "不显示", () => _settingsDraft.DiplomacyScenesEnabled,
                value => _settingsDraft = _settingsDraft with { DiplomacyScenesEnabled = value });
            Pair(3, "显示", "不显示", () => _worldDraft.OtherForceOrdersVisible,
                value => _worldDraft = _worldDraft with { OtherForceOrdersVisible = value });
            Pair(4, "显示", "不显示", () => _worldDraft.OtherForceTacticsVisible,
                value => _worldDraft = _worldDraft with { OtherForceTacticsVisible = value });
            Pair(5, "有", "无", () => _worldDraft.BattleDeathsEnabled,
                value => _worldDraft = _worldDraft with { BattleDeathsEnabled = value });
            return;
        }
        if (SelectedTab == 2)
        {
            Pair(0, "中键", "左键", () => _settingsDraft.MapDrag == MapDragButton.Middle,
                middle => _settingsDraft = _settingsDraft with { MapDrag = middle ? MapDragButton.Middle : MapDragButton.Left });
            Pair(1, "开启", "关闭", () => _settingsDraft.SuppressSearchChoiceEvents,
                value => _settingsDraft = _settingsDraft with { SuppressSearchChoiceEvents = value });
            Pair(2, "全身", "半身", () => _settingsDraft.DialogueStyle == DialogueStyle.Full,
                full => _settingsDraft = _settingsDraft with { DialogueStyle = full ? DialogueStyle.Full : DialogueStyle.Bust });
            return;
        }
        if (SelectedTab == 3)
        {
            BuildAiOptions();
            return;
        }
        Pair(0, "开启", "关闭", () => _worldDraft.TraineePromotionEnabled,
            value => _worldDraft = _worldDraft with { TraineePromotionEnabled = value });
        Pair(1, "开启", "关闭", () => _worldDraft.SwornBrotherhoodEnabled,
            value => _worldDraft = _worldDraft with { SwornBrotherhoodEnabled = value });
        Pair(2, "开启", "关闭", () => _worldDraft.MarriageEnabled,
            value => _worldDraft = _worldDraft with { MarriageEnabled = value });
        Pair(3, "开启", "关闭", () => _worldDraft.VirtualChildrenEnabled,
            value => _worldDraft = _worldDraft with { VirtualChildrenEnabled = value });
        Adult("1年", 0, KinshipAdultPreset.OneXun);
        Adult("12年", 1, KinshipAdultPreset.TwelveXun);
        Adult("16年", 2, KinshipAdultPreset.SixteenXun);
        Pair(5, "开启", "关闭", () => _worldDraft.EnhancedPregnancyChance == true,
            value => _worldDraft = _worldDraft with { EnhancedPregnancyChance = value });
        Note($"每旬初始怀孕概率　关闭 {KinshipRules.StandardPregnancyPercent}%　开启 {KinshipRules.EnhancedPregnancyPercent}%\n" +
            "每多一名已出生子女，概率降低 0.2 个百分点。", 6);
    }

    private const int AiPageSize = 5;

    private int AiPageCount => Math.Max(1, (AiForces.Count + AiPageSize - 1) / AiPageSize);

    private IEnumerable<(int ForceId, string Name, AiKind Kind)> AiPage =>
        AiForces.Skip(_aiPage * AiPageSize).Take(AiPageSize);

    private string[] AiLabels()
    {
        _aiPage = Math.Clamp(_aiPage, 0, AiPageCount - 1);
        var labels = AiPage.Select(force => force.Name).ToList();
        while (labels.Count < AiPageSize) labels.Add("");
        labels.Add($"{_aiPage + 1}/{AiPageCount}页  {AiForces.Count}势力");
        labels.Add("新AI（所有页）");
        return [.. labels];
    }

    private void BuildAiOptions()
    {
        int row = 0;
        foreach (var force in AiPage)
        {
            int forceId = force.ForceId;
            Option("原版", 0, row, () => SetAiKind(forceId, AiKind.Original),
                () => _aiDraft.GetValueOrDefault(forceId, AiKind.Original) == AiKind.Original);
            Option("新AI", 1, row, () => SetAiKind(forceId, AiKind.Enhanced),
                () => _aiDraft.GetValueOrDefault(forceId, AiKind.Original) == AiKind.Enhanced);
            row++;
        }
        Option("上一页", 0, AiPageSize, _aiPage > 0 ? () => TurnAiPage(-1) : null, () => false);
        Option("下一页", 1, AiPageSize, _aiPage + 1 < AiPageCount ? () => TurnAiPage(1) : null, () => false);
        bool any = _aiDraft.Count > 0;
        Option("全部开启", 0, AiPageSize + 1, any ? () => SetAllAiKinds(AiKind.Enhanced) : null,
            () => any && _aiDraft.Values.All(kind => kind == AiKind.Enhanced));
        Option("全部关闭", 1, AiPageSize + 1, any ? () => SetAllAiKinds(AiKind.Original) : null,
            () => any && _aiDraft.Values.All(kind => kind == AiKind.Original));
    }

    private void SetAiKind(int forceId, AiKind kind) => _aiDraft[forceId] = kind;

    private void SetAllAiKinds(AiKind kind)
    {
        foreach (int forceId in _aiDraft.Keys.ToList()) _aiDraft[forceId] = kind;
    }

    private void TurnAiPage(int delta)
    {
        _aiPage = Math.Clamp(_aiPage + delta, 0, AiPageCount - 1);
        // Rebuilding frees the pressed button, so defer until the signal returns.
        Callable.From(RebuildRows).CallDeferred();
    }

    private void Pair(int row, string on, string off, Func<bool> selected, Action<bool> choose)
    {
        Option(on, 0, row, () => choose(true), selected);
        Option(off, 1, row, () => choose(false), () => !selected());
    }

    private void Adult(string title, int column, KinshipAdultPreset preset) =>
        Option(title, column, 4, () => _worldDraft = _worldDraft with { AdultPreset = preset },
            () => _worldDraft.AdultPreset == preset);

    protected override void Confirm()
    {
        if (_settingsDraft != _savedSettings)
        {
            try { ApplySettings(_settingsDraft); _savedSettings = _settingsDraft; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                ShowFailure($"PK设定保存失败：\n{error.Message}");
                return;
            }
        }
        if (_worldDraft != _initialWorld)
        {
            var result = ApplyWorld(_worldDraft);
            if (result.Disposition != SessionDisposition.Accepted)
            {
                ShowFailure($"战局设定未能执行：{result.Rejection}");
                return;
            }
            _initialWorld = _worldDraft;
        }
        var failures = new List<string>();
        foreach (var (forceId, kind) in _aiDraft)
        {
            if (_aiInitial.GetValueOrDefault(forceId, AiKind.Original) == kind) continue;
            var result = ApplyAiKind(new ForceAiKindOperation(forceId, kind));
            if (result.Disposition == SessionDisposition.Accepted) _aiInitial[forceId] = kind;
            else failures.Add($"{NameOf(forceId)}：{result.Rejection}");
        }
        if (failures.Count > 0)
        {
            ShowFailure("AI 类型切换未全部生效：\n" + string.Join("\n", failures.Take(6)) +
                (failures.Count > 6 ? $"\n其余 {failures.Count - 6} 个势力同样失败。" : ""));
            return;
        }
        Closed();
    }

    private string NameOf(int forceId) => _aiDraft.ContainsKey(forceId)
        ? AiForces.FirstOrDefault(force => force.ForceId == forceId).Name ?? $"势力 {forceId}"
        : $"势力 {forceId}";
}
