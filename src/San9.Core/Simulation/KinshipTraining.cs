using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>子女的 9 个教导旬与成年。预设只改间隔，不改成长总量。</summary>
public static class KinshipTraining
{
    public static int Multiplier(KinshipAdultPreset preset) => (int)preset;
    public static int OpeningXun(int bornXun, KinshipAdultPreset preset) => bornXun + 4 * Multiplier(preset);
    public static int AdultXun(int bornXun, KinshipAdultPreset preset) =>
        bornXun + (preset == KinshipAdultPreset.ThreeYears ? 108 : 13 * Multiplier(preset));
    public static int AdultXun(VirtualChildRecord child) => child.Periods is { } plan
        ? child.BornXun + plan.Adult : AdultXun(child.BornXun, child.Preset);
    public static int NextTeachingXun(VirtualChildRecord child)
    {
        var plan = child.Periods ?? FamilyPeriods.FromPreset(child.Preset);
        return child.BornXun + plan.Opening + child.GrowthSteps * plan.Interval;
    }

    public static bool HasAvailableMentor(VirtualChildRecord child, OfficerState? officer) =>
        officer is { IsServing: true } && child.MentorId == officer.Id && officer.OwnerId == child.ForceId;

    internal static bool MentorAvailable(WorldMutation world, VirtualChildRecord child) =>
        child.MentorId is int mentor && HasAvailableMentor(child, world.AllOfficers.GetValueOrDefault(mentor));

    internal static string TrainingPortraitKey(WorldMutation world, VirtualChildRecord child)
    {
        if (!child.PortraitKey.StartsWith("kinship/baby/", StringComparison.Ordinal)) return child.PortraitKey;
        var state = world.Simulation.KinshipForces.FirstOrDefault(f => f.ForceId == child.ForceId);
        int family = state?.FamilyKey ?? 0;
        int genericBase = family == 0 && state is not null
            ? KinshipBirth.GenericBase(state, child.Category) : 0;
        return KinshipBirth.PortraitKey(family, child.Category, child.PortraitSlot, genericBase);
    }

    internal static void Process(WorldMutation world, int currentXun, List<DomainEvent> events, MilitaryRulebook? military)
    {
        var debug = TrainingEventDebug.Take(world, child: true);
        var categoryTactics = TraineeProficiency.BuildCategoryTactics(military);
        foreach (var child in world.Simulation.VirtualChildren.OrderBy(c => c.BornXun).ThenBy(c => c.Id).ToArray())
        {
            if (child.IsAdult) continue;
            var working = child;
            if (child is { Named: true, MentorId: not null } && currentXun > child.BornXun &&
                child.PortraitKey.StartsWith("kinship/baby/", StringComparison.Ordinal))
            {
                working = child with { PortraitKey = TrainingPortraitKey(world, child) };
                Store(world, working);
            }
            if (working.PendingTeaching is not null)
            {
                if (world.Simulation.VirtualChildrenEnabled && KinshipPregnancy.IsPlayerForce(world, child.ForceId)) continue;
                working = working with { PendingTeaching = null };
                Store(world, working);
            }
            bool training = working.IsTraining && working.PendingTacticChoices.IsDefaultOrEmpty && MentorAvailable(world, working);
            bool scheduled = training && currentXun >= NextTeachingXun(working);
            int? forced = training && debug?.OfficerId == child.Id ? debug.EventId : null;
            if (scheduled || forced is not null)
            {
                if (scheduled) working = working with { GrowthSteps = working.GrowthSteps + 1 };
                Store(world, working);
                KinshipTrainingEvents.Resolve(world, events, TrainingStudent.Read(world, working), military, forced);
                var student = TrainingStudent.Find(world, child.Id)!;
                if (scheduled && TraineeGrowth.IsGrowthNode(student.Countdown) &&
                    student.MentorId is int teacher && world.AllOfficers.TryGetValue(teacher, out var mentor) &&
                    HasAvailableMentor(TrainingStudent.Child(world, child.Id)!, mentor))
                {
                    TraineeGrowth.ApplyStudent(world, events, student, mentor);
                    TraineeProficiency.ApplyStudent(world, events, TrainingStudent.Find(world, child.Id)!, mentor, categoryTactics);
                }
                if (scheduled)
                {
                    TraineeMidterm.ReportStudent(world, events, TrainingStudent.Find(world, child.Id)!);
                    working = TrainingStudent.Child(world, child.Id)!;
                    events.Add(new ChildGrewEvent(world.Clock, child.ForceId, child.Id, working.GrowthSteps, working.Current));
                }
                else working = TrainingStudent.Child(world, child.Id)!;
                if (working.PendingTeaching is { } menu && !KinshipPregnancy.IsPlayerForce(world, child.ForceId))
                {
                    if (military is not null) TraineeTeaching.Settle(world, events, child.Id, menu.Projects[0], military.Tactics);
                    working = TrainingStudent.Child(world, child.Id)! with { PendingTeaching = null };
                    Store(world, working);
                }
            }
            if (currentXun >= AdultXun(working)) Admit(world, working, events);
        }
    }

