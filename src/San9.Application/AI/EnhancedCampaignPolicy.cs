using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI;

internal sealed record EnhancedCampaignPolicy(bool Offices, bool Mobilization, bool Targets, bool Sortie, bool Supply,
    bool Strategy = false, bool Talent = false, bool Counsel = false, bool Redeploy = false)
{
    internal static EnhancedCampaignPolicy Disabled { get; } = new(false, false, false, false, false);
    internal static EnhancedCampaignPolicy Current { get; } =
        Select(EnhancedArchitecture.Route(), Environment.GetEnvironmentVariable("SAN9_AI_CAMPAIGN"));

    // A/B controls change no seat, save field or random key. Separate research routes keep their own policies.
    internal static EnhancedCampaignPolicy Select(string? route, string? variant) =>
        route is not (null or "combo") || variant == "0" ? Disabled :
        new(variant != "no-offices", variant != "no-mobilization", variant != "no-targets",
            variant != "no-sortie", variant != "no-supply", variant != "no-strategy", variant != "no-talent",
            variant != "no-counsel", variant != "no-redeploy");

    internal ImmutableArray<OriginalAiWork> Schedule(ImmutableArray<OriginalAiWork> batch,
        OriginalAiMode mode, CorpsDelegation delegation)
    {
        bool discretionary = delegation is GeneralDelegation;
        if (Sortie && discretionary && mode is OriginalAiMode.Domestic or OriginalAiMode.MilitaryPreparation &&
            batch.Contains(OriginalAiWork.Train) && !batch.Contains(OriginalAiWork.Attack))
            batch = batch.Insert(0, OriginalAiWork.Attack);
        if (discretionary && Counsel && batch.Contains(OriginalAiWork.FalseReport) && batch.Contains(OriginalAiWork.Attack))
            batch = batch.Remove(OriginalAiWork.FalseReport).Insert(0, OriginalAiWork.FalseReport);
        if (discretionary && Talent && batch.Contains(OriginalAiWork.Search) && !batch.Contains(OriginalAiWork.RecruitEnemy))
            batch = batch.Insert(batch.IndexOf(OriginalAiWork.Search), OriginalAiWork.RecruitEnemy);
        return Mobilization ? EnhancedMobilization.Prioritize(batch, discretionary && mode == OriginalAiMode.Domestic) : batch;
    }

    // Sortie can schedule an attack, but only the scenario calendar can unlock it.
    internal OriginalAiWorkRule Timing(OriginalAiWork work, OriginalAiWorkRule rule, bool opening) => work switch
    {
        OriginalAiWork.Offices when Offices => rule with { OpeningWaitDays = 0, PeriodDays = opening ? 0 : rule.PeriodDays },
        OriginalAiWork.Recruit or OriginalAiWork.Trade when Mobilization => rule with { OpeningWaitDays = 0 },
        OriginalAiWork.Transport when Supply => rule with { OpeningWaitDays = 0 },
        OriginalAiWork.MoveOfficers when Strategy && Redeploy => rule with { OpeningWaitDays = 0 },
        OriginalAiWork.RecruitLocal or OriginalAiWork.RecruitEnemy when Talent => rule with { OpeningWaitDays = 0 },
        _ => rule
    };
}
