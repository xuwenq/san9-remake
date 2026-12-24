using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-16 交互层（会话侧）：当前培养查询、导师候选、配师与定方针、事件 25 的选项、不阻塞旬推进与权限。
/// 对应 local/design/trainee-test-cases.md §19 的 16-01..16-07。
/// </summary>
public sealed class TraineePanelTests
{
    private const int ForceId = 12;
    private const int OtherForceId = 13;
    private const int RulerId = 1000;
    private const int MentorId = 1001;
    private const int CaptiveId = 1002;
    private const int ForeignId = 1003;
    private const int OfficerId = 1500;

    // ---------- 16-01 查询：当前培养 ----------

    [Fact]
    public void ThePanelReportsStageCountdownMentorAndPolicy()
    {
        var session = Started(countdown: 6);

        var panel = session.Trainee(ForceId);

        Assert.NotNull(panel);
        Assert.Equal(OfficerId, panel.OfficerId);
        Assert.Equal(TraineeStage.Training, panel.Stage);
        Assert.Equal(6, panel.Countdown);
        Assert.Equal(0, panel.Policy);
        Assert.Equal(MentorId, panel.MentorId);
        Assert.Equal("created.1500.name", panel.NameKey);
        Assert.Equal("portrait-786", panel.PortraitKey);
        Assert.Equal(new OfficerAbilities(50, 50, 50, 50), panel.Base);
        Assert.Equal(new OfficerAbilities(80, 80, 80, 80), panel.Caps);
        Assert.False(panel.IsPaused);
        Assert.False(panel.IsExtended);
        Assert.False(panel.HasOpenMenu);
    }

    [Fact]
    public void AForceWithoutACandidateReportsAnEmptyPanel()
    {
        var session = Started(countdown: 6);
        session.RemoveTrainee(OfficerId);

        Assert.Null(session.Trainee(ForceId));
    }

    // 16-01 「已过一半」：原版中段报告的时机，九旬里的第五旬起（C <= 4）。
    [Theory]
    [InlineData(9, false)]
    [InlineData(5, false)]
    [InlineData(4, true)]
    public void TheHalfwayFlagFollowsTheMidTermReportFrame(int countdown, bool halfway)
    {
        var panel = Started(countdown: countdown).Trainee(ForceId);

        Assert.NotNull(panel);
        Assert.Equal(halfway, panel.HasPassedHalfway);
    }

    // ---------- 16-02 查询：导师候选 ----------

    // 君主可选，俘虏与他势力不可选；顺序按 id 升序，四项数值齐全。
    [Fact]
    public void TheMentorListExcludesIneligibleOfficersAndRanksByAbilitiesAndRulerAffinity()
    {
        var session = Started(countdown: 6);

        var mentors = session.MentorChoices(ForceId);

        Assert.Equal([MentorId, RulerId], mentors.Select(m => m.OfficerId));
        Assert.DoesNotContain(mentors, m => m.OfficerId == CaptiveId);
        Assert.DoesNotContain(mentors, m => m.OfficerId == ForeignId);
    }

    [Fact]
    public void EveryMentorCarriesAffinityPersonalityAbilitiesLearnedTacticsAndTheRulerFlag()
    {
        var session = Started(countdown: 6);

        var mentors = session.MentorChoices(ForceId);

        var ruler = Assert.Single(mentors, m => m.OfficerId == RulerId);
        Assert.True(ruler.IsRuler);
        Assert.Equal(50, ruler.Affinity);
        Assert.Equal(new OfficerAbilities(70, 60, 40, 80), ruler.Abilities);
        Assert.Equal("officer.ruler", ruler.NameKey);
        Assert.Equal(0, ruler.LearnedTactics);

        var mentor = Assert.Single(mentors, m => m.OfficerId == MentorId);
        Assert.False(mentor.IsRuler);
        Assert.Equal(2, mentor.Personality);
        Assert.Equal(31, mentor.LearnedTactics);
    }

