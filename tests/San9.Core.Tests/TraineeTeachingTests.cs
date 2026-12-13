using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

/// <summary>
/// U-12 教学事件 25/26/27：14 个项目候选表、D-04 重写的四槽菜单、已知/未知分组、整组成功旁路（D-06 逐项置位）、
/// 双门公式与共享奖励。对应 local/design/trainee-test-cases.md §15。
/// </summary>
public sealed class TraineeTeachingTests
{
    private const int ForceId = 12;
    private const int RulerId = 1000;
    private const int MentorId = 1001;
    private const int StudentId = 1500;

    // 内容里的将兵法：id 0..30，类别 0..8，门槛取 definitions.json 的真实值。
    private static readonly ImmutableArray<int> Categories =
        [0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7, 8, 8, 8, 8];

    private static readonly ImmutableArray<int> Requirements =
        [150, 400, 800, 200, 500, 900, 250, 600, 900, 200, 500, 900, 300, 500, 900, 300, 300, 600, 900,
         100, 300, 400, 700, 100, 300, 600, 900, 100, 300, 800, 900];

    private static readonly ImmutableDictionary<int, TacticRule> Tactics = BuildTactics();

    // ---------- 12-01 项目 0..14 的学生未学候选 ----------

    [Fact]
    public void ProjectCandidatesMatchTheReferenceTable()
    {
        var record = Student();
        var mentor = Mentor();

        Assert.Equal(Enumerable.Range(0, 31), TraineeTeaching.Candidates(0, record, mentor, Tactics));
        Assert.Empty(TraineeTeaching.Candidates(1, record, mentor, Tactics)); // 导师什么都不会
        Assert.Empty(TraineeTeaching.Candidates(2, record, mentor, Tactics)); // 导师覆盖不了 5..8
        Assert.Empty(TraineeTeaching.Candidates(3, record, mentor, Tactics));
        Assert.Equal(Enumerable.Range(0, 12), TraineeTeaching.Candidates(4, record, mentor, Tactics)); // 类别 0..3
        Assert.Equal(new[] { 0, 3, 6, 9, 12, 15, 19, 23, 27 }, TraineeTeaching.Candidates(5, record, mentor, Tactics));
        Assert.Equal(new[] { 2, 5, 8, 11, 14, 18, 22, 26, 30 }, TraineeTeaching.Candidates(6, record, mentor, Tactics));
        Assert.Equal(new[] { 0, 1, 2 }, TraineeTeaching.Candidates(7, record, mentor, Tactics));
        Assert.Equal(new[] { 9, 10, 11 }, TraineeTeaching.Candidates(8, record, mentor, Tactics));
        Assert.Equal(new[] { 3, 4, 5 }, TraineeTeaching.Candidates(9, record, mentor, Tactics));
        Assert.Equal(new[] { 12, 13, 14 }, TraineeTeaching.Candidates(10, record, mentor, Tactics));
        Assert.Equal(new[] { 19, 20, 21, 24 }, TraineeTeaching.Candidates(11, record, mentor, Tactics));
        Assert.Equal(new[] { 29 }, TraineeTeaching.Candidates(12, record, mentor, Tactics));
        Assert.Equal(new[] { 22, 23, 25, 27, 28 }, TraineeTeaching.Candidates(13, record, mentor, Tactics));
        Assert.Equal(new[] { 30, 26 }, TraineeTeaching.Candidates(14, record, mentor, Tactics));
    }

    [Fact]
    public void ProjectTwoAndThreeNeedTheMentorToCoverEveryTacticOfThoseCategories()
    {
        // 类别 0..4 = 0..14（15 项）；类别 5..8 = 15..30（16 项）。
        var mentor = Mentor(tactics: [.. Enumerable.Range(0, 15)]);
        Assert.Empty(TraineeTeaching.Candidates(2, Student(), mentor, Tactics));
        Assert.Equal(Enumerable.Range(0, 15), TraineeTeaching.Candidates(3, Student(), mentor, Tactics));

        var half = Mentor(tactics: [.. Enumerable.Range(0, 14)]);
        Assert.Empty(TraineeTeaching.Candidates(3, Student(), half, Tactics)); // 差一项就不合格
    }

