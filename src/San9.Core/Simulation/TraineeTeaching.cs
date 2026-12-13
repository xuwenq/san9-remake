using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// One tactic taught to a trainee. The gains ride along so the UI can report "学会了什么、长了几点" without
/// recomputing rules; <paramref name="MentorLearned"/> marks the "师徒同修" branch.
/// </summary>
public sealed record TraineeTacticLearnedEvent(GameClock Clock, int ForceId, int OfficerId, int TacticId,
    OfficerAbilities Gains, int ProficiencyGain, bool MentorLearned) : DomainEvent;

/// <summary>
/// Result of the player's event 25 choice. <paramref name="Accepted"/> is false when the project was not among the
/// four slots the menu offered — out of range, forged, or a menu that is no longer open — and in that case nothing
/// was rolled, written or reported.
/// </summary>
public sealed record TraineeTeachingOutcome(bool Accepted, int Project, ImmutableArray<int> Learned,
    IReadOnlyList<DomainEvent> Events);

/// <summary>
/// Teaching events 25/26/27 rules (RE-0149 §教学事件 · §事件 25). Three separable mechanisms live here:
/// the project table (which tactics each of the 14 projects offers), the four-slot menu with the D-04 rewrite,
/// and the per-tactic settlement (known/unknown grouping, the whole-group bypass, the two gates and the reward).
/// The player's choice of project is NOT taken here — event 25 only draws and stores the menu; the interaction
/// layer (U-16) reads it and then calls <see cref="Settle"/> through its own entry point.
/// </summary>
public static class TraineeTeaching
{
    /// <summary>Officer tactics are 0..30; 31..40 are constructions and other non-officer entries.</summary>
    public const int TacticCount = 31;

    /// <summary>"听任指导武将发落"; a pre-drawn project is substituted for it, and it is never a fourth policy.</summary>
    public const int ActingProject = TraineeRecord.MaximumProject;

    public const int MenuSlots = TraineeRecord.MenuSlots;

    /// <summary>Fewer eligible projects than this and no menu is shown at all.</summary>
    public const int MinimumProjects = 3;

    internal static readonly ImmutableArray<int> WideProjects = [0, 1, 2, 3, 4, 5, 6];

    internal static readonly ImmutableArray<int> SpecialProjects = [7, 8, 9, 10, 11, 12, 13, 14];

    /// <summary>
    /// Projects whose candidate list is written out literally in RE-0149 §事件 25. 0..6 are expressed through
    /// categories instead, so an edited rulebook keeps working for them; these eight are index lists by nature.
    /// </summary>
    private static readonly ImmutableDictionary<int, ImmutableArray<int>> LiteralProjects =
        new Dictionary<int, ImmutableArray<int>>
        {
            [7] = [0, 1, 2],              // 锻练武术 (infantry)
            [8] = [9, 10, 11],            // 锻练弓术 (crossbow)
            [9] = [3, 4, 5],              // 锻练马术 (cavalry)
            [10] = [12, 13, 14],          // 学习操船 (navy)
            [11] = [19, 20, 21, 24],      // 学习铺设
            [12] = [29],                  // 学习医术
            [13] = [22, 23, 25, 27, 28],  // 阐扬无为
            [14] = [30, 26]               // 深山修行
        }.ToImmutableDictionary();

    /// <summary>The project's "student has not learned it yet" list; projects 2/3 also need the mentor to cover the categories.</summary>
    public static ImmutableArray<int> Candidates(int project, TraineeRecord student, OfficerState mentor,
        IReadOnlyDictionary<int, TacticRule> tactics)
    {
        var unknown = OfficerTactics(tactics).Where(id => !student.LearnedTactics.Contains(id)).ToImmutableArray();
        return project switch
        {
            0 => [.. unknown.Where(id => !mentor.LearnedTactics.Contains(id))],
            1 => [.. unknown.Where(mentor.LearnedTactics.Contains)],
            2 => Covers(mentor, tactics, 5, 8) ? InCategories(unknown, tactics, 5, 8) : [],
            3 => Covers(mentor, tactics, 0, 4) ? InCategories(unknown, tactics, 0, 4) : [],
            4 => InCategories(unknown, tactics, 0, 3),
            5 => [.. Heads(tactics, first: true).Where(id => !student.LearnedTactics.Contains(id))],
            6 => [.. Heads(tactics, first: false).Where(id => !student.LearnedTactics.Contains(id))],
            >= 7 and <= 14 => [.. LiteralProjects[project].Where(id => Category(tactics, id) >= 0 &&
                !student.LearnedTactics.Contains(id))],
            _ => []
        };
    }

