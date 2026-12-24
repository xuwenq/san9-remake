using System.Collections.Immutable;
using San9.Application.Presentation;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Personnel;

/// <summary>
/// Everything the promotion page shows for one candidate. Names and portraits are text keys: the panel never carries
/// resolved strings, so the same query serves every locale and every UI.
/// </summary>
public sealed record TraineeOverview(int ForceId, int OfficerId, string? NameKey, string? PortraitKey,
    TraineeStage Stage, int Countdown, int Policy, int Evaluation, OfficerAbilities Base, OfficerAbilities Initial,
    OfficerAbilities Caps, int BirthYear, int Injury, bool IsPaused, bool IsExtended, int? MentorId,
    string? MentorNameKey, ImmutableArray<int> PendingMenu, ImmutableArray<int> LearnedTactics,
    ImmutableArray<int> MasteredCategories, ImmutableArray<int> History, int? DiscovererId = null,
    string? DiscovererNameKey = null)
{
    /// <summary>What the original prints as 「已过一半」: the mid-term report frame, five xun in.</summary>
    public bool HasPassedHalfway => Stage == TraineeStage.Training && Countdown <= TrainingDuration / 2;
    public int TrainingDuration { get; init; } = TraineeRecord.InitialCountdown;

    /// <summary>Whether event 25 is still waiting for the player to pick a slot.</summary>
    public bool HasOpenMenu => !PendingMenu.IsEmpty;

    /// <summary>
    /// The candidate's own 相性 ring position. The mentor list prints the distance against it, because that distance
    /// is what the special-event probabilities roll on — showing the mentors' numbers alone tells the player nothing.
    /// </summary>
    public int Affinity { get; init; }
}

/// <summary>One selectable mentor. The ruler is offered in the initial and repair choice, so the flag is display data.</summary>
public sealed record TraineeMentorOption(int OfficerId, string NameKey, int Affinity, int Personality,
    OfficerAbilities Abilities, bool IsRuler, int LearnedTactics);

/// <summary>
/// Read-only queries behind the promotion page (U-16). The rules stay in Core, and the mentor list is handed in from
/// <see cref="San9.Core.Simulation.SimulationEngine.TraineeMentorCandidates"/> rather than re-derived here, so the
/// page cannot drift from what the assignment command will accept.
/// </summary>
internal static class TraineePanel
{
    internal static TraineeOverview? Overview(WorldSnapshot snapshot, StrategySnapshot view, SessionDefinitions definitions,
        int forceId)
    {
        var record = snapshot.Simulation.Trainees.FirstOrDefault(t => t.ForceId == forceId);
        if (record is null) return null;
        var person = definitions.Officers.FirstOrDefault(p => p.Id == record.OfficerId);
        return new(record.ForceId, record.OfficerId, person?.NameKey, person?.PortraitKey, record.Stage,
            record.Countdown, record.Policy, record.Evaluation, record.Base, record.Initial, record.Caps,
            record.BirthYear, record.Injury,
            (record.Flags & TraineeFlags.Away) != 0, (record.Flags & TraineeFlags.Extended) != 0, record.MentorId,
            NameKeyOf(view, record.MentorId), record.PendingMenu, record.LearnedTactics.ToImmutableArray(),
            record.MasteredCategories, record.History, record.DiscovererId, NameKeyOf(view, record.DiscovererId))
        {
            TrainingDuration = record.TrainingDuration, Affinity = record.Affinity
        };
    }

    /// <summary>
    /// Ranks the eligible mentors for display. Core supplies the candidate set and still owns eligibility.
    /// </summary>
    internal static ImmutableArray<TraineeMentorOption> Mentors(WorldSnapshot snapshot, StrategySnapshot view,
        int forceId, ImmutableArray<int> candidates)
    {
        int? ruler = snapshot.Forces.FirstOrDefault(f => f.Id == forceId)?.LeaderId;
        var builder = ImmutableArray.CreateBuilder<TraineeMentorOption>(candidates.Length);
        foreach (int id in candidates)
        {
            if (snapshot.Officers.FirstOrDefault(p => p.Id == id) is not { } officer) continue;
            builder.Add(new(id, NameKeyOf(view, id) ?? "", officer.Affinity, officer.Personality,
                officer.BaseAbilities, id == ruler, officer.LearnedTactics.Count));
        }
        int affinity = snapshot.Officers.FirstOrDefault(officer => officer.Id == ruler)?.Affinity ?? 0;
        return builder.OrderByDescending(mentor => MentorScore(mentor.Abilities, mentor.Affinity, affinity))
            .ThenBy(mentor => mentor.OfficerId).ToImmutableArray();
    }

    internal static int MentorScore(OfficerAbilities abilities, int affinity, int rulerAffinity) =>
        abilities.Leadership + abilities.War + abilities.Intelligence + abilities.Politics - Math.Abs(affinity - rulerAffinity);

    /// <summary>
    /// The name key the projection already resolved. Mentors are regular officers, so their names come from the
    /// officer catalogue; only the candidate itself lives in the session definitions (it has no scenario entry).
    /// </summary>
    private static string? NameKeyOf(StrategySnapshot view, int? officerId) =>
        officerId is int id ? view.Officers.FirstOrDefault(o => o.Id == id)?.NameKey : null;
}
