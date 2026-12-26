using System.Collections.Immutable;
using System.Text.Json;
using San9.Application.Persistence;
using San9.Application.Personnel;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-02b 触发接线：四类领域事件 → 候选。对应 local/design/trainee-test-cases.md §5.1。
/// 触发判定抽成纯函数，身份与记录的落盘走会话，所以这里用真实会话 + 合成事件覆盖全部 10 条。
/// </summary>
public sealed class TraineeTriggerTests
{
    private const int PlayerForce = 12;
    private const int RulerId = 1000;
    private const int EnemyForce = 13;
    private const int EnemyRulerId = 1001;

    // 02-01 码 1 部队移除：胜方为玩家势力，发现者取胜方对象负责人。
    [Fact]
    public void UnitDefeatCreatesOneCandidateForTheWinningPlayerForce()
    {
        var session = NewSession();
        var facts = new DomainEvent[]
        {
            new UnitDefeatedEvent(session.Snapshot.Clock, Context(99, EnemyForce, EnemyRulerId),
                Context(5, PlayerForce, RulerId), UnitTerminationReason.Defeated)
        };

        TraineeTriggers.Process(session, facts);

        var record = Assert.Single(session.Trainees);
        Assert.Equal(1, record.TriggerCode);
        Assert.Equal(PlayerForce, record.ForceId);
        Assert.Equal(RulerId, record.DiscovererId);
        Assert.Equal(RulerId, record.TriggerOfficerId);
        Assert.Equal(TraineeStage.WaitingForActivation, record.Stage);
    }

    // 02-02 码 2 城市占领：普通设施与已摧毁城市不走这条分支。
    [Fact]
    public void CityCaptureCreatesCodeTwoCandidateOnlyWhenTheCitySurvives()
    {
        var session = NewSession();
        var captured = new SettlementCapturedEvent(session.Snapshot.Clock, 30, EnemyForce, new(5, false), false)
        {
            Source = Context(5, PlayerForce, RulerId), Attacker = Context(5, PlayerForce, RulerId),
            Result = session.Snapshot.Settlements.First()
        };
        var razed = captured with { Destroyed = true };

        TraineeTriggers.Process(session, [razed]);
        Assert.Empty(session.Trainees);

        TraineeTriggers.Process(session, [captured]);
        Assert.Equal(2, Assert.Single(session.Trainees).TriggerCode);
    }

    // 02-03 码 3 捕获：捕获方势力有效才进入创建。
    [Fact]
    public void OfficerCaptureCreatesCodeThreeCandidateForTheCaptor()
    {
        var session = NewSession();
        var facts = new DomainEvent[]
        {
            new OfficerCapturedEvent(session.Snapshot.Clock, 900, PlayerForce, 2, null)
        };

        TraineeTriggers.Process(session, facts);

        Assert.Equal(3, Assert.Single(session.Trainees).TriggerCode);
    }

    // 02-04 码 4..15：武系兵法 0..11 加倍判定成功，码 = 编号 + 4。
    [Fact]
    public void DoubledMartialTacticsCoverAllTwelveTriggerCodes()
    {
        for (int tactic = TraineeTriggers.FirstTacticTriggerId; tactic <= TraineeTriggers.LastTacticTriggerId; tactic++)
        {
            var session = NewSession(tieredTactics: true);
            TraineeTriggers.Process(session, [Tactic(session, tactic, doubled: true)]);

            var record = Assert.Single(session.Trainees);
            Assert.Equal(tactic + 4, record.TriggerCode);
            int level = record.Base.Leadership + record.Base.Intelligence;
            Assert.DoesNotContain(record.LearnedTactics, id => id % 3 == 2);
            Assert.True(TraineeGeneration.ForcedTactics(tactic + 4, level).Where(id => id % 3 != 2)
                .All(id => record.LearnedTactics.Contains(id)), $"码 {tactic + 4} 的初始兵法未全部写入");
        }
    }

    // 02-05 普通兵法（未加倍）不触发。
    [Fact]
    public void OrdinaryTacticActivationDoesNotCreateACandidate()
    {
        var session = NewSession();

        TraineeTriggers.Process(session, [Tactic(session, 0, doubled: false)]);

        Assert.Empty(session.Trainees);
    }

