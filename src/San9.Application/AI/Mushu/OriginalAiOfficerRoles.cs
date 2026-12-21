using San9.Core.Domain;

namespace San9.Application.AI.Mushu;

/// <summary>Officer role predicates shared by the personnel and economy planners.</summary>
internal static class OriginalAiOfficerRoles
{
    // 计略型武将：智高武低、会“打城”的非武力兵法、计略熟练压过射术。
    // 这类人是攻城队的主将人选，不该被搜索/杂役长期占满。
    internal static bool SiegeCore(OfficerState officer, OfficerAbilities ability, MilitaryRulebook? military)
    {
        if (military is null) return false;
        if (ability.Intelligence < 75 || ability.War >= 75) return false;
        if (!officer.LearnedTactics.Any(id => military.Tactics.TryGetValue(id, out var tactic) &&
            tactic.AffectsFacilities && tactic.Effect is not TacticEffect.Martial)) return false;
        int strategic = Math.Max(officer.TacticProficiencies[7], officer.TacticProficiencies[8]);
        return strategic >= 300 && strategic >= officer.TacticProficiencies[3];
    }

    // 能打的人：统率或武力到 85。搜索不需要他们，上战场/练兵更值。
    internal static bool CombatAsset(OfficerAbilities ability) => ability.Leadership >= 85 || ability.War >= 85;

    // 杂役搜索只交给纯文官：不能打、也不是计略核心。
    internal static bool MayScout(OfficerState officer, OfficerAbilities ability, MilitaryRulebook? military) =>
        !CombatAsset(ability) && !SiegeCore(officer, ability, military);
}
