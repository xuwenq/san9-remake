using San9.Application.Authoring;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

/// <summary>
/// U-00 身份注入：运行期新增武将的姓名/列传/头像从「会话增量定义」派生，并且能在游戏进行中追加与落位。
/// 前 6 条源自 P0 可行性探针（spike 已转正为本用例集），后 4 条覆盖会话中途追加这条路径。
/// 对应 local/design/trainee-test-cases.md §3。
/// </summary>
public sealed class TraineeIdentityTests
{
    // 合成剧本里既有武将用 id 1000，新增人物一律用 760 以上，确保「不冲突」用例有对照。
    private const int NewcomerOfficerId = 760;
    // 00-01 文本派生：五个文本键与 MessagePeople 画像条目都能由定义算出来，不需要 content 里有这条文本。
    [Fact]
    public void DefinitionDerivesFiveResolvableTextEntries()
    {
        var text = Defined(NewcomerOfficerId).AddText(EmptyText());

        Assert.Equal("张小兵", text.Resolve("created.760.name"));
        Assert.Equal("伯起", text.Resolve("created.760.courtesy"));
        Assert.Equal("由兵士拔擢。", text.Resolve("created.760.biography"));
        Assert.Equal("张", text.Resolve("officer-surname.760"));
        Assert.Equal("小兵", text.Resolve("officer-given-name.760"));
        Assert.Equal("portrait/786", text.MessagePeople[NewcomerOfficerId].PortraitKey);
    }

    // 00-02 头像角色：名录页与情报页各取一个角色键，两条都必须指向同一张立绘。
    [Fact]
    public void DefinitionDerivesBothPortraitRoles()
    {
        var roles = Defined(NewcomerOfficerId).AddPortraits(new Dictionary<string, string>());

        Assert.Equal(2, roles.Count);
        Assert.Equal("portrait/786", roles["catalog-person-760"]);
        Assert.Equal("portrait/786", roles["information-person-760"]);
    }

    // 00-03 快照合并：快照源把会话增量定义叠进人物显示表，界面拿到的 NameKey 能解析成真名。
    [Fact]
    public void SnapshotSourceResolvesNameForSessionOfficer()
    {
        var source = Scenario();
        var definitions = Defined(NewcomerOfficerId);
        var text = definitions.AddText(EmptyText());

        var snapshot = new StrategySnapshot(new StrategySnapshotSource(source, new ScenarioRules(source), definitions), World());

        var display = snapshot.Officers.Single(o => o.Id == NewcomerOfficerId);
        Assert.Equal("张小兵", text.Resolve(display.NameKey));
        Assert.Equal("伯起", text.Resolve(display.CourtesyNameKey!));
        Assert.Equal(42, display.FlagGlyph);
    }

    // 00-04 开局落位：新局能把人物落成 OfficerState，定义随会话保留供读档回灌。
    [Fact]
    public void StartedSessionCarriesDefinitionAndOfficerState()
    {
        var session = GameSession.Start(Scenario(), 7, setup: Setup());

        var definition = Assert.Single(session.Definitions.Officers);
        var officer = session.Capture().World.Officers.Single(o => o.Id == definition.Id);
        Assert.Equal(12, officer.OwnerId);
        Assert.Equal(2, officer.SettlementId);
        Assert.Equal(OfficerStatus.Serving, officer.Status);
        Assert.Equal(78, officer.BaseAbilities.War);
        Assert.Equal("张小兵", RestoredText(session).Resolve(definition.NameKey));
    }

    // 开局部署了新武将的会话仍可在运行期追加身份（子嗣取名、兵士拔擢）；
    // 撞号检查必须针对剧本原稿，而不是已并入开局武将的组合内容。
    [Fact]
    public void AppendingIdentityAfterOpeningDeploymentChecksOnlyAuthoredContent()
    {
        var session = GameSession.Start(Scenario(), 7, setup: Setup());

        session.AppendDefinition(DefinedOfficer(761));

        Assert.Equal(2, session.Definitions.Officers.Length);
        Assert.Throws<InvalidDataException>(() => session.AppendDefinition(DefinedOfficer(1000)));
    }

