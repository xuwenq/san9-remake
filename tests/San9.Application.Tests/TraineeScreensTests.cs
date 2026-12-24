using System.Collections.Immutable;
using San9.Application.Personnel;
using San9.Application.Presentation;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-17 UI 五界面（装配侧）：五个界面的数据装配、事件弹窗的选项来源、出师报告的前后对照、势力面板页签与
/// 资质档映射。对应 local/design/trainee-test-cases.md §20 的 17-01..17-06、17-08。
/// 版式与视觉（17-07）不在本文件：那需要定稿的坐标系与实机目视，已按坑位记录。
/// </summary>
public sealed class TraineeScreensTests
{
    private const int ForceId = 12;
    private const int OfficerId = 1500;
    private const int MentorId = 1001;

    /// <summary>Just enough catalog for the name slots this unit resolves; nothing here is a translated page.</summary>
    private static readonly TextCatalog Texts = new(TextCatalog.CurrentSchemaVersion, new Dictionary<string, string>
    {
        ["created.1500.name"] = "赵云",
        ["officer.mentor"] = "王平",
        ["city.player"] = "邺"
    });

    // ---------- 17-01 提拔提示 ----------

    // 提示只报姓名与势力，不承担任何决策；名字槽位必须能真的查出文本。
    [Fact]
    public void TheNoticeCarriesAResolvableNameAndKey()
    {
        var notice = TraineeScreens.Notice(Overview());

        Assert.Equal(OfficerId, notice.OfficerId);
        Assert.Equal(ForceId, notice.ForceId);
        Assert.Equal("created.1500.name", notice.NameKey);
        Assert.Equal(TraineeTextKeys.Notice, notice.TitleKey);
        Assert.Equal(TraineeTextKeys.Notice, notice.TextKey);
        Assert.Equal("赵云", Texts.Resolve(notice.NameKey!));
    }

    // 缺身份时也要出一条提示（姓名为空），不能因为查不到定义就整个吞掉。
    [Fact]
    public void ANoticeSurvivesAMissingIdentity()
    {
        var notice = TraineeScreens.Notice(Overview() with { NameKey = null });

        Assert.Null(notice.NameKey);
        Assert.Equal(TraineeTextKeys.Notice, notice.TextKey);
    }

    // ---------- 17-02 配师界面 ----------

    [Fact]
    public void TheMentorScreenAssemblesTheCardMentorsAndPolicies()
    {
        var screen = TraineeScreens.MentorScreen(Overview(), currentYear: 190,
            [
                new(MentorId, "officer.mentor", 60, 2, new(90, 90, 90, 90), false, 5),
                new(1000, "officer.ruler", 50, 0, new(70, 60, 40, 80), true, 0)
            ],
            [new(0, "tactic.0.name"), new(3, "tactic.3.name")]);

        Assert.Equal(190 - 170, screen.Age);
        Assert.Equal("赵云", Texts.Resolve(screen.NameKey!));
        Assert.Equal(4, screen.Abilities.Length);
        Assert.Equal(2, screen.InitialTacticKeys.Length);
        Assert.Equal("tactic.0.name", screen.InitialTacticKeys[0]);
        Assert.Equal(2, screen.Mentors.Length);
        Assert.Equal([MentorId, 1000], screen.Mentors.Select(mentor => mentor.OfficerId));
        Assert.Equal(3, screen.Policies.Length);
        Assert.True(screen.Policies[0].Selected);
        Assert.Equal("trainee.policy.0", screen.Policies[0].LabelKey);
    }

    // 四个进度条按武力/智力/政治/统率的顺序，带现值、上限与起点。
    [Fact]
    public void TheAbilityBarsKeepTheStoredOrderWithCurrentCeilingAndStart()
    {
        var rows = TraineeScreens.Abilities(Overview());

        Assert.Equal(TraineeScreens.AbilityLabelKeys, rows.Select(r => r.LabelKey));
        Assert.Equal([55, 60, 45, 50], rows.Select(r => r.Current));
        Assert.Equal([90, 90, 90, 90], rows.Select(r => r.Cap));
        Assert.Equal([50, 50, 50, 50], rows.Select(r => r.Initial));
        Assert.All(rows, r => Assert.False(r.AtCap));
    }

