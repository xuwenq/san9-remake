using San9.Core.Domain;

namespace San9.Core.Simulation;

/// <summary>The four abilities of one regular growth node changed. Gains are in War/Intel/Pol/Lead order.</summary>
public sealed record TraineeAbilityGrownEvent(GameClock Clock, int ForceId, int OfficerId, OfficerAbilities Gains) : DomainEvent;

/// <summary>
/// Regular four-ability growth. RE-0149 fixes the budget K/U/V and the multiplier table (keyed by the STUDENT's
/// personality, never the mentor's); D-01 replaces the original "add one to all four items" remainder step with a
 /// top-up in descending remainder order so the total never exceeds V.
/// </summary>
public static class TraineeGrowth
{
    /// <summary>Countdowns at which a regular growth node resolves.</summary>
    public static bool IsGrowthNode(int countdown) => countdown is 8 or 6 or 4 or 2;

    internal static bool IsGrowthNode(TraineeRecord record)
    {
        if (record.TrainingDuration == 9) return IsGrowthNode(record.Countdown);
        int elapsed = record.TrainingDuration - record.Countdown;
        for (int step = 1; step <= 7; step += 2)
            if (elapsed == (step * record.TrainingDuration + 8) / 9) return true;
        return false;
    }

    // Multiplier[personality][policy][evaluation]. Policies: 0 balanced, 1 strict, 2 hands-on.
    // Personality 1 (bold) and 2 (calm) share every column; the table is keyed by the student, not the mentor.
    private static readonly int[][][] Multipliers =
    [
        // 0 reckless
        [
            [150, 120, 100, 80, 0], [160, 130, 110, 90, 0], [150, 120, 100, 80, 0]
        ],
        // 1 bold
        [
            [155, 125, 105, 85, 0], [155, 125, 105, 85, 0], [150, 120, 100, 80, 0]
        ],
        // 2 calm
        [
            [155, 125, 105, 85, 0], [155, 125, 105, 85, 0], [150, 120, 100, 80, 0]
        ],
        // 3 prudent
        [
            [150, 120, 100, 80, 0], [155, 125, 105, 85, 0], [155, 125, 105, 85, 0]
        ]
    ];

    public static int Multiplier(int personality, int policy, int evaluation)
    {
        if (personality is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(personality));
        if (policy is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(policy));
        if (evaluation is < 0 or > 4) throw new ArgumentOutOfRangeException(nameof(evaluation));
        return Multipliers[personality][policy][evaluation];
    }

    /// <summary>K = 3 + Σ max(1, A_i div 24), over the mentor's base abilities.</summary>
    public static int BudgetK(OfficerAbilities mentorBase)
    {
        int[] a = Items(mentorBase);
        return 3 + a.Sum(v => Math.Max(1, v / 24));
    }

    /// <summary>U = 26 - K + max(0, 11 - K). Positive for every reachable K (7..19 → 23..7).</summary>
    public static int BudgetU(int k) => 26 - k + Math.Max(0, 11 - k);

    /// <summary>V = K + (M * R(U)) div 100. E=4 gives M=0, hence V=K with the random part removed.</summary>
    public static int BudgetV(int k, int u, int multiplier, int roll)
    {
        if (u <= 0) throw new ArgumentOutOfRangeException(nameof(u));
        if (roll < 0 || roll >= u) throw new ArgumentOutOfRangeException(nameof(roll));
        return k + multiplier * roll / 100;
    }

    /// <summary>
    /// Gains per item in War/Intel/Pol/Lead order. Returns zero for an all-zero mentor base: RE-0149 explicitly
    /// does not define a safe result for that edited-only input, so the remake chooses zero growth rather than
    /// dividing by zero. D-01 tops the integer-truncated shares up to exactly V by descending remainder.
    /// </summary>
    public static OfficerAbilities Allocate(OfficerAbilities mentorBase, OfficerAbilities studentBase,
        OfficerAbilities caps, int v)
    {
        int[] a = Items(mentorBase);
        int[] b = Items(studentBase);
        int[] cap = Items(caps);
        int sum = a.Sum();
        if (sum <= 0 || v <= 0) return new(0, 0, 0, 0);

        int[] gains = new int[4];
        int[] remainders = new int[4];
        for (int i = 0; i < 4; i++)
        {
            int product = a[i] * v;
            gains[i] = product / sum;
            remainders[i] = product % sum;
        }
        // D-01: top up the largest remainders until the sum reaches V, never beyond it.
        int shortfall = v - gains.Sum();
        foreach (int i in Enumerable.Range(0, 4).OrderByDescending(i => remainders[i]).ThenBy(i => i))
        {
            if (shortfall <= 0) break;
            gains[i]++;
            shortfall--;
        }
        // Cap at each item's remaining headroom; one capped item never spills into the others.
        for (int i = 0; i < 4; i++) gains[i] = Math.Clamp(Math.Min(gains[i], cap[i] - b[i]), 0, cap[i] - b[i]);
        return new(gains[0], gains[1], gains[2], gains[3]);
    }

    /// <summary>
    /// Resolves every training record sitting on a growth countdown. Called by the xun processor only on the
    /// pass that actually decremented, so a same-date re-entry cannot award the node twice. Uses the force's
    /// shared named stream, so growth draws stay deterministic across save/load without touching the global stream.
    /// </summary>
    internal static void Apply(WorldMutation world, List<DomainEvent> events)
    {
        foreach (var record in world.Simulation.Trainees
            .Where(t => t.Stage == TraineeStage.Training && IsGrowthNode(t) &&
                        (t.Flags & TraineeFlags.Away) == 0)
            .OrderBy(t => t.ForceId).ToArray())
        {
            if (record.MentorId is not int mentorId || !world.AllOfficers.TryGetValue(mentorId, out var mentor) ||
                !mentor.IsServing || mentor.OwnerId != record.ForceId) continue;

            ApplyStudent(world, events, record, mentor);
        }
    }

    internal static void ApplyStudent(WorldMutation world, List<DomainEvent> events, TraineeRecord record, OfficerState mentor)
    {
        int k = BudgetK(mentor.BaseAbilities);
        int u = BudgetU(k);
        int m = Multiplier(record.Personality, record.Policy, record.Evaluation);
        string stream = TrainingStudent.StreamName(world, record);
        var random = new TraineeRandom(world.RandomStreamState(stream));
        int v = BudgetV(k, u, m, random.R(u));
        world.SetRandomStreamState(stream, random.State);
        var gains = Allocate(mentor.BaseAbilities, record.Base, record.Caps, v);
        TrainingStudent.Store(world, record with
        {
            Base = new(record.Base.War + gains.War, record.Base.Intelligence + gains.Intelligence,
                record.Base.Politics + gains.Politics, record.Base.Leadership + gains.Leadership)
        });
        events.Add(new TraineeAbilityGrownEvent(world.Clock, record.ForceId, record.OfficerId, gains));
    }

    private static int[] Items(OfficerAbilities a) => [a.War, a.Intelligence, a.Politics, a.Leadership];
}
