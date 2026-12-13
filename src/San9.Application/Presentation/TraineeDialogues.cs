using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Presentation;

/// <summary>
/// One page of a promotion dialogue: who speaks and which line. Both are catalog keys, never resolved text — the
/// same page has to serve every locale, and a key that is missing prints itself instead of blanking the frame.
/// <paramref name="PortraitKey"/> is only set for a generated candidate: he is not in the content package, so the
/// usual <c>information-person-{id}</c> lookup has nothing to find and his portrait has to travel with the page.
/// </summary>
public sealed record TraineeSpeechPage(int SpeakerId, string SpeakerNameKey, string BodyKey)
{
    public string? PortraitKey { get; init; }
    public string? BodyOverride { get; init; }
}

/// <summary>
/// A promotion dialogue in the native speech frame. Pages advance on click; the last one closes. No options here on
/// purpose: the only choice the rules actually accept is event 25's menu, and that is a stored <c>PendingMenu</c>
/// with its own dialog (<see cref="TraineeEventDialog"/>), so buttons here could only offer refusals.
/// </summary>
public sealed record TraineeDialogue(string Id, ImmutableArray<TraineeSpeechPage> Pages)
{
    public bool IsEmpty => Pages.IsEmpty;
}

/// <summary>
/// Who a dialogue may name, plus the ids its portraits come from. Keys rather than resolved names: the record is
/// already gone by the time graduation speaks, so the caller hands over what is still resolvable.
/// </summary>
public sealed record TraineeSpeechNames(int StudentId, string StudentNameKey, int? MentorId = null,
    string? MentorNameKey = null, int? DiscovererId = null, string? DiscovererNameKey = null,
    TraineeAptitude? Aptitude = null, int? PreviousMentorId = null, string? PreviousMentorNameKey = null,
    string? StudentPortraitKey = null, string? MentorPortraitKey = null)
{
    /// <summary>A line assigned to the mentor stays with the mentor. Falling back to the student here is what made
    /// the mid-term report read as 「邹小乔：让我们检讨一下…」 with an empty bust: the student's name was printed on
    /// the mentor's line. When the name key is unavailable the id still wins; a missing key prints as a key rather
    /// than silently borrowing the candidate's face.</summary>
    public (int Id, string Key) Mentor => MentorId is int id
        ? (id, MentorNameKey ?? $"created.{id}.name") : (StudentId, StudentNameKey);

    public (int Id, string Key) Discoverer => DiscovererId is int id && DiscovererNameKey is { } key
        ? (id, key) : Mentor;

    /// <summary>
    /// The mentor before events 6 / 8 replaced him. He is usually still an officer of the force — he simply stopped
    /// teaching — so his name resolves like anyone else's; when it does not, the student speaks the line instead.
    /// </summary>
    public (int Id, string Key) PreviousMentor => PreviousMentorId is int id && PreviousMentorNameKey is { } key
        ? (id, key) : (StudentId, StudentNameKey);

    /// <summary>Whether a successor is in place. No successor means events 6 / 8 get one page, not two.</summary>
    public bool HasMentor => MentorId is int;

    /// <summary>The student's page, which has to carry his own portrait because he is not in the officer catalog.</summary>
    public TraineeSpeechPage StudentPage(string bodyKey) =>
        new(StudentId, StudentNameKey, bodyKey) { PortraitKey = StudentPortraitKey };

    /// <summary>The mentor's page. A regular officer normally resolves through information-person-{id}, but carrying
    /// the portrait key as well means a name-key hiccup can never leave the slot as black fog.</summary>
    public TraineeSpeechPage MentorPage(string bodyKey) =>
        new(Mentor.Id, Mentor.Key, bodyKey) { PortraitKey = MentorPortraitKey };
}

/// <summary>
/// Turns resolved domain events into the dialogues the original plays. This is the "push" half of the feature: until
/// it existed the client only had pages the player opened by hand, so activation, the twenty-seven events, the
/// mid-term report and graduation were all silent even though the rules already reported every one of them.
///
/// The assembly lives here rather than in a view because it is a pure function of an event plus names, which is what
/// lets the whole matrix be asserted headless.
/// </summary>
public static class TraineeDialogues
{
    /// <summary>Event 25 is a menu, not a line: the page carries the prompt, the entry opens the actual slots.</summary>
    public const int TeachingMenuEvent = 25;
    /// <summary>6 学生请愿换师 — the student asks, and on success a different officer takes over.</summary>
    public const int ChangeMentorEvent = 6;
    /// <summary>8 导师辞任 — the mentor steps down, and on success a different officer takes over.</summary>
    public const int MentorResignsEvent = 8;

