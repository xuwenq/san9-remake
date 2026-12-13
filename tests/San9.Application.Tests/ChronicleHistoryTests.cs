using System.Collections.Immutable;
using San9.Application.Persistence;
using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Content.Text;
using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;

namespace San9.Application.Tests;

internal static class ChronicleTestContent
{
    internal static ChroniclePresentationDefinition Definition() => new(
        new[] { "rule", "rule-ranked", "adviser", "adviser-appointed", "succession", "sortie", "enemy-sortie",
                "poached", "poached-away", "trainee-found", "child-son", "child-daughter",
                "world-captured", "world-facility-captured", "world-absorbed", "world-consolidated",
                "world-territory-lost", "world-city-ceded", "world-people-lost", "world-ruler-fallen" }.ToDictionary(r => r, r => new DecisionMessageDefinition("chronicle." + r,
            new() { ["person"] = "ruler", ["actor"] = "actor", ["place"] = "place", ["name"] = "name",
                ["other-name"] = "other-name", ["other"] = "other", ["target"] = "target", ["soldiers"] = "soldiers", ["crew"] = "crew" })),
        []);

    internal static TextCatalog AddTo(TextCatalog texts)
    {
        var messages = new Dictionary<string, MessageDefinition>(texts.Messages);
        foreach (string role in new[] { "adviser", "succession" }) messages["chronicle." + role] = new([new MessageLiteral(role)]);
        messages["chronicle.rule"] = new([Person("person"), new MessageLiteral(" at "), new MessageValue(new("property", "settlement.name", Arguments: [new("binding", "place")]))]);
        messages["chronicle.rule-ranked"] = new([new MessageValue(new("binding", "name")), new MessageLiteral(" "), Person("person")]);
        messages["chronicle.adviser-appointed"] = new([Person("person"), new MessageLiteral(" appointed "), Person("actor")]);
        // 与 shared/messages/presentation.json 同一形状：crew 是一串名字文本，不能再套 person.name。
        messages["chronicle.sortie"] = new([new MessageLiteral("我军派出军队"), new MessageValue(new("binding", "soldiers")),
            new MessageLiteral("人，从"), new MessageValue(new("property", "settlement.name", Arguments: [new("binding", "place")])),
            new MessageLiteral("向"), new MessageValue(new("property", "settlement.name", Arguments: [new("binding", "target")])),
            new MessageLiteral("出发，将领："), new MessageValue(new("binding", "crew")), new MessageLiteral("。")]);
        // 敌军出征的句首是进攻方势力（other-name），不是本方 name。
        messages["chronicle.enemy-sortie"] = new([new MessageValue(new("binding", "other-name")), new MessageLiteral("军派出军队"),
            new MessageValue(new("binding", "soldiers")),
            new MessageLiteral("人，进攻我军"), new MessageValue(new("property", "settlement.name", Arguments: [new("binding", "target")])),
            new MessageLiteral("，将领："), new MessageValue(new("binding", "crew")), new MessageLiteral("。")]);
        // 天下大势：第三方视角，攻方与守方都写名字，不出现“我军”。
        messages["chronicle.world-captured"] = new([new MessageValue(new("binding", "other-name")), new MessageLiteral("攻占了"),
            new MessageValue(new("binding", "name")), new MessageLiteral("的"),
            new MessageValue(new("property", "settlement.name", Arguments: [new("binding", "place")])), new MessageLiteral("。")]);
        messages["chronicle.world-facility-captured"] = messages["chronicle.world-captured"];
        // 势力消失的前因，同样是第三方视角。
        messages["chronicle.world-absorbed"] = new([new MessageValue(new("binding", "other-name")), new MessageLiteral("军向"),
            new MessageValue(new("binding", "name")), new MessageLiteral("军投降，势力被并吞。")]);
        messages["chronicle.world-consolidated"] = new([new MessageValue(new("binding", "other-name")), new MessageLiteral("军和"),
            new MessageValue(new("binding", "name")), new MessageLiteral("军统合。")]);
        messages["chronicle.world-territory-lost"] = new([new MessageValue(new("binding", "name")),
            new MessageLiteral("的最后城池失守，势力就此瓦解。")]);
        messages["chronicle.world-city-ceded"] = new([new MessageValue(new("binding", "name")),
            new MessageLiteral("的最后城池被麾下献出，势力就此离散。")]);
        messages["chronicle.world-people-lost"] = new([new MessageValue(new("binding", "name")),
            new MessageLiteral("麾下已无人可用，势力就此离散。")]);
        messages["chronicle.world-ruler-fallen"] = new([Person("actor"), new MessageLiteral("在阵中阵亡。")]);
        // 与 shared/messages/presentation.json 同形：挖角方向由 name（发起方）与 other-name（原所属）区分。
        messages["chronicle.poached"] = new([new MessageLiteral("我军从"),
            new MessageValue(new("binding", "other-name")), new MessageLiteral("军挖角了"), Person("other"), new MessageLiteral("。")]);
        messages["chronicle.poached-away"] = new([new MessageLiteral("我军"), Person("actor"), new MessageLiteral("被"),
            new MessageValue(new("binding", "name")), new MessageLiteral("军挖角了。")]);
        messages["chronicle.trainee-found"] = new([new MessageLiteral("我军发现小兵人才"), Person("actor"), new MessageLiteral("。")]);
        // 与 presentation.json 同形：句首是母亲（actor），「为」后面是父亲（other）。
        messages["chronicle.child-son"] = new([new MessageLiteral("我军"), Person("actor"), new MessageLiteral("为"),
            Person("other"), new MessageLiteral("诞下一子，名为："), new MessageValue(new("binding", "name")), new MessageLiteral("。")]);
        messages["chronicle.child-daughter"] = new([new MessageLiteral("我军"), Person("actor"), new MessageLiteral("为"),
            Person("other"), new MessageLiteral("诞下一女，名为："), new MessageValue(new("binding", "name")), new MessageLiteral("。")]);
        return texts with { Messages = messages };
    }
    private static MessageNode Person(string slot) => new MessageValue(new("property", "person.name", Arguments: [new("binding", slot)]));
}

