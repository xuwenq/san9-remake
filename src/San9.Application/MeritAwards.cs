using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

/// <summary>
/// Books merit at the moment the deed happens, so the board never has to re-derive attribution later.
/// Only the player's own officers earn merit; the ledger merges credits after per-operation rounding.
/// <para>Conversion (raw units → points): 4 losses = 1, 2 durability = 1, one capture = 500 shared by siege
/// contribution, 10 development points = 1, 1000 gold found = 1. Killing a full-strength 10,000-man army is worth
/// 2,500 points, five times one capture: 灭敌 was still reading as a rounding error next to 内政 at 20 losses per
/// point, so 2026-12-12 按玩家口径再乘 5（20 → 4）。</para>
/// </summary>
internal static class MeritAwards
{
    internal const double LossesPerPoint = 4;
    internal const double DurabilityPerPoint = 2;
    internal const double CapturePoints = 500;
    internal const double DevelopmentPerPoint = 10;
    internal const double MoneyPerPoint = 1000;
    internal const double RecruitFree = 300;
    internal const double Poach = 600;
    internal const double TraineeFound = 200;
    internal const double DiscoverOfficer = 200;
    internal const double TreasureFound = 300;
    internal const double StrategyPoints = 120;
    internal const double StrategyLinkPoints = 40;

    internal static IReadOnlyList<ChronicleFact> Read(StrategySnapshot before, StrategySnapshot after, IReadOnlyList<DomainEvent> events)
    {
        int? player = before.World.Simulation.Controls.Where(c => c.Kind == ControllerKind.Player).Select(c => (int?)c.ForceId).FirstOrDefault();
        if (player is not int owner) return [];
        var totals = new Dictionary<(int Officer, MeritDimension Dimension), double>();
        void Award(int? officer, MeritDimension dimension, double points)
        {
            if (officer is not int id || points <= 0 || OwnerOf(id) != owner) return;
            totals[(id, dimension)] = totals.GetValueOrDefault((id, dimension)) + points;
        }
        int? OwnerOf(int officer) => before.World.Officers.FirstOrDefault(p => p.Id == officer)?.OwnerId
            ?? after.World.Officers.FirstOrDefault(p => p.Id == officer)?.OwnerId;
        UnitState? Unit(int id) => before.World.Units.FirstOrDefault(u => u.Id == id) ?? after.World.Units.FirstOrDefault(u => u.Id == id);
        int[] MembersOf(int id) => before.World.Officers.Where(p => p.UnitId == id && p.IsServing).Select(p => p.Id).ToArray();
        // 城／据点当攻击方（守军反击、城里放箭）时没有 UnitId 成员表，只按部队查会把守军的歼敌整块漏掉。
        int[] GarrisonOf(int id) => before.World.Officers.Where(p => p.SettlementId == id && p.IsServing).Select(p => p.Id).ToArray();
        var casts = events.OfType<TacticActivatedEvent>().ToArray();

        foreach (var fact in events)
            switch (fact)
            {
                // A tactic's damage belongs to the officer who cast it; an ordinary attack's belongs to the unit's
                // officers in equal shares.
                case BattleDamageEvent damage:
                {
                    int? caster = damage.TacticId is int tactic
                        ? casts.LastOrDefault(c => c.TacticId == tactic && c.SourceId == damage.AttackerId && c.SourceIsSettlement == damage.AttackerIsSettlement)
                            is { Participants.Length: > 0 } cast ? cast.Participants[0].OfficerId : null
                        : null;
                    if (caster is int officer)
                    {
                        Award(officer, MeritDimension.EnemyDefeated, damage.SoldierLoss / LossesPerPoint);
                        Award(officer, MeritDimension.Siege, damage.DurabilityLoss / DurabilityPerPoint);
                    }
                    else if ((damage.AttackerIsSettlement ? GarrisonOf(damage.AttackerId) : MembersOf(damage.AttackerId)) is { Length: > 0 } members)
                    {
                        double share = 1d / members.Length;
                        foreach (int member in members)
                        {
                            Award(member, MeritDimension.EnemyDefeated, damage.SoldierLoss / LossesPerPoint * share);
                            Award(member, MeritDimension.Siege, damage.DurabilityLoss / DurabilityPerPoint * share);
                        }
                    }
                    break;
                }
                case SettlementCapturedEvent { Destroyed: false, Source.ForceId: int winner } capture when winner == owner:
                {
                    var contribution = before.World.Settlements.FirstOrDefault(s => s.Id == capture.SettlementId)
                        ?.SiegeContributions?.GetValueOrDefault(winner);
                    if (contribution is null || contribution.Units.Count == 0) break;
                    long total = contribution.Units.Values.Sum();
                    if (total <= 0) break;
                    foreach (var (unitId, score) in contribution.Units)
                        Award(Unit(unitId)?.CommanderId, MeritDimension.CityCapture, CapturePoints * score / total);
                    break;
                }
                case TacticActivatedEvent scheme when (TacticEffect)scheme.Effect is not (TacticEffect.Martial or TacticEffect.Construction or TacticEffect.FacilityAttack or TacticEffect.FormationTechnology or TacticEffect.StoneFormation):
                {
                    if (scheme.Participants.IsDefaultOrEmpty) break;
                    Award(scheme.Participants[0].OfficerId, MeritDimension.Strategy, StrategyPoints);
                    for (int index = 1; index < scheme.Participants.Length; index++)
                        Award(scheme.Participants[index].OfficerId, MeritDimension.Strategy, StrategyLinkPoints);
                    break;
                }
                case DevelopmentCompletedEvent { Increment: > 0, Command.OfficerIds: { Length: > 0 } officers } development:
                {
                    double share = (double)development.Increment / DevelopmentPerPoint / officers.Length;
                    foreach (int officer in officers) Award(officer, MeritDimension.Domestic, share);
                    break;
                }
                case SearchResolvedEvent { Money: > 0 } search:
                    Award(search.OfficerId, MeritDimension.Domestic, search.Money / MoneyPerPoint);
                    break;
                // 宝物并入内政：和探索得金同一条口径，都是"带回来的实物"。
                case SearchResolvedEvent { Result: SearchResultKind.Treasure } treasure:
                    Award(treasure.OfficerId, MeritDimension.Domestic, TreasureFound);
                    break;
                case RecruitmentResolvedEvent { Success: true } recruit:
                    Award(recruit.OfficerId, MeritDimension.Talent,
                        before.World.Officers.FirstOrDefault(p => p.Id == recruit.TargetOfficerId)?.OwnerId is null ? RecruitFree : Poach);
                    break;
                case SearchResolvedEvent { DiscoveredOfficerId: not null } discovery:
                    Award(discovery.OfficerId, MeritDimension.Talent, DiscoverOfficer);
                    break;
                // 烧讨打掉的城墙耐久与攻城同一个口径，计入攻坚（计策类兵法另有 120 分的智略计策）。
                case BurnResolvedEvent { Success: true, DurabilityLoss: > 0 } burned:
                    Award(burned.OfficerId, MeritDimension.Siege, burned.DurabilityLoss / DurabilityPerPoint);
                    break;
                case TraineeActivatedEvent trainee:
                    Award(trainee.OfficerId, MeritDimension.Talent, TraineeFound);
                    break;
            }

        var clock = after.World.Clock;
        var emptyValues = System.Collections.Immutable.ImmutableDictionary<string, Presentation.MessageBinding>.Empty;
        var emptyKeys = System.Collections.Immutable.ImmutableDictionary<string, string>.Empty;
        var facts = new List<ChronicleFact>();
        foreach (var ((officer, dimension), points) in totals)
        {
            long rounded = (long)Math.Round(points, MidpointRounding.AwayFromZero);
            if (rounded <= 0) continue;
            facts.Add(new(clock, owner, ChronicleForkMessages.MeritRole, null, emptyValues, emptyKeys)
            { Merit = new MeritEntry(officer, dimension, rounded) });
        }
        return facts;
    }
}

