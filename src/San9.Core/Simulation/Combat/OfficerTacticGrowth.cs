using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class OfficerTacticGrowth
{
    internal static void Increase(WorldMutation world, int officerId, int category, int amount, List<DomainEvent> events)
    {
        if (category is < 0 or > 8 || amount <= 0) return;
        var officer = world.Officers[officerId];
        IncreaseRaw(world, officerId, category, (int)Math.Min(int.MaxValue, (long)amount * (officer.MasteredCategories.Contains(category) ? 3 : 1)), events);
    }

    internal static void IncreaseRaw(WorldMutation world, int officerId, int category, int amount, List<DomainEvent> events)
    {
        if (category is < 0 or > 8 || amount <= 0) return;
        var officer = world.Officers[officerId];
        int before = officer.TacticProficiencies[category];
        if (world.Companion.DynamicTacticProficiencyGrowth)
            amount = (int)Math.Min(int.MaxValue, (long)amount * Math.Clamp(4 - before / 250, 1, 4) / 3);
        int cap = world.OfficerGrowth.TacticProficiencyCap;
        var overrides = world.Companion.TacticProficiencyCaps;
        if (!overrides.IsEmpty && overrides.TryGetValue(officerId, out var caps) &&
            category < caps.Length && caps[category] > 0)
            cap = caps[category];
        int next = before >= cap ? before : (int)Math.Min(cap, before + (long)amount);
        if (next == before) return;
        world.Replace(officer with { TacticProficiencies = officer.TacticProficiencies.SetItem(category, next) });
        events.Add(new TacticProficiencyGrownEvent(world.Clock, officerId, category, before, next));
    }

    internal static void TryLearn(WorldMutation world, int officerId, TacticRule tactic, string stream, List<DomainEvent> events)
    {
        if (tactic.Category is not (>= 0 and <= 8)) return;
        var officer = world.Officers[officerId];
        int proficiency = officer.TacticProficiencies[tactic.Category!.Value];
        if (officer.LearnedTactics.Contains(tactic.Id) || proficiency < tactic.TrainingRequirement ||
            !TacticCombat.Roll(world, stream, Math.Min(70, (proficiency - tactic.TrainingRequirement) / 5 + 30))) return;
        Grant(world, officerId, tactic.Id, events, TacticLearningOrigin.Practice);
    }

    internal static void Grant(WorldMutation world, int officerId, TacticRule tactic, List<DomainEvent> events)
    {
        if (tactic.Category is not (>= 0 and <= 8)) return;
        Grant(world, officerId, tactic.Id, events);
    }

    internal static void Grant(WorldMutation world, int officerId, int tacticId, List<DomainEvent> events,
        TacticLearningOrigin origin = TacticLearningOrigin.Grant)
    {
        var officer = world.Officers[officerId];
        if (officer.LearnedTactics.Contains(tacticId)) return;
        world.Replace(officer with { LearnedTactics = officer.LearnedTactics.Add(tacticId) });
        events.Add(new TacticLearnedEvent(world.Clock, officer.Id, tacticId)
            { Origin = origin, Occurrence = PersonOccurrence.Capture(world, officer) });
    }
}
