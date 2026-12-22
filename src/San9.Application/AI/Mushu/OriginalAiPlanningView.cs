using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI.Mushu;

/// <summary>Own orders and resources are live. Other forces share the same opening observation.</summary>
internal sealed class OriginalAiPlanningView(SimulationEngine engine, int owner, MushuAiState state)
{
    private WorldSnapshot? openingCache;
    private WorldSnapshot Opening => openingCache ??= state.TurnOpening is { } start && start.Clock == engine.Snapshot.Clock
        ? start : RecoverOpening(engine.Snapshot, state.AssaultObservation);
    private WorldSnapshot? committed;
    private WorldSnapshot? observed;
    private SimulationEngine? queries;

    internal WorldSnapshot World
    {
        get
        {
            if (MushuTuning.LiveEnemyInformation) return engine.Snapshot;
            var current = engine.Snapshot;
            if (!ReferenceEquals(committed, current))
            {
                var opening = Opening;
                observed = opening.Clock == current.Clock
                    ? Project(opening, current, owner, observed) : current;
                committed = current;
                queries = null;
            }
            return observed!;
        }
    }

    internal SimulationEngine Queries
    {
        get
        {
            if (MushuTuning.LiveEnemyInformation) return engine;
            var world = World;
            return queries ??= engine.ForPlanning(world);
        }
    }

    // Older saves may only carry the assault snapshot. Recover staged troop and officer reservations
    // and retain known marching orders. Unknown pre-order routes cannot be inferred from a replacement.
    private static WorldSnapshot RecoverOpening(WorldSnapshot current, OriginalAiAssaultObservation? assault)
    {
        var orders = assault?.Clock == current.Clock ? assault : null;
        var staged = current.Units.Where(u => u.CommandedThisXun && !u.HasEnteredDailyCycle).ToDictionary(u => u.Id);
        var credit = staged.Values.Where(u => u.ServicePlaceId is not null).ToLookup(u => u.ServicePlaceId!.Value);
        var tasks = current.Simulation.Tasks.Where(t => t.Started == current.Clock).ToLookup(t => t.OfficerId);
        var priorUnits = orders?.Units.ToDictionary(u => u.Id);
        var settlements = current.Settlements.Select(s =>
        {
            if (orders?.Garrisons.GetValueOrDefault(s.Id) is { } garrison && garrison.OwnerId == s.OwnerId)
                return s with { Soldiers = garrison.Soldiers, Morale = Math.Max(s.Morale, credit[s.Id].Select(u => u.Morale).DefaultIfEmpty().Max()) };
            uint restored = (uint)Math.Min(s.SoldierCapacity, (long)s.Soldiers + credit[s.Id].Where(u => u.OwnerId == s.OwnerId).Sum(u => (long)u.Soldiers));
            return restored == s.Soldiers ? s : s with { Soldiers = restored, Morale = Math.Max(s.Morale, credit[s.Id].Max(u => u.Morale)) };
        }).ToArray();
        var officers = current.Officers.Select(p =>
        {
            if (p.UnitId is int id && staged.TryGetValue(id, out var unit) && unit.OwnerId == p.OwnerId && unit.ServicePlaceId is int home)
                return p with { UnitId = null, SettlementId = home, Acted = false };
            return tasks[p.Id].Any(t => t.ForceId == p.OwnerId) ? p with { Acted = false } : p;
        }).ToArray();
        var units = current.Units.Where(u => !staged.ContainsKey(u.Id)).Select(u =>
            !u.CommandedThisXun ? u : priorUnits?.GetValueOrDefault(u.Id) ?? u with
            { Order = null, Waypoint = null, Lookahead = null, CommandedThisXun = false }).ToArray();
        return current with { Settlements = settlements, Officers = officers, Units = units,
            Simulation = current.Simulation with { Tasks = current.Simulation.Tasks.Where(t => t.Started != current.Clock).ToImmutableArray() } };
    }