    [Fact]
    public void AnAbilityThatReachedItsCeilingIsMarked()
    {
        var rows = TraineeScreens.Abilities(Overview() with { Base = new(90, 60, 45, 50) });

        Assert.True(rows[0].AtCap);
        Assert.False(rows[1].AtCap);
    }

    // 上限只以词形出现：玩家看不到 94 这种数字，界面上是「卓著」「有望」。分档说单项上限，
    // 与按四项均值算的「资质」差一步——所以一个人的资质可以只是「有望」，而他最强的项已「卓著」。
    [Theory]
    [InlineData(100, TraineeAptitude.Outstanding)]
    [InlineData(99, TraineeAptitude.Notable)]
    [InlineData(90, TraineeAptitude.Notable)]
    [InlineData(89, TraineeAptitude.Promising)]
    [InlineData(80, TraineeAptitude.Promising)]
    [InlineData(79, TraineeAptitude.Ordinary)]
    [InlineData(70, TraineeAptitude.Ordinary)]
    public void ACeilingIsSpokenAsAWordInsteadOfANumber(int cap, TraineeAptitude band) =>
        Assert.Equal(band, TraineeScreens.BandOf(cap));

    [Fact]
    public void TheAbilityRowsCarryTheWordForTheirOwnCeiling()
    {
        var rows = TraineeScreens.Abilities(Overview() with
        {
            Caps = new(100, 92, 84, 76), Base = new(10, 10, 10, 10), Initial = new(10, 10, 10, 10)
        });

        Assert.Equal([TraineeAptitude.Outstanding, TraineeAptitude.Notable, TraineeAptitude.Promising, TraineeAptitude.Ordinary],
            rows.Select(r => r.Band));
        Assert.Equal([100, 92, 84, 76], rows.Select(r => r.Cap));
    }

    // 词必须真能从文本目录取到，否则界面会印出键名；四个档位一次全查。
    [Fact]
    public void EveryBandHasItsOwnWord()
    {
        var catalog = TraineeTexts.Merge(Texts);
        var words = Enum.GetValues<TraineeAptitude>()
            .Select(band => catalog.Resolve(TraineeTextKeys.Aptitude(band))).ToArray();

        Assert.Equal(["普通", "有望", "卓著", "杰出"], words);
    }

    // ---------- 17-03 培养主界面 ----------

    [Fact]
    public void TheMainScreenShowsCountdownPolicyMentorAndTheRecordedHistory()
    {
        var screen = TraineeScreens.MainScreen(Overview() with { Countdown = 4, History = [11, 0, 14] },
            MentorId, "officer.mentor");

        Assert.Equal(4, screen.Remaining);
        Assert.True(screen.Halfway);
        Assert.Equal(MentorId, screen.MentorId);
        Assert.Equal("officer.mentor", screen.MentorNameKey);
        Assert.Equal("trainee.policy.0", screen.PolicyKey);
        Assert.Equal(4, screen.Abilities.Length);
    }

    // 空槽不进界面：把它印出来等于把「后面还有几次剧透」写在玩家脸上。
    [Fact]
    public void EmptyHistorySlotsAreNotPrinted()
    {
        var screen = TraineeScreens.MainScreen(Overview() with { History = [11, 0, 14] }, MentorId, null);

        Assert.Equal(2, screen.History.Length);
        Assert.All(screen.History, row => Assert.True(row.Filled));
        Assert.Equal([0, 2], screen.History.Select(h => h.Slot));
        Assert.Equal("trainee.event.11.title", screen.History[0].LabelKey);
        Assert.Equal("trainee.event.14.title", screen.History[1].LabelKey);
    }

    // 17-05 三个记录旗标要真的到页面上：状态行不是装饰，玩家靠它区分「还剩 9 旬」和「还剩 9 旬但人暂离」。
    [Fact]
    public void TheMainScreenCarriesAwayExtendedAndInjuryFlags()
    {
        var screen = TraineeScreens.MainScreen(
            Overview() with { IsPaused = true, IsExtended = true, Injury = 3, Countdown = 4 }, MentorId, null);

        Assert.True(screen.IsAway);
        Assert.True(screen.IsExtended);
        Assert.Equal(3, screen.Injury);
        // The bar needs the denominator, and it is the record's own starting budget rather than a literal 9 in the view.
        Assert.Equal(9, screen.Total);
        Assert.Equal(4, screen.Remaining);
    }

