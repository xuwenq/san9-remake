using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.12：纯看海/全 AI 局面下的主动混战档。
/// 没有玩家控制席时，AI 不再按“守家优先”的保守预算屯兵，而是主动选邻国开战、
/// 放宽攻击留守与粮草/军费预算，让各方持续出兵。正常有玩家的对局不启用。
/// </summary>
internal static class OriginalAiFrenzy
{
    internal static bool Active(WorldSnapshot world) => MushuTuning.FrenzyLevel > 0;

    /// <summary>R1.44：伴侣开关可强制启用或关闭混战档；Auto 保持原来的自动判定。</summary>
    internal static bool Active(CompanionSettings settings, WorldSnapshot world) => MushuTuning.FrenzyLevel > 0;

    /// <summary>R1.45：返回混战强度 0（无）到 3（疯狂）。Auto 命中旧判定时按 II 档运行。</summary>
    internal static int Level(CompanionSettings settings, WorldSnapshot world) => MushuTuning.FrenzyLevel;

    internal static bool Active(SimulationState simulation) => MushuTuning.FrenzyLevel > 0;

    internal static bool Active(ImmutableArray<ControlSeat> controls) => MushuTuning.FrenzyLevel > 0;
}
