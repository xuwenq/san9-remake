using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>结义、婚姻与破誓的纯规则。所有写入都通过 WorldMutation 提交。</summary>
public static class KinshipRules
{
    public const int StandardPregnancyPercent = 8;
    public const int EnhancedPregnancyPercent = 30;

    /// <summary>每势力最多 16 个虚拟子女（含怀孕中）；对应 4 类头像 × 4 格。</summary>
    public const int MaxChildrenPerForce = 16;

    internal static int PregnancyChancePermille(bool enhanced, int children) =>
        Math.Max(0, 10 * (enhanced ? EnhancedPregnancyPercent : StandardPregnancyPercent) - children * 2);

    public const int SwornCost = 1500;
    public const int SpouseLoyalty = 255;
    public static PeerageRule? MarriageRank(PoliticalRulebook politics, int? rankId) =>
        (rankId ?? politics.InitialRankId) is int id ? politics.Ranks.GetValueOrDefault(id) : null;

    public static int MarriageSpouseLimit(PoliticalRulebook politics, int? rankId)
    {
        var rank = MarriageRank(politics, rankId);
        if (rank?.SpouseLimit is int limit) return limit;
        if (rank is null || rank.IsUnranked) return 3;
        int step = politics.Ranks.Values.Count(r => !r.IsUnranked && r.Precedence <= rank.Precedence);
        int steps = politics.Ranks.Values.Count(r => !r.IsUnranked);
        return DefaultSpouseLimit(step, steps);
    }

    public static int DefaultSpouseLimit(int step, int steps)
    {
        if (step <= 0 || steps <= 0) return 3;
        // Interpolate in groups of three, rounding a midpoint toward the higher rank.
        const int minimum = 3, maximum = 72, group = 3;
        return minimum + group * (int)Math.Round((maximum - minimum) / (double)group * step / steps, MidpointRounding.AwayFromZero);
    }

    internal static bool IsRulerSpouse(WorldMutation world, OfficerState person, int forceId) =>
        world.Forces.TryGetValue(forceId, out var force) && force.LeaderId is int ruler &&
        (HasRelation(person, OfficerRelationKind.Spouse, ruler) ||
         world.AllOfficers.TryGetValue(ruler, out var leader) && HasRelation(leader, OfficerRelationKind.Spouse, person.Id));

    public const int SwornLimit = 4;

    internal static int CurrentXun(GameClock clock) => (int)(clock.DayNumber / 10);

    public static bool IsBloodKin(OfficerState first, OfficerState second, ImmutableArray<VirtualChildRecord> children)
    {
        if (first.Id == second.Id) return false;
        if (first.ParentId == second.Id || second.ParentId == first.Id ||
            (first.ParentId is int parent && second.ParentId == parent) ||
            (first.BloodlineId is int bloodline && second.BloodlineId == bloodline)) return true;
        var firstChild = children.FirstOrDefault(child => child.Id == first.Id);
        var secondChild = children.FirstOrDefault(child => child.Id == second.Id);
        return firstChild?.MotherId == second.Id || secondChild?.MotherId == first.Id ||
            (firstChild is not null && secondChild?.MotherId == firstChild.MotherId);
    }

    internal static int AffinityDistance(int first, int second)
    {
        int distance = Math.Abs(first - second) % 150;
        return Math.Min(distance, 150 - distance);
    }

    internal static int SpouseCount(OfficerState officer) => RelationCount(officer, OfficerRelationKind.Spouse);

    internal static int SwornCount(OfficerState officer) => RelationCount(officer, OfficerRelationKind.SwornBrother);

    internal static int RelationCount(OfficerState officer, OfficerRelationKind kind) =>
        officer.Relations is { IsDefault: false } list ? list.Count(r => r.Kind == kind) : 0;

    internal static bool HasRelation(OfficerState officer, OfficerRelationKind kind, int otherId) =>
        officer.Relations is { IsDefault: false } list && list.Any(r => r.Kind == kind && r.OtherId == otherId);