    internal static void Store(WorldMutation world, VirtualChildRecord child) =>
        world.SetSimulation(world.Simulation with
        {
            VirtualChildren = world.Simulation.VirtualChildren.Select(item => item.Id == child.Id ? child : item).ToImmutableArray()
        });

    internal static void Admit(WorldMutation world, VirtualChildRecord child, List<DomainEvent> events)
    {
        if (child.IsAdult || !child.Named || child.PendingTeaching is not null || !child.PendingTacticChoices.IsDefaultOrEmpty ||
            world.AllOfficers.ContainsKey(child.Id)) return;
        if (!world.Forces.TryGetValue(child.ForceId, out var force) || force.IsEliminated) return;
        var places = world.AllSettlements.Values
            .Where(s => s.OwnerId == child.ForceId && !s.IsDormant && !s.IsDestroyed && s.CanHostPersons);
        int? rulerPlace = force.LeaderId is int rulerId && world.AllOfficers.TryGetValue(rulerId, out var ruler)
            ? ruler.SettlementId : null;
        int? placement = places.OrderBy(s => s.Id != rulerPlace).ThenBy(s => s.Id)
            .Select(s => (int?)s.Id).FirstOrDefault();
        if (placement is null) return;
        var abilities = child.Current;
        int family = world.Simulation.KinshipForces.FirstOrDefault(f => f.ForceId == child.ForceId)?.FamilyKey ?? 0;
        var officer = new OfficerState(child.Id, child.ForceId, placement, abilities, Acted: false)
        {
            IsDormant = false, UnitId = null, Affinity = child.Affinity, TacticLinkBonus = 0,
            MasteredCategories = [], LearnedTactics = child.LearnedTactics.ToImmutableSortedSet(),
            EquippedTacticId = null, TacticCooldown = 0,
            TacticProficiencies = child.Proficiencies,
            StatusStartYear = world.Clock.Year, ParentId = child.FatherId,
            BloodlineId = family == 0 ? null : family,
            IsFemale = child.IsFemale, Personality = child.Personality, Injury = 0,
            Status = OfficerStatus.Serving, BirthYear = world.Clock.Year - 16,
            LifespanTier = child.LifespanTier, SuccessionPriority = 0, AppearanceYear = world.Clock.Year,
            Surname = child.Surname, Righteousness = 10, Ambition = 10, ForceFounderPriority = 0,
            IsCommander = false, ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(child.ForceId, 255)
        };
        if (child.MotherId != child.Id && world.AllOfficers.TryGetValue(child.MotherId, out var mother))
        {
            var (relatedChild, relatedMother) = OfficerRelations.LinkBoth(officer, OfficerRelationKind.MaternalKin, mother);
            officer = relatedChild;
            world.Replace(relatedMother);
        }
        world.AddOfficer(officer);
        var adult = child with { IsAdult = true, PortraitKey = TrainingPortraitKey(world, child) };
        world.SetSimulation(world.Simulation with
        {
            VirtualChildren = world.Simulation.VirtualChildren
                .Select(c => c.Id == child.Id ? adult : c).ToImmutableArray()
        });
        events.Add(new ChildAdultEvent(world.Clock, child.ForceId, child.Id, child.Id, officer.Loyalty));
    }
}
