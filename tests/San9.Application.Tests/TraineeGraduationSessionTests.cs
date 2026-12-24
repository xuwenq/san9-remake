using San9.Application.Persistence;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-14 出师入仕（会话侧）：身份注入、纪事、列传摘要、名录时机，以及「旬尾标记 → 会话转换」的整链。
/// 对应 local/design/trainee-test-cases.md §17 的 14-07..14-09、14-11。
/// </summary>
public sealed class TraineeGraduationSessionTests
{
    private const int ForceId = 12;
    private const int RulerId = 1000;
    private const int OfficerId = 1500;

    [Fact]
    public void ReloadingTheCandidateDoesNotProduceEmptyCourtesyText()
    {
        var session = Started(countdown: 3);
        var definitions = session.Definitions with
        {
            Officers = [.. session.Definitions.Officers.Select(p => p with { CourtesyName = "", Biography = " " })]
        };
        var text = definitions.AddText(new(San9.Content.Text.TextCatalog.CurrentSchemaVersion, []));

        text.Validate();
        Assert.Equal("赵四", text.Resolve("created.1500.name"));
        Assert.False(text.Entries.ContainsKey("officer-courtesy.1500"));
    }

    [Fact]
    public void TheNextXunResolvesEachSelectableTrainingEventOnlyOnce()
    {
        for (int id = 1; id <= 27; id++)
        {
            var session = Started(countdown: 5);
            Assert.True(session.SetTrainingEventDebug(child: false, OfficerId, id));
            var result = session.AdvanceXun();
            Assert.Contains(result.Events, e => e is TraineeEventResolvedEvent resolved && resolved.EventId == id);
            Assert.Null(session.Snapshot.Simulation.TraineeTrainingDebug);
        }
    }

    // 14-11 培养中不进名录：定义早就在，但世界里没有这个人。
    [Fact]
    public void TheCandidateIsDefinedButNotInTheRosterWhileStillTraining()
    {
        var session = Started(countdown: 3);

        Assert.Contains(session.Definitions.Officers, p => p.Id == OfficerId);
        Assert.DoesNotContain(session.View.World.Officers, o => o.Id == OfficerId);
        Assert.Single(session.Trainees);
    }

    // 14-07/14-10 整链：C=1 的一旬把记录推到完成、转换入仕并释放名额。
    [Fact]
    public void TheXunThatReachesZeroGraduatesTheTraineeAndReleasesTheSlot()
    {
        var session = Started(countdown: 1);
        var result = session.AdvanceXun();

        Assert.Empty(session.Trainees);
        var graduated = Assert.Single(result.Events.OfType<TraineeGraduatedEvent>());
        Assert.Equal(OfficerId, graduated.OfficerId);
        Assert.Equal(2, graduated.SettlementId);

        var officer = Assert.Single(session.View.World.Officers, o => o.Id == OfficerId);
        Assert.True(officer.IsServing);
        Assert.Equal(ForceId, officer.OwnerId);
        Assert.Equal(2, officer.SettlementId);
        Assert.Equal("赵", officer.Surname);
    }

    // 14-06/14-07 身份一致：姓名与头像仍是同一个人，只是列传多了成材摘要。
    [Fact]
    public void TheIdentityStaysAndOnlyTheBiographyIsRewritten()
    {
        var session = Started(countdown: 1);
        session.AdvanceXun();

        var person = Assert.Single(session.Definitions.Officers, p => p.Id == OfficerId);
        Assert.Equal("赵", person.Surname);
        Assert.Equal("四", person.GivenName);
        Assert.Equal("portrait/786", person.PortraitKey);
        Assert.NotEqual("由兵士拔擢。", person.Biography);
    }

    // 14-09 列传摘要：方针、四维合计的变化、精通与兵法数、事件史。
    [Fact]
    public void TheBiographyDescribesTheTrainingWithoutStatTotals()
    {
        var session = Started(countdown: 1);
        session.AdvanceXun();

        string biography = Assert.Single(session.Definitions.Officers, p => p.Id == OfficerId).Biography ?? "";
        Assert.Contains("自军中拔擢", biography);
        Assert.Contains("随师兼习文武", biography);
        Assert.DoesNotMatch("[0-9]", biography);
        Assert.DoesNotContain("合计", biography);
    }

