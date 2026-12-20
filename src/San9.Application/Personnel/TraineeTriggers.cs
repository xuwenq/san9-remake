using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Personnel;

/// <summary>Text-backed pools used when a candidate is created. Surnames and given names are never invented.</summary>
internal sealed record TraineeNamePools(string[] Surnames, string[] MaleNames, string[] FemaleNames,
    ImmutableHashSet<string> UsedNames)
{
    internal bool IsUsable => Surnames.Length > 0 && MaleNames.Length > 0 && FemaleNames.Length > 0;
}

/// <summary>
/// The four creation entry points of the original build, translated into one candidate per force. Core owns the
/// events; identity and candidate rules live in Application, so the reaction runs at a stable session boundary
/// after the operation commits, never inside a world mutation.
/// </summary>
internal static class TraineeTriggers
{
    /// <summary>Martial tactics 0..11 are the original build's code 4..15; other effects are not entry points.</summary>
    internal const int FirstTacticTriggerId = 0;
    internal const int LastTacticTriggerId = 11;

    internal static void Process(GameSession session, IReadOnlyList<DomainEvent> events)
    {
        var world = session.Snapshot;
        if (events.Count == 0 && world.Simulation.DeferredTraineeFacts is not { IsDefaultOrEmpty: false }) return;
        var definition = session.ScenarioDefinition;
        var playerForces = world.Simulation.Controls
            .Where(c => c.Kind == ControllerKind.Player).Select(c => c.ForceId).ToImmutableHashSet();
        var rules = TacticRules(definition.Content);
        var incoming = world.Simulation.TraineePromotionEnabled ?
            Extract(events, world, rules.TriggerCodes.Keys.ToImmutableHashSet(), playerForces, rules.TriggerCodes) : [];
        var stable = session.RouteTraineeFacts(incoming);
        Create(session, stable, rules);
    }

    /// <summary>
    /// The debug seam: a host-supplied fact runs through the same gates and the same generator the event path uses, so
    /// an in-game check never drives a second path that the tests do not cover.
    /// </summary>
    internal static void ProcessFacts(GameSession session, ImmutableArray<TraineeTriggerFact> facts)
    {
        if (facts.IsEmpty) return;
        Create(session, facts, TacticRules(session.ScenarioDefinition.Content));
    }

    /// <summary>The officer a force credits when the trigger names none; null when nobody can be credited.</summary>
    internal static int? Discoverer(WorldSnapshot world, int forceId) => Responsible(world, forceId, null);

    /// <summary>当前小兵数：该势力培养中的候选 + 仍在任的出师毕业生（与激活概率里的 G 口径一致）。</summary>
    internal static int Count(WorldSnapshot world, int forceId) =>
        world.Simulation.Trainees.Count(record => record.ForceId == forceId) +
        world.Simulation.PromotedOfficers.Count(id => world.Officers.Any(officer =>
            officer.Id == id && officer.IsServing && officer.OwnerId == forceId));

    internal static bool AtCapacity(WorldSnapshot world, int forceId) =>
        TraineeRecords.ReachedLimit(world.Simulation.Trainees.Count(record => record.ForceId == forceId),
            world.Simulation.PromotedOfficers.Count(id => world.Officers.Any(officer =>
                officer.Id == id && officer.IsServing && officer.OwnerId == forceId)));

    private static void Create(GameSession session, ImmutableArray<TraineeTriggerFact> facts, InitialTactics rules)
    {
        if (facts.IsEmpty || session.TraineeNames is not { IsUsable: true } pools) return;
        var world = session.Snapshot;
        if (world.Simulation.Boundary != SimulationBoundary.Stable) return;
        // G13（R1 提拔小兵）：边界回到 Stable 并不代表 AI 续跑已清空——OriginalAiTurnRunner 处置俘虏遇到
        // AwaitingDecision 会留下续跑，Reconcile 用 with {} 不会清掉 Continuation。CommitTrainee →
        // RequireIdleForTrainees() 会因 Continuation 非空抛 InvalidOperationException，而这一步跑在序号自增之后，
        // 抛出去就变成「推进失败：None」。fact 已被 RouteTraineeFacts 存进延迟队列，这里直接延后即可。
        if (session.OriginalAi.Continuation is not null) return;

        foreach (var fact in facts)
        {
            var existing = session.Trainees.FirstOrDefault(t => t.ForceId == fact.ForceId);
            // Waiting is the only re-rollable stage: training and completed records are never rebuilt (RE-0149 §触发).
            if (existing is { Stage: not TraineeStage.WaitingForActivation }) continue;
            if (existing is null && AtCapacity(world, fact.ForceId)) continue;
            if (!world.Simulation.Controls.Any(seat => seat.ForceId == fact.ForceId && seat.Kind == ControllerKind.Player)) continue;
            if (Responsible(world, fact.ForceId, fact.OfficerId) is not int triggerId) continue;
            var trigger = Officer(world, triggerId);
            if (trigger is null || !trigger.IsServing || trigger.OwnerId != fact.ForceId) continue;

            // Re-read identities inside the loop: a previous trigger in the same operation already reserved a
            // name, a portrait and an officer id, and the next draw must see them as used.
            if (Generate(session.ScenarioDefinition, world, session.Companion.TraineeFemalePercent, session.TraineeRandomState(fact.ForceId), pools, fact, trigger, existing, rules) is { } generated)
                session.CommitTrainee(fact.ForceId, generated.Draft, generated.State);
        }
    }