    /// <summary>Projects 0..14 with a non-empty candidate list, ascending.</summary>
    public static ImmutableArray<int> Eligible(TraineeRecord student, OfficerState mentor,
        IReadOnlyDictionary<int, TacticRule> tactics) =>
        [.. Enumerable.Range(0, ActingProject).Where(p => !Candidates(p, student, mentor, tactics).IsEmpty)];

    /// <summary>
    /// D-04 rewrite: the original kept writing past the fourth slot when exactly four candidates existed. The
    /// remake draws a stable menu instead — at most four entries, wide 0..6 and specialised 7..14 each contribute
    /// their first pick when there are more than four candidates, and project 15 can only take the last free slot.
    /// </summary>
    public static ImmutableArray<int> Menu(ImmutableArray<int> eligible, bool actingAllowed, TraineeRandom random)
    {
        if (eligible.Length < MinimumProjects) return [];
        var slots = new List<int>();
        if (eligible.Length <= MenuSlots) slots.AddRange(eligible);
        else
        {
            var wide = eligible.Where(WideProjects.Contains).ToList();
            var special = eligible.Where(SpecialProjects.Contains).ToList();
            if (wide.Count > 0) slots.Add(wide[random.R(wide.Count)]);
            var remainingSpecial = special.Where(p => !slots.Contains(p)).ToList();
            if (remainingSpecial.Count > 0) slots.Add(remainingSpecial[random.R(remainingSpecial.Count)]);
            while (slots.Count < MinimumProjects)
            {
                var rest = eligible.Where(p => !slots.Contains(p)).ToList();
                if (rest.Count == 0) break;
                slots.Add(rest[random.R(rest.Count)]);
            }
        }
        // The last free slot is the only place 15 can appear: it competes with whatever projects are left.
        if (slots.Count < MenuSlots)
        {
            var contenders = eligible.Where(p => !slots.Contains(p)).ToList();
            if (actingAllowed) contenders.Add(ActingProject);
            if (contenders.Count > 0) slots.Add(contenders[random.R(contenders.Count)]);
        }
        return [.. slots];
    }

    /// <summary>15 needs a non-ruler mentor and at least three eligible projects.</summary>
    internal static bool ActingAllowed(WorldMutation world, TraineeRecord student, OfficerState mentor) =>
        world.AllForces.TryGetValue(student.ForceId, out var force) && force.LeaderId is int ruler &&
        ruler != mentor.Id;

    /// <summary>莽撞 20 / 刚胆 15 / 冷静 10 / 慎重 5; the pair takes the larger threshold.</summary>
    public static int UnknownThreshold(int personality) => personality switch
    {
        0 => 20,
        1 => 15,
        2 => 10,
        _ => 5
    };

    /// <summary>
    /// Known/unknown split. Project 0 or an empty known group takes the unknown group; an empty unknown group
    /// takes the known one; projects 4..14 let the larger of the two personalities decide, 1..3 stay on known.
    /// </summary>
    public static ImmutableArray<int> Group(int project, ImmutableArray<int> candidates,
        ImmutableSortedSet<int> mentorTactics, int studentPersonality, int mentorPersonality, TraineeRandom random)
    {
        var known = candidates.Where(mentorTactics.Contains).ToImmutableArray();
        var unknown = candidates.Where(id => !mentorTactics.Contains(id)).ToImmutableArray();
        if (project == 0 || known.IsEmpty) return unknown;
        if (unknown.IsEmpty) return known;
        if (project < 4) return known;
        int threshold = Math.Max(UnknownThreshold(studentPersonality), UnknownThreshold(mentorPersonality));
        return random.P(threshold) ? unknown : known;
    }

    /// <summary>
    /// Picks the first tactic at random and, except for projects 5/6/12/14, appends the other unlearned tactics of
    /// the same category with the mentor's own first. The order matters: later items take a rising penalty.
    /// </summary>
    public static ImmutableArray<int> Sequence(int project, ImmutableArray<int> group, TraineeRecord student,
        ImmutableSortedSet<int> mentorTactics, IReadOnlyDictionary<int, TacticRule> tactics, TraineeRandom random)
    {
        if (group.IsEmpty) return [];
        int first = group[random.R(group.Length)];
        if (project is 5 or 6 or 12 or 14) return [first];
        int category = Category(tactics, first);
        if (category < 0) return [first];
        var rest = InCategory(tactics, category)
            .Where(id => id != first && !student.LearnedTactics.Contains(id)).ToList();
        return [first, .. rest.Where(mentorTactics.Contains), .. rest.Where(id => !mentorTactics.Contains(id))];
    }