    internal static WorldSnapshot Project(WorldSnapshot opening, WorldSnapshot current, int owner, WorldSnapshot? previous = null)
    {
        static HashSet<int> KnownOfficers(WorldSnapshot world, int owner)
        {
            var heldPlaces = world.Settlements.Where(s => s.OwnerId == owner).Select(s => s.Id).ToHashSet();
            var heldUnits = world.Units.Where(u => u.OwnerId == owner).Select(u => u.Id).ToHashSet();
            return world.Officers.Where(p => p.OwnerId == owner ||
                p.Status == OfficerStatus.Captive && (p.UnitId is int unit && heldUnits.Contains(unit) ||
                    p.SettlementId is int place && heldPlaces.Contains(place))).Select(p => p.Id).ToHashSet();
        }
        var openingPeople = KnownOfficers(opening, owner);
        var currentPeople = KnownOfficers(current, owner);
        HashSet<int> People(WorldSnapshot world) => ReferenceEquals(world, opening) ? openingPeople : currentPeople;

        var forces = Merge(opening.Forces, current.Forces, f => f.Id, (_, f) => f.Id == owner, previous?.Forces);
        var places = Merge(opening.Settlements, current.Settlements, p => p.Id,
            (_, p) => p.OwnerId == owner, previous?.Settlements);
        var officers = Merge(opening.Officers, current.Officers, p => p.Id, (world, p) => People(world).Contains(p.Id), previous?.Officers);
        var units = Merge(opening.Units, current.Units, u => u.Id, (_, u) => u.OwnerId == owner, previous?.Units);
        var corps = Merge(opening.Corps, current.Corps, c => c.Id, (_, c) => c.OwnerId == owner, previous?.Corps);
        // A settlement lost to another force during this xun can reference a corps that force created after the
        // opening snapshot; keep the projected snapshot structurally valid without revealing that force's treasury.
        var referencedCorps = places.Where(p => p.CorpsId is int).Select(p => p.CorpsId!.Value)
            .Concat(units.Where(u => u.CorpsId is int).Select(u => u.CorpsId!.Value)).ToHashSet();
        if (referencedCorps.Any(id => corps.All(c => c.Id != id)))
        {
            var knownCorps = corps.Select(c => c.Id).ToHashSet();
            var missingCorps = current.Corps.Where(c => referencedCorps.Contains(c.Id) && !knownCorps.Contains(c.Id)).ToArray();
            var knownOfficers = officers.Select(o => o.Id).ToHashSet();
            var extraLeaders = current.Officers.Where(o => missingCorps.Any(c => c.LeaderId == o.Id) &&
                !knownOfficers.Contains(o.Id)).ToArray();
            if (extraLeaders.Length > 0)
            {
                officers = officers.Concat(extraLeaders).OrderBy(o => o.Id).ToArray();
                knownOfficers.UnionWith(extraLeaders.Select(o => o.Id));
            }
            var projected = missingCorps.Select(c => c with
            {
                LeaderId = c.LeaderId is int leader && knownOfficers.Contains(leader) ? leader : null,
                Treasury = new CorpsTreasury(0, 0),
                Delegation = new GeneralDelegation()
            }).ToArray();
            corps = corps.Concat(projected).OrderBy(c => c.Id).ToArray();
        }
        var treasures = Merge(opening.Treasures, current.Treasures, t => t.Id, (world, t) => t.HolderId is int holder && People(world).Contains(holder), previous?.Treasures);
        var relations = Merge(opening.Relations, current.Relations, r => (r.FirstId, r.SecondId),
            (_, r) => r.FirstId == owner || r.SecondId == owner, previous?.Relations);
        var tasks = Merge(opening.Simulation.Tasks, current.Simulation.Tasks, t => t.Id,
            (_, t) => t.ForceId == owner, previous?.Simulation.Tasks);
        var requests = current.Simulation.AttackRequests
            .Where(r => r.RequesterForceId == owner || r.RequestedForceId == owner).ToImmutableArray();
        if (ReferenceEquals(forces, current.Forces) && ReferenceEquals(places, current.Settlements) &&
            ReferenceEquals(officers, current.Officers) && ReferenceEquals(units, current.Units) &&
            ReferenceEquals(corps, current.Corps) && ReferenceEquals(treasures, current.Treasures) &&
            ReferenceEquals(relations, current.Relations) && tasks.SequenceEqual(current.Simulation.Tasks) &&
            requests.Length == current.Simulation.AttackRequests.Length) return current;
        var simulation = current.Simulation with
        {
            Tasks = previous is not null && tasks.SequenceEqual(previous.Simulation.Tasks)
                ? previous.Simulation.Tasks : tasks.ToImmutableArray(),
            AttackRequests = previous is not null && requests.SequenceEqual(previous.Simulation.AttackRequests)
                ? previous.Simulation.AttackRequests : requests
        };
        return current with { Forces = forces, Settlements = places, Officers = officers, Units = units,
            Corps = corps, Treasures = treasures, Relations = relations, Simulation = simulation };

        IReadOnlyList<T> Merge<T, TKey>(IReadOnlyList<T> known, IReadOnlyList<T> live, Func<T, TKey> id,
            Func<WorldSnapshot, T, bool> owned, IReadOnlyList<T>? cached) where T : class where TKey : notnull
        {
            if (ReferenceEquals(known, live)) return live;
            var knownById = known.ToDictionary(id);
            var liveById = live.ToDictionary(id);
            var result = new List<T>(Math.Max(known.Count, live.Count));
            foreach (var item in known)
            {
                liveById.TryGetValue(id(item), out var updated);
                if (owned(opening, item) || updated is not null && owned(current, updated))
                {
                    if (updated is not null) result.Add(updated);
                }
                else result.Add(item);
            }
            result.AddRange(live.Where(item => !knownById.ContainsKey(id(item)) && owned(current, item)));
            if (cached is not null && result.SequenceEqual(cached)) return cached;
            if (result.SequenceEqual(live)) return live;
            return result.AsReadOnly();
        }
    }
}
