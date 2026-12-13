using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

/// <summary>
/// U-08 评价系统：改善/恶化只走一档且不触碰极端值，极端值由专门事件直接设置；
/// 中段报告的资格条件（C=5、未暂停、史中无 5）。对应 local/design/trainee-test-cases.md §11。
/// </summary>
public sealed class TraineeEvaluationTests
{
    // 08-01 改善边界：2→1、3→2、4→3；1 改善仍是 1（不能到 0），0 不动。
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 3)]
    public void ImproveMovesOneStepButNeverReachesZero(int before, int expected) =>
        Assert.Equal(expected, TraineeEvaluation.Improve(before));

    // 08-02 恶化边界：0→1、1→2、2→3；3 恶化仍是 3（不能到 4），4 不动。
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    public void WorsenMovesOneStepButNeverReachesFour(int before, int expected) =>
        Assert.Equal(expected, TraineeEvaluation.Worsen(before));

    // 08-03 极端值只由专门事件设置：两个辅助函数都到不了 0/4，除非起点本来就在那里。
    [Fact]
    public void HelpersNeverProduceAnExtremeValueFromAnOrdinaryOne()
    {
        foreach (int start in new[] { 1, 2, 3 })
            Assert.NotEqual(0, TraineeEvaluation.Improve(start));
        foreach (int start in new[] { 0, 1, 2 })
            Assert.NotEqual(4, TraineeEvaluation.Worsen(start));

        // 改善 1 与恶化 3 是两条死路：连续调用也不会越界。
        int best = 1;
        int worst = 3;
        for (int i = 0; i < 8; i++)
        {
            best = TraineeEvaluation.Improve(best);
            worst = TraineeEvaluation.Worsen(worst);
        }
        Assert.Equal(1, best);
        Assert.Equal(3, worst);
    }

    // 初始评价：均衡/严格 1，躬亲 2（激活与换师共用同一来源）。
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    public void InitialEvaluationFollowsThePolicy(int policy, int expected) =>
        Assert.Equal(expected, TraineeEvaluation.Initial(policy));

    [Fact]
    public void OutOfRangeEvaluationIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TraineeEvaluation.Improve(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => TraineeEvaluation.Worsen(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => TraineeEvaluation.Initial(3));
    }

    // 05-05 中段报告资格：C=5、未暂停、史中无 5；延长的记录有史 5，因此永不重复报告。
    [Fact]
    public void MidtermReportNeedsCountdownFiveNoPauseAndNoHistoryFive()
    {
        Assert.True(TraineeMidterm.ShouldReport(Record(countdown: 5)));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 6)));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 4)));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 5, flags: TraineeFlags.Away)));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 5, history: [5, 0, 0])));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 5) with { Stage = TraineeStage.WaitingForActivation }));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 5) with { Stage = TraineeStage.Completed }));
    }

    // 史中只有「5」这一项会压制报告；其它事件史不影响。
    [Fact]
    public void OtherHistoryEntriesDoNotSuppressTheReport()
    {
        Assert.True(TraineeMidterm.ShouldReport(Record(countdown: 5, history: [11, 14, 0])));
        Assert.False(TraineeMidterm.ShouldReport(Record(countdown: 5, history: [11, 5, 0])));
    }

    [Fact]
    public void MidtermEmitsOnOneTeachingXunAndNeverRepeatsOnDailyPlayback()
    {
        var world = WorldState.Create(new GameClock(192, 7, 11), 1).BeginMutation();
        world.SetSimulation(world.Simulation with { Trainees = [Record(countdown: 5)] });
        List<DomainEvent> events = [];
        for (int day = 11; day <= 21; day++)
        {
            world.SetClock(new GameClock(192, 7, day));
            TraineeMidterm.Report(world, events);
            TraineeMidterm.Report(world, events);
        }
        var midterm = Assert.Single(events.OfType<TraineeMidtermReportedEvent>());
        Assert.Equal(new GameClock(192, 7, 11), midterm.Clock);
    }

    private static TraineeRecord Record(int countdown, TraineeFlags flags = TraineeFlags.None,
        ImmutableArray<int>? history = null) => new(1500, 12)
    {
        Stage = TraineeStage.Training, DiscovererId = 1000, MentorId = 1000, TriggerOfficerId = 1000,
        TriggerCode = 1, Base = new(50, 50, 50, 50), InitialSum = 200, Caps = new(80, 80, 80, 80),
        History = history ?? [0, 0, 0], BirthYear = 170, LifespanTier = 4, Affinity = 75,
        Righteousness = 5, Ambition = 5, Personality = 1, Evaluation = 1, Countdown = countdown,
        Flags = flags, Proficiencies = [0, 0, 0, 0, 0, 0, 0, 0, 0],
        MasteredCategories = [], LearnedTactics = ImmutableSortedSet<int>.Empty
    };
}
