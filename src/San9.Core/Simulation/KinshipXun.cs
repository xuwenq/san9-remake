using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// 旬边界上的亲属系统调度：怀孕 → 临盆 → 取名待决 → 培养 → 成年。
/// 每条记录自己按“起始旬 + 进度”判断是否该走下一步，所以日推进把同一旬调用十次也不会重复结算。
/// </summary>
public static class KinshipXun
{
    public static bool BlocksAdvance(SimulationState simulation) =>
        PendingDecisions(simulation).Any();

    public static IEnumerable<VirtualChildRecord> PendingDecisions(SimulationState simulation, int? preferredForce = null) =>
        simulation.VirtualChildren
            .Where(child => (!child.Named || !child.PendingTacticChoices.IsDefaultOrEmpty ||
                    simulation.VirtualChildrenEnabled && child.PendingTeaching is not null) &&
                simulation.Controls.Any(seat => seat.ForceId == child.ForceId && seat.Kind == ControllerKind.Player))
            .OrderBy(child => child.ForceId != preferredForce).ThenBy(child => child.Named)
            .ThenBy(child => child.BornXun).ThenBy(child => child.Id);

    internal static void Process(WorldMutation world, List<DomainEvent> events, MilitaryRulebook? military)
    {
        var clock = world.Clock;
        // 没有孕期、子嗣或已初始化的亲属势力时，不写幂等标记，避免影响普通剧本的确定性状态。
        if (world.Simulation.Pregnancies.IsDefaultOrEmpty && world.Simulation.VirtualChildren.IsDefaultOrEmpty &&
            world.Simulation.KinshipForces.IsDefaultOrEmpty && !KinshipPregnancy.HasOpeningFamilies(world)) return;
        // 逐日推进到了旬首且已结算完上一旬才生成待决。旬首那一刻的边界可能还挂着别的待决（决斗、狙击、
        // 民情），整段推进要等它们答完才会落地成 Stable；按 Stable 判会把怀孕与培养整旬吞掉，所以两种都算。
        if (!clock.IsXunBoundary) return;
        if (world.Simulation.Boundary is not (SimulationBoundary.Stable or SimulationBoundary.AwaitingDecision)) return;
        int xun = KinshipRules.CurrentXun(clock);
        if (xun <= world.Simulation.LastKinshipXun) return;
        world.SetSimulation(world.Simulation with { LastKinshipXun = xun });
        KinshipPregnancy.Process(world, xun, events, military);
        KinshipTraining.Process(world, xun, events, military);
    }
}