    internal static (TraineeDraft Draft, ulong State)? Manual(ScenarioSessionDefinition definition,
        SimulationEngine simulation, TraineeNamePools pools, int force)
    {
        var world = simulation.Snapshot;
        if (AtCapacity(world, force)) return null;
        if (Discoverer(world, force) is not int id || Officer(world, id) is not { } trigger) return null;
        return Generate(definition, world, simulation.Companion.TraineeFemalePercent, simulation.TraineeRandomState(force), pools, new(force, 1, id), trigger,
            null, TacticRules(definition.Content));
    }

    private static (TraineeDraft Draft, ulong State)? Generate(ScenarioSessionDefinition definition, WorldSnapshot world,
        int femalePercent, ulong randomState, TraineeNamePools pools, TraineeTriggerFact fact, OfficerState trigger,
        TraineeRecord? existing, InitialTactics rules)
    {
        int triggerId = trigger.Id;
        var currentDefinitions = definition.Definitions;
        if ((existing?.OfficerId ?? KinshipRules.NextTraineeOfficerId(world.Simulation,
            world.Officers.Select(p => p.Id).Concat(currentDefinitions.Officers.Select(p => p.Id))
                .Concat(definition.Content.OfficerCatalog.Keys))) is not int officerId)
            return null;
        var random = new TraineeRandom(randomState);
        var input = new TraineeGenerationInput
        {
            CurrentYear = world.Clock.Year,
            ForceId = fact.ForceId,
            OfficerId = officerId,
            TriggerCode = fact.Code,
            TriggerOfficerId = triggerId,
            TriggerAbilities = trigger.BaseAbilities,
            TriggerAffinity = trigger.Affinity,
            TriggerRighteousness = trigger.Righteousness,
            TriggerAmbition = trigger.Ambition,
            TriggerPersonality = trigger.Personality,
            TriggerTactics = trigger.LearnedTactics,
            RulerAffinity = RulerAffinity(world, fact.ForceId),
            Surnames = pools.Surnames,
            MaleNames = pools.MaleNames,
            FemaleNames = pools.FemaleNames,
            FemalePercent = femalePercent,
            UsedPortraits = UsedPortraits(currentDefinitions),
            UsedNames = pools.UsedNames.Union(UsedNames(currentDefinitions), StringComparer.Ordinal)
                .Union(world.Simulation.VirtualChildren.Where(child => child.Named).Select(child => child.FullName))
                .ToImmutableHashSet(StringComparer.Ordinal),
            TacticCategories = rules.Categories,
            TacticThresholds = rules.Thresholds,
            ForcedTacticMapping = rules.Forced,
            ScatterExclusions = rules.ScatterExclusions
        };
        return (TraineeGeneration.Generate(input, random), random.State);
    }

    /// <summary>Reads the four creation events in emission order; the record gate keeps at most one candidate per force.</summary>
    internal static ImmutableArray<TraineeTriggerFact> Extract(IReadOnlyList<DomainEvent> events, WorldSnapshot world,
        IReadOnlySet<int> martialTactics, IReadOnlySet<int> playerForces, IReadOnlyDictionary<int, int>? triggerCodes = null)
    {
        var facts = ImmutableArray.CreateBuilder<TraineeTriggerFact>();
        foreach (var fact in events)
        {
            switch (fact)
            {
                case UnitDefeatedEvent defeated when defeated.Source?.ForceId is int winner && playerForces.Contains(winner):
                    facts.Add(new(winner, 1, Responsible(world, winner, defeated.Source?.CommanderId)));
                    break;
                case SettlementCapturedEvent captured when !captured.Destroyed && captured.Source?.ForceId is int taker &&
                    playerForces.Contains(taker):
                    facts.Add(new(taker, 2, Responsible(world, taker, captured.Attacker?.CommanderId)));
                    break;
                case OfficerCapturedEvent person when playerForces.Contains(person.CaptorId):
                    facts.Add(new(person.CaptorId, 3, Responsible(world, person.CaptorId, DetentionCommander(world, person))));
                    break;
                case TacticActivatedEvent tactic when tactic.Doubled && !tactic.SourceIsSettlement &&
                    martialTactics.Contains(tactic.TacticId) && tactic.Participants.FirstOrDefault() is { } primary:
                    var caster = Officer(world, primary.OfficerId);
                    if (caster is { IsServing: true, OwnerId: int casterForce } && playerForces.Contains(casterForce))
                        facts.Add(new(casterForce, triggerCodes?.GetValueOrDefault(tactic.TacticId) ?? tactic.TacticId + 4, primary.OfficerId));
                    break;
            }
        }
        return facts.ToImmutable();
    }