    // 02-06 AI 势力完成同样动作不触发（玩家门）。
    [Fact]
    public void AiForceActionsNeverCreateCandidates()
    {
        var session = NewSession(forceCount: 2);
        var facts = new DomainEvent[]
        {
            new UnitDefeatedEvent(session.Snapshot.Clock, Context(99, PlayerForce, RulerId),
                Context(6, EnemyForce, EnemyRulerId), UnitTerminationReason.Defeated),
            new OfficerCapturedEvent(session.Snapshot.Clock, 900, EnemyForce, 3, null),
            Tactic(session, 0, doubled: true, forceId: EnemyForce, officerId: EnemyRulerId)
        };

        TraineeTriggers.Process(session, facts);

        Assert.Empty(session.Trainees);
    }

    // 02-07 已有候选（等待中）：不新增第二条，整条重掷替换， OfficerId 保持不变。
    [Fact]
    public void WaitingCandidateIsRerolledInPlaceInsteadOfAddingASecondRecord()
    {
        var session = NewSession();
        TraineeTriggers.Process(session, [Tactic(session, 0, doubled: true)]);
        var original = Assert.Single(session.Trainees);
        string before = CanonicalJson.Text(original);
        Assert.Single(session.Definitions.Officers);

        TraineeTriggers.Process(session, [Tactic(session, 3, doubled: true)]);

        var after = Assert.Single(session.Trainees);
        Assert.Equal(original.OfficerId, after.OfficerId);
        Assert.Equal(7, after.TriggerCode);
        Assert.NotEqual(before, CanonicalJson.Text(after));
        Assert.Single(session.Definitions.Officers);
    }

    // 02-08 培养中不重建：记录逐字段不变。
    [Fact]
    public void TrainingCandidateIsNeverRebuilt()
    {
        var session = NewSession();
        var training = Candidate() with { Stage = TraineeStage.Training, MentorId = RulerId, Countdown = 4 };
        session.AddTrainee(training);
        string before = CanonicalJson.Text(training);

        TraineeTriggers.Process(session, [Tactic(session, 0, doubled: true)]);

        Assert.Equal(before, CanonicalJson.Text(Assert.Single(session.Trainees)));
        Assert.Empty(session.Definitions.Officers);
    }

    // 02-09 完成后不重建：记录进入转换流程，触发不得覆盖。
    [Fact]
    public void CompletedCandidateIsNeverRebuilt()
    {
        var session = NewSession();
        var completed = Candidate() with { Stage = TraineeStage.Completed, Countdown = 0 };
        session.AddTrainee(completed);
        string before = CanonicalJson.Text(completed);

        TraineeTriggers.Process(session, [Unit(session)]);

        Assert.Equal(before, CanonicalJson.Text(Assert.Single(session.Trainees)));
    }

    // 02-10 设施建成不触发（D-08 定案）。
    [Fact]
    public void FacilityCompletionDoesNotCreateACandidate()
    {
        var session = NewSession();
        var fact = new FacilityConstructionChangedEvent(session.Snapshot.Clock, 2, 5, "completed", 100, null)
        {
            Result = session.Snapshot.Settlements.First()
        };

        TraineeTriggers.Process(session, [fact]);

        Assert.Empty(session.Trainees);
    }

    // 宿主接线（补丁 028）：调试面板的「生成候选」走的是与事件触发同一道门，所以它消费的是同一条随机流。
    [Fact]
    public void TheHostSeamCreatesOneCodeOneCandidateAndMovesTheForcesStream()
    {
        var session = NewSession();
        ulong before = session.TraineeRandomState(PlayerForce);

        Assert.True(session.TryCreateTraineeCandidate(PlayerForce));

        var candidate = Assert.Single(session.Trainees);
        Assert.Equal(1, candidate.TriggerCode);
        Assert.Equal(PlayerForce, candidate.ForceId);
        Assert.Equal(RulerId, candidate.DiscovererId);
        Assert.Equal(TraineeStage.WaitingForActivation, candidate.Stage);
        Assert.NotEqual(before, session.TraineeRandomState(PlayerForce));
    }

    // 反证：姓名池没注入时同一个入口必须无功而返——否则「能生成」只是碰巧，实机仍会一片空白。
    [Fact]
    public void TheHostSeamStaysInertWithoutANamePool()
    {
        var session = NewSession(withNames: false);

        Assert.False(session.TryCreateTraineeCandidate(PlayerForce));
        Assert.Empty(session.Trainees);
    }

    // 反证：非玩家势力不能借这条调试入口绕门——它与 Trainee(forceId) 共用同一道玩家门。
    [Fact]
    public void TheHostSeamRefusesAForceWithoutAPlayerSeat()
    {
        var session = NewSession(forceCount: 2);

        Assert.Throws<InvalidOperationException>(() => session.TryCreateTraineeCandidate(EnemyForce));
        Assert.Empty(session.Trainees);
    }