    // 14-08 纪事：出仕写进本势力纪事，人物与地点两个槽位都有值。
    [Fact]
    public void ThePromotionEntersTheForceChronicle()
    {
        var session = Started(countdown: 1);
        session.AdvanceXun();

        var fact = Assert.Single(session.History, f => f.Role == "soldier-promoted");
        Assert.Equal(ForceId, fact.ForceId);
        Assert.Equal(OfficerId, fact.Values["actor"].Entity!.Id);
        Assert.Equal(2, fact.Values["place"].Entity!.Id);
    }

    // 17-06 ⑤ 出师报告：记录已经消失、人已入仕，报告仍要认得他是谁、被派到哪里。
    [Fact]
    public void TheGraduationReportStillNamesTheOfficerAndHisPosting()
    {
        var session = Started(countdown: 1);
        var graduated = Assert.Single(session.AdvanceXun().Events.OfType<TraineeGraduatedEvent>());

        var report = session.TraineeGraduation(graduated);

        Assert.NotNull(report);
        Assert.Equal(OfficerId, report.OfficerId);
        Assert.Equal("created.1500.name", report.NameKey);
        Assert.Equal("portrait/786", report.PortraitKey);
        Assert.Equal(2, report.SettlementId);
        Assert.Equal("city.player", report.SettlementNameKey);
        Assert.Equal(graduated.Loyalty, report.Loyalty);
        // The four growth rows come from the event's own summary, not from whatever the officer looks like now.
        Assert.Equal(4, report.Changes.Length);
    }

    // 14-12 幂等：出师后的同一旬边界重入不会再生成第二个人。
    [Fact]
    public void ReenteringTheXunAfterGraduationDoesNotCreateASecondOfficer()
    {
        var session = Started(countdown: 1);
        session.AdvanceXun();
        var again = session.RunTraineeXun();

        Assert.Empty(again.OfType<TraineeGraduatedEvent>());
        Assert.Single(session.View.World.Officers, o => o.Id == OfficerId);
        Assert.Empty(session.Trainees);
    }

    // 名额释放后可再次触发：记录集合为空是「能再培养下一个」的结构前提。
    [Fact]
    public void TheFreedSlotLeavesTheForceEligibleAgain()
    {
        var session = Started(countdown: 1);
        session.AdvanceXun();

        Assert.Empty(session.Trainees);
        session.AddTrainee(Candidate(next: true));
        Assert.Single(session.Trainees);
    }

    // ---------- 存档契约：出师人数 ----------

    // 出师人数（激活公式的 G）要活过存档，否则读档后激活率被悄悄抬高。
    [Fact]
    public void TheGraduateRegisterSurvivesSaveRoundTrip()
    {
        var source = Scenario(day: 21);
        var session = Started(source, countdown: 1);
        session.AdvanceXun();

        var encoded = SaveService.Encode(session);
        var restored = SaveService.Decode(encoded, source);

        Assert.Contains(OfficerId, restored.Snapshot.Simulation.PromotedOfficers);
        Assert.Equal(System.Text.Encoding.UTF8.GetString(SaveService.Encode(restored)),
            System.Text.Encoding.UTF8.GetString(encoded));
    }

    // 旧档没有这个字段，必须读成空集合：这条是「不标 JsonRequired」的可执行依据。
    [Fact]
    public void SavesWithoutTheGraduateRegisterLoadAsEmpty()
    {
        var session = Started(Scenario(day: 21), countdown: 3);
        var node = System.Text.Json.Nodes.JsonNode
            .Parse(CanonicalJson.Text(session.Snapshot.Simulation))!.AsObject();

        Assert.True(node.Remove("promotedOfficers"), "存档里本应有 promotedOfficers 字段，测试前提已失效");

        var legacy = System.Text.Json.JsonSerializer.Deserialize<SimulationState>(node.ToJsonString(),
            CanonicalJson.Options)!;
        Assert.NotNull(legacy.PromotedOfficers);
        Assert.Empty(legacy.PromotedOfficers);
    }

