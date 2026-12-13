using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests;

public sealed class MeritAwardsTests
{
    private static StrategySnapshot View(out ScenarioInitialState definition, params OfficerInitialState[] extra)
    {
        definition = MissionScenario.Create();
        if (extra.Length > 0) definition = definition with { Officers = [.. definition.Officers, .. extra] };
        return GameSession.Start(definition, 42).View;
    }

    [Fact]
    public void TacticDamageCreditsOnlyItsCaster()
    {
        var view = View(out _);
        var clock = view.World.Clock;
        var facts = MeritAwards.Read(view, view,
            [new TacticActivatedEvent(clock, 10, false, 20, false, 101, [new TacticParticipant(3, 101)], false, (int)TacticEffect.Confusion),
             new BattleDamageEvent(clock, 10, 20, null, 1_000, 0, 0, 0, 0, false) { TacticId = 101 }]);
        Assert.Equal(new MeritEntry(3, MeritDimension.EnemyDefeated, 250),
            facts.Single(f => f.Merit!.Dimension == MeritDimension.EnemyDefeated).Merit);
    }

    [Fact]
    public void AnOrdinaryAttackSplitsAcrossTheUnitsOfficers()
    {
        // A second serving officer joins unit 10 so the ordinary attack has two recipients.
        var view = View(out _, new OfficerInitialState("spare",
            new OfficerState(4, 1, null, new(50, 50, 50, 50), false) { UnitId = 10 }));
        var clock = view.World.Clock;
        var facts = MeritAwards.Read(view, view, [new BattleDamageEvent(clock, 10, 20, null, 1_000, 0, 0, 0, 0, false)]);
        Assert.Equal(2, facts.Count);
        Assert.All(facts, f => Assert.Equal(MeritDimension.EnemyDefeated, f.Merit!.Dimension));
        Assert.Equal(125, facts.Single(f => f.Merit!.OfficerId == 3).Merit!.Points);
        Assert.Equal(125, facts.Single(f => f.Merit!.OfficerId == 4).Merit!.Points);
    }

    // 城／据点当攻击方（守军反击、城头放箭）时没有 UnitId 成员表：只按部队查会把守军的歼敌整块漏掉。
    [Fact]
    public void GarrisonCounterattackCreditsTheOfficersHoldingThePlace()
    {
        var view = View(out _);
        var clock = view.World.Clock;
        var facts = MeritAwards.Read(view, view, [new BattleDamageEvent(clock, 1, 20, null, 1_000, 0, 0, 0, 0, true)]);
        Assert.Equal(2, facts.Count);
        Assert.All(facts, f => Assert.Equal(MeritDimension.EnemyDefeated, f.Merit!.Dimension));
        Assert.All(facts, f => Assert.Equal(125, f.Merit!.Points));
    }

    [Fact]
    public void SiegeDurabilityCountsAsSiegeAndFollowsTheSameOwnership()
    {
        var view = View(out _);
        var clock = view.World.Clock;
        var facts = MeritAwards.Read(view, view, [new BattleDamageEvent(clock, 10, null, 3, 0, 0, 0, 400, 0, false)]);
        Assert.Equal(new MeritEntry(3, MeritDimension.Siege, 200), Assert.Single(facts).Merit);
    }

    [Fact]
    public void BurnDurabilityCountsAsSiege()
    {
        var view = View(out _);
        var clock = view.World.Clock;
        var facts = MeritAwards.Read(view, view, [new BurnResolvedEvent(clock, 3, 3, 60, 10, true, 24, 0, 0, 0)]);
        Assert.Equal(new MeritEntry(3, MeritDimension.Siege, 12), Assert.Single(facts).Merit);
    }

