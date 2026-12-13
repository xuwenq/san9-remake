using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private enum SortieApproach { Standard, Siege, Ranged, Field, Occupy }
    private sealed record SortieCandidate(DeployUnitCommand Command, int Days, long OnRoute);
    private sealed record SortieParty(FormationRule Formation, OfficerState[] People,
        Dictionary<int, int?>? Tactics = null);
    private readonly record struct SortieMember(OfficerState Person, TacticRule? Skill, bool Unlocks);

    // Planning heuristic, not a combat threshold.
    private const int StrongLeadership = 80;
    private readonly record struct EscortBudget(int Slots, int Strong, bool CanFill);

    private EscortBudget PlanEscorts(OfficerState[] officers, int index, int squads,
        List<OfficerState> escorts, int limit)
    {
        int remaining = squads - index;
        int spare = Math.Min(escorts.Count, limit);
        int strong = escorts.Count(p => Ability(p).Leadership >= StrongLeadership);
        int laterNeeds = officers.Skip(index + 1).Take(remaining - 1)
            .Count(p => Ability(p).Leadership < StrongLeadership);
        int need = Ability(officers[index]).Leadership < StrongLeadership && strong > 0 && spare > 0 ? 1 : 0;
        int reserved = Math.Min(laterNeeds, Math.Min(spare, strong) - need);
        int slots = Math.Min(4, Math.Min(spare - reserved, Math.Max(need, spare / remaining)));
        bool canFill = spare >= 4L * remaining;
        // If most available escorts are strong, do not leave compatible partners
        // behind just because the current commander is also strong.
        int share = Math.Max(need, slots - (escorts.Count - strong));
        return new(slots, canFill ? strong - reserved : share, canFill);
    }

    // Build the roster and the actual equipment together. Only martial tactics of
    // one category can respond to each other. Other skills do not count as links.
    private SortieParty? SortieTeam(OfficerState leader, List<OfficerState> escorts, EscortBudget budget,
        uint soldiers,
        SortieApproach approach, FormationRule[] land, Dictionary<int, TacticRule[]> known)
    {
        bool siege = approach is SortieApproach.Siege or SortieApproach.Ranged;
        bool Useful(TacticRule? t) => t is not null && (!siege || t.AffectsFacilities);
        bool SiegeEngine(FormationRule f) => Policy.Formations.Any(p => p.Value == f.Id &&
            p.Key is OriginalAiFormationRole.Ram or OriginalAiFormationRole.Catapult or
                OriginalAiFormationRole.SiegeTower or OriginalAiFormationRole.Elephant);
        bool historical = World.Simulation.NewGame.Mode == GameMode.Historical;
        var pool = escorts.Prepend(leader).ToArray();
        SortieParty? best = null;
        (uint Troops, long Strength, int Specialists, int Attack, int Range, int Cost, int Order) bestScore = default;
        foreach (var f in land)
        {
            if (approach != SortieApproach.Siege && SiegeEngine(f)) continue;
            int slots = Math.Min(budget.Slots, f.OfficerCapacity - 1);
            var options = pool.Select(p => (Person: p,
                Unlocks: f.RequiredTacticId is int tech &&
                    TacticAvailability.HasForMembers(tech, [p], Force, World.Treasures, Treasures),
                Skills: known[p.Id].Where(t => rules.SupportsTactic(t, f, engine.Companion))
                    .OrderByDescending(Useful).ThenByDescending(t => t.Power)
                    .ThenByDescending(t => p.TacticProficiencies[t.Category!.Value]).ThenBy(t => t.Id).ToArray())).ToArray();
            if (f.RequiredTacticId.HasValue && !options.Any(o => o.Unlocks)) continue;
            var categories = options.SelectMany(o => o.Skills)
                .Where(t => Useful(t) && t.Effect == TacticEffect.Martial)
                .Select(t => t.Category).Distinct().Order().Append(null);
            foreach (int? category in categories)
            {
                bool Match(TacticRule? t) => category.HasValue && Useful(t) &&
                    t!.Effect == TacticEffect.Martial && t.Category == category;
                var members = options.Select(o => new SortieMember(o.Person,
                    (category.HasValue ? o.Skills.FirstOrDefault(Match) : null) ?? o.Skills.FirstOrDefault(), o.Unlocks)).ToArray();
                var team = new List<SortieMember> { members[0] };
                bool needsTech = f.RequiredTacticId.HasValue && !members[0].Unlocks;
                int leadership = Ability(leader).Leadership;
                int remainingStrong = budget.Strong;
                int multiplier = CompanionBattleRules.LinkMultiplier(engine.Companion, f, rules);
                var ranked = members.Skip(1).OrderByDescending(m => needsTech && m.Unlocks)
                    .ThenByDescending(m => leadership < StrongLeadership && Ability(m.Person).Leadership >= StrongLeadership)
                    .ThenByDescending(m => Match(m.Skill))
                    .ThenByDescending(m => Useful(m.Skill))
                    .ThenByDescending(m => m.Skill?.Power ?? -1)
                    .ThenByDescending(m => m.Skill?.Category is int c ? m.Person.TacticProficiencies[c] : 0)
                    .ThenByDescending(m => Match(m.Skill) && Match(members[0].Skill)
                        ? rules.LinkRules.Chance(leader, m.Person, multiplier, historical) : 0)
                    .ThenByDescending(m => Ability(m.Person).War)
                    .ThenBy(m => m.Person.Id);
                foreach (var m in ranked)
                {
                    if (team.Count == slots + 1) break;
                    int command = Ability(m.Person).Leadership;
                    bool improves = leadership < StrongLeadership && command > leadership;
                    if (command >= StrongLeadership && remainingStrong == 0) continue;
                    if (needsTech && !m.Unlocks) break;
                    if (!needsTech && !budget.CanFill && !improves
                        && !(category.HasValue ? Match(m.Skill) : Useful(m.Skill))) continue;
                    if (command >= StrongLeadership) remainingStrong--;
                    team.Add(m);
                    needsTech = false;
                    leadership = Math.Max(leadership, command);
                }
                if (needsTech) continue;
                bool favored = category is int c && f.Tactics?.FavoredCategories.Contains(c) == true;
                // Compare the leading hit and the expected contribution of responders.
                var chain = team.Where(m => Match(m.Skill)).OrderByDescending(m => m.Skill!.Power).ToArray();
                if (category.HasValue && chain.Length == 0) continue;
                long strength = 0;
                if (chain.Length > 0)
                {
                    var primary = chain[0];
                    strength = primary.Skill!.Power * 100L;
                    foreach (var m in chain.Skip(1))
                        strength += m.Skill!.Power * (long)Math.Min(100,
                            rules.LinkRules.Chance(primary.Person, m.Person, multiplier, historical));
                    // Equipment alone cannot trigger a tactic on a formation with no opportunity.
                    strength *= f.Tactics?.OpportunityChance ?? 0;
                    if (favored) strength *= 2;
                }
                int attack = (siege ? f.Combat?.AgainstGarrison : f.Combat?.AgainstUnits) ?? 0;
                var score = (Math.Min(soldiers, f.SoldierCapacity), strength, team.Count(m => Useful(m.Skill)), attack,
                    f.Attack?.Range ?? 0, -f.DeploymentCost, -f.Id);
                if (best is not null && score.CompareTo(bestScore) <= 0) continue;
                bestScore = score;
                var front = team.OrderByDescending(m => f.DoublesDuelChance ? Ability(m.Person).War : 0)
                    .ThenByDescending(m => Match(m.Skill)).ThenByDescending(m => Useful(m.Skill))
                    .ThenByDescending(m => m.Skill?.Power ?? -1)
                    .ThenByDescending(m => Ability(m.Person).War).ThenBy(m => m.Person.Id);
                best = new(f, front.Select(m => m.Person).ToArray(), team.ToDictionary(m => m.Person.Id, m => m.Skill?.Id));
            }
        }
        return best;
    }

    private bool LaunchSortie(SettlementState target, int objective, SettlementState[] sources, out bool occupation)
    {
        occupation = false;
        int maxUnits = limit - attempts;
        if (maxUnits <= 0 || CampaignPlan?.ShouldWait(target.Id) == true) return false;

        // A roadblock on the route to the primary city belongs to that campaign,
        // even if the obstacle itself lies in another city's territory.
        const int secondaryMarchDays = 60; // Two 30-day planning periods.
        bool secondary = target.Kind != SettlementKind.City && CampaignPlan?.TargetId is int primaryCity &&
            objective != primaryCity && target.Id != primaryCity && City(target.Id) != City(primaryCity) &&
            World.Settlements.Any(s => s.Id == primaryCity && s.Kind == SettlementKind.City);
        var order = new MilitaryOrder(MilitaryOrderKind.AttackSettlement, null, target.Id);
        var assigned = World.Units.Where(u => Active(u) && u.OwnerId == Owner &&
            u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement, SettlementId: var place } && place == target.Id).ToArray();
        long garrison = Defense(target);
        bool vacant = garrison == 0 && target.CanHostPersons &&
            !World.Officers.Any(p => p.SettlementId == target.Id && p.IsServing && !p.IsDormant);
        // Defense already counts units waiting to leave the target. They can still
        // intercept a siege train, but must not add their strength a second time.
        bool QueuedAtTarget(UnitState unit) => !unit.HasEnteredDailyCycle && unit.ServicePlaceId == target.Id;
        var enemies = World.Units.Where(u => Active(u) && Opponent(u.OwnerId)).ToArray();
        var localField = enemies.Where(u => QueuedAtTarget(u) || u.EffectiveOrder?.SettlementId == target.Id ||
            rules.RegionAt(u.Position) is int region && City(region) == City(target.Id)).ToArray();
        // A single-city corps must be able to break out without waiting for
        // another staging city. Multiple bases can mass a full siege column.
        bool canConcentrate = CampaignPlan?.CanConcentrate == true;
        long walls = canConcentrate ? EnhancedCampaignPlan.FortResistance(target) : 0L;
        // A small increase in desired strength should not force a second
        // full-sized city column for an outpost that only needs one.
        if (walls > 0 && walls * 3 / 2 < sources.Max(MinimumAttack)) walls = 0;
        long defense = garrison + walls + localField.Where(u => !QueuedAtTarget(u) && (u.OwnerId == target.OwnerId || vacant))
            .Sum(u => (long)u.Soldiers) / 2;
        // Size the assault so a city with only a token garrison still leaves
        // enough men to occupy it and attack the next position.
        long Desired(long strength) => target.Kind == SettlementKind.City && !vacant && CampaignPlan?.CanConcentrate == true
            ? Math.Max(60000L, strength * 150 / 100) : Math.Max(5000L, strength * 150 / 100);
        var incoming = assigned.Select(u => (Unit: u, Days: RouteTo(u, order, u.Id)?.Days + u.DepartureDaysRemaining))
            .Where(entry => entry.Days.HasValue).ToArray();

        var staffed = World.Officers.Where(p => p.IsServing && !p.IsDormant && p.UnitId is null && p.SettlementId.HasValue)
            .Select(p => p.SettlementId!.Value).ToHashSet();
        var interceptors = World.Settlements.Where(s => !s.IsDestroyed && !s.IsDormant && Opponent(s.OwnerId) &&
            s.Soldiers >= MinimumAttack(s) && staffed.Contains(s.Id)).Select(s => s.Id).ToHashSet();
        // A field force can intercept in transit without targeting either endpoint.
        // Reuse the actual cells and avoid counting a local defender a second time.
        var outside = enemies.ExceptBy(localField.Select(u => u.Id), u => u.Id)
            .Select(u => (Unit: u, Area: new MapOccupancy(u.Position, rules.UnitFootprint(u)),
                Radius: Math.Max(MapCoordinates.UnitsPerCell, rules.Formation(u).Attack?.Range ?? 0))).ToArray();
        var hostileFire = World.Settlements.Where(s => vacant && s.Id != target.Id && !s.IsDestroyed && !s.IsDormant &&
                Opponent(s.OwnerId) && rules.TryPlace(s, out _) && rules.FacilityAttack(s).Attack is not null)
            .Select(s => (Place: s, Area: rules.SettlementArea(s))).ToArray();
        var risks = new Dictionary<Route, (bool Exposed, long OnRoute)>();
        (bool Exposed, long OnRoute) Risk(Route route)
        {
            if (risks.TryGetValue(route, out var result)) return result;
            long contact = outside.Where(e => route.Cells.Any(cell =>
                e.Area.IntersectsExpanded(new(MapCoordinates.Center(cell), new(1, 1)), e.Radius)))
                .Sum(e => (long)e.Unit.Soldiers);
            bool exposed = contact > 0 || localField.Length != 0 || interceptors.Contains(target.Id) || route.Obstacle ||
                route.Cells.Any(cell =>
                {
                    var point = MapCoordinates.Center(cell);
                    return rules.RegionAt(point) is int region && interceptors.Contains(region) ||
                        hostileFire.Any(f => f.Area.IntersectsExpanded(new(point, new(1, 1)),
                            rules.FacilityAttackRange(f.Place, point, World.Settlements)));
                });
            return risks[route] = (exposed, contact);
        }

        var candidates = new List<SortieCandidate>();
        var scouts = new List<SortieCandidate>();
        foreach (var source in sources.OrderByDescending(s => s.Soldiers).ThenBy(s => s.Id))
        {
            long plannedGuard = CampaignPlan?.AttackReserveFor(source.Id, target.Id) ?? 0L;
            long homeFloor = Reserve(source);
            long available = source.Soldiers - Math.Max(homeFloor, plannedGuard);
            var officers = CommandersAt(source.Id).Where(p => !ProtectRuler || p.Id != Force.LeaderId)
                .OrderByDescending(Capacity).ToArray();
            int keep = CampaignPlan?.ReliefBases.Contains(source.Id) == true ? 2 : 1;
            if (available < 1 || officers.Length <= keep || AttackFormation(source.Id) is not { } basic ||
                RouteFrom(source, basic.Land, basic.Naval, order, Policies()) is not { HostileBuilding: false } first) continue;
            var risk = Risk(first);
            bool underAttack = Pressure(source.Id, true).Any(u => Opponent(u.OwnerId));
            bool exposed = risk.Exposed || underAttack;

            SortieCandidate? Candidate(SortieParty party, uint soldiers, SortieApproach approach)
            {
                var command = Deployment(source, party.People, soldiers, order, target, null, false,
                    approach: approach, party: party);
                if (command is null || Departure(source, command.FormationId, command.NavalFormationId, command.Policies) is not { } unit ||
                    RouteTo(unit with { Soldiers = command.Soldiers }, order) is not { HostileBuilding: false } route ||
                    approach is SortieApproach.Siege or SortieApproach.Occupy && Risk(route).Exposed ||
                    approach == SortieApproach.Ranged && Risk(route).OnRoute > 0) return null;
                if (secondary && !vacant && assigned.Length == 0 && CampaignPlan?.RallyId == source.Id &&
                    route.Days > secondaryMarchDays)
                {
                    if (TraceForce is not null) Trace($"sortie-detour target={target.Id} eta={route.Days} goal={CampaignPlan.TargetId}");
                    return null;
                }
                return new(command, route.Days, Risk(route).OnRoute);
            }

            if (vacant && !exposed)
            {
                // A single inexpensive detachment keeps the main army available for another objective.
                if (assigned.Length != 0) continue;
                if (officers.LastOrDefault(p => p.Id != Force.LeaderId) is { } scout)
                    foreach (var f in AvailableFormations([scout], false, Corps.Treasury.Money)
                        .Where(f => f.Combat is not null && f.Attack is not null).OrderBy(f => f.DeploymentCost)
                        .ThenByDescending(f => f.MovementBudget).ThenBy(f => f.Id))
                    {
                        if (Candidate(new(f, [scout]), 1, SortieApproach.Occupy) is not { } small) continue;
                        scouts.Add(small);
                        break;
                    }
                continue;
            }

            // A defended approach to an empty local post needs a real escort. A
            // forward base with spare troops can lend part of its precautionary reserve,
            // but never the response to an actual attack or its own garrison floor.
            if (canConcentrate && vacant && source.Kind != SettlementKind.City &&
                City(source.Id) == City(target.Id) && !underAttack)
            {
                const long localGuardFloor = 20000;
                long retain = Math.Max(homeFloor, localGuardFloor);
                available = Math.Max(available, source.Soldiers - Math.Max(retain, plannedGuard / 2));
            }
            long goal = Desired(defense + risk.OnRoute / 2);
            uint minimum = MinimumAttack(source);
            if (available < minimum) continue;
            var land = officers.SelectMany(p => AvailableFormations([p], false, Corps.Treasury.Money))
                .Where(f => f.Combat is not null && f.Attack is not null && f.SoldierCapacity >= minimum)
                .DistinctBy(f => f.Id).ToArray();
            if (land.Length == 0) continue;
            uint formationLimit = land.Max(f => f.SoldierCapacity);
            int squads = 0;
            long capacity = 0;
            // A full first formation must not leave the last commander below the minimum.
            while (squads < maxUnits && squads < officers.Length - keep &&
                available >= (squads + 1L) * minimum && capacity < Math.Min(available, goal))
            {
                uint commandLimit = CommanderCapacity.Read(Force, officers[squads++], Governance);
                capacity += Math.Min(available - capacity, Math.Min(formationLimit, commandLimit));
            }
            if (TraceForce is not null)
                Trace($"sortie-source day={World.Clock.DayNumber} home={source.Id} target={target.Id} available={available} officers={officers.Length} squads={squads}");
            if (squads == 0) continue;
            // A civilian title has the same capacity as no office. Keep unused
            // commanders available for the next wave, including higher-priority governors.
            uint ordinary = CommanderCapacity.Read(false, null, null);
            var escorts = officers.Skip(squads).Where(p => p.Status is not (OfficerStatus.Ruler or OfficerStatus.Governor)
                && Capacity(p) <= ordinary).ToList();
            int escortLimit = officers.Length - squads - keep;
            var known = officers.ToDictionary(p => p.Id, Tactics);
            long proposed = 0;
            for (int i = 0; i < squads && available >= minimum && proposed < goal; i++)
            {
                var budget = PlanEscorts(officers, i, squads, escorts, escortLimit);
                long assignable = available - (squads - i - 1L) * minimum;
                // The objective sets the number of commanders. A multi-city corps
                // fills those teams for the next leg after reserving the other teams'
                // minimums. A lone city keeps any surplus for its own defense.
                if (!canConcentrate) assignable = Math.Min(assignable, Math.Max(minimum, goal - proposed));
                uint soldiers = (uint)Math.Min(assignable, CommanderCapacity.Read(Force, officers[i], Governance));
                if (soldiers < minimum) continue;
                SortieCandidate? Assemble(SortieApproach approach) =>
                    SortieTeam(officers[i], escorts, budget, soldiers, approach, land, known) is { } party
                        ? Candidate(party, soldiers, approach) : null;
                // The actual formation and soldier footprint may follow a different route.
                // Regional defenders already contribute to demand. A supported column can
                // face them in a mobile formation that still has garrison tactics. Keep
                // engines off exposed routes and screen additional interceptors in the field.
                var candidate = (exposed ? null : Assemble(SortieApproach.Siege))
                    ?? ((canConcentrate || localField.Length == 0) && risk.OnRoute == 0
                        ? Assemble(SortieApproach.Ranged) : null)
                    ?? Assemble(SortieApproach.Field);
                if (candidate is null) continue;
                candidates.Add(candidate);
                escortLimit -= candidate.Command.OfficerIds.Length - 1;
                escorts.RemoveAll(p => candidate.Command.OfficerIds.Contains(p.Id));
                proposed += candidate.Command.Soldiers;
                available -= candidate.Command.Soldiers;
            }
        }

        foreach (var scout in scouts.OrderBy(c => c.Days).ThenBy(c => c.Command.SettlementId))
        {
            if (engine.PrepareDeployments(context).TryPrepare(scout.Command, out var prepared) != CommandRejection.None) continue;
            occupation = true;
            return Send(scout.Command, prepared);
        }
        foreach (int day in candidates.Select(c => c.Days).Distinct().Order())
        {
            var window = candidates.Where(c => c.Days <= day && day - c.Days <= 9)
                .OrderByDescending(c => c.Command.Soldiers).ThenBy(c => c.Command.SettlementId).ToArray();
            // Earlier waves still pressing the objective can assist the next echelon, but
            // their remaining strength is uncertain. Never credit a late or unlaunched wave early.
            long supporting = incoming.Sum(e =>
            {
                int lead = day - e.Days!.Value;
                if (Math.Abs(lead) <= 3) return (long)e.Unit.Soldiers;
                return Departed(e.Unit) && lead is > 3 and <= 10 ? (long)e.Unit.Soldiers * (11 - lead) / 8 : 0L;
            });
            long opposition = defense + window.Take(maxUnits).Max(c => c.OnRoute) / 2;
            long required = Math.Max(1, opposition * 115 / 100);
            long desired = Desired(opposition);
            // A whole column still marching to the same objective owns that commitment.
            // It need not be close enough to join this wave to make another departure redundant.
            if (incoming.Where(e => e.Days > 3 && e.Days <= day + 3)
                    .Sum(e => (long)e.Unit.Soldiers) >= desired)
            {
                if (TraceForce is not null) Trace($"sortie-covered target={target.Id} arrival={day} desired={desired}");
                continue;
            }
            long possible = supporting + window.Take(maxUnits).Sum(c => (long)c.Command.Soldiers);
            if (supporting >= desired || possible < required)
            {
                if (TraceForce is not null)
                    Trace($"sortie-skip target={target.Id} arrival={day} incoming={supporting} possible={possible} required={required} desired={desired}");
                continue;
            }
            var plan = engine.PrepareDeployments(context);
            var wave = new List<PreparedDeployment>();
            long total = supporting;
            foreach (var candidate in window)
            {
                var command = candidate.Command with { DepartureDelayDays = day - candidate.Days };
                var rejection = plan.TryPrepare(command, out var prepared);
                if (rejection != CommandRejection.None)
                {
                    if (TraceForce is not null)
                        Trace($"sortie-reject target={target.Id} home={command.SettlementId} reason={rejection}");
                    continue;
                }
                wave.Add(prepared!);
                required = Math.Max(required, (defense + candidate.OnRoute / 2) * 115 / 100);
                total += command.Soldiers;
                if (total >= desired || wave.Count >= maxUnits) break;
            }
            if (wave.Count == 0 || total < required) continue;
            if (TraceForce is not null)
                Trace($"sortie target={target.Id} defense={defense} incoming={supporting} ready={total - supporting} units={wave.Count} arrival={day}");
            bool sent = false;
            foreach (var prepared in wave)
            {
                long sequence = World.Simulation.NextSequence;
                var command = prepared.Command with { Sequence = sequence, CommandId = SimulationIdentity.Command(sequence, Owner) };
                if (!More || !Send(command, prepared)) break;
                if (TraceForce is not null)
                    Trace($"sortie-sent day={World.Clock.DayNumber} home={command.SettlementId} target={target.Id} " +
                        $"soldiers={command.Soldiers} formation={command.FormationId} crew={command.OfficerIds.Length} eta={day}");
                sent = true;
            }
            return sent;
        }
        return false;
    }
}
