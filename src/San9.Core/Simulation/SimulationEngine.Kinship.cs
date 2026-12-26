using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>结义、婚姻、怀孕决策与子女取名的世界事务入口。</summary>
public sealed partial class SimulationEngine
{
    /// <summary>诊断截图用的子女种子；只在验证入口构造，不参与正常出生流程。</summary>
    public sealed record KinshipDiagnosticSeed(
        string GivenName, KinshipTalentType Talent, KinshipPortraitCategory Category,
        int PortraitSlot, bool IsFemale, OfficerAbilities Abilities, int GrowthSteps,
        int? MentorId, int BornXun)
    {
        public ImmutableArray<int> LearnedTactics { get; init; } = [];
    }

    public KinshipActionResult SwearBrotherhood(int forceId, int actorId, int targetId) =>
        SwearBrotherhoodTogether(forceId, actorId, [targetId]);

    /// <summary>
    /// 一次结义同时纳入多名对象：只校验一次发起人行动、一次扣费，再逐个写入双向关系。
    /// 用于多个空席一起选择刘关张这类场景，避免第一名成功后发起人已行动、第二名被拒。
    /// </summary>
    public KinshipActionResult SwearBrotherhoodTogether(int forceId, int actorId, IReadOnlyList<int> targetIds)
    {
        if (!_world.Simulation.SwornBrotherhoodEnabled) return KinshipActionResult.Reject(CommandRejection.KinshipDisabled);
        return MutateKinship((world, events) =>
        {
            if (!world.AllOfficers.TryGetValue(actorId, out var actor) || actor.OwnerId != forceId ||
                !actor.IsServing || world.IsTraveling(actorId)) return CommandRejection.InvalidKinshipTarget;
            if (actor.Acted) return CommandRejection.PersonUnavailable;
            if (targetIds.Count == 0 || targetIds.Distinct().Count() != targetIds.Count)
                return CommandRejection.InvalidKinshipTarget;
            int remaining = KinshipRules.SwornLimit - KinshipRules.SwornCount(actor);
            if (targetIds.Count > remaining) return CommandRejection.KinshipQuotaFull;
            foreach (int targetId in targetIds)
            {
                if (!world.AllOfficers.TryGetValue(targetId, out var target)) return CommandRejection.UnknownPerson;
                if (KinshipRules.ValidateSwornTarget(world, forceId, actor, target) is var targetReject &&
                    targetReject != CommandRejection.None) return targetReject;
            }
            int[] group = KinshipRules.SwornGroup(actor, targetIds);
            if (KinshipRules.SwornGroupBlocker(world.AllOfficers, group) is not null) return CommandRejection.KinshipQuotaFull;
            foreach (int newcomer in targetIds)
                foreach (int member in group)
                    if (KinshipRules.IsBloodKin(world.AllOfficers[newcomer], world.AllOfficers[member], world.Simulation.VirtualChildren))
                        return CommandRejection.InvalidKinshipTarget;
            var account = ResourceAccounts.Resolve(world, forceId, null);
            int cost = checked(KinshipRules.SwornCost * targetIds.Count);
            if (ResourceAccounts.Balance(world, account, ResourceKind.Money) < cost)
                return CommandRejection.KinshipFunds;
            ResourceAccounts.Change(world, account, ResourceKind.Money, -cost, "kinship-sworn", actorId,
                events, requireFull: true);
            KinshipRules.AddSwornGroup(world, actor, group, targetIds, events);
            KinshipRules.MarkActed(world, world.Officers[actorId]);
            return CommandRejection.None;
        });
    }

    public KinshipActionResult BreakBrotherhood(int forceId, int actorId, int targetId)
    {
        if (!_world.Simulation.SwornBrotherhoodEnabled) return KinshipActionResult.Reject(CommandRejection.KinshipDisabled);
        return MutateKinship((world, events) =>
        {
            if (!world.AllOfficers.TryGetValue(actorId, out var actor) || actor.OwnerId != forceId ||
                !actor.IsServing || world.IsTraveling(actorId)) return CommandRejection.InvalidKinshipTarget;
            if (actor.Acted) return CommandRejection.PersonUnavailable;
            if (!world.AllOfficers.TryGetValue(targetId, out var target)) return CommandRejection.UnknownPerson;
            if (target.Status == OfficerStatus.Ruler || target.OwnerId != forceId || !target.IsServing || target.Status == OfficerStatus.Captive)
                return CommandRejection.InvalidKinshipTarget;
            if (!KinshipRules.HasRelation(actor, OfficerRelationKind.SwornBrother, targetId))
                return CommandRejection.InvalidKinshipTarget;
            if (target.SettlementId is null || actor.SettlementId is null || target.SettlementId != actor.SettlementId)
                return CommandRejection.InvalidKinshipTarget;
            KinshipRules.BreakSworn(world, actor, target, _rules.Personnel, events);
            KinshipRules.MarkActed(world, world.Officers[actorId]);
            return CommandRejection.None;
        });
    }