    [Fact]
    public void ProjectCandidatesSkipWhatTheStudentAlreadyKnows()
    {
        Assert.Equal(new[] { 1, 2 }, TraineeTeaching.Candidates(7, Student(tactics: [0]), Mentor(), Tactics));
        Assert.Equal(new[] { 30 }, TraineeTeaching.Candidates(14, Student(tactics: [26]), Mentor(), Tactics));
    }

    // ---------- 12-02 四槽菜单（D-04 重写） ----------

    [Fact]
    public void MenuTakesFourSlotsWithOneWideAndOneSpecialisedEntry()
    {
        var eligible = ImmutableArray.Create(0, 1, 2, 7, 8, 9, 12); // 7 项
        var menu = TraineeTeaching.Menu(eligible, actingAllowed: false, new TraineeRandom(11));

        Assert.Equal(TraineeTeaching.MenuSlots, menu.Length);
        Assert.Equal(menu.Length, menu.Distinct().Count());
        Assert.Contains(menu[0], TraineeTeaching.WideProjects);
        Assert.Contains(menu[1], TraineeTeaching.SpecialProjects);
        Assert.All(menu, p => Assert.Contains(p, eligible));
    }

    [Fact]
    public void MenuNeverOverflowsWhenExactlyFourProjectsAreEligible()
    {
        // D-04：原版恰有四项时会越过第四槽继续写处理器字段。重写后只回这四项。
        var eligible = ImmutableArray.Create(4, 5, 10, 14);
        var menu = TraineeTeaching.Menu(eligible, actingAllowed: true, new TraineeRandom(3));

        Assert.Equal(eligible.ToArray(), menu.ToArray());
    }

    [Fact]
    public void ProjectFifteenOnlyEverTakesTheLastSlot()
    {
        var eligible = ImmutableArray.Create(0, 1, 2, 7);
        for (ulong seed = 0; seed < 200; seed++)
        {
            var menu = TraineeTeaching.Menu(eligible, actingAllowed: true, new TraineeRandom(seed));
            Assert.Equal(TraineeTeaching.MenuSlots, menu.Length);
            int acting = menu.IndexOf(TraineeTeaching.ActingProject);
            if (acting >= 0) Assert.Equal(TraineeTeaching.MenuSlots - 1, acting);
        }

        // 导师是君主时不出现 15（这里用 actingAllowed=false 等价表达）。
        for (ulong seed = 0; seed < 200; seed++)
            Assert.DoesNotContain(TraineeTeaching.ActingProject,
                TraineeTeaching.Menu(eligible, actingAllowed: false, new TraineeRandom(seed)));
    }

    [Fact]
    public void MenuNeedsAtLeastThreeProjects()
    {
        Assert.Empty(TraineeTeaching.Menu([0, 7], actingAllowed: true, new TraineeRandom(5)));
        Assert.Equal(3, TraineeTeaching.Menu([0, 7, 12], actingAllowed: false, new TraineeRandom(5)).Length);
    }

    [Fact]
    public void ActingProjectNeedsANonRulerMentor()
    {
        var world = World(mentorId: MentorId);
        Assert.True(TraineeTeaching.ActingAllowed(world, Student(), Mentor()));

        var rulerMentor = World(mentorId: RulerId);
        Assert.False(TraineeTeaching.ActingAllowed(rulerMentor, Student(), Mentor(id: RulerId)));
    }

    // ---------- 12-03 / 12-04 分组路径 ----------

