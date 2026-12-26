using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Personnel;

/// <summary>Everything the candidate rules need. Content facts (name pools, tactic metadata) are injected so the
/// rules stay pure; the caller owns identity allocation and the used-name / used-portrait sets.</summary>
public sealed record TraineeGenerationInput
{
    public required int CurrentYear { get; init; }
    public required int ForceId { get; init; }
    public required int OfficerId { get; init; }
    public required int TriggerCode { get; init; }
    public required int TriggerOfficerId { get; init; }
    public required OfficerAbilities TriggerAbilities { get; init; }
    public required int TriggerAffinity { get; init; }
    public required int TriggerRighteousness { get; init; }
    public required int TriggerAmbition { get; init; }
    public required int TriggerPersonality { get; init; }
    public required ImmutableSortedSet<int> TriggerTactics { get; init; }
    public required int RulerAffinity { get; init; }
    public required string[] Surnames { get; init; }
    public required string[] MaleNames { get; init; }
    public required string[] FemaleNames { get; init; }
    public required IReadOnlySet<int> UsedPortraits { get; init; }
    public required IReadOnlySet<string> UsedNames { get; init; }
    /// <summary>Tactic id -&gt; 0..8 category, from the active rulebook.</summary>
    public required IReadOnlyDictionary<int, int> TacticCategories { get; init; }
    /// <summary>Chance in percent that a candidate is female (0..100). Defaults to the pool's own 15/50 split.</summary>
    public int FemalePercent { get; init; } = 30;
    /// <summary>Tactic id -&gt; learning threshold, from the active rulebook.</summary>
    public required IReadOnlyDictionary<int, int> TacticThresholds { get; init; }
    /// <summary>Isolates the forced-tactic table in tests; normal generation always keeps the scatter roll.</summary>
    public bool AllowScatter { get; init; } = true;
    public IReadOnlyDictionary<int, int>? ForcedTacticMapping { get; init; }
    public IReadOnlySet<int>? ScatterExclusions { get; init; }
}

/// <summary>The record and the display identity that must be written together.</summary>
public sealed record TraineeDraft(TraineeRecord Record, OfficerDefaults Definition);

/// <summary>
/// Candidate creation: one held random stream, deterministic draw order, and no dependency on a live session.
/// Numbers follow RE-0149; the two documented corrections are applied: code 6 gains 奋迅 at L &gt;= 150 (D-02),
/// and L / scatter intelligence use this candidate's freshly generated base values rather than a stale cache (D-03).
/// </summary>
public static class TraineeGeneration
{
    /// <summary>
    /// The fifty pooled faces of <c>G_FacLPK.s9</c> — the only slots a promoted soldier may wear. The numbers are not
    /// a guess: the art pack's own index list says 小兵 = 786..835, <c>PortraitCompiler</c> appends exactly those fifty
    /// after the 786 base faces, and the split at index 35 (821..835 female) matches the art. A portrait pack that
    /// numbers its files differently will put 新武将 faces here and candidates will look like named generals — that is
    /// a data fault, not a rule one. See .planning/2026-11-20-trainee-five-screens/findings.md §六.
    /// </summary>
    public const int FirstCandidatePortrait = 786;
    public const int CandidatePortraitCount = 50;
    /// <summary>前 25 张（786..810）偏武将，后 25 张（811..835）偏军师；分类不按男女切分。</summary>
    public const int MartialPortraitCount = 25;
    public const int MaximumTacticId = 30;

    public static bool IsMartialPortrait(int portraitId) =>
        portraitId >= FirstCandidatePortrait && portraitId < FirstCandidatePortrait + MartialPortraitCount;

    public static bool IsStrategistPortrait(int portraitId) =>
        portraitId >= FirstCandidatePortrait + MartialPortraitCount &&
        portraitId < FirstCandidatePortrait + CandidatePortraitCount;

    /// <summary>候选偏武将（统帅或武力较高）还是偏军师（政治或智力较高）。</summary>
    public static bool PrefersMartial(OfficerAbilities abilities) =>
        Math.Max(abilities.Leadership, abilities.War) >= Math.Max(abilities.Intelligence, abilities.Politics);