    internal static OfficerState WithoutRelation(OfficerState officer, OfficerRelationKind kind, int otherId)
    {
        if (!HasRelation(officer, kind, otherId)) return officer;
        return officer with
        {
            Relations = officer.Relations!.Value.Where(r => r.Kind != kind || r.OtherId != otherId).ToImmutableArray()
        };
    }

    internal static CommandRejection ValidateRuler(WorldMutation world, int forceId, int rulerId, bool actionRequired)
    {
        if (!world.Forces.TryGetValue(forceId, out var force) || force.LeaderId != rulerId)
            return CommandRejection.NotRuler;
        if (!world.AllOfficers.TryGetValue(rulerId, out var ruler) || ruler.Status != OfficerStatus.Ruler || !ruler.IsServing)
            return CommandRejection.NotRuler;
        if (actionRequired && ruler.Acted) return CommandRejection.PersonUnavailable;
        return CommandRejection.None;
    }

    internal static KinshipForceState EnsureForce(WorldMutation world, int forceId, OfficerState ruler)
    {
        var existing = world.Simulation.KinshipForces.FirstOrDefault(f => f.ForceId == forceId);
        if (existing is not null) return existing;
        var created = KinshipForceState.Create(forceId, ruler.BloodlineId ?? 0) with
        {
            GenericMartialMale = GenericPairBase(world, "generic-martial-male"),
            GenericMartialFemale = GenericPairBase(world, "generic-martial-female"),
            GenericCivilMale = GenericPairBase(world, "generic-civil-male"),
            GenericCivilFemale = GenericPairBase(world, "generic-civil-female")
        };
        world.SetSimulation(world.Simulation with { KinshipForces = world.Simulation.KinshipForces.Add(created) });
        return created;
    }

    /// <summary>通用池每类 4 张，创建时随机固定其中相邻的两张；0 表示 0/1，2 表示 2/3。</summary>
    private static int GenericPairBase(WorldMutation world, string purpose) =>
        (int)(world.NextRandom(purpose) % 2) * 2;

    internal static KinshipForceState UpdateForce(WorldMutation world, KinshipForceState state)
    {
        var list = world.Simulation.KinshipForces;
        var next = list.Any(f => f.ForceId == state.ForceId)
            ? list.Select(f => f.ForceId == state.ForceId ? state : f).ToImmutableArray()
            : list.Add(state);
        world.SetSimulation(world.Simulation with { KinshipForces = next });
        return state;
    }

    internal static CommandRejection ValidateSwornTarget(WorldMutation world, int forceId, OfficerState ruler, OfficerState target)
    {
        if (target.OwnerId != forceId || !target.IsServing || target.Status == OfficerStatus.Captive ||
            world.IsTraveling(target.Id)) return CommandRejection.InvalidKinshipTarget;
        if (target.Id == ruler.Id) return CommandRejection.InvalidKinshipTarget;
        if (IsBloodKin(ruler, target, world.Simulation.VirtualChildren)) return CommandRejection.InvalidKinshipTarget;
        if (HasRelation(ruler, OfficerRelationKind.SwornBrother, target.Id)) return CommandRejection.KinshipAlreadyExists;
        if (SwornCount(ruler) >= SwornLimit || SwornCount(target) != 0) return CommandRejection.KinshipQuotaFull;
        return CommandRejection.None;
    }

