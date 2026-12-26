using San9.Core.Domain;
using San9.Core.Simulation;
using San9.Tests;
using Xunit;

namespace San9.Core.Tests;

public sealed class KinshipSystemsTests
{
    private static WorldState Ready()
    {
        var world = SimulationEngineTests.CreateWorld(new(190, 1, 1));
        var mutation = world.BeginMutation();
        foreach (var officer in mutation.AllOfficers.Values.OrderBy(o => o.Id).ToArray())
        {
            var updated = officer with
            {
                Status = officer.Id is 1 or 4 ? OfficerStatus.Ruler : OfficerStatus.Serving,
                Surname = officer.Id is 1 or 2 ? "曹" : officer.Id is 3 ? "孙" : "刘",
                IsFemale = officer.Id == 3, Affinity = 75, Righteousness = 10,
                SettlementId = officer.Id <= 3 ? 1 : 2
            };
            if (officer.Id <= 3) updated = updated.WithLoyalty(1, 90);
            mutation.Replace(updated);
        }
        var root = mutation.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1);
        mutation.Replace(root with { Treasury = root.Treasury with { Money = 5000 } });
        Assert.Equal(5000u, mutation.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
        world.Commit(mutation);
        Assert.Equal(5000u, world.CreateSnapshot().Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
        return world;
    }

    private static SimulationEngine EngineWith(Action<WorldMutation> edit, SimulationRules? rules = null)
    {
        var world = Ready();
        var mutation = world.BeginMutation();
        edit(mutation);
        world.Commit(mutation);
        return rules is null ? new SimulationEngine(world) : new SimulationEngine(world, rules);
    }

    [Fact]
    public void SwornBrotherhoodWritesBothSidesAndChargesTheOathPrice()
    {
        var engine = new SimulationEngine(Ready());
        var before = engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money;
        Assert.True(engine.SwearBrotherhood(1, 1, 2).Accepted);
        var ruler = engine.Snapshot.Officers.Single(o => o.Id == 1);
        var target = engine.Snapshot.Officers.Single(o => o.Id == 2);
        Assert.True(OfficerRelations.HasRelation(ruler, target));
        Assert.Equal(100, target.LoyaltyTo(1));
        Assert.Equal(before - 1500, engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
    }

    [Fact]
    public void SwornBrotherhoodTogetherFillsTwoSeatsAndChargesOnce()
    {
        var engine = EngineWith(m => m.Replace((m.AllOfficers[4] with
        {
            OwnerId = 1, Status = OfficerStatus.Serving, SettlementId = 1
        }).WithLoyalty(1, 90)));
        var before = engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money;
        Assert.True(engine.SwearBrotherhoodTogether(1, 1, [2, 4]).Accepted);
        var ruler = engine.Snapshot.Officers.Single(o => o.Id == 1);
        var first = engine.Snapshot.Officers.Single(o => o.Id == 2);
        var second = engine.Snapshot.Officers.Single(o => o.Id == 4);
        Assert.True(OfficerRelations.HasRelation(ruler, first));
        Assert.True(OfficerRelations.HasRelation(ruler, second));
        Assert.True(OfficerRelations.HasRelation(first, ruler));
        Assert.True(OfficerRelations.HasRelation(second, ruler));
        Assert.Contains(new OfficerRelation(OfficerRelationKind.SwornBrother, second.Id), first.Relations!.Value);
        Assert.Contains(new OfficerRelation(OfficerRelationKind.SwornBrother, first.Id), second.Relations!.Value);
        Assert.Equal(2, ruler.Relations!.Value.Count(r => r.Kind == OfficerRelationKind.SwornBrother));
        Assert.Equal(before - 3000, engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
    }

    [Fact]
    public void SecondOathCompletesTheGroupAndBreakingRemovesBothSidesOfEachLink()
    {
        var engine = EngineWith(m => m.Replace((m.AllOfficers[4] with
        {
            OwnerId = 1, Status = OfficerStatus.Serving, SettlementId = 1
        }).WithLoyalty(1, 90)));
        Assert.True(engine.SwearBrotherhood(1, 1, 2).Accepted);
        SimulationEngineTests.Advance(engine);
        Assert.True(engine.SwearBrotherhood(1, 1, 4).Accepted);
        Assert.True(OfficerRelations.HasRelation(Person(2), Person(4)));
        Assert.Equal(100, Person(2).LoyaltyTo(1));
        SimulationEngineTests.Advance(engine);
        Assert.True(engine.BreakBrotherhood(1, 1, 2).Accepted);
        Assert.False(OfficerRelations.HasRelation(Person(1), Person(2)));
        Assert.False(OfficerRelations.HasRelation(Person(2), Person(4)));
        Assert.True(OfficerRelations.HasRelation(Person(1), Person(4)));
        Assert.Equal(95, Person(4).LoyaltyTo(1));

        OfficerState Person(int id) => engine.Snapshot.Officers.Single(person => person.Id == id);
    }

    [Fact]
    public void SwornBrotherhoodTogetherRejectsOverspendingWithoutWritingRelations()
    {
        var engine = EngineWith(m =>
        {
            m.Replace((m.AllOfficers[4] with
            {
                OwnerId = 1, Status = OfficerStatus.Serving, SettlementId = 1
            }).WithLoyalty(1, 90));
            var root = m.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1);
            m.Replace(root with { Treasury = root.Treasury with { Money = 2999 } });
        });
        var before = engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money;
        Assert.Equal(CommandRejection.KinshipFunds, engine.SwearBrotherhoodTogether(1, 1, [2, 4]).Rejection);
        Assert.Empty(engine.Snapshot.Officers.Single(o => o.Id == 1).Relations ?? []);
        Assert.Equal(before, engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
    }

    [Fact]
    public void SwornBrotherhoodAllowsMixedGroupButRejectsOverspending()
    {
        var engine = new SimulationEngine(Ready());
        Assert.True(engine.SwearBrotherhood(1, 1, 3).Accepted);
        var poor = EngineWith(m => m.Replace(m.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1) with
        { Treasury = new CorpsTreasury(1499, 1000) }));
        Assert.Equal(CommandRejection.KinshipFunds, poor.SwearBrotherhood(1, 1, 2).Rejection);
    }

    [Fact]
    public void MarriageChargesBaseLocksLoyaltyAndDoublesNextPrice()
    {
        var engine = new SimulationEngine(Ready());
        var before = engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money;
        Assert.True(engine.Marry(1, 1, 3).Accepted);
        Assert.Equal(before - 1000, engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
        var spouse = engine.Snapshot.Officers.Single(o => o.Id == 3);
        Assert.Equal(255, spouse.LoyaltyTo(1));
        Assert.True(OfficerRelations.HasRelation(engine.Snapshot.Officers.Single(o => o.Id == 1), spouse));
        // 君主本旬已行动，再娶另一人应被拒，而不是扣第二档的钱。
        Assert.NotEqual(CommandRejection.None, engine.Marry(1, 1, 5).Rejection);
    }

    [Theory]
    [InlineData(0, 3, CommandRejection.KinshipQuotaFull)]
    [InlineData(1, 1, CommandRejection.None)]
    [InlineData(7, 7, CommandRejection.None)]
    [InlineData(8, 71, CommandRejection.None)]
    [InlineData(8, 72, CommandRejection.KinshipQuotaFull)]
    public void MarriageQuotaCountsExistingSpouses(int rank, int spouseCount, CommandRejection expected)
    {
        var engine = EngineWith(mutation =>
        {
            mutation.Replace(mutation.AllForces[1] with { RankId = RankId(rank) });
            var ruler = mutation.AllOfficers[1];
            for (int index = 0; index < spouseCount; index++)
            {
                var spouse = new OfficerState(100 + index, 1, 1, new(50, 50, 50, 50), false)
                    { Status = OfficerStatus.Serving, IsFemale = true };
                (var updatedRuler, var updatedSpouse) = OfficerRelations.LinkBoth(ruler, OfficerRelationKind.Spouse, spouse);
                ruler = updatedRuler;
                mutation.AddOfficer(updatedSpouse);
            }
            mutation.Replace(ruler);
            var root = mutation.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1);
            mutation.Replace(root with { Treasury = root.Treasury with { Money = 2_000_000 } });
        }, MarriageRules());
        var before = engine.Snapshot;
        var result = engine.Marry(1, 1, 3);
        Assert.Equal(expected, result.Rejection);
        if (expected == CommandRejection.None)
        {
            Assert.Equal(spouseCount + 1, KinshipRules.SpouseCount(engine.Snapshot.Officers.Single(o => o.Id == 1)));
            uint priorMoney = before.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money;
            Assert.Equal(priorMoney - (uint)KinshipRules.MarriageCost(spouseCount),
                engine.Snapshot.Corps.Single(c => c.IsRoot && c.OwnerId == 1).Treasury.Money);
        }
        else
        {
            Assert.Equal(before.Revision, engine.Snapshot.Revision);
        }
    }

    [Fact]
    public void NonRulerCanFormFiveMemberGroupWithoutReducingSpouseLoyalty()
    {
        var engine = EngineWith(m =>
        {
            foreach (int id in new[] { 101, 102, 103, 104 }) AddRelative(m, id, false);
            var root = m.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1);
            m.Replace(root with { Treasury = root.Treasury with { Money = 10000 } });
            m.Replace((m.AllOfficers[2] with { Affinity = 0 }).WithLoyalty(1, 12));
        });
        Assert.True(engine.Marry(1, 1, 3).Accepted);
        Assert.True(engine.SwearBrotherhoodTogether(1, 2, [3, 101, 102, 103]).Accepted);
        var people = engine.Snapshot.Officers.ToDictionary(o => o.Id);
        Assert.Equal(255, people[3].Loyalty);
        Assert.True(people[2].Acted);
        Assert.Equal(0, KinshipRules.SwornCount(people[1]));
        foreach (int id in new[] { 2, 3, 101, 102, 103 }) Assert.Equal(4, KinshipRules.SwornCount(people[id]));
        Assert.False(engine.SwearBrotherhood(1, 104, 101).Accepted);
        Assert.False(engine.SwearBrotherhood(1, 101, 104).Accepted);
    }

    private static int RankId(int order) => 100 - order * 3;

    private static SimulationRules MarriageRules() => new()
    {
        Politics = new(null, Enumerable.Range(0, 9).Select(order =>
            new PeerageRule(RankId(order), order * 10, 0, 0) { IsUnranked = order == 0 }), [],
            System.Collections.Immutable.ImmutableDictionary<int, int>.Empty)
    };

    [Fact]
    public void MarriageLimitsRiseLinearlyFromThreeToSeventyTwo()
    {
        var politics = MarriageRules().Politics;
        Assert.Equal(new[] { 3, 12, 21, 30, 39, 45, 54, 63, 72 }, Enumerable.Range(0, 9)
            .Select(order => KinshipRules.MarriageSpouseLimit(politics, RankId(order))));
        Assert.Equal(3, KinshipRules.MarriageSpouseLimit(politics, null));
    }

    private static void Link(WorldMutation mutation, int firstId, OfficerRelationKind kind, int secondId)
    {
        var (first, second) = OfficerRelations.LinkBoth(mutation.AllOfficers[firstId], kind,
            mutation.AllOfficers[secondId]);
        mutation.Replace(first);
        mutation.Replace(second);
    }

    private static void AddRelative(WorldMutation mutation, int id, bool female) =>
        mutation.AddOfficer(new OfficerState(id, 1, 1, new(60, 60, 60, 60), false)
        {
            Status = OfficerStatus.Serving, IsFemale = female, Affinity = 75
        }.WithLoyalty(1, 100));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SuccessorUsesOnlyTheirOwnMarriageAndBrotherhood(bool alreadyHasFamily)
    {
        var rules = MarriageRules();
        var engine = EngineWith(mutation =>
        {
            AddRelative(mutation, 101, false);
            AddRelative(mutation, 102, true);
            AddRelative(mutation, 103, true);
            Link(mutation, 1, OfficerRelationKind.SwornBrother, 101);
            Link(mutation, 1, OfficerRelationKind.Spouse, 3);
            if (alreadyHasFamily)
            {
                Link(mutation, 2, OfficerRelationKind.Spouse, 102);
                Link(mutation, 2, OfficerRelationKind.SwornBrother, 101);
            }
            mutation.SetSimulation(mutation.Simulation with
            {
                VirtualChildren = [Child(KinshipRules.CurrentXun(mutation.Clock), mentorId: 2)]
            });
            OfficerDeath.Resolve(mutation, 1, OfficerDeathCause.Natural, rules, [], false, successorId: 2);
        }, rules);
        var ruler = engine.Snapshot.Officers.Single(o => o.Id == 2);
        Assert.Equal(2, engine.Snapshot.Forces.Single(f => f.Id == 1).LeaderId);
        var child = Assert.Single(engine.Snapshot.Simulation.VirtualChildren);
        Assert.Equal(1, child.FatherId);
        Assert.Equal(3, child.MotherId);
        Assert.Equal(alreadyHasFamily ? 1 : 0, KinshipRules.SwornCount(ruler));
        Assert.Equal(alreadyHasFamily ? 1 : 0, KinshipRules.SpouseCount(ruler));
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.Marry(1, 2, 3).Rejection);
        Assert.Equal(CommandRejection.None,
            engine.Marry(1, 2, 103).Rejection);
    }