    /// <summary>Tactics that are only ever granted by the forced table, never by the scatter roll.</summary>
    private static readonly ImmutableHashSet<int> ForcedOnly =
        [0, 3, 6, 9, 12, 16, 20, 24, 27, 28];

    public static TraineeDraft Generate(TraineeGenerationInput input, TraineeRandom random)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(random);
        if (input.TriggerCode is < 1 or > 15) throw new ArgumentOutOfRangeException(nameof(input.TriggerCode));
        if (input.FemalePercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(input.FemalePercent));

        bool female = random.P(input.FemalePercent);

        int lead = 35 + random.R((input.TriggerAbilities.Leadership - 50) / 3 + 20);
        int leadCap = Math.Min(100, 70 + Math.Max(0, (input.TriggerAbilities.Leadership - 74) / 6) + random.R(30));
        int war = 35 + random.R((input.TriggerAbilities.War - 50) / 3 + 20);
        int warCap = Math.Min(100, 70 + Math.Max(0, (input.TriggerAbilities.War - 74) / 6) + random.R(30));
        int intelligence = 30 + random.R((input.TriggerAbilities.Intelligence - 50) / 3 + 25);
        int intCap = Math.Min(100, 70 + Math.Max(0, (input.TriggerAbilities.Intelligence - 74) / 6) + random.R(30));
        int politics = 30 + random.R((input.TriggerAbilities.Politics - 50) / 3 + 25);
        int polCap = Math.Min(100, 70 + Math.Max(0, (input.TriggerAbilities.Politics - 74) / 6) + random.R(30));

        // 上限独立保留；把初值截到上限，而不是把上限压到初值。
        var baseAbilities = new OfficerAbilities(Math.Min(war, warCap), Math.Min(intelligence, intCap),
            Math.Min(politics, polCap), Math.Min(lead, leadCap));
        var caps = new OfficerAbilities(warCap, intCap, polCap, leadCap);

        // 提拔立绘：786..810 偏武将、811..820 偏军师（男），821..835 女；候选按能力倾向从对应半区选。
        bool martial = PrefersMartial(baseAbilities);
        int group = PickPortrait(input.UsedPortraits, random, female, martial);
        int portraitId = FirstCandidatePortrait + group;
        // 35..49 are the female half of the pool (821..835) — checked against the art pack, not assumed: 820 and
        // below are men, 821 and up are women, so the boundary sits exactly where the rule says it does.
        int age = AgeForGroup(group, random);
        int lifespanTier = 2 + random.R(6);
        string given = PickSurnameAndGiven(input, female, random, out string surname);

        int affinity = random.P(80) ? Normalize(input.RulerAffinity - random.R(21) + 10) : random.R(150);
        int righteousness = random.P(50)
            ? Math.Clamp(input.TriggerRighteousness - random.R(5) + 2, 0, 15) : random.R(16);
        int ambition = random.P(50)
            ? Math.Clamp(input.TriggerAmbition - random.R(5) + 2, 0, 15) : random.R(16);
        int personality = random.P(50) ? input.TriggerPersonality : random.R(4);

        // 强制兵法读本次新生基础值，不读触发者能力，也不读任何旧缓存。
        int learnedLevel = baseAbilities.Leadership + baseAbilities.Intelligence;
        var special = ForcedTactics(input.TriggerCode, learnedLevel);
        // 码 2 的营造是 P(30) 命中才给，不是必胜。
        if (input.TriggerCode == 2 && !random.P(30)) special = special.Remove(19);
        var learned = special.Select(id => input.ForcedTacticMapping is null ? id :
                input.ForcedTacticMapping.GetValueOrDefault(id, -1))
            .Where(input.TacticCategories.ContainsKey).ToHashSet();
        var exclusions = input.ScatterExclusions ?? ForcedOnly;
        if (input.AllowScatter)
        {
            foreach (int tactic in input.TacticCategories.Keys.Order())
            {
                if (learned.Contains(tactic) || exclusions.Contains(tactic)) continue;
                int threshold = input.TriggerTactics.Contains(tactic) ? Math.Min(50, baseAbilities.Intelligence) : 10;
                if (random.R(100) < threshold) learned.Add(tactic);
            }
        }