    [Fact]
    public void GroupSelectionFollowsTheProjectRules()
    {
        var candidates = ImmutableArray.Create(0, 1, 2);

        // 项目 0 与「已知组为空」都取未知组。
        Assert.Equal(candidates.ToArray(),
            TraineeTeaching.Group(0, candidates, [], 1, 1, new TraineeRandom(1)).ToArray());
        Assert.Equal(candidates.ToArray(),
            TraineeTeaching.Group(7, candidates, [], 1, 1, new TraineeRandom(1)).ToArray());

        // 未知组为空取已知组。
        Assert.Equal(candidates.ToArray(),
            TraineeTeaching.Group(7, candidates, [0, 1, 2], 1, 1, new TraineeRandom(1)).ToArray());

        // 项目 1..3 保持已知组。
        Assert.Equal(new[] { 0 },
            TraineeTeaching.Group(1, candidates, [0], 0, 0, new TraineeRandom(1)));
    }

    [Fact]
    public void GroupSelectionUsesTheLargerOfTheTwoPersonalities()
    {
        // 两组都非空、项目 ≥4：阈值取师生较大者（莽撞 20 > 慎重 5）。
        var candidates = ImmutableArray.Create(0, 1, 2);
        int thresholds = TraineeTeaching.UnknownThreshold(0);
        Assert.Equal(20, thresholds);
        Assert.Equal(15, TraineeTeaching.UnknownThreshold(1));
        Assert.Equal(10, TraineeTeaching.UnknownThreshold(2));
        Assert.Equal(5, TraineeTeaching.UnknownThreshold(3));

        int unknown = 0;
        int known = 0;
        for (ulong seed = 0; seed < 400; seed++)
        {
            var group = TraineeTeaching.Group(7, candidates, [0], studentPersonality: 0, mentorPersonality: 3,
                new TraineeRandom(seed));
            if (group.Length == 2) unknown++;
            else known++;
        }
        // 20% 取未知组：两侧都必须出现，否则说明阈值没生效。
        Assert.InRange(unknown, 40, 140);
        Assert.InRange(known, 260, 360);
    }

    // ---------- 12-05 整组成功旁路 + D-06 逐项置位 ----------

    [Fact]
    public void WholeGroupBypassLearnsEverythingAndSharesEveryItemWithTheMentor()
    {
        // 导师四维为 0 → 双门都是 0，普通路径不可能学会任何一项；只有旁路 P(max(5,(100-0)/5)=20) 能命中。
        var world = World(mentor: new(0, 0, 0, 0), mentorTactics: []);
        var record = Student(@base: new(0, 0, 0, 0));

        ImmutableArray<int> learned = [];
        for (ulong seed = 0; seed < 20000 && learned.Length < 3; seed++)
        {
            var probe = Cycle(world, record, seed);
            learned = TraineeTeaching.Settle(probe, [], StudentId, 7, Tactics);
            if (learned.Length == 3) break;
        }

        Assert.Equal(3, learned.Length);
        Assert.Equal(new[] { 0, 1, 2 }, learned.Order());
        // D-06：旁路命中时「导师同修」必须逐项置位——导师原本一项都不会，三项都要落到他身上。
        var mentor = Assert.Single(world.AllOfficers.Values, o => o.Id == MentorId);
        Assert.Equal(new[] { 0, 1, 2 }, mentor.LearnedTactics.Order());
        var student = Assert.Single(world.Simulation.Trainees);
        Assert.Equal(new[] { 0, 1, 2 }, student.LearnedTactics.Order());
    }

    // ---------- 12-06 首项惩罚与「失败即停」 ----------

    [Fact]
    public void LaterItemsTakeARisingPenaltyExceptForProjectsTwoToFour()
    {
        Assert.Equal(0, TraineeTeaching.Penalty(7, 0));
        Assert.Equal(10, TraineeTeaching.Penalty(7, 1));
        Assert.Equal(20, TraineeTeaching.Penalty(7, 2));
        Assert.Equal(30, TraineeTeaching.Penalty(7, 3));
        Assert.Equal(30, TraineeTeaching.Penalty(7, 9)); // 封顶 30

        // 项目 2..4 跨整个类别，后项不减惩罚。
        Assert.Equal(0, TraineeTeaching.Penalty(2, 5));
        Assert.Equal(0, TraineeTeaching.Penalty(3, 4));
        Assert.Equal(0, TraineeTeaching.Penalty(4, 2));
    }