    /// <summary>Categories 0..5 compare leadership with war, 6..8 intelligence with politics.</summary>
    public static int Reference(OfficerAbilities abilities, int category) => category <= 5
        ? Math.Max(abilities.Leadership, abilities.War)
        : Math.Max(abilities.Intelligence, abilities.Politics);

    /// <summary>
    /// Gate for the side that rolls when the mentor KNOWS the tactic: his own proficiency counts double through
    /// the square root, the student's headroom above 350 counts a tenth per point.
    /// </summary>
    public static int MentorGate(int reference, int proficiency, int requirement, bool knows, int penalty) => knows
        ? reference + 2 * (int)Math.Sqrt(Math.Max(200, proficiency)) - penalty
        : Math.Max(10, reference - Math.Max(0, (requirement - Math.Max(200, proficiency)) / 12) - penalty);

    /// <summary>Gate for the student, in the same known/unknown split.</summary>
    public static int StudentGate(int reference, int proficiency, int requirement, bool mentorKnows, int penalty) =>
        mentorKnows
            ? reference + Math.Max(0, (Math.Max(350, proficiency) - requirement) / 10) - penalty
            : Math.Max(10, reference - Math.Max(0, (requirement - Math.Max(200, proficiency)) / 12) - penalty);

    /// <summary>
    /// Rising penalty for later items: 0 / 10 / 20 / 30, then 30. Projects 2..4 spread over whole categories and
    /// take no penalty at all (RE-0149: "项目 2..4 的后项不减此惩罚").
    /// </summary>
    public static int Penalty(int project, int index) =>
        project is 2 or 3 or 4 ? 0 : Math.Min(index, 3) * 10;

    /// <summary>
    /// The original's "repeat random helper": draw max(1, k+1) times and keep the last value. The mentor's k is the
    /// project index, the student's is twice that. Keeping the draw count faithful preserves stream consumption.
    /// Gates may exceed 100 and are not truncated.
    /// </summary>
    public static bool Roll(TraineeRandom random, int gate, int k)
    {
        int draws = Math.Max(1, k + 1);
        int value = 0;
        for (int i = 0; i < draws; i++) value = random.R(100);
        return value < gate;
    }

    /// <summary>主增长 3+R(u) / 次增长 1+R(u), u = max(2, p div 100).</summary>
    public static OfficerAbilities Reward(int category, int proficiency, TraineeRandom random)
    {
        int u = Math.Max(2, proficiency / 100);
        int primary = 3 + random.R(u);
        int secondary = 1 + random.R(u);
        int[] values = new int[4];
        var (main, second) = RewardItems(category);
        values[main] = primary;
        values[second] = secondary;
        return new(values[0], values[1], values[2], values[3]);
    }

    /// <summary>主/次能力下标：0..3 武力/统率、4 统率/智力、5 武力/智力、6..8 智力/政治。</summary>
    public static (int Primary, int Secondary) RewardItems(int category) => category switch
    {
        <= 3 => (War, Leadership),
        4 => (Leadership, Intelligence),
        5 => (War, Intelligence),
        _ => (Intelligence, Politics)
    };

    /// <summary>Event 25's probability: balanced 35, strict 30, hands-on 45.</summary>
    public static int SelectChance(int policy) => policy switch
    {
        1 => 30,
        2 => 45,
        _ => 35
    };

    /// <summary>
    /// Event 27's chance: policy base (balanced 10 / strict 5 / hands-on 40) + evaluation base (E=0/1/2/3 →
    /// 10/5/0/0) + the mentor's current intelligence div 10. E=4 never reaches the handler.
    /// </summary>
    public static int MasteryChance(int policy, int evaluation, int mentorIntelligence)
    {
        if (evaluation is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(evaluation));
        int policyBase = policy switch { 1 => 5, 2 => 40, _ => 10 };
        int[] evaluationBase = [10, 5, 0, 0];
        return Math.Clamp(policyBase + evaluationBase[evaluation] + mentorIntelligence / 10, 0, 100);
    }

    private const int War = 0;
    private const int Intelligence = 1;
    private const int Politics = 2;
    private const int Leadership = 3;

