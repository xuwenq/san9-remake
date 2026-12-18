using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>
/// The facts of a finished promotion, captured before the record is released. Names and prose are display data and
/// stay in the session's officer definitions; this carries only what the rules measured, so a biography can be
/// written after the record is gone.
/// </summary>
public sealed record TraineeGraduationSummary(int Policy, OfficerAbilities Initial, int InitialSum,
    OfficerAbilities Abilities, int MasteredCategories, int Tactics, ImmutableArray<int> History);

/// <summary>
/// A trainee finished training and joined the force as a regular officer. The identity (name, portrait, biography)
/// stays in the session's officer definitions; this event only carries what the rules changed.
/// </summary>
public sealed record TraineeGraduatedEvent(GameClock Clock, int ForceId, int OfficerId, int SettlementId,
    int Loyalty, TraineeGraduationSummary Summary) : DomainEvent;

/// <summary>
/// Graduation (RE-0149 §完成与正式人物). Two steps, because identity is display data: the xun tail marks a record
/// <see cref="TraineeStage.Completed"/> ("完成对白置阶段 2"), then the session converts it into an
/// <see cref="OfficerState"/> once it can supply the surname. D-10 drops the original's fixed 800..849 slot table:
/// the candidate already owns a session officer id, so the remake inserts under that id instead of scanning slots.
/// </summary>
internal static class TraineeGraduation
{
    /// <summary>
    /// Whether the record finishes this xun: <c>C=0</c>, unpaused, and the mentor, ruler and placement all resolve.
    /// RE-0149 requires every link of that chain before the stage may advance.
    /// </summary>
    internal static bool CanMark(WorldMutation world, TraineeRecord record)
    {
        if (record.Stage != TraineeStage.Training || record.Countdown != 0) return false;
        if ((record.Flags & TraineeFlags.Away) != 0) return false;
        if (!record.PendingMenu.IsEmpty && record.MentorId is int mentor &&
            world.AllOfficers.TryGetValue(mentor, out var teacher) && teacher.IsServing && teacher.OwnerId == record.ForceId)
            return false;
        return Ruler(world, record.ForceId) is not null && Placement(world, record.ForceId) is not null;
    }

    /// <summary>Advances every finished record to <see cref="TraineeStage.Completed"/>; the session converts them.</summary>
    internal static void Mark(WorldMutation world)
    {
        foreach (var record in world.Simulation.Trainees.OrderBy(t => t.ForceId).ToArray())
            if (CanMark(world, record)) world.ReplaceTrainee(record with { Stage = TraineeStage.Completed });
    }

    /// <summary>Records waiting for conversion, oldest force first.</summary>
    internal static ImmutableArray<TraineeRecord> Waiting(WorldMutation world) =>
        [.. world.Simulation.Trainees.Where(t => t.Stage == TraineeStage.Completed).OrderBy(t => t.ForceId)];

    /// <summary>RE-0149: own-force loyalty is 75 + (50 − d(newcomer, ruler)) div 2, hence 75..100.</summary>
    public static int Loyalty(int affinity, int rulerAffinity) => 75 + (50 - Distance(affinity, rulerAffinity)) / 2;

    /// <summary>
    /// Builds the officer a graduated trainee becomes. Pure: nothing is written to the world, so the caller decides
    /// whether the person may be inserted. Returns null when the force, the ruler or the placement cannot be resolved.
    /// </summary>
    internal static OfficerState? Convert(WorldMutation world, TraineeRecord record, string surname)
    {
        var ruler = Ruler(world, record.ForceId);
        if (ruler is null || Placement(world, record.ForceId) is not int settlementId) return null;

        return new OfficerState(record.OfficerId, record.ForceId, settlementId, record.Base, Acted: false)
        {
            IsDormant = false,
            UnitId = null,
            Affinity = record.Affinity,
            TacticLinkBonus = 0,
            MasteredCategories = record.MasteredCategories,
            LearnedTactics = record.LearnedTactics,
            // RE-0149 clears the equipped tactic, the action slot and the injury on conversion.
            EquippedTacticId = null,
            TacticCooldown = 0,
            TacticProficiencies = record.Proficiencies,
            StatusStartYear = world.Clock.Year,
            ParentId = null,
            BloodlineId = null,
            IsFemale = record.IsFemale,
            Personality = record.Personality,
            Injury = 0,
            Status = OfficerStatus.Serving,
            BirthYear = record.BirthYear,
            LifespanTier = record.LifespanTier,
            SuccessionPriority = 0,
            AppearanceYear = world.Clock.Year,
            Surname = surname,
            Righteousness = record.Righteousness,
            Ambition = record.Ambition,
            ForceFounderPriority = 0,
            IsCommander = false,
            ForceLoyalties = ImmutableDictionary<int, int>.Empty.Add(record.ForceId, Loyalty(record.Affinity, ruler.Affinity))
        };
    }

