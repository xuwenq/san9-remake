namespace San9.Application.AI.Mushu;

/// <summary>
/// 老兵AI（原木梳，最高档/最强）的固定推荐设置；同时读取优化伴侣的电脑AI增强开关（群攻/积极进攻/出征部队数不限/重点部署/积极征兵/取消开局等待）。
/// </summary>
internal static class MushuTuning
{
    /// <summary>与其他 AI 一样读取实时世界信息，不再使用 R1.56 的回合初快照（对敌雾）。</summary>
    internal static readonly bool LiveEnemyInformation = true;
    /// <summary>兵力超过在编武将数 × 该值时停止征兵（与 CompanionPersonnelStrength 每将 1 万封顶一致，避免囤兵不转化）。</summary>
    internal static readonly int SoldiersPerOfficerCap = 15000;
    /// <summary>恢复 R1.56 电脑寻宝：搜索埋宝地域，并允许老兵AI席位在搜索中挖出埋藏宝物。</summary>
    internal static readonly bool TreasureSearchEnabled = true;
    /// <summary>攻击时每名武将可带动的兵力上限（原 R1.56 为 10000；中档放宽到 12000，减少“兵多将少”被截断）。</summary>
    internal static readonly int SoldiersPerOfficerAttackCap = 12000;
    /// <summary>混战档强度：0=关闭、1=稳健、2=强攻、3=疯狂（老兵AI最强档默认 II 档强攻；R1.56 Auto 全 AI 时即 II 档）。</summary>
    internal static readonly int FrenzyLevel = 2;
}
