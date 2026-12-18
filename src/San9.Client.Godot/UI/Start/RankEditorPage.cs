using Godot;
using San9.Content.Scenarios;

namespace San9.Client.Godot;

public partial class RankEditorPage : SharedCatalogEditorPage
{
    private SharedCatalogActions _actions = null!;
    public override bool HasPendingChanges => _actions.Busy;
    public override bool CommitPending() => !_actions.Busy;
    protected override string RestoreText => "恢复爵位及顺序";
    protected override string RestoreTooltip => "恢复所选爵位的资料和整份爵位顺序，保留其他爵位的独立资料修改。";
    protected override void BuildSidebarActions(VBoxContainer sidebar)
    {
        _actions = new()
        {
            Page = this, Subject = "爵位", Identity = "Rank", Current = () => Current,
            CanDelete = Workspace.IsCreatedRank, EntryName = id => Workspace.GetRank(id).Name,
            Create = async (id, token) => (await Workspace.CreateRankAsync(id, token)).Id,
            Delete = Workspace.DeleteRankAsync, Select = SelectEntry
        };
        sidebar.AddChild(_actions);
    }
    protected override void RefreshActions() => _actions.Refresh();
    protected override ItemList CreateList() => new CatalogOrderList
    {
        CanReorder = () => !_actions.Busy && !IsFiltering && CanProcess(),
        CanDragItem = id => !Workspace.GetRank(id).IsUnranked,
        MaximumDropSlot = () => Workspace.Ranks.Count - 1,
        Reorder = (id, index) =>
        {
            if (Workspace.MoveRankTo(id, index)) { SelectEntry(id); Status("已调整爵位顺序及前两项身份，尚未保存。"); }
        },
        TooltipText = "拖动调整爵位顺序；前两项为皇帝、称帝前置，无爵位固定末尾。"
    };
    protected override string Subject => "爵位";
    protected override IEnumerable<(int Id, string Name)> Entries => Workspace.OrderedRanks.Select(r => (r.Id, r.Name));
    protected override Action<int, string> Rename => (id, value) => Edit(id, p => p with { Name = value });
    protected override bool Changed(int id) => Workspace.IsRankChanged(id);
    protected override void Restore(int id) => Workspace.RestoreRank(id);
    private void Edit(int id, Func<RankDefinition, RankDefinition> change) => Workspace.SetRank(change(Workspace.GetRank(id)));
    protected override void BuildForm(int id)
    {
        var rank = Workspace.GetRank(id);
        TextField("描述", rank.Description, v => Edit(id, p => p with { Description = v }), true, "RankDescription");
        var basics = Section("基本参数");
        Number(basics, "带兵量", rank.CommandCapacity, 0, uint.MaxValue, v => Edit(id, p => p with { CommandCapacity = (uint)v }), "RankCapacity");
        Number(basics, "所需信望", rank.RequiredTrust, 0, int.MaxValue, v => Edit(id, p => p with { RequiredTrust = (int)v }), "RankRequiredTrust");
        Number(basics, "忠诚加成", rank.LoyaltyBonus, 0, int.MaxValue, v => Edit(id, p => p with { LoyaltyBonus = (int)v }), "RankLoyaltyBonus");
        var marriage = Section("君主婚姻", "按当前爵位计算，已故配偶不占席位，但计入累计费用。");
        var ranked = Workspace.OrderedRanks.Where(r => !r.IsUnranked).ToArray();
        int step = rank.IsUnranked ? 0 : ranked.Count(r => r.Precedence <= rank.Precedence);
        int standard = San9.Core.Simulation.KinshipRules.DefaultSpouseLimit(step, ranked.Length);
        ContentEditorControls.Caption(marriage, "配偶上限");
        var limits = new HBoxContainer(); marriage.AddChild(limits);
        var limit = ContentEditorControls.NumericInput(limits, rank.SpouseLimit ?? standard, 0, 999,
            Guard<double>(value => Edit(id, p => p with { SpouseLimit = (int)value })), "RankSpouseLimit",
            "直接修改人数；0 禁止新增婚姻。恢复默认后随爵位顺序调整。");
        var reset = new Button { Text = $"默认值 {standard}" };
        reset.Pressed += () => { limit.SetValueNoSignal(standard); Edit(id, p => p with { SpouseLimit = null }); SelectEntry(id); };
        limits.AddChild(reset);
        Number(marriage, "首婚费用（金）", rank.FirstMarriageCost ?? 1000, 0, int.MaxValue - 1,
            v => Edit(id, p => p with { FirstMarriageCost = (int)v }), "RankFirstMarriageCost");
        Number(marriage, "每次递增（金）", rank.MarriageCostStep ?? 1000, 0, int.MaxValue - 1,
            v => Edit(id, p => p with { MarriageCostStep = (int)v }), "RankMarriageCostStep",
            "本次费用 = 首婚费用 + 累计配偶数 × 递增金额。设为 0 即固定费用。");
        var flags = Options("爵位属性");
        Toggle(flags, "自动填补优先考虑四维总和", rank.PreferBalancedOfficeCandidates, v => Edit(id, p => p with { PreferBalancedOfficeCandidates = v }), "RankBalancedCandidates");
    }
}