    internal static CommandRejection ValidateMarriageTarget(WorldMutation world, PoliticalRulebook politics,
        int forceId, OfficerState ruler, OfficerState target)
    {
        if (ruler.IsFemale) return CommandRejection.InvalidKinshipTarget;
        if (target.OwnerId != forceId || !target.IsServing || target.Status == OfficerStatus.Captive ||
            world.IsTraveling(target.Id)) return CommandRejection.InvalidKinshipTarget;
        if (target.IsFemale == ruler.IsFemale) return CommandRejection.InvalidKinshipTarget;
        if (SpouseCount(target) != 0) return CommandRejection.InvalidKinshipTarget;
        if (IsBloodKin(ruler, target, world.Simulation.VirtualChildren)) return CommandRejection.InvalidKinshipTarget;
        if (HasRelation(ruler, OfficerRelationKind.Spouse, target.Id)) return CommandRejection.KinshipAlreadyExists;
        int occupied = (ruler.Relations ?? []).Count(relation => relation.Kind == OfficerRelationKind.Spouse &&
            world.AllOfficers.TryGetValue(relation.OtherId, out var spouse) && spouse.Status != OfficerStatus.Dead);
        if (occupied >= MarriageSpouseLimit(politics, world.Forces[forceId].RankId))
            return CommandRejection.KinshipQuotaFull;
        return CommandRejection.None;
    }

    public static int MarriageCost(int spouseCount, PeerageRule? rank = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(spouseCount);
        return (int)Math.Min(int.MaxValue, (rank?.FirstMarriageCost ?? 1000) + (long)spouseCount * (rank?.MarriageCostStep ?? 1000));
    }

    internal static void MarkActed(WorldMutation world, OfficerState ruler) => world.Replace(ruler with { Acted = true });

    public static int[] SwornGroup(OfficerState ruler, IReadOnlyList<int> newMembers) =>
        [ruler.Id, .. (ruler.Relations ?? []).Where(relation => relation.Kind == OfficerRelationKind.SwornBrother)
            .Select(relation => relation.OtherId), .. newMembers];

    public static int? SwornGroupBlocker(IReadOnlyDictionary<int, OfficerState> officers, IReadOnlyList<int> group)
    {
        foreach (int id in group)
        {
            if (!officers.TryGetValue(id, out var member)) return id;
            var existing = (member.Relations ?? []).Where(relation => relation.Kind == OfficerRelationKind.SwornBrother)
                .Select(relation => relation.OtherId);
            if (existing.Union(group.Where(other => other != id)).Count() > SwornLimit) return id;
        }
        return null;
    }

    private static int OathLoyalty(int current, int bonus) => current >= 100 ? current : Math.Min(100, current + bonus);

    internal static void AddSwornGroup(WorldMutation world, OfficerState ruler, int[] group,
        IReadOnlyList<int> newcomers, List<DomainEvent> events)
    {
        for (int i = 0; i < group.Length; i++)
        {
            for (int j = i + 1; j < group.Length; j++)
            {
                var (first, second) = OfficerRelations.LinkBoth(world.AllOfficers[group[i]],
                    OfficerRelationKind.SwornBrother, world.AllOfficers[group[j]]);
                world.Replace(first);
                world.Replace(second);
            }
        }

        int forceId = ruler.OwnerId!.Value;
        var updatedRuler = world.Officers[ruler.Id];
        world.Replace(updatedRuler.WithLoyalty(forceId, OathLoyalty(updatedRuler.LoyaltyTo(forceId), 10 * newcomers.Count)));
        foreach (int id in newcomers)
        {
            var newcomer = world.Officers[id];
            world.Replace(newcomer.WithLoyalty(forceId, OathLoyalty(newcomer.LoyaltyTo(forceId), 10)));
            events.Add(new SwornBrotherhoodFormedEvent(world.Clock, forceId, ruler.Id, id));
        }
    }

    internal static void AddMarriage(WorldMutation world, OfficerState ruler, OfficerState target, int cost,
        List<DomainEvent> events)
    {
        var (first, second) = OfficerRelations.LinkBoth(ruler, OfficerRelationKind.Spouse, target);
        world.Replace(first);
        world.Replace(second.WithLoyalty(second.OwnerId!.Value, SpouseLoyalty));
        events.Add(new MarriageFormedEvent(world.Clock, ruler.OwnerId!.Value, ruler.Id, target.Id, cost));
    }

