using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

/// <summary>
/// R1.0 编队规则：智力威胁评估、同系配对、军师槽与阵形／站位打分。
/// 所有评分都是确定性的，不消费随机流，避免改变既有回放。
/// </summary>
internal sealed partial class OriginalAiMilitary
{
    /// <summary>目标方在本场战斗内的智力威胁。Anchor 为现场最高有效智力。</summary>
    private sealed record IntelThreat(long Anchor, bool Teaches, bool BreaksTraps, bool LearnedCounter,
        bool FacilityCaster, bool Area)
    {
        internal bool NeedsAnchor => Anchor >= 80 || FacilityCaster || Area;
    }

    private readonly Dictionary<int, int> forcedTactics = [];
    private readonly HashSet<int> strategistOfficers = [];
    private readonly Dictionary<int, HashSet<int>> assaultCategories = [];
    // R1.23：弓骑队的队数配额。弓骑连锁强，但不能把攻城井阑的队数吃光——
    // 每个目标按“总队数 / 3”给弓骑队封顶（至少 2 支），多出来的队伍留给弩兵器械。
    private readonly Dictionary<int, int> assaultTeamBudget = [];
    private readonly Dictionary<int, int> mountedBowTeams = [];
    // R1.24：攻城/攻关时近战队（骑、步）只是护卫——对耐久只有基准值 10（冲车 40，井阑/发石 20），
    // 对守军兵也只有 8~15（井阑 40）。所以按"总队数 / 4"给近战队封顶（至少 2 支），
    // 剩下的编制宁可不出，也不让十来支步兵在城下打奋斗白吃粮。
    private readonly Dictionary<int, int> meleeTeams = [];
    // R1.4：主将选定的兵科。双系武将不能因为“最高熟练系”被锁死，
    // 攻城时可以由主将本人选择弩兵/弓骑；整队装备与阵形都跟这个选择走。
    private readonly Dictionary<int, int> selectedCategories = [];
    // R1.8：允许父子/近亲关系队使用“次熟练兵科”（例如 468 骑 300、最高 430），
    // 仅在关系队内部放宽主将/副将的同系门槛，不扩大到普通队。
    private readonly HashSet<int> bondedOfficers = [];
    // R1.24：本批器械位已经预留的武将。主力队挑人时跳过他们，否则关平这类会冲车的人
    // 会被编进鱼鳞步兵队，冲车队就再也成不了军。
    private HashSet<int> siegeHandIds = [];
    // R1.25：攻城军师队（计略队）已经预留的武将，同样不参加主力队挑选。
    private HashSet<int> staffIds = [];
    // R1.26：随队军师副将（每支物理队第 4 槽），与独立军师队分开记账。
    private HashSet<int> staffDeputyIds = [];

    internal void ClearRosterHints()
    {
        forcedTactics.Clear();
        strategistOfficers.Clear();
        assaultCategories.Clear();
        assaultTeamBudget.Clear();
        mountedBowTeams.Clear();
        meleeTeams.Clear();
        selectedCategories.Clear();
        bondedOfficers.Clear();
        siegeHandIds.Clear();
        staffIds.Clear();
        staffDeputyIds.Clear();
    }

    /// <summary>
    /// R1.24：挑出本批要留给器械位的人（数量 = 器械位名额）。标准与 BreakerRosters 一致：
    /// 会井阑/冲车/发石、不是弓弩/弓骑主力、智力与统率不低于下限；按阵形匹配 → 智力 → 统率排。
    /// </summary>
    private HashSet<int> SiegeHandIds(SettlementState[] sources, DeploymentPlan batch, SettlementState target, int count)
    {
        var picked = new HashSet<int>();
        if (count <= 0) return picked;
        foreach (var source in sources.OrderByDescending(s => s.Soldiers))
        {
            int remaining = count - picked.Count;
            if (remaining <= 0) break;
            foreach (var roster in BreakerRosters(source, batch, BreakerPrefersRam(target)))
            {
                if (remaining <= 0) break;
                var leader = roster[0];
                if (picked.Contains(leader.Id)) continue;
                if (picked.Add(leader.Id)) remaining--;
            }
        }
        return picked;
    }

    /// <summary>据点（城池、关隘、设施）与附近可回援部队的在册武将。</summary>
    private OfficerState[] SettlementOfficers(SettlementState target)
    {
        if (target.OwnerId is not int defender) return [];
        var stationed = World.Units.Where(u => u.OwnerId == defender && u.ServicePlaceId == target.Id)
            .Select(u => u.Id).ToHashSet();
        var relief = rules.TryPlace(target, out var place)
            ? World.Units.Where(u => u.OwnerId == defender && u.Soldiers > 0 &&
                MapCoordinates.Distance(u.Position, place.Position) <= 100).Select(u => u.Id).ToHashSet()
            : [];
        return World.Officers.Where(p => p.OwnerId == defender && p.IsServing && !p.IsDormant &&
            (p.SettlementId == target.Id || p.UnitId is int unit && (stationed.Contains(unit) || relief.Contains(unit)))).ToArray();
    }