    /// <summary>The original entry points first ask the object's own commander, then any serving officer of the
    /// force (ruler last). A dangling commander must not silently create a candidate with a dead discoverer.</summary>
    private static int? Responsible(WorldSnapshot world, int forceId, int? preferred)
    {
        var officer = preferred is int id ? Officer(world, id) : null;
        if (officer is { IsServing: true } && officer.OwnerId == forceId) return officer.Id;
        int? ruler = Force(world, forceId)?.LeaderId;
        return world.Officers.FirstOrDefault(p => p.IsServing && p.OwnerId == forceId && p.Id != ruler)?.Id
            ?? world.Officers.FirstOrDefault(p => p.IsServing && p.OwnerId == forceId)?.Id;
    }

    private static int? DetentionCommander(WorldSnapshot world, OfficerCapturedEvent captured)
    {
        if (captured.UnitId is int unitId) return Unit(world, unitId)?.CommanderId;
        if (captured.SettlementId is int placeId)
            return world.Officers.FirstOrDefault(p => p.SettlementId == placeId && p.IsCommander)?.Id;
        return null;
    }

    private static int RulerAffinity(WorldSnapshot world, int forceId)
    {
        int? leader = Force(world, forceId)?.LeaderId;
        return leader is int id && Officer(world, id) is { } ruler ? ruler.Affinity : 75;
    }

    private static OfficerState? Officer(WorldSnapshot world, int id) => world.Officers.FirstOrDefault(p => p.Id == id);
    private static ForceState? Force(WorldSnapshot world, int id) => world.Forces.FirstOrDefault(f => f.Id == id);
    private static UnitState? Unit(WorldSnapshot world, int id) => world.Units.FirstOrDefault(u => u.Id == id);

    /// <summary>
    /// Portrait ids already taken. Accepts both <c>portrait/{n}</c> (the asset form) and the older <c>portrait-{n}</c>
    /// so a save written before the key was normalized still reserves its picture.
    /// </summary>
    private static IReadOnlySet<int> UsedPortraits(SessionDefinitions definitions) => definitions.Officers
        .Select(p => p.PortraitKey)
        .Where(key => key is not null && TraineePortraitId(key) >= 0)
        .Select(key => TraineePortraitId(key!)).ToImmutableHashSet();

    private static int TraineePortraitId(string key)
    {
        string value = key.StartsWith("portrait-", StringComparison.Ordinal) ? key["portrait-".Length..]
            : key.StartsWith("portrait/", StringComparison.Ordinal) ? key["portrait/".Length..] : string.Empty;
        return int.TryParse(value, out int id) && id >= 0 ? id : -1;
    }

    private static IReadOnlySet<string> UsedNames(SessionDefinitions definitions) => definitions.Officers
        .Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n))
        .ToImmutableHashSet(StringComparer.Ordinal);

    private sealed record InitialTactics(Dictionary<int, int> Categories, Dictionary<int, int> Thresholds,
        Dictionary<int, int> Forced, Dictionary<int, int> TriggerCodes, IReadOnlySet<int>? ScatterExclusions);

    private static InitialTactics TacticRules(ScenarioInitialState content)
    {
        var all = (content.Military?.Tactics ?? []).Where(tactic => tactic.IsOfficerTactic).ToArray();
        Dictionary<int, int> forced = [];
        Dictionary<int, int> codes = [];
        HashSet<int> excluded = [];
        bool originalMapping = Enumerable.Range(0, 12).All(id => all.Any(tactic =>
            tactic.Id == id && tactic.Effect == TacticEffect.Martial && tactic.Category == id / 3));
        if (originalMapping)
            for (int id = 0; id < 12; id++)
            {
                forced.Add(id, id);
                codes.Add(id, id + 4);
            }
        foreach (var group in all.Where(tactic => tactic.Effect == TacticEffect.Martial && tactic.Category is >= 0 and <= 3)
            .GroupBy(tactic => tactic.Category!.Value))
        {
            int start = group.Key * 3;
            var tiers = group.OrderBy(tactic => tactic.TrainingRequirement).ThenBy(tactic => tactic.Id).ToArray();
            for (int index = 0; index < tiers.Length; index++)
            {
                int tier = Math.Min(index, 2);
                codes.TryAdd(tiers[index].Id, start + tier + 4);
                if (index < 3) forced.TryAdd(start + tier, tiers[index].Id);
            }
            excluded.Add(tiers[0].Id);
        }
        var construction = all.Where(tactic => tactic.Effect == TacticEffect.Construction)
            .OrderBy(tactic => tactic.TrainingRequirement).ThenBy(tactic => tactic.Id).FirstOrDefault();
        if (construction is not null) forced.Add(19, construction.Id);

        // The original table retains its historical scatter exclusions; additional authored IDs still participate.
        originalMapping &= forced.GetValueOrDefault(19, -1) == 19;
        var highest = TacticRule.HighestTrainingTier(all);
        var initial = all.Where(tactic => !highest.Contains(tactic.Id)).ToArray();
        return new(initial.ToDictionary(tactic => tactic.Id, tactic => tactic.Category!.Value),
            initial.ToDictionary(tactic => tactic.Id, tactic => tactic.TrainingRequirement),
            forced, codes, originalMapping ? null : excluded);
    }
}