    public KinshipActionResult Marry(int forceId, int rulerId, int targetId)
    {
        if (!_world.Simulation.MarriageEnabled) return KinshipActionResult.Reject(CommandRejection.KinshipDisabled);
        return MutateKinship((world, events) =>
        {
            if (KinshipRules.ValidateRuler(world, forceId, rulerId, actionRequired: true) is var rulerReject &&
                rulerReject != CommandRejection.None) return rulerReject;
            var ruler = world.Officers[rulerId];
            if (!world.AllOfficers.TryGetValue(targetId, out var target)) return CommandRejection.UnknownPerson;
            if (KinshipRules.ValidateMarriageTarget(world, _rules.Politics, forceId, ruler, target) is var targetReject &&
                targetReject != CommandRejection.None) return targetReject;
            int cost = KinshipRules.MarriageCost(KinshipRules.SpouseCount(ruler),
                KinshipRules.MarriageRank(_rules.Politics, world.Forces[forceId].RankId));
            var account = ResourceAccounts.Resolve(world, forceId, null);
            if (cost == int.MaxValue || ResourceAccounts.Balance(world, account, ResourceKind.Money) < cost)
                return CommandRejection.KinshipFunds;
            ResourceAccounts.Change(world, account, ResourceKind.Money, -cost, "kinship-marriage", rulerId,
                events, requireFull: true);
            KinshipRules.AddMarriage(world, ruler, target, cost, events);
            var force = KinshipRules.EnsureForce(world, forceId, ruler);
            KinshipRules.UpdateForce(world, force with
            {
                NextConceptionXun = Math.Max(force.NextConceptionXun,
                    KinshipRules.CurrentXun(world.Clock) + 1)
            });
            KinshipRules.MarkActed(world, world.Officers[rulerId]);
            return CommandRejection.None;
        });
    }

    /// <summary>本版本不做安胎；保留协议入口，但任何调用都返回功能关闭。</summary>
    public KinshipActionResult ChoosePrenatalCare(int forceId, int pregnancyId, bool rest) =>
        new(CommandRejection.KinshipDisabled, []);

