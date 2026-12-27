using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>AttacksOwn marks enemy units attacking one of the player's settlements (cities or facilities);
/// AttacksOther marks units fighting another force. The batch list puts AttacksOwn first and third-party fights last.</summary>
public sealed record BatchTarget(int Id, int? Destination, int? Days, uint Soldiers, bool AttacksOwn = false, bool AttacksOther = false);
public sealed record StrategyPick(int Unit, UnitStrategyKind Kind, int Actor, long Days, AdviserOpinion Opinion);
public sealed record DispatchResult(StrategyPick Pick, CommandRejection Rejection);

/// <summary>Read-only planning against a single revision. Dispatch uses ordinary, sequential commands.</summary>
public sealed class BatchStrategy
{
    private readonly GameSession session;
    private readonly MissionDraft draft;
    private readonly int force;
    private readonly Dictionary<(int, UnitStrategyKind), StrategyPick[]> options = [];
    private bool submitted;
    public IReadOnlyList<BatchTarget> Targets { get; }
    public bool Current => !submitted && draft.IsCurrent && session.CanEditWorld && session.View.PlayerForceId == force;

    public BatchStrategy(GameSession session, MissionDraft draft)
    {
        this.session = session;
        this.draft = draft;
        force = draft.View.RequirePlayerForce();
        var world = draft.View.World;
        var opposite = new MissionDraft(session, draft.Home.Id, draft.Kind == "disorder" ? "false-report" : "disorder");
        var ids = draft.Targets.Union(opposite.Targets).ToHashSet();
        double Distance(int id)
        {
            if (session.MilitaryRules is not { } military || !military.TryPlace(draft.Home, out var place)) return 0;
            var position = world.Units.First(u => u.Id == id).Position;
            double x = (double)position.X - place.Position.X, y = (double)position.Y - place.Position.Y;
            return x * x + y * y;
        }
        var settlementOwners = world.Settlements.ToDictionary(s => s.Id, s => s.OwnerId);
        Targets = world.Units.Where(unit => ids.Contains(unit.Id)).Select(unit =>
        {
            var order = world.Simulation.OtherForceOrdersVisible ? unit.EffectiveOrder : null;
            int? destination = order?.Kind == MilitaryOrderKind.AttackSettlement ? order.SettlementId : null;
            bool attacksOwn = destination is int ownId && settlementOwners.GetValueOrDefault(ownId) == force;
            bool attacksOther = destination is int otherId && settlementOwners.GetValueOrDefault(otherId) is int owner && owner != force;
            return new BatchTarget(unit.Id, destination, order is null ? null : draft.View.VisibleHostileArrival(unit.Id), unit.Soldiers, attacksOwn, attacksOther);
        }).OrderBy(t => t.AttacksOwn ? 0 : t.AttacksOther ? 2 : 1)
          .ThenBy(t => t.Days ?? int.MaxValue).ThenBy(t => t.Days is null ? Distance(t.Id) : 0)
          .ThenByDescending(t => t.Soldiers).ThenBy(t => t.Id).ToArray();
    }

    public bool InFlight(int unit, UnitStrategyKind kind) => draft.View.World.Simulation.Tasks.Any(t =>
        t.ForceId == force && t.Journey?.UnitStrategy is { } m && m.TargetUnitId == unit && m.Strategy == kind);

    public IReadOnlyList<StrategyPick> Options(int unit, UnitStrategyKind kind)
    {
        if (!Current || kind is not (UnitStrategyKind.Disorder or UnitStrategyKind.FalseReport)) return [];
        if (options.TryGetValue((unit, kind), out var cached)) return cached;
        var target = draft.View.World.Units.FirstOrDefault(u => u.Id == unit);
        if (target is null || !(target.Condition == UnitCondition.Normal ||
            kind == UnitStrategyKind.FalseReport && target.Condition == UnitCondition.NoFormation)) return [];
        var choices = new List<StrategyPick>();
        foreach (int actor in draft.Actors)
        {
            var preview = session.GetMissionPreparation(new("player"), Command(unit, kind, actor));
            if (preview.Rejection != CommandRejection.None || preview.JourneyDays is not long days) continue;
            var advice = session.GetUnitStrategyAdvice(force, actor, kind, unit);
            if (advice.Rejection == CommandRejection.None) choices.Add(new(unit, kind, actor, days, advice.Opinion));
        }
        // Draft actors are already in intelligence / id order; stable sorting preserves this tie-break.
        return options[(unit, kind)] = choices.OrderByDescending(p => MissionDraft.AdvicePriority(p.Opinion))
            .ThenBy(p => p.Days).ToArray();
    }

    private UnitStrategyCommand Command(int unit, UnitStrategyKind kind, int actor) =>
        new(Guid.NewGuid(), force, session.Snapshot.Simulation.NextSequence, actor, kind, unit);

    // Augment existing assignments only when no free candidate is available. Earlier targets stay covered.
    public static Dictionary<int, StrategyPick> Match(IReadOnlyList<StrategyPick[]> rows, IEnumerable<StrategyPick> locked)
    {
        var result = locked.ToDictionary(p => p.Unit);
        var busy = result.Values.Select(p => p.Actor).ToHashSet();
        var owners = new Dictionary<int, int>();
        bool Assign(int row, HashSet<int> seen)
        {
            foreach (bool occupied in new[] { false, true })
            foreach (var pick in rows[row])
            {
                if (busy.Contains(pick.Actor) || owners.TryGetValue(pick.Actor, out int previous) != occupied || !seen.Add(pick.Actor)) continue;
                if (occupied && !Assign(previous, seen)) continue;
                owners[pick.Actor] = row;
                result[pick.Unit] = pick;
                return true;
            }
            return false;
        }
        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Length > 0 && !result.ContainsKey(rows[i][0].Unit)) Assign(i, []);
        return result;
    }

    public IReadOnlyList<DispatchResult> Dispatch(IReadOnlyList<StrategyPick> picks)
    {
        if (!Current || picks.Count == 0 || picks.DistinctBy(p => p.Actor).Count() != picks.Count ||
            picks.DistinctBy(p => p.Unit).Count() != picks.Count || picks.Any(p => !Options(p.Unit, p.Kind).Contains(p))) return [];
        submitted = true;
        var results = new List<DispatchResult>();
        foreach (var pick in picks)
        {
            if (!session.CanEditWorld || session.View.PlayerForceId != force) break;
            var command = Command(pick.Unit, pick.Kind, pick.Actor);
            var rejection = session.GetMissionPreparation(new("player"), command).Rejection;
            if (rejection == CommandRejection.None) rejection = session.Execute(new("player"), command).Submission.Rejection;
            results.Add(new(pick, rejection));
        }
        return results;
    }
}