    // 开局部署的人物定义与人物状态随档保存。
    [Fact]
    public void SaveRoundTripPreservesDefinitionAndNameResolution()
    {
        var source = Scenario();
        var session = GameSession.Start(source, 7, setup: Setup());
        var definition = session.Definitions.Officers.Single();

        var restored = SaveService.Decode(SaveService.Encode(session), source);

        var rebuilt = Assert.Single(restored.Definitions.Officers);
        Assert.Equal(CanonicalJson.Text(definition), CanonicalJson.Text(rebuilt));
        Assert.Equal("张小兵", RestoredText(restored).Resolve(rebuilt.NameKey));
        Assert.Single(restored.Capture().World.Officers, o => o.Id == definition.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpeningOfficerSaveDoesNotDependOnTheRecipientsPersonalCatalog(bool conflictingId)
    {
        var source = Scenario();
        var session = GameSession.Start(source, 7, setup: Setup());
        var original = session.Definitions.Officers.Single();
        var catalog = new Dictionary<int, OfficerDefaults>(source.OfficerCatalog);
        catalog.Remove(original.Id);
        if (conflictingId) catalog.Add(original.Id, original with { Name = "接收端武将", War = 10 });
        var restored = SaveService.Load(SaveService.Encode(session), source with { OfficerCatalog = catalog });
        var person = Assert.Single(restored.Definitions.Officers);
        Assert.Equal(CanonicalJson.Text(original), CanonicalJson.Text(person));
        Assert.Equal(original.Name, RestoredText(restored).Resolve(person.NameKey));
        Assert.Equal(original.War, restored.Snapshot.Officers.Single(o => o.Id == original.Id).BaseAbilities.War);
    }

    // 00-06 体积预算：一条定义进存档的净增量，一局几十人也只占十几 KB。
    [Fact]
    public void DefinitionCostStaysWithinBudget()
    {
        int single = CanonicalJson.Text(Defined(NewcomerOfficerId)).Length - CanonicalJson.Text(SessionDefinitions.Empty).Length;

        Assert.True(single < 400, $"单条定义 {single} 字节，超出 400 字节预算");
    }

    // 00-07 会话中途追加：定义追加后名字立刻可解析，但人物要到出师才进世界——两步必须分开。
    [Fact]
    public void AppendingDefinitionMidSessionMakesNameResolvableBeforeOfficerExists()
    {
        var session = GameSession.Start(Scenario(), 7);
        Assert.Empty(session.Definitions.Officers);

        session.AppendDefinition(DefinedOfficer(NewcomerOfficerId));

        Assert.Single(session.Definitions.Officers);
        Assert.Equal("张小兵", RestoredText(session).Resolve("created.760.name"));
        Assert.DoesNotContain(session.View.Officers, o => o.Id == NewcomerOfficerId);

        session.InsertOfficer(NewcomerState());

        var display = session.View.Officers.Single(o => o.Id == NewcomerOfficerId);
        Assert.Equal("张小兵", RestoredText(session).Resolve(display.NameKey));
        Assert.Equal(42, display.FlagGlyph);
    }

    // 00-08 id 不冲突：重复身份、与剧本既有 id 冲突都要拒绝，而不是静默覆盖。
    [Fact]
    public void DuplicateIdentitiesAreRejected()
    {
        var session = GameSession.Start(Scenario(), 7);
        session.AppendDefinition(DefinedOfficer(NewcomerOfficerId));

        Assert.Throws<ArgumentException>(() => session.AppendDefinition(DefinedOfficer(NewcomerOfficerId)));
        // 与剧本既有武将撞号：Validate(Content) 负责拦截，避免新定义覆盖既有姓名。
        Assert.Throws<InvalidDataException>(() => session.AppendDefinition(DefinedOfficer(1000)));
        // 世界里已经有这个 id 时不能再插入一次。
        Assert.Throws<ArgumentException>(() => session.InsertOfficer(NewcomerState() with { Id = 1000 }));
    }

    // 00-09 追加后存档：追加出来的人物与定义都进存档，且重复读档结果一致（幂等）。
    [Fact]
    public void AppendedDefinitionAndOfficerSurviveSaveRoundTrip()
    {
        var source = Scenario();
        var session = GameSession.Start(source, 7);
        session.AppendDefinition(DefinedOfficer(NewcomerOfficerId));
        session.InsertOfficer(NewcomerState());
        var bytes = SaveService.Encode(session);

        var first = SaveService.Decode(bytes, source);
        var second = SaveService.Decode(bytes, source);

        Assert.Single(first.Definitions.Officers);
        Assert.Equal("张小兵", RestoredText(first).Resolve("created.760.name"));
        Assert.Single(first.Capture().World.Officers, o => o.Id == NewcomerOfficerId);
        Assert.Equal(CanonicalJson.Text(first.Definitions), CanonicalJson.Text(second.Definitions));
        Assert.Equal(
            CanonicalJson.Text(first.Capture().World.Officers.OrderBy(o => o.Id)),
            CanonicalJson.Text(second.Capture().World.Officers.OrderBy(o => o.Id)));
    }

    // 00-10 追加不破坏既有：除了多出一个人，其他武将的身份与能力逐字段不变。
    // IsCommander 是派生值，不列入比较：本局城市原本没有太守，新增人物会让太守维护跑一遍，
    // 于是既有武将被补选为太守——这是原有派生逻辑的正常结果，不是追加带来的破坏。
    // 能断言的是「新人物没有抢太守」：他统率 46 低于既有武将的 50。
    [Fact]
    public void InsertingOfficerLeavesExistingOfficersUntouched()
    {
        var session = GameSession.Start(Scenario(), 7);
        var before = session.Capture().World.Officers.ToDictionary(o => o.Id);

        session.AppendDefinition(DefinedOfficer(NewcomerOfficerId));
        session.InsertOfficer(NewcomerState());

        var after = session.Capture().World.Officers.ToDictionary(o => o.Id);
        Assert.Equal(before.Keys.Append(NewcomerOfficerId).Order(), after.Keys.Order());
        Assert.False(after[NewcomerOfficerId].IsCommander);
        foreach (var (id, officer) in before)
        {
            Assert.Equal(officer.OwnerId, after[id].OwnerId);
            Assert.Equal(officer.SettlementId, after[id].SettlementId);
            Assert.Equal(officer.Status, after[id].Status);
            Assert.Equal(officer.BaseAbilities, after[id].BaseAbilities);
            Assert.Equal(officer.TacticProficiencies, after[id].TacticProficiencies);
            Assert.Equal(officer.LearnedTactics, after[id].LearnedTactics);
            Assert.Equal(officer.Loyalty, after[id].Loyalty);
        }
    }

    // 00-11 全局武将名录：出师后读档，名录页必须拿会话定义里的姓名目录，而不是资料集那份——
    // 否则排序阶段就会抛 Missing text: created.{id}.name，出征选人、内政选人一起崩。
    [Fact]
    public void OfficerCatalogReadsGeneratedNameFromSessionTextAfterRestore()
    {
        var source = Scenario();
        var session = GameSession.Start(source, 7);
        session.AppendDefinition(DefinedOfficer(NewcomerOfficerId));
        session.InsertOfficer(NewcomerState());
        var restored = SaveService.Decode(SaveService.Encode(session), source);

        var table = OfficerCatalog.Read(restored.View, RestoredText(restored), 0, null, null, NewcomerOfficerId);

        Assert.Single(table.Rows);
        Assert.Equal("张小兵", table.Rows[0].Cells[0].Text);
    }

    // 00-12 旗号：兵士拔擢与子嗣成年建人时不带旗字（FlagGlyph=-1），快照按同姓人物最常用的旗字补上，
    // 不能留空；同姓没有可参照的人物时仍保持无字，不猜。
    [Fact]
    public void SessionOfficerWithoutFlagGlyphBorrowsTheSurnameGlyph()
    {
        var baseScenario = Scenario();
        var catalog = new Dictionary<int, OfficerDefaults>(baseScenario.OfficerCatalog)
        {
            [1001] = NewcomerDefaults() with { Id = 1001, NameKey = "officer.1001.name", Name = "张辽", FlagGlyph = 42 },
            [1002] = NewcomerDefaults() with { Id = 1002, NameKey = "officer.1002.name", Name = "张飞", FlagGlyph = 42 },
            [1003] = NewcomerDefaults() with { Id = 1003, NameKey = "officer.1003.name", Name = "张郃", FlagGlyph = 7 },
            [1004] = NewcomerDefaults() with { Id = 1004, NameKey = "officer.1004.name", Name = "李典", Surname = "李", FlagGlyph = 9 }
        };
        var source = baseScenario with { OfficerCatalog = catalog };
        SessionDefinitions Definitions(int flagGlyph) =>
            new() { Officers = [DefinedOfficer(NewcomerOfficerId) with { FlagGlyph = flagGlyph }] };

        StrategySnapshot Project(SessionDefinitions definitions) =>
            new(new StrategySnapshotSource(source, new ScenarioRules(source), definitions), World());

        Assert.Equal(42, Project(Definitions(-1)).Officers.Single(o => o.Id == NewcomerOfficerId).FlagGlyph);
        Assert.Equal(9, Project(Definitions(9)).Officers.Single(o => o.Id == NewcomerOfficerId).FlagGlyph);
        Assert.Equal(-1, Project(Definitions(-1) with
        {
            Officers = [DefinedOfficer(NewcomerOfficerId) with { FlagGlyph = -1, Surname = "司马" }]
        }).Officers.Single(o => o.Id == NewcomerOfficerId).FlagGlyph);
    }

    private static SessionDefinitions Defined(int id) =>
        new() { Officers = [DefinedOfficer(id)] };

    private static OfficerDefaults DefinedOfficer(int id) =>
        TraineeOfficerDefaults.Person(id, surname: "张", given: "小兵", courtesy: "伯起", flagGlyph: 42);

    private static OfficerState NewcomerState() => new(NewcomerOfficerId, 12, 2, new(78, 71, 55, 46), false)
    {
        Status = OfficerStatus.Serving, AppearanceYear = 186, BirthYear = 168, LifespanTier = 3,
        BloodlineId = 9000, Affinity = 50, Personality = 1, Righteousness = 5, Ambition = 5,
        TacticProficiencies = [120, 0, 0, 0, 0, 0, 0, 0, 0]
    };

    private static TextCatalog EmptyText() => new(TextCatalog.CurrentSchemaVersion, new());

    private static TextCatalog RestoredText(GameSession session) => session.Definitions.AddText(EmptyText());

    private static NewGameSetup Setup() => NewGameSetup.Empty with
    {
        // 0.5.0 正式版把自建武将并进了游戏资料：新局只按 id 放置，身份来自剧本的 OfficerCatalog。
        Placements = [new(NewcomerOfficerId, 2, true)]
    };

    private static OfficerDefaults NewcomerDefaults() => OfficerDefaults.Create(NewcomerOfficerId) with
    {
        NameKey = $"created.{NewcomerOfficerId}.name",
        Surname = "张", Name = "张小兵", CourtesyName = "伯起", Biography = "由兵士拔擢。",
        PortraitKey = "portrait/786", FlagGlyph = 42, BirthYear = 168, AppearanceYear = 186,
        BloodlineId = null, War = 78, Intelligence = 71, Politics = 55, Leadership = 46,
        TacticProficiencies = [120, 0, 0, 0, 0, 0, 0, 0, 0]
    };

    private static ScenarioInitialState Scenario() => new(ScenarioInitialState.CurrentSchemaVersion, "trainee-identity", 190, 1, 1, 12,
        [new(12, "force.old", 5, 100) { LeaderId = 1000 }],
        [new(1, "city.empty", null, 0, 0, 8000, 100, 100, 0, [])
            { Kind = SettlementKind.City, Population = 100000, DraftPopulation = 20000, Commerce = 300, MaxCommerce = 1000, Cultivation = 600, MaxCultivation = 1000 },
         new(2, "city.old", 12, 1, 0, 10000, 100, 100, 50, []) { Kind = SettlementKind.City, CorpsId = 70 }],
        new() { [1] = "city.empty", [2] = "city.old" }, new() { [1] = 1, [2] = 2 })
    {
        ForceEmergenceEnabled = false, ForceConsolidationEnabled = false, CityIndependenceEnabled = false,
        OfficeRequestsEnabled = false, NaturalDeathsEnabled = true, FreeOfficerMigrationEnabled = false,
        Officers = [new("officer.old", new(1000, 12, 2, new(50, 50, 50, 50), false)
            { Status = OfficerStatus.Ruler, BloodlineId = 9000 })],
        OfficerCatalog = new Dictionary<int, OfficerDefaults> { [NewcomerOfficerId] = NewcomerDefaults() },
        Information = new([new(4, "rank.none", 10000, 0, 0, 0) { IsUnranked = true }], [], [],
            [new(70, 12, 1000, new(10000, 100000)) { IsRoot = true }], [])
    };

    private static WorldSnapshot World()
    {
        var clock = new GameClock(190, 1, 1);
        return new WorldSnapshot(clock, new(clock, 7))
        {
            DefaultLoyalty = 50,
            Officers = [new(1000, null, null, new(78, 71, 55, 61), false) { Status = OfficerStatus.Free },
                        new(NewcomerOfficerId, null, null, new(78, 71, 55, 46), false) { Status = OfficerStatus.Free, RegionId = 1 }]
        };
    }
}
