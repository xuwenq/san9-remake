using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-17 的对白装配：策划案 §5.2 的 ① 提拔与 ④ 事件弹窗都是「领域事件推出来的」，本类钉住
/// 「哪条事件 → 谁说 → 说哪一句」，以及每一句在文案表里真的存在。缺一条，玩家那一帧就是一句键名。
/// 对应 local/design/trainee-flow-demo.html 的 B/C/E 段。
/// </summary>
public sealed class TraineeDialogueTests
{
    private const int StudentId = 1500;
    private const int MentorId = 2000;
    private const int DiscovererId = 1000;
    private const int PreviousMentorId = 3000;

    // 17-01 ① 提拔：三页，发现者 → 兵士 → 发现者报资质。
    [Fact]
    public void ActivationSpeaksInThreePages()
    {
        var dialogue = TraineeDialogues.Activation(StudentId, Names());

        Assert.Equal(3, dialogue.Pages.Length);
        Assert.Equal((DiscovererId, TraineeDialogues.ActivationBodyKey(1)), Speaker(dialogue, 0));
        Assert.Equal((StudentId, TraineeDialogues.ActivationBodyKey(2)), Speaker(dialogue, 1));
        Assert.Equal((DiscovererId, TraineeDialogues.ActivationBodyKey(3, TraineeAptitude.Notable)), Speaker(dialogue, 2));
    }

    [Fact]
    public void ActivationWithoutAReferrerOnlyPlaysTheSoldiersIntroduction()
    {
        var names = Names() with { DiscovererId = null, DiscovererNameKey = null };
        var dialogue = TraineeDialogues.Activation(StudentId, names);

        Assert.Single(dialogue.Pages);
        Assert.Equal((StudentId, TraineeDialogues.ActivationBodyKey(2)), Speaker(dialogue, 0));
    }

    // 17-04 事件 1..27 每条都要有正文页，正文键按 id 生成；未知 id 也不能变成静默。
    // 6 / 8 例外：它们把候选人交到另一个人手上，末尾多一页「臣将努力指导」。
    [Fact]
    public void EveryEventIdProducesAPage()
    {
        for (int id = 1; id <= 27; id++)
        {
            var dialogue = TraineeDialogues.Event(StudentId, id, Names());
            bool replaces = id is TraineeDialogues.ChangeMentorEvent or TraineeDialogues.MentorResignsEvent;
            Assert.Equal(replaces ? 2 : 1, dialogue.Pages.Length);
            Assert.Equal(TraineeDialogues.EventBodyKey(id), dialogue.Pages[0].BodyKey);
            if (replaces) Assert.Equal(TraineeDialogues.ReassignBodyKey, dialogue.Pages[^1].BodyKey);
            else Assert.Equal(TraineeDialogues.SpokenByMentor(id) ? MentorId : StudentId,
                dialogue.Pages[0].SpeakerId);
        }
    }

    [Fact]
    public void AChildUsesTheMentorForReprimandsAndTheirOwnVoiceForFatigue()
    {
        var names = Names();
        Assert.Equal(MentorId, Assert.Single(TraineeDialogues.Event(StudentId, 16, names).Pages).SpeakerId);
        Assert.Equal(StudentId, Assert.Single(TraineeDialogues.Event(StudentId, 23, names).Pages).SpeakerId);
        var fallback = Assert.Single(TraineeDialogues.Event(StudentId, 16, names with { MentorId = null }).Pages);
        Assert.NotNull(fallback.BodyOverride);
        Assert.DoesNotContain("教你", fallback.BodyOverride);
    }

    // 候选人是运行时生成的人物，内容包里没有 information-person-{id} 可反查；他的立绘必须随页面一起走，
    // 否则视图只能拿到 null（空槽）或别人数字相同的脸。
    [Fact]
    public void TheStudentsOwnPageCarriesHisPortrait()
    {
        Assert.Equal("portrait/786", TraineeDialogues.Event(StudentId, 1, Names()).Pages[0].PortraitKey);
        Assert.Equal("portrait/786", TraineeDialogues.Activation(StudentId, Names()).Pages[1].PortraitKey);
        // A mentor's page resolves his portrait from the officer catalog instead, so it must stay null here.
        Assert.Null(TraineeDialogues.Event(StudentId, 18, Names()).Pages[0].PortraitKey);
    }

    // 换师（6）与导师辞任（8）之后，③ 上的指导武将会悄悄换人：多出来的那一页是玩家唯一能看到「现在是谁」的地方。
    [Fact]
    public void MentorChangeEventsNameTheSuccessor()
    {
        var change = TraineeDialogues.Event(StudentId, TraineeDialogues.ChangeMentorEvent, Names());
        Assert.Equal(2, change.Pages.Length);
        Assert.Equal(StudentId, change.Pages[0].SpeakerId);
        Assert.Equal(MentorId, change.Pages[1].SpeakerId);

        var resign = TraineeDialogues.Event(StudentId, TraineeDialogues.MentorResignsEvent, Names());
        Assert.Equal(2, resign.Pages.Length);
        // 辞任那一句必须是走掉的那个人说的，不是刚接手的这一个。
        Assert.Equal(PreviousMentorId, resign.Pages[0].SpeakerId);
        Assert.Equal(MentorId, resign.Pages[1].SpeakerId);
    }

