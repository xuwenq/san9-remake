using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.24：攻城批次的“护卫队目标转换”。纯旬级：不新增日内推进，不跟随器械，
/// 每旬只做一次目标判定。目的：攻城时近战队的价值是挡掉能杀器械的敌队、
/// 清掉能让我方停摆的军师队，而不是各自追最近的人；打完不回城，继续压城。
/// </summary>
internal sealed partial class OriginalAiMilitary
{
    /// <summary>每旬改令的硬上限，挂进已有的 attempt 预算，不另开通道。</summary>
    private const int EscortRetargetBudget = 4;

    private bool IsSiegeFormation(int formationId) => Policy.Formations.Any(p => p.Value == formationId &&
        p.Key is OriginalAiFormationRole.Catapult or OriginalAiFormationRole.Ram or
            OriginalAiFormationRole.SiegeTower or OriginalAiFormationRole.Elephant);

    /// <summary>近战队目标转换主流程。只在已有我方部队正在攻城时执行。</summary>
    private void RetargetSiegeEscorts()
    {
        var besieged = World.Units
            .Where(u => Active(u) && Direct(u) && u.OwnerId == Owner &&
                u.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null })
            .Select(u => u.Order!.SettlementId!.Value).Distinct().ToArray();
        if (besieged.Length == 0) return;

        int Home(UnitState unit) => besieged
            .OrderBy(id => World.Settlements.FirstOrDefault(s => s.Id == id) is { } place
                ? MapCoordinates.Distance(unit.Position, rules.Place(place).Position) : double.MaxValue).First();

        // 压城中的近战队：本旬的候选。已转为追击的队单独处理，命令不携带原目标。
        var field = World.Units
            .Where(u => Active(u) && Direct(u) && u.OwnerId == Owner &&
                u.FormationId is int f && !IsSiegeFormation(f) &&
                u.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: int s } && besieged.Contains(s))
            .ToArray();

        var siegeUnits = World.Units
            .Where(u => Active(u) && Direct(u) && u.OwnerId == Owner &&
                u.Order is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: not null } &&
                u.FormationId is int f && IsSiegeFormation(f))
            .ToArray();
        var siegeIds = siegeUnits.Select(u => u.Id).ToHashSet();
        var enemies = World.Units
            .Where(u => Active(u) && !u.IsEmbedded && !u.IsPersonnel && Opponent(u.OwnerId) &&
                u.Condition is not (UnitCondition.Routed or UnitCondition.Disguised))
            .ToArray();

        // 追击中的近战队：贴着器械、打完要回压城，不打就回城。
        var hunting = World.Units
            .Where(u => Active(u) && Direct(u) && u.OwnerId == Owner &&
                u.FormationId is int f && !IsSiegeFormation(f) &&
                u.Order is { Kind: MilitaryOrderKind.AttackUnit } &&
                siegeUnits.Any(s => MapCoordinates.Distance(u.Position, s.Position) <= 12))
            .ToArray();

        int budget = EscortRetargetBudget;

        if (enemies.Length > 0)
            foreach (var unit in field)
            {
                if (budget <= 0 || !More) break;
                if (unit.Order is { Kind: MilitaryOrderKind.AttackUnit }) continue; // 已在追击，本旬不重判
                // 收尾例外：耐久 ≤20 或守军 <1000 时，压城本身就是最高优先级。
                if (World.Settlements.FirstOrDefault(s => s.Id == Home(unit)) is { } place &&
                    (place.Durability <= 20 || place.Soldiers < 1000)) continue;

                int reach = EscortReachOf(unit);
                UnitState? best = null;
                long bestScore = 0;
                foreach (var enemy in enemies)
                {
                    int distance = (int)MapCoordinates.Distance(unit.Position, enemy.Position);
                    if (distance > reach) continue;
                    long tier = Tier(enemy, siegeIds, siegeUnits) switch { 1 => 10000, 2 => 5000, _ => 1000 };
                    long score = tier - distance * 50L;
                    if (score > bestScore) { bestScore = score; best = enemy; }
                }
                if (best is null || bestScore < 900) continue;
                if (Reorder(unit, new MilitaryOrder(MilitaryOrderKind.AttackUnit, null, null) { UnitId = best.Id })) budget--;
            }

        // 战后归位：追击目标已消失的队，回到原攻城目标继续打，而不是回城。
        foreach (var unit in hunting)
        {
            if (budget <= 0 || !More) break;
            if (unit.Order is not { Kind: MilitaryOrderKind.AttackUnit, UnitId: int enemyId }) continue;
            if (World.Units.FirstOrDefault(u => u.Id == enemyId) is { } enemy && enemy.Soldiers > 0 &&
                Active(enemy) && enemy.Condition is UnitCondition.Normal or UnitCondition.HighSpirits) continue;
            if (Reorder(unit, new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, Home(unit)))) budget--;
        }
    }

    /// <summary>护卫队机动半径：按主将兵科，骑 6 格、弓骑/弩 5 格、步 3 格。</summary>
    private int EscortReachOf(UnitState unit)
    {
        if (unit.CommanderId is int id && World.Officers.FirstOrDefault(p => p.Id == id) is { } commander &&
            commander.EquippedTacticId is int tactic && rules.Tactics.TryGetValue(tactic, out var rule) &&
            rule.Category is int category)
            return category switch { 1 => 6, 2 or 3 => 5, _ => 3 };
        return 3;
    }

    /// <summary>1 = 袭械队；2 = 军师队；3 = 其他。</summary>
    private int Tier(UnitState enemy, HashSet<int> siegeIds, UnitState[] siegeUnits)
    {
        if (enemy.EffectiveOrder is { Kind: MilitaryOrderKind.AttackUnit, UnitId: int aim } && siegeIds.Contains(aim))
            return 1;
        foreach (var siege in siegeUnits)
            if (MapCoordinates.Distance(enemy.Position, siege.Position) <= 1) return 1;
        if (CommanderIntelligence(enemy) >= 70 && HasDamagingStratagem(enemy)) return 2;
        return 3;
    }

    private int CommanderIntelligence(UnitState enemy) =>
        enemy.CommanderId is int id && World.Officers.FirstOrDefault(p => p.Id == id) is { } commander
            ? Ability(commander).Intelligence : 0;

    /// <summary>只有混乱/攻心/幻术/妖术算杀伤；辱骂、鼓舞 power 为 0，不算。</summary>
    private bool HasDamagingStratagem(UnitState enemy)
    {
        foreach (var member in World.Officers.Where(p => p.UnitId == enemy.Id && p.IsServing))
            if (member.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) &&
                tactic.Effect is TacticEffect.Confusion or TacticEffect.Defection or
                    TacticEffect.Illusion or TacticEffect.Sorcery)
                return true;
        return false;
    }

    private bool Reorder(UnitState unit, MilitaryOrder order)
    {
        var command = new OrderUnitCommand(SimulationIdentity.Command(World.Simulation.NextSequence, Owner), Owner,
            World.Simulation.NextSequence, unit.Id, order) { Policies = Policies() };
        return Legal(command) && Send(command);
    }
}
