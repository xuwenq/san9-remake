using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

/// <summary>
/// Alternative AI decision architectures, selected by SAN9_AI_ROUTE (headless sweeps only).
/// Each is deterministic and reads only public world facts, same as the original strategy.
/// </summary>
internal static class EnhancedArchitecture
{
    internal static string? Route()
    {
        var route = System.Environment.GetEnvironmentVariable("SAN9_AI_ROUTE")?.Trim();
        return route is "combo" or "none" or "legacy220" or "influence" or "utility" or "full" ? route : null;
    }

    /// <summary>
    /// Conservative stack parameters. Every weight defaults to zero: the full route must first reproduce
    /// the utility baseline, then one weight at a time is opened and measured.
    /// </summary>
    internal sealed record Parameters(
        double InfluenceWeight,
        double BlackboardWeight,
        double GatewayWeight,
        double TargetBias,
        int SourceReserve,
        int MinorCutoff,
        int InfluenceRadius,
        double HalfLifeDays)
    {
        internal static Parameters FromEnvironment()
        {
            double D(string name, double fallback)
            {
                var raw = System.Environment.GetEnvironmentVariable(name);
                return double.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
            }
            int I(string name, int fallback)
            {
                var raw = System.Environment.GetEnvironmentVariable(name);
                return int.TryParse(raw, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
            }
            return new(
                D("SAN9_AI_INFLUENCE_WEIGHT", 0.0),
                D("SAN9_AI_BLACKBOARD_WEIGHT", 0.0),
                D("SAN9_AI_GATEWAY_WEIGHT", 0.0),
                D("SAN9_AI_TARGET_BIAS", 1.0),
                I("SAN9_AI_SOURCE_RESERVE", 25000),
                I("SAN9_AI_MINOR_CUTOFF", 0),
                System.Math.Clamp(I("SAN9_AI_INFLUENCE_RADIUS", 3), 1, 6),
                System.Math.Max(1.0, D("SAN9_AI_ARRIVAL_HALFLIFE", 30.0)));
        }
    }

    /// <summary>Persist objectives and blackboard facts after each Enhanced turn; never mutates the world.</summary>
    internal static EnhancedAiMemory UpdateMemory(OriginalAiState state, WorldSnapshot world, ScenarioSessionDefinition definition)
    {
        var previous = state.Enhanced ?? EnhancedAiMemory.Empty;
        var geography = new OriginalAiGeographyContext(definition.Content, definition.MilitaryRules).Get(world);
        var corpsBuilder = ImmutableDictionary.CreateBuilder<int, EnhancedAiCorpsMemory>();
        foreach (var corps in world.Corps)
        {
            var chosen = state.Corps.FirstOrDefault(c => c.CorpsId == corps.Id);
            var prior = previous.Corps.GetValueOrDefault(corps.Id) ?? EnhancedAiCorpsMemory.Empty;
            int target = chosen?.TargetSettlementId ?? 0;
            int force = chosen?.TargetForceId ?? 0;
            bool same = target != 0 && prior.TargetSettlementId == target;
            int since = target == 0 ? 0 : same ? prior.SinceDay : (int)world.Clock.DayNumber;
            corpsBuilder[corps.Id] = new(target, force, since, 0, chosen?.Mode ?? OriginalAiMode.General);
        }

        var threats = ImmutableDictionary.CreateBuilder<int, long>();
        var values = ImmutableDictionary.CreateBuilder<int, long>();
        foreach (var settlement in world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed))
        {
            if (settlement.Kind == SettlementKind.City)
                values[settlement.Id] = 1000L + System.Math.Clamp(settlement.Population * 1000L / 200000L, 0L, 1000L);
            if (settlement.OwnerId is not int owner) continue;
            foreach (var neighbour in geography.Neighbors(settlement.Id))
            {
                if (neighbour.OwnerId is not int other || other == owner) continue;
                var source = world.Settlements.FirstOrDefault(s => s.Id == neighbour.Id);
                if (source is null) continue;
                threats[other] = threats.GetValueOrDefault(other) + source.Soldiers;
            }
        }

        return new(corpsBuilder.ToImmutable(), values.ToImmutable(), threats.ToImmutable(), (int)world.Clock.DayNumber);
    }

