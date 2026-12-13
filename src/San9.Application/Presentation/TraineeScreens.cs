using System.Collections.Immutable;
using San9.Application.Personnel;
using San9.Content.Scenarios;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>
/// Seven screens' worth of text keys, in one place so the Godot views never invent a name. Slots mirror the
/// original build's contiguous runs (RE-0149 §地址): policies 12618..12620, events 12633..12754, teaching choices
/// 12850..12893. Nothing here is a translated string: the views resolve keys through the catalog, which keeps the
/// same page usable by any locale and lets a text asset land without touching code.
/// </summary>
public static class TraineeTextKeys
{
    public static string Policy(int policy) => $"trainee.policy.{policy}";

    public static string Project(int project) => $"trainee.project.{project}";

    /// <summary>Short, non-spoiling guidance printed beside an event 25 option.</summary>
    public static string ProjectHint(int project) => $"trainee.project.{project}.hint";

    /// <summary>Player-facing fold of the 0..4 evaluation (smaller is better) into a readable word.</summary>
    public static string Evaluation(int value) => $"trainee.evaluation.{Math.Clamp(value, 0, 4)}";

    public static string EventTitle(int eventId) => $"trainee.event.{eventId}.title";

    public static string Aptitude(TraineeAptitude aptitude) => $"trainee.aptitude.{(int)aptitude}";

    /// <summary>War / intelligence / politics / leadership, in the order <see cref="OfficerAbilityIndex"/> fixes.</summary>
    public static string Ability(int index) => $"trainee.ability.{index}";

    /// <summary>
    /// A tactic's display name, in the officer catalog's own key form. This is <b>not</b> a key the content package
    /// carries: the catalog ships tactic names as data (<c>Information.Tactics</c>) and the officer page prints them
    /// from the definition, never through the text catalog. The promotion screens need a key, so
    /// <see cref="TraineeTexts.Merge(TextCatalog, IEnumerable{TacticCatalogDefinition})"/> fills this form from the
    /// definitions; resolving it against a catalog that was never merged throws.
    /// </summary>
    public static string Tactic(int tacticId) => $"tactic.{tacticId}";

    /// <summary>0 莽撞 / 1 刚胆 / 2 冷静 / 3 慎重 — the officer catalog's own vocabulary.</summary>
    public static string Personality(int personality) => $"trainee.personality.{personality}";

    public const string Notice = "trainee.notice.found";
    public const string MentorScreen = "trainee.screen.mentor";
    public const string MainScreen = "trainee.screen.main";
    public const string ReportScreen = "trainee.screen.report";
    public const string TabLabel = "trainee.tab.label";
    public const string TabMentorPending = "trainee.tab.mentor-pending";
    public const string TabEmpty = "trainee.tab.empty";

    /// <summary>
    /// Event 25's 演练 sequence. The original asks the student to show what he learned before the result is spoken
    /// (12864), then gives the student a success or failure line (12865/12867) and the mentor a reaction
    /// (12872/12874/12878). Random variants and the gender fork are folded the same way as every other imported line.
    /// </summary>
    public const string TeachingDrill = "trainee.teaching.drill";
    public const string TeachingSuccess = "trainee.teaching.success";
    public const string TeachingMentorPraise = "trainee.teaching.mentor.praise";
    public const string TeachingMentorShared = "trainee.teaching.mentor.shared";
    public const string TeachingFailure = "trainee.teaching.failure";
    public const string TeachingMentorFailure = "trainee.teaching.mentor.failure";
    /// <summary>Short title on the success-only 演练 page, and the line that names a mentor's extra tactic.</summary>
    public const string TeachingDrillCaption = "trainee.teaching.drill.caption";
    public const string TeachingMentorLearned = "trainee.teaching.mentor.learned";
    public const string HistoryEmpty = "trainee.history.empty";
    public const string Countdown = "trainee.field.countdown";
    public const string AptitudeLabel = "trainee.field.aptitude";
    public const string Remaining = "trainee.field.remaining";
    public const string Loyalty = "trainee.field.loyalty";
    public const string Placement = "trainee.field.placement";
    public const string Mastered = "trainee.field.mastered";
    public const string MasteredNone = "trainee.field.mastered.none";
    public const string Final = "trainee.field.final";
    public const string Tactics = "trainee.field.tactics";