public sealed class ChronicleHistoryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Theory]
    [InlineData(null, "ruler at home")]
    [InlineData(9000, "ruler at home")]
    [InlineData(8, "州牧 ruler")]
    public void InitialRuleDescriptionIncludesOnlyAnActualRank(int? rankId, string expected)
    {
        var baseline = MissionScenario.Create();
        var definition = baseline with
        {
            Forces = baseline.Forces.Select(f => f.Id == 1 ? f with { RankId = rankId } : f).ToArray(),
            Information = baseline.Information with
            {
                Ranks = [new(9000, "无", 20000, 0, 0, 0) { IsUnranked = true },
                    new(8, "州牧", 25000, 0, 0, 1)]
            }
        };
        var session = GameSession.Start(definition, 42);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));

        var page = ChroniclePresentation.Read(session, texts, ChronicleTestContent.Definition());

        Assert.Equal(expected, Assert.Single(page.Lines).BbCode);
        Assert.Equal(rankId, session.Snapshot.Forces.Single(f => f.Id == 1).RankId);
        var restored = SaveService.Decode(SaveService.Encode(session), definition);
        Assert.Equal(page.Lines.Single().BbCode, ChroniclePresentation.Read(restored, texts, ChronicleTestContent.Definition()).Lines.Single().BbCode);
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(100_000)]
    public void AppendingHistorySharesUnchangedFactsAndPreservesEarlierCheckpoints(int count)
    {
        var fact = GameSession.Start(MissionScenario.Create(), 42).History[0];
        var history = Enumerable.Repeat(fact, count).ToImmutableList();
        Assert.Same(history, ChronicleHistory.Append(history, [fact]));
        var addition = fact with { Clock = fact.Clock.NextDay() };
        _ = ChronicleHistory.Append([fact], [addition]); // Warm up before measuring allocation.
        long before = GC.GetAllocatedBytesForCurrentThread();
        var appended = ChronicleHistory.Append(history, [addition]);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        output.WriteLine($"history={count}, append bytes={allocated}");
        Assert.True(allocated < 64_000, $"Appending one fact allocated {allocated} bytes.");
        Assert.Equal(count, history.Count);
        Assert.Same(fact, history[^1]);
        Assert.Equal(count + 1, appended.Count);
        Assert.Equal(addition, appended[^1]);
        Assert.Same(appended, ChronicleHistory.Append(appended, [addition]));
        // Persistence still exposes an ordered JSON array, independent of the runtime tree.
        Assert.Equal(CanonicalJson.Text(history.ToArray()), CanonicalJson.Text(history));
    }

    // Public facts are no longer copied into every force: the player, the executing force and the force of the
    // executed ruler keep them (the eliminated force 2 is skipped).
    [Theory]
    [InlineData(PrisonerExecutionPath.CapturedRulerDisposition, "execution", new[] { 1, 3 })]
    [InlineData(PrisonerExecutionPath.StrategicCommand, "execution-local", new[] { 2 })]
    public void ExecutionUsesItsOccurrenceAfterAllegianceAndLeadershipChange(PrisonerExecutionPath path, string role, int[] owners)
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var before = session.View;
        var clock = before.World.Clock;
        // Officer 2 belongs to force 1 at the operation's start, then joins and succeeds force 2.
        var facts = ChronicleHistory.Read(before, before,
            [new ForceLeaderChangedEvent(clock, 2, 21, 2),
             new PrisonerExecutedEvent(clock, 3, 2, new(2, true, 31, path)),
             new ForceEliminatedEvent(clock, 2, false)]);
        var execution = facts.Where(f => f.Role is "execution" or "execution-local").ToArray();
        Assert.Equal(owners, execution.Select(f => f.ForceId));
        Assert.All(execution, f =>
        {
            Assert.Equal(role, f.Role);
            Assert.Equal(2, f.Values["actor"].Entity!.Id);
            Assert.Equal(31, f.Values["other"].Entity!.Id);
        });

    }

    [Theory]
    [InlineData(AttackRequestEndReason.TargetOwnerChanged, "request-owner-changed")]
    [InlineData(AttackRequestEndReason.TargetDestroyed, "request-place-destroyed")]
    public void RequestInvalidationDoesNotUseLaterEliminationOrReconstruction(AttackRequestEndReason reason, string role)
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var request = new AttackRequestState(2, 1, 3, 3, 10);
        var after = new StrategySnapshot(definition, before.World with
        {
            Forces = before.World.Forces.Select(f => f.Id == 2 ? f with { IsEliminated = true, LeaderId = null } : f).ToImmutableArray(),
            Settlements = before.World.Settlements.Select(s => s.Id == 3 ? s with { OwnerId = 1, IsDestroyed = false } : s).ToImmutableArray()
        });
        var facts = ChronicleHistory.Read(before, after,
            [new AttackRequestEndedEvent(clock, request, reason, null), new ForceEliminatedEvent(clock, 2, false)]);
        Assert.Equal(new[] { role, role + "-peer" }, facts.Where(f => f.Role.StartsWith("request-")).Select(f => f.Role));
    }

    [Theory]
    [InlineData(AttackRequestEndReason.RequesterForceEliminated, 1)]
    [InlineData(AttackRequestEndReason.RequestedForceEliminated, 2)]
    [InlineData(AttackRequestEndReason.TargetForceEliminated, 3)]
    public void RequestEliminationNamesTheActualLostForceForBothArchives(AttackRequestEndReason reason, int lost)
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var view = session.View;
        var facts = ChronicleHistory.Read(view, view,
            [new AttackRequestEndedEvent(view.World.Clock, new(2, 1, 3, 3, 10), reason, null)]);
        Assert.Equal(new[] { 1, 2 }, facts.Select(f => f.ForceId));
        Assert.All(facts, f => Assert.Equal(view.World.Forces.Single(force => force.Id == lost).LeaderId, f.Values["name"].Entity!.Id));
    }

    [Fact]
    public void RetiredHistoricalRankDoesNotBlockRestorationOrOtherChronicleLines()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var snapshot = session.Capture();
        var fact = snapshot.History.First(f => f.ForceId == 1) with
        {
            Role = "rank-appointed",
            Values = snapshot.History.First(f => f.ForceId == 1).Values.SetItem("name",
                MessageBinding.Reference(MessageEntityKind.Rank, 99999))
        };
        var saved = snapshot with { History = snapshot.History.Add(fact) };
        var restored = SaveService.Load(SaveService.EncodeSnapshot(saved), definition);
        Assert.Equal(saved.History.Count, restored.History.Count);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(restored.View));
        var page = ChroniclePresentation.Read(restored, texts, ChronicleTestContent.Definition());
        Assert.Contains(page.Lines, l => l.BbCode.Contains("原资料已变更或缺失", StringComparison.Ordinal));
        Assert.Contains(page.Lines, l => !l.BbCode.Contains("原资料已变更或缺失", StringComparison.Ordinal));
    }

    [Fact]
    public void CommittedHistorySurvivesBackgroundPublicationAndPlayerLoad()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var content = ChronicleTestContent.Definition();
        var initial = ChroniclePresentation.Read(session, texts, content).Lines;
        var id = Guid.NewGuid();
        var request = session.Request(new CommandOperation(new AppointAdviserCommand(id, 1, session.Snapshot.Simulation.NextSequence, 2)), id: id);
        var pending = session.StartOperation(request);
        Assert.True(SpinWait.SpinUntil(() => pending.IsCompleted, TimeSpan.FromSeconds(20)));
        Assert.Equal(SessionDisposition.Accepted, pending.Complete().Disposition);
        Assert.Contains(session.History, f => f.ForceId == 1 && f.Role == "adviser-appointed");
        var beforeRetry = session.History;
        Assert.Equal(SessionDisposition.AlreadyProcessed, session.Apply(request).Disposition);
        Assert.Equal(beforeRetry, session.History);
        session.AdvanceXun();
        var saved = ChroniclePresentation.Read(session, texts, content);
        var loaded = SaveService.Load(SaveService.Encode(session), definition);
        Assert.Equal(saved.Lines, ChroniclePresentation.Read(loaded, texts, content).Lines);
        Assert.Equal(initial[0], saved.Lines[0]);
        StateAssert.Equal(session.Capture() with { World = loaded.Snapshot }, loaded.Capture());
    }

    [Fact]
    public void SuccessionKeepsTheForceHistoryAndUsesTheCurrentRulerInItsTitle()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var afterWorld = before.World with
        {
            Forces = before.World.Forces.Select(f => f.Id == 1 ? f with { LeaderId = 2 } : f).ToImmutableArray(),
            Corps = before.World.Corps.Select(c => c.OwnerId == 1 && c.IsRoot ? c with { LeaderId = 2 } : c).ToImmutableArray(),
            Officers = before.World.Officers.Select(p => p.Id == 1 ? p with { Status = OfficerStatus.Dead, OwnerId = null, SettlementId = null }
                : p.Id == 2 ? p with { Status = OfficerStatus.Ruler } : p).ToImmutableArray()
        };
        var after = new StrategySnapshot(definition, afterWorld);
        var history = ChronicleHistory.Read(before, after, [new ForceLeaderChangedEvent(clock, 1, 1, 2)]);
        var restored = GameSession.Restore(definition, session.Capture() with { World = afterWorld, History = session.History.AddRange(history) });
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(before));
        var page = ChroniclePresentation.Read(restored, texts, ChronicleTestContent.Definition());
        Assert.Equal(texts.Resolve(before.Officers.Single(p => p.Id == 2).NameKey), page.RulerName);
        Assert.Contains("ruler", page.Lines[0].BbCode);
        Assert.Contains(restored.History, f => f.ForceId == 1 && f.Role == "succession" && f.Values["other"].Entity!.Id == 2);
        // A succession used to be copied into every active force; it now stays with the acting force only.
        Assert.All(history, f => Assert.Equal(1, f.ForceId));
        var once = ChronicleHistory.Append(session.History, history);
        Assert.Equal(once.Count, ChronicleHistory.Append(once, history).Count);
    }
    [Fact]
    public void AllianceFactsRetainTheirOwnContextAndDistinguishMemberDepartureFromBetrayal()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var before = session.View;
        var clock = before.World.Clock;
        var alliance = new AllianceState(3, 1, [1, 2], 12);
        var expiry = ChronicleHistory.Read(before, before,
            [new AllianceFormedEvent(clock, alliance), new AllianceEndedEvent(clock, alliance, AllianceEndReason.Expired, null)]);
        Assert.Contains(expiry, f => f.Role == "alliance-expired" && f.Values["actor"].Entity!.Id == before.World.Forces.Single(f => f.Id == 3).LeaderId);
        Assert.All(expiry.Where(f => f.Role == "alliance-expired"), f => Assert.Null(f.ForceColorCode));
        var memberBetrayal = ChronicleHistory.Read(before, before,
            [new AllianceEndedEvent(clock, alliance, AllianceEndReason.Betrayal, 2)]);
        Assert.DoesNotContain(memberBetrayal, f => f.Role == "alliance-betrayed");
        Assert.Contains(memberBetrayal, f => f.Role == "alliance-empty");
        Assert.All(memberBetrayal.Where(f => f.Role == "alliance-member-left"), f =>
            Assert.Equal(before.World.Forces.Single(f => f.Id == 2).LeaderId, f.Values["name"].Entity!.Id));
        var eliminated = ChronicleHistory.Read(before, before,
            [new AllianceMemberRemovedEvent(clock, 2, alliance, AllianceRemovalReason.ForceEliminated)]);
        Assert.All(eliminated, f => Assert.Equal("alliance-member-left", f.Role));
        var expelled = ChronicleHistory.Read(before, before,
            [new AllianceMemberRemovedEvent(clock, 2, alliance, AllianceRemovalReason.Betrayal)]);
        Assert.All(expelled, f => Assert.Equal("alliance-member-expelled", f.Role));
    }

    [Fact]
    public void ConstructionKeepsItsOccurrenceEvenWhenItsFacilityIsDestroyedOrRecapturedLater()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var before = session.View;
        var clock = before.World.Clock;
        // The end snapshot need not contain the completed object at all.
        var facts = ChronicleHistory.Read(before, before,
            [new FacilityConstructionChangedEvent(clock, 1000, 10, "completed", 100, new(1, 6, 1, new(12, 7))) { Result = before.World.Settlements[0] with { Id = 1000 } },
             new FacilityDemolishedEvent(clock, 1000, 1, 1, 6)]);
        Assert.Equal(new[] { "construction", "demolition" }, facts.Select(f => f.Role));
        Assert.All(facts, f =>
        {
            Assert.Equal(1, f.ForceId);
            Assert.Equal(1, f.Values["place"].Entity!.Id);
            Assert.Equal(6, f.Values["facility-name"].Number);
        });
    }

    [Fact]
    public void TerritoryTransferCapturesItsRulerBeforeSubsequentSuccessionAndKeepsTheAttackersColor()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = new StrategySnapshot(definition, session.Snapshot with
        { Forces = session.Snapshot.Forces.Select(f => f with { ColorCode = f.Id + 5 }).ToImmutableArray() });
        var clock = before.World.Clock;
        var ruler = before.World.Forces.Single(f => f.Id == 2).LeaderId;
        var facts = ChronicleHistory.Read(before, before,
            [new SettlementTransferredEvent(clock, 1, 1, 2), new ForceLeaderChangedEvent(clock, 2, ruler, 22)]);
        Assert.Equal("city-surrendered", facts[0].Role);
        Assert.Equal(ruler, facts[0].Values["ruler"].Entity!.Id);
        var captured = ChronicleHistory.Read(before, before,
            [new SettlementCapturedEvent(clock, 1, 1, new(20, false), false)
                { Source = new(20, false, 2, 23, new(12, 7), 2, false), Attacker = new(20, false, 2, 23, new(12, 7), 2, false), Result = before.World.Settlements.Single(s => s.Id == 1) }]);
        // The player was the defender, so the capture lands in its own history as a lost city, still coloured by the
        // attacking force.
        Assert.Contains(captured, f => f.Role == "city-stormed-lost" && f.ForceId == 1);
        Assert.All(captured, f => Assert.Equal(7, f.ForceColorCode));
    }

    // 电脑势力之间的城池／据点易手很少，玩家年表也要能看到，且用第三方视角（不是“我军”）。
    [Fact]
    public void AiCapturesAppearInThePlayersChronicleAsWorldEvents()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var attacker = new BattleObjectContext(20, false, 2, 23, new(42, 7), 2, false);
        var facts = ChronicleHistory.Read(before, before,
            [new SettlementCapturedEvent(clock, 3, 3, new BattleSource(20, false), false)
                { Source = attacker, Attacker = attacker, Result = before.World.Settlements.Single(s => s.Id == 3) }]);

        var world = Assert.Single(facts, f => f.Role == "world-captured");
        Assert.Equal(1, world.ForceId);
        Assert.Equal(21, world.Values["other-name"].Entity!.Id);
        Assert.Equal(31, world.Values["name"].Entity!.Id);
        Assert.Equal(3, world.Values["place"].Entity!.Id);

        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(world, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.DoesNotContain("我军", line.BbCode);
        Assert.Contains("攻占了", line.BbCode);
        Assert.Contains("third", line.BbCode);
    }

    // 无主城池／据点被 AI 占领同样进玩家年表，守方写成“无主”。
    [Fact]
    public void UnownedCapturesAppearAsWorldEvents()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var snapshot = session.Snapshot with
        {
            Settlements = session.Snapshot.Settlements.Select(s => s.Id == 3 ? s with { OwnerId = null } : s).ToImmutableArray()
        };
        var before = new StrategySnapshot(definition, snapshot);
        var clock = before.World.Clock;
        var attacker = new BattleObjectContext(20, false, 2, 23, new(42, 7), 2, false);
        var facts = ChronicleHistory.Read(before, before,
            [new SettlementCapturedEvent(clock, 3, null, new BattleSource(20, false), false)
                { Source = attacker, Attacker = attacker, Result = snapshot.Settlements.Single(s => s.Id == 3) }]);

        var world = Assert.Single(facts, f => f.Role == "world-captured");
        Assert.Equal(1, world.ForceId);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(world, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("无主", line.BbCode);
        Assert.Contains("third", line.BbCode);
    }

    // 挖角事实的方向必须由事件自己决定：我方被挖写「我军某人被某军挖角了」，我方挖人写「我军从某军挖角了某人」。
    [Fact]
    public void RecruitmentFactsNameTheForceThatDidThePoaching()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(before));
        var content = ChronicleTestContent.Definition();

        // 敌方（势力 2）把我方 2 号武将挖走。
        var lostWorld = before.World with
        {
            Officers = before.World.Officers.Select(p => p.Id == 2 ? p with { OwnerId = 2, SettlementId = 2 } : p).ToImmutableArray()
        };
        var lost = Assert.Single(ChronicleHistory.Read(before, new StrategySnapshot(definition, lostWorld),
            [Recruit(clock, recruiter: 22, target: 2, force: 2, former: 1)]), f => f.Role == "poached-away");
        Assert.Equal("poached-away", lost.Role);
        Assert.Equal(2, lost.Values["actor"].Entity!.Id);
        Assert.Equal(21, lost.Values["name"].Entity!.Id);
        var lostLine = ChroniclePresentation.Render(lost, session.Messages(texts), before, texts, content);
        Assert.Contains("我军actor被enemy-ruler军挖角了。", lostLine.BbCode);

        // 我方从敌方挖来 22 号武将。
        var hiredWorld = before.World with
        {
            Officers = before.World.Officers.Select(p => p.Id == 22 ? p with { OwnerId = 1, SettlementId = 1 } : p).ToImmutableArray()
        };
        var gained = Assert.Single(ChronicleHistory.Read(before, new StrategySnapshot(definition, hiredWorld),
            [Recruit(clock, recruiter: 2, target: 22, force: 1, former: 2)]), f => f.Role == "poached");
        Assert.Equal("poached", gained.Role);
        Assert.Equal(22, gained.Values["other"].Entity!.Id);
        Assert.Equal(21, gained.Values["other-name"].Entity!.Id);
        var gainedLine = ChroniclePresentation.Render(gained, session.Messages(texts), before, texts, content);
        Assert.Contains("我军从enemy-ruler军挖角了enemy-officer。", gainedLine.BbCode);
    }

    // 旧档的挖角人可在事后变更归属，旧君主也可能已被替换。
    [Theory]
    [InlineData(23, 1)]
    [InlineData(2, 1)]
    [InlineData(2, 3)]
    public void LegacyPoachingUsesHistoricalDirectionEvenWhenTheRecruiterHasJoinedUs(int recruiter, int formerRuler)
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var view = session.View;
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(view));
        var legacy = new ChronicleFact(view.World.Clock, 1, "poached", null,
            new Dictionary<string, MessageBinding>
            {
                ["actor"] = MessageBinding.Reference(MessageEntityKind.Person, recruiter),
                ["other"] = MessageBinding.Reference(MessageEntityKind.Person, 22),
                ["name"] = MessageBinding.Reference(MessageEntityKind.Person, formerRuler),
                ["other-name"] = MessageBinding.Reference(MessageEntityKind.Person, formerRuler),
                ["ruler"] = MessageBinding.Reference(MessageEntityKind.Person, formerRuler)
            }.ToImmutableDictionary(), ImmutableDictionary<string, string>.Empty);
        string Render(ChronicleFact entry) => ChroniclePresentation.Render(entry, session.Messages(texts), view,
            texts, ChronicleTestContent.Definition()).BbCode;

        Assert.Contains("我军enemy-officer被敌军挖角了。", Render(legacy));
        var named = legacy with { Values = legacy.Values.SetItem("name", MessageBinding.Reference(MessageEntityKind.Person, 21)) };
        Assert.Contains("我军enemy-officer被enemy-ruler军挖角了。", Render(named));
        Assert.Equal("poached", legacy.Role);
        Assert.Equal(recruiter, legacy.Values["actor"].Entity!.Id);
    }

    // 旧写法已经存进存档的子嗣事实（actor 是父亲）也要读成母亲诞下，不能一直挂着父亲生子的句子。
    // 年表事实不可改：渲染层按「父亲是本势力君主、母亲不是」这一旧写法特征对调两位。
    [Fact]
    public void LegacyChildFactsReadAsTheMotherGivingBirth()
    {
        var (definition, session) = BirthSession();
        var view = session.View;
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(view));
        var legacy = new ChronicleFact(view.World.Clock, 1, "child-son", view.World.Forces.Single(f => f.Id == 1).ColorCode,
            new Dictionary<string, MessageBinding>
            {
                ["actor"] = MessageBinding.Reference(MessageEntityKind.Person, 1),
                ["other"] = MessageBinding.Reference(MessageEntityKind.Person, 4),
                ["name"] = new(0, "张小虎")
            }.ToImmutableDictionary(), ImmutableDictionary<string, string>.Empty);
        var line = ChroniclePresentation.Render(legacy, session.Messages(texts), view, texts, ChronicleTestContent.Definition());
        Assert.Contains("我军mother为ruler诞下一子，名为：张小虎。", line.BbCode);
    }

    // 君主 1 娶了 4 号（女）为配偶，年表句首应为母亲 4。
    private static (San9.Content.Scenarios.ScenarioInitialState Definition, GameSession Session) BirthSession()
    {
        var baseDefinition = MissionScenario.Create();
        var definition = baseDefinition with
        {
            Officers = [.. baseDefinition.Officers, new("mother",
                new OfficerState(4, 1, 1, new(50, 50, 50, 50), false) { IsFemale = true })]
        };
        return (definition, GameSession.Start(definition, 42));
    }

    // 子嗣出生记的是「母亲诞下」，句首必须是母亲；旧代码把父亲填在 actor 上，会读成父亲生子。
    [Fact]
    public void ChildBirthReadsAsTheMotherGivingBirth()
    {
        var (definition, session) = BirthSession();
        var child = new VirtualChildRecord(5000, 1, 1, 4, "张", "小虎", false,
            KinshipTalentType.Warrior, KinshipPortraitCategory.MartialMale, 0, "portrait/1", 200,
            new(60, 60, 60, 60), new(60, 60, 60, 60), 0, 1, KinshipAdultPreset.SixteenXun, 1, 0, [], [],
            50, 50, 1, false, true, false, []);
        var before = new StrategySnapshot(definition, session.Snapshot with
        {
            Simulation = session.Snapshot.Simulation with { VirtualChildren = [child] }
        });
        var facts = ChronicleHistory.Read(before, before,
            [new ChildNamedEvent(before.World.Clock, 1, 5000, "张", "小虎", KinshipTalentType.Warrior, false, "portrait/1")]);

        var fact = Assert.Single(facts, f => f.Role is "child-son" or "child-daughter");
        Assert.Equal(4, fact.Values["actor"].Entity!.Id);
        Assert.Equal(1, fact.Values["other"].Entity!.Id);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(before));
        var line = ChroniclePresentation.Render(fact, session.Messages(texts), before, texts, ChronicleTestContent.Definition());
        output.WriteLine(line.BbCode);
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("我军mother为ruler诞下一子，名为：张小虎。", line.BbCode);
    }

    private static RecruitmentResolvedEvent Recruit(GameClock clock, int recruiter, int target, int force, int? former) =>
        new(clock, recruiter, target, 80, 10, true)
        {
            Occurrence = new RecruitmentOccurrence(force, OfficerStatus.Serving, new PersonOccurrence(former, null, null), false, false, null)
        };

    // 势力灭亡只写“灭亡”会像被凭空抹掉：劝降、统合、城池尽失、无人可用各要一句前因，且排在灭亡之前。
    [Fact]
    public void SurrenderExplainsWhyTheForceDisappeared()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var facts = ChronicleHistory.Read(before, before,
            [new ForceEliminatedEvent(clock, 2, false),
             new ForceSurrenderedEvent(clock, 2, 3, 0, 0, 0, 0, [], [])]);

        var cause = Assert.Single(facts, f => f.Role == "world-absorbed");
        Assert.Equal(1, cause.ForceId);
        // 势力名走君主引用（与“攻占了某人的城”同一口径），2/3 号势力的君主是 21/31。
        Assert.Equal(21, cause.Values["other-name"].Entity!.Id);
        Assert.Equal(31, cause.Values["name"].Entity!.Id);
        var end = Assert.Single(facts, f => f.Role == "eliminated-named");
        // 灭亡本身是给存活势力（这里就是玩家）的广播，ForceId 是收信方。
        Assert.Equal(1, end.ForceId);
        Assert.True(facts.ToList().IndexOf(cause) < facts.ToList().IndexOf(end));

        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(cause, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.DoesNotContain("我军", line.BbCode);
        Assert.Contains("投降", line.BbCode);
    }

    [Fact]
    public void ConsolidationExplainsTheEliminationWithoutDuplicatingTheSurvivorLine()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var facts = ChronicleHistory.Read(before, before,
            [new ForceEliminatedEvent(clock, 2, false),
             new ForcesConsolidatedEvent(clock, 3, 2, 0, 0, 0, 0)]);

        var cause = Assert.Single(facts, f => f.Role == "world-consolidated");
        Assert.Equal(1, cause.ForceId);
        Assert.Equal(21, cause.Values["other-name"].Entity!.Id);
        Assert.Equal(31, cause.Values["name"].Entity!.Id);
        // 统合方看到自己的那句，第三方玩家只看到一条解释。
        Assert.Single(facts, f => f.Role == "consolidation" && f.ForceId == 3);
        Assert.DoesNotContain(facts, f => f.Role == "consolidation" && f.ForceId == 1);
        var end = Assert.Single(facts, f => f.Role == "eliminated-named");
        Assert.True(facts.ToList().IndexOf(cause) < facts.ToList().IndexOf(end));
    }

    [Fact]
    public void TerritoryLossExplainsTheEliminationWhenNoCityRemained()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = new StrategySnapshot(definition, session.Snapshot with
        {
            Settlements = session.Snapshot.Settlements.Select(s => s.Id == 2 ? s with { OwnerId = null } : s).ToImmutableArray()
        });
        var facts = ChronicleHistory.Read(before, before, [new ForceEliminatedEvent(before.World.Clock, 2, false)]);

        var cause = Assert.Single(facts, f => f.Role == "world-territory-lost");
        Assert.Equal(1, cause.ForceId);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(cause, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("最后城池失守", line.BbCode);
    }

    [Fact]
    public void PeopleLossExplainsTheEliminationWhileCitiesStillStood()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var facts = ChronicleHistory.Read(before, before, [new ForceEliminatedEvent(before.World.Clock, 2, false)]);

        var cause = Assert.Single(facts, f => f.Role == "world-people-lost");
        Assert.Equal(1, cause.ForceId);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(cause, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("无人可用", line.BbCode);
    }

    // 最后一座城是被守将献出去的：既没被攻占，也不是人没了，写成「麾下已无人可用」是归因错。
    [Fact]
    public void CededLastCityExplainsTheEliminationAsADefection()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var facts = ChronicleHistory.Read(before, before,
            [new SettlementDefectedEvent(clock, 2, 2, 3, SettlementDefectionKind.Besieged, 22, []),
             new ForceEliminatedEvent(clock, 2, false)]);

        var cause = Assert.Single(facts, f => f.Role == "world-city-ceded");
        Assert.Equal(1, cause.ForceId);
        Assert.DoesNotContain(facts, f => f.Role == "world-people-lost");
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(cause, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("被麾下献出", line.BbCode);
    }

    // 君主阵亡（阵斩）导致灭亡时，第三方玩家也要看到是谁没了，而不只是势力消失。
    [Fact]
    public void RulerFallenInBattleIsVisibleToThirdPartyPlayers()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var facts = ChronicleHistory.Read(before, before,
            [new TacticSnipingResolvedEvent(clock, new BattleSource(20, false), new BattleSource(21, false), 1, 31, 21, 0, 10),
             new OfficerDiedEvent(clock, 21, OfficerDeathCause.Sniping, OfficerStatus.Ruler, 2, null, null, null),
             new ForceEliminatedEvent(clock, 2, false)]);

        var fallen = Assert.Single(facts, f => f.Role == "world-ruler-fallen");
        Assert.Equal(1, fallen.ForceId);
        Assert.Equal(21, fallen.Values["actor"].Entity!.Id);
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(fallen, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("阵中阵亡", line.BbCode);
    }

    // 最后一座城被攻占本批已经有“攻占了某地”，不要再叠一句“城池尽失”。
    [Fact]
    public void CapturedLastCityIsExplanationEnoughWithoutADuplicateLine()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var attacker = new BattleObjectContext(20, false, 2, 23, new(42, 7), 2, false);
        var facts = ChronicleHistory.Read(before, before,
            [new SettlementCapturedEvent(clock, 3, 3, new BattleSource(20, false), false)
                { Source = attacker, Attacker = attacker, Result = before.World.Settlements.Single(s => s.Id == 3) },
             new ForceEliminatedEvent(clock, 3, false)]);

        Assert.Single(facts, f => f.Role == "world-captured");
        Assert.Single(facts, f => f.Role == "eliminated-named");
        Assert.DoesNotContain(facts, f => f.Role is "world-territory-lost" or "world-people-lost" or "world-absorbed");
    }

    [Fact]
    public void SortieRecordsEveryOfficerRidingWithTheUnit()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        // Officer 2 joins unit 10, whose order is a march on settlement 2.
        var before = new StrategySnapshot(definition, session.Snapshot with
        {
            Officers = session.Snapshot.Officers.Select(p => p.Id == 2 ? p with { UnitId = 10, SettlementId = null } : p).ToImmutableArray(),
            Units = session.Snapshot.Units.Select(u => u.Id == 10
                ? u with { ServicePlaceId = 1, Order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, null) { SettlementId = 2 } }
                : u).ToImmutableArray()
        });
        var clock = before.World.Clock;
        var facts = ChronicleHistory.Read(before, before,
            [new UnitOrderChangedEvent(clock, 10, before.World.Units.Single(u => u.Id == 10).Order, "ordered")
                { PreviousOrder = new MilitaryOrder(MilitaryOrderKind.AttackUnit, null, null) { UnitId = 20 } }]);
        var sortie = Assert.Single(facts, f => f.Role == "sortie");
        Assert.Equal(new[] { 2, 3 }, sortie.Crew!.Value.ToArray());
        Assert.Equal(3, sortie.Values["actor"].Entity!.Id);
    }

    [Fact]
    public void SortieLineNamesTheWholeCrewInsteadOfDegradingToThePlaceholder()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        // 真实出征：建队事件带出发城市 1，副将 2 跟着主将 3 同队去打城 2。
        var snapshot = session.Snapshot with
        {
            Officers = session.Snapshot.Officers.Select(p => p.Id == 2 ? p with { UnitId = 10, SettlementId = null } : p).ToImmutableArray(),
            Units = session.Snapshot.Units.Select(u => u.Id == 10
                ? u with { Order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, null) { SettlementId = 2 } }
                : u).ToImmutableArray()
        };
        var before = new StrategySnapshot(definition, snapshot);
        var sortie = Assert.Single(ChronicleHistory.Read(before, before,
            [new UnitDeployedEvent(before.World.Clock, 10, 1, [2, 3])]), f => f.Role == "sortie");
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));
        var line = ChroniclePresentation.Render(sortie, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());
        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("出发，将领：", line.BbCode);
        Assert.Contains("、", line.BbCode);
    }

    // 敌军出征曾把进攻方势力写进 name（本方君主），模板要 other-name，整行降级成占位。
    [Fact]
    public void EnemySortieNamesTheAttackingForceInsteadOfDegradingToThePlaceholder()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var snapshot = session.Snapshot with
        {
            Units = session.Snapshot.Units.Select(u => u.Id == 20
                ? u with { Order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, null) { SettlementId = 1 } }
                : u).ToImmutableArray()
        };
        var before = new StrategySnapshot(definition, snapshot);
        var fact = Assert.Single(ChronicleHistory.Read(before, before,
            [new UnitDeployedEvent(before.World.Clock, 20, 2, [23])]), f => f.Role == "enemy-sortie");
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));

        var line = ChroniclePresentation.Render(fact, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());

        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.Contains("军派出军队", line.BbCode);
        Assert.Contains("enemy-ruler", line.BbCode);
        Assert.Contains("enemy-commander", line.BbCode);
    }

    [Fact]
    public void LegacyEnemySortieKeepsTheHistoricalAttackerAfterTheCommanderJoinedUs()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var view = session.View;
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(view));
        Assert.Equal(1, view.Officers.Single(o => o.Id == 2).OwnerId);
        var fact = new ChronicleFact(view.World.Clock, 1, "enemy-sortie", null,
            new Dictionary<string, MessageBinding>
            {
                ["ruler"] = MessageBinding.Reference(MessageEntityKind.Person, 1),
                ["actor"] = MessageBinding.Reference(MessageEntityKind.Person, 2),
                ["name"] = MessageBinding.Reference(MessageEntityKind.Person, 21),
                ["target"] = MessageBinding.Reference(MessageEntityKind.Settlement, 1),
                ["soldiers"] = new(20000)
            }.ToImmutableDictionary(), ImmutableDictionary<string, string>.Empty);
        string Render(ChronicleFact entry) => ChroniclePresentation.Render(entry, session.Messages(texts), view,
            texts, ChronicleTestContent.Definition()).BbCode;

        var line = Render(fact);
        Assert.StartsWith("enemy-ruler军派出军队20000人，进攻我军", line);
        Assert.Contains("将领：actor。", line);
        Assert.False(fact.Values.ContainsKey("other-name"));
        Assert.StartsWith("敌军派出军队", Render(fact with { Values = fact.Values.Remove("name") }));
    }

    // 只有守方君主名的残缺记录不可误认作本军来袭。
    [Fact]
    public void EnemySortieFactWithoutTheForceNameStillRenders()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var snapshot = session.Snapshot with
        {
            Units = session.Snapshot.Units.Select(u => u.Id == 20
                ? u with { Order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, null) { SettlementId = 1 } }
                : u).ToImmutableArray()
        };
        var before = new StrategySnapshot(definition, snapshot);
        var fact = Assert.Single(ChronicleHistory.Read(before, before,
            [new UnitDeployedEvent(before.World.Clock, 20, 2, [23])]), f => f.Role == "enemy-sortie");
        var legacy = fact with { Values = fact.Values.Remove("other-name") };
        var texts = ChronicleTestContent.AddTo(MissionScenario.Texts(session.View));

        var line = ChroniclePresentation.Render(legacy, session.Messages(texts), session.View, texts, ChronicleTestContent.Definition());

        Assert.DoesNotContain("历史记录", line.BbCode);
        Assert.True(line.BbCode.Contains("军派出军队5000人"), line.BbCode);
        Assert.StartsWith("敌军派出军队5000人", line.BbCode);
    }

    [Fact]
    public void LeaveExileExecutionAdviserChangeAndTreasureFindReachThePlayersHistory()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var before = session.View;
        var clock = before.World.Clock;

        var left = ChronicleHistory.Read(before, before, [new PersonAffiliationChangedEvent(clock, 2, 1, null, 1)]);
        var resigned = Assert.Single(left);
        Assert.Equal("officer-left", resigned.Role);
        Assert.Equal(1, resigned.ForceId);
        Assert.Equal(2, resigned.Values["actor"].Entity!.Id);

        // An exile also detaches the officer; only the exile line survives.
        var exiled = ChronicleHistory.Read(before, before,
            [new PersonAffiliationChangedEvent(clock, 2, 1, null, 3), new OfficerExiledEvent(clock, 1, 2, 3)]);
        var sentence = Assert.Single(exiled, f => f.Role is "officer-exiled" or "officer-left");
        Assert.Equal("officer-exiled", sentence.Role);
        Assert.Equal(3, sentence.Values["place"].Entity!.Id);
        Assert.DoesNotContain(exiled, f => f.Role == "officer-left");

        var executed = ChronicleHistory.Read(before, before,
            [new PrisonerExecutedEvent(clock, 1, 22, new(2, false, 1, PrisonerExecutionPath.StrategicCommand))]);
        var killed = Assert.Single(executed, f => f.Role == "officer-executed");
        Assert.Equal(1, killed.ForceId);
        Assert.Equal(22, killed.Values["actor"].Entity!.Id);
        Assert.Equal(21, killed.Values["other-name"].Entity!.Id);
        // 受害方的「我方被处斩」仍在，两条并存。
        Assert.Contains(executed, f => f.Role == "execution-local" && f.ForceId == 2);

        var adviser = ChronicleHistory.Read(before, before, [new AdviserAppointedEvent(clock, 1, 2, 3)]);
        var replaced = Assert.Single(adviser);
        Assert.Equal("adviser-replaced", replaced.Role);
        Assert.Equal(3, replaced.Values["actor"].Entity!.Id);
        Assert.Equal(2, replaced.Values["other"].Entity!.Id);

        var treasure = ChronicleHistory.Read(before, before,
            [new SearchResolvedEvent(clock, 2, 1, null, false) { Result = SearchResultKind.Treasure, TreasureId = 7 }]);
        var found = Assert.Single(treasure, f => f.Role == "treasure-found");
        Assert.Equal(2, found.Values["actor"].Entity!.Id);
        Assert.Equal(7, found.Values["treasure"].Entity!.Id);
        Assert.Equal(1, found.Values["place"].Entity!.Id);
        Assert.Equal(new MeritEntry(2, MeritDimension.Domestic, 300), Assert.Single(treasure, f => f.Merit is not null).Merit);
    }

    [Fact]
    public void RulerRankChangeStaysInTheForcesOwnHistory()
    {
        var baseline = MissionScenario.Create();
        var definition = baseline with
        {
            Information = baseline.Information with { Ranks = [new(8, "州牧", 25000, 0, 0, 1)] }
        };
        var session = GameSession.Start(definition, 42);
        var before = session.View;
        var clock = before.World.Clock;
        var facts = ChronicleHistory.Read(before, before,
            [new PeerageChangedEvent(clock, 1, null, 8, PeerageChangeKind.Investiture, null)]);
        var appointed = Assert.Single(facts);
        Assert.Equal("rank-appointed", appointed.Role);
        Assert.Equal(1, appointed.ForceId);
        Assert.Equal(8, appointed.Values["name"].Entity!.Id);
    }
}
