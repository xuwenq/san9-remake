using San9.Core.Domain;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.51 袭扰层。
///
/// 主力按战役打城，袭扰队负责“把仗打热闹”：贴着自家边境的软目标（守军 ≤7,000 的
/// 关隘、港口、残兵城），用 1–2 名武将、≤8,000 兵去打，打得动就打、打不动就换。
///
/// 三条约束保证它不会变成添油：
/// 1. 只打守军 ≤7,000 的软目标，且必须与自家地盘接壤；
/// 2. 出发城必须是“出得起”的——扣掉留守后还剩 ≥12,000；
/// 3. 袭扰队自身兵力要达到守军 1.2 倍，每旬每支军团最多 3 路（III 档）。
/// </summary>
internal sealed partial class OriginalAiMilitary
{
    private const long RaidDefenseCeiling = 7_000;
    private const long RaidSourceFloor = 12_000;
    private const long RaidTeamCeiling = 8_000;

    internal static bool RaidEnabled = false;   // R1.51b：实测袭扰层与主力抢兵、守成率下降，默认关闭，保留开关备查。

    private void RaidPass()
    {
        if (!RaidEnabled || FrenzyLevel < 2) return;
        int budget = FrenzyLevel >= 3 ? 3 : 2;
        var covered = AssignedSieges();
        var candidates = World.Settlements
            .Where(s => Target(s) && s.OwnerId is not null && !s.IsDormant && !s.IsDestroyed && !covered.Contains(s.Id))
            .Where(s => Defense(s) <= RaidDefenseCeiling)
            .Where(s => Geography.Neighbors(s.Id).Any(p => p.OwnerId == Owner))
            .OrderByDescending(s => s.Kind == SettlementKind.City)
            .ThenBy(s => Defense(s))
            .ToArray();
        int sent = 0;
        foreach (var target in candidates)
        {
            if (sent >= budget || !More) break;
            var sources = WorkSources
                .Where(s => Near(s.Id, target.Id) && s.Morale >= (FrenzyLevel >= 3 ? 88 : 90) &&
                    s.Soldiers - OffensiveReserve(s, target) >= RaidSourceFloor)
                .OrderByDescending(s => s.Soldiers)
                .ToArray();
            foreach (var source in sources)
            {
                long defense = Defense(target);
                long usable = source.Soldiers - OffensiveReserve(source, target);
                if (usable < defense * 12 / 10) continue;
                var people = AttackPeople(source.Id, false);
                if (people.Length == 0) continue;
                var roster = people.Take(Math.Min(2, people.Length)).ToArray();
                long room = Math.Min(usable / 2, Math.Min(RaidTeamCeiling, Capacity(roster[0])));
                if (room < MinimumAttack(source)) continue;
                var command = Deployment(source, roster, (uint)room,
                    new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id), target, null, false);
                if (command is not null && Send(command)) sent++;
                break;
            }
        }
    }
}