    /// <summary>
    /// A graduate whose posting has not been decided yet. Distinct from a city id: the report falls back to
    /// 「据点 {id}」 only once an id exists, and prints this instead while the settlement is still 0.
    /// </summary>
    public const string PlacementNone = "trainee.field.placement.none";

    /// <summary>A candidate who has no mentor yet. Distinct from 「本势力没有培养中的士兵」: the person exists,
    /// the appointment does not.</summary>
    public const string MentorNone = "trainee.field.mentor.none";

    /// <summary>Nobody in the force can take this candidate: every serving officer fails the eligibility rules.</summary>
    public const string MentorEmpty = "trainee.field.mentor.empty";

    /// <summary>The line that carries 暂离 / 已延长 / 伤势. It only appears when one of those flags is actually up.</summary>
    public const string Status = "trainee.field.status";
    /// <summary>Record flag <c>Away</c>: the candidate is off the roster for this xun and the countdown stands still.</summary>
    public const string StatusAway = "trainee.status.away";
    /// <summary>Record flag <c>Extended</c>: the ruler already granted the extra three xun.</summary>
    public const string StatusExtended = "trainee.status.extended";
    /// <summary>Injury levels 1..7. Distinct from 病倒休养, which only writes the evaluation.</summary>
    public const string Injury = "trainee.field.injury";
}

/// <summary>
/// The four words the original uses for a ceiling: 普通 / 有望 / 卓著 / 杰出. The rules never consume them — they are
/// a presentation-only fold of <c>Caps</c>, used twice: over the mean of the four (<see cref="TraineeScreens.AptitudeOf"/>,
/// 「资质」) and over a single cap (<see cref="TraineeScreens.BandOf"/>, one word per bar). The plan's
/// 「杰出可达 100 / 卓著 9x / 有望 8x」 describes a single cap, so the mean bands sit one step lower.
/// </summary>
public enum TraineeAptitude { Ordinary = 0, Promising = 1, Notable = 2, Outstanding = 3 }

/// <summary>One of the four ability bars: current, ceiling and the starting point, so growth reads at a glance.
/// <see cref="Cap"/> stays here because the rules and the debug readout need it; the player never sees the number —
/// the screen prints <see cref="Band"/> instead (see the original's fuzzy grading).</summary>
public sealed record TraineeAbilityRow(string LabelKey, int Current, int Cap, int Initial, bool AtCap)
{
    /// <summary>The ceiling as the player is allowed to know it: one word, no digits.</summary>
    public TraineeAptitude Band => TraineeScreens.BandOf(Cap);
}

/// <summary>One history slot. Empty slots keep their index so the three-line log never reflows.</summary>
public sealed record TraineeHistoryRow(int Slot, int EventId, string? LabelKey)
{
    public bool Filled => EventId != 0;
}

/// <summary>A policy button; <paramref name="Selected"/> is the current one when re-opening the mentor screen.</summary>
public sealed record TraineePolicyChoice(int Policy, string LabelKey, bool Selected);

/// <summary>One menu slot of event 25. <paramref name="IsActing"/> marks 「听任指导武将发落」 (15).</summary>
public sealed record TraineeProjectChoice(int Project, string LabelKey, string HintKey, bool IsActing);

/// <summary>
/// Event 25's dialog. The four buttons come from the menu the event already drew; a record without a menu has no
/// dialog at all, which is what "no options means no buttons" means here — there is nothing to answer.
/// </summary>
public sealed record TraineeEventDialog(int EventId, string TitleKey, ImmutableArray<TraineeProjectChoice> Choices)
{
    public bool ShowsButtons => Choices.Length > 0;
}

