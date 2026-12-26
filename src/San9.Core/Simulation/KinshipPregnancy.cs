using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>怀孕判定、孕期推进与临盆。只对玩家势力生效，和现有小兵培养保持同一条边界。</summary>
internal static class KinshipPregnancy
{
    internal static bool IsPlayerForce(WorldMutation world, int forceId) =>
        world.Simulation.Controls.Any(c => c.ForceId == forceId && c.Kind == ControllerKind.Player);

    internal static bool HasOpeningFamilies(WorldMutation world) =>
        world.Simulation.VirtualChildrenEnabled && EligibleRulers(world)
            .Any(ruler => (ruler.Relations ?? []).Any(relation => relation.Kind == OfficerRelationKind.Spouse));

    private static IEnumerable<OfficerState> EligibleRulers(WorldMutation world)
    {
        foreach (int forceId in world.Simulation.Controls.Where(seat => seat.Kind == ControllerKind.Player)
            .Select(seat => seat.ForceId).Distinct().Order())
            if (world.Forces.TryGetValue(forceId, out var force) && !force.IsEliminated &&
                force.LeaderId is int rulerId && world.AllOfficers.TryGetValue(rulerId, out var ruler) &&
                ruler is { Status: OfficerStatus.Ruler, IsServing: true, IsFemale: false })
                yield return ruler;
    }

    internal static void Process(WorldMutation world, int currentXun, List<DomainEvent> events, MilitaryRulebook? military)
    {
        foreach (var pregnancy in world.Simulation.Pregnancies
            .Where(p => !p.Completed).OrderBy(p => p.Id).ToArray())
        {
            if (!world.Forces.TryGetValue(pregnancy.ForceId, out var force) || force.IsEliminated)
            {
                world.SetSimulation(world.Simulation with
                {
                    Pregnancies = world.Simulation.Pregnancies
                        .Select(p => p.Id == pregnancy.Id ? p with { Completed = true } : p).ToImmutableArray()
                });
                continue;
            }
            var working = pregnancy;
            // 日推进会在同一旬调用十次；进度只在“下一旬”到达时才前进一次。
            if (working.ProgressXun < working.Duration &&
                currentXun < working.StartXun + working.ProgressXun + 1) continue;
            if (working.ProgressXun >= working.Duration)
            {
                Birth(world, working, currentXun, events, military);
                continue;
            }
            working = working with { ProgressXun = working.ProgressXun + 1 };
            world.SetSimulation(world.Simulation with
            {
                Pregnancies = world.Simulation.Pregnancies
                    .Select(p => p.Id == working.Id ? working : p).ToImmutableArray()
            });
            if (working.ProgressXun == working.Duration)
                Birth(world, working, currentXun, events, military);
        }
        // 出生、待取名都会让本旬停在“等玩家”。此时不能再掷下一次怀孕，否则同一旬会凭空多一条记录。
        if (BlocksAdvance(world.Simulation)) return;
        Conceive(world, currentXun, events);
    }

    internal static bool BlocksAdvance(SimulationState simulation) =>
        simulation.VirtualChildren.Any(child => !child.Named &&
            simulation.Controls.Any(seat => seat.ForceId == child.ForceId && seat.Kind == ControllerKind.Player));

    private static void Birth(WorldMutation world, PregnancyRecord pregnancy, int currentXun, List<DomainEvent> events, MilitaryRulebook? military)
    {
        if (world.Simulation.Pregnancies.Any(p => p.Id == pregnancy.Id && p.Completed)) return;
        var father = world.AllOfficers.GetValueOrDefault(pregnancy.FatherId);
        var mother = world.AllOfficers.GetValueOrDefault(pregnancy.MotherId);
        if (father is null || mother is null)
        {
            world.SetSimulation(world.Simulation with
            {
                Pregnancies = world.Simulation.Pregnancies
                    .Select(p => p.Id == pregnancy.Id ? p with { Completed = true } : p).ToImmutableArray()
            });
            return;
        }

        bool weak = false;
        int talentSum = KinshipBirth.TalentSum(world, father, mother, weak);
        if (KinshipRules.PeekGeneratedOfficerId(world) is null ||
            KinshipBirth.ChoosePortrait(world, pregnancy.ForceId, father, mother) is not { } chosen)
        {
            world.SetSimulation(world.Simulation with
            {
                Pregnancies = world.Simulation.Pregnancies
                    .Select(p => p.Id == pregnancy.Id ? p with { Completed = true } : p).ToImmutableArray()
            });
            return;
        }
        var initial = KinshipBirth.InitialAbilities(world, chosen.Type, talentSum);
        KinshipRules.EnsureForce(world, pregnancy.ForceId, father);
        // 出生先挂通用婴儿图；开蒙后由培养流程换成实际的家族/通用池头像。
        string babyKey = chosen.Female ? "kinship/baby/female" : "kinship/baby/male";
        var (candidateTactics, learnedTactics) = KinshipBirth.InheritTactics(world, father, mother, military);
        var child = new VirtualChildRecord(
            KinshipRules.ReserveNextOfficerId(world)!.Value, pregnancy.ForceId, pregnancy.FatherId, pregnancy.MotherId,
            father.Surname, "", chosen.Female, chosen.Type, chosen.Category, chosen.Slot,
            babyKey, talentSum,
            initial, initial, 0, currentXun, world.Simulation.AdultPreset, null, 0,
            candidateTactics, learnedTactics,
            KinshipBirth.Affinity(world, father, mother), KinshipBirth.Personality(world, father, mother),
            KinshipBirth.LifespanTier(world, father, mother), weak, false, false, [], 0, []) { Periods = world.Simulation.Periods };
        world.SetSimulation(world.Simulation with
        {
            Pregnancies = world.Simulation.Pregnancies
                .Select(p => p.Id == pregnancy.Id ? p with { Completed = true } : p).ToImmutableArray(),
            VirtualChildren = world.Simulation.VirtualChildren.Add(child)
        });
        events.Add(new ChildBornEvent(world.Clock, pregnancy.ForceId, child.Id, child.FatherId, child.MotherId,
            child.IsFemale, child.Talent, child.IsWeak, child.Named, child.Surname));
    }