    [Fact]
    public void LearningStopsAtTheFirstFailureAndKeepsWhatAlreadySucceeded()
    {
        var world = World(mentor: new(40, 40, 40, 40), mentorTactics: []);
        var record = Student(@base: new(30, 30, 30, 30));

        bool sawPartial = false;
        for (ulong seed = 0; seed < 4000; seed++)
        {
            var probe = Cycle(world, record, seed);
            var sequence = ExpectedSequence(probe, seed, 7, 3);
            var learned = TraineeTeaching.Settle(probe, [], StudentId, 7, Tactics);
            // 学会的必须是序列的前缀：任一失败即停，且不跳过失败项继续。
            Assert.Equal(learned, sequence.Take(learned.Length));
            if (learned.Length is > 0 and < 3) sawPartial = true;
        }
        Assert.True(sawPartial, "4000 个种子上没有出现「学会一部分就停」的情形");
    }

    // ---------- 12-07 双门公式 ----------

    [Fact]
    public void GatesMatchTheHandComputedFormulas()
    {
        // 导师会：a + 2*isqrt(max(200, p)) - z。熟练度 800 → 2*28 = 56。
        Assert.Equal(136, TraineeTeaching.MentorGate(reference: 80, proficiency: 800, requirement: 300,
            knows: true, penalty: 0));
        // 熟练度不足 200 时取下限 200 → 2*14 = 28。
        Assert.Equal(108, TraineeTeaching.MentorGate(reference: 80, proficiency: 0, requirement: 300,
            knows: true, penalty: 0));

        // 导师不会：max(10, a - max(0,(t - max(200,p)) div 12) - z)。(600-200)/12 = 33。
        Assert.Equal(47, TraineeTeaching.MentorGate(reference: 80, proficiency: 100, requirement: 600,
            knows: false, penalty: 0));
        Assert.Equal(37, TraineeTeaching.MentorGate(reference: 80, proficiency: 100, requirement: 600,
            knows: false, penalty: 10)); // 后项惩罚直接减在门上
        Assert.Equal(10, TraineeTeaching.MentorGate(reference: 20, proficiency: 200, requirement: 900,
            knows: false, penalty: 0)); // 下限 10

        // 学生会（导师会）：b + max(0,(max(350,p) - t) div 10) - z。(900-300)/10 = 60。
        Assert.Equal(130, TraineeTeaching.StudentGate(reference: 80, proficiency: 900, requirement: 300,
            mentorKnows: true, penalty: 10));
        // 熟练度低于 350 时取下限 350 → 350-300 = 50 → +5。
        Assert.Equal(85, TraineeTeaching.StudentGate(reference: 80, proficiency: 0, requirement: 300,
            mentorKnows: true, penalty: 0));
        // 学生不会（导师也不会）：同一个衰减公式。
        Assert.Equal(80, TraineeTeaching.StudentGate(reference: 80, proficiency: 800, requirement: 300,
            mentorKnows: false, penalty: 0));
    }

    [Fact]
    public void GatesAboveOneHundredAreNeverTruncated()
    {
        Assert.Equal(162, TraineeTeaching.MentorGate(reference: 100, proficiency: 1000, requirement: 150,
            knows: true, penalty: 0));
        for (ulong seed = 0; seed < 50; seed++)
            Assert.True(TraineeTeaching.Roll(new TraineeRandom(seed), 162, k: 3));
    }

    // ---------- 12-08 成功奖励 ----------