    /// <summary>
    /// Grants one tactic to the trainee: ability reward truncated by the training caps, proficiency
    /// <c>t div 3 + R(50)</c> under the 1000 cap, and — when the mentor did not know it — the same proficiency for
    /// the mentor. Mastery is deliberately untouched (RE-0149: the reward helper never sets it).
    /// </summary>
    internal static bool Award(WorldMutation world, List<DomainEvent> events, int officerId, int tacticId,
        bool mentorShares, TraineeRandom random, IReadOnlyDictionary<int, TacticRule> tactics)
    {
        if (!tactics.TryGetValue(tacticId, out var tactic) || tactic.Category is not int category) return false;
        var student = TrainingStudent.Find(world, officerId);
        if (student is null || student.LearnedTactics.Contains(tacticId)) return false;

        int proficiency = student.Proficiencies[category];
        var reward = Reward(category, proficiency, random);
        var gains = new OfficerAbilities(
            Math.Min(reward.War, Math.Max(0, student.Caps.War - student.Base.War)),
            Math.Min(reward.Intelligence, Math.Max(0, student.Caps.Intelligence - student.Base.Intelligence)),
            Math.Min(reward.Politics, Math.Max(0, student.Caps.Politics - student.Base.Politics)),
            Math.Min(reward.Leadership, Math.Max(0, student.Caps.Leadership - student.Base.Leadership)));
        int proficiencyGain = Math.Min(tactic.TrainingRequirement / 3 + random.R(50),
            TraineeRecord.MaximumProficiency - proficiency);

        TrainingStudent.Store(world, student with
        {
            Base = new(student.Base.War + gains.War, student.Base.Intelligence + gains.Intelligence,
                student.Base.Politics + gains.Politics, student.Base.Leadership + gains.Leadership),
            Proficiencies = student.Proficiencies.SetItem(category, proficiency + proficiencyGain),
            LearnedTactics = student.LearnedTactics.Add(tacticId)
        });
        events.Add(new TraineeTacticLearnedEvent(world.Clock, student.ForceId, officerId, tacticId, gains,
            proficiencyGain, mentorShares));

        if (mentorShares && student.MentorId is int mentorId && world.AllOfficers.TryGetValue(mentorId, out var mentor))
        {
            OfficerTacticGrowth.Grant(world, mentorId, tacticId, events);
            OfficerTacticGrowth.IncreaseRaw(world, mentorId, category, proficiencyGain, events);
        }
        return true;
    }

    /// <summary>
    /// Whether this project would settle at all: a serving mentor of the student's own force and a non-empty
    /// candidate list. Event 25's menu only ever offers projects that pass here, so a forged id is refused before
    /// a single die is thrown.
    /// </summary>
    internal static bool CanSettle(TraineeRecord? student, OfficerState? mentor, int project,
        IReadOnlyDictionary<int, TacticRule> tactics)
    {
        if (student is null || mentor is null || !mentor.IsServing || mentor.OwnerId != student.ForceId) return false;
        if (project == ActingProject) return !Eligible(student, mentor, tactics).IsEmpty;
        if (project is < 0 or > 14) return false;
        return !Candidates(project, student, mentor, tactics).IsEmpty;
    }

