using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiPersonnel
{
    internal bool HasRetentionNeed() => Own.Any(p => p.StatusStartYear == World.Clock.Year && p.Loyalty < 100 &&
        !p.RewardedThisXun && Maximum(Ability(p)) >= 80 && p.Id != Force.LeaderId);

    private IEnumerable<(ImmutableArray<int> People, int Destination)?> CampaignMoves(
        IReadOnlyDictionary<int, long> quotas, EnhancedCampaignPlan? plan)
    {
        if (plan?.RallyId is not int rally || !EnhancedCampaignPolicy.Current.Redeploy ||
            OriginalAiMilitary.ProtectRuler || !Places.Any(s => s.Id == rally))
        {
            foreach (var move in Moves(quotas)) yield return move;
            yield break;
        }

        // Move missions already record the destination on the officer. Count travellers there
        // against demand, but only residents can leave or staff this turn's domestic work.
        var residents = OriginalAiStaffing.Counts(World, corpsId);
        var assigned = Own.Where(p => p.UnitId is null && p.SettlementId.HasValue)
            .GroupBy(p => p.SettlementId!.Value).ToDictionary(g => g.Key, g => g.LongCount());
        var places = Places.OrderBy(s => s.Id).ToArray();
        long Keep(SettlementState place)
        {
            long crew = plan.ReliefBases.Contains(place.Id) ? 2 : 1;
            if (place.DraftPopulation > 0 && !place.RecruitUsed) crew += 2;
            if (place.Morale < 90 && place.Soldiers > 0 && !place.TrainUsed) crew++;
            if (place.Soldiers > plan.Reserve(place.Id)) crew++;
            if (plan.Reserve(place.Id) > 5000 || place.Id == rally)
                crew = Math.Max(crew, quotas.GetValueOrDefault(place.Id));
            return crew;
        }
        long Desired(SettlementState place) => place.Id == rally
            ? Math.Max(quotas.GetValueOrDefault(rally), 1 + Math.Clamp((plan.RallyGoal + 14999) / 15000, 1, 8) * 5)
            : Math.Min(Keep(place), Math.Max(1, quotas.GetValueOrDefault(place.Id)));
        long FieldValue(OfficerState person)
        {
            var a = Ability(person);
            return 2L * Math.Max(a.Leadership, a.Intelligence) + a.War + a.Leadership +
                Math.Min(10, person.LearnedTactics.Count) * 4L;
        }
        // Give a staffed spearhead to each supplied front. Count officers already
        // travelling there, and never strip a threatened post for an offensive.
        if (plan.CanConcentrate)
        {
            bool Veteran(OfficerState p) => Ability(p).Leadership >= 80 ||
                Ability(p).War >= 85 && Ability(p).Leadership >= 65;
            var deployed = Own.Where(p => p.UnitId is null && p.SettlementId.HasValue && Veteran(p))
                .GroupBy(p => p.SettlementId!.Value).ToDictionary(g => g.Key, g => g.Count());
            var fronts = places.Where(d => d.Id == rally || geography.Frontier(d.Id, Corps.OwnerId))
                .Where(d => d.Soldiers - plan.Reserve(d.Id) >= 10000)
                .OrderByDescending(d => d.Id == rally)
                .ThenByDescending(d => d.Soldiers - plan.Reserve(d.Id)).ThenBy(d => d.Id).ToArray();
            var rear = places.Where(h => h.Id != rally && plan.Reserve(h.Id) <= 5000 &&
                !geography.Frontier(h.Id, Corps.OwnerId) && engine.CanStartSettlementWork(h.Id)).ToArray();
            foreach (var front in fronts)
            {
                int teams = (int)Math.Min(5L, (front.Soldiers - plan.Reserve(front.Id)) / 10000);
                int need = teams - deployed.GetValueOrDefault(front.Id);
                if (need <= 0) continue;
                foreach (var home in rear.OrderByDescending(h => deployed.GetValueOrDefault(h.Id)))
                {
                    if (need <= 0) break;
                    if (deployed.GetValueOrDefault(home.Id) == 0) continue;
                    int count = (int)Math.Min(need, residents.GetValueOrDefault(home.Id) - Keep(home));
                    if (count <= 0) continue;
                    var group = Own.Where(p => p.SettlementId == home.Id && p.Id != Force.LeaderId &&
                            Available(p) && Veteran(p)).OrderByDescending(FieldValue).ThenBy(p => p.Id)
                        .Take(count).Select(p => p.Id).ToImmutableArray();
                    if (group.IsEmpty || !Legal(Command((id, f, seq) => new MoveOfficersCommand(id, f, seq, group, front.Id)))) continue;
                    var before = World;
                    yield return (group, front.Id);
                    if (ReferenceEquals(before, World)) continue;
                    residents[home.Id] -= group.Length;
                    assigned[home.Id] -= group.Length;
                    deployed[home.Id] -= group.Length;
                    assigned[front.Id] = assigned.GetValueOrDefault(front.Id) + group.Length;
                    need -= group.Length;
                }
            }
        }
        var destinations = places.Where(d => d.Id == rally || d.Kind == SettlementKind.City || plan.Reserve(d.Id) > 5000)
            .OrderByDescending(d => d.Kind == SettlementKind.City && assigned.GetValueOrDefault(d.Id) == 0)
            .ThenByDescending(d => d.Id == rally).ThenByDescending(d => plan.Reserve(d.Id)).ToArray();
        foreach (var destination in destinations)
        {
            long needed = Desired(destination) - assigned.GetValueOrDefault(destination.Id);
            if (needed <= 0) continue;
            bool vacant = destination.Kind == SettlementKind.City && assigned.GetValueOrDefault(destination.Id) == 0;
            foreach (var source in places.Where(s => s.Id != destination.Id && (s.Id != rally || vacant) &&
                engine.CanStartSettlementWork(s.Id)).OrderBy(s => plan.Reserve(s.Id)).ThenByDescending(s => residents.GetValueOrDefault(s.Id)))
            {
                if (needed <= 0) break;
                long minimum = vacant ? plan.ReliefBases.Contains(source.Id) ? 2 : 1 : Keep(source);
                long spare = residents.GetValueOrDefault(source.Id) - minimum;
                if (spare <= 0) continue;
                var people = Own.Where(p => p.SettlementId == source.Id && Available(p)).ToArray();
                // Only the first caretaker may cross the usual staffing quota.
                int count = (int)Math.Min(vacant ? 1 : 10, Math.Min(needed, Math.Min(spare, people.Length - minimum)));
                if (count <= 0) continue;
                var ranked = destination.Id == rally ? people.OrderByDescending(FieldValue) :
                    people.OrderByDescending(p => 2L * Ability(p).Politics - FieldValue(p));
                var selected = ranked.ThenBy(p => p.Id).Take(count).Select(p => p.Id).ToImmutableArray();
                if (!Legal(Command((id, f, seq) => new MoveOfficersCommand(id, f, seq, selected, destination.Id)))) continue;
                var before = World;
                yield return (selected, destination.Id);
                if (ReferenceEquals(before, World)) continue;
                needed -= selected.Length;
                residents[source.Id] -= selected.Length;
                assigned[source.Id] -= selected.Length;
                assigned[destination.Id] = assigned.GetValueOrDefault(destination.Id) + selected.Length;
                vacant = false;
            }
        }
    }
}