/// <summary>
/// Version 144 stores the board inside History. Each key owns its first chronological
/// slot. Later credits update that slot without moving journal lines or changing their
/// attribution. The index is derived and travels with the immutable operation state.
/// </summary>
internal sealed class MeritLedger
{
    private readonly record struct Key(int Force, int Officer, MeritDimension Dimension);
    private readonly ImmutableDictionary<Key, int> _slots;
    internal ImmutableList<ChronicleFact> History { get; }
    internal static MeritLedger Empty { get; } = new([], ImmutableDictionary<Key, int>.Empty);

    private MeritLedger(ImmutableList<ChronicleFact> history, ImmutableDictionary<Key, int> slots)
        => (History, _slots) = (history, slots);

    internal IEnumerable<MeritEntry> ForForce(int force) => _slots
        .Where(pair => pair.Key.Force == force).Select(pair => pair.Value).Order()
        .Select(index => History[index].Merit!);

    // Restoration must not reapply the journal's duplicate suppression or score
    // past events again. Even equal point awards in the same xun count separately.
    internal static MeritLedger Restore(ImmutableList<ChronicleFact> history) =>
        history.IsEmpty ? Empty : Empty.Book(history);

    internal MeritLedger Append(IReadOnlyList<ChronicleFact> facts)
    {
        if (facts.Count == 0) return this;
        var journal = ChronicleHistory.Append(History, facts.Where(f => f.Merit is null).ToArray());
        var next = ReferenceEquals(journal, History) ? this : new MeritLedger(journal, _slots);
        return facts.Any(f => f.Merit is not null) ? next.Book(facts.Where(f => f.Merit is not null)) : next;
    }

    private MeritLedger Book(IEnumerable<ChronicleFact> additions)
    {
        var history = History.ToBuilder();
        var slots = _slots.ToBuilder();
        foreach (var fact in additions)
        {
            if (fact.Merit is not { } award)
            {
                history.Add(fact);
                continue;
            }
            if (fact.Role != ChronicleForkMessages.MeritRole || !Enum.IsDefined(award.Dimension) || award.Points < 0)
                throw new ArgumentException("Invalid merit entry.");
            var key = new Key(fact.ForceId, award.OfficerId, award.Dimension);
            if (!slots.TryGetValue(key, out int index))
            {
                slots.Add(key, history.Count);
                history.Add(fact);
                continue;
            }
            var first = history[index];
            var prior = first.Merit!;
            if (award.Points > long.MaxValue - prior.Points)
                throw new ArgumentException("Merit total exceeds its storage range.");
            history[index] = first with { Merit = prior with { Points = prior.Points + award.Points } };
        }
        return new(history.ToImmutable(), slots.ToImmutable());
    }
}