    [Fact]
    public void RewardSplitsIntoAPrimaryAndASecondaryAbilityByCategory()
    {
        // 类别 0..3 → 武力主 / 统率次。
        var zero = TraineeTeaching.Reward(0, 0, new TraineeRandom(1));
        Assert.InRange(zero.War, 3, 4);        // u = max(2, 0/100) = 2 → 3+R(2)
        Assert.InRange(zero.Leadership, 1, 2);
        Assert.Equal(0, zero.Intelligence);
        Assert.Equal(0, zero.Politics);

        // 类别 4 水军 → 统率主 / 智力次；5 攻城 → 武力主 / 智力次；6..8 → 智力主 / 政治次。
        var navy = TraineeTeaching.Reward(4, 0, new TraineeRandom(1));
        Assert.InRange(navy.Leadership, 3, 4);
        Assert.InRange(navy.Intelligence, 1, 2);
        var siege = TraineeTeaching.Reward(5, 0, new TraineeRandom(1));
        Assert.InRange(siege.War, 3, 4);
        Assert.InRange(siege.Intelligence, 1, 2);
        var scheme = TraineeTeaching.Reward(7, 0, new TraineeRandom(1));
        Assert.InRange(scheme.Intelligence, 3, 4);
        Assert.InRange(scheme.Politics, 1, 2);

        // 熟练度 300 → u = 3，主增长上限 3+R(3) = 6。
        var veteran = TraineeTeaching.Reward(0, 300, new TraineeRandom(1));
        Assert.InRange(veteran.War, 3, 5);
    }

    [Fact]
    public void RewardIsTruncatedByTheTrainingCaps()
    {
        var world = World(mentor: new(90, 90, 90, 90), mentorTactics: [29]);
        var record = Student(@base: new(50, 79, 50, 50)) with { Caps = new(80, 80, 80, 80) };
        world.SetSimulation(world.Simulation with { Trainees = [record] });

        Assert.True(TraineeTeaching.Award(world, [], StudentId, 29, mentorShares: false, new TraineeRandom(9), Tactics));
        var updated = Assert.Single(world.Simulation.Trainees);
        Assert.Equal(80, updated.Base.Intelligence); // 只吃到上限：主增长是智力
        // 29 属类别 8；熟练度 = t/3 + R(50) = 800/3 + 0..49 = 266..315。
        Assert.InRange(updated.Proficiencies[8], 266, 315);
    }

    // ---------- 12-09 / 12-10 事件 26 ----------

    [Fact]
    public void InsightHitsWithAnEmptyEffectPoolWithoutGrantingAnything()
    {
        // 双方只差兵法 2（入口池不禁 2，效果池禁 2）→ 入口非空、效果池为空。
        var all = Enumerable.Range(0, 31).Except([2]).ToArray();
        var world = World(mentor: new(50, 90, 50, 50), mentorTactics: [.. all]);
        var record = Student(@base: new(50, 90, 50, 50), tactics: [.. all]);
        var events = new List<DomainEvent>();
        Mount(world, record);

        Assert.True(Handlers[26](new(world, events, record, Seed(21), Tactics))); // (90-25)/3 = 21
        Assert.Contains(events.OfType<TraineeEventResolvedEvent>(), e => e.EventId == 26);
        Assert.Empty(events.OfType<TraineeTacticLearnedEvent>());
        Assert.Equal(all.Order(), Assert.Single(world.Simulation.Trainees).LearnedTactics.Order());
    }

    [Fact]
    public void InsightCanGrantATacticTheEntryPoolHadExcluded()
    {
        // D-07 保留原版两池不一致：入口禁 {0,3,6,...}，效果池禁 {2,5,8,...}。
        // 双方只差 0 和 2 → 入口池 = {2}（非空，可命中），效果池 = {0}（被入口排除的基础项）。
        var all = Enumerable.Range(0, 31).Except([0, 2]).ToArray();
        var world = World(mentor: new(50, 90, 50, 50), mentorTactics: [.. all]);
        var record = Student(@base: new(50, 90, 50, 50), tactics: [.. all]);
        Mount(world, record);

        var events = new List<DomainEvent>();
        Assert.True(TraineeTeachingEvents.Handlers[26](new(world, events, record, Seed(21), Tactics)));
        var learned = Assert.Single(events.OfType<TraineeTacticLearnedEvent>());
        Assert.Equal(0, learned.TacticId);
    }