    // ---------- 17-04 事件弹窗 ----------

    // 选项必须来自已抽定并落库的菜单，不是重新算一遍 Eligible：两者若不一致，玩家点了会被拒。
    [Fact]
    public void TheTeachingDialogOffersExactlyTheStoredMenu()
    {
        var dialog = TraineeScreens.TeachingDialog(Overview() with { PendingMenu = [0, 4, 15] });

        Assert.True(dialog.ShowsButtons);
        Assert.Equal(25, dialog.EventId);
        Assert.Equal("trainee.event.25.title", dialog.TitleKey);
        Assert.Equal([0, 4, 15], dialog.Choices.Select(c => c.Project));
        Assert.Equal("trainee.project.0", dialog.Choices[0].LabelKey);
        Assert.Equal("trainee.project.0.hint", dialog.Choices[0].HintKey);
        Assert.Equal("trainee.project.15.hint", dialog.Choices[2].HintKey);
        Assert.False(dialog.Choices[0].IsActing);
        Assert.True(dialog.Choices[2].IsActing);
    }

    // 没有菜单时不显示按钮：原版「可能无界面」在这里就是「没有可答的东西」。
    [Fact]
    public void WithoutAMenuThereAreNoButtons()
    {
        var dialog = TraineeScreens.TeachingDialog(Overview());

        Assert.False(dialog.ShowsButtons);
        Assert.Empty(dialog.Choices);
    }

    // ---------- 17-05 出师报告 ----------

    [Fact]
    public void TheGraduationReportComparesEveryAbilityBeforeAndAfter()
    {
        var graduated = Graduated(new(50, 50, 50, 50), new(72, 60, 55, 63), history: [11, 12, 0]);
        var report = TraineeScreens.GraduationReport(graduated,
            Person([0, 3, 7]), "created.1500.name", "portrait-786", "city.player");

        Assert.Equal(OfficerId, report.OfficerId);
        Assert.Equal(TraineeTextKeys.ReportScreen, report.TitleKey);
        Assert.Equal(4, report.Changes.Length);
        Assert.Equal([50, 50, 50, 50], report.Changes.Select(c => c.Before));
        Assert.Equal([72, 60, 55, 63], report.Changes.Select(c => c.After));
        Assert.Equal([22, 10, 5, 13], report.Changes.Select(c => c.Gain));
        // 合计与成长量都不上报告卡：前者玩家无法核对，后者是调试信息。
    }

    // 学会的兵法读的是转换后那个人，按类别分组——武将详情的兵法页就是这个读法。
    [Fact]
    public void TheReportListsTheTacticsTheOfficerKeptGroupedByCategory()
    {
        var categories = new Dictionary<int, int> { [0] = 0, [3] = 1, [7] = 4, [12] = 6 };
        var report = TraineeScreens.GraduationReport(Graduated(new(50, 50, 50, 50), new(60, 60, 60, 60), [0, 0, 0]),
            Person([0, 3, 7, 12]) with { MasteredCategories = [0, 4] },
            "created.1500.name", "portrait-786", "city.player", categories);

        Assert.Equal<int>([0, 4], report.MasteredCategoryIds);
        Assert.Equal<int>([0, 1, 4, 6], report.TacticGroups.Select(g => g.Category));
        Assert.Equal<int>([0], report.TacticGroups[0].TacticIds);
        Assert.Equal<int>([12], report.TacticGroups[3].TacticIds);
        Assert.Equal(10, report.Changes[0].Gain);
    }

    // 预览时还没有转换后的武将，但培养记录里的兵法与精通类别足以拼出同一张卡。
    [Fact]
    public void ThePreviewUsesTheLiveCandidateTacticsWhenNoOfficerExistsYet()
    {
        var categories = new Dictionary<int, int> { [0] = 0, [3] = 2 };
        var report = TraineeScreens.GraduationReport(
            Graduated(new(50, 50, 50, 50), new(52, 52, 52, 52), [0, 0, 0]), null,
            "created.1500.name", "portrait-786", "city.player",
            categories, [0, 2], [3, 0]);

        Assert.Equal<int>([0, 2], report.MasteredCategoryIds);
        Assert.Equal<int>([0, 2], report.TacticGroups.Select(g => g.Category));
        Assert.Equal<int>([0], report.TacticGroups[0].TacticIds);
    }

