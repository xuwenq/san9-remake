using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

internal sealed partial class OriginalAiMilitary
{
    private TacticRule[] Tactics(OfficerState person)
    {
        var available = TacticAvailability.ForOfficer(person, Force, World.Treasures, Treasures);
        return rules.Tactics.Values.Where(t => t.Selectable && t.Category is 0 or 1 or 2 or 3 or 6 or 7 or 8 &&
            available.ContainsKey(t.Id)).OrderBy(t => t.Id).ToArray();
    }

    private int? OccupationTactic(OfficerState person)
    {
        var available = TacticAvailability.ForOfficer(person, Force, World.Treasures, Treasures);
        return rules.Tactics.Values.Where(t => t.Selectable && available.ContainsKey(t.Id))
            .OrderByDescending(t => t.Power).ThenBy(t => t.Id).FirstOrDefault()?.Id;
    }

    private TacticRule? Draw(IEnumerable<TacticRule> source)
    {
        var all = source.ToArray(); return all.Length == 0 ? null : all[random.Next(all.Length)];
    }
    private static int CompanionTacticClass(OfficerState person)
    {
        var ability = person.BaseAbilities;
        if ((long)ability.Intelligence - ability.War < 8 || ability.Intelligence >= 90) return 0;
        return ability.Intelligence >= 80 ? 2 : 1;
    }