    internal static OfficerState? ChooseMother(WorldMutation world, OfficerState ruler, int force)
    {
        var virtualChildren = world.Simulation.VirtualChildren;
        // Birth records already persist through adulthood. Use their dates for per-mother cooldowns.
        int now = KinshipRules.CurrentXun(world.Clock);
        var unavailable = world.Simulation.Pregnancies.Where(p => !p.Completed).Select(p => p.MotherId)
            .Concat(virtualChildren.Where(c => now - c.BornXun < (c.Periods?.Recovery ?? PregnancyRecord.RecoveryXuns)).Select(c => c.MotherId)).ToHashSet();
        var virtualIds = virtualChildren.Select(child => child.Id).ToHashSet();
        int ChildCount(OfficerState spouse) => virtualChildren.Count(child => child.MotherId == spouse.Id) +
            (spouse.Relations ?? []).Count(relation => relation.Kind == OfficerRelationKind.MaternalKin &&
                !virtualIds.Contains(relation.OtherId) &&
                world.AllOfficers.GetValueOrDefault(relation.OtherId)?.ParentId == ruler.Id);

        // 地点不参与判断：配偶在别的城任职、君主出征在外都照样合格（2026-12-12 去掉同城限制，那不是设计本意）。
        // A new marriage appends the spouse relation. Stored relationship order also gives old and preset ties
        // a deterministic ordering without inventing dates that older saves did not record.
        return (ruler.Relations ?? []).Where(relation => relation.Kind == OfficerRelationKind.Spouse)
            .Select((relation, index) => (Person: world.AllOfficers.GetValueOrDefault(relation.OtherId), Index: index))
            .Where(candidate => candidate.Person is { IsFemale: true, IsServing: true } spouse && spouse.OwnerId == force)
            .Where(candidate => !unavailable.Contains(candidate.Person!.Id) && ChildCount(candidate.Person!) < world.Simulation.ChildrenPerSpouse)
            .OrderBy(candidate => ChildCount(candidate.Person!)).ThenBy(candidate => candidate.Index)
            .Select(candidate => candidate.Person).FirstOrDefault();
    }

    private static void Conceive(WorldMutation world, int currentXun, List<DomainEvent> events)
    {
        if (!world.Simulation.VirtualChildrenEnabled) return;
        foreach (var ruler in EligibleRulers(world))
        {
            if (ruler.OwnerId is not int force) continue;
            int rulerId = ruler.Id;
            var existing = world.Simulation.KinshipForces.FirstOrDefault(f => f.ForceId == force);
            if (existing?.NextConceptionXun > currentXun) continue;
            int active = world.Simulation.Pregnancies.Count(p => p.ForceId == force && !p.Completed);
            int children = world.Simulation.VirtualChildren.Count(c => c.ForceId == force);
            if (active >= world.Simulation.MaxConcurrentPregnancies || children + active >= KinshipRules.MaxChildrenPerForce) continue;
            var mother = ChooseMother(world, ruler, force);
            if (mother is null) continue;
            existing ??= KinshipRules.EnsureForce(world, force, ruler);
            // 每对合格夫妇每旬至多经过一次本势力概率判定。
            KinshipRules.UpdateForce(world, existing with { NextConceptionXun = currentXun + 1 });
            int chance = world.Simulation.PregnancyChanceDebugPermille ??
                KinshipRules.PregnancyChancePermille(world.Simulation.EnhancedPregnancyChance, children);
            if ((int)(world.NextRandom("kinship-conception") % 1000) >= chance) continue;
            int id = world.Simulation.NextKinshipRecordId;
            world.SetSimulation(world.Simulation with
            {
                NextKinshipRecordId = id + 1,
                Pregnancies = world.Simulation.Pregnancies.Add(
                    new PregnancyRecord(id, force, rulerId, mother.Id, currentXun, 0, PregnancyRecord.CareNormal, false)
                    { Duration = world.Simulation.Periods.Pregnancy })
            });
            events.Add(new PregnancyStartedEvent(world.Clock, force, rulerId, mother.Id, id));
        }
    }
}