    public static string EventBodyKey(int eventId) => $"trainee.event.{eventId}.body";

    /// <summary>The three pages of ①: recommend, self-introduction, aptitude. Page 3 is keyed by the band so it can
    /// read 「资质杰出」 instead of splicing a value into a sentence.</summary>
    public static string ActivationBodyKey(int page, TraineeAptitude? aptitude = null) => page switch
    {
        1 => "trainee.activate.recommend",
        2 => "trainee.activate.intro",
        _ => aptitude is { } band ? $"trainee.activate.aptitude.{(int)band}" : "trainee.activate.aptitude"
    };

    public const string MidtermBodyKey = "trainee.midterm.body";
    public const string GraduateBodyKey = "trainee.graduate.body";
    public const string ReassignBodyKey = "trainee.reassign.body";
    public const string GoneBodyKey = "trainee.gone.body";
    public const string MentorAcceptedBodyKey = "trainee.mentor.accepted.body";
    public const string StudentAcceptedBodyKey = "trainee.student.accepted.body";

    /// <summary>
    /// How he comes back. The original gives the return one line per pause reason — 9 left, 11 went home and 12
    /// travelled are slots 12837 / 12841 / 12845 — so a man who went to see his sick father does not report that he
    /// is sorry for the trouble he caused. Reason 9 shares the generic line: it is the generic one.
    /// </summary>
    public static string ReturnBodyKey(int reason = 0) =>
        reason is 11 or 12 ? $"trainee.return.body.{reason}" : "trainee.return.body";

    /// <summary>The student's explicit line naming a tactic he just mastered.</summary>
    public static string LearnedBodyKey(int tacticId) => $"trainee.teaching.learned.{tacticId}";

    /// <summary>The mentor's own page when he picked up the same tactic.</summary>
    public static string MentorLearnedBodyKey(int tacticId) => $"trainee.teaching.mentor-learned.{tacticId}";

    /// <summary>
    /// Who says the line, taken from the slot each event's copy was imported from rather than invented: a line the
    /// original gives to the mentor stays with him. 15/16 are the mentor judging the student's progress, 5/8 his own
    /// decisions, 18/21 his scolding, 25/26/27 his teaching; everything else is the student's own voice.
    /// </summary>
    public static bool SpokenByMentor(int eventId) => eventId is
        5 or 8 or 15 or 16 or 18 or 21 or 25 or 26 or 27;

    /// <summary>
    /// Whether this event is something the player watches. Used by the session's queue so the outbox stays small:
    /// growth and proficiency events fire several times per xun and never speak.
    /// </summary>
    public static bool Consumes(DomainEvent resolved) => resolved is
        TraineeActivatedEvent or TraineeEventResolvedEvent or TraineeMidtermReportedEvent or
        TraineeGraduatedEvent or TraineeReturnedEvent or TraineeMentorReassignedEvent or
        TraineeLostEvent or TraineeAbandonedEvent;

    /// <summary>
    /// The dialogue one resolved event should play, or null when the event is not something the player watches.
    /// Growth, proficiency and evaluation-changed events stay silent on purpose: they are consequences, and a page
    /// per consequence would bury the one event the player actually has to read.
    /// </summary>
    public static TraineeDialogue? From(DomainEvent resolved, TraineeSpeechNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return resolved switch
        {
            TraineeActivatedEvent e => Activation(e.OfficerId, names),
            TraineeEventResolvedEvent e => Event(e.OfficerId, e.EventId, names),
            TraineeMidtermReportedEvent e when names.HasMentor => Line($"midterm-{e.OfficerId}", names.MentorPage(MidtermBodyKey)),
            TraineeGraduatedEvent e => Line($"graduate-{e.OfficerId}", names.StudentPage(GraduateBodyKey)),
            TraineeReturnedEvent e => Line($"return-{e.OfficerId}-{e.Reason}", names.StudentPage(ReturnBodyKey(e.Reason))),
            TraineeMentorReassignedEvent e => Line($"reassign-{e.OfficerId}-{e.MentorId}", names.MentorPage(ReassignBodyKey)),
            TraineeLostEvent e => Line($"lost-{e.OfficerId}", names.StudentPage(GoneBodyKey)),
            TraineeAbandonedEvent e => Line($"abandoned-{e.OfficerId}", names.StudentPage(GoneBodyKey)),
            _ => null
        };
    }