    private int? Tactic(OfficerState person, List<int> assigned, UnitState? target, bool slow, bool deployment, bool fallback, bool harbor,
        int? category = null, bool facility = false, bool caster = false)
    {
        var all = Tactics(person);
        // R1.29：打城/打设施时，只有 AffectsFacilities 的兵法才能真的发动
        // （步兵系、骑兵系对城一律 false，装了也是空槽）。这里只筛出候选，
        // 不动 all —— 万一一条对城有效的兵法都没有，还要回落到野战选择。
        var siegeAll = facility
            ? all.Where(t => t.AffectsFacilities).ToArray()
            : [];
        // R1.30：随队计略位（文官/参谋副将）在野战中按“对部队都有效”的次序挑，
        // 而不是被主系对齐换成奋战/突进：混乱(停摆+封反击) > 攻心(抢兵) > 幻术 > 妖术 > 辱骂。
        if (caster && CasterTactic(all) is int cast) return cast;
        var preferred = category is int wanted ? all.Where(t => t.Effect == TacticEffect.Martial && t.Category == wanted).ToArray() : [];
        TacticRule? Effect(TacticEffect effect) => all.FirstOrDefault(t => t.Effect == effect);
        bool Assigned(TacticEffect effect) => assigned.Any(id => rules.Tactics[id].Effect == effect);
        bool Equipped(params TacticEffect[] effects) => target is not null &&
            World.Officers.Any(p => p.UnitId == target.Id &&
                p.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) && effects.Contains(tactic.Effect));
        if (fallback)
        {
            if (Effect(TacticEffect.Inspire) is { } inspire) return inspire.Id;
            var categories = new[] { 0, 1, 2, 3, 7, 8 }.Where(c => all.Any(t => t.Category == c))
                .OrderByDescending(c => person.TacticProficiencies[c]).ToArray();
            return categories.Length > 0 ? all.Where(t => t.Category == categories[0]).OrderByDescending(t => t.Id).First().Id : Draw(all)?.Id;
        }
        if (facility)
        {
            if (SiegeTacticFor(siegeAll, Ability(person).Intelligence, Ability(person).War,
                t => t.Category is int c ? person.TacticProficiencies[c] : 0, null) is int siege)
                return siege;
            // 手上一条“对城能发动”的兵法都没有：保留野战兵法（器械队在路上可能被野战部队咬住，
            // 那时目标是部队，步/骑系照样能发动），交给常规逻辑，不要白白留空槽。
        }
        var rare = all.Where(t => t.Effect is TacticEffect.Sorcery or TacticEffect.Illusion or TacticEffect.Heal).ToArray();
        if (rare.Length > 0 && (category is not int || preferred.Length == 0)) return Draw(rare)!.Id;
        int chance = 2 * (Ability(person).Intelligence - Ability(person).War);
        var ordinary = all.Where(t => t.Effect is TacticEffect.Martial or TacticEffect.Illusion or TacticEffect.Heal or TacticEffect.Sorcery).ToArray();
        if (deployment)
        {
            bool HasTrap() => Effect(TacticEffect.TrapSelection) is not null;
            int tacticClass = CompanionTacticClass(person);
            bool CounterTrapEligible() => useApprovedCompanionRules
                ? tacticClass == 1 || tacticClass == 2 && !HasTrap()
                : slow || ordinary.Length == 0 || random.Percent(chance);
            bool CounterConfusionEligible() => useApprovedCompanionRules
                ? tacticClass == 1 || tacticClass == 2 && (Equipped(TacticEffect.Sorcery, TacticEffect.Illusion) ||
                    !HasTrap() && Effect(TacticEffect.Taunt) is null)
                : slow || ordinary.Length == 0 || random.Percent(chance);
            if (Effect(TacticEffect.CounterTrap) is { } trap && !Assigned(TacticEffect.CounterTrap) &&
                Equipped(TacticEffect.TrapSelection, TacticEffect.Trap) && CounterTrapEligible()) return trap.Id;
            if (Effect(TacticEffect.CounterConfusion) is { } counter && !Assigned(TacticEffect.CounterConfusion) &&
                Equipped(TacticEffect.Confusion, TacticEffect.Defection, TacticEffect.Illusion, TacticEffect.TrapSelection) &&
                CounterConfusionEligible()) return counter.Id;
            var strategic = new[] { TacticEffect.TrapSelection, TacticEffect.Defection, TacticEffect.Confusion, TacticEffect.Taunt }
                .Select(Effect).OfType<TacticRule>().ToArray();
            if (preferred.Length == 0 && strategic.Length > 0 &&
                (ordinary.Length == 0 || random.Percent(chance) || slow)) return strategic[0].Id;
            if (ordinary.Length > 0) return (preferred.Length > 0 ? preferred : ordinary).OrderByDescending(t => t.Power)
                .ThenByDescending(t => person.TacticProficiencies[t.Category!.Value]).First().Id;
            return Draw(all.Where(t => t.Effect is TacticEffect.Inspire or TacticEffect.CounterConfusion or TacticEffect.CounterTrap))?.Id;
        }
        if (slow && harbor)
        {
            foreach (var effect in new[] { TacticEffect.CounterTrap, TacticEffect.CounterConfusion, TacticEffect.Defection,
                TacticEffect.Confusion, TacticEffect.TrapSelection, TacticEffect.Taunt })
                if (Effect(effect) is { } special && (effect is not (TacticEffect.CounterTrap or TacticEffect.CounterConfusion) || !Assigned(effect))) return special.Id;
        }
        var ranged = category is int ? preferred :
            all.Where(t => t.Category is 2 or 3 && t.Effect == TacticEffect.Martial).ToArray();
        var strategicRandom = all.Where(t => t.Effect is TacticEffect.CounterConfusion or TacticEffect.Confusion or TacticEffect.Defection).ToArray();
        if (preferred.Length == 0 && !Assigned(TacticEffect.CounterConfusion) && strategicRandom.Length > 0 &&
            (ranged.Length == 0 || random.Percent(chance)))
        {
            if (useApprovedCompanionRules && Effect(TacticEffect.CounterConfusion) is { } counter)
            {
                int tacticClass = CompanionTacticClass(person);
                if (tacticClass == 1) strategicRandom = [counter];
                if (tacticClass == 0) strategicRandom = strategicRandom.Where(t => t.Id != counter.Id).ToArray();
            }
            if (Draw(strategicRandom) is { } chosen) return chosen.Id;
        }
        if (ranged.Length > 0) return ranged.OrderByDescending(t => t.Power).First().Id;
        var subset = all.Where(t => t.Effect is TacticEffect.CounterTrap or TacticEffect.TrapSelection or TacticEffect.Taunt or TacticEffect.Inspire).ToArray();
        if (Ability(person).Intelligence > Ability(person).War && subset.Length > 0) return Draw(subset)!.Id;
        var remaining = ordinary.Concat(subset).Concat(all.Where(t => t.Effect == TacticEffect.CounterConfusion)).ToArray();
        if (preferred.Length > 0) remaining = preferred;
        if (remaining.Length == 0) return null;
        int maximumPower = remaining.Max(t => t.Power);
        return Draw(remaining.Where(t => t.Power == maximumPower))!.Id;
    }

    private void AlignRangedTactics(OfficerState[] people, Dictionary<int, int?> tactics)
    {
        int? Category(OfficerState officer) => tactics[officer.Id] is int tactic ? rules.Tactics[tactic].Category : null;
        var bows = people.Where(p => Category(p) == 3).ToArray();
        var mounted = people.Where(p => Category(p) == 2).ToArray();
        if (bows.Length == 0 || mounted.Length == 0 && !people.Any(p => Category(p) == 1)) return;

        var bowTactics = MartialTiers(3);
        var mountedTactics = MartialTiers(2);
        if (bowTactics.Length != 3 || mountedTactics.Length != 3) return;

        int?[] toMounted = [null, mountedTactics[0].Id, mountedTactics[1].Id];
        int?[] toBow = [bowTactics[0].Id, bowTactics[1].Id, bowTactics[2].Id];
        if (!TryUnify(bows, bowTactics, toMounted) && mounted.Length > 0)
            TryUnify(mounted, mountedTactics, toBow);

        TacticRule[] MartialTiers(int category) => rules.Tactics.Values
            .Where(t => t.Selectable && t.Effect == TacticEffect.Martial && t.Category == category)
            .OrderBy(t => t.Power).ThenBy(t => t.Id).ToArray();

        bool TryUnify(OfficerState[] archers, TacticRule[] tiers, int?[] alternatives)
        {
            var replacements = archers.Select(person =>
            {
                int tier = Array.FindIndex(tiers, tactic => tactic.Id == tactics[person.Id]);
                return tier >= 0 && alternatives[tier] is int id && Tactics(person).Any(t => t.Id == id) ? id : (int?)null;
            }).ToArray();
            if (replacements.Any(t => t is null)) return false;
            for (int i = 0; i < archers.Length; i++) tactics[archers[i].Id] = replacements[i];
            return true;
        }
    }

    /// <summary>
    /// R1.17：队内两两相性差都不超过 MountedBowWedgeSpread（3），才算“相性接近”，可以吃满锥行的兵法连锁。
    /// 相性是 150 一环的环值，距离按环距取小。
    /// R1.27：只有真正参与兵法连锁的人才参与“相性够不够近”的判定。随队军师（第 4 槽）装的是
    /// 混乱/攻心这类计略（兵法系 ≥ 7），根本不进连锁，但他的相性会把整队跨度顶出阈值，
    /// 让弓骑队被误判成“相性散开”而退回箕形。按“装备的是否为战斗兵法（系 0–3）”筛人，
    /// 比按 staffDeputyIds 记账更稳：防御侧有意不记 staffDeputyIds，结构性判断两边都覆盖。
    /// 筛完不足两人时退回按全员判定，保持 R1.17 语义不变。
    /// </summary>
    private bool CloseAffinity(OfficerState[] people, IReadOnlyDictionary<int, int?> tactics)
    {
        var chained = people.Where(p => !staffDeputyIds.Contains(p.Id) &&
            tactics.TryGetValue(p.Id, out int? equipped) && equipped is int id && rules.Tactics[id].Category <= 3).ToArray();
        var judged = chained.Length >= 2 ? chained : people;
        return judged.Length >= 2 && AffinitySpread(judged.Select(p => p.Affinity)) <= MountedBowWedgeSpread;
    }

    internal static int AffinitySpread(IEnumerable<int> affinities)
    {
        var values = affinities.ToArray();
        int spread = 0;
        for (int i = 0; i < values.Length; i++)
        for (int j = i + 1; j < values.Length; j++)
        {
            int raw = Math.Abs(values[i] - values[j]);
            spread = Math.Max(spread, Math.Min(raw, 150 - raw));
        }
        return spread;
    }

    private (int Land, int? Naval)? Equipment(OfficerState[] people, IReadOnlyDictionary<int, int?> tactics,
        SettlementState? building, UnitState? target, Route route, bool deployment, bool fallback,
        bool breaker = false, bool breakerPrefersRam = false, bool forceDefense = false)
    {
        var land = AvailableFormations(people, false, Corps.Treasury.Money);
        FormationRule? Role(OriginalAiFormationRole role) => Policy.Formations.TryGetValue(role, out int id) ? land.FirstOrDefault(f => f.Id == id) : null;
        FormationRule? First(params OriginalAiFormationRole[] roles) => roles.Select(Role).OfType<FormationRule>().FirstOrDefault();
        FormationRule? selected = null;
        var categories = tactics.Values.OfType<int>().Select(id => rules.Tactics[id].Category).ToArray();
        bool harbor = building is not null && rules.TryPlace(building, out var place) && place.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;
        if (breaker)
        {
            // R1.4：强制破墙位。
            // R1.24：按目标分工——高耐久（城防 ≥150）用冲车（对墙 40，是发石的两倍），
            // 低耐久用发石（对墙 20，但远程、对守军 20），两者都不可用才退象兵。
            // 首选阵形不可用时（例如主将只掌握发石、没有冲车）退回另一种，不能直接判失败。
            var ramFirst = First(OriginalAiFormationRole.Ram, OriginalAiFormationRole.Catapult, OriginalAiFormationRole.Elephant);
            var catapultFirst = First(OriginalAiFormationRole.Catapult, OriginalAiFormationRole.Ram, OriginalAiFormationRole.Elephant);
            selected = breakerPrefersRam ? ramFirst ?? catapultFirst : catapultFirst ?? ramFirst;
            if (selected is null) return null;
        }
        else if (forceDefense)
        {
            // R1.25：军师队固定防御阵——防御 15（除器械外最高），自带 50% 混乱抵抗，
            // 且支持全部计略兵法；它不指望打兵，只求别被对面一口吃掉。
            selected = Role(OriginalAiFormationRole.Defense) ??
                land.OrderByDescending(f => f.Combat?.Defense ?? 0).FirstOrDefault();
            if (selected is null) return null;
        }
        else if (fallback)
        {
            selected = Role(OriginalAiFormationRole.March);
            if (selected is null) return null;
        }
        else if (Force.IsBarbarian)
        {
            selected = land.FirstOrDefault(f => !f.IsCommon);
            if (selected is null) return null;
        }
        else if (deployment)
        {
            int f = categories.Count(c => c == 0), h = categories.Count(c => c == 1), b = categories.Count(c => c == 2), c = categories.Count(c => c == 3);
            bool cavalry = h >= f && h >= h + b && h >= b + c;
            bool safeCharge = cavalry && (target is null ||
                !World.Officers.Any(p => p.UnitId == target.Id && target.MemberPositions.TryGetValue(p.Id, out var position) && position.Rank == BattleRank.Front) ||
                World.Officers.Where(p => p.UnitId == target.Id).Max(p => Ability(p).War) < people.Max(p => Ability(p).War));
            if (f + h + b + c == 0) selected = Role(OriginalAiFormationRole.Defense);
            else if (safeCharge) selected = Role(OriginalAiFormationRole.Cavalry);
            else if (useApprovedCompanionRules)
            {
                // The companion sends checked cavalry to Mobile and tests infantry before Mobile or MixedRanged.
                if (cavalry) selected = Role(OriginalAiFormationRole.Mobile);
                else if (f >= h && f >= h + b && f >= b + c)
                    selected = Role(random.Next(2) == 0 ? OriginalAiFormationRole.Infantry : OriginalAiFormationRole.Envelopment);
                else if (h + b >= f && h + b >= h && h + b >= b + c) selected = Role(OriginalAiFormationRole.Mobile);
                else selected = Role(OriginalAiFormationRole.MixedRanged);
            }
            if (!useApprovedCompanionRules && selected is null && b + c >= f && b + c >= h && b + c >= h + b) selected = Role(OriginalAiFormationRole.MixedRanged);
            if (!useApprovedCompanionRules && selected is null && h + b >= f && h + b >= h && h + b >= b + c) selected = Role(OriginalAiFormationRole.Mobile);
            if (!useApprovedCompanionRules && selected is null && f >= h && f >= h + b && f >= b + c)
                selected = Role(random.Next(2) == 0 ? OriginalAiFormationRole.Infantry : OriginalAiFormationRole.Envelopment);
        }
        else if (building is { OwnerId: null, Soldiers: 0 })
        {
            selected = First(OriginalAiFormationRole.March, OriginalAiFormationRole.Mobile,
                OriginalAiFormationRole.Cavalry, OriginalAiFormationRole.Infantry, OriginalAiFormationRole.Envelopment,
                OriginalAiFormationRole.MixedRanged, OriginalAiFormationRole.Crossbow, OriginalAiFormationRole.Defense);
            if (selected is null) return null;
        }
        else
        {
            if (!route.Obstacle && route.Slow && harbor)
                selected = Role(OriginalAiFormationRole.March);
            else
            {
                bool siege = route.Obstacle;
                if (!siege && building is not null && First(OriginalAiFormationRole.Elephant, OriginalAiFormationRole.Ram, OriginalAiFormationRole.Catapult) is not null)
                    foreach (var u in World.Units.Where(u => FieldUnit(u) && u.HasEnteredDailyCycle &&
                        ProjectedOrder(u) is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: var targetId } &&
                        targetId == building.Id && Policy.Formations.Any(p =>
                            p.Key is OriginalAiFormationRole.Elephant or OriginalAiFormationRole.Ram && p.Value == u.FormationId)))
                        siege = random.Percent((500 - building.Durability) / 5);
                if (siege) selected = First(OriginalAiFormationRole.Elephant, OriginalAiFormationRole.Ram, OriginalAiFormationRole.Catapult);
            }
            if (selected is null)
            {
                int foot = categories.Count(c => c == 0);
                int horse = categories.Count(c => c == 1);
                int mountedBow = categories.Count(c => c == 2);
                int bow = categories.Count(c => c == 3);
                int ranged = mountedBow + bow;
                if (foot + horse + ranged == 0)
                    selected = First(OriginalAiFormationRole.SiegeTower, OriginalAiFormationRole.Catapult, OriginalAiFormationRole.Crossbow);
                // R1.16：纯弓骑队不再被塞进骑兵阵，弓骑的射程不该浪费。
                // R1.17：但弓骑的主收益是兵法连锁——队内相性接近且阵形支持弓骑时，
                // 一律优先锥行（锥形的兵法连锁能把飞射串起来），相性散开才退回箕形。
                if (ranged >= foot && ranged >= horse + mountedBow)
                    selected = bow == 0 && mountedBow == 0 ? Role(OriginalAiFormationRole.Mobile)
                        : bow == 0 && mountedBow > 0 && CloseAffinity(people, tactics)
                            ? Role(OriginalAiFormationRole.Mobile) ?? First(OriginalAiFormationRole.MixedRanged, OriginalAiFormationRole.Crossbow)
                        : bow == 0
                            ? First(OriginalAiFormationRole.MixedRanged, OriginalAiFormationRole.Crossbow) ?? Role(OriginalAiFormationRole.Mobile)
                        : mountedBow == 0
                            ? First(OriginalAiFormationRole.SiegeTower, OriginalAiFormationRole.MixedRanged, OriginalAiFormationRole.Crossbow)
                        : First(OriginalAiFormationRole.MixedRanged, OriginalAiFormationRole.Crossbow) ?? Role(OriginalAiFormationRole.Mobile);
                else if (horse + mountedBow >= foot) selected = Role(OriginalAiFormationRole.Mobile);
                else selected = Role(OriginalAiFormationRole.Infantry);
            }
        }
        selected ??= land.OrderByDescending(f => f.Combat?.AgainstGarrison ?? 0).FirstOrDefault();
        // R1.2：器械/战阵也要过主系门；井阑只给弩兵队，不给骑兵或混编队。
        // R1.4 的强制破墙位不受此门限制：它的职责就是带冲车/发石，兵科只影响护航。
        int? wantedCategory = RosterCategory(people);
        if (!breaker && !forceDefense && !Force.IsBarbarian && selected is not null && wantedCategory is int wanted &&
            selected.Tactics is { } selectedTactics && !selectedTactics.FavoredCategories.IsEmpty &&
            !selectedTactics.FavoredCategories.Contains(wanted))
        {
            selected = CandidateFormations(land, wanted)
                .OrderByDescending(FormationScore).ThenBy(f => f.Id).FirstOrDefault() ?? selected;
        }
        if (selected is null) return null;
        bool waterRoute = useApprovedCompanionRules && route.Cells.Any(c => rules.Map.IsWater(MapCoordinates.Center(c)));
        return FormationPair(people, selected, !fallback && (route.Slow && (deployment || harbor) || waterRoute), fallback);
    }

    private (int Land, int? Naval)? FormationPair(OfficerState[] people, FormationRule selected, bool preferNaval, bool fallback)
    {
        var water = AvailableFormations(people, true, Corps.Treasury.Money - (long)selected.DeploymentCost)
            .Where(f => rules.ValidFormationPair(selected.Id, f.Id)).ToArray();
        int? naval = preferNaval
            ? Policy.NavalPriority.Select(id => water.FirstOrDefault(f => f.Id == id)).OfType<FormationRule>().FirstOrDefault()?.Id : null;
        if (useApprovedCompanionRules && preferNaval && !Force.IsBarbarian && engine.Companion.SuppressAdvancedNavalTactic &&
            Policy.NavalPriority.Take(2).ToArray() is [int first, int second] && water.Any(f => f.Id == first) && water.Any(f => f.Id == second))
            naval = random.Next(2) == 0 ? first : second;
        naval ??= water.FirstOrDefault(f => f.Id == rules.BasicNavalFormationId)?.Id;
        if (Force.IsBarbarian && !fallback)
        {
            naval = water.FirstOrDefault(f => !f.IsCommon)?.Id;
            if (naval is null && rules.BasicNavalFormationId is not null) return null;
        }
        return (selected.Id, naval);
    }

    /// <summary>
    /// R1.29 攻城阵（冲车/发石/井阑）打设施时的兵法选择：只从“对城可发动”的候选里挑。
    /// R1.31 口径：先按“系”分组，取本人熟练最高的那一系（智略系 7/8 也算一系），
    ///   同系里计略按实测净战果（攻心 &gt; 幻术 &gt; 妖术 &gt; 混乱 &gt; 辱骂）、武力按威力。
    /// 落在这一支的只有真器械队（见 SiegeBranch），锥行/箕形打关隘仍走野战主系。
    /// </summary>
    internal static int? SiegeTacticFor(IReadOnlyList<TacticRule> options, int intelligence, int war,
        Func<TacticRule, int> proficiency, int? counter)
    {
        _ = intelligence; _ = war;
        if (options.Count == 0) return counter;
        var groups = options.Where(t => t.Category is not null).GroupBy(t => t.Category!.Value)
            .OrderByDescending(g => proficiency(g.First())).ThenBy(g => g.Key).ToArray();
        var pool = groups.Length > 0 ? groups[0].ToArray() : options.ToArray();
        var strategist = pool.Where(t => t.Effect != TacticEffect.Martial).ToArray();
        if (strategist.Length > 0) return SiegeOrder(strategist)[0].Id;
        return pool.OrderByDescending(t => t.Power).ThenByDescending(t => proficiency(t)).ThenBy(t => t.Id).First().Id;
    }

    /// <summary>R1.31：阵形编组技术 15 井阑 / 16 冲车 / 17 发石，对应三个器械阵形。</summary>
    private static readonly int[] SiegeTechniqueIds = [15, 16, 17];

    /// <summary>R1.31：靠 requiredTacticId 认器械阵形（井阑/冲车/发石），不写死阵形 id。</summary>
    internal static bool SiegeFormation(FormationRule formation) => formation.RequiredTacticId is 15 or 16 or 17;

    /// <summary>
    /// R1.31：本人最熟练的武力系里，队内还有别人会同一系 -> 这一系拉得起连锁，返回该系；
    /// 否则 null（照旧交给对城逻辑挑计略）。计略系（7/8）不进连锁，所以这里只认 0–3。
    /// </summary>
    private int? ChainCategory(OfficerState person, OfficerState[] people)
    {
        if (BestMartialCategory(person) is not int own) return null;
        return people.Any(other => other.Id != person.Id && HasMartialTacticOf(other, own)) ? own : null;
    }

    /// <summary>净战果排序：抢兵(攻心) &gt; 伤害(幻术/妖术) &gt; 封反击(混乱) &gt; 压士气(辱骂)。</summary>
    private static TacticRule[] SiegeOrder(IEnumerable<TacticRule> source) => source
        .OrderBy(t => t.Effect switch
        {
            TacticEffect.Defection => 0,
            TacticEffect.Illusion => 1,
            TacticEffect.Sorcery => 2,
            TacticEffect.Confusion => 3,
            _ => 4
        })
        .ThenByDescending(t => t.Power)
        .ThenBy(t => t.Id)
        .ToArray();

    /// <summary>R1.30：随队计略位在野战中的选择次序（对部队一律有效）。</summary>
    internal static int? CasterTactic(IEnumerable<TacticRule> options) => options
        .Where(t => t.Effect is TacticEffect.Confusion or TacticEffect.Defection or TacticEffect.Illusion
            or TacticEffect.Sorcery or TacticEffect.Taunt)
        .OrderBy(t => t.Effect switch
        {
            TacticEffect.Confusion => 0,
            TacticEffect.Defection => 1,
            TacticEffect.Illusion => 2,
            TacticEffect.Sorcery => 3,
            _ => 4
        })
        .ThenByDescending(t => t.Power).ThenBy(t => t.Id)
        .Select(t => (int?)t.Id)
        .FirstOrDefault();

    /// <summary>
    /// R1.30：这名副将该不该按“计略位”配兵法。判据是“他自己有没有武力可打”：
    /// 武力不到 75 的高智文官（徐庶 96/65、满宠 80/53、诸葛亮 100/33）一律走计略；
    /// 武力够高但智力反超 20 以上的智将也走计略；姜维(92/89)、邓艾(92/88)、曹操(92/72)
    /// 这类真正的双向将仍按本系武力兵法打。
    /// </summary>
    internal static bool CastsTactics(OfficerAbilities ability, OfficerStatus status)
    {
        if (status == OfficerStatus.Strategist) return true;
        if (ability.War < 75) return ability.Intelligence >= StaffDeputyIntelligenceFloor;
        return ability.Intelligence - ability.War >= 20;
    }

    private TacticRule[] EquippedFieldTactics(UnitState unit) => World.Officers
        .Where(p => p.UnitId == unit.Id && p.EquippedTacticId.HasValue)
        .Select(p => rules.Tactics[p.EquippedTacticId!.Value]).Distinct().ToArray();

    private DeployUnitCommand? Deployment(SettlementState source, OfficerState[] people, uint soldiers, MilitaryOrder order,
        SettlementState? building, UnitState? target, bool deployment, bool fallback = false, int delay = 0,
        (int Deadline, long Minimum)? fieldInterception = null, bool forceBreaker = false,
        bool breakerPrefersRam = false, bool forceDefense = false, bool forceStaff = false)
    {
        // R1.1：进攻战斗队收敛为主系队伍；破墙队例外，它的职责是带冲车/发石，不按野战兵科收敛。
        if (order.Kind == MilitaryOrderKind.AttackSettlement && people.Length >= 2 && !forceBreaker)
        {
            people = Harmonize(people);
            if (people.Length < 2) return null;
        }
        // R1.4：强制破墙位允许单人带冲车/发石；普通战斗队仍至少 2 人，但
        // 驻守/运输/撤退等单将回退（fallback/deployment）必须保留单人入口。
        if (people.Length == 0 ||
            (people.Length < 2 && !forceBreaker && !forceStaff && !fallback && !deployment)) return null;
        var basic = Basic(people, fallback);
        var initial = basic is { } basePair ? RouteFrom(source, basePair.Land, basePair.Naval, order, Policies(fallback)) : null;
        if (initial is null) return null;
        bool harbor = building is not null && rules.TryPlace(building, out var place) &&
            place.FacilityTypeId is int type && rules.Facilities[type].IsHarbor;
        var tactics = new Dictionary<int, int?>();
        var assigned = new List<int>();
        var commander = RosterCommander(people)!;
        // R1.2：整队统一到主系装备，避免“主将弓骑、副将骑兵”各打各的。
        int? rosterCategory = RosterCategory(people);
        // R1.29：器械队打的是设施，兵科主系对齐会让低武高智主将
        // 被迫装步兵系这种“对城无法发动”的兵法，所以器械队不按主系收敛。
        // R1.31：只有真器械队（队里有人会井阑/冲车/发石，或本就是破墙位）才走这个分支。
        // 锥行、箕形这些野战阵形打关隘时主职仍是野战杀伤，套上“对城”逻辑会把弓骑副将的
        // 骑射换成攻心（计略系不进连锁），整队掉出锥行的兵法连锁。
        bool facility = order.Kind == MilitaryOrderKind.AttackSettlement && building is not null && !harbor &&
            (forceBreaker || people.Any(p => p.LearnedTactics.Overlaps(SiegeTechniqueIds)));
        int? tacticCategory = facility ? null : rosterCategory;
        void AssignTactics()
        {
            tacticCategory = facility ? null : rosterCategory;
            tactics.Clear();
            assigned.Clear();
            foreach (var person in people)
            {
                // R1.30：副将不跟着主系走。主将仍按 rosterCategory 对齐，但“本身是文官/参谋、
                // 且手里有计略”的副将直接按计略位配——否则后面的 AlignTacticsToFormation
                // 会把他的混乱换成奋战/突进，白挂一个人在队里。
                bool casting = !facility && person.Id != commander.Id && CastsTactics(Ability(person), person.Status) &&
                    StaffTactic(person) is not null;
                // R1.31：器械队里如果本人有同系武力伙伴（这一系能连锁），优先同系，
                // 不拿计略顶位——攻心单发再好也串不进连锁。
                int? chain = facility ? ChainCategory(person, people) : null;
                int? tactic = chain is int same
                    ? Tactic(person, assigned, target, initial.Slow, deployment, fallback, harbor, same, false, false)
                    : Tactic(person, assigned, target, initial.Slow, deployment, fallback, harbor,
                        casting ? null : tacticCategory, facility, casting);
                tactics.Add(person.Id, tactic);
                if (tactic is int id) assigned.Add(id);
            }
        }
        AssignTactics();
        if (!Force.IsBarbarian && !deployment && !fallback && building is not null && !facility)
            AlignRangedTactics(people, tactics);
        var equipment = Equipment(people, tactics, building, target, initial, deployment, fallback, forceBreaker,
            breakerPrefersRam, forceDefense);
        if (equipment is null) return null;
        var pair = equipment.Value;
        // R1.31：会器械技术不等于排成器械阵。最终阵形还是锥行/箕形时，这一仗按野战口径打，
        // 退回野战兵法重算一次，避免整队吃“对城”降级。
        if (facility && !SiegeFormation(rules.Formations[pair.Land]))
        {
            facility = false;
            AssignTactics();
            if (!Force.IsBarbarian && !deployment && !fallback && building is not null)
                AlignRangedTactics(people, tactics);
            equipment = Equipment(people, tactics, building, target, initial, deployment, fallback, forceBreaker,
                breakerPrefersRam, forceDefense);
            if (equipment is null) return null;
            pair = equipment.Value;
        }
        // R1.0：军师槽强制装备教谕／破陷等反制兵法，前提是当前陆阵支持。
        foreach (var person in people)
            if (forcedTactics.TryGetValue(person.Id, out int forced) && rules.Tactics.TryGetValue(forced, out var forcedRule) &&
                rules.SupportsTactic(forcedRule, rules.Formations[pair.Land], engine.Companion))
                tactics[person.Id] = forced;
        // R1.1：装备兵法与所选阵形对齐，避免“人在阵中、兵法不可用”。
        AlignTacticsToFormation(people, tactics, pair.Land, tacticCategory);
        // R1.7：15/16/17 是阵形编组技术，不是可装备兵法。破墙队保留
        // 主将原本可装备的战斗兵法，靠“队内有人掌握 17/16”解锁发石/冲车阵。
        // 不再把 15/16/17 写进 Tactics，否则会因“不可选”被部署校验拒绝。
        if (fieldInterception is { } field)
        {
            if (Policy.Formations.Any(p => p.Value == pair.Land &&
                    p.Key is OriginalAiFormationRole.SiegeTower or OriginalAiFormationRole.Ram or OriginalAiFormationRole.Catapult) ||
                RouteFrom(source, pair.Land, pair.Naval, order, Policies()) is not
                    { Obstacle: false, HostileBuilding: false } route || route.Days + Math.Clamp(delay, 0, 9) > field.Deadline)
                return null;
        }
        else if (order.Kind != MilitaryOrderKind.AttackSettlement && !CanReachFrom(source, pair.Land, pair.Naval, order, Policies(fallback))) return null;
        soldiers = Math.Min(Capacity(commander), Math.Min(soldiers, rules.Formations[pair.Land].SoldierCapacity));
        if (pair.Naval is int naval) soldiers = Math.Min(soldiers, rules.Formations[naval].SoldierCapacity);
        // R1.4：破墙队优先 12,000；若主将指挥上限不足 12,000，则按实际上限，不能再低。
        uint minimum = fallback ? 1u : forceStaff ? 1u : forceBreaker ? (uint)Math.Min(12000u, Capacity(commander)) :
            fieldInterception is { } interceptionFloor ? (uint)interceptionFloor.Minimum :
            deployment ? 8000u : MinimumAttack(source);
        if (soldiers < minimum || fieldInterception is { } interception && soldiers < interception.Minimum) return null;
        int FrontScore(OfficerState p) => Ability(p).War + (tactics[p.Id] is int id &&
            rules.Tactics[id].Effect == TacticEffect.Martial ? rules.Tactics[id].Power : 0);
        var formation = rules.Formations[pair.Land];
        var slots = formation.Positions;
        // R1.0/R1.3：主将默认第一槽，军师最后一槽；低武主将后移时由高武副将补前排。
        var rest = people.Where(p => p.Id != commander.Id)
            .OrderByDescending(p => strategistOfficers.Contains(p.Id) ? 0 : 1)
            .ThenByDescending(FrontScore).ThenByDescending(p => Ability(p).War).ThenBy(p => p.Id).ToArray();
        var ordered = new[] { commander }.Concat(rest).ToArray();
        int start = Force.IsBarbarian ? 0 :
            Math.Clamp(Math.Max(0, 85 - Ability(ordered[0]).War) / 20, 0,
                slots.IsEmpty ? 5 - ordered.Length : Math.Max(0, slots.Length - ordered.Length));
        // R1.3：保留低武主将后移，但不能空着前排。把前移后空出的前几格
        // 交给队内武力最高的人，至少保证第一排有一名高武将领；
        // 其余人仍按原来的后移偏移站位，主将不会因为补位被顶回前排。
        OfficerState[] placed = ordered;
        int fill = 0;
        if (!fallback && start > 0 && !slots.IsEmpty && ordered.Length > 1)
        {
            fill = Math.Min(start, ordered.Length - 1);
            var frontline = ordered.Where(p => !strategistOfficers.Contains(p.Id))
                .OrderByDescending(p => Ability(p).War).ThenByDescending(FrontScore).ThenBy(p => p.Id)
                .Take(fill).ToArray();
            if (frontline.Length < fill)
                frontline = ordered.OrderByDescending(p => Ability(p).War).ThenByDescending(FrontScore)
                    .ThenBy(p => p.Id).Take(fill).ToArray();
            var remainder = ordered.Where(p => !frontline.Contains(p)).ToArray();
            placed = frontline.Concat(remainder).ToArray();
        }
        Dictionary<int, FormationPosition> positions;
        if (fallback || slots.IsEmpty)
            positions = placed.Select((p, i) => (p.Id, Position: fallback ? SupportPosition(formation)
                : new FormationPosition(i, (BattleRank)Math.Min(2, (start + i) / 2))))
                .ToDictionary(p => p.Id, p => p.Position);
        else
        {
            positions = new Dictionary<int, FormationPosition>();
            int index = fill > 0 ? 0 : start;
            for (int i = 0; i < placed.Length; i++)
            {
                if (fill > 0 && i == fill) index = start;
                positions[placed[i].Id] = slots[Math.Min(index++, slots.Length - 1)];
            }
        }
        if (!fallback && !slots.IsEmpty)
        {
            // R1.3：无论主将站哪，第一排必须队内武力最高，避免前排空着或由低武主将占着。
            var strongest = ordered.OrderByDescending(p => Ability(p).War).ThenByDescending(FrontScore)
                .ThenBy(p => p.Id).First();
            int? frontId = positions.Where(p => p.Value.Rank == BattleRank.Front)
                .Select(p => (int?)p.Key).FirstOrDefault();
            if (frontId is int front && positions[strongest.Id].Rank != BattleRank.Front)
            {
                var swap = positions[strongest.Id];
                positions[strongest.Id] = positions[front];
                positions[front] = swap;
            }
        }
        var command = (DeployUnitCommand)Command((id, owner, sequence) => new DeployUnitCommand(id, owner, sequence, source.Id,
            people.Select(p => p.Id).ToImmutableArray(), soldiers, pair.Land, order)
            { NavalFormationId = pair.Naval, Tactics = tactics.ToImmutableDictionary(), Positions = positions.ToImmutableDictionary(),
                DepartureDelayDays = Math.Clamp(delay, 0, 9), Policies = Policies(fallback), ConfirmAttack = order.IsAttack });
        return command;
    }

    private static int EscortTacticPower(TacticRule tactic, Func<int, bool> favored) =>
        favored(tactic.Category!.Value) ? tactic.Power : tactic.Power / 2;

    private static FormationPosition SupportPosition(FormationRule formation)
    {
        if (formation.Positions.IsEmpty) return new(0, BattleRank.Middle);
        long center = (long)formation.Positions.Min(p => p.Column) + formation.Positions.Max(p => p.Column);
        return formation.Positions.OrderBy(p => Math.Abs(p.Row - (int)BattleRank.Middle))
            .ThenBy(p => Math.Abs(2L * p.Column - center)).ThenBy(p => p.Column).First();
    }
}
