using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiPersonnel
{
    private long RetentionPriority(OfficerState p)
    {
        int best = Maximum(Ability(p));
        // Entering service sets StatusStartYear. This is an annual signal, not an exact hire date.
        int newcomer = best >= 80 && ServiceYears(p) == 1 ? 25 : 0;
        int responsibility = p.IsCommander || p.Status is OfficerStatus.Governor or OfficerStatus.Strategist ? 15 : 0;
        return (100L - p.Loyalty + newcomer + responsibility) * (50L + best);
    }

    private IEnumerable<int> PendingRecruitments() => World.Simulation.Tasks
        .Where(t => t.ForceId == Owner && t.Kind == "personnel-recruit" && t.Journey?.ReturnLeg is null)
        .Select(t => t.Journey?.TargetOfficerId).OfType<int>();

    private bool KeepForRecruitment(OfficerState p, int threshold) =>
        PendingRecruitments().Contains(p.Id) ||
        threshold > 0 && Maximum(Ability(p)) >= 80 &&
        !World.Forces.Any(f => f.LeaderId == p.Id || f.Id == p.OwnerId && f.IsBarbarian);

    private long RecruitValue(OfficerState p, bool enemy, int? opponent)
    {
        var a = Ability(p);
        long skill = 2L * Maximum(a) + Sum(a) / 4;
        if (!enemy) return skill + (p.Status == OfficerStatus.Captive ? 35 : 0);
        // Winning a commander can transfer the defended place along with its officer.
        return skill + (100 - p.Loyalty) / 2 + (p.IsCommander ? 40 : 0) + (p.OwnerId == opponent ? 10 : 0);
    }

    private List<int> CampaignRecruitTargets(OriginalAiWork work, OriginalAiState state, int? opponent)
    {
        bool enemy = work == OriginalAiWork.RecruitEnemy;
        var pending = PendingRecruitments().ToHashSet();
        var rivals = new HashSet<int>();
        if (enemy)
        {
            // Restrict directed corps to their assigned enemy. A general corps compares all legal prospects.
            foreach (var force in state.Forces)
                if ((force.ForceId == opponent || Corps.Delegation is GeneralDelegation) &&
                    OriginalAiStrategy.IsOpponent(World, Owner, force.ForceId))
                    rivals.Add(force.ForceId);
        }
        return World.Officers.Where(p => !p.IsDormant && p.IsVisible && !pending.Contains(p.Id) &&
            (enemy ? p.OwnerId is int force && rivals.Contains(force) && p.Loyalty <= 90 &&
                    p.Status is OfficerStatus.Governor or OfficerStatus.Strategist or OfficerStatus.Serving
                : p.Status == OfficerStatus.Free || Detained(p)))
            .OrderByDescending(p => RecruitValue(p, enemy, opponent)).ThenBy(p => p.Id)
            .Select(p => p.Id).ToList();
    }

    private (int Actor, int Target)? CampaignRecruitPair(List<int> actors, List<int> targets,
        OriginalAiWork work, int? opponent)
    {
        bool enemy = work == OriginalAiWork.RecruitEnemy;
        var people = World.Officers.ToDictionary(p => p.Id);
        var envoys = actors.Take(8).ToArray();
        (int Actor, int Target)? best = null;
        long bestScore = 0;
        int examined = 0;
        foreach (int target in targets)
        {
            // Compare a shortlist, extending it if all leading candidates are unavailable or opposed by the adviser.
            if (++examined > 16 && best.HasValue) break;
            long value = RecruitValue(people[target], enemy, opponent);
            foreach (int actor in envoys)
            {
                var preview = engine.GetPersonnelJourney(Owner, actor, target, PersonnelJourneyKind.Recruit);
                if (!preview.Available || preview.Advice.Opinion == AdviserOpinion.Unfavorable) continue;
                int chance = Math.Clamp(preview.RecruitmentThreshold ?? 0, 0, 100);
                if (chance == 0) continue;
                if (preview.Advice is { Opinion: AdviserOpinion.Favorable, AdviserId: int adviser })
                    chance = Math.Max(chance, AdviserAccuracy.Percent(Ability(people[adviser]).Intelligence));
                else if (chance < (enemy ? 40 : 20)) continue;
                long score = value * chance * 100 / (100L + (preview.Days ?? 0));
                if (score <= bestScore) continue;
                bestScore = score;
                best = (actor, target);
            }
        }
        return best;
    }
}