    internal static TraineeGraduationSummary Summarize(TraineeRecord record) => new(record.Policy, record.Initial,
        record.InitialSum, record.Base, record.MasteredCategories.Length, record.LearnedTactics.Count, record.History);

    /// <summary>
    /// Inserts every waiting record as an officer and releases its slot. <paramref name="surnameOf"/> supplies the
    /// display identity; a record whose identity is not available yet simply waits for the next pass. A person that
    /// already exists drops only the stale record, so a repeated completion still yields exactly one officer.
    /// </summary>
    internal static void Apply(WorldMutation world, List<DomainEvent> events, Func<int, string?> surnameOf)
    {
        foreach (var record in Waiting(world))
        {
            if (world.AllOfficers.ContainsKey(record.OfficerId))
            {
                world.RemoveTrainee(record.OfficerId);
                continue;
            }
            string? surname = surnameOf(record.OfficerId);
            if (surname is null) continue;
            if (Convert(world, record, surname) is not { } officer) continue;

            world.AddOfficer(officer);
            // 出师即与最终导师互写师徒关系。中途换师时 record.MentorId 已是最后一位，因此旧导师不会被写入。
            if (record.MentorId is int mentorId && world.AllOfficers.TryGetValue(mentorId, out var mentor) &&
                mentor.IsServing && mentor.OwnerId == record.ForceId)
            {
                var (student, updatedMentor) = OfficerRelations.LinkBoth(officer, OfficerRelationKind.Mentor, mentor);
                world.Replace(student);
                world.Replace(updatedMentor);
            }
            world.RemoveTrainee(record.OfficerId);
            // The activation formula discounts the force by its graduates, so the id outlives the record.
            world.SetSimulation(world.Simulation with
            {
                PromotedOfficers = world.Simulation.PromotedOfficers.Add(record.OfficerId)
            });
            events.Add(new TraineeGraduatedEvent(world.Clock, record.ForceId, record.OfficerId,
                officer.SettlementId!.Value, officer.Loyalty, Summarize(record)));
        }
    }

    private static OfficerState? Ruler(WorldMutation world, int forceId)
    {
        if (!world.AllForces.TryGetValue(forceId, out var force) || force.LeaderId is not int rulerId) return null;
        return world.AllOfficers.TryGetValue(rulerId, out var ruler) && ruler.IsServing ? ruler : null;
    }

    /// <summary>
    /// RE-0149 places the newcomer through the ruler's object and its placement. The remake keeps the placement
    /// (君主所在据点) and deliberately does not push the newcomer into a marching unit: unit rosters and formation
    /// slots are owned by deployment, and a person inserted behind their back would corrupt the roster. When the
    /// ruler is in the field, the force's lowest-id settlement stands in as the placement, which is deterministic
    /// and still "a place this force holds".
    /// </summary>
    private static int? Placement(WorldMutation world, int forceId)
    {
        var ruler = Ruler(world, forceId);
        if (ruler?.SettlementId is int own && Live(world, own, forceId)) return own;
        foreach (var place in world.AllSettlements.Values
            .Where(s => s.OwnerId == forceId && !s.IsDormant && !s.IsDestroyed).OrderBy(s => s.Id))
            return place.Id;
        return null;
    }

    private static bool Live(WorldMutation world, int settlementId, int forceId) =>
        world.AllSettlements.TryGetValue(settlementId, out var place) &&
        place.OwnerId == forceId && !place.IsDormant && !place.IsDestroyed;

    /// <summary>RE-0149 d(A,B): 150-point ring distance, then truncated to 50.</summary>
    private static int Distance(int first, int second)
    {
        int raw = Math.Abs(first - second);
        return Math.Min(50, Math.Min(raw, 150 - raw));
    }
}
