using San9.Core.Domain;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.9 防御/野战出击编队：沿用攻城的“同系优先、3 人优先、前排高武”口径，
/// 但防御队不追求攻城远程输出，而是先看本城武将池哪一系能组出完整队。
/// 纯军师最多 1 人，且只在确实需要反制敌方计略时占用第三槽。
/// </summary>
internal sealed partial class OriginalAiMilitary
{
    private sealed record DefenseTeam(OfficerState Leader, int Category, OfficerState[] Members,
        OfficerState? Strategist, int? CounterTactic, long Score);

    private OfficerState[] DefenseRoster(OfficerState[] officers, UnitState enemy, int slots, int deputies = 1)
    {
        if (officers.Length < 2 || slots < 2) return [];
        var threat = AssessUnitIntel(enemy);
        // 阵形容量只要求容纳“这一队最多 3 人”，不能拿全城武将人数去筛，
        // 否则城里人一多，所有 5 人阵都会被判为不可选，防御直接退化成单将。
        var formationPool = officers.Take(Math.Min(slots, officers.Length)).ToArray();
        var formations = AvailableFormations(formationPool, false, Corps.Treasury.Money);
        var candidates = new List<DefenseTeam>();

        // 不预设“防御就该用弓弩”。逐系评估本城能组出的完整队，取质量最高的一系。
        foreach (int category in new[] { 0, 1, 2, 3 })
        {
            if (!formations.Any(f => PreferredFormations(category).Contains(f.Id))) continue;
            var leaders = officers.Where(p => CanLeadCategory(p, category)).ToArray();
            if (leaders.Length == 0) continue;
            var leader = leaders
                .OrderByDescending(p => Ability(p).War >= 75)
                .ThenByDescending(p => CommanderCategoryScore(p, category))
                .ThenBy(p => p.Id)
                .First();
            var team = BuildDefenseTeam(leader, category, officers, slots, threat);
            if (team is not null) candidates.Add(team);
        }

        var best = candidates
            .OrderByDescending(t => EnemyUsesInfantry(enemy) && t.Category == 0)
            .ThenByDescending(t => t.Score)
            .ThenByDescending(t => t.Members.Length)
            .ThenBy(t => t.Leader.Id)
            .FirstOrDefault();
        if (best is null)
        {
            // R1.28：凑不出同系队时先“硬凑”：按武力把队填到 2 人（不要求同系连锁），
            // 再把剩余槽位交给计略副将。只有城里真的只剩 1 名武将时才单将出击——
            // 城里明明还有人却只派一个，等于白送人头。
            var ranked = officers.OrderByDescending(p => Ability(p).War)
                .ThenByDescending(p => Ability(p).Leadership).ThenBy(p => p.Id).ToArray();
            var only = ranked[0];
            if (BestMartialCategory(only) is int onlyCategory) selectedCategories[only.Id] = onlyCategory;
            var spare = new[] { only };
            if (officers.Length >= 2 && slots >= 2 && ranked[1] is { } partner)
                spare = [only, partner];
            var spareIds = new List<int>();
            for (int i = 0; i < deputies && spare.Length < Math.Min(5, Math.Max(2, slots)); i++)
            {
                var deputy = StaffDeputy(officers, spare,
                    charging: BestMartialCategory(only) is not (0 or 5 or 8), spareIds);
                if (deputy is null) break;
                spare = [.. spare, deputy];
                spareIds.Add(deputy.Id);
            }
            return spare;
        }

        selectedCategories[best.Leader.Id] = best.Category;
        foreach (var member in best.Members.Where(p => p.Id != best.Leader.Id && CanShareBonus(p, best.Category)))
            selectedCategories[member.Id] = best.Category;
        if (best.Strategist is { } strategist)
        {
            strategistOfficers.Add(strategist.Id);
            if (best.CounterTactic is int counter) forcedTactics[strategist.Id] = counter;
        }
        // R1.26/R1.28：防御/野战出击队挂随队军师，兵少时（4—5 人队）挂到 2 名。
        // 副将不占兵，只多一张混乱/攻心/辱骂——命中只看双方智力差。
        if (best.Members.Length is >= 2)
        {
            var members = best.Members;
            var taken = new List<int>();
            // R1.30：编队槽位满了也留给“纯军师”一格。诸葛亮(100/33)、庞统(98/15) 这类
            // 没有武力兵法的文官永远挤不进 3 人队，只能白养在城里；多挂一个计略位不占兵，
            // 只多一张混乱/攻心，阵形位置共用最后一格。
            int cap = Math.Min(5, Math.Max(best.Members.Length, slots) + 1);
            for (int i = 0; i < deputies && members.Length < cap; i++)
            {
                var deputy = StaffDeputy(officers, members, charging: best.Category is not (0 or 5 or 8), taken);
                if (deputy is null) break;
                members = [.. members, deputy];
                taken.Add(deputy.Id);
            }
            return members;
        }
        return best.Members;
    }