    // ---------- 工具 ----------

    /// <summary>一个已配好候选身份的会话：记录在培养中，定义（姓名/头像）已注册。</summary>
    [Fact]
    public void OrphanedCompletedCandidateRecoversOnceOnRestore()
    {
        var source = Scenario(day: 21);
        var game = GameSession.Start(source, 7);
        const int id = OfficerIdentityRanges.Trainee;
        game.AddTrainee(Candidate() with { OfficerId = id, Stage = TraineeStage.Completed, Countdown = 0, MentorId = RulerId });
        var restored = GameSession.Restore(source, game.Capture());
        Assert.Empty(restored.Trainees);
        var person = Assert.Single(restored.Definitions.Officers, p => p.Id == id);
        Assert.False(string.IsNullOrWhiteSpace(person.Name));
        Assert.NotNull(person.PortraitKey);
        var again = SaveService.Decode(SaveService.Encode(restored), source);
        Assert.Single(again.Snapshot.Officers, p => p.Id == id);
        Assert.Equal(person.Name, again.Definitions.Officers.Single(p => p.Id == id).Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    public void MissingMentorCannotBlockGraduation(int? mentor)
    {
        var game = Started(1);
        game.ReplaceTrainee(game.Trainees.Single() with { MentorId = mentor });
        Assert.Single(game.AdvanceXun().Events.OfType<TraineeGraduatedEvent>());
        Assert.Empty(game.Trainees);
    }

    [Fact]
    public void PromotionProfilePreservesElapsedXunsAndSurvivesReload()
    {
        var source = Scenario(day: 21);
        var game = Started(source, 7);
        var op = new TraineeProfileOperation(OfficerId, "夏侯", "清", 15);
        Assert.Equal(SessionDisposition.Rejected, game.Apply(game.Request(op with { Duration = 2 })).Disposition);
        Assert.Equal(SessionDisposition.Accepted, game.Apply(game.Request(op)).Disposition);
        var restored = SaveService.Decode(SaveService.Encode(game), source);
        Assert.Equal("夏侯清", restored.Definitions.Officers.Single(p => p.Id == OfficerId).Name);
        Assert.Equal(13, restored.Trainees.Single().Countdown);
    }

    [Fact]
    public void PromotionProfileCanChangeNameAndAnyCandidatePortraitWithoutChangingGender()
    {
        var source = Scenario(day: 21);
        var game = Started(source, 7);
        // 池外编号仍被拒绝；786..835 的 50 张候选立绘全部可选。
        Assert.Equal(SessionDisposition.Rejected,
            game.Apply(game.Request(new TraineeProfileOperation(OfficerId, "赵", "四", 9, 700))).Disposition);
        Assert.Equal(SessionDisposition.Rejected,
            game.Apply(game.Request(new TraineeProfileOperation(OfficerId, "赵", "四", 9, 836))).Disposition);

        // 男性候选选择女性立绘（821）后，只更换立绘，不改变候选性别。
        var femalePick = game.Apply(game.Request(new TraineeProfileOperation(OfficerId, "赵", "四", 9, 821)));
        Assert.Equal(SessionDisposition.Accepted, femalePick.Disposition);
        Assert.False(game.Trainees.Single().IsFemale);
        Assert.False(game.Definitions.Officers.Single(p => p.Id == OfficerId).IsFemale);
        Assert.Equal("portrait/821", game.Definitions.Officers.Single(p => p.Id == OfficerId).PortraitKey);

        // 再改回男性立绘（800）并改名与培养期，读档后保持一致。
        var result = game.Apply(game.Request(new TraineeProfileOperation(OfficerId, "夏侯", "清", 15, 800)));

        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        var restored = SaveService.Decode(SaveService.Encode(game), source);
        var person = restored.Definitions.Officers.Single(p => p.Id == OfficerId);
        Assert.Equal("夏侯清", person.Name);
        Assert.Equal("portrait/800", person.PortraitKey);
        Assert.False(person.IsFemale);
        Assert.False(restored.Trainees.Single().IsFemale);
        Assert.Equal(13, restored.Trainees.Single().Countdown);
    }

    [Fact]
    public void LegacySaveWithoutPeriodsStillRestoresTraining()
    {
        var source = Scenario(day: 21);
        var document = System.Text.Json.Nodes.JsonNode.Parse(SaveService.Encode(Started(source, 7)))!;
        var simulation = document["session"]!["world"]!["simulation"]!.AsObject();
        foreach (string field in new[] { "customPeriods", "maxConcurrentPregnancies", "childrenPerSpouse" }) simulation.Remove(field);
        simulation["trainees"]![0]!.AsObject().Remove("trainingDuration");
        var restored = SaveService.Decode(System.Text.Encoding.UTF8.GetBytes(document.ToJsonString()), source);
        Assert.Equal(9, Assert.Single(restored.Trainees).TrainingDuration);
        Assert.Equal(3, restored.Snapshot.Simulation.MaxConcurrentPregnancies);
        Assert.Equal(2, restored.Snapshot.Simulation.ChildrenPerSpouse);
    }

    private static GameSession Started(int countdown) => Started(Scenario(day: 21), countdown);

    private static GameSession Started(ScenarioInitialState source, int countdown)
    {
        var session = GameSession.Start(source, 7);
        session.AppendDefinition(TraineeOfficerDefaults.Person(OfficerId));
        session.AddTrainee(Candidate() with
        {
            Stage = TraineeStage.Training, MentorId = RulerId, Countdown = countdown, Policy = 0,
            // 史位填满 = 特殊层整体不抽，本旬不会出现暂停，倒计时才必然走到 0 并完成。
            History = [11, 12, 13]
        });
        return session;
    }

    private static TraineeRecord Candidate(bool next = false) => new(next ? OfficerId + 1 : OfficerId, ForceId)
    {
        DiscovererId = RulerId, TriggerOfficerId = RulerId, TriggerCode = 1,
        Base = new(50, 50, 50, 50), InitialSum = 200, Caps = new(80, 80, 80, 80), History = [0, 0, 0],
        BirthYear = 170, LifespanTier = 4, Affinity = 75, Righteousness = 5, Ambition = 5,
        Personality = 1, Proficiencies = [0, 0, 0, 0, 0, 0, 0, 0, 0],
        MasteredCategories = [], LearnedTactics = System.Collections.Immutable.ImmutableSortedSet<int>.Empty
    };

    /// <summary>Minimal scenario: one player city/ruler at force 12, starting at 190/1/<paramref name="day"/>.</summary>
    private static ScenarioInitialState Scenario(int day)
    {
        var force = new ForceInitialState(ForceId, "force.player", 5, 100) { LeaderId = RulerId };
        var settlement = new SettlementInitialState(2, "city.player", ForceId, 0, 0, 10000, 100, 100, 50, [])
        {
            Kind = SettlementKind.City, CorpsId = 70
        };
        var officer = new OfficerInitialState("officer.ruler", new(RulerId, ForceId, 2, new(50, 50, 50, 50), false)
        {
            Status = OfficerStatus.Ruler, BloodlineId = 9000, Surname = "李"
        });
        return new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "trainee-graduation", 190, 1, day,
            ForceId, [force], [settlement], new Dictionary<int, string> { [2] = "city.player" },
            new Dictionary<int, int> { [2] = 2 })
        {
            ForceEmergenceEnabled = false, ForceConsolidationEnabled = false, CityIndependenceEnabled = false,
            OfficeRequestsEnabled = false, NaturalDeathsEnabled = true, FreeOfficerMigrationEnabled = false,
            Officers = [officer],
            Information = new([new(4, "rank.none", 10000, 0, 0, 0) { IsUnranked = true }], [], [],
                [new CorpsState(70, ForceId, RulerId, new(10000, 100000)) { IsRoot = true }], [])
        };
    }
}