    // 培养中的记录不重建：入口返回 true，记录一字未改，随机流也不再前进。
    [Fact]
    public void TheHostSeamLeavesATrainingCandidateUntouched()
    {
        var session = NewSession();
        var training = Candidate() with { Stage = TraineeStage.Training, MentorId = RulerId, Countdown = 7 };
        session.AddTrainee(training);
        string before = CanonicalJson.Text(training);
        ulong stream = session.TraineeRandomState(PlayerForce);

        Assert.True(session.TryCreateTraineeCandidate(PlayerForce));

        Assert.Equal(before, CanonicalJson.Text(Assert.Single(session.Trainees)));
        Assert.Equal(stream, session.TraineeRandomState(PlayerForce));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(100, true)]
    public void TraineeFemalePercentControlsGeneratedGenderAndPortraitHalf(int percent, bool expectedFemale)
    {
        var session = NewSession();
        session.ConfigureCompanion(CompanionSettings.Default with { TraineeFemalePercent = percent });
        for (int i = 0; i < 3; i++)
        {
            Assert.True(session.TryCreateTraineeCandidate(PlayerForce));
            var record = Assert.Single(session.Trainees);
            Assert.Equal(expectedFemale, record.IsFemale);
            var person = session.Definitions.Officers.Single(p => p.Id == record.OfficerId);
            Assert.Equal(expectedFemale, person.IsFemale);
            int portraitId = TraineePortraitId(person.PortraitKey);
            Assert.InRange(portraitId, expectedFemale ? 821 : 786, expectedFemale ? 835 : 820);
            session.RemoveTrainee(record.OfficerId);
        }
    }

    [Theory]
    [InlineData(false, true, 786, 810)]
    [InlineData(false, false, 811, 820)]
    [InlineData(true, true, 821, 835)]
    [InlineData(true, false, 821, 835)]
    public void GeneratedPortraitComesFromTheAbilityHalfAndKeepsGenderHalf(bool female, bool martial, int low, int high)
    {
        var random = new TraineeRandom(12345);
        var used = new HashSet<int>();
        for (int i = 0; i < 40; i++)
        {
            int portrait = TraineeGeneration.FirstCandidatePortrait + TraineeGeneration.PickPortrait(used, random, female, martial);
            Assert.InRange(portrait, low, high);
        }
    }

    [Fact]
    public void PortraitHalfClassificationSplitsTheFiftyCandidatesAndAbilityLeanPicksTheHalf()
    {
        Assert.True(TraineeGeneration.IsMartialPortrait(786));
        Assert.True(TraineeGeneration.IsMartialPortrait(810));
        Assert.False(TraineeGeneration.IsMartialPortrait(811));
        Assert.True(TraineeGeneration.IsStrategistPortrait(811));
        Assert.True(TraineeGeneration.IsStrategistPortrait(835));
        Assert.False(TraineeGeneration.IsStrategistPortrait(810));
        Assert.True(TraineeGeneration.PrefersMartial(new OfficerAbilities(90, 20, 20, 80)));
        Assert.False(TraineeGeneration.PrefersMartial(new OfficerAbilities(20, 90, 80, 20)));
    }

    [Fact]
    public void TraineeCapacityCapsServingGraduatesPlusActiveCandidatesAtFifty()
    {
        Assert.True(TraineeRecords.ReachedLimit(0, 50));
        Assert.False(TraineeRecords.ReachedLimit(0, 49));
        Assert.True(TraineeRecords.ReachedLimit(1, 49));
        Assert.False(TraineeRecords.ReachedLimit(1, 48));

        var session = NewSession();
        var world = session.Capture().World;
        var ruler = world.Officers.First(officer => officer.Id == RulerId);
        var extra = Enumerable.Range(0, 50).Select(i => ruler with { Id = 5000 + i }).ToArray();
        var full = world with
        {
            Officers = world.Officers.Concat(extra).ToArray(),
            Simulation = world.Simulation with { PromotedOfficers = extra.Select(officer => officer.Id).ToImmutableHashSet() }
        };
        Assert.True(TraineeTriggers.AtCapacity(full, PlayerForce));
        var under = full with
        {
            Simulation = full.Simulation with { PromotedOfficers = full.Simulation.PromotedOfficers.Remove(5000) }
        };
        Assert.False(TraineeTriggers.AtCapacity(under, PlayerForce));
        Assert.Equal(49, TraineeTriggers.Count(under, PlayerForce));
    }