    [Fact]
    public void InsightGivesTheMentorTheSameTacticOnFiftyPercent()
    {
        var all = Enumerable.Range(0, 31).Except([0, 2]).ToArray();

        static (bool Hit, bool MentorLearned) RunCase(ulong seed, int[] known)
        {
            var world = World(mentor: new(50, 90, 50, 50), mentorTactics: [.. known]);
            var record = Student(@base: new(50, 90, 50, 50), tactics: [.. known]);
            Mount(world, record);
            var events = new List<DomainEvent>();
            bool hit = TraineeTeachingEvents.Handlers[26](new(world, events, record, new TraineeRandom(seed), Tactics));
            if (!hit) return (false, false);
            var learned = Assert.Single(events.OfType<TraineeTacticLearnedEvent>());
            return (true, learned.MentorLearned);
        }

        bool sawShared = false;
        bool sawAlone = false;
        for (ulong seed = 0; seed < 2000; seed++)
        {
            var (hit, mentorLearned) = RunCase(seed, all);
            if (!hit) continue;
            if (mentorLearned) sawShared = true; else sawAlone = true;
        }
        Assert.True(sawShared && sawAlone, "50% 的同学分支两侧都必须出现");
    }

    // ---------- 12-11 / 12-12 事件 27 ----------

    [Fact]
    public void MasteryChanceCombinesPolicyEvaluationAndMentorIntelligence()
    {
        // 方针基数 10/5/40 + 评价基数 10/5/0/0 + 智力/10。
        Assert.Equal(10 + 10 + 8, TraineeTeaching.MasteryChance(0, 0, 80));
        Assert.Equal(10 + 10 + 0, TraineeTeaching.MasteryChance(0, 0, 9));
        Assert.Equal(5 + 5 + 6, TraineeTeaching.MasteryChance(1, 1, 60));
        Assert.Equal(40 + 0 + 7, TraineeTeaching.MasteryChance(2, 2, 70));
        Assert.Equal(40 + 0 + 7, TraineeTeaching.MasteryChance(2, 3, 70)); // E=3 与 E=2 同为 0
        Assert.Throws<ArgumentOutOfRangeException>(() => TraineeTeaching.MasteryChance(0, 4, 70));
    }

    [Fact]
    public void MasteryTransferDoesNotRaiseTheMentorsProficiency()
    {
        var world = World(mentor: new(50, 90, 50, 50), mentorTactics: [0, 1]);
        var record = Student(@base: new(50, 50, 50, 50));
        Mount(world, record);
        var before = world.AllOfficers[MentorId].TacticProficiencies.ToArray();

        var random = Sequence(r => r.P(19), record); // 均衡 10 + E=2 的 0 + 智力 90/10 = 19
        var events = new List<DomainEvent>();
        Assert.True(TraineeTeachingEvents.Handlers[27](new(world, events, record, random, Tactics)));

        var learned = Assert.Single(events.OfType<TraineeTacticLearnedEvent>());
        Assert.False(learned.MentorLearned);
        Assert.Equal(before, world.AllOfficers[MentorId].TacticProficiencies.ToArray());
        Assert.Contains(learned.TacticId, Assert.Single(world.Simulation.Trainees).LearnedTactics);
    }

    // ---------- 16-05 事件 25 的菜单写入与占用（规则侧） ----------