    private DefenseTeam? BuildDefenseTeam(OfficerState leader, int category, OfficerState[] officers,
        int slots, IntelThreat threat)
    {
        var partners = officers.Where(p => p.Id != leader.Id && CanShareBonus(p, category))
            .OrderByDescending(p => PartnerScore(p, leader, category))
            .ThenByDescending(p => Ability(p).War).ThenBy(p => p.Id).ToArray();
        var eligible = officers.Where(p => p.Id != leader.Id && CanLeadCategory(p, category))
            .OrderByDescending(p => PartnerScore(p, leader, category))
            .ThenByDescending(p => Ability(p).War).ThenBy(p => p.Id).ToArray();
        var members = new List<OfficerState> { leader };

        // 先补真正 90% 同系副将；没有第二人时才退到 75% 同系，且只在 2 人队使用。
        members.AddRange(partners.Take(Math.Min(slots - 1, partners.Length)));
        if (members.Count < 2 && eligible.FirstOrDefault() is { } fallback)
            members.Add(fallback);
        if (members.Count < 2) return null;

        // 至少两名武将武力不低于 75；不满足就不编队，避免“1 个高武拖 2 个文官”。
        if (members.Count(p => Ability(p).War >= 75) < 2)
        {
            var weakest = members.Skip(1).OrderBy(p => Ability(p).War).ThenBy(p => p.Id).FirstOrDefault();
            var frontline = eligible.FirstOrDefault(p => !members.Any(m => m.Id == p.Id) && Ability(p).War >= 75);
            if (frontline is null) return null;
            if (weakest is not null) members.Remove(weakest);
            members.Add(frontline);
        }
        if (members.Count(p => Ability(p).War >= 75) < 2) return null;

        OfficerState? strategist = null;
        int? counter = null;
        // 第三槽优先给同系第三人；只有确实存在敌方计略威胁、且前两人已经够硬时才补 1 名军师。
        if (members.Count < Math.Min(3, slots) && threat.NeedsAnchor)
        {
            strategist = officers.Where(p => !members.Any(m => m.Id == p.Id) && IsStrategistFor(p, threat))
                .OrderByDescending(p => StrategistScore(p, leader, threat))
                .ThenByDescending(p => Ability(p).Intelligence).ThenBy(p => p.Id).FirstOrDefault();
            if (strategist is not null)
            {
                members.Add(strategist);
                counter = CounterTactic(strategist, threat);
            }
        }
        if (members.Count < 2) return null;

        long score = CommanderCategoryScore(leader, category) +
            members.Skip(1).Sum(p => PartnerScore(p, leader, category)) + members.Count * 1000L;
        return new(leader, category, members.ToArray(), strategist, counter, score);
    }

    /// <summary>异族且实际装备步兵系兵法时，优先用本城步兵队接战；没有步兵队再按质量选。</summary>
    private bool EnemyUsesInfantry(UnitState enemy) =>
        World.Forces.Any(f => f.Id == enemy.OwnerId && f.IsBarbarian) &&
        World.Officers.Where(p => p.UnitId == enemy.Id && p.EquippedTacticId is int)
            .Select(p => p.EquippedTacticId!.Value)
            .Any(id => rules.Tactics.TryGetValue(id, out var tactic) &&
                tactic.Effect == TacticEffect.Martial && tactic.Category == 0);

    /// <summary>敌方出征队的智力威胁；用于判断第三槽是否值得放一名反制军师。</summary>
    private IntelThreat AssessUnitIntel(UnitState enemy)
    {
        var officers = World.Officers.Where(p => p.UnitId == enemy.Id).ToArray();
        if (officers.Length == 0) return new(0, false, false, false, false, false);
        return new(
            officers.Select(p => (long)Ability(p).Intelligence).DefaultIfEmpty(0).Max(),
            officers.Any(p => p.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) &&
                tactic.Effect == TacticEffect.CounterConfusion),
            officers.Any(p => p.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) &&
                tactic.Effect == TacticEffect.CounterTrap),
            officers.Any(p => OfficerEffects(p).Any(effect => effect is TacticEffect.CounterConfusion or TacticEffect.CounterTrap)),
            false,
            officers.Any(p => OfficerEffects(p).Any(effect => effect is TacticEffect.Illusion or TacticEffect.Sorcery)));
    }
}