/// <summary>② Mentor screen: the candidate's card on top, the mentor list, the three policies at the bottom.</summary>
public sealed record TraineeMentorScreen(int OfficerId, string? NameKey, string? PortraitKey, int Age,
    TraineeAptitude Aptitude, string AptitudeKey, ImmutableArray<TraineeAbilityRow> Abilities,
    ImmutableArray<string> InitialTacticKeys, string InitialTacticsEmptyKey,
    ImmutableArray<TraineeMentorOption> Mentors, ImmutableArray<TraineePolicyChoice> Policies)
{
    /// <summary>The student's own 相性, so the list can print the distance the rules actually roll against.</summary>
    public int StudentAffinity { get; init; }
    public int RulerAffinity { get; init; }
}

/// <summary>③ Main screen: the training card plus the last three events and the countdown.</summary>
public sealed record TraineeMainScreen(int OfficerId, string? NameKey, string? PortraitKey, int MentorId,
    string? MentorNameKey, int Policy, string PolicyKey, int Remaining, int Total, bool Halfway, int Evaluation,
    ImmutableArray<TraineeAbilityRow> Abilities, ImmutableArray<TraineeHistoryRow> History,
    ImmutableArray<TraineeTacticGroup> TacticGroups)
{
    /// <summary>Record flag <c>Away</c>: off the roster this xun, countdown frozen.</summary>
    public bool IsAway { get; init; }
    /// <summary>Record flag <c>Extended</c>: the one-off three-xun extension has been granted.</summary>
    public bool IsExtended { get; init; }
    /// <summary>Injury level 1..7; 0 means uninjured.</summary>
    public int Injury { get; init; }
}

/// <summary>One line of the graduation report's starting/final table.</summary>
public sealed record TraineeAbilityChange(string LabelKey, int Before, int After)
{
    /// <summary>Kept for rules-side assertions; the player-facing card prints 起点 → 最终, never a delta.</summary>
    public int Gain => After - Before;
}

/// <summary>The tactics a graduate carries, grouped the way the officer detail page groups them: one row per
/// category, names in the catalog's own order. <see cref="Category"/> indexes <see cref="OfficerCatalog.TacticCategories"/>.</summary>
public sealed record TraineeTacticGroup(int Category, ImmutableArray<int> TacticIds);

/// <summary>
/// ⑤ Graduation report: starting vs final abilities, the categories he mastered, the tactics he carries and where
/// the newcomer lands. Built from the event plus the live officer, because "which tactics" lives on the person, not
/// on the summary (identity and holdings belong to the officer once converted).
/// </summary>
public sealed record TraineeGraduationReport(int OfficerId, int ForceId, string? NameKey, string? PortraitKey,
    ImmutableArray<TraineeAbilityChange> Changes, ImmutableArray<int> MasteredCategoryIds,
    ImmutableArray<TraineeTacticGroup> TacticGroups, int SettlementId, string? SettlementNameKey, int Loyalty,
    ImmutableArray<TraineeHistoryRow> History)
{
    public string TitleKey => TraineeTextKeys.ReportScreen;
    public string LoyaltyLabelKey => TraineeTextKeys.Loyalty;
    public string PlacementLabelKey => TraineeTextKeys.Placement;
}

/// <summary>⑥ The force panel's promotion tab: always present, with a specific line when nobody trains.</summary>
public sealed record TraineePanelTab(bool Visible, string LabelKey, string EmptyKey, int? OfficerId, int? ForceId)
{
    public bool IsEmpty => OfficerId is null;
}

/// <summary>① The one-line notice that opens promotion; the旬报 channel renders it like any other record.</summary>
public sealed record TraineeNotice(int OfficerId, int ForceId, string? NameKey, string TitleKey, string BodyKey)
{
    public string TextKey => TraineeTextKeys.Notice;
}