    /// <summary>① The promotion: the discoverer speaks, the soldier introduces himself, the discoverer reports the
    /// ceiling. The aptitude belongs here because the player is about to pick a mentor — deciding blind is exactly
    /// what this screen exists to prevent.</summary>
    public static TraineeDialogue Activation(int officerId, TraineeSpeechNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.DiscovererId is null || names.DiscovererId == names.StudentId)
            return Line($"activate-{officerId}", names.StudentPage(ActivationBodyKey(2)));
        var (discovererId, discoverer) = names.Discoverer;
        return new($"activate-{officerId}", [
            new(discovererId, discoverer, ActivationBodyKey(1)),
            names.StudentPage(ActivationBodyKey(2)),
            new(discovererId, discoverer, ActivationBodyKey(3, names.Aptitude))
        ]);
    }

    /// <summary>
    /// ④ One event, one page — except the two that hand the candidate to somebody else. 6 and 8 silently swap the
    /// mentor, so a single line would leave ③ showing a different 指导武将 with no explanation; the successor says
    /// one line about taking over, which is also the only place the player learns who he is.
    /// </summary>
    public static TraineeDialogue Event(int officerId, int eventId, TraineeSpeechNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        string id = $"event-{eventId}-{officerId}";
        if (eventId is ChangeMentorEvent or MentorResignsEvent)
        {
            // 8 is the man leaving, 6 is the student asking; either way the successor is whoever the record now names.
            (int Id, string Key) first = eventId == MentorResignsEvent
                ? names.PreviousMentor
                : (names.StudentId, names.StudentNameKey);
            var pages = ImmutableArray.CreateBuilder<TraineeSpeechPage>(2);
            pages.Add(new(first.Id, first.Key, EventBodyKey(eventId))
            {
                PortraitKey = eventId == ChangeMentorEvent ? names.StudentPortraitKey : null,
                BodyOverride = eventId == MentorResignsEvent && first.Id == names.StudentId ? "老师暂不能继续指导，我会另寻一位师长。" : null
            });
            // No successor in place, or the "successor" is the man who just spoke: one page is the whole truth.
            if (names.HasMentor && names.MentorId != names.PreviousMentorId)
                pages.Add(names.MentorPage(ReassignBodyKey));
            return new(id, pages.ToImmutable());
        }
        if (!SpokenByMentor(eventId)) return Line(id, names.StudentPage(EventBodyKey(eventId)));
        return names.HasMentor ? Line(id, names.MentorPage(EventBodyKey(eventId))) :
            Line(id, names.StudentPage(EventBodyKey(eventId)) with { BodyOverride = "这一回修习结束，我会继续用功。" });
    }

    /// <summary>
    /// ⑤ 事件 25's result, spoken in the original order: the mentor asks for a 演练 (12864), the student reports
    /// success (12865) or failure (12867), and the mentor reacts (12872/12874 on success, 12878 on failure).
    /// A mentor who learned the same tactic says 12874 instead of the praise line — that is the player's only
    /// notice that 师徒同修 happened; the rules already recorded it on <see cref="TraineeTacticLearnedEvent"/>.
    /// </summary>
    public static TraineeDialogue Teaching(TraineeTeachingOutcome outcome, TraineeSpeechNames names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var pages = ImmutableArray.CreateBuilder<TraineeSpeechPage>();
        if (outcome.Learned.Length == 0)
        {
            pages.Add(new(names.StudentId, names.StudentNameKey, TraineeTextKeys.TeachingFailure)
            {
                PortraitKey = names.StudentPortraitKey
            });
        }
        else
        {
            // 「学会了什么」必须说清楚：原来只有「完成了」和导师那句含糊的「一起学会」，玩家根本不知道战法名。
            foreach (int tactic in outcome.Learned.Distinct())
                pages.Add(new(names.StudentId, names.StudentNameKey, LearnedBodyKey(tactic))
                {
                    PortraitKey = names.StudentPortraitKey
                });
            foreach (int tactic in outcome.Events.OfType<TraineeTacticLearnedEvent>()
                         .Where(e => e.MentorLearned).Select(e => e.TacticId).Distinct())
                pages.Add(names.MentorPage(MentorLearnedBodyKey(tactic)));
        }
        return new($"teaching-{outcome.Project}-{names.StudentId}", pages.ToImmutable());
    }

    private static TraineeDialogue Line(string id, (int Id, string Key) speaker, string bodyKey,
        string? portraitKey = null) =>
        new(id, [new(speaker.Id, speaker.Key, bodyKey) { PortraitKey = portraitKey }]);

    private static TraineeDialogue Line(string id, TraineeSpeechPage page) => new(id, [page]);
}
