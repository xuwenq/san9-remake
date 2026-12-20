using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

/// <summary>How far one promotion candidate has progressed.</summary>
public enum TraineeStage { WaitingForActivation = 0, Training = 1, Completed = 2 }

/// <summary>Facts about a promotion that must survive a save.</summary>
[Flags]
public enum TraineeFlags { None = 0, Extended = 1, Away = 2 }

/// <summary>
/// One person promoted from the ranks of a force. Name, courtesy name, biography and portrait are display data and
/// stay in the session's officer definitions, keyed by <paramref name="OfficerId"/>; this record owns only what the
/// rules read, so no datum is written twice.
/// </summary>
public sealed record TraineeRecord(int OfficerId, int ForceId)
{
    public const int HistorySlots = 3;
    public const int ProficiencyCategories = 9;
    public const int MaximumEvaluation = 4;
    public const int InitialCountdown = 9;
    public const int MaximumProficiency = 1000;
    public const int MaximumEventId = 27;
    /// <summary>Four menu positions; the original's screen reads exactly this many.</summary>
    public const int MenuSlots = 4;
    /// <summary>Project 15 is 「听任指导武将发落」, the highest project id the menu can carry.</summary>
    public const int MaximumProject = 15;

    [JsonRequired] public TraineeStage Stage { get; init; }
    /// <summary>Who reported the candidate. May dangle once that officer leaves the world.</summary>
    [JsonRequired] public int? DiscovererId { get; init; }
    /// <summary>The mentor the player assigned; null while the candidate still waits for activation.</summary>
    [JsonRequired] public int? MentorId { get; init; }
    /// <summary>Whose action produced the trigger; null when the trigger had no acting officer.</summary>
    [JsonRequired] public int? TriggerOfficerId { get; init; }
    /// <summary>Abilities at generation time, so "extended" can be judged against the starting point.</summary>
    [JsonRequired] public OfficerAbilities Base { get; init; }
    /// <summary>
    /// The same starting point, item by item. <see cref="InitialSum"/> keeps the total the original stores (event 5
    /// judges growth against it) and this keeps the breakdown, so the graduation report can print a per-item
    /// before/after. Not <c>[JsonRequired]</c>: a save written before U-17 reads all zeros, and the session then
    /// shows the current values — a missing comparison is better than a fabricated one.
    /// </summary>
    public OfficerAbilities Initial { get; init; }
    /// <summary>
    /// Sum of the four abilities at generation time. Growth raises <see cref="Base"/> in place, so event 5 needs
    /// this snapshot to judge how far the candidate has come; the original keeps the same starting-point total.
    /// </summary>
    [JsonRequired] public int InitialSum { get; init; }
    [JsonRequired] public OfficerAbilities Caps { get; init; }
    /// <summary>Wounds taken during training (event 14), 0..7; only the mentor or the student of a clash is hurt.
    /// Conversion clears the injury, so this never reaches the officer.</summary>
    [JsonRequired] public int Injury { get; init; }
    /// <summary>0 balanced, 1 strict, 2 hands-on.</summary>
    [JsonRequired] public int Policy { get; init; }
    [JsonRequired] public int Evaluation { get; init; }
    public int TrainingDuration { get; init; } = InitialCountdown;
    [JsonRequired] public int Countdown { get; init; }
    [JsonRequired] public TraineeFlags Flags { get; init; }
    /// <summary>The resolving events still worth remembering, oldest first; 0 means empty.</summary>
    [JsonRequired] public ImmutableArray<int> History { get; init; } = [];
    /// <summary>
    /// Event 25's menu while it waits for the player: at most four project ids, empty when nothing is pending.
    /// Drawn when 25 hits rather than by the query, so a read-only lookup consumes no randomness and a reload
    /// cannot reshuffle the slots. Not <c>[JsonRequired]</c>: saves written before U-16 simply have no menu.
    /// </summary>
    public ImmutableArray<int> PendingMenu { get; init; } = [];
    /// <summary>The triggering path this candidate came from, 1..15.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? ManualRecruit { get; init; }
    [JsonRequired] public int TriggerCode { get; init; }
    [JsonRequired] public bool IsFemale { get; init; }
    [JsonRequired] public int BirthYear { get; init; }
    [JsonRequired] public int LifespanTier { get; init; }
    [JsonRequired] public int Affinity { get; init; }
    [JsonRequired] public int Righteousness { get; init; }
    [JsonRequired] public int Ambition { get; init; }
    /// <summary>0 reckless, 1 bold, 2 calm, 3 prudent.</summary>
    [JsonRequired] public int Personality { get; init; }
    [JsonRequired] public ImmutableArray<int> Proficiencies { get; init; } = [];
    [JsonRequired] public ImmutableArray<int> MasteredCategories { get; init; } = [];
    [JsonRequired] public ImmutableSortedSet<int> LearnedTactics { get; init; } = [];