/// <summary>
/// Read-only assembly for the five promotion screens (U-17). Every view is a pure function of a snapshot plus the
/// session's display definitions: no Godot node, no clock, no randomness. That is what lets the whole unit be
/// asserted headless — layout and wood-frame coordinates are the concern of the on-screen review, not of this file.
/// </summary>
public static class TraineeScreens
{
    /// <summary>War, intelligence, politics, leadership — the order <see cref="San9.Core.Domain.OfficerAbilities"/> stores.</summary>
    public static readonly ImmutableArray<string> AbilityLabelKeys =
        [TraineeTextKeys.Ability(0), TraineeTextKeys.Ability(1), TraineeTextKeys.Ability(2), TraineeTextKeys.Ability(3)];

    /// <summary>Bands over the mean ceiling: 90 / 80 / 70. Presentation only — see <see cref="TraineeAptitude"/>.</summary>
    public static TraineeAptitude AptitudeOf(San9.Core.Domain.OfficerAbilities caps)
    {
        int mean = (caps.War + caps.Intelligence + caps.Politics + caps.Leadership) / 4;
        return mean switch
        {
            >= 90 => TraineeAptitude.Outstanding,
            >= 80 => TraineeAptitude.Notable,
            >= 70 => TraineeAptitude.Promising,
            _ => TraineeAptitude.Ordinary
        };
    }

    /// <summary>
    /// One ceiling, spoken as a word. The original never prints the cap — the player reads 「卓著」「有望」 and
    /// guesses the rest, which is the decision D-14 talks about. Thresholds are the single-cap numbers from the
    /// plan (杰出 100 / 卓著 90+ / 有望 80+ / 普通 below); <see cref="AptitudeOf"/> bands the mean one step lower
    /// on purpose, so a candidate can read 「资质有望」 while his best line is already 「卓著」.
    /// </summary>
    public static TraineeAptitude BandOf(int cap) => cap switch
    {
        >= 100 => TraineeAptitude.Outstanding,
        >= 90 => TraineeAptitude.Notable,
        >= 80 => TraineeAptitude.Promising,
        _ => TraineeAptitude.Ordinary
    };

    /// <summary>① Notice: one line, no decisions. A candidate whose identity is missing still produces a notice
    /// (with a null name) so the player never loses the thread.</summary>
    public static TraineeNotice Notice(TraineeOverview overview) =>
        new(overview.OfficerId, overview.ForceId, overview.NameKey, TraineeTextKeys.Notice,
            TraineeTextKeys.Notice);

    /// <summary>② Mentor screen. The candidate's age comes from the record's birth year against the clock, so the
    /// page never re-derives it from the scenario.</summary>
    public static TraineeMentorScreen MentorScreen(TraineeOverview overview, int currentYear,
        ImmutableArray<TraineeMentorOption> mentors, ImmutableArray<TacticRuleChoice> initialTactics)
    {
        var aptitude = AptitudeOf(overview.Caps);
        return new(overview.OfficerId, overview.NameKey, overview.PortraitKey, currentYear - overview.BirthYear,
            aptitude, TraineeTextKeys.Aptitude(aptitude), Abilities(overview),
            [.. initialTactics.Select(t => t.LabelKey)], TraineeTextKeys.HistoryEmpty, mentors, Policies(overview.Policy))
        {
            StudentAffinity = overview.Affinity
        };
    }

    /// <summary>③ Main screen: countdown, the four bars, and the last three resolved events.</summary>
    public static TraineeMainScreen MainScreen(TraineeOverview overview, int mentorId, string? mentorNameKey,
        IReadOnlyDictionary<int, int>? tacticCategories = null) =>
        new(overview.OfficerId, overview.NameKey, overview.PortraitKey, mentorId, mentorNameKey, overview.Policy,
            TraineeTextKeys.Policy(overview.Policy), overview.Countdown,
            San9.Core.Domain.TraineeRecord.InitialCountdown,
            overview.HasPassedHalfway, overview.Evaluation, Abilities(overview), History(overview),
            TacticGroups(overview.LearnedTactics, tacticCategories))
        {
            IsAway = overview.IsPaused, IsExtended = overview.IsExtended, Injury = overview.Injury
        };