    public KinshipActionResult NameChild(int forceId, int childId, string givenName,
        IReadOnlyCollection<string>? reservedNames = null)
    {
        return MutateKinship((world, events) =>
        {
            var child = world.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == childId);
            if (child is null || child.ForceId != forceId || child.Named) return CommandRejection.NoPendingChild;
            string name = (givenName ?? "").Trim();
            if (!IsChineseGivenName(name) || name == child.Surname) return CommandRejection.InvalidChildName;
            if (name.StartsWith(child.Surname, StringComparison.Ordinal) && name.Length > 2)
                return CommandRejection.InvalidChildName;
            string full = child.Surname + name;
            if (world.Simulation.VirtualChildren.Any(c => c.Id != childId && c.Named && c.FullName == full))
                return CommandRejection.ChildNameTaken;
            if (reservedNames is not null && reservedNames.Any(n => n == full))
                return CommandRejection.ChildNameTaken;
            var named = child with { GivenName = name, Named = true };
            world.SetSimulation(world.Simulation with
            {
                VirtualChildren = world.Simulation.VirtualChildren
                    .Select(c => c.Id == childId ? named : c).ToImmutableArray()
            });
            int revealer = Revealer(world, forceId);
            events.Add(new ChildNamedEvent(world.Clock, forceId, childId, child.Surname, name, named.Talent,
                named.IsFemale, named.PortraitKey));
            events.Add(new ChildRevealedEvent(world.Clock, forceId, childId, named.Talent, revealer));
            return CommandRejection.None;
        });
    }

    public KinshipActionResult ChooseChildTeaching(int forceId, int childId, int step, int project)
    {
        if (!_world.Simulation.VirtualChildrenEnabled) return KinshipActionResult.Reject(CommandRejection.KinshipDisabled);
        return MutateKinship((world, events) =>
        {
            var child = TrainingStudent.Child(world, childId);
            if (child is null || child.ForceId != forceId || child.PendingTeaching is not { } prompt || prompt.Step != step)
                return CommandRejection.NoPendingChild;
            if (!prompt.Projects.Contains(project)) return CommandRejection.InvalidKinshipTarget;

            if (_rules.Military is { } military)
                TraineeTeaching.Settle(world, events, childId, project, military.Tactics);

            var next = TrainingStudent.Child(world, childId)! with { PendingTeaching = null };
            KinshipTraining.Store(world, next);
            events.Add(new ChildTeachingChosenEvent(world.Clock, forceId, childId, step, project, next.Current)
                { Learned = [.. events.OfType<TraineeTacticLearnedEvent>().Where(item => item.OfficerId == childId)] });
            if (KinshipRules.CurrentXun(world.Clock) >= KinshipTraining.AdultXun(next))
                KinshipTraining.Admit(world, next, events);
            return CommandRejection.None;
        });
    }

    public KinshipActionResult ChooseChildTactic(int forceId, int childId, int tacticId)
    {
        return MutateKinship((world, events) =>
        {
            var child = world.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == childId);
            if (child is null || child.ForceId != forceId) return CommandRejection.NoPendingChild;
            if (child.PendingTacticChoices.IsDefaultOrEmpty ||
                !child.PendingTacticChoices.Contains(tacticId)) return CommandRejection.InvalidKinshipTarget;
            var next = child with
            {
                LearnedTactics = child.LearnedTactics.Add(tacticId),
                PendingTacticChoices = []
            };
            world.SetSimulation(world.Simulation with
            {
                VirtualChildren = world.Simulation.VirtualChildren
                    .Select(c => c.Id == childId ? next : c).ToImmutableArray()
            });
            events.Add(new ChildTacticLearnedEvent(world.Clock, forceId, childId, tacticId));
            if (next.IsAdult)
            {
                // 旧档可能已先结算成年，但仍有未领的兵法。
                if (world.AllOfficers.TryGetValue(next.Id, out var officer))
                    world.Replace(officer with { LearnedTactics = officer.LearnedTactics.Add(tacticId) });
            }
            else if (KinshipRules.CurrentXun(world.Clock) >= KinshipTraining.AdultXun(next))
                KinshipTraining.Admit(world, next, events);
            return CommandRejection.None;
        });
    }

    public KinshipActionResult ChooseChildPortrait(int forceId, int childId, int portraitId)
    {
        if (!_world.Simulation.VirtualChildrenEnabled) return KinshipActionResult.Reject(CommandRejection.KinshipDisabled);
        return MutateKinship((world, events) =>
        {
            var child = world.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == childId);
            if (child is null || child.ForceId != forceId || !child.Named) return CommandRejection.NoPendingChild;
            if (!KinshipBirth.IsSelectablePortrait(portraitId)) return CommandRejection.InvalidKinshipTarget;
            string key = $"portrait/{portraitId}";
            var next = child with { PortraitKey = key };
            world.SetSimulation(world.Simulation with
            {
                VirtualChildren = world.Simulation.VirtualChildren
                    .Select(c => c.Id == childId ? next : c).ToImmutableArray()
            });
            events.Add(new ChildPortraitChangedEvent(world.Clock, forceId, childId, key));
            return CommandRejection.None;
        });
    }

    public KinshipActionResult ChooseChildMentor(int forceId, int childId, int mentorId, int policy)
    {
        return MutateKinship((world, events) =>
        {
            var child = world.Simulation.VirtualChildren.FirstOrDefault(c => c.Id == childId);
            if (child is null || child.ForceId != forceId || !child.Named || child.IsAdult)
                return CommandRejection.NoPendingChild;
            if (policy is < 0 or > 2) return CommandRejection.InvalidKinshipTarget;
            if (!world.AllOfficers.TryGetValue(mentorId, out var mentor) || !mentor.IsServing ||
                mentor.OwnerId != forceId || mentor.Status == OfficerStatus.Captive)
                return CommandRejection.InvalidKinshipTarget;
            var next = child with
            {
                MentorId = mentorId, Policy = policy,
                Evaluation = child.MentorId == mentorId && child.Policy == policy
                    ? child.Evaluation : TraineeEvaluation.Initial(policy)
            };
            world.SetSimulation(world.Simulation with
            {
                VirtualChildren = world.Simulation.VirtualChildren
                    .Select(c => c.Id == childId ? next : c).ToImmutableArray()
            });
            return CommandRejection.None;
        });
    }

    /// <summary>
    /// 验证入口专用：在稳定会话里追加一条已取名、已配导师的虚拟子嗣记录，走与 <see cref="InsertOfficer"/>
    /// 相同的派生状态与不变量校验事务。正常游戏不调用此方法。
    /// </summary>
    public VirtualChildRecord DiagnosticAddChild(int forceId, KinshipDiagnosticSeed seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Diagnostic child insertion requires a stable world.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            if (!mutation.Forces.TryGetValue(forceId, out var force) || force.LeaderId is not int rulerId ||
                !mutation.AllOfficers.TryGetValue(rulerId, out var father))
                throw new ArgumentException("Unknown diagnostic child force.");
            var mother = (father.Relations ?? [])
                .Where(r => r.Kind == OfficerRelationKind.Spouse)
                .Select(r => mutation.AllOfficers.GetValueOrDefault(r.OtherId))
                .FirstOrDefault(o => o is not null && o.OwnerId == forceId)
                ?? mutation.AllOfficers.Values.FirstOrDefault(o => o.OwnerId == forceId && o.IsServing);
            if (mother is null) throw new ArgumentException("No mother candidate for diagnostic child.");
            if (seed.MentorId is int mentorId && !mutation.AllOfficers.ContainsKey(mentorId))
                throw new ArgumentException("Diagnostic mentor is not an officer.");
            int id = KinshipRules.ReserveNextOfficerId(mutation) ??
                throw new InvalidOperationException("No generated officer identity remains.");
            var abilities = seed.Abilities;
            var record = new VirtualChildRecord(
                id, forceId, rulerId, mother.Id, father.Surname, seed.GivenName, seed.IsFemale,
                seed.Talent, seed.Category, seed.PortraitSlot,
                "kinship/baby/" + (seed.IsFemale ? "female" : "male"),
                KinshipBirth.AbilitySum(abilities), abilities, abilities, seed.GrowthSteps, seed.BornXun,
                mutation.Simulation.AdultPreset, seed.MentorId, 0, [], seed.LearnedTactics,
                father.Affinity, father.Personality, father.LifespanTier, false, true, false, []);
            if (record.MentorId is not null || record.GrowthSteps > 0)
                record = record with { PortraitKey = KinshipTraining.TrainingPortraitKey(mutation, record) };
            mutation.SetSimulation(mutation.Simulation with
            {
                VirtualChildren = mutation.Simulation.VirtualChildren.Add(record)
            });
            List<DomainEvent> events = [];
            mutation.MaintainDerivedState(events);
            WorldInvariants.Validate(mutation);
            _world.Commit(mutation);
            return record;
        }
        finally { _world.ExitExecution(); }
    }

    public KinshipActionResult SetKinshipSettings(bool trainee, bool sworn, bool marriage, bool children, KinshipAdultPreset preset)    {
        if (_world.IsExecuting || _world.Simulation.Boundary != SimulationBoundary.Stable)
            throw new InvalidOperationException("Kinship settings require a stable world.");
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            mutation.SetSimulation(mutation.Simulation with
            {
                TraineePromotionEnabled = trainee,
                SwornBrotherhoodEnabled = sworn,
                MarriageEnabled = marriage,
                VirtualChildrenEnabled = children,
                CustomPeriods = preset == mutation.Simulation.AdultPreset ? mutation.Simulation.CustomPeriods : null,
                AdultPreset = preset
            });
            events.Add(new KinshipSettingsChangedEvent(_world.Clock, trainee, sworn, marriage, children, preset));
            _world.Commit(mutation);
            return new KinshipActionResult(CommandRejection.None, events);
        }
        finally { _world.ExitExecution(); }
    }

    public KinshipActionResult DiagnosticRulerNaturalDeath(int forceId) => MutateKinship((world, events) =>
    {
        if (!world.Forces.TryGetValue(forceId, out var force) || force.LeaderId is not int rulerId ||
            KinshipRules.ValidateRuler(world, forceId, rulerId, actionRequired: false) != CommandRejection.None)
            return CommandRejection.NotRuler;
        OfficerDeath.Resolve(world, rulerId, OfficerDeathCause.Natural, _rules, events, afterDailyCommands: false);
        world.MaintainDerivedState(events);
        WorldInvariants.Validate(world);
        return CommandRejection.None;
    });

    private KinshipActionResult MutateKinship(Func<WorldMutation, List<DomainEvent>, CommandRejection> action)
    {
        if (_world.IsExecuting) throw new InvalidOperationException("Simulation is executing.");
        if (_world.Simulation.Boundary != SimulationBoundary.Stable)
            return KinshipActionResult.Reject(CommandRejection.NotStable);
        _world.EnterExecution();
        try
        {
            var mutation = BeginMutation();
            List<DomainEvent> events = [];
            var rejection = action(mutation, events);
            if (rejection != CommandRejection.None) return KinshipActionResult.Reject(rejection);
            _world.Commit(mutation);
            return new KinshipActionResult(CommandRejection.None, events.ToArray());
        }
        finally { _world.ExitExecution(); }
    }

    private static bool IsChineseGivenName(string name) =>
        name.Length is 1 or 2 && name.All(ch => ch is >= '\u4e00' and <= '\u9fff');

    private static int Revealer(WorldMutation world, int forceId)
    {
        var strategist = world.AllOfficers.Values.FirstOrDefault(o => o.OwnerId == forceId &&
            o.Status == OfficerStatus.Strategist && o.IsServing);
        if (strategist is not null) return strategist.Id;
        return world.AllOfficers.Values.Where(o => o.OwnerId == forceId && o.IsServing)
            .OrderByDescending(o => o.BaseAbilities.Intelligence).ThenBy(o => o.Id)
            .Select(o => o.Id).FirstOrDefault();
    }
}