    // ---------- 16-03 决策：选导师 ----------

    [Fact]
    public void ChoosingALegalMentorWritesItTogetherWithThePolicy()
    {
        var session = Started(countdown: 6, mentor: null);

        session.ChooseMentor(OfficerId, MentorId, policy: 2);

        var panel = session.Trainee(ForceId);
        Assert.NotNull(panel);
        Assert.Equal(MentorId, panel.MentorId);
        Assert.Equal(2, panel.Policy);
        Assert.Equal(2, panel.Evaluation);
    }

    // 俘虏、他势力、不存在的武将三种非法输入都必须被拒，且记录一个字节都不动。
    [Theory]
    [InlineData(CaptiveId)]
    [InlineData(ForeignId)]
    [InlineData(9999)]
    public void AnIllegalMentorIsRefusedWithoutTouchingTheRecord(int mentorId)
    {
        var session = Started(countdown: 6, mentor: null);
        var before = Assert.Single(session.Trainees);
        var stream = session.TraineeRandomState(ForceId);

        Assert.Throws<ArgumentException>(() => session.ChooseMentor(OfficerId, mentorId, policy: 0));

        Assert.Equal(before, Assert.Single(session.Trainees));
        Assert.Equal(stream, session.TraineeRandomState(ForceId));
    }

    [Fact]
    public void AnOutOfRangePolicyIsRefusedBeforeAnythingIsWritten()
    {
        var session = Started(countdown: 6, mentor: null);
        var before = Assert.Single(session.Trainees);

        Assert.Throws<ArgumentOutOfRangeException>(() => session.ChooseMentor(OfficerId, MentorId, policy: 3));

        Assert.Equal(before, Assert.Single(session.Trainees));
    }

    // ---------- 16-04 决策：定方针 ----------

    // 评价初值只由方针决定：均衡/严格 → 1，躬亲 → 2。
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public void ThePolicyDecidesTheInitialEvaluation(int policy, int evaluation)
    {
        var session = Started(countdown: 6, mentor: null);

        session.ChooseMentor(OfficerId, MentorId, policy);

        Assert.Equal(evaluation, session.Trainee(ForceId)!.Evaluation);
    }

    // 方针不是四维：改方针不会动能力、上限与倒计时。
    [Fact]
    public void SwitchingThePolicyLeavesAbilitiesAndCountdownAlone()
    {
        var session = Started(countdown: 6);

        session.ChooseMentor(OfficerId, RulerId, policy: 1);

        var panel = session.Trainee(ForceId)!;
        Assert.Equal(new OfficerAbilities(50, 50, 50, 50), panel.Base);
        Assert.Equal(new OfficerAbilities(80, 80, 80, 80), panel.Caps);
        Assert.Equal(6, panel.Countdown);
    }

    // ---------- 16-05 决策：事件 25 的选项 ----------

    // 菜单里的一项：结算、学会兵法、菜单关闭。项目 4「参加教练」在师生都精通时门恒过，结果因此确定。
    [Fact]
    public void AProjectOnTheMenuSettlesAndClosesTheMenu()
    {
        var session = Started(countdown: 4, menu: [0, 4, 7, 12]);

        var outcome = session.ChooseTeachingProject(OfficerId, 4);

        Assert.True(outcome.Accepted);
        Assert.Equal(4, outcome.Project);
        Assert.NotEmpty(outcome.Learned);
        Assert.Contains(outcome.Events, e => e is TraineeTacticLearnedEvent);
        Assert.False(session.Trainee(ForceId)!.HasOpenMenu);

        var record = Assert.Single(session.Trainees);
        Assert.Empty(record.PendingMenu);
        Assert.All(outcome.Learned, id => Assert.Contains(id, record.LearnedTactics));
    }