    internal static void BreakSworn(WorldMutation world, OfficerState ruler, OfficerState target,
        PersonnelRulebook personnel, List<DomainEvent> events)
    {
        int forceId = ruler.OwnerId!.Value;
        int place = target.SettlementId ?? ruler.SettlementId ?? 0;
        PersonnelTransitions.CancelMissions(world, target.Id, "sworn-broken", events,
            personnel, false);
        if (world.Forces[forceId].AdviserId == target.Id) world.Replace(world.Forces[forceId] with { AdviserId = null });
        PersonnelTransitions.DiscoverDetached(world, target.Id, place, events);

        var others = (ruler.Relations ?? []).Where(r => r.Kind == OfficerRelationKind.SwornBrother && r.OtherId != target.Id)
            .Select(r => r.OtherId).ToArray();
        var newRuler = WithoutRelation(ruler, OfficerRelationKind.SwornBrother, target.Id);
        world.Replace(newRuler);
        var newTarget = WithoutRelation(world.Officers[target.Id], OfficerRelationKind.SwornBrother, ruler.Id);
        foreach (int otherId in others)
        {
            newTarget = WithoutRelation(newTarget, OfficerRelationKind.SwornBrother, otherId);
            if (!world.AllOfficers.TryGetValue(otherId, out var other)) continue;
            var reduced = WithoutRelation(other, OfficerRelationKind.SwornBrother, target.Id);
            if (other.IsServing && other.OwnerId == forceId && !IsRulerSpouse(world, other, forceId))
            {
                reduced = reduced.WithLoyalty(forceId, Math.Max(0, other.LoyaltyTo(forceId) - 5));
                events.Add(new OfficerLoyaltyChangedEvent(world.Clock, otherId, forceId,
                    other.LoyaltyTo(forceId), reduced.LoyaltyTo(forceId), "brotherhood-broken"));
            }
            world.Replace(reduced);
        }
        world.Replace(newTarget);
        int until = world.Clock.Year + 10;
        var bans = world.Simulation.KinshipBans.Where(b => b.ForceId != forceId || b.OfficerId != target.Id)
            .ToImmutableArray().Add(new KinshipBan(forceId, target.Id, until));
        world.SetSimulation(world.Simulation with { KinshipBans = bans });
        events.Add(new BrotherhoodBrokenEvent(world.Clock, forceId, ruler.Id, target.Id, until));
    }

    internal static bool IsBanned(WorldMutation world, int forceId, int officerId) =>
        world.Simulation.KinshipBans.Any(b => b.ForceId == forceId && b.OfficerId == officerId &&
            b.UntilYear > world.Clock.Year);

    public static int? NextTraineeOfficerId(SimulationState state, IEnumerable<int> officerIds) =>
        OfficerIdentityRanges.Next(OfficerIdentityRanges.Trainee, state.NextTraineeOfficerId ?? 0,
            ReservedGeneratedIds(state, officerIds));

    private static IEnumerable<int> ReservedGeneratedIds(SimulationState state, IEnumerable<int> officerIds) =>
        officerIds.Concat(state.Trainees.Select(t => t.OfficerId)).Concat(state.VirtualChildren.Select(c => c.Id));

    internal static int? PeekGeneratedOfficerId(WorldMutation world) =>
        OfficerIdentityRanges.Next(OfficerIdentityRanges.Child, world.Simulation.NextKinshipOfficerId,
            ReservedGeneratedIds(world.Simulation, world.AllOfficers.Keys.Concat(world.ReservedOfficerIds)));

    internal static int? ReserveNextOfficerId(WorldMutation world)
    {
        int? id = PeekGeneratedOfficerId(world);
        if (id is int allocated)
            world.SetSimulation(world.Simulation with { NextKinshipOfficerId = (long)allocated + 1 });
        return id;
    }
}