    /// <summary>
    /// ④ Event 25's dialog. Choices come from the stored menu — never from a fresh <c>Eligible</c> call — so what the
    /// player sees is exactly what <c>ChooseTeachingProject</c> will accept.
    /// </summary>
    public static TraineeEventDialog TeachingDialog(TraineeOverview overview) =>
        new(25, TraineeTextKeys.EventTitle(25),
            [.. overview.PendingMenu.Select(p => new TraineeProjectChoice(p, TraineeTextKeys.Project(p),
                TraineeTextKeys.ProjectHint(p), p == San9.Core.Simulation.TraineeTeaching.ActingProject))]);

    /// <summary>
    /// ⑤ Graduation report. <paramref name="converted"/> is the officer the record became; its learned tactics are
    /// the ones training produced, so the report never has to re-read a record that no longer exists.
    /// </summary>
    public static TraineeGraduationReport GraduationReport(San9.Core.Simulation.TraineeGraduatedEvent graduated,
        San9.Core.Domain.OfficerState? converted, string? nameKey, string? portraitKey, string? settlementNameKey,
        IReadOnlyDictionary<int, int>? tacticCategories = null, ImmutableArray<int>? masteredCategoryIds = null,
        ImmutableArray<int>? learnedTactics = null)
    {
        var summary = graduated.Summary;
        // The report reads like the officer's 兵法 page: by category, then by name — never a bare count or id.
        // The preview has no converted officer yet, so it supplies the live candidate's tactics the same way.
        IEnumerable<int> tactics = converted is not null ? converted.LearnedTactics : (learnedTactics ?? []);
        var groups = tactics
            .OrderBy(id => tacticCategories?.GetValueOrDefault(id, 0) ?? 0)
            .ThenBy(id => id)
            .GroupBy(id => tacticCategories?.GetValueOrDefault(id, 0) ?? 0)
            .Select(g => new TraineeTacticGroup(g.Key, [.. g]))
            .ToImmutableArray();
        var mastered = converted?.MasteredCategories ?? masteredCategoryIds ?? [];
        return new(graduated.OfficerId, graduated.ForceId, nameKey, portraitKey,
            Changes(summary.Initial, summary.Abilities), mastered, groups,
            graduated.SettlementId, settlementNameKey, graduated.Loyalty,
            [.. Enumerable.Range(0, summary.History.Length)
                .Select(slot => new TraineeHistoryRow(slot, summary.History[slot],
                    summary.History[slot] == 0 ? null : TraineeTextKeys.EventTitle(summary.History[slot])))]);
    }

    /// <summary>
    /// Only success gets a demonstration: on failure the original goes straight to the dialogue, so a failed roll
    /// must not play the art. The category decides which of the officer page's tactic illustrations to reuse.
    /// </summary>
    public static TraineeDrill? TeachingDrill(TraineeTeachingOutcome outcome, int officerId, string? portraitKey,
        IReadOnlyDictionary<int, int> tacticCategories)
    {
        if (!outcome.Accepted || outcome.Learned.IsEmpty) return null;
        int tactic = outcome.Learned[0];
        var mentorTactics = outcome.Events.OfType<TraineeTacticLearnedEvent>()
            .Where(e => e.MentorLearned).Select(e => e.TacticId).Distinct().ToImmutableArray();
        return new(officerId, portraitKey, tactic, TraineeTextKeys.Tactic(tactic),
            tacticCategories.GetValueOrDefault(tactic, 0), mentorTactics);
    }

    /// <summary>
    /// ⑥ The force panel's tab. Present even when nobody trains: hiding the tab would tell the player the system
    /// does not exist, which is the opposite of D-14's "show the player what he is deciding about".
    /// </summary>
    public static TraineePanelTab PanelTab(TraineeOverview? overview, int forceId) => new(true,
        TraineeTextKeys.TabLabel, TraineeTextKeys.TabEmpty, overview?.OfficerId, overview is null ? null : forceId);