    [Fact]
    public void DeathFreesMarriageAndOathSlotsWithoutRemovingOtherRelationships()
    {
        var rules = MarriageRules();
        var engine = EngineWith(mutation =>
        {
            AddRelative(mutation, 101, false);
            AddRelative(mutation, 102, true);
            AddRelative(mutation, 103, false);
            Link(mutation, 1, OfficerRelationKind.Spouse, 3);
            Link(mutation, 1, OfficerRelationKind.SwornBrother, 2);
            Link(mutation, 1, OfficerRelationKind.SwornBrother, 101);
            Link(mutation, 2, OfficerRelationKind.SwornBrother, 101);
            OfficerDeath.Resolve(mutation, 3, OfficerDeathCause.Natural, rules, [], false);
            Assert.Equal(2, KinshipRules.SwornCount(mutation.AllOfficers[1]));
            OfficerDeath.Resolve(mutation, 101, OfficerDeathCause.Natural, rules, [], false);
            var root = mutation.AllCorps.Values.Single(c => c.IsRoot && c.OwnerId == 1);
            mutation.Replace(root with { Treasury = root.Treasury with { Money = 20_000 } });
        }, rules);
        var ruler = engine.Snapshot.Officers.Single(o => o.Id == 1);
        Assert.Equal(1, KinshipRules.SwornCount(ruler));
        Assert.True(KinshipRules.HasRelation(ruler, OfficerRelationKind.Spouse, 3));
        var marriage = engine.Marry(1, 1, 102);
        Assert.True(marriage.Accepted);
        Assert.Equal(2000, Assert.Single(marriage.Events.OfType<MarriageFormedEvent>()).Cost);
        SimulationEngineTests.Advance(engine);
        Assert.True(engine.SwearBrotherhood(1, 1, 103).Accepted);
    }