        int[] proficiencies = new int[TraineeRecord.ProficiencyCategories];
        var mastered = new HashSet<int>();
        foreach (int tactic in learned.Order())
        {
            int category = input.TacticCategories[tactic];
            if (category is < 0 or >= TraineeRecord.ProficiencyCategories)
                throw new ArgumentException($"Tactic {tactic} has an out-of-range category.");
            int threshold = input.TacticThresholds.GetValueOrDefault(tactic, 0);
            proficiencies[category] = Math.Min(TraineeRecord.MaximumProficiency,
                proficiencies[category] + threshold / 3 + random.R(50));
            mastered.Add(category);
        }
        (int martialDraws, int schemeDraws) = MasteryDrawCounts(baseAbilities);
        for (int index = 0; index < martialDraws; index++) mastered.Add(random.R(6));
        for (int index = 0; index < schemeDraws; index++) mastered.Add(6 + random.R(3));

        var record = new TraineeRecord(input.OfficerId, input.ForceId)
        {
            Stage = TraineeStage.WaitingForActivation,
            DiscovererId = input.TriggerOfficerId,
            TriggerOfficerId = input.TriggerOfficerId,
            Base = baseAbilities,
            Initial = baseAbilities,
            InitialSum = baseAbilities.War + baseAbilities.Intelligence + baseAbilities.Politics + baseAbilities.Leadership,
            Caps = caps,
            History = [0, 0, 0],
            TriggerCode = input.TriggerCode,
            IsFemale = female,
            BirthYear = input.CurrentYear + 1 - age,
            LifespanTier = lifespanTier,
            Affinity = affinity,
            Righteousness = righteousness,
            Ambition = ambition,
            Personality = personality,
            Proficiencies = [.. proficiencies],
            MasteredCategories = [.. mastered.Order()],
            LearnedTactics = learned.ToImmutableSortedSet()
        };
        // 0.5.0 正式版把会话增量人物统一到 OfficerDefaults：姓名、字、列传、头像都在这张表上，
        // GivenName 由 Name 去掉 Surname 前缀得到，所以全名要在这里拼好；出生年与性格等也从候选记录带过来。
        // 原版的旗号并行表没有验出语义，不猜；字也没有独立来源，留空由后续界面补齐。
        var definition = OfficerDefaults.Create(input.OfficerId) with
        {
            NameKey = $"created.{input.OfficerId}.name",
            Surname = surname,
            Name = surname + given,
            CourtesyName = "",
            Biography = "由兵士拔擢。",
            // Asset ids are portrait/{n} (PortraitCompiler.ImageId); a dash form resolves to nothing and would leave
            // the candidate's portrait blank in every view that reads the officer catalog.
            PortraitKey = $"portrait/{portraitId}",
            IsFemale = female,
            Affinity = affinity,
            Personality = personality,
            BirthYear = input.CurrentYear + 1 - age,
            LifespanTier = lifespanTier,
            BloodlineId = null,
            Righteousness = righteousness,
            Ambition = ambition
        };
        return new TraineeDraft(record, definition);
    }

    /// <summary>Age band keyed by the portrait's index inside 786..835.</summary>
    public static int AgeForGroup(int group, TraineeRandom random)
    {
        if (group is < 0 or >= CandidatePortraitCount) throw new ArgumentOutOfRangeException(nameof(group));
        if (group == 49) return 30;
        if (group is <= 4 or (>= 35 and <= 36)) return 15 + random.R(3);
        if (group is (>= 5 and <= 9) or (>= 37 and <= 40)) return 18 + random.R(3);
        if (group is (>= 10 and <= 21) or (>= 41 and <= 44)) return 21 + random.R(4);
        if (group is (>= 22 and <= 31) or (>= 45 and <= 48)) return 25 + random.R(5);
        return 30 + random.R(3);
    }

    /// <summary>Tactics granted outright by the trigger path; the L thresholds use the candidate's base sum.</summary>
    public static ImmutableSortedSet<int> ForcedTactics(int triggerCode, int learnedLevel)
    {
        if (triggerCode is < 1 or > 15) throw new ArgumentOutOfRangeException(nameof(triggerCode));
        var result = new HashSet<int>();
        void Add(int tactic) => result.Add(tactic);
        switch (triggerCode)
        {
            case 2:
                // 营造是否给由 P(30) 决定；掷骰留给调用方，这里只返回「给定命中时」的结果。
                Add(19);
                break;
            case 4: Add(0); break;
            case 5: Add(0); if (learnedLevel >= 120) Add(1); break;
            case 6:
                Add(0);
                if (learnedLevel >= 120) Add(1);
                // 原版这里重复写 1；D-02 改为奋迅 2。
                if (learnedLevel >= 150) Add(2);
                break;
            case 7: Add(3); break;
            case 8: Add(3); if (learnedLevel >= 120) Add(4); break;
            case 9: Add(3); if (learnedLevel >= 120) Add(4); if (learnedLevel >= 150) Add(5); break;
            case 10: Add(6); break;
            case 11: Add(6); if (learnedLevel >= 120) Add(7); break;
            case 12: Add(6); if (learnedLevel >= 120) Add(7); if (learnedLevel >= 150) Add(8); break;
            case 13: Add(9); break;
            case 14: Add(9); if (learnedLevel >= 120) Add(10); break;
            case 15: Add(9); if (learnedLevel >= 120) Add(10); if (learnedLevel >= 150) Add(11); break;
        }
        return result.ToImmutableSortedSet();
    }

    /// <summary>Extra mastery draws: martial 0..5 and strategy 6..8, counts may repeat a category.</summary>
    public static (int Martial, int Scheme) MasteryDrawCounts(OfficerAbilities abilities)
    {
        int martial = Math.Min(5, (abilities.War + abilities.Leadership - 100) / 20 + 2);
        int scheme = Math.Min(3, (abilities.Intelligence + abilities.Politics - 80) / 20);
        return (Math.Max(0, martial), Math.Max(0, scheme));
    }

    internal static int PickPortrait(IReadOnlySet<int> used, TraineeRandom random, bool female, bool martial)
    {
        // Female half 821..835 (groups 35..49); male half split into 偏武将 786..810 (0..24) and 偏军师 811..820 (25..34).
        int start, count;
        if (female) { start = FirstCandidatePortrait + 35; count = 15; }
        else if (martial) { start = FirstCandidatePortrait; count = MartialPortraitCount; }
        else { start = FirstCandidatePortrait + MartialPortraitCount; count = 35 - MartialPortraitCount; }
        var free = Enumerable.Range(start, count).Where(id => !used.Contains(id)).ToArray();
        var pool = free.Length > 0 ? free : Enumerable.Range(start, count).ToArray();
        return pool[random.R(pool.Length)] - FirstCandidatePortrait;
    }

    private static string PickSurnameAndGiven(TraineeGenerationInput input, bool female, TraineeRandom random,
        out string surname)
    {
        if (input.Surnames.Length == 0 || (female ? input.FemaleNames.Length : input.MaleNames.Length) == 0)
            throw new ArgumentException("The name pool is empty.");
        string[] givenPool = female ? input.FemaleNames : input.MaleNames;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            string candidateSurname = input.Surnames[random.R(input.Surnames.Length)];
            string candidateGiven = givenPool[random.R(givenPool.Length)];
            string full = candidateSurname + candidateGiven;
            if (full.Length is >= 1 and <= 10 && !input.UsedNames.Contains(full))
            {
                surname = candidateSurname;
                return candidateGiven;
            }
        }
        // 随机重试耗尽：穷举一次，保证不会静默生成重名。
        foreach (string candidateSurname in input.Surnames)
        foreach (string candidateGiven in givenPool)
        {
            string full = candidateSurname + candidateGiven;
            if (full.Length is >= 1 and <= 10 && !input.UsedNames.Contains(full))
            {
                surname = candidateSurname;
                return candidateGiven;
            }
        }
        throw new InvalidOperationException("The candidate name pool is exhausted.");
    }

    private static int Normalize(int affinity)
    {
        int value = affinity % 150;
        return value < 0 ? value + 150 : value;
    }
}
