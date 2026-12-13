using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>虚拟子嗣的资质、头像池与成长公式。全部是纯计算，随机只读世界流。</summary>
public static class KinshipBirth
{
    private static readonly int[][] Percentages =
    [
        [20, 15, 10, 5],   // 帅才：统率、武力、智力、政治
        [15, 25, 5, 5],    // 猛将
        [18, 10, 18, 5],   // 智将
        [13, 5, 20, 12],   // 谋士
        [5, 5, 15, 25],    // 能吏
        [13, 13, 13, 13]   // 通才
    ];

    internal static bool IsMartial(KinshipTalentType type) => type <= KinshipTalentType.Strategist;

    internal static KinshipPortraitCategory CategoryFor(KinshipTalentType type, bool female) =>
        IsMartial(type) ? (female ? KinshipPortraitCategory.MartialFemale : KinshipPortraitCategory.MartialMale)
            : (female ? KinshipPortraitCategory.CivilFemale : KinshipPortraitCategory.CivilMale);

    internal static int AbilitySum(OfficerAbilities value) =>
        value.War + value.Intelligence + value.Politics + value.Leadership;

    internal static int RollInclusive(WorldMutation world, string purpose, int minimum, int maximum)
    {
        if (maximum < minimum) throw new ArgumentException("Invalid random range.");
        int width = maximum - minimum + 1;
        return minimum + (int)(world.NextRandom(purpose) % (ulong)width);
    }

    internal static int TalentSum(WorldMutation world, OfficerState father, OfficerState mother, bool weak)
    {
        int fatherSum = AbilitySum(father.BaseAbilities);
        int motherSum = AbilitySum(mother.BaseAbilities);
        int weighted = (fatherSum * 75 + motherSum * 25 + 50) / 100;
        int factor = RollInclusive(world, "kinship-talent-sum", 60, 120);
        int value = (weighted * factor + 50) / 100;
        if (weak) value = value * 85 / 100;
        return Math.Max(0, value);
    }

    internal static OfficerAbilities InitialAbilities(WorldMutation world, KinshipTalentType type, int talentSum)
    {
        return InitialForTalent(type, talentSum);
    }

    /// <summary>纯公式入口，供规则测试与试算使用；不读随机流。</summary>
    public static OfficerAbilities InitialForTalent(KinshipTalentType type, int talentSum)
    {
        int[] percent = Percentages[(int)type];
        int[] raw =
        [
            (talentSum * percent[1] + 50) / 100, // War
            (talentSum * percent[2] + 50) / 100, // Intelligence
            (talentSum * percent[3] + 50) / 100, // Politics
            (talentSum * percent[0] + 50) / 100  // Leadership
        ];
        return Cap(raw);
    }

    /// <summary>纯资质和：父母四维和按 75/25 加权，再乘 60%～120%；体弱再打 85 折。</summary>
    public static int TalentFor(int fatherSum, int motherSum, int percent, bool weak)
    {
        int weighted = (fatherSum * 75 + motherSum * 25 + 50) / 100;
        int value = (weighted * percent + 50) / 100;
        return weak ? Math.Max(0, value * 85 / 100) : Math.Max(0, value);
    }

    public static OfficerAbilities CapForTest(int war, int intelligence, int politics, int leadership) =>
        Cap([war, intelligence, politics, leadership]);