    [Fact]
    public void CaptureSplitsFiveHundredPointsBySiegeContribution()
    {
        var view = View(out var definition);
        var clock = view.World.Clock;
        var contribution = new SiegeContribution(300, ImmutableDictionary<int, long>.Empty.Add(10, 200).Add(20, 100));
        var siege = view.ForWorld(view.World with
        {
            Settlements = view.World.Settlements.Select(s => s.Id == 3
                ? s with { SiegeContributions = ImmutableDictionary<int, SiegeContribution>.Empty.Add(1, contribution) } : s).ToArray()
        });
        var facts = ChronicleHistory.Read(siege, view,
            [new SettlementCapturedEvent(clock, 3, 1, new(10, false), false)
                { Source = new(10, false, 1, 3, new(1, 1), 1, false), Attacker = new(10, false, 1, 3, new(1, 1), 1, false),
                  Result = view.World.Settlements.Single(s => s.Id == 3) }]);
        // Only the player officer (unit 10's commander 3) earns; the AI unit 20's share is dropped.
        var capture = Assert.Single(facts, f => f.Merit?.Dimension == MeritDimension.CityCapture);
        Assert.Equal(new MeritEntry(3, MeritDimension.CityCapture, 333), capture.Merit);
    }

    [Fact]
    public void PersonnelStrategyAndMoneyAreBookedInTheirOwnColumns()
    {
        var view = View(out _);
        var clock = view.World.Clock;
        var facts = MeritAwards.Read(view, view,
            [new RecruitmentResolvedEvent(clock, 3, 22, 0, 0, true),
             new SearchResolvedEvent(clock, 3, 1, null, false) { Money = 2_500 },
             new TacticActivatedEvent(clock, 10, false, 20, false, 101, [new TacticParticipant(3, 101), new TacticParticipant(4, 102)], false, (int)TacticEffect.Confusion)]);
        Assert.Equal(600, facts.Single(f => f.Merit!.Dimension == MeritDimension.Talent).Merit!.Points);
        Assert.Equal(3, facts.Single(f => f.Merit!.Dimension == MeritDimension.Domestic).Merit!.Points);        Assert.Equal(120, facts.Single(f => f.Merit!.Dimension == MeritDimension.Strategy && f.Merit!.OfficerId == 3).Merit!.Points);
    }

    [Fact]
    public void OfficersOfAnotherForceEarnNothing()
    {
        var view = View(out _);
        var clock = view.World.Clock;
        // Unit 20 belongs to the AI force 2.
        var facts = MeritAwards.Read(view, view, [new BattleDamageEvent(clock, 20, 10, null, 1_000, 0, 0, 0, 0, false)]);
        Assert.Empty(facts);
    }

    [Fact]
    public void OldCreditsMergeOnceWithoutReplayingOrReorderingTheJournal()
    {
        var definition = MissionScenario.Create();
        var session = GameSession.Start(definition, 42);
        var seed = session.History.First(f => f.ForceId == 1);
        var credit = new ChronicleFact(seed.Clock, 1, ChronicleForkMessages.MeritRole, null,
            seed.Values.Clear(), seed.TextKeys.Clear()) { Merit = new(1, MeritDimension.Domestic, 25) };
        var old = session.Capture() with { History = [seed, credit, credit, seed, credit,
            credit with { ForceId = 2 }, credit with { Merit = new(2, MeritDimension.Domestic, 17) },
            credit with { Merit = new(1, MeritDimension.Siege, 8) }] };
        var restored = GameSession.Restore(definition, old);
        Assert.Equal(6, restored.History.Count);
        Assert.Equal([seed, seed], restored.History.Where(f => f.Merit is null));
        Assert.Equal([75L, 17L, 8L], restored.Ledger.ForForce(1).Select(m => m.Points));
        Assert.Equal(25, Assert.Single(restored.Ledger.ForForce(2)).Points);
        byte[] bytes = Persistence.SaveService.Encode(restored);
        var again = Persistence.SaveService.Read(bytes, definition);
        Assert.Equal(bytes, Persistence.SaveService.Encode(again));
        Assert.Equal(25, old.History[1].Merit!.Points);
    }