    // 没接上人就只有一页；「接手」与「说第一句」是同一个人的时候也不该再念一遍接手的话。
    [Fact]
    public void AMentorChangeWithoutASuccessorKeepsOnePage()
    {
        var orphan = Names() with { MentorId = null, MentorNameKey = null };
        Assert.Single(TraineeDialogues.Event(StudentId, TraineeDialogues.ChangeMentorEvent, orphan).Pages);
        Assert.Single(TraineeDialogues.Event(StudentId, TraineeDialogues.MentorResignsEvent, orphan).Pages);

        var unchanged = Names() with { PreviousMentorId = MentorId, PreviousMentorNameKey = "officer.2000.name" };
        Assert.Single(TraineeDialogues.Event(StudentId, TraineeDialogues.ChangeMentorEvent, unchanged).Pages);
    }

    // 说话人的归属是一张固定表，且这张表是从原版槽位反推的：谁开口由那一句原版文案由谁说来决定。
    // 15/16 是导师点评进境，5/8 是他自己的决定，18/21 是他训话，25/26/27 是他授课；其余都是学生自己的话。
    [Fact]
    public void TheVoiceTableIsPinned()
    {
        int[] mentor = [5, 8, 15, 16, 18, 21, 25, 26, 27];
        for (int id = 1; id <= 27; id++)
            Assert.Equal(mentor.Contains(id), TraineeDialogues.SpokenByMentor(id));
    }

    // 17-03 导师缺名时，导师那一页仍存在（不能让事件凭空消失）。
    [Fact]
    public void AMentorLineSurvivesAMissingMentorName()
    {
        var names = Names() with { MentorId = null, MentorNameKey = null };
        var dialogue = TraineeDialogues.Event(StudentId, 18, names);

        Assert.Equal(StudentId, dialogue.Pages[0].SpeakerId);
        Assert.Equal("created.1500.name", dialogue.Pages[0].SpeakerNameKey);
    }

    // 17-05 出师：记录已经没了，页面仍用学生自己的名字。
    [Fact]
    public void GraduationSpeaksAsTheStudent()
    {
        var names = Names();
        var graduated = new TraineeGraduatedEvent(new GameClock(190, 4, 1), 12, StudentId, 2, 80, Summary());

        var dialogue = TraineeDialogues.From(graduated, names);

        Assert.NotNull(dialogue);
        Assert.Equal((StudentId, "created.1500.name", TraineeDialogues.GraduateBodyKey),
            (dialogue!.Pages[0].SpeakerId, dialogue.Pages[0].SpeakerNameKey, dialogue.Pages[0].BodyKey));
    }

    // 只有玩家需要看的事件才出箱：成长/熟练度/评价变化是后果，不出对白。
    [Fact]
    public void OnlyWatchedEventsProduceReports()
    {
        var clock = new GameClock(190, 4, 1);
        Assert.True(TraineeDialogues.Consumes(new TraineeActivatedEvent(clock, 12, StudentId)));
        Assert.True(TraineeDialogues.Consumes(new TraineeEventResolvedEvent(clock, 12, StudentId, 15)));
        Assert.True(TraineeDialogues.Consumes(new TraineeMidtermReportedEvent(clock, 12, StudentId)));
        Assert.True(TraineeDialogues.Consumes(new TraineeGraduatedEvent(clock, 12, StudentId, 2, 80, Summary())));
        Assert.False(TraineeDialogues.Consumes(new TraineeAbilityGrownEvent(clock, 12, StudentId, new(1, 1, 1, 1))));
        Assert.False(TraineeDialogues.Consumes(new TraineeEvaluationChangedEvent(clock, 12, StudentId, 1, 2)));
    }

    // 文案缺口检查：27 条正文 + 提拔三页（含四档资质）+ 中段/出师/归来/换师/失踪，一条都不能少。
    [Fact]
    public void EveryDialogueLineHasCopy()
    {
        var entries = TraineeTexts.Entries;
        for (int id = 1; id <= 27; id++)
            Assert.True(entries.ContainsKey(TraineeDialogues.EventBodyKey(id)), $"缺事件 {id} 的正文");

        Assert.True(entries.ContainsKey(TraineeDialogues.ActivationBodyKey(1)));
        Assert.True(entries.ContainsKey(TraineeDialogues.ActivationBodyKey(2)));
        Assert.True(entries.ContainsKey(TraineeDialogues.ActivationBodyKey(3)));
        foreach (var band in Enum.GetValues<TraineeAptitude>())
            Assert.True(entries.ContainsKey(TraineeDialogues.ActivationBodyKey(3, band)), $"缺资质档 {(int)band} 的台词");

        foreach (var key in new[]
        {
            TraineeDialogues.MidtermBodyKey, TraineeDialogues.GraduateBodyKey, TraineeDialogues.ReturnBodyKey(),
            TraineeDialogues.ReturnBodyKey(9), TraineeDialogues.ReturnBodyKey(11), TraineeDialogues.ReturnBodyKey(12),
            TraineeDialogues.ReassignBodyKey, TraineeDialogues.GoneBodyKey
        })
            Assert.True(entries.ContainsKey(key), $"缺 {key}");
    }