    /// <summary>按剩余空间比例分配溢出；四维全满后丢弃。返回顺序仍是 War/Int/Politics/Lead。</summary>
    internal static OfficerAbilities Cap(int[] values)
    {
        for (int i = 0; i < values.Length; i++) values[i] = Math.Max(0, values[i]);
        while (true)
        {
            int excess = 0;
            int[] capacity = new int[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] > 100)
                {
                    excess += values[i] - 100;
                    values[i] = 100;
                }
                capacity[i] = Math.Max(0, 100 - values[i]);
            }
            if (excess <= 0) break;
            int total = capacity.Sum();
            if (total <= 0) break;
            int remaining = excess;
            int[] share = new int[values.Length];
            for (int i = 0; i < values.Length; i++)
                share[i] = (int)((long)excess * capacity[i] / total);
            for (int i = 0; i < values.Length; i++) remaining -= share[i];
            // 最大余数法补足，保证总和严格等于 excess。
            while (remaining > 0)
            {
                int best = -1;
                long bestRemainder = -1;
                for (int i = 0; i < values.Length; i++)
                {
                    if (capacity[i] - share[i] <= 0) continue;
                    long remainder = (long)excess * capacity[i] % total;
                    if (remainder > bestRemainder)
                    {
                        bestRemainder = remainder;
                        best = i;
                    }
                }
                if (best < 0) break;
                share[best]++;
                remaining--;
            }
            for (int i = 0; i < values.Length; i++) values[i] += share[i];
        }
        return new(values[0], values[1], values[2], values[3]);
    }

    /// <summary>
    /// 出生时决定性别、类型与头像格。目标格满则换性别；同系两格都满则换系重抽类型；八格全满返回 null。
    /// 返回的 type 是最终类型，初始四维必须按它分配。
    /// </summary>
    internal static (bool Female, KinshipTalentType Type, KinshipPortraitCategory Category, int Slot)? ChoosePortrait(
        WorldMutation world, int forceId)
    {
        var children = world.Simulation.VirtualChildren.Where(c => c.ForceId == forceId).ToArray();
        bool female = RollInclusive(world, "kinship-sex", 0, 1) == 1;
        KinshipTalentType type = (KinshipTalentType)RollInclusive(world, "kinship-talent", 0, 5);

        int SlotFor(KinshipPortraitCategory category)
        {
            bool zero = children.Any(c => c.Category == category && c.PortraitSlot == 0);
            bool one = children.Any(c => c.Category == category && c.PortraitSlot == 1);
            if (!zero) return 0;
            return one ? -1 : 1;
        }

        var primary = CategoryFor(type, female);
        int slot = SlotFor(primary);
        if (slot >= 0) return (female, type, primary, slot);

        var oppositeSex = CategoryFor(type, !female);
        slot = SlotFor(oppositeSex);
        if (slot >= 0) return (!female, type, oppositeSex, slot);

        // 同系两性别都满：在另一系三类中按随机顺序找第一个有空的类型/性别。
        bool otherMartial = !IsMartial(type);
        int start = RollInclusive(world, "kinship-talent-reroll", 0, 2);
        for (int offset = 0; offset < 3; offset++)
        {
            int index = (start + offset) % 3;
            KinshipTalentType candidate = otherMartial
                ? (KinshipTalentType)((int)KinshipTalentType.Commander + index)
                : (KinshipTalentType)((int)KinshipTalentType.Advisor + index);
            foreach (bool sex in new[] { female, !female })
            {
                var category = CategoryFor(candidate, sex);
                int candidateSlot = SlotFor(category);
                if (candidateSlot >= 0) return (sex, candidate, category, candidateSlot);
            }
        }
        return null;
    }

    internal static string PortraitKey(int familyKey, KinshipPortraitCategory category, int slot, int genericBase = 0)
    {
        if (familyKey > 0) return $"kinship/{familyKey}/{(int)category}/{slot}";
        int image = genericBase + slot;
        return $"kinship/generic/{(int)category}/{image}";
    }

    internal static int GenericBase(KinshipForceState state, KinshipPortraitCategory category)
    {
        int chosen = category switch
        {
            KinshipPortraitCategory.MartialMale => state.GenericMartialMale,
            KinshipPortraitCategory.MartialFemale => state.GenericMartialFemale,
            KinshipPortraitCategory.CivilMale => state.GenericCivilMale,
            _ => state.GenericCivilFemale
        };
        return chosen >= 2 ? 2 : 0;
    }

    internal static int Affinity(WorldMutation world, OfficerState father, OfficerState mother)
    {
        int midpoint = (father.Affinity * 75 + mother.Affinity * 25 + 50) / 100;
        int delta = RollInclusive(world, "kinship-affinity", -5, 5);
        int value = (midpoint + delta) % 150;
        return value < 0 ? value + 150 : value;
    }

    internal static int Personality(WorldMutation world, OfficerState father, OfficerState mother) =>
        RollInclusive(world, "kinship-personality", 0, 1) == 0 ? father.Personality : mother.Personality;

    internal static int LifespanTier(WorldMutation world, OfficerState father, OfficerState mother)
    {
        int higher = Math.Max(father.LifespanTier, mother.LifespanTier);
        return Math.Max(1, higher - 1);
    }

    internal static (ImmutableArray<int> Candidates, ImmutableArray<int> Learned) InheritTactics(
        WorldMutation world, OfficerState father, OfficerState mother, MilitaryRulebook? military)
    {
        var highest = TacticRule.HighestTrainingTier(military?.Tactics.Values ?? []);
        var candidates = father.LearnedTactics.Union(mother.LearnedTactics)
            .Where(tactic => !highest.Contains(tactic)).Order().ToImmutableArray();
        if (candidates.IsEmpty) return ([], []);
        var pool = candidates.ToArray();
        int count = RollInclusive(world, "kinship-tactic-count", Math.Min(2, pool.Length), Math.Min(6, pool.Length));
        for (int i = 0; i < count; i++)
        {
            int chosen = RollInclusive(world, $"kinship-tactic-{i}", i, pool.Length - 1);
            (pool[i], pool[chosen]) = (pool[chosen], pool[i]);
        }
        return (candidates, [.. pool.Take(count).Order()]);
    }
}