    [Fact]
    public void SelfOathIsRejectedWithoutChangingTheTreasuryOrRulerAction()
    {
        var engine = new SimulationEngine(Ready());
        var before = engine.Snapshot;
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.SwearBrotherhood(1, 1, 1).Rejection);
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.SwearBrotherhoodTogether(1, 1, [2, 1]).Rejection);
        Assert.Equal(before.Corps.ToArray(), engine.Snapshot.Corps.ToArray());
        Assert.Equal(before.Officers.ToArray(), engine.Snapshot.Officers.ToArray());
    }

    [Theory]
    [InlineData(false, 0, 80)]
    [InlineData(false, 2, 76)]
    [InlineData(true, 0, 300)]
    [InlineData(true, 2, 296)]
    public void PregnancyChanceUsesTheChosenBaselineAndExistingChildReduction(bool enhanced, int children, int expected)
    {
        Assert.Equal(expected, KinshipRules.PregnancyChancePermille(enhanced, children));
    }

    [Fact]
    public void MarriagePriceIncreasesLinearlyWithoutWrapping()
    {
        Assert.Equal(1000, KinshipRules.MarriageCost(0));
        Assert.Equal(2000, KinshipRules.MarriageCost(1));
        Assert.Equal(3000, KinshipRules.MarriageCost(2));
        Assert.Equal(108000, KinshipRules.MarriageCost(107));
        Assert.Equal(int.MaxValue, KinshipRules.MarriageCost(int.MaxValue));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(2, 4)]
    [InlineData(2, 7)]
    public void PendingBirthBlocksAdvanceAndInheritsUniqueParentTactics(int minimum, int poolSize)
    {
        var expected = Enumerable.Range(0, poolSize).ToArray();
        var engine = EngineWith(m =>
        {
            m.Replace(m.AllOfficers[1] with { LearnedTactics = [.. expected.Take(3)] });
            m.Replace(m.AllOfficers[3] with { LearnedTactics = [.. expected.Skip(1)] });
            m.SetSimulation(m.Simulation with
            {
                LastKinshipXun = KinshipRules.CurrentXun(m.Clock) - 1,
                Pregnancies = [new PregnancyRecord(1, 1, 1, 3, KinshipRules.CurrentXun(m.Clock) - 26, 26,
                    PregnancyRecord.CareRest, false)]
            });
        });
        SimulationEngineTests.Advance(engine);
        var child = engine.Snapshot.Simulation.VirtualChildren.Single();
        Assert.Equal(expected, child.CandidateTactics);
        Assert.InRange(child.LearnedTactics.Length, minimum, Math.Min(6, poolSize));
        Assert.Equal(child.LearnedTactics.Length, child.LearnedTactics.Distinct().Count());
        Assert.All(child.LearnedTactics, id => Assert.Contains(id, expected));
        Assert.False(child.Named);
        Assert.False(child.IsWeak);
        Assert.True(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));
        Assert.Equal(CommandRejection.InvalidChildName, engine.NameChild(1, child.Id, "").Rejection);
        Assert.Equal(CommandRejection.InvalidChildName, engine.NameChild(1, child.Id, "孟德三").Rejection);
        Assert.True(engine.NameChild(1, child.Id, "操").Accepted);
        var named = engine.Snapshot.Simulation.VirtualChildren.Single();
        Assert.True(named.Named);
        Assert.Equal("曹操", named.FullName);
        Assert.Contains(named.Talent, Enum.GetValues<KinshipTalentType>());
        Assert.False(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));

        Assert.StartsWith("kinship/baby/", named.PortraitKey);
        Assert.True(engine.ChooseChildMentor(1, named.Id, 1, 0).Accepted);
        var learning = Assert.Single(engine.Snapshot.Simulation.VirtualChildren);
        Assert.Equal(0, learning.GrowthSteps);
        Assert.Equal(1, learning.MentorId);
        Assert.Equal(named.PortraitKey, learning.PortraitKey);

        SimulationEngineTests.Advance(engine);
        var nextXun = Assert.Single(engine.Snapshot.Simulation.VirtualChildren);
        Assert.Equal(0, nextXun.GrowthSteps);
        Assert.DoesNotContain("/baby/", nextXun.PortraitKey);
    }

    [Fact]
    public void DailyPlaybackPublishesNamingOnlyAfterReturningToAStableXun()
    {
        var engine = EngineWith(m => m.SetSimulation(m.Simulation with
        {
            Pregnancies = [new PregnancyRecord(1, 1, 1, 3, KinshipRules.CurrentXun(m.Clock) - 26,
                26, PregnancyRecord.CareNormal, false)]
        }));
        engine.EndControl(new("player"));
        engine.EndControl(new("ai"));
        for (int day = 0; day < 9; day++)
        {
            engine.AdvanceDay();
            Assert.False(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));
        }
        var finalDay = engine.AdvanceDay();
        Assert.Equal(SimulationBoundary.Stable, finalDay.Snapshot.Simulation.Boundary);
        var birth = Assert.Single(finalDay.Events.OfType<ChildBornEvent>());
        Assert.True(engine.NameChild(1, birth.ChildId, "宁").Accepted);
    }

    [Fact]
    public void FinalTeachingChoiceIsLearnedBeforeTheChildEntersTheRoster()
    {
        var engine = EngineWith(m => m.SetSimulation(m.Simulation with
        {
            VirtualChildren = [Child(KinshipRules.CurrentXun(m.Clock) - 13, 2) with
            {
                Named = true, GrowthSteps = 9, PendingTacticChoices = [101, 102]
            }]
        }));
        Assert.DoesNotContain(engine.Snapshot.Officers, person => person.Id == 90);
        var result = engine.ChooseChildTactic(1, 90, 102);
        Assert.True(result.Accepted);
        Assert.Contains(result.Events, e => e is ChildAdultEvent);
        Assert.Contains(102, engine.Snapshot.Officers.Single(person => person.Id == 90).LearnedTactics);
        Assert.False(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));
    }

    [Fact]
    public void ConceptionPrefersChildlessThenFewerChildrenThenFirstMarriageAmongEligibleSpouses()
    {
        var world = Ready();
        var m = world.BeginMutation();
        var ruler = m.AllOfficers[1] with { Relations = [new(OfficerRelationKind.Spouse, 3), new(OfficerRelationKind.Spouse, 2)] };
        m.Replace(ruler);
        m.Replace(m.AllOfficers[2] with { IsFemale = true });
        Assert.Equal(3, KinshipPregnancy.ChooseMother(m, ruler, 1)?.Id);
        var child = Child(KinshipRules.CurrentXun(m.Clock) - 9, 1) with { MotherId = 3 };
        m.SetSimulation(m.Simulation with { VirtualChildren = [child] });
        Assert.Equal(2, KinshipPregnancy.ChooseMother(m, ruler, 1)?.Id);
        m.SetSimulation(m.Simulation with { VirtualChildren = [child, child with { Id = 91, MotherId = 2 }] });
        Assert.Equal(3, KinshipPregnancy.ChooseMother(m, ruler, 1)?.Id);
        m.SetSimulation(m.Simulation with { VirtualChildren = [child, child with { Id = 91, MotherId = 2 }, child with { Id = 92 }] });
        Assert.Equal(2, KinshipPregnancy.ChooseMother(m, ruler, 1)?.Id);
        // 地点不参与判断：配偶在别的城、君主出征在外都照样合格（同城限制不是设计本意，2026-12-12 去掉）。
        m.Replace(m.AllOfficers[2] with { SettlementId = 2 });
        Assert.Equal(2, KinshipPregnancy.ChooseMother(m, ruler, 1)?.Id);
        Assert.Equal(2, KinshipPregnancy.ChooseMother(m, ruler with { SettlementId = null }, 1)?.Id);
        // 两位配偶都被俘时没有候选人。
        m.Replace(m.AllOfficers[2] with { Status = OfficerStatus.Captive });
        m.Replace(m.AllOfficers[3] with { Status = OfficerStatus.Captive });
        Assert.Null(KinshipPregnancy.ChooseMother(m, ruler, 1));
    }

    [Fact]
    public void ChoosePortraitUsesFourSlotsPerCategoryBeforeReturningNull()
    {
        var world = Ready();
        var mutation = world.BeginMutation();
        int xun = KinshipRules.CurrentXun(mutation.Clock);
        var children = new List<VirtualChildRecord>();
        int id = 900;
        foreach (KinshipPortraitCategory category in Enum.GetValues<KinshipPortraitCategory>())
            for (int slot = 0; slot < KinshipBirth.PortraitSlotsPerCategory; slot++)
                children.Add(Child(xun - 20, 2) with { Id = id++, Category = category, PortraitSlot = slot });
        mutation.SetSimulation(mutation.Simulation with { VirtualChildren = [.. children] });
        var father = mutation.AllOfficers[1];
        var mother = mutation.AllOfficers[3];
        Assert.Null(KinshipBirth.ChoosePortrait(mutation, 1, father, mother));

        var removed = children.Single(c => c.Category == KinshipPortraitCategory.MartialMale && c.PortraitSlot == 2);
        mutation.SetSimulation(mutation.Simulation with { VirtualChildren = [.. children.Where(c => c.Id != removed.Id)] });
        var chosen = KinshipBirth.ChoosePortrait(mutation, 1, father, mother);
        Assert.NotNull(chosen);
        Assert.Equal(KinshipPortraitCategory.MartialMale, chosen!.Value.Category);
        Assert.Equal(2, chosen.Value.Slot);
    }

    [Fact]
    public void ChildPortraitCanBeChangedWithinTheChildPoolsOnly()
    {
        var engine = EngineWith(m =>
        {
            int xun = KinshipRules.CurrentXun(m.Clock);
            m.SetSimulation(m.Simulation with
            {
                VirtualChildren = [Child(xun - 5, 2) with { PortraitKey = "kinship/baby/male" }]
            });
        });
        const int childId = 90;
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.ChooseChildPortrait(1, childId, 891).Rejection);
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.ChooseChildPortrait(1, childId, 1004).Rejection);
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.ChooseChildPortrait(1, childId, 786).Rejection);
        Assert.Equal(CommandRejection.NoPendingChild, engine.ChooseChildPortrait(2, childId, 950).Rejection);

        var result = engine.ChooseChildPortrait(1, childId, 950);
        Assert.True(result.Accepted);
        Assert.Contains(result.Events, e => e is ChildPortraitChangedEvent changed &&
            changed.ChildId == childId && changed.PortraitKey == "portrait/950");
        Assert.Equal("portrait/950", engine.Snapshot.Simulation.VirtualChildren.Single(c => c.Id == childId).PortraitKey);

        // 手动立绘在下一旬开始培养时不被血统池覆盖。
        SimulationEngineTests.Advance(engine);
        Assert.Equal("portrait/950", engine.Snapshot.Simulation.VirtualChildren.Single(c => c.Id == childId).PortraitKey);
        Assert.True(engine.ChooseChildPortrait(1, childId, 1003).Accepted);
        Assert.Equal("portrait/1003", engine.Snapshot.Simulation.VirtualChildren.Single(c => c.Id == childId).PortraitKey);

        var unnamed = EngineWith(m =>
        {
            int xun = KinshipRules.CurrentXun(m.Clock);
            m.SetSimulation(m.Simulation with
            {
                VirtualChildren = [Child(xun - 5, 2) with { Named = false, PortraitKey = "kinship/baby/male" }]
            });
        });
        Assert.Equal(CommandRejection.NoPendingChild, unnamed.ChooseChildPortrait(1, childId, 950).Rejection);
    }

    [Fact]
    public void ConcurrentPregnanciesUseDistinctSpouses()
    {
        var engine = EngineWith(m =>
        {
            m.Replace(m.AllOfficers[1] with { Relations = [new(OfficerRelationKind.Spouse, 3), new(OfficerRelationKind.Spouse, 2)] });
            m.Replace(m.AllOfficers[2] with { IsFemale = true, Relations = [new(OfficerRelationKind.Spouse, 1)] });
            m.Replace(m.AllOfficers[3] with { Relations = [new(OfficerRelationKind.Spouse, 1)] });
            m.SetSimulation(m.Simulation with { VirtualChildren = [Child(KinshipRules.CurrentXun(m.Clock) - 9, 1)] });
        });
        Assert.True(engine.SetPregnancyChanceDebug(1000));
        var started = Assert.Single(SimulationEngineTests.Advance(engine).Events.OfType<PregnancyStartedEvent>());
        Assert.Equal(2, started.MotherId);
        Assert.Equal(3, Assert.Single(SimulationEngineTests.Advance(engine).Events.OfType<PregnancyStartedEvent>()).MotherId);
        Assert.Empty(SimulationEngineTests.Advance(engine).Events.OfType<PregnancyStartedEvent>());
        Assert.Equal(2, engine.Snapshot.Simulation.Pregnancies.Count(p => !p.Completed));
    }

    // 旬首那一刻边界通常还挂着别的待决（决斗、狙击、民情），答完才落地成 Stable；调度只按 Stable 判会把
    // 怀孕与培养整旬吞掉——2 号存档 54 旬里只掷过 1 次就是这个原因。
    [Fact]
    public void KinshipTickRunsWhenTheXunOpensOnAnotherPendingDecision()
    {
        var world = Ready();
        var mutation = world.BeginMutation();
        var (father, mother) = OfficerRelations.LinkBoth(mutation.AllOfficers[1], OfficerRelationKind.Spouse, mutation.AllOfficers[3]);
        mutation.Replace(father);
        mutation.Replace(mother);
        int xun = KinshipRules.CurrentXun(mutation.Clock);
        mutation.SetSimulation(mutation.Simulation with
        {
            VirtualChildrenEnabled = true, Boundary = SimulationBoundary.AwaitingDecision, PregnancyChanceDebugPermille = 1000
        });
        List<DomainEvent> events = [];
        KinshipXun.Process(mutation, events, null);
        world.Commit(mutation);
        var simulation = world.CreateSnapshot().Simulation;
        Assert.Equal(xun, simulation.LastKinshipXun);
        Assert.Single(simulation.Pregnancies.Where(pregnancy => !pregnancy.Completed));
        Assert.Single(events.OfType<PregnancyStartedEvent>());
    }

    [Fact]
    public void ChildTeachingUsesTheSharedSuccessAndFailureRolls()
    {
        var tactics = new Dictionary<int, TacticRule>
        {
            [0] = new(0, 0, TacticEffect.Martial, 10, 1, 100, true, false, [])
        };

        bool succeeded = false, failed = false;
        for (ulong seed = 0; seed < 128 && !(succeeded && failed); seed++)
        {
            var world = Ready().BeginMutation();
            int xun = KinshipRules.CurrentXun(world.Clock);
            var child = Child(xun - 4, mentorId: 2) with { GrowthSteps = 1, PendingTeaching = new(1, [7]) };
            world.SetSimulation(world.Simulation with { VirtualChildren = [child] });
            world.SetRandomStreamState($"child-training/{child.Id}", seed);
            List<DomainEvent> events = [];
            var learned = TraineeTeaching.Settle(world, events, child.Id, 7, tactics);
            var trained = Assert.Single(world.Simulation.VirtualChildren);
            Assert.Empty(world.Simulation.Trainees);
            if (!learned.IsEmpty)
            {
                succeeded = true;
                Assert.Equal(0, Assert.Single(trained.LearnedTactics));
                Assert.Equal(0, Assert.Single(events.OfType<TraineeTacticLearnedEvent>()).TacticId);
                Assert.True(trained.Proficiencies[0] > 0);
                Assert.True(trained.Current.War > child.Current.War);
            }
            else
            {
                failed = true;
                Assert.Empty(trained.LearnedTactics);
                Assert.Equal(child.Current, trained.Current);
            }
        }
        Assert.True(succeeded && failed);
    }

    [Fact]
    public void DebugSelectsEachChildTrainingEventTheNextXunWithoutMovingTheTeachingDate()
    {
        foreach (int id in TrainingEventDebug.ChildEvents)
        {
            var engine = EngineWith(m =>
            {
                m.Replace(m.AllOfficers[1] with { LearnedTactics = [2, 7, 14] });
                m.Replace(m.AllOfficers[3] with { LearnedTactics = [2, 3, 9] });
                m.SetSimulation(m.Simulation with
                {
                    VirtualChildren = [Child(KinshipRules.CurrentXun(m.Clock), mentorId: 2) with
                    {
                        Injury = 1, LearnedTactics = [2]
                    }]
                });
            });
            var initial = engine.Snapshot.Simulation.VirtualChildren.Single();
            Assert.True(engine.SetTrainingEventDebug(child: true, officerId: 90, eventId: id));
            var advanced = SimulationEngineTests.Advance(engine);

            var child = engine.Snapshot.Simulation.VirtualChildren.Single();
            Assert.Equal(0, child.GrowthSteps);
            Assert.Equal(initial.Current, child.Current);
            Assert.Equal(id.ToString(), Assert.Single(child.EventLog));
            if (id != 25)
                Assert.Equal(id, Assert.Single(advanced.Events.OfType<ChildTrainingEvent>()).EventId);
            Assert.Null(child.PendingTeaching); // This fixture has no military rulebook.
            Assert.Equal(new[] { 2 }, child.LearnedTactics.ToArray());
            Assert.Null(engine.Snapshot.Simulation.ChildTrainingDebug);
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1000, true)]
    public void PregnancyDebugChangesOnlyTheRoll(int permille, bool pregnancy)
    {
        var engine = new SimulationEngine(Ready());
        Assert.False(engine.SetPregnancyChanceDebug(-1));
        Assert.False(engine.SetPregnancyChanceDebug(1001));
        Assert.True(engine.SetPregnancyChanceDebug(permille));
        Assert.Empty(SimulationEngineTests.Advance(engine).Events.OfType<PregnancyStartedEvent>());
        Assert.True(engine.Marry(1, 1, 3).Accepted);
        Assert.Equal(pregnancy, SimulationEngineTests.Advance(engine).Events.OfType<PregnancyStartedEvent>().Any());
        Assert.True(engine.SetPregnancyChanceDebug(null));
        Assert.Null(engine.Snapshot.Simulation.PregnancyChanceDebugPermille);
    }

    [Fact]
    public void CustomCalendarKeepsExistingChildScheduleAndRejectsImpossibleLessons()
    {
        var periods = new FamilyPeriods { Adult = 36, Opening = 4, Interval = 3, Pregnancy = 12, Recovery = 6, Trainee = 18 };
        var child = Child(50, 2) with { Periods = periods, GrowthSteps = 8 };
        Assert.Equal(78, KinshipTraining.NextTeachingXun(child));
        Assert.Equal(86, KinshipTraining.AdultXun(child));
        Assert.False((periods with { Adult = 28 }).Valid);
        Assert.True(periods.Valid);
        Assert.Equal(108, KinshipTraining.AdultXun(0, KinshipAdultPreset.ThreeYears));
    }

    [Fact]
    public void PregnancyKeepsItsDurationAcrossSettingsChanges()
    {
        var engine = EngineWith(m =>
        {
            Link(m, 1, OfficerRelationKind.Spouse, 3);
            m.SetSimulation(m.Simulation with { CustomPeriods = new FamilyPeriods { Pregnancy = 3 } });
        });
        Assert.True(engine.SetPregnancyChanceDebug(1000));
        SimulationEngineTests.Advance(engine);
        Assert.Equal(3, Assert.Single(engine.Snapshot.Simulation.Pregnancies).Duration);
        engine.SetPkSettings(false, false, false, true, true, true, true, KinshipAdultPreset.ThreeYears,
            periods: new FamilyPeriods { Pregnancy = 12 });
        for (int i = 0; i < 2; i++) Assert.Empty(SimulationEngineTests.Advance(engine).Events.OfType<ChildBornEvent>());
        Assert.Single(SimulationEngineTests.Advance(engine).Events.OfType<ChildBornEvent>());
    }

    [Fact]
    public void NineTeachingXunOnlyGrowAndAdultEntersOfficerList()
    {
        var engine = EngineWith(m => m.SetSimulation(m.Simulation with
        {
            LastKinshipXun = KinshipRules.CurrentXun(m.Clock) - 1,
            VirtualChildren = [Child(KinshipRules.CurrentXun(m.Clock) - 4, mentorId: 2)]
        }));
        SimulationEngineTests.Advance(engine);
        var grown = engine.Snapshot.Simulation.VirtualChildren.Single();
        Assert.Equal(1, grown.GrowthSteps);
        Assert.True(KinshipBirth.AbilitySum(grown.Current) >= KinshipBirth.AbilitySum(grown.Initial));
        Assert.False(grown.IsAdult);

        var adult = EngineWith(m => m.SetSimulation(m.Simulation with
        {
            LastKinshipXun = KinshipRules.CurrentXun(m.Clock) - 1,
            VirtualChildren = [Child(KinshipRules.CurrentXun(m.Clock) - 13, mentorId: 2)]
        }));
        SimulationEngineTests.Advance(adult);
        var person = adult.Snapshot.Officers.Single(o => o.Id == 90);
        Assert.Equal(OfficerStatus.Serving, person.Status);
        Assert.Equal(1, person.OwnerId);
        Assert.Equal(255, person.LoyaltyTo(1));
        Assert.Equal(1, person.ParentId);
    }

    [Fact]
    public void DisabledSwitchesStopNewActionsButKeepExistingRelations()
    {
        var engine = new SimulationEngine(Ready());
        engine.SetKinshipSettings(true, false, false, false, KinshipAdultPreset.OneXun);
        Assert.Equal(CommandRejection.KinshipDisabled, engine.SwearBrotherhood(1, 1, 2).Rejection);
        Assert.Equal(CommandRejection.KinshipDisabled, engine.Marry(1, 1, 3).Rejection);
        engine.SetKinshipSettings(true, true, true, true, KinshipAdultPreset.TwelveXun);
        Assert.Equal(KinshipAdultPreset.TwelveXun, engine.Snapshot.Simulation.AdultPreset);
    }

    [Fact]
    public void TalentAndInitialTableFollowTheDesignPercentages()
    {
        Assert.Equal(300, KinshipBirth.TalentFor(400, 0, 100, false));
        Assert.Equal(255, KinshipBirth.TalentFor(400, 0, 100, true));
        var advisor = KinshipBirth.InitialForTalent(KinshipTalentType.Advisor, 100);
        Assert.Equal(13, advisor.Leadership);
        Assert.Equal(5, advisor.War);
        Assert.Equal(20, advisor.Intelligence);
        Assert.Equal(12, advisor.Politics);
        var capped = KinshipBirth.CapForTest(150, 90, 90, 90);
        Assert.InRange(capped.War, 0, 100);
        Assert.InRange(capped.Intelligence, 0, 100);
        Assert.InRange(capped.Politics, 0, 100);
        Assert.InRange(capped.Leadership, 0, 100);
        Assert.Equal(400, KinshipBirth.AbilitySum(capped));
    }

    [Fact]
    public void ChildTalentIsInfluencedByParentsAbilities()
    {
        Assert.Equal((60, 120), KinshipBirth.TalentFactorRange(0, 0));
        var (lowMinimum, lowMaximum) = KinshipBirth.TalentFactorRange(100, 100);
        var (highMinimum, highMaximum) = KinshipBirth.TalentFactorRange(400, 400);
        Assert.True(highMinimum > lowMinimum && highMaximum > lowMaximum);

        // 武力/统率突出的父母更容易生出猛将/帅才；智力/政治突出的父母更容易生出谋士/能吏。
        var martial = new OfficerAbilities(100, 10, 10, 80);
        var martialWeights = KinshipBirth.TalentWeights(martial, martial);
        Assert.True(martialWeights[(int)KinshipTalentType.Warrior] > martialWeights[(int)KinshipTalentType.Advisor]);
        Assert.True(martialWeights[(int)KinshipTalentType.Commander] > martialWeights[(int)KinshipTalentType.Administrator]);
        var civil = new OfficerAbilities(10, 100, 100, 20);
        var civilWeights = KinshipBirth.TalentWeights(civil, civil);
        Assert.True(civilWeights[(int)KinshipTalentType.Advisor] > civilWeights[(int)KinshipTalentType.Commander]);
        Assert.True(civilWeights[(int)KinshipTalentType.Administrator] > civilWeights[(int)KinshipTalentType.Warrior]);
    }

    [Fact]
    public void GenericForceFixesTwoOfFourImagesPerCategory()
    {
        var world = Ready();
        var mutation = world.BeginMutation();
        var state = KinshipRules.EnsureForce(mutation, 1, mutation.AllOfficers[1]);
        Assert.InRange(state.GenericMartialMale, 0, 2);
        Assert.InRange(state.GenericMartialFemale, 0, 2);
        Assert.InRange(state.GenericCivilMale, 0, 2);
        Assert.InRange(state.GenericCivilFemale, 0, 2);
        Assert.Equal(0, state.GenericMartialMale % 2);
        Assert.Equal(0, state.GenericMartialFemale % 2);
        Assert.Equal(0, state.GenericCivilMale % 2);
        Assert.Equal(0, state.GenericCivilFemale % 2);
        var again = KinshipRules.EnsureForce(mutation, 1, mutation.AllOfficers[1]);
        Assert.Equal(state, again);
    }

    [Fact]
    public void PrenatalCareIsDisabledInThisVersion()
    {
        var engine = EngineWith(m => m.SetSimulation(m.Simulation with
        {
            Pregnancies = [new PregnancyRecord(7, 1, 1, 3, KinshipRules.CurrentXun(m.Clock) - 6, 6,
                PregnancyRecord.CareUndecided, false)]
        }));
        Assert.False(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));
        var result = engine.ChoosePrenatalCare(1, 7, true);
        Assert.Equal(CommandRejection.KinshipDisabled, result.Rejection);
        Assert.False(engine.Snapshot.Officers.Single(o => o.Id == 3).Acted);
        Assert.Equal(PregnancyRecord.CareUndecided,
            engine.Snapshot.Simulation.Pregnancies.Single().CareChoice);
    }

    [Fact]
    public void PendingTacticChoiceBlocksAdvanceUntilSelected()
    {
        var engine = EngineWith(m => m.SetSimulation(m.Simulation with
        {
            VirtualChildren = [Child(KinshipRules.CurrentXun(m.Clock) - 4, mentorId: 2) with
            {
                Named = true, PendingTacticChoices = [101, 102, 103, 104]
            }]
        }));
        Assert.True(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));
        Assert.Equal(CommandRejection.InvalidKinshipTarget, engine.ChooseChildTactic(1, 90, 999).Rejection);
        Assert.True(engine.ChooseChildTactic(1, 90, 102).Accepted);
        var child = engine.Snapshot.Simulation.VirtualChildren.Single();
        Assert.Contains(102, child.LearnedTactics);
        Assert.True(child.PendingTacticChoices.IsDefaultOrEmpty);
        Assert.False(KinshipXun.BlocksAdvance(engine.Snapshot.Simulation));
    }

    [Fact]
    public void DiagnosticNaturalDeathRunsNormalSuccessionAndClearsMarriageSlots()
    {
        var engine = new SimulationEngine(Ready());
        Assert.True(engine.Marry(1, 1, 3).Accepted);
        var result = engine.DiagnosticRulerNaturalDeath(1);
        Assert.True(result.Accepted);
        Assert.Contains(result.Events, fact => fact is OfficerDiedEvent { OfficerId: 1, Cause: OfficerDeathCause.Natural });
        var successor = engine.Snapshot.Forces.Single(force => force.Id == 1).LeaderId;
        Assert.NotNull(successor);
        Assert.NotEqual(1, successor);
        var ruler = engine.Snapshot.Officers.Single(person => person.Id == successor);
        var living = engine.Snapshot.Officers.Where(person => person.Status != OfficerStatus.Dead).Select(person => person.Id);
        Assert.DoesNotContain(ruler.Relations ?? [], relation =>
            relation.Kind == OfficerRelationKind.Spouse && living.Contains(relation.OtherId));
    }

    [Fact]
    public void RetiredTraineeIdsStayReservedAndExhaustionDoesNotWrap()
    {
        var world = Ready();
        var mutation = world.BeginMutation();
        int trainee = OfficerIdentityRanges.Trainee;
        mutation.AddTrainee(new(trainee, 1));
        mutation.RemoveTrainee(trainee);
        Assert.Equal(trainee + 1, KinshipRules.NextTraineeOfficerId(mutation.Simulation, []));
        Assert.Equal(OfficerIdentityRanges.Child, KinshipRules.ReserveNextOfficerId(mutation));
        var exhausted = mutation.Simulation with { NextTraineeOfficerId = trainee + OfficerIdentityRanges.RangeSize };
        Assert.Null(KinshipRules.NextTraineeOfficerId(exhausted, [int.MaxValue]));
    }

    [Fact]
    public void PendingChildUsesItsPlayerSeatAndDoesNotBlockWhenThatSeatIsHandedOver()
    {
        var world = Ready().CreateSnapshot();
        var initial = world.Simulation;
        var child = Child(KinshipRules.CurrentXun(world.Clock), 2) with { ForceId = 2, Named = false };
        var held = initial with
        {
            Controls = [new("player", 1, ControllerKind.Player), new("player", 2, ControllerKind.Player)],
            VirtualChildren = [child]
        };
        Assert.Equal(2, Assert.Single(KinshipXun.PendingDecisions(held, preferredForce: 1)).ForceId);
        Assert.True(KinshipXun.BlocksAdvance(held));
        Assert.False(KinshipXun.BlocksAdvance(held with
        {
            Controls = [new("player", 1, ControllerKind.Player), new("ai:2", 2, ControllerKind.Automatic)]
        }));
    }

    [Fact]
    public void OpeningSpouseStartsPregnancyWithoutANewMarriageCommand()
    {
        var engine = EngineWith(world =>
        {
            var (father, mother) = OfficerRelations.LinkBoth(world.AllOfficers[1], OfficerRelationKind.Spouse, world.AllOfficers[3]);
            world.Replace(father);
            world.Replace(mother);
        });
        Assert.Empty(engine.Snapshot.Simulation.KinshipForces);
        Assert.True(engine.SetPregnancyChanceDebug(1000));
        var pregnancy = Assert.Single(SimulationEngineTests.Advance(engine).Events.OfType<PregnancyStartedEvent>());
        Assert.Equal(3, pregnancy.MotherId);
        Assert.Single(engine.Snapshot.Simulation.KinshipForces);
    }

    private static VirtualChildRecord Child(int bornXun, int mentorId) => new(90, 1, 1, 3, "曹", "操", false,
        KinshipTalentType.Warrior, KinshipPortraitCategory.MartialMale, 0, "kinship/0/0/0", 345,
        new OfficerAbilities(52, 17, 17, 52), new OfficerAbilities(52, 17, 17, 52), 0, bornXun,
        KinshipAdultPreset.OneXun, mentorId, 0, [], [], 75, 0, 7, false, true, false, []);
}