    private static int TraineePortraitId(string? key) =>
        key is not null && key.StartsWith("portrait/", StringComparison.Ordinal) && int.TryParse(key["portrait/".Length..], out int id) ? id : -1;

    private static TacticActivatedEvent Tactic(GameSession session, int tacticId, bool doubled,
        int forceId = PlayerForce, int officerId = RulerId) => new(session.Snapshot.Clock, 5, false, 9, false, tacticId,
        [new(officerId, tacticId)], doubled, 10);

    private static UnitDefeatedEvent Unit(GameSession session) => new(session.Snapshot.Clock,
        Context(99, EnemyForce, EnemyRulerId), Context(5, PlayerForce, RulerId), UnitTerminationReason.Defeated);

    private static BattleObjectContext Context(int id, int forceId, int commanderId) =>
        new(id, false, forceId, commanderId, null, null, false);

    private static TraineeRecord Candidate() => new(RulerId + 500, PlayerForce)
    {
        DiscovererId = RulerId, TriggerOfficerId = RulerId, TriggerCode = 1,
        Base = new(50, 50, 50, 50), InitialSum = 200, Caps = new(80, 80, 80, 80), History = [0, 0, 0],
        BirthYear = 170, LifespanTier = 4, Affinity = 75, Righteousness = 5, Ambition = 5,
        Personality = 1, Proficiencies = [0, 0, 0, 0, 0, 0, 0, 0, 0],
        MasteredCategories = [], LearnedTactics = ImmutableSortedSet<int>.Empty
    };

    [Fact]
    public void ManualPromotionCreatesOneIdentityAndCannotReplaceTrainingStudent()
    {
        var game = NewSession();
        var op = new PromoteTraineeOperation(PlayerForce);
        var result = game.Apply(game.Request(op));
        var activated = Assert.Single(result.Events.OfType<TraineeActivatedEvent>());
        var student = Assert.Single(game.Trainees);
        Assert.Equal(TraineeStage.Training, student.Stage);
        Assert.True(student.ManualRecruit);
        Assert.Equal(activated.OfficerId, student.OfficerId);
        Assert.NotNull(game.Trainee(PlayerForce)!.PortraitKey);
        Assert.Equal(SessionDisposition.Rejected, game.Apply(game.Request(op)).Disposition);
        Assert.Equal(student, Assert.Single(game.Trainees));
    }

    [Fact]
    public void ManualPromotionKeepsWaitingIdentity()
    {
        var game = NewSession();
        Assert.True(game.TryCreateTraineeCandidate(PlayerForce));
        var before = game.Trainee(PlayerForce)!;
        var result = game.Apply(game.Request(new PromoteTraineeOperation(PlayerForce)));
        Assert.Equal(SessionDisposition.Accepted, result.Disposition);
        var after = game.Trainee(PlayerForce)!;
        Assert.Equal(before.OfficerId, after.OfficerId);
        Assert.Equal(before.PortraitKey, after.PortraitKey);
        Assert.Equal(TraineeStage.Training, after.Stage);
    }

    // 暂离失踪或被放弃的候选不会再成为武将，但会话定义保留其身份编号以防重用；存档重载必须仍被接受。
    [Fact]
    public void LostTraineeIdentityWithoutWorldOfficerStillReloads()
    {
        ScenarioInitialState? definition = null;
        var session = NewSession(prepared: source => definition = source);
        Assert.True(session.TryCreateTraineeCandidate(PlayerForce));
        var record = Assert.Single(session.Trainees);
        session.RemoveTrainee(record.OfficerId);

        var restored = SaveService.Decode(SaveService.Encode(session), definition!);

        Assert.Empty(restored.Trainees);
        Assert.Contains(record.OfficerId, restored.Definitions.OfficerIds);
        Assert.DoesNotContain(restored.Snapshot.Officers, officer => officer.Id == record.OfficerId);
    }

