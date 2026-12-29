using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI.Mushu;

/// <summary>Direct-corps inputs, with current abilities and already authorized relation priority.</summary>
internal sealed record OriginalDomesticInputs(int ForceId, uint Money, uint Food,
    long SalaryDemand, long RationDemand, bool RecruitmentAllowed,
    ImmutableArray<OriginalDomesticSite> Sites, ImmutableDictionary<int, OfficerAbilities> Abilities)
{
    public ComputerDomesticOutlook? ComputerOutlook { get; init; }
}

internal readonly record struct ComputerDomesticOutlook(int Cities, long DailyRations, long AnnualHarvest);

internal sealed record OriginalDomesticSite(DomesticSettlementObservation Settlement, bool IsCity,
    bool HasFrontierInCity, bool HasExpandedFrontier);

internal enum OriginalDomesticEnd
{
    NoCandidates,
    PreparationFailed,
    ReserveReached,
    AttemptsExhausted,
}

internal enum OriginalDomesticAttempt
{
    PreparationFailed,
    Rejected,
    Submitted,
}

internal sealed record OriginalDomesticStep(int SettlementId, OriginalDomesticAttempt Outcome)
{
    internal bool ProbabilityFailed { get; init; }
}
internal sealed record OriginalDomesticResult(OriginalDomesticEnd End, ImmutableArray<OriginalDomesticStep> Steps)
{
    internal OriginalAiWorkReport ToReport(int corpsId, OriginalAiWork work) => new(corpsId, work, End switch
    {
        OriginalDomesticEnd.PreparationFailed => Steps.Any(s => s.ProbabilityFailed)
            ? OriginalAiWorkEnd.ProbabilityFailed : OriginalAiWorkEnd.PreparationFailed,
        OriginalDomesticEnd.AttemptsExhausted => OriginalAiWorkEnd.AttemptsExhausted,
        OriginalDomesticEnd.ReserveReached => OriginalAiWorkEnd.ReserveReached,
        _ => OriginalAiWorkEnd.NoCandidates,
    }, Steps.Count(s => s.Outcome != OriginalDomesticAttempt.PreparationFailed),
        Steps.Count(s => s.Outcome == OriginalDomesticAttempt.Submitted))
        { Rejected = Steps.Count(s => s.Outcome == OriginalDomesticAttempt.Rejected) };
}

