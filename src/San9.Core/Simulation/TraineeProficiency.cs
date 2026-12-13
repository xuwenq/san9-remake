using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>A regular growth node raised one or more tactic proficiencies of a trainee.</summary>
public sealed record TraineeProficiencyGrownEvent(GameClock Clock, int ForceId, int OfficerId,
    ImmutableArray<int> Categories, ImmutableArray<int> Gains) : DomainEvent;

/// <summary>
/// Regular proficiency growth. RE-0149 §熟练度: the mentor's personality selects the eligible category pool,
/// the evaluation/policy selects how many categories to raise, and the increment decays with the square root of
/// the current proficiency. Mastery is a ~1.5x multiplier, not the ordinary 3x entry point.
/// </summary>
public static class TraineeProficiency
{
    public const int CategoryCount = 9;
    public const int MaximumProficiency = 1000;

    // Highest tactic id of each category, in order: infantry, cavalry, horse-archer, crossbow, navy, siege,
    // intelligence, scheme, strategy (RE-0149).
    public static readonly ImmutableArray<int> CategoryHeads = [2, 5, 8, 11, 14, 18, 22, 26, 30];

    /// <summary>How many distinct categories a regular node raises, keyed by evaluation and policy.</summary>
    public static int DrawCount(int evaluation, int policy)
    {
        if (evaluation is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(evaluation));
        if (policy is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(policy));
        if (evaluation == 4) return 0;
        // E 0/1 → 3/2/4 (balanced/strict/hands-on); E 2/3 → 2/1/3.
        int[] row = evaluation <= 1 ? [3, 2, 4] : [2, 1, 3];
        return row[policy];
    }

    /// <summary>
    /// The eligible category pool for the mentor's personality. <paramref name="categoryTactics"/> maps a category
    /// to the set of tactic ids in it; only the prudent branch needs it (student or mentor knows any tactic there).
    /// D-05 option ③ makes the reckless pool "under 1000 and not yet mastered" instead of all nine categories.
    /// </summary>
    public static ImmutableArray<int> Eligible(int mentorPersonality, ImmutableArray<int> proficiencies,
        ImmutableArray<int> mastered, ImmutableSortedSet<int> studentTactics, ImmutableSortedSet<int> mentorTactics,
        IReadOnlyDictionary<int, ImmutableHashSet<int>> categoryTactics)
    {
        if (mentorPersonality is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(mentorPersonality));
        var learned = studentTactics is null || studentTactics.Count == 0;
        var result = new List<int>();
        for (int c = 0; c < CategoryCount; c++)
        {
            int p = proficiencies[c];
            if (p >= MaximumProficiency) continue; // D-05③: every personality now excludes full categories.
            bool isMastered = mastered.Contains(c);
            bool studentKnowsHead = studentTactics?.Contains(CategoryHeads[c]) == true;
            bool eligible = mentorPersonality switch
            {
                0 => !isMastered,                                  // reckless (D-05③): under cap and not mastered
                1 => learned,                                      // bold: only while the student knows no tactic
                2 => isMastered && !studentKnowsHead,              // calm: mastered but not the head tactic
                3 => !studentKnowsHead && KnowsAnyInCategory(c, studentTactics, mentorTactics, categoryTactics),
                _ => false
            };
            if (eligible) result.Add(c);
        }
        return [.. result];
    }

