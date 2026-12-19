using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-03 激活：日期门、概率、失败保留、成功初始化与一次一骰。对应 local/design/trainee-test-cases.md §6。
/// </summary>
public sealed class TraineeActivationTests
{
    private const int ForceId = 12;
    private const int RulerId = 1000;

    // 03-01 日期门：第 5 日不尝试；第 11 日也不符合上旬；跨到次月 1 日且已过 10 日才尝试。
    [Fact]
    public void EveryXunAllowsActivationOnDayElevenButNotAtStartup()
    {
        var session = GameSession.Start(Scenario(day: 1), SeedForRoll(0));
        session.ConfigureCompanion(new CompanionSettings { TraineeAlwaysActivate = true, TraineeEveryXun = true });
        session.AddTrainee(Candidate());
        Assert.Empty(session.ActivateTrainees());
        Assert.Single(session.AdvanceXun().Events.OfType<TraineeActivatedEvent>());
    }

    [Fact]
    public void ActivationOnlyRunsOnTheFirstXunAfterTenDays()
    {
        var session = GameSession.Start(Scenario(day: 1), SeedForRoll(0));
        session.AddTrainee(Candidate());
        Assert.False(TraineeActivation.DateGate(session.Snapshot.Clock, session.Snapshot.Simulation.Started));

        session = GameSession.Start(Scenario(day: 11), SeedForRoll(0));
        session.AddTrainee(Candidate());
        session.ActivateTrainees();
        Assert.Equal(TraineeStage.WaitingForActivation, Assert.Single(session.Trainees).Stage);

        session = GameSession.Start(Scenario(day: 21), SeedForRoll(0));
        session.AddTrainee(Candidate());
        var result = session.AdvanceXun();
        Assert.Equal(new GameClock(190, 2, 1), result.Snapshot.Clock);
        Assert.Equal(TraineeStage.Training, Assert.Single(session.Trainees).Stage);
    }

    // 03-02 概率上界：G=0、P=0 → 100，必然激活。
    [Fact]
    public void EmptyForceHasHundredPercentChance()
    {
        Assert.Equal(100, TraineeActivation.Chance(0, 0));
    }

    // 03-03 概率下界：G=10、P=100 → 3，仍可能激活（不会归零）。
    [Fact]
    public void ChanceNeverDropsBelowThree()
    {
        Assert.Equal(3, TraineeActivation.Chance(10, 100));
        Assert.Equal(3, TraineeActivation.Chance(99, 200));
        Assert.Equal(3, TraineeActivation.Chance(4, 20));
        Assert.Equal(4, TraineeActivation.Chance(4, 16));
    }

    // 03-04 典型值：P=20 时 G=0 → 80%，G=3 → 20%。
    [Fact]
    public void TypicalChancesFollowThePromotionFormula()
    {
        Assert.Equal(80, TraineeActivation.Chance(0, 20));
        Assert.Equal(20, TraineeActivation.Chance(3, 20));
    }

    // 03-05 失败保留：不通过时记录与引用逐字段不变，下一旬还能继续。
    [Fact]
    public void FailedRollKeepsTheWaitingRecordUntouched()
    {
        var session = Ready(SeedForRoll(99));
        var original = Assert.Single(session.Trainees);
        string before = CanonicalJson.Text(original);

        var events = session.ActivateTrainees();

        Assert.Empty(events);
        Assert.Equal(before, CanonicalJson.Text(Assert.Single(session.Trainees)));
        Assert.Contains(session.Snapshot.Simulation.ConsumedEventKeys,
            k => k.Value == $"trainee-activation/{ForceId}/{(int)session.Snapshot.Clock.DayNumber}");
    }

    // 03-06 成功初始化：阶段 1、C=9、均衡 E=1；躬亲 E=2。
    [Fact]
    public void SuccessInitializesCountdownAndEvaluation()
    {
        var session = GameSession.Start(Scenario(day: 21), SeedForRoll(0));
        session.AddTrainee(Candidate());
        var events = session.AdvanceXun().Events;

        var record = Assert.Single(session.Trainees);
        var activation = events.OfType<TraineeActivatedEvent>().Single();
        Assert.IsType<TraineeActivatedEvent>(activation);
        Assert.Equal(TraineeStage.Training, record.Stage);
        Assert.Equal(TraineeRecord.InitialCountdown, record.Countdown);
        Assert.Equal(1, record.Evaluation);

        var handsOn = GameSession.Start(Scenario(day: 21), SeedForRoll(0));
        handsOn.AddTrainee(Candidate() with { Policy = 2 });
        handsOn.AdvanceXun();
        Assert.Equal(2, Assert.Single(handsOn.Trainees).Evaluation);
    }

    // 03-07 无君主不激活：势力君主引用为空时连骰都不掷。
    [Fact]
    public void ForceWithoutARulerCannotActivate()
    {
        var session = GameSession.Start(Scenario(day: 21), SeedForRoll(0));
        var snapshot = session.Snapshot;
        var withoutRuler = snapshot with
        {
            Forces = snapshot.Forces.Select(f => f with { LeaderId = null }).ToImmutableArray()
        };
        Assert.False(TraineeActivation.HasRuler(withoutRuler, ForceId));
        Assert.True(TraineeActivation.HasRuler(snapshot, ForceId));
    }