/// <summary>
/// Original works 0–5. The host owns authority projection, planning randomness and public submission.
/// Candidate order belongs to this work; account and personnel availability are reread after feedback.
/// Evidence: research/ai.md, economy and schedule; adopted B13/B14/B18/B25/B28/B30.
/// </summary>
internal static class OriginalDomesticWork
{
    internal static OriginalDomesticResult Run(DomesticActivity activity, int attemptLimit,
        Func<OriginalDomesticInputs> capture, Func<int> nextPercent,
        Func<DevelopmentCommand, bool> submit, bool aggressiveRecruit = false)
    {
        if (!Enum.IsDefined(activity)) throw new ArgumentOutOfRangeException(nameof(activity));
        ArgumentOutOfRangeException.ThrowIfNegative(attemptLimit);
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(nextPercent);
        ArgumentNullException.ThrowIfNull(submit);
        var steps = ImmutableArray.CreateBuilder<OriginalDomesticStep>();
        var initial = capture();
        var targets = initial.Sites.Where(site => Eligible(initial, site, activity, aggressiveRecruit))
            .OrderByDescending(site => Priority(site, activity))
            .Select(site => site.Settlement.Id).ToArray();
        int attempts = 0;
        for (int index = 0; index < targets.Length; index++)
        {
            if (attempts >= attemptLimit) return new(OriginalDomesticEnd.AttemptsExhausted, steps.ToImmutable());
            var current = capture();
            if (!HasResources(current, activity)) return new(OriginalDomesticEnd.ReserveReached, steps.ToImmutable());
            var site = current.Sites.FirstOrDefault(s => s.Settlement.Id == targets[index]);
            bool eligible = site is not null && Eligible(current, site, activity, aggressiveRecruit) &&
                (activity != DomesticActivity.Cultivation || CultivationAllowed(current, site.Settlement, nextPercent));
            var people = eligible
                ? SelectPeople(site!.Settlement.OfficerIds, current.Abilities, activity, nextPercent) : [];
            if (people.IsEmpty)
            {
                bool probabilityFailed = eligible &&
                    site!.Settlement.OfficerIds.Any(id => activity == DomesticActivity.Train || Ability(current.Abilities[id], activity) >= 35);
                steps.Add(new(targets[index], OriginalDomesticAttempt.PreparationFailed) { ProbabilityFailed = probabilityFailed });
                // Local exhaustion consumes this candidate, not the rest of the corps or a command attempt.
                continue;
            }
            var command = new DevelopmentCommand(current.ForceId, targets[index], people, activity);
            attempts++;
            bool accepted = submit(command);
            steps.Add(new(targets[index], accepted ? OriginalDomesticAttempt.Submitted : OriginalDomesticAttempt.Rejected));
            // There is no private money debit: only an accepted public command changes funds.
            // Ordinary development has an additional continuation reserve gate.
            if (activity <= DomesticActivity.Repair && index + 1 < targets.Length)
            {
                var after = capture();
                if ((long)after.Money < after.SalaryDemand + 250)
                    return new(OriginalDomesticEnd.ReserveReached, steps.ToImmutable());
            }
        }
        return new(attempts == 0 && steps.Count > 0 ? OriginalDomesticEnd.PreparationFailed : OriginalDomesticEnd.NoCandidates,
            steps.ToImmutable());
    }

    private static bool Eligible(OriginalDomesticInputs input, OriginalDomesticSite site, DomesticActivity activity,
        bool aggressiveRecruit = false)
    {
        var city = site.Settlement;
        if (city.OfficerIds.IsDefaultOrEmpty || city.UnavailableActivities.Contains(activity)) return false;
        if (!site.IsCity && activity is not (DomesticActivity.Repair or DomesticActivity.Train)) return false;
        return activity switch
        {
            DomesticActivity.Patrol => city.PublicOrder < 1000 && HasResources(input, activity),
            DomesticActivity.Commerce => city.Commerce < CommerceTarget(input, city) && HasResources(input, activity),
            DomesticActivity.Cultivation => city.Cultivation < city.MaxCultivation && HasResources(input, activity),
            DomesticActivity.Repair => city.Durability < city.MaxDurability && HasResources(input, activity),
            // R1.53 P5：原来“兵≥1 万且士气<90 就停征兵”把中小城池锁在一万兵；
            // 现在改为按粮草放行——只要存粮够这支军队吃 3 旬（每旬每 500 兵 1 粮）就继续扩军，
            // 士气门槛从 90 降到 70，避免为了等士气把兵源窗口关掉。
            DomesticActivity.Recruit => input.RecruitmentAllowed && city.DraftPopulation > 0 && city.Soldiers < 500000 &&
                (aggressiveRecruit || city.Soldiers < 10000 || city.Morale >= 70) &&
                input.Sites.Where(s => s.IsCity).Sum(s => (long)s.Settlement.Soldiers) <
                    Math.Max(10000L, (long)input.Sites.Sum(s => s.Settlement.OfficerIds.Length) * MushuTuning.SoldiersPerOfficerCap) &&
                city.Food >= (long)(city.Soldiers + 15000) * 3 / 50 && HasResources(input, activity),
            DomesticActivity.Train => city.Morale < 100 && city.Soldiers > 0,
            _ => false,
        };
    }