    // 去向、忠诚与事件回顾一起给全，报告页不需要再回查任何东西。
    [Fact]
    public void TheReportCarriesThePlacementLoyaltyAndEventReview()
    {
        var report = TraineeScreens.GraduationReport(Graduated(new(50, 50, 50, 50), new(52, 52, 52, 52), [11, 12, 0]),
            Person([0]), "created.1500.name", "portrait-786", "city.player");

        Assert.Equal(2, report.SettlementId);
        Assert.Equal("city.player", report.SettlementNameKey);
        Assert.Equal("邺", Texts.Resolve(report.SettlementNameKey!));
        Assert.Equal(90, report.Loyalty);
        Assert.Equal(TraineeTextKeys.Loyalty, report.LoyaltyLabelKey);
        Assert.Equal(TraineeTextKeys.Placement, report.PlacementLabelKey);
        Assert.Equal(3, report.History.Length);
        Assert.Equal("trainee.event.11.title", report.History[0].LabelKey);
        Assert.Null(report.History[2].LabelKey);
    }

    // 转换还没落地时报告仍要能出，只是兵法列表为空——不能因为查不到人就抛。
    [Fact]
    public void TheReportSurvivesAMissingConvertedOfficer()
    {
        var report = TraineeScreens.GraduationReport(
            Graduated(new(50, 50, 50, 50), new(52, 52, 52, 52), [0, 0, 0]), null,
            "created.1500.name", "portrait-786", "city.player");

        Assert.Empty(report.TacticGroups);
        Assert.Empty(report.MasteredCategoryIds);
        Assert.Equal(OfficerId, report.OfficerId);
    }

    // ---------- 17-06 势力面板「培养」页签 ----------

    // 页签恒在，空态用专门的一句；隐藏页签等于告诉玩家这个系统不存在（D-14 的反面）。
    [Fact]
    public void TheTabStaysVisibleWithADedicatedEmptyLine()
    {
        var empty = TraineeScreens.PanelTab(null, ForceId);

        Assert.True(empty.Visible);
        Assert.True(empty.IsEmpty);
        Assert.Equal(TraineeTextKeys.TabLabel, empty.LabelKey);
        Assert.Equal(TraineeTextKeys.TabEmpty, empty.EmptyKey);
        Assert.Null(empty.OfficerId);
        Assert.Null(empty.ForceId);
    }

    [Fact]
    public void TheTabPointsAtTheCandidateWhenOneIsTraining()
    {
        var filled = TraineeScreens.PanelTab(Overview(), ForceId);

        Assert.True(filled.Visible);
        Assert.False(filled.IsEmpty);
        Assert.Equal(OfficerId, filled.OfficerId);
        Assert.Equal(ForceId, filled.ForceId);
    }

    // ---------- 17-08 资质档位 ----------

    // 档位取四项上限的均值后按 90/80/70 分档：杰出 / 卓著 / 有望 / 普通。
    [Theory]
    [InlineData(100, 100, 100, 100, TraineeAptitude.Outstanding)]
    [InlineData(90, 90, 90, 90, TraineeAptitude.Outstanding)]
    [InlineData(89, 89, 89, 89, TraineeAptitude.Notable)]
    [InlineData(80, 80, 80, 80, TraineeAptitude.Notable)]
    [InlineData(79, 79, 79, 79, TraineeAptitude.Promising)]
    [InlineData(70, 70, 70, 70, TraineeAptitude.Promising)]
    [InlineData(69, 69, 69, 69, TraineeAptitude.Ordinary)]
    [InlineData(40, 40, 40, 40, TraineeAptitude.Ordinary)]
    public void TheAptitudeBandFollowsTheMeanCeiling(int war, int intelligence, int politics, int leadership,
        TraineeAptitude expected)
    {
        Assert.Equal(expected, TraineeScreens.AptitudeOf(new(war, intelligence, politics, leadership)));
    }

    // 单项拉高整体也会升档：均值 90 的偏科生照样是杰出，均值 70 的也是有望。
    [Fact]
    public void OneHighCeilingCanLiftTheWholeGrade()
    {
        Assert.Equal(TraineeAptitude.Outstanding, TraineeScreens.AptitudeOf(new(100, 100, 100, 60)));
        Assert.Equal(TraineeAptitude.Promising, TraineeScreens.AptitudeOf(new(100, 80, 60, 40)));
        // 只有一项高、其余太低时仍然是普通：均值才 55。
        Assert.Equal(TraineeAptitude.Ordinary, TraineeScreens.AptitudeOf(new(100, 40, 40, 40)));
    }