    /// <summary>
    /// Runs the settlement for one chosen project. The whole-group bypass rolls once against the mentor's value in
    /// the first item's category; when it misses, each item takes its own gates and the first failure ends the list,
    /// keeping whatever succeeded before it.
    /// </summary>
    internal static ImmutableArray<int> Settle(WorldMutation world, List<DomainEvent> events, int officerId,
        int project, IReadOnlyDictionary<int, TacticRule> tactics)
    {
        var student = TrainingStudent.Find(world, officerId);
        if (student is null || student.MentorId is not int mentorId ||
            !world.AllOfficers.TryGetValue(mentorId, out var mentor) || !CanSettle(student, mentor, project, tactics))
            return [];

        string stream = TrainingStudent.StreamName(world, student);
        var random = new TraineeRandom(world.RandomStreamState(stream));
        // 15 「听任指导武将发落」 is not a project of its own: the mentor substitutes one drawn from the eligible
        // list. Substituting here keeps the menu itself random-free, which is what lets a query read it.
        if (project == ActingProject)
        {
            var eligible = Eligible(student, mentor, tactics);
            if (eligible.IsEmpty) return [];
            project = eligible[random.R(eligible.Length)];
        }
        var candidates = Candidates(project, student, mentor, tactics);
        if (candidates.IsEmpty)
        {
            world.SetRandomStreamState(stream, random.State);
            return [];
        }

        var group = Group(project, candidates, mentor.LearnedTactics, student.Personality, mentor.Personality, random);
        var sequence = Sequence(project, group, student, mentor.LearnedTactics, tactics, random);
        if (sequence.IsEmpty)
        {
            world.SetRandomStreamState(stream, random.State);
            return [];
        }

        var learned = ImmutableArray.CreateBuilder<int>();
        int firstCategory = Category(tactics, sequence[0]);
        int bypassChance = Math.Max(5, (100 - Reference(mentor.BaseAbilities, firstCategory)) / 5);
        if (random.P(Math.Clamp(bypassChance, 0, 100)))
        {
            // D-06: the bypass marks "the mentor learned it too" per item, not once for the whole group.
            foreach (int tacticId in sequence)
                if (Award(world, events, officerId, tacticId, !mentor.LearnedTactics.Contains(tacticId), random, tactics))
                    learned.Add(tacticId);
        }
        else
        {
            for (int index = 0; index < sequence.Length; index++)
            {
                int tacticId = sequence[index];
                var current = TrainingStudent.Find(world, officerId)!;
                if (!tactics.TryGetValue(tacticId, out var tactic) || tactic.Category is not int category ||
                    !world.AllOfficers.TryGetValue(mentorId, out mentor)) break;

                bool knows = mentor.LearnedTactics.Contains(tacticId);
                int penalty = Penalty(project, index);
                int mentorGate = MentorGate(Reference(mentor.BaseAbilities, category),
                    mentor.TacticProficiencies[category], tactic.TrainingRequirement, knows, penalty);
                int studentGate = StudentGate(Reference(current.Base, category), current.Proficiencies[category],
                    tactic.TrainingRequirement, knows, penalty);
                if (!Roll(random, mentorGate, project)) break;
                if (!Roll(random, studentGate, project * 2)) break;
                if (Award(world, events, officerId, tacticId, !knows, random, tactics)) learned.Add(tacticId);
            }
        }
        world.SetRandomStreamState(stream, random.State);
        return learned.ToImmutable();
    }


    /// <summary>Category of a tactic, or -1 when the rulebook has no such officer tactic.</summary>
    public static int Category(IReadOnlyDictionary<int, TacticRule> tactics, int tacticId) =>
        tactics.TryGetValue(tacticId, out var tactic) && tactic.Category is >= 0 and < TraineeProficiency.CategoryCount
            ? tactic.Category!.Value
            : -1;

    /// <summary>Officer tactics 0..30 the rulebook actually defines, ascending.</summary>
    public static ImmutableArray<int> OfficerTactics(IReadOnlyDictionary<int, TacticRule> tactics) =>
        [.. Enumerable.Range(0, TacticCount).Where(id => Category(tactics, id) >= 0)];

    /// <summary>Tactic ids of one category inside the officer range, ascending.</summary>
    public static ImmutableArray<int> InCategory(IReadOnlyDictionary<int, TacticRule> tactics, int category) =>
        [.. OfficerTactics(tactics).Where(id => Category(tactics, id) == category)];

    private static ImmutableArray<int> InCategories(ImmutableArray<int> ids,
        IReadOnlyDictionary<int, TacticRule> tactics, int from, int to) =>
        [.. ids.Where(id => Category(tactics, id) is var c && c >= from && c <= to)];

    /// <summary>First or last tactic id of every category (RE: 各类首项 / 各类最高项).</summary>
    private static ImmutableArray<int> Heads(IReadOnlyDictionary<int, TacticRule> tactics, bool first)
    {
        var builder = ImmutableArray.CreateBuilder<int>();
        for (int category = 0; category < TraineeProficiency.CategoryCount; category++)
        {
            var ids = InCategory(tactics, category);
            if (ids.IsEmpty) continue;
            builder.Add(first ? ids[0] : ids[^1]);
        }
        return builder.ToImmutable();
    }

    /// <summary>Whether the mentor knows every tactic of the given categories (projects 2 and 3).</summary>
    private static bool Covers(OfficerState mentor, IReadOnlyDictionary<int, TacticRule> tactics, int from, int to)
    {
        for (int category = from; category <= to; category++)
            foreach (int id in InCategory(tactics, category))
                if (!mentor.LearnedTactics.Contains(id)) return false;
        return true;
    }
}