    // 事件 25 命中时菜单就抽定并落库：交互层只读，所以查询不掷骰、读档后不会重排。
    [Fact]
    public void EventTwentyFiveDrawsAndStoresTheMenuWhenItHits()
    {
        var world = World();
        var record = Student();
        Mount(world, record);

        var events = new List<DomainEvent>();
        Assert.True(Handlers[25](new(world, events, record, Sequence(r => r.P(35), record), Tactics)));

        var stored = Assert.Single(world.Simulation.Trainees);
        Assert.InRange(stored.PendingMenu.Length, TraineeTeaching.MinimumProjects, TraineeTeaching.MenuSlots);
        // 25 只弹不教：结算归交互层的选择，本事件本身不写兵法。
        Assert.DoesNotContain(events, e => e is TraineeTacticLearnedEvent);
    }

    // 不足三项合格项目时原版不出界面，记录也不该留下半张菜单。只差类别 5 的第 2 项时，
    // 项目 1/2/3/4 与各类首末项都拿不到候选，只剩项目 0 一项合格 → 低于 MinimumProjects。
    [Fact]
    public void AHitWithTooFewProjectsStoresNoMenu()
    {
        int[] learned = [.. Enumerable.Range(0, 31).Where(id => id != 16)];
        var world = World(mentorTactics: learned);
        var record = Student(tactics: learned);
        Mount(world, record);

        var events = new List<DomainEvent>();
        Assert.True(Handlers[25](new(world, events, record, Sequence(r => r.P(35), record), Tactics)));

        Assert.Empty(Assert.Single(world.Simulation.Trainees).PendingMenu);
        Assert.Single(events.OfType<TraineeEventResolvedEvent>()); // 仍算已解决，仍拦 26/27
    }

    // 菜单开着 = 处理器被占用：事件层在掷第一颗骰之前就退出，流状态一格不动。
    [Fact]
    public void AnOpenMenuStopsTheEventTierBeforeAnyDieIsThrown()
    {
        string stream = TraineeActivation.StreamName(ForceId);

        var open = World();
        open.SetSimulation(open.Simulation with { Trainees = [Student() with { PendingMenu = [0, 4, 7] }] });
        open.SetRandomStreamState(stream, 12345);
        TraineeEvents.Dispatch(open, [], tactics: Tactics);
        Assert.Equal(12345UL, open.RandomStreamState(stream));

        var closed = World();
        closed.SetSimulation(closed.Simulation with { Trainees = [Student()] });
        closed.SetRandomStreamState(stream, 12345);
        TraineeEvents.Dispatch(closed, [], tactics: Tactics);
        Assert.NotEqual(12345UL, closed.RandomStreamState(stream));
    }

    // ---------- 工具 ----------

    private static readonly ImmutableDictionary<int, TraineeEventHandler> Handlers =
        TraineeTeachingEvents.Handlers;

    /// <summary>每个用例都从干净的世界出发，避免上一个种子的记录混进来。</summary>
    private static WorldMutation Cycle(WorldMutation world, TraineeRecord record, ulong seed)
    {
        var fresh = world;
        fresh.SetSimulation(fresh.Simulation with { Trainees = [record] });
        fresh.SetRandomStreamState(TraineeActivation.StreamName(ForceId), seed);
        return fresh;
    }

    /// <summary>
    /// 复算 Settle 会走到的序列：项目 7 的候选 0..2、导师一项都不会 → 分组不掷骰，序列只需一次首项抽取。
    /// </summary>
    private static ImmutableArray<int> ExpectedSequence(WorldMutation world, ulong seed, int project, int count)
    {
        var probe = new TraineeRandom(seed);
        var pool = TraineeTeaching.Candidates(project, Student(@base: new(30, 30, 30, 30)), Mentor(), Tactics);
        int first = pool[probe.R(pool.Length)];
        var rest = Enumerable.Range(0, count).Where(id => id != first).ToList();
        return [first, .. rest];
    }

    /// <summary>把记录挂进世界：Award 是从世界里读学生并写回的，不挂就等于什么也没发生。</summary>
    private static void Mount(WorldMutation world, TraineeRecord record) =>
        world.SetSimulation(world.Simulation with { Trainees = [record] });

