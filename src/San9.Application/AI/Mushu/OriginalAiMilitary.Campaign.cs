using San9.Core.Domain;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.50 战役层。
///
/// 目标：把“每旬各自挑最近的目标、零散往外派队”改成“按目标算一次性需要多少兵、
/// 一次投够、够了就换方向”。
///
/// 三条规则（只在混战 II / III 档生效，I 档与非混战局完全不受影响）：
/// 1. 饱和闸门：目标上已经投入的兵力 ≥ 需求 × 1.2，本旬不再向它加兵。
/// 2. 添油闸门：目标已有部队在打，但这一波补不上剩余缺口的一半以上，就不派——
///    零散小队上去只会被守军逐个吃掉，既掉士气又送将。
/// 3. 决战门槛：没有存量部队时，可用兵力必须达到守军（含援军预测）的指定比例才开打，
///    II 档 1.15 : 1，III 档 1.00 : 1；低于这个比例先在自己城里攒兵，等下一旬合兵再打。
/// </summary>
internal sealed partial class OriginalAiMilitary
{
    /// <summary>已经投向该目标的在途/在战兵力。</summary>
    private long CampaignCommitted(SettlementState target) => World.Units
        .Where(u => u.OwnerId == Owner && Active(u) &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: var destination } &&
            destination == target.Id)
        .Sum(u => (long)u.Soldiers);

    /// <summary>开局至今走过的旬数（用于中盘/末盘分档）。</summary>
    private int ElapsedXun()
    {
        var c = World.Clock; var s = World.Simulation.Started;
        return (c.Year - s.Year) * 36 + (c.Month - s.Month) * 3 + (c.Day - 1) / 10 - (s.Day - 1) / 10;
    }

    /// <summary>兵还没滚起来的中盘：先抢窗口，别干等。旬 160（第 5 年）之后恢复重拳标准。</summary>
    internal static bool RushEnabled = false;   // R1.52 实测：放宽门槛只换来早盘易手，战斗次数不增、地盘 -15%，默认关闭。
    private bool CampaignRushPhase => RushEnabled && FrenzyLevel >= 3 && ElapsedXun() < 160;

    /// <summary>一次吃掉这个目标需要投入的兵力（按守军 + 援军预测折算）。</summary>
    private long CampaignRequirement(SettlementState target, long defense)
    {
        // R1.52：分时门槛。中盘 III 档 135%→110%，把“攒够再打”的等待换成战场数量；
        // 末盘兵力滚起来以后回到 135%，避免后期用小兵力硬啃坚城。
        int percent = FrenzyLevel switch { 3 => CampaignRushPhase ? 110 : 135, 2 => 115, _ => 100 };
        long need = defense * percent / 100;
        long floor = target.Kind == SettlementKind.City ? 12_000 : 6_000;
        return Math.Max(need, floor);
    }

    /// <summary>没有存量部队时，开打所需的最低兵力优势（百分比）。</summary>
    private int CampaignOpeningRatio => FrenzyLevel switch { 3 => CampaignRushPhase ? 90 : 100, 2 => 110, _ => 0 };

    /// <summary>目标是已经被打残、只差一脚的软目标——允许低于决战门槛补刀。</summary>
    private bool CampaignSoftTarget(SettlementState target, long defense) =>
        defense <= (target.Kind == SettlementKind.City ? 6_000 : 3_000);
}