    // 归来按暂离理由分句：9 出走 / 11 返乡 / 12 旅行 各有一句原版台词，只有这三种理由才另起键。
    [Fact]
    public void TheReturnLineFollowsWhyHeLeft()
    {
        Assert.Equal("trainee.return.body", TraineeDialogues.ReturnBodyKey(9));
        Assert.Equal("trainee.return.body.11", TraineeDialogues.ReturnBodyKey(11));
        Assert.Equal("trainee.return.body.12", TraineeDialogues.ReturnBodyKey(12));
        Assert.Equal("trainee.return.body", TraineeDialogues.ReturnBodyKey(0));

        var entries = TraineeTexts.Entries;
        Assert.NotEqual(entries[TraineeDialogues.ReturnBodyKey(11)], entries[TraineeDialogues.ReturnBodyKey(12)]);
    }

    // 正文是导进来的原版文案，不是自写：钉两条锚点，再钉「没有残留的绑定占位、没有键名」。
    // 12633 是仰慕激励的学生那句，12711 是导师辞任，12821 是出师时的谢辞。
    [Fact]
    public void TheBodiesAreTheOriginalSlots()
    {
        var entries = TraineeTexts.Entries;
        Assert.Equal("大人的教导非常合理，真是浅显易懂。", entries[TraineeDialogues.EventBodyKey(1)]);
        Assert.Equal("深感自身能力不足，我无法继续指导下去。", entries[TraineeDialogues.EventBodyKey(8)]);
        Assert.Equal("多亏您的关照，我才能成为独当一面的武将，真要感谢您。",
            entries[TraineeDialogues.GraduateBodyKey]);

        for (int id = 1; id <= 27; id++)
        {
            string body = entries[TraineeDialogues.EventBodyKey(id)];
            Assert.DoesNotContain("{", body, StringComparison.Ordinal);
            Assert.DoesNotContain("trainee.", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\n", body, StringComparison.Ordinal);
        }
    }

    // ---------- ⑤ 事件 25 的教学结算 ----------

    // 有演出时演出先行；结果由学生亲口说出战法名，导师没同学就不多说一句。
    [Fact]
    public void TeachingNamesTheLearnedTacticWithoutAMentorPageWhenHeDidNotLearn()
    {
        var dialogue = TraineeDialogues.Teaching(Outcome(true, false), Names());

        Assert.Single(dialogue.Pages);
        Assert.Equal((StudentId, TraineeDialogues.LearnedBodyKey(3)), Speaker(dialogue, 0));
        Assert.Equal("portrait/786", dialogue.Pages[0].PortraitKey);
    }

    // 师徒同修时，导师另起一页说清自己也学会了哪一支兵法，而不是一句含糊的「一起学会」。
    [Fact]
    public void AMentorWhoLearnedTheSameTacticGetsHisOwnPage()
    {
        var dialogue = TraineeDialogues.Teaching(Outcome(true, true), Names());

        Assert.Equal(2, dialogue.Pages.Length);
        Assert.Equal((StudentId, TraineeDialogues.LearnedBodyKey(3)), Speaker(dialogue, 0));
        Assert.Equal((MentorId, TraineeDialogues.MentorLearnedBodyKey(3)), Speaker(dialogue, 1));
    }

    // 失败没有战法可报，学生说行不通就够了；导师不必为一次没学会自省教法。
    [Fact]
    public void AFailedLessonOnlyLetsTheStudentReportFailure()
    {
        var dialogue = TraineeDialogues.Teaching(Outcome(false, false), Names());

        Assert.Single(dialogue.Pages);
        Assert.Equal((StudentId, TraineeTextKeys.TeachingFailure), Speaker(dialogue, 0));
    }

    private static TraineeTeachingOutcome Outcome(bool success, bool mentorLearned)
    {
        ImmutableArray<int> learned = success ? [3] : [];
        IReadOnlyList<DomainEvent> events = success
            ? [new TraineeTacticLearnedEvent(new(190, 1, 21), 12, StudentId, 3, new(50, 50, 50, 50), 10, mentorLearned)]
            : [];
        return new(true, 7, learned, events);
    }

    private static (int Id, string Key) Speaker(TraineeDialogue dialogue, int page) =>
        (dialogue.Pages[page].SpeakerId, dialogue.Pages[page].BodyKey);

    private static TraineeSpeechNames Names() =>
        new(StudentId, "created.1500.name", MentorId, "officer.2000.name", DiscovererId, "officer.1000.name",
            TraineeAptitude.Notable, PreviousMentorId, "officer.3000.name", "portrait/786");

    private static TraineeGraduationSummary Summary() =>
        new(0, new(50, 50, 50, 50), 200, new(60, 60, 60, 60), 3, 2, ImmutableArray.Create(0, 0, 0));
}