    // 档位单调：四项一起抬不可能掉档。
    [Fact]
    public void RaisingEveryCeilingNeverLowersTheGrade()
    {
        var previous = -1;
        for (int cap = 45; cap <= 100; cap += 5)
        {
            int grade = (int)TraineeScreens.AptitudeOf(new(cap, cap, cap, cap));
            Assert.True(grade >= previous, $"上限 {cap} 时档位从 {previous} 掉到 {grade}");
            previous = grade;
        }
    }

    // 档位的文本键随档位走，四档各一个。
    [Fact]
    public void EachGradeHasItsOwnLabelKey()
    {
        var keys = Enum.GetValues<TraineeAptitude>().Select(TraineeTextKeys.Aptitude).ToArray();

        Assert.Equal(4, keys.Distinct().Count());
        Assert.Equal("trainee.aptitude.3", TraineeTextKeys.Aptitude(TraineeAptitude.Outstanding));
    }

    // ---------- ⑤ 教学演练（成功才有） ----------

    // 演练页要拿首项兵法配原版插图：类别决定 detail-tactic-{类别}，师徒同修的兵法则要能逐项报名字。
    [Fact]
    public void ASuccessfulLessonNamesTheDemonstratedTacticAndTheMentorsExtra()
    {
        IReadOnlyList<DomainEvent> events =
        [
            new TraineeTacticLearnedEvent(new(190, 1, 21), ForceId, OfficerId, 3, new(50, 50, 50, 50), 10, true),
            new TraineeTacticLearnedEvent(new(190, 1, 21), ForceId, OfficerId, 6, new(50, 50, 50, 50), 10, false)
        ];
        var outcome = new TraineeTeachingOutcome(true, 7, [3], events);

        var drill = TraineeScreens.TeachingDrill(outcome, OfficerId, "portrait/786",
            new Dictionary<int, int> { [3] = 4 });

        Assert.NotNull(drill);
        Assert.Equal(3, drill.TacticId);
        Assert.Equal(TraineeTextKeys.Tactic(3), drill.TacticNameKey);
        Assert.Equal(4, drill.Category);
        Assert.Equal("portrait/786", drill.PortraitKey);
        Assert.Equal<int>([3], drill.MentorTacticIds);
    }

    // 失败与伪造的项目都不许出演练页——动画是「学会了」的奖励，不能让玩家为一次失败庆祝。
    [Fact]
    public void AFailedOrRejectedLessonHasNoDrill()
    {
        var categories = new Dictionary<int, int>();
        Assert.Null(TraineeScreens.TeachingDrill(new(true, 7, [], []), OfficerId, null, categories));
        Assert.Null(TraineeScreens.TeachingDrill(new(false, 7, [3], []), OfficerId, null, categories));
    }

    // ---------- 工具 ----------

    // 一个固定的候选人卡片：Base 与 Initial 不同，用来证明进度条读的是「起点」而不是「现值」。
    private static TraineeOverview Overview() => new(ForceId, OfficerId, "created.1500.name", "portrait-786",
        TraineeStage.Training, 9, 0, 1, new(55, 60, 45, 50), new(50, 50, 50, 50), new(90, 90, 90, 90),
        BirthYear: 170, Injury: 0, IsPaused: false, IsExtended: false, MentorId: MentorId,
        MentorNameKey: "officer.mentor", PendingMenu: [], LearnedTactics: [0, 3], MasteredCategories: [],
        History: [0, 0, 0]);

    private static TraineeGraduatedEvent Graduated(OfficerAbilities initial, OfficerAbilities final,
        int[] history) => new(new(190, 1, 21), ForceId, OfficerId, 2, 90,
        new TraineeGraduationSummary(0, initial, Sum(initial), final,
            MasteredCategories: 1, Tactics: 3, [.. history]));

    private static OfficerState Person(int[] tactics) => new(OfficerId, ForceId, 2, new(50, 50, 50, 50), false)
    {
        LearnedTactics = [.. tactics]
    };

    private static int Sum(OfficerAbilities abilities) =>
        abilities.War + abilities.Intelligence + abilities.Politics + abilities.Leadership;
}