    private HashSet<TacticEffect> OfficerEffects(OfficerState person) =>
        TacticAvailability.ForOfficer(person, Force, World.Treasures, Treasures).Keys
            .Where(rules.Tactics.ContainsKey).Select(id => rules.Tactics[id].Effect).ToHashSet();

    /// <summary>工作物没有兵法阶段，智力评估直接判 0。</summary>
    private IntelThreat AssessIntel(SettlementState target)
    {
        if (rules.TryPlace(target, out var place) && place.FacilityTypeId is int type && rules.Facilities[type].IsWork)
            return new IntelThreat(0, false, false, false, false, false);
        var officers = SettlementOfficers(target);
        long anchor = officers.Select(p => (long)Ability(p).Intelligence).DefaultIfEmpty(0).Max();
        bool teaches = officers.Any(p => p.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) &&
            tactic.Effect == TacticEffect.CounterConfusion);
        bool breaksTraps = officers.Any(p => p.EquippedTacticId is int id && rules.Tactics.TryGetValue(id, out var tactic) &&
            tactic.Effect == TacticEffect.CounterTrap);
        bool learned = officers.Any(p =>
        {
            var effects = OfficerEffects(p);
            return effects.Contains(TacticEffect.CounterConfusion) || effects.Contains(TacticEffect.CounterTrap);
        });
        bool area = officers.Any(p =>
        {
            var effects = OfficerEffects(p);
            return effects.Contains(TacticEffect.Illusion) || effects.Contains(TacticEffect.Sorcery);
        });
        // 设施施法只看守将在不在、伤没伤；评分沿用 034 的智×12+熟练。
        bool caster = target.Kind != SettlementKind.City && target.OwnerId is int defender &&
            World.Officers.Any(p => p.OwnerId == defender && p.SettlementId == target.Id && p.IsServing &&
                !p.IsDormant && p.Injury == 0) &&
            officers.Where(p => p.Injury == 0).Select(p => (long)Ability(p).Intelligence * 12 +
                p.TacticProficiencies.DefaultIfEmpty(0).Max()).DefaultIfEmpty(0L).Max() >= 700;
        return new IntelThreat(anchor, teaches, breaksTraps, learned, caster, area);
    }

    private int? BestMartialCategory(OfficerState person)
    {
        var tactics = Tactics(person).Where(t => t.Effect == TacticEffect.Martial && t.Category is 0 or 1 or 2 or 3).ToArray();
        if (tactics.Length == 0) return null;
        return tactics.OrderByDescending(t => person.TacticProficiencies[t.Category!.Value]).ThenByDescending(t => t.Power)
            .ThenBy(t => t.Id).First().Category;
    }

    private long MartialPower(OfficerState person)
    {
        var tactics = Tactics(person).Where(t => t.Effect == TacticEffect.Martial).ToArray();
        return tactics.Length == 0 ? 0 : tactics.Max(t => (long)t.Power + person.TacticProficiencies[t.Category!.Value]);
    }

    /// <summary>副将评分：同系 40%，相性 25%，武力与兵法威力 20%，统率 15%。</summary>
    private long PartnerScore(OfficerState person, OfficerState commander, int? category)
    {
        long score = 0;
        if (category is int wanted && CanShareBonus(person, wanted)) score += 400;
        // R1.21：会弓骑但够不上“同科加成”门槛（熟练 100~199、或被更高系压到 90% 以下）的将，
        // 只要能在锥行里参与连锁，就给次级加权——否则关索这种骑射 100 的永远排不进弓骑队。
        else if (category == 2 && CanChainMountedBow(person)) score += 300;
        int distance = PersonnelRulebook.AffinityDistance(person, commander);
        score += Math.Max(0, 60 - 12L * distance);
        // R1.18：弓骑的主收益是锥行的兵法连锁，相性接近才有意义。同相性（环距 ≤ MountedBowWedgeSpread）
        // 的弓骑搭档直接加权，让 AI 主动去拼“三人同相性”的锥行弓骑队，而不是随便凑人。
        if (category == 2 && distance <= MountedBowWedgeSpread) score += 90;
        score += Ability(person).War * 2L + MartialPower(person) / 2;
        score += Ability(person).Leadership;
        return score;
    }

    /// <summary>军师评分：智力优先，能装备教谕／破陷或掌握控制类兵法加权。</summary>
    private long StrategistScore(OfficerState person, OfficerState commander, IntelThreat threat)
    {
        var effects = OfficerEffects(person);
        long score = Ability(person).Intelligence * 3L;
        if (effects.Contains(TacticEffect.CounterConfusion)) score += threat.Teaches ? 160 : 120;
        if (effects.Contains(TacticEffect.CounterTrap)) score += threat.BreaksTraps ? 160 : 90;
        if (effects.Contains(TacticEffect.Confusion)) score += threat.Teaches ? 20 : 60;
        if (effects.Contains(TacticEffect.Defection)) score += threat.Teaches ? 80 : 40;
        if (effects.Contains(TacticEffect.TrapSelection)) score += threat.BreaksTraps ? 20 : 50;
        if (effects.Contains(TacticEffect.Illusion) || effects.Contains(TacticEffect.Sorcery)) score += 70;
        if (effects.Contains(TacticEffect.Heal)) score += 30;
        score += Math.Max(0, 40 - 8L * PersonnelRulebook.AffinityDistance(person, commander));
        return score;
    }

    private bool IsStrategistFor(OfficerState person, IntelThreat threat) =>
        Ability(person).Intelligence >= Math.Max(75, threat.Anchor + 5) &&
        OfficersCanCounter(person, threat);

    private bool OfficersCanCounter(OfficerState person, IntelThreat threat)
    {
        var effects = OfficerEffects(person);
        return effects.Contains(TacticEffect.CounterConfusion) || effects.Contains(TacticEffect.CounterTrap) ||
            effects.Contains(TacticEffect.Confusion) || effects.Contains(TacticEffect.Defection) ||
            effects.Contains(TacticEffect.Illusion) || effects.Contains(TacticEffect.Sorcery) ||
            effects.Contains(TacticEffect.TrapSelection) || effects.Contains(TacticEffect.Heal);
    }

    /// <summary>军师装备：教谕优先，其次破陷，再其次控制类。</summary>
    private int? CounterTactic(OfficerState person, IntelThreat threat)
    {
        var tactics = Tactics(person);
        TacticRule? Find(params TacticEffect[] effects) => tactics.FirstOrDefault(t => effects.Contains(t.Effect));
        if (threat.Teaches && Find(TacticEffect.Defection) is { } defection) return defection.Id;
        if (Find(TacticEffect.CounterConfusion) is { } teaches) return teaches.Id;
        if (threat.BreaksTraps && Find(TacticEffect.CounterTrap) is { } breaks) return breaks.Id;
        if (Find(TacticEffect.Confusion) is { } confusion) return confusion.Id;
        if (Find(TacticEffect.Defection) is { } falseReport) return falseReport.Id;
        if (Find(TacticEffect.TrapSelection) is { } trap) return trap.Id;
        if (Find(TacticEffect.Heal) is { } heal) return heal.Id;
        return null;
    }

    /// <summary>阵形打分：机会 35%，联动 25%，攻防 25%，容量 15%。</summary>
    private static long FormationScore(FormationRule formation)
    {
        long opportunity = formation.Tactics?.OpportunityChance ?? 0;
        long link = Math.Min(4, formation.Tactics?.LinkMultiplier ?? 2);
        long combat = formation.Combat is { } profile ? profile.AgainstUnits + profile.Defense : 40;
        long capacity = Math.Min(20000, (long)formation.SoldierCapacity);
        return opportunity * 40 + link * 300 + combat * 10 + capacity / 10;
    }

    /// <summary>R1.2：按主将系给出首选阵形，与“利于某系兵法发动”的加成一一对应。</summary>
    private static int[] PreferredFormations(int category) => category switch
    {
        0 => [0, 1],
        1 => [2, 3],
        2 => [2, 5],
        3 => [4, 5],
        _ => []
    };

    /// <summary>
    /// R1.2：候选阵形只取主将系的首选阵；首选阵缺失时退到“加成该系”的阵，
    /// 再退到长蛇、方圆这类中立阵。不在候选里的阵不参与打分。
    /// </summary>
    private FormationRule[] CandidateFormations(FormationRule[] land, int category)
    {
        int[] wanted = PreferredFormations(category);
        var preferred = land.Where(f => wanted.Contains(f.Id)).ToArray();
        if (preferred.Length > 0) return preferred;
        var favored = land.Where(f => f.Tactics is { } t && !t.FavoredCategories.IsEmpty &&
            t.FavoredCategories.Contains(category)).ToArray();
        if (favored.Length > 0) return favored;
        var neutral = land.Where(f => f.Tactics is null || f.Tactics.FavoredCategories.IsEmpty).ToArray();
        return neutral.Length > 0 ? neutral : land;
    }

    private bool HasMartialTacticOf(OfficerState person, int category) =>
        Tactics(person).Any(t => t.Effect == TacticEffect.Martial && t.Category == category);

    /// <summary>
    /// R1.4：主将可以带“非最高但达到最高系 75%”的兵科。条件是该系确有兵法，
    /// 且熟练度不低于 200（避免 400/100 这种明显偏科被误判成双系）。
    /// 副将仍优先单系专精，见 <see cref="CanShareBonus"/>。
    /// </summary>
    private bool CanLeadCategory(OfficerState person, int category)
    {
        if (!HasMartialTacticOf(person, category)) return false;
        // 剧本/测试数据没有熟练度（全为 0）时视为“未知”，不做 90% 门槛过滤，
        // 否则会把整支军队判定成无人可带，直接不出兵。
        if (!HasProficiencyData(person)) return true;
        int best = person.TacticProficiencies.DefaultIfEmpty(0).Max();
        int proficiency = person.TacticProficiencies[category];
        return proficiency >= 200 && proficiency * 4 >= best * 3;
    }

    private static bool HasProficiencyData(OfficerState person) =>
        person.TacticProficiencies.Any(value => value > 0);

    /// <summary>
    /// R1.6：副将同系不再只看“最高系 + 有兵法”，还要求该系熟练度达到最高系的 90%
    /// 且不低于 200。这样 100 熟练的凑数弩、400/312 的偏科骑将不会再被塞进井阑。
    /// </summary>
    /// <summary>
    /// R1.16：攻城远程队的门槛。真实武将几乎都是骑兵熟练最高，若按“达到最高系 75%/90%”
    /// 判远程，弓骑 600 / 骑兵 900 的武将会被判成不合格，整支军队退回骑兵——阵形是锥行，
    /// 但全员装的是突击，等于没有远程。攻城只看远程系熟练度的绝对值。
    /// </summary>
    private const int AssaultRangedFloor = 300;

    private bool CanLeadAssaultRanged(OfficerState person, int category)
    {
        if (!HasMartialTacticOf(person, category)) return false;
        if (!HasProficiencyData(person)) return true;
        int proficiency = person.TacticProficiencies[category];
        int best = person.TacticProficiencies.DefaultIfEmpty(0).Max();
        return proficiency >= AssaultRangedFloor && proficiency * 5L >= best * 2L;
    }

    private bool IsRangedAssaultCategory(int category) => category is 2 or 3;

    /// <summary>
    /// R1.25：算得上“远程主将”的人——弩或弓骑熟练够 300，或者弓骑够 150 能单领成长队。
    /// 攻城时这种人一律不进近战编制：他们带奋斗/突进上阵等于白费一整套熟练。
    /// </summary>
    private bool RangedLeader(OfficerState person) =>
        CanLeadAssaultRanged(person, 3) || CanLeadAssaultRanged(person, 2) || CanLeadMountedBowGrowth(person);

    /// <summary>
    /// R1.20：弓骑队的“连锁位”。弓骑兵法（骑射/奔射/飞射）的收益主要在锥行的乘法连锁上，
    /// 只要能装该系兵法就能参与连锁，熟练度只影响威力——所以副将不再套用 300 门槛，
    /// 只要求会弓骑兵法且熟练度不为零。主将仍要 CanLeadAssaultRanged（300 以上）保证输出。
    /// </summary>
    /// <summary>
    /// R1.21：弓骑锥行的相性门槛（环形距离）。3 环以内（如夏侯渊 25 / 曹休 26 / 徐晃 23）
    /// 也拼锥行吃满连锁，超过 3 环才退箕形。
    /// </summary>
    internal const int MountedBowWedgeSpread = 3;

    private bool CanChainMountedBow(OfficerState person) =>
        HasMartialTacticOf(person, 2) &&
        (!HasProficiencyData(person) || person.TacticProficiencies[2] >= 100);

    /// <summary>
    /// R1.23：弓骑“成长队”主将。熟练度只能靠随队交战成长（每日 +1，已掌握系 ×3），
    /// 所以熟练 150~299 的弓骑将如果永远当不上主将，就永远停在 150。
    /// 允许他们单独领一支锥行弓骑队（主力队由 300+ 的将带队），既铺开战场，
    /// 也让他们在实战里把弓骑熟练练起来。熟练 &lt; 150 的人仍只能当连锁位。
    /// </summary>
    private bool CanLeadMountedBowGrowth(OfficerState person) =>
        HasMartialTacticOf(person, 2) &&
        (!HasProficiencyData(person) || person.TacticProficiencies[2] >= 150);

    /// <summary>R1.20：攻城远程队的入队门槛——弩兵沿用 300 熟练，弓骑按连锁位放宽。</summary>
    private bool CanJoinAssaultRanged(OfficerState person, int category) =>
        category == 2 ? CanChainMountedBow(person) : CanLeadAssaultRanged(person, category);

    /// <summary>
    /// R1.19：可以当攻城器械（井阑/冲车/发石）主将的人。器械是硬收益，但只交给“弩系确实是主修”
    /// 的将——弓骑熟练不低于弩的将（尤其是会飞射的唯一远程将）留给弓骑队，否则他会被井阑吃掉，
    /// 一辈子放不出飞射。军团里没有纯弩器械将时，这条门控自然失效，井阑照旧由弩将带。
    /// </summary>
    private static bool SiegeAssault(OfficerState person) =>
        person.LearnedTactics.Overlaps([15, 16, 17]) &&
        (!HasProficiencyData(person) || person.TacticProficiencies[3] > person.TacticProficiencies[2]);

    /// <summary>
    /// R1.25：攻城时"够格的远程主将"——弩/弓骑熟练 ≥300 且不弱于最高系 40%。
    /// 这类人攻城时一律不当近战主将或副将；只有双修例外。
    /// </summary>
    private bool RemoteAssaultLeader(OfficerState person) =>
        CanLeadAssaultRanged(person, 3) || CanLeadAssaultRanged(person, 2);

    /// <summary>
    /// R1.25：双修。步或骑熟练达到最高系的 80%，说明这名武将近战同样能打，
    /// 攻城时允许他以近战身份出战，不被"远程主力"规则一刀切掉。
    /// 没有熟练度数据时无法判断，按双修处理（宁可放行）。
    /// </summary>
    private static bool MeleeDual(OfficerState person)
    {
        if (!HasProficiencyData(person)) return true;
        int best = person.TacticProficiencies.DefaultIfEmpty(0).Max();
        if (best <= 0) return true;
        int melee = Math.Max(person.TacticProficiencies[0], person.TacticProficiencies[1]);
        return melee * 10 >= best * 8;
    }

    /// <summary>R1.25：攻城近战位是否可以用这个人（远程主力且非双修则不可以）。</summary>
    private bool SiegeMeleeAllowed(OfficerState person) => !RemoteAssaultLeader(person) || MeleeDual(person);

    private bool CanShareBonus(OfficerState person, int category)
    {
        if (!HasMartialTacticOf(person, category)) return false;
        if (!HasProficiencyData(person)) return true;
        int best = person.TacticProficiencies.DefaultIfEmpty(0).Max();
        int proficiency = person.TacticProficiencies[category];
        return proficiency >= 200 && proficiency * 10 >= best * 9;
    }

    /// <summary>队伍主将：优先保留 AssaultRoster 选定的主将，而不是让官职排序把主系换掉。</summary>
    private OfficerState? RosterCommander(OfficerState[] people) =>
        people.FirstOrDefault(p => selectedCategories.TryGetValue(p.Id, out int category) &&
            (CanLeadCategory(p, category) || CanLeadAssaultRanged(p, category) || bondedOfficers.Contains(p.Id)))
        ?? Governance.SelectCommander(people, Abilities);

    /// <summary>队伍主系：优先沿用主将本队选定的兵科，其次才取最高熟练系。</summary>
    private int? RosterCategory(OfficerState[] people)
    {
        if (people.Length == 0) return null;
        var commander = RosterCommander(people);
        if (commander is { } leader)
        {
            if (selectedCategories.TryGetValue(leader.Id, out int selected) &&
                (CanLeadCategory(leader, selected) || CanLeadAssaultRanged(leader, selected) ||
                 bondedOfficers.Contains(leader.Id)))
                return selected;
            if (BestMartialCategory(leader) is int own) return own;
        }
        return people.Select(BestMartialCategory).Where(c => c is not null).GroupBy(c => c)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min()).Select(g => g.Key).FirstOrDefault();
    }

    /// <summary>
    /// R1.3：攻城优先远程兵科。弩兵可上井阑／箕形，弓骑可上锥形／箕形，
    /// 骑兵次之，步兵最后；没有合格远程将时再退回步兵。
    /// </summary>
    private static int[] AssaultCategoryOrder(SettlementState target) => target.Kind switch
    {
        // R1.18：弓骑（飞射）攻城野战都能打，锥行连锁又吃得满，放在弩兵之前。
        SettlementKind.City => [2, 3, 1, 0],
        SettlementKind.Facility => [2, 3, 1, 0],
        _ => [2, 1, 3, 0]
    };

    /// <summary>
    /// R1.6：攻城主将先选“该系熟练度接近最高系”的真远程将（弩 > 弓骑 > 骑 > 步），
    /// 避免 91 武但弩熟练只有最高系 76% 的骑将被硬塞进井阑。没有 90% 人选时，
    /// 才退回 75% 的双系人选；评分把“该系占最高系的比例”计入，防止高武压过专精。
    /// </summary>
    private OfficerState? AssaultCommander(OfficerState[] officers, SettlementState target, bool preferRanged, int teams)
    {
        int[] order = preferRanged ? AssaultCategoryOrder(target) : [0, 1, 2, 3];
        // R1.16：同一目标的出征里弩队与弓骑队交替出，而不是所有队都挤进弩兵。
        // 锥行对骑兵和弓骑都有加成，弓骑队用锥行没有任何问题，缺的只是弓骑兵法。
        var usedCategories = assaultCategories.TryGetValue(target.Id, out var already) ? already : [];
        // R1.23：第一次为这个目标挑主将时记住总队数，用来算弓骑队的配额。
        if (!assaultTeamBudget.ContainsKey(target.Id)) assaultTeamBudget[target.Id] = teams;
        int mountedBowCap = Math.Max(2, assaultTeamBudget[target.Id] / 3);
        int mountedBowUsed = mountedBowTeams.TryGetValue(target.Id, out int mountedCount) ? mountedCount : 0;
        if (mountedBowUsed >= mountedBowCap) order = [.. order.Where(c => c != 2), 2];
        // R1.18：弓骑排到弩兵前面之后，会井阑/冲车/发石的弩将不能被挤掉——攻城
        // 器械是硬收益，先让这一队成军，其余队再按弓骑优先排。
        if (preferRanged && !usedCategories.Contains(3) &&
            officers.Any(p => SiegeAssault(p) &&
                (CanLeadAssaultRanged(p, 3) || HasMartialTacticOf(p, 3))))
            order = [.. order.OrderBy(c => c == 3 ? 0 : 1)];
        if (preferRanged)
            order = [.. order.OrderBy(c => usedCategories.Contains(c) ? 1 : 0)];
        // R1.24：近战护卫配额。耐久 <= 20 或守军 < 1000 已经进入巷战阶段，届时不设上限。
        bool closing = target.Durability <= 20 || target.Soldiers < 1000;
        int meleeCap = Math.Max(2, assaultTeamBudget[target.Id] / 4);
        int meleeUsed = meleeTeams.TryGetValue(target.Id, out int meleeCount) ? meleeCount : 0;
        bool meleeFull = !closing && meleeUsed >= meleeCap;
        foreach (int category in order)
        {
            if (meleeFull && category <= 1) continue;
            // R1.18：会井阑/冲车/发石的弩将即使弩熟练低一档，也允许当这一队的主将——
            // 器械是硬收益，先让井阑队成军，再谈专精排名。
            // R1.25：攻城时远程主力不再顶到近战主将位（双修除外）；野战队不经过这里。
            bool Fit(OfficerState p) => preferRanged && IsRangedAssaultCategory(category)
                ? CanLeadAssaultRanged(p, category) ||
                  category == 3 && SiegeAssault(p) && HasMartialTacticOf(p, 3) ||
                  category == 2 && CanLeadMountedBowGrowth(p)
                : CanLeadCategory(p, category) && (!preferRanged || category > 1 || SiegeMeleeAllowed(p));
            // R1.25：攻城时近战编制只收真正的近战将。远程主将被塞进鱼鳞队（邓艾带“奋斗”）
            // 是最典型的浪费——他们要么领自己的弩/弓骑队，要么这一波不出。
            var fits = officers.Where(Fit)
                .Where(p => !preferRanged || category > 1 || !RangedLeader(p)).ToArray();
            // R1.20：弓骑只要“有人能连锁”就让这一队成军——唯一一名 300 熟练的弓骑主将
            // 也允许单独立队，副将按连锁位（会骑射/奔射/飞射）补齐，而不是整队取消、
            // 把主将退回骑兵。其余兵科仍要求同池至少两人，避免单人系硬凑。
            var eligible = fits.Length >= 2 ? fits
                : category == 2 && fits.Length == 1 &&
                  officers.Any(p => p.Id != fits[0].Id && CanChainMountedBow(p)) ? fits
                : [];
            if (eligible.Length == 0) continue;
            var qualified = preferRanged && IsRangedAssaultCategory(category)
                ? eligible : eligible.Where(p => CanShareBonus(p, category)).ToArray();
            // R1.6：攻城不再把“75% 双系”硬提成远程主将；没有 90% 的远程人选时，
            // 宁可让这名武将去当近战护卫，也不把他塞进井阑浪费骑兵/步兵专长。
            if (qualified.Length == 0 && preferRanged) continue;
            var pool = qualified.Length > 0 ? qualified : eligible;
            // R1.18：井阑/冲车/发石的持有者在弩兵池里优先当主将，否则高统率的弩将会把
            // 器械将挤到别的队，井阑队就永远编不出来。
            var candidate = pool
                .OrderByDescending(p => CommanderCategoryScore(p, category) +
                    (category == 3 && SiegeAssault(p) ? 400 : 0))
                .ThenBy(p => p.Id).FirstOrDefault();
            if (candidate is not null)
            {
                selectedCategories[candidate.Id] = category;
                if (category == 2) mountedBowTeams[target.Id] = mountedBowUsed + 1;
                if (category <= 1) meleeTeams[target.Id] = meleeUsed + 1;
                var used = assaultCategories.TryGetValue(target.Id, out var seen) ? seen : new HashSet<int>();
                used.Add(category);
                assaultCategories[target.Id] = used;
                return candidate;
            }
        }
        // 所有兵科池都不合格时，退回原来的统率序列。
        return null;
    }

    /// <summary>R1.24：攻城目标的近战护卫配额是否已满（巷战阶段永不满足）。</summary>
    private bool MeleeEscortFull(SettlementState target)
    {
        if (target.Durability <= 20 || target.Soldiers < 1000) return false;
        int budget = assaultTeamBudget.TryGetValue(target.Id, out int teams) ? teams : 0;
        int used = meleeTeams.TryGetValue(target.Id, out int melee) ? melee : 0;
        return used >= Math.Max(2, budget / 4);
    }

    private long CommanderCategoryScore(OfficerState person, int category)
    {
        int best = Math.Max(1, person.TacticProficiencies.DefaultIfEmpty(0).Max());
        long fit = person.TacticProficiencies[category] * 100L / best;
        return Ability(person).Leadership * 3L + person.TacticProficiencies[category] + Ability(person).War + fit * 4;
    }

    /// <summary>
    /// R1.4：把混编队伍收敛到主将本轮选定的兵科。主将本人即使“最高系”是步兵，
    /// 本轮选了弩兵/弓骑也按该系保留；副将优先真正的单系专精，双系但主系不同者剔除。
    /// 只有在凑不出两人时才退而保留其他“达到 75%”的同系武将，避免整队作废。
    /// </summary>
    /// <summary>
    /// R1.26：给一支已有排面的物理队挑一名"随队军师"（第 4 槽）。
    /// 计略命中只看双方智力差、和兵力无关，所以这名副将不额外吃兵，
    /// 只占队伍槽位，等于白送这队一张混乱/攻心/辱骂。
    /// </summary>
    private OfficerState? StaffDeputy(IEnumerable<OfficerState> officers, OfficerState[] team, bool charging,
        IReadOnlyCollection<int>? taken = null)
    {
        var deputy = officers
            .Where(p => team.All(r => r.Id != p.Id) && !staffDeputyIds.Contains(p.Id) &&
                (taken is null || !taken.Contains(p.Id)) &&
                !siegeHandIds.Contains(p.Id) && Ability(p).Intelligence >= StaffDeputyIntelligenceFloor &&
                StaffTactic(p) is not null &&
                // 君主不当随队副将：前排被击溃就会本人被俘，代价是亡国。
                p.Id != Force.LeaderId &&
                // 军师本人不进冲锋阵（锥行/鹤翼）：他一旦随队被击溃，势力就直接丢掉 AdviserId。
                (!charging || p.Id != Force.AdviserId))
            .OrderByDescending(p => Ability(p).Intelligence).ThenBy(p => p.Id)
            .FirstOrDefault();
        // 随队军师的槽位意义就是"多一张计略"：不锁死计略的话，
        // Deployment 的兵法对齐会把它换成突击/连射这类武力兵法，等于白挂一个人。
        if (deputy is not null && StaffTactic(deputy) is { } tactic) forcedTactics[deputy.Id] = tactic.Id;
        return deputy;
    }

    private OfficerState[] Harmonize(OfficerState[] people)
    {
        if (people.Length < 2) return people;
        var commander = RosterCommander(people);
        if (commander is not { } leader) return people;
        // 收敛只按“本队主将自己选定的兵科”进行。主将没有武力兵法/熟练数据时不做兵科收敛，
        // 否则会把“主将无系 + 副将各有一系”的合法队伍误删成单人队。
        int? category = selectedCategories.TryGetValue(leader.Id, out int selected) ? selected : BestMartialCategory(leader);
        if (category is not int wanted) return people;
        // 攻城远程队按远程熟练度绝对值收敛，其余队伍仍按“同系 90%”。
        bool Fits(OfficerState p) => IsRangedAssaultCategory(wanted)
            ? CanJoinAssaultRanged(p, wanted) : CanShareBonus(p, wanted);
        // R1.26：随队军师是"挂在队上"的计略槽，不是同系搭档，收敛时必须保留。
        var kept = people.Where(p => p.Id == leader.Id || strategistOfficers.Contains(p.Id) ||
            bondedOfficers.Contains(p.Id) || staffDeputyIds.Contains(p.Id) || Fits(p)).ToArray();
        if (kept.Length >= 2) return kept;
        var eligible = people.Where(p => p.Id == leader.Id || strategistOfficers.Contains(p.Id) ||
            bondedOfficers.Contains(p.Id) || staffDeputyIds.Contains(p.Id) || CanLeadCategory(p, wanted)).ToArray();
        return eligible.Length >= 2 ? eligible : [leader];
    }

    /// <summary>R1.1：把每名武将的装备兵法换成与当前阵形兼容、且属于队伍主系的最强兵法。</summary>
    private void AlignTacticsToFormation(OfficerState[] people, Dictionary<int, int?> tactics, int formationId,
        int? category)
    {
        foreach (var person in people)
        {
            if (forcedTactics.ContainsKey(person.Id) || strategistOfficers.Contains(person.Id)) continue;
            // 只对齐武力兵法；军师与控制类兵法保持原样。
            if (tactics[person.Id] is int current && rules.Tactics.TryGetValue(current, out var currentRule) &&
                (currentRule.Effect != TacticEffect.Martial ||
                 currentRule.CompatibleFormations.Contains(formationId) &&
                 (category is not int c || currentRule.Category == c)))
                continue;
            var candidates = Tactics(person).Where(t => t.Effect == TacticEffect.Martial &&
                t.CompatibleFormations.Contains(formationId) && (category is not int c || t.Category == c))
                .OrderByDescending(t => t.Power)
                .ThenByDescending(t => person.TacticProficiencies[t.Category!.Value])
                .ThenBy(t => t.Id).ToArray();
            if (candidates.Length > 0) tactics[person.Id] = candidates[0].Id;
        }
    }

    private sealed record BondPair(OfficerState Leader, OfficerState Partner, int Category);

    /// <summary>
    /// R1.8：找一对“父子/近亲、相性差不超过 2、且能共同带领同一兵科”的武将。
    /// 只用于攻城；不把高官职但无关系的武将硬凑成关系队。
    /// </summary>
    private BondPair? FindBondPair(OfficerState[] officers, SettlementState target)
    {
        // 12,600 这种小目标优先保持原来的 3 人队质量；15,000 起允许关系队。
        if (target.Soldiers < 13000) return null;
        BondPair? best = null;
        long bestScore = long.MinValue;
        int[] order = AssaultCategoryOrder(target);
        for (int i = 0; i < officers.Length; i++)
        for (int j = i + 1; j < officers.Length; j++)
        {
            var a = officers[i];
            var b = officers[j];
            if (a.ParentId != b.Id && b.ParentId != a.Id) continue;
            if (PersonnelRulebook.AffinityDistance(a, b) > 2) continue;
            foreach (int category in order)
            {
                bool Eligible(OfficerState p) => CanLeadCategory(p, category) ||
                    (HasMartialTacticOf(p, category) && p.TacticProficiencies[category] >= 200);
                if (!Eligible(a) || !Eligible(b)) continue;
                var leader = Ability(a).Leadership >= Ability(b).Leadership ? a : b;
                var partner = leader.Id == a.Id ? b : a;
                long score = Ability(leader).Leadership * 3L + Ability(leader).War +
                    Ability(partner).Leadership + Ability(partner).War +
                    leader.TacticProficiencies[category] * 2L + partner.TacticProficiencies[category];
                if (score > bestScore)
                {
                    bestScore = score;
                    best = new BondPair(leader, partner, category);
                }
                break;
            }
        }
        return best;
    }

    /// <summary>Allocate 只需要知道“是否存在可编的关系队”，不在这里占用武将。</summary>
    private bool HasBondPair(SettlementState[] candidates, SettlementState target) =>
        candidates.Any(source => FindBondPair(Commanders(People(source.Id)).ToArray(), target) is not null);
}