    // 03-08 无可用人物不激活：势力仅剩俘虏，连骰都不掷。
    [Fact]
    public void ForceWithoutANonCaptivePersonCannotActivate()
    {
        var session = GameSession.Start(Scenario(day: 21), SeedForRoll(0));
        var snapshot = session.Snapshot;
        var captiveOnly = snapshot with
        {
            Officers = snapshot.Officers.Select(p => p with { Status = OfficerStatus.Captive }).ToImmutableArray()
        };
        Assert.False(TraineeActivation.HasAvailablePerson(captiveOnly, ForceId));
        Assert.True(TraineeActivation.HasAvailablePerson(snapshot, ForceId));
    }

    // 03-09 容量门：每势力至多 1 条；第二条当场拒绝，激活只作用于唯一那条。
    [Fact]
    public void CapacityGateKeepsOneRecordPerForce()
    {
        var session = Ready(SeedForRoll(0));
        Assert.Throws<ArgumentException>(() => session.AddTrainee(Candidate() with { OfficerId = 2000 }));

        session.ActivateTrainees();

        Assert.Single(session.Trainees);
    }

    // 03-10 一次一骰：同一日重复进入入口不再消费随机流，也不会再掷一次。
    [Fact]
    public void RepeatedCallsOnTheSameDayDoNotReroll()
    {
        var session = Ready(SeedForRoll(99));
        session.ActivateTrainees();
        ulong state = session.TraineeRandomState(ForceId);

        Assert.Empty(session.ActivateTrainees());
        Assert.Empty(session.ActivateTrainees());

        Assert.Equal(state, session.TraineeRandomState(ForceId));
        Assert.Equal(TraineeStage.WaitingForActivation, Assert.Single(session.Trainees).Stage);
    }

    // 03-11 出箱：激活成功后，待播的对白事件只交出去一次——UI 每帧都在取，取重了就会重播。
    [Fact]
    public void ActivationQueuesItsDialogueExactlyOnce()
    {
        var session = Ready(SeedForRoll(0));

        var reports = session.TakeTraineeReports();

        Assert.Single(reports.OfType<TraineeActivatedEvent>());
        Assert.Empty(session.TakeTraineeReports());
    }

    private static GameSession Ready(ulong seed, TraineeRecord? record = null)
    {
        var session = GameSession.Start(Scenario(day: 21), seed);
        session.AddTrainee(record ?? Candidate());
        var advanced = session.AdvanceXun();
        Assert.Equal(new GameClock(190, 2, 1), advanced.Snapshot.Clock);
        return session;
    }

    private static ulong SeedForRoll(int roll)
    {
        for (ulong seed = 0; seed < 20000; seed++)
            if (new TraineeRandom(StableRandom.DeriveSeed(seed, $"trainee/{ForceId}")).R(100) == roll) return seed;
        throw new InvalidOperationException($"找不到掷出 {roll} 的种子");
    }

    private static TraineeRecord Candidate() => new(1500, ForceId)
    {
        DiscovererId = RulerId, TriggerOfficerId = RulerId, TriggerCode = 1,
        Base = new(50, 50, 50, 50), InitialSum = 200, Caps = new(80, 80, 80, 80), History = [0, 0, 0],
        BirthYear = 170, LifespanTier = 4, Affinity = 75, Righteousness = 5, Ambition = 5,
        Personality = 1, Proficiencies = [0, 0, 0, 0, 0, 0, 0, 0, 0],
        MasteredCategories = [], LearnedTactics = ImmutableSortedSet<int>.Empty
    };

    /// <summary>Minimal scenario: one player city/ruler at force 12, starting at 190/1/<paramref name="day"/>.</summary>
    private static ScenarioInitialState Scenario(int day, int? rulerId = RulerId, bool captiveRuler = false)
    {
        int officerId = RulerId;
        var force = new ForceInitialState(ForceId, "force.player", 5, 100) { LeaderId = rulerId };
        var settlement = new SettlementInitialState(2, "city.player", ForceId, 0, 0, 10000, 100, 100, 50, [])
        {
            Kind = SettlementKind.City, CorpsId = 70
        };
        var officer = new OfficerInitialState("officer.ruler", new(officerId, ForceId, 2, new(50, 50, 50, 50), false)
        {
            Status = captiveRuler ? OfficerStatus.Captive : OfficerStatus.Ruler,
            BloodlineId = 9000, Surname = "李"
        });
        return new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "trainee-activation", 190, 1, day, ForceId,
            [force], [settlement], new Dictionary<int, string> { [2] = "city.player" },
            new Dictionary<int, int> { [2] = 2 })
        {
            ForceEmergenceEnabled = false, ForceConsolidationEnabled = false, CityIndependenceEnabled = false,
            OfficeRequestsEnabled = false, NaturalDeathsEnabled = true, FreeOfficerMigrationEnabled = false,
            Officers = [officer],
            Information = new([new(4, "rank.none", 10000, 0, 0, 0) { IsUnranked = true }], [], [],
                [new CorpsState(70, ForceId, officerId, new(10000, 100000)) { IsRoot = rulerId is not null }], [])
        };
    }
}