    // 菜单之外的项目被拒：不掷骰、不写记录、不关菜单。
    [Theory]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(-1)]
    [InlineData(99)]
    public void AProjectOutsideTheMenuIsRefusedWithoutSideEffects(int project)
    {
        var session = Started(countdown: 4, menu: [0, 4, 7, 12]);
        var before = Assert.Single(session.Trainees);
        var stream = session.TraineeRandomState(ForceId);

        var outcome = session.ChooseTeachingProject(OfficerId, project);

        Assert.False(outcome.Accepted);
        Assert.Empty(outcome.Learned);
        Assert.Empty(outcome.Events);
        Assert.Equal(before, Assert.Single(session.Trainees));
        Assert.Equal(stream, session.TraineeRandomState(ForceId));
        Assert.True(session.Trainee(ForceId)!.HasOpenMenu);
    }

    // 没有菜单时（事件 25 没命中）任何项目都不算合法，这是「伪造」的最常见入口。
    [Fact]
    public void AChoiceWithoutAnOpenMenuIsAlwaysRefused()
    {
        var session = Started(countdown: 4);

        var outcome = session.ChooseTeachingProject(OfficerId, 0);

        Assert.False(outcome.Accepted);
        Assert.Empty(session.Trainees.Single().LearnedTactics);
    }

    // 菜单里的 15「听任指导武将发落」不是独立项目：由导师代选一项，仍然只结算一次。
    [Fact]
    public void TheActingEntryIsSubstitutedByAProjectTheMentorPicks()
    {
        var session = Started(countdown: 4, menu: [0, 4, 15]);

        var outcome = session.ChooseTeachingProject(OfficerId, 15);

        Assert.True(outcome.Accepted);
        Assert.Equal(15, outcome.Project);
        Assert.NotEmpty(outcome.Learned);
        Assert.False(session.Trainee(ForceId)!.HasOpenMenu);
    }

    // ---------- 16-06 不阻塞旬推进 ----------

    // 原版不要求玩家点界面：候选激活后不操作，倒计时照样递减。
    [Fact]
    public void TheTrainingAdvancesWithoutAnyInteraction()
    {
        var session = Started(countdown: 6);
        int before = session.Trainee(ForceId)!.Countdown;

        session.AdvanceXun();

        var after = session.Trainee(ForceId);
        Assert.NotNull(after);
        Assert.True(after.Countdown < before, $"倒计时应当递减，实际 {before} → {after.Countdown}");
    }

    // 菜单开着的记录不被事件层占用：倒计时继续走，但本旬不再叠出新事件。
    [Fact]
    public void AnOpenMenuHoldsBackTheEventTierForThatXun()
    {
        var session = Started(countdown: 4, menu: [0, 4, 7, 12]);

        var result = session.AdvanceXun();

        Assert.DoesNotContain(result.Events.OfType<TraineeEventResolvedEvent>(), e => e.OfficerId == OfficerId);
        Assert.True(session.Trainee(ForceId)!.HasOpenMenu);
    }

    // ---------- 16-07 权限 ----------

    // 别人家的培养：查询与决策都拒绝，连候选列表都不给看。
    [Fact]
    public void AnotherForceIsRefusedForEveryPromotionQueryAndCommand()
    {
        var session = Started(countdown: 6);

        Assert.Throws<InvalidOperationException>(() => session.Trainee(OtherForceId));
        Assert.Throws<InvalidOperationException>(() => session.MentorChoices(OtherForceId));
    }

    [Fact]
    public void ACommandAgainstAForeignCandidateIsRefused()
    {
        var session = Started(countdown: 6);
        session.AddTrainee(ForeignCandidate() with { Stage = TraineeStage.Training, MentorId = ForeignId });

        Assert.Throws<InvalidOperationException>(() => session.ChooseMentor(ForeignOfficerId, ForeignId, 0));
        Assert.Throws<InvalidOperationException>(() => session.ChooseTeachingProject(ForeignOfficerId, 0));
    }

    [Fact]
    public void AnUnknownCandidateIdIsRejectedOutright()
    {
        var session = Started(countdown: 6);

        Assert.Throws<ArgumentException>(() => session.ChooseMentor(9999, MentorId, 0));
        Assert.Throws<ArgumentException>(() => session.ChooseTeachingProject(9999, 0));
    }

    // ---------- 存档契约：待选菜单 ----------

    // 菜单要活过线格式，否则读档后玩家看到的是另一张菜单（甚至被悄悄换掉选项）。
    [Fact]
    public void TheOpenMenuSurvivesTheSimulationWireFormat()
    {
        var session = Started(countdown: 4, menu: [0, 4, 7, 12]);
        var text = CanonicalJson.Text(session.Snapshot.Simulation);

        var again = System.Text.Json.JsonSerializer.Deserialize<SimulationState>(text, CanonicalJson.Options)!;

        Assert.Equal<int>([0, 4, 7, 12], Assert.Single(again.Trainees).PendingMenu);
    }

    // 旧档没有这个字段，必须读成空菜单：这条是「不标 JsonRequired」的可执行依据。
    [Fact]
    public void SavesWithoutAPendingMenuLoadAsEmpty()
    {
        var session = Started(countdown: 4);
        var node = System.Text.Json.Nodes.JsonNode
            .Parse(CanonicalJson.Text(session.Snapshot.Simulation))!.AsObject();

        var trainee = node["trainees"]!.AsArray()[0]!.AsObject();
        Assert.True(trainee.Remove("pendingMenu"), "存档里本应有 pendingMenu 字段，测试前提已失效");

        var legacy = System.Text.Json.JsonSerializer.Deserialize<SimulationState>(node.ToJsonString(),
            CanonicalJson.Options)!;
        Assert.Empty(Assert.Single(legacy.Trainees).PendingMenu);
    }

    // ---------- 工具 ----------

    private const int ForeignOfficerId = 1600;

    private static GameSession Started(int countdown, int? mentor = MentorId, int[]? menu = null)
    {
        var session = GameSession.Start(Scenario(), 7);
        session.AppendDefinition(TraineeOfficerDefaults.Person(OfficerId, portrait: "portrait-786"));
        session.AddTrainee(Candidate() with
        {
            Stage = TraineeStage.Training, MentorId = mentor, Policy = 0, Countdown = countdown,
            PendingMenu = menu is null ? [] : [.. menu]
        });
        return session;
    }

    private static TraineeRecord Candidate() => new(OfficerId, ForceId)
    {
        DiscovererId = RulerId, TriggerOfficerId = RulerId, TriggerCode = 1,
        Base = new(50, 50, 50, 50), InitialSum = 200, Caps = new(80, 80, 80, 80), History = [0, 0, 0],
        BirthYear = 170, LifespanTier = 4, Affinity = 75, Righteousness = 5, Ambition = 5,
        Personality = 1, Proficiencies = [1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000],
        MasteredCategories = [], LearnedTactics = ImmutableSortedSet<int>.Empty
    };

    private static TraineeRecord ForeignCandidate() => new(ForeignOfficerId, OtherForceId)
    {
        DiscovererId = ForeignId, TriggerOfficerId = ForeignId, TriggerCode = 1,
        Base = new(50, 50, 50, 50), InitialSum = 200, Caps = new(80, 80, 80, 80), History = [0, 0, 0],
        BirthYear = 170, LifespanTier = 4, Affinity = 75, Righteousness = 5, Ambition = 5,
        Personality = 1, Proficiencies = [0, 0, 0, 0, 0, 0, 0, 0, 0],
        MasteredCategories = [], LearnedTactics = ImmutableSortedSet<int>.Empty
    };

    /// <summary>将兵法：id 0..30，类别与门槛取 definitions.json 的实际值（与 U-12 的夹具同源）。</summary>
    private static ImmutableArray<int> Categories =>
        [0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7, 8, 8, 8, 8];

    private static ImmutableArray<int> Requirements =>
        [150, 400, 800, 200, 500, 900, 250, 600, 900, 200, 500, 900, 300, 500, 900, 300, 300, 600, 900,
         100, 300, 400, 700, 100, 300, 600, 900, 100, 300, 800, 900];

    /// <summary>
    /// Minimal scenario: a player city at force 12 with its ruler, a second serving officer (the mentor), a captive
    /// who still belongs to the force but no longer serves it, and a rival force 13 with its own officer.
    /// </summary>
    private static ScenarioInitialState Scenario()
    {
        var player = new ForceInitialState(ForceId, "force.player", 5, 100) { LeaderId = RulerId };
        var rival = new ForceInitialState(OtherForceId, "force.rival", 6, 100) { LeaderId = ForeignId };
        var city = new SettlementInitialState(2, "city.player", ForceId, 0, 0, 10000, 100, 100, 50, [])
        {
            Kind = SettlementKind.City, CorpsId = 70
        };
        var rivalCity = new SettlementInitialState(3, "city.rival", OtherForceId, 2, 0, 10000, 100, 100, 50, [])
        {
            Kind = SettlementKind.City, CorpsId = 71
        };
        var officers = new OfficerInitialState[]
        {
            new("officer.ruler", new(RulerId, ForceId, 2, new(70, 60, 40, 80), false)
            {
                Status = OfficerStatus.Ruler, BloodlineId = 9000, Surname = "李", Affinity = 50
            }),
            // 导师会全部将兵法且九类熟练度都到顶：事件 25 的双门恒过，结算结果与掷骰无关，用例才稳定。
            new("officer.mentor", new(MentorId, ForceId, 2, new(90, 90, 90, 90), false)
            {
                Status = OfficerStatus.Serving, BloodlineId = 9001, Surname = "王", Affinity = 60, Personality = 2,
                LearnedTactics = [.. Enumerable.Range(0, 31)],
                TacticProficiencies = [1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000, 1000]
            }),
            // 俘虏：归属仍是本势力（原版设计），但 Status=Captive 让他不再「在职」。
            new("officer.captive", new(CaptiveId, ForceId, 2, new(90, 90, 90, 90), false)
            {
                Status = OfficerStatus.Captive, BloodlineId = 9002, Surname = "孙", Affinity = 70
            }),
            new("officer.rival", new(ForeignId, OtherForceId, 3, new(65, 65, 65, 65), false)
            {
                Status = OfficerStatus.Ruler, BloodlineId = 9003, Surname = "曹", Affinity = 40
            })
        };
        return new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "trainee-panel", 190, 1, 21,
            ForceId, [player, rival], [city, rivalCity],
            new Dictionary<int, string> { [2] = "city.player", [3] = "city.rival" },
            new Dictionary<int, int> { [2] = 2, [3] = 3 })
        {
            ForceEmergenceEnabled = false, ForceConsolidationEnabled = false, CityIndependenceEnabled = false,
            OfficeRequestsEnabled = false, NaturalDeathsEnabled = true, FreeOfficerMigrationEnabled = false,
            Officers = officers,
            // 兵法规则书是事件 25 的前提：没有它就无从「学一项」，U-16 的选项也就无可测。
            Military = new(3, 1, [0, 0, 0], [new(0, 1, null)], [],
                [new(2, MapCoordinates.Center(new(0, 0)), new(1, 1)),
                 new(3, MapCoordinates.Center(new(2, 0)), new(1, 1))])
            {
                Tactics = [.. Enumerable.Range(0, 31).Select(id =>
                    new TacticRule(id, Categories[id], TacticEffect.Martial, 10, 9, Requirements[id], true, false, []))]
            },
            Information = new([new(4, "rank.none", 10000, 0, 0, 0) { IsUnranked = true }], [], [],
                [new CorpsState(70, ForceId, RulerId, new(10000, 100000)) { IsRoot = true },
                 new CorpsState(71, OtherForceId, ForeignId, new(10000, 100000)) { IsRoot = true }], [])
        };
    }
}