    /// <summary>Builds the category → tactic-ids index from the active rulebook, shared by the engine and tests.</summary>
    public static IReadOnlyDictionary<int, ImmutableHashSet<int>> BuildCategoryTactics(MilitaryRulebook? military)
    {
        if (military is null) return new Dictionary<int, ImmutableHashSet<int>>();
        return military.Tactics.Values
            .Where(t => t.Category is >= 0 and < CategoryCount)
            .GroupBy(t => t.Category!.Value)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Id).ToImmutableHashSet());
    }

    /// <summary>Q = (mentor's two relevant base abilities) div 2 + R(20); 0..5 use lead+war, 6..8 use int+pol.</summary>
    public static int StaticQ(OfficerAbilities mentorBase, int category)
    {
        if (category is < 0 or >= CategoryCount) throw new ArgumentOutOfRangeException(nameof(category));
        return category <= 5
            ? (mentorBase.Leadership + mentorBase.War) / 2
            : (mentorBase.Intelligence + mentorBase.Politics) / 2;
    }

    /// <summary>D = ((50 - isqrt(p)) * Q) div 100.</summary>
    public static int Delta(int proficiency, int q)
    {
        if (proficiency is < 0 or > MaximumProficiency) throw new ArgumentOutOfRangeException(nameof(proficiency));
        int root = (int)Math.Sqrt(proficiency);
        return Math.Max(0, 50 - root) * q / 100;
    }

    /// <summary>Increment = ((2+e)*D) div 2, where e is 1 when the trainee has mastered the category.</summary>
    public static int Increment(int proficiency, int q, bool mastered)
    {
        int d = Delta(proficiency, q);
        return (2 + (mastered ? 1 : 0)) * d / 2;
    }

    /// <summary>
    /// Resolves proficiency growth for every training record on a growth node. Uses the force's named stream so
    /// draws stay deterministic across save/load (D-12); the original's date-seeded global roll is not copied.
    /// </summary>
    internal static void Apply(WorldMutation world, List<DomainEvent> events,
        IReadOnlyDictionary<int, ImmutableHashSet<int>> categoryTactics)
    {
        foreach (var record in world.Simulation.Trainees
            .Where(t => t.Stage == TraineeStage.Training && TraineeGrowth.IsGrowthNode(t.Countdown) &&
                        (t.Flags & TraineeFlags.Away) == 0)
            .OrderBy(t => t.ForceId).ToArray())
        {
            if (record.MentorId is not int mentorId || !world.AllOfficers.TryGetValue(mentorId, out var mentor) ||
                !mentor.IsServing || mentor.OwnerId != record.ForceId) continue;

            ApplyStudent(world, events, record, mentor, categoryTactics);
        }
    }

    internal static void ApplyStudent(WorldMutation world, List<DomainEvent> events, TraineeRecord record, OfficerState mentor,
        IReadOnlyDictionary<int, ImmutableHashSet<int>> categoryTactics)
    {
        var pool = Eligible(mentor.Personality, record.Proficiencies, record.MasteredCategories,
            record.LearnedTactics, mentor.LearnedTactics, categoryTactics);
        int draw = DrawCount(record.Evaluation, record.Policy);
        if (pool.Length == 0 || draw == 0) return;

        string stream = TrainingStudent.StreamName(world, record);
        var random = new TraineeRandom(world.RandomStreamState(stream));
        var chosen = PickDistinct(pool, draw, random);
        int[] proficiencies = [.. record.Proficiencies];
        int[] gains = new int[CategoryCount];
        foreach (int category in chosen)
        {
            int q = StaticQ(mentor.BaseAbilities, category) + random.R(20);
            bool mastered = record.MasteredCategories.Contains(category);
            int gain = Math.Min(Increment(proficiencies[category], q, mastered),
                MaximumProficiency - proficiencies[category]);
            proficiencies[category] += Math.Max(0, gain);
            gains[category] = Math.Max(0, gain);
        }
        world.SetRandomStreamState(stream, random.State);
        TrainingStudent.Store(world, record with { Proficiencies = [.. proficiencies] });
        events.Add(new TraineeProficiencyGrownEvent(world.Clock, record.ForceId, record.OfficerId,
            [.. chosen], [.. gains]));
    }

    /// <summary>Partial Fisher-Yates: take <paramref name="count"/> distinct categories from the pool.</summary>
    internal static ImmutableArray<int> PickDistinct(ImmutableArray<int> pool, int count, TraineeRandom random)
    {
        var values = pool.ToList();
        int take = Math.Min(count, values.Count);
        for (int i = 0; i < take; i++)
        {
            int j = i + random.R(values.Count - i);
            (values[i], values[j]) = (values[j], values[i]);
        }
        return [.. values.Take(take)];
    }

    private static bool KnowsAnyInCategory(int category, ImmutableSortedSet<int>? student, ImmutableSortedSet<int>? mentor,
        IReadOnlyDictionary<int, ImmutableHashSet<int>> categoryTactics) =>
        categoryTactics.TryGetValue(category, out var tactics) &&
        (student?.Any(tactics.Contains) == true || mentor?.Any(tactics.Contains) == true);
}