    internal static int CommerceTarget(OriginalDomesticInputs input, DomesticSettlementObservation city)
    {
        if (input.ComputerOutlook is not { Cities: > 1 } outlook) return city.MaxCommerce;
        long cash = Math.Max(0, input.Money - input.SalaryDemand);
        long tier = Math.Min(8, cash / (1500L * Math.Min(20, outlook.Cities)));
        return tier == 0 ? city.MaxCommerce : (int)((9 - tier) * city.MaxCommerce / 8);
    }

    internal static bool CultivationAllowed(OriginalDomesticInputs input, DomesticSettlementObservation city,
        Func<int> nextPercent)
    {
        if (input.ComputerOutlook is not { } outlook ||
            input.Food + outlook.AnnualHarvest < input.RationDemand + 510 * outlook.DailyRations)
            return true;
        long chance = 100 - 100L * city.Cultivation / city.MaxCultivation + city.DraftPopulation / 1024;
        return nextPercent() < chance;
    }

    private static bool HasResources(OriginalDomesticInputs input, DomesticActivity activity) => activity switch
    {
        DomesticActivity.Train => true,
        DomesticActivity.Recruit => (long)input.Money >= input.SalaryDemand +
            (input.ComputerOutlook is { } outlook ? 1024L * (outlook.Cities + 1) : 1000) &&
            (long)input.Food >= 3 * input.RationDemand / 2 + 1000,
        _ => (long)input.Money >= input.SalaryDemand + 250,
    };

    private static long Priority(OriginalDomesticSite site, DomesticActivity activity)
    {
        var city = site.Settlement;
        return activity switch
        {
            DomesticActivity.Patrol => 1000L * city.DraftPopulation + Math.Max(0, 1000 - city.PublicOrder),
            DomesticActivity.Commerce => 1000L * city.DraftPopulation + Math.Max(0, 1000 - city.Commerce),
            DomesticActivity.Cultivation => 1000L * city.DraftPopulation + Math.Max(0, 1000 - city.Cultivation),
            DomesticActivity.Repair => (long)city.MaxDurability - city.Durability + (site.HasExpandedFrontier ? 1000 : 0),
            DomesticActivity.Train => 100L - city.Morale + (site.HasExpandedFrontier ? 100 : 0),
            DomesticActivity.Recruit => (long)city.DraftPopulation + (site.HasFrontierInCity ? 500000 : 0),
            _ => throw new ArgumentOutOfRangeException(nameof(activity)),
        };
    }

    private static ImmutableArray<int> SelectPeople(ImmutableArray<int> available,
        ImmutableDictionary<int, OfficerAbilities> abilities, DomesticActivity activity, Func<int> nextPercent)
    {
        // N is measured before ability filtering. OrderBy is stable, including ties after
        // the specialization adjustment; entity IDs are never used as a secondary score.
        int checks = Math.Max(1, available.Length / 2);
        var ordered = available.Where(id => activity == DomesticActivity.Train || Ability(abilities[id], activity) >= 35)
            .OrderByDescending(id => Adjusted(abilities[id], activity));
        if (activity == DomesticActivity.Recruit) return ordered.Take(5).ToImmutableArray();
        var selected = ImmutableArray.CreateBuilder<int>();
        foreach (int id in ordered.Take(checks))
        {
            int percent = nextPercent();
            if (percent is < 0 or >= 100) throw new InvalidOperationException("Planning percent must be in [0, 100).");
            var ability = abilities[id];
            int chance = activity == DomesticActivity.Patrol ? ability.Politics : Ability(ability, activity);
            // Even guaranteed success/failure consumes one planning draw.
            if (percent < chance) selected.Add(id);
            if (selected.Count == 5) break;
        }
        return selected.ToImmutable();
    }

    private static int Ability(OfficerAbilities ability, DomesticActivity activity) =>
        DomesticDevelopment.ParticipantAbility(activity, ability);

    internal static long Adjusted(OfficerAbilities ability, DomesticActivity activity) => Ability(ability, activity) -
        Math.Min(((long)ability.War + ability.Intelligence + ability.Politics + ability.Leadership) / 46, 10);
}