    /// <summary>
    /// Route A — Utility global decision. Enumerates candidate corps modes and scores each
    /// with logistic response curves over multiple signals, then takes the highest score.
    /// This replaces the original if-else ladder rather than tuning one threshold.
    /// </summary>
    internal static class Utility
    {
        // Logistic response in [0,1]: value below centre -> 0, above -> 1, smooth in between.
        private static double S(double value, double centre, double width) =>
            1.0 / (1.0 + System.Math.Exp(-(value - centre) / width));
        internal static OriginalAiCorpsState PrepareCorps(WorldSnapshot world, CorpsState corps, OriginalAiState state,
            OriginalAiGeography geography, OriginalAiRandom random, CompanionSettings? companion = null)
        {
            var parameters = Parameters.FromEnvironment();
            var memory = state.Enhanced ?? EnhancedAiMemory.Empty;
            var previous = state.Corps.FirstOrDefault(c => c.CorpsId == corps.Id) ?? new(corps.Id, OriginalAiMode.General, null, null);
            var owner = world.Forces.Single(f => f.Id == corps.OwnerId);
            var valid = world.Forces.Where(f => !f.IsDormant && !f.IsEliminated).ToArray();
            var direct = world.Settlements.Where(s => !s.IsDormant && !s.IsDestroyed && s.OwnerId == corps.OwnerId &&
                (s.CorpsId == corps.Id || s.CorpsId is null && corps.IsRoot)).ToArray();
            var metrics = OriginalAiStrategy.Readiness(direct);
            int Relation(int from, int to) => world.Relations.FirstOrDefault(r => r.FirstId == System.Math.Min(from, to) && r.SecondId == System.Math.Max(from, to))?.Value ?? 50;
            bool Opponent(int id) => OriginalAiStrategy.IsOpponent(world, owner.Id, id, companion);
            var frontier = direct.Where(s => geography.Frontier(s.Id, owner.Id)).ToArray();
            var neighbors = direct.SelectMany(s => geography.Neighbors(s.Id)).Select(p => p.OwnerId).OfType<int>()
                .Where(Opponent).Distinct().ToArray();
            // 实验开关：SAN9_AI_HOSTILITY_FLOOR=1 时，没有敌对邻居也不再空转，改为对相邻非盟友势力开战。
            // 默认关；关闭时 neighbors 与基线完全一致。
            var hostilityFloor = System.Environment.GetEnvironmentVariable("SAN9_AI_HOSTILITY_FLOOR");
            if (neighbors.Length == 0 && hostilityFloor is "1" or "true")
            {
                bool Warlike(int id) => id != owner.Id &&
                    valid.Any(f => f.Id == id) &&
                    world.Simulation.Alliance?.MemberForceIds.Contains(id) != true;
                neighbors = direct.SelectMany(s => geography.Neighbors(s.Id)).Select(p => p.OwnerId).OfType<int>()
                    .Where(Warlike).Distinct().ToArray();
            }
            int? allianceTarget = world.Simulation.Alliance?.MemberForceIds.Contains(owner.Id) == true &&
                world.Simulation.Alliance is { } a && valid.Any(f => f.Id == a.TargetForceId)
                ? a.TargetForceId : null;
            int? requestTarget = world.Simulation.AttackRequests.Where(r => r.RequestedForceId == owner.Id)
                .Select(r => (int?)r.TargetSettlementId).FirstOrDefault(id => world.Settlements.Any(s => s.Id == id && !s.IsDormant && !s.IsDestroyed && s.OwnerId != owner.Id));

            // Forced modes (delegations / alliance / requests) keep original precedence —
            // they are player-issued or treaty obligations, not AI discretion.
            if (corps.Delegation is DomesticDelegation) return new(corps.Id, OriginalAiMode.Domestic, null, null);
            if (corps.Delegation is DefeatForceDelegation df && valid.Any(f => f.Id == df.ForceId) && df.ForceId != owner.Id)
                return new(corps.Id, OriginalAiMode.TargetForce, df.ForceId, null);
            if (corps.Delegation is CaptureSettlementDelegation cs && world.Settlements.Any(s => s.Id == cs.SettlementId && !s.IsDormant && !s.IsDestroyed && s.OwnerId != owner.Id))
                return new(corps.Id, OriginalAiMode.TargetSettlement, null, cs.SettlementId);
            if (allianceTarget is int ally) return new(corps.Id, OriginalAiMode.TargetForce, ally, null);
            if (requestTarget is int req) return new(corps.Id, OriginalAiMode.TargetSettlement, null, req);

            // Signal curves. Economy drives domestic development; attack readiness (troops,
            // morale, food, command coverage) drives war appetite; wall/morale readiness only
            // gates how safely the corps can leave home. Keeping these separate fixes the
            // "ready defense => keep preparing" inversion (findings 28.4 / P15).
            double econ = S(metrics.Economy, 50, 12);
            var cities = direct.Where(s => s.Kind == SettlementKind.City).ToArray();
            long troops = direct.Sum(s => (long)s.Soldiers);
            double avgTroops = troops / (double)System.Math.Max(1, cities.Length);
            double troopScore = S(avgTroops, 15000, 5000);
            double moraleScore = S(direct.Length == 0 ? 0 : direct.Average(s => (double)s.Morale), 60, 10);
            long dailyFood = System.Math.Max(1L, troops * 3 / 1000);
            double foodDays = corps.Treasury.Food / (double)dailyFood;
            double foodScore = S(foodDays, 60, 20);
            var homes = direct.Select(s => s.Id).ToHashSet();
            long officers = world.Officers.LongCount(o => o.OwnerId == owner.Id && o.IsServing && !o.IsDormant &&
                o.UnitId is null && o.SettlementId is int home && homes.Contains(home));
            double commandCoverage = System.Math.Clamp(officers * 10000.0 / System.Math.Max(1, troops), 0.0, 1.0);
            double attackUtility = 0.45 * troopScore + 0.25 * moraleScore + 0.20 * foodScore + 0.10 * commandCoverage;
            // A weak wall/morale is a reason to keep a garrison, not a reason to keep preparing forever.
            attackUtility *= 0.7 + 0.3 * S(metrics.Military, 50, 12);
            double domestic = 0.8 * (1.0 - econ) + 0.2 * (1.0 - attackUtility);
            // Frontier presence is a yes/no fact, not a count. Scaling it by frontier.Length kept
            // one-city forces below the preparation score forever, so a small force never attacked
            // however ready it was (findings 28.4).
            double frontierSignal = frontier.Length == 0 ? 0.0 : 1.0;
            // Preparation is the transition band between building and attacking: it peaks at half
            // attack readiness and decays at both ends. It must not reward high defense readiness
            // with "keep preparing" (findings 28.4).
            double buildUp = 4.0 * attackUtility * (1.0 - attackUtility);

            // Target selection: legacy weakest-neighbour city by default; influence-weighted
            // candidate only when its weight is explicitly opened. This is the Stage 2 seam.
            var legacyTarget = LegacyTargetCity(world, neighbors, owner.Id, Relation);
            var influenceTarget = parameters.InfluenceWeight > 0
                ? BestInfluenceTarget(world, geography, owner.Id, troops, parameters, memory, corps.Id)
                : null;
            var targetCity = influenceTarget ?? legacyTarget;
            if (System.Environment.GetEnvironmentVariable("SAN9_AI_TRACE") == owner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                System.Console.Error.WriteLine($"[ai-target] force={owner.Id} legacy={legacyTarget?.Id ?? 0} " +
                    $"influence={influenceTarget?.Id ?? 0} chosen={targetCity?.Id ?? 0}");
            double targetSignal = targetCity?.OwnerId is int targetOwner
                ? S(100 - Relation(targetOwner, owner.Id), 45, 20) : 0.0;

            var scores = new List<(double Score, OriginalAiCorpsState State)>
            {
                (domestic, new OriginalAiCorpsState(corps.Id, OriginalAiMode.Domestic, null, null)),
                (buildUp, new OriginalAiCorpsState(corps.Id, OriginalAiMode.MilitaryPreparation, null, null)),
                (frontierSignal * attackUtility * (0.7 + 0.3 * targetSignal), new OriginalAiCorpsState(corps.Id, OriginalAiMode.General, null, null)),
            };
            if (targetCity is not null)
            {
                double cityDefense = targetCity.Soldiers;
                double winnability = S(troops / System.Math.Max(1.0, cityDefense), 0.85, 0.35);
                double targetScore = frontierSignal * attackUtility * (0.5 + targetSignal) * winnability * parameters.TargetBias;
                // Blackboard seam: target value learned from public city facts; default 0.
                if (memory.TargetValues.TryGetValue(targetCity.Id, out long memoryValue))
                    targetScore *= 1.0 + parameters.BlackboardWeight * (memoryValue / 1000.0 - 1.0);
                scores.Add((targetScore,
                    new OriginalAiCorpsState(corps.Id, OriginalAiMode.TargetSettlement, null, targetCity.Id)));
            }
            else
            {
                scores.Add((0.9, new OriginalAiCorpsState(corps.Id, OriginalAiMode.NoFrontier, null, null)));
            }

            // Deterministic tie-break by mode ordinal then ids (no rng — stable across seeds).
            var winner = scores.OrderByDescending(x => x.Score)
                .ThenBy(x => (int)x.State.Mode).ThenBy(x => x.State.TargetForceId ?? 0)
                .ThenBy(x => x.State.TargetSettlementId ?? 0).First();
            if (System.Environment.GetEnvironmentVariable("SAN9_AI_TRACE") == owner.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                System.Console.Error.WriteLine($"[ai] utility force={owner.Id} econ={metrics.Economy} def={metrics.Military} " +
                    $"atk={attackUtility:F2} troops={troops} foodDays={foodDays:F0} officers={officers} " +
                    $"frontier={frontier.Length} targetSig={targetSignal:F2} target={targetCity?.Id ?? 0} " +
                    $"w={parameters.InfluenceWeight:F2}/{parameters.BlackboardWeight:F2} " +
                    $"winner={winner.State.Mode} | " +
                    string.Join(" ", scores.Select(x => $"{x.State.Mode}={x.Score:F2}")));
            return winner.State;
        }

        private static SettlementState? LegacyTargetCity(WorldSnapshot world, int[] neighbors, int ownerId,
            Func<int, int, int> relation)
        {
            if (neighbors.Length == 0) return null;
            int selected = neighbors
                .OrderBy(id => world.Settlements
                    .Where(s => s.OwnerId == id && s.Kind == SettlementKind.City && !s.IsDormant && !s.IsDestroyed)
                    .Sum(s => (long)s.Soldiers))
                .ThenByDescending(id => relation(id, ownerId))
                .First();
            return world.Settlements
                .Where(s => s.OwnerId == selected && s.Kind == SettlementKind.City && !s.IsDormant && !s.IsDestroyed)
                .OrderBy(s => s.Soldiers)
                .ThenBy(s => s.Id)
                .FirstOrDefault();
        }

        /// <summary>
        /// Stage 2 influence map: from every owned city, walk the city graph up to radius hops,
        /// discount projected power by arrival time, and pick the best enemy city.
        /// </summary>
        private static SettlementState? BestInfluenceTarget(WorldSnapshot world, OriginalAiGeography geography,
            int ownerId, long troops, Parameters parameters, EnhancedAiMemory memory, int corpsId)
        {
            var ownedCities = world.Settlements.Where(s => s.OwnerId == ownerId && s.Kind == SettlementKind.City &&
                !s.IsDormant && !s.IsDestroyed).Select(s => s.Id).ToArray();
            if (ownedCities.Length == 0) return null;
            // Once the faction has a real front, do not spend the next campaign on a one-city
            // minor: it adds a city but no new axis. Default 0 keeps the filter off.
            bool skipMinors = parameters.MinorCutoff > 0 && ownedCities.Length >= parameters.MinorCutoff;

            var hops = new Dictionary<int, int>();
            var queue = new Queue<(int City, int Hops)>();
            foreach (int city in ownedCities)
                if (hops.TryAdd(city, 0)) queue.Enqueue((city, 0));
            while (queue.Count > 0)
            {
                var (city, depth) = queue.Dequeue();
                if (depth >= parameters.InfluenceRadius) continue;
                // Walk the military/territory graph, not cityConnections alone: a city can be
                // adjacent on the campaign map yet unreachable without a land/water route.
                foreach (var place in geography.Neighbors(city))
                    if (place.CityId != city && hops.TryAdd(place.CityId, depth + 1))
                        queue.Enqueue((place.CityId, depth + 1));
            }

            SettlementState? best = null;
            double bestScore = double.NegativeInfinity;
            foreach (var pair in hops)
            {
                if (pair.Value == 0) continue;
                var city = world.Settlements.FirstOrDefault(s => s.Id == pair.Key && s.Kind == SettlementKind.City &&
                    !s.IsDormant && !s.IsDestroyed && s.OwnerId is int other && other != ownerId);
                if (city is null) continue;
                // A target that has stayed the corps target for a long time without falling is a
                // dead end in practice (e.g. 49: one-city minor, high value, no second axis).
                // Release it without a global lock so the legacy target can take over.
                var prior = memory.Corps.GetValueOrDefault(corpsId);
                if (prior is { } stale && stale.TargetSettlementId == city.Id &&
                    world.Clock.DayNumber - stale.SinceDay >= 120) continue;
                if (skipMinors && city.OwnerId is int minorOwner &&
                    world.Settlements.Count(s => s.OwnerId == minorOwner && s.Kind == SettlementKind.City &&
                        !s.IsDormant && !s.IsDestroyed) <= 1) continue;
                // A directly adjacent city has no arrival delay; only the second and later
                // hops are discounted. This matches the real attack sources, which are neighbours.
                // Use the strongest adjacent owned city, not faction-wide troops: the attack
                // allocator only draws from neighbours, and a 30万 empire cannot teleport into
                // a one-source front (findings: skip target=39 usable=13940). The 25k haircut is
                // a conservative reserve approximation; it keeps a target from looking soft when
                // its only source would have to strip its own garrison.
                long local = 0;
                foreach (var place in geography.Neighbors(city.Id))
                {
                    if (place.OwnerId != ownerId) continue;
                    var source = world.Settlements.FirstOrDefault(s => s.Id == place.Id && s.Kind == SettlementKind.City);
                    if (source is not null) local = System.Math.Max(local, System.Math.Max(0L, source.Soldiers - parameters.SourceReserve));
                }
                double days = System.Math.Max(0, pair.Value - 1) * 30.0;
                double decay = 1.0 / (1.0 + days / parameters.HalfLifeDays);
                double power = local * decay;
                // Match OriginalAiMilitary.Defense: garrison + entered field units. Wall durability
                // affects siege resolution, not the pre-attack strength gate.
                double defense = city.Soldiers;
                double influence = System.Math.Log((power + 1.0) / (defense + 1.0));
                double value = 1.0 + System.Math.Clamp(city.Population / 200000.0, 0.0, 1.0);
                if (System.Environment.GetEnvironmentVariable("SAN9_AI_TRACE") == ownerId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    System.Console.Error.WriteLine($"[ai-map] city={city.Id} owner={city.OwnerId} hops={pair.Value} " +
                        $"local={local} def={defense} days={days:F0} power={power:F0} influence={influence:F3} " +
                        $"value={value:F3} score={(influence * value - 0.02 * days):F3}");
                // Gateway value: a city that opens onto more hostile cities is worth more than a
                // low-garrison dead end, even when its own wall is higher. Default 0 (off).
                int exits = 0;
                foreach (int next in geography.NearbyCities(city.Id))
                {
                    if (next == city.Id) continue;
                    var neighbour = world.Settlements.FirstOrDefault(s => s.Id == next && s.Kind == SettlementKind.City &&
                        !s.IsDormant && !s.IsDestroyed && s.OwnerId is int other && other != ownerId);
                    if (neighbour is not null) exits++;
                }
                // Gateway value is additive, not multiplicative: multiplying a negative
                // influence (hard target) by a large exit count made gateways *less* attractive,
                // which is the opposite of the intended "opens a new axis" signal.
                double score = influence * value + parameters.GatewayWeight * System.Math.Min(4, exits) - 0.02 * days;
                long threat = memory.Threats.GetValueOrDefault(city.OwnerId!.Value);
                if (threat > 0) score -= 0.1 * System.Math.Log(1.0 + threat);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = city;
                }
            }
            return best;
        }
    }
}