    /// <summary>找一颗首次掷骰就能通过某个百分比门的种子，返回未消费任何骰子的实例。</summary>
    private static TraineeRandom Seed(int percent)
    {
        for (ulong seed = 0; seed < 200000; seed++)
            if (new TraineeRandom(seed).P(percent)) return new TraineeRandom(seed);
        throw new InvalidOperationException($"找不到掷出低于 {percent} 的种子");
    }

    private static TraineeRandom Sequence(Func<TraineeRandom, bool> accepted, TraineeRecord record)
    {
        for (ulong seed = 0; seed < 200000; seed++)
        {
            var candidate = new TraineeRandom(seed);
            if (accepted(candidate)) return new TraineeRandom(seed);
        }
        throw new InvalidOperationException("找不到匹配掷骰序列的种子");
    }

    private static WorldMutation World(OfficerAbilities? mentor = null, int[]? mentorTactics = null, int mentorId = MentorId)
    {
        var world = WorldState.Create(new(190, 1, 1), 42,
            [new ForceState(ForceId, 50) { LeaderId = RulerId }],
            [new SettlementState(2, ForceId, 0, 100, 100, 50, 50, 0, 0, 0, 0)],
            [
                new OfficerState(RulerId, ForceId, 2, new(50, 50, 50, 50), false)
                {
                    Status = OfficerStatus.Ruler, Affinity = 50
                },
                new OfficerState(MentorId, ForceId, 2, mentor ?? new(50, 50, 50, 50), false)
                {
                    Affinity = 50, Personality = 1,
                    LearnedTactics = [.. mentorTactics ?? []]
                }
            ],
            // 玩家势力席：培养资格只对玩家控制势力生效，夹具必须把它说清楚。
            controls: [new ControlSeat("player", ForceId, ControllerKind.Player)],
            corps: [new CorpsState(70, ForceId, RulerId, new(0, 0)) { IsRoot = true }]).BeginMutation();
        return world;
    }

    private static OfficerState Mentor(OfficerAbilities? abilities = null, int[]? tactics = null, int id = MentorId) =>
        new(id, ForceId, 2, abilities ?? new(50, 50, 50, 50), false)
        {
            Affinity = 50, Personality = 1, LearnedTactics = [.. tactics ?? []]
        };

    private static TraineeRecord Student(OfficerAbilities? @base = null, int[]? tactics = null) => new(StudentId, ForceId)
    {
        Stage = TraineeStage.Training, DiscovererId = RulerId, MentorId = MentorId, TriggerOfficerId = RulerId,
        TriggerCode = 1, Base = @base ?? new(50, 50, 50, 50),
        InitialSum = (@base ?? new(50, 50, 50, 50)).War + (@base ?? new(50, 50, 50, 50)).Intelligence +
                     (@base ?? new(50, 50, 50, 50)).Politics + (@base ?? new(50, 50, 50, 50)).Leadership,
        Caps = new(80, 80, 80, 80), Injury = 0, Policy = 0, Evaluation = 2, Countdown = 5,
        Flags = TraineeFlags.None, History = [0, 0, 0], BirthYear = 170, LifespanTier = 4, Affinity = 50,
        Righteousness = 5, Ambition = 5, IsFemale = false, Personality = 1,
        Proficiencies = [0, 0, 0, 0, 0, 0, 0, 0, 0], MasteredCategories = [],
        LearnedTactics = [.. tactics ?? []]
    };

    private static ImmutableDictionary<int, TacticRule> BuildTactics() =>
        Enumerable.Range(0, TraineeTeaching.TacticCount).ToImmutableDictionary(
            id => id,
            id => new TacticRule(id, Categories[id], TacticEffect.Martial, 10, 9, Requirements[id], true, false, [])
            {
                EffectRadius = 0, CanRescuePrisoners = false, SnipingProficiencyCategory = null,
                ContactRange = 5, TargetTerrain = TacticTargetTerrain.Any, FacilityAttack = null
            });
}