    /// <summary>Whether every field is inside the range the rules and the save format assume.</summary>
    public bool IsValid()
    {
        if (OfficerId < 0 || ForceId < 0 || !Enum.IsDefined(Stage) || TriggerCode is < 1 or > 15 ||
            Policy is < 0 or > 2 || Evaluation is < 0 or > MaximumEvaluation || TrainingDuration is < 1 or > 99 || Countdown < 0 || Countdown > TrainingDuration ||
            (Flags & ~(TraineeFlags.Extended | TraineeFlags.Away)) != 0) return false;
        if (!Base.IsNonnegative || !Caps.IsNonnegative) return false;
        if (InitialSum is < 0 or > 400 || Injury is < 0 or > 7) return false;
        if (History.IsDefault || History.Length != HistorySlots || History.Any(e => e is < 0 or > MaximumEventId)) return false;
        if (PendingMenu.IsDefault || PendingMenu.Length > MenuSlots ||
            PendingMenu.Any(p => p is < 0 or > MaximumProject) ||
            PendingMenu.Distinct().Count() != PendingMenu.Length) return false;
        if (Affinity is < 0 or >= 150 || Righteousness is < 0 or > 15 || Ambition is < 0 or > 15 ||
            Personality is < 0 or > 3 || BirthYear < 0 || LifespanTier is < 0 or > 7) return false;
        if (Proficiencies.IsDefault || Proficiencies.Length != ProficiencyCategories ||
            Proficiencies.Any(p => p is < 0 or > MaximumProficiency)) return false;
        if (MasteredCategories.IsDefault || MasteredCategories.Any(c => c is < 0 or > 8) ||
            MasteredCategories.Distinct().Count() != MasteredCategories.Length) return false;
        if (LearnedTactics is null || LearnedTactics.Any(t => t < 0)) return false;
        return true;
    }
}

/// <summary>The rules the collection itself must satisfy, independent of any single record.</summary>
public static class TraineeRecords
{
    /// <summary>每名玩家势力当前小兵总数上限（培养中的候选 + 仍在任的出师毕业生），暂时固定为 50。</summary>
    public const int MaximumPerForce = 50;

    /// <summary>当前小兵数是否已达上限。</summary>
    public static bool ReachedLimit(int activeCandidates, int servingGraduates) =>
        activeCandidates + servingGraduates >= MaximumPerForce;

    /// <summary>
    /// One record per force, one record per person, and every record belongs to a force still in the world.
    /// The original build's eight-slot table is deliberately not reproduced: that table was the count of player
    /// forces that could train at once, not a per-map limit.
    /// </summary>
    public static void Validate(ImmutableArray<TraineeRecord> records, IEnumerable<int> forceIds)
    {
        if (records.IsDefault) throw new ArgumentException("Promotion records must be a materialized collection.");
        if (records.Any(r => r is null || !r.IsValid())) throw new ArgumentException("Invalid promotion record.");
        if (records.Select(r => r.ForceId).Distinct().Count() != records.Length)
            throw new ArgumentException("A force holds at most one promotion record.");
        if (records.Select(r => r.OfficerId).Distinct().Count() != records.Length)
            throw new ArgumentException("A person can be promoted only once.");
        var known = forceIds as IReadOnlySet<int> ?? forceIds.ToHashSet();
        if (records.Any(r => !known.Contains(r.ForceId))) throw new ArgumentException("Unknown promotion force.");
    }
}