    /// <summary>The four bars. <c>AtCap</c> lets the view stop drawing headroom dots without re-comparing.</summary>
    public static ImmutableArray<TraineeAbilityRow> Abilities(TraineeOverview overview) =>
    [
        Row(0, overview.Base.War, overview.Caps.War, overview.Initial.War),
        Row(1, overview.Base.Intelligence, overview.Caps.Intelligence, overview.Initial.Intelligence),
        Row(2, overview.Base.Politics, overview.Caps.Politics, overview.Initial.Politics),
        Row(3, overview.Base.Leadership, overview.Caps.Leadership, overview.Initial.Leadership)
    ];

    /// <summary>
    /// Only the events that actually happened. Empty history slots used to be printed as 「第2事：尚无记录」, which
    /// told the player how many future reveals were still queued; an unwritten slot is simply not a row.
    /// </summary>
    public static ImmutableArray<TraineeHistoryRow> History(TraineeOverview overview) =>
    [
        .. overview.History.Select((eventId, slot) => new TraineeHistoryRow(slot,
            eventId, eventId == 0 ? null : TraineeTextKeys.EventTitle(eventId))).Where(row => row.Filled)
    ];

    /// <summary>The candidate's tactics in the officer detail page's category order.</summary>
    public static ImmutableArray<TraineeTacticGroup> TacticGroups(IEnumerable<int> tacticIds,
        IReadOnlyDictionary<int, int>? tacticCategories = null) =>
        [.. tacticIds.Distinct()
            .OrderBy(id => tacticCategories?.GetValueOrDefault(id, 0) ?? 0)
            .ThenBy(id => id)
            .GroupBy(id => tacticCategories?.GetValueOrDefault(id, 0) ?? 0)
            .Select(group => new TraineeTacticGroup(group.Key, [.. group]))];

    /// <summary>Per-item before/after. A save from before U-17 has no starting breakdown, so it reports no change
    /// rather than inventing one — the totals line still shows the real growth.</summary>
    public static ImmutableArray<TraineeAbilityChange> Changes(San9.Core.Domain.OfficerAbilities before,
        San9.Core.Domain.OfficerAbilities after) =>
    [
        new(AbilityLabelKeys[0], before.War, after.War),
        new(AbilityLabelKeys[1], before.Intelligence, after.Intelligence),
        new(AbilityLabelKeys[2], before.Politics, after.Politics),
        new(AbilityLabelKeys[3], before.Leadership, after.Leadership)
    ];

    private static TraineeAbilityRow Row(int index, int current, int cap, int initial) =>
        new(AbilityLabelKeys[index], current, cap, initial, current >= cap);

    /// <summary>
    /// The tactics a candidate starts with, in the officer catalog's own key form (<c>tactic.{id}</c>), so the mentor
    /// screen lists them the same way the officer page does instead of inventing a label.
    /// </summary>
    public static ImmutableArray<TacticRuleChoice> InitialTactics(ImmutableArray<int> tacticIds) =>
        [.. tacticIds.Order().Select(id => new TacticRuleChoice(id, TraineeTextKeys.Tactic(id)))];

    private static ImmutableArray<TraineePolicyChoice> Policies(int selected) =>
        [.. Enumerable.Range(0, 3).Select(p => new TraineePolicyChoice(p, TraineeTextKeys.Policy(p), p == selected))];
}

/// <summary>One initial tactic shown on the mentor screen: the id stays for the icon, the key for the label.</summary>
public sealed record TacticRuleChoice(int TacticId, string LabelKey);

/// <summary>
/// The success-only 「发动」 page shown before the result conversation. <see cref="TacticId"/> is the first learned
/// tactic — the one the original has the student demonstrate — and <see cref="MentorTacticIds"/> carries the
/// 师徒同修 facts the rules already recorded, so the view can name them without recomputing a roll.
/// </summary>
public sealed record TraineeDrill(int OfficerId, string? PortraitKey, int TacticId, string TacticNameKey,
    int Category, ImmutableArray<int> MentorTacticIds);