    private static GameSession NewSession(int forceCount = 1, bool withNames = true, bool tieredTactics = false,
        Action<ScenarioInitialState>? prepared = null)
    {
        var source = Scenario(forceCount);
        int width = source.Settlements.Select(s => s.X + 1).DefaultIfEmpty(1).Max();
        int height = source.Settlements.Select(s => s.Y + 1).DefaultIfEmpty(1).Max();
        var places = source.Settlements.Select(s => new BattlefieldPlace(s.Id, s.Position, new(1, 1))).ToImmutableArray();
        source = source with
        {
            Military = new(width, height, Enumerable.Repeat(0, width * height).ToImmutableArray(),
                [new(0, 1, null)], [], places)
            {
                Tactics = Enumerable.Range(0, 12)
                    .Select(id => new TacticRule(id, id / 3, TacticEffect.Martial, 10, 1, tieredTactics ? id % 3 * 100 : 0, true, false, [])).ToImmutableArray()
            },
            Information = source.Information with
            {
                Tactics = Enumerable.Range(0, 12)
                    .Select(id => new TacticCatalogDefinition(id, $"tactic.{id}")).ToArray()
            }
        };
        prepared?.Invoke(source);
        var session = GameSession.Start(source, 7);
        var entries = new Dictionary<string, string>();
        foreach (var officer in source.Officers)
        {
            int id = officer.State.Id;
            entries[$"officer-surname.{id}"] = officer.State.Surname.Length > 0 ? officer.State.Surname : "李";
            entries[$"officer-given-name.{id}"] = id switch { 1000 => "三", 2000 => "四", 2001 => "五", _ => "六" };
        }
        if (withNames) session.ConfigureTraineeNames(new TextCatalog(TextCatalog.CurrentSchemaVersion, entries));
        return session;
    }

    /// <summary>Minimal scenario: one empty city plus one city/ruler per force, ids 12+ and 1000+.</summary>
    private static ScenarioInitialState Scenario(int forceCount)
    {
        var forces = new List<ForceInitialState>();
        var officers = new List<OfficerInitialState>();
        var corps = new List<CorpsState>();
        var settlements = new List<SettlementInitialState>
        {
            new(1, "city.empty", null, 0, 0, 8000, 100, 100, 0, [])
            {
                Kind = SettlementKind.City, Population = 100000, DraftPopulation = 20000,
                Commerce = 300, MaxCommerce = 1000, Cultivation = 600, MaxCultivation = 1000
            }
        };
        var regionNames = new Dictionary<int, string> { [1] = "city.empty" };
        var regionCities = new Dictionary<int, int> { [1] = 1 };
        for (int index = 0; index < forceCount; index++)
        {
            int forceId = PlayerForce + index, cityId = 2 + index, corpsId = 70 + index, officerId = RulerId + index;
            forces.Add(new(forceId, $"force.{index}", 5, 100) { LeaderId = officerId });
            settlements.Add(new(cityId, $"city.{index}", forceId, 1, 0, 10000, 100, 100, 50, [])
            {
                Kind = SettlementKind.City, CorpsId = corpsId
            });
            officers.Add(new($"officer.{index}", new(officerId, forceId, cityId, new(50, 50, 50, 50), false)
            {
                Status = OfficerStatus.Ruler, BloodlineId = 9000, Surname = "李"
            }));
            corps.Add(new(corpsId, forceId, officerId, new(10000, 100000)) { IsRoot = true });
            regionNames[cityId] = $"city.{index}";
            regionCities[cityId] = cityId;
        }
        // 姓名池需要一支女性名：文本目录里没有女性名时生成器会拒绝开局，而不是凭空造一个名字。
        officers.Add(new("officer.female", new(2000, null, 1, new(50, 50, 50, 50), false)
        {
            Status = OfficerStatus.Free, BloodlineId = 9001, IsFemale = true, Surname = "王"
        }));
        // 姓名池要留足重掷空间：候选名不得撞剧本人物，两次触发仍要有可选项。
        officers.Add(new("officer.extra.male", new(2001, null, 1, new(50, 50, 50, 50), false)
        {
            Status = OfficerStatus.Free, BloodlineId = 9002, Surname = "张"
        }));
        officers.Add(new("officer.extra.female", new(2002, null, 1, new(50, 50, 50, 50), false)
        {
            Status = OfficerStatus.Free, BloodlineId = 9003, IsFemale = true, Surname = "赵"
        }));
        return new ScenarioInitialState(ScenarioInitialState.CurrentSchemaVersion, "trainee-trigger", 190, 1, 1, PlayerForce,
            forces.ToArray(), settlements.ToArray(), regionNames, regionCities)
        {
            ForceEmergenceEnabled = false, ForceConsolidationEnabled = false, CityIndependenceEnabled = false,
            OfficeRequestsEnabled = false, NaturalDeathsEnabled = true, FreeOfficerMigrationEnabled = false,
            Officers = officers.ToArray(),
            Information = new([new(4, "rank.none", 10000, 0, 0, 0) { IsUnranked = true }], [], [], corps.ToArray(), [])
        };
    }
}