    [Fact]
    public void SubsequentCreditsShareOneSlotAndDoNotMutateEarlierCheckpoints()
    {
        var session = GameSession.Start(MissionScenario.Create(), 42);
        var seed = session.History.First(f => f.ForceId == 1);
        var award = new ChronicleFact(seed.Clock, 1, ChronicleForkMessages.MeritRole, null,
            seed.Values.Clear(), seed.TextKeys.Clear()) { Merit = new(1, MeritDimension.Talent, 600) };
        var first = session.Ledger.Append([award]);
        var later = seed with { Clock = seed.Clock.Advance() };
        var second = first.Append([later, award with { Clock = later.Clock }, award with { Clock = later.Clock }]);
        Assert.Equal(600, Assert.Single(first.ForForce(1)).Points);
        Assert.Equal(1800, Assert.Single(second.ForForce(1)).Points);
        Assert.Equal(first.History.Count + 1, second.History.Count);
        Assert.Equal(later, second.History[^1]);
        Assert.Equal(seed.Clock, Assert.Single(second.History, f => f.Merit is not null).Clock);
        Assert.Empty(session.Ledger.ForForce(1));
    }

    [Fact]
    public void DeadOfficersKeepTheirNameAndMerit()
    {
        var view = View(out var definition, new OfficerInitialState("spare",
            new OfficerState(4, 1, null, new(50, 50, 50, 50), false) { UnitId = 10 }));
        var texts = MissionScenario.Texts(view);
        var state = GameSession.Start(definition, 42).Capture();
        var seed = state.History.First(f => f.ForceId == 1);
        var credit = new ChronicleFact(seed.Clock, 1, ChronicleForkMessages.MeritRole, null,
            seed.Values.Clear(), seed.TextKeys.Clear()) { Merit = new(4, MeritDimension.Domestic, 1) };
        var world = state.World with
        {
            Officers = state.World.Officers.Select(o => o.Id == 4
                ? o with { Status = OfficerStatus.Dead, OwnerId = null, UnitId = null } : o).ToImmutableArray()
        };
        var restored = GameSession.Restore(definition, state with { World = world, History = [credit] });
        Assert.DoesNotContain(restored.View.Officers, o => o.Id == 4);
        var row = Assert.Single(MeritCatalog.Read(restored, texts).Rows);
        Assert.Equal(texts.Resolve("spare"), row.Cells[0].Text);
        Assert.Equal(1, row.Cells[^1].Number);
    }

    [Fact]
    public void BoardExposesEightColumnsAndRanksByTotal()
    {
        var view = View(out var definition, new OfficerInitialState("spare",
            new OfficerState(4, 1, null, new(50, 50, 50, 50), false) { UnitId = 10 }));
        var session = GameSession.Start(definition, 42);
        var clock = session.View.World.Clock;
        // Officer 3 casts the tactic (1,000 losses) and shares a bigger ordinary attack (3,000 losses).
        var awards = MeritAwards.Read(view, view,
            [new TacticActivatedEvent(clock, 10, false, 20, false, 101, [new TacticParticipant(3, 101)], false, (int)TacticEffect.Confusion),
             new BattleDamageEvent(clock, 10, 20, null, 1_000, 0, 0, 0, 0, false) { TacticId = 101 },
             new BattleDamageEvent(clock, 10, 20, null, 3_000, 0, 0, 0, 0, false)]);
        var restored = GameSession.Restore(definition, session.Capture() with { History = session.History.AddRange(awards) });
        var table = new InformationQuery(restored, MissionScenario.Texts(restored.View)).Read(InformationCategory.Merit);
        Assert.Equal(["人物", "灭敌", "攻坚", "夺城", "内政", "人才", "计策", "总功勋"], table.Columns);
        Assert.Equal(2, table.Rows.Length);
        Assert.All(table.Rows, row => Assert.Equal(8, row.Cells.Length));
        // Officer 3: 120 strategy + 250 tactic losses + 375 ordinary share = 745; the second officer only gets its 375 share.
        Assert.Equal(3, table.Rows[0].Key.Id);
        Assert.Equal(745, table.Rows[0].Cells[^1].Number);
        Assert.Equal(375, table.Rows[1].Cells[^1].Number);
    }
}
